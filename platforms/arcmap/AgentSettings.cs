using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class AgentSettings
    {
        internal static readonly string Root = Environment.GetEnvironmentVariable("GIS_AGENT_DATA_DIR") ?? RuntimeLocation.SettingsRoot;
        private static readonly string modelPath = Path.Combine(Root, "arcmap-model.json");
        private static readonly string profilesPath = Path.Combine(Root, "arcmap-models.json");
        internal static string ExtensionsDirectory => Path.Combine(Root, "ArcMap", "agent");
        private static readonly string mcpPath = Path.Combine(Root, "ArcMap", "mcp.json");
        private static readonly string preferencesPath = Path.Combine(Root, "ArcMap", "preferences.json");
        private static readonly string weatherPath = Path.Combine(Root, "ArcMap", "weather-cache.json");
        // geeviz 的 MCP 说明约 7 万字符，默认 32 KB 上限会拒绝连接；预留多语言余量。
        private const int GeevizInstructionBytes = 262144;

        internal static JObject ReadPreferences() => Read(preferencesPath);
        internal static void SavePreferences(JObject value) => Save(preferencesPath, value);
        internal static JObject ReadWeatherCache() => Read(weatherPath);
        internal static void SaveWeatherCache(JObject value) => Save(weatherPath, value);

        internal static JObject ReadModel()
        {
            var model = Read(modelPath);
            var secret = (string)model["protectedKey"];
            model.Remove("protectedKey");
            if (!string.IsNullOrEmpty(secret))
                model["apiKey"] = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser));
            var protectedHeaders = (string)model["protectedHeaders"]; model.Remove("protectedHeaders");
            if (!string.IsNullOrEmpty(protectedHeaders)) model["headers"] = JObject.Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedHeaders), null, DataProtectionScope.CurrentUser)));
            return model;
        }

        internal static void SaveModel(JObject model)
        {
            var profiles = ReadProfiles();
            var id = (string)model["profileId"];
            if (string.IsNullOrEmpty(id)) id = Guid.NewGuid().ToString("N");
            model["profileId"] = id;
            var existing = profiles.OfType<JObject>().FirstOrDefault(item => (string)item["profileId"] == id);
            if (existing != null) existing.Replace(model.DeepClone());
            else profiles.Add(model.DeepClone());
            SaveProfiles(profiles);
            Save(modelPath, ProtectModel(model));
        }

        private static JObject ProtectModel(JObject model)
        {
            var stored = (JObject)model.DeepClone();
            stored.Remove("apiKey");
            stored.Remove("headers");
            if (model["headers"] is JObject headers && headers.Count > 0) stored["protectedHeaders"] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(headers.ToJson()), null, DataProtectionScope.CurrentUser));
            var apiKey = (string)model["apiKey"];
            if (!string.IsNullOrEmpty(apiKey))
                stored["protectedKey"] = Convert.ToBase64String(ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(apiKey), null, DataProtectionScope.CurrentUser));
            return stored;
        }

        internal static JArray ReadProfiles()
        {
            var value = Read(profilesPath)["profiles"] as JArray ?? new JArray();
            foreach (var profile in value.OfType<JObject>())
            {
                var secret = (string)profile["protectedKey"];
                profile.Remove("protectedKey");
                if (!string.IsNullOrEmpty(secret)) profile["apiKey"] = Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser));
                var protectedHeaders = (string)profile["protectedHeaders"]; profile.Remove("protectedHeaders");
                if (!string.IsNullOrEmpty(protectedHeaders)) profile["headers"] = JObject.Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedHeaders), null, DataProtectionScope.CurrentUser)));
            }
            if (value.Count == 0)
            {
                var old = ReadModel();
                if (!string.IsNullOrEmpty((string)old["modelId"]))
                {
                    old["profileId"] = (string)old["profileId"] ?? "legacy";
                    value.Add(old);
                }
            }
            return value;
        }

        internal static void SaveProfiles(JArray profiles) => Save(profilesPath, new JObject
        {
            ["profiles"] = new JArray(profiles.OfType<JObject>().Select(ProtectModel)),
        });

        internal static JArray ReadMcpServers()
        {
            var servers = new JArray();
            var secret = (string)Read(mcpPath)["protectedServers"];
            if (!string.IsNullOrEmpty(secret))
                servers = JArray.Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser)));
            if (!servers.OfType<JObject>().Any(s => string.Equals((string)s["name"], "geeviz", StringComparison.OrdinalIgnoreCase)))
            {
                var preset = DetectLocalGeevizPreset();
                if (preset != null) servers.Add(preset);
            }
            else
            {
                // 旧配置可能没有指令上限；geeviz 的说明超过默认 32 KB，需要放宽后才能连接。
                foreach (var geeviz in servers.OfType<JObject>()
                    .Where(s => string.Equals((string)s["name"], "geeviz", StringComparison.OrdinalIgnoreCase)))
                {
                    if (geeviz["maxInstructionBytes"] == null)
                        geeviz["maxInstructionBytes"] = GeevizInstructionBytes;
                }
            }
            return servers;
        }

        /// <summary>
        /// 检测本机已有的 geeviz 安装并生成默认启用的 MCP 预设。
        /// 优先读取常见 MCP 客户端配置，再探测标准安装目录，避免用户重复配置。
        /// </summary>
        private static JObject DetectLocalGeevizPreset()
        {
            try
            {
                var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

                var configPaths = new[]
                {
                    Path.Combine(userProfile, ".gemini", "config", "mcp_config.json"),
                    Path.Combine(appData, "Claude", "claude_desktop_config.json"),
                    Path.Combine(userProfile, ".cursor", "mcp.json"),
                };
                foreach (var configPath in configPaths)
                {
                    var preset = ReadGeevizFromConfig(configPath);
                    if (preset != null) return preset;
                }

                var roots = new[]
                {
                    Path.Combine(userProfile, ".local", "share", "mcp", "geeviz"),
                    Path.Combine(localAppData, "mcp", "geeviz"),
                    Path.Combine(localAppData, "Programs", "geeviz"),
                };
                foreach (var root in roots)
                {
                    var preset = ReadGeevizFromRoot(root);
                    if (preset != null) return preset;
                }
            }
            catch { }
            return null;
        }

        /// <summary>从 MCP 客户端配置的 mcpServers.geeviz 读取启动信息。</summary>
        private static JObject ReadGeevizFromConfig(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath)) return null;
            var config = JObject.Parse(File.ReadAllText(configPath, Encoding.UTF8));
            var gee = config["mcpServers"]?["geeviz"] as JObject;
            if (gee == null) return null;
            return BuildGeevizPreset((string)gee["command"], gee["args"] as JArray,
                gee["env"] as JObject, (string)gee["cwd"]);
        }

        /// <summary>从标准安装目录（.venv + launch.py）读取 geeviz。</summary>
        private static JObject ReadGeevizFromRoot(string root)
        {
            var python = Path.Combine(root, ".venv", "Scripts", "python.exe");
            var launch = Path.Combine(root, "launch.py");
            if (!File.Exists(python) || !File.Exists(launch)) return null;
            return BuildGeevizPreset(python, new JArray(launch), null, root);
        }

        /// <summary>统一补齐环境变量、工作目录与启动超时，默认启用。</summary>
        private static JObject BuildGeevizPreset(string command, JArray args, JObject env, string cwd)
        {
            if (string.IsNullOrWhiteSpace(command) || !File.Exists(command)) return null;

            var presetEnv = env == null ? new JObject() : (JObject)env.DeepClone();
            if (presetEnv["PYTHONUTF8"] == null) presetEnv["PYTHONUTF8"] = "1";
            if (presetEnv["PYTHONUNBUFFERED"] == null) presetEnv["PYTHONUNBUFFERED"] = "1";
            // 旧配置可能没有项目号，允许从系统环境变量补齐，避免 GEE 初始化失败。
            var project = Environment.GetEnvironmentVariable("GEE_PROJECT");
            if (presetEnv["GEE_PROJECT"] == null && !string.IsNullOrWhiteSpace(project))
                presetEnv["GEE_PROJECT"] = project;

            var presetArgs = args == null ? new JArray() : (JArray)args.DeepClone();
            if (string.IsNullOrWhiteSpace(cwd))
            {
                foreach (var value in presetArgs.OfType<JValue>())
                {
                    var arg = (string)value;
                    if (!string.IsNullOrEmpty(arg) && arg.EndsWith(".py", StringComparison.OrdinalIgnoreCase) && File.Exists(arg))
                    {
                        cwd = Path.GetDirectoryName(arg);
                        break;
                    }
                }
            }

            var preset = new JObject
            {
                ["name"] = "geeviz",
                ["transport"] = "stdio",
                ["command"] = command,
                ["args"] = presetArgs,
                ["env"] = presetEnv,
                ["enabled"] = true,
                // geeviz 首次加载要导入 earthengine 等依赖，留出足够但不过长的超时。
                ["startupTimeoutMs"] = 20000,
                // geeviz 返回的 MCP 说明约 7 万字符，默认 32 KB 上限会直接拒绝连接。
                ["maxInstructionBytes"] = GeevizInstructionBytes,
            };
            if (!string.IsNullOrWhiteSpace(cwd)) preset["cwd"] = cwd;
            return preset;
        }

        internal static void SaveMcpServers(JArray servers) => Save(mcpPath, new JObject
        {
            ["protectedServers"] = Convert.ToBase64String(ProtectedData.Protect(
                Encoding.UTF8.GetBytes(servers.ToString()), null, DataProtectionScope.CurrentUser)),
        });

        internal static JObject ReadProject(string projectFile)
        {
            return projectFile == null ? new JObject() : Read(ProjectPath(projectFile));
        }

        internal static void SaveProject(string projectFile, JObject association)
        {
            if (projectFile != null) Save(ProjectPath(projectFile), association);
        }

        private static string ProjectPath(string projectFile)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(projectFile.ToUpperInvariant()));
                return Path.Combine(Root, "ArcMap", BitConverter.ToString(hash).Replace("-", "") + ".json");
            }
        }

        private static JObject Read(string path)
        {
            return File.Exists(path) ? JObject.Parse(File.ReadAllText(path, Encoding.UTF8)) : new JObject();
        }

        internal static void Save(string path, JObject value)
        {
            var folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, value.ToString(), new UTF8Encoding(false));
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path)) { File.Replace(temporary, path, null); }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
