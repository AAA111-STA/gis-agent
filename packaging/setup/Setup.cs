using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MonsterHero.Setup
{
    internal static class Program
    {
        /// <summary>安装器版本，与插件版本保持一致。</summary>
        internal const string Version = "0.11.1";

        [STAThread]
        private static int Main(string[] args)
        {
            // /silent 用于批量部署或自动化验证：不显示界面，通过退出码返回结果。
            if (args.Any(arg => string.Equals(arg, "/silent", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(arg, "/s", StringComparison.OrdinalIgnoreCase)))
            {
                return SilentInstaller.Run();
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
            return 0;
        }
    }

    internal sealed class CheckResult
    {
        public string Name;
        public bool Ok;
        public string Detail;
    }

    /// <summary>
    /// 安装核心：负责环境检查、释放内嵌组件、调用 Install-ArcMap.ps1 并写入卸载入口。
    /// 界面模式与静默模式共用同一套逻辑。
    /// </summary>
    internal static class SetupEngine
    {
        private const string PayloadMagic = "MHGIS001";
        private const long MinimumFreeBytes = 2L * 1024 * 1024 * 1024;

        internal static bool Is64BitWindows()
        {
            return Environment.Is64BitOperatingSystem;
        }

        internal static bool IsSupportedWindows()
        {
            // 未声明 supportedOS 清单时 Environment.OSVersion 在 Win10/11 上会返回 6.2，
            // 因此直接读取注册表中的真实构建号。
            object value = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                                             "CurrentBuildNumber", null);
            int build;
            if (value != null && int.TryParse(value.ToString(), out build)) return build >= 17763;
            return Environment.OSVersion.Version.Build >= 17763;
        }

        /// <summary>安装包内实际提供的 Desktop 构建版本。</summary>
        internal static string[] PackagedVersions()
        {
            return SetupBuildInfo.PackagedVersions.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>按从新到旧返回本机已安装的 ArcGIS Desktop 版本。</summary>
        internal static List<string> InstalledVersions()
        {
            var versions = new List<string>();
            foreach (string version in new[] { "10.8", "10.7", "10.6", "10.5", "10.4", "10.3" })
            {
                if (HasDesktopKey(version)) versions.Add(version);
            }
            return versions;
        }

        private static bool HasDesktopKey(string version)
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = machine.OpenSubKey(@"SOFTWARE\WOW6432Node\ESRI\Desktop" + version))
            {
                if (key != null) return true;
            }
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var key = machine.OpenSubKey(@"SOFTWARE\ESRI\Desktop" + version))
            {
                return key != null;
            }
        }

        /// <summary>
        /// 选择“本机已安装且安装包内有对应构建”的最高版本。
        /// 没有匹配时返回 null：禁止把 10.8 的插件装进其他版本的 ArcMap。
        /// </summary>
        internal static string SelectVersion()
        {
            var packaged = new HashSet<string>(PackagedVersions(), StringComparer.OrdinalIgnoreCase);
            return InstalledVersions().FirstOrDefault(packaged.Contains);
        }

        /// <summary>本次安装选中的 Desktop 版本，供卸载入口与日志回退路径使用。</summary>
        internal static string SelectedDesktopVersion { get; private set; }

        internal static bool ArcMapRunning()
        {
            return Process.GetProcessesByName("ArcMap").Length > 0;
        }

        /// <summary>选择可用空间最大的固定磁盘用于释放安装组件，避免占满系统盘。</summary>
        internal static DriveInfo ChooseWorkDrive()
        {
            return DriveInfo.GetDrives()
                .Where(drive => drive.IsReady && drive.DriveType == DriveType.Fixed && drive.AvailableFreeSpace > 0)
                .OrderByDescending(drive => drive.AvailableFreeSpace)
                .FirstOrDefault();
        }

        internal static long FreeSpace()
        {
            var drive = ChooseWorkDrive();
            return drive == null ? 0 : drive.AvailableFreeSpace;
        }

        internal static List<CheckResult> CheckEnvironment()
        {
            long free = FreeSpace();
            string selected = SelectVersion();
            string installed = string.Join(" / ", InstalledVersions());
            string packaged = string.Join(" / ", PackagedVersions());
            return new List<CheckResult>
            {
                new CheckResult { Name = "64 位 Windows", Ok = Is64BitWindows() },
                new CheckResult { Name = "Windows 10 1809 或更高版本", Ok = IsSupportedWindows() },
                new CheckResult
                {
                    Name = "已检测到 ArcMap " + (installed.Length == 0 ? "（未安装）" : installed) +
                           "，安装包提供 " + packaged + " 构建",
                    Ok = selected != null,
                    Detail = selected == null ? "本机版本没有对应构建，无法安装" : "将安装 " + selected
                },
                new CheckResult
                {
                    Name = "磁盘可用空间 ≥ 2 GB",
                    Ok = free >= MinimumFreeBytes,
                    Detail = free > 0 ? "可用 " + (free / 1024 / 1024 / 1024) + " GB" : null
                }
            };
        }

        /// <summary>
        /// 执行完整安装。log 回调会收到中文进度文本；失败时抛出异常，调用方负责展示与保留日志。
        /// </summary>
        internal static void Install(Action<string> log)
        {
            if (!Is64BitWindows()) throw new InvalidOperationException("此安装包需要 64 位 Windows。");
            if (!IsSupportedWindows()) throw new InvalidOperationException("此安装包需要 Windows 10 1809 或更高版本。");
            string version = SelectVersion();
            if (version == null)
            {
                string installed = string.Join(" / ", InstalledVersions());
                string packaged = string.Join(" / ", PackagedVersions());
                throw new InvalidOperationException("本机 ArcMap 版本与安装包不匹配。已安装：" +
                    (installed.Length == 0 ? "未检测到 ArcMap" : installed) + "；安装包提供：" + packaged + "。");
            }
            SelectedDesktopVersion = version;
            if (ArcMapRunning()) throw new InvalidOperationException("ArcMap 正在运行。请保存工程并完全退出 ArcMap 后重试。");
            if (FreeSpace() < MinimumFreeBytes) throw new InvalidOperationException("磁盘可用空间不足 2 GB，请清理后重试。");

            string workDir = CreateWorkDirectory();
            bool completed = false;
            try
            {
                log("正在释放安装组件…");
                string payload = ExtractPayload(workDir);
                log("正在解压安装文件（约 365 MB）…");
                ZipFile.ExtractToDirectory(payload, workDir);
                File.Delete(payload);

                string addIn = Path.Combine(workDir, "addins", version, "GISAgent-ArcMap.esriAddIn");
                if (!File.Exists(addIn))
                {
                    throw new InvalidOperationException("安装包缺少 ArcMap " + version + " 的插件构建。");
                }

                log("正在为 ArcMap " + version + " 安装插件与运行组件，可能需要几分钟…");
                int code = RunPowerShell(Path.Combine(workDir, "Install-ArcMap.ps1"), workDir, version, log);
                if (code != 0)
                {
                    throw new InvalidOperationException("安装脚本返回错误代码 " + code + "，请查看日志中的具体原因。");
                }

                log("正在写入卸载入口…");
                CreateUninstallEntry(workDir);
                log("安装完成。");
                completed = true;
            }
            finally
            {
                // 成功后清理临时目录；失败时保留，便于用户把日志发给支持人员。
                if (completed && Directory.Exists(workDir))
                {
                    try { Directory.Delete(workDir, true); }
                    catch { /* 临时目录清理失败不影响安装结果。 */ }
                }
            }
        }

        private static string CreateWorkDirectory()
        {
            var drive = ChooseWorkDrive();
            string baseDir = drive != null ? drive.RootDirectory.FullName : Path.GetTempPath();
            string workDir = Path.Combine(baseDir, "MonsterHeroSetup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            return workDir;
        }

        /// <summary>从本程序尾部读回构建时追加的 payload.zip。</summary>
        private static string ExtractPayload(string workDir)
        {
            string executable = Assembly.GetExecutingAssembly().Location;
            using (var source = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (source.Length < 16) throw new InvalidOperationException("安装包损坏：缺少组件数据。");
                source.Seek(-16, SeekOrigin.End);
                byte[] tail = new byte[16];
                ReadExactly(source, tail, tail.Length);
                long length = BitConverter.ToInt64(tail, 0);
                string magic = Encoding.ASCII.GetString(tail, 8, 8);
                if (!string.Equals(magic, PayloadMagic, StringComparison.Ordinal) || length <= 0 || length > source.Length - 16)
                {
                    throw new InvalidOperationException("安装包损坏：组件数据校验失败。");
                }
                source.Seek(source.Length - 16 - length, SeekOrigin.Begin);
                string target = Path.Combine(workDir, "payload.zip");
                using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    CopyBytes(source, output, length);
                }
                return target;
            }
        }

        /// <summary>运行 Windows PowerShell 安装脚本，并把输出逐行回传。</summary>
        private static int RunPowerShell(string script, string workDir, string desktopVersion, Action<string> log)
        {
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                                             @"WindowsPowerShell\v1.0\powershell.exe");
            int codePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            var startInfo = new ProcessStartInfo
            {
                FileName = powershell,
                Arguments = "-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -DesktopVersion " + desktopVersion,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.GetEncoding(codePage),
                StandardErrorEncoding = Encoding.GetEncoding(codePage)
            };
            using (var process = new Process { StartInfo = startInfo })
            {
                process.OutputDataReceived += (sender, args) => { if (!string.IsNullOrEmpty(args.Data)) log(args.Data); };
                process.ErrorDataReceived += (sender, args) => { if (!string.IsNullOrEmpty(args.Data)) log(args.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        /// <summary>
        /// 复制卸载脚本到安装目录，并在开始菜单创建卸载入口。
        /// 卸载脚本需要同目录下的 Runtime-Setup.ps1 才能移除运行组件。
        /// </summary>
        private static void CreateUninstallEntry(string workDir)
        {
            string root = null;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\GISAgent\ArcMap"))
            {
                if (key != null) root = key.GetValue("InstallRoot") as string;
            }
            if (string.IsNullOrEmpty(root))
            {
                root = FallbackInstallRoot();
            }
            if (!Directory.Exists(root)) return;

            string folder = Path.Combine(root, "uninstall");
            Directory.CreateDirectory(folder);
            foreach (string name in new[] { "Uninstall-ArcMap.ps1", "Uninstall-ArcMap.cmd", "Runtime-Setup.ps1",
                                            "Install-Directory.ps1", "ArcMap-Version.ps1" })
            {
                string source = Path.Combine(workDir, name);
                if (File.Exists(source)) File.Copy(source, Path.Combine(folder, name), true);
            }

            string programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                                           "Monster Hero GIS Agent");
            Directory.CreateDirectory(programs);
            string command = Path.Combine(folder, "Uninstall-MonsterHero.cmd");
            string script = "@echo off\r\n" +
                            "powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Uninstall-ArcMap.ps1\" -RemoveRuntime\r\n" +
                            "if errorlevel 1 (\r\n  pause\r\n  exit /b 1\r\n)\r\n" +
                            "rd /s /q \"" + programs + "\" 2>nul\r\n";
            File.WriteAllText(command, script, Encoding.Default);
            CreateShortcut(Path.Combine(programs, "卸载 Monster Hero GIS Agent.lnk"), command, folder,
                           "卸载 Monster Hero GIS Agent");
            // 写入当前用户的卸载注册表项，让用户在 Windows“应用和功能”里直接看到卸载按钮。
            using (var entry = Registry.CurrentUser.CreateSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MonsterHeroGISAgent"))
            {
                if (entry != null)
                {
                    entry.SetValue("DisplayName", "Monster Hero GIS Agent");
                    entry.SetValue("DisplayVersion", Program.Version);
                    entry.SetValue("Publisher", "Monster Hero GIS Agent");
                    entry.SetValue("InstallLocation", root);
                    entry.SetValue("UninstallString", "\"" + command + "\"");
                    entry.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    entry.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
        }

        /// <summary>通过 WScript.Shell 创建 .lnk，避免依赖额外的快捷方式库。</summary>
        private static void CreateShortcut(string linkPath, string target, string workingDirectory, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            object shell = Activator.CreateInstance(shellType);
            object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                                                 new object[] { linkPath });
            Type linkType = link.GetType();
            linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
            linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { workingDirectory });
            linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { description });
            linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }

        /// <summary>未读到 InstallRoot 时，按本次选择的 Desktop 版本推算安装目录。</summary>
        private static string FallbackInstallRoot()
        {
            string version = SelectedDesktopVersion ?? InstalledVersions().FirstOrDefault() ?? "10.8";
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "ESRI", "Desktop" + version, "GISAgent");
        }

        /// <summary>把本次安装日志写到安装目录 logs 下；失败时退回到临时目录。</summary>
        internal static string SaveSetupLog(string workDir, string content)
        {
            string root = null;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\GISAgent\ArcMap"))
            {
                if (key != null) root = key.GetValue("InstallRoot") as string;
            }
            if (string.IsNullOrEmpty(root))
            {
                root = FallbackInstallRoot();
            }
            string folder;
            try
            {
                folder = Path.Combine(root, "logs");
                Directory.CreateDirectory(folder);
            }
            catch
            {
                folder = Path.Combine(Path.GetTempPath(), "MonsterHeroSetup");
                Directory.CreateDirectory(folder);
            }
            string path = Path.Combine(folder, "setup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            File.WriteAllText(path, content ?? ("安装目录：" + workDir + Environment.NewLine), new UTF8Encoding(true));
            return path;
        }

        private static void ReadExactly(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0) throw new EndOfStreamException("安装包读取失败。");
                offset += read;
            }
        }

        private static void CopyBytes(Stream source, Stream destination, long count)
        {
            byte[] buffer = new byte[1024 * 1024];
            long remaining = count;
            while (remaining > 0)
            {
                int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (read <= 0) throw new EndOfStreamException("安装包读取失败。");
                destination.Write(buffer, 0, read);
                remaining -= read;
            }
        }
    }

    /// <summary>静默安装入口：结果写入临时日志并通过退出码返回。</summary>
    internal static class SilentInstaller
    {
        internal static int Run()
        {
            var lines = new List<string>();
            string logPath = Path.Combine(Path.GetTempPath(), "MonsterHeroSetup-silent.log");
            try
            {
                SetupEngine.Install(message => lines.Add(message));
                File.WriteAllLines(logPath, lines, new UTF8Encoding(true));
                return 0;
            }
            catch (Exception error)
            {
                lines.Add("安装失败：" + error.Message);
                try { File.WriteAllLines(logPath, lines, new UTF8Encoding(true)); } catch { }
                return 1;
            }
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly List<Label> checkLabels = new List<Label>();
        private readonly Button installButton = new Button();
        private readonly Button closeButton = new Button();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly Label statusLabel = new Label();
        private readonly TextBox logBox = new TextBox();
        private readonly List<string> logLines = new List<string>();
        private bool installing;

        internal SetupForm()
        {
            Text = "Monster Hero GIS Agent 安装程序（公测版 Beta）";
            AutoScaleMode = AutoScaleMode.None;
            // 窗口与任务栏使用安装包内嵌的应用图标。
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            ClientSize = new Size(680, 580);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 9F);

            BuildLayout();
            RefreshChecks();
        }

        private void BuildLayout()
        {
            var header = new Panel { Dock = DockStyle.Top, Height = 120 };
            header.Paint += PaintHeader;
            Controls.Add(header);

            var intro = new Label
            {
                AutoSize = true,
                Location = new Point(32, 142),
                Text = "安装到当前用户的 ArcMap，无需管理员权限。",
                ForeColor = Color.FromArgb(51, 65, 85)
            };
            Controls.Add(intro);

            string[] names = { "64 位 Windows", "Windows 10 1809 或更高版本", "已安装 ArcMap 10.8", "磁盘可用空间 ≥ 2 GB" };
            for (int index = 0; index < names.Length; index++)
            {
                var label = new Label
                {
                    AutoSize = true,
                    Location = new Point(34, 172 + index * 26),
                    Font = new Font("Microsoft YaHei UI", 9.5F)
                };
                checkLabels.Add(label);
                Controls.Add(label);
            }

            var warning = new Label
            {
                AutoSize = true,
                Location = new Point(32, 288),
                Text = "安装前请保存工程并完全退出 ArcMap。",
                ForeColor = Color.FromArgb(180, 83, 9)
            };
            Controls.Add(warning);

            installButton.Text = "开始安装";
            installButton.Location = new Point(32, 320);
            installButton.Size = new Size(150, 40);
            installButton.FlatStyle = FlatStyle.Flat;
            installButton.FlatAppearance.BorderSize = 0;
            installButton.BackColor = Color.FromArgb(13, 148, 136);
            installButton.ForeColor = Color.White;
            installButton.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            installButton.Click += (sender, args) => StartInstall();
            Controls.Add(installButton);

            closeButton.Text = "退出";
            closeButton.Location = new Point(194, 320);
            closeButton.Size = new Size(100, 40);
            closeButton.FlatStyle = FlatStyle.Flat;
            closeButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            closeButton.BackColor = Color.White;
            closeButton.Click += (sender, args) => Close();
            Controls.Add(closeButton);

            progress.Location = new Point(32, 376);
            progress.Size = new Size(616, 10);
            progress.Style = ProgressBarStyle.Continuous;
            Controls.Add(progress);

            statusLabel.AutoSize = true;
            statusLabel.Location = new Point(32, 394);
            statusLabel.ForeColor = Color.FromArgb(71, 85, 105);
            statusLabel.Text = "等待安装。";
            Controls.Add(statusLabel);

            logBox.Location = new Point(32, 420);
            logBox.Size = new Size(616, 120);
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = Color.FromArgb(11, 18, 32);
            logBox.ForeColor = Color.FromArgb(165, 243, 252);
            logBox.Font = new Font("Consolas", 8.25F);
            logBox.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(logBox);
        }

        /// <summary>顶部深色渐变标题区，与应用封面保持同一视觉语言。</summary>
        private void PaintHeader(object sender, PaintEventArgs e)
        {
            var panel = (Panel)sender;
            using (var brush = new LinearGradientBrush(panel.ClientRectangle,
                       Color.FromArgb(7, 13, 24), Color.FromArgb(14, 116, 144), LinearGradientMode.Horizontal))
            {
                e.Graphics.FillRectangle(brush, panel.ClientRectangle);
            }
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

            float left = 32, top = 30;
            PointF[] hexagon =
            {
                new PointF(left + 18, top),
                new PointF(left + 34, top + 9),
                new PointF(left + 34, top + 27),
                new PointF(left + 18, top + 36),
                new PointF(left + 2, top + 27),
                new PointF(left + 2, top + 9)
            };
            using (var pen = new Pen(Color.FromArgb(34, 211, 238), 2))
            using (var fill = new SolidBrush(Color.FromArgb(34, 211, 238, 40)))
            {
                e.Graphics.FillPolygon(fill, hexagon);
                e.Graphics.DrawPolygon(pen, hexagon);
            }
            using (var pin = new SolidBrush(Color.FromArgb(34, 211, 238)))
            {
                e.Graphics.FillEllipse(pin, left + 13, top + 10, 10, 10);
            }

            using (var titleFont = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold))
            using (var titleBrush = new SolidBrush(Color.White))
            {
                e.Graphics.DrawString("Monster Hero GIS Agent", titleFont, titleBrush, 76, 20);
            }
            using (var subFont = new Font("Microsoft YaHei UI", 9.5F))
            using (var subBrush = new SolidBrush(Color.FromArgb(207, 250, 254)))
            {
                e.Graphics.DrawString("ArcMap 内嵌 AI 地理分析智能体", subFont, subBrush, 78, 52);
                e.Graphics.DrawString("安装程序 v" + Program.Version + " · 公测版（Beta）", subFont, subBrush, 78, 72);
            }
        }

        private void RefreshChecks()
        {
            List<CheckResult> results = SetupEngine.CheckEnvironment();
            for (int index = 0; index < checkLabels.Count && index < results.Count; index++)
            {
                CheckResult result = results[index];
                checkLabels[index].Text = (result.Ok ? "✓  " : "✗  ") + result.Name +
                                          (string.IsNullOrEmpty(result.Detail) ? "" : "　" + result.Detail);
                checkLabels[index].ForeColor = result.Ok
                    ? Color.FromArgb(5, 150, 105)
                    : Color.FromArgb(220, 38, 38);
            }
            installButton.Enabled = results.All(result => result.Ok) && !installing;
        }

        private void StartInstall()
        {
            if (installing) return;
            if (SetupEngine.ArcMapRunning())
            {
                MessageBox.Show("ArcMap 正在运行。请保存工程并完全退出 ArcMap 后重试。", "无法安装",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!SetupEngine.CheckEnvironment().All(result => result.Ok))
            {
                MessageBox.Show("当前系统不满足安装条件，请根据红色提示处理后重试。", "无法安装",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            installing = true;
            installButton.Enabled = false;
            closeButton.Enabled = false;
            progress.Style = ProgressBarStyle.Marquee;
            progress.MarqueeAnimationSpeed = 30;
            statusLabel.Text = "正在安装…";
            logBox.Clear();
            logLines.Clear();

            var worker = new Thread(InstallWorker) { IsBackground = true };
            worker.Start();
        }

        private void InstallWorker()
        {
            try
            {
                SetupEngine.Install(line =>
                {
                    lock (logLines) logLines.Add(line);
                    AppendLog(line);
                });
                BeginInvoke(new Action(InstallSucceeded));
            }
            catch (Exception error)
            {
                AppendLog("安装失败：" + error.Message);
                BeginInvoke(new Action(() => InstallFailed(error)));
            }
        }

        private void InstallSucceeded()
        {
            installing = false;
            progress.Style = ProgressBarStyle.Continuous;
            progress.Value = 100;
            statusLabel.ForeColor = Color.FromArgb(5, 150, 105);
            statusLabel.Text = "安装完成。";
            closeButton.Enabled = true;
            installButton.Text = "已安装";
            string content;
            lock (logLines) content = string.Join(Environment.NewLine, logLines);
            try
            {
                string logPath = SetupEngine.SaveSetupLog(null, content + Environment.NewLine + "安装完成。");
                AppendLog("安装日志：" + logPath);
            }
            catch { /* 日志写入失败不影响安装结果。 */ }
            MessageBox.Show("安装完成。\n\n打开 ArcMap，在顶部菜单选择 Monster Hero GIS Agent 即可开始使用。",
                            "Monster Hero GIS Agent", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void InstallFailed(Exception error)
        {
            installing = false;
            progress.Style = ProgressBarStyle.Continuous;
            progress.Value = 0;
            statusLabel.ForeColor = Color.FromArgb(220, 38, 38);
            statusLabel.Text = "安装失败：" + error.Message;
            closeButton.Enabled = true;
            installButton.Text = "重新安装";
            installButton.Enabled = true;
            string content;
            lock (logLines) content = string.Join(Environment.NewLine, logLines);
            string logPath = SetupEngine.SaveSetupLog(null, content);
            AppendLog("安装日志：" + logPath);
            MessageBox.Show("安装未能完成：" + error.Message + "\n\n请把日志文件发送给技术支持：\n" + logPath,
                            "安装失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void AppendLog(string line)
        {
            if (logBox.InvokeRequired)
            {
                logBox.BeginInvoke(new Action<string>(AppendLog), line);
                return;
            }
            // 限制界面日志长度，避免长时间安装时控件过重。
            if (logBox.Lines.Length > 400) logBox.Clear();
            logBox.AppendText(line + Environment.NewLine);
        }
    }
}
