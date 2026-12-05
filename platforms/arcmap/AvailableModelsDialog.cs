using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class AvailableModelsDialog : Form
    {
        private readonly JObject connection;
        private readonly Func<Task<JArray>> loadModels;
        private readonly TextBox search = new CueTextBox { Dock = DockStyle.Fill, Hint = "搜索模型 ID" };
        private readonly ListBox models = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        private readonly Label status = new Label { Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText, AutoEllipsis = true };
        private readonly Button refresh = new Button { Text = "刷新列表", AutoSize = true };
        private readonly Button use = new Button { Text = "使用此模型", AutoSize = true, Enabled = false };
        private string[] ids = new string[0];
        private string chosen;
        private bool working, closing;
        internal JObject Value
        {
            get {
                if (string.IsNullOrWhiteSpace(chosen)) return null;
                var next = (JObject)connection.DeepClone(); var old = (string)next["modelId"];
                next["modelId"] = chosen;
                var label = (string)next["profileName"];
                if (string.IsNullOrWhiteSpace(label) || !string.IsNullOrEmpty(old) && label.Contains(old))
                    next["profileName"] = ((string)next["serviceType"] == "local" ? "本机模型" : (string)next["serviceType"] == "relay" ? "第三方中转" : "模型服务") + " · " + chosen;
                if (chosen != old) { next.Remove("cost"); next["chatTest"] = "untested"; next["toolTest"] = "untested"; }
                return next;
            }
        }
        internal AvailableModelsDialog(JObject current, Func<Task<JArray>> loader)
        {
            connection = (JObject)current.DeepClone(); loadModels = loader;
            Text = "选择当前服务的模型"; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(510, 430); MinimumSize = new Size(440, 360); StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false; MaximizeBox = MinimizeBox = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 5 };
            foreach (var height in new[] { 30f, 34f }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            var host = Uri.TryCreate((string)current["baseUrl"], UriKind.Absolute, out var address) ? address.Host : "当前连接";
            layout.Controls.Add(new Label { Text = "当前服务：" + host, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true }, 0, 0);
            search.AccessibleName = "搜索模型 ID"; layout.Controls.Add(search, 0, 1); layout.Controls.Add(models, 0, 2); layout.Controls.Add(status, 0, 3);
            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            var manual = new Button { Text = "手动输入…", AutoSize = true };
            commands.Controls.AddRange(new Control[] { use, cancel, manual, refresh }); layout.Controls.Add(commands, 0, 4); Controls.Add(layout);
            search.TextChanged += (_, e) => Populate();
            models.SelectedIndexChanged += (_, e) => { chosen = models.SelectedItem as string; use.Enabled = chosen != null; };
            use.Click += (_, e) => { if (chosen != null) DialogResult = DialogResult.OK; };
            models.DoubleClick += (_, e) => { if (chosen != null) DialogResult = DialogResult.OK; };
            refresh.Click += async (_, e) => await LoadModels();
            manual.Click += (_, e) => { var id = TextEntryDialog.Ask(this, "输入模型 ID", (string)connection["modelId"]); if (string.IsNullOrWhiteSpace(id)) return; if (id.Trim().Length > 1024) { status.Text = "模型 ID 过长。"; return; } chosen = id.Trim(); DialogResult = DialogResult.OK; };
            AcceptButton = use; CancelButton = cancel; status.Text = "正在获取服务实际返回的模型列表…";
            Shown += async (_, e) => await LoadModels();
        }
        internal async Task LoadModels()
        {
            if (working || closing) return; working = true; refresh.Enabled = false; status.Text = "正在获取模型列表…";
            try {
                var values = await loadModels(); if (closing || IsDisposed) return;
                ids = values.OfType<JObject>().Select(item => (string)item["id"]).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
                Populate();
            } catch (Exception error) { if (!closing && !IsDisposed) status.Text = "读取列表未完成：" + error.Message + " 可手动输入 ID。"; }
            finally { if (!closing && !IsDisposed) { working = false; refresh.Enabled = true; } }
        }
        private void Populate()
        {
            var previous = chosen ?? (string)connection["modelId"]; var query = search.Text.Trim();
            models.BeginUpdate(); models.Items.Clear();
            foreach (var id in ids.Where(id => id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)) models.Items.Add(id);
            if (previous != null && models.Items.Contains(previous)) models.SelectedItem = previous;
            else if (models.Items.Count > 0) models.SelectedIndex = 0;
            models.EndUpdate(); use.Enabled = models.SelectedIndex >= 0;
            status.Text = "显示 " + models.Items.Count + " / " + ids.Length + " 个服务返回的模型。切换使用相同连接，调用能力以实际测试为准。";
        }
        protected override void OnFormClosed(FormClosedEventArgs e) { closing = true; base.OnFormClosed(e); }
        protected override void Dispose(bool disposing) { closing = true; base.Dispose(disposing); }
    }
}
