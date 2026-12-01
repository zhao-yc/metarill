using System.ComponentModel;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    [McpServerTool(Name = "listProjects", ReadOnly = true), Description("列出平台管理员可选择的项目及 C# 模板版本。")]
    public static Task<CallToolResult> ListProjects(ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListProjectsAsync(token), "项目列表获取成功", auth, logger);

    [McpServerTool(Name = "getProject", ReadOnly = true), Description("读取项目配置标识、名称及实际模板版本。")]
    public static Task<CallToolResult> GetProject(string projectId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetProjectAsync(projectId, token), "项目详情获取成功", auth, logger);

    [McpServerTool(Name = "listAdminTypes", ReadOnly = true), Description("读取当前授权项目的后台类型。")]
    public static Task<CallToolResult> ListAdminTypes(string projectId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.AdminType, projectId, token), "后台类型列表获取成功", auth, logger);

    [McpServerTool(Name = "getAdminType", ReadOnly = true), Description("读取已发布后台类型及精确数据管理配置。")]
    public static Task<CallToolResult> GetAdminType(string adminTypeId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetAsync(ConfigurationMetadataKind.AdminType, adminTypeId, token), "后台类型详情获取成功", auth, logger);

    [McpServerTool(Name = "listCustomPages", ReadOnly = true), Description("读取当前项目自定义页面的路由和布局配置。")]
    public static Task<CallToolResult> ListCustomPages(string projectId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.CustomPage, projectId, token), "自定义页面列表获取成功", auth, logger);

    [McpServerTool(Name = "getCustomPage", ReadOnly = true), Description("按字符串 ID 读取当前项目自定义页面。")]
    public static Task<CallToolResult> GetCustomPage(string customPageId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetAsync(ConfigurationMetadataKind.CustomPage, customPageId, token), "自定义页面详情获取成功", auth, logger);

    [McpServerTool(Name = "listButtons", ReadOnly = true), Description("读取标准页面的已配置按钮和显示规则。")]
    public static Task<CallToolResult> ListButtons(string pageId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.Button, pageId, token), "按钮配置列表获取成功", auth, logger);

    [McpServerTool(Name = "getButton", ReadOnly = true), Description("读取按钮定义及实际页面归属。")]
    public static Task<CallToolResult> GetButton(string buttonId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetAsync(ConfigurationMetadataKind.Button, buttonId, token), "按钮配置详情获取成功", auth, logger);

    [McpServerTool(Name = "listChildRelations", ReadOnly = true), Description("读取有效父页面下的子页面关系和打开方式。")]
    public static Task<CallToolResult> ListChildRelations(string parentPageId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.Child, parentPageId, token), "主子关系列表获取成功", auth, logger);

    [McpServerTool(Name = "listTableIndexes", ReadOnly = true), Description("读取当前表的索引配置及有序索引字段。")]
    public static Task<CallToolResult> ListTableIndexes(string tableId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.Index, tableId, token), "索引配置列表获取成功", auth, logger);

    [McpServerTool(Name = "getIndexConfig", ReadOnly = true), Description("读取索引配置及实际字段方向。")]
    public static Task<CallToolResult> GetIndexConfig(string indexId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetAsync(ConfigurationMetadataKind.Index, indexId, token), "索引配置详情获取成功", auth, logger);

    [McpServerTool(Name = "listFirstMenus", ReadOnly = true), Description("读取当前项目菜单树的根节点。")]
    public static Task<CallToolResult> ListFirstMenus(string projectId, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => menus.ListForMcpAsync(projectId, first: true, token), "一级菜单列表获取成功", auth, logger);

    [McpServerTool(Name = "getFirstMenu", ReadOnly = true), Description("读取菜单根节点及实际后台归属。")]
    public static Task<CallToolResult> GetFirstMenu(string firstMenuId, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => menus.GetForMcpAsync(firstMenuId, first: true, token), "一级菜单详情获取成功", auth, logger);

    [McpServerTool(Name = "listSecondMenus", ReadOnly = true), Description("读取指定根节点下的所有后代，保留立即父级。")]
    public static Task<CallToolResult> ListSecondMenus(string firstMenuId, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => menus.ListForMcpAsync(firstMenuId, first: false, token), "二级菜单列表获取成功", auth, logger);

    [McpServerTool(Name = "getSecondMenu", ReadOnly = true), Description("读取非根菜单的父级、根节点和目标页面。")]
    public static Task<CallToolResult> GetSecondMenu(string secondMenuId, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => menus.GetForMcpAsync(secondMenuId, first: false, token), "二级菜单详情获取成功", auth, logger);
}
