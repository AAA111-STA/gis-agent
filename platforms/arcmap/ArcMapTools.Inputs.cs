using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ESRI.ArcGIS.Carto;
using ESRI.ArcGIS.Geodatabase;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        // Inspect only metadata here; do not scan every national feature just to open an input.
        private static JObject InputMetadata(string path)
        {
            var dataset = OpenDataset(path);
            try {
                var info = DatasetInfo(dataset, catalogPath: path);
                if (dataset is IFeatureClass fc)
                {
                    try
                    {
                        var wsType = dataset.Workspace?.Type;
                        var isSmallLocalShp = string.Equals(Path.GetExtension(path), ".shp", StringComparison.OrdinalIgnoreCase) && File.Exists(path) && new FileInfo(path).Length <= 25L * 1024 * 1024;
                        if (wsType != esriWorkspaceType.esriRemoteDatabaseWorkspace && (!string.Equals(Path.GetExtension(path), ".shp", StringComparison.OrdinalIgnoreCase) || isSmallLocalShp))
                            info["featureCount"] = fc.FeatureCount(null);
                    }
                    catch { }
                }
                if (dataset is ITable table) {
                    var fields = new JArray();
                    for (var i = 0; i < Math.Min(100, table.Fields.FieldCount); i++) {
                        var field = table.Fields.get_Field(i);
                        fields.Add(new JObject { ["name"] = field.Name, ["type"] = field.Type.ToString() });
                    }
                    info["fields"] = fields;
                }
                return info;
            } finally { Release(dataset); }
        }
        internal static string[] AnalysisInputPaths(JObject request)
        {
            var paths = new List<string>();
            if ((string)request["engine"] == "gdal") {
                if (!string.IsNullOrWhiteSpace((string)request["source"])) paths.Add((string)request["source"]);
            } else {
                var values = request["parameters"] as JArray ?? new JArray();
                foreach (JObject definition in request["parameterMetadata"] as JArray ?? new JArray()) {
                    var index = (int)definition["index"]; var type = (string)definition["type"] ?? "";
                    if (!((string)definition["direction"] ?? "").EndsWith("Input", StringComparison.OrdinalIgnoreCase) || index >= values.Count) continue;
                    if (!new[] { "Feature", "Raster", "Table", "Mosaic", "Tin" }.Any(kind => type.IndexOf(kind, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                    AddInputPaths(values[index], paths);
                }
            }
            return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        private static void AddInputPaths(JToken value, List<string> paths)
        {
            if (value is JArray array) { foreach (var item in array) AddInputPaths(item, paths); return; }
            if (value?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)value) || (string)value == "#") return;
            var text = ((string)value).Trim();
            // A multi-value path uses semicolons outside quoted paths, not CSV commas.
            var quote = '\0'; var start = 0;
            for (var i = 0; i <= text.Length; i++) {
                if (i < text.Length && (text[i] == '\'' || text[i] == '"')) { if (quote == '\0') quote = text[i]; else if (quote == text[i]) quote = '\0'; }
                if (i == text.Length || text[i] == ';' && quote == '\0') {
                    var path = text.Substring(start, i - start).Trim().Trim('\'', '"'); start = i + 1;
                    if (path.Length > 0 && path != "#") paths.Add(path);
                }
            }
        }
        private async Task<JObject> PrepareInputs(JObject args, JObject association)
        {
            var paths = (args["paths"] as JArray ?? throw new ArgumentException("需要实际输入数据路径。"))
                .Values<string>().Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0 || paths.Length > 32) throw new ArgumentException("一次需提供1到32个实际输入数据集；目录或数据库需先发现其中的数据集。");
            // Check the entire batch before opening any layer or touching the host context.
            try { foreach (var path in paths) DataPathChecks.Dataset(path); }
            catch (Exception error) { error.Data["analysisStarted"] = false; throw; }
            var document = Document; var map = Map; var inputs = new JArray();
            var snapshot = Snapshot(association, Array.Empty<string>(), true);
            var known = (snapshot["layers"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            foreach (var path in paths) {
                if (!ReferenceEquals(document, Document) || !ReferenceEquals(map, Map) || contextGuard != null && !contextGuard()) throw new InvalidOperationException("打开输入期间工程或权限已变化，已停止后续分析。");
                Progress?.Invoke("正在检查输入“" + Path.GetFileName(path) + "”的数据类型、字段与空间参考…");
                var token = ContextToken();
                var info = await RunOnSta(() => InputMetadata(path));
                if (!ReferenceEquals(document, Document) || !ReferenceEquals(map, Map) || token != ContextToken() || contextGuard != null && !contextGuard()) throw new InvalidOperationException("输入检查期间工程、图层或权限发生变化，请重新核对后再打开。");
                var existing = known.FirstOrDefault(layer =>
                    (bool?)layer["valid"] != false && SameInputSource((string)layer["source"], path));
                JObject loaded;
                if (existing == null) {
                    Progress?.Invoke("正在当前工程打开输入“" + Path.GetFileName(path) + "”…");
                    loaded = AddToMap(path);
                    known.Add(new JObject { ["source"] = path, ["name"] = loaded["name"], ["valid"] = true });
                } else {
                    EnsureInputVisible(path);
                    loaded = new JObject { ["source"] = path, ["name"] = existing["name"], ["alreadyInMap"] = true };
                }
                inputs.Add(new JObject { ["source"] = path, ["inspected"] = true, ["loaded"] = true, ["dataset"] = info, ["mapLayer"] = loaded });
                Progress?.Invoke("输入“" + Path.GetFileName(path) + "”已在当前工程打开。");
                await Task.Yield();
            }
            if (!ReferenceEquals(document, Document) || !ReferenceEquals(map, Map) || contextGuard != null && !contextGuard()) throw new InvalidOperationException("输入打开后工程或权限已变化，未继续分析。");
            return new JObject { ["status"] = "loaded", ["inputs"] = inputs, ["contextToken"] = ContextToken() };
        }
        private void EnsureInputVisible(string path)
        {
            Func<ILayer, bool> show = null;
            show = layer => {
                var found = layer is IFeatureLayer feature && feature.FeatureClass is IDataset dataset && SameInputSource((string)DatasetInfo(dataset)["source"], path) ||
                    layer is IRasterLayer raster && SameInputSource(raster.FilePath, path);
                if (layer is ICompositeLayer group) for (var i = 0; i < group.Count; i++) if (show(group.get_Layer(i))) found = true;
                if (found) layer.Visible = true;
                return found;
            };
            for (var i = 0; i < Map.LayerCount; i++) show(Map.get_Layer(i));
            Document.UpdateContents(); Document.ActiveView.PartialRefresh(esriViewDrawPhase.esriViewGeography, null, null);
        }
        private static bool SameInputSource(string first, string second) => first != null && second != null && string.Equals(first.Replace('\\', '/').TrimEnd('/'), second.Replace('\\', '/').TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }
}
