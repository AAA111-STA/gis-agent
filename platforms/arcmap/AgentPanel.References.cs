using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private readonly FlowLayoutPanel referenceChips = new FlowLayoutPanel { WrapContents = true, AutoScroll = true };
        private readonly ListBox mentions = new ListBox { Visible = false, IntegralHeight = false };
        private readonly JArray contextReferences = new JArray();
        private readonly List<JObject> mentionCandidates = new List<JObject>();
        private int mentionStart = -1;
        private int ReferenceHeight => attachments.Count + contextReferences.Count == 0 ? 0 : Font.Height * 3 + 10;

        private void RefreshReferenceChips()
        {
            foreach (Control control in referenceChips.Controls.Cast<Control>().ToArray()) control.Dispose();
            referenceChips.Controls.Clear();
            foreach (var path in attachments.ToArray()) AddReferenceChip(Path.GetFileName(path), path,
                () => { attachments.Remove(path); RefreshContextLabel(); });
            foreach (var reference in contextReferences.OfType<JObject>().ToArray())
            {
                var entry = reference;
                AddReferenceChip((string)entry["name"], (string)entry["path"] ?? entry.ToString(),
                    () => { entry.Remove(); RefreshContextLabel(); });
            }
            PositionWelcome();
        }

        private void AddReferenceChip(string name, string path, Action remove)
        {
            var chip = new Button { Text = name + "  ×", AutoSize = true, AutoEllipsis = true,
                MaximumSize = new Size(Math.Max(90, composer.ClientSize.Width - 20), Font.Height * 2),
                Margin = new Padding(0, 0, 5, 4), Padding = new Padding(3, 0, 3, 0),
                AccessibleName = "移除引用 " + name };
            hints.SetToolTip(chip, path + Environment.NewLine + "点击移除此引用");
            chip.Click += (_, args) => remove(); referenceChips.Controls.Add(chip);
        }

        private void UpdateMentions()
        {
            if (busy || input.SelectionStart < 1) { mentions.Hide(); return; }
            var prefix = input.Text.Substring(0, input.SelectionStart);
            var match = System.Text.RegularExpressions.Regex.Match(prefix, @"(?:^|\s)@([^\s@]*)$");
            if (!match.Success) { mentions.Hide(); return; }
            mentionStart = prefix.LastIndexOf('@');
            var query = match.Groups[1].Value;
            var all = new List<JObject>();
            void Add(string name, string kind, string path = null, int? order = null)
            {
                if (string.IsNullOrEmpty(name) || name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) return;
                all.Add(new JObject { ["name"] = name, ["kind"] = kind, ["path"] = path, ["order"] = order });
            }
            try
            {
                Add(Path.GetFileName(projectFile) ?? "当前工程", "project", projectFile);
                var map = gis?.Document.FocusMap;
                if (map != null) for (var i = 0; i < map.LayerCount; i++) Add(map.get_Layer(i).Name, "layer", order: i);
                foreach (var path in attachments) Add(Path.GetFileName(path), "file", path);
                var root = (string)association["researchRoot"];
                if (Directory.Exists(root))
                {
                    Add(Path.GetFileName(root), "directory", root);
                    foreach (var path in Directory.EnumerateFiles(root).Take(150)) Add(Path.GetFileName(path), "file", path);
                }
                foreach (var path in (association["geodatabases"] as JArray ?? new JArray()).Values<string>()) Add(Path.GetFileName(path), "database", path);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is COMException)
            { hints.SetToolTip(mentions, error.Message); }
            mentionCandidates.Clear(); mentionCandidates.AddRange(all.Take(20));
            mentions.Items.Clear();
            foreach (var entry in mentionCandidates) mentions.Items.Add((string)entry["name"] + "  · " + ReferenceKind((string)entry["kind"]));
            if (mentions.Items.Count == 0) { mentions.Hide(); return; }
            mentions.Font = Font;
            var location = PointToClient(input.PointToScreen(new Point(0, input.Font.Height * 2)));
            var height = Math.Min(Font.Height * 7 + 10, mentions.Items.Count * mentions.ItemHeight + 6);
            if (location.Y + height > ClientSize.Height - 20) location.Y = Math.Max(8, PointToClient(input.PointToScreen(Point.Empty)).Y - height - 4);
            mentions.SetBounds(Math.Max(5, location.X), location.Y, Math.Max(80, Math.Min(composer.Width - 20, ClientSize.Width - location.X - 8)), height);
            mentions.SelectedIndex = 0; mentions.Show(); mentions.BringToFront();
        }

        private static string ReferenceKind(string kind) => kind == "layer" ? "图层" : kind == "project" ? "工程" : kind == "database" ? "数据库" : kind == "directory" ? "科研目录" : "文件";

        private bool ReferenceKey(KeyEventArgs args)
        {
            if (!mentions.Visible) return false;
            if (args.KeyCode == Keys.Up || args.KeyCode == Keys.Down)
                mentions.SelectedIndex = Math.Max(0, Math.Min(mentions.Items.Count - 1,
                    mentions.SelectedIndex + (args.KeyCode == Keys.Up ? -1 : 1)));
            else if (args.KeyCode == Keys.Escape) mentions.Hide();
            else if (args.KeyCode == Keys.Enter && !args.Control) SelectMention();
            else return false;
            args.Handled = args.SuppressKeyPress = true; return true;
        }

        private void SelectMention()
        {
            var index = mentions.SelectedIndex;
            if (index < 0 || index >= mentionCandidates.Count || mentionStart < 0) return;
            var reference = mentionCandidates[index];
            var end = input.SelectionStart;
            var replacement = "@" + (string)reference["name"] + " ";
            input.Select(mentionStart, end - mentionStart); input.SelectedText = replacement;
            var path = (string)reference["path"];
            if ((string)reference["kind"] == "file" && !string.IsNullOrEmpty(path))
            { if (!attachments.Contains(path, StringComparer.OrdinalIgnoreCase)) attachments.Add(path); }
            else if (!contextReferences.Any(item => (string)item["kind"] == (string)reference["kind"] && (string)item["name"] == (string)reference["name"]))
                contextReferences.Add(reference.DeepClone());
            mentions.Hide(); input.Focus(); RefreshContextLabel();
        }
    }
}
