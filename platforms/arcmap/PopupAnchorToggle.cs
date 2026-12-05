using System;
using System.Drawing;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    // A ToolStrip can auto-dismiss on mouse-down before the anchor's Click.
    // Remember that dismissal until Click has run, rather than reopening it.
    internal sealed class PopupAnchorToggle : IDisposable
    {
        private readonly ToolStripDropDown menu;
        private readonly Control anchor;
        private readonly Func<Point> pointerPosition;
        private bool dismissedByAnchor, disposed;

        internal PopupAnchorToggle(ToolStripDropDown menu, Control anchor, Func<Point> pointerPosition = null)
        {
            this.menu = menu; this.anchor = anchor;
            this.pointerPosition = pointerPosition ?? (() => Cursor.Position);
            menu.Closing += OnClosing;
            anchor.MouseDown += OnMouseDown;
            anchor.MouseUp += OnMouseUp;
            anchor.KeyDown += OnKeyDown;
        }

        internal bool CloseIfOpen()
        {
            var close = menu.Visible || dismissedByAnchor;
            dismissedByAnchor = false;
            if (menu.Visible) menu.Close(ToolStripDropDownCloseReason.CloseCalled);
            return close;
        }

        private void OnClosing(object sender, ToolStripDropDownClosingEventArgs e)
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange) { e.Cancel = true; return; }
            dismissedByAnchor = e.CloseReason == ToolStripDropDownCloseReason.AppClicked &&
                anchor.RectangleToScreen(anchor.ClientRectangle).Contains(pointerPosition());
        }

        private void OnMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { dismissedByAnchor = false; return; }
            if (menu.Visible) dismissedByAnchor = true;
        }

        private void OnMouseUp(object sender, MouseEventArgs e)
        {
            // Click and MouseUp ordering varies between native/owner-drawn
            // buttons. Clear only after this release finishes dispatching.
            // This also clears a press dragged away without producing Click.
            if (!anchor.IsHandleCreated || anchor.IsDisposed) { dismissedByAnchor = false; return; }
            try { anchor.BeginInvoke(new Action(() => { if (!disposed) dismissedByAnchor = false; })); }
            catch (InvalidOperationException) { dismissedByAnchor = false; }
        }

        private void OnKeyDown(object sender, KeyEventArgs e) { dismissedByAnchor = false; }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true; dismissedByAnchor = false;
            menu.Closing -= OnClosing;
            anchor.MouseDown -= OnMouseDown;
            anchor.MouseUp -= OnMouseUp;
            anchor.KeyDown -= OnKeyDown;
        }
    }
}
