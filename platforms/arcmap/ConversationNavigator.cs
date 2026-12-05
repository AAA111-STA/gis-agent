using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    internal sealed class ConversationAnchor
    {
        internal int MessageIndex;
        internal Control Target;
        internal Func<string> Question, Answer;
    }
    internal sealed class ConversationNavigator : Control
    {
        private readonly Func<IReadOnlyList<ConversationAnchor>> entries;
        private readonly Func<int> active;
        private readonly Func<int, bool> bookmarked;
        private readonly Action<ConversationAnchor> jump;
        private readonly Action<int> bookmark;
        private readonly ToolStripDropDown popup = new ToolStripDropDown { Padding = Padding.Empty, AutoClose = false };
        private readonly PreviewCard preview;
        private readonly Timer hide = new Timer { Interval = 180 };
        private int hovered = -1;
        internal event Action<int> ScrollRequested;
        internal int EntryCount => entries().Count;
        internal ConversationNavigator(Func<IReadOnlyList<ConversationAnchor>> entries, Func<int> active, Func<int, bool> bookmarked, Action<ConversationAnchor> jump, Action<int> bookmark)
        {
            this.entries = entries; this.active = active; this.bookmarked = bookmarked; this.jump = jump; this.bookmark = bookmark;
            Dock = DockStyle.Left; Width = 16; TabStop = true; AccessibleName = "对话定位导航条";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            preview = new PreviewCard(() => ToggleHovered()); popup.Items.Add(new ToolStripControlHost(preview) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false });
            hide.Tick += (_, e) => { if (!popup.Visible || !popup.Bounds.Contains(Cursor.Position) && !RectangleToScreen(ClientRectangle).Contains(Cursor.Position)) { popup.Close(); hovered = -1; Invalidate(); hide.Stop(); } };
            MouseLeave += (_, e) => hide.Start(); preview.MouseLeave += (_, e) => hide.Start(); preview.MouseEnter += (_, e) => hide.Start();
        }
        private float Step => EntryCount <= 1 ? 9 : Math.Min(10f, Math.Max(1f, Height - 28f) / (EntryCount - 1));
        private float StartY => EntryCount <= 0 ? 14f : Math.Max(14f, (Height - (EntryCount - 1) * Step) / 2f);
        private int IndexAt(int y) => EntryCount == 0 ? -1 : Math.Max(0, Math.Min(EntryCount - 1, (int)Math.Round((y - StartY) / Step)));
        internal void RefreshEntries() { Visible = EntryCount > 0; Invalidate(); if (popup.Visible && hovered >= 0 && hovered < EntryCount) UpdatePreview(); }
        internal void JumpTo(int index) { if (index >= 0 && index < EntryCount) { jump(entries()[index]); Invalidate(); } }
        internal void ToggleBookmark(int index) { if (index >= 0 && index < EntryCount) { bookmark(entries()[index].MessageIndex); UpdatePreview(); Invalidate(); } }
        private void ToggleHovered() => ToggleBookmark(hovered);
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); hide.Start(); var index = IndexAt(e.Y); if (index < 0 || index == hovered && popup.Visible) return; hovered = index; ShowPreview(); Invalidate();
        }
        private void UpdatePreview()
        {
            if (hovered < 0 || hovered >= EntryCount) return; var entry = entries()[hovered];
            preview.SetContent(entry.Question(), entry.Answer(), bookmarked(entry.MessageIndex));
        }
        internal void ShowPreviewAt(int index) { hovered = index; ShowPreview(); }
        internal Control PreparePreview(int index, int width) { hovered = index; preview.Size = new Size(width, 112); UpdatePreview(); return preview; }
        private void ShowPreview()
        {
            if (hovered < 0 || hovered >= EntryCount || !IsHandleCreated) return;
            var width = Math.Max(170, Math.Min(320, (Parent?.ClientSize.Width ?? 340) - 24)); PreparePreview(hovered, width); popup.Items[0].Size = preview.Size;
            UpdatePreview(); popup.Show(this, new Point(Width + 7, Math.Max(0, Math.Min(Height - 115, (int)(StartY + hovered * Step))))); hide.Start();
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left) JumpTo(IndexAt(e.Y)); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); ScrollRequested?.Invoke(e.Delta); }
        protected override bool IsInputKey(Keys keyData) => keyData == Keys.Up || keyData == Keys.Down || base.IsInputKey(keyData);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); if (EntryCount == 0) return;
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) { hovered = Math.Max(0, Math.Min(EntryCount - 1, (hovered < 0 ? active() : hovered) + (e.KeyCode == Keys.Down ? 1 : -1))); ShowPreview(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { JumpTo(hovered < 0 ? active() : hovered); e.Handled = true; }
            else if (e.KeyCode == Keys.Space) { ToggleBookmark(hovered < 0 ? active() : hovered); e.Handled = true; }
            else if (e.KeyCode == Keys.Escape) { popup.Close(); e.Handled = true; }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var current = active(); var list = entries();
            if (list.Count == 0) return;
            var cx = Width / 2f;
            var startY = StartY;
            for (var i = 0; i < list.Count; i++)
            {
                var marked = bookmarked(list[i].MessageIndex);
                var selected = i == current;
                var isHovered = i == hovered;
                var y = startY + i * Step;
                var color = marked ? SystemColors.HotTrack
                    : selected ? Color.FromArgb(75, 85, 99)
                    : isHovered ? Color.FromArgb(107, 114, 128)
                    : Color.FromArgb(209, 213, 219);
                using (var brush = new SolidBrush(color))
                {
                    if (marked || isHovered)
                    {
                        var h = 7f; var w = 3f;
                        using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                        {
                            path.AddArc(cx - w / 2f, y - h / 2f, w, w, 180, 180);
                            path.AddArc(cx - w / 2f, y + h / 2f - w, w, w, 0, 180);
                            path.CloseFigure();
                            e.Graphics.FillPath(brush, path);
                        }
                    }
                    else
                    {
                        var d = selected ? 5f : 4f;
                        e.Graphics.FillEllipse(brush, cx - d / 2f, y - d / 2f, d, d);
                    }
                }
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) { hide.Dispose(); popup.Dispose(); } base.Dispose(disposing); }

        private sealed class PreviewCard : UserControl
        {
            private readonly Button mark = new Button { FlatStyle = FlatStyle.Flat, Size = new Size(25, 25), AccessibleName = "标记或取消标记对话节点" };
            private string question = "", answer = "";
            private bool marked;
            internal PreviewCard(Action toggle)
            {
                BackColor = SystemColors.Window; Padding = new Padding(10); mark.FlatAppearance.BorderSize = 0; mark.Click += (_, e) => toggle(); Controls.Add(mark);
                mark.Paint += (_, e) => { e.Graphics.Clear(BackColor); using (var pen = new Pen(marked ? SystemColors.HotTrack : SystemColors.GrayText, 1)) { var points = new[] { new Point(8, 6), new Point(17, 6), new Point(17, 19), new Point(12, 15), new Point(8, 19), new Point(8, 6) }; if (marked) using (var fill = new SolidBrush(SystemColors.HotTrack)) e.Graphics.FillPolygon(fill, points); else e.Graphics.DrawLines(pen, points); } };
                Resize += (_, e) => mark.Location = new Point(Math.Max(0, Width - 33), 6);
            }
            internal void SetContent(string title, string text, bool selected) { question = Clip(title, 180); answer = Clip(text, 300); marked = selected; mark.AccessibleDescription = selected ? "已标记" : "未标记"; Invalidate(true); }
            private static string Clip(string text, int length) { var clean = Regex.Replace(text ?? "", "\\s+", " ").Trim(); return clean.Length > length ? clean.Substring(0, length) + "…" : clean; }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e); using (var pen = new Pen(SystemColors.ControlLight)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                using (var font = new Font(Font, FontStyle.Bold)) TextRenderer.DrawText(e.Graphics, question, font, new Rectangle(11, 9, Math.Max(1, Width - 49), 24), SystemColors.WindowText, TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(e.Graphics, answer.Length == 0 ? "此节点尚无回复" : answer, Font, new Rectangle(11, 38, Math.Max(1, Width - 23), 62), SystemColors.GrayText, TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }
}
