using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class InteractionChecks
    {
        private sealed class Surface : Form { protected override bool ShowWithoutActivation => true; }
        private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
        private static object Call(object target, string name, params object[] values) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, values);
        internal static JObject Run(string folder)
        {
            var result = new JObject { ["environment"] = "isolated offscreen WinForms; no desktop input, microphone, model endpoint, or research data", ["dialogs"] = new JArray() };
            var trusted = Path.Combine(folder, "trusted-fixture-" + Guid.NewGuid().ToString("N")); var other = Path.Combine(folder, "untrusted-fixture-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(trusted); Directory.CreateDirectory(other);
            if (ProjectTrust.IsTrusted(trusted)) throw new Exception("New folder was trusted implicitly.");
            ProjectTrust.Trust(trusted);
            if (!ProjectTrust.IsTrusted(trusted) || ProjectTrust.IsTrusted(other)) throw new Exception("Project trust was not scoped to the actual folder."); result["projectTrustPersistence"] = true;
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var full in new[] { false, true })
            using (var dialog = new TrustDialog(full, trusted)) {
                dialog.StartPosition = FormStartPosition.Manual; dialog.Location = new Point(-20000, -20000); dialog.ShowInTaskbar = false;
                if (scale != 1) dialog.Font = new Font(dialog.Font.FontFamily, dialog.Font.Size * scale);
                dialog.Show(); Application.DoEvents();
                var buttons = dialog.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<Button>()).ToArray();
                if (!buttons.Any(button => button.DialogResult == DialogResult.Cancel) || !buttons.Any(button => button.DialogResult == DialogResult.OK)) throw new Exception("Trust confirmation has no explicit allow/cancel choices.");
                foreach (var button in buttons) { var point = dialog.PointToClient(button.PointToScreen(Point.Empty)); if (!dialog.ClientRectangle.Contains(new Rectangle(point, button.Size))) throw new Exception("Trust decision button was clipped."); }
                using (var image = new Bitmap(dialog.Width, dialog.Height)) { dialog.DrawToBitmap(image, new Rectangle(Point.Empty, dialog.Size)); image.Save(Path.Combine(folder, (full ? "full-access" : "trust-project") + "-font" + (int)(scale * 100) + ".png")); }
                ((JArray)result["dialogs"]).Add(new JObject { ["fullAccess"] = full, ["fontScale"] = scale, ["actualDpi"] = dialog.DeviceDpi }); dialog.Hide();
            }
            var hashes = new System.Collections.Generic.List<int>();
            foreach (var mode in new[] { "ask", "assist", "full" }) using (var image = PermissionIcons.Create(mode)) {
                var hash = 17; var colored = 0;
                for (var x = 0; x < image.Width; x++) for (var y = 0; y < image.Height; y++) { var pixel = image.GetPixel(x, y); hash = unchecked(hash * 31 + pixel.ToArgb()); if (pixel.R > pixel.G + 20 && pixel.G > pixel.B + 10) colored++; }
                if (mode == "full" && !SystemInformation.HighContrast && colored == 0) throw new Exception("Full access has no distinct orange icon."); hashes.Add(hash); image.Save(Path.Combine(folder, "permission-" + mode + ".png"));
            }
            if (hashes.Distinct().Count() != 3) throw new Exception("Permission icons are indistinguishable."); result["threeDistinctPermissionIcons"] = true;
            using (var window = new Surface { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ClientSize = new Size(355, 907), ShowInTaskbar = false })
            using (var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }) {
                window.Controls.Add(panel); window.Show(); var view = Field<ConversationView>(panel, "transcript");
                Call(panel, "LayoutConversation", true); view.BeginMessage("GIS Agent"); view.AppendText("请选择这段文字，添加引用或打开侧边提问。");
                string quote = null, side = null; view.QuoteSelectedText += text => quote = text; view.AskAboutSelectedText += text => side = text;
                var flow = Field<FlowLayoutPanel>(view, "flow"); var card = flow.Controls[0]; var content = Field<RichTextBox>(card, "content"); content.Select(3, 4);
                Call(card, "UseSelection", false); Call(card, "UseSelection", true);
                if (quote != "这段文字" || side != quote) throw new Exception("Selection toolbar did not pass the actual selected text.");
                var input = Field<TextBox>(panel, "input"); input.Text = "已有草稿"; Call(panel, "AddQuotedText", "第一行\n第二行");
                if (!input.Text.StartsWith("已有草稿") || !input.Text.Contains("> 第一行") || !input.Text.Contains("> 第二行")) throw new Exception("Quote insertion overwrote the draft or lost line quoting."); result["selectionActions"] = true;
                var preferences = Field<JObject>(panel, "preferences"); preferences["followUpBehavior"] = "steer";
                if ((string)Call(panel, "FollowUpBehavior", false) != "steer" || (string)Call(panel, "FollowUpBehavior", true) != "followUp") throw new Exception("Ctrl+Enter did not invert the selected follow-up behavior.");
                preferences["followUpBehavior"] = "followUp";
                if ((string)Call(panel, "FollowUpBehavior", true) != "steer") throw new Exception("Inverse queue behavior is wrong."); result["followUpShortcutInversion"] = true;
                var badge = new ContextUsageBadge { Size = new Size(70, 30), Usage = new JObject { ["contextWindow"] = 32768, ["usage"] = new JObject { ["tokens"] = 8192, ["percent"] = 25 } } };
                if (!badge.Description.Contains("24,576")) throw new Exception("Context remaining-space feedback is wrong."); badge.Dispose(); result["contextUsageRemaining"] = true; window.Hide();
            }
            result["passed"] = true; return result;
        }
        internal static JObject LiveWeather()
        {
            return Task.Run(async () => {
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50))) {
                    var cities = await WeatherService.Search("Chongqing", deadline.Token);
                    if (cities.Count == 0) throw new Exception("No real geocoding results.");
                    var value = await WeatherService.Fetch((JObject)cities[0], deadline.Token);
                    value["scope"] = "real public weather APIs; example city only, not user location";
                    value["passed"] = value["weather"]?["current"]?["temperature_2m"] != null && value["weather"]?["current"]?["relative_humidity_2m"] != null && value["air"]?["current"]?["us_aqi"] != null;
                    return value;
                }
            }).GetAwaiter().GetResult();
        }
    }
}
