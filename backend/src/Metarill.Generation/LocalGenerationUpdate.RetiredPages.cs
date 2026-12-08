using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Metarill.Generation;

public sealed partial class LocalGenerationUpdater
{
    private const string GeneratedDirectory = "backend/generated/";
    private const string RetiredPageBuildFile = ".metarill-retired-pages.targets";
    private const string RetiredPageBuildPath = GeneratedDirectory + RetiredPageBuildFile;
    private const string HostProjectPath = "backend/Application.Host/Application.Host.csproj";

    /// <summary>从旧生成清单认领旧页。仅整项目生成新增保留项，其他动作继承现有保留项。</summary>
    private static string[] RetiredPages(PackageSnapshot before, PackageSnapshot after, int version)
    {
        if (version is not (1 or 3)) return before.Package.RetiredPageFiles ?? [];
        var retained = (before.Package.RetiredPageFiles ?? []).ToHashSet(StringComparer.Ordinal);
        if (version == 1)
        {
            var activeTables = after.Metadata.ConfigTables.Select(table => table.Id).ToHashSet(StringComparer.Ordinal);
            var pagedTables = after.Metadata.ConfigPages.Select(page => page.ConfigTableId).ToHashSet(StringComparer.Ordinal);
            var retiredTables = before.Metadata.ConfigTables
                .Where(table => activeTables.Contains(table.Id) && !pagedTables.Contains(table.Id))
                .ToDictionary(table => table.Id, StringComparer.Ordinal);
            var oldFiles = before.Generated.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
            // 功能表的候选 Service 随最后一个表单下线。它没有物理实体或手写 Service 骨架。
            foreach (var table in retiredTables.Values.Where(table => table.IsFunctionTable == 1))
            {
                var service = $"Services/{GenerationModel.Pascal(table.TableName)}Service.g.cs";
                if (oldFiles.Contains(service)) retained.Add(service);
            }
            foreach (var page in before.Metadata.ConfigPages)
            {
                if (!retiredTables.TryGetValue(page.ConfigTableId, out var table)) continue;
                var name = GenerationModel.Pascal(table.TableName) + "Page" + page.Id;
                var routes = "frontend/pages/yzp/" + table.TableName;
                var pageFiles = new[]
                {
                    $"DTOs/{name}Requests.g.cs", $"VOs/{name}Vo.g.cs", $"Controllers/{name}Controller.g.cs",
                    $"{routes}-list-{page.Id}.vue", $"{routes}-detail-{page.Id}.vue"
                };
                retained.UnionWith(pageFiles.Where(oldFiles.Contains));
            }
        }
        // 重新发布时恢复受管生成及编译。候选和本机仍通过各自完整的归属校验。
        retained.RemoveWhere(path => after.Entries.ContainsKey(GeneratedDirectory + path));
        return retained.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>前端两个镜像一起保留，已有路由由当前已发布的应用配置决定。</summary>
    private static IEnumerable<string> RetiredPageLocations(string relative)
    {
        yield return GeneratedDirectory + relative;
        if (relative.StartsWith("frontend/", StringComparison.Ordinal)) yield return relative;
    }

    /// <summary>保留源码仍受摘要保护。编译排除限定为确切的旧页后端文件。</summary>
    private static IReadOnlySet<string> ValidateRetiredPages(string root, PackageManifest package,
        Dictionary<string, UpdateEntry> entries, Dictionary<string, UpdateEntry> generated, bool candidate)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        if (package.RetiredPageFiles is not { Length: > 0 } files)
        {
            if (entries.ContainsKey(RetiredPageBuildPath) || ExistingHash(root, RetiredPageBuildPath) is not null)
                throw new InvalidOperationException("旧页面编译清单未登记。");
            return paths;
        }
        if (candidate || files.Length > entries.Count ||
            !files.SequenceEqual(files.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)))
            throw new InvalidOperationException("旧页面保留清单无效。");
        foreach (var relative in files)
        {
            if (relative is null || !Regex.IsMatch(relative,
                @"\A(?:DTOs/[A-Za-z0-9_]+Page[A-Za-z0-9_]+Requests\.g\.cs|VOs/[A-Za-z0-9_]+Page[A-Za-z0-9_]+Vo\.g\.cs|Controllers/[A-Za-z0-9_]+Page[A-Za-z0-9_]+Controller\.g\.cs|Services/[A-Za-z0-9_]+Service\.g\.cs|frontend/pages/yzp/[A-Za-z0-9_]+-(?:list|detail)-[A-Za-z0-9_]+\.vue)\z") ||
                generated.ContainsKey(relative) || !entries.TryGetValue(GeneratedDirectory + relative, out var entry))
                throw new InvalidOperationException("旧页面保留清单含非旧页的源码。");
            foreach (var path in RetiredPageLocations(relative))
            {
                if (!paths.Add(path) || entries.GetValueOrDefault(path)?.Sha256 != entry.Sha256)
                    throw new InvalidOperationException("旧页面保留清单与本机文件归属不一致。");
            }
        }
        if (!entries.TryGetValue(RetiredPageBuildPath, out var build) || build.Sha256 != Hash(RetiredPageBuildContent(files)))
            throw new InvalidOperationException("旧页面编译排除与保留清单不一致。");
        RequireRetiredPageImport(root);
        return paths;
    }

    /// <summary>由宿主在通配符纳入生成源码后移出旧页，使原字节可查阅而旧 Controller 无法注册。</summary>
    private static byte[] RetiredPageBuildContent(IEnumerable<string> files)
    {
        var source = new StringBuilder("<Project>\n  <ItemGroup>\n");
        foreach (var path in files.Where(path => path.EndsWith(".cs", StringComparison.Ordinal)))
            source.Append("    <Compile Remove=\"../generated/").Append(path).Append("\" />\n");
        return Encoding.UTF8.GetBytes(source.Append("  </ItemGroup>\n</Project>\n").ToString());
    }

    /// <summary>只接受带当前可选编译清单导入的完整宿主，旧包可以通过同次运行时同步补齐。</summary>
    private static void RequireRetiredPageImport(string root)
    {
        XDocument source;
        try { source = XDocument.Parse(Encoding.UTF8.GetString(ReadBytes(root, HostProjectPath))); }
        catch (XmlException error) { throw new InvalidOperationException("独立应用的宿主项目文件无效。", error); }
        var project = "../generated/" + RetiredPageBuildFile;
        if (source.Root?.Elements("Import").Any(import => (string?)import.Attribute("Project") == project &&
            (string?)import.Attribute("Condition") == $"Exists('{project}')") != true)
            throw new InvalidOperationException("当前候选宿主缺少旧页面编译清单导入，请用当前版本重新导出。");
    }
}
