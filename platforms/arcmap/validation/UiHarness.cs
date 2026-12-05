using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    // Test-only entry, running our real WinForms controls in a non-activating,
    // offscreen window. This does not automate or attach to the user's ArcMap.
    internal static class UiHarness
    {
        private sealed class Surface : Form { protected override bool ShowWithoutActivation => true; }
        private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);
        private static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(target, args);
        [STAThread]
        private static void Main(string[] args)
        {
            var folder = Path.GetFullPath(args[0]); Directory.CreateDirectory(folder);
            Environment.SetEnvironmentVariable("GIS_AGENT_DATA_DIR", Path.Combine(folder, "isolated-settings"));
            // A validation failure must never open a desktop exception dialog or be counted
            // as passing after the user presses Continue in WinForms' default handler.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, error) => {
                File.WriteAllText(Path.Combine(folder, "unhandled-exception.json"), new JObject { ["passed"] = false, ["error"] = error.Exception.ToString(), ["scope"] = "own isolated UI validation process" }.ToString());
                Environment.ExitCode = 1;
            };
            AppDomain.CurrentDomain.ProcessExit += (_, error) => {
                var failed = Path.Combine(folder, "unhandled-exception.json");
                if (File.Exists(failed)) { File.Copy(failed, Path.Combine(folder, "ui-report.json"), true); Environment.ExitCode = 1; }
            };
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            var report = new JObject { ["environment"] = "offscreen native WinForms; no desktop input or ArcMap attachment", ["cases"] = new JArray() };
            try
            {
                if (args.Length > 1 && args[1] == "--scientific-charts") { report["figures"] = WorkspaceChecks.ScientificCharts(folder,args[2]); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--runtime-failure") { report["runtimeFailure"] = RecoveryProgressChecks.RuntimeFailure(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--release098") { report["checks"] = AnalysisChecks.ReleaseChecks(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--tool-definitions") { File.WriteAllText(Path.Combine(folder, "native-tools.json"), ArcMapTools.Definitions().ToString()); return; }
                if (args.Length > 1 && args[1] == "--model-catalog") { report["catalog"] = VerifyCatalog(folder, args[2]); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--historical-metrics") { using (var view = new ConversationView()) { view.BeginMessage("user"); view.AppendText("历史目录问题"); view.AppendMetrics(new JObject { ["requests"] = 0, ["precision"] = "pending" }); if (Field<FlowLayoutPanel>(view, "flow").Controls.OfType<Label>().Any(label=>label.Text.Contains("等待模型用量"))) throw new Exception("Zero-request history appears to wait for usage."); } report["historicalZeroRequestMetricsHidden"] = true; report["passed"] = true; File.WriteAllText(Path.Combine(folder,"ui-report.json"),report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--file-readers-only") { report["fileReaders"] = VerifyReaders(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--project-files-replay") { report["projectFiles"] = RecoveryProgressChecks.ProjectFilesReplay(folder, args[2], args[3]); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--paths-only") { report["paths"] = RecoveryProgressChecks.Paths(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--message-editing") { report["editing"] = RecoveryProgressChecks.MessageEditing(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--diagnose-directory") { report["discovery"] = RecoveryProgressChecks.Discover(args[2]); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--library-call") { File.WriteAllText(Path.Combine(folder, "library-call-result.json"), LibraryChecks.Call(args[2]).ToString()); return; }
                if (args.Length > 1 && args[1] == "--library-only") { report["library"] = LibraryChecks.Run(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--tasks-only") { report["tasks"] = TaskPresentationChecks.Run(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--recovery-progress") { report["progress"] = RecoveryProgressChecks.Run(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--input-scroll") { report["inputScroll"] = RecoveryProgressChecks.InputScroll(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--worker-heartbeat") { report["worker"] = RecoveryProgressChecks.WorkerHeartbeat(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--task-replay") { report["replay"] = TaskPresentationChecks.Replay(folder, args[2], args[3]); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--navigation-only") { report["navigation"] = LibraryChecks.Navigation(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--sidebar-only") { report["sidebar"] = LibraryChecks.Stability(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--read-deadline") { report["deadline"] = LibraryChecks.ReadDeadline(folder); report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return; }
                if (args.Length > 1 && args[1] == "--analysis-only") {
                    report["analysis"] = AnalysisChecks.Run(folder); report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && new[] { "--workspace-only", "--header-only", "--native-bridge", "--cli-help", "--pty-only", "--terminal-webview", "--analytics-only" }.Contains(args[1])) {
                    report["workspace"] = args[1] == "--workspace-only" ? WorkspaceChecks.Layout(folder) : args[1] == "--header-only" ? WorkspaceChecks.Header(folder) : args[1] == "--native-bridge" ? WorkspaceChecks.NativeBridge(folder) : args[1] == "--cli-help" ? WorkspaceChecks.CliHelp(folder) : args[1] == "--pty-only" ? WorkspaceChecks.Pty(folder) : args[1] == "--analytics-only" ? WorkspaceChecks.AnalyticsDashboard(folder) : WorkspaceChecks.WebTerminal(folder);
                    report["passed"] = true; File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--tool-rows-only") {
                    report["toolRows"] = VerifyToolRows(folder); report["progress"] = VerifyProgress(); report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--interaction-only") {
                    report["interaction"] = InteractionChecks.Run(folder); report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--menus-only") {
                    report["menus"] = MenuChecks.Run(folder); report["passed"] = report["menus"]?["passed"];
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--weather-live") {
                    report["weather"] = InteractionChecks.LiveWeather(); report["passed"] = report["weather"]?["passed"];
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--settings-only") {
                    report["settings"] = VerifySettings(folder); report["welcomeTasks"] = VerifyWelcomeTasks(folder); report["weatherLayout"] = VerifyWeatherLayout(folder); report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--metrics-only") {
                    report["metrics"] = VerifyMetrics(folder); report["modelSettings"] = VerifyModelSettings(folder); report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--send-scroll") {
                    report["sendScroll"] = VerifySendScroll(folder); report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--input-only") {
                    report["inputKeys"] = VerifyInputKeys(); report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                if (args.Length > 1 && args[1] == "--composer-only") {
                    report["inputKeys"] = VerifyInputKeys(); report["welcomeTasks"] = VerifyWelcomeTasks(folder); report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString()); return;
                }
                report["popupToggle"] = VerifyPopupToggle();
                if (args.Length > 1 && args[1] == "--refine-only") {
                    report["appearance"] = VerifyRefinement(folder);
                    report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString());
                    return;
                }
                if (args.Length > 1 && args[1] == "--popup-toggle-only") {
                    report["passed"] = true;
                    File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString());
                    return;
                }
                report["fileReaders"] = VerifyReaders(folder);
                report["speechLanguages"] = new JArray(SpeechInput.Languages());
                report["speech"] = System.Threading.Tasks.Task.Run(() => VerifySpeech(folder)).GetAwaiter().GetResult();
                report["defaultRuntime"] = System.Threading.Tasks.Task.Run(async () => {
                    var paths = RuntimeLocation.Resolve();
                    using (var client = new RuntimeClient()) {
                        await client.WaitUntilReady();
                        var init = await client.Request("initialize", new JObject { ["host"] = new JObject { ["application"] = "arcmap-ui-selftest" }, ["project"] = new JObject(), ["tools"] = new JArray() });
                        var skills = await client.Request("list_skills"); var mcp = await client.Request("list_mcp");
                        paths["initialize"] = init["success"]; paths["skills"] = skills["success"]; paths["mcp"] = mcp["success"]; return paths;
                    }
                }).GetAwaiter().GetResult();
                foreach (var scale in new[] { 1f, 1.25f, 1.5f }) foreach (var width in new[] { 260, 355, 480 })
                {
                    using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000),
                        ClientSize = new Size(width, 907), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
                    using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill })
                    {
                        window.Controls.Add(panel); window.Show();
                        Field<JObject>(panel, "model")["modelId"] = "qwen3:4b";
                        Call(panel, "UpdateButtons");
                        Call(panel, "OnFontChanged", EventArgs.Empty);
                        Call(panel, "OnFontChanged", EventArgs.Empty);
                        var titleFontHeight = Field<Label>(panel, "heading").Font.GetHeight();
                        if (titleFontHeight <= 0) throw new Exception("Heading font is invalid after repeated host font notifications.");
                        if (scale != 1f) panel.Font = new Font(panel.Font.FontFamily, 10 * scale);
                        Application.DoEvents(); Call(panel, "PositionWelcome"); Application.DoEvents();
                        var input = Field<TextBox>(panel, "input");
                        var before = input.Bounds; input.Text = "首字与占位文字应从同一位置开始"; var after = input.Bounds;
                        if (before != after) throw new Exception("Input moved when placeholder changed.");
                        input.Clear();
                        var suffix = width + "-font" + (int)(scale * 100);
                        Capture(panel, Path.Combine(folder, "start-" + suffix + ".png"));
                        Check(panel, "start", suffix, before, report);
                        Call(panel, "LayoutConversation", true);
                        Call(panel, "Append", "你", "请比较最近邻与双线性重采样，并检查我的栅格结果。");
                        Call(panel, "Append", "GIS Agent", "最近邻适合土地利用等分类数据；双线性适合连续数据。\n\n我会根据实际数据和你的目标选择方法。这里的文字用于界面排版检查。");
                        var view = Field<ConversationView>(panel, "transcript");
                        view.StartTool("fixture", "检查栅格结果", new JObject { ["path"] = "F:/测试目录/高程_重投影.tif" });
                        view.FinishTool("fixture", false, new JObject { ["validPixels"] = 402, ["min"] = 0, ["max"] = 399 });
                        view.BeginTurn(); view.SetTurnStatus("正在回复…");
                        if (view.Text.Contains("GIS Agent") || view.Text.Contains("你\n")) throw new Exception("Visible role prefixes remain in transcript.");
                        Call(panel, "PositionWelcome"); Application.DoEvents();
                        Capture(panel, Path.Combine(folder, "sent-" + suffix + ".png"));
                        Check(panel, "sent", suffix, before, report);
                        var linked = Field<JObject>(panel, "association");
                        linked["researchRoot"] = Path.Combine(folder, "reader-fixtures");
                        input.Text = "@results"; input.SelectionStart = input.TextLength;
                        Call(panel, "UpdateMentions");
                        var menu = Field<ListBox>(panel, "mentions");
                        if (!menu.Visible || menu.Items.Count == 0) throw new Exception("@ reference suggestions missing.");
                        Call(panel, "SelectMention");
                        if (Field<List<string>>(panel, "attachments").Count != 1) throw new Exception("@ reference was not attached.");
                        Application.DoEvents();
                        Capture(panel, Path.Combine(folder, "references-" + suffix + ".png"));
                        Check(panel, "references", suffix, input.Bounds, report);
                        view.StartTool("internal", "读取 Skill", new JObject());
                        view.FinishTool("internal", true, new JArray("failure")); // Non-object results must render safely.
                        view.FinishTurn(); view.BeginTurn();
                        Capture(panel, Path.Combine(folder, "thinking-" + suffix + ".png"));
                        var answered = false;
                        view.RequestApproval(new JObject { ["reason"] = "将在项目外写入结果，需要批准。", ["name"] = "gis_execute_tool", ["arguments"] = new JObject { ["output"] = "F:/测试/结果.tif" } }, allow => { answered = allow; return System.Threading.Tasks.Task.CompletedTask; });
                        Capture(panel, Path.Combine(folder, "approval-" + suffix + ".png"));
                        var approvalButtons = Descendants(view).OfType<Button>().Where(b => b.Text == "允许一次").ToArray();
                        approvalButtons.Last().PerformClick();
                        if (!answered) throw new Exception("Approval card did not dispatch the actual decision.");
                        view.FinishTurn();
                        window.Hide();
                    }
                }
                VerifyDialogs(folder, report);
                report["passed"] = true;
            }
            catch (Exception error) { report["passed"] = false; report["error"] = error.ToString(); Environment.ExitCode = 1; }
            File.WriteAllText(Path.Combine(folder, "ui-report.json"), report.ToString());
        }
        private static JObject VerifyMetrics(string folder)
        {
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355, 480 })
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(width, 907), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                window.Controls.Add(panel); window.Show(); if (scale != 1) panel.Font = new Font(panel.Font.FontFamily, 10 * scale);
                Call(panel, "LayoutConversation", true); Call(panel, "Append", "你", "你好，请介绍一下自己。");
                var view = Field<ConversationView>(panel, "transcript"); view.BeginTurn();
                var flow = Field<FlowLayoutPanel>(view, "flow");
                view.AppendMetrics(new JObject { ["requests"] = 0, ["precision"] = "pending", ["phase"] = "streaming" });
                if (flow.Controls.OfType<Label>().Any(label => label.Text.Contains("等待模型用量"))) throw new Exception("Restored zero-request history still appears to wait for model usage.");
                view.SetCompacting(); Application.DoEvents();
                var compacting = flow.Controls.OfType<Label>().Single(label => label.Text == "正在压缩上下文 · 可能需要几分钟");
                var needed = TextRenderer.MeasureText(compacting.Text, compacting.Font, new Size(compacting.Width - compacting.Padding.Horizontal, 10000), TextFormatFlags.WordBreak).Height;
                if (compacting.Height < needed || compacting.Padding.Left < 20 || compacting.ForeColor != SystemColors.GrayText) throw new Exception("Compaction feedback has clipped text, no icon space, or the wrong color.");
                var suffix = width + "-font" + (int)(scale * 100); Capture(panel, Path.Combine(folder, "compacting-" + suffix + ".png"));
                view.SetTurnStatus("正在思考…");
                if (compacting.Text != "正在思考…" || compacting.Padding.Left != 0) throw new Exception("Compaction row did not return to normal thinking.");
                view.SetTurnStatus("正在回复…"); view.AppendText("我是GIS智能体助手，可以聊天、处理文件和执行GIS任务。");
                var local = new JObject { ["local"] = true, ["precision"] = "reported", ["tokensPerSecond"] = 34.6, ["outputTokens"] = 1024, ["inputComplete"] = true };
                view.SetMetrics(local); view.FinishTurn();
                if (flow.Controls.Contains(compacting) || view.Text.Contains("正在压缩")) throw new Exception("Compaction feedback persisted as a chat message.");
                var saved = flow.Controls.OfType<Label>().Single(label => label.Text.Contains("tokens/s")); var original = saved.Text;
                Call(panel, "Append", "你", "请整理目录中的资料。"); view.BeginTurn(); view.SetTurnStatus("正在回复…"); view.AppendText("已读取目录，将按你的要求整理资料。");
                var live = new JObject { ["local"] = false, ["precision"] = "estimated", ["inputComplete"] = false, ["outputTokens"] = 17, ["totalTokens"] = 17 };
                view.SetMetrics(live);
                if (!flow.Controls.OfType<Label>().Any(label => label.Text.Contains("约17") && label.Text.Contains("待返回"))) throw new Exception("Live estimated usage was presented as exact.");
                var final = new JObject { ["local"] = false, ["precision"] = "reported", ["inputComplete"] = true, ["inputTokens"] = 2048, ["outputTokens"] = 176, ["totalTokens"] = 2224,
                    ["cost"] = new JObject { ["input"] = 0.0041, ["output"] = 0.0018, ["cacheRead"] = 0.0, ["cacheWrite"] = 0.0, ["total"] = 0.0059, ["currency"] = "$", ["source"] = "catalog" } };
                view.SetMetrics(final); view.FinishTurn();
                Application.DoEvents();
                if (saved.Text != original) throw new Exception("New turn overwrote previous turn metrics.");
                var labels = flow.Controls.OfType<Label>().Where(label => label.Text.Contains("tokens")).ToArray();
                if (labels.Length != 2 || labels.Any(label => label.Text.Contains("约")) || !labels.Last().Text.Contains("费用 $0.0059"))
                    throw new Exception("Final per-turn metrics or cost display failed verification: " + labels.LastOrDefault()?.Text);
                foreach (var label in labels) {
                    var measured = TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width, 10000), TextFormatFlags.WordBreak).Height;
                    if (label.Height < measured || label.Width > flow.ClientSize.Width) throw new Exception("Usage text was clipped.");
                }
                var tail = flow.PointToClient(labels.Last().PointToScreen(Point.Empty));
                if (tail.Y < 0 || tail.Y + labels.Last().Height > flow.ClientSize.Height) throw new Exception("Latest usage was left below the visible conversation while following the reply. " +
                    $"scale={scale} width={width} tail={tail} labelH={labels.Last().Height} client={flow.ClientSize} disp={flow.DisplayRectangle} vScroll={flow.VerticalScroll.Value}/{flow.VerticalScroll.Maximum} lc={flow.VerticalScroll.LargeChange} vis={flow.VerticalScroll.Visible}");
                Capture(panel, Path.Combine(folder, "metrics-" + suffix + ".png"));
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["actualDpi"] = panel.DeviceDpi, ["local"] = original, ["cloud"] = labels.Last().Text, ["retainedPerTurn"] = true, ["compactionTransitions"] = true });
                window.Hide();
            }
            return new JObject { ["passed"] = true, ["cases"] = cases, ["environment"] = "offscreen native WinForms with synthetic telemetry, no live desktop capture" };
        }
        private static JObject VerifySendScroll(string folder)
        {
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355 })
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(width, 907), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                window.Controls.Add(panel); window.Show(); if (scale != 1) panel.Font = new Font(panel.Font.FontFamily, 10 * scale);
                Call(panel, "LayoutConversation", true);
                var view = Field<ConversationView>(panel, "transcript");
                var flow = Field<FlowLayoutPanel>(view, "flow");
                for (var i = 1; i <= 10; i++) {
                    Call(panel, "Append", "你", "第 " + i + " 轮问题：请检查当前工程图层与坐标系。");
                    view.BeginTurn();
                    Call(panel, "Append", "GIS Agent", "第 " + i + " 轮回复：已检查当前图层，坐标系为 WGS 1984，用于填充对话高度以便验证滚动行为。");
                    view.FinishTurn();
                }
                Application.DoEvents();
                if (!flow.VerticalScroll.Visible || flow.VerticalScroll.Maximum <= flow.ClientSize.Height) throw new Exception("Conversation did not overflow vertically for scroll verification.");
                flow.AutoScrollPosition = new Point(0, 0);
                Application.DoEvents();
                if (flow.VerticalScroll.Value != 0) throw new Exception("Failed to scroll back to top before sending a new prompt.");
                Call(panel, "Append", "你", "用户新发送的问题：请导出重庆市中心九区边界");
                view.BeginTurn();
                view.ScrollToBottom();
                Application.DoEvents();
                var userCard = flow.Controls.Cast<Control>().Last(control => control.GetType().Name == "MessageCard");
                var userPos = flow.PointToClient(userCard.PointToScreen(Point.Empty));
                var statusLabel = Field<Control>(view, "turnStatus");
                var statusPos = flow.PointToClient(statusLabel.PointToScreen(Point.Empty));
                if (flow.VerticalScroll.Value <= 0 || userPos.Y < 0 || userPos.Y + userCard.Height > flow.ClientSize.Height || statusPos.Y + statusLabel.Height > flow.ClientSize.Height)
                    throw new Exception("Sending a new message after scrolling up did not jump to the latest conversation turn. " +
                        $"scale={scale} width={width} vScroll={flow.VerticalScroll.Value}/{flow.VerticalScroll.Maximum} lc={flow.VerticalScroll.LargeChange} client={flow.ClientSize} disp={flow.DisplayRectangle} userPos={userPos} userH={userCard.Height} statusPos={statusPos} statusH={statusLabel.Height}");
                view.SetTurnStatus("正在回复…");
                view.AppendText("已确认九区记录，正在准备导出。");
                view.SetMetrics(new JObject { ["local"] = false, ["precision"] = "reported", ["inputComplete"] = true, ["inputTokens"] = 512, ["outputTokens"] = 64, ["totalTokens"] = 576 });
                view.FinishTurn();
                Application.DoEvents();
                var latestLabel = flow.Controls.OfType<Label>().Last(label => label.Text.Contains("tokens"));
                var latestPos = flow.PointToClient(latestLabel.PointToScreen(Point.Empty));
                if (latestPos.Y < 0 || latestPos.Y + latestLabel.Height > flow.ClientSize.Height)
                    throw new Exception("Reply and usage after jumping to bottom did not remain visible.");
                var suffix = width + "-font" + (int)(scale * 100);
                Capture(panel, Path.Combine(folder, "send-scroll-" + suffix + ".png"));
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["actualDpi"] = panel.DeviceDpi, ["scrolledValue"] = flow.VerticalScroll.Value, ["passed"] = true });
                window.Hide();
            }
            return new JObject { ["passed"] = true, ["cases"] = cases, ["environment"] = "offscreen native WinForms; no desktop input or ArcMap attachment" };
        }
        private static JObject VerifyCatalog(string folder, string catalogPath)
        {
            var returned = JObject.Parse(File.ReadAllText(catalogPath))["models"] as JArray ?? throw new Exception("Actual catalog is missing.");
            var expected = returned.OfType<JObject>().Select(item=>(string)item["id"]).Distinct(StringComparer.Ordinal).OrderBy(id=>id,StringComparer.OrdinalIgnoreCase).ToArray();
            if (expected.Length < 2) throw new Exception("Catalog verification needs at least two actual service IDs.");
            var cases = new JArray();
            foreach (var scale in new[] {1f,1.5f}) foreach (var width in new[] {440,510}) {
                var current = new JObject { ["profileId"]="same-connection", ["profileName"]="第三方中转 · "+expected[0], ["modelId"]=expected[0], ["provider"]="fixture", ["serviceType"]="relay", ["baseUrl"]="https://example.invalid/v1", ["api"]="openai-responses", ["apiKey"]="fixture-only", ["headers"]=new JObject { ["x-test"]="literal" }, ["toolTest"]="passed" };
                var calls=0;
                using (var dialog = new AvailableModelsDialog(current,()=>{calls++;return System.Threading.Tasks.Task.FromResult((JArray)returned.DeepClone());})) {
                    dialog.StartPosition=FormStartPosition.Manual;dialog.Location=new Point(-20000,-20000);dialog.ClientSize=new Size(width,430);if(scale!=1)dialog.Font=new Font(dialog.Font.FontFamily,dialog.Font.Size*scale);dialog.Show();Application.DoEvents();
                    var list=Field<ListBox>(dialog,"models");var search=Field<TextBox>(dialog,"search");
                    if(!list.Items.Cast<string>().SequenceEqual(expected))throw new Exception("Model selector did not display the actual IDs.");
                    search.Text=expected[1];Application.DoEvents();list.SelectedItem=expected[1];var selected=dialog.Value;
                    if((string)selected["modelId"]!=expected[1]||(string)selected["profileId"]!="same-connection"||(string)selected["apiKey"]!="fixture-only"||(string)selected["headers"]?["x-test"]!="literal"||(string)selected["toolTest"]!="untested")throw new Exception("Model switch lost connection/auth/header identity or reused old validation.");
                    if(((string)selected["profileName"]).Contains(expected[0]))throw new Exception("Model alias retained the old model ID.");
                    search.Clear();dialog.LoadModels().GetAwaiter().GetResult();if(calls!=2)throw new Exception("Refresh did not ask the loader again.");Application.DoEvents();
                    foreach(var button in Descendants(dialog).OfType<Button>().Where(button=>button.Visible)) { var point=button.Parent.PointToClient(button.PointToScreen(Point.Empty));if(!button.Parent.ClientRectangle.Contains(new Rectangle(point,button.Size)))throw new Exception("Model selector button is clipped."); }
                    using(var bitmap=new Bitmap(dialog.Width,dialog.Height)){dialog.DrawToBitmap(bitmap,dialog.ClientRectangle);bitmap.Save(Path.Combine(folder,"models-"+width+"-"+(int)(scale*100)+".png"));}
                    cases.Add(new JObject { ["width"]=width,["fontScale"]=scale,["actualIds"]=expected.Length,["searchAndSelection"]=true,["connectionAndHeadersPreserved"]=true,["refreshCalledLoader"]=true });dialog.Close();
                }
            }
            var pending=new System.Threading.Tasks.TaskCompletionSource<JArray>();
            using(var late=new AvailableModelsDialog(new JObject { ["modelId"]=expected[0] },()=>pending.Task)){late.StartPosition=FormStartPosition.Manual;late.Location=new Point(-20000,-20000);late.Show();late.Close();pending.SetResult(returned);for(var i=0;i<5;i++){Application.DoEvents();System.Threading.Thread.Sleep(5);}}
            return new JObject { ["passed"]=true,["cases"]=cases,["lateResponseAfterCloseIgnored"]=true,["scope"]="Actual service IDs replayed in offscreen native selector. Credentials are fixtures; no user model is changed by the UI test." };
        }
        private static JArray VerifyModelSettings(string folder)
        {
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.25f, 1.5f })
            using (var form = new ModelDialog(new JObject { ["serviceType"] = "local", ["localEngine"] = "ollama", ["provider"] = "ollama", ["api"] = "ollama-chat", ["modelId"] = "qwen3:4b", ["baseUrl"] = "http://127.0.0.1:38146/v1", ["thinking"] = "none" })) {
                form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-20000, -20000); form.ShowInTaskbar = false;
                if (scale != 1) form.Font = new Font(form.Font.FontFamily, form.Font.Size * scale);
                form.Show(); Application.DoEvents();
                var link = Descendants(form).OfType<LinkLabel>().Single(label => label.Text.Contains("高级设置"));
                Call(link, "OnLinkClicked", new LinkLabelLinkClickedEventArgs(link.Links[0])); Application.DoEvents();
                var advanced = Field<Panel>(form, "advanced");
                foreach (var name in new[] { "protocol", "provider", "context", "tokens", "thinking", "imageInput", "currency", "costInput", "costOutput", "costCacheRead" }) {
                    var control = Field<Control>(form, name);
                    var point = advanced.PointToClient(control.PointToScreen(Point.Empty));
                    if (!advanced.ClientRectangle.Contains(new Rectangle(point, control.Size))) throw new Exception("Advanced model control is clipped: " + name);
                }
                Field<ComboBox>(form, "currency").SelectedIndex = 1;
                Field<NumericUpDown>(form, "costInput").Value = 2.5m;
                Field<NumericUpDown>(form, "costOutput").Value = 10m;
                Field<NumericUpDown>(form, "costCacheRead").Value = 0.25m;
                if ((string)form.Value["cost"]?["currency"] != "¥" || (double?)form.Value["cost"]?["input"] != 2.5) throw new Exception("Custom model cost was not saved.");
                using (var priced = new ModelDialog(form.Value)) if ((string)priced.Value["cost"]?["currency"] != "¥" || (double?)priced.Value["cost"]?["output"] != 10) throw new Exception("Custom model cost did not survive reopening.");
                if ((string)form.Value["thinking"] != "none" || (string)form.Value["api"] != "ollama-chat") throw new Exception("Native Ollama or thinking selection was lost.");
                Field<ComboBox>(form, "thinking").SelectedIndex = 0;
                if ((string)form.Value["thinking"] != "auto") throw new Exception("Model-default thinking setting was not preserved.");
                var images = Field<ComboBox>(form, "imageInput"); images.SelectedIndex = 1;
                if ((bool?)form.Value["supportsImages"] != true) throw new Exception("Image input capability was not saved.");
                using (var restored = new ModelDialog(form.Value)) if ((bool?)restored.Value["supportsImages"] != true) throw new Exception("Image input capability did not survive reopening.");
                images.SelectedIndex = 2; if ((bool?)form.Value["supportsImages"] != false) throw new Exception("Text-only mode was not saved.");
                images.SelectedIndex = 0; if (form.Value["supportsImages"].Type != JTokenType.Null) throw new Exception("Automatic image capabilities did not round-trip.");
                Capture(form, Path.Combine(folder, "model-advanced-font" + (int)(scale * 100) + ".png"));
                cases.Add(new JObject { ["fontScale"] = scale, ["actualDpi"] = form.DeviceDpi, ["nativeProtocol"] = true, ["thinkingRoundTrip"] = true, ["imageInputRoundTrip"] = true }); form.Hide();
            }
            return cases;
        }
        private static JArray VerifySettings(string folder)
        {
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.25f, 1.5f }) {
                var visited = new List<string>(); var model = new JObject { ["modelId"] = "qwen3:4b", ["contextWindow"] = 32768, ["maxTokens"] = 4096 };
                using (var form = new SettingsDialog(new JObject { ["showUsage"] = true, ["speechLanguage"] = "" }, "assist", () => model,
                    (owner, destination) => { if (!(owner is SettingsDialog)) throw new Exception("Settings navigation lost its modal owner."); visited.Add(destination); return System.Threading.Tasks.Task.CompletedTask; },
                    shellDiscovery: () => System.Threading.Tasks.Task.FromResult(new JArray(new JObject { ["id"] = "powershell", ["available"] = true, ["path"] = "fixture-powershell.exe" })))) {
                    form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-20000, -20000); form.ShowInTaskbar = false;
                    if (scale != 1) form.Font = new Font(form.Font.FontFamily, form.Font.Size * scale);
                    form.Show(); Application.DoEvents();
                    if (form.PermissionMode != "assist" || !(bool)form.Value["showUsage"]) throw new Exception("Settings failed to load actual preferences.");
                    var networkMode = Field<ComboBox>(form, "networkMode"); var proxyAddress = Field<TextBox>(form, "networkProxy");
                    networkMode.SelectedIndex = 2; proxyAddress.Text = "http://127.0.0.1:12345";
                    var previousPreferences = AgentSettings.ReadPreferences();
                    try {
                        AgentSettings.SavePreferences(new JObject { ["network"] = form.Value["network"].DeepClone() });
                        var start = new System.Diagnostics.ProcessStartInfo((string)RuntimeLocation.Resolve()["node"], "test-entry.mjs"); NetworkSettings.Configure(start);
                        if (!start.Arguments.StartsWith("--use-env-proxy ") || !start.EnvironmentVariables["NO_PROXY"].Contains("127.0.0.1")) throw new Exception("Configured proxy does not affect Node fetch or fails to bypass local models.");
                    } finally { AgentSettings.SavePreferences(previousPreferences); }
                    networkMode.SelectedIndex = 0;
                    Field<ComboBox>(form, "permission").SelectedIndex = 2; Field<CheckBox>(form, "usage").Checked = false;
                    if (form.PermissionMode != "full" || (bool)form.Value["showUsage"]) throw new Exception("Settings value is static.");
                    var menu = Field<ListBox>(form, "categories"); var pages = Field<List<Panel>>(form, "pages");
                    if (menu.Items.Count != 5) throw new Exception("Settings did not keep exactly five common categories.");
                    if (!(bool)form.Value["showContextUsage"] || (string)form.Value["followUpBehavior"] != "steer") throw new Exception("Context/follow-up settings are missing.");
                    Field<CheckBox>(form, "contextUsage").Checked = false; Field<ComboBox>(form, "followUp").SelectedIndex = 0;
                    if ((bool)form.Value["showContextUsage"] || (string)form.Value["followUpBehavior"] != "followUp") throw new Exception("Context/follow-up settings did not change.");
                    for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++) {
                        menu.SelectedIndex = pageIndex; var page = pages[pageIndex]; Application.DoEvents();
                        foreach (var button in Field<List<Button>>(form, "navigation").Where(button => button.Visible)) button.PerformClick();
                        foreach (var control in Descendants(page).Where(control => control.Visible && (control is ComboBox || control is CheckBox || control is Button))) {
                            page.ScrollControlIntoView(control); Application.DoEvents();
                            var visiblePage = control.PointToScreen(Point.Empty); var pageArea = new Rectangle(page.PointToScreen(Point.Empty), page.ClientSize);
                            if (!pageArea.Contains(new Rectangle(visiblePage, control.Size))) throw new Exception("A settings input is clipped: " + control.Text);
                        }
                        page.AutoScrollPosition = Point.Empty; Application.DoEvents();
                        Capture(form, Path.Combine(folder, "settings-" + pageIndex + "-font" + (int)(scale * 100) + ".png"));
                    }
                    if (!visited.OrderBy(value => value).SequenceEqual(new[] { "extensions", "model", "models", "terminal", "weather" })) throw new Exception("Settings navigation is disconnected.");
                    if (Field<ComboBox>(form, "terminalShell").Items.Count != 4) throw new Exception("Missing public terminal choices.");
                    Field<ComboBox>(form, "terminalShell").SelectedIndex = 1;
                    if ((string)form.Value["terminal"]?["shell"] != "cmd") throw new Exception("Terminal preference is static.");
                    AgentSettings.SavePreferences(form.Value); var restored = AgentSettings.ReadPreferences();
                    if ((bool)restored["showUsage"] || (string)restored["speechLanguage"] != (string)form.Value["speechLanguage"]) throw new Exception("Preferences were not saved.");
                    cases.Add(new JObject { ["fontScale"] = scale, ["actualDpi"] = form.DeviceDpi, ["navigation"] = new JArray(visited), ["preferencesRoundTrip"] = true });
                    form.Hide();
                }
            }
            using (var view = new ConversationView()) using (var window = new Surface { Location = new Point(-20000, -20000), StartPosition = FormStartPosition.Manual, ShowInTaskbar = false }) {
                window.Controls.Add(view); view.Dock = DockStyle.Fill; window.Show();
                view.BeginTurn(); view.SetMetrics(new JObject { ["local"] = true, ["precision"] = "reported", ["outputTokens"] = 10, ["tokensPerSecond"] = 12.5 });
                view.MetricsVisible = false;
                var rows = Descendants(view).OfType<Label>().Where(label => (string)label.Tag == "metrics").ToArray();
                if (rows.Any(label => label.Visible)) throw new Exception("Usage display switch did not hide live labels.");
                view.MetricsVisible = true; if (rows.Any(label => !label.Visible)) throw new Exception("Usage display switch lost saved labels."); window.Hide();
            }
            AgentSettings.SavePreferences(new JObject());
            return cases;
        }
        private static JArray VerifyWeatherLayout(string folder)
        {
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355, 480 })
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(width, 907), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                window.Controls.Add(panel); window.Show(); if (scale != 1) panel.Font = new Font(panel.Font.FontFamily, 10 * scale);
                var banner = Field<WeatherBanner>(panel, "weatherBanner");
                banner.SetValidationData(new JObject { ["city"] = new JObject { ["name"] = "示例城市" }, ["weather"] = new JObject { ["current"] = new JObject { ["temperature_2m"] = 22, ["relative_humidity_2m"] = 63, ["weather_code"] = 2 } }, ["air"] = new JObject { ["current"] = new JObject { ["us_aqi"] = 42 } } });
                Call(panel, "PositionWelcome"); Application.DoEvents();
                var group = Field<Panel>(panel, "welcomeGroup"); var welcome = Field<Panel>(panel, "welcome"); var heading = Field<Label>(panel, "heading");
                if (!welcome.ClientRectangle.Contains(group.Bounds) || banner.Bottom > heading.Top) throw new Exception("Weather information overlaps the title or extends outside the panel.");
                foreach (Control control in banner.Controls) if (control.Visible && !banner.ClientRectangle.Contains(control.Bounds)) throw new Exception("A weather component is clipped.");
                Capture(panel, Path.Combine(folder, "weather-start-" + width + "-font" + (int)(scale * 100) + ".png"));
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["actualDpi"] = panel.DeviceDpi, ["weatherBounds"] = banner.Bounds.ToString(), ["scope"] = "synthetic weather for offscreen geometry only; live API evidence is separate" }); window.Hide();
            }
            return cases;
        }
        private static JObject VerifyInputKeys()
        {
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(355, 907), ShowInTaskbar = false })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                window.Controls.Add(panel); window.Show();
                var input = Field<CueTextBox>(panel, "input");
                Action<Keys, bool> verify = (keys, suppress) => {
                    var key = new KeyEventArgs(keys); Call(input, "OnKeyDown", key);
                    if (key.SuppressKeyPress != suppress) throw new Exception("Unexpected send/newline key routing: " + keys);
                };
                // Empty input exercises the actual panel handler without a model request.
                verify(Keys.Enter, true); verify(Keys.Enter | Keys.Control, true);
                verify(Keys.Enter | Keys.Shift, false); verify(Keys.Enter | Keys.Alt, false);
                var start = Message.Create(input.Handle, 0x010D, IntPtr.Zero, IntPtr.Zero); Call(input, "WndProc", start);
                if (!input.IsImeComposing) throw new Exception("IME composition was not tracked.");
                verify(Keys.Enter, false);
                var end = Message.Create(input.Handle, 0x010E, IntPtr.Zero, IntPtr.Zero); Call(input, "WndProc", end);
                if (input.IsImeComposing) throw new Exception("IME composition did not finish.");
                verify(Keys.Enter, true);
                Call(panel, "SetBusy", true, null); verify(Keys.Enter, true); Call(panel, "SetBusy", false, null);
                window.Hide();
                return new JObject { ["passed"] = true, ["enterSend"] = true, ["shiftEnterNewline"] = true, ["ctrlEnterCompatible"] = true,
                    ["imeConfirmNotSent"] = true, ["scope"] = "actual panel key handler with empty input and native IME composition messages; no real IME candidate selection or model request" };
            }
        }
        private static JArray VerifyToolRows(string folder)
        {
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355, 480 })
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(width, 250), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
            using (var view = new ConversationView { Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10 * scale) }) {
                window.ClientSize = new Size(width, 650); window.Controls.Add(view); window.Show(); view.BeginTurn();
                var path = Path.Combine(folder, "project-fixture", "分析结果");
                view.StartTool("folder", "创建文件夹", new JObject { ["path"] = path }); view.SetToolStatus("folder", "执行中"); Application.DoEvents();
                var flow = Field<FlowLayoutPanel>(view, "flow"); var row = flow.Controls.Cast<Control>().Single(control => control.GetType().Name == "ToolActivityRow");
                var label = Descendants(row).OfType<Label>().Single();
                if (!label.Text.Contains("正在运行") || label.ForeColor != SystemColors.GrayText || label.Left < 20) throw new Exception("Tool activity is not a lightweight gray icon/text row.");
                if (Descendants(row).Any(control => control is TextBox || control is LinkLabel || control is Button)) throw new Exception("Raw parameter/details controls remain in the activity row.");
                if (row.Height > view.Font.Height + 18) throw new Exception("Tool row reserves space for a parameter panel.");
                var suffix = width + "-font" + (int)(scale * 100); Capture(view, Path.Combine(folder, "running-" + suffix + ".png"));
                view.FinishTool("folder", false, new JObject { ["path"] = path, ["created"] = true, ["isDirectory"] = true }); Application.DoEvents();
                Call(label, "OnClick", EventArgs.Empty); Application.DoEvents();
                if (label.Text.Contains("已完成") || Descendants(row).Any(control => control is TextBox)) throw new Exception("A standalone completed label or raw parameters remain in the process row.");
                view.BeginMessage("GIS Agent"); view.AppendText("1️⃣ 已创建分析结果目录。\n\n2️⃣ 请检查本次结果。\n\n☑️ **核对来源**\n[https://example.org/guide](https://example.org/guide)\n\n```text\n{\"code_sample\": true}\n```"); view.FinishTurn(); Application.DoEvents();
                var text = Descendants(view).OfType<RichTextBox>().Single();
                if (text.Text.Contains("\u20e3") || text.Text.Contains("\uFE0F") || text.Text.Contains("**") || text.Text.Split(new[] { "https://example.org/guide" }, StringSplitOptions.None).Length != 2) throw new Exception("Reply list/link markup was duplicated or rendered as combining emoji.");
                var first = text.GetPositionFromCharIndex(0); var last = text.GetPositionFromCharIndex(text.TextLength - 1);
                if (last.Y - first.Y + text.Font.Height > text.Height) throw new Exception("Native reply text exceeds its measured height.");
                Capture(view, Path.Combine(folder, "done-" + suffix + ".png"));
                view.StartTool("quality", "验证栅格", new JObject());
                var qualityRow = flow.Controls.Cast<Control>().Last(control => control.GetType().Name == "ToolActivityRow");
                var qualityLabel = Descendants(qualityRow).OfType<Label>().Single();
                view.FinishTool("quality", false, new JObject { ["validationStatus"] = "failed" });
                if (!qualityLabel.Text.Contains("验证未通过")) throw new Exception("A failed validation was shown as a completed tool.");
                view.FinishTool("quality", false, new JObject { ["validationStatus"] = "review_required" });
                if (!qualityLabel.Text.Contains("待核对")) throw new Exception("An unsupported/review result was shown as verified.");
                view.FinishTool("quality", false, new JObject { ["validation"] = new JObject { ["status"] = "passed", ["details"] = new JObject { ["bands"] = new JArray(new JObject { ["validPixels"] = 407, ["invalidPixels"] = 11 }) } } });
                Application.DoEvents();
                if (!qualityLabel.Text.Contains("有效407") || !qualityLabel.Text.Contains("无效11") || qualityRow.Height > view.Font.Height + 18) throw new Exception("Actual pixel counts were lost or the compact row expanded.");
                Capture(view, Path.Combine(folder, "quality-" + suffix + ".png"));
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["actualDpi"] = view.DeviceDpi, ["rowHeight"] = row.Height, ["text"] = label.Text, ["rawParameterControls"] = 0, ["clickDoesNotExpand"] = true }); window.Hide();
            }
            return cases;
        }

        private static JArray VerifyProgress()
        {
            using (var window = new Surface { Location = new Point(-20000, -20000), StartPosition = FormStartPosition.Manual, ClientSize = new Size(355, 650), ShowInTaskbar = false })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                window.Controls.Add(panel); window.Show(); Call(panel, "LayoutConversation", true);
                typeof(AgentPanel).GetField("runId", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(panel, "progress-fixture");
                var view = Field<ConversationView>(panel, "transcript"); var states = new JArray();
                Action<JObject> deliver = message => { message["runId"] = "progress-fixture"; Call(panel, "OnRuntimeEvent", null, message); Application.DoEvents(); };
                deliver(new JObject { ["event"] = "run_start" });
                if (Field<Label>(view, "turnStatus").Text != "正在思考…") throw new Exception("A new turn did not begin with thinking.");
                foreach (var name in new[] { "ls", "mkdir", "web_search" }) {
                    deliver(new JObject { ["event"] = "tool_start", ["callId"] = name, ["name"] = name, ["arguments"] = new JObject() });
                    deliver(new JObject { ["event"] = "tool_authorized", ["callId"] = name, ["name"] = name });
                    var state = Field<Label>(view, "turnStatus").Text; states.Add(state);
                    if (state == "正在思考…" || !state.StartsWith("正在")) throw new Exception("Real tool execution did not update progress.");
                    deliver(new JObject { ["event"] = "tool_end", ["callId"] = name, ["name"] = name, ["isError"] = false, ["result"] = new JObject() });
                    if (Field<Label>(view, "turnStatus").Text != "正在整理结果与后续步骤…") throw new Exception("Tool completion reverted to an uninformative thinking state.");
                }
                if (states.Distinct().Count() != 3) throw new Exception("Different actions display the same progress.");
                deliver(new JObject { ["event"] = "message_delta", ["text"] = "已创建分析结果目录。" });
                if (Field<Label>(view, "turnStatus").Text != "正在回复…") throw new Exception("Reply output did not update progress.");
                deliver(new JObject { ["event"] = "run_end", ["success"] = true, ["session"] = new JObject() });
                if (Field<Label>(view, "turnStatus") != null) throw new Exception("Progress remained after the task settled.");
                window.Hide(); return states;
            }
        }

        private static JObject VerifyWelcomeTasks(string folder)
        {
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355, 480 })
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(width, 907), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                window.Controls.Add(panel); window.Show(); if (scale != 1) panel.Font = new Font(panel.Font.FontFamily, 10 * scale);
                Field<JObject>(panel, "model")["modelId"] = "qwen3:4b"; Call(panel, "UpdateButtons"); Call(panel, "PositionWelcome"); Application.DoEvents();
                var tasks = Field<TaskSuggestions>(panel, "taskSuggestions"); var buttons = tasks.Controls.OfType<Button>().ToArray();
                if (buttons.Length != 4 || !tasks.Visible) throw new Exception("Start tasks are missing.");
                foreach (var button in buttons) {
                    if (!tasks.ClientRectangle.Contains(button.Bounds)) throw new Exception("Starter task is clipped: " + button.Text);
                    if (TextRenderer.MeasureText(button.Text, button.Font).Width + 20 > button.Width) throw new Exception("Starter task text was truncated: " + button.Text);
                    if (buttons.Any(other => other != button && other.Bounds.IntersectsWith(button.Bounds))) throw new Exception("Starter tasks overlap.");
                }
                var group = Field<Panel>(panel, "welcomeGroup"); var welcome = Field<Panel>(panel, "welcome");
                if (!welcome.ClientRectangle.Contains(group.Bounds)) throw new Exception("Welcome group extends beyond available panel.");
                var model = Field<Button>(panel, "modelButton");
                if (model.Width > TextRenderer.MeasureText(model.Text, model.Font).Width + 16) throw new Exception("Model button is stretched beyond content.");
                var header = panel.Controls["ChatHeader"];
                var headerButtons = new[] { "newTask", "moreButton", "exportButton", "artifactsButton", "workspaceButton" }.Select(name => Field<Button>(panel, name)).ToArray();
                var headerBounds = headerButtons.Select(button => new Rectangle(header.PointToClient(button.PointToScreen(Point.Empty)), button.Size)).ToArray();
                if (headerBounds.Any(bounds => !header.ClientRectangle.Contains(bounds)) || headerBounds.Any(bounds => headerBounds.Any(other => other != bounds && other.IntersectsWith(bounds)))) throw new Exception("Header controls are clipped or overlap.");
                var settings = Field<SettingsButton>(panel, "settingsButton"); if (!Field<AgentSidebar>(panel, "sidebar").Contains(settings) || !settings.Parent.ClientRectangle.Contains(settings.Bounds)) throw new Exception("Settings is not aligned in the lower-left sidebar.");
                var suffix = width + "-font" + (int)(scale * 100); Capture(panel, Path.Combine(folder, "start-" + suffix + ".png"));
                var input = Field<TextBox>(panel, "input"); buttons[0].PerformClick();
                if (!input.Text.Contains("重投影") || Field<bool>(panel, "busy") || Field<Panel>(panel, "footer").Visible) throw new Exception("Selecting a starter did not fill the draft without execution.");
                Call(panel, "LayoutConversation", true);
                if (tasks.Visible) throw new Exception("Start tasks remained visible during conversation.");
                var commands = Field<Panel>(panel, "commands");
                var controls = new[] { "attachButton", "permissionButton", "modelButton", "contextUsageBadge", "microphone", "send" }.Select(name => Field<Control>(panel, name)).ToArray();
                if (controls.Any(button => !commands.ClientRectangle.Contains(button.Bounds))) throw new Exception("Composer buttons are clipped.");
                if (controls.Any(button => controls.Any(other => other != button && other.Bounds.IntersectsWith(button.Bounds)))) throw new Exception("Composer buttons overlap.");
                var usage = Field<Control>(panel, "contextUsageBadge"); var mic = Field<Control>(panel, "microphone");
                if (usage.Parent != commands || mic.Left - usage.Right != 2 || usage.Top != mic.Top || usage.Height != mic.Height)
                    throw new Exception("Context usage is not aligned immediately left of voice input.");
                Capture(panel, Path.Combine(folder, "sent-" + suffix + ".png"));
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["actualDpi"] = panel.DeviceDpi, ["tasks"] = new JArray(buttons.Select(button => button.Bounds.ToString())), ["modelWidth"] = model.Width, ["draftOnly"] = true, ["hiddenAfterSend"] = true });
                window.Hide();
            }
            return new JObject { ["passed"] = true, ["cases"] = cases };
        }
        private static JObject VerifyPopupToggle()
        {
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000),
                ClientSize = new Size(250, 70), ShowInTaskbar = false })
            using (var anchor = new Button { Text = "项目", Bounds = new Rectangle(8, 8, 100, 30) })
            using (var menu = new ContextMenuStrip()) {
                window.Controls.Add(anchor); window.Show();
                var position = anchor.PointToScreen(new Point(15, 15)); var opens = 0;
                using (var toggle = new PopupAnchorToggle(menu, anchor, () => position)) {
                    anchor.Click += (_, e) => { if (!toggle.CloseIfOpen()) opens++; };
                    Action<ToolStripDropDownCloseReason> close = reason => typeof(ToolStripDropDown)
                        .GetMethod("OnClosing", BindingFlags.NonPublic | BindingFlags.Instance)
                        .Invoke(menu, new object[] { new ToolStripDropDownClosingEventArgs(reason) });
                    Action down = () => Call(anchor, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 15, 15, 0));
                    Action up = () => { Call(anchor, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 15, 15, 0)); Application.DoEvents(); };
                    anchor.PerformClick();
                    if (opens != 1) throw new Exception("First project click did not request opening.");
                    // WinForms can close the menu on the press before Click is delivered.
                    close(ToolStripDropDownCloseReason.AppClicked); down(); anchor.PerformClick(); up();
                    if (opens != 1) throw new Exception("Clicking the anchor reopened the auto-dismissed project popup.");
                    down(); anchor.PerformClick(); up();
                    if (opens != 2) throw new Exception("Project popup could not reopen on a subsequent click.");
                    position = anchor.PointToScreen(new Point(anchor.Width + 30, 15));
                    close(ToolStripDropDownCloseReason.AppClicked); anchor.PerformClick();
                    if (opens != 3) throw new Exception("Outside dismissal swallowed a later project click.");
                    position = anchor.PointToScreen(new Point(15, 15));
                    close(ToolStripDropDownCloseReason.Keyboard); anchor.PerformClick();
                    if (opens != 4) throw new Exception("Escape dismissal prevented reopening.");
                    close(ToolStripDropDownCloseReason.AppClicked); down(); up(); // dragged away; no Click
                    anchor.PerformClick();
                    if (opens != 5) throw new Exception("Canceled mouse press left a stale toggle suppression.");
                    close(ToolStripDropDownCloseReason.AppClicked);
                    Call(anchor, "OnKeyDown", new KeyEventArgs(Keys.Space)); anchor.PerformClick();
                    if (opens != 6) throw new Exception("Pointer dismissal swallowed keyboard activation.");
                    close(ToolStripDropDownCloseReason.ItemClicked); anchor.PerformClick();
                    if (opens != 7 || menu.IsDisposed) throw new Exception("Selected-item dismissal damaged popup reuse.");
                }
                window.Hide();
                return new JObject { ["passed"] = true, ["autoDismissBeforeClick"] = true, ["reopen"] = true,
                    ["outsideClick"] = true, ["escape"] = true, ["dragCancel"] = true, ["keyboard"] = true,
                    ["itemSelectionAndReuse"] = true, ["environment"] = "offscreen native controls; ordered Closing/mouse events; no popup displayed or desktop input" };
            }
        }
        private static JObject VerifyRefinement(string folder)
        {
            var result = new JObject { ["environment"] = "offscreen native WinForms, no desktop input", ["cases"] = new JArray() };
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355, 480 })
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(width, 907), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                window.Controls.Add(panel); window.Show(); if (scale != 1) panel.Font = new Font(panel.Font.FontFamily, 10 * scale);
                Field<JObject>(panel, "model")["modelId"] = "qwen3:4b"; Call(panel, "UpdateButtons"); Call(panel, "LayoutConversation", true);
                Call(panel, "SetBusy", true, null);
                if (!Field<Button>(panel, "permissionButton").Enabled) throw new Exception("Permission selector was disabled during a task.");
                Call(panel, "SetBusy", false, null);
                Call(panel, "Append", "你", "你好"); var view = Field<ConversationView>(panel, "transcript");
                var flow = Field<FlowLayoutPanel>(view, "flow"); var shortCard = flow.Controls[0];
                var bubble = Field<Rectangle>(shortCard, "bubble");
                if (bubble.Width >= shortCard.Width / 2 || bubble.Right != shortCard.Width) throw new Exception("Short user message is not a compact right-aligned bubble.");
                Call(panel, "Append", "GIS Agent", "你好，我已连接本机模型。你可以直接提问，或者让我处理 GIS 任务。");
                Call(panel, "Append", "你", "请比较最近邻和双线性重采样，并说明它们分别适用于哪些类型的栅格数据。保留输入来源和坐标参考信息。");
                var longCard = flow.Controls[2]; var longBubble = Field<Rectangle>(longCard, "bubble");
                if (longBubble.Width > longCard.Width * .87 || longBubble.Height <= bubble.Height) throw new Exception("Long user bubble did not wrap within its width limit.");
                view.BeginTurn(); view.SetTurnStatus("正在思考…");
                Call(panel, "PositionWelcome"); panel.PerformLayout(); Application.DoEvents(); var suffix = width + "-font" + (int)(scale * 100);
                Capture(panel, Path.Combine(folder, "conversation-" + suffix + ".png"));
                view.StartTool("approval-fixture", "地理处理", new JObject { ["tool"] = "GetCount_management" });
                view.SetToolStatus("approval-fixture", "等待批准");
                var denied = false;
                view.RequestApproval(new JObject { ["name"] = "gis_execute_tool", ["displayName"] = "读取要素数量", ["reason"] = "执行原生工具前等待批准。", ["arguments"] = new JObject { ["tool"] = "GetCount_management" } }, allow => { denied = !allow; return System.Threading.Tasks.Task.CompletedTask; });
                Capture(panel, Path.Combine(folder, "waiting-approval-" + suffix + ".png"));
                Descendants(view).OfType<Button>().Single(b => b.Text == "拒绝").PerformClick();
                if (!denied) throw new Exception("Approval card did not send denial.");
                view.SetToolStatus("approval-fixture", "已拒绝"); view.FinishTool("approval-fixture", true, new JObject { ["error"] = "用户拒绝" });
                if (!Descendants(view).OfType<Button>().Any(b => b.Text.Contains("地理处理 · 已拒绝"))) throw new Exception("Denied tool was rendered as executing.");
                view.RequestApproval(new JObject { ["approvalId"] = "mode-change-fixture", ["name"] = "gis_execute_tool", ["reason"] = "等待切换权限" }, allow => System.Threading.Tasks.Task.CompletedTask);
                view.ResolveApproval(new JObject { ["approvalId"] = "mode-change-fixture", ["allowed"] = true, ["reason"] = "mode_changed" });
                if (!Descendants(view).OfType<Label>().Any(label => label.Text.Contains("已切换为完全访问"))) throw new Exception("Mode-change approval was not reflected by the live card.");
                ((JArray)result["cases"]).Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["shortBubble"] = bubble.ToString(), ["longBubble"] = longBubble.ToString(),
                    ["footer"] = Field<Panel>(panel, "footer").Bounds.ToString(), ["footerVisible"] = Field<Panel>(panel, "footer").Visible,
                    ["composer"] = Field<Panel>(panel, "composer").Bounds.ToString() });
                window.Hide();
            }
            var projects = new JArray(Enumerable.Range(0, 5).Select(i => new JObject { ["id"] = i.ToString(), ["name"] = "测试项目" + i, ["researchRoot"] = "F:/fixture/" + i }));
            using (var picker = new ProjectChooser(projects, "0", 280, SystemFonts.MessageBoxFont))
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = picker.Size, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None }) {
                window.Controls.Add(picker); window.Show(); Application.DoEvents(); var expanded = picker.Height;
                var search = Field<TextBox>(picker, "search"); search.Text = "测试项目0"; Application.DoEvents();
                if (picker.Height >= expanded) throw new Exception("Filtering did not shrink project popup content.");
                window.ClientSize = picker.Size; Capture(window, Path.Combine(folder, "project-filtered.png"));
                search.Text = "不匹配"; if (Field<Label>(picker, "empty").Text != "没有匹配的项目") throw new Exception("Empty search result hint missing.");
                result["projectHeights"] = new JObject { ["five"] = expanded, ["oneOrEmpty"] = picker.Height };
                window.Hide();
            }
            using (var panel = new AgentPanel(null, true)) {
                Call(panel, "BuildProjectMenu"); var menu = Field<ToolStripDropDown>(panel, "projectMenu");
                var host = menu.Items.OfType<ToolStripControlHost>().Single();
                menu.CreateControl(); menu.PerformLayout();
                if (menu.Height != host.Height + 2) throw new Exception("Outer project menu retained unused height.");
                if (!menu.ClientRectangle.Contains(host.Bounds) || !menu.ClientRectangle.Contains(host.Control.Bounds)) throw new Exception("Hosted project list was clipped by popup layout.");
                result["outerPopupMatchesContent"] = true;
            }
            result["passed"] = true; return result;
        }
        private static IEnumerable<Control> Descendants(Control parent) { foreach (Control child in parent.Controls) { yield return child; foreach (var next in Descendants(child)) yield return next; } }
        private static JObject VerifySpeech(string folder)
        {
            var result = new JObject { ["microphoneRecorded"] = false, ["environment"] = "x86 Windows recognizer; synthesized local WAV fixture" };
            try {
                var installed = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers();
                var info = installed.FirstOrDefault(r => r.Culture.Name == "zh-CN") ?? installed.FirstOrDefault();
                if (info == null) throw new Exception("No installed speech recognizer.");
                var wave = Path.Combine(folder, "speech-fixture.wav");
                using (var synth = new System.Speech.Synthesis.SpeechSynthesizer()) {
                    synth.SelectVoiceByHints(System.Speech.Synthesis.VoiceGender.NotSet, System.Speech.Synthesis.VoiceAge.NotSet, 0, info.Culture);
                    synth.SetOutputToWaveFile(wave); synth.Speak(info.Culture.Name.StartsWith("zh") ? "你好，打开当前工程。" : "Hello, open the current project.");
                }
                using (var engine = new System.Speech.Recognition.SpeechRecognitionEngine(info)) {
                    engine.LoadGrammar(new System.Speech.Recognition.DictationGrammar()); engine.SetInputToWaveFile(wave);
                    var recognized = engine.Recognize(TimeSpan.FromSeconds(12));
                    result["culture"] = info.Culture.Name; result["recognizedText"] = recognized?.Text; result["confidence"] = recognized?.Confidence;
                    result["passed"] = !string.IsNullOrWhiteSpace(recognized?.Text);
                }
            } catch (Exception error) { result["passed"] = false; result["error"] = error.Message; }
            return result;
        }
        private static void VerifyDialogs(string folder, JObject report)
        {
            var projectRoot = Path.Combine(folder, "project-fixture"); Directory.CreateDirectory(projectRoot);
            var project = new JObject { ["name"] = "研究项目", ["researchRoot"] = projectRoot, ["geodatabases"] = new JArray(), ["files"] = new JArray() };
            WorkProjects.Save(project); WorkProjects.Select(null);
            if (WorkProjects.Active() != null) throw new Exception("Working outside projects failed.");
            WorkProjects.Select(project); if ((string)WorkProjects.Active()["researchRoot"] != projectRoot) throw new Exception("Project selection was not persisted.");
            foreach (var scale in new[] { 1f, 1.25f, 1.5f }) {
                using (var form = new ModelDialog(new JObject { ["serviceType"] = "relay", ["provider"] = "relay", ["modelId"] = "odd::relay/model-123", ["baseUrl"] = "http://127.0.0.1:9/v1", ["profileName"] = "我的主力模型" })) {
                    form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-20000, -20000); form.ShowInTaskbar = false;
                    if (scale != 1f) form.Font = new Font(form.Font.FontFamily, form.Font.Size * scale);
                    form.Show(); Application.DoEvents();
                    if ((string)form.Value["modelId"] != "odd::relay/model-123") throw new Exception("Relay model ID was rewritten.");
                    var sources = Field<ComboBox>(form, "source"); if (sources.Items.Count != 3) throw new Exception("Missing model connection categories.");
                    Capture(form, Path.Combine(folder, "model-setup-font" + (int)(scale * 100) + ".png"));
                    Field<Panel>(form, "advanced").Visible = true;
                    form.Hide();
                }
                using (var form = new CreateProjectDialog(projectRoot)) {
                    form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-20000, -20000); form.ShowInTaskbar = false;
                    if (scale != 1f) form.Font = new Font(form.Font.FontFamily, form.Font.Size * scale);
                    form.Show(); Application.DoEvents(); Capture(form, Path.Combine(folder, "create-project-font" + (int)(scale * 100) + ".png")); form.Hide();
                }
            }
            using (var surface = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(280, 350), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
            using (var chooser = new ProjectChooser(WorkProjects.List(), (string)project["id"], 280, SystemFonts.MessageBoxFont)) {
                surface.ClientSize = chooser.Size; surface.Controls.Add(chooser); chooser.Dock = DockStyle.Fill; surface.Show(); Application.DoEvents(); Capture(surface, Path.Combine(folder, "project-chooser.png"));
                Field<TextBox>(chooser, "search").Text = "不存在的项目"; if (Field<ListBox>(chooser, "list").Items.Count != 0) throw new Exception("Project search failed."); surface.Hide();
            }
            using (var one = new ProjectChooser(new JArray(project), null, 280, SystemFonts.MessageBoxFont))
            using (var several = new ProjectChooser(new JArray(Enumerable.Range(0, 5).Select(i => project.DeepClone())), null, 280, SystemFonts.MessageBoxFont))
            using (var many = new ProjectChooser(new JArray(Enumerable.Range(0, 30).Select(i => project.DeepClone())), null, 280, SystemFonts.MessageBoxFont)) {
                if (one.Height >= several.Height || several.Height >= many.Height || many.Height > 500) throw new Exception("Project chooser does not grow with item count and stop at its scroll limit.");
                report["projectChooserHeights"] = new JObject { ["one"] = one.Height, ["five"] = several.Height, ["thirty"] = many.Height };
            }
            report["projectPersistence"] = true; report["modelTypesAndExactId"] = true;
        }
        private static void Check(AgentPanel panel, string state, string suffix, Rectangle inputBefore, JObject report)
        {
            var header = panel.Controls["ChatHeader"];
            foreach (var button in Descendants(header).OfType<Button>())
            {
                if (button.Text.Length > 0 && TextRenderer.MeasureText(button.Text, button.Font).Width > button.Width)
                    throw new Exception("Truncated header button: " + button.Text + " " + suffix);
                var location = header.PointToClient(button.PointToScreen(Point.Empty));
                if (!header.ClientRectangle.Contains(new Rectangle(location, button.Size)))
                    throw new Exception("Clipped header button: " + button.Text + " " + suffix);
            }
            var commands = Field<Panel>(panel, "commands");
            var actions = Field<FlowLayoutPanel>(panel, "actions");
            var bounds = new List<Rectangle>(); var controls = new JArray();
            foreach (var button in new[] { "attachButton", "permissionButton", "modelButton", "contextUsageBadge", "microphone", "send" }.Select(name => Field<Control>(panel, name)).Where(control => control.Visible))
            {
                var position = commands.PointToClient(button.PointToScreen(Point.Empty));
                var rect = new Rectangle(position, button.Size);
                if (!commands.ClientRectangle.Contains(rect)) throw new Exception("Clipped button: " + button.Text + " " + suffix + " " + rect + " in " + commands.ClientRectangle);
                if (bounds.Any(other => Rectangle.Intersect(other, rect).Width > 0 && Rectangle.Intersect(other, rect).Height > 0)) throw new Exception("Overlapping button: " + button.Text);
                bounds.Add(rect); controls.Add(new JObject { ["text"] = button.Text, ["bounds"] = rect.ToString() });
            }
            ((JArray)report["cases"]).Add(new JObject { ["state"] = state, ["size"] = suffix, ["actualDpi"] = panel.DeviceDpi,
                ["fontSize"] = panel.Font.Size, ["buttonBounds"] = controls, ["placeholderStable"] = true,
                ["inputBefore"] = inputBefore.ToString(), ["timestampUtc"] = DateTime.UtcNow.ToString("O") });
            if (bounds.Select(rect => rect.Y).Distinct().Count() != 1) throw new Exception("Composer actions wrapped to another line.");
            var project = Field<Button>(panel, "projectButton");
            var surface = Field<Control>(panel, "inputSurface");
            if (project.Parent.Left != surface.Left || project.Parent.Bottom > surface.Top) throw new Exception("Project button is not left aligned above the input.");
            var last = (JObject)((JArray)report["cases"]).Last;
            foreach (var name in new[] { "input", "contextLabel", "composer", "editor" })
            {
                var control = Field<Control>(panel, name);
                last[name] = new JObject { ["text"] = control.Text, ["visible"] = control.Visible, ["bounds"] = control.Bounds.ToString(),
                    ["created"] = control.IsHandleCreated, ["type"] = control.GetType().Name };
            }
        }
        private static void Capture(Control panel, string path)
        {
            using (var image = new Bitmap(panel.Width, panel.Height))
            {
                panel.DrawToBitmap(image, new Rectangle(Point.Empty, panel.Size));
                NativeSmoke.RenderTranscript(panel, image, panel);
                image.Save(path);
            }
        }

        private static JObject VerifyReaders(string folder)
        {
            var root = Path.Combine(folder, "reader-fixtures"); Directory.CreateDirectory(root);
            var textPath = Path.Combine(root, "research.py");
            File.WriteAllText(textPath, "第1行\n第2行\n第3行", new System.Text.UTF8Encoding(false));
            var page = ResearchFiles.Read(new JObject { ["path"] = textPath, ["startLine"] = 2, ["limit"] = 1 });
            if ((string)page["text"] != "第2行" || (int)page["nextLine"] != 3) throw new Exception("Text pagination failed.");
            var longText = new string('A', 3999) + "🌏" + new string('B', 40000);
            File.WriteAllText(textPath, longText, new System.Text.UTF8Encoding(false));
            var read = new System.Text.StringBuilder(); var request = new JObject { ["path"] = textPath };
            for (var i = 0; i < 128; i++)
            {
                page = ResearchFiles.Read(request); read.Append((string)page["text"]);
                if ((bool)page["hasMore"] == false) break;
                request["startLine"] = page["nextLine"]; request["startCharacter"] = page["nextCharacter"];
            }
            if (read.ToString() != longText) throw new Exception("Long text/Unicode continuation lost content.");
            var csv = Path.Combine(root, "results.csv");
            File.WriteAllText(csv, "name,value\r\n\"alpha\nbeta\",\"a\"\"b\"\r\n重庆,42\r\n", new System.Text.UTF8Encoding(false));
            page = ResearchFiles.Read(new JObject { ["path"] = csv });
            if ((string)page["rows"][0][0] != "alpha\nbeta" || (string)page["rows"][0][1] != "a\"b" || (string)page["rows"][1][0] != "重庆") throw new Exception("CSV quoted fields failed.");
            var docx = Path.Combine(root, "report.docx");
            Zip(docx, new Dictionary<string, string> { ["word/document.xml"] =
                "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>科研结果42</w:t></w:r></w:p><w:p><w:r><w:t>来源可追踪</w:t></w:r></w:p></w:body></w:document>" });
            page = ResearchFiles.Read(new JObject { ["path"] = docx, ["startLine"] = 2, ["limit"] = 1 });
            if ((string)page["text"] != "来源可追踪") throw new Exception("DOCX paragraph extraction failed.");
            var xlsx = Path.Combine(root, "results.xlsx");
            Zip(xlsx, new Dictionary<string, string> {
                ["xl/workbook.xml"] = "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"结果\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
                ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
                ["xl/worksheets/sheet1.xml"] = "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>重庆</t></is></c><c r=\"B1\"><v>42</v></c></row></sheetData></worksheet>",
            });
            page = ResearchFiles.Read(new JObject { ["path"] = xlsx, ["sheet"] = "结果" });
            if ((string)page["rows"][0]["cells"]["A1"] != "重庆" || (string)page["rows"][0]["cells"]["B1"] != "42") throw new Exception("XLSX extraction failed.");
            var model = new JObject { ["modelId"] = "测试模型", ["provider"] = "fixture", ["apiKey"] = "fixture-profile-secret", ["headers"] = new JObject { ["x-fixture"] = "fixture-header-secret" } };
            AgentSettings.SaveModel(model); AgentSettings.SaveModel(model);
            if (AgentSettings.ReadProfiles().Count != 1 || (string)AgentSettings.ReadModel()["apiKey"] != "fixture-profile-secret") throw new Exception("Model profile persistence failed.");
            if ((string)AgentSettings.ReadProfiles()[0]["headers"]?["x-fixture"] != "fixture-header-secret") throw new Exception("Protected model headers did not round-trip.");
            using (var settingsDialog = new ModelDialog(AgentSettings.ReadModel())) if ((string)settingsDialog.Value["headers"]?["x-fixture"] != "fixture-header-secret") throw new Exception("Editing a profile lost the configured relay headers.");
            AgentSettings.SaveMcpServers(new JArray(new JObject { ["name"] = "fixture", ["env"] = new JObject { ["API_KEY"] = "fixture-mcp-secret" } }));
            if ((string)AgentSettings.ReadMcpServers()[0]["env"]["API_KEY"] != "fixture-mcp-secret") throw new Exception("MCP credential persistence failed.");
            foreach (var path in Directory.EnumerateFiles(AgentSettings.Root, "*.json", SearchOption.AllDirectories))
                if (File.ReadAllText(path).Contains("fixture-profile-secret") || File.ReadAllText(path).Contains("fixture-mcp-secret") || File.ReadAllText(path).Contains("fixture-header-secret")) throw new Exception("Unencrypted credentials in settings.");
            // UI fixture should not display a configured model that was not connection-tested.
            File.Delete(Path.Combine(AgentSettings.Root, "arcmap-model.json"));
            File.Delete(Path.Combine(AgentSettings.Root, "arcmap-models.json"));
            File.Delete(Path.Combine(AgentSettings.Root, "ArcMap", "mcp.json"));
            return new JObject { ["passed"] = true, ["textPagination"] = true, ["longUnicodeLine"] = true,
                ["quotedCsv"] = true, ["docx"] = true, ["xlsx"] = true, ["dpapiModelsAndMcp"] = true };
        }

        private static void Zip(string path, IDictionary<string, string> members)
        {
            if (File.Exists(path)) File.Delete(path);
            using (var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
                foreach (var member in members) using (var writer = new StreamWriter(archive.CreateEntry(member.Key).Open(), new System.Text.UTF8Encoding(false))) writer.Write(member.Value);
        }
    }
}
