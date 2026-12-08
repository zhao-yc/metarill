using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Metarill.Runtime.Persistence;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class PageCopyHttpTests
{
    private const string Copy = "/api/admin/custom/config_page/copy_page";
    private const string Execute = "/api/admin/sys/config_button/execute";
    private const string ConfigPageButton = "1761377189732839425";
    private const string FormPageButton = "1868973686984302593";
    private const long Page = 9007199254741011;
    private const long Child = 9007199254741012;
    private const long ForeignPage = 9007199254741013;
    private const long DeletedPage = 9007199254741014;
    private const long LayoutField = 9007199254741015;
    private const long Column = 9007199254741016;
    private const long Table = 9007199254741017;
    private const long SourceButton = 9007199254741018;
    private const long SourceLink = 9007199254741019;
    private const long Permission = 9007199254741020;
    private const long MissingPage = 9007199254741021;
    private const string InternalDiagnostic = "测试专用复制数据库诊断";

    /// <summary>两种真实 HTTP 入口区分空标识和项目范围内无记录，且拒绝过程不产生副本。</summary>
    [Fact]
    public Task Original_copy_routes_report_blank_missing_deleted_and_out_of_project_pages() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            Failure(await Post(client, Copy), "登录超时");
            using var blank = new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = " " });
            Failure(await Post(client, Copy, fixture.Token, blank), "页面ID不能为空");
            Failure(await Post(client, Execute, fixture.Token, JsonContent.Create(new { buttonId = ConfigPageButton })), "页面ID不能为空");
            Failure(await Post(client, Copy + "?id=not_an_id", fixture.Token), "请先保存对象，标识不能为空或无效。");
            foreach (var id in new[] { MissingPage, ForeignPage, DeletedPage })
            {
                Failure(await Post(client, Copy + "?id=" + id, fixture.Token), "配置页面不存在");
                Failure(await RunButton(client, fixture.Token, FormPageButton, id), "配置页面不存在");
            }
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("INSERT INTO ", StringComparison.Ordinal));
            Assert.Equal(4, fixture.Provider.Rows["config_page"].Count);
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>原版回执恢复后，仍以服务端记录复制整棵配置，保留源配置和原权限，末笔失败全部回滚。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task Copy_retains_original_success_receipt_source_configuration_and_atomic_rollback(bool central, bool zeroAffected) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            var insertionReached = false;
            bool TargetWrite(string sql)
            {
                if (!sql.StartsWith("INSERT INTO `config_child`", StringComparison.Ordinal)) return false;
                insertionReached = true;
                Assert.Equal(5, fixture.Provider.Rows["config_page"].Count);
                return true;
            }

            if (zeroAffected)
                fixture.Provider.ReturnsZeroWithoutWriting = TargetWrite;
            else
                fixture.Provider.BeforeWrite = sql =>
                {
                    if (TargetWrite(sql)) throw new CopyDatabaseFailure(InternalDiagnostic);
                };
            var failed = central
                ? await RunButton(client, fixture.Token, ConfigPageButton, Page)
                : await Post(client, Copy + "?id=" + Page, fixture.Token);
            Failure(failed, "复制页面失败，请稍后重试");
            Assert.True(insertionReached);
            Assert.Equal(4, fixture.Provider.Rows["config_page"].Count);
            Assert.Single(fixture.Provider.Rows["config_page_column"]);
            Assert.Equal(3, fixture.Provider.Rows["config_button"].Count);
            Assert.Single(fixture.Provider.Rows["config_child"]);

            fixture.Provider.BeforeWrite = null;
            fixture.Provider.ReturnsZeroWithoutWriting = null;
            var direct = await Post(client, Copy, fixture.Token, JsonContent.Create(new { id = Page.ToString() }));
            var centralResult = await RunButton(client, fixture.Token, ConfigPageButton, Page);
            var directId = AssertCopy(fixture, direct);
            Assert.NotEqual(directId, AssertCopy(fixture, centralResult));
            Assert.Equal("源页面", fixture.Row("config_page", Page)["name"]);
            Assert.Equal(Page.ToString(), SqlRowStore.Text(fixture.Row("config_page_column", LayoutField), "config_page_id"));
            Assert.Equal(Page.ToString(), SqlRowStore.Text(fixture.Row("config_child", SourceLink), "parent_config_page_id"));
            Assert.Equal(Page.ToString(), SqlRowStore.Text(Assert.Single(fixture.Provider.Rows["yz_role_permission"]), "config_page_id"));
            Assert.Equal(3, leases.Count);
            Assert.All(leases, lease => Assert.True(lease.Released));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>普通后台账号仍由原来的管理员门禁拒绝，查询和租约均不接触目标配置。</summary>
    [Fact]
    public Task Copy_keeps_the_administrator_gate_before_resolving_target_metadata() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            Failure(await Post(client, Copy + "?id=" + Page, fixture.Token), "无权执行此操作。");
            Failure(await RunButton(client, fixture.Token, ConfigPageButton, Page), "无权执行此操作。");
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.Contains(" FROM `config_page`", StringComparison.Ordinal));
            Assert.Empty(leases);
        }, super: false, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    private static long AssertCopy(PrincipalRealmFixture fixture, JsonElement response)
    {
        Assert.Equal(200, response.GetProperty("code").GetInt32());
        var data = response.GetProperty("data");
        Assert.Equal("metarillRefresh", data.GetProperty("type").GetString());
        Assert.Equal(fixture.PlatformProject, data.GetProperty("projectId").GetString());
        var receipt = data.GetProperty("configuration");
        Assert.Equal("copyPage", receipt.GetProperty("action").GetString());
        Assert.True(receipt.GetProperty("created").GetBoolean());
        var id = long.Parse(receipt.GetProperty("pageId").GetString()!);
        Assert.NotEqual(Page, id);
        Assert.Equal("源页面_复制", fixture.Row("config_page", id)["name"]);
        var fieldId = long.Parse(receipt.GetProperty("fieldIds").GetProperty(LayoutField.ToString()).GetString()!);
        Assert.Equal(id.ToString(), SqlRowStore.Text(fixture.Row("config_page_column", fieldId), "config_page_id"));
        Assert.Equal(Column.ToString(), SqlRowStore.Text(fixture.Row("config_page_column", fieldId), "config_column_id"));
        var button = Assert.Single(fixture.Provider.Rows["config_button"], row => SqlRowStore.Id(row, "config_page_id") == id);
        Assert.Equal("源按钮", button["name"]);
        var link = Assert.Single(fixture.Provider.Rows["config_child"], row => SqlRowStore.Id(row, "parent_config_page_id") == id);
        Assert.Equal(Child.ToString(), SqlRowStore.Text(link, "child_config_page_id"));
        return id;
    }

    /// <summary>用原目录的两个复制按钮和带字段、按钮、子关系的最小源页验证实际事务。</summary>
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
        foreach (var (button, slot) in new[] { (ConfigPageButton, 6191175925956608L), (FormPageButton, 1868973685063311361L) })
            fixture.Add("config_button", ("id", long.Parse(button)), ("config_page_id", slot), ("yz_project_id", project),
                ("action_type", 1), ("sql", "/admin/custom/config_page/copy_page"));
        fixture.Add("config_table", ("id", Table), ("yz_project_id", project), ("yz_admin_type_id", admin),
            ("name", "测试表"), ("table_name", "copy_source"));
        foreach (var (id, name, owner, realm) in new[]
        {
            (Page, "源页面", project, admin), (Child, "子页面", project, admin),
            (ForeignPage, "其他项目页面", long.Parse(fixture.DemoProject), long.Parse(fixture.DemoAdmin)),
            (DeletedPage, "已删除页面", project, admin)
        })
            fixture.Add("config_page", ("id", id), ("name", name), ("yz_project_id", owner), ("yz_admin_type_id", realm),
                ("config_table_id", Table), ("detail_layout", null), ("delete_no", id == DeletedPage ? DateTime.UnixEpoch : null));
        fixture.Add("config_column", ("id", Column), ("config_table_id", Table), ("yz_project_id", project),
            ("name", "源字段"), ("column_name", "source_field"), ("logical_type", "string"), ("column_type", "string"));
        fixture.Add("config_page_column", ("id", LayoutField), ("config_page_id", Page), ("config_column_id", Column),
            ("yz_project_id", project), ("name", "源字段"), ("is_in_edit", 1));
        fixture.Add("config_button", ("id", SourceButton), ("config_page_id", Page), ("config_table_id", Table),
            ("yz_project_id", project), ("name", "源按钮"), ("action_type", 1));
        fixture.Add("config_child", ("id", SourceLink), ("parent_config_page_id", Page), ("child_config_page_id", Child),
            ("yz_project_id", project));
        fixture.Add("yz_role_permission", ("id", Permission), ("yz_role_id", 11L), ("config_page_id", Page), ("yz_project_id", project));
        return leases;
    }

    private static Task<JsonElement> RunButton(HttpClient client, string token, string buttonId, long page) =>
        Post(client, Execute, token, JsonContent.Create(new { buttonId, entityId = page.ToString(), entity = new { name = "客户端值" } }));

    private static void Failure(JsonElement response, string message)
    {
        Assert.Equal(500, response.GetProperty("code").GetInt32());
        Assert.Equal(message, response.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
        Assert.DoesNotContain(InternalDiagnostic, response.GetRawText());
    }

    private static async Task<JsonElement> Post(HttpClient client, string route, string? token = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = content };
        if (token is not null) request.Headers.Add("loginStateId", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed class CopyDatabaseFailure(string message) : DbException(message);
}
