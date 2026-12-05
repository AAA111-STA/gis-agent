using System;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class WorkspaceChecks
    {
        internal static JObject ScientificCharts(string folder,string fixtures)
        {
            var report=new JObject();
            using(var form=new AnalyticsDashboardForm { StartPosition=FormStartPosition.Manual,Location=new Point(-20000,-20000),ClientSize=new Size(1100,850) }) {
                JObject located=null;form.LocateRequested+=value=>located=(JObject)value.DeepClone();
                form.Show();Complete(form.ShowSpecFile(Path.Combine(fixtures,"violin-spec.json")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}),30);
                Func<string,JToken> evaluate=script=>JToken.Parse(Complete(form.ExecuteFigureScript(script),25));
                Action pump=()=>{var end=DateTime.UtcNow.AddMilliseconds(350);while(DateTime.UtcNow<end){Application.DoEvents();Thread.Sleep(15);}};
                var deadline=DateTime.UtcNow.AddSeconds(30);while(!form.IsReady&&DateTime.UtcNow<deadline){Application.DoEvents();Thread.Sleep(25);}Require(form.IsReady,"Scientific dashboard did not become ready.");pump();
                Require((int)evaluate("document.querySelectorAll('[data-role=violin]').length")==6,"Actual grouped violin contours are missing: "+evaluate("JSON.stringify(window.__figureErrors)"));
                Require((int)evaluate("document.querySelectorAll('[data-role=mean]').length")==6,"Data-derived mean diamonds are missing.");
                Require((int)evaluate("document.querySelectorAll('[data-role=group-label]').length")==0,"Reference research groups leaked into the default figure.");
                Complete(form.CaptureContent(Path.Combine(folder,"violin-default.png")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));
                evaluate("FigureEditor.open();true");
                Action<string,string> input=(key,value)=>evaluate("(()=>{const e=document.querySelector('[data-style='+"+Newtonsoft.Json.JsonConvert.SerializeObject(key)+"+']');e.closest('details').open=true;e.value="+Newtonsoft.Json.JsonConvert.SerializeObject(value)+";e.dispatchEvent(new Event('change',{bubbles:true}));return true;})()");
                input("fontFamily","Times New Roman");input("lineWidth","2");input("title","Measured distribution – editable figure");
                Require((string)evaluate("document.querySelector('[data-role=title]').textContent")=="Measured distribution – editable figure","Edited title was not rendered.");
                Require((string)evaluate("document.querySelector('[data-role=title]').getAttribute('font-family')")=="Times New Roman","Edited font was not rendered.");
                evaluate("document.querySelector('[data-role=median]').dispatchEvent(new MouseEvent('click',{bubbles:true}));true");
                evaluate("(()=>{const e=document.querySelector('[data-element=stroke-width]');e.value='4.5';e.dispatchEvent(new Event('change',{bubbles:true}));return true;})()");
                Require((string)evaluate("document.querySelector('[data-role=median]').getAttribute('stroke-width')")=="4.5","Individual element width did not change.");
                evaluate("FigureEditor.restore('undo');true");Require((string)evaluate("document.querySelector('[data-role=median]').getAttribute('stroke-width')")!="4.5","Undo did not restore the stroke.");
                evaluate("FigureEditor.restore('redo');true");Require((string)evaluate("document.querySelector('[data-role=median]').getAttribute('stroke-width')")=="4.5","Redo did not restore the custom stroke.");
                evaluate("document.getElementById('figureTemplateName').value='EvidenceStyle';document.getElementById('figureSaveTemplate').click();true");pump();
                Require((bool)evaluate("!!FigureEditor.snapshot().templates.EvidenceStyle"),"Template was not saved.");
                var svg=(string)evaluate("new XMLSerializer().serializeToString(FigureEditor.svgExport())");
                var figureSize=JObject.Parse((string)evaluate("JSON.stringify(FigureEditor.state())"));
                foreach(var format in new[]{"pdf","png","tiff"}) {
                    var exported=Complete(AnalyticsDashboardForm.ExportFigureToPath(new JObject{["format"]=format,["svg"]=svg,["widthMm"]=figureSize["widthMm"].DeepClone(),["heightMm"]=figureSize["heightMm"].DeepClone(),["dpi"]=300},Path.Combine(folder,"edited-violin."+format)),60);
                    Require(File.Exists((string)exported["output"])&&new FileInfo((string)exported["output"]).Length>1000,"Native export did not produce a real figure.");
                }
                File.WriteAllText(Path.Combine(folder,"edited-violin.svg"),svg,new UTF8Encoding(false));
                Complete(form.CaptureContent(Path.Combine(folder,"violin-editor.png")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));report["elementEditingUndoRedoTemplates"]=true;report["actualWorkerExports"]=new JArray("PDF","PNG","TIFF","SVG");
                Complete(form.ShowSpecFile(Path.Combine(fixtures,"correlation-spec.json")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));pump();
                Require((int)evaluate("document.querySelectorAll('[data-role=matrix-cell]').length")==75,"3D correlation matrix has incorrect cell faces.");
                Complete(form.CaptureContent(Path.Combine(folder,"correlation-3d-default.png")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));
                var before=(string)evaluate("Array.from(document.querySelectorAll('[data-cell=\"0,1\"]')).map(n=>n.getAttribute('points')).join('|')");
                input("method","spearman");input("heightMode","signed");input("viewYaw","60");
                var after=(string)evaluate("Array.from(document.querySelectorAll('[data-cell=\"0,1\"]')).map(n=>n.getAttribute('points')).join('|')");Require(before!=after,"Method/height/camera did not change real geometry.");
                Complete(form.CaptureContent(Path.Combine(folder,"correlation-3d.png")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));
                var multi=(string)evaluate("new XMLSerializer().serializeToString(FigureEditor.svgExport([0,1],2))");
                Complete(AnalyticsDashboardForm.ExportFigureToPath(new JObject{["format"]="pdf",["svg"]=multi,["widthMm"]=170,["heightMm"]=110,["dpi"]=300},Path.Combine(folder,"matrix-panels.pdf")),60);
                File.WriteAllText(Path.Combine(folder,"matrix-panels.svg"),multi,new UTF8Encoding(false));report["correlation3dMethodHeightCameraAndPanels"]=true;
                Complete(form.SelectTab(1).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));pump();Require((int)evaluate("document.querySelectorAll('rect[data-role=matrix-cell]').length")==25,"2D heatmap is not distinct from 3D extrusion.");
                Complete(form.ShowSpecFile(Path.Combine(fixtures,"pair-spec.json")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));pump();Require((int)evaluate("document.querySelectorAll('[data-role=point]').length")==120,"Pair scatter uses incorrect actual sample count.");
                var expectedOid=(int)evaluate("(()=>{const mode=document.getElementById('figureMode');mode.value='brush';mode.dispatchEvent(new Event('change'));const svg=document.querySelector('#chartStage svg'),node=svg.querySelector('[data-oid]'),p=svg.createSVGPoint();p.x=Number(node.dataset.cx);p.y=Number(node.dataset.cy);const screen=p.matrixTransform(svg.getScreenCTM()),stage=svg.parentElement;stage.setPointerCapture=()=>{};stage.onpointerdown({button:0,pointerId:1,clientX:screen.x-1,clientY:screen.y-1});stage.onpointerup({pointerId:1,clientX:screen.x+1,clientY:screen.y+1});return Number(node.dataset.oid);})()");pump();Require(located!=null&&(located["objectIds"] as JArray).Values<int>().Contains(expectedOid),"Brush selection lost the actual feature OID through the viewport transform.");report["brushToNativeLocatePayload"]=true;
                Complete(form.SelectTab(1).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));pump();Require((int)evaluate("document.querySelectorAll('[data-role=density-cell]').length")>20,"2D density bins were not rendered.");
                Complete(form.ShowSpecFile(Path.Combine(fixtures,"categorical-spec.json")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));pump();Require((int)evaluate("document.querySelectorAll('[data-role=bar]').length")==3,"Categorical raster ranking was not rendered.");
                var selectMethod=(bool)evaluate("document.getElementById('figureMethod').hidden");Require(selectMethod,"Irrelevant correlation controls remain visible.");
                form.ClientSize=new Size(480,730);pump();var layout=(JObject)JObject.Parse((string)evaluate("JSON.stringify({width:innerWidth,scroll:document.documentElement.scrollWidth,errors:window.__figureErrors})"));Require((int)layout["scroll"]<=(int)layout["width"]+1,"Narrow workbench overflows horizontally: "+layout);Require(((JArray)layout["errors"]).Count==0,"Browser raised errors: "+layout);report["narrowLayout"]=layout;
                Complete(form.CaptureContent(Path.Combine(folder,"narrow-editor.png")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}));
                form.ClosePermanently();
            }
            using(var reopened=new AnalyticsDashboardForm{StartPosition=FormStartPosition.Manual,Location=new Point(-20000,-20000),ClientSize=new Size(900,750)}) {
                reopened.Show();Complete(reopened.ShowSpecFile(Path.Combine(fixtures,"violin-spec.json")).ContinueWith(t=>{t.GetAwaiter().GetResult();return true;}),30);
                var end=DateTime.UtcNow.AddSeconds(30);while(!reopened.IsReady&&DateTime.UtcNow<end){Application.DoEvents();Thread.Sleep(20);}var settle=DateTime.UtcNow.AddMilliseconds(700);while(DateTime.UtcNow<settle){Application.DoEvents();Thread.Sleep(15);}
                var saved=JToken.Parse(Complete(reopened.ExecuteFigureScript("FigureEditor.state().fontFamily")));Require((string)saved=="Times New Roman","Saved style was not restored in a new native window.");reopened.ClosePermanently();report["persistedStylesRestored"]=true;
            }
            report["passed"]=true;report["scope"]="isolated actual WebView2/WinForms with real numeric fixtures and bundled Python exports; no desktop input or user GIS edits";return report;
        }
        private sealed class Surface : Form { protected override bool ShowWithoutActivation => true; }
        private static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
        private static T Complete<T>(Task<T> task, int seconds = 20)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds); while (!task.IsCompleted && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(15); }
            if (!task.IsCompleted) throw new TimeoutException("Workspace check timed out."); return task.GetAwaiter().GetResult();
        }
        internal static JObject Pty(string folder)
        {
            var stdout = new StringBuilder(); var ended = new TaskCompletionSource<int>();
            using (var terminal = new PseudoTerminal()) {
                terminal.Output += chunk => { lock (stdout) stdout.Append(chunk); }; terminal.Exited += code => ended.TrySetResult(code);
                terminal.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative", "cmd.exe"), "/d /q", folder, 80, 24);
                Thread.Sleep(800);
                terminal.Write("chcp 65001>nul\rset GIS_TERMINAL_STATE=GIS_STATE_PERSISTED\recho %GIS_TERMINAL_STATE%\recho 中文终端验证\r");
                var deadline = DateTime.UtcNow.AddSeconds(8); while (DateTime.UtcNow < deadline) { lock (stdout) if (stdout.ToString().Contains("GIS_STATE_PERSISTED") && stdout.ToString().Contains("中文终端验证")) break; Thread.Sleep(20); }
                terminal.Resize(100, 32); terminal.Write("exit\r"); Require(Complete(ended.Task) == 0, "PTY shell failed."); Thread.Sleep(150);
                var text = stdout.ToString(); File.WriteAllText(Path.Combine(folder, "pty-output.txt"), text); Require(text.Contains("GIS_STATE_PERSISTED") && text.Contains("中文终端验证"), "PTY lost state or Unicode output.");
            }
            var treeOutput = new StringBuilder();
            using (var terminal = new PseudoTerminal()) {
                terminal.Output += chunk => { lock (treeOutput) treeOutput.Append(chunk); };
                var command = "$child=Start-Process -FilePath ($PSHOME+'\\powershell.exe') -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 60' -WindowStyle Hidden -PassThru; Write-Output ('GIS_CHILD='+$child.Id); Start-Sleep -Seconds 60";
                terminal.Start(AgentCliCatalog.PowerShellPath(), "-NoLogo -NoProfile -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(command)), folder, 100, 24);
                var deadline = DateTime.UtcNow.AddSeconds(10); var childId = 0;
                while (DateTime.UtcNow < deadline) { lock (treeOutput) { var match = System.Text.RegularExpressions.Regex.Match(treeOutput.ToString(), @"GIS_CHILD=(\d+)"); if (match.Success) { childId = int.Parse(match.Groups[1].Value); break; } } Thread.Sleep(30); }
                Require(childId > 0, "PTY did not start its isolated child.");
                using (var rootProcess = Process.GetProcessById(terminal.ProcessId)) using (var childProcess = Process.GetProcessById(childId)) {
                    terminal.Dispose(); Require(rootProcess.WaitForExit(4000) && childProcess.WaitForExit(4000), "Closing the terminal did not end its own process tree.");
                }
            }
            return new JObject { ["passed"] = true, ["nativeArchitecture"] = IntPtr.Size * 8, ["realConPty"] = true, ["stateAndUnicode"] = true, ["resizeAndExit"] = true, ["ownProcessTreeClosed"] = true };
        }
        internal static JObject Layout(string folder)
        {
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355, 740 }) using (var form = new Surface { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500), ClientSize = new Size(width, 820) }) {
                var panel = new WorkspacePanel(() => folder, () => new Label { Text = "Isolated test chat" }, () => new System.Collections.Generic.Dictionary<string, string>()) { Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, SystemFonts.MessageBoxFont.Size * scale) };
                form.Controls.Add(panel); form.Show(); Application.DoEvents();
                var tabs = (TabControl)typeof(WorkspacePanel).GetField("tabs", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(panel);
                var buttons = Descendants(tabs.SelectedTab).OfType<WorkspaceTile>().ToArray(); Require(buttons.Length == 4, "Landing tiles missing.");
                for (var i = 0; i < buttons.Length; i++) for (var j = i + 1; j < buttons.Length; j++) Require(!buttons[i].Bounds.IntersectsWith(buttons[j].Bounds), "Landing tiles overlap.");
                using (var image = new Bitmap(width, 820)) { panel.DrawToBitmap(image, panel.ClientRectangle); image.Save(Path.Combine(folder, "workspace-" + width + "-font" + (int)(scale * 100) + ".png")); }
                var original = tabs.TabCount; panel.NewTab(); Require(tabs.TabCount == original + 1, "New tab did not work.");
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["actualDpi"] = 96, ["fourInteractiveTiles"] = true, ["tabs"] = true });
                form.Close();
            }
            return new JObject { ["passed"] = true, ["cases"] = cases };
        }
        internal static JObject Header(string folder)
        {
            var initial = ConversationStore.New(null); ((JArray)initial["messages"]).Add(new JObject { ["role"] = "你", ["text"] = "原始消息" }); ConversationStore.Save(initial);
            var background = ConversationStore.Read((string)initial["id"]); background["terminalOperations"] = new JArray(new JObject { ["callId"] = "isolated-tool", ["name"] = "gis_project_context" }); ConversationStore.Save(background);
            ((JArray)initial["messages"]).Add(new JObject { ["role"] = "GIS Agent", ["text"] = "后续消息" }); ConversationStore.Save(initial);
            Require((ConversationStore.Read((string)initial["id"])["terminalOperations"] as JArray)?.Count == 1, "A chat save lost concurrent terminal metadata.");
            ConversationStore.Delete((string)initial["id"]); ConversationStore.Save(initial); Require(!File.Exists(Path.Combine(ConversationStore.DirectoryPath, (string)initial["id"] + ".json")), "Deleted chat was recreated by a stale view.");
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355, 740 }) using (var form = new Surface { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500), ClientSize = new Size(width, 820) }) {
                var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10 * scale) }; form.Controls.Add(panel); form.Show(); Application.DoEvents();
                var header = panel.Controls["ChatHeader"]; var icons = Descendants(header).OfType<HeaderIconButton>().ToArray(); Require(icons.Length == 4, "Header must contain four actual icon controls.");
                var controls = Descendants(header).OfType<Button>().ToArray(); var bounds = controls.Select(control => panel.RectangleToClient(control.RectangleToScreen(control.ClientRectangle))).ToArray();
                for (var i = 0; i < bounds.Length; i++) for (var j = i + 1; j < bounds.Length; j++) Require(!bounds[i].IntersectsWith(bounds[j]), "Header components overlap at " + width + "/" + scale + ": " + controls[i].AccessibleName + controls[i].Text + bounds[i] + " / " + controls[j].AccessibleName + controls[j].Text + bounds[j]);
                var settings = Descendants(panel).OfType<SettingsButton>().Single(); var gear = panel.RectangleToClient(settings.RectangleToScreen(settings.ClientRectangle)); Require(gear.Left < 14 && gear.Bottom > panel.Height - 12, "Settings must be at the lower left.");
                var method = typeof(AgentPanel).GetMethod("ShowConversationMenu", BindingFlags.NonPublic | BindingFlags.Instance); method.Invoke(panel, new object[] { false });
                var menu = (ContextMenuStrip)typeof(AgentPanel).GetField("conversationMenu", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(panel);
                Require(menu.Items.Cast<ToolStripItem>().Count(item => item.Text == "聊天记录…") == 1, "The relocated history menu entry is missing or duplicated.");
                var pin = menu.Items.Cast<ToolStripItem>().Single(item => item.Text == "置顶聊天"); pin.PerformClick(); method.Invoke(panel, new object[] { false }); Require(menu.Items.Cast<ToolStripItem>().Any(item => item.Text == "取消置顶"), "Pin action did not change actual state.");
                var current = (JObject)typeof(AgentPanel).GetField("conversation", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(panel); Require((bool?)ConversationStore.Read((string)current["id"])["pinned"] == true, "Pin was not persisted.");
                typeof(AgentPanel).GetMethod("ShowBottomMenu", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(panel, new object[] { false });
                typeof(AgentPanel).GetMethod("ShowArtifacts", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(panel, new object[] { false });
                using (var image = new Bitmap(width, 820)) { panel.DrawToBitmap(image, panel.ClientRectangle); image.Save(Path.Combine(folder, "header-" + width + "-font" + (int)(scale * 100) + ".png")); }
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["fourHeaderIcons"] = true, ["noOverlap"] = true, ["settingsLowerLeft"] = true, ["pinStatePersisted"] = true }); form.Close();
            }
            return new JObject { ["passed"] = true, ["cases"] = cases };
        }
        internal static JObject NativeBridge(string folder)
        {
            var previous = Environment.GetEnvironmentVariable("GIS_AGENT_RUNTIME");
            Environment.SetEnvironmentVariable("GIS_AGENT_RUNTIME", Path.Combine(Environment.CurrentDirectory, "runtime", "index.mjs"));
            try {
                using (var form = new Surface { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500) }) {
                    form.Show(); Application.DoEvents();
                    using (var bridge = new TerminalGisBridge(form, () => new JObject { ["cwd"] = folder, ["projectFile"] = "isolated.mxd", ["permissions"] = new JObject { ["mode"] = "ask" } }, null, () => new string[0])) {
                        var environment = bridge.EnvironmentValues(); var start = new ProcessStartInfo(environment["GIS_AGENT_NODE"], "\"" + environment["GIS_AGENT_MCP_ENTRY"] + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
                        foreach (var value in environment) start.EnvironmentVariables[value.Key] = value.Value;
                        using (var child = Process.Start(start)) {
                            child.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}"); var initialized = JObject.Parse(Complete(child.StandardOutput.ReadLineAsync())); Require(initialized["result"] != null, "Native bridge MCP handshake failed.");
                            child.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}"); var listed = JObject.Parse(Complete(child.StandardOutput.ReadLineAsync())); var tools = listed["result"]?["tools"] as JArray; Require(tools?.OfType<JObject>().Any(tool => (string)tool["name"] == "gis_project_context") == true, "Real native GIS metadata did not cross the private pipe.");
                            File.WriteAllText(Path.Combine(folder, "native-tools.json"), tools.ToString());
                            child.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"gis_project_context\",\"arguments\":{}}}"); var result = JObject.Parse(Complete(child.StandardOutput.ReadLineAsync())); Require((bool?)result["result"]?["isError"] == true, "The isolated test must not claim an ArcMap host exists.");
                            child.StandardInput.Close(); Require(child.WaitForExit(5000), "Bridge did not close after EOF.");
                            return new JObject { ["passed"] = true, ["nativePrivatePipe"] = true, ["metadataTools"] = tools.Count, ["correctlyRefusedAbsentArcMap"] = true, ["actualArcMapOperation"] = false };
                        }
                    }
                }
            } finally { Environment.SetEnvironmentVariable("GIS_AGENT_RUNTIME", previous); }
        }
        internal static JObject CliHelp(string folder)
        {
            var results = new JArray();
            foreach (var agent in AgentCliCatalog.Agents) {
                var id = (string)agent["id"]; var entry = AgentCliCatalog.Find(id);
                if (entry == null) { results.Add(new JObject { ["agent"] = id, ["installed"] = false, ["tested"] = false, ["reason"] = "CLI未安装，未执行账号或模型任务" }); continue; }
                var output = new StringBuilder(); var ended = new TaskCompletionSource<int>(); var working = Path.Combine(folder, id); Directory.CreateDirectory(working);
                var env = AgentCliCatalog.EnvironmentForTerminal(); var runtime = Path.Combine(Environment.CurrentDirectory, "runtime");
                env["GIS_AGENT_MCP_ENTRY"] = Path.Combine(runtime, "terminal-gis.mjs"); env["GIS_AGENT_PIPE"] = "gis-agent-" + new string('a', 32); env["CODEX_HOME"] = working; env["CLAUDE_CONFIG_DIR"] = working; env["DISABLE_AUTOUPDATER"] = "1";
                var node = (string)RuntimeLocation.Resolve()["node"];
                var command = "& " + AgentCliCatalog.QuotePowerShell(node) + " " + AgentCliCatalog.QuotePowerShell(Path.Combine(runtime, "cli-bootstrap.mjs")) + " --agent " + id + " --entry " + AgentCliCatalog.QuotePowerShell(entry) + " --session " + AgentCliCatalog.QuotePowerShell(working) + " -- " + (id == "codex" ? "--help" : "--version");
                using (var terminal = new PseudoTerminal()) {
                    terminal.Output += chunk => { lock (output) output.Append(chunk); }; terminal.Exited += code => ended.TrySetResult(code);
                    terminal.Start(AgentCliCatalog.PowerShellPath(), "-NoLogo -NoProfile -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(command)), working, 100, 32, env);
                    var exit = Complete(ended.Task, 25); Thread.Sleep(200); Require(exit == 0, id + " CLI did not accept the launcher: " + output);
                    File.WriteAllText(Path.Combine(folder, id + "-terminal.txt"), output.ToString()); results.Add(new JObject { ["agent"] = id, ["installed"] = true, ["tested"] = true, ["exitCode"] = exit, ["modelTurnExecuted"] = false });
                }
            }
            return new JObject { ["passed"] = true, ["agents"] = results, ["scope"] = "real ConPTY CLI help/version with isolated home directories, no authentication or paid model calls" };
        }
        private static System.Collections.Generic.IEnumerable<Control> Descendants(Control root) { foreach (Control item in root.Controls) { yield return item; foreach (var child in Descendants(item)) yield return child; } }
        internal static JObject WebTerminal(string folder)
        {
            using (var settings = new SettingsDialog(new JObject(), "assist", () => new JObject(), (_, __) => Task.CompletedTask, shellDiscovery: () => Task.FromResult(new JArray())))
                Require((string)settings.SelectedTerminal["shell"] == "cmd", "Fresh settings did not default to CMD.");
            using (var settings = new SettingsDialog(new JObject { ["terminal"] = new JObject { ["shell"] = "powershell" } }, "assist", () => new JObject(), (_, __) => Task.CompletedTask, shellDiscovery: () => Task.FromResult(new JArray())))
                Require((string)settings.SelectedTerminal["shell"] == "powershell", "An explicit saved shell preference was discarded.");
            using (var form = new Surface { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500), ClientSize = new Size(740, 650) }) {
                var workspace = new WorkspacePanel(() => folder, () => new Label(), AgentCliCatalog.EnvironmentForTerminal) { Dock = DockStyle.Fill };
                form.Controls.Add(workspace); form.Show(); workspace.OpenTerminal();
                var terminalPage = Descendants(workspace).OfType<TerminalWorkspace>().Single();
                var terminal = Complete(terminalPage.Ready, 30);
                try { Complete(terminal.Ready.ContinueWith(task => { task.GetAwaiter().GetResult(); return true; }), 30); } catch (Exception failure) { throw new InvalidOperationException(terminal.Diagnostic, failure); }
                terminal.SendInput("set GIS_WEB_STATE=GIS_WEB_STATE_KEPT\recho GIS_WEB_TERMINAL_中文\recho %GIS_WEB_STATE%\r"); string visible = ""; var deadline = DateTime.UtcNow.AddSeconds(12);
                while (DateTime.UtcNow < deadline) { Application.DoEvents(); visible = Complete(terminal.VisibleText()); if (visible.Split('\n').Any(line => line.Trim() == "GIS_WEB_TERMINAL_中文") && visible.Split('\n').Any(line => line.Trim() == "GIS_WEB_STATE_KEPT")) break; Thread.Sleep(40); }
                Require(visible.Split('\n').Any(line => line.Trim() == "GIS_WEB_TERMINAL_中文"), "Embedded CMD did not render the actual Unicode command result.");
                Require(visible.Split('\n').Any(line => line.Trim() == "GIS_WEB_STATE_KEPT"), "Embedded CMD did not retain shell state.");
                form.ClientSize = new Size(355, 650); Application.DoEvents(); Thread.Sleep(200); Complete(terminal.CaptureContent(Path.Combine(folder, "terminal-355.png")).ContinueWith(task => { task.GetAwaiter().GetResult(); return true; }));
                File.WriteAllText(Path.Combine(folder, "terminal-screen.txt"), visible); using (var image = new Bitmap(355, 650)) { workspace.DrawToBitmap(image, workspace.ClientRectangle); image.Save(Path.Combine(folder, "terminal-workspace-355.png")); } form.Close();
                var jsonAssembly = typeof(JToken).Assembly;
                return new JObject { ["passed"] = true, ["realWebViewAndConPty"] = true, ["shell"] = "cmd", ["freshSettingsDefaultCmd"] = true, ["savedShellPreserved"] = true,
                    ["unicodeOutputRendered"] = true, ["persistentShellState"] = true, ["directTerminalTile"] = true, ["resizedWidth"] = 355,
                    ["jsonAssembly"] = jsonAssembly.FullName, ["jsonFileVersion"] = FileVersionInfo.GetVersionInfo(jsonAssembly.Location).FileVersion,
                    ["formattingOnlyOverloadExists"] = typeof(JToken).GetMethod("ToString", new[] { typeof(Newtonsoft.Json.Formatting) }) != null };
            }
        }

        internal static JObject AnalyticsDashboard(string folder)
        {
            var spec = new JObject
            {
                ["version"] = 1,
                ["analysisType"] = "land_use_matrix",
                ["title"] = "两期土地利用转移矩阵 (2015 → 2020)",
                ["subtitle"] = "共 3 个地类 · 单位：ha · 总面积 1000",
                ["kpis"] = new JArray(
                    new JObject { ["label"] = "总面积 (ha)", ["value"] = 1000 },
                    new JObject { ["label"] = "转移面积 (ha)", ["value"] = 280 },
                    new JObject { ["label"] = "转移比例", ["value"] = "28%" },
                    new JObject { ["label"] = "主导流向", ["value"] = "耕地 → 建设用地" }
                ),
                ["charts"] = new JArray(
                    new JObject
                    {
                        ["id"] = "sankey",
                        ["tabLabel"] = "桑基图 (Sankey)",
                        ["type"] = "sankey",
                        ["title"] = "2015 → 2020 地类流转桑基图",
                        ["unit"] = "ha",
                        ["nodes"] = new JArray(
                            new JObject { ["id"] = "A:耕地", ["name"] = "耕地 (2015)", ["group"] = "耕地" },
                            new JObject { ["id"] = "A:林地", ["name"] = "林地 (2015)", ["group"] = "林地" },
                            new JObject { ["id"] = "B:耕地", ["name"] = "耕地 (2020)", ["group"] = "耕地" },
                            new JObject { ["id"] = "B:林地", ["name"] = "林地 (2020)", ["group"] = "林地" },
                            new JObject { ["id"] = "B:建设用地", ["name"] = "建设用地 (2020)", ["group"] = "建设用地" }
                        ),
                        ["links"] = new JArray(
                            new JObject { ["source"] = "A:耕地", ["target"] = "B:耕地", ["fromLabel"] = "耕地", ["toLabel"] = "耕地", ["value"] = 420, ["percent"] = 42, ["fromPercent"] = 70 },
                            new JObject { ["source"] = "A:耕地", ["target"] = "B:建设用地", ["fromLabel"] = "耕地", ["toLabel"] = "建设用地", ["value"] = 180, ["percent"] = 18, ["fromPercent"] = 30 },
                            new JObject { ["source"] = "A:林地", ["target"] = "B:林地", ["fromLabel"] = "林地", ["toLabel"] = "林地", ["value"] = 300, ["percent"] = 30, ["fromPercent"] = 75 },
                            new JObject { ["source"] = "A:林地", ["target"] = "B:建设用地", ["fromLabel"] = "林地", ["toLabel"] = "建设用地", ["value"] = 100, ["percent"] = 10, ["fromPercent"] = 25 }
                        ),
                    },
                    new JObject
                    {
                        ["id"] = "chord",
                        ["tabLabel"] = "弦图 (Chord)",
                        ["type"] = "chord",
                        ["title"] = "地类流转弦图",
                        ["unit"] = "ha",
                        ["nodes"] = new JArray(new JObject { ["name"] = "耕地" }, new JObject { ["name"] = "林地" }, new JObject { ["name"] = "建设用地" }),
                        ["links"] = new JArray(
                            new JObject { ["source"] = "耕地", ["target"] = "建设用地", ["value"] = 180 },
                            new JObject { ["source"] = "林地", ["target"] = "建设用地", ["value"] = 100 }
                        ),
                    }
                ),
                ["table"] = new JObject
                {
                    ["columns"] = new JArray(
                        new JObject { ["key"] = "fromClass", ["label"] = "2015地类" },
                        new JObject { ["key"] = "toClass", ["label"] = "2020地类" },
                        new JObject { ["key"] = "value", ["label"] = "转移面积(ha)", ["numeric"] = true }
                    ),
                    ["rows"] = new JArray(
                        new JObject { ["fromClass"] = "耕地", ["toClass"] = "建设用地", ["value"] = 180 },
                        new JObject { ["fromClass"] = "林地", ["toClass"] = "建设用地", ["value"] = 100 }
                    ),
                },
            };

            using (var form = new AnalyticsDashboardForm { StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500), ClientSize = new Size(880, 720) })
            {
                form.Show();
                Complete(form.ShowSpec(spec).ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }), 25);
                var deadline = DateTime.UtcNow.AddSeconds(25);
                while (!form.IsReady && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(25); }
                Require(form.IsReady, "AnalyticsDashboard WebView2 failed to report ready.");
                Thread.Sleep(350); Application.DoEvents();
                var sankeySummary = JObject.Parse(Complete(form.DomSummary(), 15));
                Require((int)sankeySummary["svgPaths"] >= 4 && (int)sankeySummary["tabs"] == 2 && (int)sankeySummary["rows"] == 2, "Sankey chart/table DOM not rendered: " + sankeySummary);
                Complete(form.CaptureContent(Path.Combine(folder, "analytics-sankey.png")).ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }), 15);
                Complete(form.SelectTab(1).ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }), 10);
                Thread.Sleep(250); Application.DoEvents();
                var chordSummary = JObject.Parse(Complete(form.DomSummary(), 15));
                Require((int)chordSummary["svgPaths"] >= 4, "Chord SVG paths missing: " + chordSummary);
                Complete(form.CaptureContent(Path.Combine(folder, "analytics-chord.png")).ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }), 15);
                form.ClosePermanently();
                return new JObject { ["passed"] = true, ["sankey"] = sankeySummary, ["chord"] = chordSummary };
            }
        }
    }
}
