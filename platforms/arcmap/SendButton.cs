using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    internal sealed class SendButton : Button
    {
        internal bool StopMode { get; set; }
        internal bool ResumeMode { get; set; }
        private bool hovered, pressed;
        internal SendButton() { FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Text = ""; AutoSize = false; TabStop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? SystemColors.Window);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var diameter = Math.Max(10, Math.Min(Width, Height) - 2);
            var circle = new RectangleF((Width - diameter) / 2f, (Height - diameter) / 2f, diameter, diameter);
            var color = !Enabled ? SystemColors.ControlDark : pressed ? SystemColors.ControlDarkDark : hovered ? ControlPaint.Light(SystemColors.WindowText, .25f) : SystemColors.WindowText;
            using (var brush = new SolidBrush(color)) e.Graphics.FillEllipse(brush, circle);
            var x = Width / 2f; var y = Height / 2f;
            using (var pen = new Pen(SystemColors.Window, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) {
                if (StopMode) {
                    using (var brush = new SolidBrush(SystemColors.Window)) {
                        e.Graphics.FillRectangle(brush, x - 4.2f, y - 5f, 2.6f, 10f);
                        e.Graphics.FillRectangle(brush, x + 1.6f, y - 5f, 2.6f, 10f);
                    }
                }
                else if (ResumeMode) {
                    using (var brush = new SolidBrush(SystemColors.Window)) {
                        e.Graphics.FillPolygon(brush, new[] { new PointF(x - 3f, y - 5.5f), new PointF(x + 5f, y), new PointF(x - 3f, y + 5.5f) });
                    }
                }
                else { e.Graphics.DrawLine(pen, x, y + 6, x, y - 6); e.Graphics.DrawLines(pen, new[] { new PointF(x - 4.5f, y - 1.5f), new PointF(x, y - 6), new PointF(x + 4.5f, y - 1.5f) }); }
            }
            if (Focused && ShowFocusCues) { using (var pen = new Pen(SystemColors.Highlight, 1)) e.Graphics.DrawEllipse(pen, RectangleF.Inflate(circle, -2.5f, -2.5f)); }
        }
    }
}
