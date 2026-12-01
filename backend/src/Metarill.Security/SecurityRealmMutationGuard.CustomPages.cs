using System.Data.Common;

namespace Metarill.Runtime.Security;

public sealed partial class SecurityRealmMutationGuard
{
    /// <summary>自定义页写入使用原事务的项目、后台、会话与角色锁，不能借其他库的旧授权。</summary>
    internal async Task<CustomPageAccessDecision> RequireCustomPageAsync(string pageId, string action, string? buttonId,
        DbTransaction transaction, CancellationToken token)
    {
        var request = RequireRequest(authorization.RequireIdentity().Actor, transaction);
        var original = CustomPageAccess.CheckIdentity(request, pageId, action, buttonId);
        if (!original.Allowed) throw new UnauthorizedAccessException("无此自定义页面操作权限。");
        var state = await PrepareLocksAsync(request, "", null, new Dictionary<string, object?>(), token);
        var current = await ReadCurrentAsync(request, state, token);
        var decision = CustomPageAccess.CheckIdentity(current.Identity, pageId, action, buttonId);
        if (!decision.Allowed || decision.ExactDataManage != original.ExactDataManage ||
            decision.ExactDataManage && (request.ExactDataManageMatchField != current.Identity.ExactDataManageMatchField ||
                !SameValue(request.ExactDataManageMatchValue, current.Identity.ExactDataManageMatchValue)))
            throw new UnauthorizedAccessException("当前自定义页面权限或数据范围已变化，请刷新后重试。");
        return decision;
    }
}
