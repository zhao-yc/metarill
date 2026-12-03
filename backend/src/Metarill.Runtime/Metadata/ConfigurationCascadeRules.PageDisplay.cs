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
        var cascades = CrossTablePageSources(declared);
        var columns = ConfigurationPageQueryRules.QueryableColumns(table, declared)
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var visible = await ReadVisibleCrossTablePageFieldsAsync(store, project, pageId, token);
        return ProjectCrossTablePageFields(cascades, columns, visible).Contains(name);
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
        var cascades = CrossTablePageSources(declared);
        if (cascades.Length == 0) return;
        var columns = ConfigurationPageQueryRules.QueryableColumns(table, declared)
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var before = await ReadVisibleCrossTablePageFieldsAsync(store, project, pageId, token);
        var after = new HashSet<string>(before, StringComparer.Ordinal);
        after.ExceptWith(hiding.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        if (publishing is not null) after.UnionWith(publishing.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        var lost = ProjectCrossTablePageFields(cascades, columns, before).Except(ProjectCrossTablePageFields(cascades, columns, after), StringComparer.Ordinal)
            .Where(field => !after.Contains(columns[field].Id)).ToHashSet(StringComparer.Ordinal);
        if (lost.Count == 0) return;
        await ConfigurationListRules.RequireAvailablePageDisplayAsync(store, project, pageId, tableId, lost, token);
        await ConfigurationSelectionRules.RequireUnusedProjectedDisplayAsync(store, project, pageId,
            MetadataWorkbenchRules.StoredFlag(page.GetValueOrDefault("type")), lost, token);
    }

    private static bool SupportsCrossTablePageProjection(TableMetadata table) =>
        table is { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 };

    private static (string Id, IReadOnlyList<CrossTableDictionaryLevel> Levels)[] CrossTablePageSources(
        IEnumerable<ColumnMetadata> declared) =>
        declared.Where(column => column.ControlKind == "CascadeTree" && column.IsVirtualColumn == 0 &&
                column.LogicalType is ("string" or "int64") && !IsJoinColumn(column))
            .Select(column => (column.Id, Levels: CrossTableStorageColumns.DictionaryLevels(column)))
            .Where(item => item.Levels.Count > 0).ToArray();

    private static async Task<HashSet<string>> ReadVisibleCrossTablePageFieldsAsync(SqlRowStore store, long project,
        long pageId, CancellationToken token) =>
        (await store.ReadForUpdateAsync("config_page_column",
            new Dictionary<string, object?> { ["config_page_id"] = pageId, ["yz_project_id"] = project }, token))
            .Where(mapping => ConfigurationSelectionRules.PublishesDisplay(mapping))
            .Select(mapping => SqlRowStore.Text(mapping, "config_column_id")).ToHashSet(StringComparer.Ordinal);

    /// <summary>可读级联开放所有实际层位，已绑定的辅助下拉只开放它所对应的名称。</summary>
    private static HashSet<string> ProjectCrossTablePageFields(
        IEnumerable<(string Id, IReadOnlyList<CrossTableDictionaryLevel> Levels)> cascades,
        IReadOnlyDictionary<string, ColumnMetadata> columns, IReadOnlySet<string> visible)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cascade in cascades)
        foreach (var level in cascade.Levels)
        {
            var id = level.Prefix + "_id";
            var name = level.Prefix + "_name";
            if (visible.Contains(cascade.Id))
            {
                if (columns.ContainsKey(id)) fields.Add(id);
                if (columns.ContainsKey(name)) fields.Add(name);
            }
            else if (columns.ContainsKey(name) && columns.TryGetValue(id, out var auxiliary) &&
                visible.Contains(auxiliary.Id) && auxiliary.ControlKind == "List" && CrossTableStorageColumns.IsScalarAuxiliary(auxiliary) &&
                ConfigurationListRules.ReadDefaultDisplayField(auxiliary) is { } display &&
                (display is "id" or "name" || !columns.ContainsKey(level.Prefix + "_" + display)))
                fields.Add(name);
        }
        return fields;
    }
}
