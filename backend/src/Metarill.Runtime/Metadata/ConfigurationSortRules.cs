using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Runtime.Metadata;

/// <summary>只核对原配置中的固定排序列。生成器负责实际查询及稳定分页。</summary>
internal static class ConfigurationSortRules
{
    /// <summary>保存时的列名解析沿用生成器支持的物理名和 JSON 驼峰名。</summary>
    internal static void RequireFields(IReadOnlyList<ColumnMetadata> columns, string order, string label)
    {
        foreach (var field in Fields(order))
            if (columns.Count(column => MatchesColumnName(column.ColumnName, field)) != 1)
                throw new BusinessRuleException(label + "排序字段在目标表中不存在或无法唯一确定：" + field);
    }

    /// <summary>只拆分已通过格式检查的排序表达式，保留原列名写法。</summary>
    internal static IEnumerable<string> Fields(string order) => string.IsNullOrWhiteSpace(order) ? [] :
        order.Split(',').Select(term => term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0].Trim('`'));

    internal static bool MatchesColumnName(string column, string field) => column == field || MetadataNames.Camel(column) == field;

}
