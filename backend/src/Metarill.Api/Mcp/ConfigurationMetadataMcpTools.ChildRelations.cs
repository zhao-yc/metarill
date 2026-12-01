using System.ComponentModel;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    /// <summary>按原工具参数保存主子关系，生成时仍由统一的子页面编译器校验范围。</summary>
    [McpServerTool(Name = "createChildRelation", ReadOnly = false, Destructive = false),
     Description("在当前项目保存主子表关系，打开方式为1（新页面）或2（弹窗）。")]
    public static Task<CallToolResult> CreateChildRelation(string parentPageId, string childPageId, McpChildRelationBusiness relations,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? sortNo = null, int? childPageOpenType = null, string? projectId = null) =>
        WriteMetadata("主子表关系", "主子表关系创建成功", auth, logger, async _ =>
            await relations.CreateAsync(parentPageId, childPageId, sortNo, childPageOpenType, projectId, token));

    /// <summary>只从当前项目逻辑删除关系，沿用原工具的 ID 回执。</summary>
    [McpServerTool(Name = "deleteChildRelation", ReadOnly = false, Destructive = true),
     Description("逻辑删除当前项目的主子表关系。")]
    public static Task<CallToolResult> DeleteChildRelation(string relationId, McpChildRelationBusiness relations,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("主子表关系", "主子表关系删除成功", auth, logger, async _ => new { id = await relations.DeleteAsync(relationId, token) });
}
