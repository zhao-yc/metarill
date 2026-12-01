using System.ComponentModel;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
using Metarill.Platform.Generated.DTOs;
using Metarill.Platform.Generated.Services;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    private const string AdminTypeConfigurationPage = "1696799309006348290";

    [McpServerTool(Name = "createAdminType", ReadOnly = false, Destructive = false),
     Description("在当前项目创建后台类型。菜单归属通过菜单工具维护。")]
    public static Task<CallToolResult> CreateAdminType(string projectId, string name, YzAdminTypeService service,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? userName = null, string? password = null, string? exactDataManageMatchField = null) =>
        WriteAdminType("create", "后台类型创建成功", auth, logger, async actor =>
        {
            if (TableId(projectId) != TableId(actor.ProjectId)) throw new UnauthorizedAccessException();
            if (string.IsNullOrWhiteSpace(name)) throw BusinessRuleException.RequiredField("名称");
            var saved = await service.Create1696799309006348290Async(new YzAdminTypePage1696799309006348290CreateRequest
            {
                Name = new(name), UserName = AdminTypeText(userName), Password = AdminTypeText(password),
                ExactDataManageMatchField = new(exactDataManageMatchField ?? "")
            }, null, actor, token);
            // 返回原工具的安全投影。生成页 VO 还包含初始化密码，不能直接作为工具结果。
            return new { saved.Id, yzProjectId = actor.ProjectId, saved.YzProjectName, saved.Name, saved.UserName, saved.ExactDataManageMatchField };
        });

    [McpServerTool(Name = "updateAdminType", ReadOnly = false, Destructive = false),
     Description("更新当前项目后台类型。省略字段保持原配置，匹配字段传空字符串可清空。")]
    public static Task<CallToolResult> UpdateAdminType(string adminTypeId, YzAdminTypeService service,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? name = null, string? userName = null, string? password = null, string? exactDataManageMatchField = null) =>
        WriteAdminType("update", "后台类型更新成功", auth, logger, async actor =>
        {
            var id = TableId(adminTypeId);
            if (name is not null && string.IsNullOrWhiteSpace(name)) throw BusinessRuleException.RequiredField("名称");
            await service.Update1696799309006348290Async(new YzAdminTypePage1696799309006348290UpdateRequest
            {
                Id = id, Name = AdminTypeText(name), UserName = AdminTypeText(userName), Password = AdminTypeText(password),
                ExactDataManageMatchField = AdminTypeText(exactDataManageMatchField)
            }, null, actor, token);
            return new { id };
        });

    [McpServerTool(Name = "deleteAdminType", ReadOnly = false, Destructive = true),
     Description("按管理端原有引用检查逻辑删除当前项目后台类型。")]
    public static Task<CallToolResult> DeleteAdminType(string adminTypeId, YzAdminTypeService service,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteAdminType("delete", "后台类型删除成功", auth, logger, async actor =>
        {
            var id = TableId(adminTypeId);
            if (!await service.Delete1696799309006348290Async(id, null, actor, token))
                throw new BusinessRuleException("后台类型未删除，请重新读取。");
            return new { id };
        });

    /// <summary>沿用配置 MCP 的网页登录管理员入口，再交给管理页生成服务的同事务安全协调器。</summary>
    private static Task<CallToolResult> WriteAdminType(string operation, string message, HttpRuntimeAuthorization auth,
        ILogger logger, Func<RuntimeActor, Task<object>> write) =>
        WriteMetadata("后台类型", message, auth, logger, actor =>
        {
            auth.RequirePagePermission(AdminTypeConfigurationPage, operation);
            return write(actor);
        });

    /// <summary>保留原工具的 null 或省略不更新语义，显式空字符串交给生成服务。</summary>
    private static Optional<string?> AdminTypeText(string? value) => value is null ? default : new(value);
}
