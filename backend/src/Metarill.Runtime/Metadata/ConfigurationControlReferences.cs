using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>数据库候选控件在同一事务下扫描活动表级配置及页面覆盖。</summary>
internal static class ConfigurationControlReferences
{
    /// <summary>活动表级控件及其覆盖共用项目锁和匹配规则，跳过随操作一起移除的引用。</summary>
    internal static async Task RequireUnusedAsync(SqlRowStore store, long project, string kind,
        Func<ColumnMetadata, string?, Task<string?>> resolveSubject, CancellationToken token, long? deletedColumn = null,
        long? deletedTable = null, IReadOnlySet<long>? deletedPages = null, bool requireActivePageOwner = false)
    {
        var projectFilter = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var controls = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>(projectFilter)
            { ["control_kind"] = kind }, token))
            .Where(row => SqlRowStore.Id(row) != deletedColumn && SqlRowStore.Id(row, "config_table_id") != deletedTable)
            .ToDictionary(row => SqlRowStore.Id(row), MetadataRepository.DecodeRow<ColumnMetadata>);
        foreach (var control in controls.Values)
            if (await ReferenceSubjectAsync(control, null) is { } subject)
                throw new BusinessRuleException($"字段 {control.ColumnName} 正在使用{subject}，请先调整引用。");

        var pageOwners = requireActivePageOwner && controls.Count > 0
            ? (await store.ReadForUpdateAsync("config_page", projectFilter, token))
                .ToDictionary(row => SqlRowStore.Id(row), row => SqlRowStore.Text(row, "config_table_id"))
            : null;
        foreach (var ids in controls.Keys.Order().Chunk(1000))
        {
            var fields = await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", ids, projectFilter, token);
            foreach (var field in fields)
            {
                var pageId = SqlRowStore.Id(field, "config_page_id");
                if (deletedPages?.Contains(pageId) == true) continue;
                var control = controls[SqlRowStore.Id(field, "config_column_id")];
                if (pageOwners is not null && pageOwners.GetValueOrDefault(pageId) != control.ConfigTableId) continue;
                var detail = SqlRowStore.Text(field, "control_detail");
                if (!string.IsNullOrWhiteSpace(detail) &&
                    await ReferenceSubjectAsync(control, detail) is { } subject)
                    throw new BusinessRuleException($"页面 {SqlRowStore.Text(field, "config_page_id")} 的字段覆盖正在使用{subject}，请先调整引用。");
            }
        }

        // 旧的无效配置由配置保存和生成报告，不能以坏声明阻止无关目标字段的修改。
        async Task<string?> ReferenceSubjectAsync(ColumnMetadata source, string? overlay)
        {
            try
            {
                return await resolveSubject(source, overlay);
            }
            catch (BusinessRuleException) { return null; }
        }
    }
}
