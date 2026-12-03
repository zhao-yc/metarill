using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

internal static partial class ConfigurationCascadeRules
{
    /// <summary>项目内已发布的跨表层位随真实页面字段开放，无需为自动列创建独立映射。</summary>
    internal static async Task<bool> PublishesCrossTableFieldAsync(SqlRowStore store, long project, long pageId,
        TableMetadata table, IReadOnlyList<ColumnMetadata> declared, string name, CancellationToken token)
    {
        if (!SupportsCrossTablePageProjection(table) || GlobalCrossTableTarget.Declared(table) || !declared.Any(column =>
                column.ControlKind == "CascadeTree" && CrossTableStorageColumns.ContainsPathField(column, name)))
            return false;
        var columns = ConfigurationPageQueryRules.QueryableColumns(table, declared)
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var visible = await ReadVisibleCrossTablePageFieldsAsync(store, project, pageId, token);
        return CrossTableStorageColumns.ProjectedPageFields(declared, columns, visible).Contains(name);
    }

    /// <summary>保存时锁读当前字典页、后台及映射，复用生成阶段的全局级联名称证明。</summary>
    internal static async Task RequirePublishedGlobalCrossNameAsync(SqlRowStore store, long project, long? pageId,
        TableMetadata target, IReadOnlyList<ColumnMetadata> declared, string name, string error, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project,
            ["config_table_id"] = long.Parse(target.Id, CultureInfo.InvariantCulture) };
        if (pageId is not null) scope["id"] = pageId.Value;
        var pages = await store.ReadForUpdateAsync("config_page", scope, token);
        if (pages.Count != 1) throw new BusinessRuleException(error);
        var pageRow = pages.Single();
        var page = MetadataRepository.DecodeRow<PageMetadata>(pageRow);
        var admins = await store.ReadForUpdateAsync("yz_admin_type", new Dictionary<string, object?>
            { ["yz_project_id"] = project, ["id"] = SqlRowStore.Id(pageRow, "yz_admin_type_id") }, token);
        var mappings = await store.ReadForUpdateAsync("config_page_column", new Dictionary<string, object?>
            { ["yz_project_id"] = project, ["config_page_id"] = SqlRowStore.Id(pageRow) }, token);
        var catalog = new MetadataCatalog
        {
            YzProjectId = project.ToString(CultureInfo.InvariantCulture),
            ConfigColumns = [..declared],
            YzAdminTypes = admins.Select(MetadataRepository.DecodeRow<AdminTypeMetadata>).ToList(),
            ConfigPageColumns = mappings.Select(MetadataRepository.DecodeRow<PageColumnMetadata>).ToList()
        };
        if (GlobalCrossTableTarget.PublishedLogicalCrossName(catalog, target, page, name) is null)
            throw new BusinessRuleException(error);
    }

    /// <summary>识别可由普通跨表级联开放的字符串名称，保留不同层位的实际配置。</summary>
    internal static IEnumerable<string> CrossTableNames(IEnumerable<ColumnMetadata> declared) =>
        declared.Where(column => column.ControlKind == "CascadeTree" && column.IsVirtualColumn == 0 &&
                column.LogicalType is ("string" or "int64") && !IsJoinColumn(column))
            .SelectMany(CrossTableStorageColumns.DictionaryLevels).Select(level => level.Prefix + "_name");

    /// <summary>比较保存前后的有效发布，保护已被原关系控件使用的级联字段。</summary>
    internal static async Task RequireRetainedCrossTablePageDisplayAsync(SqlRowStore store, long project, long pageId,
        IReadOnlySet<long> hiding, IReadOnlySet<long>? publishing, CancellationToken token)
    {
        if (hiding.Count == 0) return;
        var pageScope = new Dictionary<string, object?> { ["id"] = pageId, ["yz_project_id"] = project };
        var page = (await store.ReadForUpdateAsync("config_page", pageScope, token)).SingleOrDefault();
        if (page is null) return;
        var tableId = SqlRowStore.Id(page, "config_table_id");
        pageScope["id"] = tableId;
        var tableRow = (await store.ReadForUpdateAsync("config_table", pageScope, token)).SingleOrDefault();
        if (tableRow is null) return;
        var table = MetadataRepository.DecodeRow<TableMetadata>(tableRow);
        if (!SupportsCrossTablePageProjection(table)) return;
        var declared = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token)).Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
        var cascadeNames = CrossTableNames(declared).ToHashSet(StringComparer.Ordinal);
        if (cascadeNames.Count == 0) return;
        var columns = ConfigurationPageQueryRules.QueryableColumns(table, declared)
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var before = await ReadVisibleCrossTablePageFieldsAsync(store, project, pageId, token);
        var after = new HashSet<string>(before, StringComparer.Ordinal);
        after.ExceptWith(hiding.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        if (publishing is not null) after.UnionWith(publishing.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        var projectedBefore = CrossTableStorageColumns.ProjectedPageFields(declared, columns, before);
        var projectedAfter = CrossTableStorageColumns.ProjectedPageFields(declared, columns, after);
        // 全局逻辑名的独立字段映射不能替代原级联或辅助下拉。
        bool NeedsCascadeProjection(string field) => GlobalCrossTableTarget.IsLogicalCrossName(table, declared, field);
        var lost = projectedBefore.Except(projectedAfter, StringComparer.Ordinal)
            .Where(field => NeedsCascadeProjection(field) || !after.Contains(columns[field].Id)).ToHashSet(StringComparer.Ordinal);
        var implicitPage = lost.Any(NeedsCascadeProjection) && (await store.ReadForUpdateAsync("config_page",
            new Dictionary<string, object?> { ["yz_project_id"] = project, ["config_table_id"] = tableId }, token)).Count == 1;
        if (lost.Count > 0)
        {
            await ConfigurationListRules.RequireAvailablePageDisplayAsync(store, project, pageId, tableId, lost, token, implicitPage);
            await ConfigurationSelectionRules.RequireUnusedProjectedDisplayAsync(store, project, pageId,
                MetadataWorkbenchRules.StoredFlag(page.GetValueOrDefault("type")), lost, token);
        }

        // 复选简称可以在直接映射和级联投影之间切换，按整次保存的最终可读性检查。
        var lostAliases = cascadeNames.Where(name => NeedsCascadeProjection(name) ? lost.Contains(name) :
                columns.TryGetValue(name, out var column) &&
                (projectedBefore.Contains(name) || before.Contains(column.Id)) &&
                !projectedAfter.Contains(name) && !after.Contains(column.Id))
            .ToHashSet(StringComparer.Ordinal);
        if (lostAliases.Count > 0)
            await ConfigurationCheckboxRules.RequireRetainedCrossTableDisplayAsync(store, project, pageId, table, lostAliases, token, implicitPage);
    }

    private static bool SupportsCrossTablePageProjection(TableMetadata table) =>
        table is { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 };

    private static async Task<HashSet<string>> ReadVisibleCrossTablePageFieldsAsync(SqlRowStore store, long project,
        long pageId, CancellationToken token) =>
        (await store.ReadForUpdateAsync("config_page_column",
            new Dictionary<string, object?> { ["config_page_id"] = pageId, ["yz_project_id"] = project }, token))
            .Where(mapping => ConfigurationSelectionRules.PublishesDisplay(mapping))
            .Select(mapping => SqlRowStore.Text(mapping, "config_column_id")).ToHashSet(StringComparer.Ordinal);

}
