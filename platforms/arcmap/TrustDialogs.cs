using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class TrustDialog : Form
    {
        internal TrustDialog(bool fullAccess, string folder = null)
        {
            Text = fullAccess ? "开启完全访问" : "信任项目文件夹"; Font = SystemFonts.MessageBoxFont; AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(500, fullAccess ? 370 : 300); MinimumSize = new Size(470, 320);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MaximizeBox = MinimizeBox = false;
            BackColor = SystemColors.Window;
            var content = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22), ColumnCount = 1, AutoScroll = true };
            var title = new Label { Text = fullAccess ? "要开启完全访问权限吗？" : "是否信任这个项目文件夹？", AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
            content.Controls.Add(title);
            content.Controls.Add(Note(fullAccess ? "GIS智能体助手将能在不逐次询问的情况下，使用以下能力：" : "信任后，智能体可将此文件夹作为工作目录，读取项目资料，并按当前执行权限处理文件和脚本。"));
            if (!fullAccess) content.Controls.Add(new TextBox { Text = Path.GetFullPath(folder), ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, Height = 55, Dock = DockStyle.Top, BackColor = SystemColors.Control, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 10, 0, 12) });
            if (fullAccess) {
                content.Controls.Add(Note("文件和文件夹\n读取、创建、修改或删除当前账号有权访问的文件。"));
                content.Controls.Add(Note("终端命令\n运行命令、脚本和本机已安装的程序。"));
                content.Controls.Add(Note("网络和已连接的工具\n访问网络、传输数据，并使用已启用的Skills与MCP。"));
            }
            content.Controls.Add(Note(fullAccess ? "这些操作可能造成数据丢失或泄露；项目和工具输出也可能包含提示注入。你可以随时切回请求批准。" : "只信任来源可靠的文件夹。项目中的文件可能包含不可信指令；信任不会自动运行任务，也不会自动开启完全访问。"));
            content.SizeChanged += (_, e) => { foreach (var label in content.Controls.OfType<Label>()) label.MaximumSize = new Size(Math.Max(50, content.ClientSize.Width - content.Padding.Horizontal - 8), 0); };
            var commands = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(12, 8, 12, 0), FlowDirection = FlowDirection.RightToLeft };
            var confirm = new Button { Text = fullAccess ? "确认开启" : "信任此文件夹", AutoSize = true, DialogResult = DialogResult.OK, ForeColor = fullAccess ? PermissionIcons.FullColor : SystemColors.WindowText };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            commands.Controls.Add(confirm); commands.Controls.Add(cancel); Controls.Add(content); Controls.Add(commands);
            CancelButton = cancel; Shown += (_, e) => cancel.Focus();
        }
        private static Label Note(string text) => new Label { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 5, 0, 9) };
    }

    internal static class ProjectTrust
    {
        private static string StorePath => Path.Combine(AgentSettings.Root, "ArcMap", "trusted-projects.json");
        private static JArray Read() => File.Exists(StorePath) ? JObject.Parse(File.ReadAllText(StorePath))["folders"] as JArray ?? new JArray() : new JArray();
        internal static bool IsTrusted(string root) => !string.IsNullOrEmpty(root) && Read().OfType<JObject>().Any(item => string.Equals((string)item["canonical"], Canonical(root), StringComparison.OrdinalIgnoreCase));
        internal static void Trust(string root)
        {
            var canonical = Canonical(root); var entries = Read();
            if (!entries.OfType<JObject>().Any(item => string.Equals((string)item["canonical"], canonical, StringComparison.OrdinalIgnoreCase))) entries.Add(new JObject { ["path"] = Path.GetFullPath(root), ["canonical"] = canonical, ["trustedUtc"] = DateTime.UtcNow.ToString("O") });
            AgentSettings.Save(StorePath, new JObject { ["folders"] = entries });
        }
        internal static string Canonical(string root)
        {
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("项目文件夹不可用。");
            using (var handle = CreateFile(Path.GetFullPath(root), 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero)) {
                if (handle.IsInvalid) throw new IOException("无法核实项目文件夹的真实位置。");
                var buffer = new StringBuilder(32768); var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0 || length >= buffer.Capacity) throw new IOException("无法核实项目文件夹的真实位置。");
                var path = buffer.ToString();
                if (path.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase)) path = "\\\\" + path.Substring(8);
                else if (path.StartsWith("\\\\?\\", StringComparison.Ordinal)) path = path.Substring(4);
                return path.TrimEnd('\\', '/');
            }
        }
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
    }
    internal static class PermissionIcons
    {
        internal static Color FullColor => SystemInformation.HighContrast ? SystemColors.HotTrack : Color.FromArgb(174, 77, 27);
        internal static Bitmap Create(string mode)
        {
            var bitmap = new Bitmap(20, 20); using (var graphics = Graphics.FromImage(bitmap)) Draw(graphics, mode, new RectangleF(1, 1, 18, 18), mode == "full" ? FullColor : SystemColors.WindowText); return bitmap;
        }
        internal static void Draw(Graphics graphics, string mode, RectangleF bounds, Color color)
        {
            var saved = graphics.Save(); graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.TranslateTransform(bounds.X, bounds.Y); graphics.ScaleTransform(bounds.Width / 18, bounds.Height / 18);
            using (var pen = new Pen(color, 1.2f)) {
                if (mode == "ask") {
                    graphics.DrawLines(pen, new[] { new PointF(4, 10), new PointF(3, 7), new PointF(4, 6), new PointF(6, 8), new PointF(6, 3), new PointF(7, 2), new PointF(8, 3), new PointF(8, 7), new PointF(8, 1), new PointF(10, 1), new PointF(10, 7), new PointF(10, 2), new PointF(12, 2), new PointF(12, 7), new PointF(12, 4), new PointF(14, 4), new PointF(14, 11), new PointF(12, 16), new PointF(6, 16), new PointF(4, 10) });
                } else {
                    graphics.DrawPolygon(pen, new[] { new PointF(9, 1), new PointF(16, 4), new PointF(15, 11), new PointF(9, 17), new PointF(3, 11), new PointF(2, 4) });
                    if (mode == "full") { graphics.DrawLine(pen, 9, 5, 9, 10); graphics.DrawEllipse(pen, 8.7f, 12.4f, .6f, .6f); }
                    else { graphics.DrawLines(pen, new[] { new PointF(5, 9), new PointF(8, 12), new PointF(13, 6) }); }
                }
            }
            graphics.Restore(saved);
        }
    }
}
