using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class ConversationStore
    {
        private static readonly object writeGate = new object();
        internal static string DirectoryPath => Path.Combine(AgentSettings.Root, "ArcMap", "conversations");
        internal static string SessionDirectory => Path.Combine(AgentSettings.Root, "ArcMap", "sessions");
        // 历史记录中可能是 JSON null；必须按 JObject 取值，避免把 JValue 当成对象继续索引。
        internal static JObject SessionInfo(JObject conversation) => conversation?["agentSession"] as JObject ?? conversation?["piSession"] as JObject;

        internal static JObject New(string projectFile) => new JObject
        {
            ["id"] = Guid.NewGuid().ToString("N"), ["title"] = "新对话", ["projectFile"] = projectFile,
            ["createdUtc"] = DateTime.UtcNow.ToString("O"), ["updatedUtc"] = DateTime.UtcNow.ToString("O"),
            ["messages"] = new JArray(), ["references"] = new JArray(), ["association"] = new JObject(),
        };

        internal static void Save(JObject conversation, bool keepEmpty = false)
        {
            if (!keepEmpty && (conversation["messages"] as JArray)?.Count == 0) return;
            var id = (string)conversation["id"];
            if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("会话标识无效。");
            lock (writeGate) {
                if (IsDeleted(id)) return;
                var path = Path.Combine(DirectoryPath, id + ".json");
                if (File.Exists(path)) {
                    var previous = JObject.Parse(File.ReadAllText(path));
                    var records = (previous["terminalOperations"] as JArray ?? new JArray()).Concat(conversation["terminalOperations"] as JArray ?? new JArray());
                    conversation["terminalOperations"] = new JArray(records.GroupBy(record => (string)record["callId"] ?? record.ToJson()).Select(group => group.Last().DeepClone()));
                    conversation["manualOutputs"] = new JArray((previous["manualOutputs"] as JArray ?? new JArray()).Values<string>().Concat((conversation["manualOutputs"] as JArray ?? new JArray()).Values<string>()).Distinct(StringComparer.OrdinalIgnoreCase));
                }
                conversation["updatedUtc"] = DateTime.UtcNow.ToString("O");
                AgentSettings.Save(path, conversation);
            }
        }
        internal static bool IsDeleted(string id) => File.Exists(Path.Combine(DirectoryPath, ".deleted", id));
        internal static void Delete(string id)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("会话标识无效。");
            lock (writeGate) { var folder = Path.Combine(DirectoryPath, ".deleted"); Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, id), DateTime.UtcNow.ToString("O")); File.Delete(Path.Combine(DirectoryPath, id + ".json")); }
        }

        internal static JArray List(bool archived = false)
        {
            var list = new JArray();
            if (!Directory.Exists(DirectoryPath)) return list;
            foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.json"))
            {
                try
                {
                    var data = JObject.Parse(File.ReadAllText(path));
                    if (((bool?)data["archived"] ?? false) != archived) continue;
                    list.Add(new JObject { ["id"] = data["id"], ["title"] = data["title"],
                        ["projectFile"] = data["projectFile"], ["workProjectId"] = data["workProjectId"] ?? data["association"]?["id"],
                        ["researchRoot"] = data["association"]?["researchRoot"], ["projectName"] = data["association"]?["name"], ["createdUtc"] = data["createdUtc"],
                        ["updatedUtc"] = data["updatedUtc"], ["pinned"] = data["pinned"], ["archived"] = data["archived"], ["specialistRole"] = data["specialistRole"], ["messageCount"] = (data["messages"] as JArray)?.Count ?? 0 });
                }
                catch (Exception error) when (error is IOException || error is Newtonsoft.Json.JsonException) { }
            }
            return new JArray(list.OrderByDescending(item => (bool?)item["pinned"] == true).ThenByDescending(item => (string)item["updatedUtc"]));
        }

        internal static JObject Read(string id)
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("会话标识无效。");
            return JObject.Parse(File.ReadAllText(Path.Combine(DirectoryPath, id + ".json")));
        }
    }
}
