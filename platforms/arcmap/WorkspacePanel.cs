using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace GisAgent.ArcMap
{
    internal sealed class WorkspacePanel : UserControl
    {
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill, DrawMode = TabDrawMode.OwnerDrawFixed, SizeMode = TabSizeMode.Fixed, ItemSize = new Size(180, 30) };
        private readonly Func<string> root;
        private readonly Func<Control> chat;
        private readonly Func<IDictionary<string, string>> environment;
        internal event Action<string> OutputCreated;
        internal WorkspacePanel(Func<string> root, Func<Control> chat, Func<IDictionary<string, string>> environment)
        {
            this.root = root; this.chat = chat; this.environment = environment; BackColor = SystemColors.Window;
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var add = new Button { Text = "＋", AccessibleName = "新建标签页", Width = 32, Height = 30, FlatStyle = FlatStyle.Flat }; add.FlatAppearance.BorderSize = 0; add.Click += (_, e) => NewTab();
            top.Controls.Add(add); Controls.Add(tabs); Controls.Add(top);
            tabs.DrawItem += DrawTab; tabs.MouseDown += (_, e) => { for (var i = 0; i < tabs.TabCount; i++) if (CloseRect(i).Contains(e.Location)) { CloseTab(i); break; } };
            NewTab();
        }
        private void DrawTab(object sender, DrawItemEventArgs args)
        {
            var rect = tabs.GetTabRect(args.Index); var selected = args.Index == tabs.SelectedIndex;
            using (var brush = new SolidBrush(selected ? SystemColors.Control : SystemColors.Window)) args.Graphics.FillRectangle(brush, rect);
            TextRenderer.DrawText(args.Graphics, tabs.TabPages[args.Index].Text, Font, new Rectangle(rect.X + 12, rect.Y, Math.Max(10, rect.Width - 40), rect.Height), ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            var close = CloseRect(args.Index); using (var pen = new Pen(SystemColors.GrayText)) { args.Graphics.DrawLine(pen, close.Left + 5, close.Top + 5, close.Right - 5, close.Bottom - 5); args.Graphics.DrawLine(pen, close.Right - 5, close.Top + 5, close.Left + 5, close.Bottom - 5); }
        }
        private Rectangle CloseRect(int index) { var rect = tabs.GetTabRect(index); return new Rectangle(rect.Right - 24, rect.Y + (rect.Height - 20) / 2, 20, 20); }
        internal void AddTab(Control control, string title)
        {
            var page = new TabPage(title) { BackColor = SystemColors.Window, Padding = new Padding(0) }; control.Dock = DockStyle.Fill; page.Controls.Add(control); tabs.TabPages.Add(page); tabs.SelectedTab = page;
        }
        internal bool SelectTab(Control control)
        {
            var page = tabs.TabPages.Cast<TabPage>().FirstOrDefault(item => item.Controls.Contains(control)); if (page == null) return false; tabs.SelectedTab = page; return true;
        }
        internal void NewTab()
        {
            var landing = new Panel { BackColor = SystemColors.Window }; var group = new Panel();
            var searchSurface = new WorkspaceSearchSurface(); var search = new CueTextBox { Hint = "搜索项目文件或输入 URL", BorderStyle = BorderStyle.None, AccessibleName = "搜索文件或输入URL" };
            searchSurface.Controls.Add(search); var label = new Label { Text = "打开", ForeColor = SystemColors.GrayText };
            var tiles = new FlowLayoutPanel { WrapContents = true, Padding = Padding.Empty, Margin = Padding.Empty };
            Action<string, Action> tile = (caption, action) => { var button = new WorkspaceTile(caption); button.Click += (_, e) => action(); tiles.Controls.Add(button); };
            tile("侧边聊天", () => AddTab(chat(), "侧边聊天")); tile("终端", OpenTerminal);
            tile("新建页面", NewNote); tile("文件", () => AddTab(new WorkspaceFiles(root(), OpenPath), "文件"));
            group.Controls.Add(searchSurface); group.Controls.Add(label); group.Controls.Add(tiles); landing.Controls.Add(group);
            var drafts = WorkspaceNote.Drafts(); var recover = new Button { Text = "恢复未保存页面（" + drafts.Length + "）", AutoSize = true, FlatStyle = FlatStyle.Flat, Visible = drafts.Length > 0 }; recover.FlatAppearance.BorderSize = 0; recover.Click += (_, e) => { foreach (var draft in drafts) NewNote(draft); recover.Visible = false; }; group.Controls.Add(recover);
            Action arrange = () => {
                var width = Math.Max(160, Math.Min(580, landing.ClientSize.Width - 40)); var columns = width >= 540 ? 4 : width >= 300 ? 2 : 1;
                var tileWidth = (width - columns * 8) / columns; var tileHeight = Math.Max(80, Font.Height * 3 + 24); var rows = (4 + columns - 1) / columns;
                searchSurface.SetBounds(0, 0, width, Math.Max(43, Font.Height + 25)); search.SetBounds(14, 12, Math.Max(30, width - 28), Font.Height + 3);
                label.SetBounds(0, searchSurface.Bottom + 25, width, Font.Height + 8); tiles.SetBounds(-4, label.Bottom + 8, width + 8, rows * (tileHeight + 8));
                foreach (Control button in tiles.Controls) button.Size = new Size(tileWidth, tileHeight);
                recover.Location = new Point(0, tiles.Bottom + 12); var bottom = recover.Visible ? recover.Bottom + 5 : tiles.Bottom + 2;
                group.SetBounds((landing.ClientSize.Width - width) / 2, Math.Max(20, (int)((landing.ClientSize.Height - bottom) * .38)), width + 4, bottom);
            };
            landing.Resize += (_, e) => arrange();
            search.KeyDown += async (_, e) => { if (search.IsImeComposing || e.KeyCode != Keys.Enter) return; e.SuppressKeyPress = true; var query = search.Text.Trim();
                if (query.Length == 0) return; if (Uri.TryCreate(query, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https")) OpenUrl(query);
                else { var path = Path.IsPathRooted(query) ? query : Path.Combine(root(), query); if (Directory.Exists(path) || File.Exists(path)) OpenPath(path); else await SearchFiles(query); }
            };
            AddTab(landing, "新标签页"); arrange();
        }
        private async Task SearchFiles(string query)
        {
            var result = new ListView { View = View.Details, FullRowSelect = true }; result.Columns.Add("搜索结果（最多100项，限制扫描预算）", 540); AddTab(result, "搜索：" + query);
            var folder = root(); var found = await Task.Run(() => {
                var matches = new List<string>(); var queue = new Queue<string>(); queue.Enqueue(folder); var scanned = 0; var clock = Stopwatch.StartNew();
                while (queue.Count > 0 && scanned < 10000 && matches.Count < 100 && clock.ElapsedMilliseconds < 2500) {
                    var next = queue.Dequeue(); try { foreach (var path in Directory.EnumerateFileSystemEntries(next)) {
                        if (++scanned > 10000 || matches.Count >= 100 || clock.ElapsedMilliseconds > 2500) break;
                        if (Path.GetFileName(path).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0) matches.Add(path);
                        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 && !new[] { ".git", "node_modules", ".svn" }.Contains(Path.GetFileName(path)) && !path.EndsWith(".gdb", StringComparison.OrdinalIgnoreCase)) queue.Enqueue(path);
                    } } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
                }
                return matches;
            });
            if (result.IsDisposed) return; foreach (var path in found) result.Items.Add(new ListViewItem(path) { Tag = path });
            if (found.Count == 0) result.Items.Add(new ListViewItem("扫描范围内未找到匹配项。可输入完整路径打开文件。"));
            result.DoubleClick += (_, e) => { if (result.SelectedItems.Count > 0 && result.SelectedItems[0].Tag is string path) OpenPath(path); };
        }
        internal void OpenTerminal() => AddTab(new TerminalWorkspace(root(), AddTab, environment), "终端");
        internal void NewNote() { var note = new WorkspaceNote(root()); note.Saved += path => OutputCreated?.Invoke(path); AddTab(note, "新建页面"); }
        private void NewNote(string draft) { var note = new WorkspaceNote(root(), draft); note.Saved += path => OutputCreated?.Invoke(path); AddTab(note, "恢复的页面"); }
        internal void OpenPath(string path)
        {
            try {
                if (Directory.Exists(path)) { AddTab(new WorkspaceFiles(path, OpenPath), new DirectoryInfo(path).Name); return; }
                if (!File.Exists(path)) throw new FileNotFoundException("文件不存在。", path);
                if (new[] { ".txt", ".md", ".json", ".csv", ".tsv", ".py", ".r", ".js", ".cs", ".yaml", ".yml", ".xml", ".log" }.Contains(Path.GetExtension(path).ToLowerInvariant())) {
                    if (new FileInfo(path).Length > 2097152) throw new InvalidOperationException("文件超过2MiB，请使用关联程序查看。");
                    var box = new RichTextBox { ReadOnly = true, WordWrap = false, DetectUrls = true, BorderStyle = BorderStyle.None, Text = File.ReadAllText(path), Font = new Font(FontFamily.GenericMonospace, 10), BackColor = SystemColors.Window };
                    AddTab(box, Path.GetFileName(path));
                } else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            } catch (Exception error) { MessageBox.Show(this, error.Message, "打开文件", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
        internal void OpenUrl(string address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.UserInfo)) { MessageBox.Show(this, "请输入有效的HTTP(S)网址。", "打开网页"); return; }
            AddTab(new WorkspaceBrowser(uri), uri.Host);
        }
        private void CloseTab(int index)
        {
            var page = tabs.TabPages[index];
            if ((page.Controls.OfType<EmbeddedTerminal>().Any(item => item.Running) || page.Controls.OfType<TerminalWorkspace>().Any(item => item.Running)) && MessageBox.Show(this, "此标签页的终端仍在运行。关闭将结束该终端及其子进程，继续吗？", "关闭终端", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            if (page.Controls.OfType<WorkspaceNote>().Any(item => !item.CanClose())) return;
            if (page.Controls.OfType<LibraryPanel>().Any(item => !item.CanClose)) { MessageBox.Show(this, "正在添加资料，请稍后关闭。", "资料库"); return; }
            tabs.TabPages.Remove(page); page.Dispose(); if (tabs.TabCount == 0) NewTab();
        }
        internal bool CanClose()
        {
            if (tabs.TabPages.Cast<TabPage>().SelectMany(page => page.Controls.OfType<LibraryPanel>()).Any(item => !item.CanClose)) { MessageBox.Show(this, "正在添加资料，请稍后关闭。", "资料库"); return false; }
            if (tabs.TabPages.Cast<TabPage>().Any(page => page.Controls.OfType<EmbeddedTerminal>().Any(item => item.Running) || page.Controls.OfType<TerminalWorkspace>().Any(item => item.Running)) && MessageBox.Show(this, "工作区中仍有终端在运行。关闭将结束这些终端，继续吗？", "关闭工作区", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return false;
            return tabs.TabPages.Cast<TabPage>().SelectMany(page => page.Controls.OfType<WorkspaceNote>()).All(note => note.CanClose());
        }
    }

    internal sealed class WorkspaceTile : Button
    {
        private bool hovered;
        internal WorkspaceTile(string caption) { Text = caption; AccessibleName = caption; FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; BackColor = SystemColors.Window; Margin = new Padding(4); MouseEnter += (_, e) => { hovered = true; Invalidate(); }; MouseLeave += (_, e) => { hovered = false; Invalidate(); }; }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var diameter = 26; using (var shape = new System.Drawing.Drawing2D.GraphicsPath()) using (var brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(hovered ? 234 : 245, hovered ? 234 : 245, hovered ? 234 : 245))) {
                shape.AddArc(0, 0, diameter, diameter, 180, 90); shape.AddArc(Width - diameter - 1, 0, diameter, diameter, 270, 90); shape.AddArc(Width - diameter - 1, Height - diameter - 1, diameter, diameter, 0, 90); shape.AddArc(0, Height - diameter - 1, diameter, diameter, 90, 90); shape.CloseFigure(); e.Graphics.FillPath(brush, shape);
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(16, Height - Font.Height - 17, Width - 24, Font.Height + 3), ForeColor, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            var x = 17; var y = 18; using (var pen = new Pen(ForeColor, 1.1f)) {
                if (Text == "终端") { e.Graphics.DrawRectangle(pen, x, y, 14, 12); e.Graphics.DrawLines(pen, new[] { new Point(x + 3, y + 3), new Point(x + 5, y + 5), new Point(x + 3, y + 7) }); }
                else if (Text == "侧边聊天") { e.Graphics.DrawEllipse(pen, x, y, 13, 12); e.Graphics.DrawLine(pen, x + 6, y + 3, x + 6, y + 9); e.Graphics.DrawLine(pen, x + 3, y + 6, x + 9, y + 6); }
                else { e.Graphics.DrawRectangle(pen, x, y, 13, 12); e.Graphics.DrawLine(pen, x + 3, y + 4, x + 10, y + 4); }
            }
        }
    }

    internal sealed class WorkspaceFiles : UserControl
    {
        private readonly TextBox address = new TextBox { Dock = DockStyle.Top };
        private readonly ListView files = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
        private readonly Action<string> open;
        internal WorkspaceFiles(string directory, Action<string> open)
        {
            this.open = open; files.Columns.Add("文件或文件夹", 290); files.Columns.Add("类型", 95); Controls.Add(files); Controls.Add(address);
            address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; LoadDirectory(address.Text); } };
            files.DoubleClick += (_, e) => { if (files.SelectedItems.Count == 0) return; var path = (string)files.SelectedItems[0].Tag; if (Directory.Exists(path)) LoadDirectory(path); else open(path); };
            Resize += (_, e) => { if (files.Columns.Count > 0) files.Columns[0].Width = Math.Max(130, files.ClientSize.Width - 110); }; LoadDirectory(directory);
        }
        private void LoadDirectory(string directory)
        {
            try {
                var path = Path.GetFullPath(directory); var entries = Directory.EnumerateFileSystemEntries(path).Take(500).ToArray(); files.Items.Clear(); address.Text = path;
                var parent = Directory.GetParent(path); if (parent != null) files.Items.Add(new ListViewItem(new[] { "..", "上级目录" }) { Tag = parent.FullName });
                foreach (var item in entries.OrderBy(item => Directory.Exists(item) ? 0 : 1).ThenBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)) files.Items.Add(new ListViewItem(new[] { Path.GetFileName(item), Directory.Exists(item) ? "文件夹" : Path.GetExtension(item) }) { Tag = item });
            } catch (Exception error) { MessageBox.Show(this, error.Message, "文件", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
    }

    internal sealed class WorkspaceNote : UserControl
    {
        private readonly RichTextBox text = new RichTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = SystemColors.Window };
        private readonly string directory; private bool modified;
        private readonly string draft;
        private readonly Timer autosave = new Timer { Interval = 700 };
        private static string DraftRoot => Path.Combine(AgentSettings.Root, "ArcMap", "page-drafts");
        internal static string[] Drafts() => Directory.Exists(DraftRoot) ? Directory.EnumerateFiles(DraftRoot, "*.json").Take(30).ToArray() : new string[0];
        internal event Action<string> Saved;
        internal WorkspaceNote(string directory, string recoveredDraft = null)
        {
            this.directory = directory; draft = recoveredDraft ?? Path.Combine(DraftRoot, Guid.NewGuid().ToString("N") + ".json");
            if (recoveredDraft != null) { try { text.Text = (string)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(recoveredDraft))["text"]; modified = true; } catch (Exception error) { text.Text = "草稿未能恢复：" + error.Message; } }
            var save = new Button { Text = "保存页面…", Dock = DockStyle.Top, Height = 32 };
            Controls.Add(text); Controls.Add(save); text.TextChanged += (_, e) => { modified = true; autosave.Stop(); autosave.Start(); }; save.Click += (_, e) => Save();
            autosave.Tick += (_, e) => { autosave.Stop(); SaveDraft(); };
        }
        private bool Save()
        {
            using (var picker = new SaveFileDialog { InitialDirectory = directory, Filter = "Markdown页面|*.md|文本文件|*.txt", DefaultExt = "md", FileName = "新建页面.md", OverwritePrompt = true }) {
                if (picker.ShowDialog(this) != DialogResult.OK) return false;
                try { File.WriteAllText(picker.FileName, text.Text, new UTF8Encoding(false)); modified = false; if (File.Exists(draft)) File.Delete(draft); Saved?.Invoke(picker.FileName); return true; }
                catch (Exception error) { MessageBox.Show(this, error.Message, "保存页面", MessageBoxButtons.OK, MessageBoxIcon.Error); return false; }
            }
        }
        internal bool CanClose()
        {
            if (!modified) return true; var answer = MessageBox.Show(this, "保存此页面的修改吗？", "新建页面", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.No) { modified = false; if (File.Exists(draft)) File.Delete(draft); return true; } return answer == DialogResult.Yes && Save();
        }
        private void SaveDraft() { if (!modified) return; try { AgentSettings.Save(draft, new Newtonsoft.Json.Linq.JObject { ["text"] = text.Text, ["directory"] = directory, ["updatedUtc"] = DateTime.UtcNow.ToString("O") }); } catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); } }
        protected override void Dispose(bool disposing) { if (disposing) { autosave.Stop(); SaveDraft(); autosave.Dispose(); } base.Dispose(disposing); }
    }

    internal sealed class WorkspaceBrowser : UserControl
    {
        private readonly WebView2 view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
        internal WorkspaceBrowser(Uri uri)
        {
            var address = new TextBox { Dock = DockStyle.Top, Text = uri.AbsoluteUri }; Controls.Add(view); Controls.Add(address);
            Load += async (_, e) => { try {
                await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Path.Combine(AgentSettings.Root, "ArcMap", "browser")));
                view.CoreWebView2.Settings.IsWebMessageEnabled = false;
                view.CoreWebView2.SourceChanged += (sourceSender, args) => address.Text = view.CoreWebView2.Source;
                view.CoreWebView2.NavigationStarting += (navigationSender, args) => { if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var target) || !new[] { "https", "http", "about" }.Contains(target.Scheme)) args.Cancel = true; };
                view.CoreWebView2.NewWindowRequested += (windowSender, args) => { args.Handled = true; if (args.IsUserInitiated && Uri.TryCreate(args.Uri, UriKind.Absolute, out var target) && new[] { "http", "https" }.Contains(target.Scheme)) Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true }); };
                view.CoreWebView2.Navigate(uri.AbsoluteUri);
            } catch (Exception error) { MessageBox.Show(this, "网页组件不可用：" + error.Message, "工作区"); } };
            address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && Uri.TryCreate(address.Text, UriKind.Absolute, out var target) && new[] { "http", "https" }.Contains(target.Scheme)) { e.SuppressKeyPress = true; view.CoreWebView2?.Navigate(target.AbsoluteUri); } };
        }
    }
    internal sealed class WorkspaceSearchSurface : Panel
    {
        internal WorkspaceSearchSurface() { DoubleBuffered = true; BackColor = SystemColors.Window; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = new System.Drawing.Drawing2D.GraphicsPath()) using (var pen = new Pen(SystemColors.ControlLight)) {
                var r = Math.Min(Height - 2, 42); path.AddArc(1, 1, r, r, 90, 180); path.AddArc(Width - r - 2, 1, r, r, 270, 180); path.CloseFigure(); e.Graphics.DrawPath(pen, path);
            }
        }
    }
}
