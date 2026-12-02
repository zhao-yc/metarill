using System.Globalization;

namespace Metarill.Runtime.Security;

/// <summary>账号主身份来自服务端，工作区切换不改变策略归属。</summary>
public sealed record ProjectAccountAccessSubject(long AccountId, string ProjectId, string AdminTypeId);

/// <summary>版本由项目维护，停用、暂停、恢复或业务归属变化时须轮换版本。</summary>
public sealed record ProjectAccountAccessState(string Version, bool AllowUnversionedCredentials = false);

/// <summary>宿主可选注册，用同一策略判断 Web 和 Agent 的业务访问状态。</summary>
public interface IProjectAccountAccessPolicy
{
    /// <summary>返回 null 表示当前不可访问。策略可读取项目状态，但不接收凭据或密码摘要。</summary>
    ValueTask<ProjectAccountAccessState?> ReadAsync(ProjectAccountAccessSubject subject, CancellationToken cancellationToken);
}

/// <summary>签发和复核使用相同的账号及业务版本摘要，不保存项目提供的原始版本值。</summary>
public readonly record struct ProjectAccountAccessProof(bool Active, string? Digest, bool AllowsUnversioned)
{
    public const string Column = "account_access_digest";

    public static async ValueTask<ProjectAccountAccessProof> ReadAsync(IProjectAccountAccessPolicy? policy,
        long accountId, string projectId, string adminTypeId, CancellationToken token)
    {
        if (policy is null) return new(true, null, true);
        var state = await policy.ReadAsync(new(accountId, projectId, adminTypeId), token);
        if (state is null || string.IsNullOrWhiteSpace(state.Version) || state.Version.Length > 1024) return default;
        var identity = accountId.ToString(CultureInfo.InvariantCulture) + ":" + projectId + ":" + adminTypeId;
        return new(true, PasswordHasher.Digest("metarill-account-access-v1:" + identity + ":" + state.Version),
            state.AllowUnversionedCredentials);
    }

    /// <summary>仅未绑定的历史凭据可走项目显式兼容，已有摘要时必须匹配当前版本。</summary>
    public bool Accepts(object? recorded) => Active && (recorded is null ? AllowsUnversioned :
        recorded is string value && Digest is not null && StringComparer.Ordinal.Equals(value, Digest));
}
