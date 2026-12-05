using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using System.Runtime.InteropServices;

namespace GisAgent.ArcMap
{
    internal sealed class AgentSidebar : UserControl
    {
        private readonly SidebarButton home = new SidebarButton("home", "首页");
        private readonly SidebarButton library = new SidebarButton("library", "资料库");
        private readonly SidebarButton plugins = new SidebarButton("plugins", "插件库");
        private readonly CueTextBox search = new CueTextBox { Hint = "搜索项目和聊天", AccessibleName = "搜索项目和聊天记录" };
        private readonly TreeView tree = new SidebarHistoryTree { BorderStyle = BorderStyle.None, HideSelection = false, FullRowSelect = true, ShowLines = false, ShowRootLines = false, ShowPlusMinus = false, ShowNodeToolTips = true, DrawMode = TreeViewDrawMode.OwnerDrawAll, Indent = 18 };
        private readonly SidebarButton searchButton = new SidebarButton("search", "搜索项目和聊天");
        private readonly Label projectsLabel = new Label { Text = "项目", ForeColor = SystemColors.GrayText, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Timer refreshTimer = new Timer { Interval = 120 };
        private JObject groupSettings = new JObject();
        private TreeNode hovered;
        private bool searching;
        internal event Action<SidebarProjectGroup, Control, Point> ProjectContextRequested;
        internal event Action<SidebarProjectGroup> ProjectNewTaskRequested;
        internal int RebuildCount { get; private set; }
        private readonly Panel settingsRow = new Panel { Padding = new Padding(6, 3, 6, 3) };
        private readonly Label settingsLabel = new Label { Text = "设置", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ToolTip hints = new ToolTip();
        private JArray projects = new JArray(), conversations = new JArray();
        private readonly Dictionary<string, bool> expandedGroups = new Dictionary<string, bool>();
        private readonly HashSet<string> showAllGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string selectedId;
        private bool expanded, loading, refreshAgain, closed, busy;
        private int generation;
        internal event Action HomeRequested, LibraryRequested, PluginsRequested;
        internal event Action<string> ConversationRequested;
        internal event Action<string, Control, Point> ConversationContextRequested;
        internal event Action<string> ConversationArchiveRequested;
        internal event Action<string> ConversationPinRequested;
        internal bool Busy { get => busy; set { if (busy == value) return; busy = value; plugins.Enabled = !value; } }
        internal bool Expanded { get => expanded; set { if (expanded == value) return; expanded = value; home.Active = value; Arrange(); } }
        internal TreeView HistoryTree => tree;

        internal void SetEnglish(bool en)
        {
            home.Text = en ? "Conversations" : "对话";
            library.Text = en ? "Library" : "资料库";
            plugins.Text = en ? "Plugins" : "插件库";
            settingsLabel.Text = en ? "Settings" : "设置";
            search.Hint = en ? "Search projects or chats" : "搜索项目或聊天";
        }
        internal AgentSidebar(Control settings, Action openSettings)
        {
            Name = "AgentSidebar"; AccessibleName = ProductBrand.Name; BackColor = SidebarColor();
            foreach (var button in new[] { home, library, plugins }) { Controls.Add(button); hints.SetToolTip(button, button.AccessibleName); }
            settings.Dock = DockStyle.Left; settings.Width = 32; settingsRow.Controls.Add(settingsLabel); settingsRow.Controls.Add(settings);
            settingsLabel.Click += (_, e) => { if (settings.Enabled) openSettings(); };
            Controls.Add(settingsRow); Controls.Add(search); Controls.Add(tree);
            Controls.Add(searchButton); Controls.Add(projectsLabel); searchButton.Compact = true;
            searchButton.Click += (_, e) => { searching = !searching; if (!searching) search.Clear(); Arrange(); if (searching) search.Focus(); };
            refreshTimer.Tick += (_, e) => { refreshTimer.Stop(); LoadData(); };
            home.Click += (_, e) => HomeRequested?.Invoke();
            library.Click += (_, e) => LibraryRequested?.Invoke(); plugins.Click += (_, e) => { if (!Busy) PluginsRequested?.Invoke(); };
            search.TextChanged += (_, e) => BindHistory();
            tree.ItemHeight = Math.Max(28, Font.Height + 10);
            tree.DrawNode += DrawNode;
            tree.NodeMouseClick += (_, e) => {
                if (e.Node.Tag is string moreGroupKey) { if (e.Button == MouseButtons.Left) { showAllGroups.Add(moreGroupKey); BindHistory(); } return; }
                if (e.Node.Tag is JObject entry) {
                    var id = (string)entry["id"];
                    if (e.Button == MouseButtons.Right || ConvMoreBounds(e.Node).Contains(e.Location)) ConversationContextRequested?.Invoke(id, tree, e.Location);
                    else if (ArchiveBounds(e.Node).Contains(e.Location)) ConversationArchiveRequested?.Invoke(id);
                    else if (PinBounds(e.Node).Contains(e.Location)) ConversationPinRequested?.Invoke(id);
                    else if (e.Button == MouseButtons.Left) ConversationRequested?.Invoke(id);
                }
                else if (e.Node.Tag is SidebarProjectGroup group) { if (e.Button == MouseButtons.Right || MoreBounds(e.Node).Contains(e.Location)) ProjectContextRequested?.Invoke(group, tree, e.Location); else if (NewBounds(e.Node).Contains(e.Location)) ProjectNewTaskRequested?.Invoke(group); else if (e.Button == MouseButtons.Left) e.Node.Toggle(); } else if (e.Button == MouseButtons.Left) e.Node.Toggle(); };
            tree.MouseMove += (_, e) => { var next = tree.GetNodeAt(e.Location); if (next == hovered) return; var previous = hovered; hovered = next; InvalidateNode(previous); InvalidateNode(next); };
            tree.MouseLeave += (_, e) => { var previous = hovered; hovered = null; InvalidateNode(previous); };
            tree.KeyDown += (_, e) => { if (e.KeyCode != Keys.Enter || tree.SelectedNode == null) return; e.Handled = true; if (tree.SelectedNode.Tag is JObject entry) { if (!Busy) ConversationRequested?.Invoke((string)entry["id"]); } else tree.SelectedNode.Toggle(); };
            Resize += (_, e) => Arrange(); FontChanged += (_, e) => Arrange(); Arrange();
        }
        private static Color SidebarColor() => SystemInformation.HighContrast || SystemColors.Control.R < 128 ? SystemColors.Control : Color.FromArgb(249, 249, 249);
        protected override void OnSystemColorsChanged(EventArgs e) { base.OnSystemColorsChanged(e); BackColor = SidebarColor(); tree.BackColor = BackColor; Invalidate(true); }
        private void Arrange()
        {
            var row = Math.Max(34, Font.Height + 14); var y = 7;
            foreach (var button in new[] { home, library, plugins }) { button.Compact = true; button.SetBounds(4, y, 34, row); button.BackColor = BackColor; y += row + 7; }
            searchButton.Visible = projectsLabel.Visible = tree.Visible = expanded; settingsLabel.Visible = false;
            searchButton.SetBounds(Math.Max(44, Width - 36), 9, 28, 28); projectsLabel.SetBounds(63, row + 16, Math.Max(20, Width - 72), 25);
            search.Visible = expanded && searching; search.SetBounds(58, projectsLabel.Bottom + 3, Math.Max(20, Width - 68), Font.Height + 10);
            var top = searching ? search.Bottom + 8 : projectsLabel.Bottom + 5;
            settingsRow.SetBounds(0, Math.Max(y + row + 10, Height - row - 5), 44, row);
            settingsRow.BackColor = BackColor; foreach (Control item in settingsRow.Controls) item.BackColor = BackColor;
            tree.BackColor = BackColor; tree.ItemHeight = Math.Max(31, Font.Height + 13); tree.SetBounds(49, top, Math.Max(20, Width - 52), Math.Max(0, Height - top - 12));
            plugins.Enabled = !Busy; Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); using (var pen = new Pen(SystemColors.ControlLight)) e.Graphics.DrawLine(pen, 44, 10, 44, Height - 12);
            if (!expanded) return;
            using (var bold = BrandFont(e.Graphics, Math.Max(1, Width - 104)))
            using (var subtitle = new Font(Font.FontFamily, Math.Max(7, Font.Size * .78f), FontStyle.Regular)) {
                var width = Math.Max(1, Width - 104);
                TextRenderer.DrawText(e.Graphics, ProductBrand.Core, bold, new Rectangle(63, 7, width, Font.Height + 4), ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(e.Graphics, "GIS Agent", subtitle, new Rectangle(63, 10 + Font.Height, width, subtitle.Height + 3), SystemColors.GrayText, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }
        private Font BrandFont(Graphics graphics, int width)
        {
            var size = Font.Size; var font = new Font(Font.FontFamily, size, FontStyle.Bold);
            while (size > 7 && TextRenderer.MeasureText(graphics, ProductBrand.Core, font, new Size(10000, 1000), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width > width - 3) { font.Dispose(); size = Math.Max(7, size - .5f); font = new Font(Font.FontFamily, size, FontStyle.Bold); }
            return font;
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); loading = false; RefreshData(selectedId); }
        protected override void OnHandleDestroyed(EventArgs e) { generation++; loading = false; base.OnHandleDestroyed(e); }
        internal void RefreshData(string activeId)
        {
            if (closed) return; if (selectedId != activeId) { var previous = tree.Nodes.Find(selectedId ?? "", true).FirstOrDefault(); selectedId = activeId; var next = tree.Nodes.Find(activeId ?? "", true).FirstOrDefault(); if (next != null && tree.SelectedNode != next) tree.SelectedNode = next; InvalidateNode(previous); InvalidateNode(next); }
            refreshTimer.Stop(); if (IsHandleCreated) refreshTimer.Start();
        }
        private void LoadData()
        {
            if (closed) return;
            if (!IsHandleCreated || loading) { refreshAgain = true; return; }
            loading = true; refreshAgain = false; var version = ++generation;
            Task.Run(() => new JToken[] { WorkProjects.List(), ConversationStore.List(), WorkProjects.SidebarGroups() }).ContinueWith(task => {
                var failure = task.Exception?.GetBaseException(); if (closed || !IsHandleCreated) return;
                try { BeginInvoke(new Action(() => {
                    if (closed || generation != version) return; loading = false;
                    if (failure == null) { var changed = !JToken.DeepEquals(projects, task.Result[0]) || !JToken.DeepEquals(conversations, task.Result[1]) || !JToken.DeepEquals(groupSettings, task.Result[2]); projects = (JArray)task.Result[0]; conversations = (JArray)task.Result[1]; groupSettings = (JObject)task.Result[2]; if (changed || tree.Nodes.Count == 0) BindHistory(); }
                    else hints.SetToolTip(tree, "暂时无法读取聊天记录：" + failure.Message);
                    if (refreshAgain) RefreshData(selectedId);
                })); } catch (InvalidOperationException) { }
            });
        }
        private void BindHistory()
        {
            if (closed) return;
            CaptureExpanded(tree.Nodes);
            var query = search.Text.Trim(); var groups = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            var memberIds = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in projects.OfType<JObject>()) { var key = "id:" + (string)item["id"]; if ((bool?)groupSettings[key]?["hidden"] == true) continue; groups[key] = Group(key, (string)item["name"], item, (string)item["researchRoot"]); }
            foreach (var item in conversations.OfType<JObject>()) {
                var root = (string)item["researchRoot"]; var known = projects.OfType<JObject>().FirstOrDefault(project => (string)project["id"] == (string)item["workProjectId"] || !string.IsNullOrEmpty(root) && string.Equals(root, (string)project["researchRoot"], StringComparison.OrdinalIgnoreCase));
                var map = (string)item["projectFile"]; var key = known != null ? "id:" + (string)known["id"] : !string.IsNullOrEmpty(root) ? "root:" + root : !string.IsNullOrEmpty(map) ? "map:" + map : "unassigned";
                var title = known != null ? (string)known["name"] : !string.IsNullOrEmpty(root) ? (string)item["projectName"] ?? Path.GetFileName(root.TrimEnd('\\', '/')) : !string.IsNullOrEmpty(map) ? Path.GetFileNameWithoutExtension(map) : "其他对话";
                if ((bool?)groupSettings[key]?["hidden"] == true || !string.IsNullOrEmpty(root) && (bool?)groupSettings["root:" + root]?["hidden"] == true) { key = "unassigned"; title = "其他对话"; }
                if (!groups.TryGetValue(key, out var group)) { group = Group(key, title, known, root ?? (!string.IsNullOrEmpty(map) ? Path.GetDirectoryName(map) : null)); groups[key] = group; }
                if (!memberIds.TryGetValue(key, out var members)) { members = new List<string>(); memberIds[key] = members; } members.Add((string)item["id"]);
                var text = (string)item["title"] ?? "新对话";
                if (query.Length > 0 && text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0 && group.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                group.Nodes.Add(new TreeNode(text) { Name = (string)item["id"], Tag = item, ToolTipText = text + "\n" + (string)item["updatedUtc"] });
            }
            var nodes = new List<TreeNode>(); var sections = new Dictionary<string, TreeNode>();
            foreach (var group in groups.Values.OrderByDescending(node => (bool?)groupSettings[node.Name]?["pinned"] == true)) {
                if (group.Tag is SidebarProjectGroup info) info.ConversationIds = memberIds.TryGetValue(group.Name, out var members) ? members.ToArray() : new string[0];
                if (query.Length > 0 && group.Nodes.Count == 0 && group.Text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                const int collapseLimit = 8;
                if (query.Length == 0 && group.Nodes.Count > collapseLimit && !showAllGroups.Contains(group.Name))
                {
                    var total = group.Nodes.Count;
                    var keep = new List<TreeNode>();
                    for (var i = 0; i < group.Nodes.Count; i++)
                    {
                        var child = group.Nodes[i];
                        if (i < collapseLimit || child.Name == selectedId) keep.Add(child);
                    }
                    group.Nodes.Clear();
                    foreach (var k in keep) group.Nodes.Add(k);
                    group.Nodes.Add(new TreeNode($"显示全部 ({total}) ▾") { Name = "more:" + group.Name, Tag = group.Name });
                }
                var section = (string)groupSettings[group.Name]?["section"]; if (string.IsNullOrEmpty(section)) nodes.Add(group); else { if (!sections.TryGetValue(section, out var parent)) { parent = new TreeNode(section) { Name = "section:" + section }; sections[section] = parent; nodes.Add(parent); } parent.Nodes.Add(group); }
            }
            if (nodes.Count == 0) nodes.Add(new TreeNode(query.Length == 0 ? "暂无聊天记录" : "没有匹配的项目或聊天") { Name = "empty" });
            var topNode = tree.TopNode?.Name; tree.BeginUpdate(); try { SyncNodes(tree.Nodes, nodes); var selected = tree.Nodes.Find(selectedId ?? "", true).FirstOrDefault(); if (selected != null && selected != tree.SelectedNode) tree.SelectedNode = selected; var top = tree.Nodes.Find(topNode ?? "", true).FirstOrDefault(); if (top != null) tree.TopNode = top; } finally { tree.EndUpdate(); } RebuildCount++;
        }
        private void CaptureExpanded(TreeNodeCollection nodes) { foreach (TreeNode node in nodes) { if (node.Nodes.Count > 0) expandedGroups[node.Name] = node.IsExpanded; CaptureExpanded(node.Nodes); } }
        private TreeNode Group(string key, string title, JObject project, string root) { return new TreeNode((string)groupSettings[key]?["title"] ?? title) { Name = key, ToolTipText = root, Tag = new SidebarProjectGroup { Key = key, Project = key == "unassigned" ? null : project, Root = key == "unassigned" ? null : root, Title = (string)groupSettings[key]?["title"] ?? title, ConversationIds = new string[0] } }; }
        private void SyncNodes(TreeNodeCollection target, IList<TreeNode> desired) { var names = new HashSet<string>(desired.Select(item => item.Name)); foreach (var stale in target.Cast<TreeNode>().Where(item => !names.Contains(item.Name)).ToArray()) stale.Remove(); for (var index = 0; index < desired.Count; index++) { var next = desired[index]; var node = target.Cast<TreeNode>().FirstOrDefault(item => item.Name == next.Name); if (node == null) { node = new TreeNode { Name = next.Name }; target.Insert(index, node); } else if (target.IndexOf(node) != index) { node.Remove(); target.Insert(index, node); } node.Text = next.Text; node.Tag = next.Tag; node.ToolTipText = next.ToolTipText; SyncNodes(node.Nodes, next.Nodes.Cast<TreeNode>().ToArray()); if (node.Nodes.Count > 0 && (!expandedGroups.TryGetValue(node.Name, out var open) || open || search.Text.Length > 0)) node.Expand(); } }
        private void InvalidateNode(TreeNode node) { if (node != null && node.TreeView == tree) tree.Invalidate(new Rectangle(0, node.Bounds.Y, tree.Width, tree.ItemHeight)); }
        private Rectangle MoreBounds(TreeNode node) => new Rectangle(tree.ClientSize.Width - 52, node.Bounds.Y, 24, tree.ItemHeight);
        private Rectangle NewBounds(TreeNode node) => new Rectangle(tree.ClientSize.Width - 26, node.Bounds.Y, 24, tree.ItemHeight);
        private Rectangle ArchiveBounds(TreeNode node) => new Rectangle(tree.ClientSize.Width - 74, node.Bounds.Y, 22, tree.ItemHeight);
        private Rectangle PinBounds(TreeNode node) => new Rectangle(tree.ClientSize.Width - 50, node.Bounds.Y, 22, tree.ItemHeight);
        private Rectangle ConvMoreBounds(TreeNode node) => new Rectangle(tree.ClientSize.Width - 26, node.Bounds.Y, 22, tree.ItemHeight);
        private void DrawNode(object sender, DrawTreeNodeEventArgs e)
        {
            var bounds = new Rectangle(2, e.Bounds.Y, Math.Max(20, tree.ClientSize.Width - 5), tree.ItemHeight);
            using (var brush = new SolidBrush(tree.BackColor)) e.Graphics.FillRectangle(brush, bounds);
            var isEntry = e.Node.Tag is JObject;
            var isMore = e.Node.Tag is string;
            var isGroup = e.Node.Tag is SidebarProjectGroup;
            var activeOrHover = e.Node.Name == selectedId || e.Node == hovered;
            if (activeOrHover && !isMore)
            {
                using (var brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Highlight : SystemColors.Control.R < 128 ? SystemColors.Control : Color.FromArgb(e.Node.Name == selectedId ? 236 : 243, e.Node.Name == selectedId ? 239 : 245, e.Node.Name == selectedId ? 243 : 248)))
                using (var path = new GraphicsPath()) { path.AddArc(bounds.X, bounds.Y + 2, 12, 12, 180, 90); path.AddArc(bounds.Right - 12, bounds.Y + 2, 12, 12, 270, 90); path.AddArc(bounds.Right - 12, bounds.Bottom - 14, 12, 12, 0, 90); path.AddArc(bounds.X, bounds.Bottom - 14, 12, 12, 90, 90); path.CloseFigure(); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; e.Graphics.FillPath(brush, path); }
            }
            var folder = !isEntry && !isMore;
            var x = folder ? 8 : 26;
            var iconColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(120, 130, 145);
            if (folder && e.Node.Name != "empty") SidebarButton.DrawIcon(e.Graphics, "folder", new Rectangle(x, bounds.Y + (bounds.Height - 16) / 2, 16, 16), iconColor);
            var showGroupActions = isGroup && e.Node == hovered;
            var showConvActions = isEntry && activeOrHover;
            var pinned = isEntry && (bool?)((JObject)e.Node.Tag)["pinned"] == true;
            var rightReserve = showConvActions ? 78 : pinned ? 26 : showGroupActions ? 56 : 10;
            var text = new Rectangle(x + (folder ? 22 : 0), bounds.Y, Math.Max(1, bounds.Width - x - rightReserve - (folder ? 22 : 0)), bounds.Height);
            var textColor = isMore || e.Node.Name == "empty" ? SystemColors.GrayText : isGroup ? (SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(100, 116, 139)) : SystemColors.WindowText;
            TextRenderer.DrawText(e.Graphics, e.Node.Text, tree.Font, text, textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (showGroupActions)
            {
                DrawVerticalDots(e.Graphics, MoreBounds(e.Node), iconColor);
                if (!string.IsNullOrEmpty(((SidebarProjectGroup)e.Node.Tag).Root))
                    DrawPlusIcon(e.Graphics, NewBounds(e.Node), iconColor);
            }
            else if (showConvActions)
            {
                DrawArchiveIcon(e.Graphics, ArchiveBounds(e.Node), iconColor);
                DrawPinIcon(e.Graphics, PinBounds(e.Node), pinned ? SystemColors.HotTrack : iconColor, pinned);
                DrawVerticalDots(e.Graphics, ConvMoreBounds(e.Node), iconColor);
            }
            else if (pinned)
            {
                DrawPinIcon(e.Graphics, ConvMoreBounds(e.Node), SystemColors.HotTrack, true);
            }
        }
        private static void DrawVerticalDots(Graphics g, Rectangle r, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var cx = r.X + r.Width / 2f; var cy = r.Y + r.Height / 2f;
            using (var b = new SolidBrush(color))
            {
                g.FillEllipse(b, cx - 1.2f, cy - 5.2f, 2.4f, 2.4f);
                g.FillEllipse(b, cx - 1.2f, cy - 1.2f, 2.4f, 2.4f);
                g.FillEllipse(b, cx - 1.2f, cy + 2.8f, 2.4f, 2.4f);
            }
        }
        private static void DrawPlusIcon(Graphics g, Rectangle r, Color color)
        {
            var cx = r.X + r.Width / 2f; var cy = r.Y + r.Height / 2f;
            using (var p = new Pen(color, 1.4f))
            {
                g.DrawLine(p, cx - 4.5f, cy, cx + 4.5f, cy);
                g.DrawLine(p, cx, cy - 4.5f, cx, cy + 4.5f);
            }
        }
        private static void DrawArchiveIcon(Graphics g, Rectangle r, Color color)
        {
            var cx = r.X + r.Width / 2; var cy = r.Y + r.Height / 2;
            using (var p = new Pen(color, 1.2f))
            {
                g.DrawRectangle(p, cx - 5, cy - 5, 10, 3);
                g.DrawRectangle(p, cx - 4, cy - 2, 8, 7);
                g.DrawLine(p, cx, cy, cx, cy + 3);
                g.DrawLine(p, cx - 2, cy + 1, cx, cy + 3);
                g.DrawLine(p, cx + 2, cy + 1, cx, cy + 3);
            }
        }
        private static void DrawPinIcon(Graphics g, Rectangle r, Color color, bool filled)
        {
            var cx = r.X + r.Width / 2f; var cy = r.Y + r.Height / 2f;
            using (var p = new Pen(color, 1.2f))
            {
                if (filled) using (var b = new SolidBrush(color)) g.FillRectangle(b, cx - 3f, cy - 5f, 6f, 4f);
                else g.DrawRectangle(p, cx - 3f, cy - 5f, 6f, 4f);
                g.DrawLine(p, cx - 4.5f, cy + 1f, cx + 4.5f, cy + 1f);
                g.DrawLine(p, cx, cy + 1f, cx, cy + 5.5f);
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) { closed = true; refreshTimer.Dispose(); hints.Dispose(); } base.Dispose(disposing); }
    }
    internal sealed class SidebarProjectGroup { internal string Key, Root, Title; internal JObject Project; internal string[] ConversationIds; }
    internal sealed class SidebarHistoryTree : TreeView { [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam); protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SendMessage(Handle, 0x112C, new IntPtr(4), new IntPtr(4)); } }

    internal sealed class SidebarButton : Button
    {
        private readonly string icon;
        private bool hover;
        internal bool Active { get; set; }
        internal bool Compact { get; set; }
        internal SidebarButton(string icon, string text)
        {
            this.icon = icon; Text = text; AccessibleName = text; FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
            MouseEnter += (_, e) => { hover = true; Invalidate(); }; MouseLeave += (_, e) => { hover = false; Invalidate(); };
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (hover || Focused || Active) using (var brush = new SolidBrush(SystemColors.Control)) using (var path = new GraphicsPath()) { var bounds = new Rectangle(2, 2, Width - 4, Height - 4); path.AddArc(bounds.Left, bounds.Top, 10, 10, 180, 90); path.AddArc(bounds.Right - 10, bounds.Top, 10, 10, 270, 90); path.AddArc(bounds.Right - 10, bounds.Bottom - 10, 10, 10, 0, 90); path.AddArc(bounds.Left, bounds.Bottom - 10, 10, 10, 90, 90); path.CloseFigure(); e.Graphics.FillPath(brush, path); }
            var color = Enabled ? ForeColor : SystemColors.GrayText; DrawIcon(e.Graphics, icon, new Rectangle(Compact ? (Width - 18) / 2 : 11, (Height - 18) / 2, 18, 18), color);
            if (!Compact) TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(39, 0, Math.Max(1, Width - 45), Height), color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        internal static void DrawIcon(Graphics graphic, string icon, Rectangle area, Color color)
        {
            var x = area.X; var y = area.Y; using (var pen = new Pen(color, 1.1f)) {
                if (icon == "home") { using (var brush = new SolidBrush(color)) graphic.FillPolygon(brush, new[] { new Point(x + 1, y + 8), new Point(x + 9, y + 1), new Point(x + 17, y + 8), new Point(x + 15, y + 8), new Point(x + 15, y + 16), new Point(x + 11, y + 16), new Point(x + 11, y + 11), new Point(x + 7, y + 11), new Point(x + 7, y + 16), new Point(x + 3, y + 16), new Point(x + 3, y + 8) }); }
                else if (icon == "new") { graphic.DrawRectangle(pen, x + 3, y + 5, 10, 10); graphic.DrawLine(pen, x + 8, y + 10, x + 16, y + 2); }
                else if (icon == "library") { graphic.DrawRectangle(pen, x + 3, y + 3, 5, 12); graphic.DrawRectangle(pen, x + 10, y + 3, 5, 12); }
                else if (icon == "plugins") { graphic.DrawRectangle(pen, x + 3, y + 6, 12, 10); graphic.DrawArc(pen, x + 6, y + 1, 6, 8, 180, 180); }
                else if (icon == "history") { graphic.DrawEllipse(pen, x + 2, y + 2, 14, 14); graphic.DrawLine(pen, x + 9, y + 5, x + 9, y + 9); graphic.DrawLine(pen, x + 9, y + 9, x + 13, y + 9); }
                else if (icon == "search") { graphic.DrawEllipse(pen, x + 3, y + 2, 10, 10); graphic.DrawLine(pen, x + 11, y + 11, x + 16, y + 16); }
                else { graphic.DrawLines(pen, new[] { new Point(x + 1, y + 6), new Point(x + 1, y + 3), new Point(x + 7, y + 3), new Point(x + 9, y + 6), new Point(x + 16, y + 6), new Point(x + 16, y + 15), new Point(x + 1, y + 15), new Point(x + 1, y + 6) }); }
            }
        }
    }
}
