using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Agent;
using Microsoft.AspNetCore.Mvc;

namespace Metarill.Api.Controllers;

/// <summary>原项目监控直调入口复用同一个按钮、登录态和记录检查。</summary>
[ApiController]
public sealed class ProjectMonitorController(OriginalBusinessButtonExecutor buttons) : ControllerBase
{
    [HttpPost("api" + LegacyProjectMonitoring.CheckPath), RequestSizeLimit(4096)]
    public async Task<IActionResult> Check(CancellationToken token)
    {
        var values = Request.Query["id"];
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(token);
            if (Request.Query.Count != 0 || form.Count != 1 || form.Files.Count != 0)
                throw new BusinessRuleException("监控检测只接受唯一目标ID。");
            values = form["id"];
        }
        else if (Request.Query.Count != 1)
            throw new BusinessRuleException("监控检测只接受唯一目标ID。");
        if (values.Count != 1) throw new BusinessRuleException("监控检测只接受唯一目标ID。");
        return await buttons.ExecuteAsync(new(LegacyProjectMonitoring.CheckButtonId, values[0]), HttpContext, token);
    }
}
