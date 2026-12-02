using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

internal static partial class ConfigurationCascadeRules
{
    /// <summary>保护候选资格以及原下拉和级联正在共用的发布条件。</summary>
    internal static Task RequireUnchangedDictionaryPageScopeAsync(SqlRowStore store, long project, long pageId,
        IReadOnlyDictionary<string, object?> original, IReadOnlyDictionary<string, object?> current, CancellationToken token)
    {
        if (!IsDictionaryPage(original))
            return IsDictionaryPage(current)
                ? RequireSafeDictionaryTransitionAsync(store, project, pageId, token, activatingPage: true)
                : Task.CompletedTask;
        var parent = HasParentScope(current);
        if (HasExactRange(current) || parent == true) return RequireUnusedDictionaryPageAsync(store, project, pageId, token);
        var before = SqlRowStore.Text(original, "where_sql");
        var after = SqlRowStore.Text(current, "where_sql");
        // 普通表达式校验继续报告语法错误，无条件旧页没有可失效的重复条件。
        return parent is null || string.IsNullOrWhiteSpace(before) || before == after
            ? Task.CompletedTask : RequireSharedListConditionsAsync(store, project, pageId, after, token);
    }

    /// <summary>在配置写入前用同一锁读目录比较新旧发布证明，只保护实际共用且此前有效的下拉。</summary>
    private static async Task RequireSharedListConditionsAsync(SqlRowStore store, long project, long pageId,
        string condition, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var row = (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>(scope)
            { ["id"] = pageId }, token)).SingleOrDefault();
        if (row is null) return;
        var targetId = SqlRowStore.Id(row, "config_table_id");
        var lists = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>(scope)
            { ["control_kind"] = "List", ["link_config_table_id"] = targetId }, token))
            .Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToLookup(column => column.ConfigTableId, StringComparer.Ordinal);
        if (lists.Count == 0) return;

        var previous = new MetadataCatalog
        {
            YzProjectId = project.ToString(CultureInfo.InvariantCulture),
            ConfigTables = (await store.ReadForUpdateAsync("config_table", scope, token)).Select(MetadataRepository.DecodeRow<TableMetadata>).ToList(),
            ConfigColumns = (await store.ReadForUpdateAsync("config_column", scope, token)).Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToList(),
            ConfigPages = (await store.ReadForUpdateAsync("config_page", scope, token)).Select(MetadataRepository.DecodeRow<PageMetadata>).ToList(),
            ConfigPageColumns = (await store.ReadForUpdateAsync("config_page_column", scope, token)).Select(MetadataRepository.DecodeRow<PageColumnMetadata>).ToList(),
            YzAdminTypes = (await store.ReadForUpdateAsync("yz_admin_type", scope, token)).Select(MetadataRepository.DecodeRow<AdminTypeMetadata>).ToList()
        };
        var changedPage = MetadataRepository.DecodeRow<PageMetadata>(row);
        var target = previous.ConfigTables.SingleOrDefault(table => table.Id == changedPage.ConfigTableId);
        if (target is null) return;
        changedPage.WhereSql = condition;
        var updated = new MetadataCatalog
        {
            YzProjectId = previous.YzProjectId, ConfigTables = previous.ConfigTables, ConfigColumns = previous.ConfigColumns,
            ConfigPageColumns = previous.ConfigPageColumns, YzAdminTypes = previous.YzAdminTypes,
            ConfigPages = previous.ConfigPages.Select(page => page.Id == changedPage.Id ? changedPage : page).ToList()
        };
        await ConfigurationControlReferences.RequireUnusedAsync(store, project, "CascadeTree",
            (cascade, overlay) => Task.FromResult(Conflict(cascade, overlay)), token, requireActivePageOwner: true);

        string? Conflict(ColumnMetadata cascade, string? overlay)
        {
            if (!lists.Contains(cascade.ConfigTableId)) return null;
            var owner = previous.ConfigTables.SingleOrDefault(table => table.Id == cascade.ConfigTableId);
            if (owner is null || owner.IsView != 0 || owner.IsFunctionTable != 0 ||
                !previous.ConfigPages.Any(page => page.ConfigTableId == owner.Id)) return null;
            var slots = ManagedColumns(overlay ?? cascade.ControlDetail, cascade.ColumnName, cascade.LogicalType);
            foreach (var list in lists[owner.Id])
            {
                if (slots.GetValueOrDefault(list.ColumnName)?.Dictionary is not { } layer || layer.Table != target.TableName) continue;
                var name = previous.ConfigColumns.SingleOrDefault(column => column.ConfigTableId == target.Id && column.ColumnName == layer.NameField);
                if (name is not null && Matches(previous, owner, list, layer, name) && !Matches(updated, owner, list, layer, name))
                    return $"级联候选页 {pageId} 的下拉 {list.ColumnName} 发布条件";
            }
            return null;
        }

        bool Matches(MetadataCatalog catalog, TableMetadata owner, ColumnMetadata list, DictionaryLevel layer, ColumnMetadata name)
        {
            try
            {
                var page = CrossTableStorageColumns.DictionaryListPage(catalog, target, name, layer.ParentField);
                return page is not null && page.Id == changedPage.Id &&
                    NonRedundantReads.MatchesCrossTableDictionaryList(catalog, owner, list, target, page, name);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
            {
                // 旧无效声明依然由配置保存和生成报告，不能阻止无关页面的修改。
                return false;
            }
        }
    }

    /// <summary>保护当前级联所需的唯一字典页及其读出字段，同次删除的页面覆盖不参与。</summary>
    internal static Task RequireUnusedDictionaryPageAsync(SqlRowStore store, long project, long pageId,
        CancellationToken token, long? removedColumnId = null, bool deletingPage = false) =>
        RequireSafeDictionaryTransitionAsync(store, project, pageId, token, removedColumnId, deletingPage);

    /// <summary>以保存后的整组可读字段核对级联资格，避免多列同时开放绕过唯一候选检查。</summary>
    internal static Task RequireUniqueDictionaryProjectionAsync(SqlRowStore store, long project, long pageId,
        IReadOnlySet<long> publishing, CancellationToken token, IReadOnlySet<long>? hiding = null) =>
        publishing.Count == 0 ? Task.CompletedTask :
            RequireSafeDictionaryTransitionAsync(store, project, pageId, token, publishing: publishing, hiding: hiding);

    /// <summary>锁定当前字典投影，保护之前能唯一解析的候选。旧歧义仍允许逐步修复。</summary>
    private static async Task RequireSafeDictionaryTransitionAsync(SqlRowStore store, long project, long pageId,
        CancellationToken token, long? removedColumnId = null, bool deletingPage = false,
        bool activatingPage = false, IReadOnlySet<long>? publishing = null, IReadOnlySet<long>? hiding = null)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var pages = await store.ReadForUpdateAsync("config_page", scope, token);
        var page = pages.SingleOrDefault(row => SqlRowStore.Id(row) == pageId);
        if (page is null || !activatingPage && !IsDictionaryPage(page)) return;
        var tableId = SqlRowStore.Id(page, "config_table_id");
        var introducingCandidate = activatingPage || publishing is not null;
        var candidates = pages.Where(row => SqlRowStore.Id(row, "config_table_id") == tableId && IsDictionaryPage(row))
            .Select(row => SqlRowStore.Id(row)).ToArray();
        if (introducingCandidate && candidates.All(candidate => candidate == pageId)) return;
        var tables = await store.ReadForUpdateAsync("config_table", scope, token);
        var targetRow = tables.SingleOrDefault(row => SqlRowStore.Id(row) == tableId);
        if (targetRow is null) return;
        var tableName = SqlRowStore.Text(targetRow, "table_name");
        if (tables.Count(row => SqlRowStore.Text(row, "table_name") == tableName) != 1) return;
        var target = MetadataRepository.DecodeRow<TableMetadata>(targetRow);
        if (target.IsFunctionTable == 1) return;

        var projectionPages = activatingPage ? candidates.Append(pageId).ToArray() : candidates;
        var columns = new Dictionary<string, ColumnMetadata>(StringComparer.Ordinal);
        foreach (var column in await ConfigurationPageQueryRules.ReadColumnsAsync(store, project, tableId, target, token))
            columns.Add(column.ColumnName, column);
        var projected = projectionPages.ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal));
        foreach (var batch in projectionPages.Chunk(1000))
        {
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_page_id", batch, scope, token);
            foreach (var mapping in mappings.Where(mapping => ConfigurationSelectionRules.PublishesDisplay(mapping)))
                projected[SqlRowStore.Id(mapping, "config_page_id")].Add(SqlRowStore.Text(mapping, "config_column_id"));
        }
        var effectiveProjection = new HashSet<string>(projected[pageId], StringComparer.Ordinal);
        if (hiding is not null) effectiveProjection.ExceptWith(hiding.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        if (publishing is not null) effectiveProjection.UnionWith(publishing.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        var deletedPages = deletingPage ? new HashSet<long> { pageId } : null;
        var survivingOwners = pages.Where(row => deletedPages?.Contains(SqlRowStore.Id(row)) != true)
            .Select(row => SqlRowStore.Text(row, "config_table_id")).ToHashSet(StringComparer.Ordinal);
        var removed = removedColumnId is { } removedId
            ? columns.Values.SingleOrDefault(column => column.Id == removedId.ToString(CultureInfo.InvariantCulture)) : null;
        if (removedColumnId is not null && (removed is null || removed.ColumnName == "id" || !projected[pageId].Contains(removed.Id))) return;
        await ConfigurationControlReferences.RequireUnusedAsync(store, project, "CascadeTree",
            (source, overlay) => Task.FromResult(survivingOwners.Contains(source.ConfigTableId)
                ? Conflict(overlay ?? source.ControlDetail, source) : null), token,
            deletedPages: deletedPages, requireActivePageOwner: true);

        string? Conflict(string detail, ColumnMetadata source)
        {
            if (ReadTargetNodes(detail, source) is not { } parsed) return null;
            for (var index = 0; index < parsed.Nodes.Length; index++)
            {
                var node = parsed.Nodes[index];
                if (StringValue(node, "table") != tableName) continue;
                var name = StringValue(node, "nameField");
                if (string.IsNullOrWhiteSpace(name)) name = "name";
                var parent = !parsed.CrossTable || index > 0 ? StringValue(node, "parentField") : null;
                if (introducingCandidate)
                {
                    if (!ReadsColumn(effectiveProjection, name) || !ReadsColumn(effectiveProjection, parent) ||
                        !activatingPage && ReadsColumn(projected[pageId], name) && ReadsColumn(projected[pageId], parent)) continue;
                    var originals = candidates.Where(candidate => candidate != pageId &&
                        ReadsColumn(projected[candidate], name) && ReadsColumn(projected[candidate], parent)).Take(2).ToArray();
                    if (originals is [var existing])
                        return $"级联候选页 {existing}（{tableName}），页面 {pageId} 会造成多个候选页";
                    continue;
                }
                if (!ReadsColumn(projected[pageId], name) || !ReadsColumn(projected[pageId], parent)) continue;
                var unique = candidates.All(candidate => candidate == pageId ||
                    !ReadsColumn(projected[candidate], name) || !ReadsColumn(projected[candidate], parent));
                if (unique && (removed is null || RemovesRequiredProjection(node, removed, name, parent)))
                    return $"级联候选页 {pageId}（{tableName}）";
            }
            return null;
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
