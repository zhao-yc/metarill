using Metarill.Runtime.Agent;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Agent.Tests;

/// <summary>执行真实认证、审计与授权服务，数据库传输使用既有隔离内存夹具。</summary>
public sealed class ProjectAccountAccessPolicyTests
{
    private const string Password = "离线Realm-Password879";

    [Fact]
    public async Task Web绑定真实后台版本并只按显式策略兼容旧会话()
    {
        using var f = new PrincipalRealmFixture();
        var policy = new MutablePolicy();
        var auth = Authentication(f, policy);
        Assert.Null(await auth.AuthenticateAsync(f.Token, f.DemoProject));
        policy.AllowLegacy = true;
        Assert.NotNull(await auth.AuthenticateAsync(f.Token, f.DemoProject));
        Assert.Equal(new ProjectAccountAccessSubject(8L, f.PlatformProject, f.PlatformAdmin), policy.Subject);
        policy.AllowLegacy = false;

        var signed = await auth.LoginAsync("realm-test", Password);
        var saved = f.Provider.Rows["sys_session"].Single(row => SqlRowStore.Text(row, "token_hash") == PasswordHasher.Digest(signed.Token));
        var digest = Assert.IsType<string>(saved[ProjectAccountAccessProof.Column]);
        Assert.Matches("^[0-9a-f]{64}$", digest);
        Assert.NotEqual(policy.Version, digest);
        Assert.DoesNotContain(ProjectAccountAccessProof.Column, signed.User.Keys);
        Assert.NotNull(await auth.AuthenticateAsync(signed.Token, f.DemoProject));
        Assert.Null(await Authentication(f, null).AuthenticateAsync(signed.Token, f.DemoProject));

        policy.Active = false;
        Assert.Null(await auth.AuthenticateAsync(signed.Token, f.DemoProject));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => auth.LoginAsync("realm-test", Password));
        policy.Version = "恢复后的版本";
        policy.Active = true;
        Assert.Null(await auth.AuthenticateAsync(signed.Token, f.DemoProject));
        Assert.NotNull(await auth.AuthenticateAsync((await auth.LoginAsync("realm-test", Password)).Token, f.DemoProject));
    }

    [Fact]
    public async Task 设备兑换继承审批时的版本且轮换后拒绝访问续期和任务投递()
    {
        using var f = new PrincipalRealmFixture();
        var policy = new MutablePolicy();
        var auth = Authentication(f, policy);
        var oauth = new AgentOAuthService(f.Store, f.Registry, f.Ids, new(), accountAccess: policy);
        var identity = await SignIn();
        var staleDevice = await PendingDevice(identity);
        policy.Version = "审批后轮换";
        var refused = await Assert.ThrowsAsync<AgentOAuthException>(() => Exchange(staleDevice));
        Assert.Equal("access_denied", refused.Error);
        Assert.DoesNotContain(f.Provider.Rows["sys_session"], row => SqlRowStore.Text(row, "kind") == "agent");

        identity = await SignIn();
        var validDevice = await PendingDevice(identity);
        var pair = await Exchange(validDevice);
        var token = Assert.IsType<string>(pair["access_token"]);
        var refresh = Assert.IsType<string>(pair["refresh_token"]);
        var agent = Assert.IsType<AuthenticatedIdentity>(await auth.AuthenticateAsync(token, f.DemoProject));
        var grant = f.Row("sys_agent_grant", agent.GrantId!.Value);
        Assert.Equal(grant[ProjectAccountAccessProof.Column], f.Row("sys_session", agent.SessionId)[ProjectAccountAccessProof.Column]);
        await oauth.RequireApprovedGrantAsync(agent.GrantId.Value, identity);
        var rotated = await oauth.TokenAsync(AgentOAuthService.ClientId, "refresh_token", null, refresh);
        var live = Assert.IsType<string>(rotated["access_token"]);
        var liveRefresh = Assert.IsType<string>(rotated["refresh_token"]);
        Assert.NotNull(await auth.AuthenticateAsync(live, f.DemoProject));

        policy.Version = "访问后轮换";
        Assert.Null(await auth.AuthenticateAsync(live, f.DemoProject));
        var failure = await Assert.ThrowsAsync<AgentOAuthException>(() =>
            oauth.TokenAsync(AgentOAuthService.ClientId, "refresh_token", null, liveRefresh));
        Assert.Equal("invalid_grant", failure.Error);
        var current = await SignIn();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => oauth.RequireApprovedGrantAsync(agent.GrantId.Value, current));

        async Task<AuthenticatedIdentity> SignIn() => Assert.IsType<AuthenticatedIdentity>(await auth.AuthenticateAsync(
            (await auth.LoginAsync("realm-test", Password)).Token, f.DemoProject));

        async Task<Dictionary<string,object?>> PendingDevice(AuthenticatedIdentity approving)
        {
            var device = await oauth.StartDeviceAsync(AgentOAuthService.ClientId, "合成 CLI");
            await oauth.ApproveAsync(Assert.IsType<string>(device["user_code"]), true, approving);
            return device;
        }

        Task<Dictionary<string,object?>> Exchange(Dictionary<string,object?> device) => oauth.TokenAsync(
            AgentOAuthService.ClientId, AgentOAuthService.DeviceGrant, Assert.IsType<string>(device["device_code"]), null);
    }

    [Fact]
    public async Task 已通过入口认证的请求仍须在写事务内复核版本()
    {
        using var f = new PrincipalRealmFixture();
        var policy = new MutablePolicy();
        var auth = Authentication(f, policy);
        var metadata = new MetadataRepository(f.Store, f.Registry);
        await metadata.SeedAsync(f.Registry.Platform);
        await metadata.SeedAsync(f.Registry.Demo);
        var reader = new SecurityRealmCurrentReader(f.Store, f.Registry,
            new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store), policy);
        var token = (await auth.LoginAsync("realm-test", Password)).Token;
        var identity = Assert.IsType<AuthenticatedIdentity>(await auth.AuthenticateAsync(token, f.DemoProject));
        Assert.Equal(identity.SessionId, (await f.Session.InTransactionAsync(() => SecurityRealmCurrentReaderTests.Read(f, identity, reader))).SessionId);
        policy.Version = "一次写入准备之后轮换";
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.Session.InTransactionAsync(() => SecurityRealmCurrentReaderTests.Read(f, identity, reader)));
    }

    private static AuthenticationService Authentication(PrincipalRealmFixture f, IProjectAccountAccessPolicy? policy) =>
        new(f.Store, f.Ids, f.Registry, new PlatformSecuritySessionPolicy(f.Store), accountAccess: policy);

    private sealed class MutablePolicy : IProjectAccountAccessPolicy
    {
        internal bool Active { get; set; } = true;
        internal bool AllowLegacy { get; set; }
        internal string Version { get; set; } = "初始版本";
        internal ProjectAccountAccessSubject? Subject { get; private set; }

        public ValueTask<ProjectAccountAccessState?> ReadAsync(ProjectAccountAccessSubject subject, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Subject = subject;
            return ValueTask.FromResult(Active ? new ProjectAccountAccessState(Version, AllowLegacy) : null);
        }
    }
}
