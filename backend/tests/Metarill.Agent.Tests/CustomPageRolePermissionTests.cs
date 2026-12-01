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
