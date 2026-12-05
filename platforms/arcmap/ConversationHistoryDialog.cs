using System;
using System.Drawing;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class ConversationHistoryDialog : Form
    {
        internal string SelectedId { get; private set; }
        internal ConversationHistoryDialog()
        {
            Text = "历史对话"; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent; Size = new Size(650, 470); MinimumSize = new Size(470, 340);
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
                MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None };
            list.Columns.Add("对话", 310); list.Columns.Add("最后更新", 150); list.Columns.Add("工程", 150);
            var archived = new CheckBox { Text = "查看已归档对话", Dock = DockStyle.Top, Height = 32, Padding = new Padding(8, 4, 0, 0) };
            Action refresh = () => { list.Items.Clear(); foreach (var item in ConversationStore.List(archived.Checked))
            {
                var row = new ListViewItem(((bool?)item["pinned"] == true ? "↑ " : "") + (string)item["title"]) { Tag = (string)item["id"] };
                DateTime.TryParse((string)item["updatedUtc"], out var date);
                row.SubItems.Add(date.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                row.SubItems.Add(System.IO.Path.GetFileName((string)item["projectFile"]) ?? "未保存的工程");
                list.Items.Add(row);
            } }; archived.CheckedChanged += (_, e) => refresh(); refresh();
            var controls = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
                Height = 47, Padding = new Padding(8) };
            var open = new Button { Text = "继续对话", AutoSize = true, Enabled = false };
            var close = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            list.SelectedIndexChanged += (_, args) => open.Enabled = list.SelectedItems.Count > 0;
            Action select = () => { if (list.SelectedItems.Count == 0) return;
                SelectedId = (string)list.SelectedItems[0].Tag; DialogResult = DialogResult.OK; };
            list.DoubleClick += (_, args) => select(); open.Click += (_, args) => select();
            controls.Controls.Add(open); controls.Controls.Add(close);
            Controls.Add(list); Controls.Add(controls); Controls.Add(archived); CancelButton = close; AcceptButton = open;
        }
    }
}
