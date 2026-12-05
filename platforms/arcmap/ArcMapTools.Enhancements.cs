using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ESRI.ArcGIS.Carto;
using ESRI.ArcGIS.Display;
using ESRI.ArcGIS.esriSystem;
using ESRI.ArcGIS.Framework;
using ESRI.ArcGIS.Geodatabase;
using ESRI.ArcGIS.Geometry;
using ESRI.ArcGIS.Output;
using Newtonsoft.Json.Linq;
using Path = System.IO.Path;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        [DllImport("user32.dll")]
        private static extern bool UpdateWindow(IntPtr hWnd);

        private System.Windows.Forms.Timer flashTimer;
        private List<IGeometry> activeFlashGeometries;
        private static string BackupFolder => Path.Combine(AgentSettings.Root, "ArcMap", "backups");

        private static readonly string[] DestructiveOrInPlaceTools =
        {
            "DeleteFeatures", "DeleteField", "TruncateTable", "DeleteRows", "Delete",
            "CalculateField", "RepairGeometry", "AddField"
        };

        private static bool NeedsBackup(JObject args)
        {
            if ((bool?)args["overwrite"] == true) return true;
            var tool = (string)args["tool"] ?? "";
            var bare = tool.Contains("_") ? tool.Substring(0, tool.LastIndexOf('_')) : tool;
            return DestructiveOrInPlaceTools.Any(t => string.Equals(t, bare, StringComparison.OrdinalIgnoreCase));
        }

        private static async Task<JObject> CreateSafetyBackupIfNeeded(JObject args, CancellationToken token)
        {
            if (!NeedsBackup(args)) return null;
            string target = null;
            if ((string)args["engine"] == "gdal")
                target = (string)args["output"];
            else
            {
                var parameters = args["parameters"] as JArray;
                var metadata = args["parameterMetadata"] as JArray;
                if (parameters != null && metadata != null)
                {
                    for (var i = 0; i < Math.Min(parameters.Count, metadata.Count); i++)
                    {
                        var dir = (string)metadata[i]["direction"] ?? "";
                        var type = (string)metadata[i]["type"] ?? "";
                        var val = parameters[i]?.Type == JTokenType.String ? (string)parameters[i] : null;
                        if (string.IsNullOrWhiteSpace(val) || !Path.IsPathRooted(val)) continue;
                        if ((bool?)args["overwrite"] == true && dir.IndexOf("Output", StringComparison.OrdinalIgnoreCase) >= 0) { target = val; break; }
                        if (dir.IndexOf("Input", StringComparison.OrdinalIgnoreCase) >= 0 && (new[] { "Feature", "Table", "Raster" }.Any(k => type.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) || ((string)args["tool"] ?? "").StartsWith("Delete_", StringComparison.OrdinalIgnoreCase)))
                        {
                            target = val;
                            break;
                        }
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(target)) return null;
            return await CreateSafetyBackupForPath(target, token, args["tool"]?.DeepClone());
        }

        private static async Task<JObject> CreateSafetyBackupForPath(string target, CancellationToken token, JToken toolToken = null)
        {
            if (string.IsNullOrWhiteSpace(target)) return null;
            var isShp = string.Equals(Path.GetExtension(target), ".shp", StringComparison.OrdinalIgnoreCase);
            var isFile = File.Exists(target);
            if (!isFile && target.IndexOf(".gdb", StringComparison.OrdinalIgnoreCase) < 0 && target.IndexOf(".mdb", StringComparison.OrdinalIgnoreCase) < 0) return null;

            var id = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var folder = Path.Combine(BackupFolder, id);
            Directory.CreateDirectory(folder);
            try
            {
                string backupTarget;
                var files = new JArray();
                if (isShp && File.Exists(target))
                {
                    var copied = new List<string>();
                    foreach (var ext in new[] { ".shp", ".dbf", ".shx", ".prj", ".cpg", ".sbn", ".sbx", ".qix", ".fbn", ".fbx", ".ain", ".aih", ".ixs", ".mxs", ".shp.xml" })
                    {
                        var src = target.Substring(0, target.Length - Path.GetExtension(target).Length) + ext;
                        if (!File.Exists(src)) continue;
                        var dst = Path.Combine(folder, Path.GetFileName(src));
                        File.Copy(src, dst, true);
                        files.Add(new JObject { ["original"] = src, ["backup"] = dst });
                        copied.Add(dst);
                    }
                    if (copied.Count == 0) return null;
                    backupTarget = Path.Combine(folder, Path.GetFileName(target));
                }
                else if (isFile)
                {
                    backupTarget = Path.Combine(folder, Path.GetFileName(target));
                    File.Copy(target, backupTarget, true);
                    files.Add(new JObject { ["original"] = target, ["backup"] = backupTarget });
                    if (IsRasterFile(Path.GetExtension(target))) {
                        var stem = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target));
                        var companions = new[] { target + ".aux.xml", target + ".ovr", target + ".vat.dbf", target + ".vat.cpg", target + ".xml", stem + ".tfw", stem + ".wld" };
                        foreach (var src in companions.Where(File.Exists)) {
                            token.ThrowIfCancellationRequested();
                            var dst = Path.Combine(folder, Path.GetFileName(src)); File.Copy(src, dst, true);
                            files.Add(new JObject { ["original"] = src, ["backup"] = dst });
                        }
                    }
                }
                else if (target.IndexOf(".gdb", StringComparison.OrdinalIgnoreCase) >= 0 || target.IndexOf(".mdb", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var gdbPath = Path.Combine(folder, "backup.gdb");
                    backupTarget = Path.Combine(gdbPath, Path.GetFileName(target));
                    ExecuteNativeGp(new JObject { ["tool"] = "CreateFileGDB_management", ["parameters"] = new JArray(folder, "backup.gdb") }, token);
                    IDataset dataset = null;
                    try {
                        dataset = OpenDataset(target);
                        var copyTool = dataset is IFeatureClass ? "CopyFeatures_management" : dataset is IRasterDataset ? "CopyRaster_management" : "CopyRows_management";
                        ExecuteNativeGp(new JObject { ["tool"] = copyTool, ["parameters"] = new JArray(target, backupTarget) }, token);
                    } finally { Release(dataset); }
                }
                else return null;

                var manifest = new JObject
                {
                    ["backupId"] = id,
                    ["createdUtc"] = DateTime.UtcNow.ToString("O"),
                    ["originalSource"] = target,
                    ["backupPath"] = backupTarget,
                    ["files"] = files,
                    ["tool"] = toolToken,
                };
                File.WriteAllText(Path.Combine(folder, "manifest.json"), manifest.ToString());
                return manifest;
            }
            catch
            {
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
                return null;
            }
        }

        private async Task<JObject> Rollback(JObject args)
        {
            var action = ((string)args["action"] ?? "list").ToLowerInvariant();
            if (action == "list")
            {
                var items = new JArray();
                if (Directory.Exists(BackupFolder))
                {
                    foreach (var dir in Directory.EnumerateDirectories(BackupFolder).OrderByDescending(Directory.GetCreationTimeUtc).Take(25))
                    {
                        var mf = Path.Combine(dir, "manifest.json");
                        if (!File.Exists(mf)) continue;
                        try { items.Add(JObject.Parse(File.ReadAllText(mf))); } catch { }
                    }
                }
                return new JObject { ["backups"] = items, ["count"] = items.Count };
            }
            var id = Required(args, "backupId");
            if (id.IndexOfAny(new[] { '\\', '/', '.' }) >= 0) throw new ArgumentException("备份标识无效。");
            var mfPath = Path.Combine(BackupFolder, id, "manifest.json");
            if (!File.Exists(mfPath)) throw new FileNotFoundException("找不到指定的还原备份：" + id);
            var manifest = JObject.Parse(File.ReadAllText(mfPath));
            var original = (string)manifest["originalSource"];
            var backup = (string)manifest["backupPath"];
            if (manifest["files"] is JArray copiedFiles && copiedFiles.Count > 0)
            {
                foreach (var pair in copiedFiles.OfType<JObject>()) {
                    var source = (string)pair["backup"]; var destination = (string)pair["original"];
                    if (!File.Exists(source)) throw new FileNotFoundException("恢复副本不完整，未还原数据。", source);
                    if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(source)), Path.GetFullPath(Path.Combine(BackupFolder, id)), StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(Path.GetDirectoryName(Path.GetFullPath(destination)), Path.GetDirectoryName(Path.GetFullPath(original)), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("恢复记录的路径不一致，未还原数据。");
                }
                foreach (var pair in copiedFiles.OfType<JObject>()) File.Copy((string)pair["backup"], (string)pair["original"], true);
            }
            else if (string.Equals(Path.GetExtension(original), ".shp", StringComparison.OrdinalIgnoreCase) && File.Exists(backup))
            {
                foreach (var ext in new[] { ".shp", ".dbf", ".shx", ".prj", ".cpg", ".sbn", ".sbx" })
                {
                    var bFile = Path.ChangeExtension(backup, ext);
                    var oFile = Path.ChangeExtension(original, ext);
                    if (File.Exists(bFile)) File.Copy(bFile, oFile, true);
                }
            }
            else if (File.Exists(backup))
            {
                File.Copy(backup, original, true);
            }
            else
            {
                await RunOnSta(() => {
                    IDataset dataset = null;
                    try {
                        dataset = OpenDataset(backup);
                        var tool = dataset is IFeatureClass ? "CopyFeatures_management" : dataset is IRasterDataset ? "CopyRaster_management" : "CopyRows_management";
                        return ExecuteNativeGp(new JObject { ["tool"] = tool, ["parameters"] = new JArray(backup, original), ["overwrite"] = true }, CancellationToken.None);
                    } finally { Release(dataset); }
                });
            }
            Document?.UpdateContents();
            Document?.ActiveView?.Refresh();
            return new JObject
            {
                ["restored"] = true,
                ["backupId"] = id,
                ["originalSource"] = original,
                ["completionStatus"] = "passed",
                ["validationStatus"] = "passed",
                ["note"] = "已从操作前备份快照还原数据并刷新地图视图。",
            };
        }

        private async Task<JObject> HealthCheck(JObject args)
        {
            var targets = new List<string>();
            if (args["paths"] is JArray pathArray)
            {
                foreach (var item in pathArray.Values<string>().Where(v => !string.IsNullOrWhiteSpace(v))) targets.Add(item);
            }
            else
            {
                var snap = Snapshot(new JObject(), System.Array.Empty<string>(), true);
                foreach (var layer in (snap["layers"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    var src = (string)layer["source"];
                    if (!string.IsNullOrWhiteSpace(src)) targets.Add(src);
                }
            }
            var distinctPaths = targets.Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToArray();
            var items = new JArray();
            var warnings = new List<string>();
            var suggestions = new List<string>();
            var wkids = new HashSet<int>();
            var checkGeom = (bool?)args["checkGeometry"] == true;
            foreach (var p in distinctPaths)
            {
                try
                {
                    var isVectorShp = string.Equals(Path.GetExtension(p), ".shp", StringComparison.OrdinalIgnoreCase);
                    var hasPrj = !isVectorShp || File.Exists(Path.ChangeExtension(p, ".prj"));
                    if (!hasPrj) warnings.Add(Path.GetFileName(p) + " 缺少 .prj 投影定义文件，建议先定义投影。");
                    var info = await RunOnSta(() => InputMetadata(p));
                    var sr = info["spatialReference"] as JObject;
                    var wkid = (int?)sr?["wkid"];
                    var srType = (string)sr?["type"];
                    if (wkid.HasValue && wkid.Value > 0) wkids.Add(wkid.Value);
                    if (string.IsNullOrEmpty(srType) || srType == "Unknown")
                        warnings.Add(Path.GetFileName(p) + " 缺乏有效的空间参考坐标系（Unknown）。");
                    else if (string.Equals(srType, "Geographic", StringComparison.OrdinalIgnoreCase))
                        warnings.Add(Path.GetFileName(p) + " 使用经纬度地理坐标系（单位为度），如涉及米制距离缓冲、面积或核密度计算，请先重投影为投影坐标系。");
                    if (checkGeom && (info["type"]?.ToString() ?? "").IndexOf("Feature", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var geomRes = await GeoprocessWorker.Execute(new JObject { ["action"] = "health_geometry", ["engine"] = "arcpy", ["source"] = p, ["timeoutSeconds"] = 120 }, CancellationToken.None);
                        info["geometryHealth"] = geomRes;
                        var probs = (int?)geomRes["geometryProblems"] ?? 0;
                        if (probs > 0) warnings.Add(Path.GetFileName(p) + " 检测到 " + probs + " 处几何拓扑错误，建议先运行修复几何 (RepairGeometry)。");
                        if ((bool?)geomRes["missingSpatialIndex"] == true) suggestions.Add(Path.GetFileName(p) + " 尚未建立空间索引 (.sbn)，建议添加空间索引以加速分析。");
                    }
                    items.Add(info);
                }
                catch (Exception ex)
                {
                    warnings.Add(Path.GetFileName(p) + " 读取检查异常：" + ex.Message);
                    items.Add(new JObject { ["source"] = p, ["error"] = ex.Message });
                }
            }
            if (wkids.Count > 1)
                warnings.Add("多个数据集之间存在不同的坐标系 WKID（" + string.Join(", ", wkids) + "），叠加/裁剪前建议统一重投影。");

            return new JObject
            {
                ["checkedCount"] = distinctPaths.Length,
                ["healthy"] = warnings.Count == 0,
                ["warningCount"] = warnings.Count,
                ["warnings"] = new JArray(warnings),
                ["suggestions"] = new JArray(suggestions),
                ["distinctWkids"] = new JArray(wkids),
                ["datasets"] = items,
            };
        }

        private IEnumerable<ILayer> EnumerateLayers()
        {
            Func<ILayer, IEnumerable<ILayer>> walk = null;
            walk = layer =>
            {
                if (layer == null) return Enumerable.Empty<ILayer>();
                var list = new List<ILayer> { layer };
                if (layer is ICompositeLayer group)
                {
                    for (var i = 0; i < group.Count; i++) list.AddRange(walk(group.get_Layer(i)));
                }
                return list;
            };
            var all = new List<ILayer>();
            if (Map != null) for (var i = 0; i < Map.LayerCount; i++) all.AddRange(walk(Map.get_Layer(i)));
            return all;
        }

        private ILayer FindLayerByNameOrSource(string target)
        {
            var all = EnumerateLayers().ToList();
            if (string.IsNullOrWhiteSpace(target)) return Document?.SelectedLayer ?? all.FirstOrDefault();
            var stem = Path.GetFileNameWithoutExtension(target);
            foreach (var layer in all)
            {
                if (string.Equals(layer.Name, target, StringComparison.OrdinalIgnoreCase)) return layer;
                if (layer is IRasterLayer rl && SameInputSource(rl.FilePath, target)) return layer;
                if (layer is IFeatureLayer fl && fl.FeatureClass is IDataset ds && SameInputSource((string)DatasetInfo(ds)["source"], target)) return layer;
            }
            if (!string.IsNullOrWhiteSpace(stem))
            {
                foreach (var layer in all)
                {
                    if (string.Equals(layer.Name, stem, StringComparison.OrdinalIgnoreCase)) return layer;
                    if (layer is IFeatureLayer fl && fl.FeatureClass is IDataset ds)
                    {
                        var src = (string)DatasetInfo(ds)["source"];
                        if (!string.IsNullOrWhiteSpace(src) && string.Equals(Path.GetFileNameWithoutExtension(src), stem, StringComparison.OrdinalIgnoreCase)) return layer;
                    }
                }
            }
            return null;
        }

        private IFeatureLayer ResolveFeatureLayerForFilter(string target, string where, int[] oids)
        {
            var explicitLayer = string.IsNullOrWhiteSpace(target) ? null : FindLayerByNameOrSource(target) as IFeatureLayer;
            if (explicitLayer != null && explicitLayer.FeatureClass != null) return explicitLayer;
            var candidates = new List<IFeatureLayer>();
            if (Document?.SelectedLayer is IFeatureLayer sel && sel.FeatureClass != null) candidates.Add(sel);
            var allFl = EnumerateLayers().OfType<IFeatureLayer>().Where(f => f.FeatureClass != null).ToList();
            candidates.AddRange(allFl.Where(f => f.Visible && !candidates.Contains(f)));
            candidates.AddRange(allFl.Where(f => !candidates.Contains(f)));
            if (string.IsNullOrWhiteSpace(where) && (oids == null || oids.Length == 0)) return candidates.FirstOrDefault();
            foreach (var fl in candidates)
            {
                try
                {
                    var oidClause = oids != null && oids.Length > 0 ? fl.FeatureClass.OIDFieldName + " IN (" + string.Join(",", oids.Take(50)) + ")" : "";
                    var clause = !string.IsNullOrWhiteSpace(where) && oidClause.Length > 0 ? "(" + where + ") AND (" + oidClause + ")" : !string.IsNullOrWhiteSpace(where) ? where : oidClause;
                    var filter = new QueryFilterClass { WhereClause = clause };
                    try { if (fl.FeatureClass.FeatureCount(filter) > 0) return fl; }
                    finally { Release(filter); }
                }
                catch { }
            }
            return candidates.FirstOrDefault();
        }

        private void StopActiveFlash()
        {
            if (flashTimer != null)
            {
                try { flashTimer.Stop(); flashTimer.Dispose(); } catch { }
                flashTimer = null;
            }
            if (activeFlashGeometries != null)
            {
                foreach (var g in activeFlashGeometries) try { Release(g); } catch { }
                activeFlashGeometries = null;
            }
        }

        private static void DrawFlashGeometries(IScreenDisplay display, IReadOnlyList<IGeometry> geometries)
        {
            if (display == null || geometries == null || geometries.Count == 0) return;
            display.StartDrawing(display.hDC, (short)esriScreenCache.esriNoScreenCache);
            try
            {
                var gtype = geometries[0].GeometryType;
                var fillColor = MakeRgb(255, 72, 36);
                var edgeColor = MakeRgb(255, 224, 0);
                ISymbol sym;
                if (gtype == esriGeometryType.esriGeometryPolygon)
                {
                    sym = (ISymbol)new SimpleFillSymbolClass
                    {
                        Color = fillColor,
                        Style = esriSimpleFillStyle.esriSFSSolid,
                        Outline = new SimpleLineSymbolClass { Color = edgeColor, Width = 2.6 },
                    };
                }
                else if (gtype == esriGeometryType.esriGeometryPolyline)
                {
                    sym = (ISymbol)new SimpleLineSymbolClass { Color = fillColor, Width = 4.0 };
                }
                else
                {
                    sym = (ISymbol)new SimpleMarkerSymbolClass { Color = fillColor, Size = 12.0, Outline = true, OutlineColor = edgeColor, OutlineSize = 2.0 };
                }
                display.SetSymbol(sym);
                foreach (var g in geometries)
                {
                    if (g.GeometryType == esriGeometryType.esriGeometryPolygon) display.DrawPolygon(g);
                    else if (g.GeometryType == esriGeometryType.esriGeometryPolyline) display.DrawPolyline(g);
                    else display.DrawPoint(g);
                }
            }
            finally { display.FinishDrawing(); }
        }

        private void StartFeatureFlash(IActiveView activeView, ILayer layer, IEnvelope env, List<IGeometry> geometries)
        {
            StopActiveFlash();
            if (activeView == null || geometries == null || geometries.Count == 0) return;
            activeFlashGeometries = geometries;
            try
            {
                try { UpdateWindow(new IntPtr(activeView.ScreenDisplay.hWnd)); } catch { }
                DrawFlashGeometries(activeView.ScreenDisplay, activeFlashGeometries);
            }
            catch
            {
                StopActiveFlash();
                return;
            }
            var step = 0;
            var timer = new System.Windows.Forms.Timer { Interval = 180 };
            flashTimer = timer;
            timer.Tick += (_, __) =>
            {
                if (flashTimer != timer) return;
                step++;
                try
                {
                    if (step % 2 == 1)
                    {
                        activeView.PartialRefresh(esriViewDrawPhase.esriViewGeography, layer, env);
                        try { UpdateWindow(new IntPtr(activeView.ScreenDisplay.hWnd)); } catch { }
                        if (step >= 5) StopActiveFlash();
                    }
                    else
                    {
                        DrawFlashGeometries(activeView.ScreenDisplay, activeFlashGeometries);
                    }
                }
                catch { StopActiveFlash(); }
            };
            timer.Start();
        }

        /// <summary>移除、隐藏或显示地图图层；removeAll 清空当前地图全部图层并清选。用于“把打开的图层关掉/隐藏”这类请求。</summary>
        internal JObject ManageLayers(JObject args)
        {
            var action = ((string)args["action"] ?? "remove").Trim();
            var activeView = (IActiveView)Map;
            if (string.Equals(action, "removeAll", StringComparison.OrdinalIgnoreCase))
            {
                var removed = 0;
                var layers = EnumerateLayers().ToList();
                foreach (var layer in layers) { Map.DeleteLayer(layer); removed++; }
                Map.ClearSelection();
                activeView.Refresh();
                return new JObject { ["status"] = "ok", ["action"] = "removeAll", ["removedLayers"] = removed };
            }
            var target = (string)args["layer"];
            ILayer resolved;
            if (string.IsNullOrWhiteSpace(target))
            {
                resolved = Document?.SelectedLayer;
                if (resolved == null) throw new InvalidOperationException("未指定图层且当前工程没有选中图层；请传 layer 参数（图层名或数据源路径）。");
            }
            else resolved = FindLayerByNameOrSource(target);
            if (resolved == null)
            {
                var rasterHint = File.Exists(target) && target.EndsWith(".tif", StringComparison.OrdinalIgnoreCase)
                    ? "；目标看起来是栅格文件路径，图层可能不在当前地图中（未打开），无需移除。"
                    : "";
                throw new InvalidOperationException("在当前地图中找不到匹配图层：“" + target + "”。可用 gis_project_context 列出图层名。" + rasterHint);
            }
            var layerName = resolved.Name;
            switch (action.ToLowerInvariant())
            {
                case "remove":
                    Map.DeleteLayer(resolved);
                    activeView.Refresh();
                    return new JObject { ["status"] = "ok", ["action"] = "remove", ["layer"] = layerName };
                case "hide":
                    resolved.Visible = false;
                    activeView.Refresh();
                    return new JObject { ["status"] = "ok", ["action"] = "hide", ["layer"] = layerName };
                case "show":
                    resolved.Visible = true;
                    activeView.Refresh();
                    return new JObject { ["status"] = "ok", ["action"] = "show", ["layer"] = layerName };
                default:
                    throw new ArgumentException("未知图层操作：" + action + "（支持 remove/hide/show/removeAll）。");
            }
        }

        /// <summary>关闭当前工程文档并新建空白文档。save=true 时先保存（仅当工程已有磁盘路径）；避免关闭时弹出保存确认框。</summary>
        internal JObject CloseProject(JObject args)
        {
            var save = (bool?)args["save"] == true;
            var projectFile = ProjectFile;
            if (save && string.IsNullOrWhiteSpace(projectFile))
                throw new InvalidOperationException("当前工程尚未保存到磁盘（无标题文档），无法先保存再关闭；请直接关闭（不保存）或先另存工程。");
            if (save) application.SaveDocument(projectFile);
            var doc = application.Document;
            if (doc is IDocumentDirty2 dirty)
                dirty.SetClean(); // 标记文档无未保存修改，避免 NewDocument 弹出保存确认框。
            application.NewDocument();
            return new JObject { ["status"] = "closed", ["saved"] = save, ["closedProject"] = projectFile ?? "(无标题文档)" };
        }

        internal JObject LocateFeatures(JObject args)
        {
            var targetName = (string)args["layerName"];
            var where = (string)args["where"];
            var oids = (args["objectIds"] as JArray)?.Values<int>().ToArray() ?? System.Array.Empty<int>();
            var hasFilter = !string.IsNullOrWhiteSpace(where) || oids.Length > 0;
            ILayer layer = hasFilter
                ? (ILayer)ResolveFeatureLayerForFilter(targetName, where, oids) ?? FindLayerByNameOrSource(targetName)
                : FindLayerByNameOrSource(targetName);
            if (layer == null) throw new InvalidOperationException("在当前地图中找不到匹配图层：" + (targetName ?? "当前工程无可用图层"));
            layer.Visible = true;
            var select = (bool?)args["select"] ?? true;
            var flash = (bool?)args["flash"] ?? true;
            var activeView = (IActiveView)Map;

            IEnvelope env = null;
            var flashGeometries = new List<IGeometry>();
            var matchedOids = new List<int>();
            var matchedCount = 0;
            string oidField = null;

            if (layer is IFeatureLayer fl && fl.FeatureClass != null && hasFilter)
            {
                oidField = fl.FeatureClass.OIDFieldName;
                var oidClause = oids.Length > 0 ? oidField + " IN (" + string.Join(",", oids.Take(500)) + ")" : "";
                var clause = !string.IsNullOrWhiteSpace(where) && oidClause.Length > 0 ? "(" + where + ") AND (" + oidClause + ")" : !string.IsNullOrWhiteSpace(where) ? where : oidClause;
                var filter = new QueryFilterClass { WhereClause = clause };
                try
                {
                    if (select && fl is IFeatureSelection fs)
                    {
                        Map.ClearSelection();
                        fs.SelectFeatures(filter, esriSelectionResultEnum.esriSelectionResultNew, false);
                    }
                    IFeatureCursor cursor = null;
                    try
                    {
                        cursor = fl.FeatureClass.Search(filter, true);
                        IFeature feat;
                        var union = new EnvelopeClass();
                        while ((feat = cursor.NextFeature()) != null)
                        {
                            try
                            {
                                matchedCount++;
                                if (matchedOids.Count < 50 && feat.HasOID) matchedOids.Add(feat.OID);
                                if (feat.Shape != null && !feat.Shape.IsEmpty)
                                {
                                    union.Union(feat.Shape.Envelope);
                                    if (flashGeometries.Count < 40) flashGeometries.Add(((IClone)feat.Shape).Clone() as IGeometry);
                                }
                            }
                            finally { Release(feat); }
                        }
                        if (!union.IsEmpty) env = union;
                    }
                    finally { Release(cursor); }
                }
                finally { Release(filter); }
                if (matchedCount == 0) throw new InvalidOperationException("未在图层“" + layer.Name + "”找到符合条件的要素：" + clause);
            }
            else
            {
                env = (IEnvelope)((IClone)layer.AreaOfInterest).Clone();
            }

            if (env != null && !env.IsEmpty)
            {
                if (Map.SpatialReference != null && env.SpatialReference != null) env.Project(Map.SpatialReference);
                if (env.Width <= 0 || env.Height <= 0)
                {
                    var full = activeView.FullExtent;
                    var pad = full != null && !full.IsEmpty ? Math.Max(full.Width, full.Height) * 0.015 : 0.01;
                    env.Expand(pad, pad, false);
                }
                else
                {
                    env.Expand(1.32, 1.32, true);
                }
                activeView.Extent = env;
            }
            activeView.Refresh();
            if (flash && flashGeometries.Count > 0)
            {
                StartFeatureFlash(activeView, layer, env, flashGeometries);
            }
            else
            {
                foreach (var g in flashGeometries) try { Release(g); } catch { }
            }
            Document.UpdateContents();
            var outObj = new JObject
            {
                ["located"] = true,
                ["layer"] = layer.Name,
                ["matchedCount"] = matchedCount,
                ["zoomed"] = true,
                ["flashed"] = flash && flashGeometries.Count > 0,
            };
            if (!string.IsNullOrEmpty(oidField)) outObj["oidField"] = oidField;
            if (matchedOids.Count > 0) outObj["objectIds"] = new JArray(matchedOids);
            return outObj;
        }

        private static IRgbColor MakeRgb(int r, int g, int b) => new RgbColorClass { Red = Math.Max(0, Math.Min(255, r)), Green = Math.Max(0, Math.Min(255, g)), Blue = Math.Max(0, Math.Min(255, b)) };

        private static IColorRamp BuildRamp(string name, int count)
        {
            (int R, int G, int B)[] stops;
            switch ((name ?? "terrain").ToLowerInvariant())
            {
                case "slope":
                case "rdylgn": stops = new[] { (44, 162, 95), (255, 255, 191), (222, 45, 38) }; break;
                case "viridis": stops = new[] { (68, 1, 84), (33, 145, 140), (253, 231, 37) }; break;
                case "blues": stops = new[] { (239, 243, 255), (107, 174, 214), (8, 81, 156) }; break;
                case "ylorrd": stops = new[] { (255, 255, 178), (253, 141, 60), (189, 0, 38) }; break;
                default: stops = new[] { (38, 115, 0), (255, 235, 175), (168, 112, 0), (245, 245, 245) }; break;
            }
            var multi = (IMultiPartColorRamp)new MultiPartColorRampClass();
            for (var i = 0; i < stops.Length - 1; i++)
            {
                var sub = (IAlgorithmicColorRamp)new AlgorithmicColorRampClass
                {
                    FromColor = MakeRgb(stops[i].R, stops[i].G, stops[i].B),
                    ToColor = MakeRgb(stops[i + 1].R, stops[i + 1].G, stops[i + 1].B),
                    Algorithm = esriColorRampAlgorithm.esriCIELabAlgorithm,
                };
                multi.AddRamp(sub);
            }
            multi.Size = Math.Max(2, count);
            bool ok;
            multi.CreateRamp(out ok);
            return (IColorRamp)multi;
        }

        private void TryAutoSymbology(string nativeTool, string layerName)
        {
            if (string.IsNullOrWhiteSpace(nativeTool) || string.IsNullOrWhiteSpace(layerName)) return;
            var lower = nativeTool.ToLowerInvariant();
            string ramp = null;
            if (lower.Contains("slope")) ramp = "slope";
            else if (lower.Contains("density") || lower.Contains("hotspot") || lower.Contains("eucdistance")) ramp = "ylorrd";
            else if (lower.Contains("flowaccumulation")) ramp = "blues";
            else if (lower.Contains("hillshade")) return;
            if (ramp == null) return;
            try { StyleLayer(new JObject { ["layerName"] = layerName, ["mode"] = "raster_stretch", ["ramp"] = ramp }); } catch { }
        }

        internal JObject StyleLayer(JObject args)
        {
            var layer = FindLayerByNameOrSource((string)args["layerName"]);
            if (layer == null) throw new InvalidOperationException("找不到需要符号化的图层。");
            var refName = (string)args["referenceLayer"];
            if (!string.IsNullOrWhiteSpace(refName))
            {
                var refLayer = FindLayerByNameOrSource(refName);
                if (refLayer == null) throw new InvalidOperationException("找不到参考图层：" + refName);
                if (layer is IGeoFeatureLayer targetGfl && refLayer is IGeoFeatureLayer refGfl && refGfl.Renderer is IClone refClone)
                {
                    targetGfl.Renderer = (IFeatureRenderer)refClone.Clone();
                }
                else if (layer is IRasterLayer targetRl && refLayer is IRasterLayer refRl && refRl.Renderer is IClone refRasterClone)
                {
                    var cloned = (IRasterRenderer)refRasterClone.Clone();
                    cloned.Raster = targetRl.Raster;
                    cloned.Update();
                    targetRl.Renderer = cloned;
                }
                else
                {
                    throw new InvalidOperationException("参考图层与目标图层类型不匹配，无法同步符号。");
                }
                Document.UpdateContents();
                Document.ActiveView.Refresh();
                return new JObject { ["styled"] = true, ["layer"] = layer.Name, ["referenceLayer"] = refLayer.Name, ["mode"] = "synced" };
            }
            var mode = ((string)args["mode"] ?? "auto").ToLowerInvariant();
            var rampName = (string)args["ramp"] ?? "terrain";
            var classes = Math.Max(2, Math.Min(12, (int?)args["classes"] ?? 5));

            if (layer is IRasterLayer rl)
            {
                if (mode == "raster_classify")
                {
                    var rClass = (IRasterClassifyColorRampRenderer)new RasterClassifyColorRampRendererClass();
                    rClass.ClassCount = classes;
                    var rBase = (IRasterRenderer)rClass;
                    rBase.Raster = rl.Raster;
                    rBase.Update();
                    var ramp = BuildRamp(rampName, rClass.ClassCount);
                    for (var i = 0; i < rClass.ClassCount; i++)
                        rClass.set_Symbol(i, (ISymbol)new SimpleFillSymbolClass { Color = ramp.get_Color(i) });
                    rl.Renderer = rBase;
                }
                else
                {
                    var rStretch = (IRasterStretchColorRampRenderer)new RasterStretchColorRampRendererClass();
                    rStretch.ColorRamp = BuildRamp(rampName, 255);
                    var rBase = (IRasterRenderer)rStretch;
                    rBase.Raster = rl.Raster;
                    rBase.Update();
                    rl.Renderer = rBase;
                }
                Document.UpdateContents();
                Document.ActiveView.Refresh();
                return new JObject { ["styled"] = true, ["layer"] = layer.Name, ["mode"] = mode == "raster_classify" ? "raster_classify" : "raster_stretch", ["ramp"] = rampName };
            }

            if (layer is IGeoFeatureLayer gfl && gfl.FeatureClass != null)
            {
                var fieldName = (string)args["field"];
                if (string.IsNullOrWhiteSpace(fieldName))
                {
                    for (var i = 0; i < gfl.FeatureClass.Fields.FieldCount; i++)
                    {
                        var f = gfl.FeatureClass.Fields.get_Field(i);
                        if (f.Type == esriFieldType.esriFieldTypeOID || f.Type == esriFieldType.esriFieldTypeGeometry) continue;
                        if (mode == "graduated" && (f.Type == esriFieldType.esriFieldTypeDouble || f.Type == esriFieldType.esriFieldTypeSingle || f.Type == esriFieldType.esriFieldTypeInteger)) { fieldName = f.Name; break; }
                        if (mode != "graduated" && f.Type == esriFieldType.esriFieldTypeString) { fieldName = f.Name; break; }
                    }
                    if (string.IsNullOrWhiteSpace(fieldName)) throw new ArgumentException("请指定用于符号化渲染的字段名 field。");
                }
                var fieldIdx = gfl.FeatureClass.FindField(fieldName);
                if (fieldIdx < 0) throw new ArgumentException("图层中不存在字段：" + fieldName);
                var field = gfl.FeatureClass.Fields.get_Field(fieldIdx);
                var isNumeric = field.Type == esriFieldType.esriFieldTypeDouble || field.Type == esriFieldType.esriFieldTypeSingle || field.Type == esriFieldType.esriFieldTypeInteger || field.Type == esriFieldType.esriFieldTypeSmallInteger;
                if (mode == "auto") mode = isNumeric ? "graduated" : "unique";

                var geomType = gfl.FeatureClass.ShapeType;
                Func<int, int, int, ISymbol> makeSym = (r, g, b) =>
                {
                    var col = MakeRgb(r, g, b);
                    if (geomType == esriGeometryType.esriGeometryPolygon) return (ISymbol)new SimpleFillSymbolClass { Color = col, Outline = new SimpleLineSymbolClass { Color = MakeRgb(90, 90, 90), Width = 0.6 } };
                    if (geomType == esriGeometryType.esriGeometryPolyline) return (ISymbol)new SimpleLineSymbolClass { Color = col, Width = 2.0 };
                    return (ISymbol)new SimpleMarkerSymbolClass { Color = col, Size = 7.0 };
                };

                if (mode == "graduated" && isNumeric)
                {
                    var vals = new List<double>();
                    var cur = gfl.FeatureClass.Search(null, true);
                    try
                    {
                        IFeature feat;
                        while ((feat = cur.NextFeature()) != null && vals.Count < 50000)
                        {
                            try { var v = feat.get_Value(fieldIdx); if (v != null && v != DBNull.Value) vals.Add(Convert.ToDouble(v)); }
                            finally { Release(feat); }
                        }
                    }
                    finally { Release(cur); }
                    if (vals.Count == 0) throw new InvalidOperationException("字段没有有效数值。");
                    vals.Sort();
                    var cb = (IClassBreaksRenderer)new ClassBreaksRendererClass();
                    cb.Field = fieldName;
                    cb.BreakCount = classes;
                    cb.MinimumBreak = vals[0];
                    var ramp = BuildRamp(rampName, classes);
                    for (var i = 0; i < classes; i++)
                    {
                        var hi = vals[Math.Min(vals.Count - 1, (int)Math.Floor((i + 1) * (vals.Count - 1) / (double)classes))];
                        var lo = i == 0 ? vals[0] : cb.get_Break(i - 1);
                        cb.set_Break(i, hi);
                        var c = ramp.get_Color(i) as IRgbColor;
                        cb.set_Symbol(i, makeSym(c?.Red ?? 100, c?.Green ?? 140, c?.Blue ?? 200));
                        cb.set_Label(i, lo.ToString("0.##") + " - " + hi.ToString("0.##"));
                    }
                    gfl.Renderer = (IFeatureRenderer)cb;
                }
                else
                {
                    var categories = new HashSet<string>();
                    var cur = gfl.FeatureClass.Search(null, true);
                    try
                    {
                        IFeature feat;
                        while ((feat = cur.NextFeature()) != null && categories.Count < 60)
                        {
                            try { var v = feat.get_Value(fieldIdx); categories.Add(v == null || v == DBNull.Value ? "" : v.ToString()); }
                            finally { Release(feat); }
                        }
                    }
                    finally { Release(cur); }
                    var uv = (IUniqueValueRenderer)new UniqueValueRendererClass();
                    uv.FieldCount = 1;
                    uv.set_Field(0, fieldName);
                    var palette = new[] { (59, 130, 246), (16, 185, 129), (245, 158, 11), (239, 68, 68), (139, 92, 246), (236, 72, 153), (20, 184, 166), (99, 102, 241), (132, 204, 22), (249, 115, 22) };
                    var idx = 0;
                    foreach (var cat in categories.OrderBy(x => x))
                    {
                        var col = palette[idx++ % palette.Length];
                        uv.AddValue(cat, fieldName, makeSym(col.Item1, col.Item2, col.Item3));
                        uv.set_Label(cat, string.IsNullOrEmpty(cat) ? "<空>" : cat);
                    }
                    gfl.Renderer = (IFeatureRenderer)uv;
                }
                Document.UpdateContents();
                Document.ActiveView.Refresh();
                return new JObject { ["styled"] = true, ["layer"] = layer.Name, ["mode"] = mode, ["field"] = fieldName, ["ramp"] = rampName };
            }

            throw new InvalidOperationException("该图层不支持当前符号化操作。");
        }

        private async Task<JObject> ExportLayout(JObject args, JObject association)
        {
            var output = Required(args, "output");
            var ext = Path.GetExtension(output).ToLowerInvariant();
            if (ext != ".png" && ext != ".pdf") throw new ArgumentException("地图版面导出仅支持 .png 或 .pdf 文件格式。");
            if (File.Exists(output) && (bool?)args["overwrite"] != true) throw new InvalidOperationException("目标导出文件已存在，请换一个名称或设置 overwrite=true。");
            Directory.CreateDirectory(Path.GetDirectoryName(output));

            var layout = Document.PageLayout;
            var page = layout.Page;
            var paper = ((string)args["paperSize"] ?? "A4").ToUpperInvariant();
            page.FormID = paper == "A3" ? esriPageFormID.esriPageFormA3 : esriPageFormID.esriPageFormA4;
            page.Orientation = string.Equals((string)args["orientation"], "portrait", StringComparison.OrdinalIgnoreCase) ? (short)1 : (short)2;

            double widthCm, heightCm;
            page.QuerySize(out widthCm, out heightCm);
            var container = (IGraphicsContainer)layout;
            var addedElements = new List<IElement>();
            IMapGrid addedGrid = null;
            IMapGrids mapGrids = null;
            try
            {
                var mapFrame = (IMapFrame)container.FindFrame(Map);
                if (mapFrame != null)
                {
                    var frameEl = (IElement)mapFrame;
                    var frameEnv = new EnvelopeClass();
                    var topMargin = string.IsNullOrWhiteSpace((string)args["subtitle"]) ? 2.8 : 3.4;
                    frameEnv.PutCoords(1.8, 1.8, Math.Max(6.0, widthCm - 1.8), Math.Max(6.0, heightCm - topMargin));
                    frameEl.Geometry = frameEnv;
                    if (mapFrame is IFrameProperties frameProps)
                    {
                        frameProps.Border = new SymbolBorderClass
                        {
                            LineSymbol = new SimpleLineSymbolClass { Color = MakeRgb(30, 30, 30), Width = 1.0 }
                        };
                    }
                    if ((bool?)args["includeGrid"] ?? true)
                    {
                        try
                        {
                            mapGrids = mapFrame as IMapGrids;
                            if (mapGrids != null && mapGrids.MapGridCount == 0)
                            {
                                var graticule = (IMapGrid)new GraticuleClass { Name = "Graticule", Visible = true };
                                graticule.Border = new CalibratedMapGridBorderClass { BorderWidth = 2.0, Interval = 0.0, BackgroundColor = MakeRgb(255, 255, 255), ForegroundColor = MakeRgb(30, 30, 30) };
                                graticule.SetTickVisibility(true, true, true, true);
                                graticule.SetLabelVisibility(true, true, true, true);
                                mapGrids.AddMapGrid(graticule);
                                addedGrid = graticule;
                            }
                        }
                        catch { }
                    }
                }
                var titleText = (string)args["title"];
                if (!string.IsNullOrWhiteSpace(titleText))
                {
                    var te = (ITextElement)new TextElementClass
                    {
                        Text = titleText,
                        Symbol = new TextSymbolClass
                        {
                            Size = 18,
                            Color = MakeRgb(20, 20, 20),
                            HorizontalAlignment = esriTextHorizontalAlignment.esriTHACenter,
                        }
                    };
                    var pt = new PointClass { X = widthCm * 0.5, Y = Math.Max(1.2, heightCm - 1.2) };
                    ((IElement)te).Geometry = pt;
                    container.AddElement((IElement)te, 0);
                    addedElements.Add((IElement)te);
                }
                var subtitleText = (string)args["subtitle"];
                if (!string.IsNullOrWhiteSpace(subtitleText))
                {
                    var subEl = (ITextElement)new TextElementClass
                    {
                        Text = subtitleText,
                        Symbol = new TextSymbolClass
                        {
                            Size = 11,
                            Color = MakeRgb(90, 90, 90),
                            HorizontalAlignment = esriTextHorizontalAlignment.esriTHACenter,
                        }
                    };
                    var pt = new PointClass { X = widthCm * 0.5, Y = Math.Max(1.0, heightCm - 2.1) };
                    ((IElement)subEl).Geometry = pt;
                    container.AddElement((IElement)subEl, 0);
                    addedElements.Add((IElement)subEl);
                }
                if (mapFrame != null && ((bool?)args["includeNorthArrow"] ?? true))
                {
                    var na = mapFrame.CreateSurroundFrame(new UIDClass { Value = "esriCarto.MarkerNorthArrow" }, null);
                    if (na != null)
                    {
                        var env = new EnvelopeClass();
                        env.PutCoords(Math.Max(2.2, widthCm - 3.6), Math.Max(2.2, heightCm - 5.4), Math.Max(3.2, widthCm - 2.1), Math.Max(3.2, heightCm - 3.7));
                        ((IElement)na).Geometry = env;
                        container.AddElement((IElement)na, 0);
                        addedElements.Add((IElement)na);
                    }
                }
                if (mapFrame != null && ((bool?)args["includeScaleBar"] ?? true))
                {
                    var sb = mapFrame.CreateSurroundFrame(new UIDClass { Value = "esriCarto.AlternatingScaleBar" }, null);
                    if (sb != null)
                    {
                        if (sb.MapSurround is IScaleBar scaleBar)
                        {
                            scaleBar.Units = esriUnits.esriKilometers;
                            scaleBar.UnitLabel = "km";
                            scaleBar.Divisions = 4;
                            scaleBar.Subdivisions = 2;
                        }
                        if (sb is IFrameProperties sbProps)
                        {
                            sbProps.Background = new SymbolBackgroundClass { FillSymbol = new SimpleFillSymbolClass { Color = MakeRgb(255, 255, 255), Outline = new SimpleLineSymbolClass { Color = MakeRgb(255, 255, 255), Width = 0 } } };
                            sbProps.Border = new SymbolBorderClass { LineSymbol = new SimpleLineSymbolClass { Color = MakeRgb(60, 60, 60), Width = 0.6 }, Gap = 3.0 };
                        }
                        var env = new EnvelopeClass();
                        env.PutCoords(2.2, 2.1, Math.Min(widthCm - 3.0, 9.5), 3.1);
                        ((IElement)sb).Geometry = env;
                        container.AddElement((IElement)sb, 0);
                        addedElements.Add((IElement)sb);
                    }
                }
                if (mapFrame != null && ((bool?)args["includeLegend"] ?? true))
                {
                    var lg = mapFrame.CreateSurroundFrame(new UIDClass { Value = "esriCarto.Legend" }, null);
                    if (lg != null)
                    {
                        if (lg is IFrameProperties lgProps)
                        {
                            lgProps.Background = new SymbolBackgroundClass { FillSymbol = new SimpleFillSymbolClass { Color = MakeRgb(255, 255, 255), Outline = new SimpleLineSymbolClass { Color = MakeRgb(255, 255, 255), Width = 0 } } };
                            lgProps.Border = new SymbolBorderClass { LineSymbol = new SimpleLineSymbolClass { Color = MakeRgb(60, 60, 60), Width = 0.6 }, Gap = 4.0 };
                        }
                        var env = new EnvelopeClass();
                        env.PutCoords(Math.Max(2.2, widthCm - 7.6), 2.1, Math.Max(4.2, widthCm - 2.1), Math.Min(heightCm - 5.8, 9.6));
                        ((IElement)lg).Geometry = env;
                        container.AddElement((IElement)lg, 0);
                        addedElements.Add((IElement)lg);
                    }
                }

                var dpi = Math.Max(96, Math.Min(600, (int?)args["dpi"] ?? 300));
                var layoutView = (IActiveView)layout;
                layoutView.Activate(0);
                layoutView.Refresh();
                var exporter = ext == ".pdf" ? (IExport)new ExportPDFClass() : (IExport)new ExportPNGClass();
                exporter.ExportFileName = output;
                exporter.Resolution = dpi;
                var exportFrame = layoutView.ExportFrame;
                var bounds = new EnvelopeClass();
                bounds.PutCoords(0, 0, exportFrame.right * (dpi / 96.0), exportFrame.bottom * (dpi / 96.0));
                exporter.PixelBounds = bounds;
                var pxRect = new tagRECT { left = 0, top = 0, right = (int)Math.Ceiling(bounds.XMax), bottom = (int)Math.Ceiling(bounds.YMax) };
                var hdc = exporter.StartExporting();
                layoutView.Output(hdc, (int)exporter.Resolution, ref pxRect, null, null);
                exporter.FinishExporting();
                exporter.Cleanup();
                Release(exporter);
                await Task.Yield();
            }
            finally
            {
                ((IActiveView)Map).Activate(0);
            }
            var size = File.Exists(output) ? new FileInfo(output).Length : 0;
            return new JObject
            {
                ["exported"] = true,
                ["completionStatus"] = size > 0 ? "passed" : "failed",
                ["validationStatus"] = size > 0 ? "passed" : "failed",
                ["inputPreparation"] = new JObject { ["status"] = "not_required", ["inputs"] = new JArray() },
                ["outputs"] = new JArray(new JObject
                {
                    ["index"] = 0,
                    ["value"] = output,
                    ["mapNotRequired"] = true,
                    ["addedToMap"] = false,
                    ["dataset"] = new JObject { ["source"] = output, ["type"] = "File", ["sizeBytes"] = size },
                    ["validation"] = new JObject { ["status"] = size > 0 ? "passed" : "failed", ["details"] = new JObject { ["type"] = "File", ["sizeBytes"] = size } },
                }),
            };
        }

        private async Task<JObject> TableQueryCalc(JObject args)
        {
            var action = ((string)args["action"] ?? "select_stats").ToLowerInvariant();
            var targetName = (string)args["layerName"];
            var where = (string)args["where"];
            if (action == "select_stats")
            {
                return await RunOnSta(() =>
                {
                    var fl = (!string.IsNullOrWhiteSpace(where) ? ResolveFeatureLayerForFilter(targetName, where, System.Array.Empty<int>()) : null)
                        ?? FindLayerByNameOrSource(targetName) as IFeatureLayer;
                    if (fl?.FeatureClass == null) {
                        if (FindLayerByNameOrSource(targetName) is IRasterLayer)
                            throw new InvalidOperationException("图层“" + targetName + "”是栅格图层，不支持矢量筛选/字段计算；请改用 gis_raster_statistics、Reclassify_sa 或 gis_preview_table。");
                        // 名称本身是栅格文件路径时直接给出可执行的替代工具，避免模型反复试同一调用。
                        var rasterCandidate = (targetName ?? "").Trim().Trim('"');
                        if (File.Exists(rasterCandidate) && IsRasterFile(Path.GetExtension(rasterCandidate)))
                            throw new InvalidOperationException("“" + targetName + "”是栅格数据，不是要素图层；请改用 gis_raster_statistics（path=\"" + rasterCandidate + "\"）或 Reclassify_sa 进行栅格统计/重分类。");
                        throw new InvalidOperationException("找不到匹配要素图层：“" + (targetName ?? "当前工程无可用图层") + "”。请先用 gis_project_context 核对图层名；若目标是栅格文件，请把完整路径传给 gis_raster_statistics。");
                    }

                    var statList = new List<(string field, string stat)>();
                    var singleField = (string)args["field"];
                    if (!string.IsNullOrWhiteSpace(singleField)) statList.Add((singleField, "all"));
                    foreach (var item in (args["statFields"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        var fName = (string)item["field"];
                        if (!string.IsNullOrWhiteSpace(fName)) statList.Add((fName, ((string)item["stat"] ?? "all").ToLowerInvariant()));
                    }
                    var fieldIndices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var s in statList)
                    {
                        var idx = fl.FeatureClass.FindField(s.field);
                        if (idx < 0) throw new ArgumentException("图层中不存在字段：" + s.field);
                        fieldIndices[s.field] = idx;
                    }

                    var filter = string.IsNullOrWhiteSpace(where) ? null : new QueryFilterClass { WhereClause = where };
                    var select = (bool?)args["select"] ?? true;
                    var flash = (bool?)args["flash"] ?? true;
                    var matchedCount = 0;
                    var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    var mins = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    var maxs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var union = new EnvelopeClass();
                    try
                    {
                        if (select && fl is IFeatureSelection fs)
                        {
                            Map.ClearSelection();
                            if (filter != null) fs.SelectFeatures(filter, esriSelectionResultEnum.esriSelectionResultNew, false);
                            else fs.SelectFeatures(new QueryFilterClass(), esriSelectionResultEnum.esriSelectionResultNew, false);
                        }
                        var cursor = fl.FeatureClass.Search(filter, true);
                        try
                        {
                            IFeature feat;
                            while ((feat = cursor.NextFeature()) != null)
                            {
                                try
                                {
                                    matchedCount++;
                                    if (flash && feat.Shape != null && !feat.Shape.IsEmpty) union.Union(feat.Shape.Envelope);
                                    foreach (var kv in fieldIndices)
                                    {
                                        var v = feat.get_Value(kv.Value);
                                        if (v == null || v == DBNull.Value) continue;
                                        if (double.TryParse(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
                                            System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var num))
                                        {
                                            counts[kv.Key] = counts.TryGetValue(kv.Key, out var c) ? c + 1 : 1;
                                            sums[kv.Key] = sums.TryGetValue(kv.Key, out var sm) ? sm + num : num;
                                            mins[kv.Key] = mins.TryGetValue(kv.Key, out var mn) ? Math.Min(mn, num) : num;
                                            maxs[kv.Key] = maxs.TryGetValue(kv.Key, out var mx) ? Math.Max(mx, num) : num;
                                        }
                                    }
                                }
                                finally { Release(feat); }
                            }
                        }
                        finally { Release(cursor); }
                    }
                    finally { if (filter != null) Release(filter); }

                    if (flash && matchedCount > 0 && !union.IsEmpty)
                    {
                        if (Map.SpatialReference != null && union.SpatialReference != null) union.Project(Map.SpatialReference);
                        var av = (IActiveView)Map;
                        av.Extent = union;
                        av.Refresh();
                    }
                    else if (select)
                    {
                        ((IActiveView)Map).PartialRefresh(esriViewDrawPhase.esriViewGeoSelection, null, null);
                    }

                    var statsObj = new JObject();
                    foreach (var s in statList)
                    {
                        var c = counts.TryGetValue(s.field, out var cv) ? cv : 0;
                        var entry = new JObject { ["count"] = c };
                        if (c > 0)
                        {
                            var sm = sums[s.field];
                            if (s.stat == "all" || s.stat == "sum") entry["sum"] = sm;
                            if (s.stat == "all" || s.stat == "mean") entry["mean"] = sm / c;
                            if (s.stat == "all" || s.stat == "min") entry["min"] = mins[s.field];
                            if (s.stat == "all" || s.stat == "max") entry["max"] = maxs[s.field];
                        }
                        statsObj[s.field] = entry;
                    }
                    return new JObject
                    {
                        ["action"] = "select_stats",
                        ["layer"] = fl.Name,
                        ["source"] = ResolveLayerSource(fl.Name) ?? "",
                        ["where"] = where ?? "",
                        ["matchedCount"] = matchedCount,
                        ["stats"] = statsObj,
                    };
                });
            }

            if (action == "calc_field")
            {
                var info = await RunOnSta(() =>
                {
                    var fl = FindLayerByNameOrSource(targetName) as IFeatureLayer;
                    if (fl?.FeatureClass == null) throw new InvalidOperationException("找不到目标要素图层：" + (targetName ?? "未指定图层"));
                    var src = ResolveLayerSource(fl.Name);
                    if (string.IsNullOrWhiteSpace(src)) throw new InvalidOperationException("无法获取图层数据源路径。");
                    var newField = (string)args["newFieldName"];
                    var targetField = !string.IsNullOrWhiteSpace(newField) ? newField : Required(args, "field");
                    var exists = fl.FeatureClass.FindField(targetField) >= 0;
                    return new JObject { ["name"] = fl.Name, ["source"] = src, ["targetField"] = targetField, ["exists"] = exists };
                });
                var layerDisplayName = (string)info["name"];
                var sourcePath = (string)info["source"];
                var targetFieldName = (string)info["targetField"];
                var fieldExists = (bool)info["exists"];

                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation?.Token ?? CancellationToken.None))
                {
                    var backup = await CreateSafetyBackupForPath(sourcePath, stop.Token, "gis_table_query_calc");
                    if (!fieldExists)
                    {
                        var fieldType = (string)args["fieldType"] ?? "DOUBLE";
                        await GeoprocessWorker.Execute(new JObject
                        {
                            ["action"] = "run",
                            ["engine"] = "arcpy",
                            ["tool"] = "AddField_management",
                            ["parameters"] = new JArray(sourcePath, targetFieldName, fieldType),
                            ["timeoutSeconds"] = 120,
                        }, stop.Token, msg => Activity?.Invoke(msg));
                    }
                    var expr = Required(args, "expression");
                    var exprType = (string)args["expressionType"] ?? "PYTHON_9.3";
                    await GeoprocessWorker.Execute(new JObject
                    {
                        ["action"] = "run",
                        ["engine"] = "arcpy",
                        ["tool"] = "CalculateField_management",
                        ["parameters"] = new JArray(sourcePath, targetFieldName, expr, exprType),
                        ["timeoutSeconds"] = 180,
                    }, stop.Token, msg => Activity?.Invoke(msg));
                    await RunOnSta(() => { ((IActiveView)Map).Refresh(); return new JObject(); });
                    return new JObject
                    {
                        ["action"] = "calc_field",
                        ["calculated"] = true,
                        ["layer"] = layerDisplayName,
                        ["source"] = sourcePath,
                        ["field"] = targetFieldName,
                        ["expression"] = expr,
                        ["backup"] = backup,
                    };
                }
            }

            throw new ArgumentException("不支持的 gis_table_query_calc 操作：" + action);
        }

        private async Task<JObject> RepairGeometry(JObject args)
        {
            var targetName = Required(args, "layerName");
            var info = await RunOnSta(() =>
            {
                var layer = FindLayerByNameOrSource(targetName);
                var src = layer != null ? ResolveLayerSource(layer.Name) : null;
                if (layer == null || string.IsNullOrWhiteSpace(src))
                    throw new InvalidOperationException("找不到可修复的矢量图层：" + targetName);
                return new JObject { ["name"] = layer.Name, ["source"] = src };
            });
            var layerDisplayName = (string)info["name"];
            var sourcePath = (string)info["source"];
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation?.Token ?? CancellationToken.None))
            {
                var backup = await CreateSafetyBackupForPath(sourcePath, stop.Token, "gis_repair_geometry");
                var result = await GeoprocessWorker.Execute(new JObject
                {
                    ["action"] = "repair_geometry",
                    ["engine"] = "arcpy",
                    ["source"] = sourcePath,
                    ["timeoutSeconds"] = 180,
                }, stop.Token, msg => Activity?.Invoke(msg));
                await RunOnSta(() => { ((IActiveView)Map).Refresh(); return new JObject(); });
                result["layer"] = layerDisplayName;
                result["source"] = sourcePath;
                if (backup != null) result["backup"] = backup;
                return result;
            }
        }
    }
}
