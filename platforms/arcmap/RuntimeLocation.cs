using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using Microsoft.Win32;

namespace GisAgent.ArcMap
{
    internal static class RuntimeLocation
    {
        private static string SettingsPath => Path.Combine(AgentSettings.Root, "ArcMap", "runtime.json");
        internal static JObject Read() => File.Exists(SettingsPath) ? JObject.Parse(File.ReadAllText(SettingsPath)) : new JObject();
        internal static void Save(JObject value) => AgentSettings.Save(SettingsPath, value);
        internal static string HostRoot
        {
            get {
                var directory = new DirectoryInfo(Path.GetDirectoryName(typeof(RuntimeLocation).Assembly.Location));
                if (directory.Parent?.Name != "AssemblyCache") return null;
                // Assembly.Location may preserve a logical junction path that
                // ArcMap's file layer does not resolve. The installer records
                // its already resolved physical directory for this host.
                var installed = Registry.GetValue(@"HKEY_CURRENT_USER\Software\GISAgent\ArcMap", "InstallRoot", null) as string;
                return !string.IsNullOrWhiteSpace(installed) && Path.IsPathRooted(installed) ? installed
                    : Path.Combine(directory.Parent.Parent.FullName, "GISAgent");
            }
        }
        internal static string SettingsRoot => HostRoot == null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GIS Agent") : Path.Combine(HostRoot, "settings");
        internal static string[] DefaultRoots() => new[] { HostRoot }.Concat(new[] {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local"),
        }.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => Path.Combine(path, "GISAgent")))
            .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        internal static JObject Resolve()
        {
            var configured = Read();
            var location = Environment.GetEnvironmentVariable("GIS_AGENT_RUNTIME");
            if (string.IsNullOrWhiteSpace(location)) location = (string)configured["runtime"];
            var attempted = new List<string>();
            var failures = new List<string>();
            if (string.IsNullOrWhiteSpace(location)) {
                foreach (var root in DefaultRoots()) {
                    var candidate = Path.Combine(root, "runtime", "index.mjs"); attempted.Add(candidate);
                    try { using (File.OpenRead(candidate)) { } location = candidate; break; }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException) { failures.Add(error.GetType().Name + ": " + error.Message); }
                }
            }
            if (string.IsNullOrWhiteSpace(location)) throw new FileNotFoundException("无法读取 Monster Hero 运行组件。已检查：" + string.Join("；", attempted) + "。" + string.Join("；", failures));
            if (Directory.Exists(location)) location = Path.Combine(location, "index.mjs");
            location = Path.GetFullPath(location);
            // File.Exists hides access errors. Open the actual entry so a denied
            // path is distinguishable from an absent installation.
            try { using (File.OpenRead(location)) { } }
            catch (Exception error) { throw new IOException("无法读取 Monster Hero 入口：" + location + "。" + error.Message, error); }
            var node = Environment.GetEnvironmentVariable("GIS_AGENT_NODE");
            if (string.IsNullOrWhiteSpace(node)) node = (string)configured["node"];
            if (string.IsNullOrWhiteSpace(node)) {
                var roots = new[] { Path.GetDirectoryName(Path.GetDirectoryName(location)) }.Concat(DefaultRoots());
                node = roots.Select(root => Path.Combine(root, "node", "node.exe")).FirstOrDefault(File.Exists);
                if (node == null) node = "node.exe";
            }
            return new JObject { ["runtime"] = location, ["node"] = node };
        }
    }

    internal sealed class RuntimeLocationDialog : Form
    {
        private readonly TextBox entry = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox node = new TextBox { Dock = DockStyle.Fill };
        internal RuntimeLocationDialog(string error = null)
        {
            Text = "运行组件设置"; Font = SystemFonts.MessageBoxFont; StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Font; ClientSize = new Size(580, 240); ShowInTaskbar = false; MaximizeBox = MinimizeBox = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 3, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); for (var i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            var note = new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
                BackColor = SystemColors.Control, Text = error ?? "完整安装包会自动安装运行组件。也可选择已有安装的 Monster Hero 入口与 Node；环境变量的显式设置优先。" };
            layout.Controls.Add(note, 0, 0); layout.SetColumnSpan(note, 3);
            Add(layout, 1, "Monster Hero 入口", entry, "Monster Hero 入口 (index.mjs)|index.mjs"); Add(layout, 2, "Node", node, "Node (node.exe)|node.exe");
            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var save = new Button { Text = "保存并重试", AutoSize = true }; var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += (_, e) => { try { if (!File.Exists(entry.Text) || !File.Exists(node.Text)) throw new FileNotFoundException("请选择实际存在的 index.mjs 和 node.exe。");
                RuntimeLocation.Save(new JObject { ["runtime"] = entry.Text, ["node"] = node.Text }); DialogResult = DialogResult.OK; } catch (Exception ex) { note.Text = ex.Message; } };
            commands.Controls.Add(save); commands.Controls.Add(cancel); layout.Controls.Add(commands, 0, 3); layout.SetColumnSpan(commands, 3); Controls.Add(layout); CancelButton = cancel;
            try { var value = RuntimeLocation.Resolve(); entry.Text = (string)value["runtime"]; node.Text = (string)value["node"]; }
            catch { var root = RuntimeLocation.DefaultRoots().FirstOrDefault(); if (root != null) { entry.Text = Path.Combine(root, "runtime", "index.mjs"); node.Text = Path.Combine(root, "node", "node.exe"); } }
        }
        private void Add(TableLayoutPanel layout, int row, string title, TextBox field, string filter)
        {
            layout.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, row); layout.Controls.Add(field, 1, row);
            var browse = new Button { Text = "浏览…", AutoSize = true }; browse.Click += (_, e) => { using (var picker = new OpenFileDialog { Filter = filter }) if (picker.ShowDialog(this) == DialogResult.OK) field.Text = picker.FileName; }; layout.Controls.Add(browse, 2, row);
        }
    }
}
