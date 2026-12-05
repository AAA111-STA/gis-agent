using System.IO;
using ArcGIS.Core.Data;
using ArcGIS.Core.Data.Raster;
using ArcGIS.Core.Geometry;
using ArcGIS.Desktop.Core;
using ArcGIS.Desktop.Mapping;

namespace GISAgent.Pro;

internal static class DatasetMetadata
{
    public static object Describe(string reference, ProjectSnapshot context)
    {
        var mapped = context.maps.SelectMany(map => map.layers).FirstOrDefault(layer =>
            layer.id == reference || string.Equals(layer.source, reference, StringComparison.OrdinalIgnoreCase));
        var path = mapped?.source ?? reference;
        if (mapped != null)
        {
            var item = Project.Current?.GetItems<MapProjectItem>().SelectMany(projectItem =>
                projectItem.GetMap().GetLayersAsFlattenedList()).FirstOrDefault(layer => layer.URI == mapped.id);
            if (item is BasicRasterLayer rasterLayer)
            {
                using var raster = rasterLayer.GetRaster();
                return Result(mapped.name, path, "RasterLayer", raster.GetSpatialReference());
            }
            if (item is BasicFeatureLayer featureLayer)
            {
                using var table = featureLayer.GetTable();
                using var definition = table.GetDefinition();
                return FromTable(mapped.name, path, definition);
            }
        }
        if (Uri.TryCreate(path, UriKind.Absolute, out var endpoint) && !endpoint.IsFile)
            return mapped ?? throw new ArgumentException("请先将服务数据加入当前工程，或提供本地数据源。");

        path = Path.GetFullPath(path);
        var workspace = FindDatabase(path);
        if (workspace != null)
        {
            using var database = OpenDatabase(workspace);
            var name = Path.GetFileName(path);
            var feature = database.GetDefinitions<FeatureClassDefinition>();
            try
            {
                var definition = feature.FirstOrDefault(item => item.GetName() == name);
                if (definition != null) return FromTable(name, path, definition);
            }
            finally { foreach (var definition in feature) definition.Dispose(); }
            var tables = database.GetDefinitions<TableDefinition>();
            try
            {
                var definition = tables.FirstOrDefault(item => item.GetName() == name);
                if (definition != null) return FromTable(name, path, definition);
            }
            finally { foreach (var definition in tables) definition.Dispose(); }
            using var raster = database.OpenDataset<RasterDataset>(name);
            using var rasterDefinition = raster.GetDefinition();
            return Result(name, path, "RasterDataset", rasterDefinition.GetSpatialReference());
        }
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("找不到数据源 " + path);
        var directory = new Uri(Path.GetDirectoryName(path)!);
        if (Path.GetExtension(path).Equals(".shp", StringComparison.OrdinalIgnoreCase))
        {
            using var datastore = new FileSystemDatastore(new FileSystemConnectionPath(directory, FileSystemDatastoreType.Shapefile));
            using var feature = datastore.OpenDataset<FeatureClass>(Path.GetFileNameWithoutExtension(path));
            using var definition = feature.GetDefinition();
            return FromTable(Path.GetFileName(path), path, definition);
        }
        if (Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
            return Result(Path.GetFileName(path), path, "CSV", null);
        using (var datastore = new FileSystemDatastore(new FileSystemConnectionPath(directory, FileSystemDatastoreType.Raster)))
        using (var raster = datastore.OpenDataset<RasterDataset>(Path.GetFileName(path)))
        using (var definition = raster.GetDefinition())
            return Result(Path.GetFileName(path), path, "RasterDataset", definition.GetSpatialReference());
    }

    public static Geodatabase OpenDatabase(string path)
    {
        var uri = new Uri(path);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".gdb" => new Geodatabase(new FileGeodatabaseConnectionPath(uri)),
            ".sde" => new Geodatabase(new DatabaseConnectionFile(uri)),
            ".geodatabase" => new Geodatabase(new MobileGeodatabaseConnectionPath(uri)),
            _ => throw new ArgumentException("支持 .gdb、.sde 和 .geodatabase。")
        };
    }

    private static string? FindDatabase(string path)
    {
        for (var directory = Path.GetDirectoryName(path); directory != null; directory = Path.GetDirectoryName(directory))
            if (Path.GetExtension(directory).ToLowerInvariant() is ".gdb" or ".sde" or ".geodatabase") return directory;
        return null;
    }

    private static object FromTable(string name, string path, TableDefinition definition)
    {
        var spatial = (definition as FeatureClassDefinition)?.GetSpatialReference();
        var fields = definition.GetFields().Take(200).Select(field => new { name = field.Name, type = field.FieldType.ToString() }).ToArray();
        return Result(name, path, spatial == null ? "Table" : "FeatureClass", spatial, fields);
    }

    private static object Result(string name, string source, string type, SpatialReference? spatial, object? fields = null) => new
    {
        name, source, type, spatialReference = spatial == null ? null : new { name = spatial.Name, wkid = spatial.Wkid },
        fields = fields ?? Array.Empty<object>()
    };
}
