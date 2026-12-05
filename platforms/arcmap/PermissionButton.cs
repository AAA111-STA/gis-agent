using System;
using System.Drawing;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    internal sealed class PermissionButton : Button
    {
        private bool hovered;
        private bool pressed;
        internal bool IconOnly { get; set; }
        internal string Mode { get; set; } = "ask";
        protected override bool ShowFocusCues => false;
        internal PermissionButton()
        {
            Text = "请求批准 ▾";
            AutoEllipsis = true;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            MouseEnter += (_, __) => { hovered = true; Invalidate(); };
            MouseLeave += (_, __) => { hovered = false; pressed = false; Invalidate(); };
            MouseDown += (_, __) => { pressed = true; Invalidate(); };
            MouseUp += (_, __) => { pressed = false; Invalidate(); };
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? SystemColors.Window);
            var state = !Enabled ? System.Windows.Forms.VisualStyles.PushButtonState.Disabled
                : pressed ? System.Windows.Forms.VisualStyles.PushButtonState.Pressed
                : hovered ? System.Windows.Forms.VisualStyles.PushButtonState.Hot
                : System.Windows.Forms.VisualStyles.PushButtonState.Normal;
            ButtonRenderer.DrawButton(e.Graphics, ClientRectangle, state);
            var color = !Enabled ? SystemColors.GrayText : Mode == "full" ? PermissionIcons.FullColor : SystemColors.WindowText;
            if (!IconOnly) {
                var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                var textW = TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(Math.Max(1, Width - 24), Height), flags).Width;
                var groupW = 16 + 5 + textW;
                var startX = Math.Max(5f, (Width - groupW) / 2f);
                PermissionIcons.Draw(e.Graphics, Mode, new RectangleF(startX, (Height - 16) / 2f, 16, 16), color);
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle((int)Math.Round(startX + 21), 0, Math.Max(1, Width - (int)Math.Round(startX + 24)), Height), color, flags);
                return;
            }
            PermissionIcons.Draw(e.Graphics, Mode, new RectangleF((Width - 18) / 2f, (Height - 18) / 2f, 18, 18), color);
        }
    }
}
