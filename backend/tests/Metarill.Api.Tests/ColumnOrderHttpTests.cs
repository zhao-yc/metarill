using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using Metarill.Agent.Tests;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class ColumnOrderHttpTests
{
    private const string Read = "/api/admin/custom/index/config_columns?configTableId=";
    private const string Save = "/api/admin/custom/index/save_config_columns";
    private const string ReadPageFields = "/api/admin/custom/index/config_page_columns?configPageId=";
    private const string SavePageFields = "/api/admin/custom/index/save_config_page_columns";
    private const string ResponseVersion = "X-Metarill-Metadata-Revision";
    private const long Table = 9007199254742011;
    private const long OtherTable = 9007199254742012;
    private const long Page = 9007199254742013;
    private const long First = 9007199254742014;
    private const long Second = 9007199254742015;
    private const long Other = 9007199254742016;
    private const long Deleted = 9007199254742017;
    private const long Foreign = 9007199254742018;
    private const long Missing = 9007199254742019;
    private const long Orphan = 9007199254742020;
    private const long FirstMapping = 9007199254742021;
    private const long SecondMapping = 9007199254742022;

    /// <summary>旧库空排序必须能从两个原工作台与数字零区分，保存仍要求明确排序号。</summary>
    [Fact]
    public Task Workbenches_read_missing_sort_ahead_of_negative_and_zero_orders() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            fixture.Row("config_column", First)["sort_no"] = 0;
            fixture.Row("config_column", Second)["sort_no"] = null;
            const long negative = 9007199254742023;
            const long anotherZero = 9007199254742024;
            const long negativeMapping = 9007199254742025;
            const long anotherZeroMapping = 9007199254742026;
            var project = long.Parse(fixture.PlatformProject);
            foreach (var (column, mapping, order) in new[] { (anotherZero, anotherZeroMapping, 0), (negative, negativeMapping, -8) })
            {
                fixture.Add("config_column", ("id", column), ("config_table_id", Table), ("yz_project_id", project),
                    ("column_name", "c_" + column), ("sort_no", order));
                fixture.Add("config_page_column", ("id", mapping), ("config_page_id", Page), ("config_column_id", column),
                    ("yz_project_id", project), ("config_column_sort_no", 50), ("config_column_column_name", "c_" + column));
            }

            var (version, columns) = await Load(client, fixture.Token);
            AssertOrders(columns, Second, negative, First, anotherZero);
            var (_, mappings) = await Load(client, fixture.Token, ReadPageFields + Page);
            AssertOrders(mappings, SecondMapping, negativeMapping, FirstMapping, anotherZeroMapping);
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));

            var unset = JsonSerializer.Serialize(new[] { new { id = Second.ToString(), sortNo = (int?)null } });
            AssertError(await Write(client, fixture.Token, version, unset), "每个排序字段必须提供 ID 和排序号");
            Assert.Equal(version, (await Load(client, fixture.Token)).Version);

            var saved = await Write(client, fixture.Token, version, Batch((Second, -9), (negative, -8), (First, 0), (anotherZero, 0)));
            Assert.Equal(200, saved.GetProperty("code").GetInt32());
            AssertSort(fixture, Second, SecondMapping, 10);
            AssertSort(fixture, negative, negativeMapping, 20);
            AssertSort(fixture, First, FirstMapping, 30);
            AssertSort(fixture, anotherZero, anotherZeroMapping, 40);
        });

    private static void AssertOrders(JsonElement data, params long[] expectedIds)
    {
        var rows = data.EnumerateArray().ToArray();
        Assert.Equal(expectedIds.Select(id => id.ToString()), rows.Select(row => row.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("sortNo").ValueKind);
        Assert.Equal(new[] { -8, 0, 0 }, rows.Skip(1).Select(row => row.GetProperty("sortNo").GetInt32()));
    }

    /// <summary>原输入校验在项目事务前完成，原字段排序回执可直接定位需要修正的输入。</summary>
    [Fact]
    public Task Validation_uses_original_batch_messages_without_touching_columns() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var (revision, _) = await Load(client, fixture.Token);
            fixture.Provider.Commands.Clear();
            foreach (var (body, message) in new[]
            {
                ("[]", "字段排序列表不能为空"),
                ("[null]", "每个排序字段必须提供 ID 和排序号"),
                ("[{\"id\":\" \",\"sortNo\":1}]", "每个排序字段必须提供 ID 和排序号"),
                (JsonSerializer.Serialize(new[] { new { id = First.ToString() } }), "每个排序字段必须提供 ID 和排序号"),
                (Batch((First, 20), (First, 30)), "字段排序 ID 重复：" + First)
            })
                AssertError(await Write(client, fixture.Token, revision, body), message);
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.Contains(" FROM `config_column`", StringComparison.Ordinal));
        });

    /// <summary>缺失、已删和跨项目字段共用缺失提示，同项目跨表独立提示，整批校验通过前不写列。</summary>
    [Fact]
    public Task Source_validation_distinguishes_missing_and_other_table_rows_before_writing() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var (revision, _) = await Load(client, fixture.Token);
            fixture.Provider.Commands.Clear();
            AssertError(await Write(client, fixture.Token, revision, Batch((Missing, 1))), "排序字段不存在：" + Missing);
            foreach (var unavailable in new[] { Missing, Deleted, Foreign })
                AssertError(await Write(client, fixture.Token, revision, Batch((First, 1), (unavailable, 2))),
                    "排序字段不存在：" + unavailable);
            AssertError(await Write(client, fixture.Token, revision, Batch((First, 1), (Other, 2))), "只能排序同一表的字段");
            AssertError(await Write(client, fixture.Token, revision, Batch((First, 1), (Orphan, 2))), "排序字段缺少所属表");
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));
        });

    /// <summary>用真实路由验证缓存末笔回滚、同版本重试及已失效快照的拒绝。</summary>
    [Fact]
    public Task Save_rolls_back_when_a_later_mapping_fails_and_preserves_the_version_for_retry() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var (revision, rows) = await Load(client, fixture.Token);
            Assert.Equal(new[] { First.ToString(), Second.ToString() }, rows.EnumerateArray().Select(row => row.GetProperty("id").GetString()));
            var mappingWrites = 0;
            fixture.Provider.ReturnsZeroWithoutWriting = sql =>
                sql.StartsWith("UPDATE `config_page_column`", StringComparison.Ordinal) && ++mappingWrites == 2;
            var body = Batch((Second, 9), (First, 999));
            AssertError(await Write(client, fixture.Token, revision, body), "同步页面字段派生值失败。");
            Assert.Equal(2, mappingWrites);
            AssertSort(fixture, First, FirstMapping, 40);
            AssertSort(fixture, Second, SecondMapping, 60);
            Assert.Equal(revision, (await Load(client, fixture.Token)).Version);

            fixture.Provider.ReturnsZeroWithoutWriting = null;
            var saved = await Write(client, fixture.Token, revision, body);
            Assert.Equal(200, saved.GetProperty("code").GetInt32());
            Assert.NotEqual(revision, saved.GetProperty("map").GetProperty("revision").GetString());
            AssertSort(fixture, First, FirstMapping, 20);
            AssertSort(fixture, Second, SecondMapping, 10);
            fixture.Provider.Commands.Clear();
            var stale = await Write(client, fixture.Token, revision, body);
            Assert.Equal(409, stale.GetProperty("code").GetInt32());
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));
        });

    /// <summary>实际工作台入口发生晚笔数据库错误时，保留原版本及整组配置供同一草稿重试。</summary>
    [Theory]
    [InlineData(false, "字段排序保存失败，请稍后重试")]
    [InlineData(true, "列权限保存失败，请稍后重试")]
    public Task Database_write_failure_returns_workbench_message_and_rolls_back(bool pageFields, string message) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var read = pageFields ? ReadPageFields + Page : Read + Table;
            var save = pageFields ? SavePageFields : Save;
            var (revision, _) = await Load(client, fixture.Token, read);
            var body = pageFields
                ? JsonSerializer.Serialize(new[]
                {
                    new { id = FirstMapping.ToString(), isImportant = 1 },
                    new { id = SecondMapping.ToString(), isImportant = 1 }
                })
                : Batch((First, 1), (Second, 2));
            var writes = 0;
            var firstWasWritten = false;
            fixture.Provider.BeforeWrite = sql =>
            {
                if (!sql.StartsWith("UPDATE `config_page_column`", StringComparison.Ordinal) || ++writes != 2) return;
                firstWasWritten = pageFields
                    ? Convert.ToInt32(fixture.Row("config_page_column", FirstMapping)["is_important"]) == 1
                    : Convert.ToInt32(fixture.Row("config_page_column", FirstMapping)["config_column_sort_no"]) == 10;
                throw new OfflineStorageException();
            };

            var failed = await Write(client, fixture.Token, revision, body, save);
            Assert.Equal(2, writes);
            Assert.True(firstWasWritten);
            AssertSort(fixture, First, FirstMapping, 40);
            AssertSort(fixture, Second, SecondMapping, 60);
            foreach (var id in new[] { FirstMapping, SecondMapping })
                Assert.False(fixture.Row("config_page_column", id).ContainsKey("is_important"));
            Assert.Equal(revision, (await Load(client, fixture.Token, read)).Version);
            AssertError(failed, message);
            Assert.DoesNotContain(OfflineStorageException.InternalDetail, failed.GetRawText());

            fixture.Provider.BeforeWrite = null;
            var commitAttempts = 0;
            fixture.Provider.BeforeCommit = () =>
            {
                var field = fixture.Row("config_page_column", FirstMapping);
                Assert.Equal(pageFields ? 1 : 10, Convert.ToInt32(field[pageFields ? "is_important" : "config_column_sort_no"]));
                commitAttempts++;
                throw new OfflineStorageException();
            };
            var unconfirmed = await Write(client, fixture.Token, revision, body, save);
            AssertError(unconfirmed, "操作失败，请查看服务端日志。");
            Assert.DoesNotContain(OfflineStorageException.InternalDetail, unconfirmed.GetRawText());
            Assert.Equal(1, commitAttempts);
            fixture.Provider.BeforeCommit = null;
            Assert.Equal(revision, (await Load(client, fixture.Token, read)).Version);

            var saved = await Write(client, fixture.Token, revision, body, save);
            Assert.Equal(200, saved.GetProperty("code").GetInt32());
            Assert.NotEqual(revision, saved.GetProperty("map").GetProperty("revision").GetString());
            if (pageFields)
            {
                foreach (var id in new[] { FirstMapping, SecondMapping })
                    Assert.Equal(1, fixture.Row("config_page_column", id)["is_important"]);
            }
            else
            {
                AssertSort(fixture, First, FirstMapping, 10);
                AssertSort(fixture, Second, SecondMapping, 20);
            }
        });

    private sealed class OfflineStorageException : DbException
    {
        internal const string InternalDetail = "用于离线探针的驱动异常明细";
        internal OfflineStorageException() : base(InternalDetail) { }
    }

    /// <summary>用两个同表字段及独立的跨表、跨项目、软删和缺表样本限定当前配置范围。</summary>
    private static void Seed(PrincipalRealmFixture fixture)
    {
        var project = long.Parse(fixture.PlatformProject);
        foreach (var table in new[] { Table, OtherTable })
            fixture.Add("config_table", ("id", table), ("yz_project_id", project), ("table_name", "column_sort_sample"));
        fixture.Add("config_page", ("id", Page), ("yz_project_id", project), ("config_table_id", Table));
        void Column(long id, long? table, long owner, int sort, DateTime? deleted = null) =>
            fixture.Add("config_column", ("id", id), ("config_table_id", table), ("yz_project_id", owner),
                ("column_name", "c_" + id), ("sort_no", sort), ("delete_no", deleted));
        Column(First, Table, project, 40);
        Column(Second, Table, project, 60);
        Column(Other, OtherTable, project, 70);
        Column(Deleted, Table, project, 80, DateTime.UnixEpoch);
        Column(Foreign, OtherTable, long.Parse(fixture.DemoProject), 90);
        Column(Orphan, null, project, 110);
        foreach (var (field, column, sort) in new[] { (FirstMapping, First, 40), (SecondMapping, Second, 60) })
            fixture.Add("config_page_column", ("id", field), ("config_page_id", Page), ("config_column_id", column),
                ("yz_project_id", project), ("config_column_sort_no", sort), ("config_column_column_name", "c_" + column));
    }

    private static void AssertSort(PrincipalRealmFixture fixture, long column, long field, int sort)
    {
        Assert.Equal(sort, Convert.ToInt32(fixture.Row("config_column", column)["sort_no"]));
        Assert.Equal(sort, Convert.ToInt32(fixture.Row("config_page_column", field)["config_column_sort_no"]));
    }

    private static string Batch(params (long Id, int Sort)[] entries) =>
        JsonSerializer.Serialize(entries.Select(entry => new { id = entry.Id.ToString(), sortNo = entry.Sort }));

    private static void AssertError(JsonElement response, string message)
    {
        Assert.Equal(500, response.GetProperty("code").GetInt32());
        Assert.Equal(message, response.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
    }

    private static async Task<(string Version, JsonElement Rows)> Load(HttpClient client, string token, string? route = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, route ?? Read + Table);
        var response = await Send(client, request, token);
        Assert.Equal(200, response.GetProperty("code").GetInt32());
        return (response.GetProperty("map").GetProperty("revision").GetString()!, response.GetProperty("data"));
    }

    private static async Task<JsonElement> Write(HttpClient client, string token, string revision, string body, string route = Save)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add(ResponseVersion, revision);
        return await Send(client, request, token);
    }

    private static async Task<JsonElement> Send(HttpClient client, HttpRequestMessage request, string token)
    {
        request.Headers.Add("loginStateId", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }
}
