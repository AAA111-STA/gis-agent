using System.IO;
using System.Text.Json;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.Raster;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Catalog;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Core.Geoprocessing;
using ArcGIS.Desktop.Framework.Threading.Tasks;
using ArcGIS.Desktop.Mapping;

namespace GISAgent.Pro;

internal sealed record LayerReference(string id, string name, string type, string source, object? spatialReference, bool broken);
internal sealed record MapReference(string id, string name, object? spatialReference, LayerReference[] layers);
internal sealed record ProjectSnapshot(string projectFile, string projectName, string researchRoot,
    string[] geodatabases, string? activeMap, MapReference[] maps, string[] attachments, string[] selectedLayers);

internal sealed class ProTools
{
    private readonly SemaphoreSlim execution = new(1);

    public static readonly JsonElement Descriptors = JsonSerializer.Deserialize<JsonElement>("""
        [
          {"name":"gis_project_context","description":"Read the current ArcGIS Pro project, maps, layers, source paths, spatial references, datastores and user attachments.","parameters":{"type":"object","properties":{},"additionalProperties":false}},
          {"name":"gis_list_research_files","description":"List files under the linked research directory (including results and nested directories). Use the returned paths for geoprocessing or metadata inspection.","parameters":{"type":"object","properties":{"query":{"type":"string"},"limit":{"type":"integer","minimum":1,"maximum":100}},"additionalProperties":false}},
          {"name":"gis_list_geodatabase","description":"List the geodatabase's actual datasets and spatial references using the ArcGIS Pro geodatabase API.","parameters":{"type":"object","properties":{"path":{"type":"string"},"query":{"type":"string"},"offset":{"type":"integer","minimum":0},"limit":{"type":"integer","minimum":1,"maximum":100}},"required":["path"],"additionalProperties":false}},
          {"name":"gis_describe_dataset","description":"Read an ArcGIS dataset's actual catalog path, spatial reference, data type and fields. Accepts a file path, geodatabase dataset path, or the id returned for a layer.","parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"],"additionalProperties":false}},
          {"name":"gis_find_tools","description":"Search ArcGIS Pro installed system geoprocessing tools by English name or toolbox alias. Use gis_describe_tool for ordered parameters.","parameters":{"type":"object","properties":{"query":{"type":"string"},"offset":{"type":"integer","minimum":0},"limit":{"type":"integer","minimum":1,"maximum":100}},"additionalProperties":false}},
          {"name":"gis_describe_tool","description":"Get ordered ArcGIS Pro tool parameters, required and optional slots, types, defaults and accepted choices. Accepts toolbox.Tool or Tool_toolbox.","parameters":{"type":"object","properties":{"tool":{"type":"string"}},"required":["tool"],"additionalProperties":false}},
          {"name":"gis_run_tool","description":"Execute an ArcGIS Pro system geoprocessing tool in the active project. First inspect its metadata. Pass ordered parameters, null for an omitted optional slot, a flat array for a multivalue parameter, {layerId} for an active-map layer (keeps selections), or {wkid} for a spatial reference. Output paths must not already exist. Use addOutputsToMap to add supported results, and use returned outputs in later steps.","parameters":{"type":"object","properties":{"tool":{"type":"string"},"values":{"type":"array","items":{"anyOf":[{"type":"string"},{"type":"number"},{"type":"boolean"},{"type":"null"},{"type":"array","items":{"type":"string"}},{"type":"object","properties":{"layerId":{"type":"string"}},"required":["layerId"],"additionalProperties":false},{"type":"object","properties":{"wkid":{"type":"integer"}},"required":["wkid"],"additionalProperties":false}]}},"addOutputsToMap":{"type":"boolean"}},"required":["tool","values"],"additionalProperties":false}},
          {"name":"gis_add_to_map","description":"Add an existing spatial dataset or table to the active map. Use a concrete source path returned by a tool.","parameters":{"type":"object","properties":{"path":{"type":"string"},"table":{"type":"boolean"}},"required":["path"],"additionalProperties":false}}
        ]
        """);

    public static Task<ProjectSnapshot> SnapshotAsync(AgentSettings settings, string[] attachments) =>
        QueuedTask.Run(() =>
        {
            var project = Project.Current;
            var active = MapView.Active?.Map;
            var databases = settings.Geodatabases.AsEnumerable();
            if (project != null)
            {
                databases = databases.Concat(project.GetItems<GDBProjectItem>().Select(item => item.Path))
                    .Append(project.DefaultGeodatabasePath);
            }
            var maps = project?.GetItems<MapProjectItem>()
                .OrderByDescending(item => active != null && item.Name == active.Name)
                .Take(30)
                .Select(item => ReadMap(item.GetMap()))
                .ToArray() ?? [];
            return new ProjectSnapshot(project?.URI ?? "", project?.Name ?? "", settings.ResearchRoot,
                databases.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                active?.URI, maps, attachments, MapView.Active?.GetSelectedLayers().Select(layer => layer.URI).ToArray() ?? []);
        });

    private static MapReference ReadMap(Map map)
    {
        var layers = map.GetLayersAsFlattenedList().Take(250).Select(ReadLayer);
        var tables = map.GetStandaloneTablesAsFlattenedList().Take(100).Select(table => new LayerReference(
            table.URI, table.Name, "StandaloneTable", SafeSource(table.GetPath()), null, table.ConnectionStatus == ConnectionStatus.Broken));
        return new MapReference(map.URI, map.Name, ReadSpatialReference(map.SpatialReference), layers.Concat(tables).ToArray());
    }

    private static LayerReference ReadLayer(Layer layer)
    {
        var source = "";
        object? spatialReference = null;
        if (layer.ConnectionStatus != ConnectionStatus.Broken)
        {
            try
            {
                source = SafeSource(layer.GetPath());
                if (layer is BasicFeatureLayer feature)
                {
                    using var table = feature.GetTable();
                    using var definition = table?.GetDefinition();
                    if (definition is FeatureClassDefinition featureDefinition)
                        spatialReference = ReadSpatialReference(featureDefinition.GetSpatialReference());
                }
                else if (layer is BasicRasterLayer rasterLayer)
                {
                    using var raster = rasterLayer.GetRaster();
                    spatialReference = ReadSpatialReference(raster?.GetSpatialReference());
                }
            }
            catch (Exception)
            {
                // Some service-backed or composite layers do not expose a dataset definition.
            }
        }
        return new LayerReference(layer.URI, layer.Name, layer.GetType().Name, source, spatialReference, layer.ConnectionStatus == ConnectionStatus.Broken);
    }

    private static object? ReadSpatialReference(SpatialReference? spatial) => spatial == null ? null :
        new { name = spatial.Name, wkid = spatial.Wkid, latestWkid = spatial.LatestWkid };

    private static string SafeSource(Uri? source)
    {
        if (source == null) return "";
        if (!source.IsAbsoluteUri) return source.OriginalString;
        if (source.IsFile) return source.LocalPath;
        if (source.Scheme is "https" or "http")
            return new UriBuilder(source) { Query = "", Fragment = "", UserName = "", Password = "" }.Uri.AbsoluteUri;
        return source.OriginalString;
    }

    public async Task<object> InvokeAsync(string tool, JsonElement args, ProjectSnapshot context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var limit = Math.Clamp(args.Number("limit", 30), 1, 100);
        var offset = Math.Max(0, args.Number("offset", 0));
        var query = args.Text("query");
        switch (tool)
        {
            case "gis_project_context":
                var refreshed = await SnapshotAsync(new AgentSettings
                {
                    ResearchRoot = context.researchRoot, Geodatabases = context.geodatabases
                }, context.attachments);
                if (!string.Equals(refreshed.projectFile, context.projectFile, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("当前工程已切换。请在新工程中重新发送任务。");
                return refreshed;
            case "gis_list_research_files":
                return await Task.Run(() => FindFiles(context.researchRoot, query, limit, token), token);
            case "gis_list_geodatabase":
                return await QueuedTask.Run(() => ReadDatabase(Required(args, "path"), query, offset, limit, token));
            case "gis_describe_dataset":
                return await QueuedTask.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    CheckProject(context);
                    return DatasetMetadata.Describe(Required(args, "path"), context);
                });
            case "gis_find_tools":
                return SystemToolCatalog.Search(query, offset, limit);
            case "gis_describe_tool":
                return SystemToolCatalog.Describe(Required(args, "tool"));
            case "gis_run_tool":
            case "gis_add_to_map":
                await execution.WaitAsync(token);
                try
                {
                    return tool == "gis_run_tool"
                        ? await RunAsync(args, context, token)
                        : await QueuedTask.Run(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            return AddToMap(args, context);
                        });
                }
                finally { execution.Release(); }
            default:
                throw new InvalidOperationException("未知 ArcGIS Pro 宿主工具 " + tool);
        }
    }

    private static object FindFiles(string root, string query, int limit, CancellationToken token)
    {
        if (root.Length == 0 || !Directory.Exists(root))
            throw new DirectoryNotFoundException("请先关联可访问的科研目录。");
        var entries = new List<object>();
        var directories = new Queue<string>();
        directories.Enqueue(root);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        var inspected = 0;
        const int scanLimit = 20000;
        while (directories.Count > 0 && inspected < scanLimit && entries.Count < limit)
        {
            token.ThrowIfCancellationRequested();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directories.Dequeue(), "*", options))
            {
                token.ThrowIfCancellationRequested();
                if (++inspected > scanLimit) break;
                var relative = Path.GetRelativePath(root, entry);
                var geodatabase = entry.EndsWith(".gdb", StringComparison.OrdinalIgnoreCase);
                if (Directory.Exists(entry) && !geodatabase)
                {
                    directories.Enqueue(entry);
                    continue;
                }
                if (!relative.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                entries.Add(new { path = entry, relativePath = relative, extension = Path.GetExtension(entry) });
                if (entries.Count == limit) break;
            }
        }
        return new { root, files = entries, scannedEntries = inspected, limited = entries.Count == limit || inspected >= scanLimit };
    }

    private static object ReadDatabase(string path, string query, int offset, int limit, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        using var database = DatasetMetadata.OpenDatabase(path);
        var rows = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        void Add(Definition definition, string container)
        {
            token.ThrowIfCancellationRequested();
            var name = definition.GetName();
            if (!name.Contains(query, StringComparison.OrdinalIgnoreCase) && !container.Contains(query, StringComparison.OrdinalIgnoreCase)) return;
            var spatial = definition switch
            {
                FeatureClassDefinition feature => feature.GetSpatialReference(),
                FeatureDatasetDefinition feature => feature.GetSpatialReference(),
                RasterDatasetDefinition raster => raster.GetSpatialReference(),
                _ => null
            };
            rows[name] = new { name, type = definition.GetType().Name.Replace("Definition", ""),
                source = container.Length == 0 ? Path.Combine(path, name) : Path.Combine(path, container, name),
                spatialReference = ReadSpatialReference(spatial) };
        }
        void Read(IEnumerable<Definition> definitions, string container = "")
        {
            var all = definitions.ToArray();
            try { foreach (var definition in all) Add(definition, container); }
            finally { foreach (var definition in all) definition.Dispose(); }
        }

        Read(database.GetDefinitions<TableDefinition>());
        Read(database.GetDefinitions<FeatureClassDefinition>());
        // Mobile geodatabases do not support raster datasets.
        if (!path.EndsWith(".geodatabase", StringComparison.OrdinalIgnoreCase))
            Read(database.GetDefinitions<RasterDatasetDefinition>());
        var featureDatasets = database.GetDefinitions<FeatureDatasetDefinition>();
        try
        {
            foreach (var definition in featureDatasets)
            {
                Add(definition, "");
                using var dataset = database.OpenDataset<FeatureDataset>(definition.GetName());
                Read(dataset.GetDefinitions<FeatureClassDefinition>(), definition.GetName());
            }
        }
        finally { foreach (var definition in featureDatasets) definition.Dispose(); }
        return new { path, total = rows.Count, offset, datasets = rows.OrderBy(pair => pair.Key).Skip(offset).Take(limit).Select(pair => pair.Value).ToArray() };
    }

    private async Task<object> RunAsync(JsonElement args, ProjectSnapshot context, CancellationToken token)
    {
        var description = SystemToolCatalog.Describe(Required(args, "tool"));
        var tool = description.Text("tool");
        var values = args.Field("values");
        if (values.ValueKind != JsonValueKind.Array) throw new ArgumentException("values 必须是按工具顺序排列的数组。");
        var inputs = values.EnumerateArray().ToArray();
        var parameters = description.Field("parameters").EnumerateArray().ToArray();
        if (inputs.Length > parameters.Length) throw new ArgumentException("参数数量超出工具定义。");
        if (parameters.Where((parameter, index) => index >= inputs.Length || inputs[index].ValueKind == JsonValueKind.Null)
            .Any(parameter => parameter.Text("type") == "Required" && parameter.Text("defaultValue").Length == 0))
            throw new ArgumentException("缺少工具所需的参数。请重新读取参数定义。");

        var prepared = await QueuedTask.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            CheckProject(context);
            var map = MapView.Active?.Map;
            var resolved = inputs.Select(value => Resolve(value, map)).ToArray();
            return (values: Geoprocessing.MakeValueArray(resolved), mapId: map?.URI);
        });
        var add = args.Field("addOutputsToMap").ValueKind != JsonValueKind.False && prepared.mapId != null;
        var flags = GPExecuteToolFlags.GPThread | GPExecuteToolFlags.AddToHistory | GPExecuteToolFlags.RefreshProjectItems;
        if (add) flags |= GPExecuteToolFlags.AddOutputsToMap;
        var environments = Geoprocessing.MakeEnvironmentArray(overwriteoutput: false);
        token.ThrowIfCancellationRequested();
        var result = await Geoprocessing.ExecuteToolAsync(tool, prepared.values, environments, token, null, flags);
        var messages = result.Messages.Select(message => new { type = message.Type.ToString(), text = message.Text }).ToArray();
        if (result.IsCanceled) throw new OperationCanceledException("地理处理已取消。", token);
        if (result.IsFailed) throw new InvalidOperationException(string.Join("\n", messages.Select(message => message.text)));

        var added = add ? await QueuedTask.Run(() =>
        {
            if (!string.Equals(Project.Current?.URI, context.projectFile, StringComparison.OrdinalIgnoreCase) ||
                MapView.Active?.Map is not { } map || map.URI != prepared.mapId) return Array.Empty<object>();
            var outputs = result.Values.Append(result.ReturnValue).Where(value => !string.IsNullOrWhiteSpace(value))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return map.GetLayersAsFlattenedList()
                .Select(layer => new { id = layer.URI, name = layer.Name, source = SafeSource(layer.GetPath()) })
                .Where(layer => outputs.Contains(layer.source)).Cast<object>().ToArray();
        }) : [];
        return new { tool, returnValue = result.ReturnValue, outputs = result.Values,
            messages, addOutputsToMap = add, outputLayers = added };
    }

    private static object AddToMap(JsonElement args, ProjectSnapshot context)
    {
        CheckProject(context);
        var map = MapView.Active?.Map ?? throw new InvalidOperationException("请打开目标地图后添加结果。");
        var path = Required(args, "path");
        var source = new Uri(Path.GetFullPath(path));
        if (args.Flag("table"))
        {
            var table = map.GetStandaloneTablesAsFlattenedList()
                .FirstOrDefault(item => string.Equals(item.GetPath()?.LocalPath, source.LocalPath, StringComparison.OrdinalIgnoreCase))
                ?? StandaloneTableFactory.Instance.CreateStandaloneTable(source, map);
            return new { id = table.URI, name = table.Name, source = SafeSource(table.GetPath()) };
        }
        var layer = map.GetLayersAsFlattenedList()
            .FirstOrDefault(item => string.Equals(item.GetPath()?.LocalPath, source.LocalPath, StringComparison.OrdinalIgnoreCase))
            ?? LayerFactory.Instance.CreateLayer(source, map);
        return ReadLayer(layer);
    }

    private static void CheckProject(ProjectSnapshot context)
    {
        if (!string.Equals(Project.Current?.URI ?? "", context.projectFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("当前工程已切换。请在新工程中重新发送任务。");
    }

    private static object Resolve(JsonElement value, Map? map) => value.ValueKind switch
    {
        JsonValueKind.Null => "",
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => string.Join(";", value.EnumerateArray().Select(item => item.GetString())),
        JsonValueKind.Object when value.Text("layerId").Length > 0 =>
            (object?)map?.GetLayersAsFlattenedList().FirstOrDefault(layer => layer.URI == value.Text("layerId"))
            ?? map?.GetStandaloneTablesAsFlattenedList().FirstOrDefault(table => table.URI == value.Text("layerId"))
            ?? throw new ArgumentException("当前地图没有该图层或表。请重新读取工程上下文。"),
        JsonValueKind.Object when value.Number("wkid", 0) > 0 => SpatialReferenceBuilder.CreateSpatialReference(value.Number("wkid", 0)),
        _ => throw new ArgumentException("地理处理参数格式无效。")
    };

    private static string Required(JsonElement args, string key)
    {
        var value = args.Text(key);
        return string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("缺少参数 " + key) : value;
    }
}
