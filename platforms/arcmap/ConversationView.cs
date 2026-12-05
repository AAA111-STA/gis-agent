using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ConversationView : UserControl
    {
        private sealed class BufferedConversationFlow : FlowLayoutPanel { internal BufferedConversationFlow() { DoubleBuffered = true; SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true); } }
        private readonly FlowLayoutPanel flow = new BufferedConversationFlow { Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(0, 4, 0, 12) };
        private readonly Dictionary<string, ToolActivityRow> tools = new Dictionary<string, ToolActivityRow>();
        private readonly StringBuilder plain = new StringBuilder();
        private MessageCard current;
        private TurnStatusLabel turnStatus;
        private Label turnMetrics;
        private readonly ToolTip metricsHint = new ToolTip();
        private readonly List<ApprovalCard> approvals = new List<ApprovalCard>();
        private Label plan;
        private bool layingOut;
        private int updateDepth;
        private int lastReflowWidth = -1;
        [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SetRedraw(IntPtr window, int message, IntPtr wparam, IntPtr lparam);
        internal void BeginUpdate() { if (updateDepth++ != 0) return; flow.SuspendLayout(); if (flow.IsHandleCreated) SetRedraw(flow.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero); }
        internal void EndUpdate() { if (updateDepth == 0 || --updateDepth != 0) return; flow.ResumeLayout(false); Reflow(); if (flow.IsHandleCreated) SetRedraw(flow.Handle, 0x000B, new IntPtr(1), IntPtr.Zero); flow.Invalidate(true); }

        /// <summary>
        /// 在历史记录顶部放置“显示更早消息”的入口。
        /// 长对话一次性创建全部消息控件会明显卡顿，因此默认只渲染最近一段，按需向前加载。
        /// </summary>
        /// <param name="hiddenCount">尚未显示的消息条数。</param>
        /// <param name="showEarlier">点击后重新渲染更多消息的回调。</param>
        internal void ShowEarlierHint(int hiddenCount, Action showEarlier)
        {
            var link = new LinkLabel
            {
                Text = "显示更早的 " + hiddenCount + " 条消息", AutoSize = false, Height = Font.Height + 18,
                Margin = new Padding(0, 4, 0, 8), TextAlign = ContentAlignment.MiddleCenter,
                LinkBehavior = LinkBehavior.HoverUnderline, TabStop = true, Tag = "earlier",
            };
            link.LinkClicked += (_, args) => showEarlier?.Invoke();
            flow.Controls.Add(link);
        }
        private bool metricsVisible = true;
        private bool colorfulWidgets = true;
        private readonly List<ConversationAnchor> anchors = new List<ConversationAnchor>();
        private readonly HashSet<int> bookmarks = new HashSet<int>();
        private readonly ConversationNavigator navigation;
        private List<MessageCard> turnReplies;
        private int messageOrdinal;
        private int userMessageOrdinal;
        internal event Action<int[]> BookmarksChanged;
        internal int[] Bookmarks => bookmarks.OrderBy(index => index).ToArray();
        internal void SetBookmarks(IEnumerable<int> values) { bookmarks.Clear(); foreach (var value in values) if (anchors.Any(entry => entry.MessageIndex == value)) bookmarks.Add(value); navigation.RefreshEntries(); }
        internal bool MetricsVisible {
            get => metricsVisible;
            set { metricsVisible = value; foreach (Control control in flow.Controls) if ((string)control.Tag == "metrics") control.Visible = value; Reflow(); }
        }
        internal bool ColorfulWidgets {
            get => colorfulWidgets;
            set {
                if (colorfulWidgets == value) return;
                colorfulWidgets = value;
                foreach (var card in flow.Controls.OfType<MessageCard>()) card.ReRender(activeTurn?.DefaultLocateLayer, colorfulWidgets);
                foreach (var row in tools.Values) row.Colorful = colorfulWidgets;
                foreach (var panel in flow.Controls.OfType<TaskResultsPanel>()) panel.Colorful = colorfulWidgets;
                flow.Invalidate(true);
            }
        }
        internal event Action<string> AddOutputToMap;
        internal event Action<string> OpenAnalyticsRequested;
        internal event Action<string> RollbackRequested;
        internal event Action<string> LocateRequested;
        internal event Action<JObject> LocatePayloadRequested;
        internal event Action<string> RepairGeometryRequested;
        internal event Action<string> UnifyCrsRequested;
        internal event Action<string> QuoteSelectedText;
        internal event Action<string> AskAboutSelectedText;
        internal event Action PasteToComposer;
        internal event Action<int, string> EditSentMessage;
        private bool messageEditingEnabled = true;
        internal bool MessageEditingEnabled {
            get => messageEditingEnabled;
            set { messageEditingEnabled = value; foreach (var card in flow.Controls.OfType<MessageCard>()) card.EditingEnabled = value; }
        }
        public override string Text { get => plain?.ToString() ?? ""; set { if (flow == null) return; Clear(); if (!string.IsNullOrEmpty(value)) AppendText(value); } }

        internal ConversationView()
        {
            navigation = new ConversationNavigator(() => anchors, () => { var selected = anchors.FindLastIndex(entry => entry.Target.Top <= 20); return Math.Max(0, selected); }, index => bookmarks.Contains(index),
                entry => { var y = Math.Max(0, entry.Target.Top - flow.AutoScrollPosition.Y); flow.AutoScrollPosition = new Point(0, y); },
                index => { if (!bookmarks.Add(index)) bookmarks.Remove(index); BookmarksChanged?.Invoke(Bookmarks); });
            navigation.ScrollRequested += delta => flow.AutoScrollPosition = new Point(0, Math.Max(0, flow.VerticalScroll.Value - delta));
            Controls.Add(flow); Controls.Add(navigation); BackColor = SystemColors.Window;
            flow.Resize += (_, args) => Reflow();
            flow.Scroll += (_, e) => navigation.Invalidate();
        }

        internal void Clear()
        {
            foreach (Control control in flow.Controls.Cast<Control>().ToArray()) control.Dispose();
            flow.Controls.Clear(); tools.Clear(); plain.Clear(); current = null; plan = null; turnStatus = null; turnMetrics = null; approvals.Clear(); metricsHint.RemoveAll();
            anchors.Clear(); bookmarks.Clear(); turnReplies = null; messageOrdinal = 0; userMessageOrdinal = 0; navigation.RefreshEntries();
            activeTurn = null;
        }

        internal void BeginMessage(string role)
        {
            current?.Finish(activeTurn?.DefaultLocateLayer, colorfulWidgets);
            current = new MessageCard(role, Font) { Margin = new Padding(0, 7, 0, 12) };
            var card = current; var ordinal = messageOrdinal++;
            var userOrdinal = card.IsUser ? userMessageOrdinal++ : -1;
            if (card.IsUser || anchors.Count == 0) {
                var replies = new List<MessageCard>(); turnReplies = replies;
                if (!card.IsUser) replies.Add(card);
                anchors.Add(new ConversationAnchor { MessageIndex = ordinal, Target = card, Question = () => card.IsUser ? card.SourceText : "对话回复", Answer = () => string.Join(" ", replies.Select(reply => reply.SourceText)) });
            } else turnReplies?.Add(card);
            current.Changed += OnCardChanged;
            current.LocateRequested += query => LocateRequested?.Invoke(query);
            current.SelectionAction += (text, side) => { if (side) AskAboutSelectedText?.Invoke(text); else QuoteSelectedText?.Invoke(text); };
            current.PasteRequested += () => PasteToComposer?.Invoke();
            current.EditRequested += () => EditSentMessage?.Invoke(userOrdinal, card.SourceText);
            current.EditingEnabled = messageEditingEnabled;
            AddBeforeStatus(current); Reflow();
            if (card.IsUser && updateDepth == 0) ScrollToBottom();
        }

        private void AddBeforeStatus(Control control)
        {
            flow.Controls.Add(control);
            if (activeTurn != null && !(control is MessageCard user && user.IsUser) && (string)control.Tag != "metrics") activeTurn.Items.Add(control);
            if (turnMetrics != null) flow.Controls.SetChildIndex(turnMetrics, flow.Controls.Count - 1);
            if (turnStatus != null) flow.Controls.SetChildIndex(turnStatus, flow.Controls.Count - 1);
        }
        internal void BeginTurn(bool restoring = false) { current?.Finish(activeTurn?.DefaultLocateLayer, colorfulWidgets); current = null; turnMetrics = null; plan = null; StartTurnPresentation(restoring); if (!restoring) SetTurnStatus("正在思考…"); }
        private static string FormatTokens(long count)
        {
            if (count < 1000) return count.ToString("N0");
            if (count < 1000000) return (count / 1000.0).ToString("0.#") + "k";
            return (count / 1000000.0).ToString("0.##") + "M";
        }
        internal void SetMetrics(JObject value)
        {
            var follow = Following();
            if (turnMetrics == null) {
                turnMetrics = new Label { ForeColor = SystemColors.GrayText, Margin = new Padding(0, 2, 0, 10), AutoSize = false, Tag = "metrics", Visible = metricsVisible };
                AddBeforeStatus(turnMetrics);
            }
            var approximate = (string)value["precision"] != "reported" ? "约" : "";
            var output = (long?)value["outputTokens"] ?? 0;
            var cachedVal = (long?)value["cachedInputTokens"] ?? 0;
            var requests = (int?)value["requests"] ?? 0;
            var loopRequests = (int?)value["loopRequests"] ?? requests;
            var compactionRequests = (int?)value["compactionRequests"] ?? 0;
            var context = value["context"] as JObject;
            var contextUsage = context?["usage"] as JObject;
            var ctxTokens = (long?)contextUsage?["tokens"] ?? 0;
            var cost = value["cost"] as JObject;
            var currency = (string)cost?["currency"] ?? "$";
            var totalCost = (double?)cost?["total"] ?? 0;
            var costSource = (string)cost?["source"] ?? "none";
            var serviceType = (string)value["serviceType"] ?? "";
            // 目录价只是参考值：中转站和官方价可能不同，统一标注“参考估价”，不再依赖服务类型下拉框。
            var isCatalogEstimate = costSource == "catalog";
            var hasCost = costSource != "none" || totalCost > 0;
            var costLabel = isCatalogEstimate ? " · 参考估价 " : " · 费用 ";
            var costSuffix = (string)value["precision"] == "pending" ? ""
                : hasCost ? costLabel + approximate + FormatCost(totalCost, currency)
                : (bool?)value["local"] == true ? "" : " · 未设单价";
            var outputText = approximate + FormatTokens(output);
            var loopStats = value["loopStats"] as JObject;
            var hitPctLive = (double?)loopStats?["cacheHitRatePct"];
            var localModel = (bool?)value["local"] == true;
            var localCacheText = cachedVal > 0
                ? " · 缓存命中 " + FormatTokens(cachedVal) + (hitPctLive.HasValue ? " (" + hitPctLive.Value.ToString("0.#") + "%)" : "")
                : (hitPctLive.HasValue && hitPctLive.Value > 0 ? " · 缓存命中 " + hitPctLive.Value.ToString("0.#") + "%"
                    : (localModel ? " · 缓存命中：未上报" : ""));
            if ((string)value["precision"] == "pending") turnMetrics.Text = "等待模型用量统计…";
            else if ((bool?)value["local"] == true) {
                var speed = (double?)value["tokensPerSecond"];
                turnMetrics.Text = (speed.HasValue ? approximate + speed.Value.ToString("0.0") + " tokens/s · 输出 " + outputText + " tokens"
                    : "生成速度待统计 · 输出 " + outputText + " tokens") + localCacheText + costSuffix;
            } else {
                var inputVal = (long?)value["inputTokens"] ?? 0;
                var totalVal = (long?)value["totalTokens"] ?? 0;
                var inputComplete = (bool?)value["inputComplete"] == true;
                var cacheText = cachedVal > 0
                    ? " (含缓存 " + FormatTokens(cachedVal) + (hitPctLive.HasValue ? " · 命中 " + hitPctLive.Value.ToString("0.#") + "%" : "") + ")"
                    : (hitPctLive.HasValue && (inputComplete || hitPctLive.Value > 0) ? " (缓存命中 " + hitPctLive.Value.ToString("0.#") + "%)" : "");
                var inputText = (inputComplete || inputVal > 0 ? FormatTokens(inputVal) : "待返回") + cacheText;
                var totalText = inputComplete ? approximate + FormatTokens(totalVal) : "待返回";
                var reqText = requests > 1 ? " (" + requests + "次请求" + (ctxTokens > 0 ? " / 单次上下文 " + FormatTokens(ctxTokens) : "") + ")" : "";
                turnMetrics.Text = (requests > 1 ? "累计输入 " : "输入 ") + inputText + " · 输出 " + outputText + " · 合计 " + totalText + " tokens" + reqText + costSuffix;
            }
            var uncached = ((long?)value["uncachedInputTokens"] ?? 0).ToString("N0");
            var cached = cachedVal.ToString("N0");
            var cacheWrite = ((long?)value["cacheWriteTokens"] ?? 0).ToString("N0");
            var reasoning = ((long?)value["reasoningTokens"] ?? 0).ToString("N0");
            var ctxWindow = (long?)context?["contextWindow"] ?? 0;
            var ctxAssumed = (bool?)context?["contextWindowAssumed"] == true;
            var detailTip = "流式统计中的“约”为估算；完成后优先使用服务返回的真实usage。" +
                ((string)value["rateBasis"] == "ollama_eval_duration" ? "速度使用Ollama实际生成数量和生成计时，不含模型加载与预填充。" : "速度按模型请求耗时计算，包含首token等待，排除GIS工具耗时。") +
                (localModel && cachedVal == 0 ? "\n本地模型接口只返回输入/输出 Token，不提供缓存命中数，因此缓存命中率无法计算。" : "") +
                (loopRequests > 1 ? "\n本轮共发生 " + loopRequests + " 次模型请求往返（每次调用工具会重发当前上下文），界面输入/输出为各次请求累计值。"
                    + (compactionRequests > 0 ? "另有 " + compactionRequests + " 次上下文压缩请求。" : "") : "") +
                (ctxTokens > 0 && ctxWindow > 0 ? "\n当前上下文窗口占用：" + ctxTokens.ToString("N0") + " / " + ctxWindow.ToString("N0") + " tokens (" + (ctxTokens * 100.0 / ctxWindow).ToString("0.1") + "%)。"
                    + (ctxAssumed ? "（该模型未配置真实窗口，按 32k 估算，百分比仅供参考）" : "") : "") +
                "\nToken 明细：未缓存输入 " + uncached + " · 缓存读取 " + cached + " · 缓存写入 " + cacheWrite + " · 输出 " + output.ToString("N0") + "（含推理 " + reasoning + "）。";
            if (hasCost) {
                var sourceLabel = costSource == "provider" ? "服务商账单" : costSource == "custom" ? "自定义单价"
                    : string.Equals(serviceType, "relay", StringComparison.OrdinalIgnoreCase) ? "第三方中转参考官方价" : "内置价格表（参考估价）";
                detailTip += "\n费用明细（" + sourceLabel + "）：输入 " + FormatCost((double?)cost?["input"] ?? 0, currency) +
                    " · 缓存读取 " + FormatCost((double?)cost?["cacheRead"] ?? 0, currency) +
                    " · 缓存写入 " + FormatCost((double?)cost?["cacheWrite"] ?? 0, currency) +
                    " · 输出 " + FormatCost((double?)cost?["output"] ?? 0, currency) +
                    " · 合计 " + approximate + FormatCost(totalCost, currency) + "。";
                if (isCatalogEstimate) detailTip += "\n提示：内置价格表为参考值；第三方中转实际扣费以中转站后台费率为准，可在“模型设置 → 高级设置”中填写实际单价。";
                if ((bool?)cost?["cacheUnpriced"] == true) detailTip += "\n注意：该模型未配置缓存单价，缓存读取按 0 计费，费用可能偏低。";
            } else if ((bool?)value["local"] != true) {
                detailTip += "\n费用提示：当前模型未在内置价格表匹配到单价，可在“模型设置 → 高级设置”中填写每百万 token 单价。";
            }
            if (loopStats != null) {
                var diagParts = new List<string>();
                var hitPct = (double?)loopStats["cacheHitRatePct"];
                var ioRatio = (double?)loopStats["ioRatio"];
                var firstMs = (long?)loopStats["avgFirstTokenMs"];
                var modelMs = (long?)loopStats["modelDurationMs"];
                var folded = (int?)loopStats["foldedToolResults"] ?? 0;
                if (hitPct.HasValue) diagParts.Add("缓存命中 " + hitPct.Value.ToString("0.#") + "%");
                if (ioRatio.HasValue) diagParts.Add("输入/输出 " + ioRatio.Value.ToString("0.#") + ":1");
                if (firstMs.HasValue) diagParts.Add("首字延迟 " + firstMs.Value + "ms");
                if (modelMs.HasValue && modelMs.Value > 0) diagParts.Add("模型耗时 " + (modelMs.Value / 1000.0).ToString("0.1") + "s");
                if (folded > 0) diagParts.Add("已折叠旧工具输出 " + folded + " 条");
                if ((bool?)loopStats["stagnationTripped"] == true) diagParts.Add("已触发防死循环熔断");
                if (diagParts.Count > 0) detailTip += "\nAgent Loop 诊断：" + string.Join(" · ", diagParts) + "。";
            }
            var session = value["session"] as JObject;
            if (session != null) {
                var sInput = (long?)session["inputTokens"] ?? 0;
                var sOutput = (long?)session["outputTokens"] ?? 0;
                var sTotal = (long?)session["totalTokens"] ?? 0;
                var sCost = (double?)session["cost"] ?? 0;
                var sCurrency = (string)session["currency"] ?? currency;
                detailTip += "\n本次会话累计：输入 " + FormatTokens(sInput) + " · 输出 " + FormatTokens(sOutput) +
                    " · 合计 " + FormatTokens(sTotal) + " tokens" + (sCost > 0 ? " · 费用 " + FormatCost(sCost, sCurrency) : "") + "。";
            }
            metricsHint.SetToolTip(turnMetrics, detailTip);
            Reflow(); if (follow) FollowTail();
        }
        private static string FormatCost(double amount, string currency)
        {
            var prefix = string.IsNullOrEmpty(currency) ? "$" : currency;
            if (amount <= 0) return prefix + "0.00";
            if (amount >= 1) return prefix + amount.ToString("0.00");
            if (amount >= 0.01) return prefix + amount.ToString("0.000");
            if (amount >= 0.0001) return prefix + amount.ToString("0.0000");
            return prefix + amount.ToString("0.000000");
        }
        internal void AppendMetrics(JObject value) { if ((int?)value["requests"] == 0 && (string)value["precision"] == "pending") return; turnMetrics = null; SetMetrics(value); turnMetrics = null; }
        internal void SetTurnStatus(string text)
        {
            SetTurnStatus(text, false);
        }
        internal void SetCompacting() { SetTurnStatus("正在压缩上下文 · 可能需要几分钟", true); }
        private void SetTurnStatus(string text, bool compacting)
        {
            var created = false;
            if (turnStatus == null) { turnStatus = new TurnStatusLabel { AutoSize = false, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 4, 0, 10) }; flow.Controls.Add(turnStatus); created = true; }
            else if (turnStatus.Text == text && turnStatus.Compacting == compacting) return;
            var follow = Following(); turnStatus.Compacting = compacting; turnStatus.Text = text; Reflow(created ? null : turnStatus); if (follow) FollowTail();
        }
        internal JObject FinishTurn(JObject timing = null)
        {
            var follow = Following();
            current?.Finish(activeTurn?.DefaultLocateLayer, colorfulWidgets); if (turnStatus != null) { flow.Controls.Remove(turnStatus); turnStatus.Dispose(); turnStatus = null; }
            foreach (var card in approvals) card.CancelIfPending(); approvals.Clear(); var record = FinishTurnPresentation(timing); current = null; Reflow();
            if (follow) FollowTail();
            turnMetrics = null;
            return record;
        }
        internal void RequestApproval(JObject value, Func<bool, Task> respond)
        {
            var card = new ApprovalCard(value, Font, respond); card.Changed += () => Reflow(); approvals.Add(card); AddBeforeStatus(card); Reflow(); FollowTail();
        }
        internal void ResolveApproval(JObject value)
        {
            var card = approvals.FirstOrDefault(item => item.ApprovalId == (string)value["approvalId"]);
            card?.Resolve((bool?)value["allowed"] == true, (bool?)value["cancelled"] == true, (string)value["reason"] == "mode_changed");
        }

        internal void AppendText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (current == null) BeginMessage("GIS Agent");
            var follow = Following();
            current.Append(text); plain.Append(text); Reflow(current);
            if (follow) FollowTail();
        }

        internal void DiscardCurrentReply()
        {
            var card = current; if (card == null || card.IsUser) return;
            current = null; var text = card.SourceText;
            if (plain.ToString().EndsWith(text, StringComparison.Ordinal)) plain.Length -= text.Length;
            turnReplies?.Remove(card); anchors.RemoveAll(anchor => anchor.Target == card); activeTurn?.Items.Remove(card);
            flow.Controls.Remove(card); card.Dispose(); messageOrdinal = Math.Max(0, messageOrdinal - 1); Reflow();
        }
        internal void AppendProgress(string text)
        {
            var follow = Following(); var note = new Label { Text = text, AutoSize = false, UseMnemonic = false, ForeColor = SystemColors.WindowText, Margin = new Padding(0, 5, 0, 8), Tag = "progress" };
            AddBeforeStatus(note); Reflow(); if (follow) FollowTail();
        }

        private void OnCardChanged()
        {
            var follow = Following();
            Reflow(current);
            if (follow) FollowTail();
        }
        private bool Following() => flow.Controls.Count == 0 || !flow.VerticalScroll.Visible ||
            flow.VerticalScroll.Value + flow.ClientSize.Height >= flow.VerticalScroll.Maximum - 70;
        private void FollowTail() => ScrollToBottom();
        internal void ScrollToBottom()
        {
            if (updateDepth > 0 || IsDisposed || flow.IsDisposed || flow.Controls.Count == 0) return;
            flow.PerformLayout();
            var maxScroll = Math.Max(0, Math.Max(
                flow.DisplayRectangle.Height - flow.ClientSize.Height,
                flow.VerticalScroll.Maximum - flow.VerticalScroll.LargeChange + 1));
            if (maxScroll > 0 && maxScroll != -flow.AutoScrollPosition.Y) flow.AutoScrollPosition = new Point(0, maxScroll);
            navigation.Invalidate();
        }

        internal void StartTool(string id, string caption, JObject arguments, string name = null)
        {
            current?.Finish(activeTurn?.DefaultLocateLayer, colorfulWidgets); current = null;
            var follow = Following();
            var card = new ToolActivityRow(caption, arguments, Font, colorfulWidgets) { Margin = new Padding(0, 2, 0, 5), ToolName = name, Arguments = (JObject)arguments.DeepClone(), SuppressOutputs = activeTurn != null };
            card.AddOutputToMap += path => AddOutputToMap?.Invoke(path);
            tools[id] = card; AddBeforeStatus(card); Reflow();
            plain.AppendLine(caption + " · 准备调用");
            if (follow) FollowTail();
        }

        internal void FinishTool(string id, bool failed, JToken result)
        {
            if (!tools.TryGetValue(id, out var card)) return;
            card.Complete(failed, result); Reflow();
            if (activeTurn != null)
            {
                activeTurn.Results.Add(new JObject { ["name"] = card.ToolName, ["caption"] = card.Caption, ["arguments"] = card.Arguments?.DeepClone(), ["result"] = result?.DeepClone(), ["failed"] = failed });
                if (!failed) activeTurn.ObserveLayerContext(card.ToolName, card.Arguments, result as JObject);
            }
            plain.AppendLine(card.Caption + " · " + card.State);
        }
        internal void SetToolStatus(string id, string status)
        {
            if (id != null && tools.TryGetValue(id, out var card)) { card.SetStatus(status); Reflow(); }
        }

        internal void UpdatePlan(JObject value)
        {
            if (plan == null)
            {
                plan = new Label { AutoSize = false, Padding = new Padding(9), Margin = new Padding(0, 6, 0, 12),
                    BackColor = SystemColors.ControlLightLight, ForeColor = SystemColors.WindowText };
                AddBeforeStatus(plan);
            }
            plan.Text = "任务计划" + Environment.NewLine + string.Join(Environment.NewLine,
                (value["plan"] as JArray ?? new JArray()).Select(step =>
                    ((string)step["status"] == "completed" ? "✓ " : (string)step["status"] == "in_progress" ? "› " : "· ") + (string)step["step"]));
            plain.AppendLine(plan.Text); Reflow();
        }

        private void Reflow(Control targetOnly = null)
        {
            if (updateDepth > 0) return;
            if (layingOut || IsDisposed) return;
            layingOut = true;
            flow.SuspendLayout();
            try
            {
                // Reserve scrollbar width consistently, preventing text-width oscillation.
                var width = Math.Max(30, flow.Width - flow.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 2);
                var partial = targetOnly != null && lastReflowWidth == width && targetOnly.Parent == flow && !targetOnly.IsDisposed;
                lastReflowWidth = width;
                if (partial)
                {
                    ReflowControl(targetOnly, width);
                }
                else
                {
                    foreach (Control card in flow.Controls) ReflowControl(card, width);
                }
            }
            finally { flow.ResumeLayout(true); layingOut = false; }
            navigation.RefreshEntries();
        }

        private static void ReflowControl(Control card, int width)
        {
            if (card.Width != width) card.Width = width;
            if (card is MessageCard message) message.Reflow();
            else if (card is ToolActivityRow tool) tool.Reflow();
            else if (card is ApprovalCard approval) approval.Reflow();
            else if (card is TaskResultsPanel results) results.Reflow();
            else if (card is TurnSummaryButton summary) summary.Height = summary.Font.Height + 14;
            else card.Height = TextRenderer.MeasureText(card.Text, card.Font,
                new Size(Math.Max(1, width - card.Padding.Horizontal), 10000), TextFormatFlags.WordBreak).Height + card.Padding.Vertical;
        }

        protected override void Dispose(bool disposing) { if (disposing) metricsHint.Dispose(); base.Dispose(disposing); }

        // This row belongs to the current reply. It is replaced by normal thinking
        // or replying and removed when the turn settles, never stored as a message.
        private sealed class TurnStatusLabel : Label
        {
            private bool compacting;
            internal bool Compacting { get => compacting; set { compacting = value; Padding = value ? new Padding(Math.Max(20, Font.Height + 5), 0, 0, 0) : Padding.Empty; Invalidate(); } }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (!compacting) return;
                var size = Math.Max(12, Font.Height - 2);
                var state = e.Graphics.Save();
                e.Graphics.TranslateTransform(1, 2); e.Graphics.ScaleTransform(size / 14f, size / 14f);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(ForeColor, 1f)) {
                    e.Graphics.DrawLines(pen, new[] { new PointF(3, 1), new PointF(1, 1), new PointF(1, 12), new PointF(3, 12) });
                    e.Graphics.DrawLines(pen, new[] { new PointF(10, 1), new PointF(12, 1), new PointF(12, 12), new PointF(10, 12) });
                    e.Graphics.DrawLine(pen, 5, 4, 9, 4); e.Graphics.DrawLine(pen, 5, 7, 9, 7); e.Graphics.DrawLine(pen, 5, 10, 8, 10);
                }
                e.Graphics.Restore(state);
            }
        }

        private sealed class MessageCard : UserControl
        {
            private readonly ReplyTextBox content;
            private readonly SelectionPopup selectionActions = new SelectionPopup { LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow, Padding = new Padding(3), AutoClose = true };
            internal event Action<string, bool> SelectionAction;
            internal event Action<string> LocateRequested;
            internal event Action PasteRequested;
            internal event Action EditRequested;
            private readonly HeaderIconButton edit = new HeaderIconButton("edit", "编辑并重新发送");
            private readonly HeaderIconButton copyMessage = new HeaderIconButton("copy", "复制消息");
            private readonly ToolTip editHint = new ToolTip();
            internal bool EditingEnabled { set { edit.Enabled = value; edit.Visible = user && value; } }
            private readonly bool user;
            private Rectangle bubble;
            private Font bold, mono, linkFont, boldLinkFont, monoLinkFont;
            private readonly List<ReplyMarkup.LinkSpan> linkSpans = new List<ReplyMarkup.LinkSpan>();
            private readonly StringBuilder source = new StringBuilder();
            internal bool IsUser => user;
            internal string SourceText => source.ToString();
            private int nativeHeight;
            private bool layoutDirty = true, formatting, measuring, finished;
            private int layoutWidth = -1;
            private Font layoutFont;
            internal event Action Changed;
            internal MessageCard(string name, Font font)
            {
                Font = font;
                user = name == "你" || name == "user";
                BackColor = SystemColors.Window;
                Padding = user ? new Padding(12, 8, 12, 8) : Padding.Empty;
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
                bold = new Font(font, FontStyle.Bold); mono = new Font(FontFamily.GenericMonospace, font.Size);
                linkFont = new Font(font, FontStyle.Underline);
                boldLinkFont = new Font(font, FontStyle.Bold | FontStyle.Underline);
                monoLinkFont = new Font(FontFamily.GenericMonospace, font.Size, FontStyle.Underline);
                content = new ReplyTextBox { BorderStyle = BorderStyle.None, ReadOnly = true, WordWrap = true, TabStop = false,
                    ScrollBars = RichTextBoxScrollBars.None, BackColor = user ? BubbleColor : BackColor, ForeColor = name == "错误" ? SystemColors.HotTrack : SystemColors.WindowText,
                    Font = font, DetectUrls = false, HideSelection = false, ShortcutsEnabled = true };
                content.PasteRequested += PasteText;
                content.MouseMove += (_, args) => {
                    var span = LinkSpanAt(args.Location);
                    content.Cursor = span != null ? Cursors.Hand : Cursors.IBeam;
                };
                content.MouseUp += (_, args) => {
                    if (args.Button != MouseButtons.Left) return;
                    if (content.SelectionLength > 0) { ShowSelectionActions(); return; }
                    var span = LinkSpanAt(args.Location);
                    if (span != null) ActivateLink(span.Target);
                };
                content.ContentsResized += (_, args) => {
                    if (nativeHeight == args.NewRectangle.Height) return;
                    nativeHeight = args.NewRectangle.Height; layoutDirty = true; if (!formatting && !measuring) Changed?.Invoke();
                };
                var menu = new ContextMenuStrip();
                var copy = (ToolStripMenuItem)menu.Items.Add(user ? "复制消息" : "复制回复", null, (_, args) => CopySelection(true));
                copy.ShortcutKeys = Keys.Control | Keys.C;
                menu.Items.Add("添加到对话", null, (_, args) => UseSelection(false));
                menu.Items.Add("在侧边聊天中提问", null, (_, args) => UseSelection(true));
                selectionActions.Items.Add(new ToolStripButton("添加到对话", null, (_, args) => UseSelection(false)) { DisplayStyle = ToolStripItemDisplayStyle.Text });
                selectionActions.Items.Add(new ToolStripButton("在侧边聊天中提问", null, (_, args) => UseSelection(true)) { DisplayStyle = ToolStripItemDisplayStyle.Text });
                content.KeyUp += (_, args) => { if (args.Shift && content.SelectionLength > 0) ShowSelectionActions(); };
                content.SelectionChanged += (_, args) => { if (content.SelectionLength == 0) selectionActions.Close(); };
                content.ContextMenuStrip = menu;
                Controls.Add(content);
                if (user) {
                    copyMessage.TabStop = true; copyMessage.ForeColor = SystemColors.GrayText; copyMessage.BackColor = BackColor;
                    editHint.SetToolTip(copyMessage, "复制整条消息");
                    copyMessage.Click += (_, args) => {
                        try { if (source.Length > 0) Clipboard.SetDataObject(source.ToString(), true, 5, 40); editHint.Show("已复制", copyMessage, 0, -24, 900); }
                        catch (ExternalException) { editHint.Show("剪贴板正忙，请重试", copyMessage, 0, -24, 1200); }
                    };
                    Controls.Add(copyMessage);
                    edit.TabStop = true; edit.ForeColor = SystemColors.GrayText; edit.BackColor = BackColor;
                    editHint.SetToolTip(edit, "编辑这条消息并重新发送；已执行的操作和记录会保留");
                    edit.Click += (_, args) => { editHint.Hide(copyMessage); if (edit.Enabled) EditRequested?.Invoke(); };
                    Controls.Add(edit);
                    menu.Items.Add("编辑并重新发送", null, (_, args) => { if (edit.Enabled) EditRequested?.Invoke(); });
                    menu.Opening += (_, args) => menu.Items[menu.Items.Count - 1].Enabled = edit.Enabled;
                }
                selectionActions.Shortcut = ClipboardShortcut;
            }
            private void CopySelection(bool wholeWhenEmpty) {
                var start = content.SelectionStart; var length = content.SelectionLength;
                if (length == 0 && !wholeWhenEmpty) return;
                try { if (length == 0) content.SelectAll(); content.Copy(); }
                catch (ExternalException) { System.Media.SystemSounds.Beep.Play(); }
                finally { if (length == 0) content.Select(start, length); }
            }
            private void PasteText() { PasteRequested?.Invoke(); }
            private bool ClipboardShortcut(Keys keys) {
                if (keys == (Keys.Control | Keys.C)) { CopySelection(false); selectionActions.Close(); content.Focus(); return true; }
                if (keys == (Keys.Control | Keys.V)) { selectionActions.Close(); PasteText(); return true; }
                if (keys == (Keys.Control | Keys.A)) { selectionActions.Close(); content.Focus(); content.SelectAll(); return true; }
                return false;
            }
            private void UseSelection(bool side)
            {
                var text = content.SelectedText; selectionActions.Close();
                if (!string.IsNullOrWhiteSpace(text)) SelectionAction?.Invoke(text, side);
            }
            private void ShowSelectionActions()
            {
                if (content.SelectionLength == 0) { selectionActions.Close(); return; }
                var point = content.GetPositionFromCharIndex(content.SelectionStart);
                selectionActions.Show(content, new Point(Math.Max(0, Math.Min(content.ClientSize.Width - 80, point.X)), Math.Max(0, point.Y - selectionActions.PreferredSize.Height - 5)));
            }
            internal void Append(string text) {
                layoutDirty = true; finished = false; nativeHeight = 0; source.Append(text);
                var preview = (text ?? "").Replace("\uFE0F", "").Replace("\uFE0E", "").Replace("\u2611", "✓ ").Replace("\u2705", "✓ ");
                formatting = true;
                try {
                    content.AppendText(preview);
                    if (user && content.IsHandleCreated) { content.Select(0, 0); content.ScrollToCaret(); }
                }
                finally { formatting = false; }
            }
            private ReplyMarkup.LinkSpan LinkSpanAt(Point pt)
            {
                if (linkSpans.Count == 0 || !content.IsHandleCreated || content.TextLength == 0) return null;
                var idx = content.GetCharIndexFromPosition(pt);
                ReplyMarkup.LinkSpan match = null;
                foreach (var span in linkSpans) {
                    if (idx >= span.Start && idx < span.Start + span.Length) { match = span; break; }
                }
                if (match == null) return null;
                var firstPt = content.GetPositionFromCharIndex(match.Start);
                var lastPt = content.GetPositionFromCharIndex(Math.Min(content.TextLength - 1, match.Start + match.Length - 1));
                if (pt.Y < firstPt.Y - 2 || pt.Y > lastPt.Y + Font.Height + 4) return null;
                if (Math.Abs(firstPt.Y - lastPt.Y) <= 4 && (pt.X < firstPt.X - 3 || pt.X > lastPt.X + Font.Height + 4)) return null;
                return match;
            }
            private void ActivateLink(string target)
            {
                if (string.IsNullOrWhiteSpace(target)) return;
                if (target.StartsWith("gis-locate://", StringComparison.OrdinalIgnoreCase)) {
                    var q = target.IndexOf('?');
                    var query = q >= 0 ? target.Substring(q) : "?" + target.Substring("gis-locate://".Length);
                    LocateRequested?.Invoke(query);
                    return;
                }
                if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http")) {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
            }
            internal void ReRender(string defaultLayer, bool colorful) { if (user || !finished) return; finished = false; Finish(defaultLayer, colorful); Reflow(); }
            internal void Finish(string defaultLayer = null, bool colorful = true)
            {
                if (user || finished) return;
                formatting = true;
                if (content.IsHandleCreated) SetRedraw(content.Handle, 0x000B, IntPtr.Zero, IntPtr.Zero);
                try {
                    var useColor = colorful && !SystemInformation.HighContrast;
                    var rendered = ReplyMarkup.Render(source.ToString(), defaultLayer, useColor);
                    linkSpans.Clear();
                    linkSpans.AddRange(rendered.Links);
                    content.Text = rendered.Text; content.SelectAll(); content.SelectionFont = Font; content.SelectionColor = content.ForeColor; content.SelectionBackColor = content.BackColor;
                    // 纯文本消息只有一个无样式片段时无需逐段设置字体，省掉大量富文本框格式化调用。
                    var plain = rendered.Runs.Count == 1 && rendered.Runs[0].Start == 0 && rendered.Runs[0].Length == rendered.Text.Length
                        && !rendered.Runs[0].Bold && !rendered.Runs[0].Code && !rendered.Runs[0].Link
                        && rendered.Runs[0].ForeColor.IsEmpty && rendered.Runs[0].BackColor.IsEmpty;
                    if (!plain) foreach (var run in rendered.Runs) {
                        content.Select(run.Start, run.Length);
                        content.SelectionFont = run.Link
                            ? (run.Code ? monoLinkFont : run.Bold ? boldLinkFont : linkFont)
                            : (run.Code ? mono : run.Bold ? bold : Font);
                        if (run.Link) content.SelectionColor = Color.FromArgb(0, 102, 204);
                        else if (!run.ForeColor.IsEmpty) content.SelectionColor = run.ForeColor;
                        if (!run.BackColor.IsEmpty) content.SelectionBackColor = run.BackColor;
                    }
                    content.Select(0, 0); finished = true;
                } finally { formatting = false; layoutDirty = true; if (content.IsHandleCreated) SetRedraw(content.Handle, 0x000B, new IntPtr(1), IntPtr.Zero); content.Invalidate(); }
            }
            internal void Reflow()
            {
                if (!layoutDirty && layoutWidth == Width && ReferenceEquals(layoutFont, Font)) return;
                if (measuring) return;
                measuring = true;
                try {
                if (layoutWidth != Width) nativeHeight = 0;
                var maxWidth = user ? Math.Max(40, (int)(Width * .86)) : Width;
                var flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;
                var measured = TextRenderer.MeasureText(content.Text.TrimEnd() + " ", Font,
                    new Size(Math.Max(10, maxWidth - Padding.Horizontal - 16), 100000), flags);
                var bubbleWidth = user ? Math.Min(maxWidth, Math.Max(48, measured.Width + Padding.Horizontal + 16)) : Width;
                var left = user ? Width - bubbleWidth : 0;
                // Caret coordinates include the editor's scroll offset after
                // AppendText, so reset scroll to top and re-measure at final width.
                content.SetBounds(left + Padding.Left, Padding.Top, Math.Max(1, bubbleWidth - Padding.Horizontal), Math.Max(Font.Height + 4, measured.Height + 6));
                if (nativeHeight > 0) content.Height = Math.Max(Font.Height + 8, nativeHeight + 4);
                if (content.IsHandleCreated && content.TextLength > 0) {
                    content.Select(0, 0);
                    content.ScrollToCaret();
                    var first = content.GetPositionFromCharIndex(0);
                    var last = content.GetPositionFromCharIndex(content.TextLength - 1);
                    content.Height = Math.Max(content.Height, last.Y - first.Y + Font.Height + 8);
                }
                var bubbleHeight = content.Bottom + Padding.Bottom;
                var actionHeight = user ? Math.Max(24, Font.Height + 7) : 0;
                Height = bubbleHeight + actionHeight;
                if (user) {
                    edit.SetBounds(Math.Max(0, Width - actionHeight), bubbleHeight, actionHeight, actionHeight);
                    copyMessage.SetBounds(Math.Max(0, edit.Left - actionHeight - 4), bubbleHeight, actionHeight, actionHeight);
                }
                bubble = new Rectangle(left, 0, bubbleWidth, bubbleHeight);
                layoutWidth = Width; layoutFont = Font; layoutDirty = false;
                Invalidate();
                } finally { measuring = false; }
            }
            private static Color BubbleColor => SystemInformation.HighContrast ? SystemColors.Control :
                Color.FromArgb((SystemColors.Window.R * 2 + SystemColors.Control.R) / 3,
                    (SystemColors.Window.G * 2 + SystemColors.Control.G) / 3, (SystemColors.Window.B * 2 + SystemColors.Control.B) / 3);
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e); if (!user || bubble.Width < 1 || bubble.Height < 1) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var bounds = new RectangleF(bubble.X + .5f, .5f, bubble.Width - 1, bubble.Height - 1);
                var d = Math.Min(20, Math.Min(bounds.Width, bounds.Height));
                using (var path = new GraphicsPath()) using (var brush = new SolidBrush(BubbleColor)) {
                    path.AddArc(bounds.X, bounds.Y, d, d, 180, 90); path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
                    path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90); path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90); path.CloseFigure();
                    e.Graphics.FillPath(brush, path);
                    if (SystemInformation.HighContrast) e.Graphics.DrawPath(SystemPens.WindowText, path);
                }
            }
            protected override void Dispose(bool disposing) { if (disposing) { selectionActions.Dispose(); editHint.Dispose(); copyMessage.Dispose(); edit.Dispose(); content.ContextMenuStrip?.Dispose(); bold?.Dispose(); mono?.Dispose(); linkFont?.Dispose(); boldLinkFont?.Dispose(); monoLinkFont?.Dispose(); } base.Dispose(disposing); }
        }

        private sealed class SelectionPopup : ToolStripDropDown
        {
            internal Func<Keys, bool> Shortcut;
            protected override bool ProcessCmdKey(ref Message message, Keys keys) => Shortcut?.Invoke(keys) == true || base.ProcessCmdKey(ref message, keys);
        }

        private sealed class ReplyTextBox : RichTextBox
        {
            internal event Action PasteRequested;
            protected override bool ProcessCmdKey(ref Message message, Keys keys) { if (keys == (Keys.Control | Keys.V)) { PasteRequested?.Invoke(); return true; } return base.ProcessCmdKey(ref message, keys); }
            [DllImport("user32.dll")] private static extern bool HideCaret(IntPtr window);
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); HideCaret(Handle); }
            protected override void OnSelectionChanged(EventArgs e) { base.OnSelectionChanged(e); if (Focused) HideCaret(Handle); }
        }

        private sealed class ApprovalCard : UserControl
        {
            private readonly Label info;
            private readonly TextBox parameters;
            private readonly FlowLayoutPanel buttons;
            private readonly Button allow, deny;
            private bool answered;
            private bool expired;
            internal event Action Changed;
            internal string ApprovalId { get; }
            internal ApprovalCard(JObject value, Font font, Func<bool, Task> respond)
            {
                ApprovalId = (string)value["approvalId"];
                Font = font; BackColor = SystemColors.Control; Padding = new Padding(9); Margin = new Padding(0, 5, 0, 9);
                var reasonText = (string)value["reason"] ?? "";
                var highRisk = reasonText.Contains("高危") || reasonText.Contains("覆盖") || reasonText.Contains("删除") || reasonText.Contains("还原");
                info = new Label { Text = (highRisk ? "⚠ 高危操作确认" : "需要你的批准") + Environment.NewLine + reasonText + Environment.NewLine + "操作：" + ((string)value["displayName"] ?? (string)value["name"]), AutoSize = false, ForeColor = highRisk ? Color.Firebrick : SystemColors.WindowText };
                parameters = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = SystemColors.Window,
                    Text = string.Join(Environment.NewLine, ((value["arguments"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>()).Select(p => ParameterLabel(p.Name) + "：" + p.Value)) };
                buttons = new FlowLayoutPanel { WrapContents = true };
                allow = new Button { Text = "允许一次", AutoSize = true }; deny = new Button { Text = "拒绝", AutoSize = true };
                allow.Click += async (_, e) => await Answer(true, respond); deny.Click += async (_, e) => await Answer(false, respond);
                buttons.Controls.Add(allow); buttons.Controls.Add(deny); Controls.Add(info); Controls.Add(parameters); Controls.Add(buttons);
            }
            private static string ParameterLabel(string key) { switch (key) { case "output": return "输出位置"; case "source": return "输入数据"; case "path": return "文件或脚本"; case "tool": return "工具"; case "parameters": return "工具参数"; case "args": return "脚本参数"; case "overwrite": return "覆盖现有结果"; case "targetWkid": return "目标坐标系"; default: return key; } }
            private async Task Answer(bool allowed, Func<bool, Task> respond)
            {
                if (answered) return; answered = true; allow.Enabled = deny.Enabled = false;
                info.Text = "正在提交你的决定…"; Changed?.Invoke();
                try { await respond(allowed); info.Text = allowed ? "已允许此次操作" : "已拒绝此次操作"; }
                catch (Exception error) {
                    if (expired) info.Text = "本次批准请求已结束";
                    else { answered = false; allow.Enabled = deny.Enabled = true; info.Text = "决定未提交，可重试：" + error.Message; }
                }
                Changed?.Invoke();
            }
            internal void CancelIfPending() { expired = true; if (answered) return; answered = true; allow.Enabled = deny.Enabled = false; info.Text = "此批准请求已结束"; }
            internal void Resolve(bool allowed, bool cancelled, bool modeChanged)
            {
                answered = true; allow.Enabled = deny.Enabled = false;
                info.Text = cancelled ? "此批准请求已取消" : allowed ? (modeChanged ? "已切换为完全访问，允许此次操作" : "已允许此次操作") : "已拒绝此次操作";
                Changed?.Invoke();
            }
            internal void Reflow()
            {
                var width = Math.Max(30, Width - 18);
                var size = TextRenderer.MeasureText(info.Text, Font, new Size(width, 10000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                info.SetBounds(9, 9, width, size.Height + 7);
                var parameterSize = TextRenderer.MeasureText(parameters.Text, Font, new Size(Math.Max(20, width - 20), 10000), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
                parameters.SetBounds(9, info.Bottom + 4, width, Math.Max(Font.Height + 8, Math.Min(Font.Height * 6 + 8, parameterSize.Height + 10)));
                buttons.SetBounds(5, parameters.Bottom + 7, width + 4, Math.Max(allow.GetPreferredSize(Size.Empty).Height, deny.GetPreferredSize(Size.Empty).Height) + 8); Height = buttons.Bottom + 5;
            }
        }

        private sealed class ToolActivityRow : UserControl
        {
            private readonly Label heading;
            private readonly FlowLayoutPanel outputs;
            internal string ToolName;
            internal JObject Arguments;
            internal bool SuppressOutputs;
            private string phase = "准备调用";
            private bool colorful = true;
            internal bool Colorful { get => colorful; set { colorful = value; Invalidate(); } }
            internal string Caption { get; }
            internal string State => phase;
            private readonly string target;
            internal event Action<string> AddOutputToMap;
            internal ToolActivityRow(string caption, JObject arguments, Font font, bool colorful = true)
            {
                Font = font; Caption = caption; this.colorful = colorful; BackColor = SystemColors.Window;
                foreach (var key in new[] { "command", "path", "output", "query", "url", "tool" }) {
                    if (arguments?[key]?.Type != JTokenType.String) continue;
                    var value = (string)arguments[key];
                    if (key == "path" || key == "output") value = Path.GetFileName(value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    target = Regex.Replace(value ?? "", @"\s+", " ").Trim();
                    if (target.Length > 500) target = target.Substring(0, 499) + "…";
                    break;
                }
                heading = new Label { TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true,
                    ForeColor = SystemColors.GrayText, UseMnemonic = false };
                outputs = new FlowLayoutPanel { WrapContents = true, Visible = false, AutoScroll = true, BackColor = SystemColors.Window };
                Controls.Add(heading); Controls.Add(outputs); SetStatus(phase);
            }
            internal void SetStatus(string status) { phase = status; var display = status == "执行中" ? "正在运行" : status == "准备调用" ? "准备运行" : status;
                heading.Text = (status == "已完成" ? "" : display + " · ") + Caption + (string.IsNullOrEmpty(target) ? "" : " · " + target); AccessibleName = heading.Text; Invalidate(); }
            internal void Complete(bool failed, JToken result)
            {
                SetStatus(failed ? (phase == "已拒绝" || phase == "已取消" ? phase : "未完成") : "已完成");
                var data = result as JObject;
                var checks = data?["outputs"] as JArray;
                var validation = data?["validation"] as JObject ?? checks?.OfType<JObject>().Select(item => item["validation"] as JObject).FirstOrDefault(item => item != null);
                var validationStatus = (string)data?["completionStatus"] ?? (string)data?["validationStatus"] ?? (string)validation?["status"] ?? (string)data?["status"];
                if (!failed) {
                    if (validationStatus == "failed") SetStatus("结果验证未通过");
                    else if (validationStatus == "review_required" || validationStatus == "unsupported") SetStatus("已执行，待核对");
                    else if (validationStatus == "partial") SetStatus("部分完成");
                    else if (validationStatus == "incomplete") SetStatus("尚未完成");
                    else if (validationStatus == "verified") SetStatus("已验收");
                    else if (validationStatus == "outputs_verified") SetStatus("输出已核对，任务待验收");
                    else if (validationStatus == "passed") {
                        var bands = validation?["details"]?["bands"] as JArray;
                        var first = bands?.First;
                        SetStatus(first == null || first["validPixels"] == null || first["invalidPixels"] == null ? "已核验" : "已核验 · " + (bands.Count > 1 ? "波段1 " : "") + "有效" + first["validPixels"] + "／无效" + first["invalidPixels"]);
                    }
                }
                if (!failed && (bool?)data?["isDirectory"] == true && (bool?)data?["created"] == false) SetStatus("目录已存在");
                if (SuppressOutputs) return;
                var paths = (result as JObject)?["outputs"] as JArray;
                if (paths == null) return;
                foreach (var path in paths.Select(item => (string)item["value"]).Where(path => !string.IsNullOrEmpty(path) && File.Exists(path)).Distinct())
                {
                    var file = path;
                    var locate = new Button { Text = "定位 " + Path.GetFileName(path), AutoSize = true, MaximumSize = new Size(260, 45), AutoEllipsis = true };
                    locate.Click += (_, args) => Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = false, CreateNoWindow = true });
                    var add = new Button { Text = "加到地图", AutoSize = true };
                    add.Click += (_, args) => AddOutputToMap?.Invoke(file);
                    outputs.Controls.Add(locate); outputs.Controls.Add(add);
                }
                outputs.Visible = !SuppressOutputs && outputs.Controls.Count > 0;
            }
            internal void Reflow()
            {
                heading.SetBounds(22, 0, Math.Max(1, Width - 22), Font.Height + 10);
                var top = heading.Bottom;
                if (outputs.Visible)
                {
                    outputs.SetBounds(6, top + 5, Math.Max(10, Width - 12), Font.Height * 5 + 16);
                    foreach (Control button in outputs.Controls) button.MaximumSize = new Size(Math.Max(50, outputs.Width - 8), Font.Height * 2 + 10);
                    outputs.PerformLayout();
                    outputs.Height = outputs.Controls.Cast<Control>().Max(button => button.Bottom + button.Margin.Bottom) + 3;
                    Height = outputs.Bottom + 5;
                }
                else Height = top + 4;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var top = Math.Max(1, (heading.Height - 13) / 2f);
                var accent = SystemColors.GrayText;
                if (colorful && !SystemInformation.HighContrast) {
                    if (phase.Contains("失败") || phase.Contains("未完成") || phase.Contains("未通过") || phase.Contains("拒绝") || phase.Contains("取消") || phase.Contains("中断")) accent = Color.FromArgb(220, 38, 38);
                    else if (phase.Contains("完成") || phase.Contains("验收") || phase.Contains("核验") || phase.Contains("已存在")) accent = Color.FromArgb(5, 150, 105);
                    else if (phase.Contains("核对") || phase.Contains("部分") || phase.Contains("尚未") || phase.Contains("等待")) accent = Color.FromArgb(217, 119, 6);
                    else accent = Color.FromArgb(37, 99, 235);
                }
                using (var pen = new Pen(accent, 1.3f)) {
                    e.Graphics.DrawRectangle(pen, 2, top, 12, 12);
                    e.Graphics.DrawLines(pen, new[] { new PointF(5, top + 3), new PointF(7, top + 5), new PointF(5, top + 7) });
                    e.Graphics.DrawLine(pen, 8, top + 8, 11, top + 8);
                }
            }
        }
    }
}
