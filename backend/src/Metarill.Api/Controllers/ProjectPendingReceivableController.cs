using Metarill.Core.Contracts;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Finance;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Metarill.Api.Controllers;

public sealed record PendingReceivableRequest(int PageNo = 1, int PageSize = 10);

/// <summary>原首页的按计划和按合同回款清单。权限不足时，原页面隐藏清单。</summary>
[ApiController, Route("api/admin/custom/index")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProjectPendingReceivableController(ProjectPendingReceivableBusiness business) : ControllerBase
{
    [HttpPost("pending_receivables")]
    public async Task<R<PendingReceivablesPage<PendingReceivableItem>>> Plans(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PendingReceivableRequest? request, CancellationToken token)
    {
        AgentRequestAuthentication.RequireWeb(HttpContext);
        return Result(await business.PlansAsync(request?.PageNo ?? 1, request?.PageSize ?? 10, token));
    }

    [HttpPost("pending_receivables_by_contract")]
    public async Task<R<PendingReceivablesPage<PendingReceivableContract>>> Contracts(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PendingReceivableRequest? request, CancellationToken token)
    {
        AgentRequestAuthentication.RequireWeb(HttpContext);
        return Result(await business.ContractsAsync(request?.PageNo ?? 1, request?.PageSize ?? 10, token));
    }

    private static R<T> Result<T>(T? data) where T : class
    {
        if (data is not null) return R<T>.Success(data);
        var denied = R<T>.Error("权限不足");
        denied.Map["permissionDenied"] = true;
        return denied;
    }
}
