using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private readonly Button followUpSend = ActionButton("引导 ↑");
        private readonly Label queueNotice = new Label { Dock = DockStyle.Bottom, AutoEllipsis = true, ForeColor = SystemColors.GrayText, Visible = false, Padding = new Padding(0, 5, 0, 5) };
        private readonly ContextUsageBadge contextUsageBadge = new ContextUsageBadge();
        private readonly Dictionary<string, JObject> queuedMessages = new Dictionary<string, JObject>();
        private JObject latestContext;
        private bool sendingFollowUp;
        private string FollowUpBehavior(bool opposite) { var value = (string)preferences["followUpBehavior"] == "followUp" ? "followUp" : "steer"; return opposite ? value == "steer" ? "followUp" : "steer" : value; }
        private void InitializeFollowUps()
        {
            body.Controls.Add(queueNotice); projectRow.Controls.Add(followUpSend); commands.Controls.Add(contextUsageBadge);
            contextUsageBadge.DesiredWidthChanged += LayoutComposer;
            followUpSend.AutoSize = false; followUpSend.Visible = false;
            followUpSend.Click += async (_, e) => { if (messageEdit != null && !busy) CancelSentMessageEdit(); else await SubmitFollowUp(false); };
            hints.SetToolTip(contextUsageBadge, "上下文使用情况将在模型开始处理后更新");
        }
        private void UpdateFollowUpControls()
        {
            if (closingPanel || IsDisposed || Disposing) return;
            if (followUpSend == null || projectRow == null) return;
            followUpSend.Visible = messageEdit != null && !busy || busy && runId != null && !string.IsNullOrWhiteSpace(input.Text);
            followUpSend.Enabled = !sendingFollowUp;
            followUpSend.Text = messageEdit != null && !busy ? "取消编辑" : FollowUpBehavior(false) == "steer" ? "引导 ↑" : "排队 ↑";
            var resumeNow = !busy && pausedTask && string.IsNullOrWhiteSpace(input.Text);
            if (send.ResumeMode != resumeNow) { send.ResumeMode = resumeNow; send.Invalidate(); }
            contextUsageBadge.Visible = (bool?)preferences["showContextUsage"] ?? true;
            contextUsageBadge.Usage = latestContext;
            hints.SetToolTip(contextUsageBadge, contextUsageBadge.Description);
            queueNotice.Height = Font.Height + 15;
            var remaining = projectRow.ClientSize.Width;
            if (followUpSend.Visible) { var width = TextRenderer.MeasureText(followUpSend.Text, Font).Width + 12; followUpSend.SetBounds(Math.Max(0, remaining - width), 0, width, Font.Height + 12); remaining -= width + 6; }
            projectButton.Width = Math.Max(30, Math.Min(Math.Max(30, remaining), TextRenderer.MeasureText(projectButton.Text, Font).Width + 27));
        }
        private void UpdateQueueNotice()
        {
            var steer = queuedMessages.Values.Count(item => (string)item["behavior"] == "steer");
            var follow = queuedMessages.Count - steer;
            queueNotice.Visible = queuedMessages.Count > 0;
            queueNotice.Text = (steer > 0 ? "引导 " + steer + " 条" : "") + (steer > 0 && follow > 0 ? " · " : "") + (follow > 0 ? "排队 " + follow + " 条" : "");
            hints.SetToolTip(queueNotice, string.Join(Environment.NewLine, queuedMessages.Values.Select(item => ((string)item["behavior"] == "steer" ? "引导：" : "排队：") + (string)item["text"])));
        }
        private async Task SubmitFollowUp(bool opposite)
        {
            if (sendingFollowUp || string.IsNullOrWhiteSpace(input.Text)) return;
            if (!busy) { await SendOrStop(); return; }
            if (runId == null || runtime?.Running != true) return;
            var text = input.Text.Trim(); var messageId = Guid.NewGuid().ToString("N"); var targetRun = runId;
            var record = new JObject { ["messageId"] = messageId, ["text"] = text, ["behavior"] = FollowUpBehavior(opposite), ["status"] = "pending" };
            queuedMessages[messageId] = record; sendingFollowUp = true; UpdateButtons(); UpdateQueueNotice();
            try {
                var ack = await runtime.Request("queue_message", new JObject { ["runId"] = targetRun, ["text"] = text, ["behavior"] = record["behavior"] }, messageId);
                if ((bool?)ack["result"]?["accepted"] == true) {
                    var history = conversation["queuedMessages"] as JArray;
                    if (history == null) { history = new JArray(); conversation["queuedMessages"] = history; }
                    history.Add(record); if (input.Text.Trim() == text) input.Clear(); SaveConversation();
                    transcript.ScrollToBottom();
                } else {
                    queuedMessages.Remove(messageId);
                    status.Text = "上一轮已结束，补充消息仍在输入框，按Enter发送。";
                }
            } catch (TimeoutException error) { status.Text = "补充消息未确认，草稿已保留：" + error.Message; }
            catch (Exception error) { queuedMessages.Remove(messageId); status.Text = "补充消息未发送，草稿已保留：" + error.Message; }
            finally { sendingFollowUp = false; UpdateButtons(); UpdateQueueNotice(); }
        }
        private void FollowUpStarted(JObject message)
        {
            var id = (string)message["messageId"];
            if (queuedMessages.TryGetValue(id, out var record)) { record["status"] = "delivered"; queuedMessages.Remove(id); }
            if (streamingReply.Length > 0) { StoreMessage("GIS Agent", streamingReply.ToString()); streamingReply.Clear(); }
            if (currentMetrics != null) { ((JArray)conversation["messages"]).Add(new JObject { ["kind"] = "metrics", ["value"] = currentMetrics.DeepClone() }); currentMetrics = null; }
            var previousTurn = transcript.FinishTurn(new JObject { ["continued"] = true });
            if (previousTurn != null) ((JArray)conversation["messages"]).Add(new JObject { ["kind"] = "turn_end", ["value"] = previousTurn });
            receivingText = false;
            transcript.BeginUpdate();
            try { Append("你", (string)message["text"]); transcript.BeginTurn(); }
            finally { transcript.EndUpdate(); }
            transcript.ScrollToBottom();
            UpdateQueueNotice(); SaveConversation();
        }
        private void FollowUpsCancelled(JObject message)
        {
            foreach (var item in (message["messages"] as JArray ?? new JArray()).OfType<JObject>()) {
                if (queuedMessages.TryGetValue((string)item["messageId"], out var record)) { record["status"] = "cancelled"; queuedMessages.Remove((string)item["messageId"]); }
            }
            UpdateQueueNotice(); SaveConversation();
        }
    }
    internal sealed class ContextUsageBadge : Control
    {
        private JObject usage;
        private JObject Measurement => usage?["usage"] as JObject;
        internal bool ShowPercentage { get; set; } = true;
        internal event Action DesiredWidthChanged;
        private string PercentageText => (double?)Measurement?["percent"] is double percent ? Math.Max(0, Math.Min(100, percent)).ToString("0") + "%" : "—";
        internal int ContentWidth => ShowPercentage ? TextRenderer.MeasureText(PercentageText, Font, Size.Empty, TextFormatFlags.NoPadding).Width + 23 : 22;
        internal JObject Usage { set { var previous = ContentWidth; usage = value; AccessibleName = Description; Invalidate(); if (ContentWidth != previous) DesiredWidthChanged?.Invoke(); } }
        internal string Description {
            get { var count = (int?)Measurement?["tokens"]; var window = (int?)usage?["contextWindow"];
                var assumed = (bool?)usage?["contextWindowAssumed"] == true;
                return count.HasValue && window.HasValue
                    ? "上下文约已用 " + count.Value.ToString("N0") + " / " + window.Value.ToString("N0") + " tokens，剩余约 " + Math.Max(0, window.Value - count.Value).ToString("N0") + " tokens；接近上限会自动压缩。"
                        + (assumed ? "\n注意：该模型未配置真实上下文窗口，按 32k 估算，百分比仅供参考。" : "")
                    : "上下文使用情况待统计"; }
        }
        internal ContextUsageBadge() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); var percent = (double?)Measurement?["percent"];
            var size = Math.Min(14, Height - 4); var y = (Height - size) / 2f;
            var x = ShowPercentage ? 1 : Math.Max(1, (Width - size - 2) / 2f);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var pen = new Pen(SystemColors.ControlLight, 2)) e.Graphics.DrawEllipse(pen, x, y, size, size);
            if (percent.HasValue) using (var pen = new Pen(SystemColors.GrayText, 2)) e.Graphics.DrawArc(pen, x, y, size, size, -90, (float)(Math.Max(0, Math.Min(100, percent.Value)) * 3.6));
            if (ShowPercentage) TextRenderer.DrawText(e.Graphics, PercentageText, Font, new Rectangle(size + 6, 0, Math.Max(1, Width - size - 6), Height), SystemColors.GrayText, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
    }
}
