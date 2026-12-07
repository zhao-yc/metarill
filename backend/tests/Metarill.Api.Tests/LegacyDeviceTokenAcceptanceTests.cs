using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Data;
using Metarill.Runtime;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class LegacyDeviceMySqlFactAttribute : FactAttribute
{
    /// <summary>旧设备验收要求独占空库，和普通实库测试的配置分开。</summary>
    public LegacyDeviceMySqlFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("METARILL_LEGACY_DEVICE_TEST_SETTINGS")))
            Skip = "需要旧设备 Token 验收的独占空库配置。";
    }
}

public sealed partial class ApiAcceptanceTests
{
    /// <summary>以带 2a 哈希的旧设备为起点，验证真实 HTTP 和 MCP、精确所属项目及轮换和停用后的即时拒绝。</summary>
    [LegacyDeviceMySqlFact]
    public async Task Legacy_device_token_round_trip_preserves_java_format_and_central_buttons()
    {
        const string route = "/admin/sys/yz_manager_devices";
        const string original = "yzpmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var settings = Environment.GetEnvironmentVariable("METARILL_LEGACY_DEVICE_TEST_SETTINGS")!;
        var configuration = Json(await File.ReadAllTextAsync(settings)).GetProperty("Metarill");
        var platformDb = configuration.GetProperty("Database").GetProperty("ExpectedDatabase").GetString()!;
        var business = configuration.GetProperty("BusinessDatabase").Deserialize<DatabaseOptions>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Matches("^metarill_legacy_test_[a-f0-9]{16}$", platformDb);
        Assert.Equal(platformDb, business.ExpectedDatabase);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ILoginAttemptStore>();
                services.AddSingleton<ILoginAttemptStore, DeviceTestLoginAttempts>();
            }));
        var username = configuration.GetProperty("Bootstrap").GetProperty("Username").GetString()!;
        var password = configuration.GetProperty("Bootstrap").GetProperty("Password").GetString()!;
        var previousSettings = Environment.GetEnvironmentVariable("METARILL_SETTINGS");
        try
        {
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", settings);
            await factory.Services.GetRequiredService<BootstrapService>().InitializeAsync(username, password, business);
        }
        finally
        {
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", previousSettings);
        }
        using var web = factory.CreateClient();
        var login = await Body(await web.PostAsync("/api/admin/sys/yz_manager/login", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["username"] = username, ["password"] = password })));
        Data(login);
        web.DefaultRequestHeaders.Add("loginStateId", login.GetProperty("map").GetProperty("loginStateId").GetString());
        web.DefaultRequestHeaders.Add("sysParams", Uri.EscapeDataString(JsonSerializer.Serialize(new { yzProjectId = Project })));
        using var scope = factory.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<SqlRowStore>();
        var ids = scope.ServiceProvider.GetRequiredService<Metarill.Core.Security.IIdGenerator>();
        var platform = scope.ServiceProvider.GetRequiredService<Metarill.Runtime.Metadata.MetadataRegistry>().Platform.YzProjectId;
        var device = ids.NextId();
        var binding = ids.NextId();
        var foreignDevice = ids.NextId();
        // 使用 Java Spring Security 为上面的合成 Token 生成的独立向量。
        const string fixtureHash = "$2a$10$jLOX2cV0H.sX2OKrNUcUGe858fxHzcq9GVNKIEDoMEUTR9f5b0C4i";
        // 只写当前测试账号及随机标识，实际业务库和已有设备都不会被修改。
        await store.InsertAsync("yz_manager_devices", new Dictionary<string, object?>
        {
            ["id"] = device, ["yz_manager_id"] = 1L, ["name"] = "合成设备", ["token"] = fixtureHash
        });
        await store.InsertAsync("yz_manager_devices", new Dictionary<string, object?>
        {
            ["id"] = foreignDevice, ["yz_manager_id"] = 99L, ["name"] = "异主合成设备"
        });
        await store.InsertAsync("yz_manager_devices_project", new Dictionary<string, object?>
        {
            ["id"] = binding, ["yz_manager_devices_id"] = device, ["yz_project_id"] = long.Parse(Project), ["yz_manager_id"] = 1L
        });

        try
        {
            async Task<HttpResponseMessage> Mcp(string raw, string? project = null, bool query = false)
            {
                using var client = factory.CreateClient();
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp" + (query ? "?token=" + raw : ""));
                request.Headers.Accept.ParseAdd("application/json");
                request.Headers.Accept.ParseAdd("text/event-stream");
                if (!query) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", raw);
                if (project is not null) request.Headers.Add("sysParams", Uri.EscapeDataString(JsonSerializer.Serialize(new { yzProjectId = project })));
                request.Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = "listProjects", arguments = new { } } });
                return await client.SendAsync(request);
            }
            async Task AssertProjects(string raw, bool query = false)
            {
                using var response = await Mcp(raw, query: query);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var text = await response.Content.ReadAsStringAsync();
                Assert.Contains(Project, text);
                Assert.DoesNotContain(platform, text);
                Assert.DoesNotContain("YZP_FORBIDDEN", text);
            }
            await AssertProjects(original);
            await AssertProjects(original, query: true);
            using (var outOfScope = await Mcp(original, platform))
                Assert.Equal(HttpStatusCode.Unauthorized, outOfScope.StatusCode);
            var wrongOwner = await Body(await web.PostAsJsonAsync("/api" + route + "/" + foreignDevice + "/token/reset", new { }));
            Assert.Equal("无权操作该设备", wrongOwner.GetProperty("msg").GetString());

            var changed = await web.PostAsJsonAsync("/api/admin/sys/config_button/execute",
                new { buttonId = "2034487360028282880", entityId = device.ToString(), visibleScheme = "Normal", visibleRuleJson = "" });
            using (changed)
            {
                Assert.True(changed.Headers.CacheControl?.NoStore == true);
                var value = Data(await Body(changed)).GetString()!;
                Assert.Matches("^yzpmcp_[A-Za-z0-9_-]{32}$", value);
                var row = Assert.Single(await store.ReadProjectedAsync("yz_manager_devices", ["token"],
                    new Dictionary<string, object?> { ["id"] = device }));
                var hash = Assert.IsType<string>(row["token"]);
                Assert.StartsWith("$2a$10$", hash, StringComparison.Ordinal);
                Assert.True(BCrypt.Net.BCrypt.Verify(value, hash));
                Assert.False(BCrypt.Net.BCrypt.Verify(original, hash));
                using (var expired = await Mcp(original))
                    Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
                await AssertProjects(value);

                Assert.Equal("停用成功", Data(await Post(web, "/admin/sys/config_button/execute",
                    new { buttonId = "2034487360028282881", entityId = device.ToString(), visibleScheme = "Normal", visibleRuleJson = "" })).GetString());
                using (var expired = await Mcp(value))
                    Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
                Assert.Equal("停用成功", Data(await Body(await web.PostAsJsonAsync("/api" + route + "/mcp-token/revoke?id=" + device, new { }))).GetString());
            }
        }
        finally
        {
            // 逻辑删除本用例标识，即使后续断言失败亦不修改原有实体。
            await store.UpdateAsync("yz_manager_devices_project", binding, new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow });
            foreach (var id in new[] { device, foreignDevice })
                await store.UpdateAsync("yz_manager_devices", id, new Dictionary<string, object?> { ["token"] = null, ["delete_no"] = DateTime.UtcNow });
        }
    }

    /// <summary>合成测试只验证成功登录，避免借用既有 Redis 登录限流状态。</summary>
    private sealed class DeviceTestLoginAttempts : ILoginAttemptStore
    {
        public Task<LoginLockState> CheckAsync(string username, string? clientIp, CancellationToken token) =>
            Task.FromResult(new LoginLockState(false, false));

        public Task<LoginLockState> FailAsync(string username, string? clientIp, CancellationToken token) =>
            throw new InvalidOperationException("设备验收的独占账号不应登录失败。");

        public Task ClearFailuresAsync(string username, string? clientIp, CancellationToken token) => Task.CompletedTask;
    }
}
