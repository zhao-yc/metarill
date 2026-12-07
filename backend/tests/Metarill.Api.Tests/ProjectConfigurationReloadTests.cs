using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class ProjectConfigurationReloadTests
{
    private const string Endpoint = "/api/admin/sys/system_maintenance/project_config/reload";

    /// <summary>原 Web 请求拒绝匿名及无专用授权账号，并保留停用模式的提示。</summary>
    [Theory]
    [InlineData(false, "无权执行此操作。")]
    [InlineData(true, "当前实例已停用项目配置加载（disable）")]
    public Task Original_reload_route_respects_platform_identity_and_mode(bool super, string message) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var anonymous = await Reload(client);
            Assert.Equal("登录超时", anonymous.GetProperty("msg").GetString());
            var result = await Reload(client, fixture.Token);
            Assert.Equal(500, result.GetProperty("code").GetInt32());
            Assert.Equal(message, result.GetProperty("msg").GetString());
        }, super: super);

    /// <summary>实际 HTTP 动作只入队并给任务编号。停住消费者，验证并发提交明确拒绝。</summary>
    [Fact]
    public Task Validate_accepts_exactly_one_reload_without_running_it_in_the_request() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var response = await Reload(client, fixture.Token);
            Assert.Equal(200, response.GetProperty("code").GetInt32());
            Assert.True(Guid.TryParseExact(response.GetProperty("data").GetString(), "D", out var id) && id != Guid.Empty);
            var busy = await Reload(client, fixture.Token);
            Assert.Equal(500, busy.GetProperty("code").GetInt32());
            Assert.Equal("当前实例正在加载项目配置", busy.GetProperty("msg").GetString());
            Assert.All(fixture.Provider.Commands, sql => Assert.StartsWith("SELECT", sql, StringComparison.Ordinal));
        }, customize: services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<ProjectConfigurationReloadOptions>()
                .AddSingleton(new ProjectConfigurationReloadOptions { Mode = "validate" });
        });

    /// <summary>实际 HTTP 回执与后台读取分离。关闭数据库校验时，只执行发布文件检查。</summary>
    [Fact]
    public Task Manual_reload_can_check_the_file_and_accept_a_new_task_after_completion()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var accepted = await Reload(client, fixture.Token);
            Assert.Equal(200, accepted.GetProperty("code").GetInt32());
            Assert.False(await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            complete.SetResult();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                var next = await Reload(client, fixture.Token);
                if (next.GetProperty("code").GetInt32() == 200)
                {
                    Assert.NotEqual(accepted.GetProperty("data").GetString(), next.GetProperty("data").GetString());
                    break;
                }
                Assert.Equal("当前实例正在加载项目配置", next.GetProperty("msg").GetString());
                await Task.Delay(30, deadline.Token);
            }
            Assert.All(fixture.Provider.Commands, sql => Assert.StartsWith("SELECT", sql, StringComparison.Ordinal));
        }, customize: services =>
        {
            services.RemoveAll<ProjectConfigurationReload>();
            services.AddSingleton(provider => new ProjectConfigurationReload(
                new() { Mode = "validate", ReloadSyncDatabase = false },
                provider.GetRequiredService<MetadataRegistry>().Platform, async (checkDatabase, token) =>
                {
                    entered.TrySetResult(checkDatabase);
                    await complete.Task.WaitAsync(token);
                    return new(true);
                }, Microsoft.Extensions.Logging.Abstractions.NullLogger<ProjectConfigurationReload>.Instance));
        });
    }

    /// <summary>旧 Java 重建模式不会被误解释成已接收的 C# 校验任务。</summary>
    [Theory]
    [InlineData("on-change")]
    [InlineData("always")]
    public Task Legacy_table_rebuild_modes_are_not_enabled_through_the_web_button(string mode) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var response = await Reload(client, fixture.Token);
            Assert.Equal(500, response.GetProperty("code").GetInt32());
            Assert.Equal("当前实例的项目配置加载模式无效", response.GetProperty("msg").GetString());
            Assert.All(fixture.Provider.Commands, sql => Assert.StartsWith("SELECT", sql, StringComparison.Ordinal));
        }, customize: services => services.RemoveAll<ProjectConfigurationReloadOptions>()
            .AddSingleton(new ProjectConfigurationReloadOptions { Mode = mode }));

    private static async Task<JsonElement> Reload(HttpClient client, string? session = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        if (session is not null) request.Headers.Add("loginStateId", session);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
