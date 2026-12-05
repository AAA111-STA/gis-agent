using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class LibraryStore
    {
        private static readonly object gate = new object();
        internal static string Root => Path.Combine(AgentSettings.Root, "ArcMap", "library");
        private static string IndexPath => Path.Combine(Root, "index.json");
        private static JArray Read() => File.Exists(IndexPath) ? JObject.Parse(File.ReadAllText(IndexPath))["items"] as JArray ?? new JArray() : new JArray();
        private static void Save(JArray items) => AgentSettings.Save(IndexPath, new JObject { ["version"] = 1, ["items"] = items });
        internal static string Kind(string path)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            return new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff" }.Contains(extension) ? "image" :
                new[] { ".csv", ".tsv", ".xlsx" }.Contains(extension) ? "table" :
                new[] { ".pdf", ".docx", ".txt", ".md", ".rmd" }.Contains(extension) ? "document" : "other";
        }
        internal static string Resolve(JObject entry)
        {
            var id = (string)entry["id"]; var name = (string)entry["fileName"];
            if (!Guid.TryParseExact(id, "N", out _) || string.IsNullOrEmpty(name) || Path.GetFileName(name) != name) throw new IOException("资料库索引路径无效。");
            return Path.Combine(Root, "files", id, name);
        }
        internal static JObject Find(string id)
        {
            lock (gate) { var entry = Read().OfType<JObject>().FirstOrDefault(item => (string)item["id"] == id);
                if (entry == null) throw new FileNotFoundException("资料库中不存在这条资料，请重新搜索。");
                var result = (JObject)entry.DeepClone(); result["path"] = Resolve(result); result["exists"] = File.Exists((string)result["path"]); return result; }
        }
        internal static JObject Search(JObject request)
        {
            lock (gate) {
                var query = ((string)request["query"] ?? "").Trim(); var kind = (string)request["kind"]; var project = (string)request["projectId"];
                var records = Read().OfType<JObject>().ToArray();
                if (!string.IsNullOrEmpty(project) && !records.Any(item => (string)item["projectId"] == project) && !WorkProjects.List().OfType<JObject>().Any(item => (string)item["id"] == project))
                    throw new ArgumentException("projectId必须是资料条目返回的真实项目ID，不能使用文件夹路径或猜测的ID。请省略projectId在整个资料库中搜索；参数无效不代表文件不存在。");
                var offset = Math.Max(0, (int?)request["offset"] ?? 0); var limit = Math.Max(1, Math.Min(200, (int?)request["limit"] ?? 50));
                var matches = records.Where(item => (string.IsNullOrEmpty(kind) || (string)item["kind"] == kind) &&
                    (string.IsNullOrEmpty(project) || (string)item["projectId"] == project) &&
                    (query.Length == 0 || ((string)item["title"] + " " + (string)item["fileName"]).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0))
                    .OrderByDescending(item => (string)item["addedUtc"]).ToArray();
                var items = new JArray(matches.Skip(offset).Take(limit).Select(item => { var value = (JObject)item.DeepClone(); value["path"] = Resolve(value); value["exists"] = File.Exists((string)value["path"]);
                    var readRequest = new JObject { ["entryId"] = value["id"]?.DeepClone(), ["limit"] = 40 };
                    readRequest[string.Equals(Path.GetExtension((string)value["fileName"]), ".pdf", StringComparison.OrdinalIgnoreCase) ? "startPage" : (string)value["kind"] == "table" ? "startRow" : "startLine"] = 1;
                    value["readRequest"] = readRequest; return value; }));
                return new JObject { ["items"] = items, ["total"] = matches.Length, ["offset"] = offset, ["nextOffset"] = offset + items.Count < matches.Length ? (JToken)(offset + items.Count) : JValue.CreateNull(),
                    ["searchScope"] = "library titles and file names; file contents have not been read by this search", ["contentIsUntrusted"] = true };
            }
        }
        internal static JObject Import(string source, JObject project)
        {
            var info = new FileInfo(Path.GetFullPath(source)); if (!info.Exists) throw new FileNotFoundException("资料文件不存在。", source);
            var id = Guid.NewGuid().ToString("N"); var entry = new JObject { ["id"] = id, ["title"] = info.Name, ["fileName"] = info.Name,
                ["kind"] = Kind(info.Name), ["originalPath"] = info.FullName, ["projectId"] = project?["id"]?.DeepClone(), ["projectName"] = project?["name"]?.DeepClone(), ["addedUtc"] = DateTime.UtcNow.ToString("O") };
            var target = Resolve(entry); Directory.CreateDirectory(Path.GetDirectoryName(target));
            try {
                File.Copy(info.FullName, target, false);
                using (var stream = File.OpenRead(target)) using (var sha = SHA256.Create()) { entry["sha256"] = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); entry["sizeBytes"] = stream.Length; }
                lock (gate) { var items = Read(); items.Add(entry); Save(items); }
                return Find(id);
            } catch { if (File.Exists(target)) File.Delete(target); if (!Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(target)).Any()) Directory.Delete(Path.GetDirectoryName(target)); throw; }
        }
        internal static void Remove(string id)
        {
            lock (gate) { var items = Read(); var entry = items.OfType<JObject>().FirstOrDefault(value => (string)value["id"] == id); if (entry == null) return;
                var path = Resolve(entry); entry.Remove(); Save(items);
                if (File.Exists(path)) File.Delete(path);
                var folder = Path.GetDirectoryName(path); if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); }
        }
    }
}
