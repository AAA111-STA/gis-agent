using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class GeoprocessWorker
    {
        internal static bool GdalConfigured => GdalPython() != null;
        internal static string PythonFor(string engine) => engine == "gdal" ? GdalPython() : ArcGisPython();

        internal static async Task<JObject> Execute(JObject args, CancellationToken cancellation, Action<string> activity = null)
        {
            var python = (string)args["engine"] == "gdal" ? GdalPython() : ArcGisPython();
            if (string.IsNullOrWhiteSpace(python) || !File.Exists(python))
                throw new FileNotFoundException("找不到配置的地理处理 Python。", python);

            var script = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "gp_worker.py");
            if (!File.Exists(script)) throw new FileNotFoundException("找不到 Monster Hero GIS Agent 地理处理组件。", script);
            var job = Path.Combine(AgentSettings.Root, "ArcMap", "jobs", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(job);
            var input = Path.Combine(job, "request.json");
            var output = Path.Combine(job, "result.json");
            var progress = Path.Combine(job, "progress.json");
            try
            {
                var payload = (JObject)args.DeepClone();
                payload["progressFile"] = progress;
                File.WriteAllText(input, payload.ToString(), new UTF8Encoding(false));
                using (var process = new Process
                {
                    StartInfo = new ProcessStartInfo(python, Quote(script) + " " + Quote(input) + " " + Quote(output))
                    {
                        WorkingDirectory = job, UseShellExecute = false, CreateNoWindow = true,
                    },
                })
                {
                    if ((string)args["engine"] != "gdal")
                    {
                        // POSIX shell locales cause spurious code-page warnings in Desktop's Python 2.
                        foreach (var name in new[] { "LANG", "LC_ALL", "LC_CTYPE" })
                        {
                            var value = process.StartInfo.EnvironmentVariables[name];
                            if (string.Equals(value, "C.UTF-8", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(value, "C.utf8", StringComparison.OrdinalIgnoreCase))
                                process.StartInfo.EnvironmentVariables.Remove(name);
                        }
                    }
                    cancellation.ThrowIfCancellationRequested();
                    process.Start();
                    using (cancellation.Register(() =>
                    {
                        try { if (!process.HasExited) process.Kill(); }
                        catch (InvalidOperationException) { }
                    }))
                    {
                        var exited = Task.Run(() => process.WaitForExit());
                        var seconds = Math.Max(1, Math.Min(86400, (int?)args["timeoutSeconds"] ?? 1800));
                        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation)) {
                            var timeout = Task.Delay(TimeSpan.FromSeconds(seconds), deadline.Token); var watch = Stopwatch.StartNew();
                            while (!exited.IsCompleted) {
                                var next = await Task.WhenAny(exited, timeout, Task.Delay(1000, deadline.Token));
                                if (next == exited) break;
                                if (next == timeout || cancellation.IsCancellationRequested) {
                                    try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
                                    await exited; cancellation.ThrowIfCancellationRequested();
                                    throw new TimeoutException("地理处理超过" + seconds + "秒，已停止本次工作进程。未将部分结果视为任务完成；可检查处理记录或按数据规模调整timeoutSeconds。");
                                }
                                var progressText = ((string)args["action"] == "validate" ? "正在检查GIS结果" : (string)args["action"] == "analytics" ? "正在计算统计与可视化指标" : "GIS计算正在运行");
                                if (File.Exists(progress))
                                {
                                    try
                                    {
                                        var live = JObject.Parse(File.ReadAllText(progress, Encoding.UTF8));
                                        var pct = (int?)live["percent"];
                                        var msg = (string)live["message"];
                                        if (!string.IsNullOrWhiteSpace(msg)) progressText = (pct.HasValue ? "[" + pct.Value + "%] " : "") + msg;
                                    }
                                    catch (IOException) { }
                                    catch (Newtonsoft.Json.JsonException) { }
                                }
                                activity?.Invoke(progressText + " · 已用时" + (long)watch.Elapsed.TotalSeconds + "秒");
                            }
                            deadline.Cancel();
                        }
                    }
                    cancellation.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0 || !File.Exists(output))
                        throw new InvalidOperationException("地理处理进程退出，未生成结果。退出代码 " + process.ExitCode + "。");
                    var result = JObject.Parse(File.ReadAllText(output, Encoding.UTF8));
                    if (result["error"] != null) throw new InvalidOperationException((string)result["error"]);
                    return result;
                }
            }
            finally
            {
                if (File.Exists(input)) File.Delete(input);
                if (File.Exists(output)) File.Delete(output);
                if (File.Exists(progress)) File.Delete(progress);
                if (File.Exists(progress + ".tmp")) File.Delete(progress + ".tmp");
                if (Directory.Exists(job) && Directory.GetFileSystemEntries(job).Length == 0)
                    Directory.Delete(job, false);
            }
        }

        private static string Quote(string path) => "\"" + path + "\"";

        private static string GdalPython()
        {
            var configured = Environment.GetEnvironmentVariable("GIS_AGENT_GDAL_PYTHON");
            if (!string.IsNullOrWhiteSpace(configured)) return configured;
            var bundled = RuntimeLocation.DefaultRoots().Select(root => Path.Combine(root, "raster", "python.exe")).FirstOrDefault(File.Exists);
            if (bundled != null) return bundled;
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            return path.Split(Path.PathSeparator)
                .Select(directory => directory.Trim('"', ' '))
                .Where(Path.IsPathRooted)
                .Where(directory => File.Exists(Path.Combine(directory, "Lib", "site-packages", "osgeo", "__init__.py")))
                .Select(directory => Path.Combine(directory, "python.exe"))
                .FirstOrDefault(executable => File.Exists(executable) && FileVersionInfo.GetVersionInfo(executable).FileMajorPart >= 3);
        }

        private static string ArcGisPython()
        {
            var configured = Environment.GetEnvironmentVariable("GIS_AGENT_ARCMAP_PYTHON");
            if (!string.IsNullOrWhiteSpace(configured)) return configured;
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            {
                // 按已安装的 Python10.x 探测；不同 Desktop 版本的 Python 目录互相独立。
                foreach (var version in ArcMapVersions.Supported)
                using (var key = root.OpenSubKey(@"SOFTWARE\ESRI\Python" + version))
                {
                    var folder = key?.GetValue("PythonDir") as string;
                    if (string.IsNullOrEmpty(folder)) continue;
                    var executable = Path.Combine(folder, "ArcGIS" + version, "python.exe");
                    if (File.Exists(executable)) return executable;
                }
            }
            return null;
        }
    }
}
