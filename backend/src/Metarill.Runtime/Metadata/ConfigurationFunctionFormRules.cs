using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;
using ConditionField = Metarill.Runtime.Metadata.ConfigurationPageReadOnlyRules.ConditionField;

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
        if (replacement is not null && ConfigurationFieldVisibilityRules.Edits(replacement))
        {
            var before = mappings.SingleOrDefault(mapping => SqlRowStore.Id(mapping) == mappingId);
            var after = before is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(before);
            foreach (var field in replacement) after[field.Key] = field.Value;
            nextEdit = nextEdit.Append(after);
        }
        await RequireRetainedInputsAsync(store, project, page, table, columns, previousEdit, nextEdit, token);
        return true;
    }

    /// <summary>同批撤下输入及其唯一使用方可以保存。只检查本次失去的详情值，便于清理旧配置。</summary>
    internal static async Task RequireRetainedInputsAsync(SqlRowStore store, long project,
        IReadOnlyDictionary<string, object?> page, IReadOnlyDictionary<string, object?> table,
        IEnumerable<Dictionary<string, object?>> columns, IEnumerable<IReadOnlyDictionary<string, object?>> previousEdit,
        IEnumerable<IReadOnlyDictionary<string, object?>> nextEdit, CancellationToken token)
    {
        var previous = previousEdit.ToArray();
        var active = nextEdit.ToArray();
        var retained = active.Select(mapping => SqlRowStore.Id(mapping, "config_column_id")).ToHashSet();
        var lost = previous.Select(mapping => SqlRowStore.Id(mapping, "config_column_id")).Where(id => !retained.Contains(id)).ToHashSet();
        var fields = columns.Where(row => !MetadataNames.IsSystemColumn(SqlRowStore.Text(row, "column_name")))
            .ToDictionary(row => SqlRowStore.Id(row));
        var removed = lost.Where(fields.ContainsKey).Select(id => fields[id]).ToArray();
        var lostNames = DisplayNames(fields, previous).Except(DisplayNames(fields, active), StringComparer.Ordinal).ToArray();
        if (removed.Length == 0 && lostNames.Length == 0) return;

        var consumers = retained.Where(fields.ContainsKey).Select(id => fields[id]).ToArray();
        var pageId = SqlRowStore.Id(page);
        var buttons = (await ConfigurationButtonVisibilityRules.ReadAsync(store, project, [pageId], token))[pageId];
        foreach (var field in removed)
        {
            ConfigurationPageReadOnlyRules.RequireUnusedMapping(page, field);
            ConfigurationFieldVisibilityRules.RequireUnusedMapping(page, field, consumers);
            ConfigurationButtonVisibilityRules.RequireUnused(buttons, new(field));
        }
        RequireUnusedNames(page, lostNames, consumers, buttons);
        if (removed.Length > 0)
            await ConfigurationRelationFormReferences.RequireUnusedFunctionInputsAsync(store, project, pageId,
                SqlRowStore.Text(table, "table_name"), fields, removed, active, token);
    }

    /// <summary>表级选择字段发生变化时，用原详情的覆盖配置重新核对名称规则依赖。</summary>
    internal static async Task RequireRetainedColumnNamesAsync(SqlRowStore store, long project, long tableId,
        long columnId, IReadOnlyDictionary<string, object?> original, IReadOnlyDictionary<string, object?>? replacement,
        CancellationToken token)
    {
        if (SqlRowStore.Text(original, "control_kind") is not ("MultiSelectPage" or "MultiCheckBoxDatabase") ||
            replacement is not null && new[] { "column_name", "logical_type", "column_type", "control_kind", "control_detail" }
                .All(field => SqlRowStore.Text(original, field) == SqlRowStore.Text(replacement, field)))
            return;
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var owner = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>(scope)
            { ["id"] = tableId }, token)).SingleOrDefault();
        if (owner is null || !ConfigurationPageDefaults.IsFunctionTable(owner)) return;
        var sourceMappings = await store.ReadForUpdateAsync("config_page_column", new Dictionary<string, object?>(scope)
            { ["config_column_id"] = columnId }, token);
        var pageIds = sourceMappings.Where(mapping => ConfigurationFieldVisibilityRules.Edits(mapping))
            .Select(mapping => SqlRowStore.Id(mapping, "config_page_id")).Distinct().ToArray();
        if (pageIds.Length == 0) return;

        var rows = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>(scope)
            { ["config_table_id"] = tableId }, token);
        var originalFields = rows.ToDictionary(row => SqlRowStore.Id(row));
        if (!originalFields.TryGetValue(columnId, out var source)) return;
        var currentFields = new Dictionary<long, Dictionary<string, object?>>(originalFields);
        if (replacement is null) currentFields.Remove(columnId);
        else
        {
            var next = new Dictionary<string, object?>(source);
            foreach (var field in replacement) next[field.Key] = field.Value;
            currentFields[columnId] = next;
        }

        var buttons = await ConfigurationButtonVisibilityRules.ReadAsync(store, project, pageIds, token);
        foreach (var ids in pageIds.Chunk(1000))
        {
            var pages = await store.ReadForUpdateByIdsAsync("config_page", "id", ids, scope, token);
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_page_id", ids, scope, token);
            var byPage = mappings.Where(mapping => ConfigurationFieldVisibilityRules.Edits(mapping))
                .ToLookup(mapping => SqlRowStore.Id(mapping, "config_page_id"));
            foreach (var page in pages)
            {
                var pageId = SqlRowStore.Id(page);
                var active = byPage[pageId];
                var allNames = DisplayNames(currentFields, active);
                var lost = DisplayNames(originalFields, active).Except(allNames, StringComparer.Ordinal);
                var consumers = active.Select(mapping => currentFields.GetValueOrDefault(SqlRowStore.Id(mapping, "config_column_id")))
                    .OfType<Dictionary<string, object?>>();
                RequireUnusedNames(page, lost, consumers, buttons[pageId]);
            }
        }
    }

    /// <summary>按实际详情映射和覆盖选出原控件生成的名称属性。</summary>
    private static IEnumerable<string> DisplayNames(IReadOnlyDictionary<long, Dictionary<string, object?>> fields,
        IEnumerable<IReadOnlyDictionary<string, object?>> mappings)
    {
        foreach (var mapping in mappings)
        {
            if (!fields.TryGetValue(SqlRowStore.Id(mapping, "config_column_id"), out var column) ||
                SqlRowStore.Text(column, "control_kind") is not ("MultiSelectPage" or "MultiCheckBoxDatabase"))
                continue;
            if (MultiNameStorageColumns.FunctionFormReadName(MetadataRepository.DecodeRow<ColumnMetadata>(column),
                SqlRowStore.Text(mapping, "control_detail")) is { } name)
                yield return name;
        }
    }

    /// <summary>同一回显数组可被详情只读、字段显隐或原按钮引用。</summary>
    private static void RequireUnusedNames(IReadOnlyDictionary<string, object?> page, IEnumerable<string> lost,
        IEnumerable<IReadOnlyDictionary<string, object?>> consumers,
        IEnumerable<ConfigurationButtonVisibilityRules.Definition> buttons)
    {
        foreach (var name in lost)
        {
            var field = new ConditionField(name, "MultiSelectPage", "string");
            ConfigurationPageReadOnlyRules.RequireUnusedMapping(page, field);
            ConfigurationFieldVisibilityRules.RequireUnusedMapping(page, field, consumers);
            ConfigurationButtonVisibilityRules.RequireUnused(buttons, field);
        }
    }
}
