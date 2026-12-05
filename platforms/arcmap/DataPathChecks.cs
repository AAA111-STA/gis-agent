using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    // Filesystem preflight has no ArcObjects dependency and never substitutes a guessed path.
    internal static class DataPathChecks
    {
        internal static JObject Failure(Exception error)
        {
            var result = new JObject { ["error"] = error.Message };
            if (error.Data["diagnostic"] is string detail) result["diagnostic"] = JObject.Parse(detail);
            if (error.Data.Contains("analysisStarted")) result["analysisStarted"] = (bool)error.Data["analysisStarted"];
            return result;
        }
        private static Exception Invalid(string code, string message, string path, string phase, JObject extra = null)
        {
            var detail = extra ?? new JObject(); detail["code"] = code; detail["phase"] = phase; detail["path"] = path;
            var error = new IOException(message); error.Data["diagnostic"] = detail.ToJson(); return error;
        }
        internal static string FullPath(string path, string phase)
        {
            if (string.IsNullOrWhiteSpace(path)) throw Invalid("path_required", "需要实际数据路径；可以指定目录或选择关联项目。", path, phase);
            try {
                // Reject drive-relative paths (C:foo) as well as ordinary relative paths.
                if (!Path.IsPathRooted(path) || !(path.StartsWith(@"\\") || path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/')))
                    throw new ArgumentException();
                var full = Path.GetFullPath(path);
                return full.Length > Path.GetPathRoot(full).Length ? full.TrimEnd('\\', '/') : full;
            } catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException) {
                throw Invalid("invalid_path", "请提供完整的绝对路径，不能把图层名或相对路径当作磁盘数据路径：" + path, path, phase);
            }
        }
        private static FileAttributes? Attributes(string path, string phase)
        {
            try { return File.GetAttributes(path); }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException) { return null; }
            catch (Exception error) when (error is UnauthorizedAccessException || error is IOException) {
                throw Invalid("path_unavailable", "无法访问路径，请检查磁盘、网络连接或读取权限：" + path, path, phase);
            }
        }
        internal static string DirectoryPath(string path, string phase = "data_discovery")
        {
            if (string.IsNullOrWhiteSpace(path)) throw Invalid("directory_required", "尚未指定数据目录。请使用用户给出的目录，或先读取当前工程/关联项目获取目录。", path, phase);
            path = FullPath(path, phase); var attributes = Attributes(path, phase);
            if (attributes == null) throw Missing(path, phase);
            if ((attributes.Value & FileAttributes.Directory) == 0) throw Invalid("directory_expected", "该路径是文件，需要指定其所在目录：" + path, path, phase,
                new JObject { ["parentDirectory"] = Path.GetDirectoryName(path) });
            return path;
        }
        private static bool Database(string path) => new[] { ".gdb", ".mdb", ".sde" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        internal static void Dataset(string path)
        {
            path = FullPath(path, "input_preflight");
            // Catalog dataset paths are not physical files. Verify their actual workspace first;
            // ArcObjects must still verify that the feature class/table really exists within it.
            for (var parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (Database(parent)) { if (Attributes(parent, "input_preflight") == null) throw Missing(parent, "input_preflight"); return; }
            var attributes = Attributes(path, "input_preflight");
            if (attributes == null) throw Missing(path, "input_preflight");
            if (Database(path)) throw Invalid("dataset_container", "这是地理数据库容器，请先列出其中的数据集，再选择实际输入：" + path, path, "input_preflight", new JObject { ["nextTool"] = "gis_list_geodatabase" });
            // Arc/INFO grids and other ArcObjects directory datasets are valid; an arbitrary
            // folder is not. Preserve known grid/TIN markers rather than rejecting all directories.
            if ((attributes.Value & FileAttributes.Directory) != 0 && !File.Exists(Path.Combine(path, "hdr.adf")) && !File.Exists(Path.Combine(path, "tdenv.adf")))
                throw Invalid("dataset_container", "这是文件夹，请先查找其中真实的数据集，不能将文件夹作为数据文件打开：" + path, path, "input_preflight", new JObject { ["nextTool"] = "gis_find_data" });
            if (string.Equals(Path.GetExtension(path), ".shp", StringComparison.OrdinalIgnoreCase)) {
                var missing = new[] { ".shx", ".dbf" }.Select(ext => Path.ChangeExtension(path, ext)).Where(file => !File.Exists(file)).ToArray();
                if (missing.Length > 0) throw Invalid("shapefile_incomplete", "Shapefile 缺少必要的同名配套文件，请保留 .shp、.shx 和 .dbf 一起使用：" + path, path, "input_preflight", new JObject { ["missingFiles"] = new JArray(missing) });
            }
        }
        private static Exception Missing(string path, string phase)
        {
            var detail = Nearby(path); var candidates = detail["candidates"] as JArray;
            var hint = candidates?.Count > 0 ? "；找到相近的实际路径，请核对后读取：" + string.Join("；", candidates.Values<string>())
                : detail["existingAncestor"] != null ? "；请从已存在的上级目录继续查找：" + (string)detail["existingAncestor"] : "；请检查磁盘或网络位置";
            detail["exists"] = false;
            return Invalid("path_not_found", "路径不存在：" + path + hint + "。该路径不能作为已打开的数据集或已生成的结果。", path, phase, detail);
        }
        private static string Compact(string value) => value.Replace("\\", "").Replace("/", "").ToUpperInvariant();
        private static int Distance(string first, string second)
        {
            if (Math.Abs(first.Length - second.Length) > 2) return 3;
            var row = Enumerable.Range(0, second.Length + 1).ToArray();
            for (var i = 1; i <= first.Length; i++) { var previous = row[0]; row[0] = i;
                for (var j = 1; j <= second.Length; j++) { var old = row[j]; row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previous + (first[i - 1] == second[j - 1] ? 0 : 1)); previous = old; }
            }
            return row[second.Length];
        }
        private static JObject Nearby(string path)
        {
            var detail = new JObject { ["candidates"] = new JArray(), ["candidatePolicy"] = "observed_paths_only; inspect before choosing; never silently replace an ambiguous path" };
            var ancestor = Path.GetDirectoryName(path);
            while (!string.IsNullOrEmpty(ancestor) && !Directory.Exists(ancestor)) ancestor = Path.GetDirectoryName(ancestor);
            if (string.IsNullOrEmpty(ancestor)) return detail;
            detail["existingAncestor"] = ancestor;
            var suffix = path.Substring(ancestor.TrimEnd('\\', '/').Length).TrimStart('\\', '/').Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            var timer = Stopwatch.StartNew(); var budget = 600; var children = new JArray(); var candidates = new List<Tuple<int, string>>();
            var queue = new Queue<Tuple<string, int>>(); queue.Enqueue(Tuple.Create(ancestor, 0)); var limited = false;
            while (queue.Count > 0 && budget > 0 && timer.ElapsedMilliseconds < 400) {
                var current = queue.Dequeue();
                try {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(current.Item1)) {
                        if (--budget <= 0 || timer.ElapsedMilliseconds >= 400) { limited = true; break; }
                        var attrs = File.GetAttributes(entry); var directory = (attrs & FileAttributes.Directory) != 0;
                        if (current.Item2 == 0 && children.Count < 40) children.Add(new JObject { ["path"] = entry, ["directory"] = directory });
                        var relative = entry.Substring(ancestor.TrimEnd('\\', '/').Length).TrimStart('\\', '/');
                        // A missing slash or a small typo in one segment can be suggested from
                        // real children, including X/原始数据 versus XV原始数据. Never synthesize files.
                        var distance = Distance(Compact(relative), Compact(suffix[0]));
                        if (distance <= 2) {
                            var target = entry; foreach (var tail in suffix.Skip(1)) target = Path.Combine(target, tail);
                            if (Directory.Exists(target) || File.Exists(target)) candidates.Add(Tuple.Create(distance, target));
                        }
                        if (directory && current.Item2 < 1 && !Database(entry) && (attrs & FileAttributes.ReparsePoint) == 0) queue.Enqueue(Tuple.Create(entry, current.Item2 + 1));
                    }
                } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { detail["inaccessibleNearbyEntries"] = true; }
            }
            detail["nearbyEntries"] = children; detail["suggestionsLimited"] = limited || queue.Count > 0;
            detail["candidates"] = new JArray(candidates.OrderBy(item => item.Item1).ThenBy(item => item.Item2, StringComparer.OrdinalIgnoreCase).Select(item => item.Item2).Distinct(StringComparer.OrdinalIgnoreCase).Take(5));
            return detail;
        }
    }
}
