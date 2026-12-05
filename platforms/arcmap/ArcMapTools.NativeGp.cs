using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ESRI.ArcGIS.Carto;
using ESRI.ArcGIS.Display;
using ESRI.ArcGIS.Geodatabase;
using ESRI.ArcGIS.Geometry;
using ESRI.ArcGIS.Geoprocessing;
using ESRI.ArcGIS.esriSystem;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        // Use the host's initialized ArcObjects GP runtime. No external service or ArcPy process is involved.
        private static JObject ExecuteNativeGp(JObject request, CancellationToken token)
        {
            var tool = Required(request, "tool");
            var processor = Processor(request);
            var values = (IVariantArray)new VarArrayClass();
            var cancel = (ITrackCancel)new CancelTrackerClass { ProcessMessages = true, CancelOnClick = false, CancelOnKeyPress = false };
            var resources = new List<object>();
            var licensing = (IAoInitialize)new AoInitializeClass();
            esriLicenseExtensionCode? extension = null;
            var checkedOut = false;
            object Argument(JToken value)
            {
                if (value == null || value.Type == JTokenType.Null) return "#";
                if (value is JObject reference && reference["wkid"] != null) {
                    var factory = (ISpatialReferenceFactory3)new SpatialReferenceEnvironmentClass();
                    try { var sr = factory.CreateSpatialReference((int)reference["wkid"]); resources.Add(sr); return sr; }
                    finally { Release(factory); }
                }
                if (value is JObject remap && remap["__gpType"] != null)
                    return string.Join(";", ((JArray)remap["rows"]).OfType<JArray>().Select(row => string.Join(" ", row.Select(SafeString))));
                if (value is JArray array) return string.Join(";", array.Select(item => SafeString(item)));
                return value is JValue scalar ? scalar.Value : value.ToString();
            }
            try {
                var alias = tool.Substring(tool.LastIndexOf('_') + 1).ToLowerInvariant();
                if (alias == "sa") extension = esriLicenseExtensionCode.esriLicenseExtensionCodeSpatialAnalyst;
                else if (alias == "3d") extension = esriLicenseExtensionCode.esriLicenseExtensionCode3DAnalyst;
                else if (alias == "ga") extension = esriLicenseExtensionCode.esriLicenseExtensionCodeGeoStats;
                else if (alias == "na") extension = esriLicenseExtensionCode.esriLicenseExtensionCodeNetwork;
                if (extension.HasValue && !licensing.IsExtensionCheckedOut(extension.Value)) {
                    var status = licensing.CheckOutExtension(extension.Value);
                    if (status != esriLicenseStatus.esriLicenseCheckedOut) throw new InvalidOperationException("工具扩展许可不可用：" + extension + " / " + status);
                    checkedOut = true;
                }
                foreach (var property in (request["environments"] as JObject ?? new JObject()).Properties())
                    processor.SetEnvironmentValue(property.Name, Argument(property.Value));
                var parameters = (JArray)request["parameters"];
                object dataType = null;
                var deleting = string.Equals(tool, "Delete_management", StringComparison.OrdinalIgnoreCase);
                var deletionSource = deleting ? (string)parameters[0] : null;
                var existedBefore = deleting && processor.Exists(deletionSource, ref dataType);
                for (var index = 0; index < parameters.Count; index++) {
                    var selection = (request["selections"] as JArray)?.OfType<JObject>().FirstOrDefault(item => (int)item["parameter"] == index);
                    if (selection == null) { values.Add(Argument(parameters[index])); continue; }
                    var dataset = OpenDataset((string)selection["source"]); resources.Add(dataset);
                    var layer = (IFeatureLayer)new FeatureLayerClass { FeatureClass = (IFeatureClass)dataset }; resources.Add(layer);
                    ((IFeatureLayerDefinition)layer).DefinitionExpression = (string)selection["definitionExpression"] ?? "";
                    var ids = (JArray)selection["objectIds"];
                    var where = new QueryFilterClass { WhereClause = (string)selection["oidField"] + " IN (" + string.Join(",", ids.Select(id => ((int)id).ToString(System.Globalization.CultureInfo.InvariantCulture))) + ")" };
                    try { ((IFeatureSelection)layer).SelectFeatures(where, esriSelectionResultEnum.esriSelectionResultNew, false); }
                    finally { Release(where); }
                    if (((IFeatureSelection)layer).SelectionSet.Count != (int)selection["count"]) throw new InvalidOperationException("原生选择集数量已变化，未执行分析。");
                    values.Add(layer);
                }
                token.ThrowIfCancellationRequested(); processor.ClearMessages();
                using (token.Register(() => cancel.Cancel())) {
                    var result = processor.Execute(tool, values, cancel);
                    try {
                        token.ThrowIfCancellationRequested();
                        if (result.Status != esriJobStatus.esriJobSucceeded) throw new InvalidOperationException(processor.GetMessages(0));
                        var outputs = new JArray();
                        for (var index = 0; index < result.OutputCount; index++) {
                            var raw = result.GetOutput(index); string path;
                            try { path = raw.GetAsText(); } finally { Release(raw); }
                            JObject info = null;
                            if (System.IO.Path.IsPathRooted(path)) {
                                IDataset dataset = null;
                                try { dataset = OpenDataset(path); info = DatasetInfo(dataset); info["type"] = dataset.Type.ToString(); }
                                catch { if (File.Exists(path) || Directory.Exists(path)) info = new JObject { ["source"] = path, ["type"] = "File" }; }
                                finally { Release(dataset); }
                            }
                            outputs.Add(new JObject { ["index"] = index, ["value"] = path, ["dataset"] = info, ["addedToMap"] = false });
                        }
                        var execution = new JObject { ["tool"] = tool, ["engine"] = "ArcMap native ArcObjects", ["outputs"] = outputs,
                            ["messages"] = new JArray(new JObject { ["text"] = processor.GetMessages(0), ["severity"] = 0 }) };
                        if (deleting) {
                            var existsAfter = processor.Exists(deletionSource, ref dataType);
                            execution["deletion"] = new JObject { ["source"] = deletionSource, ["existedBefore"] = existedBefore, ["existsAfter"] = existsAfter, ["verifiedAbsent"] = !existsAfter };
                            if (existsAfter) execution["error"] = "原生删除返回后目标仍然存在，未通过验收。";
                        }
                        return execution;
                    } finally { Release(result); }
                }
            } catch (OperationCanceledException) { throw; }
            catch (Exception error) { throw new InvalidOperationException(error.Message + Environment.NewLine + processor.GetMessages(0), error); }
            finally {
                foreach (var resource in resources.AsEnumerable().Reverse()) Release(resource);
                if (checkedOut) licensing.CheckInExtension(extension.Value);
                Release(licensing); Release(cancel); Release(values); Release(processor);
            }
        }

        private async System.Threading.Tasks.Task<JObject> ValidateHostOutput(JObject args, CancellationToken token, Action<string> activity = null)
        {
            var path = Required(args, "path");
            if (IsRasterFile(System.IO.Path.GetExtension(path)) && File.Exists(path) &&
                !(args["reference"]?.Type == JTokenType.String && IsGeodatabaseCatalogPath((string)args["reference"])))
                return await ValidateOutput(args, token, activity);
            IDataset dataset = null;
            try {
                await RunOnSta(() => { dataset = OpenDataset(path); return new JObject(); });
                if (dataset is IRasterDataset) {
                    var folder = System.IO.Path.Combine(AgentSettings.Root, "ArcMap", "validation-exports", Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(folder);
                    try {
                        var exported = System.IO.Path.Combine(folder, "output.tif");
                        await RunOnSta(() => ExecuteNativeGp(new JObject { ["tool"] = "CopyRaster_management", ["parameters"] = new JArray(path, exported) }, token));
                        var check = (JObject)args.DeepClone(); check["path"] = exported;
                        if (args["reference"]?.Type == JTokenType.String) {
                            var reference = System.IO.Path.Combine(folder, "reference.tif");
                            await RunOnSta(() => ExecuteNativeGp(new JObject { ["tool"] = "CopyRaster_management", ["parameters"] = new JArray(args["reference"], reference) }, token));
                            check["reference"] = reference;
                        }
                        var validation = await ValidateOutput(check, token, activity);
                        validation["source"] = path; validation["comparisonTransport"] = "native CopyRaster exports in private temporary validation storage";
                        return validation;
                    } finally { try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                }
                return await RunOnSta(() => ValidateNativeTable(dataset, args, token));
            } catch (OperationCanceledException) { throw; }
            catch (Exception error) {
                if (dataset == null && (File.Exists(path) && !IsRasterFile(System.IO.Path.GetExtension(path)) && !new[] { ".shp", ".dbf" }.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant()) && !IsGeodatabaseCatalogPath(path) || Directory.Exists(path) && path.EndsWith(".gdb", StringComparison.OrdinalIgnoreCase)))
                    return new JObject { ["source"] = path, ["status"] = "passed", ["checks"] = new JArray(new JObject { ["name"] = "filesystem_output_exists", ["status"] = "passed" }), ["scope"] = "nonspatial file/container existence only" };
                return new JObject { ["source"] = path, ["status"] = "review_required", ["error"] = error.Message };
            } finally { Release(dataset); }
        }

        private static JObject ValidateNativeTable(IDataset dataset, JObject args, CancellationToken token)
        {
            var expected = args["expected"] as JObject ?? new JObject();
            var checks = new JArray(); var details = DatasetInfo(dataset);
            void Check(string name, bool passed, JToken value) => checks.Add(new JObject { ["name"] = name, ["status"] = passed ? "passed" : "failed", ["observed"] = value });
            Check("dataset_readable", true, dataset.Type.ToString());
            var table = dataset as ITable;
            if (table != null) {
                var count = table.RowCount(null); details["featureOrRowCount"] = count;
                Check("row_count", count >= ((int?)expected["minCount"] ?? 0), count);
                if (count == 0 && (int?)expected["count"] != 0) checks.Add(new JObject { ["name"] = "empty_dataset", ["status"] = "review_required", ["observed"] = 0 });
                if (expected["count"] != null) Check("expected_count", count == (int)expected["count"], count);
                if (expected["maxCount"] != null) Check("max_count", count <= (int)expected["maxCount"], count);
                if ((bool?)args["geometry"] != false && dataset is IFeatureClass features) {
                    var cursor = features.Search(null, true); var inspected = 0; var defects = 0;
                    try { IFeature feature; while (inspected < 100000 && (feature = cursor.NextFeature()) != null) {
                        try {
                            token.ThrowIfCancellationRequested();
                            var shape = feature.ShapeCopy;
                            try { if (shape == null || shape.IsEmpty || shape is ITopologicalOperator topology && !topology.IsSimple) defects++; }
                            finally { Release(shape); }
                            inspected++; if (inspected % 100 == 0) System.Windows.Forms.Application.DoEvents();
                        } finally { Release(feature); }
                    } } finally { Release(cursor); }
                    Check("geometry_defects", defects == 0, defects);
                    checks.Add(new JObject { ["name"] = "geometry_scan", ["status"] = inspected == count ? "passed" : "review_required", ["observed"] = inspected });
                }
            }
            if (dataset is IGeoDataset geographic) {
                var sr = geographic.SpatialReference;
                try {
                    checks.Add(new JObject { ["name"] = "spatial_reference", ["status"] = sr != null && !string.IsNullOrEmpty(sr.Name) && sr.Name != "Unknown" ? "passed" : "review_required" });
                    if (expected["wkid"] != null) Check("expected_wkid", sr.FactoryCode == (int)expected["wkid"], sr.FactoryCode); }
                finally { Release(sr); }
            }
            return new JObject { ["source"] = args["path"], ["details"] = details, ["checks"] = checks,
                ["status"] = checks.Any(c => (string)c["status"] == "failed") ? "failed" : checks.Any(c => (string)c["status"] == "review_required") ? "review_required" : "passed",
                ["scope"] = "native dataset count, geometry and requested constraints; not scientific validity" };
        }
    }
}
