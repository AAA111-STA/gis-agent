using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class TerminalDialog : Form
    {
        private readonly ComboBox shell = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly RichTextBox output = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = true, WordWrap = false, Font = new Font(FontFamily.GenericMonospace, 9), BackColor = SystemColors.Window };
        private readonly TextBox command = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, AccessibleName = "终端命令" };
        private readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = SystemColors.GrayText };
        private readonly Button run = new Button { Text = "运行", AutoSize = true };
        private readonly Button interactive = new Button { Text = "打开交互终端", AutoSize = true };
        private readonly JObject project, preferred;
        private RuntimeClient client;
        private string runId, directory;
        private JArray profiles = new JArray();
        private string prefix = "";
        internal TerminalDialog(JObject projectContext, JObject selection)
        {
            project = projectContext; preferred = selection ?? new JObject { ["shell"] = "cmd" };
            Text = "Monster Hero GIS Agent 终端"; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(670, 480); MinimumSize = new Size(500, 380); StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 5 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.Controls.Add(shell, 0, 0); layout.Controls.Add(interactive, 1, 0); layout.Controls.Add(status, 0, 1); layout.SetColumnSpan(status, 2);
            layout.Controls.Add(output, 0, 2); layout.SetColumnSpan(output, 2); layout.Controls.Add(command, 0, 3); layout.SetColumnSpan(command, 2);
            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 7, 0, 0) };
            commands.Controls.Add(run); var close = new Button { Text = "关闭", AutoSize = true }; close.Click += (_, e) => Close(); commands.Controls.Add(close);
            layout.Controls.Add(commands, 0, 4); layout.SetColumnSpan(commands, 2); Controls.Add(layout);
            run.Enabled = interactive.Enabled = false;
            Shown += async (_, e) => await Connect(); run.Click += async (_, e) => await RunOrStop();
            command.KeyDown += async (_, e) => { if (e.Control && e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; if (runId == null) await RunOrStop(); } };
            interactive.Click += (_, e) => OpenInteractive();
            FormClosing += (_, e) => { if (runId != null && MessageBox.Show(this, "终端命令仍在运行，停止并关闭吗？", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) e.Cancel = true; };
        }
        private async Task Connect()
        {
            try {
                client = new RuntimeClient(); client.EventReceived += value => { if (!IsDisposed && IsHandleCreated) try { BeginInvoke(new Action(() => Receive(value))); } catch (InvalidOperationException) { } };
                await client.WaitUntilReady();
                var init = await client.Request("initialize", new JObject { ["host"] = new JObject { ["application"] = "arcmap-user-terminal" }, ["project"] = project, ["tools"] = new JArray(), ["terminal"] = preferred });
                directory = (string)init["result"]?["cwd"];
                profiles = (await client.Request("list_shells"))["result"]?["shells"] as JArray ?? new JArray();
                foreach (var item in profiles.OfType<JObject>()) shell.Items.Add(new ShellItem(item));
                shell.SelectedItem = shell.Items.Cast<ShellItem>().FirstOrDefault(item => (string)item.Value["id"] == (string)preferred["shell"]) ?? shell.Items.Cast<ShellItem>().FirstOrDefault();
                status.Text = "工作目录：" + directory; output.Text = "每条命令从此工作目录启动。Ctrl+Enter运行；需要持续Shell状态或交互程序时，点击“打开交互终端”。\n";
                run.Enabled = interactive.Enabled = true;
            } catch (Exception error) { if (!IsDisposed) status.Text = error.Message; }
        }
        private JObject Selection()
        {
            var value = (shell.SelectedItem as ShellItem)?.Value;
            if (value == null) throw new InvalidOperationException("请选择终端。");
            var selected = new JObject { ["shell"] = value["id"] };
            if ((string)value["id"] == (string)preferred["shell"]) {
                if (!string.IsNullOrWhiteSpace((string)preferred["path"])) selected["path"] = preferred["path"];
                if (!string.IsNullOrWhiteSpace((string)preferred["distribution"])) selected["distribution"] = preferred["distribution"];
            }
            if ((bool?)value["available"] != true && selected["path"] == null) throw new InvalidOperationException((string)value["reason"] ?? "终端不可用。");
            return selected;
        }
        private async Task RunOrStop()
        {
            try {
                if (runId != null) { await client.Request("abort_terminal"); return; }
                if (string.IsNullOrWhiteSpace(command.Text)) return;
                var selection = Selection(); runId = Guid.NewGuid().ToString("N"); prefix = output.Text + "\n> " + command.Text + "\n";
                shell.Enabled = command.Enabled = interactive.Enabled = false; run.Text = "停止";
                await client.Request("start_terminal", new JObject { ["command"] = command.Text, ["terminal"] = selection }, runId);
            } catch (Exception error) { status.Text = error.Message; Finish(); }
        }
        private void Receive(JObject value)
        {
            if (IsDisposed || (string)value["terminalId"] != runId) return;
            if ((string)value["event"] == "terminal_output" || (string)value["event"] == "terminal_end") {
                output.Text = prefix + Regex.Replace((string)value["text"] ?? (string)value["error"] ?? "", "\u001B\\[[0-?]*[ -/]*[@-~]", ""); output.SelectionStart = output.TextLength; output.ScrollToCaret();
            }
            if ((string)value["event"] == "terminal_end") { status.Text = (bool?)value["aborted"] == true ? "已停止" : (bool?)value["success"] == true ? "命令已完成 · " + directory : "命令未完成"; Finish(); }
        }
        private void Finish() { runId = null; run.Text = "运行"; shell.Enabled = command.Enabled = interactive.Enabled = true; }
        private void OpenInteractive()
        {
            try {
                var selection = Selection(); var item = (shell.SelectedItem as ShellItem).Value;
                var path = (string)selection["path"] ?? (string)item["path"];
                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var system32 = Path.Combine(windows, "System32") + Path.DirectorySeparatorChar;
                if (Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess && path.StartsWith(system32, StringComparison.OrdinalIgnoreCase)) {
                    var native = Path.Combine(windows, "Sysnative", path.Substring(system32.Length)); if (File.Exists(native)) path = native;
                }
                var id = (string)selection["shell"];
                var arguments = id == "powershell" ? "-NoExit" : id == "cmd" ? "/k" : id == "git-bash" ? "--login -i" : "--cd " + Quote(directory);
                if (id == "wsl" && selection["distribution"] != null) arguments = "--distribution " + Quote((string)selection["distribution"]) + " " + arguments;
                Process.Start(new ProcessStartInfo(path, arguments) { WorkingDirectory = directory, UseShellExecute = true });
            } catch (Exception error) { status.Text = error.Message; }
        }
        internal static string Quote(string value)
        {
            var result = new StringBuilder("\""); var slashes = 0;
            foreach (var character in value) {
                if (character == '\\') { slashes++; continue; }
                result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes); result.Append(character); slashes = 0;
            }
            result.Append('\\', slashes * 2); return result.Append('"').ToString();
        }
        protected override void Dispose(bool disposing) { var font = disposing ? output.Font : null; if (disposing) client?.Dispose(); base.Dispose(disposing); font?.Dispose(); }
        private sealed class ShellItem { internal readonly JObject Value; internal ShellItem(JObject value) { Value = value; } public override string ToString() => (string)Value["name"] + ((bool?)Value["available"] == true ? "" : "（不可用）"); }
    }
}
