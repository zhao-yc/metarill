using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

internal static class ConfigurationFormDefaultRules
{
    /// <summary>在原保存事务内核对生效的详情默认值。未启用的映射和只读派生槽不消费此值。</summary>
    internal static async Task RequireAsync(SqlRowStore store, TableMetadata table, PageMetadata page,
        ColumnMetadata column, PageColumnMetadata field, CancellationToken token)
    {
        if (!field.IsVisibleInEdit() || !MetadataFormDefault.EmitsDetail(page) ||
            table.IsRongyu == 0 && MetadataFormDefault.IsNonRedundantDisplay(column)) return;
        try
        {
            MetadataFormDefault.ReadScalar(column, MetadataFormDefault.ConfiguredValue(column, field));
        }
        catch (InvalidOperationException)
        {
            // 非冗余受管槽只用服务端的级联回读。独立级联控件仍要解析自己的默认 ID。
            if (table.IsRongyu == 0 && column.ControlKind != "CascadeTree")
            {
                var cascades = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
                {
                    ["config_table_id"] = long.Parse(table.Id),
                    ["yz_project_id"] = long.Parse(table.YzProjectId),
                    ["control_kind"] = "CascadeTree"
                }, token)).Select(MetadataRepository.DecodeRow<ColumnMetadata>);
                if (ConfigurationCascadeRules.ExistingManagedColumns(cascades).ContainsKey(column.ColumnName)) return;
            }
            throw new BusinessRuleException($"页面 {page.Id} 的字段 {column.ColumnName} 的详情默认值与字段类型不一致。");
        }
    }
}
