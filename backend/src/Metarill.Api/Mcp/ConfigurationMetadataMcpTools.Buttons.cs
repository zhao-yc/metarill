using System.ComponentModel;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    /// <summary>登记供手写页面使用的按钮 ID，沿用原页面绑定入口。</summary>
    [McpServerTool(Name = "createCustomPageButton", ReadOnly = false, Destructive = false),
     Description("登记当前项目已归属的自定义页面业务按钮。")]
    public static Task<CallToolResult> CreateCustomPageButton(string customPageId, string name, McpButtonConfigurationBusiness buttons,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token, int? sortNo = null) =>
        WriteMetadata("按钮", "自定义页面按钮已登记", auth, logger,
            async _ => await buttons.CreateCustomAsync(customPageId, name, sortNo, token));

    /// <summary>原生成页按钮的完整命名参数由配置业务统一校验。</summary>
    [McpServerTool(Name = "createButton", ReadOnly = false, Destructive = false),
     Description("在当前项目的生成页面保存按钮定义、位置和显示规则。详情页输入弹窗的 sql 支持 textarea 和 checkbox 固定选项。")]
    public static Task<CallToolResult> CreateButton(string pageId, string name, string place, int actionType, McpButtonConfigurationBusiness buttons,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        int? sortNo = null, int? type = null, int? isNeedConfirm = null, string? confirmMsg = null, string? sql = null,
        string? visibleScheme = null, string? visibleRuleJson = null, string? saveOption = null, int? isAutoCloseAfterAction = null,
        string? configTableId = null, string? projectId = null, int? isBatchSelectButton = null) =>
        WriteMetadata("按钮", "按钮配置创建成功", auth, logger, async _ =>
            await buttons.CreateStandardAsync(pageId, new(name, place, actionType, sortNo, type, isNeedConfirm, confirmMsg,
                sql, visibleScheme, visibleRuleJson, saveOption, isAutoCloseAfterAction), configTableId, projectId, isBatchSelectButton, token));

    /// <summary>标准页与自定义页都使用原按钮更新入口。</summary>
    [McpServerTool(Name = "updateButton", ReadOnly = false, Destructive = false),
     Description("局部更新按钮配置，已绑定的页面保持原归属。详情页输入弹窗的 sql 支持 textarea 和 checkbox 固定选项。")]
    public static Task<CallToolResult> UpdateButton(string buttonId, McpButtonConfigurationBusiness buttons,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? name = null, string? place = null, int? actionType = null, int? sortNo = null, int? type = null,
        int? isNeedConfirm = null, string? confirmMsg = null, string? sql = null, string? visibleScheme = null,
        string? visibleRuleJson = null, string? saveOption = null, int? isAutoCloseAfterAction = null) =>
        WriteMetadata("按钮", "按钮配置更新成功", auth, logger, async _ =>
            new { id = await buttons.UpdateAsync(buttonId, new(name, place, actionType, sortNo, type, isNeedConfirm, confirmMsg,
                sql, visibleScheme, visibleRuleJson, saveOption, isAutoCloseAfterAction), token) });

    /// <summary>检查已有角色引用后逻辑删除。</summary>
    [McpServerTool(Name = "deleteButton", ReadOnly = false, Destructive = true),
     Description("逻辑删除按钮配置。自定义按钮仍有角色授权时需先撤销。")]
    public static Task<CallToolResult> DeleteButton(string buttonId, McpButtonConfigurationBusiness buttons,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("按钮", "按钮配置删除成功", auth, logger, async _ => new { id = await buttons.DeleteAsync(buttonId, token) });
}
