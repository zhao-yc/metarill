using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>只核对原配置中的固定排序列。生成器负责实际查询及稳定分页。</summary>
internal static class ConfigurationSortRules
{
    /// <summary>页面默认排序只能引用本表会参与数据查询的字段。</summary>
    internal static async Task RequirePageOrderAsync(SqlRowStore store, long project, long tableId,
        TableMetadata table, string order, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(order)) return;
        if (table.IsFunctionTable == 1)
            throw new BusinessRuleException("功能表没有记录列表，不能设置页面默认排序。");
        if (!MetadataValidation.IsSortExpression(order))
            throw new BusinessRuleException("页面默认排序只能填写字段名及可选的 ASC 或 DESC。");
        var rows = await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        var columns = RelationStorageColumns.Expand(table, rows.Select(MetadataRepository.DecodeRow<ColumnMetadata>))
            .Where(column => column.IsVirtualColumn == 0 && !IsLayoutField(table, column)).ToArray();
        RequireFields(columns, order, "页面默认");
    }

    /// <summary>目标实体改变前锁读同表的活动页面，检查配置中的实际排序字段引用。</summary>
    internal static async Task RequireUnusedPageOrderColumnAsync(SqlRowStore store, long project, long tableId,
        string columnName, CancellationToken token)
    {
        var pages = await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        foreach (var page in pages)
        {
            var order = SqlRowStore.Text(page, "order_by");
            if (MetadataValidation.IsSortExpression(order) && Fields(order).Any(field => MatchesColumnName(columnName, field)))
                throw new BusinessRuleException($"页面 {SqlRowStore.Text(page, "id")} 的默认排序正在使用字段 {columnName}，请先调整排序。");
        }
    }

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

    private static bool IsLayoutField(TableMetadata table, ColumnMetadata column)
    {
        var join = column.Extra.GetValueOrDefault("isJoinColumn");
        return MetadataStoragePolicy.IsLayoutField(table, column.ControlKind, join.ValueKind == JsonValueKind.True || join.ToString() == "1");
    }
}
