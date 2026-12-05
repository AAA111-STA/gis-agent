using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    // The parser is read-only and runs in its own process, so a broken document
    // or slow path cannot hold the host thread beyond the requested deadline.
    internal static class ResearchReadWorker
    {
        internal static async Task<JObject> Execute(JObject request, CancellationToken signal)
        {
            var assembly = Assembly.GetExecutingAssembly().Location;
            var helper = Path.Combine(Path.GetDirectoryName(assembly), "ResearchReadWorker.ps1");
            if (!File.Exists(helper)) throw new FileNotFoundException("找不到资料读取组件，请重新安装完整插件。", helper);
            var folder = Path.Combine(AgentSettings.Root, "ArcMap", "read-jobs", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
            var input = Path.Combine(folder, "input.json"); var output = Path.Combine(folder, "output.json");
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var shell = Path.Combine(windows, Environment.Is64BitOperatingSystem ? "SysWOW64" : "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            File.WriteAllText(input, request.ToJson(), new UTF8Encoding(false));
            try {
                using (var process = new Process { StartInfo = new ProcessStartInfo(shell, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + TerminalDialog.Quote(helper) + " -AssemblyPath " + TerminalDialog.Quote(assembly) + " -Request " + TerminalDialog.Quote(input) + " -Result " + TerminalDialog.Quote(output)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } }) {
                    signal.ThrowIfCancellationRequested(); process.Start(); var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
                    using (signal.Register(() => { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } })) {
                        var exited = Task.Run(() => process.WaitForExit()); var seconds = Math.Max(1, Math.Min(30, (int?)request["timeoutSeconds"] ?? 30));
                        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(signal)) {
                            if (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(seconds), stop.Token)) != exited) { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } await exited; signal.ThrowIfCancellationRequested(); throw new TimeoutException("资料读取超过" + seconds + "秒，已结束本次读取进程；原文件未修改。"); } stop.Cancel();
                        }
                        signal.ThrowIfCancellationRequested(); await stdout; var diagnostic = await stderr;
                        if (!File.Exists(output)) throw new IOException("资料读取进程未生成结果：" + diagnostic);
                        var result = JObject.Parse(File.ReadAllText(output)); if (result["error"] != null) throw new IOException((string)result["error"]); return result;
                    }
                }
            } finally { if (File.Exists(input)) File.Delete(input); if (File.Exists(output)) File.Delete(output); if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder); }
        }
    }
}
