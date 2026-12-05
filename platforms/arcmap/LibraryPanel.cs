using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class LibraryPanel : UserControl
    {
        private readonly CueTextBox search = new CueTextBox { Dock = DockStyle.Top, Hint = "搜索资料名称", AccessibleName = "搜索资料库" };
        private readonly ComboBox filter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 105 };
        private readonly ListView files = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true, BorderStyle = BorderStyle.None };
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 42, AutoEllipsis = true };
        private readonly Label emptyHint = new Label { Text = "将 PDF 文献、参考图、Excel 表格或文本拖拽到此处\r\n或点击上方「添加资料…」导入", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText, Visible = false };
        private readonly Func<JObject> project;
        private readonly Action<JObject> use;
        private readonly FlowLayoutPanel toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 8, 0, 8) };
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private Button useButton, removeButton;
        private ColumnHeader projectColumn;
        private bool working;
        internal bool CanClose => !working;
        internal LibraryPanel(Func<JObject> project, Action<JObject> use)
        {
            this.project = project; this.use = use; BackColor = SystemColors.Window; Padding = new Padding(14); Dock = DockStyle.Fill;
            var title = new Label { Text = "资料库", Dock = DockStyle.Top, Height = 40, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 13, FontStyle.Bold) };
            filter.Items.AddRange(new object[] { "全部资料", "图片", "文献与文档", "表格", "其他" }); filter.SelectedIndex = 0;
            var barHeight = Math.Max(26, filter.PreferredHeight);
            filter.Margin = new Padding(0, 0, 6, 4);
            Button action(string text, Action run) {
                var button = new Button { Text = text, AutoSize = false, Height = barHeight, Width = TextRenderer.MeasureText(text, Font).Width + 18, Margin = new Padding(0, 0, 6, 4), FlatStyle = FlatStyle.Standard, UseVisualStyleBackColor = true };
                button.Click += (_, e) => run(); toolbar.Controls.Add(button); return button;
            }
            action("添加资料…", async () => await ImportFiles());
            toolbar.Controls.Add(filter);
            useButton = action("引用到对话", UseSelected);
            removeButton = action("移除", RemoveSelected);
            useButton.Enabled = removeButton.Enabled = false;
            files.Columns.Add("名称", 250); files.Columns.Add("类型", 85); projectColumn = files.Columns.Add("项目", 130);
            files.Resize += (_, e) => {
                var wide = files.ClientSize.Width >= 400;
                if (wide && !files.Columns.Contains(projectColumn)) files.Columns.Add(projectColumn);
                else if (!wide && files.Columns.Contains(projectColumn)) files.Columns.Remove(projectColumn);
                var projW = wide ? 130 : 0;
                var typeW = wide ? 85 : 68;
                if (wide) projectColumn.Width = projW;
                files.Columns[1].Width = typeW;
                files.Columns[0].Width = Math.Max(80, files.ClientSize.Width - typeW - projW - 4);
            };
            files.SelectedIndexChanged += (_, __) => UpdateActionStates();
            files.DoubleClick += (_, e) => Preview();
            menu.Closing += (_, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange) e.Cancel = true; };
            menu.Items.Add("预览／打开", null, (_, e) => Preview()); menu.Items.Add("引用到对话", null, (_, e) => UseSelected());
            menu.Items.Add("从资料库移除…", null, (_, e) => RemoveSelected()); files.ContextMenuStrip = menu;
            Controls.Add(emptyHint); Controls.Add(files); Controls.Add(status); Controls.Add(toolbar); Controls.Add(search); Controls.Add(title);
            emptyHint.BringToFront();
            search.TextChanged += (_, e) => RefreshFiles(); filter.SelectedIndexChanged += (_, e) => RefreshFiles();
            AllowDrop = true; DragEnter += (_, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            DragDrop += async (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await ImportPaths(paths); };
            RefreshFiles();
        }
        private void UpdateActionStates()
        {
            var has = Selected != null && !working;
            if (useButton != null) useButton.Enabled = has;
            if (removeButton != null) removeButton.Enabled = has;
        }
        private JObject Selected => files.SelectedItems.Count > 0 ? files.SelectedItems[0].Tag as JObject : null;
        internal void RefreshFiles()
        {
            if (working) return; var selected = (string)Selected?["id"]; files.BeginUpdate(); files.Items.Clear();
            try {
                var result = LibraryStore.Search(new JObject { ["query"] = search.Text, ["kind"] = new[] { "", "image", "document", "table", "other" }[Math.Max(0, filter.SelectedIndex)], ["limit"] = 200 });
                foreach (var entry in result["items"].OfType<JObject>()) { var row = new ListViewItem((string)entry["title"]) { Tag = entry, ToolTipText = (string)entry["originalPath"] };
                    row.SubItems.Add((string)entry["kind"] == "image" ? "图片" : (string)entry["kind"] == "document" ? "文档" : (string)entry["kind"] == "table" ? "表格" : "其他"); row.SubItems.Add((string)entry["projectName"] ?? "未关联项目"); files.Items.Add(row); row.Selected = (string)entry["id"] == selected; }
                status.Text = "共 " + result["total"] + " 项资料。可直接对智能体说“阅读资料库中的某某文件”。";
                emptyHint.Visible = files.Items.Count == 0;
                UpdateActionStates();
            } catch (Exception failure) { status.Text = failure.Message; } finally { files.EndUpdate(); }
        }
        private async Task ImportFiles() { using (var picker = new OpenFileDialog { Title = "添加到资料库", Multiselect = true, CheckFileExists = true, Filter = "资料文件|*.png;*.jpg;*.jpeg;*.webp;*.pdf;*.docx;*.xlsx;*.csv;*.txt;*.md|所有文件|*.*" }) if (picker.ShowDialog(this) == DialogResult.OK) await ImportPaths(picker.FileNames); }
        internal async Task ImportPaths(string[] paths)
        {
            if (working) return; working = true; toolbar.Enabled = false; var linked = project()?.DeepClone() as JObject; var failures = new System.Collections.Generic.List<string>();
            try { for (var i = 0; i < paths.Length; i++) { if (IsDisposed) break; status.Text = "正在添加资料 " + (i + 1) + "/" + paths.Length + "…";
                    try { var path = paths[i]; await Task.Run(() => LibraryStore.Import(path, linked)); } catch (Exception failure) { failures.Add(Path.GetFileName(paths[i]) + "：" + failure.Message); } } }
            finally { working = false; if (!IsDisposed) { toolbar.Enabled = true; RefreshFiles(); if (failures.Count > 0) status.Text = string.Join("；", failures); } }
        }
        private void UseSelected() { if (Selected != null) use((JObject)Selected.DeepClone()); }
        private void Preview()
        {
            if (Selected == null) return;
            try { var path = LibraryStore.Resolve(Selected); if (!File.Exists(path)) throw new FileNotFoundException("资料副本不存在，请重新添加。");
                if (!new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".pdf", ".docx", ".xlsx", ".csv", ".txt", ".md" }.Contains(Path.GetExtension(path).ToLowerInvariant())) throw new InvalidOperationException("这类文件请引用到对话中阅读；资料库不会自动执行脚本或程序。");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception failure) { status.Text = failure.Message; }
        }
        private void RemoveSelected()
        {
            if (Selected == null || working) return;
            if (MessageBox.Show(this, "从资料库移除这份资料副本？原始文件会保留。", "移除资料", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try { LibraryStore.Remove((string)Selected["id"]); RefreshFiles(); } catch (Exception failure) { status.Text = failure.Message; }
        }
        protected override void Dispose(bool disposing) { var title = Controls.OfType<Label>().FirstOrDefault(item => item.Text == "资料库"); var font = title?.Font; if (disposing) menu.Dispose(); base.Dispose(disposing); if (disposing) font?.Dispose(); }
    }
}
