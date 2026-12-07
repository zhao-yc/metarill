using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>在原页面保存及字段事务中核对固定查询的配置；复杂关系路径仍由生成器证明。</summary>
internal static class ConfigurationPageQueryRules
{
    /// <summary>保存同页的排序及数据条件，沿同一批锁定字段校验；空值沿原清空规则。</summary>
    internal static async Task RequireValidAsync(SqlRowStore store, long project, long tableId, TableMetadata table,
        string order, string definition, bool fromTable, CancellationToken token)
    {
        var hasOrder = !string.IsNullOrWhiteSpace(order);
        var hasCondition = !string.IsNullOrWhiteSpace(definition);
        if (table.IsFunctionTable == 1)
        {
            if (hasOrder) throw new BusinessRuleException("功能表没有记录列表，不能设置页面默认排序。");
            if (hasCondition && definition.Trim() != ConfigurationPageDefaults.ProjectCondition)
                throw new BusinessRuleException("功能表没有记录列表，不能设置页面数据条件。");
            return;
        }
        if (!hasOrder && !hasCondition) return;
        if (!MetadataValidation.IsSortExpression(order))
            throw new BusinessRuleException("页面默认排序只能填写字段名及可选的 ASC 或 DESC。");
        var columns = await ReadColumnsAsync(store, project, tableId, table, token);
        if (hasOrder) ConfigurationSortRules.RequireFields(columns, order, "页面默认");
        if (!hasCondition) return;
        // 原反查建页先留项目范围草稿。有项目字段时照常校验，缺失时由原编辑入口明确调整后才能生成。
        if (fromTable && table.IsView == 0 && definition == ConfigurationPageDefaults.ProjectCondition &&
            columns.All(column => column.ColumnName != "yz_project_id")) return;
        RequireCondition(definition, columns);
    }

    /// <summary>页面条件共用生成器的固定语法及类型转换，不执行原表达式。</summary>
    private static void RequireCondition(string definition, ColumnMetadata[] fieldsByName)
    {
        var columns = fieldsByName.ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        try
        {
            RequireTerms(FixedConditionPlan.Compile(definition, columns.Keys).Terms, columns);
        }
        catch (Exception error) when (error is not BusinessRuleException && error is (ArgumentException or InvalidOperationException or NotSupportedException))
        {
            throw InvalidCondition();
        }
    }

    /// <summary>保存或字段类型变更共用固定比较验证，项目和父键保留原标量类型要求。</summary>
    private static void RequireTerms(IEnumerable<FixedConditionTerm> terms, IReadOnlyDictionary<string, ColumnMetadata> columns)
    {
        var conditions = new List<FixedConditionTerm>();
        foreach (var term in terms)
        {
            var column = columns[term.Field];
            if (column.LogicalType.Equals("json", StringComparison.OrdinalIgnoreCase) ||
                ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind))
                throw InvalidCondition();
            if (!IsIdentityScope(term, column)) conditions.Add(term);
        }
        var fields = conditions.Select(term => term.Field).Distinct(StringComparer.Ordinal)
            .ToDictionary(field => field, field => columns[field].LogicalType, StringComparer.Ordinal);
        var fixedTerms = FixedConditionPlan.Compile(string.Join(" AND ", conditions.Select(term => term.ToDefinition())), fields.Keys);
        _ = FixedConditionSqlPlan.Compile(fixedTerms, fields);
    }

    /// <summary>身份范围变量只允许等值且绑定原指定字段，账号值仍从生成应用的认证上下文获取。</summary>
    private static bool IsIdentityScope(FixedConditionTerm term, ColumnMetadata column)
    {
        if (!term.Values.Any(value => value.Kind == FixedConditionValueKind.Variable)) return false;
        if (term.Comparison != FixedConditionComparison.Equal || term.Values.Count != 1)
            throw InvalidCondition();
        var variable = term.Values[0].Text.ToLowerInvariant();
        if (variable is "current_yz_project_id" or "parent_id" or "parentid")
        {
            if ((column.ColumnName == "yz_project_id") != (variable == "current_yz_project_id") || !HasIdentityType(column))
                throw InvalidCondition();
            return true;
        }
        if (!AccountConditionVariables.IsPageField(variable, column.ColumnName) || !IsAccountColumn(column))
            throw InvalidCondition();
        return false;
    }

    /// <summary>按生成器的字段扩展规则对比变更前后，保护页面和候选的查询及显示引用。</summary>
    internal static async Task RequireRetainedDerivedColumnsAsync(SqlRowStore store, long project, long tableId,
        RecordMutationValidation change, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project };
        var tableRow = (await store.ReadForUpdateAsync("config_table",
            new Dictionary<string, object?> { ["id"] = tableId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (tableRow is null) return;
        var table = MetadataRepository.DecodeRow<TableMetadata>(tableRow);
        var rows = await store.ReadForUpdateAsync("config_column", scope, token);
        var index = rows.FindIndex(row => SqlRowStore.Id(row) == change.RecordId);
        if (index < 0) return;
        var declared = rows.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
        var declaredIds = declared.Select(column => column.Id).ToHashSet(StringComparer.Ordinal);
        var before = QueryableColumns(table, declared);
        var derived = before.Where(column => !declaredIds.Contains(column.Id)).ToArray();
        var source = declared[index];
        var implicitField = ConfigurationFieldVisibilityRules.ImplicitRuleField(table, source, declared);
        var affectsCrossTable = source.ControlKind == "CascadeTree" && CrossTableStorageColumns.DictionaryLevels(source).Count > 0 ||
            source.ControlKind == "List" && declared.Any(column => column.ControlKind == "CascadeTree" &&
                CrossTableStorageColumns.ContainsPathField(column, source.ColumnName));
        if (derived.Length == 0 && implicitField is null && !affectsCrossTable) return;

        var replacement = new Dictionary<string, object?>(rows[index]);
        foreach (var (key, value) in change.ScopeValues) replacement[key] = value;
        var newDeclared = declared.ToList();
        var removesOwner = change.Operation == RecordMutationOperation.Delete || SqlRowStore.Id(replacement, "config_table_id") != tableId;
        if (removesOwner)
            newDeclared.RemoveAt(index);
        else
        {
            var column = MetadataRepository.DecodeRow<ColumnMetadata>(replacement);
            column.LogicalType = MetadataColumnTypePolicy.Resolve(column.ColumnName, column.LogicalType, column.ColumnType,
                creating: false, logicalSubmitted: change.SubmittedFields.Contains("logical_type"),
                physicalSubmitted: change.SubmittedFields.Contains("column_type"), allowTextCascadeLeaf: column.ControlKind == "CascadeTree",
                allowInt32FormParameter: table.IsFunctionTable == 1,
                allowInt32CascadeParent: await ConfigurationCascadeRules.CanKeepInt32ParentAsync(store, project, column, token),
                crossScalarIdentifierType: await ConfigurationJoinRules.ReadCrossScalarIdentifierTypeAsync(store, project, column, token));
            newDeclared[index] = column;
        }

        // 自动名称随关系控件发布，表字段变更也须检查使用该投影的原显隐和只读规则。
        if (implicitField is { } display && (removesOwner ||
            ConfigurationFieldVisibilityRules.ImplicitRuleField(table, newDeclared[index], newDeclared)?.Name != display.Name))
            await ConfigurationFieldVisibilityRules.RequireRetainedImplicitNameAfterColumnChangeAsync(store, project,
                tableId, change.RecordId, source, display, rows, removesOwner, token);
        if (derived.Length == 0 && !affectsCrossTable) return;
        var after = QueryableColumns(table, newDeclared).ToDictionary(column => column.ColumnName, StringComparer.OrdinalIgnoreCase);
        if (affectsCrossTable)
        {
            var ruleColumns = rows.ToList();
            if (removesOwner) ruleColumns.RemoveAt(index);
            else ruleColumns[index] = replacement;
            await ConfigurationCascadeRules.RequireRetainedCrossTableFormRulesAsync(store, project, table, declared,
                newDeclared, before.ToDictionary(column => column.ColumnName, StringComparer.Ordinal), after,
                ruleColumns, removesOwner ? source.Id : null, token);
        }
        if (derived.Length == 0) return;
        var affected = derived.Where(column => !after.TryGetValue(column.ColumnName, out var next) || next.ColumnName != column.ColumnName ||
            next.LogicalType != column.LogicalType || next.ControlKind != column.ControlKind || IsJoined(next) != IsJoined(column))
            .Select(column => column.ColumnName).ToHashSet(StringComparer.Ordinal);
        if (affected.Count == 0) return;
        var fields = before.Select(column => column.ColumnName).ToArray();
        var pages = await store.ReadForUpdateAsync("config_page", scope, token);
        foreach (var page in pages)
        {
            var order = SqlRowStore.Text(page, "order_by");
            if (ConfigurationSortRules.FindLostReference(order, fields, after.Values.Select(column => column.ColumnName), affected) is { } lost)
                throw new BusinessRuleException($"页面 {SqlRowStore.Text(page, "id")} 的默认排序正在使用自动字段 {lost}，请先调整排序。");
            var condition = SqlRowStore.Text(page, "where_sql");
            if (string.IsNullOrWhiteSpace(condition)) continue;
            FixedConditionPlan syntax;
            try { syntax = FixedConditionPlan.Compile(condition, fields); }
            catch (ArgumentException) { continue; }
            foreach (var term in syntax.Terms.Where(term => affected.Contains(term.Field)))
            {
                if (!after.ContainsKey(term.Field))
                    throw new BusinessRuleException($"页面 {SqlRowStore.Text(page, "id")} 的数据条件正在使用自动字段 {term.Field}，请先调整条件。");
                try { RequireTerms([term], after); }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    throw new BusinessRuleException($"页面 {SqlRowStore.Text(page, "id")} 的数据条件与自动字段 {term.Field} 的新类型不兼容，请先调整条件。");
                }
            }
        }
        // 来源定义本身被移除或改写时，由其保存入口校验新定义，其它候选仍须保留原引用。
        var replacesControl = removesOwner || declared[index].ControlKind != newDeclared[index].ControlKind ||
            change.SubmittedFields.Contains("control_detail");
        var targets = new DerivedConditionTargets(fields, affected, replacesControl ? declared[index].Id : null);
        await new ConfigurationRelationConditionChange(store, project, table, after, null, token, targets).RequireCompatibleAsync();
    }

    /// <summary>按变更后在当前事务中的列定义复核已用的条件，仅检查此次变更所涉及的比较项。</summary>
    internal static async Task RequireValidAfterColumnShapeChangeAsync(SqlRowStore store, long project, long tableId,
        IReadOnlyDictionary<string, ColumnMetadata> columns, string name, CancellationToken token)
    {
        var pages = (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token))
            .Where(page => !string.IsNullOrWhiteSpace(SqlRowStore.Text(page, "where_sql"))).ToArray();
        if (pages.Length == 0) return;
        foreach (var page in pages)
        {
            FixedConditionPlan syntax;
            try { syntax = FixedConditionPlan.Compile(SqlRowStore.Text(page, "where_sql"), columns.Keys); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                // 不可解析的旧配置仍由页面编辑或生成入口报告。
                continue;
            }
            if (!syntax.Fields.Contains(name, StringComparer.Ordinal)) continue;
            try { RequireTerms(syntax.Terms.Where(term => term.Field == name), columns); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                throw new BusinessRuleException($"页面 {SqlRowStore.Text(page, "id")} 的数据条件与字段 {name} 的新类型不兼容，请先调整条件。");
            }
        }
    }

    /// <summary>排序和数据条件共用活动页面的锁定快照，只将实际字段引用视为占用。</summary>
    internal static async Task RequireUnusedColumnAsync(SqlRowStore store, long project, long tableId,
        string columnName, CancellationToken token)
    {
        var filter = new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project };
        var pages = await store.ReadForUpdateAsync("config_page", filter, token);
        foreach (var page in pages)
        {
            var order = SqlRowStore.Text(page, "order_by");
            if (MetadataValidation.IsSortExpression(order) &&
                ConfigurationSortRules.Fields(order).Any(field => ConfigurationSortRules.MatchesColumnName(columnName, field)))
                throw InUse(page, "默认排序");
        }
        var conditionalPages = pages.Where(page => !string.IsNullOrWhiteSpace(SqlRowStore.Text(page, "where_sql"))).ToArray();
        if (conditionalPages.Length == 0) return;
        var row = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
            { ["id"] = tableId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (row is null) return;
        var table = MetadataRepository.DecodeRow<TableMetadata>(row);
        if (table.IsFunctionTable == 1) return;
        var fields = (await ReadColumnsAsync(store, project, tableId, table, token)).Select(column => column.ColumnName).ToArray();
        foreach (var page in conditionalPages)
        {
            FixedConditionPlan plan;
            try { plan = FixedConditionPlan.Compile(SqlRowStore.Text(page, "where_sql"), fields); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                // 不以无法编译的历史配置阻碍无关字段维护。
                continue;
            }
            if (plan.Fields.Contains(columnName, StringComparer.Ordinal)) throw InUse(page, "数据条件");
        }

        BusinessRuleException InUse(IReadOnlyDictionary<string, object?> page, string usage) =>
            new($"页面 {SqlRowStore.Text(page, "id")} 的{usage}正在使用字段 {columnName}，请先调整引用。");
    }

    /// <summary>沿同表元数据派生逻辑列，排除生成模型不可查询的虚拟及纯布局字段。</summary>
    internal static async Task<ColumnMetadata[]> ReadColumnsAsync(SqlRowStore store, long project, long tableId,
        TableMetadata table, CancellationToken token) =>
        QueryableColumns(table, await ReadDeclaredColumnsAsync(store, project, tableId, token));

    /// <summary>原物理字段与自动查询投影使用同一份当前读。</summary>
    internal static async Task<ColumnMetadata[]> ReadDeclaredColumnsAsync(SqlRowStore store, long project, long tableId,
        CancellationToken token)
    {
        var rows = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        return rows.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
    }

    /// <summary>页面与下拉条件复用生成模型可引用的表字段定义。</summary>
    internal static ColumnMetadata[] QueryableColumns(TableMetadata table, IEnumerable<ColumnMetadata> declared) =>
        RelationStorageColumns.Expand(table, declared)
            .Where(column => column.IsVirtualColumn == 0 && !MetadataStoragePolicy.IsLayoutField(table, column.ControlKind, IsJoined(column)))
            .ToArray();

    /// <summary>认证归属来源只能限定真实标量，不能借联接、凭据或数组扩展当前身份范围。</summary>
    internal static bool IsAccountColumn(ColumnMetadata column) =>
        column.ColumnName != "yz_project_id" && !IsJoined(column) && !ExactDataManageValues.IsSensitiveField(column.ColumnName) &&
        column.ControlKind is not ("FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CheckBoxList" or "MultiList") &&
        HasIdentityType(column);

    /// <summary>页面身份条件绑定整数或文本 ID，类型沿生成查询的范围参数。</summary>
    internal static bool HasIdentityType(ColumnMetadata column) =>
        column.LogicalType.ToLowerInvariant() is ("id" or "long" or "bigint" or "int64" or "integer" or "int" or "int32" or "string" or "text" or "varchar");

    private static BusinessRuleException InvalidCondition() => new("页面数据条件无效，请核对字段、比较值及账号或父级变量。");

    private static bool IsJoined(ColumnMetadata column) => column.Extra.TryGetValue("isJoinColumn", out var join) &&
        (join.ValueKind == JsonValueKind.True || join.ToString() == "1");
}
