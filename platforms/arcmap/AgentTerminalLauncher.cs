using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class AgentTerminalLauncher : UserControl
    {
        private readonly FlowLayoutPanel list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(16) };
        private readonly string directory;
        private readonly Action<Control, string> open;
        private readonly Func<IDictionary<string, string>> bridgeEnvironment;
        internal AgentTerminalLauncher(string directory, Action<Control, string> open, Func<IDictionary<string, string>> bridgeEnvironment)
        {
            this.directory = directory; this.open = open; this.bridgeEnvironment = bridgeEnvironment; BackColor = SystemColors.Window;
            Controls.Add(list); Resize += (_, e) => FitRows(); VisibleChanged += (_, e) => { if (Visible) Build(); }; Build();
        }
        private void Build()
        {
            foreach (Control old in list.Controls.Cast<Control>().ToArray()) old.Dispose(); list.Controls.Clear();
            Add(new Label { Text = "选择终端或智能体", Font = new Font(Font, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 9) });
            Add(new Label { Text = "工作目录：" + directory, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 12) });
            var shells = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 14) };
            var selectedShell = (string)AgentSettings.ReadPreferences()["terminal"]?["shell"] ?? "cmd";
            foreach (var name in new[] { "CMD", "PowerShell", "Git Bash", "WSL" }) {
                var id = name == "CMD" ? "cmd" : name == "PowerShell" ? "powershell" : name == "Git Bash" ? "git-bash" : "wsl";
                var button = new Button { Text = name + (id == selectedShell ? " · 默认" : ""), AutoSize = true }; button.Click += async (_, e) => await OpenShell(name); shells.Controls.Add(button);
            }
            Add(shells);
            foreach (var agent in AgentCliCatalog.Agents) {
                var path = AgentCliCatalog.Find((string)agent["id"]);
                var isDeepSeek = (string)agent["id"] == "dsh";
                var row = new Panel { Height = isDeepSeek ? 134 : 96, Margin = new Padding(0, 0, 0, 12), BackColor = SystemColors.Control };
                var label = new Label { Text = (string)agent["name"] + " · " + (path == null ? "未安装" : "已检测到"), AutoEllipsis = true, Location = new Point(12, 10), Height = 23, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                var detail = new Label { Text = path ?? (string)agent["note"] ?? "使用各自的官方账号或模型配置登录。", ForeColor = SystemColors.GrayText, AutoEllipsis = true, Location = new Point(12, 34), Height = 20, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
                var buttons = new FlowLayoutPanel { Location = new Point(8, 58), Height = 31, AutoSize = true, WrapContents = false };
                var start = new Button { Text = path == null ? "安装…" : "启动", AutoSize = true };
                start.Click += (_, e) => { if (path == null) Install(agent); else StartAgent(agent, path); };
                var choose = new Button { Text = "选择路径…", AutoSize = true }; choose.Click += (_, e) => Choose(agent);
                var help = new Button { Text = "使用说明", AutoSize = true }; help.Click += (_, e) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo((string)agent["docs"]) { UseShellExecute = true });
                buttons.Controls.Add(start); buttons.Controls.Add(choose); buttons.Controls.Add(help);
                if (isDeepSeek) { var web = new Button { Text = "打开本地页面", AutoSize = true }; web.Click += (_, e) => open(new WorkspaceBrowser(new Uri((string)agent["webUrl"])), "DeepSeek Harness"); var config = new Button { Text = "GIS连接配置…", AutoSize = true }; config.Click += (_, e) => ShowBridgeConfiguration(); var extra = new FlowLayoutPanel { Location = new Point(8, 92), Height = 32, AutoSize = true }; extra.Controls.Add(web); extra.Controls.Add(config); row.Controls.Add(extra); }
                row.Controls.Add(label); row.Controls.Add(detail); row.Controls.Add(buttons);
                row.Resize += (_, e) => { label.Width = detail.Width = Math.Max(30, row.Width - 24); }; Add(row);
            }
            var refresh = new Button { Text = "重新检测", AutoSize = true }; refresh.Click += (_, e) => Build(); Add(refresh); FitRows();
        }
        private void Add(Control control) { list.Controls.Add(control); }
        private void FitRows() { foreach (Control control in list.Controls) { control.Width = Math.Max(160, list.ClientSize.Width - list.Padding.Horizontal - 22); if (control is Label label) label.MaximumSize = new Size(control.Width, 0); } }
        private IDictionary<string, string> EnvironmentValues()
        {
            var values = AgentCliCatalog.EnvironmentForTerminal();
            if (bridgeEnvironment != null) foreach (var pair in bridgeEnvironment()) values[pair.Key] = pair.Value;
            return values;
        }
        private void PowerShell(string script, string title)
        {
            try {
                var arguments = "-NoLogo -NoExit -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                open(new EmbeddedTerminal(AgentCliCatalog.PowerShellPath(), arguments, directory, EnvironmentValues()), title);
            } catch (Exception error) { MessageBox.Show(this, error.Message, "终端", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
        private void StartAgent(JObject agent, string path)
        {
            try {
                var id = (string)agent["id"]; var values = EnvironmentValues();
                if (id == "gemini" && !PrepareGemini(values)) return;
                var bootstrap = Path.Combine(Path.GetDirectoryName(values["GIS_AGENT_MCP_ENTRY"]), "cli-bootstrap.mjs");
                var session = Path.Combine(AgentSettings.Root, "ArcMap", "terminal-sessions", Guid.NewGuid().ToString("N"));
                PowerShell("& " + AgentCliCatalog.QuotePowerShell(values["GIS_AGENT_NODE"]) + (values.TryGetValue("GIS_AGENT_USE_ENV_PROXY", out var useProxy) && useProxy == "1" ? " --use-env-proxy " : " ") + AgentCliCatalog.QuotePowerShell(bootstrap) + " --agent " + id + " --entry " + AgentCliCatalog.QuotePowerShell(path) + " --session " + AgentCliCatalog.QuotePowerShell(session), (string)agent["name"]);
            } catch (Exception error) { MessageBox.Show(this, error.Message, "启动智能体", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
        private bool PrepareGemini(IDictionary<string, string> values)
        {
            var file = Path.Combine(directory, ".gemini", "settings.json"); var settings = File.Exists(file) ? JObject.Parse(File.ReadAllText(file)) : new JObject();
            var servers = settings["mcpServers"] as JObject ?? new JObject();
            var desired = new JObject { ["command"] = values["GIS_AGENT_NODE"], ["args"] = new JArray(values["GIS_AGENT_MCP_ENTRY"]), ["env"] = new JObject { ["GIS_AGENT_PIPE"] = "${GIS_AGENT_PIPE}" }, ["timeout"] = 900000 };
            if (JToken.DeepEquals(servers["gis_agent"], desired)) return true;
            if (MessageBox.Show(this, "为Gemini CLI关联当前GIS工程，需要在以下项目设置中添加gis_agent工具连接：\n" + file + "\n\n原设置会先备份，其他服务器和配置保留。继续吗？", "关联Gemini与GIS", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(file)); if (File.Exists(file)) File.Copy(file, file + ".gis-agent-backup-" + DateTime.UtcNow.Ticks);
            servers["gis_agent"] = desired; settings["mcpServers"] = servers; AgentSettings.Save(file, settings); return true;
        }
        private void ShowBridgeConfiguration()
        {
            try { var values = EnvironmentValues(); var config = new JObject { ["serverName"] = "gis_agent", ["transport"] = "stdio", ["command"] = values["GIS_AGENT_NODE"], ["args"] = new JArray(values["GIS_AGENT_MCP_ENTRY"]), ["env"] = new JObject { ["GIS_AGENT_PIPE"] = values["GIS_AGENT_PIPE"] }, ["toolCallTimeoutMs"] = 900000 };
                using (var dialog = new Form { Text = "DeepSeek Harness · 当前GIS连接配置", ClientSize = new Size(580, 410), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false }) {
                    var note = new Label { Dock = DockStyle.Top, Height = 66, Padding = new Padding(10), Text = "在已启动的DeepSeek Harness设置中添加一个stdio MCP服务器。此配置对应当前GIS面板，关闭面板后连接失效；新开面板需要重新复制。" };
                    var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Text = config.ToString() }; var copy = new Button { Text = "复制当前配置", Dock = DockStyle.Bottom, Height = 34 }; copy.Click += (_, e) => Clipboard.SetText(config.ToString()); dialog.Controls.Add(text); dialog.Controls.Add(copy); dialog.Controls.Add(note); dialog.ShowDialog(this);
                }
            } catch (Exception error) { MessageBox.Show(this, error.Message, "GIS连接配置"); }
        }
        private void Install(JObject agent)
        {
            if (MessageBox.Show(this, "将从官方npm包安装 " + (string)agent["package"] + " 到当前用户的插件工具目录。过程可能下载依赖；登录由你在官方流程中完成。继续吗？", "安装命令行智能体", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            PowerShell("npm install --global --prefix " + AgentCliCatalog.QuotePowerShell(AgentCliCatalog.ToolsRoot) + " " + AgentCliCatalog.QuotePowerShell((string)agent["package"]), "安装 " + (string)agent["name"]);
        }
        private void Choose(JObject agent)
        {
            using (var picker = new OpenFileDialog { Filter = "命令行入口|*.exe;*.cmd;*.bat;*.ps1|所有文件|*.*", CheckFileExists = true }) {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                var prefs = AgentSettings.ReadPreferences(); var paths = prefs["agentCliPaths"] as JObject ?? new JObject(); paths[(string)agent["id"]] = picker.FileName; prefs["agentCliPaths"] = paths; AgentSettings.SavePreferences(prefs); Build();
            }
        }
        private async Task OpenShell(string name)
        {
            try {
                var id = name == "CMD" ? "cmd" : name == "PowerShell" ? "powershell" : name == "Git Bash" ? "git-bash" : "wsl";
                open(await TerminalWorkspace.CreateShell(id, directory, EnvironmentValues()), name);
            } catch (Exception error) { MessageBox.Show(this, error.Message, "终端", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
    }
}
