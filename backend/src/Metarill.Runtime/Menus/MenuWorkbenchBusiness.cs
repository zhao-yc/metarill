using Metarill.Core.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Menus;

public sealed class MenuSaveRequest
{
    public string ProjectId {get;set;}="";
    public string AdminTypeId {get;set;}="";
    public string Revision {get;set;}="";
    public string Id {get;set;}="";
    public string Kind {get;set;}="DIRECTORY";
    public string? ParentId {get;set;}
    public string Name {get;set;}="";
    public string? Icon {get;set;}
    public int SortNo {get;set;}
    public bool Hidden {get;set;}
    public string? TargetPageId {get;set;}
    public bool ShowCount {get;set;}
    public string? VisibleScheme {get;set;}
}
/// <summary>菜单业务协调页面归属、树校验、版本冲突和同库事务，不属于表级 CRUD。</summary>
public sealed partial class MenuWorkbenchBusiness(SqlRowStore store,MetadataRepository metadata,HttpRuntimeAuthorization authorization,IIdGenerator ids)
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,SemaphoreSlim> Gates=new();
    public async Task<object> SnapshotAsync(string projectId,string? adminTypeId,CancellationToken cancellationToken=default)
    {
        authorization.RequireAdministrator();
        var catalog=await metadata.LoadProjectAsync(projectId,cancellationToken);
        var admin=string.IsNullOrEmpty(adminTypeId)?catalog.YzAdminTypes.FirstOrDefault()?.Id??"":adminTypeId;
        if(!catalog.YzAdminTypes.Any(a=>a.Id==admin))throw new InvalidOperationException("后台类型不存在。");
        Validate(catalog);
        var menus=catalog.ConfigMenus.Where(m=>m.YzAdminTypeId==admin).ToArray();
        object[] Build(string? parent,string? root)=>(menus.Where(m=>string.IsNullOrEmpty(m.ParentMenuId)?parent is null:m.ParentMenuId==parent).OrderBy(m=>m.SortNo).ThenBy(m=>m.Id,StringComparer.Ordinal).Select(m=>(object)new
        {m.Id,parentId=m.ParentMenuId,firstMenuId=root??m.Id,m.Kind,m.Name,m.SortNo,icon=m.IconName,hidden=m.IsHidden==1,targetPageId=m.ConfigPageId??m.ConfigCustomPageId??"",showCount=m.IsShowCount==1&&SupportsCount(catalog,m),m.VisibleScheme,children=Build(m.Id,root??m.Id)})).ToArray();
        // 历史子页入口继续回显，前端已有的占用过滤只允许其原菜单保留该目标。
        var boundPages = menus.Where(menu => menu.Kind == "GENERATED_PAGE").Select(menu => menu.ConfigPageId).ToHashSet();
        var targets = catalog.ConfigPages.Where(page => page.YzAdminTypeId == admin &&
                (boundPages.Contains(page.Id) || CanOpenAsIndependentMenu(page)))
            .Select(page => GeneratedTarget(catalog, page))
            .Concat(catalog.ConfigCustomPages.Where(page=>page.YzAdminTypeId==admin)
                .Select(page=>(object)new{id=page.Id,kind="CUSTOM_PAGE",name=page.Name,route=CustomRoute(page),showCountSupported=false}));
        return new {projectId,adminTypeId=admin,adminTypes=catalog.YzAdminTypes,revision=Revision(catalog),isV8=true,canWrite=true,capabilities=new{first=new{create=true,update=true,delete=true},second=new{create=true,update=true,delete=true}},tree=Build(null,null),targets};
    }
    public Task<object> SaveAsync(MenuSaveRequest request,bool deleting=false,CancellationToken cancellationToken=default)
    {
        var actor = authorization.RequireAdministrator();
        return WithMenuProjectGateAsync(request.ProjectId, async () =>
        {
            await store.Session.InTransactionAsync(async () =>
            {
                await LockMenuProjectAsync(long.Parse(request.ProjectId), cancellationToken);
                var catalog = await metadata.LoadProjectAsync(request.ProjectId, cancellationToken);
                if (request.Revision != Revision(catalog)) throw new InvalidOperationException("YZP_CONFLICT：菜单已变化，请刷新后重试。");
                var current = string.IsNullOrEmpty(request.Id) ? null : catalog.ConfigMenus.SingleOrDefault(m => m.Id == request.Id)
                    ?? throw new InvalidOperationException("菜单不存在。");
                if (current is not null && current.YzAdminTypeId != request.AdminTypeId)
                    throw new InvalidOperationException("不能跨后台修改菜单。");
                if (deleting)
                {
                    await DeleteMenuNodeAsync(catalog, current, actor, mcp: false, cancellationToken);
                    return true;
                }
                if (request.Kind == "FIRST_MENU" && !string.IsNullOrWhiteSpace(request.ParentId))
                    throw new InvalidOperationException("一级分组不能改成页面或移动到其他节点下。");
                var kind = request.Kind == "FIRST_MENU" ? "DIRECTORY" : request.Kind;
                var node = new MenuMetadata
                {
                    Id = current?.Id ?? ids.NextId().ToString(), YzProjectId = request.ProjectId, YzAdminTypeId = request.AdminTypeId,
                    Name = request.Name, ParentMenuId = request.Kind == "FIRST_MENU" ? null : request.ParentId, Kind = kind,
                    ConfigPageId = kind == "GENERATED_PAGE" ? request.TargetPageId : null,
                    ConfigCustomPageId = kind == "CUSTOM_PAGE" ? request.TargetPageId : null,
                    SortNo = request.SortNo, IconName = request.Icon, IsHidden = request.Hidden ? 1 : 0,
                    IsShowCount = request.ShowCount ? 1 : 0, VisibleScheme = request.VisibleScheme
                };
                await SaveMenuNodeAsync(catalog, current, node, actor, changedOnly: false, cancellationToken);
                return true;
            }, cancellationToken);
            return await SnapshotAsync(request.ProjectId, request.AdminTypeId, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>同一进程内排队。同项目跨进程写入在事务内锁定真实项目行。</summary>
    private static async Task<T> WithMenuProjectGateAsync<T>(string projectId, Func<Task<T>> action, CancellationToken token)
    {
        var gate = Gates.GetOrAdd(projectId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try { return await action(); }
        finally { gate.Release(); }
    }

    private async Task LockMenuProjectAsync(long project, CancellationToken token)
    {
        var rows = await store.ReadProjectedForUpdateAsync("yz_project", ["id"], new Dictionary<string, object?> { ["id"] = project }, token);
        if (rows.Count != 1) throw MappedMenuUnavailable();
    }

    /// <summary>两个入口执行同一树约束，已有后代必须显式处理。</summary>
    private async Task DeleteMenuNodeAsync(MetadataCatalog catalog, MenuMetadata? current, RuntimeActor actor, bool mcp, CancellationToken token)
    {
        if (current is null) throw MenuRule("菜单不存在。", mcp);
        if (catalog.ConfigMenus.Any(node => node.ParentMenuId == current.Id)) throw MenuRule("请先处理子菜单。", mcp);
        await RequireUnreferencedAsync(current, mcp, token);
        var count = await store.UpdateAsync("config_menu", long.Parse(current.Id),
            new Dictionary<string, object?> { ["delete_no"] = BusinessCalendar.Now, ["update_manager_id"] = actor.AccountId }, token);
        if (count != 1) throw MenuRule("菜单未删除，请重新读取。", mcp);
    }

    /// <summary>统一树校验和物理写入。原 MCP 补丁仅写实际变化的列，并继续沿用原菜单 ID。</summary>
    private async Task SaveMenuNodeAsync(MetadataCatalog catalog, MenuMetadata? current, MenuMetadata node,
        RuntimeActor actor, bool changedOnly, CancellationToken token)
    {
        if (!changedOnly || current is null || current.Name != node.Name)
        {
            if (string.IsNullOrWhiteSpace(node.Name) || node.Name.Length > 50) throw MenuRule("菜单名称需要1到50个字符。", changedOnly);
            node.Name = node.Name.Trim();
        }
        if (node.Kind is not ("DIRECTORY" or "GENERATED_PAGE" or "CUSTOM_PAGE")) throw MenuRule("菜单类型无效。", changedOnly);
        // 项目锁内只检查新绑定。历史同页入口仍可编辑、移动或解除绑定，保留原菜单授权。
        if ((!string.IsNullOrEmpty(node.ConfigPageId) && node.ConfigPageId != current?.ConfigPageId
                && catalog.ConfigMenus.Any(menu => menu.ConfigPageId == node.ConfigPageId))
            || (!string.IsNullOrEmpty(node.ConfigCustomPageId) && node.ConfigCustomPageId != current?.ConfigCustomPageId
                && catalog.ConfigMenus.Any(menu => menu.ConfigCustomPageId == node.ConfigCustomPageId)))
            throw MenuRule("该页面已有菜单入口，请编辑现有菜单", changedOnly);
        if (node.ConfigPageId is { } pageId && pageId != current?.ConfigPageId &&
            catalog.ConfigPages.FirstOrDefault(page => page.Id == pageId && page.YzAdminTypeId == node.YzAdminTypeId) is { } target &&
            !CanOpenAsIndependentMenu(target))
            throw MenuRule("子表页面不能创建独立菜单入口。", changedOnly);
        // 历史标志仅在有效目标时进入快照。新入口、改绑或新开启角标须有实际计数端点。
        if (node.IsShowCount == 1 && (current is not { IsShowCount: 1 } || current.ConfigPageId != node.ConfigPageId || current.Kind != node.Kind)
            && !SupportsCount(catalog, node))
            throw MenuRule("该页面不支持菜单角标。", changedOnly);
        catalog.ConfigMenus.RemoveAll(menu => menu.Id == node.Id);
        catalog.ConfigMenus.Add(node);
        try
        {
            Validate(catalog);
            RequireValidMenuGroup(catalog, current, node);
        }
        catch (InvalidOperationException error) when (changedOnly) { throw new BusinessRuleException(error.Message); }
        var bindingChanged = current is null || current.Kind != node.Kind ||
            current.ConfigPageId != node.ConfigPageId || current.ConfigCustomPageId != node.ConfigCustomPageId;
        // 只有新建和改绑才写入新路由。同一目标的改名、排序和移动继续保留原入口参数。
        node.NavigateUrl = bindingChanged ? node.Kind switch
        {
            "GENERATED_PAGE" => Route(catalog, catalog.ConfigPages.Single(page => page.Id == node.ConfigPageId)),
            "CUSTOM_PAGE" => CustomRoute(catalog.ConfigCustomPages.Single(page => page.Id == node.ConfigCustomPageId)),
            _ => null
        } : current!.NavigateUrl;
        var values = MenuValues(node);
        if (bindingChanged) values["navigate_url"] = node.NavigateUrl;
        if (current is not null)
        {
            var previous = MenuValues(current);
            if (bindingChanged) previous["navigate_url"] = current.NavigateUrl;
            var changes = values.Where(pair => !Equals(pair.Value, previous[pair.Key])).ToDictionary();
            if (changes.Count == 0) return;
            // 只有实际入口目标变化才复核授权，移动、改名和排序仍保留原菜单 ID 与授权关系。
            if (bindingChanged)
                await RequireUnreferencedAsync(current, changedOnly, token);
            if (changedOnly) values = changes;
        }
        values["update_time"] = BusinessCalendar.Now;
        values["update_manager_id"] = actor.AccountId;
        if (current is null)
        {
            values["insert_time"] = BusinessCalendar.Now;
            values["insert_manager_id"] = actor.AccountId;
            await store.InsertAsync("config_menu", values, token);
        }
        else if (await store.UpdateAsync("config_menu", long.Parse(node.Id), values, token) != 1)
            throw MenuRule("菜单未更新，请重新读取。", changedOnly);
    }

    /// <summary>在已校验的单表树中保留原一级分组身份及子目录的跨组限制。</summary>
    private static void RequireValidMenuGroup(MetadataCatalog catalog, MenuMetadata? previous, MenuMetadata node)
    {
        var isRoot = string.IsNullOrEmpty(node.ParentMenuId);
        const string needsParent = "请选择有效的上级分组或目录。";
        if (previous is null)
        {
            if (isRoot && node.Kind != "DIRECTORY") throw new InvalidOperationException(needsParent);
            return;
        }
        if (string.IsNullOrEmpty(previous.ParentMenuId))
        {
            // 历史根节点可继续编辑原类型，一级分组禁止改成导航页或移到其它节点下。
            if (!isRoot || (node.Kind != "DIRECTORY" && node.Kind != previous.Kind))
                throw new InvalidOperationException("一级分组不能改成页面或移动到其他节点下。");
            return;
        }
        if (isRoot) throw new InvalidOperationException(needsParent);
        if (node.ParentMenuId == previous.ParentMenuId || !catalog.ConfigMenus.Any(child => child.ParentMenuId == node.Id)) return;

        var scope = catalog.ConfigMenus.ToDictionary(menu => menu.Id, StringComparer.Ordinal);
        if (scope.TryGetValue(previous.ParentMenuId, out var oldParent) && Root(oldParent, scope).Id != Root(node, scope).Id)
            throw new InvalidOperationException("含子菜单的目录不能跨分组移动，请先迁移子菜单。");
    }

    /// <summary>在项目事务内保护已保存的一级目录配置和有效导航授权。</summary>
    private async Task RequireUnreferencedAsync(MenuMetadata menu, bool mcp, CancellationToken token)
    {
        var id = ParseMenuId(menu.Id);
        if (menu.Kind == "DIRECTORY" && string.IsNullOrEmpty(menu.ParentMenuId))
        {
            // 页面可以先保存一级菜单、稍后才创建导航子项，单查菜单树会漏掉这种引用。
            var pages = await store.ReadProjectedForUpdateAsync("config_custom_page", ["id"],
                new Dictionary<string, object?> { ["config_first_menu_id"] = id, ["yz_project_id"] = ParseMenuId(menu.YzProjectId) }, token);
            if (pages.Count != 0) throw MenuRule("仍有自定义页面引用此一级菜单，请先调整页面的一级菜单配置。", mcp);
        }
        var references = await store.ReadProjectedForUpdateAsync("yz_role_permission", ["id"],
            new Dictionary<string, object?> { ["config_menu_id"] = id }, token);
        if (references.Count != 0) throw MenuRule("菜单仍有角色授权，请先处理引用。", mcp);
    }

    private static InvalidOperationException MenuRule(string message, bool mcp) =>
        mcp ? new BusinessRuleException(message) : new InvalidOperationException(message);

    private static Dictionary<string, object?> MenuValues(MenuMetadata node) => new()
    {
        ["id"] = long.Parse(node.Id), ["yz_project_id"] = long.Parse(node.YzProjectId), ["yz_admin_type_id"] = long.Parse(node.YzAdminTypeId),
        ["name"] = node.Name, ["parent_menu_id"] = string.IsNullOrEmpty(node.ParentMenuId) ? null : long.Parse(node.ParentMenuId),
        ["kind"] = node.Kind, ["config_page_id"] = string.IsNullOrEmpty(node.ConfigPageId) ? null : long.Parse(node.ConfigPageId),
        ["config_custom_page_id"] = string.IsNullOrEmpty(node.ConfigCustomPageId) ? null : long.Parse(node.ConfigCustomPageId),
        ["sort_no"] = node.SortNo, ["icon_name"] = node.IconName, ["is_hidden"] = node.IsHidden, ["is_show_count"] = node.IsShowCount,
        ["visible_scheme"] = node.VisibleScheme
    };
    /// <summary>原导航按登录账号所属后台读取，切换开发工作区只改变配置请求的数据范围。</summary>
    public async Task<object[]> NavigationAsync(CancellationToken cancellationToken = default)
    {
        var identity = authorization.RequireIdentity();
        var catalog = await metadata.LoadProjectAsync(identity.PrincipalProjectId, cancellationToken);
        Validate(catalog);
        var menus = catalog.ConfigMenus
            .Where(menu => menu.YzAdminTypeId == identity.PrincipalAdminTypeId && menu.IsHidden != 1)
            .ToLookup(menu => menu.ParentMenuId ?? "", StringComparer.Ordinal);
        return Build("");

        object[] Build(string parent)
        {
            var visible = new List<object>();
            foreach (var menu in menus[parent].OrderBy(item => item.SortNo).ThenBy(item => item.Id, StringComparer.Ordinal))
            {
                var granted = identity.Actor.IsAdministrator || identity.MenuIds.Contains(menu.Id);
                object[] children = [];
                if (menu.Kind == "DIRECTORY")
                {
                    children = Build(menu.Id);
                    if (!menu.ShowsNavigationDirectory(children.Length > 0, granted)) continue;
                }
                else if (!granted) continue;

                visible.Add(new
                {
                    id = menu.Id, menu_id = menu.Id, menu.Name, text = menu.Name, icon = menu.IconName,
                    projectId = menu.YzProjectId, adminTypeId = menu.YzAdminTypeId, nodeType = menu.Kind,
                    isShowCount = menu.IsShowCount == 1 && SupportsCount(catalog, menu) ? 1 : 0,
                    target = Target(catalog, menu), children
                });
            }
            return visible.ToArray();
        }
    }

    /// <summary>独立导航没有父记录可传递，因此只允许不依赖父范围的标准页成为新入口。</summary>
    internal static bool CanOpenAsIndependentMenu(PageMetadata page)
    {
        if (page.Extra.TryGetValue("parentConfigPageId", out var parent) &&
            long.TryParse(parent.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parentId) && parentId != 0)
            return false;
        try
        {
            return !FixedConditionPlan.ReadVariableReferences(page.WhereSql).Any(variable =>
                variable.Equals("parent_id", StringComparison.OrdinalIgnoreCase) ||
                variable.Equals("parentId", StringComparison.OrdinalIgnoreCase));
        }
        catch (ArgumentException)
        {
            // 未支持的旧条件沿用旧入口判断，条件语法由配置保存及生成流程报告。
            return !page.WhereSql.Contains("@parent_id", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>候选能力和路由与实际导航一致，功能页只有详情入口。</summary>
    private static object GeneratedTarget(MetadataCatalog catalog, PageMetadata page)
    {
        var table = catalog.ConfigTables.Single(table => table.Id == page.ConfigTableId);
        return new { id = page.Id, kind = "GENERATED_PAGE", name = page.Name, route = Route(table, page.Id), showCountSupported = SupportsCount(table) };
    }

    private static bool SupportsCount(MetadataCatalog catalog, MenuMetadata menu) =>
        menu.Kind == "GENERATED_PAGE" && catalog.ConfigPages.FirstOrDefault(page => page.Id == menu.ConfigPageId) is { } page &&
        catalog.ConfigTables.FirstOrDefault(table => table.Id == page.ConfigTableId) is { } table && SupportsCount(table);

    private static bool SupportsCount(TableMetadata table) => table.IsFunctionTable != 1;

    /// <summary>只把当前目录中登记的页面映射为内部前端路由，自定义页不携带计数接口。</summary>
    private static object? Target(MetadataCatalog catalog,MenuMetadata menu)
    {
        if(menu.ConfigPageId is{} id&&catalog.ConfigPages.FirstOrDefault(p=>p.Id==id)is{} page)
        {
            var table=catalog.ConfigTables.Single(t=>t.Id==page.ConfigTableId);
            return new{route=menu.ResolveTargetRoute(Route(table,page.Id)),tableName=table.TableName,pageId=page.Id,tableId=page.ConfigTableId,countEndpoint=SupportsCount(table)?"/admin/auto/"+table.TableName+"/"+page.Id+"/count":null};
        }
        if(menu.ConfigCustomPageId is{} custom&&catalog.ConfigCustomPages.FirstOrDefault(p=>p.Id==custom)is{} target)return new{route=menu.ResolveTargetRoute(CustomRoute(target)),pageId=target.Id};
        return null;
    }
    private static string CustomRoute(CustomPageMetadata page)
    {
        var path=page.PagePath.TrimStart('/');
        if(!MetadataValidation.IsCustomPagePath(path))throw new InvalidOperationException("自定义页面路由无效。");
        return "/"+path;
    }
    private bool CanRead(string pageId){try{authorization.RequirePagePermission(pageId,"list");return true;}catch(UnauthorizedAccessException){return false;}}
    /// <summary>功能表的原菜单直达详情，无业务记录列表。</summary>
    public static string Route(MetadataCatalog catalog,PageMetadata page) =>
        Route(catalog.ConfigTables.Single(table=>table.Id==page.ConfigTableId), page.Id);

    private static string Route(TableMetadata table, string pageId) =>
        "/pages/yzp/"+table.TableName+(table.IsFunctionTable==1?"-detail-":"-list-")+pageId;

    /// <summary>版本覆盖当前菜单和候选目标依赖，表名、路由及能力的变化要求重新读取工作台。</summary>
    public static string Revision(MetadataCatalog catalog)
    {
        var tables = catalog.ConfigPages.Select(page => page.ConfigTableId).ToHashSet(StringComparer.Ordinal);
        var source = new
        {
            menus = catalog.ConfigMenus.OrderBy(menu => menu.Id, StringComparer.Ordinal),
            pages = catalog.ConfigPages.OrderBy(page => page.Id, StringComparer.Ordinal),
            generatedTargets = catalog.ConfigTables.Where(table => tables.Contains(table.Id)).OrderBy(table => table.Id, StringComparer.Ordinal)
                .Select(table => new { table.Id, table.TableName, table.IsFunctionTable }),
            customTargets = catalog.ConfigCustomPages.OrderBy(page => page.Id, StringComparer.Ordinal)
                .Select(page => new { page.Id, page.YzAdminTypeId, page.Name, route = page.PagePath.TrimStart('/') })
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(source, JsonDefaults.Options))).ToLowerInvariant();
    }
    public static void Validate(MetadataCatalog catalog)
    {
        if(catalog.ConfigMenus.Count>5000)throw new InvalidOperationException("菜单数量超过服务端上限。");
        var nodes=catalog.ConfigMenus.ToDictionary(m=>m.Id);
        foreach(var node in nodes.Values)
        {
            if(node.YzProjectId!=catalog.YzProjectId||!catalog.YzAdminTypes.Any(a=>a.Id==node.YzAdminTypeId))throw new InvalidOperationException("菜单后台归属无效。");
            if(node.ConfigPageId is{}pageId&&pageId.Length>0&&!catalog.ConfigPages.Any(p=>p.Id==pageId&&p.YzAdminTypeId==node.YzAdminTypeId))throw new InvalidOperationException("目标页面不属于当前后台。");
            if(node.Kind=="GENERATED_PAGE"&&string.IsNullOrEmpty(node.ConfigPageId)||node.Kind=="CUSTOM_PAGE"&&string.IsNullOrEmpty(node.ConfigCustomPageId))throw new InvalidOperationException("导航菜单必须选择目标页面。");
            if(node.ConfigCustomPageId is{} custom&&custom.Length>0&&!catalog.ConfigCustomPages.Any(p=>p.Id==custom&&p.YzAdminTypeId==node.YzAdminTypeId))throw new InvalidOperationException("自定义页面不属于当前后台。");
            if(node.IsShowCount==1&&node.Kind!="GENERATED_PAGE")throw new InvalidOperationException("只有标准页面支持数量角标。");
            var seen=new HashSet<string>{node.Id};var parent=node.ParentMenuId;
            while(!string.IsNullOrEmpty(parent))
            {
                if(seen.Count>32)throw new InvalidOperationException("菜单层级不能超过32层。");
                if(!seen.Add(parent))throw new InvalidOperationException("菜单父级不能成环。");
                if(!nodes.TryGetValue(parent,out var ancestor)||ancestor.YzAdminTypeId!=node.YzAdminTypeId||ancestor.YzProjectId!=node.YzProjectId||ancestor.Kind!="DIRECTORY")throw new InvalidOperationException("父菜单归属或类型无效。");
                parent=ancestor.ParentMenuId;
            }
        }
    }
}
