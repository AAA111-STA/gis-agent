using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using ESRI.ArcGIS.ArcMapUI;
using IApplication = ESRI.ArcGIS.Framework.IApplication;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel : UserControl
    {
        private readonly ArcMapTools gis;
        private readonly ArcMapUIState state = new ArcMapUIState();
        private readonly Panel body = new Panel { Dock = DockStyle.Fill };
        private readonly Panel welcome = new Panel { Dock = DockStyle.Fill };
        private readonly Panel welcomeGroup = new Panel();
        private readonly TableLayoutPanel welcomeLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        private readonly TaskSuggestions taskSuggestions = new TaskSuggestions();
        private readonly Panel footer = new Panel { Dock = DockStyle.Bottom, Visible = false };
        private readonly Panel composer = new Panel { Dock = DockStyle.Fill };
        private readonly Panel projectRow = new Panel();
        private readonly ComposeSurface inputSurface = new ComposeSurface();
        private readonly Panel editor = new Panel();
        private readonly InputScrollBar inputScrollBar = new InputScrollBar { Visible = false };
        private readonly Panel commands = new Panel();
        private readonly CueTextBox input = new CueTextBox
        {
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, AutoVerticalScroll = true,
            BorderStyle = BorderStyle.None,
            AccessibleName = "分析任务",
            MaxLength = 100000,
            Hint = "输入问题或 GIS 任务…",
        };
        private readonly Label promptHint = new Label
        {
            AutoEllipsis = true, Text = "输入问题或 GIS 任务…",
            TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 2, 0, 4),
        };
        private readonly FlowLayoutPanel actions = new FlowLayoutPanel { WrapContents = false };
        private readonly Label heading = new Label
        {
            Text = "今天，想做什么？", TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill,
        };
        private readonly Label contextLabel = new Label { AutoEllipsis = true };
        private readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
        private readonly ConversationView transcript = new ConversationView { Dock = DockStyle.Fill, AccessibleName = "对话、操作与结果" };
        private readonly SendButton send = new SendButton();
        private readonly Button newTask = ActionButton("新任务");
        private readonly Button modelButton = ActionButton("模型");
        private readonly Button projectButton = ActionButton("项目");
        private readonly Button attachButton = ActionButton("＋");
        private readonly PermissionButton permissionButton = new PermissionButton();
        private readonly MicrophoneButton microphone = new MicrophoneButton();
        private SpeechInput speech;
        private readonly SettingsButton settingsButton = new SettingsButton();
        private readonly Button historyButton = ActionButton("历史");
        private LinkLabel suggestion;
        private readonly ToolTip hints = new ToolTip();
        private readonly ToolStripDropDown projectMenu = new ToolStripDropDown { LayoutStyle = ToolStripLayoutStyle.Flow, Padding = new Padding(1) };
        private readonly ContextMenuStrip modelMenu = new ContextMenuStrip();
        private readonly ContextMenuStrip permissionMenu = new ContextMenuStrip();
        private readonly PopupAnchorToggle projectPopup, modelPopup, permissionPopup;
        private string permissionMode = "ask";
        private Font roleFont;
        private Font headingFont;
        private readonly List<string> attachments = new List<string>();
        private readonly Dictionary<string, string> activeTools = new Dictionary<string, string>();
        private RuntimeClient runtime;
        private JObject model;
        private JArray mcpServers = new JArray();
        private JObject conversation;
        private JObject currentMetrics;
        private JObject turnOutcome;
        private JObject preferences = new JObject();
        private readonly System.Text.StringBuilder streamingReply = new System.Text.StringBuilder();
        // 把 Ollama 等逐 token 增量合并后再刷新界面，避免每个 token 都触发全文测量与重排。
        private readonly System.Text.StringBuilder pendingStreamText = new System.Text.StringBuilder();
        private System.Windows.Forms.Timer streamFlushTimer;
        private JObject association = new JObject();
        private string projectFile;
        private IMxDocument projectDocument;
        private IMxDocument runDocument;
        private string runId;
        private bool busy;
        private bool pausedTask;
        private bool closingPanel;
        private bool permissionChanging;
        private bool receivingText;
        private bool gisExecuting;
        private bool runEnded;
        // 模型切换因历史压缩失败后，在本轮结束时按当前模型重建会话上下文。
        private bool pendingContextRebuild;

        internal AgentPanel(IApplication application, bool preview = false)
        {
            hostApplication = application;
            projectPopup = new PopupAnchorToggle(projectMenu, projectButton);
            modelPopup = new PopupAnchorToggle(modelMenu, modelButton);
            permissionPopup = new PopupAnchorToggle(permissionMenu, permissionButton);
            gis = preview ? null : new ArcMapTools(application, this);
            if (gis != null)
            {
                gis.Progress += message => Post(() => { if (busy) RecordProgress(message); });
                gis.Activity += message => Post(() => { if (busy) transcript.SetTurnStatus(message); });
                gis.MapSelectionChanged += ctx => Post(() => UpdateLiveMapContext(ctx));
            }
            Name = "GisAgentChatPanel";
            DoubleBuffered = true; // 侧栏伸缩和面板切换会引发整块重绘，双缓冲减少闪烁和卡顿感。
            AutoScaleMode = AutoScaleMode.Font;
            Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10);
            Size = new Size(355, 650);
            var header = new Panel { Name = "ChatHeader", Dock = DockStyle.Top, Height = 44, Padding = new Padding(8, 5, 8, 5) };
            InitializeHeader(header);
            projectButton.AutoSize = false; projectButton.TextAlign = ContentAlignment.MiddleCenter;
            projectButton.Margin = new Padding(0, 1, 0, 2); projectButton.AutoEllipsis = true;
            projectRow.Controls.Add(projectButton); composer.Controls.Add(projectRow);

            actions.Margin = new Padding(0);
            commands.Controls.AddRange(new Control[] { attachButton, permissionButton, modelButton, microphone });
            commands.Controls.Add(send);
            editor.Controls.Add(input);
            editor.Controls.Add(inputScrollBar); input.AttachScrollBar(inputScrollBar); input.ScrollLayoutChanged += LayoutComposer;
            inputSurface.Controls.Add(editor);
            inputSurface.Controls.Add(commands);
            composer.Controls.Add(inputSurface);
            contextLabel.TextAlign = ContentAlignment.MiddleLeft;
            composer.Controls.Add(contextLabel);
            composer.Controls.Add(mapContextBar);
            composer.Controls.Add(referenceChips);
            Controls.Add(mentions);
            promptHint.Click += (_, args) => input.Focus();
            input.TextChanged += (_, args) => { UpdatePlaceholder(); UpdateMentions(); UpdateFollowUpControls(); };
            input.GotFocus += (_, args) => UpdatePlaceholder();
            input.LostFocus += (_, args) => UpdatePlaceholder();
            transcript.PasteToComposer += PasteConversationText;
            transcript.EditSentMessage += BeginSentMessageEdit;
            send.FlatStyle = FlatStyle.Flat;
            send.FlatAppearance.BorderSize = 0;
            send.UseVisualStyleBackColor = false;

            suggestion = new LinkLabel
            {
                Text = "了解当前工程", TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill,
                LinkBehavior = LinkBehavior.HoverUnderline, TabStop = true,
            };
            suggestion.LinkClicked += (_, args) =>
            {
                ShowProjectDetails();
            };
            suggestion.Dock = DockStyle.None;
            composer.Controls.Add(suggestion);
            var center = welcomeLayout;
            center.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            center.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            center.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            center.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            center.Controls.Add(heading, 0, 1);
            state.CenterComposer.Dock = DockStyle.Fill;
            center.Controls.Add(state.CenterComposer, 0, 2);
            taskSuggestions.Dock = DockStyle.Fill; taskSuggestions.Margin = new Padding(0, 12, 0, 0);
            taskSuggestions.Selected += text => {
                if (busy) { status.Text = "任务运行中，完成或停止后可使用任务建议。"; return; }
                if (string.IsNullOrWhiteSpace(input.Text)) input.Text = text; else input.AppendText(Environment.NewLine + text);
                input.SelectionStart = input.TextLength; input.Focus();
            };
            center.Controls.Add(taskSuggestions, 0, 3);
            InitializeWeather();
            welcomeGroup.Controls.Add(center);
            welcome.Controls.Add(welcomeGroup);
            body.Padding = new Padding(13, 0, 13, 0);
            body.Controls.Add(transcript);
            body.Controls.Add(welcome);
            footer.Padding = new Padding(13, 4, 13, 5);
            var indicator = new Panel { Name = "ChatBottomBar", Dock = DockStyle.Bottom, Height = 34, Padding = new Padding(6, 1, 9, 3) };
            settingsButton.Dock = DockStyle.Left; settingsButton.Width = 30;
            indicator.Controls.Add(status); indicator.Controls.Add(settingsButton);
            Controls.Add(body);
            Controls.Add(indicator);
            Controls.Add(footer);
            Controls.Add(header);
            InitializeFollowUps();
            transcript.QuoteSelectedText += AddQuotedText;
            transcript.AskAboutSelectedText += OpenSideChat;
            transcript.BookmarksChanged += values => UpdateConversationMetadata("bookmarks", target => target["bookmarks"] = new JArray(values));

            hints.SetToolTip(input, "输入问题或 GIS 任务。Enter 发送，Shift+Enter 换行；Ctrl+Enter 也可发送。");
            hints.SetToolTip(projectButton, "搜索、切换或新建项目文件夹");
            hints.SetToolTip(attachButton, "添加本次对话的文件引用");
            hints.SetToolTip(permissionButton, "选择工具执行前的批准方式");
            hints.SetToolTip(modelButton, "切换、添加和管理模型");
            roleFont = new Font(Font, FontStyle.Bold);
            UpdateHeadingFont();
            header.Height = Math.Max(46, Font.Height + 27);
            attachButton.AutoSize = permissionButton.AutoSize = modelButton.AutoSize = send.AutoSize = false;
            attachButton.MinimumSize = send.MinimumSize = new Size(28, 28);
            attachButton.Padding = send.Padding = Padding.Empty;
            permissionButton.Padding = modelButton.Padding = new Padding(2, 0, 2, 0);
            newTask.Click += async (_, args) => await NewTask();
            send.Click += async (_, args) => await SendOrStop();
            modelButton.Click += (_, args) => ShowModelMenu();
            attachButton.Click += (_, args) => Attach();
            permissionButton.Click += async (_, args) => await ShowPermissionMenu();
            microphone.Click += (_, args) => ToggleSpeech();
            hints.SetToolTip(microphone, "语音输入 · 再次点击停止，文字可编辑后发送");
            settingsButton.Click += (_, args) => ShowBottomMenu();
            hints.SetToolTip(settingsButton, "设置与帮助 · Ctrl+,");
            historyButton.Click += async (_, args) => await ShowHistory();
            transcript.AddOutputToMap += async path =>
            {
                if (busy) { status.Text = "任务运行中，完成或停止后可加入地图。"; return; }
                if (gis == null) { status.Text = "GIS 连接尚未就绪，无法加入地图。"; return; }
                SetBusy(true, "正在加入地图…");
                try { await gis.Execute("gis_add_to_map", new JObject { ["path"] = path }, association, attachments); status.Text = "已加入地图"; }
                catch (Exception error) { DisplayError(error); }
                finally { SetBusy(false); }
            };
            transcript.OpenAnalyticsRequested += path => OpenAnalyticsDashboard(path);
            transcript.LocateRequested += query => LocateFromQuery(query);
            transcript.LocatePayloadRequested += payload => LocateFromPayload(payload);
            transcript.RepairGeometryRequested += async layer => { if (busy) { status.Text = "任务运行中，完成或停止后可修复几何。"; return; } input.Text = "请使用 gis_repair_geometry 修复图层“" + layer + "”的几何拓扑问题。"; await SendOrStop(); };
            transcript.UnifyCrsRequested += async _ => { if (busy) { status.Text = "任务运行中，完成或停止后可统一坐标系。"; return; } input.Text = "当前工程存在多个不同坐标系，请检查各图层坐标系并协助统一重投影。"; await SendOrStop(); };
            transcript.RollbackRequested += async backupId =>
            {
                if (busy) { status.Text = "任务运行中，完成或停止后可撤销还原。"; return; }
                if (gis == null) { status.Text = "GIS 连接尚未就绪，无法撤销还原。"; return; }
                if (MessageBox.Show(this, "确定要使用快照 " + backupId + " 撤销还原数据吗？当前修改将被覆盖恢复为操作前状态。", "Monster Hero GIS Agent · 撤销还原确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                SetBusy(true, "正在还原备份数据…");
                try { await gis.Execute("gis_rollback", new JObject { ["action"] = "restore", ["backupId"] = backupId }, association, attachments); status.Text = "已还原操作前数据快照"; }
                catch (Exception error) { DisplayError(error); }
                finally { SetBusy(false); }
            };
            projectButton.Click += (_, args) => ShowProjectMenu();
            input.KeyDown += async (_, args) =>
            {
                if (input.IsImeComposing) return;
                if (ReferenceKey(args)) return;
                if (args.KeyCode != Keys.Enter || args.Shift || args.Alt) return;
                args.Handled = true;
                args.SuppressKeyPress = true;
                if (busy) await SubmitFollowUp(args.Control); else await SendOrStop();
            };
            mentions.MouseClick += (_, args) => SelectMention();
            welcome.Resize += (_, args) => PositionWelcome();
            composer.Resize += (_, args) => LayoutComposer();
            body.BorderStyle = BorderStyle.None;
            ReadSettings();
            RefreshContextLabel();
            conversation = ConversationStore.New(projectFile);
            InitializeSidebar();
            UpdateButtons();
            gis?.StartMapMonitor();
            LayoutConversation(false);
        }

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            ApplyTheme();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (heading == null) return;
            UpdateHeadingFont();
            var header = Controls["ChatHeader"];
            if (header != null) header.Height = Math.Max(46, Font.Height + 27);
            PositionWelcome();
        }

        private void UpdateHeadingFont()
        {
            var size = Font.Size + 4;
            var available = Math.Max(170, Width - 70);
            while (size > 11) { using (var measure = new Font(Font.FontFamily, size, FontStyle.Bold))
                if (TextRenderer.MeasureText(heading.Text, measure).Width <= available) break; size -= 0.5f; }
            var next = new Font(Font.FontFamily, size, FontStyle.Bold);
            // Control.Font keeps its old instance when the new font compares equal.
            // Disposing that instance would leave Label painting a dead GDI+ font.
            if (headingFont != null && headingFont.Equals(next))
            {
                next.Dispose();
                return;
            }
            var previous = headingFont;
            heading.Font = next;
            headingFont = next;
            previous?.Dispose();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyTheme();
        }

        private void ApplyTheme()
        {
            BackColor = SystemColors.Window;
            ForeColor = SystemColors.WindowText;
            transcript.BackColor = SystemColors.Window;
            transcript.ForeColor = SystemColors.WindowText;
            input.BackColor = SystemColors.Window;
            input.ForeColor = SystemColors.WindowText;
            promptHint.ForeColor = SystemColors.GrayText;
            promptHint.BackColor = SystemColors.Window;
            send.BackColor = SystemColors.WindowText;
            send.ForeColor = SystemColors.Window;
            suggestion.LinkColor = SystemColors.WindowText;
            suggestion.ActiveLinkColor = SystemColors.Highlight;
            contextLabel.ForeColor = SystemColors.WindowText;
            status.ForeColor = SystemColors.GrayText;
            inputSurface.Invalidate();
        }

        private static Button ActionButton(string title)
        {
            return new Button
            {
                Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(48, 27), Margin = new Padding(0, 0, 4, 3),
                Padding = new Padding(4, 0, 4, 0), UseVisualStyleBackColor = true,
            };
        }

        private void PositionWelcome()
        {
            if (welcomeLayout.RowStyles.Count < 4) return;
            var width = Math.Min(390, Math.Max(1, welcome.ClientSize.Width - 16));
            // The footer expands by a full row when its commands wrap.
            var available = state.Started ? footer.ClientSize.Width - footer.Padding.Horizontal : width;
            var commandHeight = CommandHeight(available);
            var editorHeight = input.Font.Height * (state.Started ? 3 : 4) + 10;
            var composeHeight = editorHeight + commandHeight + 82 + Font.Height + 18 + MapContextHeight + ReferenceHeight;
            footer.Height = composeHeight + footer.Padding.Vertical;
            var startersHeight = taskSuggestions.HeightForWidth(width) + 12;
            welcomeLayout.RowStyles[3].Height = startersHeight;
            var weatherHeight = (bool?)preferences["showWeather"] != false ? weatherBanner.HeightForWidth(width) + 10 : 0;
            welcomeLayout.RowStyles[0].Height = weatherHeight; weatherBanner.Visible = weatherHeight > 0;
            var height = composeHeight + 51 + startersHeight + weatherHeight;
            welcomeGroup.SetBounds(Math.Max(0, (welcome.ClientSize.Width - width) / 2),
                Math.Max(4, (welcome.ClientSize.Height - height) / 2), width, height);
            UpdateHeadingFont();
            LayoutComposer();
        }

        private int CommandHeight(int width)
        {
            return Math.Max(31, Font.Height + 12);
        }

        private void LayoutComposer()
        {
            if (closingPanel || IsDisposed || Disposing) return;
            if (composer.ClientSize.Width <= 0 || composer.ClientSize.Height <= 0) return;
            var width = composer.ClientSize.Width;
            var rowHeight = Font.Height + 18;
            projectRow.SetBounds(0, 0, width, rowHeight);
            projectButton.SetBounds(0, 0, Math.Min(width, TextRenderer.MeasureText(projectButton.Text, Font).Width + 27), Font.Height + 12);
            var surfaceHeight = Math.Max(50, composer.ClientSize.Height - rowHeight - 59 - MapContextHeight - ReferenceHeight);
            inputSurface.SetBounds(0, rowHeight, width, surfaceHeight);
            contextLabel.SetBounds(1, inputSurface.Bottom + 3, Math.Max(1, width - 2), 25);
            mapContextBar.SetBounds(0, contextLabel.Bottom + 1, width, MapContextHeight);
            referenceChips.SetBounds(0, mapContextBar.Bottom + (MapContextHeight > 0 ? 2 : 1), width, ReferenceHeight);
            suggestion?.SetBounds(0, referenceChips.Bottom + 1, width, 26);
            var commandHeight = CommandHeight(width);
            var contentWidth = Math.Max(1, width - 20);
            var editorHeight = Math.Max(20, surfaceHeight - commandHeight - 26);
            editor.SetBounds(10, 10, contentWidth, editorHeight);
            promptHint.SetBounds(0, 0, contentWidth, Font.Height + 6);
            // Hint overlays the first input line. The caret and text geometry
            // stay fixed when focus/text changes.
            var scrollWidth = inputScrollBar.GutterWidth;
            inputScrollBar.Visible = input.HasVerticalOverflow;
            inputScrollBar.SetBounds(contentWidth - scrollWidth, 0, scrollWidth, editorHeight);
            input.SetBounds(0, 0, Math.Max(1, contentWidth - (input.HasVerticalOverflow ? scrollWidth + 3 : 0)), editorHeight);
            promptHint.BringToFront();
            commands.SetBounds(10, surfaceHeight - commandHeight - 9, contentWidth, commandHeight);
            var square = Math.Min(commandHeight, contentWidth < 190 ? 28 : 34);
            var small = Math.Min(commandHeight, contentWidth < 190 ? 22 : contentWidth < 250 ? 27 : 30);
            var showContext = (bool?)preferences["showContextUsage"] ?? true;
            attachButton.MinimumSize = permissionButton.MinimumSize = modelButton.MinimumSize = send.MinimumSize = microphone.MinimumSize = Size.Empty;
            permissionButton.Text = (permissionMode == "full" ? "完全访问" : permissionMode == "assist" ? "帮我批准" : "请求批准") + " ▾";
            permissionButton.IconOnly = false;
            var permissionWidth = Math.Min(100, TextRenderer.MeasureText(permissionButton.Text, Font).Width + 12);
            if (contentWidth < 340) { permissionButton.Text = permissionMode == "full" ? "全权" : permissionMode == "assist" ? "自动" : "询问";
                permissionWidth = TextRenderer.MeasureText(permissionButton.Text, Font).Width + 8; }
            if (contentWidth < 230 || (showContext && contentWidth < 330)) { permissionButton.Text = ""; permissionButton.IconOnly = true; permissionWidth = small; }
            else permissionWidth += 19;
            modelButton.Font = contentWidth < 230 ? SystemFonts.MessageBoxFont : null;
            attachButton.SetBounds(0, 0, small, commandHeight);
            permissionButton.SetBounds(small + 3, 0, permissionWidth, commandHeight);
            microphone.SetBounds(contentWidth - square - small - 4, 0, small, commandHeight);
            send.SetBounds(contentWidth - square, 0, square, commandHeight);
            contextUsageBadge.ShowPercentage = contentWidth >= 220;
            var contextWidth = contextUsageBadge.ContentWidth;
            contextUsageBadge.SetBounds(microphone.Left - contextWidth - 2, 0, contextWidth, commandHeight);
            var modelLeft = permissionButton.Right + 5;
            var modelRight = (showContext ? contextUsageBadge.Left : microphone.Left) - 5;
            var modelWidth = Math.Min(Math.Max(20, modelRight - modelLeft), Math.Min(180, TextRenderer.MeasureText(modelButton.Text, modelButton.Font).Width + 16));
            modelButton.SetBounds(modelLeft, 0, modelWidth, commandHeight);
            modelButton.AutoEllipsis = true;
            UpdateFollowUpControls();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutSidebar();
            if (welcomeGroup != null && actions != null && state != null) PositionWelcome();
        }

        private void LayoutConversation(bool started)
        {
            state.Started = started;
            composer.Parent = started ? footer : state.CenterComposer;
            footer.Visible = started;
            transcript.Visible = started;
            welcome.Visible = !started;
            PositionWelcome();
        }

        private bool ColorfulWidgetsEnabled => (bool?)preferences["colorfulWidgets"] != false;

        private bool IsEnglish => string.Equals((string)preferences["uiLanguage"], "en", StringComparison.OrdinalIgnoreCase);

        private void ApplyLanguage()
        {
            var en = IsEnglish;
            heading.Text = en ? "What would you like to do?" : "今天，想做什么？";
            input.Hint = en ? "Ask a GIS question or describe a task..." : "输入问题或 GIS 任务…";
            suggestion.Text = en ? "Inspect current project" : "了解当前工程";
            newTask.Text = en ? "New Task" : "新任务";
            taskSuggestions?.SetEnglish(en);
            sidebar?.SetEnglish(en);
            UpdateButtons();
        }

        private void ReadSettings()
        {
            try
            {
                model = AgentSettings.ReadModel();
                preferences = AgentSettings.ReadPreferences();
                ApplyLanguage();
                weatherBanner.Configure(preferences["weatherLocation"] as JObject);
                transcript.MetricsVisible = (bool?)preferences["showUsage"] ?? true;
                transcript.ColorfulWidgets = ColorfulWidgetsEnabled;
                mcpServers = AgentSettings.ReadMcpServers();
                permissionMode = WorkProjects.PermissionMode;
                association = WorkProjects.Active() ?? new JObject();
                if (gis != null) SyncProject();
            }
            catch (Exception error)
            {
                model = model ?? new JObject();
                status.Text = error.Message;
            }
        }

        private bool SyncProject()
        {
            if (gis == null) return false;
            var file = gis.ProjectFile;
            var document = gis.Document;
            var changed = !ReferenceEquals(projectDocument, document) ||
                !string.Equals(projectFile, file, StringComparison.OrdinalIgnoreCase);
            if (!changed) return false;
            if (!ReferenceEquals(projectDocument, document) || projectFile != null)
            {
                attachments.Clear();
                contextReferences.Clear();
            }
            if (WorkProjects.List().Count == 0 && association["researchRoot"] == null) {
                var legacy = AgentSettings.ReadProject(file);
                if (Directory.Exists((string)legacy["researchRoot"])) {
                    legacy["name"] = Path.GetFileName(((string)legacy["researchRoot"]).TrimEnd('\\', '/'));
                    WorkProjects.Save(legacy); association = legacy;
                }
            }
            projectFile = file;
            projectDocument = document;
            RefreshContextLabel();
            return true;
        }

        private void RefreshContextLabel()
        {
            RefreshSidebar();
            var root = (string)association["researchRoot"];
            var gdbs = association["geodatabases"] as JArray ?? new JArray();
            var parts = new List<string> { string.IsNullOrEmpty(projectFile) ? "未保存的工程" : Path.GetFileName(projectFile) };
            if (gdbs.Count > 0) parts.Add(gdbs.Count == 1 ? Path.GetFileName((string)gdbs[0]) : gdbs.Count + " 个数据库");
            if (attachments.Count > 0) parts.Add(attachments.Count + " 个数据引用");
            contextLabel.Text = string.Join(" · ", parts);
            var name = (string)association["name"];
            projectButton.Text = string.IsNullOrEmpty(name) ? "项目 ▾" : name + " ▾";
            hints.SetToolTip(projectButton, root ?? "不在项目中工作");
            hints.SetToolTip(contextLabel, string.Join(Environment.NewLine,
                new[] { projectFile, root }.Concat(gdbs.Values<string>()).Concat(attachments).Where(value => !string.IsNullOrEmpty(value))));
            RefreshReferenceChips();
        }

        private void ShowProjectMenu()
        {
            if (projectPopup.CloseIfOpen()) return;
            if (busy) { status.Text = "任务运行中，完成或停止后可切换项目。"; return; }
            try {
                if (gis != null) SyncProject(); BuildProjectMenu(); ShowPopup(projectMenu, projectButton);
            } catch (Exception error) { DisplayError(error); }
        }
        private void BuildProjectMenu()
        {
            foreach (var item in projectMenu.Items.Cast<ToolStripItem>().ToArray()) item.Dispose(); projectMenu.Items.Clear();
            var projectList = WorkProjects.List();
            var activeRoot = ArcMapTools.SafeString(association?["researchRoot"]);
            if (!string.IsNullOrEmpty(activeRoot) && !projectList.OfType<JObject>().Any(p => string.Equals((string)p["researchRoot"], activeRoot, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty((string)association?["id"]) && (string)p["id"] == (string)association["id"]))
            {
                projectList = (JArray)projectList.DeepClone();
                projectList.Insert(0, association.DeepClone());
            }
            var chooser = new ProjectChooser(projectList, (string)association["id"], Math.Max(220, Math.Min(320, Width - 30)), Font);
            chooser.Selected += project => { projectMenu.Close(); BeginInvoke(new Action(async () => await SwitchWorkProject(project))); };
            chooser.CreateRequested += () => { projectMenu.Close(); BeginInvoke(new Action(() => {
                using (var dialog = new CreateProjectDialog((string)association["researchRoot"] ?? (string.IsNullOrEmpty(projectFile) ? null : Path.GetDirectoryName(projectFile)))) {
                    if (dialog.ShowDialog(this) == DialogResult.OK) { var value = dialog.Value; BeginInvoke(new Action(async () => await SwitchWorkProject(value))); }
                }
            })); };
            projectMenu.Padding = new Padding(1);
            var host = new ToolStripControlHost(chooser) { AutoSize = false, Size = chooser.Size, Padding = Padding.Empty, Margin = Padding.Empty };
            projectMenu.AutoSize = false;
            projectMenu.Items.Add(host);
            Action fit = () => {
                host.Size = chooser.Size; projectMenu.Size = new Size(chooser.Width + 2, chooser.Height + 2);
                if (projectMenu.Visible && state.Started) {
                    var point = projectButton.PointToScreen(Point.Empty); var area = Screen.FromControl(projectButton).WorkingArea;
                    projectMenu.Location = new Point(Math.Max(area.Left, Math.Min(point.X, area.Right - projectMenu.Width)), Math.Max(area.Top, point.Y - projectMenu.Height));
                }
            };
            chooser.PreferredSizeChanged += () => fit(); fit();
        }

        private void ShowProjectDetails()
        {
            try
            {
                using (var dialog = new ProjectDetailsDialog(gis?.Snapshot(association, AllReferences(), true) ?? new JObject { ["projectFile"] = projectFile }))
                    dialog.ShowDialog(this);
            }
            catch (Exception error) { DisplayError(error); }
        }

        private void PickFolder(bool database)
        {
            using (var picker = new FolderBrowserDialog
            {
                Description = database ? "选择实际存在的 .gdb 文件夹" : "选择科研项目目录",
                ShowNewFolderButton = false,
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                if (database && !string.Equals(Path.GetExtension(picker.SelectedPath), ".gdb", StringComparison.OrdinalIgnoreCase))
                {
                    DisplayError(new ArgumentException("请选择 .gdb 文件夹。"));
                    return;
                }
                UpdateAssociation(() =>
                {
                    if (database) AddDatabase(picker.SelectedPath);
                    else association["researchRoot"] = picker.SelectedPath;
                });
            }
        }

        private void PickDatabaseFile()
        {
            using (var picker = new OpenFileDialog
            {
                Filter = "个人或企业地理数据库 (*.mdb;*.sde)|*.mdb;*.sde",
                CheckFileExists = true,
            })
                if (picker.ShowDialog(this) == DialogResult.OK) UpdateAssociation(() => AddDatabase(picker.FileName));
        }

        private void AddDatabase(string path)
        {
            var list = association["geodatabases"] as JArray;
            if (list == null) { list = new JArray(); association["geodatabases"] = list; }
            if (!list.Values<string>().Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        }

        private void UpdateAssociation(Action change)
        {
            var previous = (JObject)association.DeepClone();
            try
            {
                change();
                AgentSettings.SaveProject(projectFile, association);
                RefreshContextLabel();
            }
            catch (Exception error) { association = previous; DisplayError(error); }
        }

        private void Attach()
        {
            try
            {
                SyncProject();
                using (var picker = new OpenFileDialog
                {
                    Filter = "数据、图片与研究文档|*.shp;*.tif;*.tiff;*.img;*.png;*.jpg;*.jpeg;*.webp;*.csv;*.tsv;*.geojson;*.gpkg;*.lyr;*.dbf;*.xlsx;*.docx;*.pdf;*.txt;*.md;*.py;*.r|所有文件|*.*",
                    Multiselect = true, CheckFileExists = true,
                })
                {
                    if (picker.ShowDialog(this) != DialogResult.OK) return;
                    foreach (var path in picker.FileNames)
                        if (!attachments.Contains(path, StringComparer.OrdinalIgnoreCase)) attachments.Add(path);
                    RefreshContextLabel();
                }
            }
            catch (Exception error) { DisplayError(error); }
        }

        private async Task EditModel(JObject initial = null, IWin32Window owner = null)
        {
            using (var dialog = new ModelDialog(initial ?? model))
            {
                if (dialog.ShowDialog(owner ?? this) != DialogResult.OK) return;
                var next = dialog.Value;
                SetBusy(true, "正在应用模型…");
                try
                {
                    await EnsureRuntime();
                    await ConfigureModel(next);
                    AgentSettings.SaveModel(next);
                    model = next;
                    status.Text = "模型已配置";
                }
                catch (Exception error) { DisplayError(error); }
                finally { SetBusy(false); }
            }
        }

        private async Task EnsureRuntime()
        {
            await SwitchToUi();
            if (runtime?.Running == true) return;
            runtime?.Dispose();
            RuntimeClient client;
            try { client = new RuntimeClient(); }
            catch (Exception error) when (error is IOException || error is System.ComponentModel.Win32Exception)
            {
                using (var dialog = new RuntimeLocationDialog(error.Message)) {
                    if (dialog.ShowDialog(this) != DialogResult.OK) throw;
                }
                client = new RuntimeClient();
            }
            runtime = client;
            client.EventReceived += message => Post(() =>
            {
                if (ReferenceEquals(runtime, client)) OnRuntimeEvent(client, message);
            });
            client.Exited += () => Post(() =>
            {
                if (!ReferenceEquals(runtime, client) || IsDisposed) return;
                if (busy)
                {
                    DisplayError(new IOException("Monster Hero 运行组件已退出。"));
                    runEnded = true;
                    FinishIfIdle();
                }
            });
            try
            {
                await client.WaitUntilReady();
                await SwitchToUi();
                await InitializeRuntime();
                if (!string.IsNullOrWhiteSpace((string)model?["modelId"])) await ConfigureModel(model);
            }
            catch
            {
                runtime = null;
                client.Dispose();
                throw;
            }
        }

        private async Task<JObject> InitializeRuntime()
        {
            await SwitchToUi();
            var version = FileVersionInfo.GetVersionInfo(Process.GetCurrentProcess().MainModule.FileName).FileVersion;
            var sessionFile = (string)ConversationStore.SessionInfo(conversation)?["file"];
            var reply = await runtime.Request("initialize", new JObject
            {
                ["host"] = new JObject { ["application"] = "arcmap", ["version"] = version },
                ["project"] = new JObject
                {
                    ["projectFile"] = projectFile, ["researchRoot"] = association["researchRoot"]?.DeepClone(),
                    ["geodatabases"] = association["geodatabases"]?.DeepClone() ?? new JArray(),
                },
                ["tools"] = ArcMapTools.Definitions(),
                ["execution"] = new JObject { ["toolDiscovery"] = true },
                ["permissions"] = PermissionSettings(),
                ["terminal"] = preferences["terminal"]?.DeepClone(),
                ["storage"] = new JObject { ["directory"] = ConversationStore.SessionDirectory },
                ["history"] = new JArray((conversation?["messages"] as JArray ?? new JArray()).OfType<JObject>()
                    .Where(item => item["role"]?.Type == JTokenType.String && item["text"]?.Type == JTokenType.String)
                    .Reverse().Take(24).Reverse().Select(item => new JObject { ["role"] = item["role"], ["text"] = ((string)item["text"]).Length > 8192 ? ((string)item["text"]).Substring(0, 8192) : (string)item["text"] })),
                ["sessionFile"] = !string.IsNullOrEmpty(sessionFile) && File.Exists(sessionFile) ? sessionFile : null,
                ["extensions"] = new JObject { ["directory"] = AgentSettings.ExtensionsDirectory,
                    ["mcpServers"] = mcpServers.DeepClone() },
            });
            await SwitchToUi();
            transcript.WorkspaceRoot = (string)reply["result"]?["cwd"];
            if (conversation != null) { conversation["agentSession"] = reply["result"]?.DeepClone(); conversation.Remove("piSession"); }
            return reply;
        }

        private Task<JObject> ConfigureModel(JObject value)
        {
            return runtime.Request("configure_model", new JObject { ["model"] = value });
        }

        private async Task ManageExtensions(IWin32Window owner = null)
        {
            SetBusy(true, "正在读取扩展…");
            try
            {
                await EnsureRuntime();
                using (var dialog = new ExtensionsDialog(runtime, mcpServers, value => mcpServers = value)) dialog.ShowDialog(owner ?? this);
                status.Text = "";
            }
            catch (Exception error) { DisplayError(error); }
            finally { SetBusy(false); }
        }

        private async Task ShowSettings()
        {
            preferences = AgentSettings.ReadPreferences();
            if (busy) { status.Text = "任务运行中，完成或停止后可打开设置。"; return; }
            try {
                using (var dialog = new SettingsDialog(preferences, permissionMode, () => model, async (owner, destination) => {
                    if (destination == "model") await EditModel(model, owner);
                    else if (destination == "models") await ManageModels(owner);
                    else if (destination == "extensions") await ManageExtensions(owner);
                    else if (destination == "weather") await PickWeatherCity(owner);
                    else if (destination == "terminal") using (var terminalDialog = new TerminalDialog(new JObject { ["projectFile"] = projectFile, ["researchRoot"] = association["researchRoot"]?.DeepClone() }, (owner as SettingsDialog)?.SelectedTerminal ?? preferences["terminal"] as JObject)) terminalDialog.ShowDialog(owner);
                }, () => preferences)) {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    if (dialog.PermissionMode != permissionMode) await ApplyPermissionMode(dialog.PermissionMode);
                    if (dialog.PermissionMode != permissionMode) return;
                    var next = dialog.Value;
                    if (runtime?.Running == true) await runtime.Request("set_terminal", new JObject { ["terminal"] = next["terminal"] });
                    var languageChanged = !string.Equals((string)preferences["uiLanguage"] ?? "zh", (string)next["uiLanguage"] ?? "zh", StringComparison.OrdinalIgnoreCase);
                    var networkChanged = !JToken.DeepEquals(preferences["network"], next["network"]);
                    AgentSettings.SavePreferences(next); preferences = next;
                    if (languageChanged)
                    {
                        ApplyLanguage();
                        if (runtime?.Running == true) await runtime.Request("set_language", new JObject { ["uiLanguage"] = (string)next["uiLanguage"] ?? "zh" });
                    }
                    if (networkChanged) { var previousRuntime = runtime; runtime = null; previousRuntime?.Dispose(); }
                    transcript.MetricsVisible = (bool?)next["showUsage"] ?? true;
                    transcript.ColorfulWidgets = (bool?)next["colorfulWidgets"] != false;
                    UpdateButtons(); RefreshLiveMapContextVisuals();
                    UpdateFollowUpControls(); PositionWelcome();
                    status.Text = IsEnglish ? "Settings saved" : "设置已保存";
                }
            } catch (Exception error) { DisplayError(error); }
        }

        private async Task NewTask()
        {
            await SwitchToUi();
            try
            {
                SetBusy(true, "正在新建任务…");
                JObject next = null;
                if (runtime?.Running == true) next = await runtime.Request("new_session");
                await SwitchToUi();
                ResetConversation();
                if (next != null) conversation["agentSession"] = next["result"]?.DeepClone();
                status.Text = "";
            }
            catch (Exception error) { await SwitchToUi(); DisplayError(error); }
            finally { await SwitchToUi(); SetBusy(false); }
        }

        private void ResetConversation()
        {
            CancelSentMessageEdit(false);
            SaveConversation();
            conversation = ConversationStore.New(projectFile);
            latestContext = null; queuedMessages.Clear(); UpdateQueueNotice();
            transcript.Clear();
            streamingReply.Clear();
            ResetStreamFlush();
            input.Clear();
            receivingText = false;
            attachments.Clear();
            contextReferences.Clear();
            RefreshContextLabel();
            LayoutConversation(false);
            input.Focus();
        }

        private async Task SendOrStop()
        {
            if (speech?.Listening == true) { speech.Stop(); microphone.Recording = false; microphone.Invalidate(); status.Text = ""; }
            if (busy)
            {
                if (runId == null || runtime?.Running != true) return;
                pausedTask = true;
                status.Text = "正在暂停…";
                send.Enabled = false;
                gis?.Cancel();
                try { await runtime.Request("abort"); }
                catch (Exception error) { DisplayError(error); }
                return;
            }
            var task = input.Text.Trim();
            var correction = messageEdit?.DeepClone() as JObject;
            if (task.Length == 0)
            {
                if (!pausedTask) return;
                task = "继续刚才未完成的任务。";
            }
            pausedTask = false;
            if (!string.IsNullOrEmpty((string)association["researchRoot"]) && !ConfirmProjectTrust((string)association["researchRoot"])) return;
            if (string.IsNullOrWhiteSpace((string)model?["modelId"]))
            {
                await EditModel();
                if (string.IsNullOrWhiteSpace((string)model?["modelId"])) return;
            }
            SetBusy(true);
            try
            {
                var changed = SyncProject();
                if (changed) ResetConversation();
                if (changed) correction = null;
                var context = new JObject
                {
                    ["projectFile"] = projectFile, ["activeMap"] = gis?.Document?.FocusMap?.Name,
                    ["uiLanguage"] = (string)preferences["uiLanguage"] ?? "zh",
                    ["researchRoot"] = association["researchRoot"]?.DeepClone(),
                    ["selectedLayer"] = gis?.SelectedContext(),
                    ["attachments"] = new JArray(AllReferences()),
                    ["references"] = contextReferences.DeepClone(),
                    ["recentTerminalGisOperations"] = new JArray((conversation["terminalOperations"] as JArray ?? new JArray()).OfType<JObject>().Reverse().Take(10).Select(item => new JObject {
                        ["tool"] = item["name"]?.DeepClone(), ["isError"] = item["isError"]?.DeepClone(), ["timeUtc"] = item["timeUtc"]?.DeepClone(),
                        ["outputs"] = ((item["result"] as JObject)?["outputs"] as JArray ?? new JArray()).DeepClone(), ["output"] = (item["result"] as JObject)?["output"]?.DeepClone(),
                    })),
                };
                runDocument = gis?.Document;
                if (correction != null && (string)correction["conversationId"] == (string)conversation["id"]) context["messageCorrection"] = correction;
                runId = Guid.NewGuid().ToString("N");
                currentMetrics = null;
                turnOutcome = null;
                inferenceProgress = null; lastMilestone = null;
                runEnded = false;
                LayoutConversation(true);
                transcript.BeginUpdate();
                try
                {
                    Append("你", task);
                    if (context["messageCorrection"] != null) ((JObject)((JArray)conversation["messages"]).Last)["correctionOf"] = correction["originalMessageId"]?.DeepClone();
                    transcript.BeginTurn();
                }
                finally
                {
                    transcript.EndUpdate();
                }
                transcript.ScrollToBottom();
                if ((string)conversation["title"] == "新对话") conversation["title"] = task.Length > 60 ? task.Substring(0, 60) + "…" : task;
                conversation["association"] = association.DeepClone();
                conversation["references"] = new JArray(attachments);
                conversation["contextReferences"] = contextReferences.DeepClone();
                conversation["model"] = new JObject { ["provider"] = model?["provider"], ["modelId"] = model?["modelId"] };
                SaveConversation();
                input.Clear();
                UpdateButtons();
                await EnsureRuntime();
                if (changed) await InitializeRuntime();
                await runtime.Request("prompt", new JObject { ["text"] = task, ["context"] = context }, runId);
                CancelSentMessageEdit(false);
            }
            catch (Exception error)
            {
                input.Text = task;
                var failedTurn = transcript.FinishTurn(new JObject { ["success"] = false });
                if (failedTurn != null) { ((JArray)conversation["messages"]).Add(new JObject { ["kind"] = "turn_end", ["value"] = failedTurn }); SaveConversation(); }
                DisplayError(error);
                runId = null;
                SetBusy(false);
            }
        }

        /// <summary>缓存流式增量，最多每 80ms 刷新一次界面。</summary>
        private void QueueStreamText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            pendingStreamText.Append(text);
            if (streamFlushTimer == null)
            {
                // WinForms Timer 在 UI 线程触发，可安全操作控件。
                streamFlushTimer = new System.Windows.Forms.Timer { Interval = 80 };
                streamFlushTimer.Tick += (_, __) => FlushStreamText();
            }
            if (!streamFlushTimer.Enabled) streamFlushTimer.Start();
        }

        /// <summary>把已缓存的增量一次性追加到对话，保证与工具事件、结束事件的先后顺序。</summary>
        private void FlushStreamText()
        {
            if (pendingStreamText.Length == 0)
            {
                streamFlushTimer?.Stop();
                return;
            }
            var text = pendingStreamText.ToString();
            pendingStreamText.Clear();
            transcript.SetTurnStatus("正在回复…");
            if (!receivingText) { AppendLabel("GIS Agent"); receivingText = true; }
            AppendText(text);
            streamingReply.Append(text);
        }

        /// <summary>清空未刷新的增量，用于撤回、新会话或面板关闭。</summary>
        private void ResetStreamFlush()
        {
            pendingStreamText.Clear();
            streamFlushTimer?.Stop();
        }

        private async void OnRuntimeEvent(RuntimeClient origin, JObject message)
        {
            if (closingPanel || IsDisposed || Disposing) return;
            if (runId == null || (string)message["runId"] != runId) return;
            try
            {
                switch ((string)message["event"])
                {
                    case "run_start": if (!transcript.HasActiveTurn) transcript.BeginTurn(); transcript.SetTurnStatus("正在思考…"); break;
                    case "model_request_start": var waiting = (JObject)message.DeepClone(); waiting["stage"] = "waiting"; waiting["elapsedMs"] = 0; ShowInferenceProgress(waiting); break;
                    case "model_request_progress": ShowInferenceProgress(message); break;
                    case "model_request_end": inferenceProgress = null; break;
                    case "message_retracted": ResetStreamFlush(); transcript.DiscardCurrentReply(); streamingReply.Clear(); receivingText = false; break;
                    case "message_delta":
                        transcript.SetTurnStatus("正在回复…");
                        QueueStreamText((string)message["text"]);
                        break;
                    case "message_complete":
                        FlushStreamText();
                        if (!receivingText) Append("GIS Agent", (string)message["text"]);
                        else { StoreMessage("GIS Agent", (string)message["text"]); }
                        streamingReply.Clear();
                        receivingText = false;
                        break;
                    case "tool_call": FlushStreamText(); await RunTool(origin, message); break;
                    case "approval_request":
                        transcript.SetTurnStatus("等待批准…");
                        transcript.SetToolStatus((string)message["callId"], "等待批准");
                        message["displayName"] = GisToolLabel((string)message["name"]);
                        transcript.RequestApproval(message, async allow => {
                            await origin.Request("approval_response", new JObject { ["approvalId"] = message["approvalId"], ["allow"] = allow });
                        }); break;
                    case "approval_resolved":
                        transcript.ResolveApproval(message);
                        transcript.SetToolStatus((string)message["callId"], (bool?)message["cancelled"] == true ? "已取消" : (bool?)message["allowed"] == true ? "已批准" : "已拒绝");
                        transcript.SetTurnStatus((bool?)message["allowed"] == true ? "已获批准，正在开始操作…" : "操作未获批准，正在整理答复…");
                        break;
                    case "permissions_changed":
                        var currentPermission = (string)message["mode"];
                        if (currentPermission == "ask" || currentPermission == "assist" || currentPermission == "full") { permissionMode = currentPermission; UpdateButtons(); }
                        break;
                    case "tool_authorized":
                        transcript.SetToolStatus((string)message["callId"], "正在执行");
                        transcript.SetTurnStatus(GisToolProgress((string)message["name"]));
                        break;
                    case "tool_start":
                        var startCall = (string)message["callId"];
                        var startName = (string)message["name"];
                        activeTools[startCall] = startName;
                        if (startName != "update_plan")
                        {
                            transcript.StartTool(startCall, GisToolLabel(startName), message["arguments"] as JObject ?? new JObject(), startName);
                            ((JArray)conversation["messages"]).Add(new JObject { ["kind"] = "tool", ["callId"] = startCall,
                                ["name"] = startName, ["arguments"] = message["arguments"]?.DeepClone() });
                        }
                        transcript.SetTurnStatus("正在准备" + GisToolLabel(startName) + "…");
                        break;
                    case "tool_end":
                        var call = (string)message["callId"];
                        if (activeTools.TryGetValue(call, out var tool))
                        {
                            transcript.FinishTool(call, (bool?)message["isError"] == true, message["result"]);
                            var record = conversation["messages"].OfType<JObject>().LastOrDefault(item => (string)item["callId"] == call);
                            if (record != null) { record["result"] = message["result"]?.DeepClone(); record["isError"] = message["isError"]?.DeepClone(); }
                            if ((bool?)message["isError"] != true && message["result"] is JObject toolResult && toolResult["analyticsFile"]?.Type == JTokenType.String)
                                OpenAnalyticsDashboard((string)toolResult["analyticsFile"]);
                            activeTools.Remove(call);
                            transcript.SetTurnStatus(activeTools.Count > 0 ? GisToolProgress(activeTools.Values.Last()) :
                                (bool?)message["isError"] == true ? "操作未完成，正在检查结果…" : "正在整理结果与后续步骤…");
                        }
                        break;
                    case "plan_update":
                        transcript.UpdatePlan(message);
                        ((JArray)conversation["messages"]).Add(new JObject { ["kind"] = "plan", ["value"] = message.DeepClone() });
                        break;
                    case "run_metrics":
                        currentMetrics = (JObject)message.DeepClone(); latestContext = message["context"] as JObject; transcript.SetMetrics(currentMetrics); if (inferenceProgress != null) ShowInferenceProgress(inferenceProgress); UpdateFollowUpControls(); break;
                    case "queued_message_started": FollowUpStarted(message); break;
                    case "queued_messages_cancelled": FollowUpsCancelled(message); break;
                    case "request_retry": transcript.SetTurnStatus("连接暂时中断，正在重试…"); break;
                    case "task_progress": RecordProgress((string)message["message"]); break;
                    case "analysis_record":
                        var analysisReport = (string)message["report"];
                        if (!string.IsNullOrEmpty(analysisReport)) UpdateConversationMetadata("manualOutputs", target => {
                            var outputs = target["manualOutputs"] as JArray ?? new JArray();
                            if (!outputs.Values<string>().Contains(analysisReport, StringComparer.OrdinalIgnoreCase)) outputs.Add(analysisReport);
                            target["manualOutputs"] = outputs;
                        });
                        break;
                    case "context_compacting": transcript.SetCompacting(); break;
                    case "context_compacted":
                        // irreducible：历史已压到比摘要还短，剩余的是系统提示、工具定义与保留的最近消息。
                        // 内核会继续本轮，这不是故障；提示用户调大模型上下文即可避免反复触发。
                        if ((bool?)message["success"] == false && (bool?)message["aborted"] != true)
                        {
                            if ((bool?)message["irreducible"] == true)
                                status.Text = "上下文已压缩到可保留的最小范围，任务继续；当前模型的上下文长度偏小，建议在 设置 → 模型 中调大。";
                            else if (!string.IsNullOrEmpty((string)message["error"]))
                                status.Text = "上下文压缩未完成：" + (string)message["error"];
                        }
                        transcript.SetTurnStatus("正在思考…"); break;
                    case "error":
                        FlushStreamText();
                        var rawError = (string)message["message"];
                        if (IsCompactionSwitchFailure(rawError))
                        {
                            // 切换模型前需要压缩历史；原模型不可用或摘要被截断时整轮都会失败。
                            // 记下标记，待本轮结束后按当前模型重建会话，避免这个问题反复出现。
                            pendingContextRebuild = true;
                            status.Text = "模型切换失败：历史压缩未完成，正在按当前模型重建本对话的上下文…";
                            break;
                        }
                        DisplayError(new InvalidOperationException(ReadableRuntimeError(rawError))); break;
                    case "run_end":
                        FlushStreamText(); ResetStreamFlush();
                        turnOutcome = new JObject { ["success"] = (bool?)message["success"] == true, ["aborted"] = (bool?)message["aborted"] == true };
                        if (streamingReply.Length > 0) { StoreMessage("GIS Agent", streamingReply.ToString()); streamingReply.Clear(); }
                        if (currentMetrics != null) { ((JArray)conversation["messages"]).Add(new JObject { ["kind"] = "metrics", ["value"] = currentMetrics.DeepClone() }); currentMetrics = null; }
                        conversation["agentSession"] = message["session"]?.DeepClone();
                        SaveConversation();
                        if ((bool?)message["aborted"] == true) Append("GIS Agent", "任务已停止。");
                        status.Text = "";
                        runEnded = true;
                        FinishIfIdle();
                        break;
                }
            }
            catch (Exception error) { DisplayError(error); }
        }

        private async Task RunTool(RuntimeClient origin, JObject message)
        {
            var call = (string)message["callId"];
            var name = (string)message["name"];
            var args = message["arguments"] is JObject arguments ? (JObject)arguments.DeepClone() : new JObject();
            if (name == "gis_execute_tool" || name == "gis_project_raster" || name == "gis_copy_raster") { args["clientCallId"] = call; args["addOutputs"] = true; }
            if (name == "gis_run_recipe") args["clientCallId"] = call;
            var caption = GisToolLabel(name);
            activeTools[call] = name;
            transcript.SetTurnStatus(GisToolProgress(name));
            gisExecuting = true;
            JToken result;
            var failed = false;
            try
            {
                // Return control so ArcMap can paint the tool step before using ArcObjects.
                await Task.Yield();
                await SwitchToUi();
                if (runEnded || !ReferenceEquals(origin, runtime) || !ReferenceEquals(runDocument, gis.Document))
                    throw new InvalidOperationException("处理期间活动 ArcMap 工程已切换或任务已结束。");
                var approvedMode = permissionMode; var approvedAssociation = association.ToJson();
                result = await gis.Execute(name, args, association, AllReferences(), () =>
                    !runEnded && ReferenceEquals(origin, runtime) && ReferenceEquals(runDocument, gis.Document) &&
                    permissionMode == approvedMode && association.ToJson() == approvedAssociation);
            }
            catch (Exception error)
            {
                failed = true;
                result = DataPathChecks.Failure(error);
            }
            finally
            {
                gisExecuting = false;
                FinishIfIdle();
            }
            if (!runEnded && ReferenceEquals(origin, runtime) && origin.Running)
                await origin.Request("tool_result", new JObject { ["callId"] = call, ["result"] = result, ["isError"] = failed });
        }

        private static string GisToolLabel(string tool)
        {
            switch (tool)
            {
                case "gis_project_context": return "读取工程";
                case "gis_find_data": return "查找数据";
                case "gis_list_geodatabase": return "读取地理数据库";
                case "gis_inspect_dataset": return "检查数据";
                case "gis_prepare_inputs": return "打开分析输入";
                case "gis_clarify_task": return "确认分析目标";
                case "gis_find_tools": return "搜索工具";
                case "gis_describe_tool": return "读取参数";
                case "gis_execute_tool": return "地理处理";
                case "gis_project_raster": return "栅格重投影";
                case "gis_copy_raster": return "复制栅格";
                case "gis_add_to_map": return "加入地图";
                case "gis_read_file": return "读取文件";
                case "gis_library_search": return "查找资料库";
                case "gis_library_read": return "阅读资料";
                case "gis_library_query": return "检索并阅读资料";
                case "tool_search": return "查找可用能力";
                case "text_statistics": return "核对文字统计";
                case "system_time": return "核对系统日期与时间";
                case "calculate": return "计算与单位换算";
                case "gis_preview_table": return "预览属性与表格";
                case "gis_raster_statistics": return "统计栅格";
                case "gis_validate_output": return "验证分析结果";
                case "gis_health_check": return "数据健康体检";
                case "gis_analytics": return "统计分析与图表";
                case "gis_style_layer": return "智能符号化配色";
                case "gis_export_layout": return "制图排版导出";
                case "gis_locate_feature": return "定位高亮要素";
                case "gis_table_query_calc": return "查询统计与字段计算";
                case "gis_repair_geometry": return "修复几何拓扑";
                case "gis_specialist_windows": return "协同专家窗口";
                case "agent_memory": return "记忆存取";
                case "gis_rollback": return "撤销还原备份";
                case "gis_analysis_records": return "读取处理记录";
                case "gis_task": return "核对分析任务";
                case "read": return "读取文件";
                case "write": return "写入文件";
                case "edit": return "编辑文件";
                case "ls": return "查看目录";
                case "project_files": return "查看项目文件";
                case "find": return "查找文件";
                case "grep": return "搜索文件内容";
                case "mkdir": return "创建文件夹";
                case "delete_files": return "删除或恢复磁盘数据";
                case "powershell": return "运行 PowerShell";
                case "terminal": return "运行终端";
                case "bash": return "运行命令";
                case "web_fetch": return "读取网页或下载";
                case "web_search": return "在线搜索";
                case "run_skill_script": return "运行 Skill 脚本";
                case "read_tool_output": return "读取完整输出";
                case "update_plan": return "更新任务计划";
                default: return tool;
            }
        }

        private static string GisToolProgress(string name)
        {
            if (name == "project_files") return "正在检查项目文件和子目录…";
            switch (name) {
                case "gis_project_context": return "正在读取当前工程…";
                case "ls": return "正在查看项目文件…";
                case "web_search": return "正在搜索网页…";
                case "web_fetch": return "正在读取网页…";
                case "gis_execute_tool": return "正在执行GIS分析…";
                case "gis_describe_tool": return "正在确认分析工具的用法…";
                case "run_skill_script": return "正在执行技能…";
                case "update_plan": return "正在安排任务步骤…";
                default: return name != null && name.StartsWith("mcp__", StringComparison.Ordinal) ? "正在调用扩展工具…" : "正在" + GisToolLabel(name) + "…";
            }
        }

        private void FinishIfIdle()
        {
            if (!runEnded || gisExecuting) return;
            foreach (var pending in queuedMessages.Values) pending["status"] = "not-delivered";
            queuedMessages.Clear(); UpdateQueueNotice();
            runId = null;
            runDocument = null;
            receivingText = false;
            ResetStreamFlush();
            activeTools.Clear();
            var turnRecord = transcript.FinishTurn(turnOutcome ?? new JObject { ["success"] = false });
            if (turnRecord != null) { ((JArray)conversation["messages"]).Add(new JObject { ["kind"] = "turn_end", ["value"] = turnRecord }); SaveConversation(); }
            turnOutcome = null;
            inferenceProgress = null;
            SetBusy(false);
            if (pendingContextRebuild) _ = RebuildContextAfterCompactionFailure();
        }

        /// <summary>
        /// 判断是否为模型切换时的历史压缩失败（可能来自原模型服务不可用，或摘要被输出上限截断）。
        /// </summary>
        private static bool IsCompactionSwitchFailure(string message) =>
            !string.IsNullOrEmpty(message) && message.IndexOf("context compaction failed", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// 按当前模型重建会话上下文。旧会话由其他模型创建，继续复用会在每轮触发模型切换与历史压缩，
        /// 压缩失败时任务根本无法开始，因此改为用最近消息重建一个新会话。
        /// </summary>
        private async Task RebuildContextAfterCompactionFailure()
        {
            pendingContextRebuild = false;
            try
            {
                conversation.Remove("agentSession");
                conversation.Remove("piSession");
                SaveConversation();
                await EnsureRuntime();
                await InitializeRuntime();
                SaveConversation();
                await SwitchToUi();
                status.Text = "已按当前模型重建本对话的上下文；历史消息仍保留，可以重新发送刚才的任务。";
            }
            catch (Exception error)
            {
                await SwitchToUi();
                DisplayError(error);
                status.Text = "上下文重建失败，请新建对话后继续。";
            }
        }

        private void Post(Action action)
        {
            if (closingPanel || IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        private void SetBusy(bool value, string message = null)
        {
            busy = value;
            if (message != null) status.Text = message;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            if (closingPanel || IsDisposed || Disposing) return;
            RefreshSidebar();
            newTask.Enabled = projectButton.Enabled = settingsButton.Enabled = historyButton.Enabled = !busy;
            modelButton.Enabled = true;
            attachButton.Enabled = true;
            permissionButton.Enabled = !permissionChanging;
            microphone.Enabled = true;
            var en = IsEnglish;
            permissionButton.Text = (permissionMode == "full" ? (en ? "Full Access" : "完全访问") : permissionMode == "assist" ? (en ? "Assist" : "帮我批准") : (en ? "Ask" : "请求批准")) + " ▾";
            permissionButton.AccessibleName = permissionButton.Text.TrimEnd(' ', '▾');
            permissionButton.Mode = permissionMode; permissionButton.Invalidate();
            hints.SetToolTip(permissionButton, permissionButton.AccessibleName + (en ? " · Click to switch permissions" : " · 点击切换执行权限"));
            var showResume = !busy && pausedTask && string.IsNullOrWhiteSpace(input.Text);
            send.StopMode = busy && runId != null;
            send.ResumeMode = showResume;
            send.Invalidate();
            send.AccessibleName = send.StopMode ? (en ? "Pause" : "暂停") : showResume ? (en ? "Resume" : "继续任务") : (en ? "Send" : "发送");
            hints.SetToolTip(send, send.StopMode ? (en ? "Pause current task" : "暂停当前任务") : showResume ? (en ? "Click to resume paused task" : "点击继续刚才暂停的任务") : (en ? "Send · Enter (Shift+Enter for newline)" : "发送 · Enter（Shift+Enter 换行）"));
            send.Enabled = !busy || runId != null;
            input.ReadOnly = sendingFollowUp;
            transcript.MessageEditingEnabled = !busy;
            modelButton.AccessibleDescription = (string)model?["modelId"] ?? (en ? "Select Model" : "选择模型");
            var caption = (string)model?["modelId"];
            var thinkingMode = ((string)model?["thinking"] ?? "auto").ToLowerInvariant();
            var thinkingTag = thinkingMode == "none" ? "不思考" : thinkingMode == "low" ? "Low" : thinkingMode == "medium" ? "Med" : thinkingMode == "high" ? "High" : "";
            modelButton.Text = string.IsNullOrEmpty(caption) ? (en ? "Select Model" : "选择模型") : caption + (string.IsNullOrEmpty(thinkingTag) ? "" : " " + thinkingTag) + " ▾";
            hints.SetToolTip(modelButton, modelButton.AccessibleDescription);
            ApplyWidgetPalette();
            PositionWelcome();
            UpdatePlaceholder();
        }

        private void ApplyWidgetPalette()
        {
            foreach (var b in new[] { modelButton, projectButton, newTask }) {
                b.FlatStyle = FlatStyle.Standard;
                b.UseVisualStyleBackColor = true;
                b.ForeColor = SystemColors.ControlText;
            }
        }

        private void UpdatePlaceholder()
        {
            if (closingPanel || IsDisposed || Disposing) return;
            promptHint.Visible = false; // Native CueTextBox paints at the actual edit rectangle.
            input.Invalidate();
            LayoutComposer();
        }

        private void DisplayError(Exception error)
        {
            Debug.WriteLine(error);
            if (closingPanel || IsDisposed || Disposing) return;
            var message = WithNetworkHint(error.Message);
            status.Text = message;
            hints.SetToolTip(status, message);
            if (state.Started) { Append("错误", message); transcript.ScrollToBottom(); }
        }

        /// <summary>
        /// 模型服务连不上时，运行时只返回“连接中断”，不会说明当前走的是直连还是代理。
        /// 把实际生效的网络方式补在末尾，避免“代理地址填了却没启用”被误判成服务商故障。
        /// </summary>
        private static string WithNetworkHint(string message)
        {
            if (string.IsNullOrEmpty(message)) return message;
            var looksNetwork = message.IndexOf("连接", StringComparison.Ordinal) >= 0
                || message.IndexOf("网络", StringComparison.Ordinal) >= 0
                || message.IndexOf("network", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("ECONN", StringComparison.OrdinalIgnoreCase) >= 0;
            var hint = NetworkSettings.CurrentDescription;
            if (!looksNetwork || string.IsNullOrEmpty(hint)) return message;
            if (message.IndexOf(hint, StringComparison.Ordinal) >= 0) return message;
            return message + Environment.NewLine + hint;
        }

        /// <summary>
        /// 内核切换模型前会用原模型压缩历史；原模型服务不可用时只返回英文混合提示。
        /// 这里转成可操作的中文说明，避免用户看到 Cannot switch to ... 无法判断怎么处理。
        /// </summary>
        /// <param name="message">运行时返回的原始错误文案。</param>
        /// <returns>面向用户的中文错误说明；非切换失败的错误原样返回。</returns>
        private static string ReadableRuntimeError(string message)
        {
            if (string.IsNullOrEmpty(message) || message.IndexOf("context compaction failed", StringComparison.OrdinalIgnoreCase) < 0) return message;
            const string startMarker = "Cannot switch to ";
            const string endMarker = ": context compaction failed";
            var start = message.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
            var end = message.IndexOf(endMarker, StringComparison.OrdinalIgnoreCase);
            var modelName = start >= 0 && end > start
                ? message.Substring(start + startMarker.Length, end - start - startMarker.Length).Trim()
                : "";
            var target = string.IsNullOrEmpty(modelName) ? "所选模型" : "模型 " + modelName;
            return "切换到" + target + "失败：需要先用原模型压缩当前对话历史，但原模型服务不可用。"
                + "请检查原模型的地址、模型 ID 或凭据后重试，或先新建对话再切换模型。";
        }

        private void Append(string label, string text)
        {
            AppendLabel(label);
            AppendText(text ?? "");
            StoreMessage(label, text);
        }

        private void StoreMessage(string role, string text)
        {
            if (conversation == null) conversation = ConversationStore.New(projectFile);
            ((JArray)conversation["messages"]).Add(new JObject { ["role"] = role, ["text"] = text ?? "",
                ["timeUtc"] = DateTime.UtcNow.ToString("O"), ["messageId"] = Guid.NewGuid().ToString("N") });
        }

        private void SaveConversation()
        {
            if (conversation == null) return;
            try { ConversationStore.Save(conversation); if (!closingPanel) RefreshSidebar(); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            { status.Text = "对话记录未保存：" + error.Message; }
        }

        private async Task ShowHistory()
        {
            SaveConversation();
            using (var dialog = new ConversationHistoryDialog())
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                await RestoreConversation(ConversationStore.Read(dialog.SelectedId));
            }
        }

        private async Task RestoreConversation(JObject saved)
        {
                CancelSentMessageEdit(false);
                await SwitchToUi();
                var previousConversation = conversation; var previousAssociation = association;
                SetBusy(true, "正在恢复对话…");
                try
                {
                    var sessionFile = (string)ConversationStore.SessionInfo(saved)?["file"];
                    // 旧记录可能没有会话文件；仍允许查看并用最近消息重建上下文，不再直接拒绝恢复。
                    var rebuiltContext = (saved["messages"] as JArray)?.Count > 0 && (string.IsNullOrEmpty(sessionFile) || !File.Exists(sessionFile));
                    var linked = saved["association"] as JObject ?? association; var root = (string)linked["researchRoot"];
                    if (!string.IsNullOrEmpty(root) && !string.Equals(root, (string)association["researchRoot"], StringComparison.OrdinalIgnoreCase) && !ConfirmProjectTrust(root)) return;
                    var running = runtime?.Running == true; conversation = saved; association = (JObject)linked.DeepClone();
                    await SwitchToUi();
                    RenderSavedMessages(saved, HistoryPageSize);
                    attachments.Clear();
                    contextReferences.Clear();
                    foreach (var reference in saved["contextReferences"] as JArray ?? new JArray()) contextReferences.Add(reference.DeepClone());
                    attachments.AddRange((saved["references"] as JArray ?? new JArray()).Values<string>()
                        .Where(path => File.Exists(path) || Directory.Exists(path)));
                    transcript.SetBookmarks((saved["bookmarks"] as JArray ?? new JArray()).Values<int>());
                    RefreshContextLabel();
                    // 先渲染历史内容，再启动/初始化运行时：首次点击会拉起 Node 进程，耗时较长，避免让用户对着空面板等待。
                    try { await EnsureRuntime(); if (running) await InitializeRuntime(); }
                    catch (Exception runtimeError)
                    {
                        var failedRuntime = runtime; runtime = null; failedRuntime?.Dispose();
                        DisplayError(runtimeError);
                        status.Text = "历史对话已显示，但智能体上下文初始化失败，暂时无法继续提问，请稍后重试。";
                        return;
                    }
                    status.Text = rebuiltContext ? "已恢复历史对话；智能体上下文将根据最近消息重建"
                        : string.Equals((string)saved["projectFile"], projectFile, StringComparison.OrdinalIgnoreCase)
                            ? "已恢复对话与智能体上下文" : "已恢复历史对话；后续操作使用当前打开的工程";
                }
                catch (Exception error) { await SwitchToUi(); conversation = previousConversation; association = previousAssociation; var previousRuntime = runtime; runtime = null; previousRuntime?.Dispose(); DisplayError(error); }
                finally { await SwitchToUi(); transcript.EndUpdate(); SetBusy(false); }
        }

        // 恢复历史时每页渲染的消息条数；每条消息都会创建一个富文本框，条数过多会明显卡顿。
        private const int HistoryPageSize = 20;
        // 点击“显示更早”时一次多渲染的条数，避免长对话需要反复点击。
        private const int HistoryRevealStep = 60;

        /// <summary>
        /// 把对话记录渲染到面板，只画最近 <paramref name="limit"/> 条；更早的内容可通过顶部入口继续展开。
        /// </summary>
        /// <param name="saved">包含完整 messages 的对话记录。</param>
        /// <param name="limit">本次最多渲染的消息条数。</param>
        private void RenderSavedMessages(JObject saved, int limit)
        {
            var all = saved["messages"] as JArray ?? new JArray();
            var start = Math.Max(0, all.Count - limit);
            transcript.BeginUpdate(); transcript.Clear(); streamingReply.Clear();
            if (start > 0)
                transcript.ShowEarlierHint(start, () =>
                {
                    // 重新渲染更大的一页，而不是向上插入控件，保证消息序号与导航定位始终一致。
                    RenderSavedMessages(saved, Math.Min(all.Count, limit + HistoryRevealStep));
                });
            foreach (var message in all.Skip(start).OfType<JObject>())
            {
                if ((string)message["kind"] == "tool")
                {
                    var call = (string)message["callId"];
                    transcript.StartTool(call, GisToolLabel((string)message["name"]), message["arguments"] as JObject ?? new JObject(), (string)message["name"]);
                    if (message["result"] != null) transcript.FinishTool(call, (bool?)message["isError"] == true, message["result"]);
                    continue;
                }
                if ((string)message["kind"] == "plan") { if (message["value"] is JObject planValue) transcript.UpdatePlan(planValue); continue; }
                if ((string)message["kind"] == "metrics") { if (message["value"] is JObject metricsValue) { transcript.AppendMetrics(metricsValue); latestContext = metricsValue["context"] as JObject; } continue; }
                if ((string)message["kind"] == "turn_end") { transcript.FinishTurn(message["value"] as JObject); continue; }
                if ((string)message["kind"] == "progress") { if (!InternalProgress((string)message["text"])) transcript.AppendProgress((string)message["text"]); continue; }
                var userMessage = (string)message["role"] == "你" || (string)message["role"] == "user";
                if (userMessage) transcript.FinishTurn();
                AppendLabel((string)message["role"]);
                AppendText((string)message["text"]);
                if (userMessage) transcript.BeginTurn(true);
            }
            transcript.FinishTurn();
            transcript.EndUpdate();
            LayoutConversation(all.Count > 0);
        }

        private void AppendLabel(string label) => AppendText(label + Environment.NewLine, true);

        private void AppendText(string text, bool role = false)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (role) transcript.BeginMessage(text.TrimEnd());
            else transcript.AppendText(text);
        }

#if GIS_AGENT_NATIVE_SMOKE
        internal async Task<JObject> VerifyLiveModel(string url, string prompt, string evidenceFolder, JObject linkedProject = null)
        {
            SyncProject();
            if (state.Started) await NewTask();
            if (linkedProject != null) association = linkedProject;
            var centered = !state.Started && composer.Parent == state.CenterComposer;
            var layout = SaveLayout(evidenceFolder, "start");
            model = new JObject
            {
                ["provider"] = "ollama", ["modelId"] = "qwen3:4b", ["api"] = "openai-completions", ["baseUrl"] = url,
            };
            var statuses = new JArray();
            var toolEvents = new JArray();
            var capturedStates = new HashSet<string>();
            EventHandler collectStatus = (_, args) =>
            {
                var text = status.Text;
                statuses.Add(text);
                var image = text == "正在思考…" ? "thinking" : text == "正在回复…" ? "replying" : null;
                if (image != null && capturedStates.Add(image))
                    BeginInvoke(new Action(() => SaveLayout(evidenceFolder, image)));
            };
            Action<JObject> collectEvent = message =>
            {
                if (((string)message["event"])?.StartsWith("tool_", StringComparison.Ordinal) == true)
                    toolEvents.Add(message.DeepClone());
            };
            await EnsureRuntime();
            runtime.EventReceived += collectEvent;
            status.TextChanged += collectStatus;
            input.Text = prompt;
            await SendOrStop();
            var bottom = state.Started && composer.Parent == footer;
            for (int attempt = 0; busy && attempt < 180; attempt++) await Task.Delay(500);
            var timedOut = busy;
            if (timedOut)
            {
                await SendOrStop();
                for (int attempt = 0; busy && attempt < 30; attempt++) await Task.Delay(100);
            }
            status.TextChanged -= collectStatus;
            runtime.EventReceived -= collectEvent;
            return new JObject
            {
                ["centeredBeforeSend"] = centered, ["bottomAfterSend"] = bottom,
                ["finished"] = !busy, ["status"] = status.Text, ["transcript"] = transcript.Text,
                ["width"] = Width, ["height"] = Height, ["composerBounds"] = composer.Bounds.ToString(),
                ["activeToolCount"] = activeTools.Count, ["transientStatuses"] = statuses, ["startLayout"] = layout,
                ["toolEvents"] = toolEvents, ["timedOut"] = timedOut,
                ["sentLayout"] = SaveLayout(evidenceFolder, "sent"),
            };
        }

        internal async Task<JObject> VerifyConversation(string url, string evidenceFolder)
        {
            var result = new JObject();
            result["greeting"] = await VerifyLiveModel(url, "你好", evidenceFolder);
            result["concept"] = await VerifyLiveModel(url, "什么是栅格的最近邻重采样？请用两句话解释。", evidenceFolder);
            await NewTask();
            result["finalStart"] = SaveLayout(evidenceFolder, "final-start");
            input.Text = "你好";
            await SendOrStop();
            for (var i = 0; busy && i < 180; i++) await Task.Delay(500);
            result["finalSent"] = SaveLayout(evidenceFolder, "final-sent");
            result["finalText"] = transcript.Text;
            return result;
        }

        private JObject SaveLayout(string evidenceFolder, string name)
        {
            var nativeWidth = Width;
            var report = new JObject();
            foreach (var width in new[] { nativeWidth, 355, 260 }.Distinct())
            {
                Width = width;
                PositionWelcome();
                PerformLayout();
                composer.PerformLayout();
                commands.PerformLayout();
                actions.PerformLayout();
                var visible = new JArray();
                foreach (Control action in actions.Controls.Cast<Control>().Concat(new[] { send }))
                {
                    var location = commands.PointToClient(action.PointToScreen(Point.Empty));
                    visible.Add(new JObject
                    {
                        ["label"] = action.Text, ["x"] = location.X, ["y"] = location.Y,
                        ["width"] = action.Width, ["height"] = action.Height,
                        ["inside"] = commands.ClientRectangle.Contains(new Rectangle(location, action.Size)),
                    });
                }
                var path = Path.Combine(evidenceFolder, name + "-" + width + ".png");
                using (var surface = new Bitmap(Width, Height))
                {
                    DrawToBitmap(surface, ClientRectangle);
                    NativeSmoke.RenderTranscript(transcript, surface, this);
                    surface.Save(path);
                }
                report[width.ToString()] = new JObject
                {
                    ["width"] = Width, ["height"] = Height, ["dpi"] = DeviceDpi, ["controls"] = visible,
                    ["contextBounds"] = contextLabel.Bounds.ToString(), ["hintBounds"] = promptHint.Bounds.ToString(),
                    ["image"] = path,
                };
            }
            Width = nativeWidth;
            return report;
        }
#endif

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closingPanel = true;
                streamFlushTimer?.Stop(); streamFlushTimer?.Dispose(); streamFlushTimer = null;
                projectPopup?.Dispose(); modelPopup?.Dispose(); permissionPopup?.Dispose();
                if (Enabled) SaveConversation();
                gis?.StopMapMonitor();
                gis?.Cancel();
                speech?.Dispose();
                runtime?.Dispose();
                foreach (var chat in sideChats.ToArray()) chat.Close();
                hints.Dispose();
                workspacePreview?.Dispose(); analyticsWindow?.ClosePermanently(); analyticsWindow?.Dispose(); terminalBridge?.Dispose();
                conversationToggle?.Dispose(); bottomToggle?.Dispose(); artifactToggle?.Dispose(); conversationMenu.Dispose(); bottomMenu.Dispose(); artifactMenu.Dispose();
            }
            base.Dispose(disposing);
            if (disposing)
            {
                foreach (var item in permissionMenu.Items.Cast<ToolStripItem>()) item.Image?.Dispose();
                projectMenu.Dispose(); modelMenu.Dispose(); permissionMenu.Dispose();
                roleFont?.Dispose();
                headingFont?.Dispose();
            }
        }

        private sealed class ArcMapUIState
        {
            internal readonly Panel CenterComposer = new Panel();
            internal bool Started;
        }

        private sealed class ComposeSurface : Panel
        {
            protected override void OnPaint(PaintEventArgs args)
            {
                base.OnPaint(args);
                if (ClientSize.Width > 1 && ClientSize.Height > 1)
                {
                    args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    var r = Math.Min(18, Math.Min(Width - 1, Height - 1));
                    using (var path = new System.Drawing.Drawing2D.GraphicsPath()) {
                        path.AddArc(0, 0, r, r, 180, 90); path.AddArc(Width - r - 1, 0, r, r, 270, 90);
                        path.AddArc(Width - r - 1, Height - r - 1, r, r, 0, 90); path.AddArc(0, Height - r - 1, r, r, 90, 90); path.CloseFigure();
                        args.Graphics.DrawPath(SystemPens.ControlLight, path);
                    }
                }
            }
        }
    }
}
