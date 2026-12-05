using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class RecoveryProgressChecks
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr EditorMessage(IntPtr window, int message, IntPtr first, IntPtr second);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int NativeStyle(IntPtr window, int index);
        private sealed class Surface : Form { protected override bool ShowWithoutActivation => true; }
        private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(value);
        private static object Call(object value, string name, params object[] args) => value.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(value, args);
        private static void Require(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }
        private static T Complete<T>(Task<T> task) { var end = DateTime.UtcNow.AddSeconds(12); while (!task.IsCompleted && DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(10); } Require(task.IsCompleted, "The isolated validation exceeded its deadline."); return task.GetAwaiter().GetResult(); }
        internal static JObject RuntimeFailure(string folder)
        {
            var variants = new JToken[] { null, JValue.CreateNull(), new JValue("not an object"), new JArray(), new JObject() };
            foreach (var variant in variants) {
                var context = new JObject { ["contextWindow"] = 32768, ["usage"] = variant?.DeepClone() };
                using (var badge = new ContextUsageBadge { Size = new Size(70, 30), Usage = context })
                using (var bitmap = new Bitmap(70, 30)) {
                    Require(badge.Description == "上下文使用情况待统计", "Unknown usage was reported as measured usage.");
                    badge.DrawToBitmap(bitmap, new Rectangle(0, 0, 70, 30));
                }
                using (var view = new ConversationView()) {
                    view.BeginTurn(); view.SetMetrics(new JObject { ["precision"] = "estimated", ["requests"] = 1,
                        ["inputComplete"] = false, ["context"] = context, ["loopStats"] = JValue.CreateNull() });
                    view.FinishTurn(new JObject { ["success"] = false });
                }
            }
            using (var form = new Surface { Location = new Point(-20000, -20000), ClientSize = new Size(355, 650), ShowInTaskbar = false })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                form.Controls.Add(panel); form.Show(); var view = Field<ConversationView>(panel, "transcript");
                Call(panel, "LayoutConversation", true);
                Action<JObject> deliver = message => {
                    if (Field<string>(panel, "runId") == null) {
                        panel.GetType().GetField("runId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(panel, "failure-replay-" + Guid.NewGuid().ToString("N"));
                        panel.GetType().GetField("runEnded", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(panel, false);
                        Call(panel, "SetBusy", true, null);
                    }
                    message["runId"] = Field<string>(panel, "runId"); Call(panel, "OnRuntimeEvent", null, message);
                };
                view.BeginMessage("user"); view.AppendText("测试连接失败"); view.BeginTurn();
                deliver(new JObject { ["event"] = "run_metrics", ["requests"] = 1, ["inputComplete"] = false,
                    ["context"] = new JObject { ["contextWindow"] = 32768, ["usage"] = JValue.CreateNull() } });
                deliver(new JObject { ["event"] = "error", ["message"] = "连接中断（受控测试）" });
                deliver(new JObject { ["event"] = "run_end", ["success"] = false, ["session"] = new JObject() });
                foreach (var value in new JToken[] { new JValue("three lines read"), JValue.CreateNull(), new JArray("result") }) {
                    view.BeginMessage("user"); view.AppendText("下一轮正常执行"); view.BeginTurn();
                    deliver(new JObject { ["event"] = "tool_start", ["callId"] = "read-fixture", ["name"] = "read", ["arguments"] = new JObject() });
                    deliver(new JObject { ["event"] = "tool_end", ["callId"] = "read-fixture", ["name"] = "read", ["result"] = value, ["isError"] = false });
                    deliver(new JObject { ["event"] = "message_complete", ["text"] = "下一轮正常答复" });
                    deliver(new JObject { ["event"] = "run_end", ["success"] = true, ["session"] = new JObject() });
                }
                Application.DoEvents();
                var conversation = Field<JObject>(panel, "conversation");
                var errors = (conversation["messages"] as JArray).OfType<JObject>().Where(item => (string)item["role"] == "错误").ToArray();
                Require(errors.Length == 1 && ((string)errors[0]["text"]).Contains("受控测试"), "Failure replay produced secondary JSON errors: " + new JArray(errors));
                Require(!Field<bool>(panel, "busy"), "Failed request left the composer busy.");
                form.Hide();
            }
            return new JObject { ["passed"] = true, ["unknownUsageShapes"] = variants.Length, ["paintWithoutException"] = true,
                ["nativeEventFailureReplay"] = true, ["nativeTextNullArrayTools"] = true, ["nextTurnUsable"] = true,
                ["scope"] = "actual offscreen native controls; synthetic failure events; no ArcMap project or user files changed" };
        }
        internal static JObject ProjectFilesReplay(string folder, string reportPath, string eventsPath)
        {
            var report = JObject.Parse(File.ReadAllText(reportPath)); Require((bool?)report["passed"] == true, "Live report must pass before UI replay.");
            var events = JArray.Parse(File.ReadAllText(eventsPath)); var cases = new JArray();
            foreach (var width in new[] { 260, 355 }) foreach (var scale in new[] { 1f, 1.5f }) foreach (var record in ((JArray)report["cases"]).OfType<JObject>().Where(item => (string)item["id"] == "literature" || (string)item["id"] == "read_actual_file"))
            using (var form = new Surface { Location = new Point(-20000, -20000), ClientSize = new Size(width, 850), ShowInTaskbar = false })
            using (var view = new ConversationView { Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, SystemFonts.MessageBoxFont.Size * scale) }) {
                form.Controls.Add(view); form.Show(); view.BeginMessage("你"); view.AppendText((string)record["question"]); view.BeginTurn(true); var receiving = false;
                foreach (var item in events.OfType<JObject>().Where(value => (string)value["case"] == (string)record["id"])) {
                    switch ((string)item["event"]) {
                        case "message_delta": if (!receiving) { view.BeginMessage("GIS Agent"); receiving = true; } view.AppendText((string)item["text"]); break;
                        case "message_complete": if (!receiving) { view.BeginMessage("GIS Agent"); view.AppendText((string)item["text"]); } receiving = false; break;
                        case "tool_start": view.StartTool((string)item["callId"], (string)typeof(AgentPanel).GetMethod("GisToolLabel", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { (string)item["name"] }), item["arguments"] as JObject ?? new JObject(), (string)item["name"]); break;
                        case "tool_end": view.FinishTool((string)item["callId"], (bool?)item["isError"] == true, item["result"]); break;
                        case "task_progress": view.AppendProgress((string)item["message"]); break;
                    }
                }
                view.FinishTurn(new JObject { ["success"] = true, ["durationMs"] = (double)record["seconds"] * 1000 }); PumpInput();
                Require(view.Text.Contains((string)record["reply"]), "Displayed reply differs from actual accepted events.");
                var flow = Field<FlowLayoutPanel>(view, "flow"); var cards = flow.Controls.Cast<Control>().Where(control => control.GetType().Name == "MessageCard").ToArray();
                foreach (var card in cards) Require(card.Left >= 0 && card.Right <= flow.ClientSize.Width && card.Height > 0, "A reply extends outside the narrow transcript.");
                using (var image = new Bitmap(view.Width, view.Height)) { view.DrawToBitmap(image, view.ClientRectangle); NativeSmoke.RenderTranscript(view, image, view); image.Save(Path.Combine(folder, (string)record["id"] + "-" + width + "-" + (int)(scale * 100) + ".png")); }
                cases.Add(new JObject { ["case"] = record["id"], ["width"] = width, ["fontScale"] = scale, ["actualAcceptedTextPreserved"] = true, ["noHorizontalOverflow"] = true });
            }
            return new JObject { ["passed"] = true, ["cases"] = cases, ["gisSourceHash"] = report["gisSourceHash"], ["scope"] = "Actual accepted directory facts and real Qwen/file-read events replayed in offscreen native controls. Not a native ArcMap map-analysis acceptance." };
        }
        internal static JObject Paths(string folder)
        {
            var root = Path.Combine(folder, "data-" + Guid.NewGuid().ToString("N")); var actual = Path.Combine(root, "X", "原始数据", "全国行政区"); Directory.CreateDirectory(actual);
            var source = Path.Combine(actual, "区县.shp"); File.WriteAllText(source, "fixture; not a real shapefile");
            var cases = new JArray();
            Action<string, Action, string> rejects = (label, action, code) => {
                try { action(); throw new InvalidOperationException("Missing rejection: " + label); }
                catch (IOException error) { var failure = DataPathChecks.Failure(error); Require((string)failure["diagnostic"]?["code"] == code, failure.ToJson()); cases.Add(new JObject { ["case"] = label, ["result"] = failure }); }
            };
            rejects("no directory is not a nonexistent explicit directory", () => DataPathChecks.DirectoryPath(null), "directory_required");
            var wrong = Path.Combine(root, "XV原始数据", "全国行政区");
            rejects("missing separator and typo", () => DataPathChecks.DirectoryPath(wrong), "path_not_found");
            var suggested = (JArray)cases.Last["result"]["diagnostic"]["candidates"];
            Require(suggested.Count == 1 && (string)suggested[0] == actual, "Real split-segment candidate was not found.");
            Directory.CreateDirectory(Path.Combine(root, "XW原始数据", "全国行政区"));
            rejects("ambiguity remains explicit", () => DataPathChecks.DirectoryPath(wrong), "path_not_found");
            Require(((JArray)cases.Last["result"]["diagnostic"]["candidates"]).Count == 2, "Ambiguous paths were silently replaced.");
            rejects("file supplied as directory", () => DataPathChecks.DirectoryPath(source), "directory_expected");
            rejects("directory supplied as dataset", () => DataPathChecks.Dataset(actual), "dataset_container");
            rejects("shapefile companion files missing", () => DataPathChecks.Dataset(source), "shapefile_incomplete");
            foreach (var extension in new[] { ".shx", ".dbf" }) File.WriteAllText(Path.ChangeExtension(source, extension), "fixture");
            DataPathChecks.Dataset(source); cases.Add(new JObject { ["case"] = "existing shapefile with sidecars passes filesystem preflight only", ["passed"] = true });
            var gdb = Path.Combine(root, "sample.gdb"); Directory.CreateDirectory(gdb);
            DataPathChecks.Dataset(Path.Combine(gdb, "feature_dataset", "districts"));
            rejects("gdb container requires catalog discovery", () => DataPathChecks.Dataset(gdb), "dataset_container");
            cases.Add(new JObject { ["case"] = "catalog paths defer dataset existence to ArcObjects", ["passed"] = true });
            rejects("relative path cannot resolve against wrong process cwd", () => DataPathChecks.Dataset("guessed.shp"), "invalid_path");
            var missing = Path.Combine(folder, "research", "imagined.shp"); Directory.CreateDirectory(Path.GetDirectoryName(missing));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(missing), "copy_command.txt"), "copy ...");
            rejects("command file is not generated output", () => DataPathChecks.Dataset(missing), "path_not_found");
            try {
                typeof(ArcMapTools).GetMethod("OpenDataset", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { missing });
                throw new InvalidOperationException("Missing dataset reached ArcObjects.");
            } catch (TargetInvocationException error) { Require((string)DataPathChecks.Failure(error.InnerException)["diagnostic"]?["code"] == "path_not_found", "OpenDataset lost the preflight error."); }
            var tools = new ArcMapTools(null);
            try { Complete(tools.Execute("gis_prepare_inputs", new JObject { ["paths"] = new JArray(source, missing) }, new JObject(), Array.Empty<string>())); throw new InvalidOperationException("Batch entered map loading with missing input."); }
            catch (IOException error) { Require((bool?)DataPathChecks.Failure(error)["analysisStarted"] == false, "Failed input preflight lost not-started evidence."); }
            var found = (JObject)Complete(tools.Execute("gis_find_data", new JObject { ["directory"] = root, ["query"] = "全国行政区" }, new JObject { ["researchRoot"] = "wrong association" }, Array.Empty<string>()));
            Require(((JArray)found["items"]).Count == 1 && (string)found["items"][0]["path"] == source, "Matching folder did not expose its actual dataset, or included sidecars.");
            var empty = (JObject)Complete(tools.Execute("gis_find_data", new JObject { ["directory"] = actual, ["query"] = "not-matching" }, new JObject(), Array.Empty<string>()));
            Require(((JArray)empty["items"]).Count == 0 && ((JArray)empty["directoryEntries"]).Count == 3 && ((string)empty["meaning"]).Contains("not proof"), "Filtered empty response hides actual directory entries.");
            return new JObject { ["passed"] = true, ["cases"] = cases, ["discovery"] = found, ["emptyFilter"] = empty,
                ["missingDatasetBlockedBeforeCom"] = true, ["wholeBatchCheckedBeforeHostAccess"] = true,
                ["scope"] = "Actual filesystem and release tool entry points in isolated fixtures. Fixture SHP contents are not valid GIS data; no native GIS calculation or ArcMap map acceptance is claimed." };
        }
        internal static JObject Discover(string path)
        {
            try { return new JObject { ["isError"] = false, ["result"] = Complete(new ArcMapTools(null).Execute("gis_find_data", new JObject { ["directory"] = path, ["query"] = ".shp", ["limit"] = 10 }, new JObject(), Array.Empty<string>())) }; }
            catch (IOException error) { return new JObject { ["isError"] = true, ["result"] = DataPathChecks.Failure(error) }; }
        }
        private static bool Shortcut(Control control, Keys keys)
        {
            var message = Message.Create(control.Handle, 0x0100, new IntPtr((int)(keys & Keys.KeyCode)), IntPtr.Zero);
            return (bool)control.GetType().GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(control, new object[] { message, keys });
        }
        internal static JObject MessageEditing(string folder)
        {
            var clipboard = ClipboardRead(() => Clipboard.GetDataObject()); var saved = new DataObject();
            if (clipboard != null) foreach (var format in clipboard.GetFormats(false)) saved.SetData(format, false, clipboard.GetData(format, false));
            var cases = new JArray();
            try {
                foreach (var width in new[] { 260, 355 }) foreach (var scale in new[] { 1f, 1.5f })
                using (var form = new Surface { Location = new Point(-20000, -20000), ClientSize = new Size(width, 900), ShowInTaskbar = false })
                using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                    panel.Font = new Font(panel.Font.FontFamily, panel.Font.Size * scale); form.Controls.Add(panel); form.Show(); Call(panel, "LayoutConversation", true);
                    const string original = "请把栅格重投影到坐标系A，输出保存到项目目录。";
                    Call(panel, "Append", "你", original); Call(panel, "Append", "GIS Agent", "先核对输入数据。"); PumpInput();
                    var view = Field<ConversationView>(panel, "transcript"); var input = Field<CueTextBox>(panel, "input"); var flow = Field<FlowLayoutPanel>(view, "flow");
                    var user = flow.Controls.Cast<Control>().First(control=>control.GetType().Name == "MessageCard");
                    var content = Field<RichTextBox>(user, "content"); var edit = Field<HeaderIconButton>(user, "edit");
                    var copyMessage = Field<HeaderIconButton>(user, "copyMessage");
                    Require(copyMessage.Visible && copyMessage.Right + 4 == edit.Left && !copyMessage.Bounds.IntersectsWith(edit.Bounds), "Copy icon is not aligned to the left of the pencil.");
                    var copyClicked = false; copyMessage.Click += (_, args) => copyClicked = true;
                    content.Select(2, 5); copyMessage.PerformClick(); PumpInput();
                    var copiedMessage = ClipboardRead(() => Clipboard.GetText());
                    Require(copyClicked && copiedMessage == original && content.SelectionStart == 2 && content.SelectionLength == 5, "Copy icon failed: clicked=" + copyClicked + ", length=" + copiedMessage.Length + ", expected=" + original.Length + ", selection=" + content.SelectionStart + "/" + content.SelectionLength);
                    var originalHeight = user.Height; var handle = content.Handle;
                    panel.GetType().GetField("runId", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(panel, "edit-aborted-run"); Call(panel, "SetBusy", true, null);
                    Require(!edit.Visible && user.Height == originalHeight, "Running edit affordance is active or its visibility reflows old messages.");
                    Require(copyMessage.Visible && copyMessage.Enabled, "A running task disabled read-only message copying.");
                    Call(panel, "OnRuntimeEvent", null, new JObject { ["runId"] = "edit-aborted-run", ["event"] = "run_end", ["aborted"] = true, ["success"] = false }); PumpInput();
                    Require(edit.Visible && edit.Enabled && user.Height == originalHeight && content.Handle == handle, "Stop did not restore the actual pencil or rebuilt historical text.");
                    input.Text = "未发送草稿"; edit.PerformClick();
                    Require(input.Text == original && Field<JObject>(panel, "messageEdit")?["originalMessageId"] != null, "The actual pencil did not restore the sent request or revision identity.");
                    input.Text = "请把栅格重投影到坐标系B。"; var cancel = Field<Button>(panel, "followUpSend");
                    Require(cancel.Visible && cancel.Text == "取消编辑" && !cancel.Bounds.IntersectsWith(Field<Button>(panel, "projectButton").Bounds), "Cancel-edit control overlaps the project button.");
                    cancel.PerformClick(); Require(input.Text == "未发送草稿" && Field<JObject>(panel, "messageEdit") == null, "Cancelling edit lost the original unsent draft.");
                    edit.PerformClick(); input.Text = "修改后的GIS任务";
                    var correction = Field<JObject>(panel, "messageEdit"); Require((string)correction["previousText"] == original && ((string)correction["policy"]).Contains("Preserve real"), "Correction lost the actual-effect policy.");
                    content.Select(2, 5); Call(user, "ShowSelectionActions");
                    var popup = Field<ToolStripDropDown>(user, "selectionActions"); var selectionLength = content.SelectionLength; var selectedText = content.SelectedText;
                    var copied = Shortcut(popup, Keys.Control | Keys.C); var copiedText = ClipboardRead(() => Clipboard.GetText()); Require(copied && copiedText == original.Substring(2, 5), "Selection popup Ctrl+C failed; selectionLength=" + selectionLength + ", selectedMatches=" + (selectedText == original.Substring(2, 5)) + ", handled=" + copied + ", clipboardLength=" + copiedText.Length);
                    Clipboard.SetText("中文粘贴测试 Ctrl+V"); input.SelectAll();
                    var selectionBeforePaste = input.SelectionLength; var pasteClipboardReady = ClipboardRead(() => Clipboard.GetText()) == "中文粘贴测试 Ctrl+V";
                    var pasted = Shortcut(content, Keys.Control | Keys.V);
                    Require(pasted && input.Text == "中文粘贴测试 Ctrl+V", "Transcript Ctrl+V failed; clipboardReady=" + pasteClipboardReady + ", handled=" + pasted + ", readonly=" + input.ReadOnly + ", selection=" + selectionBeforePaste + ", resultLength=" + input.TextLength + ", containsPaste=" + input.Text.Contains("中文粘贴测试 Ctrl+V"));
                    input.SelectAll(); input.Paste(); Require(input.Text == "中文粘贴测试 Ctrl+V", "Native composer paste failed.");
                    using (var bitmap = new Bitmap(panel.Width, panel.Height)) { panel.DrawToBitmap(bitmap, panel.ClientRectangle); NativeSmoke.RenderTranscript(panel, bitmap, panel); bitmap.Save(Path.Combine(folder, "message-edit-" + width + "-" + (int)(scale*100) + ".png")); }
                    cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["pencilAfterActualRunEndHandler"] = true, ["draftRestoredOnCancel"] = true, ["selectionPopupCtrlC"] = true, ["transcriptCtrlVToComposer"] = true, ["nativeComposerPaste"] = true, ["oldHeightAndHandleStable"] = true });
                }
            } finally { if (clipboard == null) Clipboard.Clear(); else Clipboard.SetDataObject(saved, true); }
            return new JObject { ["passed"] = true, ["cases"] = cases, ["clipboardRestored"] = true, ["scope"] = "Actual offscreen native controls, clipboard, pencil/cancel clicks and stopped-run event handler. Synthetic run event; no GIS calculation. Sending correction is tested separately in the real Pi loop." };
        }
        private static T ClipboardRead<T>(Func<T> read)
        {
            for (var attempt = 0; ; attempt++) try { Application.DoEvents(); return read(); }
                catch (System.Runtime.InteropServices.ExternalException) when (attempt < 5) { Application.DoEvents(); Thread.Sleep(20); }
        }
        internal static JObject Run(string folder)
        {
            var sources = ArcMapTools.AnalysisInputPaths(new JObject { ["parameters"] = new JArray("'F:/fixture/a;1.shp';\"F:/fixture/b.shp\"", "F:/fixture/output.shp", 100),
                ["parameterMetadata"] = new JArray(new JObject { ["index"] = 0, ["type"] = "GPFeatureLayer", ["direction"] = "esriGPParameterDirectionInput" },
                    new JObject { ["index"] = 1, ["type"] = "DEFeatureClass", ["direction"] = "esriGPParameterDirectionOutput" },
                    new JObject { ["index"] = 2, ["type"] = "GPLinearUnit", ["direction"] = "esriGPParameterDirectionInput" }) });
            Require(sources.Length == 2 && sources[0] == "F:/fixture/a;1.shp" && sources[1] == "F:/fixture/b.shp", "Input preparation mixed outputs or scalar parameters with actual inputs.");
            using (var form = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(355, 907), ShowInTaskbar = false })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill })
            {
                form.Controls.Add(panel); form.Show(); Call(panel, "LayoutConversation", true); var view = Field<ConversationView>(panel, "transcript");
                panel.GetType().GetField("runId", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(panel, "live-progress-test");
                Action<JObject> deliver = message => { message["runId"] = "live-progress-test"; Call(panel, "OnRuntimeEvent", null, message); Application.DoEvents(); };
                deliver(new JObject { ["event"] = "run_start" }); deliver(new JObject { ["event"] = "model_request_start" });
                Require(Field<Label>(view, "turnStatus").Text.Contains("等待模型"), "A pending request remains a static thinking label.");
                deliver(new JObject { ["event"] = "run_metrics", ["precision"] = "estimated", ["outputTokens"] = 120 });
                deliver(new JObject { ["event"] = "model_request_progress", ["stage"] = "reasoning", ["elapsedMs"] = 12000 });
                var thinking = Field<Label>(view, "turnStatus").Text; Require(thinking.Contains("分析请求") && thinking.Contains("12秒") && thinking.Contains("120"), "Actual model inference counters are missing.");
                deliver(new JObject { ["event"] = "task_progress", ["message"] = "尚未取得有效答复或执行记录，正在尝试恢复…" });
                Require(!view.Text.Contains("正在尝试恢复"), "Internal recovery was exposed as a public task step.");
                using (var image = new Bitmap(panel.Width, panel.Height)) { panel.DrawToBitmap(image, panel.ClientRectangle); image.Save(Path.Combine(folder, "inference-progress.png")); }
                deliver(new JObject { ["event"] = "message_delta", ["text"] = "已为您创建了文件夹。" }); deliver(new JObject { ["event"] = "message_retracted" });
                Require(!view.Text.Contains("已为您"), "An unsupported claim remained visible after retraction.");
                deliver(new JObject { ["event"] = "tool_start", ["callId"] = "gis", ["name"] = "gis_execute_tool", ["arguments"] = new JObject() });
                deliver(new JObject { ["event"] = "tool_authorized", ["callId"] = "gis", ["name"] = "gis_execute_tool" });
                deliver(new JObject { ["event"] = "model_request_progress", ["stage"] = "reasoning", ["elapsedMs"] = 20000 });
                Require(Field<Label>(view, "turnStatus").Text.Contains("GIS分析"), "Model telemetry overwrote a real GIS execution state.");
                Call(panel, "RecordProgress", "正在核对结果空间参考与像元。"); deliver(new JObject { ["event"] = "tool_end", ["callId"] = "gis", ["name"] = "gis_execute_tool", ["result"] = new JObject() });
                deliver(new JObject { ["event"] = "model_request_start", ["afterTool"] = true }); deliver(new JObject { ["event"] = "model_request_progress", ["stage"] = "reasoning", ["afterTool"] = true, ["elapsedMs"] = 5000 });
                Require(Field<Label>(view, "turnStatus").Text.Contains("工具结果"), "The post-tool model round is not distinguished.");
                deliver(new JObject { ["event"] = "message_delta", ["text"] = "本次示例结果已核对。" }); deliver(new JObject { ["event"] = "model_request_progress", ["stage"] = "reasoning", ["elapsedMs"] = 6000 });
                Require(Field<Label>(view, "turnStatus").Text == "正在回复…", "Telemetry overwrote a visible reply.");
                deliver(new JObject { ["event"] = "message_complete", ["text"] = "本次示例结果已核对。" }); deliver(new JObject { ["event"] = "error", ["message"] = "测试错误" }); deliver(new JObject { ["event"] = "run_end", ["success"] = false, ["session"] = new JObject() });
                Require(Field<Label>(panel, "status").Text == "", "The same error is duplicated in the footer after the turn ends.");
                var uiThread = Thread.CurrentThread.ManagedThreadId; var previous = SynchronizationContext.Current; SynchronizationContext.SetSynchronizationContext(null);
                try { var tools = new ArcMapTools(null, form); var check = Task.Run(() => tools.DispatchHost(async () => { Require(Thread.CurrentThread.ManagedThreadId == uiThread, "Host action did not start on the UI thread."); await Task.Delay(25); Require(Thread.CurrentThread.ManagedThreadId == uiThread, "An async host action resumed on the wrong thread."); return new JObject { ["passed"] = true }; })); Require((bool)Complete(check)["passed"], "Host dispatch failed."); }
                finally { SynchronizationContext.SetSynchronizationContext(previous); }
                var external = Path.Combine(folder, "external-inputs"); Directory.CreateDirectory(external); File.WriteAllText(Path.Combine(external, "fixture.tif"), "file-discovery fixture, not real raster data");
                var discovery = Complete(new ArcMapTools(null, form).Execute("gis_find_data", new JObject { ["directory"] = external }, new JObject { ["researchRoot"] = Path.Combine(folder, "other-project") }, Array.Empty<string>()));
                Require((string)discovery["root"] == external && (discovery["items"] as JArray)?.Count == 1, "User-supplied data directory was replaced by the associated project root.");
                var history = StableHistory();
                return new JObject { ["passed"] = true, ["liveInference"] = thinking, ["toolStatePreserved"] = true, ["replyStatePreserved"] = true, ["unsupportedReplyRetracted"] = true, ["hostStaAcrossAwait"] = true, ["history"] = history, ["scope"] = "isolated actual WinForms handlers and dispatch; synthetic model/GIS events, no user project edits" };
            }
        }
        private static JObject StableHistory()
        {
            using (var form = new Surface { Location = new Point(-20000, -20000), ClientSize = new Size(355, 650), ShowInTaskbar = false })
            using (var view = new ConversationView { Dock = DockStyle.Fill }) {
                form.Controls.Add(view); form.Show();
                view.BeginMessage("user"); view.AppendText("上一轮任务"); view.BeginTurn(); view.StartTool("old-tool", "读取文件", new JObject(), "read"); view.FinishTool("old-tool", false, new JObject());
                view.BeginMessage("assistant"); view.AppendText("**上一轮答复**，保持这段内容及其排版。"); view.FinishTurn(new JObject { ["durationMs"] = 1000, ["success"] = true }); Application.DoEvents();
                var flow = Field<FlowLayoutPanel>(view, "flow"); var previous = flow.Controls.Cast<Control>().Last(control => control.GetType().Name == "MessageCard");
                var content = Field<RichTextBox>(previous, "content"); var handle = content.Handle; var changes = 0; var resizes = 0;
                content.TextChanged += (_, e) => changes++; content.SizeChanged += (_, e) => resizes++;
                var summary = flow.Controls.OfType<ConversationView.TurnSummaryButton>().Single(); var collapsed = summary.Expanded;
                view.BeginMessage("user"); view.AppendText("现在开始下一轮任务"); view.BeginTurn(); view.BeginMessage("assistant");
                for (var i = 0; i < 40; i++) { view.AppendText("新一轮正在输出真实进度和内容。\n"); view.SetTurnStatus("正在回复… " + i); Application.DoEvents(); }
                Require(changes == 0 && resizes == 0 && content.Handle == handle, "Streaming the next turn rebuilt or resized the previous native message.");
                Require(summary.Expanded == collapsed, "Starting another task changed the previous process folding state.");
                form.ClientSize = new Size(260, 650); Application.DoEvents(); Require(resizes > 0, "Historical layout cache prevented a real width change from reflowing.");
                return new JObject { ["sameNativeMessageHandle"] = true, ["oldTextChangesDuringNextTurn"] = changes, ["oldResizesDuringNextTurn"] = 0, ["realWidthChangeStillReflows"] = true, ["oldCollapsePreserved"] = true };
            }
        }
        private static void PumpInput() { for (var i = 0; i < 5; i++) Application.DoEvents(); }
        internal static JObject InputScroll(string folder)
        {
            var cases = new JArray();
            foreach (var width in new[] { 260, 355, 740 }) foreach (var scale in new[] { 1f, 1.25f, 1.5f }) foreach (var started in new[] { false, true })
            using (var form = new Surface { Location = new Point(-20000, -20000), StartPosition = FormStartPosition.Manual, ClientSize = new Size(width, 907), ShowInTaskbar = false })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                panel.Font = new Font(panel.Font.FontFamily, panel.Font.Size * scale); form.Controls.Add(panel); form.Show(); Call(panel, "LayoutConversation", started); PumpInput();
                var input = Field<CueTextBox>(panel, "input"); var commands = Field<Panel>(panel, "commands"); var scroll = Field<InputScrollBar>(panel, "inputScrollBar");
                input.Text = "短任务"; PumpInput(); Require(!input.VerticalScrollVisible, "A short input retained a scroll bar.");
                var handle = input.Handle; var commandBounds = commands.Bounds;
                var longText = string.Concat(Enumerable.Repeat("检查本地栅格的坐标系并处理，结果保存到本项目目录。F:/example/data/source.tif；", 35));
                input.Text = longText; input.Select(input.TextLength, 0); PumpInput();
                Require(input.VerticalScrollVisible, "Wrapped long input has no native right scroll bar.");
                Require((NativeStyle(input.Handle, -16) & 0x00200000) == 0 && scroll.Width == scroll.GutterWidth && scroll.ThumbBounds.Width >= scroll.Width - 2 * Math.Max(1, (int)Math.Round(input.DeviceDpi / 96d)), "The old native gutter remains, or the compact thumb is too thin.");
                Require(!scroll.CanSelect, "Dragging the scroll thumb can steal input focus.");
                Require(input.Handle == handle && input.SelectionStart == input.TextLength, "Showing the input scroll bar recreated the editor or moved its selection.");
                Require(commands.Bounds == commandBounds && input.Parent != commands, "Long input moved the fixed model/permission/send row.");
                var last = input.GetPositionFromCharIndex(input.TextLength - 1); Require(last.Y >= 0 && last.Y + input.Font.Height <= input.ClientSize.Height + 3, "Typing left the current input line outside the visible editor.");
                var bottom = EditorMessage(handle, 0x00CE, IntPtr.Zero, IntPtr.Zero).ToInt32(); Require(bottom > 0, "Long input cannot scroll to the last line.");
                EditorMessage(handle, 0x020A, new IntPtr(120 << 16), IntPtr.Zero); PumpInput();
                var wheel = EditorMessage(handle, 0x00CE, IntPtr.Zero, IntPtr.Zero).ToInt32();
                if (SystemInformation.MouseWheelScrollLines != 0) Require(wheel < bottom, "The mouse wheel did not scroll within the long editor.");
                EditorMessage(handle, 0x0115, new IntPtr(6), IntPtr.Zero); PumpInput();
                Require(EditorMessage(handle, 0x00CE, IntPtr.Zero, IntPtr.Zero).ToInt32() == 0, "The native scrollbar cannot reach the first line.");
                var thumb = scroll.ThumbBounds;
                Call(scroll, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, scroll.Width / 2, thumb.Top + thumb.Height / 2, 0));
                Call(scroll, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, scroll.Width / 2, scroll.Height - 1, 0));
                Call(scroll, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, scroll.Width / 2, scroll.Height - 1, 0)); PumpInput();
                Require(EditorMessage(handle, 0x00CE, IntPtr.Zero, IntPtr.Zero).ToInt32() > 0, "Dragging the compact thumb did not scroll the actual editor.");
                EditorMessage(handle, 0x0115, new IntPtr(6), IntPtr.Zero); PumpInput();
                input.AppendText("\r\n补充：输出名称可以自行确定。"); input.Select(input.TextLength, 0); PumpInput();
                Require(EditorMessage(handle, 0x00CE, IntPtr.Zero, IntPtr.Zero).ToInt32() > 0, "Editing after manual scrolling did not reveal the caret.");
                if (scale == 1f && width == 355 || width == 260 && scale == 1.5f) using (var image = new Bitmap(panel.Width, panel.Height)) { panel.DrawToBitmap(image, panel.ClientRectangle); image.Save(Path.Combine(folder, "long-" + width + "-font" + (int)(scale * 100) + (started ? "-chat" : "-start") + ".png")); }
                input.Text = "短任务"; PumpInput(); Require(!input.VerticalScrollVisible && input.Handle == handle && commands.Bounds == commandBounds, "Shortening the input did not hide its bar in place.");
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["started"] = started, ["shortHidden"] = true, ["wrappedLongScrolls"] = true, ["wheelMovesEditor"] = SystemInformation.MouseWheelScrollLines != 0, ["thumbDragMovesEditor"] = true, ["gutterWidth"] = scroll.GutterWidth, ["thumbWidth"] = scroll.ThumbBounds.Width, ["caretVisible"] = true, ["fixedCommandRow"] = true, ["sameNativeHandle"] = true, ["actualDpi"] = input.DeviceDpi });
            }
            return new JObject { ["passed"] = true, ["cases"] = cases, ["scope"] = "actual offscreen WinForms input, native scroll and wheel messages; no desktop input or GIS/model task" };
        }
        internal static JObject WorkerHeartbeat(string folder)
        {
            var location = Path.GetDirectoryName(typeof(GeoprocessWorker).Assembly.Location); Require(location.StartsWith("F:\\Temp\\GISAgent-recovery-", StringComparison.OrdinalIgnoreCase), "Only the copied validation worker may be replaced.");
            var script = Path.Combine(location, "gp_worker.py"); var old = File.Exists(script) ? File.ReadAllBytes(script) : null;
            try { File.WriteAllText(script, "import sys,time,json\ntime.sleep(2.2)\nwith open(sys.argv[2],'w') as f: json.dump({'fixture':True},f)\n"); var updates = new List<string>(); var result = Complete(GeoprocessWorker.Execute(new JObject { ["engine"] = "gdal", ["timeoutSeconds"] = 8 }, CancellationToken.None, updates.Add)); Require((bool?)result["fixture"] == true && updates.Count >= 1 && updates[0].Contains("已用时"), "An active worker provides no heartbeat."); return new JObject { ["passed"] = true, ["updates"] = new JArray(updates), ["scope"] = "own sleeping Python worker fixture, not a GIS computation" }; }
            finally { if (old == null) File.Delete(script); else File.WriteAllBytes(script, old); }
        }
    }
}
