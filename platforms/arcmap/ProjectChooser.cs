using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class ProjectChooser : UserControl
    {
        private readonly TextBox search = new CueTextBox { Hint = "搜索项目", AccessibleName = "搜索项目", BorderStyle = BorderStyle.FixedSingle };
        private readonly ListBox list = new ListBox { BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, AccessibleName = "本机已添加的项目" };
        private readonly Label empty = new Label { Text = "尚未添加项目", ForeColor = SystemColors.GrayText, TextAlign = ContentAlignment.MiddleLeft };
        private readonly JArray projects;
        private readonly string active;
        private readonly LinkLabel create, outside;
        internal event Action<JObject> Selected;
        internal event Action CreateRequested;
        internal event Action PreferredSizeChanged;
        internal ProjectChooser(JArray projects, string active, int width, Font font)
        {
            this.projects = projects; this.active = active; Font = font; BackColor = SystemColors.Window;
            Width = width; Padding = new Padding(8); list.ItemHeight = Font.Height + 10;
            create = Link("＋ 新建项目", () => CreateRequested?.Invoke());
            outside = Link("× 不在项目中工作", () => Selected?.Invoke(null));
            Controls.AddRange(new Control[] { search, list, empty, create, outside });
            list.DrawItem += (_, e) => { if (e.Index < 0) return; var item = (ProjectItem)list.Items[e.Index];
                using (var brush = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? SystemColors.Control : SystemColors.Window)) e.Graphics.FillRectangle(brush, e.Bounds);
                TextRenderer.DrawText(e.Graphics, "▱  " + item.Name, Font, new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 28, e.Bounds.Height), SystemColors.WindowText, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if ((string)item.Value["id"] == active) TextRenderer.DrawText(e.Graphics, "✓", Font, new Rectangle(e.Bounds.Right - 23, e.Bounds.Y, 22, e.Bounds.Height), SystemColors.WindowText, TextFormatFlags.VerticalCenter);
            };
            list.MouseClick += (_, e) => { var index = list.IndexFromPoint(e.Location); if (index >= 0) Selected?.Invoke(((ProjectItem)list.Items[index]).Value); };
            list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && list.SelectedItem is ProjectItem item) { e.SuppressKeyPress = true; Selected?.Invoke(item.Value); } };
            search.TextChanged += (_, e) => Populate(); Populate();
        }
        private LinkLabel Link(string text, Action click) { var link = new LinkLabel { Text = text, LinkColor = SystemColors.WindowText,
            LinkBehavior = LinkBehavior.HoverUnderline, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
            link.LinkClicked += (_, e) => click(); return link; }
        private void Populate() {
            list.BeginUpdate(); list.Items.Clear();
            foreach (var item in projects.OfType<JObject>().Where(item => ((string)item["name"] ?? "").IndexOf(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                ((string)item["researchRoot"] ?? "").IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)) list.Items.Add(new ProjectItem(item));
            list.EndUpdate();
            empty.Text = projects.Count == 0 ? "尚未添加项目" : "没有匹配的项目";
            var inner = Math.Max(50, Width - 16); var row = list.ItemHeight;
            search.SetBounds(8, 8, inner, search.PreferredHeight);
            var top = search.Bottom + 5; var rows = Math.Max(1, Math.Min(8, list.Items.Count));
            list.SetBounds(8, top, inner, rows * row); empty.SetBounds(12, top, inner - 8, row);
            list.Visible = list.Items.Count > 0; empty.Visible = list.Items.Count == 0;
            create.SetBounds(8, list.Bottom + 5, inner, row); outside.SetBounds(8, create.Bottom, inner, row);
            Height = outside.Bottom + 7; PreferredSizeChanged?.Invoke();
        }
        private sealed class ProjectItem { internal JObject Value { get; } internal string Name => (string)Value["name"] ?? Path.GetFileName((string)Value["researchRoot"]);
            internal ProjectItem(JObject value) { Value = value; } public override string ToString() => Name; }
    }

    internal sealed class CreateProjectDialog : Form
    {
        private readonly TextBox title = new TextBox { Dock = DockStyle.Fill, AccessibleName = "项目名称" };
        private readonly Label selectedFolder = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText, Text = "在此电脑上添加文件夹" };
        private readonly Button add = new Button { Text = "▱ 添加文件夹", AutoSize = true, Anchor = AnchorStyles.None };
        private string root;
        internal JObject Value { get; private set; }
        internal CreateProjectDialog(string initial)
        {
            Text = "创建项目"; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(470, 290); FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = MinimizeBox = MaximizeBox = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 6 };
            foreach (var height in new[] { 24, 34, 30, 112, 12, 38 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.Controls.Add(new Label { Text = "项目名称", Dock = DockStyle.Fill }, 0, 0); layout.Controls.Add(title, 0, 1);
            layout.Controls.Add(new Label { Text = "源文件夹", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 2);
            var folder = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(10), BackColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle };
            folder.RowStyles.Add(new RowStyle(SizeType.Percent, 55)); folder.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            folder.Controls.Add(selectedFolder, 0, 0); folder.Controls.Add(add, 0, 1); layout.Controls.Add(folder, 0, 3);
            add.Click += (_, e) => { try { var path = ProjectFolderPicker.Choose(this, root ?? initial); if (path == null) return;
                root = path; selectedFolder.Text = path; add.Text = "更换文件夹…"; if (title.Text.Trim().Length == 0) title.Text = Path.GetFileName(path.TrimEnd('\\', '/')); }
                catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); } };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var save = new Button { Text = "创建项目", AutoSize = true }; var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += (_, e) => { try { if (string.IsNullOrWhiteSpace(title.Text) || !Directory.Exists(root)) throw new ArgumentException("请填写项目名称并添加源文件夹。");
                Value = WorkProjects.FromFolder(root); Value["name"] = title.Text.Trim(); DialogResult = DialogResult.OK; }
                catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); } };
            buttons.Controls.Add(save); buttons.Controls.Add(cancel); layout.Controls.Add(buttons, 0, 5); Controls.Add(layout); AcceptButton = save; CancelButton = cancel;
        }
    }
}
