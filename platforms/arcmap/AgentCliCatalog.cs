using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class AgentCliCatalog
    {
        internal static readonly string ToolsRoot = Path.Combine(AgentSettings.Root, "ArcMap", "cli-tools");
        internal static readonly JObject[] Agents = {
            new JObject { ["id"] = "codex", ["name"] = "Codex", ["package"] = "@openai/codex", ["docs"] = "https://developers.openai.com/codex/cli/" },
            new JObject { ["id"] = "claude", ["name"] = "Claude Code", ["package"] = "@anthropic-ai/claude-code", ["docs"] = "https://code.claude.com/docs/en/setup" },
            new JObject { ["id"] = "gemini", ["name"] = "Gemini CLI", ["package"] = "@google/gemini-cli", ["docs"] = "https://geminicli.com/docs/get-started/installation/" },
            new JObject { ["id"] = "dsh", ["name"] = "DeepSeek Harness", ["package"] = "@deepseek-ai/dsh", ["docs"] = "https://github.com/deepseek-ai/deepseek-harness", ["arguments"] = "web --no-open", ["webUrl"] = "http://127.0.0.1:3080", ["note"] = "终端启动本地Web服务，再打开本地页面。" },
        };
        internal static string Find(string id)
        {
            var custom = (string)(AgentSettings.ReadPreferences()["agentCliPaths"] as JObject)?[id];
            if (!string.IsNullOrWhiteSpace(custom)) return File.Exists(custom) ? Path.GetFullPath(custom) : null;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var roots = new[] { ToolsRoot, Path.Combine(home, ".local", "bin"), Path.Combine(home, ".bun", "bin"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm") }
                .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(value => value.Trim(' ', '"'))).Where(value => !string.IsNullOrEmpty(value));
            return roots.SelectMany(root => new[] { ".exe", ".cmd", ".bat", ".ps1" }.Select(extension => Path.Combine(root, id + extension))).FirstOrDefault(File.Exists);
        }
        internal static string QuotePowerShell(string value) => "'" + value.Replace("'", "''") + "'";
        internal static string CommandPromptPath()
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var native = Path.Combine(windows, Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32", "cmd.exe");
            if (!File.Exists(native)) throw new FileNotFoundException("未检测到CMD，请在设置中选择可用终端。");
            return native;
        }
        internal static string PowerShellPath()
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var native = Path.Combine(windows, Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(native)) throw new FileNotFoundException("未检测到Windows PowerShell，请在设置中选择可用终端。");
            return native;
        }
        internal static IDictionary<string, string> EnvironmentForTerminal()
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var node = (string)RuntimeLocation.Resolve()["node"];
            var nodeDirectory = Path.IsPathRooted(node) ? Path.GetDirectoryName(node) : null;
            values["PATH"] = ToolsRoot + Path.PathSeparator + (nodeDirectory == null ? "" : nodeDirectory + Path.PathSeparator) + Environment.GetEnvironmentVariable("PATH");
            // The terminal keeps its CLI's authentication and approval configuration.
            values["LC_ALL"] = null; values["LC_CTYPE"] = null;
            var network = new ProcessStartInfo(node) { UseShellExecute = false, CreateNoWindow = true };
            NetworkSettings.Configure(network);
            foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "http_proxy", "https_proxy", "ALL_PROXY", "all_proxy", "NO_PROXY", "no_proxy" }) values[key] = network.EnvironmentVariables[key];
            if (network.Arguments.StartsWith("--use-env-proxy", StringComparison.Ordinal)) values["GIS_AGENT_USE_ENV_PROXY"] = "1";
            return values;
        }
    }
}
