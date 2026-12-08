using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

internal static partial class ConfigurationCascadeRules
{
    /// <summary>保护唯一候选、原下拉共用条件和级联缓存已发布的项目与账号归属。</summary>
    internal static async Task RequireUnchangedDictionaryPageScopeAsync(SqlRowStore store, long project, long pageId,
        IReadOnlyDictionary<string, object?> original, IReadOnlyDictionary<string, object?> current, CancellationToken token)
    {
        var wasDictionary = IsDictionaryPage(original);
        var parent = HasParentScope(current);
        var isDictionary = !HasExactRange(current) && parent is false;
        if (!wasDictionary && isDictionary)
            await RequireSafeDictionaryTransitionAsync(store, project, pageId, token, activatingPage: current);
        if (wasDictionary && (HasExactRange(current) || parent is true))
            await RequireUnusedDictionaryPageAsync(store, project, pageId, token);
        var before = SqlRowStore.Text(original, "where_sql");
        var after = SqlRowStore.Text(current, "where_sql");
        var conditionChanged = before != after;
        // 精确匹配字段也参与真实父范围的发布证明，单改该字段也须复核原功能表。
        var checkFunctionParent = parent is true && HasParentScope(original) is true &&
            (conditionChanged || SqlRowStore.Text(original, "exact_data_manage_match_field") !=
                SqlRowStore.Text(current, "exact_data_manage_match_field"));
        if (parent is null || !conditionChanged && !checkFunctionParent) return;
        var checkList = conditionChanged && wasDictionary && isDictionary && !string.IsNullOrWhiteSpace(before);
        var beforeVariables = conditionChanged ? ConditionVariables(before) : [];
        var afterVariables = conditionChanged ? ConditionVariables(after) : [];
        const string projectVariable = "current_yz_project_id";
        // 字典或来源页改变项目范围时，现有名称副本仍须能从真实业务行确定归属。
        var changesProjectScope = beforeVariables.Contains(projectVariable, StringComparer.OrdinalIgnoreCase) !=
            afterVariables.Contains(projectVariable, StringComparer.OrdinalIgnoreCase);
        var checkCache = changesProjectScope || beforeVariables.Any(AccountConditionVariables.IsSupported) ||
            afterVariables.Any(AccountConditionVariables.IsSupported);
        var checkDerivedCondition = conditionChanged && isDictionary && !string.IsNullOrWhiteSpace(after);
        if (checkList || checkCache || checkDerivedCondition || checkFunctionParent)
            await RequirePublishedConditionsAsync(store, project, pageId, current, checkList, checkCache, checkDerivedCondition,
                changesProjectScope, checkFunctionParent, token);
    }

    /// <summary>在配置写入前用同一锁读目录比较新旧发布证明。</summary>
    private static async Task RequirePublishedConditionsAsync(SqlRowStore store, long project, long pageId,
        IReadOnlyDictionary<string, object?> current, bool checkList, bool checkCache, bool checkDerivedCondition, bool changesProjectScope,
        bool checkFunctionParent, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var row = (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>(scope)
            { ["id"] = pageId }, token)).SingleOrDefault();
        if (row is null) return;
        var targetId = SqlRowStore.Id(row, "config_table_id");
        var listRows = checkList ? await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>(scope)
            { ["control_kind"] = "List", ["link_config_table_id"] = targetId }, token) : [];
        var lists = listRows
            .Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToLookup(column => column.ConfigTableId, StringComparer.Ordinal);
        // 外层常量比较也可能启用内层账号筛选，先用当前表字段确认实际引用了派生条件。
        if (!checkCache && checkDerivedCondition)
            checkCache = await UsesDerivedDictionaryConditionAsync(store, project, targetId, SqlRowStore.Text(current, "where_sql"), token);
        if (lists.Count == 0 && !checkCache &&
            (!checkFunctionParent || (await store.ReadForUpdateAsync("config_table",
                new Dictionary<string, object?>(scope) { ["is_function_table"] = 1 }, token)).Count == 0))
            return;

        var previous = await ReadConditionCatalogAsync(store, project, token);
        // 用同一份归一后的提交快照核对父条件、精确匹配字段及同时保存的页面设置。
        var candidate = new Dictionary<string, object?>(row);
        foreach (var (key, value) in current) candidate[key] = value;
        var changedPage = MetadataRepository.DecodeRow<PageMetadata>(candidate);
        var target = previous.ConfigTables.SingleOrDefault(table => table.Id == changedPage.ConfigTableId);
        if (target is null) return;
        var updated = WithPages(previous, previous.ConfigPages.Select(page => page.Id == changedPage.Id ? changedPage : page));
        if (checkCache && CacheConflicts(previous, updated, changedPage).FirstOrDefault() is { } issue)
        {
            var dependentPage = changedPage.ConfigTableId != issue.Cascade.ConfigTableId && changedPage.Id != issue.Dictionary.Id ? changedPage.Id : null;
            throw CacheOwnershipError(issue.Cascade, issue.Dictionary, issue.CrossTable, changesProjectScope, dependentPage);
        }
        if (checkFunctionParent)
        {
            var originalPage = previous.ConfigPages.Single(page => page.Id == changedPage.Id);
            ConfigurationFunctionFormRules.RequireDictionaryPageParents(previous, updated, target, originalPage, changedPage);
        }
        if (lists.Count > 0)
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

    /// <summary>只识别当前非冗余字典真实声明的逻辑级联和联接字段，完整归属由回填计划证明。</summary>
    private static async Task<bool> UsesDerivedDictionaryConditionAsync(SqlRowStore store, long project, long tableId,
        string condition, CancellationToken token)
    {
        var row = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
            { ["id"] = tableId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (row is null || MetadataRepository.DecodeRow<TableMetadata>(row) is not { IsRongyu: 0, IsView: 0, IsFunctionTable: 0 } table)
            return false;
        var columns = await ConfigurationPageQueryRules.ReadColumnsAsync(store, project, tableId, table, token);
        var fields = columns.ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        try
        {
            var syntax = FixedConditionPlan.Compile(condition, fields.Keys);
            return syntax.Fields.Any(field => CascadeTreeStorageColumns.IsLogicalNameField(table, columns, field) ||
                CrossTableStorageColumns.IsLogicalPathField(table, columns, field) || IsJoinColumn(fields[field]));
        }
        catch (ArgumentException)
        {
            // 语法或字段无效时，沿用原页面校验的错误提示。
            return false;
        }
    }

    /// <summary>保存新来源页前比较锁定的目录。只有从表建页的默认条件可继承已证明的账号等值。</summary>
    internal static async Task<string?> CheckNewCascadeSourcePageAsync(SqlRowStore store, long project, TableMetadata source,
        IReadOnlyDictionary<string, object?> row, bool fromTable, CancellationToken token)
    {
        if (source.IsRongyu != 1 || source.IsView != 0 || source.IsFunctionTable != 0) return null;
        var controls = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
        {
            ["yz_project_id"] = project, ["config_table_id"] = SqlRowStore.Id(row, "config_table_id"), ["control_kind"] = "CascadeTree"
        }, token);
        if (controls.Count == 0) return null;
        var current = await ReadConditionCatalogAsync(store, project, token);
        var created = current.ConfigPages.Single(page => page.Id == SqlRowStore.Text(row, "id"));
        var previous = WithPages(current, current.ConfigPages.Where(page => page.Id != created.Id));
        var original = previous.ConfigPages.FirstOrDefault(page => page.ConfigTableId == source.Id);
        if (original is null) return null;
        var conflicts = CacheConflicts(previous, current, created, sourceOnly: true).ToArray();
        if (conflicts.Length == 0) return null;
        if (!fromTable)
        {
            var conflict = conflicts[0];
            throw CacheOwnershipError(conflict.Cascade, conflict.Dictionary, conflict.CrossTable, conflict.AccountVariables.Count == 0);
        }

        // 原页面各有自己的常量条件，新页只继承使表级名称副本成立的同一组物理账号等值。
        var required = conflicts.SelectMany(issue => issue.AccountVariables).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = MetadataStoragePolicy.ForTable(previous, source).PhysicalColumns.Select(column => column.ColumnName).ToArray();
        var accountTerms = FixedConditionPlan.Compile(original.WhereSql, columns).Terms.Where(term =>
            term.Comparison == FixedConditionComparison.Equal && term.Values.Count == 1 &&
            term.Values[0].Kind == FixedConditionValueKind.Variable && required.Contains(term.Values[0].Text));
        var defaults = GlobalCrossTableTarget.Declared(source) && !columns.Contains("yz_project_id") &&
            created.WhereSql == ConfigurationPageDefaults.ProjectCondition ? "" : created.WhereSql;
        created.WhereSql = string.Join(" AND ", accountTerms.Select(term => term.ToDefinition()).Prepend(defaults)
            .Where(condition => !string.IsNullOrWhiteSpace(condition)).Distinct(StringComparer.Ordinal));
        if (CacheConflicts(previous, current, created, sourceOnly: true).FirstOrDefault() is { } issue)
            throw CacheOwnershipError(issue.Cascade, issue.Dictionary, issue.CrossTable, issue.AccountVariables.Count == 0);
        return created.WhereSql;
    }

    /// <summary>读取锁定的项目目录，业务节点键也保留其发布的唯一索引证明。</summary>
    internal static async Task<MetadataCatalog> ReadConditionCatalogAsync(SqlRowStore store, long project, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        return new()
        {
            YzProjectId = project.ToString(CultureInfo.InvariantCulture),
            ConfigTables = await Read<TableMetadata>("config_table"), ConfigColumns = await Read<ColumnMetadata>("config_column"),
            ConfigPages = await Read<PageMetadata>("config_page"), ConfigPageColumns = await Read<PageColumnMetadata>("config_page_column"),
            YzAdminTypes = await Read<AdminTypeMetadata>("yz_admin_type"),
            ConfigIndexes = await Read<JsonElement>("config_index"), ConfigIndexColumns = await Read<JsonElement>("config_index_column")
        };

        async Task<List<T>> Read<T>(string table) =>
            (await store.ReadForUpdateAsync(table, scope, token)).Select(MetadataRepository.DecodeRow<T>).ToList();
    }

    /// <summary>复制页面时字段可能先于校验写入，旧目录只保留原有页面及其字段投影。</summary>
    private static MetadataCatalog WithPages(MetadataCatalog catalog, IEnumerable<PageMetadata> pages)
    {
        var selected = pages.ToList();
        var ids = selected.Select(page => page.Id).ToHashSet(StringComparer.Ordinal);
        return new()
        {
            YzProjectId = catalog.YzProjectId, ConfigTables = catalog.ConfigTables, ConfigColumns = catalog.ConfigColumns,
            ConfigPageColumns = catalog.ConfigPageColumns.Where(field => ids.Contains(field.ConfigPageId)).ToList(),
            YzAdminTypes = catalog.YzAdminTypes, ConfigPages = selected,
            ConfigIndexes = catalog.ConfigIndexes, ConfigIndexColumns = catalog.ConfigIndexColumns
        };
    }

    /// <summary>新增或改绑冗余级联控件时，使用当前目录和本次字段核对归属，允许字典仍在配置中。</summary>
    internal static async Task RequireCascadeCacheBindingAsync(SqlRowStore store, TableMetadata owner, ColumnMetadata control,
        CancellationToken token, IReadOnlyCollection<ColumnMetadata>? pending = null)
    {
        if (owner.IsRongyu != 1 || owner.IsView != 0 || owner.IsFunctionTable != 0 ||
            ReadTargetNodes(control.ControlDetail, control) is not { } definition) return;

        var catalog = await ReadConditionCatalogAsync(store, long.Parse(owner.YzProjectId, CultureInfo.InvariantCulture), token);
        var source = catalog.ConfigTables.SingleOrDefault(table => table.Id == owner.Id);
        if (source is null) return;
        catalog.ConfigColumns.RemoveAll(column => column.Id == control.Id);
        catalog.ConfigColumns.AddRange(pending ?? [control]);
        if (FindPublishedCacheOwnershipConflict(catalog, source, control, definition.CrossTable) is { } failure)
        {
            var dictionary = catalog.ConfigPages.Single(page => page.Id == failure.PageId);
            throw CacheOwnershipError(control, dictionary, definition.CrossTable, changesProjectScope: failure.ProjectScope);
        }
    }

    /// <summary>以控件定义确定真实字典和回填计划，配置入口共用两类级联的语义。</summary>
    private static (string PageId, bool ProjectScope)? FindPublishedCacheOwnershipConflict(
        MetadataCatalog catalog, TableMetadata source, ColumnMetadata control, bool crossTable) =>
        crossTable ? RedundantSharedParents.FindPublishedCacheOwnershipConflict(catalog, source, control)
            : SelfTreeCache.FindPublishedCacheOwnershipConflict(catalog, source, control);

    private sealed record CacheScopeConflict(ColumnMetadata Cascade, PageMetadata Dictionary,
        IReadOnlySet<string> AccountVariables, bool CrossTable);

    /// <summary>提示可以定位到受影响的来源字段、实际候选页和内层字典页。</summary>
    private static BusinessRuleException CacheOwnershipError(ColumnMetadata cascade, PageMetadata dictionary, bool crossTable,
        bool changesProjectScope = false, string? dependentPage = null) =>
        new($"字段 {cascade.ColumnName} 正在使用{(crossTable ? "跨表" : "自树")}候选页 {dictionary.Id}{(dependentPage is null ? "" : $"（关联字典页 {dependentPage}）")} 的{(changesProjectScope ? "项目归属或账号归属" : "账号归属")}，请先调整来源页与字典页的数据条件。");

    /// <summary>修改来源或字典页后，检查已发布级联缓存仍能从来源行确定归属。</summary>
    private static IEnumerable<CacheScopeConflict> CacheConflicts(
        MetadataCatalog previous, MetadataCatalog updated, PageMetadata changedPage, bool sourceOnly = false)
    {
        foreach (var cascade in previous.ConfigColumns.Where(column => column.ControlKind == "CascadeTree" &&
            (!sourceOnly || column.ConfigTableId == changedPage.ConfigTableId)))
        {
            if (ReadTargetNodes(cascade.ControlDetail, cascade) is not { } parsed ||
                previous.ConfigTables.SingleOrDefault(table => table.Id == cascade.ConfigTableId) is not { IsRongyu: 1 } source ||
                !previous.ConfigPages.Any(page => page.ConfigTableId == source.Id)) continue;

            if (parsed.CrossTable)
            {
                if (PublishedCrossConditions(previous, source, cascade) is not { } published) continue;
                if (changedPage.ConfigTableId != source.Id && !published.Dictionaries.Contains(changedPage.Id) &&
                    !published.Dependencies.Contains(changedPage.Id)) continue;
                if (PublishedCrossConditions(updated, source, cascade) is not null) continue;
                var pageId = published.Dictionaries.Contains(changedPage.Id) ? changedPage.Id : published.Dictionaries[0];
                var pages = published.Dictionaries.Concat(published.Dependencies).ToHashSet(StringComparer.Ordinal);
                yield return new(cascade, previous.ConfigPages.Single(page => page.Id == pageId), Accounts(previous, pages), CrossTable: true);
                continue;
            }

            var node = parsed.Nodes[0];
            if (previous.ConfigTables.SingleOrDefault(table => table.TableName == StringValue(node, "table")) is not { } target) continue;
            var nameField = StringValue(node, "nameField");
            var name = previous.ConfigColumns.SingleOrDefault(column => column.ConfigTableId == target.Id &&
                string.Equals(column.ColumnName, string.IsNullOrWhiteSpace(nameField) ? "name" : nameField, StringComparison.OrdinalIgnoreCase));
            if (name is null || StringValue(node, "parentField") is not { Length: > 0 } parent) continue;
            var direct = changedPage.ConfigTableId == source.Id || changedPage.ConfigTableId == target.Id;
            if (CanMaintain(previous) is not { } original) continue;
            if (changedPage.ConfigTableId != source.Id && original.Page.Id != changedPage.Id &&
                !original.Dependencies.Contains(changedPage.Id)) continue;
            if (CanMaintain(updated) is not null) continue;
            var relevant = original.Dependencies.Append(original.Page.Id).ToHashSet(StringComparer.Ordinal);
            yield return new(cascade, original.Page, Accounts(previous, relevant), CrossTable: false);

            (PageMetadata Page, IReadOnlySet<string> Dependencies)? CanMaintain(MetadataCatalog catalog)
            {
                try
                {
                    var page = CrossTableStorageColumns.DictionaryListPage(catalog, target, name, parent);
                    if (page is null || !direct && !SelfTreeCache.HasScopedPage(catalog, page.Id)) return null;
                    var retainPage = GlobalCrossTableTarget.Declared(target) || GlobalCrossTableTarget.Declared(source) ||
                        CascadeTreeStorageColumns.DeclaresAlternateNodeKey(cascade) || SelfTreeCache.IsPublishedStoredName(catalog, target, name) ||
                        !MetadataStoragePolicy.ForTable(catalog, target).IsPhysical(name) ||
                        SelfTreeCache.UsesWholePath(catalog, source, page.Id, name.Id);
                    var proof = SelfTreeCache.Compile(catalog, source.Id, cascade.Id, retainPage ? page.Id : null);
                    return (page, SelfTreeCache.CompileNestedConditionPages(catalog, proof));
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
                {
                    // 旧无效配置仍可修复。只阻止此次保存使原本可用的缓存失去归属。
                    return null;
                }
            }
        }
    }

    /// <summary>旧无效配置仍可修复。仅保护修改前能编译的跨表维护计划。</summary>
    private static (IReadOnlyList<string> Dictionaries, IReadOnlySet<string> Dependencies)? PublishedCrossConditions(
        MetadataCatalog catalog, TableMetadata source, ColumnMetadata cascade)
    {
        try { return RedundantSharedParents.CompilePublishedCacheConditions(catalog, source, cascade); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        { return null; }
    }

    /// <summary>默认建页只继承实际依赖的账号等值，常量继续由该来源页独立配置。</summary>
    private static IReadOnlySet<string> Accounts(MetadataCatalog catalog, IReadOnlySet<string> pages) =>
        catalog.ConfigPages.Where(page => pages.Contains(page.Id)).SelectMany(page => ConditionVariables(page.WhereSql))
            .Where(AccountConditionVariables.IsSupported).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>保护当前级联所需的唯一字典页及其读出字段，同次删除的页面覆盖不参与。</summary>
    internal static Task RequireUnusedDictionaryPageAsync(SqlRowStore store, long project, long pageId,
        CancellationToken token, long? removedColumnId = null, bool deletingPage = false) =>
        RequireSafeDictionaryTransitionAsync(store, project, pageId, token, removedColumnId, deletingPage);

    /// <summary>新增和复制按完成后的页面核对字典，即使空页也可能发布实体主键。</summary>
    internal static Task RequireNewDictionaryPageAsync(SqlRowStore store, long project, long pageId, CancellationToken token) =>
        RequireSafeDictionaryTransitionAsync(store, project, pageId, token, newPage: true);

    /// <summary>页面换入新表时按新归属和数据条件判断候选资格。</summary>
    internal static Task RequireMovedDictionaryPageAsync(SqlRowStore store, long project, long pageId,
        IReadOnlyDictionary<string, object?> updated, CancellationToken token) =>
        IsDictionaryPage(updated)
            ? RequireSafeDictionaryTransitionAsync(store, project, pageId, token, activatingPage: updated)
            : Task.CompletedTask;

    /// <summary>以保存后的整组可读字段核对级联资格，避免多列同时开放绕过唯一候选检查。</summary>
    internal static Task RequireUniqueDictionaryProjectionAsync(SqlRowStore store, long project, long pageId,
        IReadOnlySet<long> publishing, CancellationToken token, IReadOnlySet<long>? hiding = null) =>
        publishing.Count == 0 ? Task.CompletedTask :
            RequireSafeDictionaryTransitionAsync(store, project, pageId, token, publishing: publishing, hiding: hiding);

    /// <summary>锁定当前字典投影，保护原候选及新开放候选的回填归属。</summary>
    private static async Task RequireSafeDictionaryTransitionAsync(SqlRowStore store, long project, long pageId,
        CancellationToken token, long? removedColumnId = null, bool deletingPage = false,
        IReadOnlyDictionary<string, object?>? activatingPage = null, IReadOnlySet<long>? publishing = null,
        IReadOnlySet<long>? hiding = null, bool newPage = false)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var pages = await store.ReadForUpdateAsync("config_page", scope, token);
        var page = pages.SingleOrDefault(row => SqlRowStore.Id(row) == pageId);
        if (page is null || activatingPage is null && !IsDictionaryPage(page)) return;
        var tableId = SqlRowStore.Id(activatingPage?.ContainsKey("config_table_id") == true ? activatingPage : page, "config_table_id");
        var introducingCandidate = newPage || activatingPage is not null || publishing is not null;
        var candidates = pages.Where(row => SqlRowStore.Id(row, "config_table_id") == tableId && IsDictionaryPage(row))
            .Select(row => SqlRowStore.Id(row)).ToArray();
        var tables = await store.ReadForUpdateAsync("config_table", scope, token);
        var targetRow = tables.SingleOrDefault(row => SqlRowStore.Id(row) == tableId);
        if (targetRow is null) return;
        var tableName = SqlRowStore.Text(targetRow, "table_name");
        if (tables.Count(row => SqlRowStore.Text(row, "table_name") == tableName) != 1) return;
        var target = MetadataRepository.DecodeRow<TableMetadata>(targetRow);
        if (target.IsFunctionTable == 1) return;

        var projectionPages = activatingPage is not null ? candidates.Append(pageId).Distinct().ToArray() : candidates;
        var columns = new Dictionary<string, ColumnMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in await ConfigurationPageQueryRules.ReadColumnsAsync(store, project, tableId, target, token))
            columns.Add(column.ColumnName, column);
        var projected = projectionPages.ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal));
        var pageMappings = new List<Dictionary<string, object?>>();
        foreach (var batch in projectionPages.Chunk(1000))
        {
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_page_id", batch, scope, token);
            if (introducingCandidate && batch.Contains(pageId))
                pageMappings.AddRange(mappings.Where(mapping => SqlRowStore.Id(mapping, "config_page_id") == pageId));
            foreach (var mapping in mappings.Where(mapping => ConfigurationSelectionRules.PublishesDisplay(mapping)))
                projected[SqlRowStore.Id(mapping, "config_page_id")].Add(SqlRowStore.Text(mapping, "config_column_id"));
        }
        var effectiveProjection = new HashSet<string>(projected[pageId], StringComparer.Ordinal);
        if (hiding is not null) effectiveProjection.ExceptWith(hiding.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        if (publishing is not null) effectiveProjection.UnionWith(publishing.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        var deletedPages = deletingPage ? new HashSet<long> { pageId } : null;
        var survivingOwners = pages.Where(row => deletedPages?.Contains(SqlRowStore.Id(row)) != true)
            .Select(row => SqlRowStore.Id(row) == pageId
                ? tableId.ToString(CultureInfo.InvariantCulture) : SqlRowStore.Text(row, "config_table_id"))
            .ToHashSet(StringComparer.Ordinal);
        var removed = removedColumnId is { } removedId
            ? columns.Values.SingleOrDefault(column => column.Id == removedId.ToString(CultureInfo.InvariantCulture)) : null;
        if (removedColumnId is not null && (removed is null || removed.ColumnName == "id" || !projected[pageId].Contains(removed.Id))) return;
        await ConfigurationControlReferences.RequireUnusedAsync(store, project, "CascadeTree",
            (source, overlay) => Task.FromResult(survivingOwners.Contains(source.ConfigTableId)
                ? Conflict(source, overlay) : null), token,
            deletedPages: deletedPages, requireActivePageOwner: true);
        if (newPage || activatingPage is not null || publishing is not null && !effectiveProjection.SetEquals(projected[pageId]))
        {
            var updatedPage = new Dictionary<string, object?>(page);
            if (activatingPage is not null)
            {
                updatedPage["config_table_id"] = tableId;
                updatedPage["where_sql"] = activatingPage["where_sql"];
                updatedPage["exact_data_manage_match_field"] = activatingPage["exact_data_manage_match_field"];
            }
            await RequireNewPublishedCacheOwnershipAsync(store, project, updatedPage, pageMappings, effectiveProjection,
                columns.Values, newPage, token);
        }

        string? Conflict(ColumnMetadata source, string? overlay)
        {
            if (ReadTargetNodes(overlay ?? source.ControlDetail, source) is not { } parsed) return null;
            IReadOnlyList<CrossTableDictionaryLevel> baseline = [];
            if (overlay is not null && parsed.CrossTable && source.IsVirtualColumn == 0 && !IsJoinColumn(source) &&
                tables.SingleOrDefault(row => SqlRowStore.Text(row, "id") == source.ConfigTableId) is { } owner &&
                MetadataRepository.DecodeRow<TableMetadata>(owner) is { IsRongyu: 0, IsView: 0, IsFunctionTable: 0 } &&
                CrossTableStorageColumns.KeepsDefinition(source.ControlDetail, overlay, allowPageRoleAliases: true, allowPageNames: true))
                baseline = CrossTableStorageColumns.DictionaryLevels(source);

            for (var index = 0; index < parsed.Nodes.Length; index++)
            {
                var node = parsed.Nodes[index];
                if (StringValue(node, "table") != tableName) continue;
                var name = StringValue(node, "nameField");
                if (string.IsNullOrWhiteSpace(name)) name = "name";
                var parent = !parsed.CrossTable || index > 0 ? StringValue(node, "parentField") : null;
                if (index < baseline.Count && !baseline[index].NameField.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    // 页面名称只依赖表级已绑定的字典页。其他页可发布同名，仍须保留实际页的投影。
                    if (!introducingCandidate && candidates.Where(candidate =>
                            ReadsColumn(projected[candidate], baseline[index].NameField) &&
                            ReadsColumn(projected[candidate], parent)).Take(2).ToArray() is [var bound] &&
                        bound == pageId && ReadsColumn(projected[pageId], name) &&
                        (removed is null || RemovesRequiredProjection(node, removed, name, parent)))
                        return $"级联候选页 {pageId}（{tableName}）";
                    continue;
                }
                if (introducingCandidate)
                {
                    if (!ReadsColumn(effectiveProjection, name) || !ReadsColumn(effectiveProjection, parent) ||
                        !newPage && activatingPage is null && ReadsColumn(projected[pageId], name) && ReadsColumn(projected[pageId], parent)) continue;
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
            name is null || columns.TryGetValue(name, out var column) && (column.ColumnName == "id" || fields.Contains(column.Id));

        bool RemovesRequiredProjection(JsonObject node, ColumnMetadata column, string name, string? parent)
        {
            var joinedOrder = target.IsRongyu == 0 && target.IsView == 0 && IsJoinColumn(column) &&
                ConfigurationSortRules.ReferencesField(StringValue(node, "orderBy") ?? "", column.ColumnName, caseInsensitiveColumns: true);
            if (!string.Equals(column.ColumnName, name, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(column.ColumnName, parent, StringComparison.OrdinalIgnoreCase) && !joinedOrder) return false;
            // 另一可读级联可随原页回执提供自己的层位，不以显式映射断定投影消失。
            return !columns.Values.Any(other => other.Id != column.Id && other.ControlKind == "CascadeTree" &&
                projected[pageId].Contains(other.Id) && CrossTableStorageColumns.ContainsPathField(other, column.ColumnName));
        }
    }

    /// <summary>比较保存前和本次完整投影，只拦截新出现的归属问题，原有草稿仍可分步补齐。</summary>
    private static async Task RequireNewPublishedCacheOwnershipAsync(SqlRowStore store, long project,
        Dictionary<string, object?> page, IReadOnlyList<Dictionary<string, object?>> pageMappings,
        IReadOnlySet<string> projection, IEnumerable<ColumnMetadata> columns, bool newPage, CancellationToken token)
    {
        var previous = await ReadConditionCatalogAsync(store, project, token);
        var sources = previous.ConfigTables.Where(table => table.IsRongyu == 1 && table.IsView == 0 && table.IsFunctionTable == 0)
            .ToDictionary(table => table.Id, StringComparer.Ordinal);
        var changedPage = MetadataRepository.DecodeRow<PageMetadata>(page);
        var updated = WithPages(previous, previous.ConfigPages.Select(candidate => candidate.Id == changedPage.Id ? changedPage : candidate));
        updated.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == changedPage.Id);
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mapping in pageMappings)
        {
            var id = SqlRowStore.Text(mapping, "config_column_id");
            mapped.Add(id);
            var field = new Dictionary<string, object?>(mapping);
            if (ConfigurationSelectionRules.PublishesDisplay(mapping) != projection.Contains(id))
            {
                field["is_in_grid"] = projection.Contains(id) ? 1 : 0;
                field["is_in_edit"] = 0;
            }
            updated.ConfigPageColumns.Add(MetadataRepository.DecodeRow<PageColumnMetadata>(field));
        }
        foreach (var column in columns.Where(column => projection.Contains(column.Id) && !mapped.Contains(column.Id)))
            updated.ConfigPageColumns.Add(new()
            {
                Id = "draft-projection-" + column.Id, YzProjectId = updated.YzProjectId, ConfigPageId = changedPage.Id,
                ConfigColumnId = column.Id, ColumnName = column.ColumnName, IsShow = 1, IsEdit = 0
            });

        // 新页和复制的映射已写入当前事务，旧发布状态须排除本次新增页。
        if (newPage)
            previous = WithPages(previous, previous.ConfigPages.Where(candidate => candidate.Id != changedPage.Id));

        foreach (var control in previous.ConfigColumns.Where(column => column.ControlKind == "CascadeTree"))
        {
            if (!sources.TryGetValue(control.ConfigTableId, out var source) ||
                ReadTargetNodes(control.ControlDetail, control) is not { } definition ||
                FindPublishedCacheOwnershipConflict(updated, source, control, definition.CrossTable) is not { } failure ||
                FindPublishedCacheOwnershipConflict(previous, source, control, definition.CrossTable) is not null) continue;
            var dictionary = updated.ConfigPages.Single(candidate => candidate.Id == failure.PageId);
            throw CacheOwnershipError(control, dictionary, definition.CrossTable, changesProjectScope: failure.ProjectScope);
        }
    }

    /// <summary>与候选生成一致，排除显式精确管理页和依赖父参数的页面。</summary>
    private static bool IsDictionaryPage(IReadOnlyDictionary<string, object?> page) =>
        !HasExactRange(page) && HasParentScope(page) is false;

    private static bool HasExactRange(IReadOnlyDictionary<string, object?> page) =>
        !string.IsNullOrWhiteSpace(SqlRowStore.Text(page, "exact_data_manage_match_field"));

    /// <summary>解析实际条件变量，普通文本不触发归属检查；非法表达式由原数据条件校验报告。</summary>
    private static IReadOnlyList<string> ConditionVariables(string condition)
    {
        try { return FixedConditionPlan.ReadVariableReferences(condition); }
        catch (ArgumentException) { return []; }
    }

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
