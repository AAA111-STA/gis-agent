using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace GISAgent.Pro;

internal sealed class RuntimeClient : IAsyncDisposable
{
    private readonly Process process;
    private readonly SemaphoreSlim writeLock = new(1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> pending = new();
    private readonly CancellationTokenSource closing = new();
    private readonly Action<JsonElement> onEvent;
    private readonly Action onDisconnect;
    private readonly Task reader;
    private readonly Task stderr;
    private int disposed;

    public RuntimeClient(string node, string entry, Action<JsonElement> onEvent, Action onDisconnect)
    {
        this.onEvent = onEvent;
        this.onDisconnect = onDisconnect;
        var start = new ProcessStartInfo
        {
            FileName = node,
            WorkingDirectory = Path.GetDirectoryName(entry)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(entry);
        process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 Pi 运行组件。");
        reader = Task.Run(ReadOutputAsync);
        // Drain stderr without retaining model diagnostics or credentials.
        stderr = Task.Run(async () =>
        {
            try { while (await process.StandardError.ReadLineAsync(closing.Token) is not null) { } }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        });
    }

    public async Task<JsonElement> SendAsync(string type, object? fields = null, CancellationToken cancellation = default)
    {
        var id = Guid.NewGuid().ToString("N");
        var payload = new Dictionary<string, object?> { ["type"] = type, ["id"] = id };
        if (fields != null)
        {
            foreach (var property in JsonSerializer.SerializeToElement(fields).EnumerateObject())
                payload.Add(property.Name, property.Value);
        }
        var response = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = response;
        try
        {
            await writeLock.WaitAsync(cancellation);
            try
            {
                if (process.HasExited) throw new InvalidOperationException("Pi 运行组件已退出。请检查 Node.js 及运行组件依赖。");
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(payload).AsMemory(), cancellation);
                await process.StandardInput.FlushAsync(cancellation);
            }
            finally { writeLock.Release(); }
            var result = await response.Task.WaitAsync(TimeSpan.FromSeconds(45), cancellation);
            if (!result.Flag("success"))
            {
                var error = result.Field("error");
                var detail = error.ValueKind == JsonValueKind.Object ? error.Text("message") : result.Text("error");
                throw new InvalidOperationException(detail.Length == 0 ? "Pi 运行组件拒绝了请求。" : detail);
            }
            return result.Field("result");
        }
        finally { pending.TryRemove(id, out _); }
    }

    private async Task ReadOutputAsync()
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync(closing.Token) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement;
                switch (message.Text("type"))
                {
                    case "response":
                        if (pending.TryGetValue(message.Text("id"), out var waiter))
                            waiter.TrySetResult(message.Clone());
                        break;
                    case "event":
                        onEvent(message.Clone());
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception) when (!closing.IsCancellationRequested) { }
        finally
        {
            foreach (var waiter in pending.Values)
                waiter.TrySetException(new IOException("与 Pi 运行组件的连接已关闭。请检查 Node.js 版本及依赖。"));
            if (!closing.IsCancellationRequested && Volatile.Read(ref disposed) == 0) onDisconnect();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            if (!process.HasExited) await SendAsync("shutdown", cancellation: timeout.Token);
        }
        catch (Exception) { }
        finally
        {
            closing.Cancel();
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            try { await Task.WhenAll(reader, stderr); }
            finally
            {
                process.Dispose();
                closing.Dispose();
            }
        }
    }
}

internal static class JsonFields
{
    public static JsonElement Field(this JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) ? item : default;

    public static string Text(this JsonElement value, string key)
    {
        var field = value.Field(key);
        return field.ValueKind == JsonValueKind.String ? field.GetString() ?? "" : "";
    }

    public static int Number(this JsonElement value, string key, int fallback)
    {
        var field = value.Field(key);
        return field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var result) ? result : fallback;
    }

    public static bool Flag(this JsonElement value, string key) => value.Field(key).ValueKind == JsonValueKind.True;
}
