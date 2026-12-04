using System.ComponentModel;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    [McpServerTool(Name = "createCustomPageConfig", ReadOnly = false, Destructive = false),
     Description("在当前项目登记自定义页面。需要明确选择后台时，传入 yzAdminTypeId。")]
    public static Task<CallToolResult> CreateCustomPageConfig(string projectId, string name, string pagePath,
        McpCustomPageConfigurationBusiness pages, HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger,
        CancellationToken token, string? navigationStyle = null, int? enablePullDownRefresh = null, int? isShowLeft = null,
        int? isShowTop = null, int? sortNo = null, string? yzAdminTypeId = null) =>
        WriteMetadata("自定义页面", "自定义页面创建成功", auth, logger, async _ =>
            await pages.CreateAsync(projectId, yzAdminTypeId, new(name, pagePath, navigationStyle, enablePullDownRefresh,
                isShowLeft, isShowTop, sortNo), token));

    [McpServerTool(Name = "updateCustomPageConfig", ReadOnly = false, Destructive = false),
     Description("局部更新自定义页面登记。普通 null 保留原值，明确提交的零值和空导航样式会保存。")]
    public static Task<CallToolResult> UpdateCustomPageConfig(string customPageId, McpCustomPageConfigurationBusiness pages,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? name = null, string? pagePath = null, string? navigationStyle = null, int? enablePullDownRefresh = null,
        int? isShowLeft = null, int? isShowTop = null, int? sortNo = null) =>
        WriteMetadata("自定义页面", "自定义页面更新成功", auth, logger, async _ =>
            await pages.UpdateAsync(customPageId, new(name, pagePath, navigationStyle, enablePullDownRefresh, isShowLeft,
                isShowTop, sortNo), token));

    [McpServerTool(Name = "deleteCustomPageConfig", ReadOnly = false, Destructive = true),
     Description("按活动导航引用检查逻辑删除自定义页面登记。")]
    public static Task<CallToolResult> DeleteCustomPageConfig(string customPageId, McpCustomPageConfigurationBusiness pages,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("自定义页面", "自定义页面删除成功", auth, logger,
            async _ => new { id = await pages.DeleteAsync(customPageId, token) });

    [McpServerTool(Name = "setCustomPageAuthorization", ReadOnly = false, Destructive = false),
     Description("设置自定义页面可授予动作。可用当前项目的一级目录确定页面所属后台。firstMenuId 为空字符串时清除一级菜单选择，保留所属后台。")]
    public static Task<CallToolResult> SetCustomPageAuthorization(string customPageId, McpCustomPageConfigurationBusiness pages,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? firstMenuId = null, int? isQuery = null, int? isNew = null, int? isUpdate = null, int? isDelete = null, int? isExport = null) =>
        WriteMetadata("自定义页面", "自定义页面授权选项已保存", auth, logger,
            async _ => await pages.SetAuthorizationAsync(customPageId, firstMenuId, isQuery, isNew, isUpdate, isDelete, isExport, token));
}
