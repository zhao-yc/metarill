using System.ComponentModel;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    /// <summary>只更新指定索引定义和字段，实际数据库结构同步使用独立流程。</summary>
    [McpServerTool(Name = "saveIndexConfig", ReadOnly = false, Destructive = false),
     Description("聚合保存当前项目的业务索引。indexId 为空时创建，更新时替换该索引的字段列表。")]
    public static Task<CallToolResult> SaveIndexConfig(string tableId, string indexName, string indexType, McpIndexColumnInput[] columns,
        IndexWorkbenchBusiness indexes, ConfigurationMetadataReader reader, HttpRuntimeAuthorization auth,
        ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token, string? indexId = null, int? isEnabled = null) =>
        WriteMetadata("索引", "索引配置保存成功", auth, logger, async _ =>
            await indexes.SaveMcpAsync(tableId, indexName, indexType, columns, indexId, isEnabled, reader, token));

    /// <summary>注销指定业务索引及其字段定义，使用原 ID 回执。</summary>
    [McpServerTool(Name = "deleteIndexConfig", ReadOnly = false, Destructive = true),
     Description("逻辑删除当前项目的托管索引和字段定义。")]
    public static Task<CallToolResult> DeleteIndexConfig(string indexId, IndexWorkbenchBusiness indexes,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("索引", "索引配置删除成功", auth, logger, async _ => new { id = await indexes.DeleteIndexAsync(indexId, token) });
}
