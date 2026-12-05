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
        private AgentSidebar sidebar;
        private bool sidebarOpen, sidebarChoice;
        private LibraryPanel libraryPage;
        private readonly Panel sidebarDismiss = new Panel { Visible = false, BackColor = SystemColors.ControlLight };
        private readonly ContextMenuStrip sidebarConversationMenu = new ContextMenuStrip();
        private readonly ContextMenuStrip sidebarProjectMenu = new ContextMenuStrip();
        private bool navigatingConversation;
        private string pendingConversation, activeNavigationTarget;
        internal bool CanNavigate => !busy;
        internal async System.Threading.Tasks.Task OpenSavedConversation(string id)
        {
            if (busy) throw new InvalidOperationException("当前任务仍在运行，请稍后打开聊天链接。");
            if (id == (string)conversation["id"]) { CloseSidebarOnNarrow(); return; }
            var saved = ConversationStore.Read(id); SaveConversation(); await RestoreConversation(saved); RefreshSidebar();
            if ((string)conversation["id"] != id) throw new InvalidOperationException("这条聊天未能打开，请检查会话文件或项目授权。");
        }
        private void InitializeSidebar()
        {
            sidebarConversationMenu.Closing += (_, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange) e.Cancel = true; };
            sidebarProjectMenu.Closing += (_, e) => { if (e.CloseReason == ToolStripDropDownCloseReason.AppFocusChange) e.Cancel = true; };
            sidebar = new AgentSidebar(settingsButton, () => ShowBottomMenu()); Controls.Add(sidebarDismiss); Controls.Add(sidebar);
            sidebarDismiss.Click += (_, e) => CloseSidebarOnNarrow();
            sidebar.HomeRequested += () => { sidebarChoice = true; sidebarOpen = !sidebar.Expanded; LayoutSidebar(); if (sidebarOpen) RefreshSidebar(); };
            sidebar.LibraryRequested += () => { ShowLibrary(); CloseSidebarOnNarrow(); };
            sidebar.PluginsRequested += async () => { if (busy) return; CloseSidebarOnNarrow(); await ManageExtensions(); };
            sidebar.ConversationRequested += async id => {
                if (busy)
                {
                    try { await OpenConversationWindow(ConversationStore.Read(id), true); }
                    catch (Exception failure) { DisplayError(failure); }
                    return;
                }
                if (busy && !navigatingConversation) return; activeNavigationTarget = id; pendingConversation = id; sidebar.RefreshData(id); if (navigatingConversation) return;
                navigatingConversation = true;
                try { while (pendingConversation != null) { await SwitchToUi(); var next = pendingConversation; pendingConversation = null; if (next == (string)conversation?["id"]) continue; SaveConversation(); await RestoreConversation(ConversationStore.Read(next)); } }
                catch (Exception failure) { await SwitchToUi(); DisplayError(failure); } finally { await SwitchToUi(); navigatingConversation = false; RefreshSidebar(); }
            };
            sidebar.ProjectContextRequested += (group, anchor, point) => { BuildSidebarProjectMenu(group); sidebarProjectMenu.Show(anchor, point); };
            sidebar.ProjectNewTaskRequested += async group => {
                try {
                    if (busy)
                    {
                        var next = ConversationStore.New(projectFile);
                        if (group?.Project != null) { next["association"] = group.Project.DeepClone(); next["workProjectId"] = group.Project["id"]?.DeepClone(); }
                        ConversationStore.Save(next, true);
                        RefreshSidebar();
                        await OpenConversationWindow(next, true);
                        return;
                    }
                    await NewProjectConversation(group);
                } catch (Exception failure) { await SwitchToUi(); DisplayError(failure); }
            };
            sidebar.ConversationContextRequested += (id, anchor, point) => {
                try { var target = id == (string)conversation["id"] ? conversation : ConversationStore.Read(id); BuildConversationMenu(sidebarConversationMenu, target); sidebarConversationMenu.Show(anchor, point); }
                catch (Exception failure) { DisplayError(failure); }
            };
            sidebar.ConversationArchiveRequested += id => {
                try {
                    var isCurrent = id == (string)conversation["id"];
                    var value = isCurrent ? conversation : ConversationStore.Read(id);
                    value["archived"] = true;
                    ConversationStore.Save(value);
                    if (isCurrent) _ = NewTask();
                    else RefreshSidebar();
                } catch (Exception failure) { DisplayError(failure); }
            };
            sidebar.ConversationPinRequested += id => {
                try {
                    var isCurrent = id == (string)conversation["id"];
                    var value = isCurrent ? conversation : ConversationStore.Read(id);
                    value["pinned"] = (bool?)value["pinned"] != true;
                    ConversationStore.Save(value);
                    RefreshSidebar();
                } catch (Exception failure) { DisplayError(failure); }
            };
            Disposed += (_, e) => { ClearMenu(sidebarConversationMenu); sidebarConversationMenu.Dispose(); ClearMenu(sidebarProjectMenu); sidebarProjectMenu.Dispose(); };
            VisibleChanged += (_, e) => { if (Visible) RefreshSidebar(); };
            LayoutSidebar(); RefreshSidebar();
        }
        private void LayoutSidebar()
        {
            if (sidebar == null) return;
            var expanded = sidebarOpen || !sidebarChoice && ClientSize.Width >= 680;
            var width = expanded ? Math.Min(260, Math.Max(190, ClientSize.Width - 20)) : 42;
            var reserved = expanded && ClientSize.Width >= 620 ? width : 42;
            if (Padding.Left != reserved) Padding = new Padding(reserved, 0, 0, 0);
            sidebarDismiss.SetBounds(0, 0, ClientSize.Width, ClientSize.Height); sidebarDismiss.Visible = expanded && ClientSize.Width < 620;
            if (sidebarDismiss.Visible) sidebarDismiss.BringToFront();
            sidebar.SetBounds(0, 0, width, ClientSize.Height); sidebar.Expanded = expanded; sidebar.BringToFront();
            PositionWelcome();
        }
        private void CloseSidebarOnNarrow() { if (ClientSize.Width < 620) { sidebarChoice = true; sidebarOpen = false; LayoutSidebar(); } }
        private void RefreshSidebar() { if (InvokeRequired) { Post(RefreshSidebar); return; } if (sidebar != null && conversation != null) { sidebar.Busy = busy && !navigatingConversation; sidebar.RefreshData(navigatingConversation ? activeNavigationTarget : (string)conversation["id"]); } }
        private void ShowLibrary()
        {
            try {
                var destination = GetWorkspace(); if (libraryPage != null && !libraryPage.IsDisposed && destination.SelectTab(libraryPage)) { libraryPage.RefreshFiles(); return; }
                libraryPage = new LibraryPanel(WorkProjects.Active, entry => {
                    try { var path = LibraryStore.Resolve(entry); if (!File.Exists(path)) throw new FileNotFoundException("资料副本不存在。");
                        if (!attachments.Contains(path, StringComparer.OrdinalIgnoreCase)) attachments.Add(path); RefreshContextLabel(); input.Focus();
                        status.Text = "已引用资料：" + (string)entry["title"]; }
                    catch (Exception failure) { DisplayError(failure); }
                });
                destination.AddTab(libraryPage, "资料库");
            } catch (Exception failure) { DisplayError(failure); }
        }
    }
}
