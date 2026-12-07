using Metarill.Api.Infrastructure;
using Metarill.Core.Contracts;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc;

namespace Metarill.Api.Controllers;

/// <summary>沿用原配置加载按钮的 POST 和异步任务回执。</summary>
[ApiController, Route("api/admin/sys/system_maintenance/project_config")]
public sealed class ProjectConfigurationReloadController(ProjectConfigurationReload tasks, ISecurityIdentityAccessor identities,
    CustomPageAccess access) : ControllerBase
{
    [HttpPost("reload")]
    public R<string> Reload() => R<string>.Success(tasks.Submit(identities.RequireIdentity(), access));
}
