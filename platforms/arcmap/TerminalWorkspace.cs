using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class TerminalWorkspace : UserControl
    {
        private static readonly string[] shellIds = { "cmd", "powershell", "git-bash", "wsl" };
        private readonly ComboBox shells = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
        private readonly Panel body = new Panel { Dock = DockStyle.Fill };
        private readonly Label error = new Label { Dock = DockStyle.Top, Height = 44, AutoEllipsis = true, Visible = false, Padding = new Padding(8) };
        private readonly TaskCompletionSource<EmbeddedTerminal> ready = new TaskCompletionSource<EmbeddedTerminal>();
        private readonly string directory;
        private readonly Func<IDictionary<string, string>> environment;
        private EmbeddedTerminal current;
        private string currentShell;
        private bool changing, closed;
        internal Task<EmbeddedTerminal> Ready => ready.Task;
        internal bool Running => current?.Running == true;

        internal TerminalWorkspace(string directory, Action<Control, string> open, Func<IDictionary<string, string>> environment)
        {
            this.directory = directory; this.environment = environment; BackColor = SystemColors.Window;
            var toolbar = new Panel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(8, 5, 8, 5), BackColor = Color.FromArgb(248, 250, 252) };
            toolbar.Paint += (_, e) => { using (var pen = new Pen(Color.FromArgb(226, 232, 240))) e.Graphics.DrawLine(pen, 0, toolbar.Height - 1, toolbar.Width, toolbar.Height - 1); };
            shells.Items.AddRange(new object[] { "CMD", "PowerShell", "Git Bash", "WSL" });
            shells.SelectedIndex = Math.Max(0, Array.IndexOf(shellIds, (string)AgentSettings.ReadPreferences()["terminal"]?["shell"] ?? "cmd"));
            shells.Location = new Point(8, 6);
            var agents = new Button { Text = "启动 AI CLI…", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = SystemColors.Window, ForeColor = Color.FromArgb(51, 65, 85), Margin = Padding.Empty };
            agents.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            agents.Location = new Point(shells.Right + 8, 5);
            var dirHint = new Label { Text = directory, AutoEllipsis = true, ForeColor = Color.FromArgb(100, 116, 139), TextAlign = ContentAlignment.MiddleRight, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            toolbar.Resize += (_, __) => {
                var left = agents.Right + 10;
                dirHint.SetBounds(left, 6, Math.Max(0, toolbar.Width - left - 10), 24);
                dirHint.Visible = dirHint.Width > 80;
            };
            agents.Click += (_, e) => open(new AgentTerminalLauncher(directory, open, environment), "AI CLI");
            toolbar.Controls.AddRange(new Control[] { shells, agents, dirHint });
            Controls.Add(body); Controls.Add(error); Controls.Add(toolbar);
            Load += async (_, e) => await SwitchShell();
            shells.SelectedIndexChanged += async (_, e) => { if (IsHandleCreated) await SwitchShell(); };
        }

        private async Task SwitchShell()
        {
            if (changing || closed || shells.SelectedIndex < 0) return;
            var id = shellIds[shells.SelectedIndex]; if (id == currentShell) return;
            if (Running && MessageBox.Show(this, "切换终端将结束当前会话及其子进程，继续吗？", "切换终端", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) {
                changing = true; shells.SelectedIndex = Array.IndexOf(shellIds, currentShell); changing = false; return;
            }
            changing = true; shells.Enabled = false;
            try {
                var next = await CreateShell(id, directory, environment());
                if (closed) { next.Dispose(); return; }
                if (current != null) { body.Controls.Remove(current); current.Dispose(); }
                current = next; currentShell = id; error.Visible = false; next.Dock = DockStyle.Fill; body.Controls.Add(next); ready.TrySetResult(next);
            } catch (Exception failure) {
                if (!closed) { error.Text = "终端无法打开：" + failure.Message; error.Visible = true; if (currentShell != null) shells.SelectedIndex = Array.IndexOf(shellIds, currentShell); }
                ready.TrySetException(failure);
            } finally { changing = false; if (!closed) shells.Enabled = true; }
        }

        internal static async Task<EmbeddedTerminal> CreateShell(string id, string directory, IDictionary<string, string> environment)
        {
            var preferences = AgentSettings.ReadPreferences(); var selected = preferences["terminal"] as JObject;
            var custom = (string)preferences["terminalPaths"]?[id];
            if ((string)selected?["shell"] == id) custom = (string)selected?["path"] ?? custom;
            string binary;
            if (!string.IsNullOrWhiteSpace(custom)) binary = Path.GetFullPath(custom);
            else if (id == "cmd") binary = AgentCliCatalog.CommandPromptPath();
            else if (id == "powershell") binary = AgentCliCatalog.PowerShellPath();
            else using (var runtime = new RuntimeClient()) {
                await runtime.WaitUntilReady(); var available = (await runtime.Request("list_shells"))["result"]?["shells"] as JArray;
                var shell = available?.OfType<JObject>().FirstOrDefault(value => (string)value["id"] == id);
                if ((bool?)shell?["available"] != true) throw new InvalidOperationException((string)shell?["reason"] ?? "未检测到该终端。");
                binary = (string)shell["path"];
            }
            var system32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32") + Path.DirectorySeparatorChar;
            if (!Environment.Is64BitProcess && Environment.Is64BitOperatingSystem && binary.StartsWith(system32, StringComparison.OrdinalIgnoreCase))
                binary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative", binary.Substring(system32.Length));
            if (!File.Exists(binary)) throw new FileNotFoundException("终端路径不存在，请在设置中检查。", binary);
            var arguments = id == "cmd" ? "/d /k chcp 65001>nul" : id == "powershell" ? "-NoLogo -NoProfile -NoExit" : id == "git-bash" ? "--login -i" : "--cd " + TerminalDialog.Quote(directory);
            if (id == "wsl" && (string)selected?["shell"] == id && !string.IsNullOrWhiteSpace((string)selected["distribution"])) arguments = "--distribution " + TerminalDialog.Quote((string)selected["distribution"]) + " " + arguments;
            return new EmbeddedTerminal(binary, arguments, directory, environment);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { closed = true; ready.TrySetCanceled(); }
            base.Dispose(disposing);
        }
    }
}
