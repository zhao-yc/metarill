using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Data;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Metarill.Agent.Tests;

/// <summary>真实工作台Business与SqlRowStore只接固定离线SQL传输，不建立网络或冒充MySQL锁验收。</summary>
public sealed class RolePermissionRealmTests
{
    /// <summary>原角色工作台从实际页面目录提供复制、定制导入的独立保存入口。</summary>
    [Fact]
    public async Task Workbench_saves_copy_and_custom_import_without_all()
    {
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        var page = f.Registry.Platform.ConfigPages[0];
        var row = f.Provider.Rows["config_page"].Single(item => SqlRowStore.Text(item, "id") == page.Id);
        row["is_copy"] = 1;
        row["is_import"] = 0;
        row["import_method"] = "custom";
        var business = Business(f, await f.Identity());
        var snapshot = Json(await business.SnapshotAsync("11"));
        var actions = snapshot.GetProperty("catalog").GetProperty("pages").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == page.Id).GetProperty("actions").EnumerateArray()
            .Select(item => item.GetString()).ToArray();
        Assert.Contains("is_copy", actions);
        Assert.Contains("is_import", actions);
        var saved = Json(await business.SaveAsync(new("11", snapshot.GetProperty("revision").GetString()!,
            new([], new() { [page.Id] = ["is_copy", "is_import"] }, []))));
        var grants = saved.GetProperty("grants").GetProperty("pagePermissions").GetProperty(page.Id);
        Assert.Equal(new[] { "is_copy", "is_import" }, grants.EnumerateArray().Select(item => item.GetString()));
        row["import_method"] = "";
        var closed = Json(await business.SnapshotAsync("11"));
        var stored = JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]);
        await Assert.ThrowsAsync<ArgumentException>(() => business.SaveAsync(new("11",
            closed.GetProperty("revision").GetString()!, new([], new() { [page.Id] = ["is_import"] }, []))));
        Assert.Equal(stored, JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]));
    }

    /// <summary>首次保存只授予勾选的子页，回读和下一次认证使用持久化的显式授权。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Workbench_first_save_keeps_unselected_children_empty(bool historicalRole)
    {
        const string parent = "6191083005411328", selected = "1868973685063311361", unselected = "6217715532627968";
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        if (historicalRole)
            f.Add("yz_role_permission", ("id", 101L), ("yz_role_id", 11L), ("config_page_id", long.Parse(parent)),
                ("yz_project_id", long.Parse(f.PlatformProject)), ("permission_values", "[\"is_query\"]"), ("delete_no", DateTime.UtcNow));

        var business = Business(f, await f.Identity());
        var snapshot = Json(await business.SnapshotAsync("11"));
        var saved = Json(await business.SaveAsync(new("11", snapshot.GetProperty("revision").GetString()!,
            new([], new() { [parent] = ["is_all"], [selected] = ["is_query"] }, []))));
        var reread = Json(await business.SnapshotAsync("11"));
        var grants = reread.GetProperty("grants").GetProperty("pagePermissions");
        Assert.Equal(grants.GetRawText(), saved.GetProperty("grants").GetProperty("pagePermissions").GetRawText());
        Assert.Equal("is_query", Assert.Single(grants.GetProperty(selected).EnumerateArray()).GetString());
        Assert.Equal(!historicalRole, grants.TryGetProperty(unselected, out var empty));
        if (!historicalRole) Assert.Empty(empty.EnumerateArray());

        var active = await f.Store.ReadAsync("yz_role_permission");
        var explicitChild = SqlRowStore.Text(active.Single(row => SqlRowStore.Text(row, "config_page_id") == selected), "permission_values");
        Assert.Equal(historicalRole ? "[\"is_query\"]" :
            """{"schema":"metarill.yzp-page.v1","actions":["is_query"],"childOverride":true}""", explicitChild);

        f.Account["yz_role_ids"] = "[\"11\"]";
        var identity = await f.Identity();
        Assert.Contains(parent + ":is_all", identity.Permissions);
        Assert.Contains(selected + ":is_query", identity.Permissions);
        Assert.Equal(historicalRole, identity.Permissions.Contains(selected + ":is_update"));
        Assert.Equal(historicalRole, identity.Permissions.Contains(unselected + ":is_query"));

        f.Account["yz_role_ids"] = "[\"10\"]";
        business = Business(f, await f.Identity());
        var cleared = Json(await business.SaveAsync(new("11", reread.GetProperty("revision").GetString()!,
            new([], new() { [parent] = ["is_all"] }, []))));
        var remaining = cleared.GetProperty("grants").GetProperty("pagePermissions");
        Assert.Equal(!historicalRole, remaining.TryGetProperty(selected, out var removed));
        if (!historicalRole) Assert.Empty(removed.EnumerateArray());
    }

    /// <summary>子页目录变化使首存草稿过期，刷新后只为仍有效的子页写入空覆盖。</summary>
    [Fact]
    public async Task Child_catalog_changes_invalidate_a_first_save_draft()
    {
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        var business = Business(f, await f.Identity());
        var before = Json(await business.SnapshotAsync("11"));
        f.Row("config_child", 1610249810450849794L)["delete_no"] = DateTime.UtcNow;
        var draft = new RolePermissionSave("11", before.GetProperty("revision").GetString()!,
            new([], new() { ["6191083005411328"] = ["is_all"] }, []));
        Assert.Contains("YZP_CONFLICT", (await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(draft))).Message);
        Assert.Empty(await f.Store.ReadAsync("yz_role_permission"));

        var refreshed = Json(await business.SnapshotAsync("11"));
        var saved = Json(await business.SaveAsync(draft with { Revision = refreshed.GetProperty("revision").GetString()! }));
        Assert.False(saved.GetProperty("grants").GetProperty("pagePermissions").TryGetProperty("6217715532627968", out _));
    }

    /// <summary>原工作台回显动作，保存其它更改和清空后的子页继续保留接管语义。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Workbench_preserves_imported_page_policy_when_resaving(bool childOverride)
    {
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        var page = f.Registry.Platform.ConfigPages[0].Id;
        var document = childOverride
            ? """{"schema":"metarill.yzp-page.v1","actions":["is_query"],"childOverride":true}"""
            : """{"schema":"metarill.yzp-page.v1","actions":["is_query"],"childSourceActions":[]}""";
        f.Add("yz_role_permission", ("id", 101L), ("yz_role_id", 11L), ("config_page_id", long.Parse(page)),
            ("yz_project_id", long.Parse(f.PlatformProject)), ("permission_values", document));

        var business = Business(f, await f.Identity());
        var snapshot = Json(await business.SnapshotAsync("11"));
        var actions = snapshot.GetProperty("grants").GetProperty("pagePermissions").GetProperty(page);
        Assert.Equal("is_query", Assert.Single(actions.EnumerateArray()).GetString());
        var saved = Json(await business.SaveAsync(new("11", snapshot.GetProperty("revision").GetString()!,
            new([], new() { [page] = ["is_query"] }, []))));
        var grant = Assert.Single(await f.Store.ReadAsync("yz_role_permission"));
        Assert.Equal(document, SqlRowStore.Text(grant, "permission_values"));

        var cleared = Json(await business.SaveAsync(new("11", saved.GetProperty("revision").GetString()!, new([], new(), []))));
        var remaining = await f.Store.ReadAsync("yz_role_permission");
        if (childOverride)
        {
            Assert.Empty(cleared.GetProperty("grants").GetProperty("pagePermissions").GetProperty(page).EnumerateArray());
            Assert.Equal("""{"schema":"metarill.yzp-page.v1","actions":[],"childOverride":true}""",
                SqlRowStore.Text(Assert.Single(remaining), "permission_values"));
        }
        else
        {
            Assert.Empty(remaining);
        }
    }

    /// <summary>撤销任一旧授权未生效时，前面的撤销和整份新草稿一起回滚，重试后才返回成功。</summary>
    [Fact]
    public async Task Role_replacement_rolls_back_when_an_existing_grant_is_not_revoked()
    {
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        var pages = f.Registry.Platform.ConfigPages.Where(page => page.YzAdminTypeId == f.PlatformAdmin).Take(2).ToArray();
        var first = pages[0].Id;
        var second = pages[1].Id;
        var project = long.Parse(f.PlatformProject);
        f.Add("yz_role_permission", ("id", 101L), ("yz_role_id", 11L), ("config_page_id", long.Parse(first)),
            ("permission_values", "[\"is_query\"]"), ("yz_project_id", project));
        f.Add("yz_role_permission", ("id", 102L), ("yz_role_id", 11L), ("config_page_id", long.Parse(second)),
            ("permission_values", "[\"is_all\"]"), ("yz_project_id", project));

        var business = Business(f, await f.Identity());
        var snapshot = Json(await business.SnapshotAsync("11"));
        var revision = snapshot.GetProperty("revision").GetString()!;
        var request = new RolePermissionSave("11", revision, new([], new() { [first] = ["is_query"] }, []));
        var original = JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]);
        var updates = 0;
        f.Provider.Commands.Clear();
        f.Provider.ReturnsZeroWithoutWriting = sql => sql.StartsWith("UPDATE `yz_role_permission`", StringComparison.Ordinal) && ++updates == 2;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(request));
        Assert.Contains("YZP_CONFLICT", error.Message);
        Assert.Equal(2, updates);
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("INSERT INTO `yz_role_permission`", StringComparison.Ordinal));
        Assert.Equal(original, JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]));

        f.Provider.ReturnsZeroWithoutWriting = null;
        var saved = Json(await business.SaveAsync(request));
        var grant = Assert.Single(await f.Store.ReadAsync("yz_role_permission"));
        Assert.Equal(first, SqlRowStore.Text(grant, "config_page_id"));
        Assert.False(saved.GetProperty("grants").GetProperty("pagePermissions").TryGetProperty(second, out _));
        f.Account["yz_role_ids"] = "[\"11\"]";
        var identity = await f.Identity();
        Assert.Contains(first + ":is_query", identity.Permissions);
        Assert.DoesNotContain(identity.Permissions, permission => permission.StartsWith(second + ":", StringComparison.Ordinal));
    }

    /// <summary>末笔授权新增零行时整批回滚，并沿原工作台提示保留可重试的版本。</summary>
    [Fact]
    public async Task Workbench_replacement_reports_original_save_failure_after_confirmed_rollback()
    {
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        var business = Business(f, await f.Identity());
        var pages = f.Registry.Platform.ConfigPages.Take(2).Select(page => page.Id).ToArray();
        f.Add("yz_role_permission", ("id", 101L), ("yz_role_id", 11L), ("config_page_id", long.Parse(pages[0])),
            ("yz_project_id", long.Parse(f.PlatformProject)), ("permission_values", "[\"is_all\"]"));
        var before = Fingerprint(f.Provider.Rows["yz_role_permission"]);
        var snapshot = Json(await business.SnapshotAsync("11"));
        var revision = snapshot.GetProperty("revision").GetString()!;
        var request = new RolePermissionSave("11", revision, new([], new() { [pages[0]] = ["is_query"], [pages[1]] = ["is_query"] }, []));
        var inserts = 0;
        f.Provider.ReturnsZeroWithoutWriting = sql => sql.StartsWith("INSERT INTO `yz_role_permission`", StringComparison.Ordinal) && ++inserts == 2;

        var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => business.SaveAsync(request));
        Assert.Equal("独立授权保存失败", rejected.Message);
        Assert.Equal(2, inserts);
        Assert.Equal(before, Fingerprint(f.Provider.Rows["yz_role_permission"]));
        Assert.Equal(revision, Json(await business.SnapshotAsync("11")).GetProperty("revision").GetString());

        f.Provider.ReturnsZeroWithoutWriting = null;
        var saved = Json(await business.SaveAsync(request));
        Assert.NotEqual(revision, saved.GetProperty("revision").GetString());
        var grants = saved.GetProperty("grants").GetProperty("pagePermissions");
        Assert.All(pages, page => Assert.Equal("is_query", Assert.Single(grants.GetProperty(page).EnumerateArray()).GetString()));
    }

    /// <summary>写入结果不明时保留原错误，避免通知用户按未提交的草稿直接重试。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Workbench_replacement_keeps_internal_failure_after_commit_attempt_or_failed_rollback(bool duringCommit)
    {
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        var business = Business(f, await f.Identity());
        var snapshot = Json(await business.SnapshotAsync("11"));
        var request = new RolePermissionSave("11", snapshot.GetProperty("revision").GetString()!,
            new([], new() { [f.Registry.Platform.ConfigPages[0].Id] = ["is_query"] }, []));
        var injected = Assert.Throws<RecordWriteRejectedException>(() => RecordWriteRejectedException.RequireOne(0, RecordMutationOperation.Create));
        if (duringCommit) f.Provider.BeforeCommit = () => throw injected;
        else
        {
            f.Provider.ReturnsZeroWithoutWriting = sql => sql.StartsWith("INSERT INTO `yz_role_permission`", StringComparison.Ordinal);
            f.Provider.BeforeRollback = () => throw injected;
        }

        var failure = await Assert.ThrowsAsync<RecordWriteRejectedException>(() => business.SaveAsync(request));
        Assert.Same(injected, failure);
        Assert.False(DatabaseSession.WasRolledBackBeforeCommit(failure));
    }

    /// <summary>表类型撤掉页面复制和导入时，拒绝从旧动作目录提交的整份草稿，并保留已保存授权。</summary>
    [Theory]
    [InlineData("is_function_table")]
    [InlineData("is_view")]
    public async Task Transfer_actions_changing_with_table_kind_invalidate_the_workbench_revision(string tableFlag)
    {
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        var page = f.Registry.Platform.ConfigPages[0];
        var table = f.Row("config_table", long.Parse(page.ConfigTableId));
        var pageRow = f.Row("config_page", long.Parse(page.Id));
        pageRow["is_copy"] = 1;
        pageRow["import_method"] = "OnlyNew";
        var business = Business(f, await f.Identity());
        var snapshot = Json(await business.SnapshotAsync("11"));
        var saved = Json(await business.SaveAsync(new("11", snapshot.GetProperty("revision").GetString()!,
            new([], new() { [page.Id] = ["is_query", "is_copy", "is_import"] }, []))));
        var oldRevision = saved.GetProperty("revision").GetString()!;
        var before = await f.Store.ReadAsync("yz_role_permission");
        AssertOnlyGrantedPage(before, page.Id);

        table[tableFlag] = 1;
        // 旧草稿只提交仍有效的查询动作，也必须先识别原动作目录已经变化。
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(new("11", oldRevision,
            new([], new() { [page.Id] = ["is_query"] }, []))));
        Assert.Contains("YZP_CONFLICT", stale.Message);
        var current = await f.Store.ReadAsync("yz_role_permission");
        Assert.Equal(Fingerprint(before), Fingerprint(current));
        var currentGrant = AssertOnlyGrantedPage(current, page.Id);
        Assert.Equal("[\"is_copy\",\"is_import\",\"is_query\"]", SqlRowStore.Text(currentGrant, "permission_values"));

        var refreshed = Json(await business.SnapshotAsync("11"));
        var actions = refreshed.GetProperty("catalog").GetProperty("pages").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == page.Id).GetProperty("actions").EnumerateArray()
            .Select(item => item.GetString()).ToArray();
        Assert.DoesNotContain("is_copy", actions);
        Assert.DoesNotContain("is_import", actions);
        var revision = refreshed.GetProperty("revision").GetString()!;
        Assert.NotEqual(oldRevision, revision);
        await business.SaveAsync(new("11", revision, new([], new() { [page.Id] = ["is_query"] }, [])));
        var updated = AssertOnlyGrantedPage(await f.Store.ReadAsync("yz_role_permission"), page.Id);
        Assert.Equal("[\"is_query\"]", SqlRowStore.Text(updated, "permission_values"));
    }

    /// <summary>本后台已配置的新表页可保存权限草稿，正常请求仍须使用已发布的页面。</summary>
    [Fact]
    public async Task Workbench_saves_grants_for_configured_pages_before_publish()
    {
        using var f = new PrincipalRealmFixture();
        await Seed(f);
        const long tableId = 9007199254740901L;
        const long pageId = 9007199254740902L;
        const string pageKey = "9007199254740902";
        var project = long.Parse(f.PlatformProject);
        var admin = long.Parse(f.PlatformAdmin);
        f.Add("config_table", ("id", tableId), ("table_name", "new_permission_table"), ("yz_project_id", project));
        f.Add("config_page", ("id", pageId), ("config_table_id", tableId), ("yz_project_id", project),
            ("name", "新配置页"), ("yz_admin_type_id", admin), ("is_copy", 1), ("import_method", "OnlyNew"));

        var business = Business(f, await f.Identity());
        var snapshot = Json(await business.SnapshotAsync("11"));
        var page = Assert.Single(snapshot.GetProperty("catalog").GetProperty("pages").EnumerateArray(),
            item => item.GetProperty("id").GetString() == pageKey);
        Assert.Equal("new_permission_table", page.GetProperty("tableName").GetString());
        Assert.Contains(page.GetProperty("actions").EnumerateArray(), action => action.GetString() == "is_import");

        f.Provider.Commands.Clear();
        var saved = Json(await business.SaveAsync(new("11", snapshot.GetProperty("revision").GetString()!,
            new([], new() { [pageKey] = ["is_query", "is_import", "is_copy"] }, []))));
        var before = await f.Store.ReadAsync("yz_role_permission");
        var persisted = AssertOnlyGrantedPage(before, pageKey);
        Assert.Equal(pageId, SqlRowStore.Id(persisted, "config_page_id"));
        Assert.Equal(project, SqlRowStore.Id(persisted, "yz_project_id"));
        Assert.Equal("[\"is_copy\",\"is_import\",\"is_query\"]", SqlRowStore.Text(persisted, "permission_values"));
        var missingTableRead = Assert.Single(f.Provider.Commands, sql => sql.Contains("FROM `config_table`", StringComparison.Ordinal)
            && sql.Contains("`id` IN (@p1)", StringComparison.Ordinal));
        Assert.Contains("`yz_project_id`=@p0", missingTableRead);
        Assert.EndsWith(" FOR UPDATE", missingTableRead);
        var revision = saved.GetProperty("revision").GetString()!;
        Assert.Equal(revision, Json(await business.SnapshotAsync("11")).GetProperty("revision").GetString());

        f.Row("config_table", tableId)["yz_project_id"] = long.Parse(f.DemoProject);
        var invalid = await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(new("11", revision,
            new([], new() { [pageKey] = ["is_query"] }, []))));
        Assert.Contains("YZP_CONFLICT", invalid.Message);
        Assert.Equal(Fingerprint(before), Fingerprint(await f.Store.ReadAsync("yz_role_permission")));

        f.Account["yz_role_ids"] = "[\"11\"]";
        var identity = await f.Identity();
        Assert.DoesNotContain(pageKey + ":is_query", identity.Permissions);
        Assert.DoesNotContain(pageKey + ":is_import", identity.Permissions);
        Assert.DoesNotContain(pageKey + ":is_copy", identity.Permissions);
    }

    /// <summary>平台 HTTP 边界实际消费同后台持久授权，普通角色分别调用已开放的复制或导入。</summary>
    [Theory]
    [InlineData("copy", "import", "is_copy")]
    [InlineData("import", "copy", "is_import")]
    public async Task Platform_http_accepts_only_the_granted_transfer_operation(string granted, string denied, string action)
    {
        using var f = new PrincipalRealmFixture(business: true, super: false);
        f.Add("yz_role_permission", ("id", 55L), ("yz_role_id", 10L), ("config_page_id", long.Parse(f.DemoPage)),
            ("permission_values", JsonSerializer.Serialize(new[] { action })));
        var http = new DefaultHttpContext();
        http.Items[typeof(AuthenticatedIdentity)] = await f.Identity();
        var authorization = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = http }, f.Registry);
        authorization.RequirePagePermission(f.DemoPage, granted);
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(f.DemoPage, denied));
        Assert.Throws<UnauthorizedAccessException>(() => authorization.RequirePagePermission(f.DemoPage, "update"));
        f.Row("yz_role_permission", 55)["permission_values"] = "[\"is_all\"]";
        http.Items[typeof(AuthenticatedIdentity)] = await f.Identity();
        authorization.RequirePagePermission(f.DemoPage, granted);
        authorization.RequirePagePermission(f.DemoPage, denied);
    }

    /// <summary>选中业务工作区仍按身份后台列角色；兼容项目列不会引入别的后台。</summary>
    [Fact]
    public async Task Roles_follow_principal_admin_instead_of_selected_workspace_or_compatibility_project()
    {
        using var f=new PrincipalRealmFixture();await Seed(f);var business=Business(f,await f.Identity(f.DemoProject));
        var result=Json(await business.RolesAsync());var roles=result.GetProperty("roles").EnumerateArray().ToArray();
        Assert.Contains(roles,role=>role.GetProperty("id").GetString()=="11");
        Assert.DoesNotContain(roles,role=>role.GetProperty("id").GetString()=="12");
    }
    /// <summary>角色、菜单、页面及按钮目录都固定在真实身份后台，不能按工作区换目录。</summary>
    [Fact]
    public async Task Snapshot_uses_same_admin_catalog_and_rejects_other_admin_role()
    {
        using var f=new PrincipalRealmFixture();await Seed(f);var business=Business(f,await f.Identity(f.DemoProject));
        var result=Json(await business.SnapshotAsync("11"));Assert.Equal("11",result.GetProperty("roleId").GetString());
        var pages=result.GetProperty("catalog").GetProperty("pages").EnumerateArray().ToArray();
        Assert.NotEmpty(pages);Assert.Contains(pages,page=>page.GetProperty("id").GetString()==f.Registry.Platform.ConfigPages[0].Id);
        Assert.DoesNotContain(pages,page=>page.GetProperty("id").GetString()==f.DemoPage);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SnapshotAsync("12"));
    }
    /// <summary>从同一草稿重读稳定；角色超级属性和目录变化都必须使旧revision失效。</summary>
    [Fact]
    public async Task Revision_covers_role_super_and_directory_without_mutating_grants()
    {
        using var f=new PrincipalRealmFixture();await Seed(f);var business=Business(f,await f.Identity());
        var original=Json(await business.SnapshotAsync("13")).GetProperty("revision").GetString()!;
        Assert.Equal(original,Json(await business.SnapshotAsync("13")).GetProperty("revision").GetString());
        f.Row("yz_role",13)["is_super"]=1;
        Assert.NotEqual(original,Json(await business.SnapshotAsync("13")).GetProperty("revision").GetString());
        f.Row("yz_role",13)["is_super"]=0;
        var page=f.Provider.Rows["config_page"].First(row=>SqlRowStore.Text(row,"yz_admin_type_id")==f.PlatformAdmin);
        page["name"]="已经变化的资源目录";
        Assert.NotEqual(original,Json(await business.SnapshotAsync("13")).GetProperty("revision").GetString());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>business.SaveAsync(new("13",original,new([],new(),[]))));
        Assert.Empty(f.Provider.Rows.GetValueOrDefault("yz_role_permission")??[]);
    }
    /// <summary>保存使用身份项目，且跨后台资源失败不能改掉已有授权。</summary>
    [Fact]
    public async Task Save_uses_principal_project_and_foreign_resource_rolls_back()
    {
        using var f=new PrincipalRealmFixture();await Seed(f);var business=Business(f,await f.Identity(f.DemoProject));
        var snapshot=Json(await business.SnapshotAsync("11"));var page=f.Registry.Platform.ConfigPages[0].Id;
        var saved=Json(await business.SaveAsync(new("11",snapshot.GetProperty("revision").GetString()!,new([],new(){[page]=["is_query"]},[]))));
        var rows=f.Provider.Rows["yz_role_permission"];
        AssertOnlyGrantedPage(rows,page);
        Assert.All(rows,row=>Assert.Equal(f.PlatformProject,SqlRowStore.Text(row,"yz_project_id")));
        var before=JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]);
        await Assert.ThrowsAsync<ArgumentException>(()=>business.SaveAsync(new("11",saved.GetProperty("revision").GetString()!,new([],new(){[f.DemoPage]=["is_query"]},[]))));
        Assert.Equal(before,JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]));
    }
    /// <summary>同项目下的其他后台资源也不得进入目录或保存白名单。</summary>
    [Fact]
    public async Task Other_admin_in_same_project_never_enters_role_or_resource_catalog()
    {
        using var f=new PrincipalRealmFixture();await Seed(f);
        f.Add("yz_admin_type",("id",44L),("name","同项目另一后台"),("yz_project_id",long.Parse(f.PlatformProject)));
        f.Add("yz_role",("id",14L),("name","同项目另一后台角色"),("yz_admin_type_id",44L),("yz_project_id",long.Parse(f.PlatformProject)),("is_super",0));
        f.Add("config_page",("id",45L),("name","另一后台页面"),("config_table_id",long.Parse(f.Registry.Platform.ConfigTables[0].Id)),("yz_admin_type_id",44L),("yz_project_id",long.Parse(f.PlatformProject)));
        f.Add("config_menu",("id",46L),("name","另一后台菜单"),("kind","DIRECTORY"),("yz_admin_type_id",44L),("yz_project_id",long.Parse(f.PlatformProject)));
        f.Add("config_button",("id",47L),("name","另一后台按钮"),("config_page_id",45L),("yz_project_id",long.Parse(f.PlatformProject)));
        var business=Business(f,await f.Identity());var snapshot=Json(await business.SnapshotAsync("13"));var catalog=snapshot.GetProperty("catalog");
        Assert.DoesNotContain(Json(await business.RolesAsync()).GetProperty("roles").EnumerateArray(),role=>role.GetProperty("id").GetString()=="14");
        Assert.DoesNotContain(catalog.GetProperty("pages").EnumerateArray(),page=>page.GetProperty("id").GetString()=="45");
        Assert.DoesNotContain(catalog.GetProperty("buttons").EnumerateArray(),button=>button.GetProperty("id").GetString()=="47");
        Assert.DoesNotContain(catalog.GetProperty("menus").GetProperty("roots").EnumerateArray(),menu=>menu.GetProperty("id").GetString()=="46");
        await Assert.ThrowsAsync<ArgumentException>(()=>business.SaveAsync(new("13",snapshot.GetProperty("revision").GetString()!,new([],new(){["45"]=["is_query"]},[]))));
        Assert.Empty(f.Provider.Rows.GetValueOrDefault("yz_role_permission")??[]);
    }
    /// <summary>按钮和菜单目录变化也使旧草稿冲突，不能只覆盖页开关。</summary>
    [Theory]
    [InlineData("config_menu")] [InlineData("config_button")]
    public async Task Revision_covers_menu_and_button_catalog_changes(string table)
    {
        using var f=new PrincipalRealmFixture();await Seed(f);var business=Business(f,await f.Identity());
        var revision=Json(await business.SnapshotAsync("13")).GetProperty("revision").GetString()!;
        var row=f.Provider.Rows[table].First(value=>SqlRowStore.Text(value,"yz_project_id")==f.PlatformProject);row["name"]="已变化目录";
        Assert.NotEqual(revision,Json(await business.SnapshotAsync("13")).GetProperty("revision").GetString());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>business.SaveAsync(new("13",revision,new([],new(),[]))));
        Assert.Empty(f.Provider.Rows.GetValueOrDefault("yz_role_permission")??[]);
    }
    /// <summary>普通账号仅持原角色页查询权可进入只读工作台，不能借查询或菜单授权保存。</summary>
    [Fact]
    public async Task Original_role_page_query_permission_allows_snapshot_but_not_save()
    {
        using var f=new PrincipalRealmFixture(super:false);await Seed(f);GrantRolePage(f,"is_query");var business=Business(f,await f.Identity());
        Assert.NotEmpty(Json(await business.RolesAsync()).GetProperty("roles").EnumerateArray());
        var snapshot=Json(await business.SnapshotAsync("13"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SaveAsync(new("13",snapshot.GetProperty("revision").GetString()!,new([],new(),[]))));
    }
    /// <summary>原角色页明确修改或全功能授权可保存；不是平台超级身份才可操作。</summary>
    [Theory]
    [InlineData("is_update")][InlineData("is_all")][InlineData("is_update_only")]
    public async Task Original_role_page_edit_permission_can_save_same_realm_grants(string action)
    {
        using var f=new PrincipalRealmFixture(super:false);await Seed(f);GrantRolePage(f,"is_query",action=="is_update_only"?"is_update":action);var business=Business(f,await f.Identity());
        var snapshot=Json(await business.SnapshotAsync("13"));var page=f.Registry.Platform.ConfigPages[0].Id;
        if(action=="is_update_only")
        {
            f.Row("yz_role_permission",71)["permission_values"]=JsonSerializer.Serialize(new[]{"is_update"});business=Business(f,await f.Identity());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.RolesAsync());
        }
        var result=Json(await business.SaveAsync(new("13",snapshot.GetProperty("revision").GetString()!,new([],new(){[page]=["is_query"]},[]))));
        Assert.Equal("13",result.GetProperty("roleId").GetString());
        AssertOnlyGrantedPage(f.Provider.Rows["yz_role_permission"].Where(row=>SqlRowStore.Text(row,"yz_role_id")=="13"),page);
    }
    /// <summary>业务后台超级角色仅管理自己的真实后台，兼容project列不决定资源归属。</summary>
    [Fact]
    public async Task Business_realm_super_uses_real_target_admin_project_without_platform_super_gate()
    {
        using var f=new PrincipalRealmFixture(business:true,super:true);await Seed(f);f.Row("yz_role",12)["yz_project_id"]=long.Parse(f.PlatformProject);
        var identity=await f.Identity();Assert.False(identity.Actor.IsAdministrator);Assert.True(identity.IsRealmSuper);var business=Business(f,identity);
        var snapshot=Json(await business.SnapshotAsync("12"));
        Assert.All(snapshot.GetProperty("catalog").GetProperty("pages").EnumerateArray(),page=>Assert.Contains(f.Registry.Demo.ConfigPages,definition=>definition.Id==page.GetProperty("id").GetString()));
        await business.SaveAsync(new("12",snapshot.GetProperty("revision").GetString()!,new([],new(){[f.DemoPage]=["is_query"]},[])));
        Assert.Equal(f.DemoProject,Assert.Single(f.Provider.Rows["yz_role_permission"])["yz_project_id"]!.ToString());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SnapshotAsync("13"));
    }
    /// <summary>同后台其他页面的权限不能冒充角色管理权限；跨后台污染ID也不能扩大入口。</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task Non_role_page_or_foreign_published_permissions_never_authorize_workbench(bool foreign)
    {
        using var f=new PrincipalRealmFixture(super:false);await Seed(f);
        var page=foreign?f.DemoPage:f.Registry.Platform.ConfigPages.First(page=>f.Registry.Platform.ConfigTables.Single(table=>table.Id==page.ConfigTableId).TableName!="yz_role").Id;
        var identity=(await f.Identity()) with {Permissions=new HashSet<string>{page+":is_query",page+":is_update",page+":is_all"}};
        var business=Business(f,identity);await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.RolesAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SnapshotAsync("13"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SaveAsync(new("13",new string('a',64),new([],new(),[]))));
    }
    /// <summary>实际配置中存在的同后台角色页若未发布，也不能凭内部污染的permission开放入口。</summary>
    [Fact]
    public async Task Unpublished_role_page_permission_is_not_a_trusted_management_resource()
    {
        using var f=new PrincipalRealmFixture(super:false);await Seed(f);
        var table=f.Registry.Platform.ConfigTables.Single(table=>table.TableName=="yz_role").Id;
        f.Add("config_page",("id",909L),("name","未发布角色页"),("config_table_id",long.Parse(table)),("yz_admin_type_id",long.Parse(f.PlatformAdmin)),("yz_project_id",long.Parse(f.PlatformProject)),("is_edit",1),("is_update",1));
        var identity=(await f.Identity()) with {Permissions=new HashSet<string>{"909:is_query","909:is_update","909:is_all"}};
        var business=Business(f,identity);await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.RolesAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SnapshotAsync("13"));
    }
    /// <summary>原目录已关闭角色页修改时，旧内部权限快照不能把该动作重新打开。</summary>
    [Fact]
    public async Task Current_role_page_action_must_still_be_enabled_for_ordinary_editor()
    {
        using var f=new PrincipalRealmFixture(super:false);await Seed(f);GrantRolePage(f,"is_query","is_update");var identity=await f.Identity();var business=Business(f,identity);
        var snapshot=Json(await business.SnapshotAsync("13"));
        var page=f.Provider.Rows["config_page"].Single(row=>SqlRowStore.Text(row,"id")==SqlRowStore.Text(f.Row("yz_role_permission",71),"config_page_id"));page["is_update"]=0;
        var denied=await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SaveAsync(new("13",snapshot.GetProperty("revision").GetString()!,new([],new(),[]))));
        Assert.Contains("修改权限",denied.Message);
    }
    /// <summary>没有角色页动作权的真实普通账号继续拒绝，不能把恢复原规则变成配置页全面开放。</summary>
    [Fact]
    public async Task Ordinary_without_role_page_permission_remains_denied()
    {
        using var f=new PrincipalRealmFixture(super:false);await Seed(f);var business=Business(f,await f.Identity());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.RolesAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SnapshotAsync("13"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SaveAsync(new("13",new string('a',64),new([],new(),[]))));
    }
    /// <summary>已经认证的内部快照也不能覆盖实际账号后台迁移，目标始终由服务器真实记录验证。</summary>
    [Fact]
    public async Task Principal_admin_change_after_authentication_is_not_accepted_as_workspace_switch()
    {
        using var f=new PrincipalRealmFixture();await Seed(f);var identity=await f.Identity(f.DemoProject);f.Account["yz_admin_type_id"]=long.Parse(f.DemoAdmin);
        var business=Business(f,identity);await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>business.SnapshotAsync("13"));
    }
    /// <summary>原页面依赖真实目标页和表名，长ID不能经数字转换或从菜单路由猜测。</summary>
    [Fact]
    public async Task Snapshot_restores_original_menu_target_and_page_table_fields()
    {
        using var f=new PrincipalRealmFixture();await Seed(f);
        const string root="9007199254740993",child="9007199254740994";
        var roleTable=f.Registry.Platform.ConfigTables.Single(table=>table.TableName=="yz_role");
        var rolePage=f.Registry.Platform.ConfigPages.First(page=>page.ConfigTableId==roleTable.Id&&page.YzAdminTypeId==f.PlatformAdmin);
        f.Add("config_menu",("id",long.Parse(root)),("name","固定测试目录"),("kind","DIRECTORY"),("yz_admin_type_id",long.Parse(f.PlatformAdmin)),("yz_project_id",long.Parse(f.PlatformProject)));
        f.Add("config_menu",("id",long.Parse(child)),("name","固定角色入口"),("kind","GENERATED_PAGE"),("parent_menu_id",long.Parse(root)),("config_page_id",long.Parse(rolePage.Id)),("yz_admin_type_id",long.Parse(f.PlatformAdmin)),("yz_project_id",long.Parse(f.PlatformProject)));
        var snapshot=Json(await Business(f,await f.Identity()).SnapshotAsync("13"));var catalog=snapshot.GetProperty("catalog");
        var menu=catalog.GetProperty("menus").GetProperty("roots").EnumerateArray().Single(item=>item.GetProperty("id").GetString()==root).GetProperty("children")[0];
        Assert.Equal(child,menu.GetProperty("id").GetString());Assert.Equal(rolePage.Id,menu.GetProperty("targetPageId").GetString());
        var page=catalog.GetProperty("pages").EnumerateArray().Single(item=>item.GetProperty("id").GetString()==rolePage.Id);
        Assert.Equal(roleTable.Id,page.GetProperty("tableId").GetString());Assert.Equal(roleTable.TableName,page.GetProperty("tableName").GetString());
        Assert.Equal(snapshot.GetProperty("revision").GetString(),Json(await Business(f,await f.Identity()).SnapshotAsync("13")).GetProperty("revision").GetString());
    }
    /// <summary>原编辑权可保存super角色资源，资源草稿既不改超级属性，也不把目标角色赋给操作者。</summary>
    [Theory]
    [InlineData("is_update")][InlineData("is_all")]
    public async Task Ordinary_editor_can_save_super_role_resources_without_becoming_super(string action)
    {
        using var f=new PrincipalRealmFixture(super:false);await Seed(f);GrantRolePage(f,"is_query",action);f.Row("yz_role",13)["is_super"]=1;
        var identity=await f.Identity();Assert.False(identity.IsRealmSuper);Assert.False(identity.Actor.IsAdministrator);
        var roleBefore=Fingerprint(f.Row("yz_role",13));var accountBefore=Fingerprint(f.Account);var business=Business(f,identity);
        var snapshot=Json(await business.SnapshotAsync("13"));var page=f.Registry.Platform.ConfigPages[0].Id;
        var saved=Json(await business.SaveAsync(new("13",snapshot.GetProperty("revision").GetString()!,new([],new(){[page]=["is_query"]},[]))));
        Assert.Equal("13",saved.GetProperty("roleId").GetString());Assert.True(saved.GetProperty("isSuper").GetBoolean());
        Assert.Equal(roleBefore,Fingerprint(f.Row("yz_role",13)));Assert.Equal(accountBefore,Fingerprint(f.Account));
        AssertOnlyGrantedPage(f.Provider.Rows["yz_role_permission"].Where(row=>SqlRowStore.Text(row,"yz_role_id")=="13"),page);
        var after=await f.Identity();Assert.False(after.IsRealmSuper);Assert.False(after.Actor.IsAdministrator);
    }
    /// <summary>恢复目标super草稿写入不能绕过真实后台、当前修改权、旧版本及动作白名单。</summary>
    [Theory]
    [InlineData("foreign-realm")][InlineData("query-only")][InlineData("old-revision")][InlineData("invalid-action")]
    public async Task Super_role_resource_mutations_keep_original_denials_and_atomicity(string scenario)
    {
        using var f=new PrincipalRealmFixture(super:false);await Seed(f);GrantRolePage(f,"is_query","is_update");f.Row("yz_role",13)["is_super"]=1;
        var business=Business(f,await f.Identity());var snapshot=Json(await business.SnapshotAsync("13"));
        if(scenario=="query-only")f.Row("yz_role_permission",71)["permission_values"]=JsonSerializer.Serialize(new[]{"is_query"});
        if(scenario=="old-revision")f.Row("yz_role",13)["is_scope"]=1;
        var before=Fingerprint(f.Provider.Rows);var page=f.Registry.Platform.ConfigPages[0].Id;
        var request=new RolePermissionSave(scenario=="foreign-realm"?"12":"13",snapshot.GetProperty("revision").GetString()!,new([],new(){[page]=[scenario=="invalid-action"?"is_super":"is_query"]},[]));
        var businessIdentity=await f.Identity();
        Task Save()=>Business(f,businessIdentity).SaveAsync(request);
        if(scenario is "foreign-realm" or "query-only")await Assert.ThrowsAsync<UnauthorizedAccessException>(Save);
        else if(scenario=="old-revision")await Assert.ThrowsAsync<InvalidOperationException>(Save);
        else await Assert.ThrowsAsync<ArgumentException>(Save);
        Assert.Equal(before,Fingerprint(f.Provider.Rows));Assert.Equal("1",SqlRowStore.Text(f.Row("yz_role",13),"is_super"));Assert.False((await f.Identity()).IsRealmSuper);
    }
    /// <summary>只比较完整状态摘要，失败输出不格式化账号或会话原始行。</summary>
    private static string Fingerprint(object value)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    /// <summary>指定页是唯一有效授权，其余首次写出的子页记录都必须是显式空覆盖。</summary>
    internal static Dictionary<string,object?> AssertOnlyGrantedPage(IEnumerable<Dictionary<string,object?>> rows,string page)
    {
        var grants=rows.ToLookup(row=>SqlRowStore.Text(row,"config_page_id"),StringComparer.Ordinal);
        Assert.All(grants.Where(group=>group.Key!=page),group=>Assert.Equal(
            """{"schema":"metarill.yzp-page.v1","actions":[],"childOverride":true}""",
            SqlRowStore.Text(Assert.Single(group),"permission_values")));
        return Assert.Single(grants[page]);
    }

    /// <summary>授权字段是服务器固定角色页，账号仍保普通身份，不把夹具改超级角色绕过入口。</summary>
    private static void GrantRolePage(PrincipalRealmFixture f,params string[] actions)
    {
        var roleTable=f.Registry.Platform.ConfigTables.Single(table=>table.TableName=="yz_role").Id;
        var rolePage=f.Registry.Platform.ConfigPages.First(page=>page.ConfigTableId==roleTable&&page.YzAdminTypeId==f.PlatformAdmin).Id;
        f.Add("yz_role_permission",("id",71L),("yz_role_id",10L),("config_page_id",long.Parse(rolePage)),("permission_values",JsonSerializer.Serialize(actions)),("yz_project_id",long.Parse(f.PlatformProject)));
    }
    /// <summary>目录与授权保留原JSON合同；通过真实种子仓储准备内存数据，不造宽松Business替身。</summary>
    private static async Task Seed(PrincipalRealmFixture f)
    {
        var metadata=new MetadataRepository(f.Store,f.Registry);await metadata.SeedAsync(f.Registry.Platform);await metadata.SeedAsync(f.Registry.Demo);
        f.Add("yz_role",("id",11L),("name","本后台普通角色"),("yz_admin_type_id",long.Parse(f.PlatformAdmin)),("yz_project_id",long.Parse(f.DemoProject)),("is_super",0));
        f.Add("yz_role",("id",12L),("name","另一后台角色"),("yz_admin_type_id",long.Parse(f.DemoAdmin)),("yz_project_id",long.Parse(f.DemoProject)),("is_super",0));
        f.Add("yz_role",("id",13L),("name","同项目同后台角色"),("yz_admin_type_id",long.Parse(f.PlatformAdmin)),("yz_project_id",long.Parse(f.PlatformProject)),("is_super",0));
    }
    /// <summary>使用产品真实权限适配器，不把客户端workspace伪造为身份realm。</summary>
    private static RolePermissionBusiness Business(PrincipalRealmFixture f,AuthenticatedIdentity identity)
    {
        var http=new DefaultHttpContext();http.Items[typeof(AuthenticatedIdentity)]=identity;
        var authorization=new HttpRuntimeAuthorization(new HttpContextAccessor{HttpContext=http},f.Registry);
        var metadata=new MetadataRepository(f.Store,f.Registry);
        var currentResources=new PlatformSecurityCurrentResources(f.Store,metadata);
        var coordinator=new SecurityRealmMutationGuard(f.Store,f.Registry,authorization,new(f.Store,f.Registry,currentResources,new PlatformSecurityCurrentSessionPolicy(f.Store)));
        return new(f.Store,currentResources,authorization,f.Ids,f.Registry,coordinator);
    }
    private static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,JsonDefaults.Options);
}
