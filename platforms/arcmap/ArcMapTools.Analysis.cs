using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ESRI.ArcGIS.Carto;
using ESRI.ArcGIS.Geodatabase;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        private static JObject ValidationSchema() => new JObject {
            ["type"] = "object", ["additionalProperties"] = false,
            ["properties"] = new JObject {
                ["wkid"] = new JObject { ["type"] = "integer" },
                ["width"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                ["height"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                ["minValidPixels"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                ["maxValidPixels"] = new JObject { ["type"] = "integer", ["minimum"] = 0, ["description"] = "输出有效像元数不得超过该值（如掩膜/裁剪后像元必须减少）。" },
                ["allowAllZero"] = new JObject { ["type"] = "boolean", ["description"] = "Only set when an all-zero raster is an intentional task result." },
                ["minimum"] = new JObject { ["type"] = "number" }, ["maximum"] = new JObject { ["type"] = "number" },
                ["minCount"] = new JObject { ["type"] = "integer", ["minimum"] = 0 }, ["maxCount"] = new JObject { ["type"] = "integer", ["minimum"] = 0 }, ["count"] = new JObject { ["type"] = "integer", ["minimum"] = 0 },
                ["extent"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "number" }, ["minItems"] = 4, ["maxItems"] = 4 },
                ["extentTolerance"] = new JObject { ["type"] = "number", ["minimum"] = 0 },
                // 值域语义断言：重分类/重设值后必须验证目标映射真的生效，而不只是元数据正常。
                ["allowedValues"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "number" }, ["description"] = "输出像元值必须全部落在该集合内。" },
                ["forbiddenValues"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "number" }, ["description"] = "输出中不允许再出现的像元值（如重分类前的 7、8）。" },
                ["presentValues"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "number" }, ["description"] = "输出中必须出现的像元值（如重分类后的 6）。" },
                ["mapping"] = new JObject { ["type"] = "object", ["description"] = "重分类映射，例如 {\"from\":[7,8],\"to\":6}；to 也接受与 from 等长的数组（如 [6,6]）。会自动转成 forbiddenValues/presentValues 检查。",
                    ["properties"] = new JObject {
                        ["unmapped"] = new JObject { ["type"] = "string", ["enum"] = new JArray("DATA", "NODATA") },
                        ["from"] = new JObject { ["description"] = "重分类前的像元值，单个值或数组。" },
                        ["to"] = new JObject { ["description"] = "重分类后的目标值，单个数值或与 from 等长的数组。" } } },
                ["validPixels"] = new JObject { ["type"] = "integer", ["minimum"] = 0, ["description"] = "输出有效像元总数必须与参考值一致（用于校验裁剪/重分类未改变像元总量）。" },
            }
        };
        private static JArray SelectionIds(ISelectionSet selection, int limit)
        {
            var values = new JArray(); var ids = selection.IDs;
            try { ids.Reset(); int id; while (values.Count < limit && (id = ids.Next()) != -1) values.Add(id); }
            finally { Release(ids); }
            return values;
        }
        private string ContextToken()
        {
            var layer = Document.SelectedLayer;
            var selection = (layer as IFeatureSelection)?.SelectionSet;
            var featureSource = (layer as IFeatureLayer)?.FeatureClass as IDataset;
            // 只锚定分析真正依赖的语义状态（工程文件、选中图层来源、定义表达式、选择集）。
            // 不包含图层总数等易变项：Agent 自己打开/移除图层不应使刚读取的上下文令牌失效（否则会把自己锁在门外）。
            var state = new JObject { ["projectFile"] = ProjectFile, ["selectedLayer"] = layer?.Name,
                ["selectedSource"] = (layer as IRasterLayer)?.FilePath ?? (featureSource == null ? null : (string)DatasetInfo(featureSource)["source"]),
                ["definitionExpression"] = (layer as IFeatureLayerDefinition)?.DefinitionExpression,
                ["selectionCount"] = selection?.Count, ["selectionIds"] = selection == null ? null : SelectionIds(selection, 100001) };
            return AnalysisRecords.Hash(Encoding.UTF8.GetBytes(state.ToJson()));
        }
        private static JToken NormalizeRemapParameter(JToken raw)
        {
            if (raw is JObject obj && obj["__gpType"] != null) return obj;
            var rows = new JArray();
            if (raw is JArray arr)
            {
                foreach (var entry in arr)
                {
                    if (entry is JArray pair && (pair.Count == 2 || pair.Count == 3))
                        rows.Add(pair.DeepClone());
                    else if (entry is JObject mapObj && mapObj["from"] != null && mapObj["to"] != null)
                        rows.Add(new JArray(mapObj["from"].DeepClone(), mapObj["to"].DeepClone()));
                }
            }
            else if (raw is JObject dict)
            {
                // 模型常按 expected.mapping 结构传 {"from":[...],"to":...}，这里展开为 [[from_i,to_i],...]。
                var fromToken = dict["from"]; var toToken = dict["to"];
                if (fromToken != null && toToken != null)
                {
                    var fromValues = new JArray();
                    if (fromToken is JArray fromArray) fromValues = fromArray;
                    else if (fromToken.Type == JTokenType.String)
                    {
                        foreach (var part in ((string)fromToken).Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                            fromValues.Add(part.Trim());
                    }
                    else fromValues.Add(fromToken);
                    if (toToken is JArray toArray)
                    {
                        // to 是数组：与 from 等长则逐对 zip，单元素则广播到所有 from。
                        if (toArray.Count == 1)
                        {
                            foreach (var fromValue in fromValues) rows.Add(new JArray(fromValue.DeepClone(), toArray[0].DeepClone()));
                        }
                        else if (toArray.Count == fromValues.Count)
                        {
                            for (var i = 0; i < fromValues.Count; i++) rows.Add(new JArray(fromValues[i].DeepClone(), toArray[i].DeepClone()));
                        }
                        else throw new ArgumentException("remap 的 from 与 to 数组长度不一致（from=" + fromValues.Count + "，to=" + toArray.Count + "）。");
                    }
                    else
                    {
                        foreach (var fromValue in fromValues) rows.Add(new JArray(fromValue.DeepClone(), toToken.DeepClone()));
                    }
                }
                else
                {
                    foreach (var prop in dict.Properties())
                    {
                        if (double.TryParse(prop.Name, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var num))
                            rows.Add(new JArray(num, prop.Value.DeepClone()));
                        else
                            rows.Add(new JArray(prop.Name, prop.Value.DeepClone()));
                    }
                }
            }
            else if (raw.Type == JTokenType.String)
            {
                var text = ((string)raw ?? "").Trim();
                if (string.IsNullOrEmpty(text) || text == "#") return raw;
                foreach (var part in text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var tokens = part.Trim().Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length == 2 || tokens.Length == 3)
                    {
                        var row = new JArray();
                        foreach (var t in tokens)
                        {
                            if (long.TryParse(t, out var lv)) row.Add(lv);
                            else if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dv)) row.Add(dv);
                            else row.Add(t);
                        }
                        rows.Add(row);
                    }
                }
            }
            if (rows.Count > 0) return new JObject { ["__gpType"] = "remap_value", ["rows"] = rows };
            return raw;
        }

        private static JToken NormalizeCompositeArray(JArray arr, JObject before, string workRoot)
        {
            var layerMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in (before["layers"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var name = SafeString(layer["name"]);
                var src = SafeString(layer["source"]);
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(src) && !layerMap.ContainsKey(name))
                    layerMap[name] = src;
            }
            string ResolveItem(JToken token)
            {
                var s = SafeString(token);
                if (string.IsNullOrWhiteSpace(s)) return "";
                if (layerMap.TryGetValue(s, out var mapped)) return mapped;
                if ((s.Contains("\\") || s.Contains("/") || s.EndsWith(".shp", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".tif", StringComparison.OrdinalIgnoreCase)) && !Path.IsPathRooted(s))
                    return Path.GetFullPath(Path.Combine(workRoot, s));
                return s;
            }
            var parts = new List<string>();
            foreach (var item in arr)
            {
                if (item is JArray sub) parts.Add(string.Join(" ", sub.Select(ResolveItem).Where(v => v.Length > 0)));
                else parts.Add(ResolveItem(item));
            }
            return string.Join(";", parts.Where(p => p.Length > 0));
        }

        private async Task<JObject> ExecuteAnalysis(JObject args, JObject association)
        {
            var analysisStarted = false;
            var request = (JObject)args.DeepClone(); var before = Snapshot(association, Array.Empty<string>(), true);
            var record = new JObject { ["id"] = Guid.NewGuid().ToString("N"), ["startedUtc"] = DateTime.UtcNow.ToString("O"),
                ["request"] = request, ["contextBefore"] = before, ["pluginVersion"] = typeof(ArcMapTools).Assembly.GetName().Version.ToString() };
            try {
            if (request["expectedContext"] != null && (string)request["expectedContext"] != (string)before["contextToken"])
                // 把最新令牌直接带回错误信息，模型可立刻原参数重试，省去一整轮 gis_project_context 往返。
                throw new InvalidOperationException("选中图层或选择集已变化（最新 contextToken：" + (string)before["contextToken"] + "）。请用该令牌作为 expectedContext 并保持参数不变立即重试。");
            JObject preflight = null;
            if ((string)request["engine"] != "gdal") {
                preflight = await RunOnSta(() => DescribeTool(request));
                request["toolbox"] = preflight["toolbox"].DeepClone();
                if ((bool?)preflight["licensed"] != true) record["licenseNote"] = "参数元数据报告许可未签出；原生执行阶段会按实际扩展许可检查，不以此布尔值代替最终许可判断。";
                var parameters = request["parameters"] as JArray ?? throw new ArgumentException("需要工具的有序参数。");
                var definitions = preflight["parameters"] as JArray;
                request["parameterMetadata"] = definitions.DeepClone();
                if (parameters.Count > definitions.Count) throw new ArgumentException("参数数量超过原生工具定义。");
                foreach (JObject definition in definitions) {
                    var index = (int)definition["index"];
                    if (((string)definition["requirement"] ?? "").Contains("Required") &&
                        (index >= parameters.Count || parameters[index].Type == JTokenType.Null) &&
                        string.IsNullOrWhiteSpace((string)definition["default"]))
                        throw new ArgumentException("缺少必填参数：" + (string)definition["displayName"]);
                }
                var workRoot = (string)before["workingDirectory"] ?? Path.Combine(AgentSettings.Root, "ArcMap", "workspace");
                for (var index = 0; index < parameters.Count; index++) {
                    var kind = (string)definitions[index]["type"] ?? "";
                    var direction = (string)definitions[index]["direction"] ?? "";
                    if (kind == "GPReclassRemap" && parameters[index].Type != JTokenType.Null) {
                        parameters[index] = NormalizeRemapParameter(parameters[index]);
                        continue;
                    }
                    if ((kind == "GPMultiValue" || kind == "GPValueTable") && parameters[index] is JArray arr) {
                        parameters[index] = NormalizeCompositeArray(arr, before, workRoot);
                        continue;
                    }
                    if (kind == "GPExtent" && parameters[index] is JArray extArr && extArr.Count == 4) {
                        parameters[index] = string.Join(" ", extArr.Select(v => SafeString(v)));
                        continue;
                    }
                    if (kind == "GPSACellSize" && (parameters[index].Type == JTokenType.Integer || parameters[index].Type == JTokenType.Float)) {
                        parameters[index] = parameters[index].ToString();
                        continue;
                    }
                    if (kind == "GPLinearUnit" && parameters[index].Type != JTokenType.Null &&
                        double.TryParse(SafeString(parameters[index]), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                        throw new ArgumentException("距离参数需要明确单位，例如100 Meters，避免将经纬度单位误作米。");
                    if (!new[] { "DERasterDataset", "DEFeatureClass", "DETable", "DEFile", "DETextfile", "DEWorkspace", "DEFolder", "DEFeatureDataset", "GPFeatureLayer", "GPRasterLayer", "GPTableView", "GPMosaicLayer", "GPTinLayer", "GPExtent", "GPSACellSize" }.Contains(kind) || parameters[index].Type != JTokenType.String) continue;
                    var value = (string)parameters[index]; if (string.IsNullOrWhiteSpace(value) || value == "#") continue;
                    if (direction.IndexOf("Output", StringComparison.OrdinalIgnoreCase) >= 0) {
                        var outPath = NormalizeOutputCatalogPath(kind, value, workRoot);
                        var parent = Path.GetDirectoryName(outPath);
                        var inGdb = IsGeodatabaseCatalogPath(outPath);
                        if (!string.IsNullOrEmpty(parent) && !inGdb)
                            Directory.CreateDirectory(parent);
                        parameters[index] = outPath;
                        continue;
                    }
                    if (Path.IsPathRooted(value)) continue;
                    var matches = (before["layers"] as JArray ?? new JArray()).OfType<JObject>().Where(layer => string.Equals((string)layer["name"], value, StringComparison.OrdinalIgnoreCase) && layer["source"] != null).ToArray();
                    if (matches.Length > 1) throw new ArgumentException("有多个同名图层，请指定实际数据源路径。");
                    parameters[index] = matches.Length == 1 ? matches[0]["source"].DeepClone() : Path.GetFullPath(Path.Combine(workRoot, value));
                }
                request["selections"] = new JArray();
                for (var i = 0; i < parameters.Count; i++) {
                    if (!(parameters[i] is JObject value) || (bool?)value["selectedLayer"] != true) continue;
                    var layer = Document.SelectedLayer as IFeatureLayer;
                    var selection = (layer as IFeatureSelection)?.SelectionSet;
                    if (layer?.FeatureClass == null || selection == null || selection.Count == 0) throw new InvalidOperationException("当前没有选中的要素，请重新选择或指定完整数据路径。");
                    if (selection.Count > 100000) throw new InvalidOperationException("选择集超过100000个对象，请先导出选择集再进行分析，不能静默截断。");
                    var info = DatasetInfo((IDataset)layer.FeatureClass);
                    ((JArray)request["selections"]).Add(new JObject { ["parameter"] = i, ["source"] = info["source"],
                        ["oidField"] = layer.FeatureClass.OIDFieldName, ["count"] = selection.Count,
                        ["objectIds"] = SelectionIds(selection, 100000), ["definitionExpression"] = (layer as IFeatureLayerDefinition)?.DefinitionExpression });
                    parameters[i] = info["source"]?.DeepClone();
                }
            }
            if ((request["validation"] as JObject)?["mapping"] != null && (request["reference"] == null || request["reference"].Type == JTokenType.Null) && preflight?["parameters"] is JArray inputDefinitions) {
                var firstRaster = inputDefinitions.OfType<JObject>().FirstOrDefault(d => ((string)d["direction"] ?? "").IndexOf("Input", StringComparison.OrdinalIgnoreCase) >= 0 && ((string)d["type"] ?? "").IndexOf("Raster", StringComparison.OrdinalIgnoreCase) >= 0);
                if (firstRaster != null) request["reference"] = request["parameters"][(int)firstRaster["index"]]?.DeepClone();
            }
            record["preflight"] = preflight;
            var scripts = Path.GetDirectoryName(typeof(ArcMapTools).Assembly.Location);
            record["implementation"] = new JObject {
                ["workerSha256"] = AnalysisRecords.Hash(File.ReadAllBytes(Path.Combine(scripts, "gp_worker.py"))),
                ["qualitySha256"] = AnalysisRecords.Hash(File.ReadAllBytes(Path.Combine(scripts, "dataset_quality.py"))),
                ["pluginSha256"] = AnalysisRecords.Hash(File.ReadAllBytes(typeof(ArcMapTools).Assembly.Location)),
            };
            record["inputs"] = await Task.Run(() => AnalysisRecords.Inputs(request));
                if ((string)before["contextToken"] != ContextToken() || (contextGuard != null && !contextGuard())) throw new InvalidOperationException("准备分析时工程、选择集、项目或权限发生变化，请刷新工程后再执行。");
                var paths = AnalysisInputPaths(request);
                var preparation = paths.Length > 0 && !string.Equals((string)request["tool"], "Delete_management", StringComparison.OrdinalIgnoreCase) ? await PrepareInputs(new JObject { ["paths"] = new JArray(paths) }, association)
                    : new JObject { ["status"] = "not_required", ["inputs"] = new JArray(), ["reason"] = "原生工具参数未要求已有数据集输入。" };
                record["inputPreparation"] = preparation.DeepClone();
                analysisStarted = true;
                var result = await ExecuteGp(request);
                result["inputPreparation"] = preparation;
                if (request["recipe"] != null) {
                    result["recipe"] = request["recipe"].DeepClone();
                    result["recipeValidation"] = (result["outputs"] as JArray)?.OfType<JObject>().FirstOrDefault(o => o["dataset"] != null)?["validation"]?.DeepClone();
                }
                record["inputsAfter"] = await Task.Run(() => AnalysisRecords.Inputs(request));
                result["inputIdentityChanged"] = !JToken.DeepEquals(record["inputs"], record["inputsAfter"]);
                result["inputChangeExpected"] = (result["outputs"] as JArray ?? new JArray()).OfType<JObject>().Any(output =>
                    record["inputs"].OfType<JObject>().Any(input => string.Equals((string)input["source"], (string)output["value"], StringComparison.OrdinalIgnoreCase)));
                if ((bool?)result["deletion"]?["verifiedAbsent"] == true) result["inputChangeExpected"] = true;
                if ((bool?)result["inputIdentityChanged"] == true && (bool?)result["inputChangeExpected"] != true) result["completionStatus"] = "review_required";
                record["result"] = result.DeepClone(); record["status"] = result["completionStatus"]?.DeepClone() ?? "review_required";
                return await SaveAnalysisResult(record, result);
            } catch (Exception error) {
                error.Data["analysisStarted"] = analysisStarted;
                record["analysisStarted"] = analysisStarted;
                record["failure"] = DataPathChecks.Failure(error);
                record["status"] = error is OperationCanceledException ? "cancelled" : "failed"; record["error"] = error.Message;
                await SaveAnalysisResult(record, null);
                if (string.Equals((string)request["tool"], "RasterCalculator_sa", StringComparison.OrdinalIgnoreCase) && !(error is OperationCanceledException))
                    throw new InvalidOperationException(error.Message + "\n提示：RasterCalculator_sa 在 ArcPy 10.8 中属于模型构建器表达式工具，脚本调用易失败；若为栅格重分类或条件赋新值，请直接改用 Reclassify_sa 或 Con_sa。", error);
                if (record["preflight"]?["parameters"] is JArray defs && !(error is OperationCanceledException))
                {
                    var hints = defs.OfType<JObject>()
                        .Where(d => d["example"] != null)
                        .Select(d => $"{(string)d["name"]}({(string)d["type"]}): {(string)d["example"]}")
                        .Take(4)
                        .ToArray();
                    if (hints.Length > 0)
                        throw new InvalidOperationException(error.Message + "\n参数格式参考：" + string.Join("；", hints), error);
                }
                throw;
            }
        }
        private async Task<JObject> SaveAnalysisResult(JObject record, JObject result)
        {
            record["endedUtc"] = DateTime.UtcNow.ToString("O");
            var path = await Task.Run(() => AnalysisRecords.Save(record));
            if (result != null) result["provenance"] = new JObject { ["id"] = record["id"], ["file"] = path };
            return result;
        }
        /// <summary>
        /// 一步式分析配方：命名参数映射为原生有序参数、执行工具、按需做值域校验并上图。
        /// 目的是把“搜索工具 → 读取参数 → 执行 → 单独校验”的四轮模型往返压缩成一次调用。
        /// </summary>
        private async Task<JObject> RunRecipe(JObject args, JObject association)
        {
            var tool = Required(args, "tool");
            var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parameters = new JArray();
            JObject preflight = null;
            if (args["parameters"] is JObject named)
            {
                preflight = await RunOnSta(() => DescribeTool(new JObject { ["tool"] = tool, ["toolbox"] = args["toolbox"]?.DeepClone() }));
                var definitions = preflight["parameters"] as JArray ?? new JArray();
                var output = (string)args["output"];
                var outputAssigned = false;
                foreach (JObject definition in definitions)
                {
                    var index = (int)definition["index"];
                    var value = FindNamedParameter(named, definition, index, usedKeys);
                    // 只把 output 自动分配给第一个输出型数据参数，避免覆盖已有值。
                    if (value == null && !outputAssigned && !string.IsNullOrWhiteSpace(output) &&
                        ((string)definition["direction"] ?? "").IndexOf("Output", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        value = output; outputAssigned = true;
                    }
                    // 模型省略的可选/有默认值参数（如 reclass_field 默认 "Value"）用工具默认值补齐，而不是传空。
                    if (value == null)
                    {
                        var defaultValue = definition["default"];
                        if (defaultValue != null && defaultValue.Type != JTokenType.Null &&
                            !string.Equals((string)defaultValue, "[redacted]", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals((string)defaultValue, "#", StringComparison.OrdinalIgnoreCase))
                            value = defaultValue.DeepClone();
                    }
                    // 栅格重分类的 reclass_field 缺省时指向栅格 VALUE 字段，避免传空导致工具静默失败。
                    if (value == null && string.Equals(tool, "Reclassify_sa", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals((string)definition["name"], "reclass_field", StringComparison.OrdinalIgnoreCase))
                        value = "Value";
                    parameters.Add(value ?? JValue.CreateNull());
                }
                if (!string.IsNullOrWhiteSpace(output) && !outputAssigned)
                    throw new ArgumentException("工具 " + tool + " 没有可写入的数据输出参数，请去掉 output 参数。");
            }
            else if (args["parameters"] is JArray ordered) parameters = (JArray)ordered.DeepClone();
            else throw new ArgumentException("parameters 必须是命名参数字典或完整的有序数组。");

            var request = new JObject {
                ["tool"] = tool, ["parameters"] = parameters,
                ["addOutputs"] = (bool?)args["addToMap"] ?? true, ["overwrite"] = (bool?)args["overwrite"] ?? false,
                ["environments"] = args["environments"]?.DeepClone(), ["expectedContext"] = args["expectedContext"]?.DeepClone(),
                ["timeoutSeconds"] = args["timeoutSeconds"]?.DeepClone(), ["engine"] = args["engine"]?.DeepClone(),
                ["validation"] = args["expected"]?.DeepClone() ?? args["validation"]?.DeepClone(),
            };
            if (args["toolbox"] != null) request["toolbox"] = args["toolbox"].DeepClone();
            var expected = DeriveReclassExpectation(tool, args["parameters"]);
            var explicitExpected = args["expected"] as JObject ?? args["validation"] as JObject;
            if (expected == null) expected = explicitExpected == null ? null : (JObject)explicitExpected.DeepClone();
            else if (explicitExpected != null) expected.Merge(explicitExpected, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            request["validation"] = expected;
            request["reference"] = args["reference"]?.DeepClone(); request["geometry"] = args["geometry"]?.DeepClone();
            var unmatched = new JArray();
            if (args["parameters"] is JObject supplied)
                foreach (var property in supplied.Properties()) if (!usedKeys.Contains(property.Name)) unmatched.Add(property.Name);
            request["recipe"] = new JObject { ["tool"] = tool, ["namedParameters"] = args["parameters"] is JObject, ["unmatchedParameters"] = unmatched };
            // All constraints are validated inside ExecuteGp's cancellation scope, before map insertion and record persistence.
            return await ExecuteAnalysis(request, association);
        }

        private static string NormalizeOutputCatalogPath(string kind, string value, string workRoot)
        {
            var path = Path.IsPathRooted(value) ? value : Path.GetFullPath(Path.Combine(workRoot, value));
            if (IsGeodatabaseCatalogPath(path) || !string.IsNullOrEmpty(Path.GetExtension(path))) return path;
            if (kind == "DERasterDataset") return path + ".tif";
            if (kind == "DEFeatureClass" || kind == "GPFeatureLayer") return path + ".shp";
            if (kind == "DETable" || kind == "GPTableView") return path + ".dbf";
            return path;
        }

        private static bool IsGeodatabaseCatalogPath(string path) =>
            path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).Any(part =>
                new[] { ".gdb", ".mdb", ".sde" }.Any(extension => part.EndsWith(extension, StringComparison.OrdinalIgnoreCase)));

        private static JObject DeriveReclassExpectation(string tool, JToken supplied)
        {
            if (!string.Equals(tool, "Reclassify_sa", StringComparison.OrdinalIgnoreCase)) return null;
            var named = supplied as JObject;
            var remap = named?.Properties().FirstOrDefault(p => new[] { "remap", "reclass", "reclassify" }.Contains(p.Name.ToLowerInvariant()))?.Value
                ?? (supplied is JArray ordered && ordered.Count > 2 ? ordered[2] : null);
            if (remap == null) return null;
            var normalized = NormalizeRemapParameter(remap) as JObject;
            var rows = normalized?["rows"] as JArray;
            if (rows == null || rows.Count == 0 || rows.Any(row => !(row is JArray pair) || pair.Count != 2)) return null;
            var missing = named?["missing_values"] ?? (supplied is JArray values && values.Count > 4 ? values[4] : null);
            return new JObject { ["mapping"] = new JObject {
                ["from"] = new JArray(rows.Select(row => row[0].DeepClone())), ["to"] = new JArray(rows.Select(row => row[1].DeepClone())),
                ["unmapped"] = string.Equals((string)missing, "NODATA", StringComparison.OrdinalIgnoreCase) ? "NODATA" : "DATA" } };
        }

        /// <summary>按参数名、显示名或索引匹配命名参数，并记录已使用的键。</summary>
        private static JToken FindNamedParameter(JObject named, JObject definition, int index, HashSet<string> usedKeys)
        {
            foreach (var key in new[] { (string)definition["name"], (string)definition["displayName"], index.ToString() })
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                var property = named.Properties().FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase));
                if (property == null) continue;
                usedKeys.Add(property.Name);
                return property.Value.DeepClone();
            }
            return null;
        }

        /// <summary>取第一个可作为地图输出的空间数据，跳过纯文件/文件夹输出。</summary>
        private static string FirstSpatialOutput(JObject result)
        {
            foreach (JObject output in (result?["outputs"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var type = (string)output["dataset"]?["type"] ?? "";
                if (type.IndexOf("Raster", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("Feature", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("Table", StringComparison.OrdinalIgnoreCase) >= 0)
                    return (string)output["value"];
            }
            return ((result?["outputs"] as JArray)?.OfType<JObject>().FirstOrDefault())?["value"]?.ToString();
        }

        private Task<JObject> ValidateOutput(JObject args) => ValidateWithCancellation(args);
        private async Task<JObject> ValidateWithCancellation(JObject args)
        {
            using (var stop = new CancellationTokenSource()) { cancellation = stop; try { return await ValidateHostOutput(args, stop.Token, message => Activity?.Invoke(message)); } finally { cancellation = null; } }
        }
        internal static async Task<JObject> ValidateOutput(JObject args, CancellationToken token, Action<string> activity = null)
        {
            var path = Required(args, "path");
            var raster = IsRasterFile(Path.GetExtension(path)) && File.Exists(path);
            var databaseReference = args["reference"]?.Type == JTokenType.String && IsGeodatabaseCatalogPath((string)args["reference"]);
            return await GeoprocessWorker.Execute(new JObject { ["action"] = "validate", ["source"] = path,
                ["engine"] = raster && !databaseReference && GeoprocessWorker.GdalConfigured ? "gdal" : "arcpy",
                ["expected"] = args["expected"]?.DeepClone(), ["reference"] = args["reference"]?.DeepClone(),
                ["resampling"] = args["resampling"]?.DeepClone(), ["geometry"] = (bool?)args["geometry"] ?? !raster }, token, activity);
        }
        private async Task<JObject> AddValidatedToMap(JObject args, JObject association)
        {
            var before = Snapshot(association, Array.Empty<string>(), false);
            var validation = string.Equals(Path.GetExtension(Required(args, "path")), ".lyr", StringComparison.OrdinalIgnoreCase)
                ? await ValidateLayerFile(Required(args, "path")) : await ValidateOutput(args);
            if ((string)validation["status"] != "passed") return new JObject { ["source"] = args["path"], ["addedToMap"] = false,
                ["validation"] = validation, ["error"] = "结果尚未通过检查，未上图。请先核对或修正数据。" };
            if ((string)before["contextToken"] != ContextToken() || (contextGuard != null && !contextGuard())) throw new InvalidOperationException("验证期间工程或权限已变化，请刷新后再上图。");
            // 同源图层已在地图中时不再重复叠加，只确保其可见；明确告知模型“已打开”，避免它继续调用打开类工具。
            var target = Required(args, "path");
            var alreadyOpen = (before["layers"] as JArray ?? new JArray()).OfType<JObject>()
                .FirstOrDefault(layer => (bool?)layer["valid"] != false && SameInputSource((string)layer["source"], target));
            if (alreadyOpen != null && !string.Equals(Path.GetExtension(target), ".lyr", StringComparison.OrdinalIgnoreCase))
            {
                EnsureInputVisible(target);
                var skipped = new JObject { ["source"] = target, ["name"] = alreadyOpen["name"], ["addedToMap"] = false,
                    ["alreadyInMap"] = true, ["validation"] = validation,
                    ["note"] = "该数据已作为图层存在于当前地图，未重复添加；无需再调用任何打开/加载工具。" };
                return skipped;
            }
            var result = AddToMap(target); result["addedToMap"] = true; result["validation"] = validation;
            return await SaveAnalysisResult(new JObject { ["id"] = Guid.NewGuid().ToString("N"), ["startedUtc"] = DateTime.UtcNow.ToString("O"),
                ["request"] = new JObject { ["tool"] = "gis_add_to_map", ["path"] = args["path"] }, ["contextBefore"] = before,
                ["status"] = "passed", ["result"] = result.DeepClone() }, result);
        }
        private async Task<JObject> ValidateLayerFile(string path)
        {
            var file = (ILayerFile)new LayerFileClass(); var layers = new JArray();
            try { file.Open(path); ReadLayer(file.Layer, "0", layers, new HashSet<string>()); }
            finally { file.Close(); Release(file); }
            var sources = layers.OfType<JObject>().Where(item => item["source"]?.Type == JTokenType.String).Select(item => (string)item["source"]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var checks = new JArray();
            foreach (var source in sources) checks.Add(await ValidateOutput(new JObject { ["path"] = source }));
            return new JObject { ["source"] = path, ["type"] = "layer-file", ["checks"] = checks,
                ["status"] = sources.Length > 0 && layers.OfType<JObject>().All(item => (bool?)item["valid"] != false) && checks.All(item => (string)item["status"] == "passed") ? "passed" : "review_required" };
        }
        private static string AggregateValidation(JObject execution)
        {
            var outputs = (execution["outputs"] as JArray ?? new JArray()).OfType<JObject>().Where(item => item["dataset"] != null).ToArray();
            if (outputs.Length == 0) return execution["error"] == null ? "passed" : "failed";
            if (outputs.Any(item => (string)item["validation"]?["status"] == "failed")) return "failed";
            return outputs.All(item => (string)item["validation"]?["status"] == "passed") ? "passed" : "review_required";
        }
    }
    internal static class AnalysisRecords
    {
        internal static string Folder => Path.Combine(AgentSettings.Root, "ArcMap", "analysis-records");
        internal static string Hash(byte[] bytes) { using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }
        internal static string Save(JObject record)
        {
            Directory.CreateDirectory(Folder); var path = Path.Combine(Folder, (string)record["id"] + ".json");
            var copy = (JObject)record.DeepClone();
            foreach (var property in copy.Descendants().OfType<JProperty>().Where(item => new[] { "password", "apikey", "authorization", "secret", "accesstoken" }.Contains(item.Name.ToLowerInvariant())).ToArray()) property.Value = "[redacted]";
            var metadata = copy["preflight"]?["parameters"] as JArray;
            var arguments = copy["request"]?["parameters"] as JArray;
            if (metadata == null && arguments != null) copy["request"]["parameters"] = new JArray(arguments.Select(_ => "[preflight unavailable; positional value omitted]"));
            if (metadata != null && arguments != null) for (var i = 0; i < Math.Min(metadata.Count, arguments.Count); i++) {
                var name = ((string)metadata[i]["name"] ?? "").ToLowerInvariant();
                if (((string)metadata[i]["type"] ?? "").IndexOf("Encrypted", StringComparison.OrdinalIgnoreCase) >= 0 || name.Contains("password") || name.Contains("secret") || name.Contains("api_key")) {
                    arguments[i] = "[redacted: supply through your own environment]"; metadata[i]["default"] = "[redacted]";
                    if (copy["request"]?["parameterMetadata"] is JArray requestMetadata) requestMetadata[i]["default"] = "[redacted]";
                }
            }
            copy["recordSha256"] = Hash(Encoding.UTF8.GetBytes(copy.ToJson()));
            var temporary = path + ".tmp"; File.WriteAllText(temporary, copy.ToJson(Formatting.Indented), new UTF8Encoding(false)); File.Move(temporary, path); return path;
        }
        internal static JObject Read(JObject args)
        {
            var id = (string)args["id"];
            if (id != null) {
                if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("处理记录ID无效。");
                var record = JObject.Parse(File.ReadAllText(Path.Combine(Folder, id + ".json"), Encoding.UTF8));
                var expected = (string)record["recordSha256"]; record.Remove("recordSha256");
                if (expected != Hash(Encoding.UTF8.GetBytes(record.ToJson()))) throw new IOException("处理记录校验不一致，不能当作原始证据。");
                record["recordSha256"] = expected; return record;
            }
            var entries = new JArray(); if (Directory.Exists(Folder)) foreach (var path in Directory.EnumerateFiles(Folder, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(Math.Max(1, Math.Min(50, (int?)args["limit"] ?? 20)))) {
                var record = JObject.Parse(File.ReadAllText(path, Encoding.UTF8)); entries.Add(new JObject { ["id"] = record["id"], ["file"] = path,
                    ["startedUtc"] = record["startedUtc"], ["status"] = record["status"], ["tool"] = record["request"]?["tool"], ["clientCallId"] = record["request"]?["clientCallId"] });
            }
            return new JObject { ["records"] = entries };
        }
        internal static JObject Export(string id)
        {
            var record = Read(new JObject { ["id"] = id });
            var source = Path.Combine(Folder, id + ".json"); var manifest = Path.Combine(Folder, id + "-replay.json");
            var scripts = Path.GetDirectoryName(typeof(AnalysisRecords).Assembly.Location);
            var value = new JObject { ["recordFile"] = source, ["recordFileSha256"] = Hash(File.ReadAllBytes(source)),
                ["python"] = GeoprocessWorker.PythonFor((string)record["request"]?["engine"]), ["workerScript"] = Path.Combine(scripts, "gp_worker.py"),
                ["workerScriptSha256"] = record["implementation"]?["workerSha256"]?.DeepClone() ?? Hash(File.ReadAllBytes(Path.Combine(scripts, "gp_worker.py"))),
                ["controllerPython"] = GeoprocessWorker.PythonFor("gdal"),
                ["replayScript"] = Path.Combine(scripts, "replay_analysis.py"), ["defaultAction"] = "inspect_only",
                ["conditions"] = "Use the recorded software/license/input versions. Run only with --run and a fresh output; in-place edits and missing credentials are refused. Standalone replay does not add layers to ArcMap." };
            File.WriteAllText(manifest, value.ToString(), new UTF8Encoding(false)); value["manifest"] = manifest; return value;
        }
        internal static JArray Inputs(JObject request)
        {
            var paths = new List<string>(); if (request["source"]?.Type == JTokenType.String) paths.Add((string)request["source"]);
            var parameters = request["parameters"] as JArray ?? new JArray(); var metadata = request["parameterMetadata"] as JArray;
            for (var index = 0; index < parameters.Count; index++) {
                if (metadata != null && ((string)metadata[index]?["direction"] ?? "").Contains("Output")) continue;
                var parameter = parameters[index]; if (parameter.Type == JTokenType.String && Path.IsPathRooted((string)parameter)) paths.Add((string)parameter);
            }
            foreach (var path in paths.Where(value => string.Equals(Path.GetExtension(value), ".shp", StringComparison.OrdinalIgnoreCase)).ToArray())
                paths.AddRange(new[] { ".dbf", ".shx", ".prj", ".cpg" }.Select(extension => Path.ChangeExtension(path, extension)).Where(File.Exists));
            var records = new JArray(); foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase)) {
                var item = new JObject { ["source"] = path, ["identityScope"] = "file size/time; full SHA256 only for files up to 64MiB; geodatabase catalog paths require dataset checks" };
                if (File.Exists(path)) { var file = new FileInfo(path); item["size"] = file.Length; item["modifiedUtc"] = file.LastWriteTimeUtc.ToString("O"); if (file.Length <= 64L*1024*1024) item["sha256"] = Hash(File.ReadAllBytes(path)); }
                records.Add(item);
            }
            return records;
        }
    }
}
