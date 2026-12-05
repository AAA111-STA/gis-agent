using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using ArcGIS.Desktop.Framework.Contracts;

namespace GISAgent.Pro;

internal sealed class ChatPane : DockPane
{
    private readonly ProTools tools = new();
    private readonly Dispatcher dispatcher = Application.Current.Dispatcher;
    private RuntimeClient? runtime;
    private CancellationTokenSource? operation;
    private ProjectSnapshot? context;
    private ChatEntry? assistant;
    private readonly Dictionary<string, ChatEntry> runningTools = new();
    private readonly HashSet<Task> toolTasks = [];
    private int connection;
    private string initialProject = "";
    private string activeKey = "";
    private bool stopRequested;

    public AgentSettings Settings { get; private set; } = new();
    public ObservableCollection<ChatEntry> Entries { get; } = [];
    public ObservableCollection<string> Attachments { get; } = [];
    public bool Started { get; private set; }
    public bool Busy => operation != null;
    public bool CanStop { get; private set; }
    public string Status { get; private set; } = "";
    public string ProjectLabel { get; private set; } = "当前工程";
    public string DatabaseLabel { get; private set; } = "地理数据库";
    public string ResearchLabel => Settings.ResearchRoot.Length == 0 ? "关联科研目录" : Path.GetFileName(Path.TrimEndingDirectorySeparator(Settings.ResearchRoot));
    public string ModelLabel => Settings.ModelId.Length == 0 ? "自定义模型" : Settings.ModelId;

    public ChatPane()
    {
        try { Settings = AgentSettings.Load(); }
        catch (Exception) { Status = "无法读取 GIS Agent 设置。请重新保存配置。"; }
    }

    protected override void OnShow(bool isVisible)
    {
        if (isVisible) _ = RefreshOnShowAsync();
    }

    private async Task RefreshOnShowAsync()
    {
        try { await RefreshContextLabelsAsync(); }
        catch (Exception) { /* The dockpane already displays the error. */ }
    }

    public async Task<ProjectSnapshot> RefreshContextLabelsAsync()
    {
        try
        {
            var snapshot = await ProTools.SnapshotAsync(Settings, Attachments.ToArray());
            ProjectLabel = snapshot.projectName.Length == 0 ? "当前工程" : snapshot.projectName;
            DatabaseLabel = snapshot.geodatabases.Length > 0
                ? Path.GetFileName(Path.TrimEndingDirectorySeparator(snapshot.geodatabases[0]))
                : "地理数据库";
            NotifyPropertyChanged(nameof(ProjectLabel));
            NotifyPropertyChanged(nameof(DatabaseLabel));
            return snapshot;
        }
        catch (Exception exception)
        {
            SetStatus(Message(exception));
            throw;
        }
    }

    public async Task<bool> SendAsync(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || Busy) return false;
        var cancellation = new CancellationTokenSource();
        operation = cancellation;
        NotifyPropertyChanged(nameof(Busy));
        SetStatus("正在读取工程并连接 Pi…");
        var accepted = false;
        try
        {
            var model = Settings.Model();
            activeKey = Settings.ReadKey();
            var snapshot = await RefreshContextLabelsAsync();
            cancellation.Token.ThrowIfCancellationRequested();
            if (runtime != null && !string.Equals(initialProject, snapshot.projectFile, StringComparison.OrdinalIgnoreCase))
            {
                await ResetRuntimeAsync();
                Entries.Clear();
                runningTools.Clear();
                assistant = null;
                Started = false;
                NotifyPropertyChanged(nameof(Started));
            }
            context = snapshot;
            if (runtime == null)
            {
                var entry = Settings.FindRuntime();
                var currentConnection = ++connection;
                runtime = new RuntimeClient(Settings.FindNode(), entry,
                    value => dispatcher.BeginInvoke(() => Receive(currentConnection, value)),
                    () => dispatcher.BeginInvoke(() => Disconnected(currentConnection)));
                var version = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileVersionInfo.FileVersion
                    ?? typeof(ArcGIS.Desktop.Core.Project).Assembly.GetName().Version?.ToString() ?? "";
                await runtime.SendAsync("initialize", new
                {
                    host = new { application = "ArcGIS Pro", version }, project = snapshot, tools = ProTools.Descriptors
                }, cancellation.Token);
                await runtime.SendAsync("configure_model", new { model }, cancellation.Token);
                initialProject = snapshot.projectFile;
            }
            cancellation.Token.ThrowIfCancellationRequested();

            Started = true;
            NotifyPropertyChanged(nameof(Started));
            assistant = null;
            Entries.Add(new ChatEntry("你", text));
            SetStatus("正在等待模型…");
            // The per-run context also refreshes changes within the same project.
            await runtime.SendAsync("prompt", new { text, context = snapshot }, cancellation.Token);
            accepted = true;
            if (operation == cancellation)
            {
                CanStop = !stopRequested;
                NotifyPropertyChanged(nameof(CanStop));
            }
            return true;
        }
        catch (Exception exception)
        {
            if (operation != cancellation) return Started;
            SetStatus(exception is OperationCanceledException ? "已停止。" : Message(exception));
            if (!accepted) await ResetRuntimeAsync();
            Finish(cancellation);
            return Started;
        }
    }

    public async Task StopAsync()
    {
        if (operation is not { } current || !CanStop) return;
        stopRequested = true;
        CanStop = false;
        NotifyPropertyChanged(nameof(CanStop));
        SetStatus("正在停止…");
        current.Cancel();
        try
        {
            if (runtime != null) await runtime.SendAsync("abort");
        }
        catch (Exception exception)
        {
            SetStatus(Message(exception));
            await Task.WhenAll(toolTasks.ToArray());
            await ResetRuntimeAsync();
            Finish(current);
        }
    }

    public async Task NewSessionAsync()
    {
        if (Busy) return;
        var current = new CancellationTokenSource();
        operation = current;
        NotifyPropertyChanged(nameof(Busy));
        try
        {
            if (runtime != null) await runtime.SendAsync("new_session");
            Entries.Clear();
            Attachments.Clear();
            Started = false;
            assistant = null;
            runningTools.Clear();
            SetStatus("");
            NotifyPropertyChanged(nameof(Started));
        }
        catch (Exception exception)
        {
            await ResetRuntimeAsync();
            SetStatus(Message(exception));
        }
        finally { Finish(current); }
    }

    public async Task SaveSettingsAsync(AgentSettings settings)
    {
        if (Busy) return;
        var modelChanged = Settings.ModelId != settings.ModelId || Settings.BaseUrl != settings.BaseUrl ||
            Settings.Provider != settings.Provider || Settings.Api != settings.Api ||
            Settings.ProtectedKey != settings.ProtectedKey || Settings.RuntimeEntry != settings.RuntimeEntry ||
            Settings.NodeExecutable != settings.NodeExecutable;
        settings.Save();
        Settings = settings;
        if (modelChanged)
        {
            await ResetRuntimeAsync();
            if (Started)
            {
                Entries.Clear();
                Started = false;
                assistant = null;
                NotifyPropertyChanged(nameof(Started));
            }
        }
        NotifyPropertyChanged(nameof(ModelLabel));
        NotifyPropertyChanged(nameof(ResearchLabel));
        await RefreshContextLabelsAsync();
        SetStatus("");
    }

    public void AddAttachments(IEnumerable<string> files)
    {
        foreach (var file in files)
            if (!Attachments.Contains(file, StringComparer.OrdinalIgnoreCase))
                Attachments.Add(file);
    }

    public void SetStatus(string text)
    {
        Status = text;
        NotifyPropertyChanged(nameof(Status));
    }

    private void Receive(int currentConnection, JsonElement value)
    {
        if (currentConnection != connection || runtime == null) return;
        switch (value.Text("event"))
        {
            case "run_start":
                SetStatus("正在分析…");
                break;
            case "message_delta":
                if (operation != null)
                {
                    if (assistant == null) Entries.Add(assistant = new ChatEntry("GIS Agent", ""));
                    assistant.Text += Safe(value.Text("text"));
                }
                break;
            case "message_complete":
                var completed = Safe(value.Text("text"));
                if (completed.Length > 0)
                {
                    if (assistant == null) Entries.Add(assistant = new ChatEntry("GIS Agent", completed));
                    else assistant.Text = completed;
                }
                assistant = null;
                break;
            case "tool_call":
                var task = HandleToolAsync(runtime, value, context, operation?.Token ?? new CancellationToken(true));
                toolTasks.Add(task);
                _ = JanitorAsync(task);
                break;
            case "error":
                var error = value.Field("error");
                var message = error.ValueKind == JsonValueKind.Object ? error.Text("message") : value.Text("error");
                if (message.Length == 0) message = value.Text("message");
                SetStatus(Safe(message.Length == 0 ? "智能体运行失败。" : message));
                break;
            case "run_end":
                if (operation is { } run) _ = EndRunAsync(run, value);
                break;
        }
    }

    private async Task EndRunAsync(CancellationTokenSource run, JsonElement value)
    {
        await Task.WhenAll(toolTasks.ToArray());
        if (run != operation) return;
        if (stopRequested || value.Flag("aborted")) SetStatus("已停止。");
        else if (Status is "正在分析…" or "正在等待模型…") SetStatus("");
        Finish(run);
    }

    private async Task JanitorAsync(Task task)
    {
        try { await task; }
        finally { toolTasks.Remove(task); }
    }

    private async Task HandleToolAsync(RuntimeClient client, JsonElement call, ProjectSnapshot? snapshot, CancellationToken token)
    {
        var id = call.Text("callId");
        var name = call.Text("name");
        var arguments = call.Field("arguments");
        var row = new ChatEntry(ToolLabel(name), "正在执行", isTool: true)
        {
            Detail = Safe(arguments.ValueKind == JsonValueKind.Undefined ? "{}" : arguments.GetRawText())
        };
        if (runningTools.ContainsKey(id)) return;
        runningTools[id] = row;
        Entries.Add(row);
        object outcome;
        var failed = false;
        try
        {
            if (snapshot == null) throw new InvalidOperationException("当前任务缺少工程上下文。");
            outcome = await tools.InvokeAsync(name, arguments, snapshot, token);
            row.Text = "已完成";
        }
        catch (Exception exception)
        {
            failed = true;
            row.Text = exception is OperationCanceledException ? "已取消" : "执行失败";
            outcome = new { error = Message(exception) };
        }
        finally { runningTools.Remove(id); }

        row.Detail += "\n\n" + Safe(JsonSerializer.Serialize(outcome, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        if (row.Detail.Length > 24000) row.Detail = row.Detail[..24000] + "\n…";
        if (client != runtime) return;
        try { await client.SendAsync("tool_result", new { callId = id, result = outcome, isError = failed }); }
        catch (Exception exception)
        {
            if (!stopRequested && client == runtime) SetStatus("无法回传工具结果。 " + Message(exception));
        }
    }

    private static string ToolLabel(string name) => name switch
    {
        "gis_project_context" => "读取当前工程",
        "gis_list_research_files" => "浏览科研目录",
        "gis_list_geodatabase" => "读取地理数据库",
        "gis_describe_dataset" => "识别数据集",
        "gis_find_tools" => "发现地理处理工具",
        "gis_describe_tool" => "读取工具参数",
        "gis_run_tool" => "运行地理处理工具",
        "gis_add_to_map" => "添加结果到地图",
        _ => name
    };

    private void Finish(CancellationTokenSource current)
    {
        if (operation != current) return;
        operation = null;
        current.Dispose();
        CanStop = false;
        stopRequested = false;
        NotifyPropertyChanged(nameof(CanStop));
        NotifyPropertyChanged(nameof(Busy));
    }

    private void Disconnected(int currentConnection)
    {
        if (currentConnection != connection) return;
        _ = EndDisconnectedAsync();
    }

    private async Task EndDisconnectedAsync()
    {
        var current = operation;
        if (current != null) current.Cancel();
        await ResetRuntimeAsync();
        await Task.WhenAll(toolTasks.ToArray());
        if (current != null) Finish(current);
        SetStatus("Pi 运行组件已断开。请检查 Node.js 和运行组件依赖后重新发送。");
    }

    private async Task ResetRuntimeAsync()
    {
        var previous = runtime;
        runtime = null;
        connection++;
        initialProject = "";
        if (previous != null) await previous.DisposeAsync();
    }

    internal void CloseRuntime()
    {
        operation?.Cancel();
        _ = ResetRuntimeAsync();
    }

    private string Safe(string text) => activeKey.Length > 0 ? text.Replace(activeKey, "••••", StringComparison.Ordinal) : text;
    private string Message(Exception exception) => Safe(exception.GetBaseException().Message);
}

public sealed class ChatEntry(string role, string text, bool isTool = false) : INotifyPropertyChanged
{
    private string content = text;
    private string detail = "";
    public string Role { get; } = role;
    public bool IsTool { get; } = isTool;
    public bool IsUser => Role == "你";

    public string Text
    {
        get => content;
        set { content = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text))); }
    }

    public string Detail
    {
        get => detail;
        set { detail = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
