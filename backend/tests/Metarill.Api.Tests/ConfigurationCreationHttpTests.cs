using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Metarill.Runtime.Persistence;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class ConfigurationCreationHttpTests
{
    private const string PageRoute = "/api/admin/custom/config_table/create_page";
    private const string MenuRoute = "/api/admin/custom/config_page/create_menu";
    private const string CustomMenuRoute = "/api/admin/custom/config_custom_page/create_menu";
    private const string Execute = "/api/admin/sys/config_button/execute";
    private const string PageButton = "1697063177846710274";
    private const string MenuButton = "1696339787104047106";
    private const string FormMenuButton = "1868973686946553857";
    private const string CustomMenuButton = "2122980145554919424";
    private const long Current = 9007199254741101;
    private const long Deleted = 9007199254741102;
    private const long Foreign = 9007199254741103;
    private const long Absent = 9007199254741104;
    private const long SourceColumn = 9007199254741105;
    private const long OtherRoot = 9007199254741106;
    private const long MenuRoot = 9007199254741107;
    private const long ExistingMenu = 9007199254741108;
    private const long OtherPage = 9007199254741109;
    private const string Diagnostic = "测试专用建页或菜单存储诊断";

    /// <summary>原直调与中央按钮对空值、缺失、软删及跨项目源使用相同的原业务提示。</summary>
    [Theory]
    [InlineData(PageRoute, PageButton, "配置表不存在")]
    [InlineData(MenuRoute, MenuButton, "配置页面不存在")]
    [InlineData(MenuRoute, FormMenuButton, "配置页面不存在")]
    public Task Original_creation_routes_report_unavailable_sources_without_writing(string route, string button, string message) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            Error(await Post(client, route + "?id=%20", fixture.Token), message);
            Error(await RunButton(client, fixture.Token, button), message);
            foreach (var id in new[] { Absent, Deleted, Foreign })
            {
                Error(await Post(client, route + "?id=" + id, fixture.Token), message);
                Error(await RunButton(client, fixture.Token, button, id), message);
            }
            Error(await Post(client, route + "?id=bad-id", fixture.Token), "请先保存对象，标识不能为空或无效。");
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("INSERT INTO ", StringComparison.Ordinal));
            Assert.Equal(6, leases.Count);
            Assert.All(leases, lease => Assert.True(lease.Released));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>建页仍初始化真实表字段，末笔审计写入失败时页面和字段一起回滚，原按钮可重试。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task Original_create_page_keeps_initial_fields_refresh_receipt_and_rollback(bool central, bool zeroAffected) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var leases = Seed(fixture);
            var fieldWriteReached = false;
            bool TargetWrite(string sql)
            {
                var statement = zeroAffected ? "INSERT INTO `config_page_column`" : "UPDATE `config_page_column`";
                if (!sql.StartsWith(statement, StringComparison.Ordinal)) return false;
                fieldWriteReached = true;
                Assert.Equal(4, fixture.Provider.Rows["config_page"].Count);
                return true;
            }

            if (zeroAffected)
                fixture.Provider.ReturnsZeroWithoutWriting = TargetWrite;
            else
                fixture.Provider.BeforeWrite = sql =>
                {
                    if (TargetWrite(sql)) throw new TestDatabaseFailure(Diagnostic);
                };
            var failed = central
                ? await RunButton(client, fixture.Token, PageButton, Current)
                : await Post(client, PageRoute + "?id=" + Current, fixture.Token);
            Error(failed, "创建页面失败，请稍后重试");
            Assert.True(fieldWriteReached);
            Assert.Equal(3, fixture.Provider.Rows["config_page"].Count);
            Assert.Empty(fixture.Provider.Rows.GetValueOrDefault("config_page_column") ?? []);

            fixture.Provider.BeforeWrite = null;
            fixture.Provider.ReturnsZeroWithoutWriting = null;
            using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = Current.ToString() });
            var retried = central
                ? await RunButton(client, fixture.Token, PageButton, Current)
                : await Post(client, PageRoute, fixture.Token, body);
            var receipt = Receipt(retried, "createPage");
            Assert.Equal(2, leases.Count);
            Assert.All(leases, lease => Assert.True(lease.Released));
            Assert.True(receipt.GetProperty("created").GetBoolean());
            var newPage = long.Parse(receipt.GetProperty("pageId").GetString()!);
            Assert.NotEqual(Current, newPage);
            Assert.Equal("样本配置表", fixture.Row("config_page", newPage)["name"]);
            Assert.Equal(Current, SqlRowStore.Id(fixture.Row("config_page", newPage), "config_table_id"));
            var field = Assert.Single(fixture.Provider.Rows["config_page_column"]);
            Assert.Equal(newPage, SqlRowStore.Id(field, "config_page_id"));
            Assert.Equal(SourceColumn, SqlRowStore.Id(field, "config_column_id"));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>默认根和菜单项一并回滚，重复调用复用同一入口并保留当前后台。</summary>
    [Theory]
    [InlineData(false, false, "创建菜单失败，请稍后重试")]
    [InlineData(true, false, "创建菜单失败，请稍后重试")]
    [InlineData(false, true, "菜单保存失败")]
    [InlineData(true, true, "菜单保存失败")]
    public Task Original_create_menu_keeps_single_entry_and_rolls_back_partial_tree(bool central, bool zeroAffected, string message) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var inserts = 0;
            fixture.Provider.BeforeWrite = sql =>
            {
                if (!zeroAffected && sql.StartsWith("INSERT INTO `config_menu`", StringComparison.Ordinal) && ++inserts == 2)
                    throw new TestDatabaseFailure(Diagnostic);
            };
            if (zeroAffected)
                fixture.Provider.ReturnsZeroWithoutWriting = sql =>
                    sql.StartsWith("INSERT INTO `config_menu`", StringComparison.Ordinal) && ++inserts == 2;
            var failed = central
                ? await RunButton(client, fixture.Token, MenuButton, Current)
                : await Post(client, MenuRoute + "?id=" + Current, fixture.Token);
            Error(failed, message);
            Assert.Equal(2, inserts);
            Assert.Empty(fixture.Provider.Rows.GetValueOrDefault("config_menu") ?? []);

            fixture.Provider.BeforeWrite = null;
            fixture.Provider.ReturnsZeroWithoutWriting = null;
            var created = Receipt(await RunButton(client, fixture.Token, FormMenuButton, Current), "createMenu");
            var found = Receipt(await Post(client, MenuRoute + "?id=" + Current, fixture.Token), "createMenu");
            Assert.True(created.GetProperty("created").GetBoolean());
            Assert.False(found.GetProperty("created").GetBoolean());
            Assert.Equal(fixture.PlatformAdmin, created.GetProperty("adminTypeId").GetString());
            var menuId = created.GetProperty("menuId").GetString()!;
            Assert.Equal(menuId, found.GetProperty("menuId").GetString());
            var leaf = fixture.Row("config_menu", long.Parse(menuId));
            Assert.Equal(Current, SqlRowStore.Id(leaf, "config_page_id"));
            Assert.Equal("页面", fixture.Row("config_menu", SqlRowStore.Id(leaf, "parent_menu_id"))["name"]);
            Assert.Equal(2, fixture.Provider.Rows["config_menu"].Count);
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>原快捷按钮保留子页限制，直接父页和条件引用两类配置都返回原提示。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Child_page_menu_shortcuts_return_original_parent_scope_hint(bool parentLink) =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var source = fixture.Row("config_page", Current);
            if (parentLink) source["parent_config_page_id"] = OtherPage;
            else source["where_sql"] = "parent_ref=@parent_id";
            Error(await Post(client, MenuRoute + "?id=" + Current, fixture.Token), "子表不能创建菜单");
            Error(await RunButton(client, fixture.Token, FormMenuButton, Current), "子表不能创建菜单");
            Assert.Empty(fixture.Provider.Rows.GetValueOrDefault("config_menu") ?? []);
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>已有菜单无需再解析默认目录；真正的新入口在分组有歧义时仍拒绝落库。</summary>
    [Fact]
    public Task Existing_menu_is_reused_even_if_the_default_directory_for_new_entries_is_ambiguous() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var project = long.Parse(fixture.PlatformProject);
            var admin = long.Parse(fixture.PlatformAdmin);
            foreach (var id in new[] { MenuRoot, OtherRoot })
                fixture.Add("config_menu", ("id", id), ("yz_project_id", project), ("yz_admin_type_id", admin),
                    ("kind", "DIRECTORY"), ("name", "页面"));
            fixture.Add("config_menu", ("id", ExistingMenu), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("kind", "GENERATED_PAGE"), ("name", "保留的菜单"), ("config_page_id", Current), ("parent_menu_id", OtherRoot));
            fixture.Add("config_page", ("id", OtherPage), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("name", "尚未创建菜单的页面"), ("config_table_id", Current));
            var existing = Receipt(await RunButton(client, fixture.Token, MenuButton, Current), "createMenu");
            Assert.False(existing.GetProperty("created").GetBoolean());
            Assert.Equal(ExistingMenu.ToString(), existing.GetProperty("menuId").GetString());
            Error(await Post(client, MenuRoute + "?id=" + OtherPage, fixture.Token),
                "当前后台存在多个“页面”根目录，请先在菜单工作台消除歧义。");
            Assert.Equal(3, fixture.Provider.Rows["config_menu"].Count);
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("INSERT INTO `config_menu`", StringComparison.Ordinal));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>自定义页的原按钮和直调复用保存前检与零写入回执，重试仍使用已保存的分组。</summary>
    [Fact]
    public Task Custom_page_menu_shortcuts_keep_original_preflight_and_zero_write_response() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            Seed(fixture);
            var project = long.Parse(fixture.PlatformProject);
            var admin = long.Parse(fixture.PlatformAdmin);
            fixture.Add("config_button", ("id", long.Parse(CustomMenuButton)), ("config_page_id", 2062361618137833473L),
                ("yz_project_id", project), ("action_type", 1), ("sql", CustomMenuRoute[4..]));
            fixture.Add("config_menu", ("id", MenuRoot), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("kind", "DIRECTORY"), ("name", "原分组"));
            fixture.Add("config_custom_page", ("id", OtherPage), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("name", "原自定义页"), ("page_path", "pages/custom/menu_receipt"), ("config_first_menu_id", MenuRoot));
            object DirectoryBody() => new { configFirstMenuId = MenuRoot.ToString() };
            Task<JsonElement> Direct(long? id) => Post(client, id is null ? CustomMenuRoute : CustomMenuRoute + "?id=" + id,
                fixture.Token, JsonContent.Create(DirectoryBody()));
            Task<JsonElement> Central(long? id) => Post(client, Execute, fixture.Token,
                JsonContent.Create(new { buttonId = CustomMenuButton, entityId = id?.ToString(), entity = DirectoryBody() }));
            foreach (var id in new long?[] { null, Absent })
            {
                Error(await Direct(id), "请先选择并保存一级菜单");
                Error(await Central(id), "请先选择并保存一级菜单");
            }

            fixture.Provider.ReturnsZeroWithoutWriting = sql => sql.StartsWith("INSERT INTO `config_menu`", StringComparison.Ordinal);
            Error(await Direct(OtherPage), "菜单保存失败");
            Error(await Central(OtherPage), "菜单保存失败");
            Assert.Single(fixture.Provider.Rows["config_menu"]);

            fixture.Provider.ReturnsZeroWithoutWriting = null;
            fixture.Provider.BeforeWrite = sql =>
            {
                if (sql.StartsWith("INSERT INTO `config_menu`", StringComparison.Ordinal))
                    throw new TestDatabaseFailure(Diagnostic);
            };
            Error(await Direct(OtherPage), "创建菜单失败，请稍后重试");
            Error(await Central(OtherPage), "创建菜单失败，请稍后重试");
            Assert.Single(fixture.Provider.Rows["config_menu"]);

            fixture.Provider.BeforeWrite = null;
            var result = await Direct(OtherPage);
            Assert.Equal(200, result.GetProperty("code").GetInt32());
            Assert.Equal("菜单创建成功：原自定义页", result.GetProperty("data").GetString());
            var existing = Receipt(await Central(OtherPage), "createMenu");
            Assert.False(existing.GetProperty("created").GetBoolean());
            var leaf = fixture.Row("config_menu", long.Parse(existing.GetProperty("menuId").GetString()!));
            Assert.Equal(MenuRoot, SqlRowStore.Id(leaf, "parent_menu_id"));
            Assert.Equal(OtherPage, SqlRowStore.Id(leaf, "config_custom_page_id"));
        }, customize: PlatformWebRealmTestHost.AddOfflineButtonGuard);

    /// <summary>以实际发布按钮和最小当前项目模型运行，其他两条记录用于核对项目范围和逻辑删除。</summary>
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
        foreach (var (button, slot, route) in new[]
        {
            (PageButton, 6191083005411328L, PageRoute),
            (MenuButton, 6191175925956608L, MenuRoute),
            (FormMenuButton, 1868973685063311361L, MenuRoute)
        })
            fixture.Add("config_button", ("id", long.Parse(button)), ("config_page_id", slot),
                ("yz_project_id", project), ("action_type", 1), ("sql", route[4..]));
        foreach (var id in new[] { Current, Deleted, Foreign })
        {
            var owner = id == Foreign ? long.Parse(fixture.DemoProject) : project;
            var realm = id == Foreign ? long.Parse(fixture.DemoAdmin) : admin;
            DateTime? deleted = id == Deleted ? DateTime.UnixEpoch : null;
            fixture.Add("config_table", ("id", id), ("yz_project_id", owner), ("yz_admin_type_id", realm),
                ("name", "样本配置表"), ("table_name", "table_creation_fixture"), ("delete_no", deleted));
            fixture.Add("config_page", ("id", id), ("yz_project_id", owner), ("yz_admin_type_id", realm),
                ("name", "样本页面"), ("config_table_id", id), ("delete_no", deleted));
        }
        fixture.Add("config_column", ("id", SourceColumn), ("config_table_id", Current), ("yz_project_id", project),
            ("name", "标识"), ("column_name", "id"), ("logical_type", "int64"), ("column_type", "int64"), ("sort_no", 10));
        return leases;
    }

    private static Task<JsonElement> RunButton(HttpClient client, string token, string button, long? id = null) =>
        Post(client, Execute, token, JsonContent.Create(new { buttonId = button, entityId = id?.ToString() }));

    private static JsonElement Receipt(JsonElement response, string action)
    {
        Assert.Equal(200, response.GetProperty("code").GetInt32());
        var data = response.GetProperty("data");
        Assert.Equal("metarillRefresh", data.GetProperty("type").GetString());
        var receipt = data.GetProperty("configuration");
        Assert.Equal(action, receipt.GetProperty("action").GetString());
        return receipt;
    }

    private static void Error(JsonElement response, string message)
    {
        Assert.Equal(500, response.GetProperty("code").GetInt32());
        Assert.Equal(message, response.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
        Assert.DoesNotContain(Diagnostic, response.GetRawText());
    }

    private static async Task<JsonElement> Post(HttpClient client, string route, string token, HttpContent? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = body };
        request.Headers.Add("loginStateId", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed class TestDatabaseFailure(string message) : DbException(message);
}
