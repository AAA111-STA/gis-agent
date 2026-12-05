using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    // Private, current-Windows-user-only transport. External CLIs receive GIS tools,
    // never a reference to ArcObjects from a worker thread or access to model secrets.
    internal sealed class TerminalGisBridge : IDisposable
    {
        private readonly Control owner;
        private readonly Func<JObject> context;
        private readonly ArcMapTools gis;
        private readonly Func<IEnumerable<string>> references;
        private readonly string pipeName = "gis-agent-" + Guid.NewGuid().ToString("N");
        private readonly CancellationTokenSource stopped = new CancellationTokenSource();
        private readonly ConcurrentDictionary<NamedPipeServerStream, bool> clients = new ConcurrentDictionary<NamedPipeServerStream, bool>();
        private readonly SemaphoreSlim execution = new SemaphoreSlim(1, 1);
        private readonly ConcurrentDictionary<string, CancellationTokenSource> calls = new ConcurrentDictionary<string, CancellationTokenSource>();
        private string activeCall;
        internal event Action<JObject> Completed;
        internal TerminalGisBridge(Control owner, Func<JObject> context, ArcMapTools gis, Func<IEnumerable<string>> references)
        {
            this.owner = owner; this.context = context; this.gis = gis; this.references = references; Task.Run((Func<Task>)Listen);
        }
        internal IDictionary<string, string> EnvironmentValues()
        {
            var paths = RuntimeLocation.Resolve(); var entry = Path.Combine(Path.GetDirectoryName((string)paths["runtime"]), "terminal-gis.mjs");
            if (!File.Exists(entry)) throw new FileNotFoundException("运行组件缺少终端GIS连接入口，请安装本轮完整更新。", entry);
            return new Dictionary<string, string> { ["GIS_AGENT_PIPE"] = pipeName, ["GIS_AGENT_MCP_ENTRY"] = entry, ["GIS_AGENT_NODE"] = (string)paths["node"] };
        }
        private async Task Listen()
        {
            while (!stopped.IsCancellationRequested) {
                NamedPipeServerStream pipe = null;
                try {
                    var security = new PipeSecurity(); security.SetAccessRuleProtection(true, false);
                    security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
                    security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
                    pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, security);
                    clients.TryAdd(pipe, true); await pipe.WaitForConnectionAsync(stopped.Token);
                    var connected = pipe; pipe = null; _ = Task.Run(() => Handle(connected));
                } catch (OperationCanceledException) { break; }
                catch (Exception error) when (error is IOException || error is ObjectDisposedException) { if (!stopped.IsCancellationRequested) await Task.Delay(200); }
                finally { if (pipe != null) { clients.TryRemove(pipe, out _); pipe.Dispose(); } }
            }
        }
        private async Task Handle(NamedPipeServerStream pipe)
        {
            try {
                using (var reader = new StreamReader(pipe, new UTF8Encoding(false, true), false, 4096, true)) using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true, NewLine = "\n" }) {
                    var line = new StringBuilder(); var block = new char[4096]; var complete = false;
                    while (!complete) { var count = await reader.ReadAsync(block, 0, block.Length); if (count == 0) return;
                        for (var i = 0; i < count; i++) { if (block[i] == '\n') { complete = true; break; } line.Append(block[i]); }
                        if (line.Length > 4194304) return;
                    }
                    JObject response;
                    try {
                        var request = JObject.Parse(line.ToString()); var operation = OnUi(async () => await Dispatch(request));
                        if ((string)request["operation"] == "execute") {
                            var disconnected = reader.ReadAsync(new char[1], 0, 1);
                            _ = disconnected.ContinueWith(task => { var ignored = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                            if (await Task.WhenAny(operation, disconnected) == disconnected) {
                                await OnUi(() => Dispatch(new JObject { ["operation"] = "cancel", ["callId"] = request["callId"]?.DeepClone() }));
                                try { await operation; } catch { } return;
                            }
                        }
                        response = await operation;
                    }
                    catch (Exception error) { response = DataPathChecks.Failure(error); }
                    await writer.WriteLineAsync(response.ToJson());
                }
            } catch (Exception error) when (error is IOException || error is ObjectDisposedException || error is DecoderFallbackException) { }
            finally { clients.TryRemove(pipe, out _); pipe.Dispose(); }
        }
        private Task<JObject> OnUi(Func<Task<JObject>> action)
        {
            var result = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (owner.IsDisposed || !owner.IsHandleCreated || stopped.IsCancellationRequested) { result.SetException(new IOException("GIS面板已关闭。")); return result.Task; }
            owner.BeginInvoke(new Action(async () => { try { if (stopped.IsCancellationRequested) throw new OperationCanceledException(); result.TrySetResult(await action()); } catch (Exception error) { result.TrySetException(error); } })); return result.Task;
        }
        private async Task<JObject> Dispatch(JObject request)
        {
            var current = context(); var revision = current.ToJson();
            switch ((string)request["operation"]) {
                case "state":
                    return new JObject { ["context"] = current, ["revision"] = revision, ["tools"] = ArcMapTools.Definitions() };
                case "approve":
                    if ((string)request["revision"] != revision) return new JObject { ["allowed"] = false, ["changed"] = true };
                    return new JObject { ["allowed"] = MessageBox.Show(owner, "终端智能体请求操作当前GIS工程。\n\n" + (string)request["reason"] + "\n操作：" + (string)request["name"] + "\n" + (request["arguments"]?.ToJson(Formatting.Indented) ?? ""), "Monster Hero GIS Agent · 终端操作批准", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes };
                case "execute":
                    if ((string)request["revision"] != revision) throw new InvalidOperationException("工程或权限已变化，请重新获取工程上下文后再执行。");
                    var name = (string)request["name"];
                    if (!ArcMapTools.Definitions().OfType<JObject>().Any(tool => (string)tool["name"] == name)) throw new InvalidOperationException("终端没有请求可用的GIS工具。");
                    if (gis == null) throw new InvalidOperationException("此离屏预览没有连接ArcMap原生工程。");
                    var callId = (string)request["callId"];
                    if (string.IsNullOrEmpty(callId) || callId.Length > 150) throw new InvalidOperationException("终端调用缺少有效标识。");
                    using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token)) {
                        if (!calls.TryAdd(callId, cancellation)) throw new InvalidOperationException("重复的终端调用。");
                        var acquired = false;
                        try { await execution.WaitAsync(cancellation.Token); acquired = true; cancellation.Token.ThrowIfCancellationRequested();
                            if (context().ToJson() != revision) throw new InvalidOperationException("等待执行时工程或权限已变化，请重试。");
                            activeCall = callId;
                            try { var arguments = request["arguments"] is JObject body ? (JObject)body.DeepClone() : new JObject();
                                if (name == "gis_execute_tool" || name == "gis_project_raster" || name == "gis_copy_raster" || name == "gis_run_recipe") arguments["clientCallId"] = callId;
                                var result = await gis.Execute(name, arguments, current["association"] as JObject ?? new JObject(), references(), () => !cancellation.IsCancellationRequested && !stopped.IsCancellationRequested && context().ToJson() == revision);
                                Completed?.Invoke(new JObject { ["callId"] = callId, ["conversationId"] = current["conversationId"]?.DeepClone(), ["name"] = name, ["arguments"] = request["arguments"]?.DeepClone(), ["result"] = result.DeepClone(), ["isError"] = false, ["timeUtc"] = DateTime.UtcNow.ToString("O") }); return result;
                            } catch (Exception error) { Completed?.Invoke(new JObject { ["callId"] = callId, ["conversationId"] = current["conversationId"]?.DeepClone(), ["name"] = name, ["arguments"] = request["arguments"]?.DeepClone(), ["result"] = DataPathChecks.Failure(error), ["isError"] = true, ["timeUtc"] = DateTime.UtcNow.ToString("O") }); throw; }
                        } finally { calls.TryRemove(callId, out _); if (acquired) { activeCall = null; execution.Release(); } }
                    }
                case "cancel":
                    var target = (string)request["callId"]; if (target != null && calls.TryGetValue(target, out var pending)) { pending.Cancel(); if (activeCall == target) gis?.Cancel(); }
                    return new JObject { ["cancelled"] = true };
                default: throw new InvalidOperationException("未知的终端GIS操作。");
            }
        }
        public void Dispose() { if (stopped.IsCancellationRequested) return; stopped.Cancel(); gis?.Cancel(); foreach (var client in clients.Keys) client.Dispose(); }
    }
}
