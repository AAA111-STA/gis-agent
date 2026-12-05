using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class EmbeddedTerminal : UserControl
    {
        private readonly WebView2 view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
        private readonly Label status = new Label { Dock = DockStyle.Top, Height = 28, AutoEllipsis = true, Padding = new Padding(10, 4, 8, 4), ForeColor = Color.FromArgb(100, 116, 139), BackColor = Color.FromArgb(248, 250, 252) };
        private readonly string executable, arguments, directory;
        private readonly IDictionary<string, string> environment;
        private readonly StringBuilder pending = new StringBuilder();
        private readonly object gate = new object();
        private readonly Timer flush = new Timer { Interval = 30 };
        private PseudoTerminal terminal;
        private bool starting, closed;
        private string documentUri;
        private readonly List<string> diagnostics = new List<string>();
        private readonly TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>();
        internal Task Ready => ready.Task;
        internal string Diagnostic => status.Text + "; WebView=" + (view.CoreWebView2 != null) + "; " + string.Join("; ", diagnostics);
        internal async Task<string> VisibleText() => view.CoreWebView2 == null ? "" : JsonConvert.DeserializeObject<string>(await view.CoreWebView2.ExecuteScriptAsync("Array.from({length:terminal.buffer.active.length},(_,i)=>terminal.buffer.active.getLine(i)?.translateToString(true)||'').join('\\n')"));
        internal async Task CaptureContent(string path) { using (var file = File.Create(path)) await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file); }
        internal bool Running => terminal?.Running == true;
        internal string DirectoryPath => directory;
        internal event Action<int> SessionExited;
        internal EmbeddedTerminal(string executable, string arguments, string directory, IDictionary<string, string> environment = null)
        {
            this.executable = executable; this.arguments = arguments; this.directory = directory; this.environment = environment;
            BackColor = SystemColors.Window; status.Text = directory;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(8, 4, 8, 4), BackColor = Color.FromArgb(248, 250, 252) };
            buttons.Paint += (_, e) => { using (var pen = new Pen(Color.FromArgb(226, 232, 240))) e.Graphics.DrawLine(pen, 0, 0, buttons.Width, 0); };
            var interrupt = new Button { Text = "中断 Ctrl+C", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = SystemColors.Window, ForeColor = Color.FromArgb(51, 65, 85), Margin = new Padding(0, 0, 6, 0) };
            interrupt.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            interrupt.Click += (_, e) => terminal?.Write("\u0003");
            var clear = new Button { Text = "清屏", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = SystemColors.Window, ForeColor = Color.FromArgb(51, 65, 85), Margin = Padding.Empty };
            clear.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            clear.Click += (_, e) => Send(new JObject { ["type"] = "clear" });
            buttons.Controls.Add(interrupt); buttons.Controls.Add(clear); Controls.Add(view); Controls.Add(status); Controls.Add(buttons);
            Load += async (_, e) => await Initialize(); flush.Tick += (_, e) => Flush();
        }
        private async Task Initialize()
        {
            if (starting) return; starting = true;
            status.Text = "正在初始化终端显示组件…";
            try {
                var profile = Path.Combine(AgentSettings.Root, "ArcMap", "webview");
                await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, profile));
                if (closed) return;
                var core = view.CoreWebView2; core.Settings.AreDevToolsEnabled = false; core.Settings.IsStatusBarEnabled = false;
                status.Text = "正在加载本地终端页面…";
                core.Settings.AreDefaultContextMenusEnabled = false; core.Settings.IsWebMessageEnabled = true;
                core.NavigationStarting += (_, e) => { if (diagnostics.Count < 8) diagnostics.Add("navigate=" + e.Uri.Substring(0, Math.Min(70, e.Uri.Length))); if (e.Uri != "about:blank" && e.Uri != documentUri) e.Cancel = true; };
                core.NavigationCompleted += (_, e) => { if (!e.IsSuccess) ready.TrySetException(new InvalidOperationException("本地终端页面未能加载：" + e.WebErrorStatus)); };
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) => { if (e.Request.Uri != documentUri && e.Request.Uri != "about:blank") e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(), 403, "Local terminal only", ""); };
                core.WebMessageReceived += (_, e) => {
                    if (e.Source != "about:blank" && e.Source != documentUri) return;
                    try { Receive(JObject.Parse(e.WebMessageAsJson)); } catch (Exception error) { status.Text = error.Message; ready.TrySetException(error); }
                };
                var html = Resource("terminal.html").Replace("/*XTERM_CSS*/", Resource("xterm.css")).Replace("/*XTERM_JS*/", Resource("xterm.js")).Replace("/*FIT_JS*/", Resource("addon-fit.js"));
                documentUri = "data:text/html;charset=utf-8;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(html));
                core.NavigateToString(html);
            }
            catch (WebView2RuntimeNotFoundException error) { status.Text = "未安装Microsoft Edge WebView2运行时，请先安装Evergreen运行时后重试。"; ready.TrySetException(error); }
            catch (Exception error) { status.Text = "终端无法打开：" + error.Message; ready.TrySetException(error); }
        }
        private void Receive(JObject value)
        {
            switch ((string)value["type"]) {
                case "page_error": ready.TrySetException(new InvalidOperationException((string)value["message"])); break;
                case "ready":
                    if (terminal != null || closed) return;
                    terminal = new PseudoTerminal(); terminal.Output += text => {
                        while (!System.Threading.Volatile.Read(ref closed)) {
                            lock (gate) { if (pending.Length < 2097152) { pending.Append(text); return; } }
                            System.Threading.Thread.Sleep(10);
                        }
                    };
                    terminal.Exited += code => { if (!closed && IsHandleCreated) BeginInvoke(new Action(() => { Flush(); status.Text = "会话已结束 · 退出码 " + code + " · " + directory; status.Visible = true; SessionExited?.Invoke(code); })); };
                    terminal.Start(executable, arguments, directory, (int?)value["cols"] ?? 80, (int?)value["rows"] ?? 24, environment);
                    flush.Start(); status.Text = directory; status.Visible = false; ready.TrySetResult(true); break;
                case "input": var incoming = (string)value["data"]; if (incoming?.Length <= 1048576) terminal?.Write(incoming); break;
                case "resize": terminal?.Resize((int?)value["cols"] ?? 80, (int?)value["rows"] ?? 24); break;
            }
        }
        private void Flush()
        {
            string text; lock (gate) { if (pending.Length == 0) return; text = pending.ToString(); pending.Clear(); }
            Send(new JObject { ["type"] = "output", ["text"] = text });
        }
        internal void SendInput(string text) => terminal?.Write(text);
        private void Send(JObject value) { if (!closed && view.CoreWebView2 != null) view.CoreWebView2.PostWebMessageAsJson(value.ToJson()); }
        private static string Resource(string name)
        {
            var assembly = typeof(EmbeddedTerminal).Assembly;
            var key = assembly.GetManifestResourceNames().Single(item => item.EndsWith("." + name, StringComparison.Ordinal));
            using (var reader = new StreamReader(assembly.GetManifestResourceStream(key), Encoding.UTF8)) return reader.ReadToEnd();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { closed = true; flush.Stop(); flush.Dispose(); terminal?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
