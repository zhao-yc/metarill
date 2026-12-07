using System.Globalization;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Security;

public static partial class PrincipalRolePolicy
{
    /// <summary>普通认证与锁后复核共用聚合决策；当前目录只与已发布稳定资源取交集，不从工作区推导身份。</summary>
    internal static PrincipalRoleRealm Evaluate(ISecurityResourceRegistry registry,IReadOnlyDictionary<string,object?> account,
        IReadOnlyDictionary<string,object?> admin,long projectId,IReadOnlyList<Dictionary<string,object?>> roleRows,
        IReadOnlyList<Dictionary<string,object?>> grantRows,SecurityResourceCatalog? currentCatalog=null) =>
        EvaluateCore(registry,account,admin,projectId,roleRows,grantRows,currentCatalog,null);

    /// <summary>自定义目录可额外以平台当前读收窄，标准资源仍保留原固定／锁后目录规则。</summary>
    private static PrincipalRoleRealm EvaluateCore(ISecurityResourceRegistry registry,IReadOnlyDictionary<string,object?> account,
        IReadOnlyDictionary<string,object?> admin,long projectId,IReadOnlyList<Dictionary<string,object?>> roleRows,
        IReadOnlyList<Dictionary<string,object?>> grantRows,SecurityResourceCatalog? currentCatalog,
        IReadOnlyList<SecurityCustomPageResource>? currentCustomPages)
    {
        var adminId=SqlRowStore.Id(admin);
        var adminText=adminId.ToString(CultureInfo.InvariantCulture);var projectText=projectId.ToString(CultureInfo.InvariantCulture);
        var requested=Identifiers(SqlRowStore.Text(account,"yz_role_ids"));
        // 只查同真实后台角色，兼容项目列不能把别的后台超级角色带入当前身份。
        var roles=roleRows
            .Where(row=>row.GetValueOrDefault("delete_no") is null && SqlRowStore.Text(row,"yz_admin_type_id")==adminText && requested.Contains(SqlRowStore.Text(row,"id"))).ToArray();
        var roleIds=roles.Select(row=>SqlRowStore.Text(row,"id")).ToHashSet(StringComparer.Ordinal);
        var super=roles.Any(row=>SqlRowStore.Text(row,"is_super")=="1");
        var platformRealm=registry.IsPlatformRealm(projectText,adminText);
        var platform=super && platformRealm;
        var catalogs=registry.PublishedCatalogs.Where(catalog=>catalog.ProjectId==projectText).ToArray();
        var publishedPages=catalogs.SelectMany(catalog=>catalog.Pages).Where(page=>page.AdminTypeId==adminText && page.ProjectId==projectText).ToDictionary(page=>page.Id,StringComparer.Ordinal);
        var tableIds=currentCatalog is null?null:currentCatalog.Tables.Where(table=>catalogs.SelectMany(catalog=>catalog.Tables).Any(fixedTable=>fixedTable.Id==table.Id&&fixedTable.TableName==table.TableName)).Select(table=>table.Id).ToHashSet(StringComparer.Ordinal);
        var pages=(currentCatalog?.Pages??publishedPages.Values.ToList()).Where(page=>page.AdminTypeId==adminText&&page.ProjectId==projectText&&
            publishedPages.TryGetValue(page.Id,out var fixedPage)&&fixedPage.TableId==page.TableId&&(tableIds is null||tableIds.Contains(page.TableId))).ToDictionary(page=>page.Id,StringComparer.Ordinal);
        var publishedMenus=catalogs.SelectMany(catalog=>catalog.Menus).Where(menu=>menu.AdminTypeId==adminText&&menu.ProjectId==projectText).Select(menu=>menu.Id).ToHashSet(StringComparer.Ordinal);
        var menus=(currentCatalog?.Menus??catalogs.SelectMany(catalog=>catalog.Menus).ToList()).Where(menu=>menu.AdminTypeId==adminText&&menu.ProjectId==projectText&&publishedMenus.Contains(menu.Id)).Select(menu=>menu.Id).ToHashSet(StringComparer.Ordinal);
        var publishedButtons=catalogs.SelectMany(catalog=>catalog.Buttons).ToDictionary(button=>button.Id,StringComparer.Ordinal);
        var buttons=(currentCatalog?.Buttons??publishedButtons.Values.ToList()).Where(button=>publishedButtons.TryGetValue(button.Id,out var fixedButton)&&
            pages.ContainsKey(button.PageId)&&fixedButton.PageId==button.PageId).Select(button=>button.Id).ToHashSet(StringComparer.Ordinal);
        var pageGrantsByRole=new Dictionary<string,Dictionary<string,RolePageGrantValue>>(StringComparer.Ordinal);
        var scopedButtons=new HashSet<string>(StringComparer.Ordinal);var unrestrictedButtons=new HashSet<string>(StringComparer.Ordinal);
        var scopeRoleIds=roles.Where(row=>SqlRowStore.Text(row,"is_scope")=="1").Select(row=>SqlRowStore.Text(row,"id")).ToHashSet(StringComparer.Ordinal);
        var permissions=new HashSet<string>(StringComparer.Ordinal);var grantedMenus=new HashSet<string>(StringComparer.Ordinal);var grantedButtons=new HashSet<string>(StringComparer.Ordinal);
        if (super)
        {
            foreach(var page in pages.Values)foreach(var action in PageActions(page).Intersect(PageActions(publishedPages[page.Id]),StringComparer.Ordinal))permissions.Add(page.Id+":"+action);
            grantedMenus.UnionWith(menus);grantedButtons.UnionWith(buttons);
        }
        // 保留单次授权表读取，不增加逐页面/菜单查询；仅实际同后台角色的已发布资源参与聚合。
        if (roleIds.Count>0)
        foreach(var row in grantRows)
        {
            var roleId=SqlRowStore.Text(row,"yz_role_id");
            if(row.GetValueOrDefault("delete_no") is not null || !roleIds.Contains(roleId))continue;
            var menu=SqlRowStore.Text(row,"config_menu_id");
            var button=SqlRowStore.Text(row,"config_button_id");
            var pageId=SqlRowStore.Text(row,"config_page_id");
            var pageGrant=EmptyId(pageId)?null:RolePageGrantValue.Read(SqlRowStore.Text(row,"permission_values"));
            // 接管规则只允许真实项目下的单一标准页，不能在同一行附送菜单或按钮授权。
            if(pageGrant?.IsImported==true)
            {
                var grantProject=SqlRowStore.Text(row,"yz_project_id");
                if(!RolePageGrantValue.IsScopedPageRow(grantProject,projectText,menu,button))continue;
            }
            if(menus.Contains(menu))grantedMenus.Add(menu);
            if(buttons.Contains(button)){grantedButtons.Add(button);(scopeRoleIds.Contains(roleId)?scopedButtons:unrestrictedButtons).Add(button);}
            if(pageGrant is null||!pages.ContainsKey(pageId))continue;
            if(!pageGrantsByRole.TryGetValue(roleId,out var rolePages))pageGrantsByRole.Add(roleId,rolePages=new(StringComparer.Ordinal));
            rolePages[pageId]=rolePages.TryGetValue(pageId,out var previous)?
                RolePageGrantValue.Merge(previous,pageGrant,unionOrdinary:true):pageGrant;
        }
        var customPages = EvaluateCustomPages(catalogs, currentCatalog?.CustomPages ?? currentCustomPages, projectText, adminText, super, roleIds, scopeRoleIds, grantRows);
        var inherited=ApplyInheritance(pages,publishedPages,catalogs,currentCatalog,permissions,pageGrantsByRole,scopeRoleIds,super);
        var exactPermissions=inherited.Exact;
        // 按钮是独立授权资源；同页普通查询、其它按钮或菜单不能解除该按钮的数据范围。
        var exactButtons=super?new HashSet<string>(StringComparer.Ordinal):scopedButtons.Except(unrestrictedButtons,StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var match=exactPermissions.Count==0&&inherited.FileExact.Count==0&&exactButtons.Count==0&&!customPages.HasScopedAccess?(Field:"",Value:(System.Text.Json.JsonElement?)null):ExactDataManageIdentity.Capture(admin,account,registry.ExactDataManageManagerField(projectText,adminText));
        return new(adminText,projectText,super,platformRealm,platform,roleIds,permissions,grantedMenus,grantedButtons){CustomPages=customPages,ExactDataManagePermissions=exactPermissions,ExactDataManageButtonIds=exactButtons,InheritedAllPermissions=inherited.InheritedAll,FileQueryPermissions=inherited.FileQueries,FileExactDataManagePermissions=inherited.FileExact,ExactDataManageMatchField=match.Field,ExactDataManageMatchValue=match.Value};
    }
}
