using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Security;

public sealed record AccountAppearance(bool Enabled, string? ThemeKey);

/// <summary>当前后台账号的外观偏好独立于工作区选择及账号管理页面的编辑权限。</summary>
public sealed class AccountAppearanceBusiness(SqlRowStore store)
{
    private const string Table = "yz_manager";
    private const string Theme = "appearance_theme_key";
    private static readonly string[] Projection = [Theme];
    private static readonly HashSet<string> Presets = new(StringComparer.Ordinal)
    {
        "red", "pink", "orange", "yellow", "lime", "green", "teal", "cyan", "blue", "indigo", "purple", "black"
    };

    public async Task<R<AccountAppearance>> ReadAsync(AuthenticatedIdentity identity, CancellationToken token)
    {
        var scope = AccountScope(identity);
        var rows = await store.ReadProjectedAsync(Table, Projection, scope, token);
        if (rows.Count == 0) return R<AccountAppearance>.Error("当前后台账号不可用");
        var key = rows.Single()[Theme] as string;
        return R<AccountAppearance>.Success(new(true, key is not null && Presets.Contains(key) ? key : null));
    }

    /// <summary>显式 null 恢复项目默认。先在事务内锁定当前账号，再写入唯一允许的字段。</summary>
    public Task<R<AccountAppearance>> SaveAsync(AuthenticatedIdentity identity, JsonElement body, CancellationToken token)
    {
        var scope = AccountScope(identity);
        if (body.ValueKind != JsonValueKind.Object)
            return Task.FromResult(R<AccountAppearance>.Error("请提交主题色或恢复项目默认"));
        var properties = body.EnumerateObject();
        if (!properties.MoveNext() || !properties.Current.NameEquals("themeKey"))
            return Task.FromResult(R<AccountAppearance>.Error("请提交主题色或恢复项目默认"));
        var theme = properties.Current.Value;
        if (properties.MoveNext()) return Task.FromResult(R<AccountAppearance>.Error("请提交主题色或恢复项目默认"));

        var key = theme.ValueKind == JsonValueKind.String ? theme.GetString() : null;
        if (theme.ValueKind != JsonValueKind.Null && (key is null || !Presets.Contains(key)))
            return Task.FromResult(R<AccountAppearance>.Error("请选择有效的预设主题色"));

        return store.Session.InTransactionAsync(async () =>
        {
            var current = await store.ReadProjectedForUpdateAsync(Table, Projection, scope, token);
            if (current.Count == 0) return R<AccountAppearance>.Error("当前后台账号不可用");
            await store.UpdateAsync(Table, identity.Actor.AccountId, new Dictionary<string, object?> { [Theme] = key }, token);
            return R<AccountAppearance>.Success(new(true, key));
        }, token);
    }

    private static Dictionary<string, object?> AccountScope(AuthenticatedIdentity identity)
    {
        if (identity.GrantId is not null || identity.SessionId <= 0 || identity.Actor.AccountId <= 0
            || !long.TryParse(identity.PrincipalProjectId, NumberStyles.None, CultureInfo.InvariantCulture, out var project) || project <= 0
            || !long.TryParse(identity.PrincipalAdminTypeId, NumberStyles.None, CultureInfo.InvariantCulture, out var adminType) || adminType <= 0)
            throw new UnauthorizedAccessException("需要真实网页登录会话。");
        return new() { ["id"] = identity.Actor.AccountId, ["yz_project_id"] = project, ["yz_admin_type_id"] = adminType };
    }
}
