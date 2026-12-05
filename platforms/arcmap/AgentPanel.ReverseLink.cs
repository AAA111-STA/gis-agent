using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private readonly FlowLayoutPanel mapContextBar = new FlowLayoutPanel
        {
            WrapContents = false,
            AutoScroll = false,
            Margin = Padding.Empty,
            Padding = new Padding(0, 1, 0, 1),
            Visible = false,
        };
        private JObject liveMapContext;
        private string lastLiveMapSignature;

        private int MapContextHeight => liveMapContext == null ? 0 : Math.Max(26, Font.Height + 10);

        private void UpdateLiveMapContext(JObject ctx)
        {
            var has = ctx != null && ((bool?)ctx["hasLayer"] == true || (int?)ctx["selectionCount"] > 0);
            var sig = has ? ((string)ctx["signature"] ?? "") : "";
            if (string.Equals(sig, lastLiveMapSignature, StringComparison.Ordinal)) return;
            lastLiveMapSignature = sig;
            liveMapContext = has ? (JObject)ctx.DeepClone() : null;

            foreach (Control c in mapContextBar.Controls.Cast<Control>().ToArray()) c.Dispose();
            mapContextBar.Controls.Clear();

            if (liveMapContext == null)
            {
                mapContextBar.Visible = false;
                PositionWelcome();
                return;
            }

            var layerName = (string)liveMapContext["layerName"] ?? "";
            var source = (string)liveMapContext["source"];
            var selCount = (int?)liveMapContext["selectionCount"] ?? 0;
            var oidField = (string)liveMapContext["oidField"] ?? "FID";
            var oids = (liveMapContext["selectionOids"] as JArray)?.Values<int>().ToList() ?? new System.Collections.Generic.List<int>();
            var geomType = (string)liveMapContext["geometryType"] ?? "";
            var layerType = (string)liveMapContext["layerType"] ?? "";

            var oidPreview = oids.Count > 0 ? oidField + " " + string.Join(", ", oids.Take(3)) + (oids.Count > 3 ? "…" : "") : "";
            var pillCaption = selCount > 0
                ? "已选 " + layerName + " · " + selCount + "个要素" + (oidPreview.Length > 0 ? " (" + oidPreview + ")" : "")
                : "地图图层：" + layerName + (layerType == "raster" ? " (栅格)" : !string.IsNullOrEmpty(geomType) ? " (" + geomType + ")" : "");

            var pillBtn = new Button
            {
                Text = pillCaption,
                AutoSize = true,
                AutoEllipsis = true,
                FlatStyle = FlatStyle.Flat,
                MaximumSize = new Size(Math.Max(110, composer.ClientSize.Width - 135), Font.Height + 8),
                Margin = new Padding(0, 0, 4, 0),
                Padding = new Padding(5, 1, 5, 1),
                BackColor = SystemInformation.HighContrast ? SystemColors.ControlLightLight : Color.FromArgb(248, 250, 252),
                ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(51, 65, 85),
            };
            pillBtn.FlatAppearance.BorderColor = SystemInformation.HighContrast ? SystemColors.ControlLight : Color.FromArgb(203, 213, 225);
            hints.SetToolTip(pillBtn, (string.IsNullOrEmpty(source) ? layerName : source) + Environment.NewLine + "点击将该图层/选区带入输入框");
            pillBtn.Click += (_, __) => ImportCurrentMapLayerOrSelection(true);
            mapContextBar.Controls.Add(pillBtn);

            if (selCount > 0)
            {
                var askBtn = MakeMapQuickButton("带入选区提问", () => ImportCurrentMapLayerOrSelection(true), "sky");
                var statBtn = MakeMapQuickButton("统计所选", async () =>
                {
                    if (busy) return;
                    AttachLiveLayerIfPresent(source, layerName);
                    var oidText = oids.Count > 0 ? "（" + oidField + "：" + string.Join(", ", oids.Take(20)) + (oids.Count > 20 ? " 等共 " + selCount + " 个" : "") + "）" : "（共 " + selCount + " 个选中要素）";
                    await SendPreparedPrompt("请对当前图层「" + layerName + "」中选中的要素" + oidText + "进行属性与空间统计分析，并在统计图表窗口展示。");
                }, "violet");
                mapContextBar.Controls.Add(askBtn);
                mapContextBar.Controls.Add(statBtn);
            }
            else
            {
                var refBtn = MakeMapQuickButton("引用图层", () =>
                {
                    AttachLiveLayerIfPresent(source, layerName);
                    input.Focus();
                }, "sky");
                var statBtn = MakeMapQuickButton("统计此层", async () =>
                {
                    if (busy) return;
                    AttachLiveLayerIfPresent(source, layerName);
                    await SendPreparedPrompt("请对当前图层「" + layerName + "」进行统计分析并打开统计图表窗口。");
                }, "violet");
                mapContextBar.Controls.Add(refBtn);
                mapContextBar.Controls.Add(statBtn);
            }

            mapContextBar.Visible = true;
            PositionWelcome();

            if (analyticsWindow != null && !analyticsWindow.IsDisposed && analyticsWindow.Visible)
            {
                analyticsWindow.HighlightSelection(layerName, new JArray(oids));
            }
        }

        private void RefreshLiveMapContextVisuals()
        {
            if (liveMapContext == null) return;
            var snapshot = (JObject)liveMapContext.DeepClone();
            lastLiveMapSignature = null;
            UpdateLiveMapContext(snapshot);
        }

        private Button MakeMapQuickButton(string caption, Action onClick, string tone = "default")
        {
            var btn = new Button
            {
                Text = caption,
                AutoSize = true,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(0, 0, 3, 0),
                Padding = new Padding(4, 1, 4, 1),
                BackColor = SystemColors.Window,
                ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(51, 65, 85),
            };
            btn.FlatAppearance.BorderColor = SystemInformation.HighContrast ? SystemColors.ControlLight : Color.FromArgb(203, 213, 225);
            btn.Click += (_, __) => onClick();
            return btn;
        }

        private void AttachLiveLayerIfPresent(string source, string layerName)
        {
            if (!string.IsNullOrWhiteSpace(source) && !attachments.Contains(source, StringComparer.OrdinalIgnoreCase))
            {
                attachments.Add(source);
                RefreshContextLabel();
            }
            else if (!string.IsNullOrWhiteSpace(layerName) &&
                     !contextReferences.OfType<JObject>().Any(r => string.Equals((string)r["name"], layerName, StringComparison.OrdinalIgnoreCase)))
            {
                contextReferences.Add(new JObject { ["name"] = layerName, ["kind"] = "layer", ["path"] = source ?? layerName });
                RefreshContextLabel();
            }
        }

        internal void ImportCurrentMapLayerOrSelection(bool focusInput = true)
        {
            var ctx = gis?.LiveMapContextSnapshot() ?? liveMapContext;
            if (ctx == null || (bool?)ctx["hasLayer"] != true)
            {
                status.Text = "当前 ArcMap 中没有选中任何图层或要素";
                return;
            }
            var layerName = (string)ctx["layerName"] ?? "";
            var source = (string)ctx["source"];
            var selCount = (int?)ctx["selectionCount"] ?? 0;
            var oidField = (string)ctx["oidField"] ?? "FID";
            var oids = (ctx["selectionOids"] as JArray)?.Values<int>().ToList() ?? new System.Collections.Generic.List<int>();

            AttachLiveLayerIfPresent(source, layerName);

            var prefix = selCount > 0
                ? "针对图层「" + layerName + "」选中的 " + selCount + " 个要素" + (oids.Count > 0 ? "（" + oidField + " " + string.Join(", ", oids.Take(10)) + (oids.Count > 10 ? "…" : "") + "）" : "") + "："
                : "针对图层「" + layerName + "」：";

            if (string.IsNullOrWhiteSpace(input.Text) || input.Text.StartsWith("针对图层「", StringComparison.Ordinal))
                input.Text = prefix;
            else
                input.Text = prefix + Environment.NewLine + input.Text;

            input.SelectionStart = input.Text.Length;
            input.SelectionLength = 0;
            if (focusInput) input.Focus();
            UpdatePlaceholder();
        }

        private async System.Threading.Tasks.Task SendPreparedPrompt(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (busy) { status.Text = "任务运行中，完成或停止后再使用地图快捷操作。"; return; }
            input.Text = text;
            UpdatePlaceholder();
            await SendOrStop();
        }
    }
}
