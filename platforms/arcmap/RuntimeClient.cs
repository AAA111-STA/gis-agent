using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed class RuntimeClient : IDisposable
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JObject>> pending =
            new ConcurrentDictionary<string, TaskCompletionSource<JObject>>();
        private readonly TaskCompletionSource<JObject> ready =
            new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Process process;
        private readonly object writeLock = new object();
        private bool disposed;

        // 冷启动握手阈值。20 秒在慢速缓存盘或被杀毒实时扫描时会误判为超时。
        private const int StartupTimeoutSeconds = 90;

        internal event Action<JObject> EventReceived;
        internal event Action Exited;
        internal bool Running => !disposed && !process.HasExited;

        internal RuntimeClient()
        {
            var paths = RuntimeLocation.Resolve();
            var location = (string)paths["runtime"];
            var node = (string)paths["node"];
            process = new Process
            {
                StartInfo = new ProcessStartInfo(node, "\"" + location + "\"")
                {
                    WorkingDirectory = Path.GetDirectoryName(location),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                },
                EnableRaisingEvents = true,
            };
            process.OutputDataReceived += (_, args) => Receive(args.Data);
            process.ErrorDataReceived += (_, args) =>
            {
                if (!string.IsNullOrWhiteSpace(args.Data))
                    Debug.WriteLine("Monster Hero runtime: " + args.Data);
            };
            process.Exited += (_, args) =>
            {
                FailPending(new IOException("Monster Hero 运行组件已退出。"));
                Exited?.Invoke();
            };
            try
            {
                NetworkSettings.Configure(process.StartInfo);
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch
            {
                process.Dispose();
                throw;
            }
        }

        internal async Task WaitUntilReady()
        {
            var message = await WaitReady(TimeSpan.FromSeconds(StartupTimeoutSeconds));
            if ((int?)message["protocolVersion"] != 1)
                throw new InvalidOperationException("Monster Hero 运行组件的协议版本不兼容。");
        }

        /// <summary>
        /// 冷启动要加载整套运行时。缓存目录位于慢速磁盘、或杀毒软件实时扫描 node_modules 时，
        /// 首帧握手会明显晚于 20 秒；这里放宽阈值，并在运行组件中途退出时立即失败，
        /// 避免把“崩溃”和“加载慢”都报成同一句“启动超时”。
        /// </summary>
        private async Task<JObject> WaitReady(TimeSpan timeout)
        {
            using (var clock = new System.Threading.CancellationTokenSource())
            {
                var deadline = Task.Delay(timeout, clock.Token);
                if (await Task.WhenAny(ready.Task, deadline) == ready.Task)
                {
                    clock.Cancel();
                    return await ready.Task;
                }
                if (process.HasExited)
                    throw new IOException("Monster Hero 运行组件在启动过程中退出。" + NetworkSettings.CurrentDescription);
                throw new TimeoutException(
                    "Monster Hero 运行组件启动超时（已等待 " + (int)timeout.TotalSeconds + " 秒）。" +
                    "首次启动、缓存目录在慢速磁盘、或杀毒软件实时扫描都会拖慢加载；可稍后重试，或把安装目录加入杀毒白名单。" +
                    NetworkSettings.CurrentDescription);
            }
        }

        internal async Task<JObject> Request(string type, JObject body = null, string id = null, int timeoutSeconds = 20)
        {
            id = id ?? Guid.NewGuid().ToString("N");
            var command = body == null ? new JObject() : (JObject)body.DeepClone();
            command["type"] = type;
            command["id"] = id;
            var reply = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!pending.TryAdd(id, reply)) throw new InvalidOperationException("命令 ID 已存在。");
            try
            {
                Write(command);
                var result = await WithDeadline(reply.Task, "Monster Hero 运行组件未响应 " + type + "。", timeoutSeconds);
                if ((bool?)result["success"] != true)
                    throw new InvalidOperationException((string)result["error"] ?? "Monster Hero 运行组件执行失败。");
                return result;
            }
            finally { pending.TryRemove(id, out _); }
        }

        private static async Task<JObject> WithDeadline(Task<JObject> task, string message, int seconds = 20)
        {
            using (var clock = new System.Threading.CancellationTokenSource())
            {
                if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds), clock.Token)) != task)
                    throw new TimeoutException(message);
                clock.Cancel();
                return await task;
            }
        }

        private void Write(JObject message)
        {
            // StandardInput's default code page depends on the ArcMap process.
            // ArcMap can already have a different Newtonsoft.Json 13.x patch loaded.
            // Keep the converter-array overload shared by all 13.x versions.
            var bytes = Encoding.UTF8.GetBytes(message.ToJson() + "\n");
            lock (writeLock)
            {
                var input = process.StandardInput.BaseStream;
                input.Write(bytes, 0, bytes.Length);
                input.Flush();
            }
        }

        private void Receive(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            JObject message;
            try { message = JObject.Parse(line); }
            catch (JsonException error) { FailPending(error); return; }
            if ((string)message["type"] == "response")
            {
                var id = (string)message["id"];
                if (id != null && pending.TryGetValue(id, out var completion))
                    completion.TrySetResult(message);
            }
            else if ((string)message["event"] == "ready") ready.TrySetResult(message);
            else EventReceived?.Invoke(message);
        }

        private void FailPending(Exception error)
        {
            ready.TrySetException(error);
            foreach (var item in pending.Values) item.TrySetException(error);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                if (!process.HasExited)
                {
                    Write(new JObject { ["type"] = "shutdown", ["id"] = Guid.NewGuid().ToString("N") });
                    if (!process.WaitForExit(5000)) {
                        try { using (var stop = Process.Start(new ProcessStartInfo("taskkill.exe", "/PID " + process.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true })) stop?.WaitForExit(2000); }
                        catch (System.ComponentModel.Win32Exception) { }
                        if (!process.HasExited) process.Kill();
                    }
                }
            }
            catch (InvalidOperationException) { }
            catch (IOException) { }
            finally { process.Dispose(); }
        }
    }
}
