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
            return servers;
        }

        private static JObject DetectLocalGeevizPreset()
        {
            try
            {
                var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var cfgPath = Path.Combine(userProfile, ".gemini", "config", "mcp_config.json");
                if (File.Exists(cfgPath))
                {
                    var cfg = JObject.Parse(File.ReadAllText(cfgPath, Encoding.UTF8));
                    var gee = cfg["mcpServers"]?["geeviz"] as JObject;
                    if (gee != null && !string.IsNullOrEmpty((string)gee["command"]) && File.Exists((string)gee["command"]))
                    {
                        return new JObject
                        {
                            ["name"] = "geeviz",
                            ["transport"] = "stdio",
                            ["command"] = gee["command"]?.DeepClone(),
                            ["args"] = (gee["args"] as JArray)?.DeepClone() ?? new JArray(),
                            ["env"] = (gee["env"] as JObject)?.DeepClone() ?? new JObject(),
                            ["enabled"] = false,
                        };
                    }
                }
                var py = Path.Combine(userProfile, ".local", "share", "mcp", "geeviz", ".venv", "Scripts", "python.exe");
                var launch = Path.Combine(userProfile, ".local", "share", "mcp", "geeviz", "launch.py");
                if (File.Exists(py) && File.Exists(launch))
                {
                    return new JObject
                    {
                        ["name"] = "geeviz",
                        ["transport"] = "stdio",
                        ["command"] = py,
                        ["args"] = new JArray(launch),
                        ["env"] = new JObject { ["PYTHONUTF8"] = "1", ["PYTHONUNBUFFERED"] = "1" },
                        ["enabled"] = false,
                    };
                }
            }
            catch { }
            return null;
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
