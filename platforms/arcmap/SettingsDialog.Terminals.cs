using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class SettingsDialog
    {
        private readonly ComboBox terminalShell = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox terminalPath = new TextBox { Dock = DockStyle.Fill, AccessibleName = "可选自定义终端路径" };
        private readonly TextBox terminalDistribution = new TextBox { Dock = DockStyle.Top, AccessibleName = "WSL发行版" };
        private readonly Label terminalInfo = Note("正在检测本机终端…");
        private readonly Label distributionCaption = Note("WSL发行版（留空使用默认发行版）");
        private readonly string[] terminalIds = { "cmd", "powershell", "git-bash", "wsl" };
        private JObject terminalPaths = new JObject();
        private JArray detectedShells = new JArray();
        private string previousShell;
        private JObject TerminalPaths { get { if (previousShell != null) terminalPaths[previousShell] = terminalPath.Text.Trim(); return (JObject)terminalPaths.DeepClone(); } }
        private JObject TerminalValue {
            get { var value = new JObject { ["shell"] = terminalIds[Math.Max(0, terminalShell.SelectedIndex)] };
                if (!string.IsNullOrWhiteSpace(terminalPath.Text)) value["path"] = terminalPath.Text.Trim();
                if (terminalShell.SelectedIndex == 3 && !string.IsNullOrWhiteSpace(terminalDistribution.Text)) value["distribution"] = terminalDistribution.Text.Trim(); return value; }
        }
        internal JObject SelectedTerminal => TerminalValue;
        private void InitializeTerminals(TableLayoutPanel page, JObject preferences, Func<Task<JArray>> discovery)
        {
            terminalPaths = preferences["terminalPaths"] as JObject == null ? new JObject() : (JObject)preferences["terminalPaths"].DeepClone();
            var saved = preferences["terminal"] as JObject ?? new JObject { ["shell"] = "cmd" };
            Section(page, "终端 Shell"); terminalShell.Items.AddRange(new object[] { "CMD", "PowerShell", "Git Bash", "WSL" });
            terminalShell.SelectedIndex = Math.Max(0, Array.IndexOf(terminalIds, (string)saved["shell"] ?? "cmd"));
            previousShell = terminalIds[terminalShell.SelectedIndex]; terminalPath.Text = (string)saved["path"] ?? (string)terminalPaths[previousShell] ?? "";
            terminalDistribution.Text = (string)saved["distribution"] ?? ""; Add(page, terminalShell); Add(page, terminalInfo);
            Add(page, Note("可选自定义路径；留空自动检测当前电脑。"));
            var pathRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 }; pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var browse = new Button { Text = "浏览…", AutoSize = true }; browse.Click += (_, e) => { using (var picker = new OpenFileDialog { Filter = "终端可执行文件 (*.exe)|*.exe", CheckFileExists = true }) if (picker.ShowDialog(this) == DialogResult.OK) terminalPath.Text = picker.FileName; };
            pathRow.Controls.Add(terminalPath, 0, 0); pathRow.Controls.Add(browse, 1, 0); Add(page, pathRow);
            Add(page, distributionCaption); Add(page, terminalDistribution); Add(page, OpenButton("打开终端…", "terminal"));
            terminalShell.SelectedIndexChanged += (_, e) => {
                if (previousShell != null) terminalPaths[previousShell] = terminalPath.Text.Trim();
                previousShell = terminalIds[terminalShell.SelectedIndex]; terminalPath.Text = (string)terminalPaths[previousShell] ?? ""; DescribeTerminal();
            };
            DescribeTerminal();
            Shown += async (_, e) => {
                try {
                    detectedShells = discovery == null ? await DetectTerminals() : await discovery();
                    if (!IsDisposed) DescribeTerminal();
                } catch (Exception error) { if (!IsDisposed) terminalInfo.Text = "自动检测未完成：" + error.Message; }
            };
        }
        private void DescribeTerminal()
        {
            terminalDistribution.Visible = distributionCaption.Visible = terminalShell.SelectedIndex == 3;
            var info = detectedShells.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == terminalIds[Math.Max(0, terminalShell.SelectedIndex)]);
            terminalInfo.Text = info == null ? "终端可用性待检测" : (bool?)info["available"] == true ? "已检测到：" + (string)info["path"] : (string)info["reason"] ?? "未检测到可用终端";
        }
        private static async Task<JArray> DetectTerminals()
        {
            using (var client = new RuntimeClient()) { await client.WaitUntilReady(); return (await client.Request("list_shells"))["result"]?["shells"] as JArray ?? new JArray(); }
        }
    }
}
