using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class MenuChecks
    {
        private sealed class OffscreenSurface : Form { protected override bool ShowWithoutActivation => true; }

        private static T Field<T>(object target, string name) =>
            (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);

        private static void Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(target, args);

        private static void WaitUi(int ms = 120)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(15);
            }
        }

        private static void CaptureMenu(ToolStripDropDown menu, string path)
        {
            Application.DoEvents();
            var sz = menu.Size;
            if (sz.Width <= 0 || sz.Height <= 0) sz = menu.GetPreferredSize(new Size(400, 600));
            using (var bmp = new Bitmap(Math.Max(1, sz.Width), Math.Max(1, sz.Height)))
            {
                menu.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        internal static JObject Run(string folder)
        {
            var settingsDir = Path.Combine(folder, "isolated-settings");
            if (Directory.Exists(settingsDir)) Directory.Delete(settingsDir, true);
            var projectRoot = Path.Combine(folder, "sample-project");
            Directory.CreateDirectory(projectRoot);
            var proj = WorkProjects.FromFolder(projectRoot);
            WorkProjects.Save(proj, true);

            var conv = ConversationStore.New(null);
            conv["title"] = "动态菜单测试对话";
            conv["association"] = proj.DeepClone();
            conv["workProjectId"] = proj["id"]?.DeepClone();
            conv["messages"] = new JArray(new JObject { ["kind"] = "message", ["role"] = "user", ["text"] = "测试内容" });
            ConversationStore.Save(conv, true);

            var p1 = new JObject {
                ["profileId"] = "p-local", ["profileName"] = "本地 Ollama", ["serviceType"] = "local",
                ["provider"] = "ollama", ["modelId"] = "qwen3.5:4b", ["baseUrl"] = "http://127.0.0.1:11434",
                ["availableModels"] = new JArray("qwen3.5:4b", "qwen3:8b")
            };
            var p2 = new JObject {
                ["profileId"] = "p-relay", ["profileName"] = "中转站", ["serviceType"] = "relay",
                ["provider"] = "custom", ["modelId"] = "gpt-6.1-sol", ["baseUrl"] = "https://example.invalid/v1",
                ["availableModels"] = new JArray("gpt-6.1-sol", "claude-4.5")
            };
            AgentSettings.SaveProfiles(new JArray(p1, p2));
            AgentSettings.SaveModel(p1);

            using (var form = new OffscreenSurface { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-3200, -3200), Size = new Size(760, 700), ShowInTaskbar = false })
            using (var panel = new AgentPanel(null) { Dock = DockStyle.Fill })
            {
                form.Controls.Add(panel);
                form.Show();
                WaitUi(350);

                var sidebar = Field<AgentSidebar>(panel, "sidebar");
                var projMenu = Field<ContextMenuStrip>(panel, "sidebarProjectMenu");
                var convMenu = Field<ContextMenuStrip>(panel, "sidebarConversationMenu");
                var modelMenu = Field<ContextMenuStrip>(panel, "modelMenu");
                var modelButton = Field<Button>(panel, "modelButton");

                Call(panel, "RefreshSidebar");
                WaitUi(350);

                var group = new SidebarProjectGroup {
                    Key = "id:" + (string)proj["id"],
                    Title = (string)proj["name"],
                    Root = projectRoot,
                    Project = proj,
                    ConversationIds = new[] { (string)conv["id"] }
                };

                // 1. Open project '...' menu & capture screenshot
                Call(panel, "BuildSidebarProjectMenu", group);
                projMenu.Show(sidebar, new Point(120, 100));
                WaitUi(100);
                var projMenuItems = projMenu.Items.Cast<ToolStripItem>().Where(i => !(i is ToolStripSeparator)).Select(i => i.Text).ToArray();
                CaptureMenu(projMenu, Path.Combine(folder, "project-menu.png"));

                // Test pin project option
                var pinProj = projMenu.Items.Cast<ToolStripItem>().First(i => i.Text == "置顶");
                pinProj.PerformClick();
                WaitUi(150);
                var pinnedAfter = (bool?)WorkProjects.SidebarGroups()[group.Key]?["pinned"] == true;
                if (!pinnedAfter) throw new Exception("Project pin did not persist.");

                // Test section submenu
                Call(panel, "BuildSidebarProjectMenu", group);
                var sectionItem = (ToolStripMenuItem)projMenu.Items.Cast<ToolStripItem>().First(i => i.Text == "分区");
                var noneSection = sectionItem.DropDownItems.Cast<ToolStripItem>().First(i => i.Text == "无分区");
                noneSection.PerformClick();
                WaitUi(100);

                // Test RemoveFromSidebar + deleting project conversations (same logic as 移除项目 after confirm)
                var beforeGroups = WorkProjects.SidebarGroups().ToString(Newtonsoft.Json.Formatting.None);
                foreach (var entry in ConversationStore.List().OfType<JObject>().Where(e => string.Equals((string)e["workProjectId"], (string)proj["id"], StringComparison.OrdinalIgnoreCase)).ToList())
                    ConversationStore.Delete((string)entry["id"]);
                WorkProjects.RemoveFromSidebar(group.Key, (string)proj["id"], projectRoot);
                var immediateGroups = WorkProjects.SidebarGroups().ToString(Newtonsoft.Json.Formatting.None);
                var immediateHidden = (bool?)WorkProjects.SidebarGroups()[group.Key]?["hidden"] == true;
                Call(panel, "RefreshSidebar");
                WaitUi(300);
                var remainingProjects = WorkProjects.List().OfType<JObject>().Where(p => string.Equals((string)p["researchRoot"], projectRoot, StringComparison.OrdinalIgnoreCase)).ToList();
                var remainingProjectConvs = ConversationStore.List().OfType<JObject>().Where(e => string.Equals((string)e["workProjectId"], (string)proj["id"], StringComparison.OrdinalIgnoreCase)).ToList();
                var hiddenFlag = (bool?)WorkProjects.SidebarGroups()[group.Key]?["hidden"] == true;
                if (remainingProjects.Count > 0 || remainingProjectConvs.Count > 0 || !hiddenFlag) throw new Exception($"RemoveFromSidebar failed: remainingProj={remainingProjects.Count}, remainingConvs={remainingProjectConvs.Count}, hidden={hiddenFlag}");

                using (var panelBmp = new Bitmap(panel.Width, panel.Height))
                {
                    panel.DrawToBitmap(panelBmp, new Rectangle(Point.Empty, panel.Size));
                    panelBmp.Save(Path.Combine(folder, "after-remove-project.png"), System.Drawing.Imaging.ImageFormat.Png);
                }

                // 2. Open conversation '...' menu & capture screenshot
                var conv2 = ConversationStore.New(null);
                conv2["title"] = "独立对话菜单测试";
                conv2["messages"] = new JArray(new JObject { ["kind"] = "message", ["role"] = "user", ["text"] = "测试内容" });
                ConversationStore.Save(conv2, true);
                conv = conv2;
                Call(panel, "BuildConversationMenu", convMenu, conv);
                convMenu.Show(sidebar, new Point(120, 140));
                WaitUi(100);
                var convMenuItems = convMenu.Items.Cast<ToolStripItem>().Where(i => !(i is ToolStripSeparator)).Select(i => i.Text).ToArray();
                CaptureMenu(convMenu, Path.Combine(folder, "conversation-menu.png"));

                // Test conversation pin
                var pinConv = convMenu.Items.Cast<ToolStripItem>().First(i => i.Text == "置顶聊天");
                pinConv.PerformClick();
                WaitUi(150);
                var convPinned = (bool?)ConversationStore.Read((string)conv["id"])["pinned"] == true;
                if (!convPinned) throw new Exception("Conversation pin failed.");

                // Test copy markdown
                Call(panel, "BuildConversationMenu", convMenu, ConversationStore.Read((string)conv["id"]));
                var copyMenu = (ToolStripMenuItem)convMenu.Items.Cast<ToolStripItem>().First(i => i.Text == "复制");
                var copyMd = copyMenu.DropDownItems.Cast<ToolStripItem>().First(i => i.Text == "复制为 Markdown");
                copyMd.PerformClick();
                WaitUi(80);
                var clip = Clipboard.GetText();
                if (string.IsNullOrEmpty(clip) || !clip.Contains("测试内容")) throw new Exception("Copy as Markdown failed.");

                // Test archive
                Call(panel, "BuildConversationMenu", convMenu, ConversationStore.Read((string)conv["id"]));
                var archiveConv = convMenu.Items.Cast<ToolStripItem>().First(i => i.Text == "归档");
                archiveConv.PerformClick();
                WaitUi(150);
                var convArchived = (bool?)ConversationStore.Read((string)conv["id"])["archived"] == true;
                if (!convArchived) throw new Exception("Conversation archive failed.");

                // 3. Test modelMenu & thinking level submenu auto-close
                File.WriteAllText(Path.Combine(folder, "step.txt"), "before ShowModelMenu");
                Call(panel, "ShowModelMenu");
                WaitUi(100);
                CaptureMenu(modelMenu, Path.Combine(folder, "model-menu.png"));
                var localRow = (ToolStripMenuItem)modelMenu.Items.Cast<ToolStripItem>().First(i => i.Text.StartsWith("本机模型"));
                var modelItem = localRow.DropDownItems.Cast<ToolStripItem>().First(i => i.Text.Trim() == "qwen3:8b");
                File.WriteAllText(Path.Combine(folder, "step.txt"), "before modelItem.PerformClick");
                modelItem.PerformClick();
                WaitUi(100);
                var closedAfterModel = !modelMenu.Visible;
                var modelSwitchedText = modelButton.Text;
                if (!closedAfterModel || !modelSwitchedText.Contains("qwen3:8b")) throw new Exception("Model switch did not close menu or update button: visible=" + modelMenu.Visible + " text=" + modelSwitchedText);

                File.WriteAllText(Path.Combine(folder, "step.txt"), "before second ShowModelMenu");
                Call(panel, "ShowModelMenu");
                WaitUi(100);
                var thinkRow = (ToolStripMenuItem)modelMenu.Items.Cast<ToolStripItem>().First(i => i.Text.StartsWith("推理等级"));
                var lowItem = thinkRow.DropDownItems.Cast<ToolStripItem>().First(i => i.Text.StartsWith("Low"));
                File.WriteAllText(Path.Combine(folder, "step.txt"), "before lowItem.PerformClick");
                lowItem.PerformClick();
                WaitUi(100);
                var closedAfterThink = !modelMenu.Visible;
                var thinkSwitchedText = modelButton.Text;
                if (!closedAfterThink || !thinkSwitchedText.Contains("Low")) throw new Exception("Thinking level switch did not close menu or update button: visible=" + modelMenu.Visible + " text=" + thinkSwitchedText);
                File.WriteAllText(Path.Combine(folder, "step.txt"), "before return");

                return new JObject
                {
                    ["passed"] = true,
                    ["projectMenuItems"] = new JArray(projMenuItems),
                    ["conversationMenuItems"] = new JArray(convMenuItems),
                    ["projectPinned"] = pinnedAfter,
                    ["projectRemoved"] = remainingProjects.Count == 0 && hiddenFlag,
                    ["conversationPinned"] = convPinned,
                    ["conversationArchived"] = convArchived,
                    ["copiedMarkdown"] = clip.Contains("测试内容"),
                    ["modelMenuClosedOnSelect"] = closedAfterModel,
                    ["thinkingMenuClosedOnSelect"] = closedAfterThink,
                    ["modelButtonTextAfter"] = thinkSwitchedText,
                    ["screenshots"] = new JArray(
                        Path.Combine(folder, "project-menu.png"),
                        Path.Combine(folder, "conversation-menu.png"),
                        Path.Combine(folder, "model-menu.png"),
                        Path.Combine(folder, "after-remove-project.png")
                    )
                };
            }
        }
    }
}
