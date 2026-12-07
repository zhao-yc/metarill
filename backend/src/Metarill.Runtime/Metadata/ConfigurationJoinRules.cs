using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>配置页和字段共用发布联接的事务目录及编译校验。</summary>
internal static class ConfigurationJoinRules
{
    /// <summary>在项目事务中核对同层标量投影所用的真实字典编号，普通外键不采用此类型证明。</summary>
    internal static async Task<string?> ReadCrossScalarIdentifierTypeAsync(SqlRowStore store, long project,
        ColumnMetadata projection, CancellationToken token)
    {
        if (projection.IsVirtualColumn != 0 || !ConfigurationReferenceRules.IsJoinColumn(projection) ||
            !projection.ColumnName.EndsWith("_id", StringComparison.Ordinal) || MetadataNames.IsSystemColumn(projection.ColumnName) ||
            projection.ControlKind is not ("" or "Text") || projection.LinkConfigTableId.Length > 0 ||
            projection.Extra.GetValueOrDefault("linkConfigPageId").ToString().Length > 0 ||
            projection.Extra.GetValueOrDefault("joinTable").ToString().Length > 0 ||
            RelationStorageColumns.ReadJoinPath(projection).Split('.') is not [var prefix, var member] ||
            !MetadataValidation.IsIdentifier(prefix) || !MetadataValidation.IsIdentifier(member)) return null;

        var ownerId = MetadataWorkbenchRules.ParseId(projection.ConfigTableId);
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var owner = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>(scope)
            { ["id"] = ownerId }, token)).SingleOrDefault();
        if (owner is null || MetadataRepository.DecodeRow<TableMetadata>(owner) is not { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 })
            return null;

        var sourceColumns = await ReadColumns(ownerId);
        var levels = sourceColumns.Where(column => column.ControlKind == "CascadeTree" && column.IsVirtualColumn == 0 &&
                !ConfigurationReferenceRules.IsJoinColumn(column) && column.LogicalType is ("int32" or "int64" or "string"))
            .SelectMany(CrossTableStorageColumns.DictionaryLevels).Where(level =>
                CrossTableStorageColumns.MatchesJoinLayer(prefix, level.Prefix) &&
                projection.ColumnName.Equals(level.Prefix + "_" + member, StringComparison.OrdinalIgnoreCase))
            .Distinct().ToArray();
        if (levels is not [var level]) return null;

        var targets = await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>(scope)
            { ["table_name"] = level.Table }, token);
        if (targets.Count != 1) return null;
        var target = MetadataRepository.DecodeRow<TableMetadata>(targets[0]);
        if (target is not { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 } || target.TableName != level.Table) return null;

        var fields = target.Id == projection.ConfigTableId ? sourceColumns : await ReadColumns(SqlRowStore.Id(targets[0]));
        var members = fields.Where(column => column.ColumnName.Equals(member, StringComparison.OrdinalIgnoreCase)).ToArray();
        return members is [var value] && value.LogicalType is ("int32" or "string") &&
            GlobalPhysicalRelationValue.IsScalar(MetadataStoragePolicy.Compile(target, fields), target, value)
            ? value.LogicalType : null;

        async Task<ColumnMetadata[]> ReadColumns(long table) =>
            (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>(scope)
                { ["config_table_id"] = table }, token)).Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
    }

    /// <summary>新页已在事务中插入。移除该页重建写前目录，再复核加入后的名称回填。</summary>
    internal static async Task<string?> CheckNewPageAsync(SqlRowStore store, long project, TableMetadata owner, long pageId,
        bool fromTable, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var rows = await store.ReadForUpdateAsync("config_column", scope, token);
        if (!rows.Any(row => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_join_column")) == 1)) return null;
        var catalog = await ReadCatalogAsync(store, project, rows, token);
        var id = pageId.ToString(CultureInfo.InvariantCulture);
        var pageIndex = catalog.ConfigPages.FindIndex(page => page.Id == id);
        if (pageIndex < 0) throw new InvalidOperationException("新增页面未出现在同一事务的项目目录。");
        var created = catalog.ConfigPages[pageIndex];
        catalog.ConfigPages.RemoveAt(pageIndex);
        var tables = catalog.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var candidates = FindPageConsumers(catalog, tables, owner.Id);
        if (candidates.Length == 0) return null;

        await LoadPlanInputsAsync(store, catalog, project, token);
        var currentFields = catalog.ConfigPageColumns;
        catalog.ConfigPageColumns = currentFields.Where(field => field.ConfigPageId != id).ToList();
        var published = candidates.Where(column => CanCompile(catalog, tables, column)).ToArray();
        if (published.Length == 0) return null;
        var sourcePages = catalog.ConfigPages.Where(page => page.ConfigTableId == owner.Id).ToArray();
        catalog.ConfigPages.Insert(pageIndex, created);
        catalog.ConfigPageColumns = currentFields;

        if (Invalidated() is not { } invalid) return null;
        var source = sourcePages.FirstOrDefault(page => page.YzAdminTypeId == created.YzAdminTypeId) ?? sourcePages.FirstOrDefault();
        if (fromTable && owner.IsRongyu == 1 && source is not null &&
            published.Any(column => column.ConfigTableId == owner.Id) &&
            InheritConditions(catalog, owner, source, created, () => Invalidated() is null) is { } inherited)
            return inherited;

        throw Conflict(tables, invalid, "新增页面");

        ColumnMetadata? Invalidated() => published.FirstOrDefault(column => !CanCompile(catalog, tables, column));
    }

    /// <summary>从表建页补足已证明的物理账号等值。逐项用实际回填编译器核对需要保留的条件。</summary>
    private static string? InheritConditions(MetadataCatalog catalog, TableMetadata owner, PageMetadata source,
        PageMetadata created, Func<bool> canCompile)
    {
        var members = RelationStorageColumns.Expand(owner, catalog.ConfigColumns.Where(column => column.ConfigTableId == owner.Id))
            .Select(column => column.ColumnName).ToArray();
        var physical = MetadataStoragePolicy.ForTable(catalog, owner).PhysicalColumns
            .Select(column => column.ColumnName).ToHashSet(StringComparer.Ordinal);
        var initial = created.WhereSql;
        if (initial == ConfigurationPageDefaults.ProjectCondition && GlobalCrossTableTarget.Declared(owner) &&
            !physical.Contains("yz_project_id"))
            initial = "";
        var existing = FixedConditionPlan.Compile(initial, members).Terms.Select(term => term.ToDefinition()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var account = FixedConditionPlan.Compile(source.WhereSql, members).Terms
            .Where(term => physical.Contains(term.Field) && term.Comparison == FixedConditionComparison.Equal &&
                term.Values is [{ Kind: FixedConditionValueKind.Variable } value] && AccountConditionVariables.IsSupported(value.Text))
            .Select(term => term.ToDefinition()).Distinct(StringComparer.OrdinalIgnoreCase).Where(term => !existing.Contains(term)).ToList();
        if (account.Count == 0) return null;
        created.WhereSql = Condition();
        if (!canCompile()) return null;
        for (var index = account.Count - 1; index >= 0; index--)
        {
            var term = account[index];
            account.RemoveAt(index);
            created.WhereSql = Condition();
            if (!canCompile()) account.Insert(index, term);
        }
        return Condition();

        string Condition() => string.Join(" AND ", account.Prepend(initial).Where(term => !string.IsNullOrWhiteSpace(term)));
    }

    /// <summary>同时发现本表的联接以及可能从该表选择默认目标页的联接。</summary>
    internal static ColumnMetadata[] FindPageConsumers(MetadataCatalog catalog, IReadOnlyDictionary<string, TableMetadata> tables, string owner)
    {
        var consumers = ConfigurationReferenceRules.FindRelationConsumers(catalog.ConfigColumns, tables,
            catalog.ConfigPages.ToDictionary(page => page.Id, StringComparer.Ordinal),
            new(ConfigurationRelationReferenceKind.Table, owner));
        return catalog.ConfigColumns.Where(column => ConfigurationReferenceRules.IsJoinColumn(column) &&
            (column.ConfigTableId == owner || consumers.Contains(column.Id))).ToArray();
    }

    /// <summary>检查实际使用的目标页，以及移除全局来源页后继续使用的名称副本。</summary>
    internal static async Task<ColumnMetadata?> CheckPageRemovalAsync(SqlRowStore store, MetadataCatalog catalog,
        IReadOnlyDictionary<string, TableMetadata> tables, long project, string pageId, CancellationToken token)
    {
        var page = catalog.ConfigPages.SingleOrDefault(item => item.Id == pageId);
        if (page is null) return null;
        var candidates = FindPageConsumers(catalog, tables, page.ConfigTableId)
            .Where(column => tables[column.ConfigTableId].IsRongyu == 1).ToArray();
        if (candidates.Length == 0) return null;
        await LoadPlanInputsAsync(store, catalog, project, token);
        foreach (var column in candidates)
        {
            try
            {
                if (NonRedundantReads.JoinRefreshUsesPage(catalog, tables[column.ConfigTableId], column, pageId))
                    return column;
            }
            catch (Exception error) when (Unpublished(error))
            {
                // 历史无效草稿无法证明实际发布页，继续检查其他使用方。
            }
        }

        var owner = tables[page.ConfigTableId];
        if (owner.IsRongyu == 1 && GlobalCrossTableTarget.Declared(owner) &&
            catalog.ConfigPages.Any(other => other.ConfigTableId == owner.Id && other.Id != pageId))
        {
            // 模拟页面及所属映射的整笔软删，避免剩余总览退回到无法编译的表级字典。
            RequirePreservedPlans(catalog, tables, candidates, () =>
            {
                catalog.ConfigPages.Remove(page);
                catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == pageId);
            }, "删除来源页面");
        }
        return null;
    }

    /// <summary>用单次或整批保存后的映射复核名称联接，含字典页实际开放的派生值和物理副本。</summary>
    internal static async Task RequirePageFieldChangesAsync(SqlRowStore store, long project,
        IReadOnlyDictionary<string, PageColumnMetadata?> replacements, CancellationToken token)
    {
        if (replacements.Count == 0) return;
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var rows = await store.ReadForUpdateAsync("config_column", scope, token);
        if (!rows.Any(row => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_join_column")) == 1)) return;
        var catalog = await ReadCatalogAsync(store, project, rows, token);
        await LoadPlanInputsAsync(store, catalog, project, token);

        var previous = catalog.ConfigPageColumns.Where(field => replacements.ContainsKey(field.Id)).ToArray();
        var affected = previous.Select(field => field.ConfigColumnId)
            .Concat(replacements.Values.OfType<PageColumnMetadata>().Select(field => field.ConfigColumnId)).ToHashSet(StringComparer.Ordinal);
        var removedProjections = previous.Where(field => Visible(field) &&
            (replacements[field.Id] is not { } next || !Visible(next) ||
                next.ConfigPageId != field.ConfigPageId || next.ConfigColumnId != field.ConfigColumnId))
            .Select(field => field.ConfigColumnId).ToHashSet(StringComparer.Ordinal);
        var references = catalog.ConfigColumns.Where(column =>
            affected.Contains(column.Id) && column.ControlKind is "List" or "SelectPage" ||
            removedProjections.Contains(column.Id) && ConfigurationReferenceRules.IsJoinColumn(column)).ToArray();
        if (references.Length == 0) return;
        var tables = catalog.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var pages = catalog.ConfigPages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        var consumers = references.SelectMany(reference => ConfigurationReferenceRules.FindRelationConsumers(catalog.ConfigColumns,
            tables, pages, new(ConfigurationRelationReferenceKind.Column, reference.Id))).ToHashSet(StringComparer.Ordinal);
        var candidates = catalog.ConfigColumns.Where(column => consumers.Contains(column.Id) &&
            ConfigurationReferenceRules.IsJoinColumn(column)).ToArray();
        RequirePreservedPlans(catalog, tables, candidates, () => catalog.ConfigPageColumns = catalog.ConfigPageColumns
            .Where(field => !replacements.ContainsKey(field.Id)).Concat(replacements.Values.OfType<PageColumnMetadata>()).ToList(),
            "页面字段配置修改");

        static bool Visible(PageColumnMetadata field) => field.IsVisibleInGrid() || field.IsVisibleInEdit();
    }

    /// <summary>只保护修改前能编译的联接，允许继续修复历史未发布的配置。</summary>
    internal static void RequirePreservedPlans(MetadataCatalog catalog, IReadOnlyDictionary<string, TableMetadata> tables,
        IReadOnlyList<ColumnMetadata> candidates, Action applyChange, string subject)
    {
        var published = candidates.Where(column => CanCompile(catalog, tables, column)).ToArray();
        if (published.Length == 0) return;
        var displayTypes = published.ToDictionary(column => column.Id, DisplayType, StringComparer.Ordinal);
        applyChange();
        var updated = catalog.ConfigColumns.ToDictionary(column => column.Id, StringComparer.Ordinal);
        foreach (var column in published)
            if (!CanCompile(catalog, tables, updated[column.Id]) ||
                displayTypes[column.Id] is { } type && DisplayType(updated[column.Id]) != type)
                throw Conflict(tables, column, subject);

        // 自动副列随目标定义生成。比较旧物理类型，避免两边同变后误判为兼容。
        string? DisplayType(ColumnMetadata column) =>
            tables[column.ConfigTableId].IsRongyu == 1 && column.ColumnName.EndsWith("_id", StringComparison.Ordinal)
                ? RelationStorageColumns.ForTable(catalog, tables[column.ConfigTableId])
                    .SingleOrDefault(display => display.Id == RelationStorageColumns.JoinDisplayIdPrefix + column.Id)?.LogicalType : null;
    }

    /// <summary>回填和实时读取使用相同的类型判定，此处只识别真实可发布的旧配置。</summary>
    internal static bool CanCompile(MetadataCatalog catalog, IReadOnlyDictionary<string, TableMetadata> tables, ColumnMetadata column)
    {
        try
        {
            NonRedundantReads.RequireJoinProjection(catalog, tables[column.ConfigTableId], column);
            return true;
        }
        catch (Exception error) when (Unpublished(error))
        {
            return false;
        }
    }

    /// <summary>保存与删除沿用同一组目录和编译错误作为未成功发布的依据。</summary>
    private static bool Unpublished(Exception error) =>
        error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException or KeyNotFoundException;

    /// <summary>提示具体受影响的联接来源，便于调整实际配置。</summary>
    private static BusinessRuleException Conflict(IReadOnlyDictionary<string, TableMetadata> tables, ColumnMetadata column, string subject) =>
        new($"{subject}使联接字段 {tables[column.ConfigTableId].TableName}.{column.ColumnName} 的来源、范围或类型失效，请先调整联接配置。");

    /// <summary>从同一项目事务读取实际表、字段和关联页。</summary>
    internal static async Task<MetadataCatalog> ReadCatalogAsync(SqlRowStore store, long project,
        IReadOnlyList<Dictionary<string, object?>> columns, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var tables = (await store.ReadForUpdateAsync("config_table", scope, token)).Select(MetadataRepository.DecodeRow<TableMetadata>).ToList();
        var owners = tables.Select(table => table.Id).ToHashSet(StringComparer.Ordinal);
        var pages = await store.ReadForUpdateAsync("config_page", scope, token);
        return new()
        {
            YzProjectId = project.ToString(CultureInfo.InvariantCulture),
            ConfigTables = tables,
            ConfigColumns = columns.Select(MetadataRepository.DecodeRow<ColumnMetadata>)
                .Where(column => owners.Contains(column.ConfigTableId)).ToList(),
            ConfigPages = pages.Select(MetadataRepository.DecodeRow<PageMetadata>)
                .Where(page => owners.Contains(page.ConfigTableId)).ToList()
        };
    }

    /// <summary>在同一项目锁内载入页级覆盖、身份和唯一键证明。</summary>
    internal static async Task LoadPlanInputsAsync(SqlRowStore store, MetadataCatalog catalog, long project, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        catalog.ConfigPageColumns = await Read<PageColumnMetadata>("config_page_column");
        catalog.YzAdminTypes = await Read<AdminTypeMetadata>("yz_admin_type");
        catalog.ConfigIndexes = await Read<JsonElement>("config_index");
        catalog.ConfigIndexColumns = await Read<JsonElement>("config_index_column");
        async Task<List<T>> Read<T>(string table) =>
            (await store.ReadForUpdateAsync(table, scope, token)).Select(MetadataRepository.DecodeRow<T>).ToList();
    }
}
