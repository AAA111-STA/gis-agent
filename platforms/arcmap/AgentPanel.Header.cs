using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using IDockableWindowManager = ESRI.ArcGIS.Framework.IDockableWindowManager;
using UIDClass = ESRI.ArcGIS.esriSystem.UIDClass;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private readonly HeaderIconButton moreButton = new HeaderIconButton("more", "对话菜单");
        private readonly HeaderIconButton exportButton = new HeaderIconButton("share", "导出对话");
        private readonly HeaderIconButton artifactsButton = new HeaderIconButton("artifacts", "输出内容与来源");
        private readonly HeaderIconButton workspaceButton = new HeaderIconButton("workspace", "显示标签页");
        private Form workspacePreview;
        private WorkspacePanel workspace;
        private AnalyticsDashboardForm analyticsWindow;
        private TerminalGisBridge terminalBridge;
        private object bridgeDocument;
        private string bridgeDocumentToken = Guid.NewGuid().ToString("N");
        private readonly ContextMenuStrip conversationMenu = new ContextMenuStrip(), bottomMenu = new ContextMenuStrip();
        private readonly ToolStripDropDown artifactMenu = new ToolStripDropDown { Padding = new Padding(1), AutoClose = true };
        private PopupAnchorToggle conversationToggle, bottomToggle, artifactToggle;
        private void InitializeHeader(Panel header)
        {
            conversationToggle = new PopupAnchorToggle(conversationMenu, moreButton); bottomToggle = new PopupAnchorToggle(bottomMenu, settingsButton); artifactToggle = new PopupAnchorToggle(artifactMenu, artifactsButton);
            var right = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 132, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            foreach (var button in new[] { moreButton, exportButton, artifactsButton, workspaceButton }) { right.Controls.Add(button); hints.SetToolTip(button, button.AccessibleName); }
            newTask.AutoSize = false; newTask.Text = "新任务"; newTask.Size = new Size(68, 30); newTask.Location = new Point(8, 6); newTask.FlatStyle = FlatStyle.Flat; newTask.FlatAppearance.BorderSize = 0;
            header.Controls.Add(newTask); header.Controls.Add(right);
            header.Resize += (_, e) => {
                var height = Math.Max(30, Font.Height + 13); newTask.SetBounds(header.Padding.Left, header.Padding.Top, Math.Max(58, TextRenderer.MeasureText(newTask.Text, Font).Width + 16), height);
                var available = Math.Max(104, header.ClientSize.Width - header.Padding.Horizontal - newTask.Width - 8);
                var iconWidth = Math.Max(24, Math.Min(height, (available - 8) / 4)); right.Width = iconWidth * 4 + 8;
                foreach (Control button in right.Controls) { button.Margin = new Padding(1, 0, 1, 0); button.Size = new Size(iconWidth, height); } right.Height = height;
            };
            moreButton.Click += (_, e) => ShowConversationMenu(); exportButton.Click += (_, e) => ExportConversation(); artifactsButton.Click += (_, e) => ShowArtifacts(); workspaceButton.Click += (_, e) => ToggleWorkspace();
            hints.SetToolTip(workspaceButton, "显示／隐藏标签页 · Ctrl+Shift+B");
        }
        protected override bool ProcessCmdKey(ref System.Windows.Forms.Message message, Keys keys)
        {
            if (keys == Keys.Escape && messageEdit != null && !busy) { CancelSentMessageEdit(); return true; }
            if (keys == Keys.Escape && sidebar?.Expanded == true && ClientSize.Width < 620) { CloseSidebarOnNarrow(); return true; }
            if (keys == (Keys.Control | Keys.Shift | Keys.B)) { ToggleWorkspace(); return true; }
            if (keys == (Keys.Control | Keys.Oemcomma)) { if (!busy) ShowBottomMenu(); return true; }
            return base.ProcessCmdKey(ref message, keys);
        }
        private void ShowBottomMenu(bool show = true)
        {
            if (bottomToggle.CloseIfOpen()) return; var menu = bottomMenu; ClearMenu(menu);
            var account = menu.Items.Add(Environment.UserName + " · 本机用户"); account.Enabled = false;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("设置…", null, async (_, e) => await ShowSettings()).Enabled = !busy;
            menu.Items.Add("终端与智能体…", null, (_, e) => GetWorkspace().OpenTerminal());
            menu.Items.Add("帮助", null, (_, e) => {
                var text = "Monster Hero GIS Agent 是 ArcMap 内嵌智能体。\n\n顶部：新任务、对话菜单、导出、输出与来源、标签页。\n左下角：设置。\nEnter发送，Shift+Enter换行；Ctrl+Shift+B显示标签页。\n\n终端中的Codex、Claude Code、Gemini CLI使用各自的安装和账号。高级内核终端可在终端启动本地Web界面。\n外部CLI自身的文件／Shell权限由它管理，当前ArcMap工具仍经过插件批准检查。";
                MessageBox.Show(this, text, "Monster Hero GIS Agent 帮助", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
            menu.Items.Add("关于", null, (_, e) => MessageBox.Show(this, ProductBrand.Name + " " + typeof(AgentPanel).Assembly.GetName().Version + "\nArcMap · Monster Hero Agent Loop 本地内核\n基于 DeepSeek Harness（MIT）二次开发\n外部智能体通过交互终端启动。", "关于Monster Hero GIS Agent"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("卸载 Monster Hero GIS Agent…", null, (_, e) => UninstallProduct()).Enabled = !busy;
            if (show) ShowOwnedMenu(menu, settingsButton, true);
        }

        /// <summary>
        /// 从插件内卸载产品：先启动一个等待 ArcMap 退出的卸载进程，再关闭 ArcMap。
        /// 卸载脚本会拒绝在 ArcMap 运行时执行，因此不能直接调用。
        /// </summary>
        private void UninstallProduct()
        {
            var script = Path.Combine(AgentSettings.Root, "uninstall", "Uninstall-ArcMap.ps1");
            if (!File.Exists(script))
            {
                MessageBox.Show(this, "找不到卸载脚本，请在 Windows“设置 → 应用 → 已安装的应用”中卸载。", "卸载 Monster Hero GIS Agent", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var answer = MessageBox.Show(this, "卸载会关闭 ArcMap，并移除插件与运行组件；模型配置、会话记录和科研数据会保留。\n\n请先保存当前工程。确定继续吗？", "卸载 Monster Hero GIS Agent", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            var command = Path.Combine(Path.GetTempPath(), "MonsterHero-uninstall-" + Guid.NewGuid().ToString("N") + ".cmd");
            // 插件 DLL 在 ArcMap 运行期间被占用，必须等本进程退出后再让独立进程执行卸载。
            File.WriteAllText(command, "@echo off\r\n:wait\r\ntasklist /fi \"imagename eq ArcMap.exe\" | find /i \"ArcMap.exe\" >nul\r\nif not errorlevel 1 (\r\n  timeout /t 2 /nobreak >nul\r\n  goto wait\r\n)\r\npowershell.exe -NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -RemoveRuntime\r\n", Encoding.Default);
            Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + command + "\"") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
            PostMessage(Process.GetCurrentProcess().MainWindowHandle, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        private static void ShowOwnedMenu(ContextMenuStrip menu, Control anchor, bool above = false)
        {
            menu.Show(anchor, above ? new Point(0, -menu.GetPreferredSize(Size.Empty).Height) : new Point(Math.Max(0, anchor.Width - menu.GetPreferredSize(Size.Empty).Width), anchor.Height + 3));
        }
        private static void ClearMenu(ToolStripDropDown menu) { foreach (var item in menu.Items.Cast<ToolStripItem>().ToArray()) { item.Image?.Dispose(); item.Dispose(); } menu.Items.Clear(); }
        private string WorkspaceRoot()
        {
            SyncProject(); var path = (string)association["researchRoot"];
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) path = projectFile == null ? null : Path.GetDirectoryName(projectFile);
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) path = Path.Combine(AgentSettings.Root, "ArcMap", "workspace");
            Directory.CreateDirectory(path); return path;
        }
        private WorkspacePanel GetWorkspace()
        {
            if (workspace == null || workspace.IsDisposed) { workspace = new WorkspacePanel(WorkspaceRoot, () => new AgentPanel(hostApplication, gis == null), BridgeEnvironment);
                workspace.OutputCreated += path => UpdateConversationMetadata("manualOutputs", target => { var outputs = target["manualOutputs"] as JArray ?? new JArray(); if (!outputs.Values<string>().Contains(path, StringComparer.OrdinalIgnoreCase)) outputs.Add(path); target["manualOutputs"] = outputs; });
            }
            ShowWorkspace(true); return workspace;
        }
        private void ToggleWorkspace()
        {
            if (hostApplication == null) { if (workspacePreview?.Visible == true) workspacePreview.Hide(); else GetWorkspace(); return; }
            try {
                var dock = ((IDockableWindowManager)hostApplication).GetDockableWindow(new UIDClass { Value = "GisAgent_ArcMap_Workspace" });
                if (dock.IsVisible()) dock.Show(false); else GetWorkspace();
            } catch (Exception error) { DisplayError(error); }
        }
        private void ShowWorkspace(bool visible)
        {
            if (hostApplication != null) {
                WorkspaceDock.Content = workspace;
                var dock = ((IDockableWindowManager)hostApplication).GetDockableWindow(new UIDClass { Value = "GisAgent_ArcMap_Workspace" });
                WorkspaceDock.Attach(); dock.Show(visible); return;
            }
            if (workspacePreview == null || workspacePreview.IsDisposed) {
                workspacePreview = new Form { Text = "Monster Hero GIS Agent 工作区", ClientSize = new Size(740, 820), MinimumSize = new Size(300, 420), ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent };
                workspace.Dock = DockStyle.Fill; workspacePreview.Controls.Add(workspace);
                workspacePreview.FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; workspacePreview.Hide(); } };
            }
            workspacePreview.Show(this); workspacePreview.BringToFront();
        }
        private IDictionary<string, string> BridgeEnvironment()
        {
            if (terminalBridge == null) {
                terminalBridge = new TerminalGisBridge(this, () => {
                    SyncProject(); if (!ReferenceEquals(bridgeDocument, projectDocument)) { bridgeDocument = projectDocument; bridgeDocumentToken = Guid.NewGuid().ToString("N"); }
                    if (!File.Exists(Path.Combine(ConversationStore.DirectoryPath, (string)conversation["id"] + ".json"))) ConversationStore.Save(conversation, true);
                    return new JObject { ["conversationId"] = conversation["id"]?.DeepClone(), ["projectFile"] = projectFile, ["documentToken"] = bridgeDocumentToken, ["association"] = association.DeepClone(), ["cwd"] = WorkspaceRoot(), ["permissions"] = PermissionSettings() };
                }, hostApplication == null ? null : new ArcMapTools(hostApplication), () => AllReferences());
                terminalBridge.Completed += record => {
                    UpdateConversationMetadata("terminalOperations", target => { var records = target["terminalOperations"] as JArray ?? new JArray(); records.Add(record); target["terminalOperations"] = records; }, (string)record["conversationId"]);
                    if (!busy) status.Text = "终端GIS操作" + ((bool?)record["isError"] == true ? "未完成" : "已完成");
                };
            }
            return terminalBridge.EnvironmentValues();
        }
        private void UpdateConversationMetadata(string field, Action<JObject> change, string id = null)
        {
            id = id ?? (string)conversation["id"];
            try {
                var file = Path.Combine(ConversationStore.DirectoryPath, id + ".json");
                var target = File.Exists(file) ? ConversationStore.Read(id) : id == (string)conversation["id"] ? (JObject)conversation.DeepClone() : null;
                if (target == null) return; change(target); ConversationStore.Save(target, true);
                if (id == (string)conversation["id"]) conversation[field] = target[field]?.DeepClone();
            } catch (Exception error) { status.Text = "对话附加记录未保存：" + error.Message; }
        }
        private void ShowConversationMenu(bool show = true)
        {
            if (conversationToggle.CloseIfOpen()) return;
            BuildConversationMenu(conversationMenu, conversation);
            conversationMenu.Items.Add(new ToolStripSeparator());
            var history = conversationMenu.Items.Add("聊天记录…"); history.Enabled = !busy;
            history.Image = new Bitmap(18, 18); using (var graphic = Graphics.FromImage(history.Image)) { graphic.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; SidebarButton.DrawIcon(graphic, "history", new Rectangle(0, 0, 18, 18), SystemColors.WindowText); }
            history.Click += async (_, e) => { try { await ShowHistory(); RefreshSidebar(); } catch (Exception failure) { await SwitchToUi(); DisplayError(failure); } };
            if (show) ShowOwnedMenu(conversationMenu, moreButton);
        }
        private void BuildConversationMenu(ContextMenuStrip menu, JObject target)
        {
            ClearMenu(menu); var id = (string)target["id"];
            Func<bool> isCurrent = () => id == (string)conversation["id"];
            Func<JObject> read = () => isCurrent() ? conversation : ConversationStore.Read(id);
            Action<JObject> save = value => { ConversationStore.Save(value, true); if (isCurrent()) conversation = value; };
            Action<string, Func<Task>> add = (text, run) => { var item = menu.Items.Add(text); item.Image = ConversationMenuIcon(text); item.Enabled = !busy;
                if (text.StartsWith("删除", StringComparison.Ordinal)) item.ForeColor = Color.Firebrick;
                item.Click += async (_, e) => { try { await run(); } catch (Exception failure) { DisplayError(failure); } finally { RefreshSidebar(); } }; };
            add("重命名…", () => { var value = read(); var title = TextEntryDialog.Ask(this, "重命名对话", (string)value["title"]); if (!string.IsNullOrWhiteSpace(title)) { value["title"] = title.Trim(); save(value); } return Task.CompletedTask; });
            add((bool?)target["pinned"] == true ? "取消置顶" : "置顶聊天", () => { var value = read(); value["pinned"] = (bool?)value["pinned"] != true; save(value); return Task.CompletedTask; });
            add("创建聊天分支", async () => { if (!isCurrent()) { SaveConversation(); await RestoreConversation(read()); if (!isCurrent()) return; } await ForkConversation(); });
            var copy = (ToolStripMenuItem)menu.Items.Add("复制"); copy.Image = ConversationMenuIcon("复制");
            Action<string, Func<string>> copyItem = (text, get) => copy.DropDownItems.Add(text, null, (_, e) => { try { var value = get(); if (!string.IsNullOrEmpty(value)) Clipboard.SetText(value); } catch (Exception failure) { DisplayError(failure); } });
            copyItem("复制深度链接", () => { var value = read(); save(value); return ConversationLinks.Create(id); });
            copy.DropDownItems[0].Enabled = ConversationLinks.Available && (target["messages"] as JArray)?.Count > 0;
            copy.DropDownItems[0].ToolTipText = ConversationLinks.Available ? "打开本机保存的这条聊天；不会上传聊天内容。" : "安装当前完整包后启用本机聊天链接。";
            copyItem("复制为 Markdown", () => { var value = read(); return "# " + (string)value["title"] + Environment.NewLine + Environment.NewLine + ConversationText(value); });
            copyItem("复制工作目录", () => { if (isCurrent()) return WorkspaceRoot(); var value = read(); var root = (string)value["association"]?["researchRoot"]; if (!string.IsNullOrEmpty(root)) return root;
                var file = (string)value["projectFile"]; return !string.IsNullOrEmpty(file) ? Path.GetDirectoryName(file) : Path.Combine(AgentSettings.Root, "ArcMap", "workspace"); });
            add((bool?)target["archived"] == true ? "取消归档" : "归档", async () => { var value = read(); value["archived"] = (bool?)value["archived"] != true; save(value); if (isCurrent() && (bool?)value["archived"] == true) await NewTask(); });
            add("删除…", async () => {
                if (MessageBox.Show(this, "删除这条聊天记录？科研文件和地图数据会保留。原始智能体会话文件保留。", "删除对话", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
                var active = isCurrent(); if (active) conversation = ConversationStore.New(projectFile); ConversationStore.Delete(id); if (active) await NewTask();
            });
            menu.Items.Add(new ToolStripSeparator());
            var move = (ToolStripMenuItem)menu.Items.Add("移至项目"); move.Enabled = !busy;
            Func<JObject, Task> assign = async project => { if (isCurrent()) await MoveConversation(project); else { var value = read(); value["association"] = project?.DeepClone() ?? new JObject(); value["workProjectId"] = project?["id"]?.DeepClone(); save(value); } RefreshSidebar(); };
            foreach (var item in WorkProjects.List().OfType<JObject>()) { var project = (JObject)item.DeepClone(); move.DropDownItems.Add((string)project["name"], null, async (_, e) => { try { await assign(project); } catch (Exception failure) { DisplayError(failure); } }); }
            if (move.DropDownItems.Count == 0) { var empty = move.DropDownItems.Add("尚未添加项目"); empty.Enabled = false; }
            add("从项目中移除", () => assign(null));
            menu.Items.Add(new ToolStripSeparator()); add("历史对话…", ShowHistory);
            add("空间统计图表窗口…", () => { OpenAnalyticsDashboard(); return Task.CompletedTask; });
            add("分析处理记录…", () => { Directory.CreateDirectory(AnalysisRecords.Folder); GetWorkspace().OpenPath(AnalysisRecords.Folder); return Task.CompletedTask; });
            add("导出处理报告 (Markdown)…", () => { ExportProcessingReport(read()); return Task.CompletedTask; });
        }

        private void ExportProcessingReport(JObject value)
        {
            using (var save = new SaveFileDialog { Filter = "Markdown 文件 (*.md)|*.md", FileName = "GIS处理报告-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".md", Title = "导出处理报告" })
            {
                if (save.ShowDialog(this) != DialogResult.OK) return;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("# " + ((string)value?["title"] ?? "GIS 分析处理报告"));
                sb.AppendLine();
                sb.AppendLine("- 导出时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                var root = (string)value?["association"]?["researchRoot"];
                if (!string.IsNullOrEmpty(root)) sb.AppendLine("- 工作目录：`" + root + "`");
                sb.AppendLine();
                sb.AppendLine("## 对话与处理过程");
                sb.AppendLine();
                sb.AppendLine(ConversationText(value));
                File.WriteAllText(save.FileName, sb.ToString(), new System.Text.UTF8Encoding(false));
                status.Text = "已导出处理报告：" + Path.GetFileName(save.FileName);
            }
        }

        private async void OpenAnalyticsDashboard(string specFile = null)
        {
            try
            {
                if (analyticsWindow == null || analyticsWindow.IsDisposed)
                {
                    analyticsWindow = new AnalyticsDashboardForm();
                    analyticsWindow.LocateRequested += payload => Post(() => LocateFromPayload(payload));
                    analyticsWindow.StatusMessage += msg => Post(() => status.Text = msg);
                    analyticsWindow.AnalysisRequested += async payload => {
                        if (busy || gisExecuting) { MessageBox.Show(analyticsWindow, "当前GIS任务仍在执行，请结束后再更新分析。", "图表分析"); return; }
                        SetBusy(true,"正在更新图表分析…");
                        try {
                            var request=ArcMapTools.ReadAnalyticsRequest((string)payload["analysisId"]);
                            foreach(var field in new[]{"fields","xField","yField","where","dataKind"}) if(payload[field]!=null)request[field]=payload[field].DeepClone();
                            request["parentAnalysisId"]=payload["analysisId"]?.DeepClone();
                            var result=await gis.Execute("gis_analytics",request,association,AllReferences());
                            if(result["analyticsFile"]?.Type==JTokenType.String)await analyticsWindow.ShowSpecFile((string)result["analyticsFile"]);
                        } catch(Exception error){MessageBox.Show(analyticsWindow,error.Message,"分析未完成");}
                        finally { SetBusy(false); }
                    };
                }
                if (!analyticsWindow.Visible) analyticsWindow.Show(this);
                analyticsWindow.WindowState = FormWindowState.Normal;
                analyticsWindow.BringToFront();
                if (!string.IsNullOrWhiteSpace(specFile)) await analyticsWindow.ShowSpecFile(specFile);
            }
            catch (Exception error) { DisplayError(error); }
        }

        private void LocateFromPayload(JObject payload)
        {
            if (gis == null || payload == null) return;
            try
            {
                var args = new JObject
                {
                    ["layerName"] = payload["layerName"]?.DeepClone(),
                    ["where"] = payload["where"]?.DeepClone(),
                    ["objectIds"] = payload["objectIds"]?.DeepClone(),
                    ["select"] = true,
                    ["flash"] = true,
                };
                var res = gis.LocateFeatures(args);
                var count = (int?)res["matchedCount"] ?? 0;
                status.Text = count > 0
                    ? "已在地图高亮定位：" + (string)res["layer"] + "（" + count + " 个矢量要素）"
                    : "已在地图定位到图层：" + (string)res["layer"];
            }
            catch (Exception error) { status.Text = "定位失败：" + error.Message; }
        }

        private void LocateFromQuery(string query)
        {
            if (gis == null || string.IsNullOrWhiteSpace(query)) return;
            var parts = query.TrimStart('?').Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries);
            var payload = new JObject();
            foreach (var part in parts)
            {
                var eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var k = Uri.UnescapeDataString(part.Substring(0, eq)).ToLowerInvariant();
                var v = Uri.UnescapeDataString(part.Substring(eq + 1));
                if (k == "layer" || k == "layername") payload["layerName"] = v;
                else if (k == "where") payload["where"] = v;
                else if (k == "oid" || k == "oids" || k == "objectid" || k == "objectids" || k == "fid" || k == "fids")
                {
                    var arr = payload["objectIds"] as JArray ?? new JArray();
                    foreach (var s in v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                        if (int.TryParse(s.Trim(), out var oid) && !arr.Values<int>().Contains(oid)) arr.Add(oid);
                    if (arr.Count > 0) payload["objectIds"] = arr;
                }
            }
            LocateFromPayload(payload);
        }
        private static Image ConversationMenuIcon(string text)
        {
            var bitmap = new Bitmap(16, 16); using (var graphic = Graphics.FromImage(bitmap)) using (var pen = new Pen(text.StartsWith("删除", StringComparison.Ordinal) ? Color.Firebrick : SystemColors.WindowText, 1.1f)) {
                graphic.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                if (text.StartsWith("删除", StringComparison.Ordinal)) { graphic.DrawLine(pen, 3, 4, 13, 4); graphic.DrawRectangle(pen, 5, 5, 7, 9); graphic.DrawLine(pen, 6, 2, 10, 2); }
                else if (text.Contains("重命名")) { graphic.DrawLine(pen, 3, 12, 12, 3); graphic.DrawLine(pen, 4, 14, 14, 4); graphic.DrawLine(pen, 3, 12, 3, 14); }
                else if (text.Contains("置顶")) { graphic.DrawPolygon(pen, new[] { new Point(7, 2), new Point(13, 7), new Point(10, 8), new Point(8, 11), new Point(5, 8), new Point(2, 7) }); graphic.DrawLine(pen, 7, 10, 3, 14); }
                else if (text.Contains("分支")) { graphic.DrawLine(pen, 4, 2, 4, 13); graphic.DrawLines(pen, new[] { new Point(4, 8), new Point(12, 8), new Point(12, 3) }); graphic.DrawEllipse(pen, 2, 1, 4, 4); graphic.DrawEllipse(pen, 10, 1, 4, 4); }
                else if (text.Contains("复制")) { graphic.DrawRectangle(pen, 2, 2, 9, 9); graphic.DrawRectangle(pen, 5, 5, 9, 9); }
                else if (text.Contains("窗口")) { graphic.DrawRectangle(pen, 2, 3, 12, 11); graphic.DrawLine(pen, 2, 6, 14, 6); }
                else { graphic.DrawRectangle(pen, 3, 4, 11, 9); graphic.DrawLine(pen, 3, 2, 9, 2); }
            } return bitmap;
        }
        private string ConversationText() => ConversationText(conversation);
        private static string ConversationText(JObject value) => string.Join(Environment.NewLine + Environment.NewLine, (value["messages"] as JArray ?? new JArray()).OfType<JObject>().Where(item => item["text"] != null).Select(item => (string)item["text"]));
        private async Task MoveConversation(JObject project)
        {
            if (project != null && !ConfirmProjectTrust((string)project["researchRoot"])) return;
            WorkProjects.Select(project); association = project == null ? new JObject() : (JObject)project.DeepClone();
            conversation["association"] = association.DeepClone(); conversation["workProjectId"] = project?["id"]?.DeepClone();
            ConversationStore.Save(conversation, true); RefreshContextLabel(); if (runtime?.Running == true) await InitializeRuntime();
        }
        private void ExportConversation()
        {
            using (var picker = new SaveFileDialog { Filter = "Markdown对话|*.md|JSON记录|*.json", FileName = "Monster Hero GIS Agent 对话.md", OverwritePrompt = true }) {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(picker.FileName, picker.FilterIndex == 2 ? conversation.ToString() : "# " + (string)conversation["title"] + Environment.NewLine + Environment.NewLine + ConversationText(), new UTF8Encoding(false)); status.Text = "对话已导出"; }
                catch (Exception error) { DisplayError(error); }
            }
        }
        private async Task ForkConversation()
        {
            SaveConversation(); await EnsureRuntime(); var result = await runtime.Request("fork_session");
            var branch = (JObject)conversation.DeepClone(); branch["parentConversationId"] = conversation["id"]?.DeepClone(); branch["id"] = Guid.NewGuid().ToString("N"); branch["title"] = (string)conversation["title"] + " · 分支";
            branch["createdUtc"] = DateTime.UtcNow.ToString("O"); branch["agentSession"] = result["result"]?.DeepClone(); branch["archived"] = false; branch["pinned"] = false;
            ConversationStore.Save(branch, true); await RestoreConversation(branch);
        }
        private async Task OpenConversationWindow(JObject selected, bool parallel = false, string initialPrompt = null)
        {
            SaveConversation(); var saved = (JObject)selected.DeepClone();
            var window = new Form { Text = (string)saved["title"], ClientSize = new Size(410, 760), MinimumSize = new Size(280, 480), ShowInTaskbar = true, StartPosition = parallel ? FormStartPosition.WindowsDefaultLocation : FormStartPosition.CenterParent };
            var panel = new AgentPanel(hostApplication, gis == null) { Dock = DockStyle.Fill }; window.Controls.Add(panel);
            if (!parallel) Enabled = false;
            window.FormClosing += (_, e) => { if (panel.busy) { e.Cancel = true; MessageBox.Show(window, "请先停止当前任务，再关闭窗口。", "任务运行中"); } };
            // 关闭子窗口只刷新列表，不再把主面板回滚到打开窗口时的旧快照，避免“关掉窗口却退回旧对话”。
            window.FormClosed += (_, e) => { if (!parallel) Enabled = true; RefreshSidebar(); };
            sideChats.Add(window); window.FormClosed += (_, e) => sideChats.Remove(window); window.Show(this); await panel.RestoreConversation(saved);
            if (!string.IsNullOrWhiteSpace(initialPrompt))
            {
                panel.input.Text = initialPrompt;
                _ = panel.SendOrStop();
            }
        }

        internal async Task<JObject> HandleSpecialistWindows(JObject args)
        {
            var action = ((string)args["action"] ?? "list").ToLowerInvariant();
            var projectId = (string)association["id"];
            var root = (string)association["researchRoot"];
            if (action == "list")
            {
                var items = new JArray();
                foreach (var entry in ConversationStore.List().OfType<JObject>())
                {
                    var match = (!string.IsNullOrEmpty(projectId) && (string)entry["workProjectId"] == projectId)
                        || (!string.IsNullOrEmpty(root) && string.Equals((string)entry["researchRoot"], root, StringComparison.OrdinalIgnoreCase));
                    if (!match) continue;
                    items.Add(new JObject
                    {
                        ["id"] = entry["id"],
                        ["title"] = entry["title"],
                        ["specialistRole"] = entry["specialistRole"] ?? "",
                        ["messageCount"] = entry["messageCount"] ?? 0,
                        ["updatedUtc"] = entry["updatedUtc"],
                    });
                }
                return new JObject { ["action"] = "list", ["count"] = items.Count, ["windows"] = items };
            }
            if (action == "read")
            {
                var id = (string)args["conversationId"];
                if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("请提供 conversationId。");
                var conv = ConversationStore.Read(id);
                var msgs = (conv["messages"] as JArray ?? new JArray()).OfType<JObject>()
                    .Where(m => (string)m["kind"] == "message" || string.IsNullOrEmpty((string)m["kind"]))
                    .Reverse()
                    .Take(6)
                    .Reverse()
                    .Select(m => new JObject { ["role"] = m["role"], ["text"] = ((string)m["text"] ?? "").Length > 1200 ? ((string)m["text"]).Substring(0, 1200) + "…" : (string)m["text"] });
                return new JObject
                {
                    ["action"] = "read",
                    ["id"] = id,
                    ["title"] = conv["title"],
                    ["specialistRole"] = conv["specialistRole"] ?? "",
                    ["messages"] = new JArray(msgs),
                };
            }
            if (action == "spawn")
            {
                var sharedBrief = (string)args["sharedBrief"] ?? "";
                var specs = args["specialists"] as JArray ?? new JArray();
                if (specs.Count == 0) throw new ArgumentException("请至少指定一个专家窗口配置（specialists）。");
                var created = new JArray();
                foreach (var spec in specs.OfType<JObject>().Take(6))
                {
                    var role = (string)spec["role"] ?? "专项专家";
                    var title = (string)spec["title"] ?? role;
                    var taskText = (string)spec["task"] ?? "";
                    var autoStart = (bool?)spec["autoStart"] ?? true;
                    var openWindow = (bool?)spec["openWindow"] ?? true;

                    var conv = ConversationStore.New(projectFile);
                    conv["title"] = "[" + role + "] " + title;
                    conv["association"] = association.DeepClone();
                    conv["workProjectId"] = association["id"]?.DeepClone();
                    conv["specialistRole"] = role;
                    conv["coordinatorId"] = conversation?["id"]?.DeepClone();
                    if (!string.IsNullOrWhiteSpace(sharedBrief)) conv["sharedBrief"] = sharedBrief;
                    ConversationStore.Save(conv, true);

                    var fullPrompt = (string.IsNullOrWhiteSpace(sharedBrief) ? "" : "【总控共享背景与约定】\n" + sharedBrief + "\n\n")
                        + "【你的专家角色】" + role + "\n"
                        + (string.IsNullOrWhiteSpace(taskText) ? "" : "【专项任务】\n" + taskText);

                    if (openWindow)
                    {
                        await OpenConversationWindow(conv, true, autoStart && !string.IsNullOrWhiteSpace(taskText) ? fullPrompt : null);
                    }
                    created.Add(new JObject
                    {
                        ["id"] = conv["id"],
                        ["title"] = conv["title"],
                        ["role"] = role,
                        ["opened"] = openWindow,
                        ["autoStarted"] = openWindow && autoStart && !string.IsNullOrWhiteSpace(taskText),
                    });
                }
                RefreshSidebar();
                return new JObject { ["action"] = "spawn", ["spawned"] = created.Count, ["sharedBrief"] = sharedBrief, ["windows"] = created };
            }
            throw new ArgumentException("不支持的 gis_specialist_windows 操作：" + action);
        }
        private void ShowArtifacts(bool show = true)
        {
            if (artifactToggle.CloseIfOpen()) return; var popup = artifactMenu; ClearMenu(popup);
            var content = new ConversationArtifacts(conversation, attachments, path => GetWorkspace().OpenPath(path), () => { popup.Close(); Attach(); }, () => { popup.Close(); GetWorkspace().NewNote(); });
            content.Width = Math.Max(230, Math.Min(330, Width - 16));
            var host = new ToolStripControlHost(content) { Margin = Padding.Empty, Padding = Padding.Empty }; popup.Items.Add(host);
            if (show) popup.Show(artifactsButton, new Point(artifactsButton.Width - content.Width, artifactsButton.Height + 4));
        }
    }

    internal sealed class TextEntryDialog : Form
    {
        private readonly TextBox text = new TextBox { Dock = DockStyle.Top };
        private TextEntryDialog(string caption, string value)
        {
            Text = caption; ClientSize = new Size(360, 120); StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; Padding = new Padding(16); MinimizeBox = MaximizeBox = false;
            text.Text = value; Controls.Add(text); var okay = new Button { Text = "保存", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom }; Controls.Add(okay); AcceptButton = okay;
        }
        internal static string Ask(IWin32Window owner, string caption, string value) { using (var dialog = new TextEntryDialog(caption, value)) return dialog.ShowDialog(owner) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.text.Text) ? dialog.text.Text.Trim() : null; }
    }

    public sealed class WorkspaceDock : ESRI.ArcGIS.Desktop.AddIns.DockableWindow
    {
        internal static WorkspacePanel Content; private static Panel host;
        internal static void Attach() { if (host != null && Content != null && Content.Parent != host) { host.Controls.Clear(); Content.Dock = DockStyle.Fill; host.Controls.Add(Content); } }
        protected override IntPtr OnCreateChild() { host = new Panel { Size = new Size(740, 820), BackColor = SystemColors.Window }; Attach(); return host.Handle; }
        protected override void Dispose(bool disposing) { if (disposing) { host?.Dispose(); host = null; } base.Dispose(disposing); }
    }
}
