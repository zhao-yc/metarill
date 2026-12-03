using System.Globalization;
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

    /// <summary>比较保存前后的有效发布，保护下拉及选择页仍使用的自动字段。</summary>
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
        if (!declared.Any(column => column.ControlKind == "CascadeTree" && CrossTableStorageColumns.DictionaryLevels(column).Count > 0))
            return;
        var columns = ConfigurationPageQueryRules.QueryableColumns(table, declared)
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var before = await ReadVisibleCrossTablePageFieldsAsync(store, project, pageId, token);
        var after = new HashSet<string>(before, StringComparer.Ordinal);
        after.ExceptWith(hiding.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        if (publishing is not null) after.UnionWith(publishing.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        var lost = CrossTableStorageColumns.ProjectedPageFields(declared, columns, before)
            .Except(CrossTableStorageColumns.ProjectedPageFields(declared, columns, after), StringComparer.Ordinal)
            .Where(field => !after.Contains(columns[field].Id)).ToHashSet(StringComparer.Ordinal);
        if (lost.Count == 0) return;
        await ConfigurationListRules.RequireAvailablePageDisplayAsync(store, project, pageId, tableId, lost, token);
        await ConfigurationSelectionRules.RequireUnusedProjectedDisplayAsync(store, project, pageId,
            MetadataWorkbenchRules.StoredFlag(page.GetValueOrDefault("type")), lost, token);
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
