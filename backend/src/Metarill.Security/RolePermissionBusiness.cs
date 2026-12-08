using Metarill.Core.Contracts;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Metarill.Core.Security;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Data;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Security;

public sealed record RolePermissionGrants(IReadOnlyList<string> MenuIds,Dictionary<string,string[]> PagePermissions,IReadOnlyList<string> ButtonIds);
public sealed record RolePermissionSave(string RoleId,string Revision,RolePermissionGrants Grants);

/// <summary>独立保存菜单显示、页面动作和按钮授权，不从菜单推导页面写权限。</summary>
public sealed class RolePermissionBusiness(SqlRowStore store,IRolePermissionCatalog resourceCatalog,ISecurityIdentityAccessor authorization,IIdGenerator ids,ISecurityResourceRegistry registry,SecurityRealmMutationGuard coordinator)
{
    // 完整目录适配是必要依赖；缺失不能退回发布快照或把未知存储当作空目录。
    private readonly IRolePermissionCatalog catalogs=resourceCatalog??throw new ArgumentNullException(nameof(resourceCatalog));
    public async Task<object> RolesAsync(CancellationToken token=default)
    {
        var principal=await Principal(token);
        if(!principal.Identity.IsRealmSuper)RequireRoleAction(principal,await Catalog(principal,token),"is_query");
        return new{supported=true,roles=(await store.ReadAsync("yz_role",new Dictionary<string,object?>{{"yz_admin_type_id",long.Parse(principal.AdminTypeId)}},token)).Select(r=>new{id=SqlRowStore.Text(r,"id"),name=SqlRowStore.Text(r,"name"),isSuper=SqlRowStore.Text(r,"is_super")=="1"})};
    }
    public async Task<object> SnapshotAsync(string roleId,CancellationToken token=default)
    {
        var principal=await Principal(token);var role=await Role(roleId,principal,false,token);
        var catalog=await Catalog(principal,token);RequireRoleAction(principal,catalog,"is_query");
        return Snapshot(role,catalog,await Grants(roleId,false,token),principal.ProjectId);
    }
    /// <summary>写入口只需原修改动作；内部生成回执不额外要求查询权，避免提交成功后又返回无权。</summary>
    // 原页面展示字段只从真实目录派生；TableNames不进入既有revision预像。
    private static object Snapshot(Dictionary<string,object?> role,RealmCatalog catalog,IReadOnlyList<Dictionary<string,object?>> rows,string project)
    {
        var roleId=SqlRowStore.Text(role,"id");
        object[] Tree(string? parent)=>catalog.ConfigMenus.Where(m=>string.IsNullOrEmpty(m.ParentMenuId)?parent is null:m.ParentMenuId==parent).OrderBy(m=>m.SortNo).Select(m=>(object)new{m.Id,m.Name,parentId=m.ParentMenuId,kind=m.Kind,targetPageId=m.ConfigPageId??m.ConfigCustomPageId,children=Tree(m.Id)}).ToArray();
        var pageGrants=ReadPageGrants(rows,project).ToDictionary(pair=>pair.Key,pair=>pair.Value.Actions,StringComparer.Ordinal);
        return new{supported=true,mode="RESOURCE",roleId,roleName=SqlRowStore.Text(role,"name"),revision=Revision(role,catalog,rows),isSuper=SqlRowStore.Text(role,"is_super")=="1",issues=Array.Empty<string>(),
            catalog=new{issues=Array.Empty<string>(),menus=new{roots=Tree(null)},pages=catalog.ConfigPages.Select(p=>(object)new{p.Id,p.Name,tableId=p.ConfigTableId,tableName=catalog.TableNames[p.ConfigTableId],actions=PageActions(p,catalog.RecordTables.Contains(p.ConfigTableId))})
                .Concat(catalog.CustomPages.Select(p=>(object)new{p.Id,p.Name,tableId="",tableName=p.PagePath,kind="CUSTOM_PAGE",actions=CustomPagePermissionPolicy.Actions(p)})),
                buttons=catalog.ConfigButtons.Select(b=>new{id=b.GetProperty("id").ToString(),name=b.TryGetProperty("name",out var name)?name.ToString():"",pageId=ButtonOwner(b, "configCustomPageId") ?? ButtonOwner(b, "configPageId") ?? ""})},
            grants=new RolePermissionGrants(rows.Select(r=>SqlRowStore.Text(r,"config_menu_id")).Where(x=>x.Length>0).Distinct().ToArray(),pageGrants,rows.Select(r=>SqlRowStore.Text(r,"config_button_id")).Where(x=>x.Length>0).Distinct().ToArray())};
    }
    /// <summary>聚合锁与版本比较均在实际数据库事务内；先验证整份草稿再写入。</summary>
    public async Task<object> SaveAsync(RolePermissionSave request,CancellationToken token=default)
    {
        authorization.RequireIdentity();
        var save = store.Session.InTransactionAsync(async()=>
        {
            var scope=await coordinator.PrepareRolePermissionsAsync(request.RoleId,token);
            var identity=scope.Identity;var actor=identity.Actor;
            var principal=new PrincipalScope(actor,identity,identity.PrincipalAdminTypeId,identity.PrincipalProjectId);
            var role=scope.Role;
            // 必须取回同一适配在本事务锁读的原始目录；revision继续消费完整JSON，不能用瘦投影重算。
            var transaction = store.Session.CurrentTransaction ?? throw new InvalidOperationException("角色工作台事务已结束。");
            var loaded = await catalogs.ReadForSaveAsync(store.Session, transaction, scope.Catalog, token)
                ?? throw new InvalidOperationException("角色工作台缺少本事务完整目录。");
            var catalog = RealmResources(loaded, principal);
            // 原工作台可编辑super角色的资源草稿；这里只写授权行，不改角色超级属性或操作者角色。
            var existing=await Grants(request.RoleId,true,token);
            if(request.Revision!=Revision(role,catalog,existing))throw Changed();
            if(request.Grants.MenuIds.Count+request.Grants.ButtonIds.Count+request.Grants.PagePermissions.Count>5000)throw new ArgumentException("授权资源数量过多。");
            foreach(var menu in request.Grants.MenuIds)if(!catalog.ConfigMenus.Any(m=>m.Id==menu&&!string.IsNullOrEmpty(m.ParentMenuId)))throw new ArgumentException("菜单授权包含不存在或不可授权的节点。");
            foreach(var(page,actions)in request.Grants.PagePermissions)
            {
                var definition=catalog.ConfigPages.SingleOrDefault(p=>p.Id==page);
                var enabled=definition is not null ? PageActions(definition,catalog.RecordTables.Contains(definition.ConfigTableId)) :
                    CustomPagePermissionPolicy.Actions(catalog.CustomPages.SingleOrDefault(p=>p.Id==page)??throw new ArgumentException("页面授权包含无效页面。"));
                if(actions.Any(a=>!enabled.Contains(a)))throw new ArgumentException("页面授权包含未开放动作。");
            }
            foreach(var button in request.Grants.ButtonIds)if(!catalog.ConfigButtons.Any(b=>b.GetProperty("id").ToString()==button))throw new ArgumentException("按钮授权包含无效按钮。");
            // 沿用 V8 首存规则。曾清空授权的旧角色有历史行，仍沿用原有继承语义。
            var firstSave=catalog.ChildPages.Count>0&&existing.Count==0&&
                !await store.HasRolePermissionHistoryForUpdateAsync(SqlRowStore.Id(role),token);
            // 每条旧授权都必须先撤销。任何未确认的写入都会使整份草稿回滚，防止旧权限继续生效。
            foreach (var old in existing)
            {
                var affected = await store.UpdateAsync("yz_role_permission", SqlRowStore.Id(old),
                    new Dictionary<string,object?> { ["delete_no"] = BusinessCalendar.Now }, token);
                if (affected != 1) throw Changed();
            }
            async Task Add(string field,string resource,string value)
            {
                await store.InsertAsync("yz_role_permission",new Dictionary<string,object?>{{"id",ids.NextId()},{"yz_role_id",long.Parse(request.RoleId)},{field,long.Parse(resource)},{"permission_values",value},{"yz_project_id",long.Parse(principal.ProjectId)},{"insert_time",BusinessCalendar.Now},{"insert_manager_id",actor.AccountId}},token);
            }
            var previousPages=ReadPageGrants(existing,principal.ProjectId);
            var pageIds=request.Grants.PagePermissions.Keys.Union(previousPages.Where(pair=>pair.Value.ChildOverride).Select(pair=>pair.Key),StringComparer.Ordinal);
            if(firstSave)pageIds=pageIds.Union(catalog.ChildPages,StringComparer.Ordinal);
            foreach(var menu in request.Grants.MenuIds.Distinct())await Add("config_menu_id",menu,"[]");
            foreach(var page in pageIds.Order(StringComparer.Ordinal))
            {
                var actions=(request.Grants.PagePermissions.GetValueOrDefault(page)??[]).Distinct().Order(StringComparer.Ordinal).ToArray();
                var previous=previousPages.GetValueOrDefault(page);
                // 首存将未勾选的子页记为显式空授权；后续保存和接管回读沿用已登记的子页覆盖。
                var childOverride=firstSave&&catalog.ChildPages.Contains(page);
                if(actions.Length==0&&!childOverride&&previous?.ChildOverride!=true)continue;
                var grant=previous?.WithActions(actions)??new RolePageGrantValue(actions,ChildOverride:childOverride);
                await Add("config_page_id",page,grant.Encode());
            }
            foreach(var button in request.Grants.ButtonIds.Distinct())await Add("config_button_id",button,"[]");
            return Snapshot(role,catalog,await Grants(request.RoleId,true,token),principal.ProjectId);
        },token);
        try
        {
            return await save;
        }
        catch (RecordWriteRejectedException error) when (error.Operation == RecordMutationOperation.Create &&
            !token.IsCancellationRequested && DatabaseSession.WasRolledBackBeforeCommit(error))
        {
            // 确认整份草稿已回滚后才返回原版提示，此时可沿用原授权版本重试。
            throw new BusinessRuleException("独立授权保存失败");
        }
    }
    /// <summary>沿用现有冲突回执，保留工作台草稿及重新读取操作。</summary>
    private static InvalidOperationException Changed() => new("YZP_CONFLICT：角色授权或资源目录已变化，请重新读取。");

    /// <summary>请求只定位真实角色；后台和项目从角色及实际后台记录推导，不采用兼容project列。</summary>
    private async Task<Dictionary<string,object?>> Role(string id,PrincipalScope principal,bool locked,CancellationToken token)
    {
        if(!long.TryParse(id,out var roleId)||roleId<=0)throw new ArgumentException("角色标识无效。");
        var filters=new Dictionary<string,object?>{{"id",roleId}};
        var role=(locked?await store.ReadForUpdateAsync("yz_role",filters,token):await store.ReadAsync("yz_role",filters,token)).SingleOrDefault();
        if(role is null||SqlRowStore.Text(role,"yz_admin_type_id")!=principal.AdminTypeId)throw new UnauthorizedAccessException("角色不属于当前身份后台。");
        var admin=(await store.ReadAsync("yz_admin_type",new Dictionary<string,object?>{{"id",long.Parse(SqlRowStore.Text(role,"yz_admin_type_id"))}},token)).SingleOrDefault();
        if(admin is null||SqlRowStore.Text(admin,"yz_project_id")!=principal.ProjectId)throw new UnauthorizedAccessException("角色所属后台已变化，请重新登录。");
        return role;
    }
    private Task<List<Dictionary<string,object?>>> Grants(string role,bool locked,CancellationToken token)
    {
        var filters=new Dictionary<string,object?>{{"yz_role_id",long.Parse(role)}};
        return locked?store.ReadForUpdateAsync("yz_role_permission",filters,token):store.ReadAsync("yz_role_permission",filters,token);
    }
    private sealed record PrincipalScope(RuntimeActor Actor,AuthenticatedIdentity Identity,string AdminTypeId,string ProjectId);
    private sealed record RealmCatalog(IReadOnlyList<MenuMetadata> ConfigMenus,IReadOnlyList<PageMetadata> ConfigPages,IReadOnlyList<JsonElement> ConfigButtons,IReadOnlySet<string> RoleTableIds,IReadOnlyDictionary<string,string> TableNames)
    {
        public IReadOnlySet<string> RecordTables { get; init; } = new HashSet<string>(StringComparer.Ordinal);
        public IReadOnlySet<string> ChildPages { get; init; } = new HashSet<string>(StringComparer.Ordinal);
        public IReadOnlyList<CustomPageMetadata> CustomPages { get; init; } = [];
    }

    /// <summary>真实账号、后台、项目逐项核对；工作区选择不会切换身份或给跨后台角色授权。</summary>
    private async Task<PrincipalScope> Principal(CancellationToken token)
    {
        var identity=authorization.RequireIdentity();var actor=identity.Actor;
        if(actor.AccountId<=0||!long.TryParse(identity.PrincipalAdminTypeId,out var adminId)||adminId<=0||
            !long.TryParse(identity.PrincipalProjectId,out var projectId)||projectId<=0||actor.AdminTypeId!=identity.PrincipalAdminTypeId)
            throw new UnauthorizedAccessException("当前身份后台无效。");
        var account=(await store.ReadAsync("yz_manager",new Dictionary<string,object?>{{"id",actor.AccountId}},token)).SingleOrDefault();
        if(account is null||!AuthenticationService.AccountActive(account)||SqlRowStore.Text(account,"yz_admin_type_id")!=identity.PrincipalAdminTypeId)
            throw new UnauthorizedAccessException("当前身份后台已变化，请重新登录。");
        var admin=(await store.ReadAsync("yz_admin_type",new Dictionary<string,object?>{{"id",adminId}},token)).SingleOrDefault();
        if(admin is null||SqlRowStore.Text(admin,"yz_project_id")!=identity.PrincipalProjectId||
            (await store.ReadAsync("yz_project",new Dictionary<string,object?>{{"id",projectId}},token)).Count!=1)
            throw new UnauthorizedAccessException("当前身份后台或项目不存在。");
        return new(actor,identity,SqlRowStore.Text(admin,"id"),SqlRowStore.Text(admin,"yz_project_id"));
    }

    /// <summary>沿用原V8同后台super或角色页动作权；其它页面、未发布页和跨后台脏权限均不能替代。</summary>
    private void RequireRoleAction(PrincipalScope principal,RealmCatalog catalog,string action)
    {
        if(action is not ("is_query" or "is_update"))throw new InvalidOperationException("角色工作台动作无效。");
        if(principal.Identity.IsRealmSuper)return;
        var published=registry.PublishedCatalogs.Where(model=>model.ProjectId==principal.ProjectId).ToArray();
        foreach(var page in catalog.ConfigPages.Where(page=>catalog.RoleTableIds.Contains(page.ConfigTableId)&&PageActions(page).Contains(action)))
        {
            var fixedPage=published.SelectMany(model=>model.Pages).SingleOrDefault(candidate=>candidate.Id==page.Id&&candidate.TableId==page.ConfigTableId&&candidate.AdminTypeId==principal.AdminTypeId&&candidate.ProjectId==principal.ProjectId);
            if(fixedPage is null||!published.SelectMany(model=>model.Tables).Any(table=>table.Id==fixedPage.TableId&&table.TableName=="yz_role"))continue;
            if(principal.Identity.Permissions.Contains(page.Id+":"+action)||principal.Identity.Permissions.Contains(page.Id+":is_all"))return;
        }
        throw new UnauthorizedAccessException(action=="is_query"?"缺少当前后台角色配置页的查询权限。":"缺少当前后台角色配置页的修改权限。");
    }

    /// <summary>先读身份项目，再筛真实同后台资源；同项目的其他后台也不能混进授权目录。</summary>
    private async Task<RealmCatalog> Catalog(PrincipalScope principal,CancellationToken token)
    {
        var catalog=await catalogs.ReadAsync(store.Session,principal.ProjectId,token)??throw new InvalidOperationException("角色工作台完整目录不可用。");
        return RealmResources(catalog,principal);
    }
    /// <summary>普通快照与锁后保存使用同一目录归属筛选，revision解释保持一致。</summary>
    private static RealmCatalog RealmResources(MetadataCatalog catalog,PrincipalScope principal)
    {
        var pages=catalog.ConfigPages.Where(page=>page.YzAdminTypeId==principal.AdminTypeId&&page.YzProjectId==principal.ProjectId).ToArray();
        var pageIds=pages.Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        var standardPages=pages.Where(page=>page.Extra.GetValueOrDefault("type").ToString() is not ("1" or "2"))
            .Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        var childPages=PagePermissionInheritance.Compile(catalog)
            .Where(link=>link.Kind==PagePermissionInheritanceKind.Child&&pageIds.Contains(link.SourcePageId)&&standardPages.Contains(link.TargetPageId))
            .Select(link=>link.TargetPageId).ToHashSet(StringComparer.Ordinal);
        var customResources=SecurityCustomPageResource.Project(catalog,principal.AdminTypeId);
        var customIds=customResources.Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        var customButtonIds=customResources.SelectMany(page=>page.ButtonIds).ToHashSet(StringComparer.Ordinal);
        var buttons=catalog.ConfigButtons.Where(button=>button.ValueKind==JsonValueKind.Object&&ButtonOwner(button,"id") is not null)
            .Where(button=>SecurityCustomPageResource.HasCustomOwner(button)
                ? customButtonIds.Contains(SecurityCustomPageResource.Text(button,"id"))
                : pageIds.Contains(SecurityCustomPageResource.Text(button,"configPageId"))).ToArray();
        return new(catalog.ConfigMenus.Where(menu=>menu.YzAdminTypeId==principal.AdminTypeId&&menu.YzProjectId==principal.ProjectId).ToArray(),pages,
            buttons,
            catalog.ConfigTables.Where(table=>table.TableName=="yz_role").Select(table=>table.Id).ToHashSet(StringComparer.Ordinal),
            catalog.ConfigTables.ToDictionary(table=>table.Id,table=>table.TableName,StringComparer.Ordinal))
            {
                RecordTables=catalog.ConfigTables.Where(PageExcelPolicy.SupportsRecordTransfer).Select(table=>table.Id).ToHashSet(StringComparer.Ordinal),
                ChildPages=childPages,
                CustomPages=catalog.ConfigCustomPages.Where(page=>customIds.Contains(page.Id)).ToArray()
            };
    }

    /// <summary>正整数关联才可作为工作台资源标识。无关联的历史按钮仍由各原入口独立处理。</summary>
    private static string? ButtonOwner(JsonElement button, string key) =>
        button.TryGetProperty(key, out var value) &&
        long.TryParse(value.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0
            ? value.ToString() : null;

    /// <summary>角色语义、同后台目录及全部源授权共同组成版本；摘要不输出目录原文或SQL。</summary>
    private static string Revision(Dictionary<string,object?> role,RealmCatalog catalog,IEnumerable<Dictionary<string,object?>> rows)
    {
        // 未开放自定义页动作的项目沿用旧目录预像和原属性顺序。
        var catalogContent = new Dictionary<string, object>
        {
            ["roleTableIds"] = catalog.RoleTableIds.Order(StringComparer.Ordinal),
            ["menus"] = catalog.ConfigMenus.OrderBy(menu=>menu.Id,StringComparer.Ordinal),
            ["pages"] = catalog.ConfigPages.OrderBy(page=>page.Id,StringComparer.Ordinal),
            ["buttons"] = catalog.ConfigButtons.OrderBy(button=>button.GetProperty("id").ToString(),StringComparer.Ordinal)
        };
        if (catalog.CustomPages.Count > 0) catalogContent["customPages"] = catalog.CustomPages.OrderBy(page=>page.Id,StringComparer.Ordinal);
        if (catalog.ChildPages.Count > 0) catalogContent["childPages"] = catalog.ChildPages.Order(StringComparer.Ordinal);
        // 页面开关可保持不变，但表改成视图或功能表后，复制和导入会从草稿目录移除。
        // 只记录被表类型禁用的页面，保留原有普通记录页的 revision。
        var blockedTransfers = catalog.ConfigPages
            .Where(page => !catalog.RecordTables.Contains(page.ConfigTableId) && (page.IsCopy == 1 || PageExcelPolicy.CanImport(page)))
            .Select(page => page.Id).Order(StringComparer.Ordinal).ToArray();
        if (blockedTransfers.Length > 0) catalogContent["blockedTransfers"] = blockedTransfers;
        var source=new
        {
            role=new{id=SqlRowStore.Text(role,"id"),adminTypeId=SqlRowStore.Text(role,"yz_admin_type_id"),isSuper=SqlRowStore.Text(role,"is_super"),isScope=SqlRowStore.Text(role,"is_scope")},
            catalog=catalogContent,
            rows=rows.OrderBy(row=>SqlRowStore.Id(row)).Select(row=>row.OrderBy(field=>field.Key,StringComparer.Ordinal).ToDictionary(field=>field.Key,field=>field.Value,StringComparer.Ordinal))
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(source,RolePermissionRevisionJson.Options)))).ToLowerInvariant();
    }
    /// <summary>回显仍是原动作数组，覆盖和旧来源留在服务器端，不能由请求伪造。</summary>
    private static Dictionary<string,RolePageGrantValue> ReadPageGrants(IEnumerable<Dictionary<string,object?>> rows,string project)
    {
        var result=new Dictionary<string,RolePageGrantValue>(StringComparer.Ordinal);
        foreach(var row in rows)
        {
            var page=SqlRowStore.Text(row,"config_page_id");
            if(page.Length==0)continue;
            var grant=RolePageGrantValue.Read(SqlRowStore.Text(row,"permission_values"));
            if(grant.IsImported&&!RolePageGrantValue.IsScopedPageRow(SqlRowStore.Text(row,"yz_project_id"),project,
                SqlRowStore.Text(row,"config_menu_id"),SqlRowStore.Text(row,"config_button_id")))continue;
            result[page]=result.TryGetValue(page,out var previous)?RolePageGrantValue.Merge(previous,grant,unionOrdinary:false):grant;
        }
        return result;
    }
    private static string[] PageActions(PageMetadata page,bool recordTable=false)
    {
        var result=new List<string>{"is_query","is_all"};if(page.IsNew==1)result.Add("is_new");if(Metarill.Core.Metadata.PageUpdatePolicy.CanUpdate(page))result.Add("is_update");if(page.IsDelete==1)result.Add("is_delete");
        if(PageExcelPolicy.CanExport(page))result.Add("is_export");
        if(recordTable&&page.IsCopy==1)result.Add("is_copy");
        if(recordTable&&PageExcelPolicy.CanImport(page))result.Add("is_import");
        return result.ToArray();
    }
}
