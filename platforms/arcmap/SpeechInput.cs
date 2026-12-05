using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Speech.Recognition;
using System.Windows.Forms;

namespace GisAgent.ArcMap
{
    internal sealed class SpeechInput : IDisposable
    {
        private SpeechRecognitionEngine engine;
        internal bool Listening { get; private set; }
        internal event Action<string> TextRecognized;
        internal event Action<string> Finished;
        internal static string[] Languages() => SpeechRecognitionEngine.InstalledRecognizers().Select(r => r.Culture.Name).ToArray();
        internal void Start(string language = null)
        {
            if (Listening) return;
            var recognizers = SpeechRecognitionEngine.InstalledRecognizers();
            var selected = !string.IsNullOrEmpty(language) ? recognizers.FirstOrDefault(r => r.Culture.Name == language) : recognizers.FirstOrDefault(r => r.Culture.Name == CultureInfo.CurrentUICulture.Name)
                ?? recognizers.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
                ?? recognizers.FirstOrDefault();
            if (selected == null) throw new InvalidOperationException("Windows 尚未安装语音识别语言。请在系统语音设置中添加中文语音包。");
            engine = new SpeechRecognitionEngine(selected);
            try {
                engine.LoadGrammar(new DictationGrammar());
                engine.SpeechRecognized += (_, e) => { if (Listening && !string.IsNullOrWhiteSpace(e.Result.Text)) TextRecognized?.Invoke(e.Result.Text); };
                engine.RecognizeCompleted += (_, e) => { Listening = false; Finished?.Invoke(e.Error?.Message); };
                engine.SetInputToDefaultAudioDevice(); Listening = true; engine.RecognizeAsync(RecognizeMode.Multiple);
            } catch { Listening = false; engine.Dispose(); engine = null; throw; }
        }
        internal void Stop() { if (engine == null) return; Listening = false; engine.RecognizeAsyncCancel(); }
        public void Dispose() { Listening = false; if (engine != null) { try { engine.RecognizeAsyncCancel(); } catch (InvalidOperationException) { } finally { engine.Dispose(); engine = null; } } }
    }

    internal sealed class MicrophoneButton : Button
    {
        internal bool Recording { get; set; }
        internal MicrophoneButton() { FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; AccessibleName = "语音输入"; Text = ""; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var x = Width / 2f; var y = Height / 2f;
            using (var pen = new Pen(Recording ? SystemColors.Highlight : Enabled ? SystemColors.WindowText : SystemColors.GrayText, 1.5f))
            using (var path = new System.Drawing.Drawing2D.GraphicsPath()) {
                path.AddArc(x - 3, y - 9, 6, 6, 180, 180); path.AddArc(x - 3, y - 5, 6, 6, 0, 180); path.CloseFigure(); e.Graphics.DrawPath(pen, path);
                e.Graphics.DrawArc(pen, x - 6, y - 6, 12, 11, 0, 180); e.Graphics.DrawLine(pen, x, y + 5, x, y + 9); e.Graphics.DrawLine(pen, x - 4, y + 9, x + 4, y + 9);
            }
        }
    }
}
