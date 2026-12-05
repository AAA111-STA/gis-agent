using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class ConversationArtifacts : UserControl
    {
        internal static KeyValuePair<string, string>[] Collect(JObject conversation, IEnumerable<string> attachments, bool outputs)
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string> add = (path, title) => { if (string.IsNullOrWhiteSpace(path)) return; if (File.Exists(path) || Directory.Exists(path) || Uri.TryCreate(path, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https")) found[path] = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(path.TrimEnd('\\', '/')) : title; };
            if (!outputs) { foreach (var path in attachments) add(path, null); add((string)conversation["projectFile"], null); }
            else foreach (var path in (conversation["manualOutputs"] as JArray ?? new JArray()).Values<string>()) add(path, null);
            foreach (var message in (conversation["messages"] as JArray ?? new JArray()).Concat(conversation["terminalOperations"] as JArray ?? new JArray()).OfType<JObject>()) {
                if ((bool?)message["isError"] == true) continue; var result = message["result"] as JObject; if (result == null) continue;
                if (outputs) {
                    foreach (var item in result["outputs"] as JArray ?? new JArray()) add((string)item["value"], null);
                    add((string)result["output"], null); if (new[] { "write", "edit", "mkdir" }.Contains((string)message["name"])) add((string)result["path"], null);
                } else {
                    foreach (var item in result["results"] as JArray ?? new JArray()) if (item is JObject link) add((string)link["url"], (string)link["title"]);
                    if ((string)message["name"] == "web_fetch") add((string)result["url"], (string)result["title"]);
                }
            }
            return found.ToArray();
        }
        internal ConversationArtifacts(JObject conversation, IEnumerable<string> attachments, Action<string> open, Action addSource, Action newOutput)
        {
            BackColor = SystemColors.Window; Padding = new Padding(12); var y = 7;
            foreach (var isOutput in new[] { true, false }) {
                var header = new Label { Text = isOutput ? "输出内容" : "来源", ForeColor = SystemColors.GrayText, AutoSize = false, Location = new Point(7, y), Height = 25, Width = 190 };
                var plus = new Button { Text = "＋", AccessibleName = isOutput ? "创建输出内容" : "添加来源", FlatStyle = FlatStyle.Flat, Size = new Size(27, 26), Anchor = AnchorStyles.Top | AnchorStyles.Right, Location = new Point(245, y - 3) }; plus.FlatAppearance.BorderSize = 0;
                plus.Click += (_, e) => { if (isOutput) newOutput(); else addSource(); }; Controls.Add(header); Controls.Add(plus); y += 30;
                var items = Collect(conversation, attachments, isOutput);
                if (items.Length == 0) { var note = new Label { Text = isOutput ? "尚无输出内容" : "尚未关联来源", ForeColor = SystemColors.GrayText, AutoSize = false, Location = new Point(9, y), Height = 25, Width = 235 }; Controls.Add(note); y += 30; }
                foreach (var pair in items.Take(6)) {
                    var path = pair.Key; var button = new Button { Text = "▫  " + pair.Value, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, FlatStyle = FlatStyle.Flat, Location = new Point(5, y), Height = 28, Width = 260, Tag = path }; button.FlatAppearance.BorderSize = 0;
                    button.Click += (_, e) => { if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https")) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); else open(path); }; Controls.Add(button); y += 29;
                }
                if (items.Length > 6) { var all = new Button { Text = "查看全部（" + items.Length + "）", FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft, Location = new Point(6, y), Size = new Size(255, 28) }; all.FlatAppearance.BorderSize = 0;
                    all.Click += (_, e) => { using (var dialog = new ArtifactListDialog(items, open)) dialog.ShowDialog(this); }; Controls.Add(all); y += 30; }
                y += 13;
            }
            Size = new Size(290, y + 3); Resize += (_, e) => { foreach (Control item in Controls) { if (item is Button button && button.Text == "＋") button.Left = Width - 33; else item.Width = Math.Max(50, Width - item.Left - 12); } };
        }
    }
    internal sealed class ArtifactListDialog : Form
    {
        internal ArtifactListDialog(IEnumerable<KeyValuePair<string, string>> entries, Action<string> open)
        {
            Text = "输出与来源"; ClientSize = new Size(560, 400); StartPosition = FormStartPosition.CenterParent;
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true }; list.Columns.Add("名称", 190); list.Columns.Add("位置", 340);
            foreach (var item in entries) list.Items.Add(new ListViewItem(new[] { item.Value, item.Key }) { Tag = item.Key });
            list.DoubleClick += (_, e) => { if (list.SelectedItems.Count == 0) return; var path = (string)list.SelectedItems[0].Tag; if (File.Exists(path) || Directory.Exists(path)) open(path); else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }; Controls.Add(list);
        }
    }
}
