using System.Globalization;
using System.Text.Json;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Metarill.Agent.Tests;

public sealed class CustomPageAccessTests
{
    /// <summary>平台现行配置只能收窄已发布能力，路径漂移和未发布按钮均不可获权。</summary>
    [Fact]
    public async Task Live_page_and_button_changes_restrict_both_login_and_transaction_checks()
    {
        using var f=new PrincipalRealmFixture(super:false);
        var project=long.Parse(f.PlatformProject,CultureInfo.InvariantCulture);
        var admin=long.Parse(f.PlatformAdmin,CultureInfo.InvariantCulture);
        f.Registry.Platform.ConfigCustomPages.Add(new()
        {
            Id="9800",YzProjectId=f.PlatformProject,YzAdminTypeId=f.PlatformAdmin,PagePath="pages/custom/current",IsQuery=1,IsUpdate=1
        });
        f.Registry.Platform.ConfigButtons.Add(JsonSerializer.SerializeToElement(new{id="9801",yzProjectId=f.PlatformProject,configCustomPageId="9800"}));
        f.Add("config_custom_page",("id",9800L),("yz_project_id",project),("yz_admin_type_id",admin),
            ("page_path","pages/custom/current"),("is_query",1),("is_update",1),("is_export",1));
        f.Add("config_button",("id",9801L),("yz_project_id",project),("config_custom_page_id",9800L));
        f.Add("config_button",("id",9802L),("yz_project_id",project),("config_custom_page_id",9800L));
        f.Add("yz_role_permission",("id",9810L),("yz_role_id",10L),("config_page_id",9800L),
            ("permission_values","""["is_query","is_update","is_export"]"""),("yz_project_id",project));
        f.Add("yz_role_permission",("id",9811L),("yz_role_id",10L),("config_button_id",9801L),("permission_values","[]"),("yz_project_id",project));
        f.Add("yz_role_permission",("id",9812L),("yz_role_id",10L),("config_button_id",9802L),("permission_values","[]"),("yz_project_id",project));
        var context=new DefaultHttpContext();
        var auth=new HttpRuntimeAuthorization(new HttpContextAccessor{HttpContext=context},f.Registry);
        var coordinator=new SecurityRealmMutationGuard(f.Store,f.Registry,auth,f.CurrentReader());
        var access=new CustomPageAccess(auth,coordinator);
        var request=await f.Identity();
        context.Items[typeof(AuthenticatedIdentity)]=request;
        Assert.True(access.Check("9800","is_update","9801").Allowed);
        Assert.False(access.Check("9800","is_update","9802").Allowed);
        Assert.False(access.Check("9800","is_export").Allowed);
        Assert.False(access.Check("9800","is_update","").Allowed);

        f.Row("config_custom_page",9800)["page_path"]="pages/custom/changed";
        await f.Session.InTransactionAsync(async () =>
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>access.RequireCurrentAsync("9800","is_update",f.Session.CurrentTransaction!,"9801"));
            return true;
        });
        var current=await f.Identity();
        context.Items[typeof(AuthenticatedIdentity)]=current;
        Assert.False(access.Check("9800","is_query").Allowed);
        var pages=new Dictionary<string,string[]>();
        Assert.Empty(current.AppendCustomPagePermissions(pages,[]));
        Assert.Empty(pages);
    }
}
