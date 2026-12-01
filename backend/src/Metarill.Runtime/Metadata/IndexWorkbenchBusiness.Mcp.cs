using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>接收原索引字段对象，返回值中的标识可原样传回。归属由平台按实际表重新计算。</summary>
public sealed record McpIndexColumnInput(
    [property: JsonPropertyName("id")] string? Id = null,
    [property: JsonPropertyName("yzProjectId")] string? YzProjectId = null,
    [property: JsonPropertyName("configIndexId")] string? ConfigIndexId = null,
    [property: JsonPropertyName("configColumnId")] string? ConfigColumnId = null,
    [property: JsonPropertyName("columnName")] string? ColumnName = null,
    [property: JsonPropertyName("sortNo")] int? SortNo = null,
    [property: JsonPropertyName("sortDirection")] string? SortDirection = null);

public sealed partial class IndexWorkbenchBusiness
{
    /// <summary>锁内更新指定索引，原字段列表整体替换，其余索引继续保留。</summary>
    public Task<Dictionary<string, object?>> SaveMcpAsync(string tableId, string indexName, string indexType,
        IReadOnlyList<McpIndexColumnInput?> columns, string? indexId, int? isEnabled, ConfigurationMetadataReader reader, CancellationToken token)
    {
        var actor = RequireAdministrator();
        var table = MetadataWorkbenchRules.ParseToolId(tableId);
        var index = ParseMcpIndex(indexName, indexType, columns, indexId, isEnabled);
        return store.Session.InTransactionAsync(async () =>
        {
            var project = await LockProjectAsync(actor, token);
            var scope = await ReadLockedScopeAsync(table, project, token);
            if (index.Id is long existingId) RequireManagedTarget(scope, existingId);
            var saved = await ApplyLockedAsync(scope, [index], replaceAll: false, actor, token);
            var receipt = await reader.ReadStructureWriteReceiptAsync(ConfigurationMetadataKind.Index, saved.Single(), SqlRowStore.Id(project), token);
            if (SqlRowStore.Text(receipt, "indexName") != index.Name || SqlRowStore.Text(receipt, "indexType") != index.Type ||
                SqlRowStore.Id(receipt, "isEnabled") != index.Enabled ||
                receipt["columns"] is not Dictionary<string, object?>[] savedColumns || savedColumns.Length != index.Columns.Count)
                throw new InvalidOperationException("索引定义或字段回读与保存请求不一致。");
            return receipt;
        }, token);
    }

    /// <summary>按当前项目从索引定位真实表，再在同一项目锁内注销指定索引及其字段。</summary>
    public Task<long> DeleteMcpAsync(string indexId, CancellationToken token)
    {
        var actor = RequireAdministrator();
        var id = MetadataWorkbenchRules.ParseToolId(indexId);
        return store.Session.InTransactionAsync(async () =>
        {
            var project = await LockProjectAsync(actor, token);
            var rows = await store.ReadProjectedAsync("config_index", ["config_table_id"],
                new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = SqlRowStore.Id(project) }, token);
            var row = rows.SingleOrDefault() ?? throw new UnauthorizedAccessException("索引不存在或不属于当前项目。");
            var scope = await ReadLockedScopeAsync(SqlRowStore.Id(row, "config_table_id"), project, token);
            RequireManagedTarget(scope, id);
            foreach (var column in scope.IndexColumns.Where(column => SqlRowStore.Id(column, "config_index_id") == id))
                await MarkDeletedAsync("config_index_column", SqlRowStore.Id(column), actor, token);
            await MarkDeletedAsync("config_index", id, actor, token);
            return id;
        }, token);
    }

    private static void RequireManagedTarget(Scope scope, long id)
    {
        var target = scope.Indexes.SingleOrDefault(row => SqlRowStore.Id(row) == id)
            ?? throw new UnauthorizedAccessException("索引不存在或不属于当前配置表。");
        if (!IsManaged(target)) throw new BusinessRuleException("只能修改或删除业务托管索引。");
    }

    /// <summary>原 MCP 以排序优先级提交联合字段，按稳定顺序重编号。兼容仅提交真实字段 ID。</summary>
    private static IndexWorkbenchRules.Index ParseMcpIndex(string indexName, string indexType,
        IReadOnlyList<McpIndexColumnInput?> columns, string? indexId, int? isEnabled)
    {
        if (columns is null || columns.Count is < 1 or > 16 || columns.Any(column => column is null))
            throw new BusinessRuleException("每个索引必须包含1至16个非空字段。");
        try
        {
            var (name, type, enabled) = IndexWorkbenchRules.Definition(indexName, indexType, isEnabled ?? 1);
            var id = string.IsNullOrWhiteSpace(indexId) ? (long?)null : MetadataWorkbenchRules.ParseToolId(indexId);
            var fields = columns.Select(column => column!).OrderBy(column => column.SortNo ?? int.MaxValue)
                .Select((column, position) =>
                {
                    var columnId = string.IsNullOrWhiteSpace(column.ConfigColumnId) ? (long?)null : MetadataWorkbenchRules.ParseToolId(column.ConfigColumnId);
                    var columnName = column.ColumnName?.Trim() ?? "";
                    if (columnName.Length > 0 || columnId is null)
                        Metarill.Core.Metadata.MetadataValidation.RequireIdentifier(columnName);
                    var direction = string.IsNullOrWhiteSpace(column.SortDirection) ? "ASC" : column.SortDirection.Trim().ToUpperInvariant();
                    if (direction is not ("ASC" or "DESC")) throw new InvalidOperationException("索引字段排序方向只能是ASC或DESC。");
                    // 原工具始终替换字段列表，回传的字段ID和身份归属不能决定保留或改绑。
                    return new IndexWorkbenchRules.Column(null, columnId, columnName, (position + 1) * 10, direction);
                }).ToArray();
            return new(id, name, type, enabled, fields);
        }
        catch (InvalidOperationException error)
        {
            throw new BusinessRuleException(error.Message);
        }
    }
}
