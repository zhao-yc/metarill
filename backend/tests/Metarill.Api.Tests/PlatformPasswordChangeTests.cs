using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class PlatformPasswordChangeTests
{
    private const string Current = "离线Realm-Password879";
    private const string Replacement = "Offline-New1";

    /// <summary>原改密页收到可展示的校验消息，失败不改变密码和会话。</summary>
    [Fact]
    public Task Original_password_form_reports_validation_and_keeps_the_session() =>
        WithHost(async (fixture, client) =>
        {
            var initial = JsonSerializer.Serialize(fixture.Provider.Rows);
            Assert.Equal((500, "登录超时"), await Change(client, null, Current, Replacement));
            Assert.Equal((500, "原密码不正确"), await Change(client, fixture.Token, "错误的原密码", Replacement));
            Assert.Equal((500, "新旧密码不能相同"), await Change(client, fixture.Token, Current, Current));
            Assert.Equal((500, "密码至少需要12个字符。"), await Change(client, fixture.Token, Current, Replacement[..^1]));
            Assert.Equal(initial, JsonSerializer.Serialize(fixture.Provider.Rows));
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));
            Assert.NotNull(await fixture.Identity());
        });

    /// <summary>同账号的会话与新密码一起提交，末笔失败时两者一起恢复。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Changing_the_password_and_revoking_sessions_are_atomic(bool failLastSession) =>
        WithHost(async (fixture, client) =>
        {
            fixture.Add("sys_session", ("id", 21L), ("account_id", 8L), ("kind", "web"), ("expires_at", DateTime.UtcNow.AddHours(1)));
            fixture.Add("sys_session", ("id", 22L), ("account_id", 9L), ("kind", "web"), ("expires_at", DateTime.UtcNow.AddHours(1)));
            var initial = JsonSerializer.Serialize(fixture.Provider.Rows);
            var revocations = 0;
            if (failLastSession)
                fixture.Provider.BeforeWrite = sql =>
                {
                    if (sql.StartsWith("UPDATE `sys_session`", StringComparison.Ordinal) && ++revocations == 2)
                        throw new IOException("仅用于离线验证的会话存储失败");
                };

            var response = await Change(client, fixture.Token, Current, Replacement);
            if (failLastSession)
            {
                Assert.Equal((500, "操作失败，请查看服务端日志。"), response);
                Assert.Equal(2, revocations);
                Assert.Equal(initial, JsonSerializer.Serialize(fixture.Provider.Rows));
                Assert.NotNull(await fixture.Identity());
                return;
            }

            Assert.Equal(200, response.Code);
            Assert.True(PasswordHasher.Verify(Replacement, SqlRowStore.Text(fixture.Account, "password")));
            Assert.False(PasswordHasher.Verify(Current, SqlRowStore.Text(fixture.Account, "password")));
            Assert.NotNull(fixture.Row("sys_session", 20L).GetValueOrDefault("delete_no"));
            Assert.NotNull(fixture.Row("sys_session", 21L).GetValueOrDefault("delete_no"));
            Assert.Null(fixture.Row("sys_session", 22L).GetValueOrDefault("delete_no"));
            Assert.Equal((500, "登录超时"), await Change(client, fixture.Token, Replacement, Current));
        });

    /// <summary>沿原 GET 路由和真实认证中间件验证，凭据仅存在于离线夹具。</summary>
    private static async Task<(int Code, string? Message)> Change(HttpClient client, string? session, string oldPassword, string newPassword)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/admin/sys/yz_manager/edit_password?oldPwd="
            + Uri.EscapeDataString(oldPassword) + "&pwd=" + Uri.EscapeDataString(newPassword));
        if (session is not null) request.Headers.Add("loginStateId", session);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, body.GetProperty("data").ValueKind);
        Assert.Empty(body.GetProperty("map").EnumerateObject());
        return (body.GetProperty("code").GetInt32(), body.GetProperty("msg").GetString());
    }

    /// <summary>启动实际平台管线，仅替换离线存储，避免读取个人开发库配置。</summary>
    private static async Task WithHost(Func<PrincipalRealmFixture, HttpClient, Task> run)
    {
        var directory = Directory.CreateTempSubdirectory("metarill-password-");
        var settings = Path.Combine(directory.FullName, "settings.json");
        var previous = Environment.GetEnvironmentVariable("METARILL_SETTINGS");
        var database = new { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;" };
        try
        {
            await File.WriteAllTextAsync(settings, JsonSerializer.Serialize(new { Metarill = new { Database = database, BusinessDatabase = database } }));
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", settings);
            using var fixture = new PrincipalRealmFixture();
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services => services
                    .RemoveAll<SqlRowStore>().AddSingleton(fixture.Store)
                    .RemoveAll<AuthenticationService>().AddSingleton(fixture.Authentication)));
            using var client = factory.CreateClient();
            await run(fixture, client);
        }
        finally
        {
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", previous);
            File.Delete(settings);
            directory.Delete();
        }
    }
}
