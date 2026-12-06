using System.ComponentModel;
using Metarill.Api.GenerationAssistant;
using Metarill.Core.Contracts;
using Metarill.Runtime.Security;
using Metarill.Runtime.Agent;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Metarill.Api.Mcp;

public sealed partial class ConfigurationMetadataMcpTools
{
    /// <summary>复用现有在线助手仅投递项目配置动作，使用请求编号跟踪本机结果。</summary>
    [McpServerTool(Name = "generateProjectConfig", ReadOnly = false, Destructive = false),
     Description("确认后向当前项目的指定本机助手投递项目配置生成。使用 getGenerationTaskStatus 核对应用结果。")]
    public static Task<CallToolResult> GenerateProjectConfig(string projectId, string bindingId, string requestId, bool confirmed,
        GenerationAssistantProjectRequests projects, IHttpContextAccessor http, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        SubmitGeneration(projectId, bindingId, requestId, confirmed, "generate-project-config", projects, http, logger, token);

    /// <summary>同步范围沿用业务工程首页运行时动作，可查询原任务的持久回执。</summary>
    [McpServerTool(Name = "syncRuntime", ReadOnly = false, Destructive = false),
     Description("确认后向当前项目的指定本机助手投递公共运行时同步。uniappPaths 指定前端运行时清单内的相对文件；省略时同步整包。使用 getGenerationTaskStatus 核对结果。")]
    public static Task<CallToolResult> SyncRuntime(string projectId, string bindingId, string requestId, bool confirmed,
        GenerationAssistantProjectRequests projects, IHttpContextAccessor http, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token,
        [Description("可选的前端运行时相对文件清单，例如 components/yzp-multi-select-summary/yzp-multi-select-summary.vue。")] string[]? uniappPaths = null) =>
        SubmitGeneration(projectId, bindingId, requestId, confirmed, "sync-runtime", projects, http, logger, token, uniappPaths);

    /// <summary>保留原工具和页面参数，单次只投递指定页面的 C# 和 Web 生成。</summary>
    [McpServerTool(Name = "generateJavaAll", ReadOnly = false, Destructive = false),
     Description("沿用原工具名，确认后生成当前项目指定页面的 C# 和 Web 代码。使用原任务编号核对应用结果。")]
    public static Task<CallToolResult> GenerateJavaAll(string configPageId, string bindingId, string requestId, bool confirmed,
        GenerationAssistantProjectRequests projects, IHttpContextAccessor http, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        RunGenerationTool(http, logger, async identity =>
        {
            _ = TableId(configPageId);
            if (!confirmed) throw new BusinessRuleException("请先确认本次单页生成。");
            _ = RequireGenerationId(bindingId);
            _ = RequireGenerationId(requestId);
            return GenerationReceipt(await projects.EnqueueAsync(identity, requestId, bindingId,
                GenerationAssistantQueue.SinglePageAction, token, configPageId));
        });

    /// <summary>只返回当前账号项目中仍获真实批准的绑定，不回显本机配置摘要或目录。</summary>
    [McpServerTool(Name = "listGenerationAssistantBindings", ReadOnly = true),
     Description("列出当前网页登录管理员可选的助手绑定、模式与允许应用的固定动作。")]
    public static Task<CallToolResult> ListGenerationAssistantBindings(GenerationAssistantProjectRequests projects,
        IHttpContextAccessor http, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token) =>
        RunGenerationTool(http, logger, async identity =>
        {
            var bindings = await projects.BindingsAsync(identity, token);
            return Response(new { ok = true, message = "当前项目助手绑定获取成功", data = new
            {
                items = bindings.Select(binding => new { binding.BindingId, binding.ProjectId, binding.RootNamespace, binding.Mode, binding.AllowedActions }),
                count = bindings.Length
            } });
        });

    /// <summary>只回读同账号、同项目的队列状态，不补建任务或重新确认。</summary>
    [McpServerTool(Name = "getGenerationTaskStatus", ReadOnly = true),
     Description("以原 requestId 查询同账号项目的生成助手状态。只有 applied=true 表示本机已经应用。")]
    public static Task<CallToolResult> GetGenerationTaskStatus(string requestId, GenerationAssistantProjectRequests projects,
        IHttpContextAccessor http, ILogger<ConfigurationMetadataMcpTools> logger) =>
        RunGenerationTool(http, logger, identity =>
        {
            _ = RequireGenerationId(requestId);
            return Task.FromResult(GenerationReceipt(projects.Status(identity, requestId)));
        });

    private static Task<CallToolResult> SubmitGeneration(string projectId, string bindingId, string requestId, bool confirmed, string action,
        GenerationAssistantProjectRequests projects, IHttpContextAccessor http, ILogger<ConfigurationMetadataMcpTools> logger, CancellationToken token, string[]? uniappPaths = null) =>
        RunGenerationTool(http, logger, async identity =>
        {
            if (projectId != identity.Actor.ProjectId) throw new UnauthorizedAccessException();
            if (!confirmed) throw new BusinessRuleException("请先确认本次生成助手动作。");
            _ = RequireGenerationId(bindingId);
            _ = RequireGenerationId(requestId);
            return GenerationReceipt(await projects.EnqueueAsync(identity, requestId, bindingId, action, token, uniappPaths: uniappPaths));
        });

    /// <summary>MCP 只接受现有网页认证。异常正文不透出，提交结果不明时按原编号查询。</summary>
    private static async Task<CallToolResult> RunGenerationTool(IHttpContextAccessor http, ILogger logger,
        Func<AuthenticatedIdentity, Task<CallToolResult>> action)
    {
        var context = http.HttpContext;
        if (context?.Items[typeof(AgentRequestIdentity)] is not AgentRequestIdentity request || request.Identity.SessionId <= 0)
            return Failure("YZP_UNAUTHENTICATED", "登录超时，请重新授权。", "reauthorize_and_reconnect");
        if (request.Kind != "web" || request.Identity.GrantId is not null || !request.Identity.Actor.IsAdministrator)
            return Failure("YZP_FORBIDDEN", "生成助手需要当前项目的网页登录管理员。", "request_access");
        try { return await action(request.Identity); }
        catch (Exception error) when (error is UnauthorizedAccessException or FileNotFoundException)
        {
            return Failure("YZP_FORBIDDEN", "当前身份或项目无法使用该助手绑定或任务。", "request_access");
        }
        catch (ArgumentException error) when (error.ParamName == "paths")
        {
            return Failure("YZP_INVALID_ARGUMENT", "请指定至少一个精确匹配前端运行时清单的相对文件路径。", "correct_arguments");
        }
        catch (ArgumentException)
        {
            return Failure("YZP_INVALID_ARGUMENT", "请核对页面标识和助手编号，助手编号须为小写 UUID。", "correct_arguments");
        }
        catch (GenerationSubmissionRejectedException error)
        {
            return Failure("YZP_VALIDATION_FAILED", error.Message, "correct_arguments");
        }
        catch (BusinessRuleException error)
        {
            return Failure("YZP_VALIDATION_FAILED", error.Message, "correct_arguments");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var trace = Guid.NewGuid().ToString("D");
            logger.LogWarning("MCP 生成助手结果待确认。traceId={TraceId},exceptionType={ExceptionType}", trace, error.GetType().FullName);
            return Failure("YZP_RESULT_UNKNOWN", "助手结果待确认，请用原编号查询。", "read_back_before_retry", trace, "unknown");
        }
    }

    /// <summary>只接受队列协议的原始请求编号，调用方始终保留原值进行回读。</summary>
    private static string RequireGenerationId(string value) =>
        Guid.TryParseExact(value, "D", out var id) && id.ToString("D") == value
        ? value : throw new ArgumentException("助手编号无效。");

    /// <summary>应用成功由本机回执决定，入队和预览只回报准确状态。</summary>
    private static CallToolResult GenerationReceipt(AssistantTaskView task) =>
        Response(new
        {
            ok = task.Applied,
            message = task.Applied ? "本机助手已应用。" : "本机尚无已应用回执，请查看任务状态。",
            data = new
            {
                task.RequestId, task.BindingId, task.ProjectId, task.Action, task.ConfigPageId, task.UniappPaths, task.Status, task.Applied, task.Outcome,
                task.CreatedAt, task.ExpiresAt,
                preview = task.Preview is null ? null : new { task.Preview.RequiredActions, task.Preview.CreatedFiles,
                    task.Preview.ReplacedFiles, task.Preview.DeletedFiles, task.Preview.PreservedFiles, task.Preview.ErrorCode },
                application = task.Application is null ? null : new { task.Application.WrittenFiles, task.Application.DeletedFiles,
                    task.Application.PreservedFiles, task.Application.ErrorCode }
            }
        });
}
