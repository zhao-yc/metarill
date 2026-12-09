using System.Data;
using System.Net;
using System.Text.Json;
using Metarill.Agent.Tests;
using Metarill.Core.Contracts;
using Metarill.Data;
using Metarill.Runtime.Monitoring;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class RuntimeHealthEndpointTests
{
    [Fact]
    public async Task Unconfigured_platform_keeps_capabilities_and_standalone_replies_unavailable()
    {
        await using var app = await StartAsync(new(), retainPublicCapabilities: true);
        using var client = app.GetTestClient();
        using var capabilities = await client.GetAsync(RuntimeHealthEndpoints.Route);
        using var body = JsonDocument.Parse(await capabilities.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, capabilities.StatusCode);
        Assert.Equal("csharp", body.RootElement.GetProperty("data").GetProperty("backend").GetString());
        Assert.False(body.RootElement.GetProperty("data").TryGetProperty("components", out _));
        using var absent = await RequestAsync(client, "offline-monitor-secret");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, absent.StatusCode);

        await using var standalone = await StartAsync(new(), retainPublicCapabilities: false);
        using var application = standalone.GetTestClient();
        using var standaloneDisabled = await application.GetAsync(RuntimeHealthEndpoints.Route);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, standaloneDisabled.StatusCode);
    }

    [Fact]
    public async Task Configured_endpoint_requires_unique_token_and_returns_original_components()
    {
        const string secret = "offline-runtime-health-token";
        var reads = 0;
        var configuration = new RuntimeHealthOptions { HealthToken = secret, DiskMinFreePercent = 0 };
        await using var app = await StartAsync(configuration, true, () => reads++);
        using var client = app.GetTestClient();
        using var missing = await client.GetAsync(RuntimeHealthEndpoints.Route);
        using var wrong = await RequestAsync(client, "another-offline-token");
        using var repeated = await RequestAsync(client, secret, secret);
        foreach (var refusal in new[] { missing, wrong, repeated }) Assert.Equal(HttpStatusCode.Unauthorized, refusal.StatusCode);
        Assert.Equal(0, reads);

        using var response = await RequestAsync(client, secret);
        var json = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(json);
        var data = body.RootElement.GetProperty("data");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(200, body.RootElement.GetProperty("code").GetInt32());
        Assert.Equal(2, data.GetProperty("status").GetInt32());
        Assert.Equal(JsonValueKind.String, data.GetProperty("checkedAt").ValueKind);
        var components = data.GetProperty("components");
        Assert.Equal(2, components.GetProperty("database").GetProperty("status").GetInt32());
        Assert.Equal(2, components.GetProperty("redis").GetProperty("status").GetInt32());
        var disk = components.GetProperty("disk");
        Assert.Equal(1, disk.GetProperty("status").GetInt32());
        Assert.True(disk.GetProperty("totalGb").GetDecimal() > 0m);
        Assert.InRange(disk.GetProperty("usedPercent").GetDecimal(), 0m, 100m);
        Assert.DoesNotContain(secret, json);
        Assert.DoesNotContain("unused-offline-password", json);
        Assert.Equal(1, reads);
    }

    /// <summary>原本连接打开成功还须收到数据库响应，失败原因继续使用公共提示。</summary>
    [Theory]
    [InlineData("healthy", 1)]
    [InlineData("unavailable", 2)]
    [InlineData("driver-error", 2)]
    public async Task Open_database_connection_requires_a_successful_provider_check(string outcome, int expectedStatus)
    {
        const string secret = "offline-health-probe";
        var checks = 0;
        var state = ConnectionState.Closed;
        var bounded = false;
        var provider = new RealmMemoryProvider
        {
            HealthProbe = (connection, token) =>
            {
                checks++;
                state = connection.State;
                bounded = token.CanBeCanceled;
                return outcome == "driver-error"
                    ? Task.FromException<bool>(new InvalidOperationException("离线内部错误"))
                    : Task.FromResult(outcome == "healthy");
            }
        };
        using var session = new DatabaseSession(new DatabaseOptions(), null, provider);
        await using var app = await StartAsync(new() { HealthToken = secret, DiskMinFreePercent = 0 },
            retainPublicCapabilities: false, probeSession: session);
        using var client = app.GetTestClient();
        using var response = await RequestAsync(client, secret);
        var json = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(json);
        var database = body.RootElement.GetProperty("data").GetProperty("components").GetProperty("database");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedStatus, database.GetProperty("status").GetInt32());
        Assert.Equal(expectedStatus == 1 ? "数据库连接正常" : "数据库连接不可用", database.GetProperty("message").GetString());
        Assert.Equal(1, checks);
        Assert.Equal(ConnectionState.Open, state);
        Assert.True(bounded);
        Assert.Empty(provider.Commands);
        Assert.DoesNotContain("离线内部错误", json);
    }

    [Fact]
    public void Disk_threshold_and_missing_path_keep_original_status_and_nullable_metrics()
    {
        var floor = RuntimeHealthCheck.ReadDisk(Path.GetTempPath(), 101m);
        Assert.Equal(2, floor.Status);
        Assert.Equal(101m, floor.MinFreePercent);
        Assert.NotNull(floor.UsedPercent);
        var missing = RuntimeHealthCheck.ReadDisk(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), 10m);
        Assert.Equal(2, missing.Status);
        Assert.Null(missing.TotalGb);
        Assert.Null(missing.FreeGb);
    }

    private static async Task<WebApplication> StartAsync(RuntimeHealthOptions options, bool retainPublicCapabilities,
        Action? onProbe = null, DatabaseSession? probeSession = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(_ => new DatabaseSession(new DatabaseOptions
        {
            ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused-offline-password;Connection Timeout=1"
        }));
        builder.Services.AddSingleton<ILoginAttemptStore>(_ => new RedisLoginAttemptStore(new(), "offline-health"));
        builder.Services.AddSingleton(provider =>
        {
            onProbe?.Invoke();
            return new RuntimeHealthCheck(() => probeSession ?? provider.GetRequiredService<DatabaseSession>(),
                provider.GetRequiredService<ILoginAttemptStore>());
        });
        var app = builder.Build();
        app.MapRuntimeHealth(options, Path.GetTempPath(), retainPublicCapabilities);
        await app.StartAsync();
        return app;
    }

    private static async Task<HttpResponseMessage> RequestAsync(HttpClient client, params string[] tokens)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, RuntimeHealthEndpoints.Route);
        request.Headers.Add(RuntimeHealthEndpoints.TokenHeader, tokens);
        return await client.SendAsync(request);
    }
}
