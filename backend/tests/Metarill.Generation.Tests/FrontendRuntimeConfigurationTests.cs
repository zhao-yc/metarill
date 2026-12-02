using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Metarill.Core.Security;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class FrontendRuntimeConfigurationTests
{
    [Fact]
    public async Task 原配置接口只向网页会话公开开关并联动Agent入口()
    {
        var enabled = true;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (UnauthorizedAccessException) { context.Response.StatusCode = StatusCodes.Status401Unauthorized; }
        });
        app.UseFrontendRuntimeConfiguration(() => enabled);
        // 合成认证只用于确认配置路由要求网页身份，测试不发放或访问真实凭据。
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Fixture-Web", out var fixture) && fixture == "yes")
            {
                var identity = new AuthenticatedIdentity(new RuntimeActor(1, "合成账号", false, "2", "3"), new HashSet<string>(), 4, null);
                context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(identity, "web", null);
            }
            await next(context);
        });
        app.MapPost("/api/agent/oauth/device", () => Results.Ok());
        app.MapGet("/api/admin/sys/agent/grants", () => Results.Ok());
        app.MapGet("/api/ordinary", () => Results.Ok());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string runtime = "/api/admin/sys/runtime/config";

        using var anonymous = await http.GetAsync(runtime);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await CheckWebConfiguration(true);
        using var enabledOAuth = await http.PostAsync("/api/agent/oauth/device", null);
        Assert.Equal(HttpStatusCode.OK, enabledOAuth.StatusCode);

        enabled = false;
        await CheckWebConfiguration(false);
        using var disabledOAuth = await http.PostAsync("/api/agent/oauth/device", null);
        Assert.Equal(HttpStatusCode.Forbidden, disabledOAuth.StatusCode);
        using var oauth = JsonDocument.Parse(await disabledOAuth.Content.ReadAsStringAsync());
        Assert.Equal("access_denied", oauth.RootElement.GetProperty("error").GetString());
        using var grants = await http.GetAsync("/api/admin/sys/agent/grants");
        Assert.Equal(HttpStatusCode.Forbidden, grants.StatusCode);
        using var bearer = new HttpRequestMessage(HttpMethod.Get, "/api/ordinary");
        bearer.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-only");
        using var agent = await http.SendAsync(bearer);
        Assert.Equal(HttpStatusCode.Forbidden, agent.StatusCode);
        using var ordinary = await http.GetAsync("/api/ordinary");
        Assert.Equal(HttpStatusCode.OK, ordinary.StatusCode);

        async Task CheckWebConfiguration(bool expected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, runtime);
            request.Headers.Add("X-Fixture-Web", "yes");
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl?.NoStore);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var data = document.RootElement.GetProperty("data");
            var agentOptions = Assert.Single(data.EnumerateObject());
            Assert.Equal("agent", agentOptions.Name);
            Assert.Equal(expected, agentOptions.Value.GetProperty("enabled").GetBoolean());
        }
    }
}
