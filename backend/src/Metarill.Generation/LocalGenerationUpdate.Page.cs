using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

public sealed partial class LocalGenerationUpdater
{
    /// <summary>选定页是独立确认动作。运行时和整项目操作不能混入同一单页计划。</summary>
    private static void ValidateUpdateScope(int version, IReadOnlyList<string> actions, GenerationRuntimeParts? parts, string? configPageId, IReadOnlyList<string>? uniappPaths, string? configTableId)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (configTableId is not null)
        {
            if (version != 5 || configPageId is not null || uniappPaths is not null || parts is not null ||
                actions.Count != 1 || actions[0] != SinglePage ||
                !long.TryParse(configTableId, NumberStyles.None, CultureInfo.InvariantCulture, out var tableId) ||
                tableId <= 0 || tableId.ToString(CultureInfo.InvariantCulture) != configTableId)
                throw new InvalidOperationException("表级生成需要规范表ID和独立的v5范围。");
            return;
        }
        if (uniappPaths is not null)
        {
            if (version != 4 || configPageId is not null || parts is not null || actions.Count != 1 || actions[0] != Runtime ||
                !NormalizeUniappPaths(uniappPaths)!.SequenceEqual(uniappPaths, StringComparer.Ordinal))
                throw new InvalidOperationException("定向同步需要独立的v4前端运行时清单。");
            return;
        }
        if (configPageId is null)
        {
            if (actions.Contains(SinglePage, StringComparer.Ordinal)) throw new InvalidOperationException("单页生成必须指定页面ID。");
            ValidateRuntimeParts(version, actions, parts);
            return;
        }
        if (version != 3 || parts is not null || actions.Count != 1 || actions[0] != SinglePage ||
            !long.TryParse(configPageId, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value <= 0 || value.ToString(CultureInfo.InvariantCulture) != configPageId)
            throw new InvalidOperationException("单页生成需要规范页面ID和独立的v3范围。");
    }

    /// <summary>从已发布的本机目录合入目标页及实际共享表定义，其他页面按原发布值继续编译。</summary>
    internal static MetadataCatalog ComposePageUpdate(MetadataCatalog baseline, MetadataCatalog current, string configPageId)
    {
        if (baseline.YzProjectId != current.YzProjectId || baseline.DatabaseProvider != current.DatabaseProvider ||
            baseline.BackendTarget != current.BackendTarget)
            throw new InvalidOperationException("单页生成不能更改项目归属、后端目标或数据库类型。");

        var page = current.ConfigPages.SingleOrDefault(item => item.Id == configPageId)
            ?? throw new InvalidOperationException("指定页面不存在于当前项目发布目录。");
        var existingPage = baseline.ConfigPages.SingleOrDefault(item => item.Id == configPageId);
        if (existingPage is not null && existingPage.ConfigTableId != page.ConfigTableId)
            throw new InvalidOperationException("该页所属表已变更，请先审阅整项目生成范围。");
        var tableId = page.ConfigTableId;
        var table = current.ConfigTables.SingleOrDefault(item => item.Id == tableId)
            ?? throw new InvalidOperationException("指定页面的配置表不存在。");
        if (baseline.ConfigTables.SingleOrDefault(item => item.Id == tableId) is { } oldTable && oldTable.TableName != table.TableName)
            throw new InvalidOperationException("所属物理表已改名，请先审阅整项目生成范围。");

        var result = Decode<MetadataCatalog>(Encode(baseline));
        result.ConfigTables = ReplaceScope(result.ConfigTables, current.ConfigTables, row => row.Id == tableId, row => row.Id);
        result.ConfigColumns = ReplaceScope(result.ConfigColumns, current.ConfigColumns, row => row.ConfigTableId == tableId, row => row.Id);
        result.ConfigPages = ReplaceScope(result.ConfigPages, [page], row => row.Id == configPageId, row => row.Id);
        result.ConfigPageColumns = ReplaceScope(result.ConfigPageColumns, current.ConfigPageColumns, row => row.ConfigPageId == configPageId, row => row.Id);
        result.ConfigButtons = ReplaceScope(result.ConfigButtons, current.ConfigButtons,
            row => IsPageButton(row, configPageId, tableId), row => JsonKey(row, "id"));
        result.ConfigChildren = ReplaceScope(result.ConfigChildren, current.ConfigChildren,
            row => JsonKey(row, "parentConfigPageId") == configPageId, row => JsonKey(row, "id"));
        // 页面需要其他表或后台的新配置时，由完整编译检查引用。发布前先更新其各自归属。
        MetadataValidation.Validate(result);
        return result;
    }

    private static bool IsPageButton(JsonElement row, string pageId, string tableId)
    {
        var actualPage = JsonKey(row, "configPageId");
        return actualPage == pageId || actualPage.Length == 0 &&
            JsonKey(row, "configCustomPageId").Length == 0 && JsonKey(row, "configTableId") == tableId;
    }

    private static string JsonKey(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString() : "";

    /// <summary>保留外部记录的相对顺序及字节合同。ID 进入或离开边界时拒绝隐式迁移。</summary>
    private static List<T> ReplaceScope<T>(IReadOnlyList<T> baseline, IEnumerable<T> current, Func<T, bool> included, Func<T, string> id)
    {
        var items = current.ToArray();
        var replacements = items.Where(included).ToDictionary(id, StringComparer.Ordinal);
        var outside = baseline.Where(item => !included(item)).Select(id).ToHashSet(StringComparer.Ordinal);
        var previous = baseline.Where(included).Select(id).ToHashSet(StringComparer.Ordinal);
        if (replacements.Keys.Any(outside.Contains) || items.Where(item => !included(item)).Any(item => previous.Contains(id(item))))
            throw new InvalidOperationException("配置ID跨越单页生成边界，请先审阅整项目生成范围。");
        var result = new List<T>();
        foreach (var item in baseline)
        {
            if (!included(item)) result.Add(item);
            else if (replacements.Remove(id(item), out var replacement)) result.Add(replacement);
        }
        result.AddRange(replacements.Values);
        return result;
    }

    /// <summary>应用重验时用候选目录反推同一页面的范围，越界的发布目录不能靠重算计划摘要通过。</summary>
    private static void RequirePageCandidate(PackageSnapshot baseline, PackageSnapshot candidate, string pageId)
    {
        var source = PageUpdateSource(candidate);
        var scoped = ComposePageUpdate(PageUpdateSource(baseline), source, pageId);
        if (CanonicalHash(scoped) != CanonicalHash(source))
            throw new InvalidOperationException("候选目录含指定页面范围外的元数据变更。");
        RequirePageCustomControlSources(baseline, candidate, pageId);
        const string applicationConfig = "frontend/common/application.generated.json";
        if (baseline.Entries[applicationConfig].Sha256 != candidate.Entries[applicationConfig].Sha256)
            throw new InvalidOperationException("单页生成不能改变应用级配置，请先应用配置或运行时更新。");

        var page = scoped.ConfigPages.Single(item => item.Id == pageId);
        var table = scoped.ConfigTables.Single(item => item.Id == page.ConfigTableId);
        var prefix = "pages/yzp/" + table.TableName;
        var selectedRoutes = new HashSet<string>(StringComparer.Ordinal) { prefix + "-list-" + pageId, prefix + "-detail-" + pageId };
        foreach (var path in new[] { "frontend/pages.json", "frontend/pages.generated.json", "backend/generated/frontend/pages.generated.json" })
        {
            if (!JsonNode.DeepEquals(OtherRoutes(baseline.Root, path, selectedRoutes), OtherRoutes(candidate.Root, path, selectedRoutes)))
                throw new InvalidOperationException("单页生成不能改变其他页面路由或公共前端配置。");
        }
    }

    /// <summary>单页可登记本页控件的本机文件及其实际静态依赖，其他手写登记沿用现有范围。</summary>
    private static void RequirePageCustomControlSources(PackageSnapshot baseline, PackageSnapshot candidate, string pageId)
    {
        var before = (baseline.Frontend.CustomFiles ?? []).ToHashSet(StringComparer.Ordinal);
        var after = (candidate.Frontend.CustomFiles ?? []).ToHashSet(StringComparer.Ordinal);
        if (before.SetEquals(after)) return;
        if (!before.IsSubsetOf(after)) throw new InvalidOperationException("单页生成不能移除手写前端登记。");

        var model = GenerationModel.Create(candidate.Metadata, candidate.Package.RootNamespace);
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        var known = candidate.Frontend.Files.Select(file => file.Path).ToArray();
        var externals = FrontendExternalDependencies(candidate);
        foreach (var control in FrontendPackager.ConfiguredCustomControls(model).Where(control => control.PageId == pageId))
            Enqueue(control.Path);
        while (pending.TryDequeue(out var file))
            ValidateFrontendImports(known, externals, path => ReadBytes(candidate.Root, "frontend/" + path), [file], Enqueue);
        if (after.Except(before).Any(path => !allowed.Contains(path)))
            throw new InvalidOperationException("单页生成不能登记与本页定制控件无关的手写前端文件。");

        void Enqueue(string path)
        {
            if (after.Contains(path) && allowed.Add(path)) pending.Enqueue(path);
        }
    }

    /// <summary>管理包从已核验的业务来源合入，固定管理模块按原工厂派生。</summary>
    private static MetadataCatalog PageUpdateSource(PackageSnapshot package) => package.Management is null ? package.Metadata :
        Decode<MetadataCatalog>(ReadBytes(package.Root, PreparedSecurityManagementSource.ApplicationPath));

    /// <summary>保留全局路由设置和其他页面的完整条目，避免候选偷渡独立页面配置。</summary>
    private static JsonNode OtherRoutes(string root, string path, IReadOnlySet<string> selected)
    {
        var config = JsonNode.Parse(ReadBytes(root, path))?.AsObject() ?? throw new InvalidOperationException("路由配置无效。");
        var routes = config["pages"]?.AsArray() ?? throw new InvalidOperationException("路由配置缺少页面列表。");
        for (var index = routes.Count - 1; index >= 0; index--)
        {
            if (selected.Contains(routes[index]?["path"]?.GetValue<string>() ?? "")) routes.RemoveAt(index);
        }
        return config;
    }
}
