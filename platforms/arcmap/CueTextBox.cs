using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    internal sealed class CueTextBox : TextBox
    {
        internal string Hint { get; set; }
        internal bool IsImeComposing { get; private set; }
        private bool autoVerticalScroll, updatingScroll, scrollUpdatePosted, revealCaret, verticalOverflow;
        private int wheelRemainder;
        private InputScrollBar compactScroll;
        internal event Action ScrollLayoutChanged;
        internal bool HasVerticalOverflow => verticalOverflow;
        internal void AttachScrollBar(InputScrollBar scroll) { compactScroll = scroll; compactScroll.ScrollRequested += ScrollToLine; QueueScrollUpdate(false); }
        private void ScrollToLine(int line) {
            if (!IsHandleCreated) return;
            var first = SendEditMessage(Handle, 0x00CE, IntPtr.Zero, IntPtr.Zero).ToInt32();
            SendEditMessage(Handle, 0x00B6, IntPtr.Zero, new IntPtr(line - first)); QueueScrollUpdate(false);
        }
        internal bool AutoVerticalScroll
        {
            get => autoVerticalScroll;
            set { if (autoVerticalScroll == value) return; autoVerticalScroll = value; if (value && Multiline) ScrollBars = ScrollBars.Vertical; QueueScrollUpdate(false); }
        }
        internal bool VerticalScrollVisible => IsHandleCreated && (compactScroll != null ? compactScroll.Visible : (GetWindowLong(Handle, -16) & 0x00200000) != 0);
        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr option, ref NativeRect rectangle);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendEditMessage(IntPtr window, int message, IntPtr first, IntPtr second);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern bool ShowScrollBar(IntPtr window, int bar, bool show);
        private int VisibleLines()
        {
            var rectangle = new NativeRect(); SendMessage(Handle, 0x00B2, IntPtr.Zero, ref rectangle);
            return Math.Max(1, (rectangle.Bottom - rectangle.Top) / Math.Max(1, Font.Height));
        }
        private void QueueScrollUpdate(bool followCaret)
        {
            if (!autoVerticalScroll || !Multiline || !IsHandleCreated || IsDisposed || Disposing) return;
            revealCaret |= followCaret;
            if (scrollUpdatePosted) return; scrollUpdatePosted = true;
            BeginInvoke(new Action(() => { scrollUpdatePosted = false; if (!IsDisposed && !Disposing && IsHandleCreated) UpdateVerticalScroll(); }));
        }
        private void UpdateVerticalScroll()
        {
            if (!autoVerticalScroll || !Multiline || !IsHandleCreated || updatingScroll || IsImeComposing) return;
            updatingScroll = true;
            try {
                var previous = verticalOverflow;
                verticalOverflow = TextLength > 0 && SendEditMessage(Handle, 0x00BA, IntPtr.Zero, IntPtr.Zero).ToInt32() > VisibleLines(); // EM_GETLINECOUNT counts wrapped lines.
                var nativeVisible = (GetWindowLong(Handle, -16) & 0x00200000) != 0;
                var showNative = compactScroll == null && verticalOverflow;
                if (nativeVisible != showNative) ShowScrollBar(Handle, 1, showNative);
                if (previous != verticalOverflow) ScrollLayoutChanged?.Invoke();
                if (revealCaret) { revealCaret = false; ScrollToCaret(); }
                compactScroll?.SetRange(SendEditMessage(Handle, 0x00BA, IntPtr.Zero, IntPtr.Zero).ToInt32(), VisibleLines(), SendEditMessage(Handle, 0x00CE, IntPtr.Zero, IntPtr.Zero).ToInt32());
            } finally { updatingScroll = false; }
        }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x010D) IsImeComposing = true; // WM_IME_STARTCOMPOSITION
            else if (message.Msg == 0x010E) IsImeComposing = false; // WM_IME_ENDCOMPOSITION
            if (message.Msg == 0x020A && autoVerticalScroll && Multiline && verticalOverflow) {
                wheelRemainder += (short)(message.WParam.ToInt64() >> 16);
                var steps = wheelRemainder / 120; wheelRemainder %= 120;
                var lines = SystemInformation.MouseWheelScrollLines;
                if (steps != 0 && lines != 0) SendEditMessage(Handle, 0x00B6, IntPtr.Zero, new IntPtr(-steps * (lines < 0 ? VisibleLines() : lines))); // EM_LINESCROLL.
                QueueScrollUpdate(false);
                message.Result = IntPtr.Zero; return; // Keep a long-input wheel gesture inside the editor, including at its limits.
            }
            base.WndProc(ref message);
            if (message.Msg == 0x010E) QueueScrollUpdate(true);
            else if (message.Msg == 0x0115 || message.Msg == 0x0100 || message.Msg == 0x00B6 || message.Msg == 0x00B7) QueueScrollUpdate(false);
            if (message.Msg != 0x000F && message.Msg != 0x0318 && message.Msg != 0x0317) return; // WM_PAINT / WM_PRINTCLIENT / WM_PRINT
            if (TextLength != 0 || string.IsNullOrEmpty(Hint)) return;
            var rect = new NativeRect(); SendMessage(Handle, 0x00B2, IntPtr.Zero, ref rect); // EM_GETRECT
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            using (var graphics = message.Msg != 0x000F && message.WParam != IntPtr.Zero
                ? Graphics.FromHdc(message.WParam) : Graphics.FromHwnd(Handle))
                TextRenderer.DrawText(graphics, Hint, Font, bounds, SystemColors.GrayText,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); QueueScrollUpdate(true); Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); QueueScrollUpdate(false); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); QueueScrollUpdate(false); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UpdateVerticalScroll(); QueueScrollUpdate(false); }
        protected override void OnHandleDestroyed(EventArgs e) { scrollUpdatePosted = false; revealCaret = false; base.OnHandleDestroyed(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { IsImeComposing = false; base.OnLostFocus(e); QueueScrollUpdate(false); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing && compactScroll != null) { compactScroll.ScrollRequested -= ScrollToLine; compactScroll = null; } base.Dispose(disposing); }
    }
}
