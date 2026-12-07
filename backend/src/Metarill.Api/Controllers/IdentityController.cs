using System.Globalization;
using Metarill.Api.GenerationAssistant;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Metarill.Api.Controllers;

[ApiController,Route("api/admin/sys/yz_manager")]
public sealed class IdentityController(AuthenticationService authentication,HttpRuntimeAuthorization authorization,MenuWorkbenchBusiness menus,SqlRowStore store,MetadataRegistry registry,LoginCapVerifier cap):ControllerBase
{
    /// <summary>兼容既有表单协议；不返回密码或会话摘要。</summary>
    [HttpPost("login"),EnableRateLimiting("login")]
    public async Task<R<Dictionary<string,object?>>> Login([FromForm]string username,[FromForm]string password,CancellationToken cancellationToken,[FromForm]string? captchaVerification=null)
    {
        await authentication.CheckLoginLocksAsync(username,HttpContext.Connection.RemoteIpAddress?.ToString(),cancellationToken);
        await cap.VerifyAsync(captchaVerification,cancellationToken);
        try
        {
            var result=await authentication.LoginFromWebAsync(username,password,HttpContext.Connection.RemoteIpAddress?.ToString(),cancellationToken);
            var response=R<Dictionary<string,object?>>.Success(result.User);response.Map["loginStateId"]=result.Token;return response;
        }
        catch(UnauthorizedAccessException failure) when(AuthenticationService.IsLoginRejection(failure))
        {
            // 保留原登录提示并统一账号不存在、密码错误和账号不可用的公开响应。
            return R<Dictionary<string,object?>>.Error("用户名或者密码错误");
        }
    }
    /// <summary>原匿名配置只含启用状态和公开站点地址，禁止缓存过期关闭状态。</summary>
    [HttpGet("cap-config"),ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]public R<object> CapConfig()=>cap.PublicConfiguration();
    [HttpPost("exit_login")]public async Task<R<object>> Logout(CancellationToken cancellationToken){await authentication.LogoutAsync(authorization.RequireIdentity().SessionId,cancellationToken);return R<object>.Success();}
    [HttpGet("getMenu")]public async Task<object> GetMenu(CancellationToken cancellationToken)
    {
        return new { code = 200, menu = await menus.NavigationAsync(cancellationToken), permissions = Permissions() };
    }
    [HttpGet("getCurrentPermissions")]public R<object> CurrentPermissions()=>R<object>.Success(Permissions());
    private object Permissions()
    {
        var identity=authorization.RequireIdentity();
        var pages=registry.Platform.ConfigPages.Concat(registry.Demo.ConfigPages).ToDictionary(p=>p.Id,p=>(identity.Actor.IsAdministrator?new[]{"is_query","is_new","is_update","is_delete","is_all","is_export"}:identity.Permissions.Where(v=>v.StartsWith(p.Id+":",StringComparison.Ordinal)).Select(v=>v[(p.Id.Length+1)..]).ToArray()));
        var buttons = identity.Actor.IsAdministrator
            ? registry.Platform.ConfigButtons.Where(button => !SecurityCustomPageResource.HasCustomOwner(button))
                .Select(button => button.TryGetProperty("id", out var id) ? id.ToString() : "")
            : identity.ButtonIds;
        return new{isSuper=identity.Actor.IsAdministrator,pagePermissions=pages,buttonPermissions=identity.AppendCustomPagePermissions(pages,buttons)};
    }
    /// <summary>原改密页区分密码校验和登录失败，密码摘要及旧会话在同一事务内更新。</summary>
    [HttpGet("edit_password")]
    public Task<R<object>> ChangePassword([FromQuery]string oldPwd, [FromQuery]string pwd, CancellationToken cancellationToken)
    {
        var identity = authorization.RequireIdentity();
        var accountId = identity.Actor.AccountId;
        return store.Session.InTransactionAsync(async () =>
        {
            // 登录同样先锁账号，确保验证旧密码后的会话签发不会跨过本次改密提交。
            var account = (await store.ReadForUpdateAsync("yz_manager", new Dictionary<string, object?> { ["id"] = accountId }, cancellationToken)).SingleOrDefault();
            if (account is null || !AuthenticationService.AccountActive(account) ||
                SqlRowStore.Text(account, "yz_admin_type_id") != identity.PrincipalAdminTypeId)
                throw new WebSessionExpiredException();
            var sessions = await store.ReadForUpdateAsync("sys_session", new Dictionary<string, object?> { ["account_id"] = accountId }, cancellationToken);
            if (!sessions.Any(session => SqlRowStore.Id(session) == identity.SessionId &&
                SqlRowStore.Text(session, "kind") == "web" && session.GetValueOrDefault("grant_id") is null &&
                session.GetValueOrDefault("expires_at") is DateTime expiresAt && expiresAt > DateTime.UtcNow))
                throw new WebSessionExpiredException();

            if (!authentication.VerifyStoredPassword(oldPwd, account))
                throw new BusinessRuleException("原密码不正确");
            if (string.Equals(oldPwd, pwd, StringComparison.Ordinal))
                throw new BusinessRuleException("新旧密码不能相同");

            var changed = await store.UpdateAsync("yz_manager", accountId, new Dictionary<string, object?>
                { ["password"] = PasswordHasher.Hash(pwd), ["salt"] = null, ["old_password"] = null }, cancellationToken);
            if (changed != 1) throw new InvalidOperationException("密码修改失败，请重试。");
            var revokedAt = DateTime.UtcNow;
            foreach (var session in sessions)
                if (await store.UpdateAsync("sys_session", SqlRowStore.Id(session), new Dictionary<string, object?>
                    { ["delete_no"] = revokedAt }, cancellationToken) != 1)
                    throw new InvalidOperationException("密码修改失败，请重试。");
            return R<object>.Success();
        }, cancellationToken);
    }
}
[ApiController,Route("api/admin/sys/index")]
public sealed class WorkspaceController(SqlRowStore store,HttpRuntimeAuthorization authorization):ControllerBase
{
    /// <summary>恢复原管理员选择器，只读当前账号页允许查询的项目账户，不返回密码、令牌或会话字段。</summary>
    [HttpGet("findNameIdYzManager"),ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public async Task<R<object>> Managers(CancellationToken cancellationToken)
    {
        var actor=authorization.RequireActor();authorization.RequirePagePermission("6031906822946816","list");
        var rows=await store.ReadProjectedAsync("yz_manager",["id","real_name","name"],
            new Dictionary<string,object?>{{"yz_project_id",long.Parse(actor.ProjectId,System.Globalization.CultureInfo.InvariantCulture)}},cancellationToken);
        // 原选择器文本固定为姓名—用户名；null遵循原Java字符串拼接语义，标识始终为字符串。
        string Text(Dictionary<string,object?> row,string name)=>row.GetValueOrDefault(name) is null?"null":SqlRowStore.Text(row,name);
        return R<object>.Success(rows.Select(row=>new{value=SqlRowStore.Text(row,"id"),text=Text(row,"real_name")+"—"+Text(row,"name")}).ToArray());
    }
    /// <summary>旧设备选择器只读取当前账号的活动设备及其显示字段。</summary>
    [HttpGet("findNameIdYzManagerDevices"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<R<object>> Devices(CancellationToken cancellationToken)
    {
        var actor = authorization.RequireActor();
        var rows = await store.ReadProjectedAsync("yz_manager_devices", ["id", "name"],
            new Dictionary<string, object?> { ["yz_manager_id"] = actor.AccountId }, cancellationToken);
        return R<object>.Success(rows.Select(row => new WorkspaceOption(SqlRowStore.Text(row, "id"), SqlRowStore.Text(row, "name"))).ToArray());
    }

    /// <summary>项目候选来自本人设备的实际绑定。工作区选择仅供开发操作使用，身份项目及后续授权仍由服务端判定。</summary>
    [HttpGet("findNameIdYzProject"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<R<object>> Projects([FromQuery] string? yzManagerDevicesId, CancellationToken cancellationToken)
    {
        var identity = authorization.RequireIdentity();
        if (string.IsNullOrWhiteSpace(yzManagerDevicesId)) return R<object>.Success(Array.Empty<WorkspaceOption>());
        if (!long.TryParse(yzManagerDevicesId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var deviceId) || deviceId <= 0)
            return R<object>.Error("设备不存在或无权访问");

        var accountId = identity.Actor.AccountId;
        var devices = await store.ReadProjectedAsync("yz_manager_devices", ["id"],
            new Dictionary<string, object?> { ["id"] = deviceId, ["yz_manager_id"] = accountId }, cancellationToken);
        if (devices.Count != 1) return R<object>.Error("设备不存在或无权访问");

        var scope = new Dictionary<string, object?> { ["yz_manager_devices_id"] = deviceId };
        if (!identity.Actor.IsAdministrator)
            scope["yz_project_id"] = long.Parse(identity.PrincipalProjectId, CultureInfo.InvariantCulture);
        var configurations = await store.ReadProjectedAsync("yz_manager_devices_project",
            ["id", "yz_project_id", "yz_manager_id", "update_time"], scope, cancellationToken);
        var ids = new List<long>();
        foreach (var group in configurations.GroupBy(row => SqlRowStore.Text(row, "yz_project_id"), StringComparer.Ordinal))
        {
            if (!long.TryParse(group.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var projectId) || projectId <= 0) continue;
            // 与在线助手使用同一最新配置规则，账号不匹配时不能回退到本设备的旧记录。
            var latest = GenerationAssistantDeviceScopeReader.LatestConfiguration(group)!;
            if (SqlRowStore.Text(latest, "yz_manager_id") == accountId.ToString(CultureInfo.InvariantCulture))
                ids.Add(projectId);
        }

        var options = new List<WorkspaceOption>();
        foreach (var batch in ids.Distinct().Chunk(1000))
            foreach (var row in await store.ReadProjectedByIdsAsync("yz_project", ["id", "name"], batch, token: cancellationToken))
            {
                var id = SqlRowStore.Text(row, "id");
                var name = SqlRowStore.Text(row, "name");
                options.Add(new(id, string.IsNullOrWhiteSpace(name) ? id : name));
            }
        return options.Count == 0
            ? R<object>.Error("当前设备未配置项目，请先在设备项目配置中维护")
            : R<object>.Success(options.OrderBy(option => option.Name, StringComparer.Ordinal).ThenBy(option => option.Id, StringComparer.Ordinal).ToArray());
    }

    private sealed record WorkspaceOption(string Id, string Name)
    {
        public string Value => Id;
        public string Text => Name;
    }
}
