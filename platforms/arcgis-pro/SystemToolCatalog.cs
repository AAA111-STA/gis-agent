using System.Reflection;
using System.Text.Json;

namespace GISAgent.Pro;

internal sealed class SystemToolCatalog
{
    private sealed record Catalog(string version, string[] tools, Dictionary<string, JsonElement> descriptions);
    private static readonly Lazy<Catalog> Content = new(() =>
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("GISAgent.Pro.ProToolCatalog.json")
            ?? throw new InvalidOperationException("安装包缺少 ArcGIS Pro 系统工具目录。");
        return JsonSerializer.Deserialize<Catalog>(source)
            ?? throw new InvalidOperationException("ArcGIS Pro 系统工具目录无法读取。");
    });

    public static object Search(string query, int offset, int limit)
    {
        query = query.Replace(" ", "");
        var names = Content.Value.tools.Where(name =>
                name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                DotName(name).Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(name => name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return new { total = names.Length, offset, tools = names.Skip(offset).Take(limit).ToArray() };
    }

    public static JsonElement Describe(string name)
    {
        var separator = name.IndexOf('.');
        var qualified = separator < 0 ? name : name[(separator + 1)..] + "_" + name[..separator];
        var match = Content.Value.tools.FirstOrDefault(tool => string.Equals(tool, qualified, StringComparison.OrdinalIgnoreCase));
        if (match == null) throw new ArgumentException("此 ArcGIS Pro 版本的系统工具目录中找不到 " + name);
        if (!Content.Value.descriptions.TryGetValue(match, out var description))
            throw new InvalidOperationException("ArcGIS 未返回 " + match + " 的参数定义。请在 Pro 地理处理面板查看该工具及扩展许可。");
        return description;
    }

    private static string DotName(string name)
    {
        var separator = name.LastIndexOf('_');
        return separator < 0 ? name : name[(separator + 1)..] + "." + name[..separator];
    }
}
