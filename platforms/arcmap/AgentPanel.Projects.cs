using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class AgentPanel
    {
        private async Task NewProjectConversation(SidebarProjectGroup group)
        {
            if (busy || string.IsNullOrEmpty(group.Root) || !Directory.Exists(group.Root)) return;
            if (!ConfirmProjectTrust(group.Root)) return;
            var project = group.Project ?? WorkProjects.FromFolder(group.Root);
            await NewTask(); await SwitchToUi(); WorkProjects.Save(project, true); association = (JObject)project.DeepClone();
            conversation["association"] = association.DeepClone(); conversation["workProjectId"] = project["id"]?.DeepClone();
            if (runtime?.Running == true) await InitializeRuntime(); await SwitchToUi(); ConversationStore.Save(conversation, true); RefreshContextLabel(); RefreshSidebar(); CloseSidebarOnNarrow(); input.Focus();
        }
        private void BuildSidebarProjectMenu(SidebarProjectGroup group)
        {
            ClearMenu(sidebarProjectMenu); var menu = sidebarProjectMenu;
            if (group.Key == "unassigned") { menu.Items.Add("查看聊天记录…", null, async (_, e) => await ShowHistory()); return; }
            var metadata = WorkProjects.SidebarGroups()[group.Key] as JObject ?? new JObject();
            Action<string, Action> add = (caption, run) => { var item = menu.Items.Add(caption); item.Image = ConversationMenuIcon(caption); item.Enabled = !busy; item.Click += (_, e) => { try { run(); } catch (Exception failure) { DisplayError(failure); } finally { RefreshSidebar(); } }; };
            add((bool?)metadata["pinned"] == true ? "取消置顶" : "置顶", () => { metadata["pinned"] = (bool?)metadata["pinned"] != true; WorkProjects.SetSidebarGroup(group.Key, metadata); });
            add("编辑…", () => { var name = TextEntryDialog.Ask(this, "编辑项目名称", group.Title); if (string.IsNullOrWhiteSpace(name)) return; metadata["title"] = name.Trim(); WorkProjects.SetSidebarGroup(group.Key, metadata); if (group.Project != null && Directory.Exists(group.Root)) { var project = (JObject)group.Project.DeepClone(); project["name"] = name.Trim(); WorkProjects.Save(project, false); } });
            menu.Items.Add(new ToolStripSeparator()); var section = (ToolStripMenuItem)menu.Items.Add("分区");
            Action<string, string> addSection = (caption, value) => { var item = (ToolStripMenuItem)section.DropDownItems.Add(caption, null, (_, e) => { metadata["section"] = value; WorkProjects.SetSidebarGroup(group.Key, metadata); RefreshSidebar(); }); item.Checked = string.Equals((string)metadata["section"], value, StringComparison.CurrentCulture); };
            addSection("无分区", null);
            foreach (var name in WorkProjects.SidebarGroups().Properties().Select(item => (string)item.Value["section"]).Where(value => !string.IsNullOrEmpty(value)).Distinct()) addSection(name, name);
            section.DropDownItems.Add("新建分区…", null, (_, e) => { var name = TextEntryDialog.Ask(this, "新建分区", ""); if (!string.IsNullOrWhiteSpace(name)) { metadata["section"] = name.Trim(); WorkProjects.SetSidebarGroup(group.Key, metadata); RefreshSidebar(); } });
            add("在资源管理器中打开", () => { if (!Directory.Exists(group.Root)) throw new DirectoryNotFoundException("项目文件夹不存在。"); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", TerminalDialog.Quote(group.Root)) { UseShellExecute = true }); });
            menu.Items.Add(new ToolStripSeparator());
            var create = menu.Items.Add("在此项目中新建对话"); create.Image = ConversationMenuIcon("重命名"); create.Enabled = !busy;
            create.Enabled = !busy && !string.IsNullOrEmpty(group.Root) && Directory.Exists(group.Root);
            create.Click += async (_, e) => { try { await NewProjectConversation(group); } catch (Exception failure) { await SwitchToUi(); DisplayError(failure); } };
            add("归档项目聊天…", () => { var ids = group.ConversationIds ?? new string[0]; if (ids.Length == 0) return; if (MessageBox.Show(this, "归档此项目的" + ids.Length + "条聊天？可在聊天记录中查看归档，不会删除文件。", "归档聊天", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return; foreach (var id in ids) { var value = ConversationStore.Read(id); value["archived"] = true; ConversationStore.Save(value, true); if ((string)conversation["id"] == id) conversation["archived"] = true; } });
            menu.Items.Add(new ToolStripSeparator());
            add("移除项目…", () => {
                sidebarProjectMenu.Close(ToolStripDropDownCloseReason.ItemClicked);
                if (MessageBox.Show(this, "移除项目“" + group.Title + "”并删除该项目的全部聊天记录？磁盘上的项目文件夹与数据文件不会删除。", "移除项目", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
                var projectId = (string)group.Project?["id"];
                var toDelete = new System.Collections.Generic.HashSet<string>(group.ConversationIds ?? new string[0], StringComparer.OrdinalIgnoreCase);
                foreach (var entry in ConversationStore.List().OfType<JObject>())
                {
                    var eid = (string)entry["id"];
                    if (string.IsNullOrEmpty(eid)) continue;
                    var matchById = !string.IsNullOrEmpty(projectId) && string.Equals((string)entry["workProjectId"], projectId, StringComparison.OrdinalIgnoreCase);
                    var matchByRoot = !string.IsNullOrEmpty(group.Root) && string.Equals((string)entry["researchRoot"], group.Root, StringComparison.OrdinalIgnoreCase);
                    var matchByMap = group.Key != null && group.Key.StartsWith("map:", StringComparison.Ordinal) && string.Equals((string)entry["projectFile"], group.Key.Substring(4), StringComparison.OrdinalIgnoreCase);
                    if (matchById || matchByRoot || matchByMap) toDelete.Add(eid);
                }
                var activeId = (string)conversation?["id"];
                var activeDeleted = !string.IsNullOrEmpty(activeId) && toDelete.Contains(activeId);
                if (activeDeleted) conversation = ConversationStore.New(projectFile);
                foreach (var cid in toDelete) ConversationStore.Delete(cid);
                WorkProjects.RemoveFromSidebar(group.Key, projectId, group.Root);
                var activeRoot = (string)association?["researchRoot"];
                if (!string.IsNullOrEmpty(group.Root) && string.Equals(activeRoot, group.Root, StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrEmpty(projectId) && (string)association?["id"] == projectId)
                {
                    association = new JObject();
                    RefreshContextLabel();
                }
                if (activeDeleted) _ = NewTask();
            });
        }
    }
}
