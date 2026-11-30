using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>页面初始值从同一组类型规则验证，字段改型时保护仍在使用的页面配置。</summary>
internal static class ConfigurationPageInitialValueRules
{
    private static bool IsTemporal(string logicalType) =>
        logicalType.ToLowerInvariant() is "date" or "datetime" or "timestamp" or "time";

    /// <summary>只验证时间常量，明确清空和日历字段的当日日期沿用原合同。</summary>
    internal static void RequireTemporalValue(ColumnMetadata column, string value, string? pageId = null)
    {
        if (string.IsNullOrWhiteSpace(value) || !IsTemporal(column.LogicalType)) return;
        var time = column.LogicalType.Equals("time", StringComparison.OrdinalIgnoreCase);
        if (!time && value == "today") return;
        try
        {
            if (time) _ = MetadataTemporalLiteral.Time(column, value);
            else _ = MetadataTemporalLiteral.Calendar(column, value);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException)
        {
            var page = pageId is null ? "" : $"页面 {pageId} 的";
            throw new BusinessRuleException($"{page}字段 {column.ColumnName} 的初始值与时间格式或精度不一致。");
        }
    }

    /// <summary>只读取同表同项目的活动页面映射，原始初始值留在对应页面。</summary>
    internal static async Task RequireCompatibleTimeAsync(SqlRowStore store, long project, long tableId, long columnId,
        ColumnMetadata column, CancellationToken token)
    {
        if (!IsTemporal(column.LogicalType)) return;
        var fields = await store.ReadForUpdateAsync("config_page_column", new Dictionary<string, object?>
            { ["yz_project_id"] = project, ["config_column_id"] = columnId }, token);
        var initialized = fields.Where(field => !string.IsNullOrWhiteSpace(SqlRowStore.Text(field, "init_value"))).ToArray();
        var filters = new Dictionary<string, object?> { ["yz_project_id"] = project, ["config_table_id"] = tableId };
        var pages = new HashSet<long>();
        foreach (var batch in initialized.Select(field => SqlRowStore.Id(field, "config_page_id")).Where(id => id > 0).Distinct().Chunk(1000))
        {
            var active = await store.ReadForUpdateByIdsAsync("config_page", "id", batch, filters, token);
            pages.UnionWith(active.Select(page => SqlRowStore.Id(page)));
        }
        foreach (var field in initialized.Where(field => pages.Contains(SqlRowStore.Id(field, "config_page_id"))))
            RequireTemporalValue(column, SqlRowStore.Text(field, "init_value"), SqlRowStore.Text(field, "config_page_id"));
    }
}
