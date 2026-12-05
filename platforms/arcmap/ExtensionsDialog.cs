using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class ExtensionsDialog : Form
    {
        private readonly RuntimeClient runtime;
        private JArray servers;
        private readonly Action<JArray> saveServers;
        private readonly ListView skills = List();
        private readonly ListView mcp = List();
        private readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(12, 5, 12, 0) };
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private bool working;

        internal ExtensionsDialog(RuntimeClient runtime, JArray servers, Action<JArray> saveServers)
        {
            this.runtime = runtime;
            this.servers = (JArray)servers.DeepClone();
            this.saveServers = saveServers;
            Text = "插件库 · Skills 与 MCP";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(650, 450);
            MinimumSize = new Size(520, 350);
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            var skillPage = Page("Skills", skills, new[] {
                Button("安装本地 Skill…", InstallLocal), Button("从 Git 安装…", InstallGit),
                Button("启用 / 停用", ToggleSkill), Button("移除", RemoveSkill),
            });
            var mcpPage = Page("MCP", mcp, new[] {
                Button("添加服务…", () => EditMcp(false)), Button("安装 npm 包…", InstallPackage),
                Button("编辑", () => EditMcp(true)), Button("启用 / 停用", ToggleMcp), Button("移除", RemoveMcp),
            });
            tabs.TabPages.Add(skillPage); tabs.TabPages.Add(mcpPage);
            Controls.Add(tabs); Controls.Add(status);
            var runtimeSettings = new Button { Text = "运行组件设置…", Dock = DockStyle.Bottom, Height = 30 };
            runtimeSettings.Click += (_, e) => { using (var dialog = new RuntimeLocationDialog()) dialog.ShowDialog(this); };
            Controls.Add(runtimeSettings);
            Shown += async (_, args) => await Work(RefreshLists);
            FormClosing += (_, args) => { if (working) args.Cancel = true; };
        }

        private static ListView List()
        {
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
                MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.FixedSingle };
            list.Columns.Add("名称", 160); list.Columns.Add("状态", 85); list.Columns.Add("说明 / 工具", 350);
            list.Resize += (_, args) => list.Columns[2].Width = Math.Max(130, list.ClientSize.Width - 250);
            return list;
        }

        private static TabPage Page(string title, ListView list, Control[] buttons)
        {
            var page = new TabPage(title) { Padding = new Padding(10), UseVisualStyleBackColor = true };
            var commands = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 72, Padding = new Padding(0, 10, 0, 0), WrapContents = true };
            commands.Controls.AddRange(buttons);
            page.Controls.Add(list); page.Controls.Add(commands);
            return page;
        }

        private Button Button(string title, Func<Task> action)
        {
            var button = new Button { Text = title, AutoSize = true, Padding = new Padding(5, 2, 5, 2), Margin = new Padding(0, 0, 7, 6) };
            button.Click += async (_, args) => await Work(action);
            return button;
        }

        private async Task Work(Func<Task> action)
        {
            if (working) return;
            working = true; tabs.Enabled = false; status.Text = "正在处理…";
            try { await action(); status.Text = "就绪"; }
            catch (Exception error) { status.Text = error.Message; }
            finally { tabs.Enabled = true; working = false; }
        }

        private async Task<JObject> Request(string type, JObject body = null) =>
            (JObject)(await runtime.Request(type, body, timeoutSeconds: 240))["result"];

        private async Task RefreshLists()
        {
            var loaded = await Request("list_skills");
            skills.Items.Clear();
            foreach (var skill in loaded["skills"].OfType<JObject>())
            {
                var item = new ListViewItem((string)skill["name"]) { Tag = skill };
                item.SubItems.Add((bool?)skill["enabled"] == true ? "已启用" : "已停用");
                item.SubItems.Add((string)skill["description"]); skills.Items.Add(item);
            }
            var connected = await Request("list_mcp");
            mcp.Items.Clear();
            foreach (var server in connected["servers"].OfType<JObject>())
            {
                var item = new ListViewItem((string)server["name"]) { Tag = server };
                var state = (string)server["status"];
                item.SubItems.Add(state == "connected" ? "已连接" : state == "error" ? "连接失败" : "已停用");
                item.SubItems.Add((string)server["error"] ?? ((server["tools"] as JArray)?.Count ?? 0) + " 个工具");
                mcp.Items.Add(item);
            }
        }

        private static JObject Selected(ListView list) => list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as JObject;

        private async Task InstallLocal()
        {
            using (var picker = new FolderBrowserDialog { Description = "选择包含 SKILL.md 的技能目录", ShowNewFolderButton = false })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                await Request("install_skill", new JObject { ["skill"] = new JObject { ["source"] = picker.SelectedPath } });
                await RefreshLists();
            }
        }

        private async Task InstallGit()
        {
            using (var dialog = new ExtensionJsonDialog("从 Git 安装 Skill", new JObject {
                ["source"] = "https://github.com/owner/repository.git", ["subdirectory"] = "path/to/skill",
            }, "填写仓库地址和包含 SKILL.md 的相对目录。使用本机 Git，保留安装提交号。"))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                await Request("install_skill", new JObject { ["skill"] = dialog.Value }); await RefreshLists();
            }
        }

        private async Task ToggleSkill()
        {
            var item = Selected(skills); if (item == null) return;
            await Request("set_skill_enabled", new JObject { ["name"] = item["name"], ["enabled"] = (bool?)item["enabled"] != true });
            await RefreshLists();
        }

        private async Task RemoveSkill()
        {
            var item = Selected(skills); if (item == null) return;
            await Request("remove_skill", new JObject { ["name"] = item["name"] }); await RefreshLists();
        }

        private void StoreServer(JObject config)
        {
            var old = servers.OfType<JObject>().FirstOrDefault(item => (string)item["name"] == (string)config["name"]);
            if (old == null) servers.Add(config.DeepClone()); else old.Replace(config.DeepClone());
            AgentSettings.SaveMcpServers(servers); saveServers((JArray)servers.DeepClone());
        }

        private async Task EditMcp(bool editing)
        {
            var item = Selected(mcp);
            if (editing && item == null) return;
            var config = editing ? servers.OfType<JObject>().First(value => (string)value["name"] == (string)item["name"])
                : new JObject { ["name"] = "my-server", ["type"] = "stdio", ["command"] = "node", ["args"] = new JArray("C:/path/server.mjs"), ["enabled"] = true };
            using (var dialog = new ExtensionJsonDialog("MCP 服务", config,
                "stdio：command、args、env、cwd；HTTP：type=http、url、headers。凭据在本机加密保存。"))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var value = dialog.Value;
                if (editing && (string)value["name"] != (string)item["name"]) throw new ArgumentException("编辑时请保留服务名称，新增名称请使用添加服务。");
                try { await Request("configure_mcp", new JObject { ["server"] = value }); StoreServer(value); }
                catch
                {
                    var states = await Request("list_mcp");
                    if (states["servers"].Any(server => (string)server["name"] == (string)value["name"])) StoreServer(value);
                    await RefreshLists(); throw;
                }
                await RefreshLists();
            }
        }

        private async Task InstallPackage()
        {
            using (var dialog = new ExtensionJsonDialog("安装 MCP npm 包", new JObject {
                ["name"] = "my-server", ["package"] = "@scope/server@1.0.0", ["args"] = new JArray(), ["enabled"] = true,
            }, "填写固定版本 package@version，或本地 .tgz 路径；多入口包增加 bin 字段。安装不运行生命周期脚本。"))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var result = await Request("install_mcp", new JObject { ["package"] = dialog.Value });
                StoreServer((JObject)result["configuration"]); await RefreshLists();
                if (result["connectionError"]?.Type == JTokenType.String) throw new InvalidOperationException("包已安装，连接待修正：" + result["connectionError"]);
            }
        }

        private async Task ToggleMcp()
        {
            var item = Selected(mcp); if (item == null) return;
            var enabled = (bool?)item["enabled"] != true;
            var config = servers.OfType<JObject>().First(value => (string)value["name"] == (string)item["name"]);
            config["enabled"] = enabled;
            StoreServer(config);
            try { await Request("set_mcp_enabled", new JObject { ["name"] = item["name"], ["enabled"] = enabled }); }
            finally { await RefreshLists(); }
        }

        private async Task RemoveMcp()
        {
            var item = Selected(mcp); if (item == null) return;
            await Request("remove_mcp", new JObject { ["name"] = item["name"] });
            servers = new JArray(servers.Where(server => (string)server["name"] != (string)item["name"]));
            AgentSettings.SaveMcpServers(servers); saveServers((JArray)servers.DeepClone()); await RefreshLists();
        }
    }

    internal sealed class ExtensionJsonDialog : Form
    {
        private readonly TextBox editor = new TextBox { Dock = DockStyle.Fill, Multiline = true, AcceptsTab = true,
            ScrollBars = ScrollBars.Both, WordWrap = false };
        internal JObject Value { get; private set; }
        internal ExtensionJsonDialog(string title, JObject initial, string description)
        {
            Text = title; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent; Size = new Size(600, 430); MinimumSize = new Size(460, 340);
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            var help = new Label { Text = description, Dock = DockStyle.Top, Height = 55, Padding = new Padding(12, 8, 12, 4) };
            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 0) }; content.Controls.Add(editor);
            editor.Font = new Font(FontFamily.GenericMonospace, 10); editor.Text = initial.ToString();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 48, Padding = new Padding(8) };
            var apply = new Button { Text = "确定", AutoSize = true };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            apply.Click += (_, args) => { try { Value = JObject.Parse(editor.Text); DialogResult = DialogResult.OK; }
                catch (Exception error) { MessageBox.Show(this, error.Message, "配置格式", MessageBoxButtons.OK, MessageBoxIcon.Information); } };
            buttons.Controls.Add(apply); buttons.Controls.Add(cancel);
            Controls.Add(content); Controls.Add(buttons); Controls.Add(help); AcceptButton = apply; CancelButton = cancel;
        }
    }
}
