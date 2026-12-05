using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    internal sealed class HeaderIconButton : Button
    {
        internal string Icon { get; }
        private bool hover;
        internal HeaderIconButton(string icon, string caption)
        {
            Icon = icon; AccessibleName = caption; Text = ""; Size = new Size(30, 30); AutoSize = false;
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Margin = new Padding(1, 0, 1, 0);
            MouseEnter += (_, e) => { hover = true; Invalidate(); }; MouseLeave += (_, e) => { hover = false; Invalidate(); };
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var x = (Width - 18) / 2f; var y = (Height - 18) / 2f;
            if (hover || Focused) using (var brush = new SolidBrush(SystemColors.Control)) e.Graphics.FillEllipse(brush, (Width - 29) / 2f, (Height - 29) / 2f, 29, 29);
            using (var pen = new Pen(Enabled ? ForeColor : SystemColors.GrayText, 1.15f)) using (var brush = new SolidBrush(Enabled ? ForeColor : SystemColors.GrayText)) {
                if (Icon == "more") { for (var i = 0; i < 3; i++) e.Graphics.FillEllipse(brush, x + 3 + i * 5, y + 8, 2, 2); }
                else if (Icon == "share") { e.Graphics.DrawLines(pen, new[] { new PointF(x + 3, y + 10), new PointF(x + 3, y + 15), new PointF(x + 15, y + 15), new PointF(x + 15, y + 10) }); e.Graphics.DrawLine(pen, x + 9, y + 2, x + 9, y + 11); e.Graphics.DrawLines(pen, new[] { new PointF(x + 5, y + 6), new PointF(x + 9, y + 2), new PointF(x + 13, y + 6) }); }
                else if (Icon == "artifacts") { for (var i = 0; i < 3; i++) { e.Graphics.DrawEllipse(pen, x + 2, y + 2 + i * 6, 3, 3); e.Graphics.DrawLine(pen, x + 8, y + 3.5f + i * 6, x + 16, y + 3.5f + i * 6); } }
                else if (Icon == "workspace") { e.Graphics.DrawRectangle(pen, x + 2, y + 3, 14, 12); e.Graphics.DrawLine(pen, x + 11, y + 3, x + 11, y + 15); }
                else if (Icon == "edit") { e.Graphics.DrawPolygon(pen, new[] { new PointF(x + 3, y + 11), new PointF(x + 12, y + 2), new PointF(x + 16, y + 6), new PointF(x + 7, y + 15), new PointF(x + 2, y + 16) }); e.Graphics.DrawLine(pen, x + 10, y + 4, x + 14, y + 8); }
                else if (Icon == "copy") { e.Graphics.DrawLines(pen, new[] { new PointF(x + 5, y + 3), new PointF(x + 3, y + 3), new PointF(x + 3, y + 13) }); e.Graphics.DrawRectangle(pen, x + 6, y + 6, 9, 10); e.Graphics.DrawLine(pen, x + 6, y + 3, x + 12, y + 3); }
                else { e.Graphics.DrawRectangle(pen, x + 3, y + 3, 12, 12); e.Graphics.DrawLine(pen, x + 9, y + 5, x + 9, y + 13); e.Graphics.DrawLine(pen, x + 5, y + 9, x + 13, y + 9); }
            }
        }
    }
}
