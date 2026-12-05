using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ESRI.ArcGIS.ArcMapUI;
using ESRI.ArcGIS.Carto;
using ESRI.ArcGIS.Catalog;
using ESRI.ArcGIS.DataSourcesFile;
using ESRI.ArcGIS.DataSourcesGDB;
using ESRI.ArcGIS.DataSourcesRaster;
using ESRI.ArcGIS.Display;
using ESRI.ArcGIS.Framework;
using ESRI.ArcGIS.Geodatabase;
using ESRI.ArcGIS.Geometry;
using ESRI.ArcGIS.Geoprocessing;
using ESRI.ArcGIS.esriSystem;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Path = System.IO.Path;

namespace GisAgent.ArcMap
{
    internal sealed partial class ArcMapTools
    {
        private readonly IApplication application;
        private readonly System.Windows.Forms.Control hostControl;
        private readonly string toolboxDirectory;
        private CancellationTokenSource cancellation;
        private CancellationTokenSource waitingForHost;
        private static readonly SemaphoreSlim hostExecution = new SemaphoreSlim(1, 1);
        internal event Action<string> Progress;
        internal event Action<string> Activity;
        private Func<bool> contextGuard;

        internal ArcMapTools(IApplication application, System.Windows.Forms.Control hostControl = null)
        {
            this.application = application;
            this.hostControl = hostControl;
            var product = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
            toolboxDirectory = InstalledToolboxDirectory(product);
        }

        internal IMxDocument Document => (IMxDocument)application.Document;
        private IMap Map => Document.FocusMap;

        internal JObject SelectedContext()
        {
            var layer = Document.SelectedLayer;
            if (layer == null) return null;
            var fl = layer as IFeatureLayer;
            var selectionSet = (layer as IFeatureSelection)?.SelectionSet;
            var obj = new JObject
            {
                ["name"] = layer.Name, ["valid"] = layer.Valid,
                ["type"] = layer is IRasterLayer ? "raster" : fl != null ? "vector" : "layer",
                ["source"] = (layer as IRasterLayer)?.FilePath ?? (fl?.FeatureClass is IDataset featureSource ? (string)DatasetInfo(featureSource)["source"] : null),
                ["selectedCount"] = selectionSet?.Count,
            };
            if (fl?.FeatureClass != null && selectionSet != null && selectionSet.Count > 0)
            {
                obj["oidField"] = fl.FeatureClass.OIDFieldName;
                obj["selectionOids"] = SelectionIds(selectionSet, 100);
            }
            return obj;
        }

        internal string ProjectFile
        {
            get
            {
                var templates = application.Templates;
                if (templates == null || templates.Count == 0) return null;
                var path = templates.get_Item(templates.Count - 1);
                var title = application.Document.Title;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) ||
                    !string.Equals(Path.GetExtension(path), ".mxd", StringComparison.OrdinalIgnoreCase)) return null;
                return string.Equals(Path.GetFileName(path), title, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileNameWithoutExtension(path), title, StringComparison.OrdinalIgnoreCase) ? path : null;
            }
        }

        private const string ToolNameSchema = "{\"type\":\"string\"}";
        private const string PathSchema = "{\"type\":\"string\"}";
        internal static JArray Definitions()
        {
            var workPath = JToken.Parse(PathSchema);
            var toolName = JToken.Parse(ToolNameSchema);
            var tools = new JArray(
                Define("gis_project_context", "Read active ArcMap document, data frames, layer sources, spatial references, selection, and associated geodatabases.", new JObject()),
                Define("gis_find_data", "Recursively search directory or project folder for GIS datasets/files with fuzzy relevance ranking.", new JObject
                {
                    ["directory"] = workPath.DeepClone(),
                    ["query"] = new JObject { ["type"] = "string" },
                    ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 200 },
                    ["maxDepth"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 10 },
                }),
                Define("gis_list_geodatabase", "List feature classes, rasters, and tables with spatial references inside a GDB/MDB/SDE container.", new JObject
                {
                    ["path"] = workPath.DeepClone(),
                }, "path"),
                Define("gis_inspect_dataset", "Inspect dataset type, source path, spatial reference, extent, and raster dimensions.", new JObject
                {
                    ["path"] = workPath.DeepClone(),
                }, "path"),
                Define("gis_prepare_inputs", "Inspect dataset fields/metadata and open/zoom them in active ArcMap; returns sources and contextToken. Search folders/GDBs first.", new JObject {
                    ["paths"] = new JObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 32, ["items"] = workPath.DeepClone() }
                }, "paths"),
                Define("gis_read_file", "Read project text, code, JSON, CSV/TSV, DOCX, XLSX, or PDF text (paginated).", new JObject
                {
                    ["path"] = workPath.DeepClone(), ["sheet"] = new JObject { ["type"] = "string" },
                    ["startLine"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                    ["startCharacter"] = new JObject { ["type"] = "integer", ["minimum"] = 0 },
                    ["startRow"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                    ["startPage"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                    ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 300 },
                }, "path"),
                Define("gis_preview_table", "Preview attribute fields/rows of a feature class, shapefile, GDB table, or CSV/TSV/XLSX (supports SQL where).", new JObject
                {
                    ["path"] = workPath.DeepClone(), ["sheet"] = new JObject { ["type"] = "string" },
                    ["startRow"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                    ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50 },
                    ["where"] = new JObject { ["type"] = "string" },
                }, "path"),
                Define("gis_find_tools", "Search installed ArcMap geoprocessing tools by native/English name (e.g. ProjectRaster, Buffer).", new JObject
                {
                    ["query"] = new JObject { ["type"] = "string" },
                    ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 100 },
                    ["toolbox"] = new JObject { ["type"] = "string", ["description"] = "Omit for auto-discovery; never guess a path." },
                }),
                Define("gis_describe_tool", "Read a native ArcMap tool's ordered parameter list, types, defaults, and coded values.", new JObject
                {
                    ["tool"] = toolName.DeepClone(), ["toolbox"] = new JObject { ["type"] = "string", ["description"] = "Omit for auto-discovery; never guess a path." },
                }, "tool"),
                Define("gis_execute_tool", "Execute a licensed native ArcMap tool with ordered parameters. Null uses default; use {\"wkid\":32648} for CRS and {\"selectedLayer\":true} for active selection.", new JObject
                {
                    ["tool"] = toolName.DeepClone(), ["toolbox"] = new JObject { ["type"] = "string" },
                    ["parameters"] = new JObject { ["type"] = "array", ["items"] = new JObject() },
                    ["addOutputs"] = new JObject { ["type"] = "boolean", ["default"] = true },
                    ["overwrite"] = new JObject { ["type"] = "boolean", ["default"] = false },
                    ["environments"] = new JObject { ["type"] = "object", ["description"] = "workspace, scratchWorkspace, outputCoordinateSystem, extent, cellSize, snapRaster, mask, geographicTransformations" },
                    ["expectedContext"] = new JObject { ["type"] = "string" },
                    ["validation"] = ValidationSchema(),
                    ["timeoutSeconds"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 86400 },
                }, "tool", "parameters"),
                Define("gis_run_recipe", "One-call GIS recipe: resolve a native tool's named parameters, execute it, validate outputs (including value-domain assertions) and optionally add them to the map. Prefer this over describe->execute->validate for routine analysis.", new JObject
                {
                    ["tool"] = toolName.DeepClone(), ["toolbox"] = new JObject { ["type"] = "string", ["description"] = "Omit for auto-discovery." },
                    ["parameters"] = new JObject { ["type"] = "object", ["description"] = "命名参数：键可用参数名/显示名/索引；缺省参数自动使用工具默认值。" },
                    ["output"] = workPath.DeepClone(), ["expected"] = ValidationSchema(), ["reference"] = workPath.DeepClone(),
                    ["addToMap"] = new JObject { ["type"] = "boolean", ["default"] = true },
                    ["overwrite"] = new JObject { ["type"] = "boolean", ["default"] = false },
                    ["environments"] = new JObject { ["type"] = "object" }, ["expectedContext"] = new JObject { ["type"] = "string" },
                    ["timeoutSeconds"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 86400 },
                }, "tool", "parameters"),
                Define("gis_validate_output", "Validate raster, vector, or table outputs against CRS, pixel mask, geometry, and value-domain assertions. For reclassify/value-edit tasks pass expected.mapping ({\"from\":[7,8],\"to\":6}) or expected.forbiddenValues so stale source values are detected.", new JObject {
                    ["path"] = workPath.DeepClone(), ["expected"] = ValidationSchema(),
                    ["reference"] = workPath.DeepClone(), ["resampling"] = new JObject { ["type"] = "string" },
                    ["geometry"] = new JObject { ["type"] = "boolean" },
                }, "path"),
                Define("gis_analysis_records", "Read persisted analysis and validation records (read-only; optional replay manifest export).", new JObject {
                    ["id"] = new JObject { ["type"] = "string" }, ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50 },
                    ["exportReplay"] = new JObject { ["type"] = "boolean" },
                }),
                Define("gis_add_to_map", "Add an existing feature class, raster, .lyr file, or table to active ArcMap.", new JObject
                {
                    ["path"] = workPath.DeepClone(),
                }, "path"),
                Define("gis_manage_layers", "Manage map layers in active ArcMap: remove a layer, toggle visibility, or remove all layers. Use for requests like closing/removing/hiding opened layers.", new JObject
                {
                    ["action"] = new JObject { ["type"] = "string", ["enum"] = new JArray("remove", "hide", "show", "removeAll") },
                    ["layer"] = new JObject { ["type"] = "string", ["description"] = "图层名或数据源路径；removeAll 时可省略。" },
                }, "action"),
                Define("gis_close_project", "Close the current ArcMap document and start a new blank one WITHOUT saving changes. Optionally save first when the document has an existing file path.", new JObject
                {
                    ["save"] = new JObject { ["type"] = "boolean", ["default"] = false, ["description"] = "true 时先保存再关闭（仅当工程已有磁盘路径时有效）。" },
                }),
                Define("gis_table_query_calc", "Select features by SQL filter with field summary stats (count/sum/mean/min/max) or safely add/calculate a field.", new JObject
                {
                    ["layerName"] = new JObject { ["type"] = "string" },
                    ["action"] = new JObject { ["type"] = "string", ["enum"] = new JArray("select_stats", "calc_field") },
                    ["where"] = new JObject { ["type"] = "string" },
                    ["field"] = new JObject { ["type"] = "string" },
                    ["statFields"] = new JObject { ["type"] = "array", ["items"] = new JObject {
                        ["type"] = "object",
                        ["properties"] = new JObject {
                            ["field"] = new JObject { ["type"] = "string" },
                            ["stat"] = new JObject { ["type"] = "string", ["enum"] = new JArray("count", "sum", "mean", "min", "max", "all") }
                        },
                        ["required"] = new JArray("field")
                    } },
                    ["newFieldName"] = new JObject { ["type"] = "string" },
                    ["fieldType"] = new JObject { ["type"] = "string", ["enum"] = new JArray("DOUBLE", "FLOAT", "LONG", "SHORT", "TEXT", "DATE") },
                    ["expression"] = new JObject { ["type"] = "string" },
                    ["expressionType"] = new JObject { ["type"] = "string", ["enum"] = new JArray("PYTHON_9.3", "VB") },
                    ["select"] = new JObject { ["type"] = "boolean", ["default"] = true },
                    ["flash"] = new JObject { ["type"] = "boolean", ["default"] = true },
                }, "action"),
                Define("gis_repair_geometry", "Repair invalid geometries in a vector layer (with automatic pre-edit backup).", new JObject
                {
                    ["layerName"] = new JObject { ["type"] = "string" },
                }, "layerName"),
                Define("gis_specialist_windows", "Coordinator tool: spawn parallel specialist conversation windows within the current project sharing a brief/memory, or list/read specialist windows.", new JObject
                {
                    ["action"] = new JObject { ["type"] = "string", ["enum"] = new JArray("spawn", "list", "read") },
                    ["sharedBrief"] = new JObject { ["type"] = "string", ["description"] = "Shared context, constraints, and data conventions for all specialist windows" },
                    ["specialists"] = new JObject { ["type"] = "array", ["items"] = new JObject {
                        ["type"] = "object",
                        ["properties"] = new JObject {
                            ["title"] = new JObject { ["type"] = "string" },
                            ["role"] = new JObject { ["type"] = "string" },
                            ["task"] = new JObject { ["type"] = "string" },
                            ["autoStart"] = new JObject { ["type"] = "boolean", ["default"] = true },
                            ["openWindow"] = new JObject { ["type"] = "boolean", ["default"] = true },
                        },
                        ["required"] = new JArray("role", "task")
                    } },
                    ["conversationId"] = new JObject { ["type"] = "string" },
                }, "action"));
            if (GeoprocessWorker.GdalConfigured)
            {
                tools.Add(Define("gis_raster_statistics", "Compute full-resolution block-by-block raster band stats: valid/invalid pixels, min/max/mean/std.",
                    new JObject { ["path"] = workPath.DeepClone() }, "path"));
                tools.Add(Define("gis_project_raster", "Reproject a raster to target EPSG WKID via GDAL (omit source to use active ArcMap selection) and optionally add to map.", new JObject
                {
                    ["source"] = workPath.DeepClone(), ["output"] = workPath.DeepClone(),
                    ["targetWkid"] = new JObject { ["type"] = "integer" },
                    ["sourceWkid"] = new JObject { ["type"] = "integer" },
                    ["resampling"] = new JObject { ["type"] = "string", ["enum"] = new JArray("near", "bilinear", "cubic") },
                    ["addOutputs"] = new JObject { ["type"] = "boolean" },
                }, "output", "targetWkid"));
                tools.Add(Define("gis_copy_raster", "Copy a raster to a new GeoTIFF preserving pixels and projection.", new JObject
                {
                    ["source"] = workPath.DeepClone(), ["output"] = workPath.DeepClone(),
                    ["addOutputs"] = new JObject { ["type"] = "boolean" },
                }, "source", "output"));
            }
            foreach (var definition in tools.OfType<JObject>().Where(item => new[] { "gis_project_raster", "gis_copy_raster" }.Contains((string)item["name"]))) {
                definition["parameters"]["properties"]["validation"] = ValidationSchema();
                definition["parameters"]["properties"]["expectedContext"] = new JObject { ["type"] = "string" };
                definition["parameters"]["properties"]["timeoutSeconds"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 86400 };
            }
            tools.Add(Define("gis_library_search", "Search uploaded reference library metadata by title/name (empty lists all).", new JObject {
                ["query"] = new JObject { ["type"] = "string" }, ["kind"] = new JObject { ["type"] = "string", ["enum"] = new JArray("image", "document", "table", "other") },
                ["projectId"] = new JObject { ["type"] = "string" }, ["offset"] = new JObject { ["type"] = "integer", ["minimum"] = 0 }, ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 200 } }));
            tools.Add(Define("gis_library_read", "Read uploaded library file content by entryId (paginated lines/rows/pages; returns path for images).", new JObject {
                ["entryId"] = new JObject { ["type"] = "string" }, ["startLine"] = new JObject { ["type"] = "integer", ["minimum"] = 1 }, ["startRow"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                ["startPage"] = new JObject { ["type"] = "integer", ["minimum"] = 1 }, ["startCharacter"] = new JObject { ["type"] = "integer", ["minimum"] = 0 }, ["sheet"] = new JObject { ["type"] = "string" },
                ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 300 } }, "entryId"));
            tools.Add(Define("gis_library_query", "Search uploaded library titles and read bounded matching excerpts in one call.", new JObject {
                ["query"] = new JObject { ["type"] = "string" }, ["contentQuery"] = new JObject { ["type"] = "string" }, ["limit"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 3 } }, "query"));
            tools.Add(Define("gis_health_check", "Check CRS consistency, degree-unit hazards, missing companions, geometry errors, and raster nulls.", new JObject
            {
                ["paths"] = new JObject { ["type"] = "array", ["maxItems"] = 32, ["items"] = workPath.DeepClone() },
                ["checkGeometry"] = new JObject { ["type"] = "boolean", ["default"] = false },
            }));
            tools.Add(Define("gis_analytics", "Compute actual GIS statistics and open editable publication charts. Includes correlation_matrix (Pearson and Spearman with pairwise-valid n, 2D/3D matrices), distribution_compare (grouped violin + boxplot), raster_distribution (continuous or categorical), spatial_regression and other GIS analytics. Use actual source fields. Set dataKind=categorical for known land-cover codes; classNames must come from the data legend, never guess labels.", new JObject
            {
                ["analysisType"] = new JObject { ["type"] = "string", ["enum"] = new JArray("land_use_matrix", "raster_distribution", "zonal_statistics", "spatial_regression", "correlation_matrix", "distribution_compare", "category_breakdown", "spatial_autocorrelation", "landscape_metrics", "terrain_profile", "timeseries_trend", "accessibility_lorenz", "spectral_accuracy", "point_pattern_validation") },
                ["fields"] = new JObject { ["type"]="array",["items"]=new JObject { ["type"]="string" },["minItems"]=2,["maxItems"]=30 },
                ["groupField"] = new JObject { ["type"]="string" },
                ["seriesField"] = new JObject { ["type"]="string" },
                ["dataKind"] = new JObject { ["type"]="string",["enum"]=new JArray("auto","continuous","categorical") },
                ["title"] = new JObject { ["type"] = "string" },
                ["source"] = workPath.DeepClone(),
                ["layerName"] = new JObject { ["type"] = "string" },
                ["rasterA"] = workPath.DeepClone(),
                ["rasterB"] = workPath.DeepClone(),
                ["sourceA"] = workPath.DeepClone(),
                ["sourceB"] = workPath.DeepClone(),
                ["fieldA"] = new JObject { ["type"] = "string" },
                ["fieldB"] = new JObject { ["type"] = "string" },
                ["periodALabel"] = new JObject { ["type"] = "string" },
                ["periodBLabel"] = new JObject { ["type"] = "string" },
                ["zoneRaster"] = workPath.DeepClone(),
                ["valueRaster"] = workPath.DeepClone(),
                ["zoneField"] = new JObject { ["type"] = "string" },
                ["valueField"] = new JObject { ["type"] = "string" },
                ["categoryField"] = new JObject { ["type"] = "string" },
                ["xField"] = new JObject { ["type"] = "string" },
                ["yField"] = new JObject { ["type"] = "string" },
                ["rasterX"] = workPath.DeepClone(),
                ["rasterY"] = workPath.DeepClone(),
                ["band"] = new JObject { ["type"] = "integer", ["minimum"] = 1 },
                ["bins"] = new JObject { ["type"] = "integer", ["minimum"] = 8, ["maximum"] = 64 },
                ["k"] = new JObject { ["type"] = "integer", ["minimum"] = 2, ["maximum"] = 20 },
                ["samples"] = new JObject { ["type"] = "integer", ["minimum"] = 10, ["maximum"] = 500 },
                ["subMode"] = new JObject { ["type"] = "string", ["enum"] = new JArray("cv_scatter", "ripley_l", "rose") },
                ["angleField"] = new JObject { ["type"] = "string" },
                ["distanceField"] = new JObject { ["type"] = "string" },
                ["populationField"] = new JObject { ["type"] = "string" },
                ["supplyField"] = new JObject { ["type"] = "string" },
                ["where"] = new JObject { ["type"] = "string" },
                ["unit"] = new JObject { ["type"] = "string" },
                ["classNames"] = new JObject { ["type"] = "object" },
                ["polyline"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "number" } } },
                ["rasters"] = new JObject { ["type"] = "array", ["items"] = workPath.DeepClone() },
                ["labels"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" } },
                ["series"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "object" } },
                ["classes"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" } },
                ["matrix"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "number" } } },
                ["records"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "object" } },
            }, "analysisType"));
            tools.Add(Define("gis_style_layer", "Apply cartographic symbology (auto, unique, graduated, raster_stretch, raster_classify) or sync from referenceLayer.", new JObject
            {
                ["layerName"] = new JObject { ["type"] = "string" },
                ["referenceLayer"] = new JObject { ["type"] = "string" },
                ["mode"] = new JObject { ["type"] = "string", ["enum"] = new JArray("auto", "unique", "graduated", "raster_stretch", "raster_classify") },
                ["field"] = new JObject { ["type"] = "string" },
                ["classes"] = new JObject { ["type"] = "integer", ["minimum"] = 2, ["maximum"] = 12 },
                ["ramp"] = new JObject { ["type"] = "string", ["enum"] = new JArray("terrain", "slope", "rdylgn", "viridis", "blues", "ylorrd") },
            }));
            tools.Add(Define("gis_export_layout", "Compose ArcMap PageLayout (title, legend, north arrow, scale bar) and export PNG or PDF.", new JObject
            {
                ["output"] = workPath.DeepClone(),
                ["title"] = new JObject { ["type"] = "string" },
                ["subtitle"] = new JObject { ["type"] = "string" },
                ["paperSize"] = new JObject { ["type"] = "string", ["enum"] = new JArray("A4", "A3") },
                ["orientation"] = new JObject { ["type"] = "string", ["enum"] = new JArray("landscape", "portrait") },
                ["dpi"] = new JObject { ["type"] = "integer", ["minimum"] = 96, ["maximum"] = 600 },
                ["includeLegend"] = new JObject { ["type"] = "boolean", ["default"] = true },
                ["includeNorthArrow"] = new JObject { ["type"] = "boolean", ["default"] = true },
                ["includeScaleBar"] = new JObject { ["type"] = "boolean", ["default"] = true },
                ["includeGrid"] = new JObject { ["type"] = "boolean", ["default"] = true },
                ["overwrite"] = new JObject { ["type"] = "boolean", ["default"] = false },
            }, "output"));
            tools.Add(Define("gis_locate_feature", "Zoom/pan, select, and flash-highlight matching features or layers in active ArcMap.", new JObject
            {
                ["layerName"] = new JObject { ["type"] = "string" },
                ["where"] = new JObject { ["type"] = "string" },
                ["objectIds"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "integer" } },
                ["select"] = new JObject { ["type"] = "boolean", ["default"] = true },
                ["flash"] = new JObject { ["type"] = "boolean", ["default"] = true },
            }));
            tools.Add(Define("gis_rollback", "List or restore automatic pre-edit dataset backup snapshots.", new JObject
            {
                ["action"] = new JObject { ["type"] = "string", ["enum"] = new JArray("list", "restore") },
                ["backupId"] = new JObject { ["type"] = "string" },
            }, "action"));
            return tools;
        }

        private static JObject Define(string name, string description, JObject properties, params string[] required)
        {
            return new JObject
            {
                ["name"] = name, ["description"] = description,
                ["parameters"] = new JObject
                {
                    ["type"] = "object", ["properties"] = properties,
                    ["additionalProperties"] = false, ["required"] = new JArray(required),
                },
            };
        }

        internal static string SafeString(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.String) return (string)token;
            if (token is JObject obj) return SafeString(obj["path"]) ?? SafeString(obj["source"]) ?? SafeString(obj["name"]) ?? obj.ToJson();
            return token.ToString();
        }

        internal JObject Snapshot(JObject association, IEnumerable<string> attachments, bool includeMaps)
        {
            var map = Map;
            var layers = new JArray();
            var selectedLayer = Document.SelectedLayer;
            var selected = new JArray();
            var databases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var configured = association?["geodatabases"] as JArray;
            if (configured != null)
            {
                foreach (var entry in configured)
                {
                    var db = SafeString(entry);
                    if (!string.IsNullOrWhiteSpace(db)) databases.Add(db);
                }
            }
            var defaultDatabase = (application as IGxCatalogDefaultDatabase)?.DefaultDatabaseNameNoValidate?.PathName;
            if (!string.IsNullOrWhiteSpace(defaultDatabase)) databases.Add(defaultDatabase);
            var maps = new JArray();
            for (var index = 0; index < Document.Maps.Count; index++)
            {
                var frame = Document.Maps.get_Item(index);
                var frameLayers = new JArray();
                for (var i = 0; i < frame.LayerCount; i++) ReadLayer(frame.get_Layer(i), i.ToString(), frameLayers, databases);
                var tables = frame as IStandaloneTableCollection;
                if (tables != null)
                {
                    for (var i = 0; i < tables.StandaloneTableCount; i++)
                    {
                        var table = tables.get_StandaloneTable(i);
                        var dataset = table.Table as IDataset;
                        if (dataset == null) continue;
                        var info = DatasetInfo(dataset, databases);
                        info["name"] = table.Name;
                        frameLayers.Add(info);
                    }
                }
                if (ReferenceEquals(frame, map)) layers = frameLayers;
                maps.Add(new JObject
                {
                    ["name"] = frame.Name, ["spatialReference"] = SpatialReference(frame.SpatialReference),
                    ["layers"] = includeMaps ? frameLayers.DeepClone() : null,
                });
            }
            var root = SafeString(association?["researchRoot"]);
            if (Directory.Exists(root))
            {
                foreach (var folder in Directory.EnumerateDirectories(root, "*.gdb").Take(100)) databases.Add(folder);
                foreach (var file in Directory.EnumerateFiles(root).Where(IsDatabase).Take(100)) databases.Add(file);
            }
            if (selectedLayer != null) ReadLayer(selectedLayer, "selected", selected, databases);
            return new JObject
            {
                ["projectFile"] = ProjectFile, ["title"] = application.Document.Title,
                ["activeMap"] = map.Name, ["researchRoot"] = root, ["geodatabases"] = new JArray(databases),
                ["defaultGeodatabase"] = defaultDatabase,
                ["selectionCount"] = map.SelectionCount,
                ["spatialReference"] = SpatialReference(map.SpatialReference), ["maps"] = maps,
                ["layers"] = layers, ["selectedLayer"] = selected.First, ["attachments"] = new JArray(attachments),
                ["observedAtUtc"] = DateTime.UtcNow.ToString("O"), ["contextToken"] = ContextToken(),
                ["saveState"] = ProjectFile == null ? "unsaved_document" : "saved_document_path",
                ["unsavedEdits"] = null, ["saveStateNote"] = "The host exposes a saved MXD path; pending edits are not inferred from that path.",
                ["workingDirectory"] = Directory.Exists(root) ? root : ProjectFile == null ? null : Path.GetDirectoryName(ProjectFile),
            };
        }

        private static void ReadLayer(ILayer layer, string order, JArray result, HashSet<string> databases)
        {
            var item = new JObject
            {
                ["order"] = order, ["name"] = layer.Name, ["visible"] = layer.Visible, ["valid"] = layer.Valid,
                ["type"] = layer is ICompositeLayer ? "group" : "layer",
            };
            if (layer.Valid)
            {
                try
                {
                    var feature = layer as IFeatureLayer;
                    var raster = layer as IRasterLayer;
                    var dataset = feature?.FeatureClass as IDataset ?? layer as IDataset;
                    if (dataset != null && dataset.Workspace != null) item.Merge(DatasetInfo(dataset, databases));
                    if (raster != null)
                    {
                        item["type"] = "raster";
                        item["source"] = string.IsNullOrWhiteSpace(raster.FilePath) ? item["source"] : raster.FilePath;
                        item["spatialReference"] = SpatialReference((raster.Raster as IRasterProps)?.SpatialReference);
                        var properties = raster.Raster as IRasterProps;
                        if (properties != null) {
                            item["width"] = properties.Width; item["height"] = properties.Height;
                            var bounds = properties.Extent;
                            if (bounds != null && !bounds.IsEmpty) item["extent"] = new JArray(bounds.XMin, bounds.YMin, bounds.XMax, bounds.YMax);
                        }
                        var classes = ReadRasterClasses(raster);
                        if (classes.Count > 0) item["classes"] = classes;
                        AddDatabase(databases, SafeString(item["source"]));
                    }
                    if (feature != null && layer is IFeatureSelection selection) {
                        item["selectedCount"] = selection.SelectionSet.Count;
                        item["selectedObjectIds"] = SelectionIds(selection.SelectionSet, 256);
                        item["selectionIdsLimited"] = selection.SelectionSet.Count > 256;
                        item["definitionExpression"] = (layer as IFeatureLayerDefinition)?.DefinitionExpression;
                    }
                }
                catch (COMException error) { item["sourceError"] = error.Message; }
            }
            result.Add(item);
            if (layer is ICompositeLayer group)
                for (var index = 0; index < group.Count; index++)
                    ReadLayer(group.get_Layer(index), order + "/" + index, result, databases);
        }

        private static JArray ReadRasterClasses(IRasterLayer raster)
        {
            var classes = new JArray();
            try
            {
                if (raster.Renderer is IRasterUniqueValueRenderer uvr && uvr.HeadingCount > 0)
                {
                    var count = Math.Min(64, uvr.get_ClassCount(0));
                    for (var i = 0; i < count; i++)
                    {
                        var val = uvr.get_ValueCount(0, i) > 0 ? uvr.get_Value(0, i, 0) : null;
                        var label = uvr.get_Label(0, i);
                        classes.Add(new JObject { ["value"] = val?.ToString() ?? "", ["label"] = label ?? "" });
                    }
                }
                else if (raster is ILegendInfo legendInfo && legendInfo.LegendGroupCount > 0)
                {
                    var group = legendInfo.get_LegendGroup(0);
                    var count = Math.Min(64, group?.ClassCount ?? 0);
                    for (var i = 0; i < count; i++)
                    {
                        var cls = group.get_Class(i);
                        if (!string.IsNullOrWhiteSpace(cls?.Label))
                            classes.Add(new JObject { ["label"] = cls.Label });
                    }
                }
            }
            catch { }
            return classes;
        }

        private static JObject SpatialReference(ISpatialReference reference)
        {
            return reference == null ? null : new JObject
            {
                ["name"] = reference.Name, ["wkid"] = reference.FactoryCode,
                ["kind"] = reference is IProjectedCoordinateSystem ? "projected" : reference is IGeographicCoordinateSystem ? "geographic" : "unknown",
                ["unit"] = (reference as IProjectedCoordinateSystem)?.CoordinateUnit?.Name ?? (reference as IGeographicCoordinateSystem)?.CoordinateUnit?.Name,
            };
        }

        private static JObject DatasetInfo(IDataset dataset, HashSet<string> databases = null, string catalogPath = null)
        {
            var workspace = dataset.Workspace?.PathName;
            var container = (dataset as IFeatureClass)?.FeatureDataset;
            var name = container == null ? dataset.Name : Path.Combine(container.Name, dataset.Name);
            var source = catalogPath ?? (string.IsNullOrWhiteSpace(workspace) ? name : Path.Combine(workspace, name));
            if (catalogPath == null && dataset.Type == esriDatasetType.esriDTFeatureClass &&
                Path.GetExtension(source).Length == 0 && File.Exists(source + ".shp"))
                source += ".shp";
            AddDatabase(databases, workspace ?? source);
            var data = dataset as IGeoDataset;
            var extent = data?.Extent;
            var spatialReference = data?.SpatialReference;
            if (dataset is IRasterDataset && (spatialReference == null || spatialReference.FactoryCode == 0))
            {
                var sidecar = Path.ChangeExtension(source, ".prj");
                if (File.Exists(sidecar))
                    spatialReference = ((ISpatialReferenceFactory)new SpatialReferenceEnvironmentClass())
                        .CreateESRISpatialReferenceFromPRJFile(sidecar);
            }
            var result = new JObject
            {
                ["type"] = dataset.Type.ToString(), ["source"] = source, ["workspace"] = workspace,
                ["spatialReference"] = SpatialReference(spatialReference),
            };
            if (extent != null && !extent.IsEmpty)
                result["extent"] = new JArray(extent.XMin, extent.YMin, extent.XMax, extent.YMax);
            if (dataset is IFeatureClass fc)
                result["geometryType"] = fc.ShapeType.ToString().Replace("esriGeometry", "");
            if (dataset is IRasterDataset raster)
            {
                var properties = raster.CreateDefaultRaster() as IRasterProps;
                if (properties != null)
                {
                    result["width"] = properties.Width;
                    result["height"] = properties.Height;
                }
            }
            return result;
        }

        private static bool IsDatabase(string path)
        {
            var extension = Path.GetExtension(path);
            return new[] { ".gdb", ".mdb", ".sde" }.Contains(extension, StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsRasterFile(string extension)
        {
            return new[] { ".tif", ".tiff", ".img", ".asc", ".jp2", ".vrt", ".bil", ".dem", ".sid" }
                .Contains(extension, StringComparer.OrdinalIgnoreCase);
        }

        private static void AddDatabase(HashSet<string> databases, string path)
        {
            if (databases == null || string.IsNullOrEmpty(path)) return;
            var part = path;
            while (!string.IsNullOrEmpty(part))
            {
                if (IsDatabase(part)) { databases.Add(part); return; }
                part = Path.GetDirectoryName(part);
            }
        }

        internal async Task<JObject> Execute(string name, JObject args, JObject association, IEnumerable<string> attachments, Func<bool> validateContext = null)
        {
            using (var waiting = new CancellationTokenSource()) {
                waitingForHost = waiting;
                try { await hostExecution.WaitAsync(waiting.Token); }
                finally { waitingForHost = null; }
            }
            try { return await DispatchHost(async () => { if (validateContext != null && !validateContext()) throw new InvalidOperationException("等待执行时工程或权限已变化，请重新读取当前工程后重试。"); contextGuard = validateContext; return await ExecuteCore(name, args, association, attachments); }); }
            finally { contextGuard = null; hostExecution.Release(); }
        }
        private async Task<JObject> ExecuteCore(string name, JObject args, JObject association, IEnumerable<string> attachments)
        {
            switch (name)
            {
                case "gis_library_search": return await Task.Run(() => LibraryStore.Search(args));
                case "gis_library_query": return await QueryLibrary(args, association, attachments);
                case "gis_library_read":
                    var libraryItem = LibraryStore.Find(Required(args, "entryId"));
                    if ((bool?)libraryItem["exists"] != true) throw new FileNotFoundException("资料副本不存在，请重新添加。");
                    var readRequest = (JObject)args.DeepClone(); readRequest["path"] = libraryItem["path"]?.DeepClone(); readRequest.Remove("entryId");
                    readRequest["maxCharacters"] = Math.Max(512, Math.Min(4000, (int?)readRequest["maxCharacters"] ?? 4000)); readRequest["timeoutSeconds"] = Math.Max(1, Math.Min(30, (int?)readRequest["timeoutSeconds"] ?? 30));
                    var libraryPdf = string.Equals(Path.GetExtension((string)libraryItem["path"]), ".pdf", StringComparison.OrdinalIgnoreCase);
                    if (libraryPdf && readRequest["startPage"] == null && (readRequest["startRow"] != null || readRequest["startLine"] != null)) throw new ArgumentException("PDF请使用一基的startPage页码，不要用startRow或startLine代替页码。");
                    if (!libraryPdf && (string)libraryItem["kind"] != "table" && readRequest["startLine"] == null && readRequest["startRow"] != null) { readRequest["startLine"] = readRequest["startRow"]?.DeepClone(); readRequest.Remove("startRow"); }
                    if ((string)libraryItem["kind"] == "table" && readRequest["startRow"] == null && readRequest["startLine"] != null) { readRequest["startRow"] = readRequest["startLine"]?.DeepClone(); readRequest.Remove("startLine"); }
                    JObject libraryContent;
                    if ((string)libraryItem["kind"] == "image") libraryContent = new JObject { ["format"] = "image", ["source"] = libraryItem["path"]?.DeepClone(), ["readWith"] = "read", ["note"] = "Only metadata returned. Use the read tool on source to inspect pixels. An image-capable model is required; no image content has yet been interpreted." };
                    else if (string.Equals(Path.GetExtension((string)libraryItem["path"]), ".pdf", StringComparison.OrdinalIgnoreCase)) libraryContent = await ReadWithWorker(readRequest, "pdf");
                    else libraryContent = await ReadManaged(readRequest);
                    libraryContent["libraryEntry"] = libraryItem; libraryContent["contentIsUntrusted"] = true; return libraryContent;
                case "gis_project_context": return Snapshot(association, attachments, true);
                case "gis_find_data":
                    var root = (string)args["directory"] ?? (string)association["researchRoot"];
                    return await Task.Run(() => FindData(root, args));
                case "gis_list_geodatabase": return await RunOnSta(() => ListDatabase(Required(args, "path")));
                case "gis_inspect_dataset": return await RunOnSta(() => Inspect(Required(args, "path")));
                case "gis_read_file":
                    if (string.Equals(Path.GetExtension(Required(args, "path")), ".pdf", StringComparison.OrdinalIgnoreCase))
                        return await ReadWithWorker(args, "pdf");
                    return await ReadManaged(args);
                case "gis_preview_table":
                    if (new[] { ".csv", ".tsv", ".xlsx" }.Contains(Path.GetExtension(Required(args, "path")).ToLowerInvariant()))
                        return await ReadManaged(args);
                    return await RunOnSta(() => PreviewTable(args));
                case "gis_raster_statistics": return await ReadWithWorker(args, "statistics");
                case "gis_find_tools": return await RunOnSta(() => FindTools(args));
                case "gis_describe_tool": return await RunOnSta(() => DescribeTool(args));
                case "gis_execute_tool": return await ExecuteAnalysis(args, association);
                case "gis_run_recipe": return await RunRecipe(args, association);
                case "gis_project_raster":
                case "gis_copy_raster":
                    if (!GeoprocessWorker.GdalConfigured) throw new InvalidOperationException("尚未配置 GDAL 运行环境。");
                    return await ExecuteAnalysis(RasterOperation(name, args), association);
                case "gis_validate_output": return await ValidateOutput(args);
                case "gis_analysis_records": return await Task.Run(() => (bool?)args["exportReplay"] == true ? AnalysisRecords.Export(Required(args, "id")) : AnalysisRecords.Read(args));
                case "gis_add_to_map": return await AddValidatedToMap(args, association);
                case "gis_manage_layers": return ManageLayers(args);
                case "gis_close_project": return CloseProject(args);
                case "gis_prepare_inputs": return await PrepareInputs(args, association);
                case "gis_health_check": return await HealthCheck(args);
                case "gis_analytics": return await RunAnalytics(args);
                case "gis_style_layer": return StyleLayer(args);
                case "gis_export_layout": return await ExportLayout(args, association);
                case "gis_locate_feature": return LocateFeatures(args);
                case "gis_table_query_calc": return await TableQueryCalc(args);
                case "gis_repair_geometry": return await RepairGeometry(args);
                case "gis_specialist_windows":
                    if (hostControl is AgentPanel hostPanel) return await hostPanel.HandleSpecialistWindows(args);
                    throw new InvalidOperationException("当前宿主不支持多专家窗口协同。");
                case "gis_rollback": return await Rollback(args);
                default: throw new ArgumentException("未知 GIS 工具 " + name);
            }
        }

        internal void Cancel() { waitingForHost?.Cancel(); cancellation?.Cancel(); }

        private async Task<JObject> ReadWithWorker(JObject args, string action)
        {
            using (var stop = new CancellationTokenSource())
            {
                cancellation = stop;
                try
                {
                    var request = (JObject)args.DeepClone();
                    request["source"] = Required(args, "path");
                    request["engine"] = "gdal";
                    request["action"] = action;
                    return await GeoprocessWorker.Execute(request, stop.Token, message => Activity?.Invoke(message));
                }
                finally { cancellation = null; }
            }
        }

        private static JObject PreviewTable(JObject args)
        {
            var path = Required(args, "path");
            var dataset = OpenDataset(path);
            ICursor cursor = null;
            try
            {
                var table = dataset as ITable ?? throw new ArgumentException("数据源不是可读取的属性表。");
                var fields = table.Fields;
                var columns = new JArray();
                var indexes = new List<int>();
                for (var i = 0; i < fields.FieldCount && indexes.Count < 128; i++)
                {
                    var field = fields.get_Field(i);
                    if (field.Type == esriFieldType.esriFieldTypeGeometry || field.Type == esriFieldType.esriFieldTypeBlob || field.Type == esriFieldType.esriFieldTypeRaster) continue;
                    indexes.Add(i);
                    columns.Add(new JObject { ["name"] = field.Name, ["alias"] = field.AliasName, ["type"] = field.Type.ToString() });
                }
                var filter = new QueryFilterClass { WhereClause = (string)args["where"] ?? "" };
                try { cursor = table.Search(filter, true); }
                finally { Release(filter); }
                var rows = new JArray();
                var offset = Math.Min(1000000, Math.Max(1, (int?)args["startRow"] ?? 1));
                var limit = Math.Min(50, Math.Max(1, (int?)args["limit"] ?? 20));
                var number = 0;
                IRow row;
                var more = false;
                while ((row = cursor.NextRow()) != null)
                {
                    try
                    {
                        if (++number < offset) continue;
                        if (rows.Count == limit) { more = true; break; }
                        var values = new JObject();
                        foreach (var index in indexes)
                        {
                            var value = row.get_Value(index);
                            values[fields.get_Field(index).Name] = value == null || value == DBNull.Value ? JValue.CreateNull() : JToken.FromObject(value);
                        }
                        rows.Add(values);
                    }
                    finally { Release(row); }
                }
                return new JObject { ["source"] = path, ["format"] = "attribute-table", ["oidField"] = table.HasOID ? table.OIDFieldName : null,
                    ["columns"] = columns, ["rows"] = rows,
                    ["startRow"] = offset, ["endRow"] = offset + rows.Count - 1, ["hasMore"] = more,
                    ["nextRow"] = offset + rows.Count, ["note"] = "按当前过滤条件分页读取，记录顺序由数据源决定；不是全表统计。" };
            }
            finally { Release(cursor); Release(dataset); }
        }

        private static Task<JObject> RunOnSta(Func<JObject> operation)
        {
            var completion = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new Thread(() =>
            {
                try { completion.SetResult(operation()); }
                catch (Exception error) { completion.SetException(error); }
            }) { IsBackground = true, Name = "GIS Agent ArcObjects" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return completion.Task;
        }

        private static string Required(JObject arguments, string name)
        {
            return (string)arguments[name] ?? throw new ArgumentException("缺少参数 " + name);
        }

        private static bool IsCompanionJunkFile(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (new[] { ".gdbtable", ".shx", ".cpg", ".dbf", ".prj", ".lock", ".sbn", ".sbx", ".qpj", ".fix" }.Contains(ext) &&
                File.Exists(Path.ChangeExtension(path, ".shp"))) return true;
            if (path.EndsWith(".shp.xml", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(path.Substring(0, path.Length - 4))) return true;
            if (new[] { ".ovr", ".tfw", ".jgw", ".aux", ".rrd" }.Contains(ext) &&
                (File.Exists(Path.ChangeExtension(path, ".tif")) || File.Exists(Path.ChangeExtension(path, ".img")))) return true;
            if (path.EndsWith(".tif.aux.xml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".img.aux.xml", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        private static readonly HashSet<string> IgnoredSearchDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", "__pycache__", "node_modules", ".venv", "venv", ".vs", ".vscode", ".cache", "$RECYCLE.BIN", "System Volume Information"
        };
        private static int ScoreFindMatch(string relPath, string rootName, string query, bool isDatabase)
        {
            var ext = Path.GetExtension(relPath).ToLowerInvariant();
            var isVector = ext == ".shp" || ext == ".geojson" || ext == ".gpkg";
            var isRaster = ext == ".tif" || ext == ".tiff" || ext == ".img" || ext == ".asc" || ext == ".grd";
            var isGisDataset = isDatabase || isVector || isRaster;
            var bonus = isGisDataset ? 12 : 0;
            if (string.IsNullOrWhiteSpace(query)) return 10 + bonus;
            var q = query.Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(q, @"(?:shapefile|\.shp\b|^shp$|vector|矢量|要素)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && (isVector || isDatabase))
                return 65 + bonus;
            if (System.Text.RegularExpressions.Regex.IsMatch(q, @"(?:raster|\.tiff?\b|^tif$|dem|影像|栅格)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && isRaster)
                return 65 + bonus;
            if (System.Text.RegularExpressions.Regex.IsMatch(q, @"(?:geodatabase|\.gdb\b|\.mdb\b|^gdb$|地理数据库|空间数据库)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && isDatabase)
                return 65 + bonus;
            var fileName = Path.GetFileName(relPath) ?? "";
            var stem = Path.GetFileNameWithoutExtension(relPath) ?? "";
            if (string.Equals(fileName, q, StringComparison.OrdinalIgnoreCase) || string.Equals(stem, q, StringComparison.OrdinalIgnoreCase))
                return 100 + bonus;
            if (stem.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return 85 + bonus;
            if (relPath.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || rootName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                return 70 + bonus;
            var cleaned = System.Text.RegularExpressions.Regex.Replace(q, @"(?:矢量|栅格|影像|数据|图层|边界|文件|全部|所有|shapefile|vector|raster|geodatabase|datasets?|layers?|files?|data|format|all|\*\.[a-z0-9]+|\*)", " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            if (string.IsNullOrEmpty(cleaned)) return isGisDataset ? 25 + bonus : 0;
            var tokens = cleaned.Split(new[] { ' ', '\t', ',', '，', '、' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length > 0 && tokens.All(tok => relPath.IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0))
                return 60 + bonus;
            var compact = string.Concat(tokens).ToLowerInvariant();
            var lowStem = stem.ToLowerInvariant();
            var lowRel = relPath.ToLowerInvariant();
            if (compact.Length >= 2)
            {
                var matchedStem = 0; var pos = 0;
                foreach (var ch in compact) { var idx = lowStem.IndexOf(ch, pos); if (idx >= 0) { matchedStem++; pos = idx + 1; } }
                if (matchedStem * 100 >= compact.Length * 70) return 55 + bonus;
                var matchedRel = 0; pos = 0;
                foreach (var ch in compact) { var idx = lowRel.IndexOf(ch, pos); if (idx >= 0) { matchedRel++; pos = idx + 1; } }
                if (matchedRel * 100 >= compact.Length * 70) return 40 + bonus;
            }
            return 0;
        }
        private static JObject FindData(string root, JObject args)
        {
            root = DataPathChecks.DirectoryPath(root);
            if (IsDatabase(root)) return new JObject { ["root"] = root, ["items"] = new JArray(new JObject { ["path"] = root, ["geodatabase"] = true }), ["nextTool"] = "gis_list_geodatabase" };
            var query = ((string)args["query"] ?? "").Trim();
            var limit = Math.Min(200, Math.Max(1, (int?)args["limit"] ?? (query.Length > 0 ? 15 : 50)));
            var maxDepth = Math.Min(10, Math.Max(1, (int?)args["maxDepth"] ?? 5));
            var candidates = new List<(string Path, bool IsDb, int Score)>();
            var remaining = new Stack<(string Folder, int Depth)>();
            var skipped = 0;
            var scanned = 0;
            var entriesScanned = 0;
            var preview = new JArray();
            var rootName = Path.GetFileName(root) ?? "";
            remaining.Push((root, 0));
            while (remaining.Count > 0 && scanned < 20000 && entriesScanned < 50000)
            {
                var current = remaining.Pop();
                var folder = current.Folder;
                var depth = current.Depth;
                scanned++;
                try
                {
                    foreach (var path in Directory.EnumerateFileSystemEntries(folder))
                    {
                        if (++entriesScanned > 50000) break;
                        var directory = Directory.Exists(path);
                        if (folder == root && preview.Count < 30) preview.Add(new JObject { ["path"] = path, ["directory"] = directory });
                        var isDb = IsDatabase(path);
                        if (directory && !isDb)
                        {
                            if (depth < maxDepth && !IgnoredSearchDirectories.Contains(Path.GetFileName(path) ?? "") && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                                remaining.Push((path, depth + 1));
                            continue;
                        }
                        if (IsCompanionJunkFile(path)) continue;
                        var rel = path.Substring(root.Length);
                        var score = ScoreFindMatch(rel, rootName, query, isDb);
                        if (score > 0) candidates.Add((path, isDb, score));
                    }
                }
                catch (UnauthorizedAccessException) { skipped++; }
                catch (IOException) { skipped++; }
            }
            var ranked = candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Path.Length).Take(limit).ToList();
            var paths = new JArray();
            foreach (var c in ranked)
            {
                var obj = new JObject { ["path"] = c.Path, ["geodatabase"] = c.IsDb };
                if (query.Length > 0) obj["score"] = c.Score;
                paths.Add(obj);
            }
            var res = new JObject
            {
                ["root"] = root,
                ["items"] = paths,
                ["totalMatched"] = candidates.Count,
                ["inaccessibleFolders"] = skipped,
                ["limited"] = remaining.Count > 0 || candidates.Count > limit || entriesScanned >= 50000,
                ["query"] = query,
                ["entriesScanned"] = entriesScanned,
                ["meaning"] = paths.Count == 0 ? "No matching files in the inspected scope; this is not proof that no datasets exist. Inspect directoryEntries, revise the filter, or list a database." : "Observed top-ranked paths; dataset inspection/opening is ready."
            };
            if (paths.Count == 0 && preview.Count > 0) res["directoryEntries"] = preview;
            return res;
        }

        private static JObject ListDatabase(string path)
        {
            DataPathChecks.FullPath(path, "database_preflight");
            if (!Directory.Exists(path) && !File.Exists(path)) DataPathChecks.Dataset(path);
            IWorkspaceFactory factory;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".gdb": factory = new FileGDBWorkspaceFactoryClass(); break;
                case ".mdb": factory = new AccessWorkspaceFactoryClass(); break;
                case ".sde": factory = new SdeWorkspaceFactoryClass(); break;
                default: throw new ArgumentException("地理数据库必须是 .gdb、.mdb 或 .sde。");
            }
            var workspace = factory.OpenFromFile(path, 0);
            var entries = new JArray();
            try { ReadDatasets(workspace.get_Datasets(esriDatasetType.esriDTAny), entries); }
            finally { Release(workspace); Release(factory); }
            return new JObject { ["path"] = path, ["datasets"] = entries, ["limited"] = entries.Count >= 500 };
        }

        private static void ReadDatasets(IEnumDataset enumerator, JArray output)
        {
            if (enumerator == null) return;
            try
            {
                IDataset dataset;
                while (output.Count < 500 && (dataset = enumerator.Next()) != null)
                {
                    try
                    {
                        var info = DatasetInfo(dataset);
                        info["name"] = dataset.Name;
                        output.Add(info);
                        if (dataset.Type == esriDatasetType.esriDTFeatureDataset) ReadDatasets(dataset.Subsets, output);
                    }
                    finally { Release(dataset); }
                }
            }
            finally { Release(enumerator); }
        }

        private static JObject Inspect(string path)
        {
            IDataset dataset = null;
            try
            {
                dataset = OpenDataset(path);
                if (dataset == null) throw new InvalidOperationException("ArcMap 无法读取数据源 " + path);
                var result = DatasetInfo(dataset, catalogPath: path);
                if (dataset is ITable table) result["rowCount"] = table.RowCount(null);
                if (dataset is IFeatureClass features) result["geometryType"] = features.ShapeType.ToString();
                return result;
            }
            finally { Release(dataset); }
        }

        private static IDataset OpenDataset(string path)
        {
            DataPathChecks.Dataset(path);
            try { return OpenExistingDataset(path); }
            catch (System.Runtime.InteropServices.COMException error) {
                var detail = new JObject { ["code"] = "dataset_open_failed", ["phase"] = "dataset_open", ["path"] = path, ["hresult"] = "0x" + error.ErrorCode.ToString("X8"),
                    ["nextAction"] = "Check dataset format, companion files, workspace access/locks and ArcMap support. The HRESULT alone does not identify the cause." };
                var wrapped = new IOException("路径已核对，但 ArcMap 未能打开数据：" + path + "。请检查文件配套、格式、占用和数据库访问权限（" + (string)detail["hresult"] + "）。", error);
                wrapped.Data["diagnostic"] = detail.ToJson(); throw wrapped;
            }
        }
        private static IDataset OpenExistingDataset(string path)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (IsRasterFile(extension))
            {
                var raster = (IRasterDataset)new RasterDatasetClass();
                try { raster.OpenFromFile(path); return (IDataset)raster; }
                catch { Release(raster); throw; }
            }
            if (extension == ".shp" || extension == ".dbf")
            {
                var factory = (IWorkspaceFactory)new ShapefileWorkspaceFactoryClass();
                var workspace = factory.OpenFromFile(Path.GetDirectoryName(path), 0);
                try
                {
                    var features = (IFeatureWorkspace)workspace;
                    var name = Path.GetFileNameWithoutExtension(path);
                    if (extension == ".shp") return (IDataset)features.OpenFeatureClass(name);
                    return (IDataset)features.OpenTable(name);
                }
                finally { Release(workspace); Release(factory); }
            }
            var utility = (IGPUtilities)new GPUtilitiesClass();
            try { return utility.OpenDatasetFromLocation(path); }
            finally { Release(utility); }
        }

        private static IGeoProcessor2 Processor(JObject args)
        {
            var gp = (IGeoProcessor2)new GeoProcessorClass();
            gp.AddOutputsToMap = false;
            gp.OverwriteOutput = (bool?)args["overwrite"] ?? false;
            var toolbox = (string)args["toolbox"];
            if (!string.IsNullOrEmpty(toolbox))
            {
                if (!File.Exists(toolbox) || !string.Equals(Path.GetExtension(toolbox), ".tbx", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("指定一个实际存在的 .tbx 文件。");
                gp.AddToolbox(toolbox);
            }
            return gp;
        }

        private static string InstalledToolboxDirectory(string executable)
        {
            var local = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(executable), "..", "ArcToolbox", "Toolboxes"));
            if (Directory.Exists(local)) return local;
            foreach (var version in ArcMapVersions.Supported)
            {
                var install = ArcMapVersions.InstallDirectory(version);
                if (string.IsNullOrWhiteSpace(install)) continue;
                var directory = Path.Combine(install, "ArcToolbox", "Toolboxes");
                if (Directory.Exists(directory)) return Path.GetFullPath(directory);
            }
            throw new DirectoryNotFoundException("找不到当前 ArcMap 的工具箱目录：" + local);
        }

        private string[] ToolboxFiles(string custom)
        {
            custom = custom?.Trim().Trim('"');
            if (string.IsNullOrEmpty(custom) || custom.IndexOfAny(new[] { '\\', '/', ':' }) < 0 && !custom.EndsWith(".tbx", StringComparison.OrdinalIgnoreCase))
                return Directory.GetFiles(toolboxDirectory, "*.tbx").OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ToArray();
            if (File.Exists(custom) && string.Equals(Path.GetExtension(custom), ".tbx", StringComparison.OrdinalIgnoreCase))
                return new[] { Path.GetFullPath(custom) };
            throw new FileNotFoundException("工具箱路径不存在：" + custom + "。当前 ArcMap 的真实工具箱目录为 " + toolboxDirectory + "；省略 toolbox 可自动查找，请勿猜测安装路径。", custom);
        }

        private static readonly (string Chinese, string[] English)[] ChineseToolAliases =
        {
            ("裁剪", new[] { "Clip", "ExtractByMask" }),
            ("剪裁", new[] { "Clip", "ExtractByMask" }),
            ("掩膜提取", new[] { "ExtractByMask" }),
            ("按属性提取", new[] { "ExtractByAttributes", "Select" }),
            ("按位置提取", new[] { "SelectLayerByLocation" }),
            ("缓冲", new[] { "Buffer", "MultipleRingBuffer", "EucDistance" }),
            ("多环缓冲", new[] { "MultipleRingBuffer" }),
            ("相交", new[] { "Intersect" }),
            ("联合", new[] { "Union" }),
            ("融合", new[] { "Dissolve" }),
            ("擦除", new[] { "Erase" }),
            ("标识", new[] { "Identity" }),
            ("合并", new[] { "Merge", "Append" }),
            ("追加", new[] { "Append" }),
            ("镶嵌", new[] { "MosaicToNewRaster", "Mosaic" }),
            ("空间连接", new[] { "SpatialJoin" }),
            ("属性连接", new[] { "JoinField", "AddJoin" }),
            ("连接", new[] { "SpatialJoin", "JoinField" }),
            ("重投影", new[] { "Project", "ProjectRaster" }),
            ("投影转换", new[] { "Project", "ProjectRaster" }),
            ("投影", new[] { "Project", "ProjectRaster", "DefineProjection" }),
            ("定义投影", new[] { "DefineProjection" }),
            ("重采样", new[] { "Resample" }),
            ("坡度", new[] { "Slope" }),
            ("坡向", new[] { "Aspect" }),
            ("山体阴影", new[] { "Hillshade" }),
            ("等高线", new[] { "Contour" }),
            ("等值线", new[] { "Contour" }),
            ("视域", new[] { "Viewshed", "Visibility" }),
            ("通视", new[] { "LineOfSight" }),
            ("填洼", new[] { "Fill" }),
            ("流向", new[] { "FlowDirection" }),
            ("流量", new[] { "FlowAccumulation" }),
            ("流域", new[] { "Watershed", "Basin" }),
            ("河网", new[] { "StreamOrder", "StreamToFeature", "StreamLink" }),
            ("核密度", new[] { "KernelDensity" }),
            ("点密度", new[] { "PointDensity" }),
            ("线密度", new[] { "LineDensity" }),
            ("热点", new[] { "HotSpots" }),
            ("莫兰", new[] { "SpatialAutocorrelation", "ClustersOutliers" }),
            ("聚类", new[] { "ClustersOutliers", "GroupingAnalysis" }),
            ("克里金", new[] { "Kriging" }),
            ("反距离", new[] { "Idw" }),
            ("插值", new[] { "Idw", "Kriging", "Spline", "NaturalNeighbor" }),
            ("泰森多边形", new[] { "CreateThiessenPolygons" }),
            ("渔网", new[] { "CreateFishnet" }),
            ("分区统计", new[] { "ZonalStatisticsAsTable", "ZonalStatistics" }),
            ("面积制表", new[] { "TabulateArea" }),
            ("汇总统计", new[] { "SummaryStatistics" }),
            ("频数", new[] { "Frequency" }),
            ("重分类", new[] { "Reclassify" }),
            ("栅格计算", new[] { "RasterCalculator" }),
            ("欧氏距离", new[] { "EucDistance" }),
            ("成本距离", new[] { "CostDistance" }),
            ("加权叠加", new[] { "WeightedOverlay", "WeightedSum" }),
            ("检查几何", new[] { "CheckGeometry" }),
            ("修复几何", new[] { "RepairGeometry" }),
            ("添加字段", new[] { "AddField" }),
            ("计算字段", new[] { "CalculateField" }),
            ("删除字段", new[] { "DeleteField" }),
            ("多部件", new[] { "MultipartToSinglepart" }),
            ("面转线", new[] { "PolygonToLine" }),
            ("面转点", new[] { "FeatureToPoint" }),
            ("转栅格", new[] { "FeatureToRaster", "PolygonToRaster", "PolylineToRaster", "PointToRaster" }),
            ("栅格转面", new[] { "RasterToPolygon" }),
            ("采样", new[] { "Sample", "ExtractValuesToPoints", "ExtractMultiValuesToPoints" }),
            ("近邻", new[] { "Near", "GenerateNearTable" }),
            ("泰森", new[] { "CreateThiessenPolygons" }),
            ("随机点", new[] { "CreateRandomPoints" }),
            ("主成分", new[] { "PrincipalComponents" }),
            ("波段合成", new[] { "CompositeBands" }),
            ("平滑", new[] { "SmoothPolygon", "SmoothLine", "FocalStatistics" }),
            ("简化", new[] { "SimplifyPolygon", "SimplifyLine" }),
            ("密度", new[] { "KernelDensity", "PointDensity", "LineDensity" }),
        };

        private static string[] ExpandSearchTerms(string query)
        {
            var rawTerms = query.Split(new[] { ' ', '_', '-', ',', '，', '、' }, StringSplitOptions.RemoveEmptyEntries);
            var expanded = new List<string>(rawTerms);
            foreach (var alias in ChineseToolAliases)
            {
                if (query.IndexOf(alias.Chinese, StringComparison.OrdinalIgnoreCase) >= 0)
                    expanded.AddRange(alias.English);
            }
            return expanded.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private JObject FindTools(JObject args)
        {
            var query = ((string)args["query"] ?? "").Trim();
            var terms = ExpandSearchTerms(query);
            var limit = Math.Min(100, Math.Max(1, (int?)args["limit"] ?? 35));
            var request = (JObject)args.DeepClone();
            var custom = (string)request["toolbox"];
            var files = ToolboxFiles(custom);
            // A bare alias is resolved by the same native catalog as parameter queries.
            if (!string.IsNullOrWhiteSpace(custom) && !File.Exists(custom))
            {
                var factory = (IWorkspaceFactory)new ToolboxWorkspaceFactoryClass();
                string matched = null;
                try { foreach (var file in files) {
                    IWorkspace workspace = null; IGPToolbox box = null;
                    try { workspace = factory.OpenFromFile(Path.GetDirectoryName(file), 0); box = ((IToolboxWorkspace)workspace).OpenToolbox(Path.GetFileName(file));
                        if (string.Equals(box.Alias, custom.Trim(), StringComparison.OrdinalIgnoreCase)) { matched = file; break; } }
                    catch (COMException) { }
                    finally { Release(box); Release(workspace); }
                } } finally { Release(factory); }
                if (matched == null) throw new ArgumentException("没有找到工具箱别名 " + custom + "，请省略 toolbox 自动搜索。真实目录：" + toolboxDirectory);
                request["toolbox"] = matched;
            }
            var gp = Processor(request);
            var names = new List<string>();
            try {
                var list = gp.ListTools("*");
                try {
                    string name;
                    while (!string.IsNullOrEmpty(name = list.Next()))
                        if (terms.Length == 0 || terms.Any(term => name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)) names.Add(name);
                } finally { Release(list); }
            } finally { Release(gp); }
            var ranked = names.OrderByDescending(name => string.Equals(name, query, StringComparison.OrdinalIgnoreCase) ? int.MaxValue : 1000 * terms.Count(term => string.Equals(name.Substring(0, Math.Max(0, name.LastIndexOf('_'))), term, StringComparison.OrdinalIgnoreCase)) + terms.Count(term => name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
                .ThenBy(name => name.Length).ThenBy(name => name).Take(limit);
            return new JObject { ["tools"] = new JArray(ranked), ["matches"] = names.Count, ["expandedTerms"] = new JArray(terms),
                ["toolboxDirectory"] = toolboxDirectory, ["toolbox"] = request["toolbox"]?.DeepClone(),
                ["note"] = "Use an observed full tool name with gis_describe_tool; omit toolbox for automatic installed-catalog lookup." };
        }

        private JObject DescribeTool(JObject args)
        {
            var requested = Required(args, "tool");
            var separator = requested.LastIndexOf('_');
            var alias = separator < 0 ? "" : requested.Substring(separator + 1);
            var name = separator < 0 ? requested : requested.Substring(0, separator);
            var custom = ((string)args["toolbox"])?.Trim().Trim('"');
            var files = ToolboxFiles(custom);
            var customAlias = !string.IsNullOrEmpty(custom) && !File.Exists(custom) ? custom : null;
            var errors = new List<string>();
            // Toolboxes such as Analysis Tools report IsLicensed() == false until GeoProcessor initializes its tool catalog.
            var gp = Processor(new JObject());
            try { Release(gp.ListTools(requested)); } catch (COMException) { }
            var factory = (IWorkspaceFactory)new ToolboxWorkspaceFactoryClass();
            try
            {
                foreach (var file in files)
                {
                    IWorkspace workspace = null; IGPToolbox toolbox = null; IGPTool tool = null;
                    try
                    {
                        workspace = factory.OpenFromFile(Path.GetDirectoryName(file), 0);
                        toolbox = ((IToolboxWorkspace)workspace).OpenToolbox(Path.GetFileName(file));
                        if (toolbox == null || (alias.Length > 0 && !string.Equals(toolbox.Alias, alias, StringComparison.OrdinalIgnoreCase)) ||
                            (customAlias != null && !string.Equals(toolbox.Alias, customAlias, StringComparison.OrdinalIgnoreCase))) continue;
                        try { tool = toolbox.OpenTool(name); } catch (COMException) { continue; }
                        if (tool != null) return ToolParameters(toolbox, tool, file);
                    }
                    catch (COMException error) { errors.Add(Path.GetFileName(file) + ": " + error.Message); }
                    finally { Release(tool); Release(toolbox); Release(workspace); }
                }
            }
            finally { Release(factory); Release(gp); }
            throw new InvalidOperationException("无法查询 ArcMap 工具 " + requested + "。真实工具箱目录：" + toolboxDirectory +
                "。已检查 " + files.Length + " 个工具箱；请先 gis_find_tools 并使用返回的完整名称。" +
                (errors.Count == 0 ? "" : " 工具箱打开/参数查询错误：" + string.Join("; ", errors.Take(3))));
        }

        private static JObject ToolParameters(IGPToolbox toolbox, IGPTool tool, string file)
        {
            var info = tool.ParameterInfo;
            var parameters = new JArray();
            for (var index = 0; index < info.Count; index++)
            {
                var parameter = (IGPParameter)info.get_Element(index);
                var choices = new JArray();
                if (parameter.Domain is IGPCodedValueDomain domain)
                    for (var i = 0; i < domain.CodeCount && i < 200; i++) choices.Add(domain.get_Value(i).GetAsText());
                var typeName = parameter.DataType.Name;
                var entry = new JObject
                {
                    ["index"] = index, ["name"] = parameter.Name, ["displayName"] = parameter.DisplayName,
                    ["type"] = typeName, ["direction"] = parameter.Direction.ToString(),
                    ["requirement"] = parameter.ParameterType.ToString(), ["default"] = typeName.IndexOf("Encrypted", StringComparison.OrdinalIgnoreCase) >= 0 ? "[redacted]" : parameter.Value?.GetAsText(),
                    ["choices"] = choices,
                };
                var hint = ParameterExample(typeName);
                if (hint != null) entry["example"] = hint;
                parameters.Add(entry);
            }
            var fullName = tool.Name + "_" + toolbox.Alias;
            var extension = RequiredExtensionForAlias(toolbox.Alias);
            var nativeLicensed = tool.IsLicensed();
            var extAvailable = !nativeLicensed && extension != null && ExtensionCodeAvailable(toolbox.Alias);
            return new JObject
            {
                ["name"] = fullName, ["displayName"] = tool.DisplayName,
                ["toolbox"] = file, ["description"] = tool.Description, ["licensed"] = nativeLicensed || extAvailable,
                ["extension"] = extension, ["autoCheckout"] = extension != null,
                ["parameters"] = parameters,
            };
        }

        private static string ParameterExample(string typeName)
        {
            switch (typeName)
            {
                case "GPReclassRemap": return "[[1,1],[7,7],[8,7]] 或 '1 1;7 7;8 7'（区间重分类用 [[0,10,1],[10,20,2]]）";
                case "GPValueTable": return "二维数组或分号分隔字符串，如 [['layer1', 1], ['layer2', 2]]";
                case "GPMultiValue": return "路径/字段数组或分号分隔字符串，如 ['a.shp', 'b.shp']";
                case "GPSACellSize": return "数值（如 '30'）或参考栅格路径";
                case "GPLinearUnit": return "带单位的距离，如 '100 Meters'";
                case "GPExtent": return "'xmin ymin xmax ymax' 或参考图层路径";
                default: return null;
            }
        }

        private static bool ExtensionCodeAvailable(string alias)
        {
            esriLicenseExtensionCode code;
            switch ((alias ?? "").ToLowerInvariant())
            {
                case "sa": code = esriLicenseExtensionCode.esriLicenseExtensionCodeSpatialAnalyst; break;
                case "3d": code = esriLicenseExtensionCode.esriLicenseExtensionCode3DAnalyst; break;
                case "na": code = esriLicenseExtensionCode.esriLicenseExtensionCodeNetwork; break;
                case "ga": code = esriLicenseExtensionCode.esriLicenseExtensionCodeGeoStats; break;
                default: return false;
            }
            IAoInitialize init = null;
            try
            {
                init = (IAoInitialize)new AoInitializeClass();
                var product = init.InitializedProduct();
                var status = init.IsExtensionCodeAvailable(product, code);
                return status == esriLicenseStatus.esriLicenseAvailable ||
                       status == esriLicenseStatus.esriLicenseAlreadyInitialized ||
                       status == esriLicenseStatus.esriLicenseCheckedOut;
            }
            catch { return false; }
            finally { Release(init); }
        }

        private static string RequiredExtensionForAlias(string alias)
        {
            switch ((alias ?? "").ToLowerInvariant())
            {
                case "sa": return "Spatial Analyst";
                case "3d": return "3D Analyst";
                case "na": return "Network Analyst";
                case "ga": return "Geostatistical Analyst";
                case "tracking": return "Tracking Analyst";
                default: return null;
            }
        }

        private async Task<JObject> ExecuteGp(JObject args)
        {
            var doc = Document;
            var map = Map;
            using (var stop = new CancellationTokenSource())
            {
                cancellation = stop;
                try
                {
                    Progress?.Invoke("正在核对参数与安全备份检查…");
                    var backupInfo = await CreateSafetyBackupIfNeeded(args, stop.Token);
                    if (string.Equals((string)args["tool"], "Delete_management", StringComparison.OrdinalIgnoreCase) && backupInfo == null) throw new InvalidOperationException("原生数据删除前未能建立可恢复备份，未执行删除。普通文件或文件夹可用 delete_files 的预览及可恢复删除。");
                    Progress?.Invoke("正在计算GIS分析结果…");
                    var execution = (string)args["engine"] == "gdal"
                        ? await GeoprocessWorker.Execute(args, stop.Token, message => Activity?.Invoke(message))
                        : await RunOnSta(() => ExecuteNativeGp(args, stop.Token));
                    if (backupInfo != null) { execution["backup"] = backupInfo; execution["canRollback"] = true; }
                    Progress?.Invoke("正在核对结果数值、空间参考与数据完整性…");
                    foreach (JObject output in execution["outputs"] as JArray ?? new JArray()) {
                        if (output["dataset"] == null) continue;
                        try {
                            var check = new JObject { ["path"] = output["value"]?.DeepClone(), ["expected"] = (args["validation"] as JObject)?.DeepClone() ?? new JObject(), ["reference"] = args["reference"]?.DeepClone(), ["geometry"] = args["geometry"]?.DeepClone() };
                            if ((string)args["engine"] == "gdal") {
                                check["reference"] = args["source"]?.DeepClone(); check["resampling"] = args["resampling"]?.DeepClone() ?? "near";
                                if (args["targetWkid"] != null) check["expected"]["wkid"] = args["targetWkid"].DeepClone();
                            }
                            else if (string.Equals((string)args["tool"], "ProjectRaster_management", StringComparison.OrdinalIgnoreCase)) {
                                var parameters = args["parameters"] as JArray;
                                if (parameters?.Count >= 3) { check["reference"] = parameters[0]?.DeepClone(); if (parameters[2] is JObject reference && reference["wkid"] != null) check["expected"]["wkid"] = reference["wkid"].DeepClone();
                                    check["resampling"] = parameters.Count > 4 && parameters[4].Type == JTokenType.String ? parameters[4].DeepClone() : "NEAREST"; }
                            }
                            output["validation"] = await ValidateHostOutput(check, stop.Token, message => Activity?.Invoke(message));
                        } catch (OperationCanceledException) { throw; }
                        catch (Exception error) { output["validation"] = new JObject { ["status"] = "review_required", ["error"] = error.Message }; }
                    }
                    if (((bool?)args["addOutputs"] ?? true) && !stop.IsCancellationRequested &&
                        ReferenceEquals(doc, Document) && ReferenceEquals(map, Map) && (contextGuard == null || contextGuard()))
                    {
                        var existingSources = (Snapshot(new JObject(), System.Array.Empty<string>(), true)["layers"] as JArray ?? new JArray())
                            .OfType<JObject>().Where(layer => (bool?)layer["valid"] != false && layer["source"] != null)
                            .Select(layer => (string)layer["source"]).ToArray();
                        var inputPaths = AnalysisInputPaths(args);
                        Progress?.Invoke("结果检查通过后，正在加入当前地图…");
                        foreach (JObject output in (JArray)execution["outputs"])
                        {
                            var path = (string)output["value"];
                            if (output["dataset"] == null) continue;
                            if (string.Equals((string)output["dataset"]?["type"], "File", StringComparison.OrdinalIgnoreCase)) { output["mapNotRequired"] = true; continue; }
                            if ((string)output["validation"]?["status"] != "passed") { output["mapError"] = "结果检查未通过或仍需核对，未自动上图。"; continue; }
                            if (inputPaths.Any(src => SameInputSource(src, path)) && existingSources.Any(src => SameInputSource(src, path))) {
                                Document.UpdateContents(); Document.ActiveView.Refresh();
                                output["mapLayer"] = new JObject { ["source"] = path, ["alreadyInMap"] = true };
                                output["addedToMap"] = true;
                                continue;
                            }
                            try
                            {
                                if (!ReferenceEquals(doc, Document) || !ReferenceEquals(map, Map) || contextGuard != null && !contextGuard()) { output["mapError"] = "活动工程或权限发生变化，未加入其他工程。"; continue; }
                                Progress?.Invoke("正在将“" + Path.GetFileName(path) + "”加入当前工程…");
                                output["mapLayer"] = AddToMap(path);
                                TryAutoSymbology((string)args["tool"], (string)output["mapLayer"]?["name"]);
                                output["addedToMap"] = true;
                                Progress?.Invoke("已将“" + Path.GetFileName(path) + "”加入当前工程。");
                                await Task.Yield();
                            }
                            catch (Exception error) { output["mapError"] = error.Message; }
                        }
                    }
                    execution["validationStatus"] = AggregateValidation(execution);
                    execution["mapContextChanged"] = !ReferenceEquals(doc, Document) || !ReferenceEquals(map, Map);
                    execution["completionStatus"] = (string)execution["validationStatus"] == "passed" &&
                        ((bool?)args["addOutputs"] ?? true) && (execution["outputs"] as JArray ?? new JArray()).OfType<JObject>().Any(item => item["dataset"] != null && (bool?)item["mapNotRequired"] != true && (bool?)item["addedToMap"] != true)
                        ? "partial" : execution["validationStatus"]?.DeepClone();
                    return execution;
                }
                finally { cancellation = null; }
            }
        }

        private JObject RasterOperation(string tool, JObject args)
        {
            var request = (JObject)args.DeepClone();
            request["tool"] = tool;
            request["engine"] = "gdal";
            if (string.IsNullOrWhiteSpace((string)request["source"]))
            {
                if (!(Document.SelectedLayer is IRasterLayer selected) || string.IsNullOrWhiteSpace(selected.FilePath))
                    throw new InvalidOperationException("请在 ArcMap 中选中一个有实际数据源的栅格图层，或指定栅格路径。");
                request["source"] = selected.FilePath;
            }
            return request;
        }

        private JObject AddToMap(string path)
        {
            var map = Map;
            IDataset dataset = null;
            try
            {
                ILayer layer;
                if (string.Equals(Path.GetExtension(path), ".lyr", StringComparison.OrdinalIgnoreCase))
                {
                    var layerFile = (ILayerFile)new LayerFileClass();
                    layerFile.Open(path);
                    layer = layerFile.Layer;
                    layerFile.Close();
                }
                else if (IsRasterFile(Path.GetExtension(path)))
                {
                    var raster = (IRasterLayer)new RasterLayerClass();
                    raster.CreateFromFilePath(path);
                    if (!((ILayer)raster).Valid) throw new InvalidOperationException("ArcMap 无法载入栅格 " + path);
                    raster.Name = Path.GetFileNameWithoutExtension(path);
                    layer = (ILayer)raster;
                }
                else
                {
                    dataset = OpenDataset(path);
                    if (dataset is IFeatureClass featureClass)
                        layer = new FeatureLayerClass { FeatureClass = featureClass, Name = dataset.Name };
                    else if (dataset is IRasterDataset rasterDataset)
                    {
                        var raster = (IRasterLayer)new RasterLayerClass();
                        raster.CreateFromDataset(rasterDataset);
                        raster.Name = dataset.Name;
                        layer = (ILayer)raster;
                    }
                    else if (dataset is ITable table)
                    {
                        var standalone = (IStandaloneTable)new StandaloneTableClass();
                        standalone.Table = table;
                        ((IStandaloneTableCollection)map).AddStandaloneTable(standalone);
                        Document.UpdateContents();
                        return new JObject { ["source"] = path, ["name"] = dataset.Name, ["type"] = "table" };
                    }
                    else throw new InvalidOperationException("ArcMap 无法将该数据类型加入地图。");
                }
                layer.Visible = true;
                map.AddLayer(layer);
                Document.UpdateContents();
                var zoomed = false; string viewWarning = null; IEnvelope displayExtent = null;
                try {
                    displayExtent = (IEnvelope)((IClone)layer.AreaOfInterest).Clone();
                    if (!displayExtent.IsEmpty && displayExtent.Width > 0 && displayExtent.Height > 0) {
                        if (map.SpatialReference != null && displayExtent.SpatialReference != null) displayExtent.Project(map.SpatialReference);
                        displayExtent.Expand(1.08, 1.08, true); ((IActiveView)map).Extent = displayExtent; zoomed = true;
                    }
                } catch (Exception error) { viewWarning = error.Message; }
                finally { Release(displayExtent); }
                Document.ActiveView.PartialRefresh(esriViewDrawPhase.esriViewGeography, null, null);
                return new JObject { ["source"] = path, ["name"] = layer.Name, ["layerCount"] = map.LayerCount, ["visible"] = layer.Visible, ["zoomedToResult"] = zoomed, ["viewWarning"] = viewWarning };
            }
            finally { Release(dataset); }
        }

        private static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
    }
}
