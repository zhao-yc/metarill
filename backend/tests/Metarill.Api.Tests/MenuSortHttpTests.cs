using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class MenuSortHttpTests
{
    private const string Path = "/api/admin/custom/config_first_menu/menu_sort";
    private const string Root = "9007199254740993";
    private const long First = 9007199254740994L;
    private const long Second = 9007199254740995L;
    private const string StorageMessage = "菜单排序读写失败，请稍后重试";
    private const string PrivateDiagnostic = "测试专用、不得出现在网页回执的存储诊断";

    /// <summary>未登录继续提示登录，原页面中的普通账号收到排序权限提示，三个入口均不执行排序。</summary>
    [Fact]
    public Task Original_menu_sort_distinguishes_login_and_existing_permission_denial() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            AddBranch(fixture);
            AssertFailure(await Post(client, ""), "登录超时");
            AssertFailure(await Post(client, "", fixture.Token), "没有菜单排序权限");
            AssertFailure(await Post(client, "&action=list", fixture.Token), "没有菜单排序权限");
            AssertFailure(await Post(client, "&action=save", fixture.Token, Changes()), "没有菜单排序权限");
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("SELECT `id`,`yz_admin_type_id`,`parent_menu_id`", StringComparison.Ordinal));
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE `config_menu`", StringComparison.Ordinal));
        }, super: false);

    /// <summary>在同一 MVC 路径注入读取故障和第二笔写入故障，验证固定错误和整个批次回滚。</summary>
    [Fact]
    public Task Original_menu_sort_returns_retry_hint_for_database_fault_and_rolls_back_batch() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            AssertFailure(await Post(client, "&action=list", fixture.Token), "当前项目下未找到该一级菜单");
            AddBranch(fixture);
            var reads = 0;
            fixture.Provider.BeforeRead = sql =>
            {
                if (sql.StartsWith("SELECT `id`,`yz_admin_type_id`,`parent_menu_id`", StringComparison.Ordinal) &&
                    sql.Contains(" FROM `config_menu`", StringComparison.Ordinal))
                {
                    reads++;
                    throw new SortDatabaseFailure(PrivateDiagnostic);
                }
            };
            AssertFailure(await Post(client, "", fixture.Token), StorageMessage);
            AssertFailure(await Post(client, "&action=list", fixture.Token), StorageMessage);
            Assert.Equal(2, reads);
            fixture.Provider.BeforeRead = null;
            var attempts = 0;
            fixture.Provider.BeforeWrite = sql =>
            {
                if (sql.StartsWith("UPDATE `config_menu`", StringComparison.Ordinal) && ++attempts == 2)
                    throw new SortDatabaseFailure(PrivateDiagnostic);
            };
            AssertFailure(await Post(client, "&action=save", fixture.Token, Changes()), StorageMessage);
            Assert.Equal(2, attempts);
            Assert.Null(fixture.Row("config_menu", First)["sort_no"]);
            Assert.Equal(2, fixture.Row("config_menu", Second)["sort_no"]);
            Assert.Null(fixture.Row("config_menu", First).GetValueOrDefault("update_manager_id"));
            Assert.Null(fixture.Row("config_menu", Second).GetValueOrDefault("update_manager_id"));
            fixture.Provider.BeforeWrite = null;
            var commitAttempts = 0;
            fixture.Provider.BeforeCommit = () =>
            {
                Assert.Equal(7, fixture.Row("config_menu", First)["sort_no"]);
                Assert.Equal(8, fixture.Row("config_menu", Second)["sort_no"]);
                commitAttempts++;
                throw new SortDatabaseFailure(PrivateDiagnostic);
            };
            AssertFailure(await Post(client, "&action=save", fixture.Token, Changes()), "操作失败，请查看服务端日志。");
            Assert.Equal(1, commitAttempts);
            fixture.Provider.BeforeCommit = null;
            Assert.Null(fixture.Row("config_menu", First)["sort_no"]);

            var opened = await Post(client, "", fixture.Token);
            Assert.Equal(200, opened.GetProperty("code").GetInt32());
            Assert.Equal("/pages/custom/config_columns_sort?first_menu_id=" + Root,
                opened.GetProperty("data").GetProperty("path").GetString());
            var saved = await Post(client, "&action=save", fixture.Token, Changes());
            Assert.Equal(200, saved.GetProperty("code").GetInt32());
            Assert.Equal(JsonValueKind.Null, saved.GetProperty("data").ValueKind);
            Assert.Equal(7, fixture.Row("config_menu", First)["sort_no"]);
            Assert.Equal(8, fixture.Row("config_menu", Second)["sort_no"]);
            var listed = await Post(client, "&action=list", fixture.Token);
            var rows = listed.GetProperty("data");
            Assert.Equal(First.ToString(System.Globalization.CultureInfo.InvariantCulture), rows[0].GetProperty("id").GetString());
            Assert.Equal(8, rows[1].GetProperty("sortNo").GetInt32());
            AssertFailure(await Post(client, "&action=save", fixture.Token, Changes()), "菜单或排序号已变化，请重新打开菜单排序");
            AssertFailure(await Post(client, "&action=save", fixture.Token, new[] { new { id = " ", previousSortNo = (int?)7, sortNo = "8" } }),
                "提交的菜单标识缺失或重复");
            var scoped = await Post(client, $"&action=save&projectId={fixture.PlatformProject}&adminTypeId={fixture.PlatformAdmin}",
                fixture.Token, new[] { new { id = "9007199254740994", previousSortNo = 7, sortNo = "9" } });
            Assert.Equal(200, scoped.GetProperty("code").GetInt32());
            Assert.Equal(fixture.PlatformProject, scoped.GetProperty("data").GetProperty("projectId").GetString());
            Assert.Equal(fixture.PlatformAdmin, scoped.GetProperty("data").GetProperty("adminTypeId").GetString());
            Assert.Equal(9, fixture.Row("config_menu", First)["sort_no"]);
        });

    private static object Changes() => new[]
    {
        new { id = "9007199254740994", previousSortNo = (int?)null, sortNo = "7" },
        new { id = "9007199254740995", previousSortNo = (int?)2, sortNo = "8" }
    };

    private static void AddBranch(PrincipalRealmFixture fixture)
    {
        const long root = 9007199254740993L;
        Add(root, null, "原一级目录", "DIRECTORY", null);
        Add(First, root, "第一条", "GENERATED_PAGE", null);
        Add(Second, root, "第二条", "GENERATED_PAGE", 2);

        void Add(long id, long? parent, string name, string kind, int? sortNo) => fixture.Add("config_menu",
            ("id", id), ("yz_project_id", long.Parse(fixture.PlatformProject)), ("yz_admin_type_id", long.Parse(fixture.PlatformAdmin)),
            ("parent_menu_id", parent), ("name", name), ("kind", kind), ("sort_no", sortNo));
    }

    private static void AssertFailure(JsonElement json, string message)
    {
        Assert.Equal(500, json.GetProperty("code").GetInt32());
        Assert.Equal(message, json.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
        Assert.Empty(json.GetProperty("map").EnumerateObject());
        Assert.DoesNotContain(PrivateDiagnostic, json.GetRawText());
    }

    private static async Task<JsonElement> Post(HttpClient client, string suffix, string? token = null, object? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Path}?id={Root}{suffix}");
        if (token is not null) request.Headers.Add("loginStateId", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private sealed class SortDatabaseFailure(string message) : DbException(message);
}
