using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>表单变量只从来源表字段解析，批量工作台同时提供本批尚未写入的字段。</summary>
internal sealed record RelationConditionFormScope(TableMetadata Table, IReadOnlyList<ColumnMetadata> Fields);

/// <summary>关系控件在配置时共用目标条件语法；发布继续核对实际逻辑读取路径。</summary>
internal static class ConfigurationRelationConditions
{
    /// <summary>保存时核对固定条件与已声明的来源变量；页面读取权限和完整绑定由生成器核验。</summary>
    internal static async Task RequireValidAsync(SqlRowStore store, long project, TableMetadata table, ColumnMetadata[] fields,
        ColumnMetadata source, string control, string definition, CancellationToken token, RelationConditionFormScope? formScope = null)
    {
        if (string.IsNullOrWhiteSpace(definition)) return;
        Dictionary<string, ColumnMetadata> columns;
        FixedConditionPlan syntax;
        try
        {
            columns = fields.ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
            syntax = FixedConditionPlan.Compile(definition, columns.Keys);
            RequireTypedTerms(table, syntax, columns);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new BusinessRuleException($"字段 {source.ColumnName} 的{control}附加条件无效，请核对目标字段、比较值和变量。");
        }
        if (!syntax.Variables.Any(variable => variable.StartsWith(RelationConditionForm.Prefix, StringComparison.Ordinal))) return;
        formScope ??= await ReadFormScopeAsync(store, project, source.ConfigTableId, token);
        if (formScope is null) return;

        var sourceFields = formScope.Fields.ToLookup(field => FormPropertyName(field.ColumnName), StringComparer.Ordinal);
        foreach (var term in syntax.Terms)
        foreach (var value in term.Values)
        {
            if (value.Kind != FixedConditionValueKind.Variable ||
                !value.Text.StartsWith(RelationConditionForm.Prefix, StringComparison.Ordinal)) continue;
            var path = value.Text[RelationConditionForm.Prefix.Length..].Split('.');
            if (!RelationConditionForm.MatchesOwner(path, formScope.Table.TableName))
                throw new BusinessRuleException($"字段 {source.ColumnName} 的{control}附加条件必须引用当前表的表单属性：{value.Text}。");

            var matches = sourceFields[path[^1]].Take(2).ToArray();
            if (matches.Length > 1)
                throw new BusinessRuleException($"字段 {source.ColumnName} 的{control}附加条件引用了重名的表单属性：{path[^1]}。");
            var formField = matches.FirstOrDefault();
            // 允许分步配置尚未创建的字段，生成前仍须证明所有来源字段已开放。
            if (formField is null) continue;
            if (formField.ColumnName == source.ColumnName) formField = source;
            if (!CanCompareFormField(formField, columns[term.Field]))
                throw new BusinessRuleException($"字段 {source.ColumnName} 的{control}附加条件中，表单字段 {formField.ColumnName} 与目标字段 {term.Field} 类型不兼容。");
        }
    }

    /// <summary>读取当前项目锁定的来源表与已声明字段。</summary>
    private static async Task<RelationConditionFormScope?> ReadFormScopeAsync(SqlRowStore store, long project,
        string tableId, CancellationToken token)
    {
        if (!long.TryParse(tableId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
        var table = (await store.ReadForUpdateAsync("config_table",
            new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (table is null) return null;
        var columns = await store.ReadForUpdateAsync("config_column",
            new Dictionary<string, object?> { ["config_table_id"] = id, ["yz_project_id"] = project }, token);
        return new(MetadataRepository.DecodeRow<TableMetadata>(table), columns.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray());
    }

    /// <summary>配置保存和字段改型使用生成器相同的标量类型比较。</summary>
    internal static bool CanCompareFormField(ColumnMetadata source, ColumnMetadata target) =>
        !ArrayFieldControl.UsesJsonArray(source.LogicalType, source.ControlKind) &&
        RelationConditionForm.TypesMatch(source.LogicalType, target.LogicalType);

    /// <summary>仅下划线的旧数据库标识符没有表单属性，跳过其别名。</summary>
    internal static string FormPropertyName(string name) =>
        MetadataValidation.IsIdentifier(name) && name.Trim('_').Length > 0 ? MetadataNames.Camel(name) : "";

    /// <summary>只重新编译此次改型的目标字段。未关联字段和不可解析的历史条件维持原维护入口。</summary>
    internal static bool HasIncompatibleTargetField(TableMetadata table, IReadOnlyDictionary<string, ColumnMetadata> columns,
        string definition, string name)
    {
        if (string.IsNullOrWhiteSpace(definition)) return false;
        FixedConditionPlan syntax;
        try { syntax = FixedConditionPlan.Compile(definition, columns.Keys); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
        if (!syntax.Fields.Contains(name, StringComparer.Ordinal)) return false;
        try
        {
            var affected = syntax.Terms.Where(term => term.Field == name).Select(term => term.ToDefinition());
            RequireTypedTerms(table, FixedConditionPlan.Compile(string.Join(" AND ", affected), [name]), columns);
            return false;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException) { return true; }
    }

    /// <summary>按解析后的条件校验变量种类、字段可用性和常量类型。</summary>
    private static void RequireTypedTerms(TableMetadata table, FixedConditionPlan syntax, IReadOnlyDictionary<string, ColumnMetadata> columns)
    {
        foreach (var term in syntax.Terms)
        {
            var column = columns[term.Field];
            if (ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind) ||
                table.Id == PlatformRoleCheckboxBinding.ManagerTable && table.TableName == "yz_manager" &&
                column.ColumnName is ("password" or "salt" or "old_password"))
                throw InvalidCondition();
            foreach (var value in term.Values.Where(value => value.Kind == FixedConditionValueKind.Variable))
                RequireVariable(term, column, value.Text);
        }
        _ = FixedConditionSqlPlan.Compile(syntax, syntax.Fields.ToDictionary(field => field, field => columns[field].LogicalType, StringComparer.Ordinal));
    }

    /// <summary>表单路径沿原单字段或表名槽；认证、项目及父范围只允许原等值变量。</summary>
    private static void RequireVariable(FixedConditionTerm term, ColumnMetadata column, string variable)
    {
        if (variable.StartsWith(RelationConditionForm.Prefix, StringComparison.Ordinal))
        {
            var path = variable[RelationConditionForm.Prefix.Length..].Split('.');
            if (path.Length <= 2 && path.All(MetadataValidation.IsIdentifier)) return;
            throw InvalidCondition();
        }
        if (term.Comparison != FixedConditionComparison.Equal || term.Values.Count != 1)
            throw InvalidCondition();
        var valid = variable.ToLowerInvariant() switch
        {
            "current_yz_project_id" => column.ColumnName == "yz_project_id" && ConfigurationPageQueryRules.HasIdentityType(column),
            "parent_id" or "parentid" => column.ColumnName != "yz_project_id" && ConfigurationPageQueryRules.HasIdentityType(column),
            _ => AccountConditionVariables.IsSupported(variable) && ConfigurationPageQueryRules.IsAccountColumn(column)
        };
        if (!valid) throw InvalidCondition();
    }

    private static ArgumentException InvalidCondition() => new("关联控件附加条件无效。");

    /// <summary>只从已识别的语法节点查找原列；无效历史配置由保存和生成处理。</summary>
    internal static bool ReferencesField(string definition, string[] fields, string name)
    {
        if (string.IsNullOrWhiteSpace(definition)) return false;
        try { return FixedConditionPlan.Compile(definition, fields).Fields.Contains(name, StringComparer.Ordinal); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
    }
}
