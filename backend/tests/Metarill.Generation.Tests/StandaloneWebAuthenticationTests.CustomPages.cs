using System.Globalization;
using System.Text.Json;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed partial class StandaloneWebAuthenticationTests
{
    /// <summary>编译发布的独立包，实际登录后的回显和手写业务权限使用同一发布归属；跨角色不能拼接。</summary>
    [Fact]
    public async Task Custom_pages_in_the_compiled_package_preserve_per_role_checks_and_current_revocation()
    {
        const string page = WebAuthenticationPackageFixture.CustomPageId;
        const string button = WebAuthenticationPackageFixture.CustomButtonId;
        var pageId=long.Parse(page,CultureInfo.InvariantCulture);
        var buttonId=long.Parse(button,CultureInfo.InvariantCulture);
        using var f=new OfflineApplication(package);
        await f.Initialize(Settings());
        var login=await f.Login(Password);
        var role=Assert.Single(f.Provider.Rows["yz_role"]);
        var first=SqlRowStore.Id(role);
        const long second=112345;
        var project=long.Parse(package.Metadata.YzProjectId,CultureInfo.InvariantCulture);
        var admin=long.Parse(package.Metadata.YzAdminTypes[0].Id,CultureInfo.InvariantCulture);
        var super=Assert.IsType<AuthenticatedIdentity>(await f.Resolve(login.Token));
        using (var scope=f.SecurityScope(super))
        {
            var check=scope.ServiceProvider.GetRequiredService<CustomPageAccess>();
            Assert.Equal(new(true,false),check.Check(page,"is_export",button));
            Assert.False(check.Check(page,"is_new").Allowed);
            Assert.False(check.Check(page,"is_all").Allowed);
        }

        role["is_super"]=0;
        role["is_scope"]=1;
        f.Add("yz_role",("id",second),("yz_admin_type_id",admin),("yz_project_id",project),("is_super",0),("is_scope",0));
        f.Provider.Rows["yz_manager"][0]["yz_role_ids"]=JsonSerializer.Serialize(new[]{first.ToString(CultureInfo.InvariantCulture),second.ToString(CultureInfo.InvariantCulture)});
        f.Add("yz_role_permission",("id",1L),("yz_project_id",project),("yz_role_id",first),("config_page_id",pageId),
            ("permission_values","""["is_query","is_update","is_new","is_all"]"""));
        f.Add("yz_role_permission",("id",2L),("yz_project_id",project),("yz_role_id",second),("config_button_id",buttonId),("permission_values","[]"));
        var fragmented=Assert.IsType<AuthenticatedIdentity>(await f.Resolve(login.Token));
        using (var scope=f.SecurityScope(fragmented))
        {
            var check=scope.ServiceProvider.GetRequiredService<CustomPageAccess>();
            Assert.Equal(new(true,true),check.Check(page,"is_update"));
            Assert.False(check.Check(page,"is_update",button).Allowed);
            Assert.False(check.Check(page,"is_update","999").Allowed);
            Assert.Empty(fragmented.Permissions);
            Assert.Empty(fragmented.ButtonIds);
        }

        f.Add("yz_role_permission",("id",3L),("yz_project_id",project),("yz_role_id",first),("config_button_id",buttonId),("permission_values","[]"));
        var granted=Assert.IsType<AuthenticatedIdentity>(await f.Resolve(login.Token));
        using var authorized=f.SecurityScope(granted);
        var authorization=authorized.ServiceProvider.GetRequiredService<IRuntimeAuthorization>();
        var access=authorized.ServiceProvider.GetRequiredService<CustomPageAccess>();
        Assert.Equal(new(true,true),access.Check(page,"is_update",button));
        Assert.True(access.ResolveExactDataManage(page,"is_update","",button).IsRequired);
        Assert.False(access.Check(page,"is_new",button).Allowed);
        Assert.Throws<System.Security.SecurityException>(()=>authorization.RequirePagePermission(page,"update"));

        var nav=package.New("DevelopmentNavigation",package.Metadata,f.Accessor,f.Mode);
        var snapshot=JsonSerializer.SerializeToElement(package.Invoke(nav,"Permissions",authorization));
        Assert.Equal(new[]{"is_query","is_update"},snapshot.GetProperty("pagePermissions").GetProperty(page).EnumerateArray().Select(item=>item.GetString()));
        Assert.Equal(button,Assert.Single(snapshot.GetProperty("buttonPermissions").EnumerateArray()).GetString());

        await f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(new(true,true),await access.RequireCurrentAsync(page,"is_update",f.Session.CurrentTransaction!,button));
            return true;
        });
        var grant=f.Provider.Rows["yz_role_permission"].Single(row=>SqlRowStore.Id(row)==3);
        grant["delete_no"]=DateTime.UtcNow;
        await f.Session.InTransactionAsync(async () =>
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>access.RequireCurrentAsync(page,"is_update",f.Session.CurrentTransaction!,button));
            return true;
        });
        var revoked=Assert.IsType<AuthenticatedIdentity>(await f.Resolve(login.Token));
        var after=JsonSerializer.SerializeToElement(package.Invoke(nav,"Permissions",f.Authorize(revoked)));
        Assert.Empty(after.GetProperty("buttonPermissions").EnumerateArray());
        Assert.DoesNotContain(f.Provider.Commands,sql=>sql.Contains(" FROM `config_",StringComparison.Ordinal));
    }
}
