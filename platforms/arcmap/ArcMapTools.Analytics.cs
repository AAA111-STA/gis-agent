using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ESRI.ArcGIS.Carto;
using ESRI.ArcGIS.Geodatabase;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        private static string AnalyticsFolder => Path.Combine(AgentSettings.Root, "ArcMap", "analytics");
        internal static JObject ReadAnalyticsRequest(string id)
        {
            if (id == null || !System.Text.RegularExpressions.Regex.IsMatch(id, @"^\d{14}-[a-f0-9]{8}$")) throw new InvalidDataException("分析来源标识无效。");
            return JObject.Parse(File.ReadAllText(Path.Combine(AnalyticsFolder, id + ".request.json"), Encoding.UTF8));
        }

        private static JObject ExtractAnalyticsRecords(string source, JObject request)
        {
            var dataset = OpenDataset(source); ICursor cursor = null;
            try
            {
                var table = dataset as ITable ?? throw new InvalidOperationException("该数据没有可读取的属性表。");
                var numeric = new JArray(); var selected = new List<string>();
                for (var i=0;i<table.Fields.FieldCount;i++) {
                    var field=table.Fields.get_Field(i);
                    if (new[] { esriFieldType.esriFieldTypeSmallInteger, esriFieldType.esriFieldTypeInteger, esriFieldType.esriFieldTypeSingle, esriFieldType.esriFieldTypeDouble }.Contains(field.Type)) numeric.Add(field.Name);
                }
                foreach(var name in (request["fields"] as JArray ?? new JArray()).Values<string>()) if (!selected.Contains(name)) selected.Add(name);
                foreach(var key in new[] { "xField", "yField", "valueField", "groupField", "seriesField", "zoneField", "labelField" }) { var name=(string)request[key]; if(!string.IsNullOrWhiteSpace(name)&&!selected.Contains(name))selected.Add(name); }
                if(selected.Count==0)selected.AddRange(numeric.Values<string>().Take(8));
                var indexes=selected.Select(name=>table.FindField(name)).ToArray();
                if(indexes.Any(index=>index<0))throw new InvalidOperationException("所选字段不存在，请从属性表中的实际字段选择。");
                var filter = new QueryFilterClass { WhereClause = (string)request["where"] ?? "" };
                try { cursor=table.Search(filter,true); } finally { Release(filter); }
                var records=new JArray();IRow row;
                while((row=cursor.NextRow())!=null) {
                    try {
                        if(records.Count>=500000)throw new InvalidOperationException("筛选后记录超过50万条，请先缩小范围或设置筛选条件；本次未返回截断统计。");
                        var item=new JObject { ["_oid"]=table.HasOID ? new JValue(row.OID) : JValue.CreateNull() };
                        for(var i=0;i<selected.Count;i++){var value=row.get_Value(indexes[i]);item[selected[i]]=value==null||value==DBNull.Value?JValue.CreateNull():JToken.FromObject(value);}
                        records.Add(item);
                    } finally { Release(row); }
                }
                return new JObject { ["records"]=records,["availableFields"]=numeric,["scope"]="complete_filtered_table" };
            }
            finally { Release(cursor);Release(dataset); }
        }

        private string ResolveLayerSource(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName)) return null;
            var layer = FindLayerByNameOrSource(layerName);
            if (layer is IRasterLayer rl) return rl.FilePath;
            if (layer is IFeatureLayer fl && fl.FeatureClass is IDataset ds) return (string)DatasetInfo(ds)["source"];
            return null;
        }

        private async Task<JObject> RunAnalytics(JObject args)
        {
            if (!GeoprocessWorker.GdalConfigured)
                throw new InvalidOperationException("尚未配置 Python 3 / Rasterio 统计分析环境。");

            var request = (JObject)args.DeepClone();
            var kind = ((string)request["analysisType"] ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace((string)request["source"]) && !string.IsNullOrWhiteSpace((string)request["layerName"]))
            {
                var resolved = ResolveLayerSource((string)request["layerName"]);
                if (!string.IsNullOrWhiteSpace(resolved)) request["source"] = resolved;
            }
            if (string.IsNullOrWhiteSpace((string)request["source"]) && string.IsNullOrWhiteSpace((string)request["rasterA"]) &&
                string.IsNullOrWhiteSpace((string)request["sourceA"]) && string.IsNullOrWhiteSpace((string)request["zoneRaster"]) &&
                string.IsNullOrWhiteSpace((string)request["rasterX"]) && request["records"] == null &&
                request["rasters"] == null && request["series"] == null && request["matrix"] == null)
            {
                var selected = Document?.SelectedLayer;
                if (selected is IRasterLayer rl) { request["source"] = rl.FilePath; request["layerName"] = selected.Name; }
                else if (selected is IFeatureLayer fl && fl.FeatureClass is IDataset ds)
                {
                    request["source"] = DatasetInfo(ds)["source"];
                    request["layerName"] = selected.Name;
                }
            }

            using (var stop = new CancellationTokenSource())
            {
                cancellation = stop;
                try
                {
                    // Two-period vector land use matrix: intersect cleanly with ArcPy
                    if (kind == "land_use_matrix" && request["records"] == null &&
                        !string.IsNullOrWhiteSpace((string)request["sourceA"]) && !string.IsNullOrWhiteSpace((string)request["sourceB"]))
                    {
                        Progress?.Invoke("正在用 ArcPy 对两期矢量图层进行空间相交分析…");
                        var intersect = await GeoprocessWorker.Execute(new JObject
                        {
                            ["action"] = "land_use_intersect",
                            ["engine"] = "arcpy",
                            ["sourceA"] = request["sourceA"],
                            ["sourceB"] = request["sourceB"],
                            ["fieldA"] = Required(request, "fieldA"),
                            ["fieldB"] = Required(request, "fieldB"),
                            ["timeoutSeconds"] = 600,
                        }, stop.Token, message => Activity?.Invoke(message));
                        request["records"] = intersect["records"];
                        if (request["unit"] == null && intersect["unit"] != null) request["unit"] = intersect["unit"];
                    }

                    // Single vector dataset -> extract attributes/centroids/areas with ArcPy
                    var source = (string)request["source"];
                    var nativeExtracted=false;
                    if(request["records"]==null&&!string.IsNullOrWhiteSpace(source)&&!IsRasterFile(Path.GetExtension(source))&&
                        !new[]{".csv",".tsv"}.Contains(Path.GetExtension(source).ToLowerInvariant())&&new[]{"spatial_regression","correlation_matrix","distribution_compare"}.Contains(kind)) {
                        Progress?.Invoke("正在读取当前数据的实际属性字段与筛选记录…");
                        var extracted=await RunOnSta(()=>ExtractAnalyticsRecords(source,request));request["records"]=extracted["records"];request["availableFields"]=extracted["availableFields"];nativeExtracted=true;
                    }
                    if (request["records"] == null && !string.IsNullOrWhiteSpace(source) &&
                        kind != "spatial_regression" &&
                        !IsRasterFile(Path.GetExtension(source)) &&
                        new[] { "category_breakdown", "zonal_statistics", "spatial_regression", "spatial_autocorrelation", "point_pattern_validation", "accessibility_lorenz" }.Contains(kind))
                    {
                        var fields = new List<string>();
                        foreach (var fk in new[] { "categoryField", "zoneField", "valueField", "xField", "yField", "labelField", "angleField", "distanceField", "populationField", "supplyField" })
                        {
                            var fv = (string)request[fk];
                            if (!string.IsNullOrWhiteSpace(fv) && !fields.Contains(fv)) fields.Add(fv);
                        }
                        Progress?.Invoke("正在提取矢量属性与空间几何要素…");
                        var extracted = await GeoprocessWorker.Execute(new JObject
                        {
                            ["action"] = "extract_vector",
                            ["engine"] = "arcpy",
                            ["source"] = source,
                            ["fields"] = new JArray(fields),
                            ["where"] = request["where"]?.DeepClone(),
                            ["includeCentroid"] = true,
                            ["limit"] = 50000,
                            ["timeoutSeconds"] = 300,
                        }, stop.Token, message => Activity?.Invoke(message));
                        request["records"] = extracted["records"];
                    }

                    request["action"] = "analytics";
                    request["engine"] = "gdal";
                    Progress?.Invoke("正在计算定量统计并生成交互式图表数据…");
                    var result = await GeoprocessWorker.Execute(request, stop.Token, message => Activity?.Invoke(message));

                    var spec = result["analyticsSpec"] as JObject;
                    string analyticsFile = null;
                    if (spec != null)
                    {
                        Directory.CreateDirectory(AnalyticsFolder);
                        var id = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        spec["analysisId"] = id;
                        spec["where"] = request["where"]?.DeepClone();
                        spec["filterSupported"] = nativeExtracted;
                        spec["reanalyzedFrom"] = request["parentAnalysisId"]?.DeepClone();
                        if(request["availableFields"]!=null)spec["availableFields"]=request["availableFields"]?.DeepClone();
                        var replay=(JObject)request.DeepClone();replay.Remove("progressFile");
                        if(nativeExtracted)replay.Remove("records");
                        File.WriteAllText(Path.Combine(AnalyticsFolder,id+".request.json"),replay.ToString(),new UTF8Encoding(false));
                        analyticsFile = Path.Combine(AnalyticsFolder, id + ".json");
                        File.WriteAllText(analyticsFile, spec.ToString(), new UTF8Encoding(false));
                        result.Remove("analyticsSpec");
                        result["analyticsFile"] = analyticsFile;
                        result["analyticsTitle"] = spec["title"]?.DeepClone();
                        result["chartTabs"] = new JArray((spec["charts"] as JArray ?? new JArray()).OfType<JObject>().Select(c => (string)c["tabLabel"] ?? (string)c["id"]));
                        result["kpis"] = spec["kpis"]?.DeepClone();
                        result["summaryTableMarkdown"] = BuildMarkdownPreview(spec["table"] as JObject, 15);
                    }
                    return result;
                }
                finally { cancellation = null; }
            }
        }

        private static string BuildMarkdownPreview(JObject table, int maxRows)
        {
            var cols = (table?["columns"] as JArray)?.OfType<JObject>().ToArray();
            var rows = (table?["rows"] as JArray)?.OfType<JObject>().Take(maxRows).ToArray();
            if (cols == null || cols.Length == 0 || rows == null || rows.Length == 0) return null;
            var sb = new StringBuilder();
            sb.Append("| ").Append(string.Join(" | ", cols.Select(c => (string)c["label"] ?? (string)c["key"]))).AppendLine(" |");
            sb.Append("| ").Append(string.Join(" | ", cols.Select(c => (bool?)c["numeric"] == true ? "---:" : "---"))).AppendLine(" |");
            foreach (var r in rows)
            {
                sb.Append("| ").Append(string.Join(" | ", cols.Select(c => (r[(string)c["key"]]?.ToString() ?? "").Replace("|", "/")))).AppendLine(" |");
            }
            return sb.ToString();
        }
    }
}
