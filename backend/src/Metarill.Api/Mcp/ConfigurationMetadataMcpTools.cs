using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

/// <summary>原配置发现工具使用相同名称、参数和 JSON 外层，具体读取仍受平台项目权限约束。</summary>
[McpServerToolType]
public sealed partial class ConfigurationMetadataMcpTools
{
    [McpServerTool(Name = "listTables", ReadOnly = true), Description("读取当前授权项目下的表配置。")]
    public static Task<CallToolResult> ListTables(string projectId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.Table, projectId, token), "表配置列表获取成功", auth, logger);

    [McpServerTool(Name = "getTable", ReadOnly = true), Description("按字符串 ID 获取当前项目的表配置。")]
    public static Task<CallToolResult> GetTable(string tableId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetAsync(ConfigurationMetadataKind.Table, tableId, token), "表配置详情获取成功", auth, logger);

    [McpServerTool(Name = "listColumns", ReadOnly = true), Description("按表配置 ID 读取字段定义及控件配置。")]
    public static Task<CallToolResult> ListColumns(string tableId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.Column, tableId, token), "字段配置列表获取成功", auth, logger);

    [McpServerTool(Name = "getColumn", ReadOnly = true), Description("按字符串 ID 获取当前项目的字段配置。")]
    public static Task<CallToolResult> GetColumn(string columnId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetAsync(ConfigurationMetadataKind.Column, columnId, token), "字段配置详情获取成功", auth, logger);

    [McpServerTool(Name = "getColumnReferences", ReadOnly = true), Description("读取当前项目字段的页面、索引及控件引用位置。")]
    public static Task<CallToolResult> GetColumnReferences(string columnId, ConfigurationCandidatesBusiness business,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() =>
        {
            // 先按原工具参数分类，业务层的目录异常仍由通用错误处理。
            if (!long.TryParse(columnId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
                throw new ArgumentException("字段标识必须为正整数字符串。");
            return business.ReferencesAsync(JsonSerializer.SerializeToElement(new { id = id.ToString(CultureInfo.InvariantCulture) }), token);
        }, "字段引用查询完成", auth, logger);

    [McpServerTool(Name = "listPages", ReadOnly = true), Description("读取实际表配置下的页面，包含后台类型及读写配置。")]
    public static Task<CallToolResult> ListPages(string tableId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.Page, tableId, token), "页面配置列表获取成功", auth, logger);

    [McpServerTool(Name = "getPage", ReadOnly = true), Description("按字符串 ID 获取当前项目的页面配置。")]
    public static Task<CallToolResult> GetPage(string pageId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetAsync(ConfigurationMetadataKind.Page, pageId, token), "页面配置详情获取成功", auth, logger);

    [McpServerTool(Name = "listPageColumns", ReadOnly = true), Description("读取页面字段的实际归属、显隐和表单覆盖。")]
    public static Task<CallToolResult> ListPageColumns(string pageId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.ListAsync(ConfigurationMetadataKind.PageColumn, pageId, token), "页面字段列表获取成功", auth, logger);

    [McpServerTool(Name = "getPageColumn", ReadOnly = true), Description("按字符串 ID 获取页面字段配置。")]
    public static Task<CallToolResult> GetPageColumn(string pageColumnId, ConfigurationMetadataReader reader,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        Read(() => reader.GetAsync(ConfigurationMetadataKind.PageColumn, pageColumnId, token), "页面字段详情获取成功", auth, logger);

    /// <summary>配置发现只接受真实网页管理员。错误保留原 JSON 合同，服务端异常正文不进入返回。</summary>
    private static async Task<CallToolResult> Read<T>(Func<Task<T>> read, string message, HttpRuntimeAuthorization auth, ILogger logger)
    {
        try { _ = auth.RequireIdentity(); }
        catch (UnauthorizedAccessException) { return Failure("YZP_UNAUTHENTICATED", "登录超时，请重新授权。", "reauthorize_and_reconnect"); }
        try
        {
            if (auth.RequireIdentity().GrantId is not null) throw new UnauthorizedAccessException();
            _ = auth.RequireAdministrator();
            object? data = await read();
            if (data is IReadOnlyList<Dictionary<string, object?>> list) data = new { items = list, count = list.Count };
            return Response(new { ok = true, message, data });
        }
        catch (UnauthorizedAccessException) { return Failure("YZP_FORBIDDEN", "当前身份或项目无法访问该配置。", "request_access"); }
        catch (ArgumentException) { return Failure("YZP_INVALID_ARGUMENT", "配置标识或参数格式不符合要求。", "correct_arguments"); }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            var traceId = Guid.NewGuid().ToString("D");
            logger.LogWarning("MCP 配置读取失败：traceId={TraceId},exceptionType={ExceptionType}", traceId, error.GetType().FullName);
            return Failure("YZP_INTERNAL_ERROR", "配置读取失败，请根据追踪标识检查服务端日志。", "contact_administrator", traceId);
        }
    }

    private static CallToolResult Failure(string code, string message, string recovery, string? traceId = null, string outcome = "not_applied") =>
        Response(new { ok = false, error = new { code, message, retryable = false, outcome, recovery, traceId = traceId ?? Guid.NewGuid().ToString("D") } }, true);

    private static CallToolResult Response(object data, bool error = false) =>
        new() { IsError = error, Content = [new TextContentBlock { Text = JsonSerializer.Serialize(data, JsonDefaults.Options) }] };
}
