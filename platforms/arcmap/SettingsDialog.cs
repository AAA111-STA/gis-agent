using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class SettingsDialog : Form
    {
        private readonly ComboBox permission = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox usage = new CheckBox { Text = "显示实时 Token 用量与本地生成速度", AutoSize = true };
        private readonly CheckBox contextUsage = new CheckBox { Text = "显示上下文使用情况", AutoSize = true };
        private readonly CheckBox colorfulWidgets = new CheckBox { Text = "启用彩色小组件与状态徽章", AutoSize = true };
        private readonly CheckBox weather = new CheckBox { Text = "在起始页显示日期、时间与天气", AutoSize = true };
        private readonly Label citySummary = Note("");
        private readonly ComboBox followUp = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox uiLanguage = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ListBox categories = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, AccessibleName = "设置分类" };
        private readonly List<Panel> pages = new List<Panel>();
        private readonly JObject original;
        private readonly ComboBox language = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Label modelSummary = Note("");
        private readonly Label permissionSummary = Note("");
        private readonly Label contextSummary = Note("");
        private readonly Label status = Note("");
        private readonly Button save = new Button { Text = "保存", AutoSize = true };
        private readonly List<Button> navigation = new List<Button>();
        private Font sectionFont;
        private readonly Func<JObject> getModel;
        private readonly Func<IWin32Window, string, Task> open;
        private readonly Func<JObject> getPreferences;
        private bool opening;
        internal string PermissionMode => new[] { "ask", "assist", "full" }[permission.SelectedIndex];
        internal JObject Value { get { var value = (JObject)original.DeepClone(); value["showUsage"] = usage.Checked; value["showContextUsage"] = contextUsage.Checked; value["colorfulWidgets"] = colorfulWidgets.Checked;
            value["followUpBehavior"] = followUp.SelectedIndex == 0 ? "followUp" : "steer"; value["uiLanguage"] = uiLanguage.SelectedIndex == 1 ? "en" : "zh"; value["speechLanguage"] = (language.SelectedItem as LanguageItem)?.Code ?? ""; value["showWeather"] = weather.Checked;
            var city = getPreferences?.Invoke()?["weatherLocation"]; if (city != null) value["weatherLocation"] = city.DeepClone(); value["terminal"] = TerminalValue; value["terminalPaths"] = TerminalPaths; value["network"] = NetworkValue; return value; } }

        internal SettingsDialog(JObject preferences, string permissionMode, Func<JObject> model, Func<IWin32Window, string, Task> navigate, Func<JObject> readPreferences = null, Func<Task<JArray>> shellDiscovery = null)
        {
            getModel = model; open = navigate; original = (JObject)preferences.DeepClone(); getPreferences = readPreferences;
            Text = "Monster Hero GIS Agent 设置"; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(620, 490); MinimumSize = new Size(560, 480);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MaximizeBox = MinimizeBox = false;
            sectionFont = new Font(Font, FontStyle.Bold);
            var content = new Panel { Dock = DockStyle.Fill, BackColor = SystemColors.Window };
            var sidebar = new Panel { Dock = DockStyle.Left, Width = 130, Padding = new Padding(10, 15, 8, 10), BackColor = SystemColors.Control };
            sidebar.Controls.Add(categories); categories.BackColor = sidebar.BackColor; categories.ItemHeight = Font.Height + 20;
            categories.Items.AddRange(new object[] { "常规", "模型", "权限", "语音", "扩展" });
            categories.DrawItem += (_, e) => {
                if (e.Index < 0) return;
                var categorySelected = (e.State & DrawItemState.Selected) != 0;
                using (var brush = new SolidBrush(categorySelected ? SystemColors.ControlLight : categories.BackColor)) e.Graphics.FillRectangle(brush, e.Bounds);
                TextRenderer.DrawText(e.Graphics, (string)categories.Items[e.Index], categories.Font, Rectangle.Inflate(e.Bounds, -12, 0), SystemColors.WindowText, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
            };
            var general = Page(content, "常规"); var modelsPage = Page(content, "模型"); var access = Page(content, "权限"); var voice = Page(content, "语音"); var extensions = Page(content, "扩展");
            categories.SelectedIndexChanged += (_, e) => { for (var i = 0; i < pages.Count; i++) pages[i].Visible = i == categories.SelectedIndex; };
            var commands = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 7, 10, 0) };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += (_, e) => { if (!opening) { try { var network = NetworkValue; DialogResult = DialogResult.OK; } catch (Exception error) { status.Text = error.Message; } } };
            FormClosing += (_, e) => { if (opening) e.Cancel = true; };
            commands.Controls.Add(save); commands.Controls.Add(cancel); Controls.Add(content); Controls.Add(sidebar); Controls.Add(commands);
            status.AutoSize = false; status.Dock = DockStyle.Bottom; status.Height = 30; status.AutoEllipsis = true; status.Padding = new Padding(14, 0, 10, 0); content.Controls.Add(status);
            AcceptButton = save; CancelButton = cancel;
            Section(general, "对话显示"); usage.Checked = (bool?)preferences["showUsage"] ?? true; Add(general, usage);
            contextUsage.Checked = (bool?)preferences["showContextUsage"] ?? true; Add(general, contextUsage); Add(general, Note("查看当前对话已用的上下文和距离模型上限的剩余空间。"));
            colorfulWidgets.Checked = (bool?)preferences["colorfulWidgets"] ?? true; Add(general, colorfulWidgets); Add(general, Note("为回复中的提示标签、任务按钮、地图选区和模型状态栏启用彩色徽章并避免符号重叠。"));
            Section(general, "后续消息处理方式"); followUp.Items.AddRange(new object[] { "排队", "引导" }); followUp.SelectedIndex = (string)preferences["followUpBehavior"] == "followUp" ? 0 : 1; Add(general, followUp);
            Add(general, Note("运行中补充消息：排队会在本轮结束后处理；引导会在当前工具返回后的下一次思考中生效。Ctrl+Enter临时使用相反方式，Shift+Enter换行。"));
            Section(general, "界面与语言");
            uiLanguage.Items.AddRange(new object[] { "简体中文", "English" });
            uiLanguage.SelectedIndex = string.Equals((string)preferences["uiLanguage"], "en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            Add(general, uiLanguage);
            Add(general, Note("切换界面与智能体默认回复语言（不影响语音识别语言设置）。配色跟随 ArcMap / Windows。Enter发送，Shift+Enter换行。"));
            Section(general, "起始页"); weather.Checked = (bool?)preferences["showWeather"] ?? true; Add(general, weather); Add(general, citySummary); Add(general, OpenButton("选择天气城市…", "weather"));
            InitializeTerminals(general, preferences, shellDiscovery);
            InitializeNetwork(general, preferences);
            Section(modelsPage, "当前模型"); Add(modelsPage, modelSummary);
            var models = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = true, Margin = new Padding(0, 4, 0, 16) };
            models.Controls.Add(OpenButton("当前模型设置…", "model")); models.Controls.Add(OpenButton("管理模型…", "models")); Add(modelsPage, models);
            Section(modelsPage, "上下文"); Add(modelsPage, contextSummary); Add(modelsPage, Note("接近模型上下文上限时自动压缩，保留摘要后继续。流式用量带“约”，服务返回真实统计后校准。"));
            Section(access, "执行权限"); permission.Items.AddRange(new object[] { "请求批准", "帮我批准", "完全访问" });
            permission.DrawMode = DrawMode.OwnerDrawFixed; permission.ItemHeight = Font.Height + 10;
            permission.DrawItem += (_, e) => {
                if (e.Index < 0) return; e.DrawBackground(); var mode = new[] { "ask", "assist", "full" }[e.Index];
                var color = mode == "full" ? PermissionIcons.FullColor : SystemColors.WindowText;
                PermissionIcons.Draw(e.Graphics, mode, new RectangleF(e.Bounds.Left + 3, e.Bounds.Top + (e.Bounds.Height - 18) / 2f, 18, 18), color);
                TextRenderer.DrawText(e.Graphics, (string)permission.Items[e.Index], permission.Font, new Rectangle(e.Bounds.Left + 28, e.Bounds.Top, Math.Max(1, e.Bounds.Width - 30), e.Bounds.Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                e.DrawFocusRectangle();
            };
            permission.SelectedIndex = Math.Max(0, Array.IndexOf(new[] { "ask", "assist", "full" }, permissionMode)); Add(access, permission);
            permission.SelectedIndexChanged += (_, e) => DescribePermission(); Add(access, permissionSummary); DescribePermission();
            Section(voice, "语音输入"); language.Items.Add(new LanguageItem("", "跟随 Windows 系统语言"));
            foreach (var code in SpeechInput.Languages().Distinct()) language.Items.Add(new LanguageItem(code, CultureInfo.GetCultureInfo(code).DisplayName + " · " + code));
            var selectedLanguage = (string)preferences["speechLanguage"] ?? "";
            var selected = language.Items.Cast<LanguageItem>().FirstOrDefault(item => item.Code == selectedLanguage);
            if (selected == null) { selected = new LanguageItem(selectedLanguage, selectedLanguage + "（识别语言未安装）"); language.Items.Add(selected); }
            language.SelectedItem = selected; Add(voice, language);
            Add(voice, Note("使用 Windows 本地语音识别。语言选择在下次开始录音时生效；识别文字进入输入框，由你检查后发送。需要已安装的识别语言和可用麦克风。"));
            Section(extensions, "Skills 与 MCP"); Add(extensions, Note("安装、启停和管理 Skills 及 MCP 服务，为智能体扩展工具能力。")); Add(extensions, OpenButton("管理扩展…", "extensions"));
            Section(general, "关于"); Add(general, Note(ProductBrand.Name + " " + typeof(AgentPanel).Assembly.GetName().Version + " · Monster Hero 本地源码内核 · 基于 DeepSeek Harness（MIT）二次开发"));
            RefreshModel(); categories.SelectedIndex = 0;
        }

        private Button OpenButton(string caption, string destination)
        {
            var button = new Button { Text = caption, AutoSize = true, Margin = new Padding(0, 0, 7, 0) }; navigation.Add(button);
            button.Click += async (_, e) => {
                if (opening) return;
                opening = true; save.Enabled = false; foreach (var item in navigation) item.Enabled = false;
                try { await open(this, destination); if (!IsDisposed) { RefreshModel(); status.Text = ""; } }
                catch (Exception error) { if (!IsDisposed) status.Text = error.Message; }
                finally { opening = false; if (!IsDisposed) { save.Enabled = true; foreach (var item in navigation) item.Enabled = true; } }
            };
            return button;
        }
        private void RefreshModel()
        {
            var value = getModel();
            modelSummary.Text = string.IsNullOrWhiteSpace((string)value?["modelId"]) ? "尚未配置模型" : (string)value["modelId"];
            contextSummary.Text = "上下文：" + ((int?)value?["contextWindow"] ?? 32768).ToString("N0") + " tokens · 最大输出：" + ((int?)value?["maxTokens"] ?? 4096).ToString("N0") + " tokens";
            citySummary.Text = "天气城市：" + ((string)(getPreferences?.Invoke() ?? original)["weatherLocation"]?["name"] ?? "尚未选择，支持搜索并切换城市");
        }
        private void DescribePermission()
        {
            permissionSummary.Text = new[] { "读取和工作目录内的新文件可直接执行；已有文件修改、命令、联网等操作需要批准。", "常规读取、新文件和结果上图自动执行；已有文件修改、命令、联网等操作需要批准。", "免逐次询问，直接执行当前可用工具。" }[permission.SelectedIndex];
        }
        private TableLayoutPanel Page(Panel content, string title)
        {
            var page = new Panel { Padding = new Padding(22, 18, 18, 10), Dock = DockStyle.Fill, AutoScroll = true, BackColor = SystemColors.Window, Tag = title };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, GrowStyle = TableLayoutPanelGrowStyle.AddRows };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); page.Controls.Add(layout); content.Controls.Add(page); pages.Add(page);
            layout.SizeChanged += (_, e) => { foreach (var note in layout.Controls.OfType<Label>()) note.MaximumSize = new Size(Math.Max(60, layout.ClientSize.Width - note.Margin.Horizontal), 0); };
            return layout;
        }
        private void Section(TableLayoutPanel layout, string text) { Add(layout, new Label { Text = text, Font = sectionFont, AutoSize = true, Margin = new Padding(0, layout.Controls.Count == 0 ? 0 : 14, 0, 8) }); }
        private static Label Note(string text) => new Label { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 4, 0, 7) };
        private static void Add(TableLayoutPanel layout, Control control) { layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.Controls.Add(control, 0, layout.Controls.Count); }
        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e); if (sectionFont == null) return;
            categories.ItemHeight = Font.Height + 20;
            permission.ItemHeight = Font.Height + 10;
            var next = new Font(Font, FontStyle.Bold);
            if (sectionFont.Equals(next)) { next.Dispose(); return; }
            var previous = sectionFont; sectionFont = next;
            var controls = new Stack<Control>(); controls.Push(this);
            while (controls.Count > 0) { var control = controls.Pop(); if (ReferenceEquals(control.Font, previous)) control.Font = next; foreach (Control child in control.Controls) controls.Push(child); }
            previous.Dispose();
        }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) sectionFont.Dispose(); }
        private sealed class LanguageItem
        {
            internal readonly string Code; private readonly string caption;
            internal LanguageItem(string code, string title) { Code = code; caption = title; }
            public override string ToString() => caption;
        }
    }

    internal sealed class SettingsButton : Button
    {
        internal SettingsButton() { Text = ""; AccessibleName = "设置"; AutoSize = false; Size = new Size(28, 28); FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var x = Width / 2f; var y = Height / 2f;
            using (var pen = new Pen(Enabled ? SystemColors.WindowText : SystemColors.GrayText, 1.4f)) {
                var outline = new PointF[32];
                for (var i = 0; i < outline.Length; i++) { var angle = i * Math.PI / 16; var radius = i % 4 == 1 || i % 4 == 2 ? 8f : 6f; outline[i] = new PointF(x + (float)Math.Cos(angle) * radius, y + (float)Math.Sin(angle) * radius); }
                e.Graphics.DrawPolygon(pen, outline); e.Graphics.DrawEllipse(pen, x - 2.2f, y - 2.2f, 4.4f, 4.4f);
            }
        }
    }
}
