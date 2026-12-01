using System.ComponentModel;
using System.Text.Json;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    [McpServerTool(Name = "createPageColumnConfig", ReadOnly = false, Destructive = false),
     Description("为当前项目页面配置一个同表字段，可指定原详情分组。")]
    public static Task<CallToolResult> CreatePageColumnConfig(string pageId, string columnId, string name,
        McpPageColumnConfigurationBusiness fields, HttpRuntimeAuthorization auth,
        ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        int? isImportant = null, int? isInGrid = null, int? isInFilter = null, int? isInEdit = null,
        int? isReadOnly = null, int? isMust = null, string? width = null, string? defaultValue = null,
        string? matchType = null, string? controlDetail = null, string? initValue = null,
        string? queryDefaultValue = null, string? defaultSaveValue = null, string? combineCell = null,
        string? hint = null, int? isPrint = null, int? isAutoFocus = null, string? developerRemarks = null,
        string? description = null, int? sumKind = null, int? isAutoSaveAfterChange = null,
        string? detailGroupKey = null) =>
        WriteMetadata("页面字段", "页面字段配置创建成功", auth, logger, async _ =>
        {
            var options = JsonSerializer.SerializeToElement(new
            {
                isImportant, isInGrid, isInFilter, isInEdit, isReadOnly, isMust, width, defaultValue, matchType,
                controlDetail, initValue, queryDefaultValue, defaultSaveValue, combineCell, hint, isPrint,
                isAutoFocus, developerRemarks, description, sumKind, isAutoSaveAfterChange, detailGroupKey
            });
            return await fields.CreateAsync(pageId, columnId, name, options, token);
        });

    [McpServerTool(Name = "updatePageColumnConfig", ReadOnly = false, Destructive = false),
     Description("局部更新当前项目页面字段。普通 null 保留原值，detailGroupKey 空字符串恢复顶部常显。")]
    public static Task<CallToolResult> UpdatePageColumnConfig(string pageColumnId, McpPageColumnConfigurationBusiness fields,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        int? isImportant = null, int? isInGrid = null, int? isInFilter = null, int? isInEdit = null,
        int? isReadOnly = null, int? isMust = null, string? width = null, string? defaultValue = null,
        string? matchType = null, string? controlDetail = null, string? initValue = null,
        string? queryDefaultValue = null, string? defaultSaveValue = null, string? combineCell = null,
        string? hint = null, int? isPrint = null, int? isAutoFocus = null, string? developerRemarks = null,
        string? description = null, int? sumKind = null, int? isAutoSaveAfterChange = null,
        string? detailGroupKey = null) =>
        WriteMetadata("页面字段", "页面字段配置更新成功", auth, logger, async _ =>
        {
            var options = JsonSerializer.SerializeToElement(new
            {
                isImportant, isInGrid, isInFilter, isInEdit, isReadOnly, isMust, width, defaultValue, matchType,
                controlDetail, initValue, queryDefaultValue, defaultSaveValue, combineCell, hint, isPrint,
                isAutoFocus, developerRemarks, description, sumKind, isAutoSaveAfterChange, detailGroupKey
            });
            return new { id = await fields.UpdateAsync(pageColumnId, options, token) };
        });

    [McpServerTool(Name = "deletePageColumnConfig", ReadOnly = false, Destructive = true),
     Description("核对页面归属及候选显示引用后，逻辑删除页面字段映射。")]
    public static Task<CallToolResult> DeletePageColumnConfig(string pageColumnId, McpPageColumnConfigurationBusiness fields,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("页面字段", "页面字段配置删除成功", auth, logger, async _ => new { id = await fields.DeleteAsync(pageColumnId, token) });
}
