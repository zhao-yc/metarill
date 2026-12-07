using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class PlatformWorkspaceProjectTests
{
    private const long Desk = 9007199254740993L;
    private const long Laptop = 9007199254740995L;
    private const long Unconfigured = 9007199254740997L;
    private const long OtherAccountDevice = 9007199254740999L;
    private const long ProjectA = 9007199254741093L;
    private const long ProjectB = 9007199254741095L;
    private const long Removed = 9007199254741097L;

    /// <summary>实际 Web 请求切换设备时，只返回该设备有效配置的活动项目。</summary>
    [Fact]
    public Task Administrator_options_follow_the_selected_devices_current_bindings() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            AddDevice(fixture, Desk, 8L, "台式机");
            AddDevice(fixture, Laptop, 8L, "笔记本");
            AddDevice(fixture, OtherAccountDevice, 9L, "其他账号");
            fixture.Add("yz_project", ("id", ProjectA), ("name", "01 项目甲"));
            fixture.Add("yz_project", ("id", ProjectB), ("name", "02 项目乙"));
            fixture.Add("yz_project", ("id", Removed), ("name", "已删除项目"), ("delete_no", DateTime.UtcNow));

            var now = DateTime.Now;
            Bind(fixture, 101, Desk, ProjectA, updated: now.AddMinutes(-1));
            Bind(fixture, 102, Desk, ProjectA, updated: now);
            Bind(fixture, 103, Desk, long.Parse(fixture.DemoProject), updated: now);
            Bind(fixture, 104, Desk, Removed, updated: now);
            Bind(fixture, 105, Desk, long.Parse(fixture.PlatformProject), updated: now, deleted: true);
            Bind(fixture, 106, Desk, ProjectB, updated: now.AddMinutes(-1));
            Bind(fixture, 107, Desk, ProjectB, 9L, now);
            Bind(fixture, 108, Laptop, ProjectB, updated: now);

            var desk = await Send(client, Route(Desk.ToString()), fixture.Token, fixture.DemoProject);
            Assert.Equal(200, Code(desk));
            var deskProjects = desk.GetProperty("data").EnumerateArray().ToArray();
            Assert.Equal(2, deskProjects.Length);
            AssertOption(deskProjects[0], ProjectA.ToString(), "01 项目甲");
            AssertOption(deskProjects[1], fixture.DemoProject, "示例");
            var laptop = await Send(client, Route(Laptop.ToString()), fixture.Token);
            Assert.Equal(200, Code(laptop));
            AssertOption(Assert.Single(laptop.GetProperty("data").EnumerateArray()), ProjectB.ToString(), "02 项目乙");
            var devices = await Send(client, "findNameIdYzManagerDevices", fixture.Token);
            Assert.Equal(200, Code(devices));
            var choices = devices.GetProperty("data").EnumerateArray().ToArray();
            Assert.Equal(2, choices.Length);
            AssertOption(Assert.Single(choices, choice => choice.GetProperty("value").GetString() == Desk.ToString()), Desk.ToString(), "台式机");
        });

    /// <summary>空设备、无项目和非本人设备沿原回执，无其他项目作为后备结果。</summary>
    [Fact]
    public Task Empty_and_rejected_devices_keep_the_original_workspace_responses() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            AddDevice(fixture, Unconfigured, 8L, "未配置");
            AddDevice(fixture, OtherAccountDevice, 9L, "其他账号");
            var empty = await Send(client, Route(null), fixture.Token);
            Assert.Equal(200, Code(empty));
            Assert.Empty(empty.GetProperty("data").EnumerateArray());
            foreach (var id in new[] { OtherAccountDevice.ToString(), "1", "不是编号" })
                AssertError(await Send(client, Route(id), fixture.Token), "设备不存在或无权访问");
            AssertError(await Send(client, Route(Unconfigured.ToString()), fixture.Token), "当前设备未配置项目，请先在设备项目配置中维护");
            AssertError(await Send(client, Route(Unconfigured.ToString()), null), "登录超时");
        });

    /// <summary>工作区候选不扩展普通账号可以进入的身份项目。</summary>
    [Fact]
    public Task Ordinary_user_options_are_limited_to_their_identity_project() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            AddDevice(fixture, Desk, 8L, "台式机");
            AddDevice(fixture, Laptop, 8L, "笔记本");
            Bind(fixture, 101, Desk, long.Parse(fixture.PlatformProject));
            Bind(fixture, 102, Desk, long.Parse(fixture.DemoProject));
            Bind(fixture, 103, Laptop, long.Parse(fixture.DemoProject));
            AssertError(await Send(client, Route(Laptop.ToString()), fixture.Token), "当前设备未配置项目，请先在设备项目配置中维护");
            var response = await Send(client, Route(Desk.ToString()), fixture.Token);
            Assert.Equal(200, Code(response));
            AssertOption(Assert.Single(response.GetProperty("data").EnumerateArray()), fixture.PlatformProject, "平台");
        }, super: false);

    private static void AddDevice(PrincipalRealmFixture fixture, long id, long account, string name) =>
        fixture.Add("yz_manager_devices", ("id", id), ("yz_manager_id", account), ("name", name));

    private static void Bind(PrincipalRealmFixture fixture, long id, long device, long project, long account = 8L,
        DateTime? updated = null, bool deleted = false) =>
        fixture.Add("yz_manager_devices_project", ("id", id), ("yz_manager_devices_id", device), ("yz_project_id", project),
            ("yz_manager_id", account), ("update_time", updated), ("delete_no", deleted ? DateTime.Now : null));

    private static async Task<JsonElement> Send(HttpClient client, string action, string? token, string? workspace = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/admin/sys/index/" + action);
        if (token is not null) request.Headers.Add("loginStateId", token);
        if (workspace is not null)
            request.Headers.Add("sysParams", Uri.EscapeDataString(JsonSerializer.Serialize(new { yzProjectId = workspace })));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Route(string? deviceId) =>
        "findNameIdYzProject" + (deviceId is null ? "" : "?yzManagerDevicesId=" + Uri.EscapeDataString(deviceId));

    private static int Code(JsonElement result) => result.GetProperty("code").GetInt32();

    private static void AssertError(JsonElement result, string message)
    {
        Assert.Equal(500, Code(result));
        Assert.Equal(message, result.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("data").ValueKind);
    }

    private static void AssertOption(JsonElement option, string id, string name)
    {
        Assert.Equal(4, option.EnumerateObject().Count());
        Assert.Equal(id, option.GetProperty("id").GetString());
        Assert.Equal(id, option.GetProperty("value").GetString());
        Assert.Equal(name, option.GetProperty("name").GetString());
        Assert.Equal(name, option.GetProperty("text").GetString());
    }
}
