using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Agent.Tests;
using Metarill.Core.Persistence;
using Metarill.Data;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class PageDetailLayoutHttpTests
{
    private const string Open = "/api/admin/custom/config_page/detail_layout";
    private const string Execute = "/api/admin/sys/config_button/execute";
    private const string Snapshot = "/api/admin/custom/page_detail_layout/snapshot";
    private const string Save = "/api/admin/custom/page_detail_layout/save";
    private const string ButtonId = "2111122691124760576";
    private const string OtherButtonId = "2111122692747956224";
    private const string PageId = "9007199254740993";
    private const string FieldId = "9007199254740994";
    private const string TableId = "9007199254740995";
    private const string ColumnId = "9007199254740996";
    private const string ReadDenied = "详情布局需要页面与页面字段配置的查询权限";
    private const string WriteDenied = "详情布局需要页面与页面字段配置的更新权限";
    private const string StorageFailure = "详情布局读写失败，请稍后重试";
    private const string Diagnostic = "测试专用内部诊断。";

    /// <summary>实际打开入口先核对同一布局快照，已损坏的布局和失效字段均不能返回跳转。</summary>
    [Fact]
    public Task Both_original_layout_open_routes_check_the_snapshot_before_returning_navigation() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            AddLayout(fixture);
            Failure(await Post(client, Open), "登录超时");
            Failure(await Post(client, Open + "?id=%20", fixture.Token), "请先保存页面再配置详情布局");
            Failure(await Post(client, Execute, fixture.Token, new { buttonId = ButtonId }), "请先保存页面再配置详情布局");
            Failure(await Post(client, Open + "?id=9380000000000000", fixture.Token), "配置页面不存在或已删除");
            fixture.Row("config_page", long.Parse(PageId))["yz_project_id"] = long.Parse(fixture.DemoProject);
            Failure(await Post(client, Open + "?id=" + PageId, fixture.Token), "配置页面不存在或已删除");
            // 快照失败后替身用副本恢复字典，后续场景需要重新取得当前行。
            fixture.Row("config_page", long.Parse(PageId))["yz_project_id"] = long.Parse(fixture.PlatformProject);

            fixture.Row("config_page", long.Parse(PageId))["detail_layout"] = "{" + Diagnostic;
            Failure(await Post(client, Open + "?id=" + PageId, fixture.Token), "详情布局 JSON 格式无效");
            Failure(await Post(client, Execute, fixture.Token, ButtonRequest(ButtonId)), "详情布局 JSON 格式无效");
            Failure(await Post(client, Snapshot, fixture.Token, new { pageId = PageId }), "详情布局 JSON 格式无效");
            fixture.Row("config_page", long.Parse(PageId))["detail_layout"] = null;

            fixture.Row("config_page_column", long.Parse(FieldId))["config_column_id"] = 999L;
            Failure(await Post(client, Execute, fixture.Token, ButtonRequest(OtherButtonId)), "页面字段的表或项目引用不一致。");
            fixture.Row("config_page_column", long.Parse(FieldId))["config_column_id"] = long.Parse(ColumnId);
            fixture.Provider.Commands.Clear();
            var leases = new List<LayoutLease>();
            fixture.Provider.AcquireLease = _ =>
            {
                var lease = new LayoutLease();
                leases.Add(lease);
                return lease;
            };
            Navigation(await Post(client, Open + "?id=" + PageId, fixture.Token));
            Navigation(await Post(client, Execute, fixture.Token, ButtonRequest(ButtonId)));
            var snapshot = Success(await Post(client, Snapshot, fixture.Token, new { pageId = PageId }));
            Assert.Equal(PageId, snapshot.GetProperty("pageId").GetString());
            Assert.Equal(FieldId, snapshot.GetProperty("fields")[0].GetProperty("pageColumnId").GetString());
            Assert.Equal("none", snapshot.GetProperty("detailLayout").GetProperty("mode").GetString());
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.EndsWith(" FOR UPDATE", StringComparison.Ordinal));
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));
            Assert.Equal(2, leases.Count);
            Assert.All(leases, lease => Assert.True(lease.Released));
        }, customize: AddButtonGuard);

    /// <summary>原读取和写入权限提示分别确认，普通用户的输入不触发目标布局读写。</summary>
    [Fact]
    public Task Layout_permission_failure_uses_original_read_and_write_hints() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            AddLayout(fixture);
            Failure(await Post(client, Open + "?id=" + PageId, fixture.Token), ReadDenied);
            Failure(await Post(client, Execute, fixture.Token, ButtonRequest(ButtonId)), ReadDenied);
            Failure(await Post(client, Snapshot, fixture.Token, new { pageId = PageId }), ReadDenied);
            Failure(await Post(client, Save, fixture.Token, LayoutRequest(new string('a', 64))), WriteDenied);
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.Contains(" FROM `config_page_column`", StringComparison.Ordinal));
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));
        }, super: false, customize: AddButtonGuard);

    /// <summary>实际平台管线用同一固定数据库提示，末笔失败后保留旧布局、旧字段及已保存版本。</summary>
    [Fact]
    public Task Layout_storage_failure_returns_original_hint_and_rolls_back_field_updates() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            AddLayout(fixture);
            var revision = Success(await Post(client, Snapshot, fixture.Token, new { pageId = PageId }))
                .GetProperty("revision").GetString()!;
            fixture.Provider.BeforeRead = sql =>
            {
                if (sql.Contains(" FROM `config_page_column`", StringComparison.Ordinal))
                    throw new LayoutDatabaseFailure(Diagnostic);
            };
            Failure(await Post(client, Open + "?id=" + PageId, fixture.Token), StorageFailure);
            Failure(await Post(client, Execute, fixture.Token, ButtonRequest(OtherButtonId)), StorageFailure);
            Failure(await Post(client, Snapshot, fixture.Token, new { pageId = PageId }), StorageFailure);
            fixture.Provider.BeforeRead = null;
            var fieldWrites = 0;
            fixture.Provider.BeforeWrite = sql =>
            {
                if (sql.StartsWith("UPDATE `config_page_column`", StringComparison.Ordinal)) fieldWrites++;
                if (sql.StartsWith("UPDATE `config_page`", StringComparison.Ordinal)) throw new LayoutDatabaseFailure(Diagnostic);
            };
            Failure(await Post(client, Save, fixture.Token, LayoutRequest(revision)), StorageFailure);
            Assert.Equal(1, fieldWrites);
            Assert.Null(fixture.Row("config_page", long.Parse(PageId))["detail_layout"]);
            Assert.Equal("", fixture.Row("config_page_column", long.Parse(FieldId))["detail_group_key"]);
            fixture.Provider.BeforeWrite = null;
            var saved = Success(await Post(client, Save, fixture.Token, LayoutRequest(revision)));
            Assert.Equal("main", saved.GetProperty("fields")[0].GetProperty("detailGroupKey").GetString());
            Assert.Equal("tabs", saved.GetProperty("detailLayout").GetProperty("mode").GetString());
            var stale = await Post(client, Save, fixture.Token, LayoutRequest(revision));
            Assert.Equal(409, stale.GetProperty("code").GetInt32());
            Assert.Contains("版本冲突", stale.GetProperty("msg").GetString());
        }, customize: AddButtonGuard);

    /// <summary>继续执行正式按钮守卫，只让目标数据库和租约传输指向同一离线存储。</summary>
    private static void AddButtonGuard(IServiceCollection services) =>
        services.RemoveAll<IBusinessButtonExecutionGuard>().AddScoped<IBusinessButtonExecutionGuard>(provider =>
        {
            var store = provider.GetRequiredService<SqlRowStore>();
            return new PlatformBusinessButtonExecutionGuard(store, provider.GetRequiredService<ISecurityResourceRegistry>(),
                provider.GetRequiredService<ISecurityIdentityAccessor>(), provider.GetRequiredService<SecurityRealmMutationGuard>(),
                _ => store.Session);
        });

    /// <summary>真实路由使用已保存的两个标准按钮及同项目页面、字段，所有长 ID 按原字符串协议回读。</summary>
    private static void AddLayout(PrincipalRealmFixture fixture)
    {
        fixture.Provider.AcquireLease = _ => new LayoutLease();
        var project = long.Parse(fixture.PlatformProject);
        var admin = long.Parse(fixture.PlatformAdmin);
        foreach (var (id, page) in new[] { (ButtonId, 6191175925956608L), (OtherButtonId, 1868973685063311361L) })
            fixture.Add("config_button", ("id", long.Parse(id)), ("yz_project_id", project), ("config_page_id", page),
                ("action_type", 1), ("sql", "/admin/custom/config_page/detail_layout"));
        fixture.Add("config_table", ("id", long.Parse(TableId)), ("yz_project_id", project), ("table_name", "layout_sample"), ("name", "样本表"));
        fixture.Add("config_page", ("id", long.Parse(PageId)), ("yz_project_id", project), ("config_table_id", long.Parse(TableId)),
            ("yz_admin_type_id", admin), ("name", "详情布局样本"), ("detail_layout", null));
        fixture.Add("config_column", ("id", long.Parse(ColumnId)), ("yz_project_id", project), ("config_table_id", long.Parse(TableId)),
            ("column_name", "layout_name"), ("name", "字段"), ("sort_no", 1));
        fixture.Add("config_page_column", ("id", long.Parse(FieldId)), ("yz_project_id", project), ("config_page_id", long.Parse(PageId)),
            ("config_column_id", long.Parse(ColumnId)), ("name", "原字段"), ("is_in_edit", 1), ("detail_group_key", ""));
    }

    private static object ButtonRequest(string id) => new { buttonId = id, entityId = PageId };

    private static object LayoutRequest(string revision) => new
    {
        pageId = PageId, revision, detailLayout = new { version = 1, mode = "tabs", groups = new[] { new { key = "main", name = "详情" } } },
        fields = new[] { new { pageColumnId = FieldId, detailGroupKey = "main" } }
    };

    private static void Navigation(JsonElement json)
    {
        var data = Success(json);
        Assert.Equal("path", data.GetProperty("type").GetString());
        Assert.Equal("/pages/custom/page_detail_layout?pageId=" + PageId, data.GetProperty("path").GetString());
    }

    private static JsonElement Success(JsonElement json)
    {
        Assert.Equal(200, json.GetProperty("code").GetInt32());
        return json.GetProperty("data");
    }

    private static void Failure(JsonElement json, string message)
    {
        Assert.Equal(500, json.GetProperty("code").GetInt32());
        Assert.Equal(message, json.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("data").ValueKind);
        Assert.DoesNotContain(Diagnostic, json.GetRawText());
    }

    private static async Task<JsonElement> Post(HttpClient client, string path, string? token = null, object? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (token is not null) request.Headers.Add("loginStateId", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private sealed class LayoutLease : IDatabaseExecutionLease
    {
        internal bool Released { get; private set; }
        public bool IsExpired => false;
        public bool CleanupFailed => false;

        public ValueTask DisposeAsync()
        {
            Released = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class LayoutDatabaseFailure(string message) : DbException(message);
}
