using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class ModelDialog : Form
    {
        private readonly ComboBox source = Choice("官方／云平台 API", "第三方中转站", "本地模型");
        private readonly ComboBox preset = Choice("阿里云百炼", "DeepSeek", "其他官方／云平台");
        private readonly TextBox alias = new TextBox { Dock = DockStyle.Fill };
        private readonly ComboBox modelId = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown,
            AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
        private readonly TextBox search = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox url = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox apiKey = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
        private readonly TextBox provider = new TextBox { Dock = DockStyle.Fill };
        private readonly ComboBox protocol = Choice("openai-completions", "openai-responses", "anthropic-messages", "google-generative-ai", "ollama-chat");
        private readonly ComboBox thinking = Choice("模型默认", "不思考（更快）", "低", "中", "高");
        private readonly ComboBox imageInput = Choice("自动（未知能力按文本处理）", "支持图片输入", "仅文本输入");
        private readonly ComboBox currency = Choice("$ 美元", "¥ 人民币", "€ 欧元");
        private readonly NumericUpDown context = new NumericUpDown { Dock = DockStyle.Fill, Minimum = 4096, Maximum = 2000000, Increment = 1024 };
        private readonly NumericUpDown tokens = new NumericUpDown { Dock = DockStyle.Fill, Minimum = 256, Maximum = 131072, Increment = 256 };
        private readonly NumericUpDown costInput = PriceField();
        private readonly NumericUpDown costOutput = PriceField();
        private readonly NumericUpDown costCacheRead = PriceField();
        private readonly Label status = new Label { Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText, AutoEllipsis = true };
        private readonly Label presetLabel = new Label { Text = "服务商", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Panel advanced = new Panel { Dock = DockStyle.Fill, Visible = false };
        private readonly TableLayoutPanel layout;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private RuntimeClient active;
        private JArray discovered = new JArray();
        private readonly string profileId;
        private readonly JObject headers;
        private string chatTest = "untested", toolTest = "untested", testedSignature;
        private bool working, loading;
        internal JObject Value
        {
            get {
                var value = new JObject {
                    ["serviceType"] = source.SelectedIndex == 2 ? "local" : source.SelectedIndex == 1 ? "relay" : "cloud",
                    ["localEngine"] = source.SelectedIndex == 2 && preset.SelectedIndex == 1 ? "compatible" : "ollama",
                    ["preset"] = preset.Text, ["profileId"] = profileId,
                    ["profileName"] = string.IsNullOrWhiteSpace(alias.Text) ? SelectedId : alias.Text.Trim(),
                    ["provider"] = provider.Text.Trim(), ["modelId"] = SelectedId,
                    ["baseUrl"] = url.Text.Trim(), ["apiKey"] = apiKey.Text, ["api"] = protocol.Text,
                    ["headers"] = headers?.DeepClone() ?? new JObject(),
                    ["contextWindow"] = (int)context.Value, ["maxTokens"] = (int)tokens.Value,
                    ["thinking"] = new[] { "auto", "none", "low", "medium", "high" }[thinking.SelectedIndex],
                    ["supportsImages"] = imageInput.SelectedIndex == 0 ? JValue.CreateNull() : new JValue(imageInput.SelectedIndex == 1),
                    ["chatTest"] = testedSignature == Signature ? chatTest : "untested",
                    ["toolTest"] = testedSignature == Signature ? toolTest : "untested",
                };
                if (HasCustomCost) {
                    value["cost"] = new JObject {
                        ["currency"] = SelectedCurrency,
                        ["input"] = (double)costInput.Value,
                        ["output"] = (double)costOutput.Value,
                        ["cacheRead"] = (double)costCacheRead.Value,
                        ["cacheWrite"] = 0.0,
                    };
                }
                return value;
            }
        }
        private string SelectedCurrency => currency.SelectedIndex == 1 ? "¥" : currency.SelectedIndex == 2 ? "€" : "$";
        private bool HasCustomCost => costInput.Value > 0 || costOutput.Value > 0 || costCacheRead.Value > 0;
        private string SelectedId => modelId.SelectedItem is ModelItem item ? item.Id : modelId.Text.Trim();
        private string Signature => string.Join("\n", new[] { url.Text, apiKey.Text, SelectedId, protocol.Text, source.Text, preset.Text, context.Text, tokens.Text, thinking.Text, imageInput.Text });

        internal ModelDialog(JObject value)
        {
            headers = value?["headers"] is JObject savedHeaders ? (JObject)savedHeaders.DeepClone() : new JObject();
            Text = string.IsNullOrEmpty((string)value?["modelId"]) ? "添加模型" : "模型设置";
            Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(535, 470); MinimumSize = new Size(480, 510);
            layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 13, AutoScroll = true };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 10; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Row(layout, 0, "接入方式", source); layout.Controls.Add(presetLabel, 0, 1); layout.Controls.Add(preset, 1, 1);
            Row(layout, 2, "显示名称", alias); Row(layout, 3, "服务地址", url); Row(layout, 4, "API 密钥", apiKey);
            var retrieval = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            retrieval.Controls.Add(Button("获取模型列表", FetchModels)); retrieval.Controls.Add(new Label { Text = "或手动输入 ID", AutoSize = true, Margin = new Padding(6, 6, 0, 0), ForeColor = SystemColors.GrayText });
            layout.Controls.Add(retrieval, 1, 5); Row(layout, 6, "搜索模型", search); Row(layout, 7, "模型 ID", modelId);
            var tests = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            tests.Controls.Add(Button("测试聊天", () => Test(false))); tests.Controls.Add(Button("测试工具调用", () => Test(true))); layout.Controls.Add(tests, 1, 8);
            var more = new LinkLabel { Text = "高级设置 ▾", Dock = DockStyle.Fill, LinkColor = SystemColors.WindowText, TextAlign = ContentAlignment.MiddleLeft, LinkBehavior = LinkBehavior.HoverUnderline };
            more.LinkClicked += (_, e) => {
                advanced.Visible = !advanced.Visible;
                // Font autoscaling adjusts the row heights. Reusing a fixed pixel
                // height here clipped the final control after the user enlarged fonts.
                var extraTable = (TableLayoutPanel)advanced.Controls[0];
                var expandedHeight = extraTable.RowStyles.Cast<RowStyle>().Sum(row => row.Height) + advanced.Margin.Vertical + 4;
                var previousHeight = layout.RowStyles[10].Height;
                layout.RowStyles[10].Height = advanced.Visible ? expandedHeight : 0;
                ClientSize = new Size(ClientSize.Width, ClientSize.Height + (int)(layout.RowStyles[10].Height - previousHeight));
                more.Text = advanced.Visible ? "高级设置 ▴" : "高级设置 ▾";
            }; layout.Controls.Add(more, 1, 9);
            var extra = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 8 };
            extra.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90)); extra.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 8; i++) extra.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            Row(extra, 0, "提供商标识", provider); Row(extra, 1, "接口协议", protocol); Row(extra, 2, "上下文长度", context); Row(extra, 3, "最大输出", tokens);
            Row(extra, 4, "推理设置", thinking);
            Row(extra, 5, "图片输入", imageInput);
            Row(extra, 6, "计费币种", currency);
            var pricing = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = new Padding(0) };
            pricing.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (var col in new[] { 0f, 33.3f, 0f, 33.3f, 0f, 33.4f })
                pricing.ColumnStyles.Add(col == 0f ? new ColumnStyle(SizeType.AutoSize) : new ColumnStyle(SizeType.Percent, col));
            costInput.AccessibleName = "输入单价"; costOutput.AccessibleName = "输出单价"; costCacheRead.AccessibleName = "缓存单价";
            pricing.Controls.Add(new Label { Text = "输入", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 5, 3, 0) }, 0, 0);
            pricing.Controls.Add(costInput, 1, 0);
            pricing.Controls.Add(new Label { Text = "输出", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(6, 5, 3, 0) }, 2, 0);
            pricing.Controls.Add(costOutput, 3, 0);
            pricing.Controls.Add(new Label { Text = "缓存", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(6, 5, 3, 0) }, 4, 0);
            pricing.Controls.Add(costCacheRead, 5, 0);
            Row(extra, 7, "单价/百万", pricing);
            var priceTip = new ToolTip();
            foreach (Control c in new Control[] { pricing, costInput, costOutput, costCacheRead, currency })
                priceTip.SetToolTip(c, "每 1,000,000 tokens 单价；全部填 0 时只统计 Token，不估算费用。实际账单以服务商为准。");
            advanced.Controls.Add(extra); layout.Controls.Add(advanced, 0, 10); layout.SetColumnSpan(advanced, 2);
            layout.Controls.Add(status, 0, 11); layout.SetColumnSpan(status, 2);
            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var save = new Button { Text = "保存并使用", AutoSize = true }; var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += (_, e) => { if (working) return; if (SelectedId.Length == 0 || provider.Text.Trim().Length == 0 || !Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var ignored))
                { status.Text = "请填写服务地址并选择或输入模型 ID。"; return; }
                if (tokens.Value > context.Value - 1024) { status.Text = "最大输出过大，请为输入和工具上下文至少预留1024 tokens。"; return; }
                DialogResult = DialogResult.OK; };
            commands.Controls.Add(save); commands.Controls.Add(cancel); layout.Controls.Add(commands, 0, 12); layout.SetColumnSpan(commands, 2);
            Controls.Add(layout); AcceptButton = save; CancelButton = cancel;
            source.SelectedIndexChanged += (_, e) => SourceChanged(); preset.SelectedIndexChanged += (_, e) => ApplyPreset(); search.TextChanged += (_, e) => PopulateModels();
            loading = true; source.SelectedIndex = (string)value?["serviceType"] == "local" || (string)value?["provider"] == "ollama" ? 2 : (string)value?["serviceType"] == "cloud" ? 0 : 1;
            loading = false; SourceChanged();
            if (value != null && !string.IsNullOrEmpty((string)value["modelId"])) {
                loading = true; profileId = (string)value["profileId"];
                var presetName = (string)value["preset"]; if (presetName != null && preset.Items.Contains(presetName)) preset.SelectedItem = presetName;
                if (source.SelectedIndex == 2 && (string)value["localEngine"] == "compatible") preset.SelectedIndex = 1;
                alias.Text = (string)value["profileName"] ?? ""; provider.Text = (string)value["provider"] ?? "custom";
                modelId.Text = (string)value["modelId"]; url.Text = (string)value["baseUrl"] ?? ""; apiKey.Text = (string)value["apiKey"] ?? "";
                protocol.SelectedItem = (string)value["api"] ?? "openai-completions";
                context.Value = Math.Max(context.Minimum, Math.Min(context.Maximum, (int?)value["contextWindow"] ?? (source.SelectedIndex == 2 ? 32768 : 128000)));
                tokens.Value = Math.Max(tokens.Minimum, Math.Min(tokens.Maximum, (int?)value["maxTokens"] ?? 4096));
                thinking.SelectedIndex = Math.Max(0, Array.IndexOf(new[] { "auto", "none", "low", "medium", "high" }, (string)value["thinking"] ?? "auto"));
                imageInput.SelectedIndex = value["supportsImages"]?.Type == JTokenType.Boolean ? (bool)value["supportsImages"] ? 1 : 2 : 0;
                if (value["cost"] is JObject savedCost) {
                    var savedCurrency = (string)savedCost["currency"] ?? "$";
                    currency.SelectedIndex = savedCurrency == "¥" ? 1 : savedCurrency == "€" ? 2 : 0;
                    costInput.Value = ClampPrice(savedCost["input"]);
                    costOutput.Value = ClampPrice(savedCost["output"]);
                    costCacheRead.Value = ClampPrice(savedCost["cacheRead"]);
                }
                chatTest = (string)value["chatTest"] ?? "untested"; toolTest = (string)value["toolTest"] ?? "untested"; testedSignature = Signature; loading = false;
            }
            FormClosing += (_, e) => { if (working) { lifetime.Cancel(); active?.Dispose(); } };
            status.Text = "列表中的模型先标记为未测试；显示名称不会改变实际模型 ID。";
        }
        private static ComboBox Choice(params string[] items) { var box = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList }; box.Items.AddRange(items); box.SelectedIndex = 0; return box; }
        private static NumericUpDown PriceField() => new NumericUpDown { Dock = DockStyle.Fill, DecimalPlaces = 4, Minimum = 0, Maximum = 100000m, Increment = 0.1m };
        private static decimal ClampPrice(JToken token) { if (token == null || token.Type == JTokenType.Null) return 0m; var raw = (decimal?)token ?? 0m; return Math.Max(0m, Math.Min(100000m, Math.Round(raw, 4))); }
        private void SourceChanged()
        {
            if (loading) return; loading = true; preset.Items.Clear();
            preset.Items.AddRange(source.SelectedIndex == 2 ? new object[] { "Ollama", "其他兼容本地服务" } : source.SelectedIndex == 1 ? new object[] { "自定义中转站" } : new object[] { "阿里云百炼", "DeepSeek", "其他官方／云平台" });
            preset.SelectedIndex = 0; presetLabel.Text = source.SelectedIndex == 2 ? "本地服务" : "服务商"; loading = false; ApplyPreset();
        }
        private void ApplyPreset()
        {
            if (loading) return; apiKey.Clear(); protocol.SelectedItem = "openai-completions"; provider.Text = source.SelectedIndex == 2 ? "ollama" : "custom";
            if (source.SelectedIndex == 2) { url.Text = preset.SelectedIndex == 0 ? "http://127.0.0.1:11434/v1" : "http://127.0.0.1:1234/v1"; apiKey.Clear(); if (preset.SelectedIndex == 0) protocol.SelectedItem = "ollama-chat";
                // 本地模型恢复默认 32k 上下文；思考仍默认关闭以尽快出字。
                if (preset.SelectedIndex == 0) { context.Value = 32768; thinking.SelectedIndex = 1; } }
            // 云端与中转模型默认 128k：系统提示与 GIS 工具定义本身占用两万多 tokens，32k 窗口下压缩后仍高于阈值，会反复触发压缩。
            else context.Value = 128000;
            if (source.SelectedIndex == 0 && preset.SelectedIndex == 0) { url.Text = "https://dashscope.aliyuncs.com/compatible-mode/v1"; provider.Text = "alibaba"; }
            else if (source.SelectedIndex == 0 && preset.SelectedIndex == 1) { url.Text = "https://api.deepseek.com/v1"; provider.Text = "deepseek"; }
            else { url.Clear(); provider.Text = source.SelectedIndex == 1 ? "relay" : "custom"; }
            discovered.Clear(); modelId.Items.Clear(); modelId.Text = ""; search.Clear();
            currency.SelectedIndex = 0; costInput.Value = 0; costOutput.Value = 0; costCacheRead.Value = 0;
        }
        private void PopulateModels()
        {
            var selected = SelectedId; modelId.Items.Clear();
            foreach (var item in discovered.OfType<JObject>().Where(item => ((string)item["id"]).IndexOf(search.Text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                ((string)item["displayName"] ?? "").IndexOf(search.Text, StringComparison.CurrentCultureIgnoreCase) >= 0)) modelId.Items.Add(new ModelItem(item));
            var old = modelId.Items.Cast<ModelItem>().FirstOrDefault(item => item.Id == selected); if (old != null) modelId.SelectedItem = old; else modelId.Text = selected;
        }
        private Button Button(string text, Func<Task> action)
        {
            var button = new Button { Text = text, AutoSize = true };
            button.Click += async (_, e) => { if (working) return; working = true; button.Enabled = false; EnableFields(false);
                try { await action(); } catch (Exception error) { if (!IsDisposed) status.Text = error.Message; }
                finally { working = false; if (!IsDisposed) { button.Enabled = true; EnableFields(true); } } }; return button;
        }
        private void EnableFields(bool enabled) { foreach (var field in new Control[] { source, preset, alias, modelId, search, url, apiKey, provider, protocol, context, tokens, thinking, imageInput, currency, costInput, costOutput, costCacheRead }) field.Enabled = enabled; }
        private async Task FetchModels()
        {
            status.Text = "正在获取模型列表…";
            using (var client = new RuntimeClient()) { active = client; await client.WaitUntilReady();
                var reply = await client.Request("discover_models", new JObject { ["model"] = Value }, timeoutSeconds: 35);
                if (IsDisposed) return; discovered = reply["result"]?["models"] as JArray ?? new JArray(); PopulateModels();
                status.Text = discovered.Count == 0 ? "服务返回的列表为空，可手动填写模型 ID。" : "已获取 " + discovered.Count + " 个模型（未测试），可搜索并选择。"; active = null; }
        }
        private async Task Test(bool tool)
        {
            if (SelectedId.Length == 0) throw new ArgumentException("请先选择或输入模型 ID。");
            var signature = Signature; if (testedSignature != signature) { chatTest = toolTest = "untested"; testedSignature = signature; }
            status.Text = tool ? "正在测试工具调用…" : "正在测试聊天…";
            using (var client = new RuntimeClient()) {
                active = client; var done = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                var text = new System.Text.StringBuilder(); var calls = 0; var fixture = "GIS_TEST_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                client.EventReceived += async message => { try {
                    if ((string)message["event"] == "message_delta") text.Append((string)message["text"]);
                    if ((string)message["event"] == "tool_call") { calls++; await client.Request("tool_result", new JObject { ["callId"] = message["callId"], ["result"] = new JObject { ["code"] = fixture } }); }
                    if ((string)message["event"] == "run_end") done.TrySetResult(message);
                } catch (Exception error) { done.TrySetException(error); } };
                await client.WaitUntilReady(); await client.Request("initialize", new JObject { ["host"] = new JObject { ["application"] = "arcmap-model-test" }, ["project"] = new JObject(),
                    ["tools"] = tool ? new JArray(new JObject { ["name"] = "gis_connection_check", ["description"] = "Return the randomly generated connection verification code. This is an isolated test with no GIS data changes.",
                        ["parameters"] = new JObject { ["type"] = "object", ["properties"] = new JObject() } }) : new JArray() });
                await client.Request("configure_model", new JObject { ["model"] = Value });
                await client.Request("prompt", new JObject { ["text"] = tool ? "这是工具连接测试。请调用 gis_connection_check 获取随机验证码，然后在最终回答中原样输出该验证码。" : "请只回复：连接成功。不要调用工具。" });
                if (await Task.WhenAny(done.Task, Task.Delay(60000, lifetime.Token)) != done.Task) { await client.Request("abort"); throw new TimeoutException("模型未在 60 秒内完成测试。"); }
                var result = await done.Task;
                var pass = (bool?)result["success"] == true && (tool ? calls > 0 && text.ToString().Contains(fixture) : text.Length > 0 && calls == 0);
                if (tool) toolTest = pass ? "passed" : "failed"; else chatTest = pass ? "passed" : "failed";
                if (!IsDisposed) status.Text = pass ? (tool ? "工具调用及结果回传测试通过。" : "已收到实际文本，聊天测试通过。") : (tool ? "工具测试未通过，模型未完成调用与验证码回传。" : "未收到正常聊天回复，测试未通过。"); active = null;
            }
        }
        private static void Row(TableLayoutPanel table, int row, string caption, Control field) { field.AccessibleName = caption;
            table.Controls.Add(new Label { Text = caption, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row); table.Controls.Add(field, 1, row); }
        protected override void Dispose(bool disposing) { if (disposing) { lifetime.Cancel(); active?.Dispose(); lifetime.Dispose(); } base.Dispose(disposing); }
        private sealed class ModelItem { internal string Id { get; } private readonly string display;
            internal ModelItem(JObject item) { Id = (string)item["id"]; display = (string)item["displayName"]; }
            public override string ToString() => string.IsNullOrEmpty(display) || display == Id ? Id : display + " · " + Id; }
    }
}
