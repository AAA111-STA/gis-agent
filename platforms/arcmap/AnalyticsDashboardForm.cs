using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AnalyticsDashboardForm : Form
    {
        private readonly WebView2 view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
        private readonly Label status = new Label { Dock = DockStyle.Top, Height = 26, AutoEllipsis = true, Padding = new Padding(10, 4, 8, 2), BackColor = SystemColors.ControlLightLight };
        private readonly CheckBox pinTop = new CheckBox { Text = "置顶窗口", AutoSize = true, Margin = new Padding(8, 4, 8, 2) };
        private readonly List<JObject> pendingSpecs = new List<JObject>();
        private readonly HashSet<string> loadedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool starting, ready, closed;
        private string documentUri;

        internal event Action<JObject> LocateRequested;
        internal event Action<string> StatusMessage;

        internal AnalyticsDashboardForm()
        {
            Text = "Monster Hero GIS · 空间统计与可视化分析窗口";
            ClientSize = new Size(880, 720);
            MinimumSize = new Size(460, 400);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = true;
            MaximizeBox = true;

            var topBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, BackColor = SystemColors.ControlLightLight, WrapContents = false };
            pinTop.CheckedChanged += (_, e) => TopMost = pinTop.Checked;
            topBar.Controls.Add(pinTop);
            topBar.Controls.Add(status);
            status.Dock = DockStyle.None;
            status.AutoSize = true;

            Controls.Add(view);
            Controls.Add(topBar);
            Load += async (_, e) => await Initialize();
            FormClosing += (_, e) =>
            {
                if (e.CloseReason == CloseReason.UserClosing && !closed)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
        }

        internal async Task ShowSpecFile(string file)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return;
            var spec = JObject.Parse(File.ReadAllText(file, Encoding.UTF8));
            spec["_documentKey"] = Path.GetFullPath(file);
            if (loadedFiles.Add(file)) await ShowSpec(spec);
        }

        internal async Task ShowSpec(JObject spec)
        {
            if (spec == null || closed) return;
            if (!ready)
            {
                pendingSpecs.Add((JObject)spec.DeepClone());
                if (!starting) await Initialize();
                return;
            }
            Send(new JObject { ["type"] = "load_spec", ["spec"] = spec });
            var specTitle = (string)spec["title"];
            if (!string.IsNullOrWhiteSpace(specTitle)) Text = "空间统计图表 · " + specTitle;
            status.Text = "已就绪 · 图表可编辑 · 支持 PDF / SVG / TIFF / PNG 导出";
        }

        private async Task Initialize()
        {
            if (starting || closed) return;
            starting = true;
            status.Text = "正在初始化本地可视化分析引擎…";
            try
            {
                var profile = Path.Combine(AgentSettings.Root, "ArcMap", "webview");
                await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, profile));
                if (closed) return;
                var core = view.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = true;
                core.Settings.IsWebMessageEnabled = true;
                core.NavigationStarting += (_, e) =>
                {
                    if (e.Uri != "about:blank" && !e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) && e.Uri != documentUri)
                        e.Cancel = true;
                };
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) =>
                {
                    if (e.Request.Uri != documentUri && e.Request.Uri != "about:blank" && !e.Request.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(), 403, "Offline dashboard only", "");
                };
                core.WebMessageReceived += async (_, e) =>
                {
                    try { await Receive(JObject.Parse(e.WebMessageAsJson)); }
                    catch (Exception ex) { status.Text = ex.Message; }
                };
                var html = Resource("analytics.html").Replace("/*ANALYTICS_CHARTS_JS*/", Resource("analytics-charts.js"))
                    .Replace("/*ANALYTICS_SCIENTIFIC_JS*/", Resource("analytics-scientific.js"))
                    .Replace("/*ANALYTICS_EDITOR_JS*/", Resource("analytics-editor.js"));
                documentUri = "data:text/html;charset=utf-8;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(html));
                core.NavigateToString(html);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                status.Text = "未安装 Microsoft Edge WebView2 运行时，无法展示交互图表。";
            }
            catch (Exception error)
            {
                status.Text = "统计窗口初始化失败：" + error.Message;
            }
        }

        private async Task Receive(JObject msg)
        {
            if (await ReceiveFigureMessage(msg)) return;
            switch ((string)msg["type"])
            {
                case "ready":
                    ready = true;
                    SendFigurePreferences();
                    status.Text = pendingSpecs.Count == 0 ? "就绪 · 等待分析统计结果" : "已就绪";
                    foreach (var item in pendingSpecs.ToArray())
                    {
                        Send(new JObject { ["type"] = "load_spec", ["spec"] = item });
                        status.Text = (string)item["title"] ?? "已载入统计结果";
                    }
                    pendingSpecs.Clear();
                    break;
                case "locate":
                    LocateRequested?.Invoke(msg);
                    break;
                case "copy":
                    var text = (string)msg["text"];
                    if (!string.IsNullOrEmpty(text)) Clipboard.SetDataObject(text, true, 5, 40);
                    break;
                case "save_file":
                    var ext = (string)msg["ext"] ?? "txt";
                    var content = (string)msg["content"] ?? "";
                    using (var dlg = new SaveFileDialog { FileName = SanitizeFileName((string)msg["defaultName"]), Filter = ext.ToUpperInvariant() + " 文件|*." + ext })
                    {
                        if (dlg.ShowDialog(this) == DialogResult.OK)
                        {
                            File.WriteAllText(dlg.FileName, content, new UTF8Encoding(false));
                            StatusMessage?.Invoke("已导出文件：" + dlg.FileName);
                        }
                    }
                    break;
                case "save_png":
                    var dataUrl = (string)msg["dataUrl"] ?? "";
                    var comma = dataUrl.IndexOf(',');
                    if (comma > 0)
                    {
                        var bytes = Convert.FromBase64String(dataUrl.Substring(comma + 1));
                        using (var dlg = new SaveFileDialog { FileName = SanitizeFileName((string)msg["defaultName"]), Filter = "PNG 图片|*.png" })
                        {
                            if (dlg.ShowDialog(this) == DialogResult.OK)
                            {
                                File.WriteAllBytes(dlg.FileName, bytes);
                                StatusMessage?.Invoke("已导出高清图片：" + dlg.FileName);
                            }
                        }
                    }
                    break;
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "gis-chart";
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        private void Send(JObject value)
        {
            if (!closed && view.CoreWebView2 != null)
                view.CoreWebView2.PostWebMessageAsJson(value.ToString());
        }

        internal void HighlightSelection(string layerName, JArray objectIds)
        {
            if (!ready || closed || view.CoreWebView2 == null) return;
            Send(new JObject
            {
                ["type"] = "highlight_selection",
                ["layerName"] = layerName ?? "",
                ["objectIds"] = objectIds ?? new JArray(),
            });
        }

        internal bool IsReady => ready;
        internal async Task<string> DomSummary() => view.CoreWebView2 == null ? "" : Newtonsoft.Json.JsonConvert.DeserializeObject<string>(await view.CoreWebView2.ExecuteScriptAsync("JSON.stringify({svgPaths:document.querySelectorAll('#chartStage svg path').length, tabs:document.querySelectorAll('#chartTabs .tab').length, rows:document.querySelectorAll('#tablePanel tbody tr').length, title:document.getElementById('dashTitle')?.textContent||''})"));
        internal async Task SelectTab(int index) { if (view.CoreWebView2 != null) await view.CoreWebView2.ExecuteScriptAsync($"document.querySelectorAll('#chartTabs .tab')[{index}]?.click();"); }
        internal async Task<string> ExecuteFigureScript(string script) => await view.CoreWebView2.ExecuteScriptAsync(script);
        internal async Task CaptureContent(string path) { using (var file = File.Create(path)) await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file); }

        private static string Resource(string name)
        {
            var assembly = typeof(AnalyticsDashboardForm).Assembly;
            var key = assembly.GetManifestResourceNames().Single(item => item.EndsWith("." + name, StringComparison.Ordinal));
            using (var reader = new StreamReader(assembly.GetManifestResourceStream(key), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        internal void ClosePermanently()
        {
            closed = true;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) closed = true;
            base.Dispose(disposing);
        }
    }
}
