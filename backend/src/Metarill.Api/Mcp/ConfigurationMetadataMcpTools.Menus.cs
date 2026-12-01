using System.ComponentModel;
using System.Globalization;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    [McpServerTool(Name = "createFirstMenu", ReadOnly = false, Destructive = false),
     Description("在当前项目创建菜单树根目录。项目有多个后台时须指定归属。")]
    public static Task<CallToolResult> CreateFirstMenu(string projectId, string name, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? sortNo = null, string? iconName = null, string? adminTypeId = null) =>
        WriteMetadata("菜单", "一级菜单创建成功", auth, logger, async _ =>
            await menus.SaveForMcpAsync(null, true, new(ProjectId: projectId, Name: name, SortNo: MenuTextSort(sortNo),
                IconName: iconName, AdminTypeId: adminTypeId), token));

    [McpServerTool(Name = "updateFirstMenu", ReadOnly = false, Destructive = false),
     Description("更新当前项目的一级目录，只处理传入字段。空目录可改为当前项目的另一个有效后台。")]
    public static Task<CallToolResult> UpdateFirstMenu(string firstMenuId, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? name = null, string? sortNo = null, string? iconName = null, int? isHidden = null, string? adminTypeId = null) =>
        WriteMetadata("菜单", "一级菜单更新成功", auth, logger, async _ =>
            await menus.SaveForMcpAsync(firstMenuId, true, new(Name: name, SortNo: MenuTextSort(sortNo),
                IconName: iconName, AdminTypeId: adminTypeId, Hidden: MenuSwitch(isHidden)), token));

    [McpServerTool(Name = "deleteFirstMenu", ReadOnly = false, Destructive = true),
     Description("逻辑删除当前项目的一级菜单。已有子菜单须先处理。")]
    public static Task<CallToolResult> DeleteFirstMenu(string firstMenuId, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("菜单", "一级菜单删除成功", auth, logger, async _ =>
            await menus.DeleteForMcpAsync(firstMenuId, true, token));

    [McpServerTool(Name = "createSecondMenu", ReadOnly = false, Destructive = false),
     Description("在一级目录下创建菜单。标准页面和自定义页面互斥，路由由后端解析。")]
    public static Task<CallToolResult> CreateSecondMenu(string firstMenuId, string name, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        int? sortNo = null, string? configPageId = null, string? configCustomPageId = null, string? configTableId = null,
        string? iconName = null, string? projectId = null, int? isShowCount = null) =>
        WriteMetadata("菜单", "二级菜单创建成功", auth, logger, async _ =>
            await menus.SaveForMcpAsync(null, false, new(ProjectId: projectId, Name: name, SortNo: sortNo, IconName: iconName,
                FirstMenuId: firstMenuId, ConfigPageId: configPageId, ConfigCustomPageId: configCustomPageId,
                ConfigTableId: configTableId, ShowCount: MenuSwitch(isShowCount)), token));

    [McpServerTool(Name = "updateSecondMenu", ReadOnly = false, Destructive = false),
     Description("更新当前项目的菜单。独立菜单可移到同后台一级目录，省略的绑定和菜单 ID 保留。")]
    public static Task<CallToolResult> UpdateSecondMenu(string secondMenuId, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? firstMenuId = null, string? name = null, int? sortNo = null, string? configPageId = null,
        string? configCustomPageId = null, string? iconName = null, int? isShowCount = null) =>
        WriteMetadata("菜单", "二级菜单更新成功", auth, logger, async _ =>
            await menus.SaveForMcpAsync(secondMenuId, false, new(Name: name, SortNo: sortNo, IconName: iconName,
                FirstMenuId: firstMenuId, ConfigPageId: configPageId, ConfigCustomPageId: configCustomPageId,
                ShowCount: MenuSwitch(isShowCount)), token));

    [McpServerTool(Name = "deleteSecondMenu", ReadOnly = false, Destructive = true),
     Description("逻辑删除当前项目的非根菜单。已有子菜单须先处理。")]
    public static Task<CallToolResult> DeleteSecondMenu(string secondMenuId, MenuWorkbenchBusiness menus,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("菜单", "二级菜单删除成功", auth, logger, async _ =>
            await menus.DeleteForMcpAsync(secondMenuId, false, token));

    /// <summary>原一级排序以字符串输入，数据库仍使用本平台的整数排序。</summary>
    private static int? MenuTextSort(string? sortNo) => string.IsNullOrWhiteSpace(sortNo) ? null :
        int.TryParse(sortNo, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value :
            throw new ArgumentException("排序号必须是整数。");

    private static bool? MenuSwitch(int? value) => value switch
    {
        null => null,
        0 => false,
        1 => true,
        _ => throw new ArgumentException("菜单开关必须为0或1。")
    };
}
