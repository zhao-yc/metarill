using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Platform.Generated.Entities;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc;

namespace Metarill.Api.Monitoring;

/// <summary>接入原立即检测按钮，只使用服务端已保存的监控目标。</summary>
public sealed class ProjectMonitorButton(ProjectMonitorChecks checks, HttpRuntimeAuthorization authorization) : IOriginalBusinessButtonHandler
{
    public string ButtonId => LegacyProjectMonitoring.CheckButtonId;
    public string Path => LegacyProjectMonitoring.CheckPath;

    public async Task<IActionResult> ExecuteAsync(OriginalBusinessButtonRequest request, CancellationToken token)
    {
        if (!long.TryParse(request.EntityId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new BusinessRuleException("监控目标ID不能为空。");
        var actor = authorization.RequireActor();
        var record = await checks.CheckAsync(id, (transaction, ct) => authorization.RequireButtonCurrentAsync(
            LegacyProjectMonitoring.TargetPageId, ButtonId, actor, transaction, ct), token);
        return new OkObjectResult(R<ProjectMonitorRecord>.Success(record));
    }
}
