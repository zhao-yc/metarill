using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;

namespace Metarill.Runtime.Metadata;

/// <summary>关系控件在配置时共用目标条件语法；发布继续核对实际逻辑读取路径。</summary>
internal static class ConfigurationRelationConditions
{
    /// <summary>固定字段与常量沿生成器语法校验；表单变量对应的实际页面字段和逻辑关系在发布时核验。</summary>
    internal static void RequireValid(TableMetadata table, ColumnMetadata[] fields, string sourceName, string control, string definition)
    {
        if (string.IsNullOrWhiteSpace(definition)) return;
        try
        {
            var columns = fields.ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
            var syntax = FixedConditionPlan.Compile(definition, columns.Keys);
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
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new BusinessRuleException($"字段 {sourceName} 的{control}附加条件无效，请核对目标字段、比较值和变量。");
        }
    }

    /// <summary>表单路径沿原单字段或表名槽；认证、项目及父范围只允许原等值变量。</summary>
    private static void RequireVariable(FixedConditionTerm term, ColumnMetadata column, string variable)
    {
        const string formPrefix = "formParameters.";
        if (variable.StartsWith(formPrefix, StringComparison.Ordinal))
        {
            var path = variable[formPrefix.Length..].Split('.');
            if (path.Length <= 2 && path.All(MetadataValidation.IsIdentifier)) return;
            throw InvalidCondition();
        }
        if (term.Comparison != FixedConditionComparison.Equal || term.Values.Count != 1)
            throw InvalidCondition();
        var valid = variable.ToLowerInvariant() switch
        {
            "current_yz_project_id" => column.ColumnName == "yz_project_id",
            "parent_id" or "parentid" => column.ColumnName != "yz_project_id",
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
