using System.Globalization;
using System.Text.Json;
using Metarill.Core.Security;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Metarill.Agent.Tests;

public sealed class CustomPageRolePermissionTests
{
    /// <summary>自定义按钮可独立授权。另一后台、双重绑定及历史无归属的按钮都必须拒绝。</summary>
    [Fact]
    public async Task Workbench_locks_and_writes_only_valid_buttons_of_the_principal_backend()
    {
        using var f = new PrincipalRealmFixture();
        var identity = await f.Identity();
        var http = new DefaultHttpContext();
        http.Items[typeof(AuthenticatedIdentity)] = identity;
        var auth = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = http }, f.Registry);
        var resources = new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry));
        var coordinator = new SecurityRealmMutationGuard(f.Store, f.Registry, auth,
            new(f.Store, f.Registry, resources, new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var business = new RolePermissionBusiness(f.Store, resources, auth, f.Ids, f.Registry, coordinator);
        var project = long.Parse(f.PlatformProject, CultureInfo.InvariantCulture);
        var admin = long.Parse(f.PlatformAdmin, CultureInfo.InvariantCulture);
        f.Add("config_page", ("id", 928L), ("config_table_id", 6191080026669056L), ("yz_project_id", project), ("yz_admin_type_id", admin));
        f.Add("config_table", ("id", 6191080026669056L), ("yz_project_id", project), ("table_name", "config_table"));
        f.Add("config_custom_page", ("id", 930L), ("yz_project_id", project), ("yz_admin_type_id", admin),
            ("name", "只有按钮的页面"), ("page_path", "pages/custom/stock"));
        f.Add("config_custom_page", ("id", 931L), ("yz_project_id", project), ("yz_admin_type_id", admin + 1),
            ("name", "另一后台"), ("page_path", "pages/custom/foreign"));
        f.Add("config_custom_page", ("id", 932L), ("yz_project_id", project),
            ("name", "历史无归属"), ("page_path", "pages/custom/legacy"));
        f.Add("config_button", ("id", 940L), ("yz_project_id", project), ("name", "盘点"), ("config_custom_page_id", 930L));
        f.Add("config_button", ("id", 941L), ("yz_project_id", project), ("config_custom_page_id", 931L));
        f.Add("config_button", ("id", 942L), ("yz_project_id", project), ("config_custom_page_id", 932L));
        f.Add("config_button", ("id", 943L), ("yz_project_id", project), ("config_custom_page_id", 930L), ("config_page_id", 928L));
        f.Add("config_button", ("id", 944L), ("yz_project_id", project), ("config_custom_page_id", 930L), ("config_table_id", 6191080026669056L));
        f.Add("config_button", ("id", 945L), ("yz_project_id", project + 1), ("config_custom_page_id", 930L));

        var snapshot = JsonSerializer.SerializeToElement(await business.SnapshotAsync("10"), JsonDefaults.Options);
        var catalog = snapshot.GetProperty("catalog");
        var button = Assert.Single(catalog.GetProperty("buttons").EnumerateArray());
        Assert.Equal("940", button.GetProperty("id").GetString());
        Assert.Equal("930", button.GetProperty("pageId").GetString());
        var custom = Assert.Single(catalog.GetProperty("pages").EnumerateArray(), page => page.GetProperty("id").GetString() == "930");
        Assert.Empty(custom.GetProperty("actions").EnumerateArray());
        var revision = snapshot.GetProperty("revision").GetString()!;
        foreach (var id in new[] { "941", "942", "943", "944", "945" })
            await Assert.ThrowsAsync<ArgumentException>(() => business.SaveAsync(new("10", revision, new([], new(), [id]))));
        var updated = JsonSerializer.SerializeToElement(await business.SaveAsync(new("10", revision, new([], new(), ["940"]))), JsonDefaults.Options);
        Assert.Equal("940", Assert.Single(updated.GetProperty("grants").GetProperty("buttonIds").EnumerateArray()).GetString());
        var grant = Assert.Single(await f.Store.ReadAsync("yz_role_permission"));
        Assert.Equal(940L, SqlRowStore.Id(grant, "config_button_id"));
        Assert.Equal(0L, SqlRowStore.Id(grant, "config_page_id"));
        f.Row("config_button", 940)["name"] = "修改后";
        var conflict = await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(new("10",
            updated.GetProperty("revision").GetString()!, new([], new(), []))));
        Assert.Contains("YZP_CONFLICT", conflict.Message);
    }

    /// <summary>实际锁读、修订比较和授权写入只接受同后台自定义页的已开放动作。</summary>
    [Fact]
    public async Task Workbench_reads_and_writes_only_owned_custom_page_actions()
    {
        using var f = new PrincipalRealmFixture();
        var identity = await f.Identity();
        var http = new DefaultHttpContext();
        http.Items[typeof(AuthenticatedIdentity)] = identity;
        var auth = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = http }, f.Registry);
        var resources = new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry));
        var coordinator = new SecurityRealmMutationGuard(f.Store, f.Registry, auth,
            new(f.Store, f.Registry, resources, new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var business = new RolePermissionBusiness(f.Store, resources, auth, new SnowflakeIdGenerator(684), f.Registry, coordinator);
        var project = long.Parse(f.PlatformProject, CultureInfo.InvariantCulture);
        var admin = long.Parse(f.PlatformAdmin, CultureInfo.InvariantCulture);
        f.Add("config_custom_page", ("id", 930L), ("yz_project_id", project), ("yz_admin_type_id", admin),
            ("name", "实际自定义页"), ("page_path", "pages/custom/stock"), ("is_query", 1), ("is_update", 1));
        f.Add("config_custom_page", ("id", 931L), ("yz_project_id", project), ("yz_admin_type_id", admin + 1),
            ("name", "其他后台页"), ("page_path", "pages/custom/foreign"), ("is_query", 1));
        f.Add("config_custom_page", ("id", 932L), ("yz_project_id", project),
            ("name", "无后台页"), ("page_path", "pages/custom/orphan"), ("is_query", 1));
        var snapshot = JsonSerializer.SerializeToElement(await business.SnapshotAsync("10"), JsonDefaults.Options);
        var page = Assert.Single(snapshot.GetProperty("catalog").GetProperty("pages").EnumerateArray());
        Assert.Equal("CUSTOM_PAGE", page.GetProperty("kind").GetString());
        Assert.Equal("930", page.GetProperty("id").GetString());
        Assert.Equal(new[] { "is_query", "is_update" }, page.GetProperty("actions").EnumerateArray().Select(value => value.GetString()));
        var revision = snapshot.GetProperty("revision").GetString()!;
        var accepted = await business.SaveAsync(new("10", revision, new([], new() { ["930"] = ["is_update"] }, [])));
        var grant = Assert.Single(await f.Store.ReadAsync("yz_role_permission"));
        Assert.Equal(930L, SqlRowStore.Id(grant, "config_page_id"));
        Assert.Equal("[\"is_update\"]", SqlRowStore.Text(grant, "permission_values"));
        revision = JsonSerializer.SerializeToElement(accepted, JsonDefaults.Options).GetProperty("revision").GetString()!;
        foreach (var (id, action) in new[] { ("930", "is_all"), ("930", "is_delete"), ("931", "is_query"), ("932", "is_query") })
            await Assert.ThrowsAsync<ArgumentException>(() => business.SaveAsync(new("10", revision, new([], new() { [id] = [action] }, []))));
        f.Row("config_custom_page", 930)["is_new"] = 1;
        var conflict = await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(new("10", revision, new([], new(), []))));
        Assert.Contains("YZP_CONFLICT", conflict.Message);
        Assert.Equal(930L, SqlRowStore.Id(Assert.Single(await f.Store.ReadAsync("yz_role_permission")), "config_page_id"));
    }
}
