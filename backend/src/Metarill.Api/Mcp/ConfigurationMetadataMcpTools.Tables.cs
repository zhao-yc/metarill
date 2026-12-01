using System.ComponentModel;
using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Schema;
using Metarill.Platform.Generated.DTOs;
using Metarill.Platform.Generated.Services;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    private const string TableConfigurationPage = "6191083005411328";

    [McpServerTool(Name = "createTableConfig", ReadOnly = false, Destructive = false),
     Description("保存当前项目的表配置，并按原平台规则初始化字段和默认页面。物理表由独立的结构工具处理。")]
    public static Task<CallToolResult> CreateTableConfig(string projectId, string name, string tableName,
        ConfigTableService service, HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? firstMenuId = null, int? isFunctionTable = null, int? isView = null, int? isRongyu = null, string? yzAdminTypeId = null) =>
        WriteTable("create", "表配置创建成功", auth, logger, async actor =>
        {
            if (TableId(projectId) != TableId(actor.ProjectId)) throw new UnauthorizedAccessException();
            ValidateTableArguments(firstMenuId, name, tableName, creating: true);
            var saved = await service.Create6191083005411328Async(new ConfigTablePage6191083005411328CreateRequest
            {
                Name = new(name), TableName = new(tableName), IsFunctionTable = Flag(isFunctionTable), IsView = Flag(isView),
                IsRongyu = Flag(isRongyu), YzAdminTypeId = AdminId(yzAdminTypeId)
            }, null, actor, token);
            // 原工具只返回配置摘要。生成 VO 的连接和脚本字段不进入工具结果。
            return new
            {
                saved.Id, yzProjectId = actor.ProjectId, saved.YzProjectName, saved.Name, saved.TableName,
                saved.IsFunctionTable, saved.IsView, saved.IsRongyu, saved.YzAdminTypeId, saved.ScopeKind
            };
        });

    [McpServerTool(Name = "updateTableConfig", ReadOnly = false),
     Description("更新当前项目的表配置。可选参数省略时保持原值，已保存表的存储模式由平台规则保护。")]
    public static Task<CallToolResult> UpdateTableConfig(string tableId, ConfigTableService service,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        string? name = null, string? tableName = null, string? firstMenuId = null, int? isFunctionTable = null,
        int? isView = null, int? isRongyu = null, string? yzAdminTypeId = null) =>
        WriteTable("update", "表配置更新成功", auth, logger, async actor =>
        {
            var id = TableId(tableId);
            ValidateTableArguments(firstMenuId, name, tableName, creating: false);
            await service.Update6191083005411328Async(new ConfigTablePage6191083005411328UpdateRequest
            {
                Id = id, Name = name is null ? default : new(name), TableName = tableName is null ? default : new(tableName),
                IsFunctionTable = Flag(isFunctionTable), IsView = Flag(isView), IsRongyu = Flag(isRongyu), YzAdminTypeId = AdminId(yzAdminTypeId)
            }, null, actor, token);
            return new { id };
        });

    [McpServerTool(Name = "deleteTableConfig", ReadOnly = false, Destructive = true),
     Description("按原平台引用检查逻辑删除当前项目的表配置。物理表独立管理。")]
    public static Task<CallToolResult> DeleteTableConfig(string tableId, ConfigTableService service,
        HttpRuntimeAuthorization auth, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        WriteTable("delete", "表配置删除成功", auth, logger, async actor =>
        {
            var id = TableId(tableId);
            if (!await service.Delete6191083005411328Async(id, null, actor, token))
                throw new BusinessRuleException("表配置未删除，请重新读取。");
            return new { id };
        });

    /// <summary>真实网页登录身份与页面动作授权都通过后，才进入同一生成服务事务。</summary>
    private static Task<CallToolResult> WriteTable(string operation, string message, HttpRuntimeAuthorization auth,
        ILogger logger, Func<RuntimeActor, Task<object>> write) =>
        WriteMetadata("表", message, auth, logger, actor =>
        {
            auth.RequirePagePermission(TableConfigurationPage, operation);
            return write(actor);
        });

    /// <summary>等待保存事务结束，再报告明确拒绝或需要回读确认的结果。</summary>
    private static async Task<CallToolResult> WriteMetadata(string resource, string message, HttpRuntimeAuthorization auth,
        ILogger logger, Func<RuntimeActor, Task<object>> write)
    {
        AuthenticatedIdentity identity;
        try
        {
            identity = auth.RequireIdentity();
            if (identity.SessionId <= 0) throw new UnauthorizedAccessException();
        }
        catch (UnauthorizedAccessException)
        {
            return Failure("YZP_UNAUTHENTICATED", "登录超时，请重新授权。", "reauthorize_and_reconnect");
        }
        try
        {
            if (identity.GrantId is not null) throw new UnauthorizedAccessException();
            var actor = auth.RequireAdministrator();
            return Response(new { ok = true, message, data = await write(actor) });
        }
        catch (UnauthorizedAccessException)
        {
            return Failure("YZP_FORBIDDEN", $"当前身份或项目无法修改该{resource}配置。", "request_access");
        }
        catch (ArgumentException)
        {
            return Failure("YZP_INVALID_ARGUMENT", $"请检查{resource}配置参数。", "correct_arguments");
        }
        catch (BatchColumnValidationException error)
        {
            return Response(new
            {
                ok = false,
                error = new
                {
                    code = "YZP_INVALID_ARGUMENT", message = error.Message, retryable = false, outcome = "not_applied",
                    recovery = "correct_arguments", traceId = Guid.NewGuid().ToString("D"), details = error.Preview
                }
            }, true);
        }
        catch (SchemaOperationRejectedException error)
        {
            return Failure("YZP_VALIDATION_FAILED", error.Message, "read_back_before_retry");
        }
        catch (SchemaApplyException error)
        {
            var rejected = error.Result.AppliedStatements == 0 ? error.InnerException as SchemaOperationRejectedException : null;
            return Response(new
            {
                ok = false,
                error = new
                {
                    code = rejected is null ? "YZP_STRUCTURE_APPLY_FAILED" : "YZP_VALIDATION_FAILED",
                    message = rejected?.Message ?? error.Message, retryable = false,
                    outcome = rejected is null ? "unknown" : "not_applied", recovery = "read_back_before_retry",
                    traceId = Guid.NewGuid().ToString("D"), details = error.Result
                }
            }, true);
        }
        catch (BusinessRuleException error)
        {
            return Failure("YZP_VALIDATION_FAILED", error.Message, "read_back_before_retry");
        }
        catch (Exception error)
        {
            var trace = Guid.NewGuid().ToString("D");
            logger.LogWarning("MCP {Resource}配置写入结果待确认。traceId={TraceId},exceptionType={ExceptionType}", resource, trace, error.GetType().FullName);
            return Failure("YZP_RESULT_UNKNOWN", $"请先回读{resource}配置，确认操作结果。", "read_back_before_retry", trace, "unknown");
        }
    }

    /// <summary>单表菜单树按页面归属，旧一级菜单参数仅可省略。</summary>
    private static void ValidateTableArguments(string? firstMenuId, string? name, string? tableName, bool creating)
    {
        if (!string.IsNullOrWhiteSpace(firstMenuId))
            throw new BusinessRuleException("菜单位置通过菜单树维护，请省略一级菜单参数。");
        if ((creating || name is not null) && string.IsNullOrWhiteSpace(name) ||
            (creating || tableName is not null) && !MetadataValidation.IsIdentifier(tableName))
            throw new ArgumentException("表名或名称无效。");
    }

    private static long TableId(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : throw new ArgumentException("配置标识无效。");

    private static Optional<long?> AdminId(string? value) => value is null ? default : new(TableId(value));

    private static Optional<int?> Flag(int? value) => value switch
    {
        null => default,
        0 or 1 => new(value),
        _ => throw new ArgumentException("配置开关必须为0或1。")
    };
}
