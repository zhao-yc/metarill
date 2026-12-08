using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

internal static partial class ConfigurationCascadeRules
{
    /// <summary>已发布的跨表层位随真实页面字段开放，无需为自动列创建独立映射。</summary>
    internal static async Task<bool> PublishesCrossTableFieldAsync(SqlRowStore store, long project, long pageId,
        TableMetadata table, IReadOnlyList<ColumnMetadata> declared, string name, CancellationToken token,
        bool verifiedStoredGlobal = false)
    {
        if (!SupportsCrossTablePageProjection(table) || !declared.Any(column =>
                column.ControlKind == "CascadeTree" && CrossTableStorageColumns.ContainsPathField(column, name)))
            return false;
        if (GlobalCrossTableTarget.Declared(table) && !verifiedStoredGlobal &&
            (!IsStoredGlobalCrossName(table, declared, name) ||
                !await HasPublishedStoredGlobalDictionaryAsync(store, project, pageId, table, token)))
            return false;
        var columns = ConfigurationPageQueryRules.QueryableColumns(table, declared)
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var visible = await ReadVisibleCrossTablePageFieldsAsync(store, project, pageId, token);
        return CrossTableStorageColumns.ProjectedPageFields(declared, columns, visible).Contains(name);
    }

    /// <summary>只对已保存的全局冗余级联名称采用同一发布页校验。</summary>
    internal static bool IsStoredGlobalCrossName(TableMetadata table, IEnumerable<ColumnMetadata> declared, string name) =>
        table.IsRongyu == 1 && GlobalCrossTableTarget.Declared(table) &&
        CrossTableNames(declared).Contains(name, StringComparer.Ordinal);

    /// <summary>锁读当前页，按真实项目、权限及实际 INT 或文本祖先路径核对显示资格。</summary>
    internal static async Task<bool> HasPublishedStoredGlobalDictionaryAsync(SqlRowStore store, long project, long pageId,
        TableMetadata target, CancellationToken token)
    {
        if (target.IsRongyu != 1 || !GlobalCrossTableTarget.Declared(target)) return false;
        var catalog = await ReadConditionCatalogAsync(store, project, token);
        var table = catalog.ConfigTables.SingleOrDefault(item => item.Id == target.Id);
        var pageKey = pageId.ToString(CultureInfo.InvariantCulture);
        var page = catalog.ConfigPages.SingleOrDefault(item => item.Id == pageKey && item.ConfigTableId == target.Id);
        return table is not null && page is not null && HasPublishedStoredGlobalDictionary(catalog, table, page, includeText: true);
    }

    /// <summary>显示名可使用已发布的文本祖先，功能表原 INT 父参数保护继续使用原证明。</summary>
    private static bool HasPublishedStoredGlobalDictionary(MetadataCatalog catalog, TableMetadata table, PageMetadata page,
        bool includeText = false)
    {
        try
        {
            return NonRedundantReads.CompileFunctionStoredInt32Parent(catalog, table, page) is not null ||
                includeText && NonRedundantReads.HasPublishedStoredTextParent(catalog, table, page);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
        {
            // 尚未发布的草稿沿用既有字段检查，生成时仍必须证明完整的父范围。
            return false;
        }
    }

    /// <summary>功能表仍使用父参数时，已有候选绑定须保留可发布的实际父键。</summary>
    private static void RequireStoredFunctionDictionaryParent(MetadataCatalog previous, MetadataCatalog updated,
        TableMetadata target, PageMetadata original, PageMetadata candidate)
    {
        if (!HasPublishedStoredGlobalDictionary(previous, target, original) ||
            HasPublishedStoredGlobalDictionary(updated, target, candidate)) return;

        var forms = previous.ConfigTables.Where(table => table.IsFunctionTable == 1).Select(table => table.Id)
            .ToHashSet(StringComparer.Ordinal);
        var pages = previous.ConfigPages.Where(page => forms.Contains(page.ConfigTableId))
            .ToDictionary(page => page.Id, StringComparer.Ordinal);
        var controls = previous.ConfigColumns.Where(column => forms.Contains(column.ConfigTableId) &&
            column.ControlKind is "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase")
            .ToDictionary(column => column.Id, StringComparer.Ordinal);

        foreach (var field in previous.ConfigPageColumns.Where(field => field.IsVisibleInEdit()))
        {
            if (!pages.TryGetValue(field.ConfigPageId, out var page) ||
                !controls.TryGetValue(field.ConfigColumnId, out var source) || page.ConfigTableId != source.ConfigTableId)
                continue;
            var overlay = field.Extra.GetValueOrDefault("controlDetail").ToString();
            if (ResolveFunctionDictionary(previous, source, overlay)?.Page?.Id == original.Id &&
                !HasAlternateFunctionDictionaryParent(updated, target, candidate, source.ControlKind))
                throw new BusinessRuleException($"功能表页面 {page.Id} 的字段 {source.ColumnName} 正在使用字典页 {original.Id} 的实际父键，请保留有效的父级关联。");
        }
    }

    /// <summary>按原控件及页面覆盖的有效绑定定位字典，旧无效声明留给原配置校验。</summary>
    internal static (TableMetadata Table, PageMetadata? Page, string WhereSql)? ResolveFunctionDictionary(MetadataCatalog catalog,
        ColumnMetadata source, string overlay)
    {
        var linkedPage = source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        try
        {
            if (source.ControlKind == "List")
                return ConfigurationListRules.ReadDefinition(source, overlay) is { } list
                    ? Resolve(list.PageId, ProjectScopedSingleRelationTarget.UsesFixedListCandidates(catalog) ? list.FixedWhere : list.Where,
                        target => (list.TableId.Length == 0 || list.TableId == target.Id) &&
                            (list.TableName.Length == 0 || list.TableName == target.TableName))
                    : null;
            if (source.ControlKind == "MultiCheckBoxDatabase")
            {
                var root = DatabaseCheckboxDefinition.Parse(source.ControlDetail);
                var checkbox = root.WithPageOverride(overlay);
                var (ids, names, _) = checkbox.TargetReferences(source);
                var (rootIds, rootNames, _) = root.TargetReferences(source);
                bool Matches(TableMetadata target) => ids.Concat(rootIds).All(id => id == target.Id) &&
                    names.Concat(rootNames).All(name => name == target.TableName);
                var pageId = checkbox.PageId.Length > 0 ? checkbox.PageId : linkedPage;
                if (pageId.Length > 0) return Resolve(pageId, checkbox.WhereSql, Matches);
                // 旧复选允许只绑定目标表，控件条件仍可提供父值。
                var table = catalog.ConfigTables.SingleOrDefault(target => target.IsFunctionTable == 0 && Matches(target));
                return table is not null ? (table, null, checkbox.WhereSql) : null;
            }
            var mode = SelectionControlDetail.TargetPageType(source.ControlKind);
            if (mode is null) return null;
            var baseline = SelectionControlDetail.Resolve(source.ControlDetail, null, linkedPage);
            var selection = SelectionControlDetail.Resolve(source.ControlDetail, overlay, linkedPage);
            return Resolve(selection.PageId, selection.WhereSql, target => baseline.MatchesTarget(source, selection, target), mode);
        }
        catch (Exception error) when (error is BusinessRuleException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
        {
            return null;
        }

        (TableMetadata, PageMetadata?, string)? Resolve(string pageId, string whereSql, Func<TableMetadata, bool> matches, int? mode = null)
        {
            var page = catalog.ConfigPages.SingleOrDefault(item => item.Id == pageId);
            if (page is null || mode is not null && page.Extra.GetValueOrDefault("type").ToString() != mode.Value.ToString(CultureInfo.InvariantCulture))
                return null;
            var target = catalog.ConfigTables.SingleOrDefault(item => item.Id == page.ConfigTableId);
            return target is { IsFunctionTable: 0 } && matches(target) ? (target, page, whereSql) : null;
        }
    }

    /// <summary>允许改为原控件本就支持的其它真实父键，普通数值字段不能充作父关联。</summary>
    private static bool HasAlternateFunctionDictionaryParent(MetadataCatalog catalog, TableMetadata target, PageMetadata page, string kind)
    {
        try
        {
            if (kind is "MultiSelectPage" or "MultiCheckBoxDatabase")
                return GlobalCrossTableTarget.StoredProjectMultiParent(catalog, target, page,
                    checkbox: kind == "MultiCheckBoxDatabase", allowExact: true) is not null;
            var published = GlobalCrossTableTarget.DeclaresExactSingle(target, page)
                ? GlobalCrossTableTarget.ExactSingleParent(catalog, target, page)
                : GlobalCrossTableTarget.SingleParent(catalog, target, page);
            if (published is not null) return true;
            var condition = FixedConditionPlan.Compile(page.WhereSql, RelationStorageColumns.ForTable(catalog, target)
                .Select(column => column.ColumnName));
            return MultiTargetParentScope.Compile(catalog, target, condition) is not null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
        {
            return false;
        }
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
        declared.Where(CrossTableStorageColumns.CanProjectPageFields)
            .SelectMany(CrossTableStorageColumns.DictionaryLevels).Select(level => level.Prefix + "_name");

    /// <summary>按保存后的发布与详情范围保护级联依赖，返回仍随其它级联控件发布的直接字段。</summary>
    internal static async Task<HashSet<long>> RequireRetainedCrossTablePageDisplayAsync(SqlRowStore store, long project, long pageId,
        IReadOnlySet<long> hiding, IReadOnlySet<long>? publishing, CancellationToken token,
        IEnumerable<ConfigurationButtonVisibilityRules.Definition> buttons, IReadOnlySet<long>? editableAfter = null,
        long? replacementEditableColumn = null)
    {
        if (hiding.Count == 0) return [];
        var pageScope = new Dictionary<string, object?> { ["id"] = pageId, ["yz_project_id"] = project };
        var page = (await store.ReadForUpdateAsync("config_page", pageScope, token)).SingleOrDefault();
        if (page is null) return [];
        var tableId = SqlRowStore.Id(page, "config_table_id");
        pageScope["id"] = tableId;
        var tableRow = (await store.ReadForUpdateAsync("config_table", pageScope, token)).SingleOrDefault();
        if (tableRow is null) return [];
        var table = MetadataRepository.DecodeRow<TableMetadata>(tableRow);
        if (!SupportsCrossTablePageProjection(table)) return [];
        var rows = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        var declared = rows.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
        var cascadeNames = CrossTableNames(declared).ToHashSet(StringComparer.Ordinal);
        if (cascadeNames.Count == 0) return [];
        var columns = ConfigurationPageQueryRules.QueryableColumns(table, declared)
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var mappings = await ReadCrossTablePageMappingsAsync(store, project, pageId, token);
        var before = VisibleMappingIds(mappings);
        var after = new HashSet<string>(before, StringComparer.Ordinal);
        after.ExceptWith(hiding.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        if (publishing is not null) after.UnionWith(publishing.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        var projectedBefore = CrossTableStorageColumns.ProjectedPageFields(declared, columns, before);
        var projectedAfter = CrossTableStorageColumns.ProjectedPageFields(declared, columns, after);
        var retained = rows.Where(row => hiding.Contains(SqlRowStore.Id(row)) &&
                projectedAfter.Contains(SqlRowStore.Text(row, "column_name")))
            .Select(row => SqlRowStore.Id(row)).ToHashSet();
        // 全局逻辑名的独立字段映射不能替代原级联或辅助下拉。
        bool NeedsCascadeProjection(string field) => GlobalCrossTableTarget.IsLogicalCrossName(table, declared, field);
        var lost = LostCrossTableFields(projectedBefore, projectedAfter, columns, after, NeedsCascadeProjection);
        var implicitPage = lost.Any(NeedsCascadeProjection) && (await store.ReadForUpdateAsync("config_page",
            new Dictionary<string, object?> { ["yz_project_id"] = project, ["config_table_id"] = tableId }, token)).Count == 1;
        if (lost.Count > 0)
        {
            // 规则只依赖本页实际输出。批量隐藏规则所在的表单字段后，允许同次移除其依赖。
            if (editableAfter is null)
            {
                var editable = mappings.Where(mapping => ConfigurationFieldVisibilityRules.Edits(mapping))
                    .Select(mapping => SqlRowStore.Id(mapping, "config_column_id")).ToHashSet();
                editable.ExceptWith(hiding);
                if (replacementEditableColumn is long replacement) editable.Add(replacement);
                editableAfter = editable;
            }
            var consumers = rows.Where(row => editableAfter.Contains(SqlRowStore.Id(row))).ToArray();
            RequireUnusedCrossTableFormFields(page, lost, columns, consumers, buttons);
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
        return retained;
    }

    /// <summary>表字段定义更新后，逐页检查原级联层位能否继续由原映射或共享分支发布。</summary>
    internal static async Task RequireRetainedCrossTableFormRulesAsync(SqlRowStore store, long project, TableMetadata table,
        IReadOnlyList<ColumnMetadata> original, IReadOnlyList<ColumnMetadata> replacement,
        IReadOnlyDictionary<string, ColumnMetadata> originalColumns, IReadOnlyDictionary<string, ColumnMetadata> replacementColumns,
        IReadOnlyList<Dictionary<string, object?>> ruleColumns, string? removedMappingColumn, CancellationToken token)
    {
        if (!SupportsCrossTablePageProjection(table)) return;
        var consumers = ruleColumns.Where(row => !string.IsNullOrWhiteSpace(SqlRowStore.Text(row, "visible_condition")))
            .ToDictionary(row => SqlRowStore.Id(row));
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var pageRows = await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>(scope)
            { ["config_table_id"] = MetadataWorkbenchRules.ParseId(table.Id) }, token);
        var buttons = await ConfigurationButtonVisibilityRules.ReadAsync(store, project, pageRows.Select(page => SqlRowStore.Id(page)), token);
        var pages = pageRows.Where(page => consumers.Count > 0 || buttons.Contains(SqlRowStore.Id(page)) ||
                !string.IsNullOrWhiteSpace(SqlRowStore.Text(page, "read_only_condition")))
            .ToDictionary(page => SqlRowStore.Id(page));
        foreach (var ids in pages.Keys.Chunk(1000))
        {
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_page_id", ids, scope, token);
            foreach (var group in mappings.GroupBy(mapping => SqlRowStore.Id(mapping, "config_page_id")))
            {
                var before = VisibleMappingIds(group);
                var projectedBefore = CrossTableStorageColumns.ProjectedPageFields(original, originalColumns, before);
                if (projectedBefore.Count == 0) continue;
                var after = new HashSet<string>(before, StringComparer.Ordinal);
                if (removedMappingColumn is not null) after.Remove(removedMappingColumn);
                var projectedAfter = CrossTableStorageColumns.ProjectedPageFields(replacement, replacementColumns, after);
                var lost = LostCrossTableFields(projectedBefore, projectedAfter, replacementColumns, after,
                    field => GlobalCrossTableTarget.IsLogicalCrossName(table, original, field));
                var editable = group.Where(mapping => ConfigurationFieldVisibilityRules.Edits(mapping))
                    .Select(mapping => consumers.GetValueOrDefault(SqlRowStore.Id(mapping, "config_column_id")))
                    .OfType<Dictionary<string, object?>>();
                RequireUnusedCrossTableFormFields(pages[group.Key], lost, originalColumns, editable, buttons[group.Key]);
            }
        }
    }

    /// <summary>保留仍可由级联或独立映射读取的层位；全局逻辑名称继续要求原级联投影。</summary>
    private static HashSet<string> LostCrossTableFields(IReadOnlySet<string> before, IReadOnlySet<string> after,
        IReadOnlyDictionary<string, ColumnMetadata> columnsAfter, IReadOnlySet<string> visibleAfter,
        Func<string, bool> needsCascadeProjection) =>
        before.Except(after, StringComparer.Ordinal)
            .Where(field => needsCascadeProjection(field) || !columnsAfter.TryGetValue(field, out var column) ||
                column.ColumnName != field || !visibleAfter.Contains(column.Id)).ToHashSet(StringComparer.Ordinal);

    /// <summary>层位丢失时提示原只读条件或仍在详情中的字段规则。</summary>
    private static void RequireUnusedCrossTableFormFields(IReadOnlyDictionary<string, object?> page,
        IEnumerable<string> lost, IReadOnlyDictionary<string, ColumnMetadata> columns,
        IEnumerable<IReadOnlyDictionary<string, object?>> consumers, IEnumerable<ConfigurationButtonVisibilityRules.Definition> buttons)
    {
        foreach (var field in lost)
        {
            var column = columns[field];
            var dependency = new ConfigurationPageReadOnlyRules.ConditionField(field, column.ControlKind, column.LogicalType);
            ConfigurationPageReadOnlyRules.RequireUnusedMapping(page, dependency);
            ConfigurationFieldVisibilityRules.RequireUnusedMapping(page, dependency, consumers);
            ConfigurationButtonVisibilityRules.RequireUnused(buttons, dependency);
        }
    }

    private static bool SupportsCrossTablePageProjection(TableMetadata table) =>
        table is { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 };

    private static async Task<HashSet<string>> ReadVisibleCrossTablePageFieldsAsync(SqlRowStore store, long project,
        long pageId, CancellationToken token) =>
        VisibleMappingIds(await ReadCrossTablePageMappingsAsync(store, project, pageId, token));

    private static Task<List<Dictionary<string, object?>>> ReadCrossTablePageMappingsAsync(SqlRowStore store,
        long project, long pageId, CancellationToken token) =>
        store.ReadForUpdateAsync("config_page_column",
            new Dictionary<string, object?> { ["config_page_id"] = pageId, ["yz_project_id"] = project }, token);

    private static HashSet<string> VisibleMappingIds(IEnumerable<Dictionary<string, object?>> mappings) =>
        mappings.Where(mapping => ConfigurationSelectionRules.PublishesDisplay(mapping))
            .Select(mapping => SqlRowStore.Text(mapping, "config_column_id")).ToHashSet(StringComparer.Ordinal);

}
