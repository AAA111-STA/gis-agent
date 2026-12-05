using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class WeatherService
    {
        private static readonly HttpClient client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.GZip, SslProtocols = SslProtocols.Tls12 }) { Timeout = TimeSpan.FromSeconds(18) };
        internal static async Task<JArray> Search(string query, CancellationToken token)
        {
            if (query.Trim().Length < 2) throw new ArgumentException("请输入至少两个字符的城市名称。");
            var value = await Get("https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(query.Trim()) + "&count=20&language=zh&format=json", token);
            return value["results"] as JArray ?? new JArray();
        }
        internal static async Task<JObject> Fetch(JObject city, CancellationToken token)
        {
            var lat = (double)city["latitude"]; var lon = (double)city["longitude"];
            if (double.IsNaN(lat) || double.IsNaN(lon) || lat < -90 || lat > 90 || lon < -180 || lon > 180) throw new ArgumentException("城市坐标无效。");
            var coordinates = "latitude=" + lat.ToString(CultureInfo.InvariantCulture) + "&longitude=" + lon.ToString(CultureInfo.InvariantCulture);
            var weather = FetchPart("https://api.open-meteo.com/v1/forecast?" + coordinates + "&current=temperature_2m,relative_humidity_2m,weather_code&timezone=auto", token);
            var air = FetchPart("https://air-quality-api.open-meteo.com/v1/air-quality?" + coordinates + "&current=us_aqi&timezone=auto", token);
            await Task.WhenAll(weather, air); token.ThrowIfCancellationRequested();
            return new JObject { ["city"] = city.DeepClone(), ["weather"] = weather.Result, ["air"] = air.Result, ["fetchedUtc"] = DateTime.UtcNow.ToString("O") };
        }
        private static async Task<JObject> FetchPart(string url, CancellationToken token)
        {
            try { return await Get(url, token); }
            catch (Exception error) when (!(error is OperationCanceledException) || !token.IsCancellationRequested) { return new JObject { ["error"] = "暂时无法获取数据" }; }
        }
        private static async Task<JObject> Get(string url, CancellationToken token)
        {
            using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)) {
                response.EnsureSuccessStatusCode();
                using (var stream = await response.Content.ReadAsStreamAsync()) using (var bytes = new MemoryStream()) {
                    var buffer = new byte[8192]; int count;
                    while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, token)) > 0) { if (bytes.Length + count > 256 * 1024) throw new IOException("天气服务响应过大。"); bytes.Write(buffer, 0, count); }
                    return JObject.Parse(new UTF8Encoding(false, true).GetString(bytes.ToArray()));
                }
            }
        }
        internal static string Condition(int? code)
        {
            if (!code.HasValue) return "天气待更新";
            if (code == 0) return "晴"; if (code <= 3) return code == 1 ? "少云" : code == 2 ? "多云" : "阴";
            if (code <= 48) return "雾"; if (code <= 57) return "毛毛雨"; if (code <= 67) return "雨";
            if (code <= 77) return "雪"; if (code <= 82) return "阵雨"; if (code <= 86) return "阵雪"; return "雷雨";
        }
        internal static string AirQuality(double? aqi) => !aqi.HasValue ? "空气质量待更新" : "US AQI " + aqi.Value.ToString("0") + " · " + (aqi <= 50 ? "优" : aqi <= 100 ? "良" : aqi <= 150 ? "对敏感人群不健康" : aqi <= 200 ? "不健康" : aqi <= 300 ? "很不健康" : "危险");
    }

    internal sealed class WeatherBanner : UserControl
    {
        private readonly Label clock = new Label { TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText };
        private readonly LinkLabel conditions = new LinkLabel { Text = "选择城市", TextAlign = ContentAlignment.MiddleCenter, LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = SystemColors.GrayText, VisitedLinkColor = SystemColors.GrayText };
        private readonly Label details = new Label { TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText };
        private readonly LinkLabel source = new LinkLabel { Text = "Open-Meteo / CAMS", TextAlign = ContentAlignment.MiddleCenter, LinkColor = SystemColors.GrayText, VisitedLinkColor = SystemColors.GrayText, LinkBehavior = LinkBehavior.HoverUnderline };
        private readonly System.Windows.Forms.Timer clockTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private readonly System.Windows.Forms.Timer refreshTimer = new System.Windows.Forms.Timer { Interval = 600000 };
        private readonly ToolTip hints = new ToolTip();
        private CancellationTokenSource request;
        private JObject city, snapshot;
        private Font informationFont;
        private bool refreshing;
        internal event Action SelectCity;
        internal event Action LayoutChanged;
        internal WeatherBanner()
        {
            Controls.AddRange(new Control[] { clock, conditions, details, source });
            conditions.LinkClicked += (_, e) => SelectCity?.Invoke();
            source.LinkClicked += (_, e) => Process.Start(new ProcessStartInfo("https://open-meteo.com/en/docs/air-quality-api") { UseShellExecute = true });
            clockTimer.Tick += (_, e) => UpdateClock(); refreshTimer.Tick += async (_, e) => { if (Visible) await RefreshWeather(); };
            UpdateClock();
        }
        internal void Configure(JObject location)
        {
            request?.Cancel(); city = location == null ? null : (JObject)location.DeepClone(); snapshot = null; refreshing = false;
            try { var cached = AgentSettings.ReadWeatherCache(); if (city != null && JToken.DeepEquals(cached["city"], city)) snapshot = cached; } catch (IOException) { }
            UpdateData(); if (IsHandleCreated && Visible) _ = RefreshWeather();
        }
#if GIS_AGENT_NATIVE_SMOKE
        internal void SetValidationData(JObject value) { request?.Cancel(); city = (JObject)value["city"].DeepClone(); snapshot = value; UpdateData(); }
#endif
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); clockTimer.Start(); refreshTimer.Start(); if (city != null) _ = RefreshWeather(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible && IsHandleCreated && city != null) _ = RefreshWeather(); }
        private void UpdateClock() { clock.Text = DateTime.Now.ToString("M月d日 ddd · HH:mm:ss", CultureInfo.GetCultureInfo("zh-CN")); hints.SetToolTip(clock, "本机系统日期和时间"); PerformLayout(); }
        private async Task RefreshWeather()
        {
            if (refreshing || city == null || IsDisposed) return;
            if (DateTime.TryParse((string)snapshot?["fetchedUtc"], null, DateTimeStyles.RoundtripKind, out var previous) && DateTime.UtcNow - previous.ToUniversalTime() < TimeSpan.FromMinutes(10)) return;
            request?.Dispose(); var active = new CancellationTokenSource(); request = active; refreshing = true;
            try { var value = await WeatherService.Fetch(city, active.Token); if (IsDisposed || active.IsCancellationRequested) return; snapshot = value; AgentSettings.SaveWeatherCache(value); UpdateData(); }
            catch (Exception error) when (error is HttpRequestException || error is IOException || error is OperationCanceledException || error is Newtonsoft.Json.JsonException) {
                if (!IsDisposed && !active.IsCancellationRequested) { details.Text = snapshot == null ? "天气暂时不可用，稍后自动刷新" : details.Text; hints.SetToolTip(details, error.Message); LayoutChanged?.Invoke(); }
            }
            finally { if (ReferenceEquals(request, active)) refreshing = false; }
        }
        private void UpdateData()
        {
            var weather = snapshot?["weather"]?["current"]; var air = (double?)snapshot?["air"]?["current"]?["us_aqi"];
            var temperature = (double?)weather?["temperature_2m"]; var humidity = (double?)weather?["relative_humidity_2m"];
            conditions.Text = city == null ? "选择城市" : (string)city["name"] + " · " + WeatherService.Condition((int?)weather?["weather_code"]) + (temperature.HasValue ? " · " + temperature.Value.ToString("0.#") + "°C" : "");
            details.Text = city == null ? "" : weather == null && !air.HasValue ? "天气与空气质量暂时不可用" : (humidity.HasValue ? "湿度 " + humidity.Value.ToString("0") + "% · " : "") + WeatherService.AirQuality(air);
            if (DateTime.TryParse((string)snapshot?["fetchedUtc"], null, DateTimeStyles.RoundtripKind, out var fetched)) source.Text = "Open-Meteo / CAMS · " + fetched.ToLocalTime().ToString("HH:mm") + " 更新";
            source.Visible = city != null; details.Visible = city != null;
            hints.SetToolTip(conditions, "点击切换城市");
            hints.SetToolTip(details, "天气与空气质量为模型数据；空气指数采用US AQI口径。\n数据时间：" + (string)weather?["time"] + "\n获取时间：" + (string)snapshot?["fetchedUtc"] + "\n每10分钟刷新，服务数据更新频率以提供方为准。");
            PerformLayout(); LayoutChanged?.Invoke();
        }
        internal int HeightForWidth(int width)
        {
            return new Control[] { clock, conditions, details, source }.Where(control => control == clock || control == conditions || city != null).Sum(control => TextRenderer.MeasureText(control.Text, control.Font, new Size(Math.Max(40, width), 10000), TextFormatFlags.WordBreak).Height + 5) + 8;
        }
        private void ApplyInformationFont()
        {
            if (clock == null) return;
            var size = Math.Min(Font.Size, Width < 260 ? 9.5f : 10f);
            var previous = informationFont;
            if (previous == null || previous.FontFamily.Name != Font.FontFamily.Name || Math.Abs(previous.Size - size) > .01f)
                informationFont = new Font(Font.FontFamily, size);
            foreach (var control in new Control[] { clock, conditions, details, source }) control.Font = informationFont;
            if (previous != null && !ReferenceEquals(previous, informationFont)) { previous.Dispose(); LayoutChanged?.Invoke(); }
        }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); ApplyInformationFont(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); ApplyInformationFont(); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e); if (clock == null) return;
            var y = 0; foreach (var control in new Control[] { clock, conditions, details, source }) {
                if (control != clock && control != conditions && city == null) continue;
                var height = TextRenderer.MeasureText(control.Text, control.Font, new Size(Math.Max(40, ClientSize.Width), 10000), TextFormatFlags.WordBreak).Height + 5;
                control.SetBounds(0, y, ClientSize.Width, height); y += height;
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) { request?.Cancel(); request?.Dispose(); clockTimer.Dispose(); refreshTimer.Dispose(); hints.Dispose(); } base.Dispose(disposing); if (disposing) informationFont?.Dispose(); }
    }

    internal sealed class CityDialog : Form
    {
        private readonly TextBox query = new TextBox { Dock = DockStyle.Fill, AccessibleName = "城市名称" };
        private readonly ListBox cities = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly Label status = new Label { Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText };
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        internal JObject Value => (cities.SelectedItem as CityItem)?.Value;
        internal CityDialog(JObject current)
        {
            Text = "选择天气城市"; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font; ClientSize = new Size(470, 340);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MaximizeBox = MinimizeBox = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            var search = new Button { Text = "搜索", AutoSize = true }; query.Text = (string)current?["name"] ?? "";
            search.Click += async (_, e) => { search.Enabled = false; status.Text = "正在搜索城市…"; try { var values = await WeatherService.Search(query.Text, lifetime.Token); if (IsDisposed) return; cities.Items.Clear(); foreach (var value in values.OfType<JObject>()) cities.Items.Add(new CityItem(value)); status.Text = values.Count == 0 ? "没有找到城市，请尝试其他名称或英文名称。" : "选择城市后点击使用。"; } catch (Exception error) { if (!IsDisposed) status.Text = error.Message; } finally { if (!IsDisposed) search.Enabled = true; } };
            layout.Controls.Add(query, 0, 0); layout.Controls.Add(search, 1, 0); layout.Controls.Add(status, 0, 1); layout.SetColumnSpan(status, 2); layout.Controls.Add(cities, 0, 2); layout.SetColumnSpan(cities, 2);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 7, 0, 0) };
            var use = new Button { Text = "使用此城市", AutoSize = true }; use.Click += (_, e) => { if (Value != null) DialogResult = DialogResult.OK; }; cities.DoubleClick += (_, e) => use.PerformClick();
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel }; buttons.Controls.Add(use); buttons.Controls.Add(cancel); layout.Controls.Add(buttons, 0, 3); layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout); AcceptButton = search; CancelButton = cancel;
        }
        protected override void Dispose(bool disposing) { if (disposing) { lifetime.Cancel(); lifetime.Dispose(); } base.Dispose(disposing); }
        private sealed class CityItem { internal readonly JObject Value; internal CityItem(JObject value) { Value = value; } public override string ToString() => string.Join(" · ", new[] { (string)Value["name"], (string)Value["admin1"], (string)Value["country"] }.Where(value => !string.IsNullOrEmpty(value)).Distinct()); }
    }
}
