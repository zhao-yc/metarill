using System.ComponentModel;
using System.Text.Json;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    [McpServerTool(Name = "createPageConfig", ReadOnly = false, Destructive = false),
     Description("在当前项目新增页面配置。旧一级菜单参数解析同项目根目录所属后台。")]
    public static Task<CallToolResult> CreatePageConfig(string tableId, string name, McpPageConfigurationBusiness pages,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? title = null, int? type = null, string? projectId = null, string? firstMenuId = null,
        string? exactDataManageMatchField = null, string? orderBy = null, string? whereSql = null,
        string? pageSize = null, int? cols = null, string? childPlace = null, int? isEdit = null, int? isNew = null,
        int? isSave = null, int? isDelete = null, int? isSearch = null, int? isUpdate = null,
        int? isLazyQuery = null, int? isSum = null, int? isPrintPreview = null, int? isImport = null,
        int? isExport = null, int? isBatchDelete = null, int? isMultiSelect = null, int? isListEdit = null,
        int? isExportEdit = null, int? isCopy = null, int? isAfterAdd = null, int? isAfterDelete = null,
        int? isAfterSave = null, int? isBeforeSave = null, int? isBeforeDelete = null, int? isRepeatPwd = null,
        int? isNoCheck = null, int? isAutoHide = null, int? isBeforeQuery = null,
        int? isNotGenerateDetailPage = null, int? isAutoBackOnMobileSave = null,
        int? isUpdateEditColumnsOnly = null, int? detailPageButtonsPosition = null, string? detailLayout = null, int? isBeforeGet = null) =>
        WriteMetadata("页面", "页面配置创建成功", auth, logger, async _ =>
        {
            var options = JsonSerializer.SerializeToElement(new
            {
                name, title, type, exactDataManageMatchField, orderBy, whereSql, pageSize, cols, childPlace, isEdit,
                isNew, isSave, isDelete, isSearch, isUpdate, isLazyQuery, isSum, isPrintPreview, isImport, isExport,
                isBatchDelete, isMultiSelect, isListEdit, isExportEdit, isCopy, isAfterAdd, isAfterDelete,
                isAfterSave, isBeforeSave, isBeforeDelete, isRepeatPwd, isNoCheck, isAutoHide, isBeforeQuery,
                isNotGenerateDetailPage, isAutoBackOnMobileSave, isUpdateEditColumnsOnly, detailPageButtonsPosition,
                detailLayout, isBeforeGet
            });
            return await pages.CreateAsync(tableId, projectId, firstMenuId, options, token);
        });

    [McpServerTool(Name = "updatePageConfig", ReadOnly = false, Destructive = false),
     Description("更新当前项目的页面配置。省略或传普通 null 的参数保持原值，详情分组继续校验引用。")]
    public static Task<CallToolResult> UpdatePageConfig(string pageId, McpPageConfigurationBusiness pages,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? name = null, string? title = null, int? type = null, int? isEdit = null, int? isNew = null,
        int? isSave = null, int? isDelete = null, int? isSearch = null, int? isUpdate = null,
        int? isLazyQuery = null, int? isSum = null, int? isPrintPreview = null, int? isImport = null,
        int? isExport = null, int? isBatchDelete = null, int? isMultiSelect = null, int? isListEdit = null,
        int? isExportEdit = null, int? isCopy = null, int? isAfterAdd = null, int? isAfterDelete = null,
        int? isAfterSave = null, int? isBeforeSave = null, int? isBeforeDelete = null, int? isRepeatPwd = null,
        int? isNoCheck = null, int? isAutoHide = null, int? isBeforeQuery = null,
        int? isNotGenerateDetailPage = null, string? pageSize = null, int? cols = null,
        string? exactDataManageMatchField = null, string? orderBy = null, string? whereSql = null,
        string? childPlace = null, int? isAutoBackOnMobileSave = null, int? isUpdateEditColumnsOnly = null,
        int? mobileListPageStyleType = null, int? detailPageButtonsPosition = null, string? detailLayout = null, int? isBeforeGet = null) =>
        WriteMetadata("页面", "页面配置更新成功", auth, logger, async _ =>
        {
            var options = JsonSerializer.SerializeToElement(new
            {
                name, title, type, isEdit, isNew, isSave, isDelete, isSearch, isUpdate, isLazyQuery, isSum,
                isPrintPreview, isImport, isExport, isBatchDelete, isMultiSelect, isListEdit, isExportEdit, isCopy,
                isAfterAdd, isAfterDelete, isAfterSave, isBeforeSave, isBeforeDelete, isRepeatPwd, isNoCheck,
                isAutoHide, isBeforeQuery, isNotGenerateDetailPage, pageSize, cols, exactDataManageMatchField,
                orderBy, whereSql, childPlace, isAutoBackOnMobileSave, isUpdateEditColumnsOnly,
                mobileListPageStyleType, detailPageButtonsPosition, detailLayout, isBeforeGet
            });
            return new { id = await pages.UpdateAsync(pageId, options, token) };
        });

    [McpServerTool(Name = "deletePageConfig", ReadOnly = false, Destructive = true),
     Description("按配置页权限和活动引用检查逻辑删除页面及其从属配置。")]
    public static Task<CallToolResult> DeletePageConfig(string pageId, McpPageConfigurationBusiness pages,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteMetadata("页面", "页面配置删除成功", auth, logger, async _ => new { id = await pages.DeleteAsync(pageId, token) });
}
