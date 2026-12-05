using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class LibraryChecks
    {
        private sealed class Surface : Form { protected override bool ShowWithoutActivation => true; }
        private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);
        private static void Require(bool value, string text) { if (!value) throw new InvalidOperationException(text); }
        private static T Complete<T>(Task<T> task)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30); while (!task.IsCompleted && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(10); }
            Require(task.IsCompleted, "The isolated library operation timed out."); return task.GetAwaiter().GetResult();
        }
        internal static JObject Call(string requestFile)
        {
            var request = JObject.Parse(File.ReadAllText(requestFile)); var name = (string)request["name"];
            if (!new[] { "gis_library_search", "gis_library_read", "gis_library_query", "gis_read_file", "gis_preview_table" }.Contains(name)) throw new InvalidOperationException("This isolated test supports only actual read-only library and file readers.");
            return Complete(new ArcMapTools(null).Execute(name, request["arguments"] as JObject ?? new JObject(), new JObject(), new string[0]));
        }
        internal static JObject Stability(string folder)
        {
            var root = Path.Combine(folder, "project"); Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "original.txt"), "must survive removing the project");
            var project = WorkProjects.FromFolder(root); WorkProjects.Save(project); ProjectTrust.Trust(root); Directory.CreateDirectory(ConversationStore.SessionDirectory);
            var chats = new JArray();
            for (var index = 0; index < 2; index++) {
                var chat = ConversationStore.New(null); chat["title"] = "真实保存对话 " + (index + 1); chat["association"] = project.DeepClone(); chat["workProjectId"] = project["id"]?.DeepClone();
                var question = "问题 " + (index + 1); var answer = "这是已保存的答复 " + (index + 1); ((JArray)chat["messages"]).Add(new JObject { ["role"] = "你", ["text"] = question }); ((JArray)chat["messages"]).Add(new JObject { ["role"] = "GIS Agent", ["text"] = answer });
                var sessionId = Guid.NewGuid().ToString(); var file = Path.Combine(ConversationStore.SessionDirectory, "fixture-" + index + ".jsonl");
                var entries = new[] { new JObject { ["type"] = "session", ["version"] = 3, ["id"] = sessionId, ["timestamp"] = DateTime.UtcNow.ToString("O"), ["cwd"] = root }, new JObject { ["type"] = "message", ["id"] = "question", ["parentId"] = JValue.CreateNull(), ["timestamp"] = DateTime.UtcNow.ToString("O"), ["message"] = new JObject { ["role"] = "user", ["content"] = question, ["timestamp"] = 1 } }, new JObject { ["type"] = "message", ["id"] = "answer", ["parentId"] = "question", ["timestamp"] = DateTime.UtcNow.ToString("O"), ["message"] = new JObject { ["role"] = "assistant", ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = answer }), ["api"] = "openai-completions", ["provider"] = "fixture", ["model"] = "fixture", ["timestamp"] = 2, ["stopReason"] = "stop", ["usage"] = new JObject { ["input"] = 0, ["output"] = 0, ["cacheRead"] = 0, ["cacheWrite"] = 0, ["totalTokens"] = 0, ["cost"] = new JObject { ["total"] = 0 } } } } };
                File.WriteAllLines(file, entries.Select(entry => entry.ToJson())); chat["agentSession"] = new JObject { ["file"] = file, ["sessionId"] = sessionId }; if (index == 0) ((JArray)chat["messages"]).Add(new JObject { ["kind"] = "turn_end", ["value"] = new JObject { ["durationMs"] = 64000L, ["success"] = true } }); ConversationStore.Save(chat); chats.Add(chat);
            }
            using (var form = new Surface { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500), ClientSize = new Size(740, 820) }) {
                var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }; form.Controls.Add(panel); form.Show(); Application.DoEvents(); var sidebar = Field<AgentSidebar>(panel, "sidebar"); var tree = sidebar.HistoryTree;
                var until = DateTime.UtcNow.AddSeconds(5); while (tree.Nodes.Count == 0 && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(15); }
                Require(tree.Nodes.Count == 1 && tree.Nodes[0].Nodes.Count == 2, "Actual sidebar records are missing.");
                var originalNode = tree.Nodes[0]; var first = originalNode.Nodes[0]; var rebuilds = sidebar.RebuildCount;
                for (var count = 0; count < 20; count++) sidebar.RefreshData(first.Name); until = DateTime.UtcNow.AddSeconds(1); while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(10); }
                Require(ReferenceEquals(originalNode, tree.Nodes[0]) && sidebar.RebuildCount == rebuilds, "An unchanged refresh rebuilt the history tree.");
                var click = typeof(TreeView).GetMethod("OnNodeMouseClick", BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (var chat in chats.OfType<JObject>()) {
                    var node = tree.Nodes.Find((string)chat["id"], true).Single(); click.Invoke(tree, new object[] { new TreeNodeMouseClickEventArgs(node, MouseButtons.Left, 1, 80, node.Bounds.Y + 4) });
                    until = DateTime.UtcNow.AddSeconds(15); while ((Field<bool>(panel, "busy") || (string)Field<JObject>(panel, "conversation")["id"] != (string)chat["id"]) && DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(15); }
                    Require((string)Field<JObject>(panel, "conversation")["id"] == (string)chat["id"] && !Field<bool>(panel, "busy"), "Clicking a real saved conversation failed to settle: " + Field<Label>(panel, "status").Text);
                    Require(Field<ConversationView>(panel, "transcript").Text.Contains("已保存的答复"), "The saved reply was not restored."); Require(sidebar.Expanded, "The sidebar vanished during conversation selection."); Require(ReferenceEquals(originalNode, tree.Nodes[0]), "Conversation selection replaced the project node.");
                    if ((chat["messages"] as JArray).OfType<JObject>().Any(message => (string)message["kind"] == "turn_end")) Require(Field<FlowLayoutPanel>(Field<ConversationView>(panel, "transcript"), "flow").Controls.OfType<ConversationView.TurnSummaryButton>().Single().Text == "用时 1分4秒", "Persisted actual elapsed time was not restored by the real chat switch.");
                }
                var group = (SidebarProjectGroup)originalNode.Tag; typeof(AgentPanel).GetMethod("BuildSidebarProjectMenu", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(panel, new object[] { group }); var menu = Field<ContextMenuStrip>(panel, "sidebarProjectMenu");
                var captions = menu.Items.Cast<ToolStripItem>().Select(item => item.Text).ToArray(); Require(captions.Contains("编辑…") && captions.Contains("分区") && captions.Contains("归档项目聊天…") && captions.Contains("移除项目…"), "Project management actions are incomplete."); menu.Items.Cast<ToolStripItem>().Single(item => item.Text == "置顶").PerformClick(); Require((bool?)WorkProjects.SidebarGroups()[group.Key]?["pinned"] == true, "Project pin was not persisted.");
                WorkProjects.RemoveFromSidebar(group.Key, (string)project["id"], root); sidebar.RefreshData(null); until = DateTime.UtcNow.AddSeconds(1); while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(10); }
                Require(!WorkProjects.List().OfType<JObject>().Any(item => (string)item["id"] == (string)project["id"]) && File.Exists(Path.Combine(root, "original.txt")), "Removing a project affected original data or left the project registered."); Require(ConversationStore.List().Count == 2 && tree.Nodes.Cast<TreeNode>().All(node => node.Name != group.Key), "Removed project returned or its chat records disappeared.");
                form.Close(); return new JObject { ["passed"] = true, ["sameNodesAcross20Refreshes"] = true, ["actualSavedPiSessionsClicked"] = 2, ["sidebarRemainsOpen"] = true, ["projectMenuActions"] = new JArray(captions), ["projectPinPersisted"] = true, ["removePreservesFilesAndChats"] = true, ["scope"] = "actual isolated WinForms click handlers and real Pi process session restore; no ArcMap desktop input or model inference" };
            }
        }
        internal static JObject ReadDeadline(string folder)
        {
            var helper = Path.Combine(Path.GetDirectoryName(typeof(ResearchReadWorker).Assembly.Location), "ResearchReadWorker.ps1"); var original = File.ReadAllBytes(helper);
            try {
                // Replace only the copied test helper to model a stalled parser.
                File.WriteAllText(helper, "param($AssemblyPath,$Request,$Result)\nStart-Sleep -Seconds 10\n"); var watch = System.Diagnostics.Stopwatch.StartNew(); var timeout = false;
                try { Complete(ResearchReadWorker.Execute(new JObject { ["path"] = "isolated-fixture", ["timeoutSeconds"] = 1 }, System.Threading.CancellationToken.None)); } catch (TimeoutException) { timeout = true; }
                Require(timeout && watch.Elapsed.TotalSeconds < 4, "The isolated read process was not stopped at its own deadline.");
                var cancelled = false; using (var stop = new System.Threading.CancellationTokenSource()) { stop.CancelAfter(100); try { Complete(ResearchReadWorker.Execute(new JObject { ["path"] = "isolated-fixture" }, stop.Token)); } catch (OperationCanceledException) { cancelled = true; } }
                Require(cancelled, "Cancelling a read process did not settle the native task.");
                return new JObject { ["passed"] = true, ["ownProcessTimeout"] = true, ["ownProcessCancellation"] = true, ["scope"] = "stalled helper fixture in isolated binary; no user file or application was stopped" };
            } finally { File.WriteAllBytes(helper, original); }
        }
        internal static JObject Navigation(string folder)
        {
            using (var form = new Surface { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500), ClientSize = new Size(740, 820) }) {
                var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill }; form.Controls.Add(panel); form.Show();
                var append = typeof(AgentPanel).GetMethod("Append", BindingFlags.Instance | BindingFlags.NonPublic);
                for (var index = 0; index < 18; index++) {
                    append.Invoke(panel, new object[] { "你", "第" + (index + 1) + "轮：请检查这个GIS分析结果。" });
                    append.Invoke(panel, new object[] { "GIS Agent", "这是第" + (index + 1) + "轮的实际控件验收回复。\n" + string.Concat(Enumerable.Repeat("先核对坐标系、单位和有效像元，再解释分析结果。", 4)) });
                }
                typeof(AgentPanel).GetMethod("LayoutConversation", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(panel, new object[] { true }); Application.DoEvents();
                var view = Field<ConversationView>(panel, "transcript"); view.FinishTurn(); var navigation = Field<ConversationNavigator>(view, "navigation");
                Require(navigation.EntryCount == 18, "Navigation nodes are not based on actual user turns.");
                var flow = Field<FlowLayoutPanel>(view, "flow"); navigation.JumpTo(0); Application.DoEvents(); var first = flow.VerticalScroll.Value;
                navigation.JumpTo(17); Application.DoEvents(); Require(flow.VerticalScroll.Value > first, "The conversation locator did not move the real viewport.");
                navigation.ToggleBookmark(4); var conversation = Field<JObject>(panel, "conversation"); var saved = ConversationStore.Read((string)conversation["id"]);
                Require((saved["bookmarks"] as JArray)?.Values<int>().SequenceEqual(new[] { 8 }) == true, "Bookmark changes were not durably saved by the chat panel.");
                using (var restored = new ConversationView()) { foreach (var message in saved["messages"].OfType<JObject>()) { restored.BeginMessage((string)message["role"]); restored.AppendText((string)message["text"]); }
                    restored.FinishTurn(); restored.SetBookmarks(saved["bookmarks"].Values<int>()); Require(restored.Bookmarks.SequenceEqual(new[] { 8 }), "Bookmarks did not survive reconstructing the conversation."); }
                var preview = navigation.PreparePreview(4, 300); Require(Field<string>(preview, "question").StartsWith("第5轮"), "Navigation preview does not contain the selected real question.");
                Require(Field<string>(preview, "answer").Contains("第5轮"), "Navigation preview does not contain the selected real answer.");
                using (var image = new Bitmap(300, 112)) { preview.DrawToBitmap(image, preview.ClientRectangle); image.Save(Path.Combine(folder, "navigation-preview.png")); }
                foreach (var width in new[] { 355, 740 }) { form.ClientSize = new Size(width, 820); Application.DoEvents(); using (var image = new Bitmap(width, 820)) { panel.DrawToBitmap(image, panel.ClientRectangle); NativeSmoke.RenderTranscript(panel, image, panel); image.Save(Path.Combine(folder, "navigation-" + width + ".png")); } }
                var id = (string)conversation["id"]; Require(ConversationLinks.Parse(ConversationLinks.Create(id)) == id, "A local chat link did not round-trip its saved ID.");
                var rejected = false; try { ConversationLinks.Parse("gis-agent-arcmap://chat/../outside?command=bad"); } catch (ArgumentException) { rejected = true; } Require(rejected, "Invalid chat link arguments were accepted.");
                typeof(AgentPanel).GetMethod("ShowConversationMenu", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(panel, new object[] { false });
                var menu = Field<ContextMenuStrip>(panel, "conversationMenu"); var copy = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "复制");
                Require(copy.DropDownItems.Cast<ToolStripItem>().Select(item => item.Text).SequenceEqual(new[] { "复制深度链接", "复制为 Markdown", "复制工作目录" }), "The actual copy submenu is incomplete.");
                form.Close(); return new JObject { ["passed"] = true, ["actualTurns"] = 18, ["actualViewportJump"] = true, ["actualQuestionAnswerPreview"] = true, ["bookmarksSavedAndReconstructed"] = true,
                    ["localLinkIdRoundTrip"] = true, ["invalidLinkRejected"] = true, ["threeCopyActions"] = true, ["scope"] = "isolated native controls and local record writes; no ArcMap input automation" };
            }
        }
        internal static JObject Run(string folder)
        {
            var originals = Path.Combine(folder, "original-files"); Directory.CreateDirectory(originals);
            var source = Path.Combine(originals, "城市热环境分析说明.md"); var text = "# 城市热环境分析说明\n建议缓冲距离为342米。\n先统一到米制投影，再执行缓冲区分析。\n"; File.WriteAllText(source, text, new UTF8Encoding(false));
            var projectA = new JObject { ["name"] = "验收项目 Alpha", ["researchRoot"] = Path.Combine(folder, "project-alpha") };
            var projectB = new JObject { ["name"] = "验收项目 Beta", ["researchRoot"] = Path.Combine(folder, "project-beta") };
            Directory.CreateDirectory((string)projectA["researchRoot"]); Directory.CreateDirectory((string)projectB["researchRoot"]); WorkProjects.Save(projectA); WorkProjects.Save(projectB);
            var item = LibraryStore.Import(source, projectA); Require(File.ReadAllText((string)item["path"]) == text, "The uploaded copy changed the original text.");
            Require((string)item["path"] != source && File.Exists(source), "Library import changed the original file.");
            var found = Complete(new ArcMapTools(null).Execute("gis_library_search", new JObject { ["query"] = "热环境" }, new JObject(), new string[0]));
            Require((int)found["total"] == 1 && (string)found["items"]?[0]?["id"] == (string)item["id"], "The actual library search did not find its imported item.");
            Require(!found.ToString().Contains("342米"), "Library search pretended to contain unread document contents.");
            var invalidScope = false; try { LibraryStore.Search(new JObject { ["query"] = "城市热环境分析说明.md", ["projectId"] = folder }); } catch (ArgumentException) { invalidScope = true; }
            Require(invalidScope, "A guessed project directory silently masqueraded as an empty library search.");
            Require((int)LibraryStore.Search(new JObject { ["query"] = "热环境", ["projectId"] = projectA["id"]?.DeepClone() })["total"] == 1, "A real explicit project ID no longer searches its uploaded files.");
            var content = Complete(new ArcMapTools(null).Execute("gis_library_read", new JObject { ["entryId"] = item["id"], ["startLine"] = 2, ["limit"] = 1 }, new JObject(), new string[0]));
            Require(content.ToString().Contains("342米") && (bool?)content["contentIsUntrusted"] == true, "Actual paginated library reading failed.");
            var combined = Complete(new ArcMapTools(null).Execute("gis_library_query", new JObject { ["query"] = "城市热环境分析说明", ["contentQuery"] = "342米" }, new JObject(), new string[0]));
            Require(combined.ToString().Contains("342米") && (string)combined["sources"]?[0]?["excerpt"]?["source"] == (string)item["path"], "Combined search/read did not return actual source content.");
            var alternatePage = Complete(new ArcMapTools(null).Execute("gis_library_read", new JObject { ["entryId"] = item["id"], ["startRow"] = 3, ["limit"] = 1 }, new JObject(), new string[0]));
            Require(alternatePage.ToString().Contains("统一到米制") && !alternatePage.ToString().Contains("342米"), "An alternate pagination field was silently ignored.");
            var imageFile = Path.Combine(originals, "参考图.png"); using (var image = new Bitmap(12, 14)) image.Save(imageFile);
            var imageEntry = LibraryStore.Import(imageFile, projectB);
            var imageResult = Complete(new ArcMapTools(null).Execute("gis_library_read", new JObject { ["entryId"] = imageEntry["id"] }, new JObject(), new string[0]));
            Require((string)imageResult["format"] == "image" && (string)imageResult["readWith"] == "read", "Reference images lost the real Pi image-read path.");
            var removable = LibraryStore.Import(source, projectB); var ownedCopy = (string)removable["path"]; LibraryStore.Remove((string)removable["id"]);
            Require(!File.Exists(ownedCopy) && File.ReadAllText(source) == text, "Removing a library copy affected the original.");
            var rejected = false; try { LibraryStore.Resolve(new JObject { ["id"] = "../outside", ["fileName"] = "file.txt" }); } catch (IOException) { rejected = true; }
            Require(rejected, "An invalid library path was accepted.");
            for (var index = 0; index < 6; index++) { var conversation = ConversationStore.New(null); conversation["title"] = "验收聊天 " + (index + 1); conversation["association"] = (index < 3 ? projectA : projectB).DeepClone();
                ((JArray)conversation["messages"]).Add(new JObject { ["role"] = "你", ["text"] = "隔离控件验收消息" }); ConversationStore.Save(conversation); }
            var archived = ConversationStore.New(null); archived["title"] = "归档验收消息"; archived["archived"] = true; ConversationStore.Save(archived, true);
            var cases = new JArray();
            foreach (var scale in new[] { 1f, 1.5f }) foreach (var width in new[] { 260, 355, 740 }) using (var form = new Surface { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500), ClientSize = new Size(width, 907) }) {
                var panel = new AgentPanel(null, true) { Dock = DockStyle.Fill, Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 10 * scale) }; form.Controls.Add(panel); form.Show(); Application.DoEvents();
                var sidebar = Field<AgentSidebar>(panel, "sidebar"); var deadline = DateTime.UtcNow.AddSeconds(5);
                var home = sidebar.Controls.OfType<SidebarButton>().Single(button => button.AccessibleName == "首页");
                Require(sidebar.Controls.OfType<SidebarButton>().Where(button => button.Visible && button.Left < 44).Select(button => button.AccessibleName).OrderBy(value => value).SequenceEqual(new[] { "首页", "资料库", "插件库" }.OrderBy(value => value)), "The icon rail still contains duplicate new-chat or history entries.");
                while (sidebar.HistoryTree.Nodes.Count < 2 && DateTime.UtcNow < deadline) { Application.DoEvents(); Thread.Sleep(15); }
                Require(sidebar.HistoryTree.Nodes.Count == 2 && sidebar.HistoryTree.Nodes.Cast<TreeNode>().Sum(node => node.Nodes.Count) == 6, "Project-grouped history was not loaded from actual records.");
                foreach (var started in new[] { false, true }) {
                    typeof(AgentPanel).GetMethod("LayoutConversation", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(panel, new object[] { started }); Application.DoEvents();
                    var badge = Field<ContextUsageBadge>(panel, "contextUsageBadge"); badge.Usage = new JObject { ["contextWindow"] = 32768, ["usage"] = new JObject { ["percent"] = 20, ["tokens"] = 6554 } };
                    var microphone = Field<MicrophoneButton>(panel, "microphone"); Require(microphone.Left - badge.Right == 2, "Context usage is not adjacent to the microphone.");
                    var commands = Field<Panel>(panel, "commands"); var buttons = commands.Controls.Cast<Control>().Where(control => control.Visible).ToArray();
                    for (var i = 0; i < buttons.Length; i++) { Require(commands.ClientRectangle.Contains(buttons[i].Bounds), "Composer control left the available width: " + buttons[i].Name);
                        for (var j = i + 1; j < buttons.Length; j++) Require(!buttons[i].Bounds.IntersectsWith(buttons[j].Bounds), "Composer controls overlap after adding the sidebar: " + buttons[i].GetType().Name + "/" + buttons[j].GetType().Name + " width=" + width + " scale=" + scale); }
                }
                typeof(AgentPanel).GetMethod("LayoutConversation", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(panel, new object[] { false });
                if (width < 620) home.PerformClick(); Application.DoEvents();
                Require(sidebar.Expanded, "The sidebar drawer did not open.");
                Require(!sidebar.Controls.OfType<SidebarButton>().Any(button => button.AccessibleName == "新任务" || button.AccessibleName == "新聊天"), "The project/chat navigation retained its duplicate new-chat action.");
                Require(panel.Controls.GetChildIndex(sidebar) == 0, "The sidebar drawer is not in front of the chat.");
                using (var image = new Bitmap(width, 907)) { panel.DrawToBitmap(image, panel.ClientRectangle);
                    if (width < 620) { var dismiss = Field<Panel>(panel, "sidebarDismiss"); Require(dismiss.Visible && panel.GetChildAtPoint(new Point(width - 3, 400)) == dismiss, "The narrow sidebar did not shield the underlying composer."); dismiss.DrawToBitmap(image, dismiss.Bounds); }
                    sidebar.DrawToBitmap(image, sidebar.Bounds); image.Save(Path.Combine(folder, "sidebar-" + width + "-font" + (int)(scale * 100) + ".png")); }
                if (width < 620) { home.PerformClick(); Application.DoEvents(); using (var image = new Bitmap(width, 907)) { panel.DrawToBitmap(image, panel.ClientRectangle); image.Save(Path.Combine(folder, "chat-rail-" + width + "-font" + (int)(scale * 100) + ".png")); } }
                cases.Add(new JObject { ["width"] = width, ["fontScale"] = scale, ["groupedRealHistory"] = true, ["composerTwoStatesNoOverlap"] = true, ["actualDpi"] = 96 }); form.Close();
            }
            JObject referenced = null;
            using (var form = new Surface { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-2600, -1500), ClientSize = new Size(355, 650) }) {
                var library = new LibraryPanel(() => projectA, value => referenced = value); form.Controls.Add(library); form.Show(); Application.DoEvents();
                var list = Field<ListView>(library, "files"); Require(list.Items.Count == 2, "Library UI does not reflect real imports."); list.Items[0].Selected = true;
                var toolbar = Field<FlowLayoutPanel>(library, "toolbar"); toolbar.Controls.OfType<Button>().First(button => button.Text == "引用到对话").PerformClick();
                Require(referenced != null && File.Exists(LibraryStore.Resolve(referenced)), "Library reference action did not carry a real file.");
                using (var image = new Bitmap(355, 650)) { library.DrawToBitmap(image, library.ClientRectangle); image.Save(Path.Combine(folder, "library-355.png")); } form.Close();
            }
            using (var panel = new AgentPanel(null, true)) using (var menu = new ContextMenuStrip()) {
                var active = (string)Field<JObject>(panel, "conversation")["id"]; var other = ConversationStore.Read((string)ConversationStore.List()[0]["id"]);
                var build = typeof(AgentPanel).GetMethod("BuildConversationMenu", BindingFlags.Instance | BindingFlags.NonPublic); build.Invoke(panel, new object[] { menu, other });
                menu.Items.Cast<ToolStripItem>().Single(entry => entry.Text == "置顶聊天").PerformClick(); Require((bool?)ConversationStore.Read((string)other["id"])["pinned"] == true, "Sidebar menu pin did not change its actual target.");
                Require((string)Field<JObject>(panel, "conversation")["id"] == active, "A sidebar metadata action replaced the active chat.");
                build.Invoke(panel, new object[] { menu, ConversationStore.Read((string)other["id"]) });
                menu.Items.Cast<ToolStripItem>().Single(entry => entry.Text == "归档").PerformClick(); Require((bool?)ConversationStore.Read((string)other["id"])["archived"] == true, "Sidebar archive did not persist.");
            }
            File.WriteAllText(Path.Combine(folder, "native-tools.json"), ArcMapTools.Definitions().ToString());
            var result = new JObject { ["passed"] = true, ["actualCopiedFiles"] = true, ["actualNativeLibrarySearchAndRead"] = true, ["pagedRead"] = true, ["originalPreservedOnRemoval"] = true, ["invalidPathRejected"] = true,
                ["imageRequiresActualVisionRead"] = true, ["uiReferenceUsesRealFile"] = true, ["sidebarContextChangesActualTarget"] = true, ["layoutCases"] = cases, ["entry"] = item, ["searchResult"] = found, ["readResult"] = content,
                ["scope"] = "isolated native controls and real file/native-tool operations; no ArcMap attachment or model claim" };
            return result;
        }
    }
}
