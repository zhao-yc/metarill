using Metarill.Api.GenerationAssistant;
using Metarill.Core.Contracts;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc;

namespace Metarill.Api.Controllers;

/// <summary>保留首页原三个GET和人工确认，每次只排队对应动作；平台不接收本机目录或执行命令。</summary>
[ApiController, Route("api/admin/custom/index")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GenerationRequestController(HttpRuntimeAuthorization authorization,
    GenerationAssistantProjectRequests projects) : ControllerBase
{
    /// <summary>生成配置只确认配置范围，不扩大为页面和运行时。</summary>
    [HttpGet("generate_project_config")]
    public Task<R<AssistantTaskView>> ProjectConfiguration(CancellationToken token) => Enqueue("generate-project-config", token);
    /// <summary>同步运行时只确认运行时范围，缺依赖回原按钮分别确认。</summary>
    [HttpGet("sync_runtime")]
    public Task<R<AssistantTaskView>> Runtime(CancellationToken token) => Enqueue("sync-runtime", token);
    /// <summary>生成全部页面只确认页面范围，没有完整ZIP伪成功。</summary>
    [HttpGet("generate_all_page")]
    public Task<R<AssistantTaskView>> Pages(CancellationToken token) => Enqueue("generate-all-page", token);

    /// <summary>账号和项目只来自真实Web会话；UUID/确认/绑定头限定本次动作，任何query或正文均拒绝。</summary>
    private async Task<R<AssistantTaskView>> Enqueue(string action, CancellationToken token)
    {
        var identity = AgentRequestAuthentication.RequireWeb(HttpContext).Identity;
        authorization.RequireAdministrator();
        if (Request.Query.Count != 0 || Request.ContentLength > 0 || Request.Headers.TransferEncoding.Count != 0) throw new InvalidOperationException("生成入口不接受项目、路径、命令或请求参数，请使用当前授权项目。");
        var (requestId, binding) = ReadConfirmation(Request);
        var task = await projects.EnqueueAsync(identity, requestId, binding, action, token);
        Response.Headers.CacheControl = "private, no-store";
        return R<AssistantTaskView>.Success(task);
    }
    /// <summary>固定头只允许唯一有界值，不从query选择身份、设备或本机目录。</summary>
    internal static (string RequestId, string Binding) ReadConfirmation(HttpRequest request)
    {
        string Header(string name)
        {
            var values = request.Headers[name];
            if (values.Count != 1 || values[0] is not { Length: > 0 and <= 100 } value)
                throw new InvalidOperationException("生成助手确认头缺失或重复。");
            return value;
        }
        if (Header("X-Yzp-Agent-Confirm") != "true") throw new InvalidOperationException("请先确认本次原按钮动作。");
        return (Header("X-Yzp-Agent-Request-Id"), Header("X-Metarill-Assistant-Binding"));
    }
}
