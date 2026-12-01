using System.ComponentModel;
using System.Text.Json;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    [McpServerTool(Name = "previewColumnConfigs", ReadOnly = true),
     Description("预检原字段配置 JSON 数组。每行可指定当前项目的表配置 ID，返回行号和配置问题。")]
    public static Task<CallToolResult> PreviewColumnConfigs(string tableId, string columnsJson, MetadataWorkbenchBusiness workbench,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => workbench.PreviewMcpColumnsAsync(tableId, columnsJson, token), "字段预检完成，请检查valid及逐行errors", auth, logger);

    [McpServerTool(Name = "createColumnConfigs", ReadOnly = false, Destructive = false),
     Description("在当前项目批量创建字段配置。columnsJson 使用原新增字段参数，同一事务保存并联动关联页面。")]
    public static Task<CallToolResult> CreateColumnConfigs(string tableId, string columnsJson, MetadataWorkbenchBusiness workbench,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("字段", "批量字段配置创建成功", auth, logger, async _ =>
        {
            var saved = await workbench.SaveMcpColumnsAsync(tableId, columnsJson, token);
            return new { items = saved, count = saved.Count };
        });

    [McpServerTool(Name = "createColumnConfig", ReadOnly = false, Destructive = false),
     Description("在当前项目创建一项字段配置。可选参数沿用原工具，物理列通过独立的结构工具处理。")]
    public static Task<CallToolResult> CreateColumnConfig(string tableId, string name, string columnName, string columnType,
        MetadataWorkbenchBusiness workbench, HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger,
        CancellationToken token, string? controlKind = null, string? controlDetail = null, string? columnLength = null,
        int? sortNo = null, string? width = null, string? controlWidth = null, string? defaultValue = null,
        string? queryDefaultValue = null, string? initValue = null, string? matchType = null, int? colSpan = null,
        string? linkConfigTableId = null, string? linkConfigPageId = null, string? align = null, string? visibleCondition = null,
        string? joinTable = null, string? columnConstrain = null, string? saveOption = null, string? displayOption = null,
        string? trimOption = null, string? description = null, string? developerRemarks = null, string? filterControlKind = null,
        int? isAutoPostBack = null, int? isAutoPostBackQuery = null, int? isHideSelectGrid = null, int? isJoinColumn = null,
        int? isAutoUpdate = null, string? isCopy = null, int? isSort = null, int? isVirtualColumn = null,
        int? mobileListPageColSpan = null, int? isDbNotNull = null) =>
        WriteMetadata("字段", "字段配置创建成功", auth, logger, async _ =>
        {
            // 单字段参数与原批量 JSON 使用同一白名单、校验和事务。
            var columnsJson = JsonSerializer.Serialize(new[]
            {
                new
                {
                    name, columnName, columnType, controlKind, controlDetail, columnLength, sortNo, width, controlWidth,
                    defaultValue, queryDefaultValue, initValue, matchType, colSpan, linkConfigTableId, linkConfigPageId,
                    align, visibleCondition, joinTable, columnConstrain, saveOption, displayOption, trimOption, description,
                    developerRemarks, filterControlKind, isAutoPostBack, isAutoPostBackQuery, isHideSelectGrid, isJoinColumn,
                    isAutoUpdate, isCopy, isSort, isVirtualColumn, mobileListPageColSpan, isDbNotNull
                }
            });
            return (await workbench.SaveMcpColumnsAsync(tableId, columnsJson, token)).Single();
        });
}
