using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>功能表无列表读回，按保存后实际发布的详情字段保护原规则和候选。</summary>
internal static class ConfigurationFunctionFormRules
{
    /// <summary>单条保存读取锁定的原功能页，把删除或替换折入下一份详情映射。</summary>
    internal static async Task<bool> CheckMappingAsync(SqlRowStore store, long project, long pageId,
        long mappingId, IReadOnlyDictionary<string, object?>? replacement, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["id"] = pageId, ["yz_project_id"] = project };
        var page = (await store.ReadForUpdateAsync("config_page", scope, token)).SingleOrDefault();
        if (page is null) return false;
        var tableId = SqlRowStore.Id(page, "config_table_id");
        scope["id"] = tableId;
        var table = (await store.ReadForUpdateAsync("config_table", scope, token)).SingleOrDefault();
        if (table is null || !ConfigurationPageDefaults.IsFunctionTable(table)) return false;
        var columns = await store.ReadForUpdateAsync("config_column",
            new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        var mappings = await store.ReadForUpdateAsync("config_page_column",
            new Dictionary<string, object?> { ["config_page_id"] = pageId, ["yz_project_id"] = project }, token);
        var previousEdit = mappings.Where(mapping => ConfigurationFieldVisibilityRules.Edits(mapping)).ToArray();
        IEnumerable<IReadOnlyDictionary<string, object?>> nextEdit = previousEdit.Where(mapping => SqlRowStore.Id(mapping) != mappingId);
        if (replacement is not null && ConfigurationFieldVisibilityRules.Edits(replacement)) nextEdit = nextEdit.Append(replacement);
        await RequireRetainedInputsAsync(store, project, page, table, columns, previousEdit, nextEdit, token);
        return true;
    }

    /// <summary>同批撤下输入及其唯一使用方可以保存。只检查本次失去的详情值，便于清理旧配置。</summary>
    internal static async Task RequireRetainedInputsAsync(SqlRowStore store, long project,
        IReadOnlyDictionary<string, object?> page, IReadOnlyDictionary<string, object?> table,
        IEnumerable<Dictionary<string, object?>> columns, IEnumerable<IReadOnlyDictionary<string, object?>> previousEdit,
        IEnumerable<IReadOnlyDictionary<string, object?>> nextEdit, CancellationToken token)
    {
        var active = nextEdit.ToArray();
        var retained = active.Select(mapping => SqlRowStore.Id(mapping, "config_column_id")).ToHashSet();
        var lost = previousEdit.Select(mapping => SqlRowStore.Id(mapping, "config_column_id")).Where(id => !retained.Contains(id)).ToHashSet();
        if (lost.Count == 0) return;
        var fields = columns.Where(row => !MetadataNames.IsSystemColumn(SqlRowStore.Text(row, "column_name")))
            .ToDictionary(row => SqlRowStore.Id(row));
        var removed = lost.Where(fields.ContainsKey).Select(id => fields[id]).ToArray();
        if (removed.Length == 0) return;

        var consumers = retained.Where(fields.ContainsKey).Select(id => fields[id]).ToArray();
        var pageId = SqlRowStore.Id(page);
        var buttons = (await ConfigurationButtonVisibilityRules.ReadAsync(store, project, [pageId], token))[pageId];
        foreach (var field in removed)
        {
            ConfigurationPageReadOnlyRules.RequireUnusedMapping(page, field);
            ConfigurationFieldVisibilityRules.RequireUnusedMapping(page, field, consumers);
            ConfigurationButtonVisibilityRules.RequireUnused(buttons, new(field));
        }
        await ConfigurationRelationFormReferences.RequireUnusedFunctionInputsAsync(store, project, pageId,
            SqlRowStore.Text(table, "table_name"), fields, removed, active, token);
    }
}
