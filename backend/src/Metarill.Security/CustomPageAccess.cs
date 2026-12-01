using System.Data.Common;
using Metarill.Core.Security;

namespace Metarill.Runtime.Security;

/// <summary>手写业务必须消费精确数据管控标志，页面动作和按钮的展示快照只供前端使用。</summary>
public readonly record struct CustomPageAccessDecision(bool Allowed, bool ExactDataManage);

/// <summary>以请求内真实身份检查已登记的自定义页面。写入前可在同一事务按当前授权复核。</summary>
public sealed class CustomPageAccess(ISecurityIdentityAccessor authorization, SecurityRealmMutationGuard coordinator)
{
    /// <summary>校验已启用的原动作及选传按钮。普通角色必须同时拥有查看、目标动作及该按钮。</summary>
    public CustomPageAccessDecision Check(string pageId, string action, string? buttonId = null) =>
        CheckIdentity(authorization.RequireIdentity(), pageId, action, buttonId);

    /// <summary>手写写操作应在取得业务记录锁前调用，返回当前角色的数据范围决策。</summary>
    public Task<CustomPageAccessDecision> RequireCurrentAsync(string pageId, string action, DbTransaction transaction,
        string? buttonId = null, CancellationToken cancellationToken = default) =>
        coordinator.RequireCustomPageAsync(pageId, action, buttonId, transaction, cancellationToken);

    /// <summary>读取手写业务需要的可信当前账号匹配值。调用方使用固定字段名和参数化查询。</summary>
    public ExactDataManageValues ResolveExactDataManage(string pageId, string action, string managerField, string? buttonId = null)
    {
        var identity = authorization.RequireIdentity();
        var decision = CheckIdentity(identity, pageId, action, buttonId);
        if (!decision.Allowed) throw new UnauthorizedAccessException("无此自定义页面操作权限。");
        return ExactDataManageIdentity.ResolveRequired(identity, decision.ExactDataManage, managerField);
    }

    internal static bool HasWebScope(AuthenticatedIdentity identity) =>
        identity.SessionId > 0 && identity.GrantId is null && identity.Actor.ProjectId == identity.PrincipalProjectId &&
        identity.Actor.AdminTypeId == identity.PrincipalAdminTypeId;

    internal static CustomPageAccessDecision CheckIdentity(AuthenticatedIdentity identity, string page, string action, string? button)
    {
        return HasWebScope(identity) ? identity.CustomPages.Check(page, action, button) : default;
    }
}

internal sealed class CustomPagePermission(HashSet<string> actions, HashSet<string> buttons)
{
    internal HashSet<string> Actions { get; } = actions;
    internal HashSet<string> Buttons { get; } = buttons;
    internal Dictionary<string, CustomPageRoleGrant> Grants { get; } = new(StringComparer.Ordinal);

    internal CustomPageRoleGrant ForRole(string id, bool scoped)
    {
        if (!Grants.TryGetValue(id, out var grant)) Grants.Add(id, grant = new(scoped));
        return grant;
    }
}

internal sealed class CustomPageRoleGrant(bool exactDataManage)
{
    internal bool ExactDataManage { get; } = exactDataManage;
    internal HashSet<string> Actions { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Buttons { get; } = new(StringComparer.Ordinal);
}

internal sealed class CustomPagePermissionContext(IReadOnlyDictionary<string, CustomPagePermission> pages, bool super)
{
    internal static CustomPagePermissionContext Empty { get; } = new(new Dictionary<string, CustomPagePermission>(), false);

    internal bool HasScopedAccess => !super && pages.Values.Any(page =>
        page.Grants.Values.Any(role => role.ExactDataManage && role.Actions.Contains("is_query")));

    /// <summary>范围角色只在满足整个检查时参与判断，非范围的其他动作或按钮不能解除限制。</summary>
    internal CustomPageAccessDecision Check(string id, string action, string? button)
    {
        if (!pages.TryGetValue(id, out var page) || !page.Actions.Contains(action) ||
            (button is not null && !page.Buttons.Contains(button))) return default;
        if (super) return new(true, false);
        var matching = page.Grants.Values.Where(grant => grant.Actions.Contains("is_query") && grant.Actions.Contains(action) &&
            (button is null || grant.Buttons.Contains(button))).ToArray();
        return matching.Length == 0 ? default : new(true, matching.All(grant => grant.ExactDataManage));
    }

    /// <summary>只显示同角色已授查看的页面动作和按钮。超级身份仍由原 isSuper 字段声明。</summary>
    internal (Dictionary<string, string[]> Pages, HashSet<string> Buttons) Snapshot()
    {
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var buttons = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, page) in pages)
        {
            if (super)
            {
                result.Add(id, page.Actions.Order(StringComparer.Ordinal).ToArray());
                buttons.UnionWith(page.Buttons);
                continue;
            }
            var readable = page.Grants.Values.Where(grant => grant.Actions.Contains("is_query")).ToArray();
            if (readable.Length == 0) continue;
            result.Add(id, readable.SelectMany(grant => grant.Actions).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
            buttons.UnionWith(readable.SelectMany(grant => grant.Buttons));
        }
        return (result, buttons);
    }
}
