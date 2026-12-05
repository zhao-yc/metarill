using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Runtime.Metadata;

/// <summary>只核对原配置中的固定排序列。生成器负责实际查询及稳定分页。</summary>
internal static class ConfigurationSortRules
{
    /// <summary>保存时的列名解析沿用生成器支持的物理名和 JSON 驼峰名。</summary>
    internal static void RequireFields(IReadOnlyList<ColumnMetadata> columns, string order, string label,
        bool caseInsensitiveColumns = false)
    {
        foreach (var field in Fields(order))
            if (columns.Count(column => MatchesColumnName(column.ColumnName, field, caseInsensitiveColumns)) != 1)
                throw new BusinessRuleException(label + "排序字段在目标表中不存在或无法唯一确定：" + field);
    }

    /// <summary>只拆分已通过格式检查的排序表达式，保留原列名写法。</summary>
    internal static IEnumerable<string> Fields(string order) => string.IsNullOrWhiteSpace(order) ? [] :
        order.Split(',').Select(term => term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0].Trim('`'));

    /// <summary>引用查询和字段保护只识别原排序格式及有效列名。</summary>
    internal static bool ReferencesField(string order, string column, bool caseInsensitiveColumns = false) =>
        MetadataValidation.IsSortExpression(order) && Fields(order).Any(field =>
            MatchesColumnName(column, field, caseInsensitiveColumns));

    /// <summary>仅报告此次变更导致消失或不再唯一的原排序字段，同时接受物理名和驼峰名。</summary>
    internal static string? FindLostReference(string order, IEnumerable<string> before, IEnumerable<string> after,
        IReadOnlySet<string> affected, bool caseInsensitiveColumns = false)
    {
        if (!MetadataValidation.IsSortExpression(order)) return null;
        foreach (var field in Fields(order))
        {
            var previous = before.Where(name => MatchesColumnName(name, field, caseInsensitiveColumns)).Take(2).ToArray();
            if (previous.Length == 1 && affected.Contains(previous[0]) &&
                after.Where(name => MatchesColumnName(name, field, caseInsensitiveColumns)).Take(2).Count() != 1)
                return field;
        }
        return null;
    }

    /// <summary>原控件可忽略物理列名大小写，JSON 驼峰别名仍按原拼写匹配。全下划线列没有驼峰别名。</summary>
    internal static bool MatchesColumnName(string column, string field, bool caseInsensitiveColumns = false) =>
        string.Equals(column, field, caseInsensitiveColumns ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
        column.Trim('_').Length > 0 && MetadataNames.Camel(column) == field;

}
