using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class JoinColumnWorkbenchHttpTests
{
    private const string Open = "/api/admin/custom/config_table/add_join_columns";
    private const string Execute = "/api/admin/sys/config_button/execute";
    private const string OpenButton = "2062356006758912000";
    private const string Candidates = "/api/admin/custom/config_table/join_column_candidates";
    private const string Save = "/api/admin/custom/config_table/save_join_columns";
    private const long Source = 9007199254742101;
    private const long Target = 9007199254742102;
    private const long Foreign = 9007199254742103;
    private const long Deleted = 9007199254742104;
    private const long Relation = 9007199254742111;
    private const long First = 9007199254742112;
    private const long Second = 9007199254742113;

    /// <summary>原按钮和直调入口都用已保存的活动表打开工作台，失效来源返回原提示。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Opening_join_workbench_uses_original_table_response(bool central) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            fixture.Add("config_button", ("id", long.Parse(OpenButton)), ("config_page_id", 6191083005411328L),
                ("action_type", 1), ("sql", Open[4..]), ("yz_project_id", long.Parse(fixture.PlatformProject)));
            fixture.Provider.AcquireLease = _ => new PlatformWebRealmTestHost.OfflineButtonLease();

            Task<JsonElement> Navigate(string? target) => central
                ? Post(client, fixture.Token, Execute, new { buttonId = OpenButton, entityId = target })
                : Post(client, fixture.Token, target is null ? Open : Open + "?id=" + Uri.EscapeDataString(target), null);

            foreach (var invalid in new[] { null, " ", Deleted.ToString(), (Source + 98).ToString() })
                AssertError(await Navigate(invalid), "配置表不存在");
            AssertError(await Navigate("not-a-record"), "请先保存对象，标识不能为空或无效。");
            AssertError(await Navigate(Foreign.ToString()), "无权执行此操作。");
            var result = await Navigate(Source.ToString());
            Assert.Equal(200, result.GetProperty("code").GetInt32());
            var data = result.GetProperty("data");
            Assert.Equal("path", data.GetProperty("type").GetString());
            Assert.Equal("/pages/custom/add_join_columns?config_table_id=" + Source, data.GetProperty("path").GetString());
            Assert.DoesNotContain(fixture.Provider.Commands, sql =>
                sql.StartsWith("INSERT INTO ", StringComparison.Ordinal) || sql.StartsWith("UPDATE ", StringComparison.Ordinal));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>空请求保留表标识提示，缺失表、软删表及其他项目同样按当前项目拒绝。</summary>
    [Fact]
    public Task Empty_and_unavailable_tables_use_the_original_response() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            fixture.Provider.Commands.Clear();
            foreach (var route in new[] { Candidates, Save })
            {
                AssertError(await Post(client, fixture.Token, route, null), "配置表ID不能为空");
                AssertError(await Post(client, fixture.Token, route, new { }), "配置表ID不能为空");
                AssertError(await Post(client, fixture.Token, route, new { configTableId = " " }), "配置表ID不能为空");
                foreach (var id in new[] { Foreign, Deleted, Source + 98 })
                {
                    var body = route == Candidates ? new { configTableId = id.ToString() } : Payload(id, First);
                    AssertError(await Post(client, fixture.Token, route, body), "配置表不存在：" + id);
                }
            }
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("INSERT INTO `config_column`", StringComparison.Ordinal));
        });

    /// <summary>没有勾选与候选全失效分别回执，混合有新旧候选时整批不落盘。</summary>
    [Fact]
    public Task Empty_and_stale_selections_keep_the_original_form_and_batch_boundary() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            AssertError(await Post(client, fixture.Token, Save, Payload(Source)), "请先选择要添加的联接字段");
            AssertError(await Post(client, fixture.Token, Save, Payload(Source, Second + 40)),
                "没有可添加的联接字段，可能已被创建或候选字段无效");
            AssertError(await Post(client, fixture.Token, Save, Payload(Source, First, Second + 40)),
                "联接字段候选已变化、重复或无效，请刷新后重试。");
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("INSERT INTO `config_column`", StringComparison.Ordinal));
        });

    /// <summary>第二笔写入的数据库异常向原页面返回重试提示，整个批次回滚。</summary>
    [Fact]
    public Task A_failed_storage_write_rolls_back_and_the_same_selection_can_be_retried() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            Assert.Equal(2, await CandidateCount(client, fixture.Token));

            var writes = 0;
            fixture.Provider.ReturnsZeroWithoutWriting = sql =>
                sql.StartsWith("INSERT INTO `config_column`", StringComparison.Ordinal) && ++writes == 2
                    ? throw new JoinStorageFailure() : false;
            AssertError(await Post(client, fixture.Token, Save, Payload(Source, First, Second)), "保存联接字段失败，请稍后重试");
            Assert.Equal(2, writes);
            fixture.Provider.ReturnsZeroWithoutWriting = null;
            Assert.Equal(2, await CandidateCount(client, fixture.Token));

            var commitAttempts = 0;
            var columnsBeforeSave = fixture.Provider.Rows["config_column"].Count;
            fixture.Provider.BeforeCommit = () =>
            {
                Assert.Equal(columnsBeforeSave + 2, fixture.Provider.Rows["config_column"].Count);
                commitAttempts++;
                throw new JoinStorageFailure();
            };
            var unconfirmed = await Post(client, fixture.Token, Save, Payload(Source, First, Second));
            AssertError(unconfirmed, "操作失败，请查看服务端日志。");
            Assert.DoesNotContain("测试驱动的内部详情", unconfirmed.GetRawText());
            Assert.Equal(1, commitAttempts);
            fixture.Provider.BeforeCommit = null;
            Assert.Equal(2, await CandidateCount(client, fixture.Token));

            var saved = await Post(client, fixture.Token, Save, Payload(Source, First, Second));
            Assert.Equal(200, saved.GetProperty("code").GetInt32());
            var data = saved.GetProperty("data");
            Assert.Equal(2, data.GetProperty("createdCount").GetInt32());
            Assert.All(data.GetProperty("createdColumns").EnumerateArray(), row =>
                Assert.Equal(JsonValueKind.String, row.GetProperty("id").ValueKind));
            Assert.Equal(0, await CandidateCount(client, fixture.Token));
        });

    private static async Task<int> CandidateCount(HttpClient client, string token)
    {
        var value = await Post(client, token, Candidates, new { configTableId = Source.ToString() });
        Assert.Equal(200, value.GetProperty("code").GetInt32());
        return Assert.Single(value.GetProperty("data").GetProperty("groups").EnumerateArray())
            .GetProperty("fields").GetArrayLength();
    }

    private static object Payload(long table, params long[] fields) => new
    {
        configTableId = table.ToString(),
        selections = fields.Select(field => new { sourceColumnId = Relation.ToString(), targetColumnId = field.ToString() })
    };

    /// <summary>使用同一项目的真实物理关系以及两个可发布标量，另建一个他项目表。</summary>
    private static void Seed(PrincipalRealmFixture fixture)
    {
        var project = long.Parse(fixture.PlatformProject);
        fixture.Add("config_table", ("id", Source), ("yz_project_id", project), ("name", "订单"), ("table_name", "join_source"));
        fixture.Add("config_table", ("id", Target), ("yz_project_id", project), ("name", "客户"), ("table_name", "join_target"));
        fixture.Add("config_table", ("id", Foreign), ("yz_project_id", long.Parse(fixture.DemoProject)),
            ("name", "他项目"), ("table_name", "join_foreign"));
        fixture.Add("config_table", ("id", Deleted), ("yz_project_id", project),
            ("name", "已删除"), ("table_name", "join_deleted"), ("delete_no", DateTime.UnixEpoch));
        fixture.Add("config_column", ("id", Relation), ("config_table_id", Source), ("yz_project_id", project),
            ("name", "客户"), ("column_name", "buyer_id"), ("column_type", "bigint"), ("logical_type", "int64"),
            ("link_config_table_id", Target));
        foreach (var (id, name) in new[] { (First, "notes"), (Second, "alias_text") })
            fixture.Add("config_column", ("id", id), ("config_table_id", Target), ("yz_project_id", project),
                ("name", name), ("column_name", name), ("column_type", "nvarchar"), ("logical_type", "string"));
    }

    private static void AssertError(JsonElement response, string message)
    {
        Assert.Equal(500, response.GetProperty("code").GetInt32());
        Assert.Equal(message, response.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
    }

    private static async Task<JsonElement> Post(HttpClient client, string token, string route, object? body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add("loginStateId", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private sealed class JoinStorageFailure() : DbException("测试驱动的内部详情");
}
