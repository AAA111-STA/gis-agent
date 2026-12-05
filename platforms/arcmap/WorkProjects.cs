using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal static class WorkProjects
    {
        private static string StorePath => Path.Combine(AgentSettings.Root, "ArcMap", "work-projects.json");
        private static JObject Read() => File.Exists(StorePath) ? JObject.Parse(File.ReadAllText(StorePath)) : new JObject();
        internal static JArray List() => Read()["projects"] as JArray ?? new JArray();
        internal static JObject SidebarGroups() => Read()["sidebarGroups"] as JObject ?? new JObject();
        internal static void SetSidebarGroup(string key, JObject value) { var store = Read(); var groups = store["sidebarGroups"] as JObject ?? new JObject(); store["sidebarGroups"] = groups; groups[key] = value.DeepClone(); AgentSettings.Save(StorePath, store); }
        internal static void Remove(string id) { var store = Read(); var projects = store["projects"] as JArray ?? new JArray(); var entry = projects.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == id); entry?.Remove(); if ((string)store["activeId"] == id) store["activeId"] = JValue.CreateNull(); AgentSettings.Save(StorePath, store); }
        internal static void RemoveFromSidebar(string key, string id, string root)
        {
            var store = Read();
            var groups = store["sidebarGroups"] as JObject ?? new JObject();
            var keys = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrEmpty(key)) keys.Add(key);
            if (!string.IsNullOrEmpty(root) && (key == null || !key.StartsWith("map:", StringComparison.Ordinal)))
                keys.Add("root:" + root);
            foreach (var name in keys.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var metadata = (groups[name] as JObject)?.DeepClone() as JObject ?? new JObject();
                metadata["hidden"] = true;
                groups[name] = metadata;
            }
            store["sidebarGroups"] = groups;
            if (id != null) { (store["projects"] as JArray)?.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == id)?.Remove(); if ((string)store["activeId"] == id) store["activeId"] = JValue.CreateNull(); }
            if (!string.IsNullOrEmpty(root))
            {
                foreach (var match in (store["projects"] as JArray ?? new JArray()).OfType<JObject>().Where(item => string.Equals((string)item["researchRoot"], root, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    if ((string)store["activeId"] == (string)match["id"]) store["activeId"] = JValue.CreateNull();
                    match.Remove();
                }
            }
            AgentSettings.Save(StorePath, store);
        }
        internal static JObject FromFolder(string root)
        {
            var existing = List().OfType<JObject>().FirstOrDefault(p => string.Equals((string)p["researchRoot"], root, StringComparison.OrdinalIgnoreCase));
            var project = existing == null ? new JObject() : (JObject)existing.DeepClone();
            project["researchRoot"] = root; project["name"] = Path.GetFileName(root.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty((string)project["name"])) project["name"] = root;
            var databases = new System.Collections.Generic.HashSet<string>((project["geodatabases"] as JArray ?? new JArray()).Values<string>(), StringComparer.OrdinalIgnoreCase);
            try { foreach (var path in Directory.EnumerateFileSystemEntries(root)) {
                var extension = Path.GetExtension(path);
                if (extension.Equals(".gdb", StringComparison.OrdinalIgnoreCase) && Directory.Exists(path) ||
                    (extension.Equals(".mdb", StringComparison.OrdinalIgnoreCase) || extension.Equals(".sde", StringComparison.OrdinalIgnoreCase)) && File.Exists(path)) databases.Add(path);
            } } catch (UnauthorizedAccessException) { }
            project["geodatabases"] = new JArray(databases); return project;
        }
        internal static JObject Active()
        {
            var store = Read();
            return (store["projects"] as JArray)?.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == (string)store["activeId"]);
        }
        internal static void Save(JObject project, bool select = true)
        {
            var store = Read(); var list = store["projects"] as JArray ?? new JArray(); store["projects"] = list;
            var root = Path.GetFullPath((string)project["researchRoot"]);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("项目目录不存在。");
            project["researchRoot"] = root;
            var existing = list.OfType<JObject>().FirstOrDefault(item => string.Equals((string)item["researchRoot"], root, StringComparison.OrdinalIgnoreCase));
            project["id"] = (string)existing?["id"] ?? (string)project["id"] ?? Guid.NewGuid().ToString("N");
            existing = list.OfType<JObject>().FirstOrDefault(item => (string)item["id"] == (string)project["id"]);
            if (existing != null) existing.Replace(project.DeepClone()); else list.Add(project.DeepClone());
            if (select) { store["activeId"] = project["id"]?.DeepClone(); var groups = store["sidebarGroups"] as JObject; foreach (var key in new[] { "id:" + (string)project["id"], "root:" + root }) if (groups?[key] is JObject metadata) metadata["hidden"] = false; }
            AgentSettings.Save(StorePath, store);
        }
        internal static void Select(JObject project)
        {
            var store = Read(); store["activeId"] = project?["id"]?.DeepClone(); AgentSettings.Save(StorePath, store);
        }
        internal static string PermissionMode
        {
            get => (string)Read()["permissionMode"] ?? "ask";
            set { var store = Read(); store["permissionMode"] = value; AgentSettings.Save(StorePath, store); }
        }
    }

}
