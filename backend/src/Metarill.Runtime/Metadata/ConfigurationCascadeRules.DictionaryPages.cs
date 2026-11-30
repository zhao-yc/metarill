using System.Globalization;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

internal static partial class ConfigurationCascadeRules
{
    /// <summary>已有候选改为父级范围或精确管理会失去原用途；本页的级联覆盖仍然存在。</summary>
    internal static Task RequireUnchangedDictionaryPageScopeAsync(SqlRowStore store, long project, long pageId,
        IReadOnlyDictionary<string, object?> original, IReadOnlyDictionary<string, object?> current, CancellationToken token)
    {
        // 非法新表达式交给既有页面数据条件校验，只有真实父变量才能改变级联候选资格。
        if (!IsDictionaryPage(original) || (!HasExactRange(current) && HasParentScope(current) != true))
            return Task.CompletedTask;
        return RequireUnusedDictionaryPageAsync(store, project, pageId, token);
    }

    /// <summary>保护当前级联所需的唯一字典页及其读出字段，同次删除的页面覆盖不参与。</summary>
    internal static async Task RequireUnusedDictionaryPageAsync(SqlRowStore store, long project, long pageId,
        CancellationToken token, long? removedColumnId = null, bool deletingPage = false)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var pages = await store.ReadForUpdateAsync("config_page", scope, token);
        var page = pages.SingleOrDefault(row => SqlRowStore.Id(row) == pageId);
        if (page is null || !IsDictionaryPage(page)) return;
        var tableId = SqlRowStore.Id(page, "config_table_id");
        var tables = await store.ReadForUpdateAsync("config_table", scope, token);
        var targetRow = tables.SingleOrDefault(row => SqlRowStore.Id(row) == tableId);
        if (targetRow is null) return;
        var tableName = SqlRowStore.Text(targetRow, "table_name");
        if (tables.Count(row => SqlRowStore.Text(row, "table_name") == tableName) != 1) return;
        var target = MetadataRepository.DecodeRow<TableMetadata>(targetRow);
        if (target.IsFunctionTable == 1) return;

        var candidates = pages.Where(row => SqlRowStore.Id(row, "config_table_id") == tableId && IsDictionaryPage(row))
            .Select(row => SqlRowStore.Id(row)).ToArray();
        var columns = new Dictionary<string, ColumnMetadata>(StringComparer.Ordinal);
        foreach (var column in await ConfigurationPageQueryRules.ReadColumnsAsync(store, project, tableId, target, token))
            columns.Add(column.ColumnName, column);
        var projected = candidates.ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal));
        foreach (var batch in candidates.Chunk(1000))
        {
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_page_id", batch, scope, token);
            foreach (var mapping in mappings.Where(mapping => ConfigurationSelectionRules.PublishesDisplay(mapping)))
                projected[SqlRowStore.Id(mapping, "config_page_id")].Add(SqlRowStore.Text(mapping, "config_column_id"));
        }
        var deletedPages = deletingPage ? new HashSet<long> { pageId } : null;
        var survivingOwners = pages.Where(row => deletedPages?.Contains(SqlRowStore.Id(row)) != true)
            .Select(row => SqlRowStore.Text(row, "config_table_id")).ToHashSet(StringComparer.Ordinal);
        var removed = removedColumnId is { } removedId
            ? columns.Values.SingleOrDefault(column => column.Id == removedId.ToString(CultureInfo.InvariantCulture)) : null;
        if (removedColumnId is not null && (removed is null || removed.ColumnName == "id" || !projected[pageId].Contains(removed.Id))) return;
        var subject = $"级联候选页 {pageId}（{tableName}）";
        await ConfigurationControlReferences.RequireUnusedAsync(store, project, "CascadeTree",
            (source, overlay) => Task.FromResult(survivingOwners.Contains(source.ConfigTableId) &&
                NeedsDictionaryPage(overlay ?? source.ControlDetail, source) ? subject : null), token,
            deletedPages: deletedPages, requireActivePageOwner: true);

        bool NeedsDictionaryPage(string detail, ColumnMetadata source)
        {
            if (ReadTargetNodes(detail, source) is not { } parsed) return false;
            for (var index = 0; index < parsed.Nodes.Length; index++)
            {
                var node = parsed.Nodes[index];
                if (StringValue(node, "table") != tableName) continue;
                var name = StringValue(node, "nameField");
                if (string.IsNullOrWhiteSpace(name)) name = "name";
                var parent = !parsed.CrossTable || index > 0 ? StringValue(node, "parentField") : null;
                if (!ReadsColumn(projected[pageId], name) || !ReadsColumn(projected[pageId], parent)) continue;
                var unique = candidates.All(candidate => candidate == pageId ||
                    !ReadsColumn(projected[candidate], name) || !ReadsColumn(projected[candidate], parent));
                if (unique && (removed is null || RemovesRequiredProjection(node, removed, name, parent))) return true;
            }
            return false;
        }

        bool ReadsColumn(HashSet<string> fields, string? name) =>
            name is null || columns.TryGetValue(name, out var column) && (name == "id" || fields.Contains(column.Id));

        bool RemovesRequiredProjection(JsonObject node, ColumnMetadata column, string name, string? parent)
        {
            var order = ConfigurationSortRules.Fields(StringValue(node, "orderBy") ?? "");
            var joinedOrder = target.IsRongyu == 0 && target.IsView == 0 && IsJoinColumn(column) &&
                order.Any(field => field == column.ColumnName || field == ConfigurationRelationConditions.FormPropertyName(column.ColumnName));
            if (column.ColumnName != name && column.ColumnName != parent && !joinedOrder) return false;
            // 另一可读级联可随原页回执提供自己的层位，不以显式映射断定投影消失。
            return !columns.Values.Any(other => other.Id != column.Id && other.ControlKind == "CascadeTree" &&
                projected[pageId].Contains(other.Id) && CrossTableStorageColumns.ContainsPathField(other, column.ColumnName));
        }
    }

    /// <summary>与候选生成一致，排除显式精确管理页和依赖父参数的页面。</summary>
    private static bool IsDictionaryPage(IReadOnlyDictionary<string, object?> page) =>
        !HasExactRange(page) && HasParentScope(page) is false;

    private static bool HasExactRange(IReadOnlyDictionary<string, object?> page) =>
        !string.IsNullOrWhiteSpace(SqlRowStore.Text(page, "exact_data_manage_match_field"));

    /// <summary>返回空表示旧表达式无法证明资格，保存时由原数据条件校验提供具体提示。</summary>
    private static bool? HasParentScope(IReadOnlyDictionary<string, object?> page)
    {
        try
        {
            var condition = SqlRowStore.Text(page, "where_sql");
            return FixedConditionPlan.ReadVariableReferences(condition).Any(variable =>
                variable.Equals("parentId", StringComparison.OrdinalIgnoreCase) ||
                variable.Equals("parent_id", StringComparison.OrdinalIgnoreCase));
        }
        catch (ArgumentException) { return null; }
    }
}
