using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GISAgent.Pro;

internal sealed record AgentSettings
{
    internal static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GISAgent", "ArcGISPro");

    private static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public string Provider { get; init; } = "custom";
    public string ModelId { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    public string Api { get; init; } = "openai-completions";
    public string ProtectedKey { get; init; } = "";
    public string ResearchRoot { get; init; } = "";
    public string[] Geodatabases { get; init; } = [];
    public string RuntimeEntry { get; init; } = "";
    public string NodeExecutable { get; init; } = "";

    public static AgentSettings Load() =>
        File.Exists(SettingsFile)
            ? JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(SettingsFile)) ?? new()
            : new();

    public void Save()
    {
        Directory.CreateDirectory(DataDirectory);
        var temporary = Path.Combine(DataDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, SettingsFile, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public object Model()
    {
        if (string.IsNullOrWhiteSpace(ModelId) || string.IsNullOrWhiteSpace(Provider) ||
            !Uri.TryCreate(BaseUrl, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme is not ("https" or "http") || endpoint.UserInfo.Length > 0 ||
            !string.IsNullOrEmpty(endpoint.Fragment) || !string.IsNullOrEmpty(endpoint.Query))
            throw new InvalidOperationException("请在模型设置中填写提供方、模型 ID 和 HTTP(S) 服务地址。");
        return new { provider = Provider, modelId = ModelId, baseUrl = BaseUrl, apiKey = ReadKey(), api = Api };
    }

    public string FindRuntime()
    {
        var sharedDirectory = Directory.GetParent(DataDirectory)!.FullName;
        string?[] candidates =
        [
            RuntimeEntry,
            Environment.GetEnvironmentVariable("GIS_AGENT_RUNTIME"),
            Path.Combine(sharedDirectory, "runtime", "index.mjs")
        ];
        foreach (var candidate in candidates.Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            var path = Environment.ExpandEnvironmentVariables(candidate!);
            if (Directory.Exists(path)) path = Path.Combine(path, "index.mjs");
            if (File.Exists(path)) return Path.GetFullPath(path);
            if (!string.Equals(candidate, candidates[^1], StringComparison.Ordinal))
                throw new FileNotFoundException("找不到所配置的 Pi 运行组件。请在设置中检查运行组件入口。");
        }
        throw new FileNotFoundException("找不到 Pi 运行组件。请安装共用运行组件，或在设置中选择 index.mjs。");
    }

    public string FindNode()
    {
        if (!string.IsNullOrWhiteSpace(NodeExecutable)) return Environment.ExpandEnvironmentVariables(NodeExecutable);
        var configured = Environment.GetEnvironmentVariable("GIS_AGENT_NODE");
        if (!string.IsNullOrWhiteSpace(configured)) return Environment.ExpandEnvironmentVariables(configured);
        var bundled = Path.Combine(Directory.GetParent(DataDirectory)!.FullName, "node", "node.exe");
        if (File.Exists(bundled)) return bundled;
        var programFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        return File.Exists(programFile) ? programFile : "node.exe";
    }

    public string ReadKey() => ProtectedKey.Length == 0
        ? ""
        : Encoding.UTF8.GetString(TransformKey(Convert.FromBase64String(ProtectedKey), encrypt: false));

    public static string StoreKey(string key) => key.Length == 0
        ? ""
        : Convert.ToBase64String(TransformKey(Encoding.UTF8.GetBytes(key), encrypt: true));

    private static byte[] TransformKey(byte[] input, bool encrypt)
    {
        var source = new DataBlob { Length = input.Length, Data = Marshal.AllocHGlobal(input.Length) };
        DataBlob destination = default;
        try
        {
            Marshal.Copy(input, 0, source.Data, input.Length);
            const int uiForbidden = 1;
            var success = encrypt
                ? CryptProtectData(ref source, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, uiForbidden, out destination)
                : CryptUnprotectData(ref source, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, uiForbidden, out destination);
            if (!success) throw new CryptographicException(Marshal.GetLastWin32Error());
            var bytes = new byte[destination.Length];
            Marshal.Copy(destination.Data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
            for (var index = 0; index < source.Length; index++) Marshal.WriteByte(source.Data, index, 0);
            Marshal.FreeHGlobal(source.Data);
            if (destination.Data != IntPtr.Zero)
            {
                for (var index = 0; index < destination.Length; index++) Marshal.WriteByte(destination.Data, index, 0);
                LocalFree(destination.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Length; public IntPtr Data; }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
