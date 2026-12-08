using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class ClearControlDetailHttpTests
{
    private const string Current = "/api/admin/custom/config_column/clear_page_control_detail";
    private const string Alias = "/api/admin/custom/config_column/clear_view_control_detail";
    private const string Execute = "/api/admin/sys/config_button/execute";
    private const string Button = "2040725488384864258";
    private const long Table = 9007199254742301;
    private const long Column = 9007199254742302;
    private const long Foreign = 9007199254742303;
    private const long Missing = 9007199254742304;
    private const long Deleted = 9007199254742305;
    private const long OtherColumn = 9007199254742306;
    private const long Page = 9007199254742311;
    private const long OtherPage = 9007199254742312;
    private const long First = 9007199254742313;
    private const long Second = 9007199254742314;
    private const long Unrelated = 9007199254742315;
    private const string InternalDetail = "驱动内部调试内容";

    /// <summary>两个直调入口和平台按钮沿用同一个缺失 ID 回执及项目隔离。</summary>
    [Fact]
    public Task Empty_and_unavailable_column_ids_have_original_responses() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            foreach (var route in new[] { Current, Alias })
            {
                Failure(await Send(client, fixture.Token, route, new FormUrlEncodedContent([])), "字段ID不能为空");
                Failure(await Invoke(client, fixture.Token, route, " "), "字段ID不能为空");
                foreach (var id in new[] { Missing, Foreign, Deleted })
                    Failure(await Invoke(client, fixture.Token, route, id.ToString()), "字段配置不存在");
            }
            Failure(await Invoke(client, fixture.Token, Execute, null), "字段ID不能为空");
            Failure(await Invoke(client, fixture.Token, Execute, Foreign.ToString()), "字段配置不存在");
            Assert.All(leases, lease => Assert.True(lease.Released));
            Assert.DoesNotContain(fixture.Provider.Commands, IsOverrideWrite);
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>第二区块写入失败时定位具体页面字段或提示重试，前面的修改必须回滚。</summary>
    [Theory]
    [InlineData(Current)]
    [InlineData(Alias)]
    [InlineData(Execute)]
    public Task Failure_rolls_back_both_fields_and_retry_clears_the_same_batch(string route) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            var writes = 0;
            fixture.Provider.ReturnsZeroWithoutWriting = sql => IsOverrideWrite(sql) && ++writes == 2;
            Failure(await Invoke(client, fixture.Token, route, Column.ToString()), "页面字段控件明细清空失败：" + Second);
            Assert.Equal(2, writes);
            AssertUnchanged(fixture);

            fixture.Provider.ReturnsZeroWithoutWriting = null;
            writes = 0;
            fixture.Provider.BeforeWrite = sql =>
            {
                if (IsOverrideWrite(sql) && ++writes == 2) throw new TestStorageException();
            };
            Failure(await Invoke(client, fixture.Token, route, Column.ToString()), "页面字段控件明细清空失败，请稍后重试");
            Assert.Equal(2, writes);
            AssertUnchanged(fixture);

            fixture.Provider.BeforeWrite = null;
            var commitAttempts = 0;
            fixture.Provider.BeforeCommit = () =>
            {
                Assert.Equal("", fixture.Row("config_page_column", First)["control_detail"]);
                Assert.Equal("", fixture.Row("config_page_column", Second)["control_detail"]);
                commitAttempts++;
                throw new TestStorageException();
            };
            Failure(await Invoke(client, fixture.Token, route, Column.ToString()), "操作失败，请查看服务端日志。");
            Assert.Equal(1, commitAttempts);
            fixture.Provider.BeforeCommit = null;
            AssertUnchanged(fixture);

            var response = await Invoke(client, fixture.Token, route, Column.ToString());
            Assert.Equal(200, response.GetProperty("code").GetInt32());
            Assert.Equal("清空成功，共处理 2 条页面字段", response.GetProperty("data").GetString());
            foreach (var id in new[] { First, Second })
            {
                var field = fixture.Row("config_page_column", id);
                Assert.Equal("", field["control_detail"]);
                Assert.Equal(1, field["is_in_filter"]);
            }
            Assert.Equal("base-control", fixture.Row("config_column", Column)["control_detail"]);
            Assert.Equal("unrelated-control", fixture.Row("config_page_column", Unrelated)["control_detail"]);
            Assert.Equal(route == Execute ? 4 : 0, leases.Count);
            Assert.All(leases, lease => Assert.True(lease.Released));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    private static List<PlatformWebRealmTestHost.OfflineButtonLease> Seed(PrincipalRealmFixture fixture)
    {
        var leases = new List<PlatformWebRealmTestHost.OfflineButtonLease>();
        fixture.Provider.AcquireLease = _ =>
        {
            var lease = new PlatformWebRealmTestHost.OfflineButtonLease();
            leases.Add(lease);
            return lease;
        };
        var project = long.Parse(fixture.PlatformProject);
        var admin = long.Parse(fixture.PlatformAdmin);
        fixture.Add("config_button", ("id", long.Parse(Button)), ("config_page_id", 6217715532627968L),
            ("yz_project_id", project), ("action_type", 1), ("sql", "/admin/custom/config_column/clear_page_control_detail"));
        fixture.Add("config_table", ("id", Table), ("yz_project_id", project), ("yz_admin_type_id", admin),
            ("name", "配置清空表"), ("table_name", "clear_config_source"));
        foreach (var id in new[] { Page, OtherPage })
            fixture.Add("config_page", ("id", id), ("config_table_id", Table), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("name", "配置清空页"));
        foreach (var id in new[] { Column, OtherColumn, Foreign, Deleted })
            fixture.Add("config_column", ("id", id), ("config_table_id", Table),
                ("yz_project_id", id == Foreign ? long.Parse(fixture.DemoProject) : project),
                ("column_name", "field_" + id), ("logical_type", "string"), ("column_type", "nvarchar"),
                ("control_detail", "base-control"), ("delete_no", id == Deleted ? DateTime.UnixEpoch : null));
        foreach (var (id, page, column, detail) in new[]
        {
            (First, Page, Column, "first-control"), (Second, OtherPage, Column, "second-control"),
            (Unrelated, Page, OtherColumn, "unrelated-control")
        })
            fixture.Add("config_page_column", ("id", id), ("config_page_id", page), ("config_column_id", column),
                ("yz_project_id", project), ("is_in_filter", 1), ("control_detail", detail));
        return leases;
    }

    private static bool IsOverrideWrite(string sql) => sql.StartsWith("UPDATE `config_page_column`", StringComparison.Ordinal);

    private static void AssertUnchanged(PrincipalRealmFixture fixture)
    {
        Assert.Equal("first-control", fixture.Row("config_page_column", First)["control_detail"]);
        Assert.Equal("second-control", fixture.Row("config_page_column", Second)["control_detail"]);
    }

    private static Task<JsonElement> Invoke(HttpClient client, string token, string route, string? id) =>
        Send(client, token, route, route == Execute
            ? JsonContent.Create(new { buttonId = Button, entityId = id, entity = new { id = Unrelated.ToString() } })
            : JsonContent.Create(new { id }));

    private static void Failure(JsonElement response, string message)
    {
        Assert.Equal(500, response.GetProperty("code").GetInt32());
        Assert.Equal(message, response.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
        Assert.DoesNotContain(InternalDetail, response.GetRawText());
    }

    private static async Task<JsonElement> Send(HttpClient client, string token, string route, HttpContent content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = content };
        request.Headers.Add("loginStateId", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private sealed class TestStorageException() : DbException(InternalDetail);
}
