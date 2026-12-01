using System.ComponentModel;
using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    [McpServerTool(Name = "dbCreateTable", ReadOnly = false, Destructive = false),
     Description("按当前项目的表配置预览建表。用同一会话及返回的计划编号和摘要确认执行。")]
    public static Task<CallToolResult> DbCreateTable(string configTableId, MetadataRepository metadata, ProjectSchemaService schemas,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? planId = null, string? confirmation = null, bool confirmed = false) =>
        RunSchemaOperation(SchemaOperationKind.CreateTable, configTableId, metadata, schemas, auth, logger, token, planId, confirmation, confirmed);

    [McpServerTool(Name = "dbAddColumn", ReadOnly = false, Destructive = false),
     Description("按字段配置预览新增实际列及其物理附属列。用同一会话及返回的计划编号和摘要确认执行。")]
    public static Task<CallToolResult> DbAddColumn(string configColumnId, MetadataRepository metadata, ProjectSchemaService schemas,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? planId = null, string? confirmation = null, bool confirmed = false) =>
        RunSchemaOperation(SchemaOperationKind.AddColumn, configColumnId, metadata, schemas, auth, logger, token, planId, confirmation, confirmed);

    [McpServerTool(Name = "dbModifyColumn", ReadOnly = false, Destructive = false),
     Description("按字段配置预览改列并补齐该关系缺失的物理附属列。用同一会话及返回的计划编号和摘要确认执行。")]
    public static Task<CallToolResult> DbModifyColumn(string configColumnId, MetadataRepository metadata, ProjectSchemaService schemas,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? planId = null, string? confirmation = null, bool confirmed = false) =>
        RunSchemaOperation(SchemaOperationKind.ModifyColumn, configColumnId, metadata, schemas, auth, logger, token, planId, confirmation, confirmed);

    [McpServerTool(Name = "dbDeleteTable", ReadOnly = false, Destructive = true),
     Description("按当前项目的表配置预览物理删表。确认执行将删除该业务表及数据，必须使用同一会话和原计划。")]
    public static Task<CallToolResult> DbDeleteTable(string configTableId, MetadataRepository metadata, ProjectSchemaService schemas,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? planId = null, string? confirmation = null, bool confirmed = false) =>
        RunSchemaOperation(SchemaOperationKind.DropTable, configTableId, metadata, schemas, auth, logger, token, planId, confirmation, confirmed);

    [McpServerTool(Name = "dbDropColumn", ReadOnly = false, Destructive = true),
     Description("按字段配置预览物理删列。执行将删除目标列以及确定由其独占的自动附属列及数据，必须使用同一会话和原计划。")]
    public static Task<CallToolResult> DbDropColumn(string configColumnId, MetadataRepository metadata, ProjectSchemaService schemas,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? planId = null, string? confirmation = null, bool confirmed = false) =>
        RunSchemaOperation(SchemaOperationKind.DropColumn, configColumnId, metadata, schemas, auth, logger, token, planId, confirmation, confirmed);

    /// <summary>保留原配置标识入口，计划只从当前网页登录会话解析项目和数据库。</summary>
    private static Task<CallToolResult> RunSchemaOperation(SchemaOperationKind kind, string objectId, MetadataRepository metadata,
        ProjectSchemaService schemas, HttpRuntimeAuthorization auth, ILogger logger, CancellationToken token,
        string? planId, string? confirmation, bool confirmed) =>
        WriteMetadata("数据库结构", confirmed ? "结构执行已核验" : "结构预览已生成", auth, logger, async actor =>
        {
            var id = TableId(objectId).ToString(CultureInfo.InvariantCulture);
            if (confirmed)
            {
                if (!Guid.TryParseExact(planId, "N", out var guid) || guid == Guid.Empty || planId != guid.ToString("N") ||
                    confirmation is not { Length: 64 } || confirmation.Any(c => c is not (>= '0' and <= '9' or >= 'A' and <= 'F')))
                    throw new BusinessRuleException("确认执行需要原计划编号和确认摘要。");
            }
            else if (planId is not null || confirmation is not null)
                throw new BusinessRuleException("请先审阅预览，再显式确认原计划。");

            var scope = new SchemaOperationScope(actor.ProjectId, actor.AccountId, auth.RequireIdentity().SessionId, kind, id);
            var catalog = await metadata.LoadProjectAsync(actor.ProjectId, token);
            var schema = schemas.Resolve(actor.ProjectId);
            if (!confirmed)
            {
                var preview = await schema.PreviewOperationAsync(scope, catalog, token);
                return new { phase = "preview", applied = false, preview.Plan, preview.Confirmation };
            }

            var result = await schema.ApplyOperationAsync(scope, catalog, planId!, confirmation!, token);
            return new { phase = "applied", applied = result.Succeeded, result };
        });
}
