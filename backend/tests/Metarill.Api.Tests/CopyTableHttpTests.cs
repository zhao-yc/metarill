using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class CopyTableHttpTests
{
    private const string Route = "/api" + PlatformTableCopy.LegacyRoute;
    private const string Execute = "/api/admin/sys/config_button/execute";
    private const long SourceTable = 9007199254745101;
    private const long FirstField = 9007199254745102;
    private const long SecondField = 9007199254745103;
    private const long DestinationMenu = 9007199254745104;
    private const long SourceDictionary = 9007199254745105;
    private const long DestinationDictionary = 9007199254745106;
    private const string Diagnostic = "复制表离线驱动异常详情";

    /// <summary>两个原入口均报告缺失的目标字典，补齐后同一请求可复制并重绑。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Original_copy_table_explains_missing_reference_and_can_retry(bool central) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            var sourceProject = long.Parse(fixture.PlatformProject);
            fixture.Add("config_table", ("id", SourceDictionary), ("yz_project_id", sourceProject),
                ("table_name", "copy_dictionary"), ("name", "源字典"));
            fixture.Row("config_column", SecondField)["link_config_table_id"] = SourceDictionary;
            fixture.Provider.Commands.Clear();

            var failed = await Post(client, fixture, central);
            Error(failed, "目标项目缺少唯一的关联表 copy_dictionary。");
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("INSERT ", StringComparison.Ordinal));
            Assert.Empty(CopiedTables(fixture));

            fixture.Add("config_table", ("id", DestinationDictionary), ("yz_project_id", long.Parse(fixture.DemoProject)),
                ("table_name", "copy_dictionary"), ("name", "目标字典"));
            Assert.Equal(200, (await Post(client, fixture, central)).GetProperty("code").GetInt32());
            var copied = Assert.Single(CopiedTables(fixture));
            var fields = CopiedFields(fixture, SqlRowStore.Id(copied));
            Assert.Equal(2, fields.Length);
            Assert.Equal(DestinationDictionary, SqlRowStore.Id(
                Assert.Single(fields, row => SqlRowStore.Text(row, "column_name") == "label"), "link_config_table_id"));
            Assert.Equal(SourceDictionary, fixture.Row("config_column", SecondField)["link_config_table_id"]);
            Assert.Equal(2, leases.Count);
            Assert.All(leases, lease => Assert.True(lease.Released));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>后笔驱动故障或零行都应回滚新增表和先前字段，并完成原请求重试。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task Original_copy_table_rolls_back_second_field_failure_and_shows_retry(bool central, bool zeroAffected) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            var initialTable = JsonSerializer.Serialize(fixture.Provider.Rows["config_table"]);
            var initialColumns = JsonSerializer.Serialize(fixture.Provider.Rows["config_column"]);
            var inserts = 0;
            bool FailsOnSecondField(string sql)
            {
                if (!sql.StartsWith("INSERT INTO `config_column` ", StringComparison.Ordinal) || ++inserts != 2)
                    return false;
                var partial = Assert.Single(CopiedTables(fixture));
                Assert.Single(CopiedFields(fixture, SqlRowStore.Id(partial)));
                return true;
            }

            if (zeroAffected)
                fixture.Provider.ReturnsZeroWithoutWriting = FailsOnSecondField;
            else
                fixture.Provider.BeforeWrite = sql =>
                {
                    if (FailsOnSecondField(sql)) throw new CopyStorageFailure();
                };

            var failed = await Post(client, fixture, central);
            Error(failed, "复制表失败，请稍后重试");
            Assert.Equal(2, inserts);
            Assert.Equal(initialTable, JsonSerializer.Serialize(fixture.Provider.Rows["config_table"]));
            Assert.Equal(initialColumns, JsonSerializer.Serialize(fixture.Provider.Rows["config_column"]));

            fixture.Provider.BeforeWrite = null;
            fixture.Provider.ReturnsZeroWithoutWriting = null;
            var retried = await Post(client, fixture, central);
            Assert.Equal(200, retried.GetProperty("code").GetInt32());
            Assert.Equal(JsonValueKind.Null, retried.GetProperty("data").ValueKind);
            var copy = Assert.Single(CopiedTables(fixture));
            Assert.Equal(2, CopiedFields(fixture, SqlRowStore.Id(copy)).Length);
            Assert.Equal(2, leases.Count);
            Assert.All(leases, lease => Assert.True(lease.Released));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>提交无回执或回滚故障时，原入口不能把未确认的结果提示为可以重试。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task Original_copy_table_uses_generic_error_when_rollback_is_unconfirmed(bool central, bool commitFailure) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            var failureObserved = 0;
            if (commitFailure)
            {
                fixture.Provider.BeforeCommit = () =>
                {
                    var copied = Assert.Single(CopiedTables(fixture));
                    Assert.Equal(2, CopiedFields(fixture, SqlRowStore.Id(copied)).Length);
                    failureObserved++;
                    throw new CopyStorageFailure();
                };
            }
            else
            {
                var fieldInserts = 0;
                fixture.Provider.ReturnsZeroWithoutWriting = sql =>
                    sql.StartsWith("INSERT INTO `config_column` ", StringComparison.Ordinal) && ++fieldInserts == 2;
                fixture.Provider.BeforeRollback = () =>
                {
                    var copied = Assert.Single(CopiedTables(fixture));
                    Assert.Single(CopiedFields(fixture, SqlRowStore.Id(copied)));
                    failureObserved++;
                    throw new CopyStorageFailure();
                };
            }

            var failed = await Post(client, fixture, central);
            Error(failed, "操作失败，请查看服务端日志。");
            Assert.Equal(1, failureObserved);
            Assert.True(Assert.Single(leases).Released);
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
        var source = long.Parse(fixture.PlatformProject);
        fixture.Add("config_button", ("id", long.Parse(PlatformTableCopy.ButtonId)), ("config_page_id", long.Parse(PlatformTableCopy.PageId)),
            ("yz_project_id", source), ("action_type", 1), ("sql", PlatformTableCopy.LegacyRoute));
        fixture.Add("config_table", ("id", SourceTable), ("yz_project_id", source), ("yz_admin_type_id", long.Parse(fixture.PlatformAdmin)),
            ("table_name", "copy_http_fixture"), ("name", "复制样本"), ("is_rongyu", 1));
        fixture.Add("config_menu", ("id", DestinationMenu), ("yz_project_id", long.Parse(fixture.DemoProject)),
            ("yz_admin_type_id", long.Parse(fixture.DemoAdmin)), ("kind", "DIRECTORY"), ("name", "目标目录"));
        fixture.Add("config_column", ("id", FirstField), ("config_table_id", SourceTable), ("yz_project_id", source),
            ("name", "标识"), ("column_name", "id"), ("column_type", "int64"), ("logical_type", "int64"));
        fixture.Add("config_column", ("id", SecondField), ("config_table_id", SourceTable), ("yz_project_id", source),
            ("name", "标题"), ("column_name", "label"), ("column_type", "nvarchar"), ("logical_type", "string"), ("column_length", "80"));
        return leases;
    }

    private static Dictionary<string, object?>[] CopiedTables(PrincipalRealmFixture fixture) =>
        fixture.Provider.Rows["config_table"].Where(row =>
            SqlRowStore.Text(row, "yz_project_id") == fixture.DemoProject &&
            SqlRowStore.Text(row, "table_name") == "copy_http_fixture").ToArray();

    private static Dictionary<string, object?>[] CopiedFields(PrincipalRealmFixture fixture, long copiedTable) =>
        fixture.Provider.Rows["config_column"].Where(row => SqlRowStore.Id(row, "config_table_id") == copiedTable).ToArray();

    private static async Task<JsonElement> Post(HttpClient client, PrincipalRealmFixture fixture, bool central)
    {
        var entity = new
        {
            fromYzProjectId = fixture.PlatformProject, fromConfigTableId = SourceTable.ToString(),
            toYzProjectId = fixture.DemoProject, toConfigFirstMenuId = DestinationMenu.ToString()
        };
        object body = central ? new { buttonId = PlatformTableCopy.ButtonId, entity } : entity;
        using var request = new HttpRequestMessage(HttpMethod.Post, central ? Execute : Route) { Content = JsonContent.Create(body) };
        request.Headers.Add("loginStateId", fixture.Token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static void Error(JsonElement result, string message)
    {
        Assert.Equal(500, result.GetProperty("code").GetInt32());
        Assert.Equal(message, result.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("data").ValueKind);
        Assert.DoesNotContain(Diagnostic, result.GetRawText());
    }

    private sealed class CopyStorageFailure() : DbException(Diagnostic);
}
