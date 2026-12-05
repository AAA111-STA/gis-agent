using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class TaskPresentationChecks
    {
        private sealed class Surface : Form { protected override bool ShowWithoutActivation => true; }
        private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
        private static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
        private static void Capture(Control view, string path) { Application.DoEvents(); using (var image = new Bitmap(view.Width, view.Height)) { view.DrawToBitmap(image, view.ClientRectangle); image.Save(path); } }
        internal static JObject Run(string folder)
        {
            var cases = new JArray(); var root = Path.Combine(folder, "results"); Directory.CreateDirectory(root); var file = Path.Combine(root, "城市热环境分析记录.md"); File.WriteAllText(file, "actual local result fixture\n");
            foreach (var scale in new[] { 1f, 1.25f, 1.5f }) foreach (var width in new[] { 260, 355, 740 })
            using (var form = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(width, 907), ShowInTaskbar = false })
            using (var view = new ConversationView { Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10 * scale), WorkspaceRoot = root })
            {
                form.Controls.Add(view); form.Show(); view.BeginMessage("你"); view.AppendText("请整理项目文件并检查资料来源。"); view.BeginTurn();
                view.BeginMessage("GIS Agent"); view.AppendText("我先查看项目文件，再检查实际来源。");
                view.StartTool("read", "查看目录", new JObject { ["path"] = root }, "ls"); view.SetToolStatus("read", "执行中");
                var flow = Field<FlowLayoutPanel>(view, "flow"); var progress = flow.Controls.Cast<Control>().First(control => control.GetType().Name == "MessageCard" && control != flow.Controls[0]);
                var tool = flow.Controls.Cast<Control>().Last(control => control.GetType().Name == "ToolActivityRow"); Require(progress.Visible && tool.Visible, "Progress text and actual tool row are not interleaved while running.");
                Capture(view, Path.Combine(folder, "running-" + width + "-font" + (int)(scale * 100) + ".png"));
                view.FinishTool("read", false, new JObject()); view.BeginMessage("GIS Agent"); view.AppendText("文件已找到，接下来补充记录并读取来源。");
                view.StartTool("edit", "编辑文件", new JObject { ["path"] = file }, "edit"); view.FinishTool("edit", false, new JObject { ["diff"] = "-1 old\n+1 actual local result fixture" });
                view.StartTool("search", "在线搜索", new JObject { ["query"] = "GIS reference" }, "web_search");
                view.FinishTool("search", false, new JObject { ["results"] = new JArray(Enumerable.Range(1, 5).Select(index => new JObject { ["title"] = "来源标题 " + index, ["url"] = "https://example.org/source/" + index })) });
                view.StartTool("fetch", "读取来源", new JObject { ["url"] = "https://example.org/source/1" }, "web_fetch"); view.FinishTool("fetch", false, new JObject { ["text"] = "actual fixture source text", ["title"] = "已读取的来源" });
                view.BeginMessage("GIS Agent"); view.AppendText("项目记录已整理。下方列出实际文件和本次检索来源，已读取的来源有单独标记。");
                var final = flow.Controls.Cast<Control>().Last(control => control.GetType().Name == "MessageCard");
                var timing = view.FinishTurn(new JObject { ["durationMs"] = 64000L, ["success"] = true }); Application.DoEvents();
                var summary = flow.Controls.OfType<ConversationView.TurnSummaryButton>().Single(); var results = flow.Controls.OfType<TaskResultsPanel>().Single();
                Require(summary.Text == "用时 1分4秒" && summary.HasProcess && !summary.Expanded, "Elapsed process group is missing or not initially collapsed.");
                Require(!progress.Visible && !tool.Visible && final.Visible && results.Visible, "Collapsing process hid the final answer or actual results.");
                Require(results.ResultCount == 6 && timing["durationMs"].Value<long>() == 64000, "Actual files/sources were duplicated or duration changed.");
                Require(!Descendants(view).OfType<Label>().Any(label => label.Visible && label.Text == "已完成"), "A standalone completed label remains visible.");
                CheckBounds(results); var suffix = width + "-font" + (int)(scale * 100); Capture(view, Path.Combine(folder, "done-" + suffix + ".png"));
                summary.PerformClick(); Application.DoEvents(); Require(progress.Visible && tool.Visible && final.Visible && results.Visible, "Expanding process did not preserve original order and final results."); Capture(view, Path.Combine(folder, "expanded-" + suffix + ".png"));
                summary.PerformClick(); Application.DoEvents(); Require(!progress.Visible && final.Visible, "Collapsing a second time failed.");
                var more = results.Controls.OfType<Button>().Single(); more.PerformClick(); Application.DoEvents(); CheckBounds(results); Require(results.Height > 100, "Actual extra results did not expand.");
                view.Clear(); view.BeginMessage("你"); view.AppendText("你好"); view.BeginTurn(); view.BeginMessage("GIS Agent"); view.AppendText("你好！有什么需要我帮忙？"); var measured = view.FinishTurn(); Application.DoEvents();
                Require((long?)measured["durationMs"] >= 0 && !flow.Controls.OfType<ConversationView.TurnSummaryButton>().Single().HasProcess && !flow.Controls.OfType<TaskResultsPanel>().Any(), "A simple answer received a fabricated workflow or results card."); Capture(view, Path.Combine(folder, "chat-" + suffix + ".png"));
                view.Clear(); view.BeginMessage("你"); view.AppendText("历史问题"); view.BeginTurn(true); view.StartTool("old", "查看文件", new JObject(), "read"); view.FinishTool("old", false, new JObject()); view.BeginMessage("GIS Agent"); view.AppendText("历史答复"); view.FinishTurn();
                Require(flow.Controls.OfType<ConversationView.TurnSummaryButton>().Single().Text == "执行过程", "Legacy history fabricated an elapsed duration.");
                view.Clear(); view.BeginTurn(); view.StartTool("bad", "处理数据", new JObject(), "gis_execute_tool"); view.FinishTool("bad", true, new JObject { ["error"] = "fixture failure" }); view.BeginMessage("GIS Agent"); view.AppendText("本次处理未能完成，原因是测试错误。"); view.FinishTurn(new JObject { ["durationMs"] = 1500, ["success"] = false });
                Require(flow.Controls.OfType<ConversationView.TurnSummaryButton>().Single().Text.Contains("未完成"), "A failed run is shown as a successful completion.");
                view.Clear(); view.BeginTurn(); view.StartTool("cancel", "读取数据", new JObject(), "read"); view.SetToolStatus("cancel", "正在执行"); view.FinishTurn(new JObject { ["durationMs"] = 1200, ["aborted"] = true }); flow.Controls.OfType<ConversationView.TurnSummaryButton>().Single().PerformClick(); Require(Descendants(view).OfType<Label>().Any(label => label.Text.Contains("已取消")) && !Descendants(view).OfType<Label>().Any(label => label.Text.Contains("正在执行")), "Cancelled process history still claims a tool is running.");
                view.Clear(); view.BeginMessage("你"); view.AppendText("将栅格重投影并检查结果。"); view.BeginTurn(); view.StartTool("gis", "重投影栅格", new JObject(), "gis_project_raster");
                view.FinishTool("gis", false, new JObject { ["outputs"] = new JArray(new JObject { ["value"] = Path.Combine(root, "reprojected.tif"), ["dataset"] = new JObject { ["width"] = 19, ["height"] = 22, ["spatialReference"] = new JObject { ["wkid"] = 32648 } }, ["addedToMap"] = true, ["validation"] = new JObject { ["status"] = "passed", ["details"] = new JObject { ["bands"] = new JArray(new JObject { ["validPixels"] = 407, ["invalidPixels"] = 11 }) } } }) });
                view.BeginMessage("GIS Agent"); view.AppendText("结果已保存，空间参考和像元检查信息见下方。"); view.FinishTurn(new JObject { ["durationMs"] = 92000L, ["success"] = true }); Application.DoEvents();
                Require(flow.Controls.OfType<TaskResultsPanel>().Single().ResultCount == 1 && Descendants(view).OfType<Label>().Any(label => label.Text.Contains("WKID 32648") && label.Text.Contains("无效 11") && label.Text.Contains("已加入地图")), "GIS output metadata did not adapt from the actual structured fields."); Capture(view, Path.Combine(folder, "gis-fixture-" + suffix + ".png"));
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["actualDpi"] = view.DeviceDpi, ["interleavedProgress"] = true, ["collapseExpand"] = true, ["finalAnswerRetained"] = true, ["adaptiveResults"] = 6, ["plainChatNoCard"] = true, ["legacyDurationNotInvented"] = true }); form.Close();
            }
            var unverified = TaskResultsPanel.Collect(new JArray(new JObject { ["name"] = "gis_project_raster", ["result"] = new JObject { ["outputs"] = new JArray(new JObject { ["value"] = file, ["dataset"] = new JObject(), ["validation"] = new JObject { ["status"] = "failed" } }) } }), root);
            Require(!unverified.Single().CanMap && unverified.Single().Detail.Contains("未通过"), "A failed GIS result offers an unchecked add-to-map action.");
            var analyticsFixture = Path.Combine(root, "fixture-analytics.json"); File.WriteAllText(analyticsFixture, "{}");
            var enhancedItems = TaskResultsPanel.Collect(new JArray(new JObject { ["name"] = "gis_analytics", ["result"] = new JObject { ["analyticsFile"] = analyticsFixture, ["analyticsTitle"] = "桑基图统计测试", ["chartTabs"] = new JArray("桑基图", "弦图") } }, new JObject { ["name"] = "gis_execute_tool", ["result"] = new JObject { ["backup"] = new JObject { ["backupId"] = "snap-1" }, ["outputs"] = new JArray(new JObject { ["value"] = file, ["dataset"] = new JObject(), ["validation"] = new JObject { ["status"] = "passed" } }) } }), root);
            Require(enhancedItems.Any(i => i.Kind == "analytics" && i.Title == "桑基图统计测试") && enhancedItems.Any(i => i.BackupId == "snap-1"), "TaskResultsPanel did not expose analytics dashboard or rollback backup actions.");
            var vectorShp = Path.Combine(root, "parcels.shp");
            var vectorItems = TaskResultsPanel.Collect(new JArray(
                new JObject { ["name"] = "gis_prepare_inputs", ["result"] = new JObject { ["inputs"] = new JArray(new JObject { ["source"] = vectorShp, ["dataset"] = new JObject { ["geometryType"] = "Polygon" }, ["mapLayer"] = new JObject { ["name"] = "parcels" } }) } },
                new JObject { ["name"] = "gis_preview_table", ["arguments"] = new JObject { ["path"] = vectorShp, ["where"] = "AREA > 500" }, ["result"] = new JObject { ["source"] = vectorShp, ["format"] = "attribute-table", ["oidField"] = "FID", ["rows"] = new JArray(new JObject { ["FID"] = 123, ["NAME"] = "地块A" }, new JObject { ["FID"] = 456, ["NAME"] = "地块B" }) } },
                new JObject { ["name"] = "gis_health_check", ["result"] = new JObject { ["datasets"] = new JArray(new JObject { ["source"] = vectorShp, ["geometryHealth"] = new JObject { ["geometryProblems"] = 1, ["defectOids"] = new JArray(78) } }) } },
                new JObject { ["name"] = "gis_locate_feature", ["arguments"] = new JObject { ["layerName"] = "parcels", ["objectIds"] = new JArray(123) }, ["result"] = new JObject { ["located"] = true, ["layer"] = "parcels", ["matchedCount"] = 1, ["oidField"] = "FID", ["objectIds"] = new JArray(123) } }
            ), root);
            Require(vectorItems.Any(i => i.LocatePayload != null && (string)i.LocatePayload["layerName"] == "parcels"), "Vector layer open did not attach locate payload.");
            Require(vectorItems.Any(i => i.Title.Contains("筛选要素") || i.Title.Contains("矢量属性结果") && i.ExtraLocates.Count == 2), "Vector attribute query did not attach OID locate actions.");
            Require(vectorItems.Any(i => i.Title.Contains("几何检查异常") && i.LocatePayload?["objectIds"]?.First?.Value<int>() == 78), "Vector health check did not attach defect FID locate action.");
            Require(vectorItems.Any(i => i.Kind == "locate" && i.LocateButtonText == "再次闪烁定位"), "Locate tool did not produce repeat flash card.");
            var renderedLocate = ReplyMarkup.Render("面积最大的地块是 FID 123，以及 OID: 12、18 和 [渝中区](gis-locate://locate?layer=重庆中心九区&oids=5)", "重庆中心九区");
            Require(!renderedLocate.Text.Contains("gis-locate.local") && renderedLocate.Links.Count == 4 && renderedLocate.Links.Any(l => renderedLocate.Text.Substring(l.Start, l.Length) == "FID 123" && l.Target.Contains("oids=123")) && renderedLocate.Links.Any(l => renderedLocate.Text.Substring(l.Start, l.Length) == "渝中区" && l.Target.Contains("重庆中心九区")), "ReplyMarkup did not render friendly vector FID links without exposing raw internal URLs.");
            var renderedBadges = ReplyMarkup.Render("## 📊 空间分析\n**☑️提示** · ✅ 完成 · ⚠️ 注意 · 💡 建议 · `Add Data`", "重庆中心九区", true);
            Require(!renderedBadges.Text.Contains("\u2611") && !renderedBadges.Text.Contains("\u2705") && !renderedBadges.Text.Contains("\uFE0F") && renderedBadges.Text.Contains("✓ ") && renderedBadges.Runs.Any(r => !r.ForeColor.IsEmpty && !r.BackColor.IsEmpty), "ReplyMarkup did not normalize overlapping emojis into colorful non-overlapping badges.");
            var renderedMono = ReplyMarkup.Render("**☑️提示**", null, false);
            Require(!renderedMono.Text.Contains("\u2611") && renderedMono.Text.Contains("✓ 提示") && renderedMono.Runs.All(r => r.ForeColor.IsEmpty && r.BackColor.IsEmpty), "ReplyMarkup monochrome mode leaked badge colors or overlapping glyphs.");
            using (var sd = new SettingsDialog(new JObject(), "assist", () => new JObject { ["modelId"] = "gpt-5" }, (_, __) => System.Threading.Tasks.Task.CompletedTask))
            {
                Require((bool)sd.Value["colorfulWidgets"], "colorfulWidgets preference did not default to true.");
                var cb = (CheckBox)typeof(SettingsDialog).GetField("colorfulWidgets", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(sd);
                cb.Checked = false;
                Require(!(bool)sd.Value["colorfulWidgets"], "colorfulWidgets checkbox did not update preference value.");
            }
            using (var mf = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(355, 650), ShowInTaskbar = false })
            using (var mv = new ConversationView { Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10) })
            using (var ap = new AgentPanel(null, preview: true) { Dock = DockStyle.Fill })
            {
                mf.Controls.Add(mv); mf.Show();
                mv.BeginTurn();
                mv.SetMetrics(new JObject
                {
                    ["local"] = false, ["serviceType"] = "relay", ["precision"] = "reported", ["inputComplete"] = true,
                    ["inputTokens"] = 56390, ["uncachedInputTokens"] = 29126, ["cachedInputTokens"] = 27264, ["outputTokens"] = 521, ["totalTokens"] = 56911,
                    ["requests"] = 6, ["context"] = new JObject { ["contextWindow"] = 32768, ["usage"] = new JObject { ["tokens"] = 10708 } },
                    ["loopStats"] = new JObject { ["cacheHitRatePct"] = 48.3, ["ioRatio"] = 108.2, ["avgFirstTokenMs"] = 350, ["modelDurationMs"] = 2100, ["foldedToolResults"] = 2 },
                    ["cost"] = new JObject { ["input"] = 0.058, ["output"] = 0.005, ["cacheRead"] = 0.003, ["cacheWrite"] = 0.0, ["total"] = 0.066, ["currency"] = "$", ["source"] = "catalog" }
                });
                mv.FinishTurn(); Application.DoEvents();
                var metricLbl = Descendants(mv).OfType<Label>().Last(l => l.Text.Contains("tokens"));
                var mText = metricLbl.Text;
                Require(mText.Contains("56.4k") && mText.Contains("含缓存 27.3k") && mText.Contains("56.9k tokens") && mText.Contains("6次请求") && mText.Contains("上下文 10.7k") && mText.Contains("参考估价"), "Token k/M formatting or relay cost labeling failed: " + mText);
                var tip = ((ToolTip)typeof(ConversationView).GetField("metricsHint", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(mv)).GetToolTip(metricLbl);
                Require(tip.Contains("Agent Loop 诊断") && tip.Contains("缓存命中 48.3%") && tip.Contains("已折叠旧工具输出 2 条"), "Agent Loop diagnostics tooltip missing: " + tip);
                typeof(AgentPanel).GetMethod("UpdateLiveMapContext", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(ap, new object[]
                {
                    new JObject { ["hasLayer"] = true, ["layerName"] = "重庆中心九区", ["geometryType"] = "Polygon", ["selectionCount"] = 3, ["oidField"] = "FID", ["selectionOids"] = new JArray(12, 18, 25), ["signature"] = "cq|3" }
                });
                var bar = (FlowLayoutPanel)typeof(AgentPanel).GetField("mapContextBar", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(ap);
                Require(bar.Visible && bar.Controls.Cast<Control>().Any(c => c.Text.Contains("带入选区提问")) && bar.Controls.Cast<Control>().Any(c => c.Text.Contains("统计所选")), "Live map context pill did not expose selection actions.");
            }
            return new JObject { ["passed"] = true, ["cases"] = cases, ["scope"] = "real native offscreen controls and actual local fixture files; source/validation payloads are deterministic UI fixtures, not GIS computation or web research evidence" };
        }
        internal static JObject Replay(string folder, string reportPath, string eventsPath)
        {
            var report = JObject.Parse(File.ReadAllText(reportPath)); Require((bool?)report["passed"] == true, "Only a successful real-model report can be replayed."); var record = report["cases"][0]; var events = JArray.Parse(File.ReadAllText(eventsPath));
            using (var form = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(355, 907), ShowInTaskbar = false })
            using (var view = new ConversationView { Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10) })
            {
                form.Controls.Add(view); form.Show(); view.BeginMessage("你"); view.AppendText((string)record["question"]); view.BeginTurn(true); var receiving = false;
                var label = typeof(AgentPanel).GetMethod("GisToolLabel", BindingFlags.Static | BindingFlags.NonPublic);
                foreach (var item in events.OfType<JObject>().Where(value => (string)value["case"] == (string)record["id"]))
                {
                    switch ((string)item["event"])
                    {
                        case "message_delta": if (!receiving) { view.BeginMessage("GIS Agent"); receiving = true; } view.AppendText((string)item["text"]); break;
                        case "message_complete": if (!receiving) { view.BeginMessage("GIS Agent"); view.AppendText((string)item["text"]); } receiving = false; break;
                        case "tool_start": view.StartTool((string)item["callId"], (string)label.Invoke(null, new object[] { (string)item["name"] }), item["arguments"] as JObject ?? new JObject(), (string)item["name"]); break;
                        case "tool_authorized": view.SetToolStatus((string)item["callId"], "正在执行"); break;
                        case "tool_end": view.FinishTool((string)item["callId"], (bool?)item["isError"] == true, item["result"]); break;
                        case "task_progress": view.AppendProgress((string)item["message"]); break;
                    }
                }
                view.FinishTurn(new JObject { ["durationMs"] = (long)(record["seconds"].Value<double>() * 1000), ["success"] = true }); Application.DoEvents(); var flow = Field<FlowLayoutPanel>(view, "flow");
                Require(flow.Controls.OfType<ConversationView.TurnSummaryButton>().Single().HasProcess, "The actual tool trace was not retained."); Require(flow.Controls.OfType<TaskResultsPanel>().Single().ResultCount > 0, "The actual tool result was not extracted from observed events.");
                Capture(view, Path.Combine(folder, "real-qwen-collapsed.png")); flow.Controls.OfType<ConversationView.TurnSummaryButton>().Single().PerformClick(); Capture(view, Path.Combine(folder, "real-qwen-expanded.png"));
                return new JObject { ["passed"] = true, ["durationSeconds"] = record["seconds"].DeepClone(), ["gisSourceHash"] = report["gisSourceHash"].DeepClone(), ["scope"] = "replay of actual Pi/model/tool events in real offscreen controls; not an ArcMap desktop chat input test" };
            }
        }
        private static System.Collections.Generic.IEnumerable<Control> Descendants(Control parent) { foreach (Control child in parent.Controls) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
        private static void CheckBounds(TaskResultsPanel panel)
        {
            foreach (var row in panel.Controls.Cast<Control>().Where(control => control.Visible)) { Require(row.Left >= 0 && row.Right <= panel.Width && row.Top >= 0 && row.Bottom <= panel.Height, "A result row extends outside its card."); foreach (var actions in row.Controls.OfType<FlowLayoutPanel>()) foreach (Control button in actions.Controls) Require(button.Right <= actions.Width, "A result action overlaps the available width."); }
        }
    }
}
