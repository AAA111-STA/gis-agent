using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    // Narrow editor gutter with a substantial thumb; all movement is backed by
    // the native edit's actual wrapped-line position, not a decorative indicator.
    internal sealed class InputScrollBar : Control
    {
        private int lines = 1, page = 1, first, dragOffset = -1, wheel;
        private bool hovered;
        internal event Action<int> ScrollRequested;
        internal int GutterWidth => Math.Max(8, (int)Math.Round(8 * DeviceDpi / 96d));
        private int Maximum => Math.Max(0, lines - page);
        internal Rectangle ThumbBounds {
            get {
                var inset = Math.Max(1, (int)Math.Round(DeviceDpi / 96d));
                var height = Math.Min(Height, Math.Max((int)Math.Round(20 * DeviceDpi / 96d), (int)((long)Height * page / Math.Max(1, lines))));
                var y = Maximum == 0 ? 0 : (int)((long)Math.Max(0, Height - height) * first / Maximum);
                return new Rectangle(inset, y, Math.Max(2, Width - 2 * inset), Math.Max(1, height));
            }
        }
        internal InputScrollBar()
        {
            TabStop = false; AccessibleName = "滚动输入内容"; AccessibleRole = AccessibleRole.ScrollBar;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = SystemColors.Window;
        }
        internal void SetRange(int totalLines, int visibleLines, int firstLine)
        {
            var nextLines = Math.Max(1, totalLines); var nextPage = Math.Max(1, visibleLines); var nextFirst = Math.Max(0, Math.Min(Math.Max(0, nextLines - nextPage), firstLine));
            if (lines == nextLines && page == nextPage && first == nextFirst) return;
            lines = nextLines; page = nextPage; first = nextFirst; Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(SystemColors.Window); var bounds = ThumbBounds;
            var color = SystemInformation.HighContrast ? SystemColors.WindowText : hovered || Capture ? Color.FromArgb(105, 105, 105) : SystemColors.Window.R < 128 ? Color.FromArgb(155, 155, 155) : Color.FromArgb(145, 145, 145);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(color, bounds.Width) { StartCap = LineCap.Round, EndCap = LineCap.Round }) {
                var middle = bounds.Left + bounds.Width / 2f; var radius = bounds.Width / 2f;
                e.Graphics.DrawLine(pen, middle, bounds.Top + radius, middle, Math.Max(bounds.Top + radius, bounds.Bottom - radius));
            }
        }
        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return;
            var thumb = ThumbBounds;
            if (e.Y >= thumb.Top && e.Y < thumb.Bottom) { dragOffset = e.Y - thumb.Top; Capture = true; Invalidate(); }
            else ScrollRequested?.Invoke(Math.Max(0, Math.Min(Maximum, first + (e.Y < thumb.Top ? -page : page))));
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); if (dragOffset < 0 || !Capture) return;
            var distance = Math.Max(1, Height - ThumbBounds.Height); var top = Math.Max(0, Math.Min(distance, e.Y - dragOffset));
            ScrollRequested?.Invoke((int)Math.Round((double)top * Maximum / distance));
        }
        protected override void OnMouseUp(MouseEventArgs e) { dragOffset = -1; Capture = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) dragOffset = -1; base.OnMouseCaptureChanged(e); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            wheel += e.Delta; var steps = wheel / 120; wheel %= 120; var amount = SystemInformation.MouseWheelScrollLines;
            if (steps != 0 && amount != 0) ScrollRequested?.Invoke(Math.Max(0, Math.Min(Maximum, first - steps * (amount < 0 ? page : amount))));
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
        }
        protected override void OnSystemColorsChanged(EventArgs e) { base.OnSystemColorsChanged(e); BackColor = SystemColors.Window; Invalidate(); }
    }
}
