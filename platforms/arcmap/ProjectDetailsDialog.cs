using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class ProjectDetailsDialog : Form
    {
        internal ProjectDetailsDialog(JObject context)
        {
            Text = "当前 ArcMap 工程";
            Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent; Size = new Size(650, 530); MinimumSize = new Size(480, 350);
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            var tree = new TreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, ShowNodeToolTips = true,
                ItemHeight = Font.Height + 8, HideSelection = false, FullRowSelect = true };
            var project = (string)context["projectFile"];
            tree.Nodes.Add(new TreeNode(string.IsNullOrEmpty(project) ? "未保存的工程" : Path.GetFileName(project)) { ToolTipText = project });
            var active = tree.Nodes.Add("活动地图：" + (string)context["activeMap"]);
            active.Nodes.Add(Reference(context["spatialReference"]));
            var selected = context["selectedLayer"] as JObject;
            active.Nodes.Add("当前选择：" + ((string)selected?["name"] ?? "未选择图层"));
            var maps = tree.Nodes.Add("地图与图层");
            foreach (var map in context["maps"] as JArray ?? new JArray())
            {
                var layers = map["layers"] as JArray ?? new JArray();
                var frame = maps.Nodes.Add((string)map["name"] + "（" + layers.Count + " 个图层/表）");
                frame.Nodes.Add(Reference(map["spatialReference"]));
                foreach (var layer in layers)
                {
                    var node = frame.Nodes.Add((string)layer["name"] + ((bool?)layer["valid"] == false ? " · 数据源失效" : ""));
                    var source = (string)layer["source"];
                    if (!string.IsNullOrEmpty(source)) node.Nodes.Add(new TreeNode(source) { ToolTipText = source });
                    if (layer["spatialReference"] is JObject) node.Nodes.Add(Reference(layer["spatialReference"]));
                    if (layer["selectedCount"] != null) node.Nodes.Add("选中要素：" + layer["selectedCount"]);
                }
            }
            var root = tree.Nodes.Add("科研目录");
            root.Nodes.Add((string)context["researchRoot"] ?? "尚未关联，可从“项目”菜单添加");
            var databases = context["geodatabases"] as JArray ?? new JArray();
            var databaseNode = tree.Nodes.Add("地理数据库（" + databases.Count + "）");
            foreach (var path in databases.Values<string>()) databaseNode.Nodes.Add(new TreeNode(path) { ToolTipText = path });
            var files = context["attachments"] as JArray ?? new JArray();
            var references = tree.Nodes.Add("本轮数据引用（" + files.Count + "）");
            foreach (var path in files.Values<string>()) references.Nodes.Add(new TreeNode(Path.GetFileName(path)) { ToolTipText = path });
            active.Expand(); maps.Expand(); root.Expand(); databaseNode.Expand(); references.Expand();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
                Height = 48, Padding = new Padding(8) };
            var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.OK };
            var copy = new Button { Text = "复制上下文", AutoSize = true };
            copy.Click += (_, args) => Clipboard.SetText(context.ToString());
            buttons.Controls.Add(close); buttons.Controls.Add(copy);
            Controls.Add(tree); Controls.Add(buttons); CancelButton = close; AcceptButton = close;
        }

        private static string Reference(JToken value) => value is JObject reference
            ? "空间参考：" + (string)reference["name"] + ((int?)reference["wkid"] > 0 ? "（EPSG:" + reference["wkid"] + "）" : "")
            : "空间参考：未定义";
    }
}
