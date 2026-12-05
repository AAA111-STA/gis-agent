using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ConversationView
    {
        private TurnPresentation activeTurn;
        internal bool HasActiveTurn => activeTurn != null;
        internal string WorkspaceRoot { get; set; }
        private sealed class TurnPresentation
        {
            internal Stopwatch Clock;
            internal string StartedUtc;
            internal string DefaultLocateLayer;
            internal readonly List<Control> Items = new List<Control>();
            internal readonly JArray Results = new JArray();

            internal void ObserveLayerContext(string toolName, JObject args, JObject result)
            {
                if (result == null) return;
                if (toolName == "gis_locate_feature" && !string.IsNullOrWhiteSpace((string)result["layer"]))
                {
                    DefaultLocateLayer = (string)result["layer"];
                    return;
                }
                if (toolName == "gis_prepare_inputs")
                {
                    foreach (var inp in (result["inputs"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        var layerName = (string)inp["mapLayer"]?["name"] ?? (string)inp["source"];
                        var isFeature = !string.IsNullOrEmpty((string)inp["dataset"]?["geometryType"]) ||
                            (((string)inp["dataset"]?["type"] ?? "").IndexOf("Feature", StringComparison.OrdinalIgnoreCase) >= 0);
                        if (isFeature && !string.IsNullOrWhiteSpace(layerName)) { DefaultLocateLayer = layerName; return; }
                    }
                    var first = (result["inputs"] as JArray)?.OfType<JObject>().FirstOrDefault();
                    var fallback = (string)first?["mapLayer"]?["name"] ?? (string)first?["source"];
                    if (!string.IsNullOrWhiteSpace(fallback)) DefaultLocateLayer = fallback;
                    return;
                }
                if (toolName == "gis_add_to_map")
                {
                    var name = (string)result["name"] ?? (string)result["source"];
                    if (!string.IsNullOrWhiteSpace(name)) DefaultLocateLayer = name;
                    return;
                }
                if (toolName == "gis_preview_table" || toolName == "gis_inspect_dataset")
                {
                    var src = (string)result["source"] ?? (string)args?["path"];
                    if (!string.IsNullOrWhiteSpace(src)) DefaultLocateLayer = src;
                    return;
                }
                if (toolName == "gis_health_check")
                {
                    foreach (var ds in (result["datasets"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        if (((string)ds["type"] ?? "").IndexOf("Feature", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            !string.IsNullOrWhiteSpace((string)ds["geometryType"]))
                        {
                            DefaultLocateLayer = (string)ds["name"] ?? (string)ds["source"];
                            return;
                        }
                    }
                    return;
                }
                if (toolName == "gis_analytics")
                {
                    var name = (string)args?["layerName"] ?? (string)args?["source"];
                    if (!string.IsNullOrWhiteSpace(name)) DefaultLocateLayer = name;
                    return;
                }
                if (toolName == "gis_project_context")
                {
                    var sel = (string)result["selectedLayer"];
                    if (!string.IsNullOrWhiteSpace(sel)) DefaultLocateLayer = sel;
                    return;
                }
                var outVal = (result["outputs"] as JArray)?.OfType<JObject>().Select(o => (string)o["value"]).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                if (!string.IsNullOrWhiteSpace(outVal)) DefaultLocateLayer = outVal;
            }
        }
        private void StartTurnPresentation(bool restoring)
        {
            if (activeTurn != null) FinishTurn();
            activeTurn = new TurnPresentation { Clock = restoring ? null : Stopwatch.StartNew(), StartedUtc = restoring ? null : DateTime.UtcNow.ToString("O") };
        }
        private JObject FinishTurnPresentation(JObject timing)
        {
            var turn = activeTurn; if (turn == null) return null; activeTurn = null;
            turn.Clock?.Stop();
            var record = timing == null ? new JObject() : (JObject)timing.DeepClone();
            if (record["durationMs"] == null && turn.Clock != null) { record["durationMs"] = turn.Clock.ElapsedMilliseconds; record["startedUtc"] = turn.StartedUtc; record["endedUtc"] = DateTime.UtcNow.ToString("O"); }
            var items = turn.Items.Where(item => !item.IsDisposed && item.Parent == flow).ToArray();
            var duration = (long?)record["durationMs"];
            if ((bool?)record["success"] == false || (bool?)record["aborted"] == true) foreach (var tool in items.OfType<ToolActivityRow>().Where(tool => new[] { "准备调用", "执行中", "正在执行", "等待批准", "已批准" }.Contains(tool.State))) tool.SetStatus((bool?)record["aborted"] == true ? "已取消" : "已中断");
            if (items.Length == 0) { if (duration.HasValue) flow.Controls.Add(new TurnSummaryButton(duration, false, (bool?)record["success"] == false, (bool?)record["aborted"] == true) { Font = Font, Margin = new Padding(0, 7, 0, 8), Tag = "turn-summary" }); return record; }
            var lastTool = items.OfType<ToolActivityRow>().LastOrDefault();
            var final = items.OfType<MessageCard>().LastOrDefault(item => !item.IsUser && (lastTool == null || flow.Controls.GetChildIndex(item) > flow.Controls.GetChildIndex(lastTool)));
            var process = items.Where(item => item != final && !(item is MessageCard user && user.IsUser)).ToArray();
            if (duration.HasValue || process.Length > 0)
            {
                var summary = new TurnSummaryButton(duration, process.Length > 0, (bool?)record["success"] == false, (bool?)record["aborted"] == true) { Font = Font, Margin = new Padding(0, 7, 0, 8), Tag = "turn-summary" };
                var first = flow.Controls.GetChildIndex(items[0]); flow.Controls.Add(summary); flow.Controls.SetChildIndex(summary, first);
                foreach (var item in process) item.Visible = false;
                summary.Click += (_, e) => { if (!summary.HasProcess) return; summary.Expanded = !summary.Expanded; foreach (var item in process) if (!item.IsDisposed) item.Visible = summary.Expanded; Reflow(); summary.Invalidate(); };
            }
            var resultItems = TaskResultsPanel.Collect(turn.Results, WorkspaceRoot);
            if (resultItems.Count > 0)
            {
                var results = new TaskResultsPanel(resultItems, path => AddOutputToMap?.Invoke(path), path => OpenAnalyticsRequested?.Invoke(path), backupId => RollbackRequested?.Invoke(backupId), payload => LocatePayloadRequested?.Invoke(payload), colorfulWidgets, layer => RepairGeometryRequested?.Invoke(layer), msg => UnifyCrsRequested?.Invoke(msg)) { Font = Font, Margin = new Padding(0, 7, 0, 12) };
                results.Changed += () => Reflow();
                var index = final == null ? flow.Controls.GetChildIndex(items.Last()) + 1 : flow.Controls.GetChildIndex(final) + 1;
                flow.Controls.Add(results); flow.Controls.SetChildIndex(results, Math.Min(index, flow.Controls.Count - 1));
            }
            return record;
        }
        internal sealed class TurnSummaryButton : Button
        {
            internal bool Expanded;
            internal bool HasProcess { get; }
            internal TurnSummaryButton(long? milliseconds, bool process, bool failed, bool stopped)
            {
                HasProcess = process; FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; BackColor = SystemColors.Window; ForeColor = SystemColors.GrayText;
                Text = milliseconds.HasValue ? "用时 " + DurationText(milliseconds.Value) : "执行过程";
                if (stopped) Text += " · 已停止"; else if (failed) Text += " · 未完成";
                AccessibleName = Text; AccessibleDescription = process ? "点击展开或收起本轮真实执行过程" : "本轮实际用时"; TabStop = process; Cursor = process ? Cursors.Hand : Cursors.Default;
            }
            private static string DurationText(long milliseconds)
            {
                var seconds = Math.Max(0, milliseconds) / 1000; if (seconds == 0) return "少于1秒";
                if (seconds < 60) return seconds + "秒"; if (seconds < 3600) return seconds / 60 + "分" + seconds % 60 + "秒";
                return seconds / 3600 + "小时" + seconds % 3600 / 60 + "分" + seconds % 60 + "秒";
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(BackColor);
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, 0, Math.Max(1, Width - 18), Height), ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                if (!HasProcess) return; var x = Math.Min(Width - 12, TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width + 8); var y = Height / 2;
                using (var pen = new Pen(ForeColor, 1)) e.Graphics.DrawLines(pen, Expanded ? new[] { new Point(x - 2, y - 2), new Point(x + 1, y + 1), new Point(x + 4, y - 2) } : new[] { new Point(x, y - 3), new Point(x + 3, y), new Point(x, y + 3) });
            }
        }
    }
}
