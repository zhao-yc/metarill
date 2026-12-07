using Metarill.Core.Metadata;

namespace Metarill.Runtime.Security;

public static partial class PrincipalRolePolicy
{
    private sealed record InheritedDecisions(HashSet<string> Exact,HashSet<string> FileQueries,HashSet<string> FileExact,HashSet<string> InheritedAll);
    /// <summary>真实父子与选择引用使用直接授权来源，禁止递归继承；文件不接受选择引用来源。</summary>
    private static InheritedDecisions ApplyInheritance(IReadOnlyDictionary<string,SecurityPageResource> pages,
        IReadOnlyDictionary<string,SecurityPageResource> published,IEnumerable<SecurityResourceCatalog> catalogs,SecurityResourceCatalog? current,
        HashSet<string> permissions,IReadOnlyDictionary<string,Dictionary<string,RolePageGrantValue>> grantsByRole,
        IReadOnlySet<string> scopedRoles,bool super)
    {
        var fixedLinks=catalogs.SelectMany(catalog=>catalog.Inheritance).ToHashSet();
        var links=(current is null?fixedLinks:current.Inheritance.Where(fixedLinks.Contains)).Where(link=>
            pages.TryGetValue(link.SourcePageId,out var source)&&pages.TryGetValue(link.TargetPageId,out var target)&&source.AdminTypeId==target.AdminTypeId&&source.ProjectId==target.ProjectId)
            .Distinct().ToLookup(link=>link.TargetPageId,StringComparer.Ordinal);
        var enabled=pages.ToDictionary(pair=>pair.Key,pair=>PageActions(pair.Value).Intersect(PageActions(published[pair.Key]),StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal),StringComparer.Ordinal);
        var inheritedAll=new HashSet<string>(StringComparer.Ordinal);
        var exact=new HashSet<string>(StringComparer.Ordinal);var fileQueries=new HashSet<string>(StringComparer.Ordinal);var fileExact=new HashSet<string>(StringComparer.Ordinal);
        if(super)
        {
            fileQueries.UnionWith(enabled.Where(page=>page.Value.Contains("is_query")).Select(page=>page.Key+":is_query"));
            return new(exact,fileQueries,fileExact,inheritedAll);
        }
        foreach(var roleGrants in grantsByRole.Values)
        foreach(var (page,grant) in roleGrants)
        foreach(var action in grant.Actions)
            if(enabled[page].Contains(action))permissions.Add(page+":"+action);

        foreach(var page in pages.Values)
        foreach(var action in enabled[page.Id])
        {
            // 新增的独立复制、导入只在直接授予时生效。旧父页全功能仍可经真实子关系执行。
            var parentAction = PagePermissionAction.IsSeparateWrite(action) ? "is_all" : action;
            var children=new List<string>();var selectionSources=new List<string>();
            foreach(var link in links[page.Id])
            {
                if(!enabled[link.SourcePageId].Contains(parentAction))continue;
                if(link.Kind==PagePermissionInheritanceKind.Child)children.Add(link.SourcePageId);
                else if(link.Kind==PagePermissionInheritanceKind.Selection&&action=="is_query")selectionSources.Add(link.SourcePageId);
            }
            // 每个角色先应用自己的覆盖，再合并真正命中授权的角色。撤权角色不能否决其它角色或放宽其数据范围。
            var scoped=false;var ordinary=false;var fileScoped=false;var fileOrdinary=false;
            foreach(var (roleId,rolePages) in grantsByRole)
            {
                rolePages.TryGetValue(page.Id,out var direct);
                var hasFileSource=Granted(direct?.Actions,action);
                var hasGeneralSource=hasFileSource;
                if(direct?.ChildOverride!=true)
                {
                    hasFileSource=hasFileSource||children.Any(source=>
                    {
                        var grant=rolePages.GetValueOrDefault(source);
                        return Granted(grant?.ChildSourceActions??grant?.Actions,parentAction);
                    });
                    hasGeneralSource=hasFileSource||selectionSources.Any(source=>Granted(rolePages.GetValueOrDefault(source)?.Actions,"is_query"));
                }
                if(scopedRoles.Contains(roleId))
                {
                    scoped|=hasGeneralSource;fileScoped|=hasFileSource;
                }
                else
                {
                    ordinary|=hasGeneralSource;fileOrdinary|=hasFileSource;
                }
            }
            var key=page.Id+":"+action;
            // 原直接is_all保持原响应集合形状；只有继承真正补上缺少的动作时才新增权限键。
            if((scoped||ordinary)&&!permissions.Contains(key)&&!permissions.Contains(page.Id+":is_all"))
            {
                // 继承is_all只服务复制/导入，不能变成绕过父页动作开关的通用is_all。
                if(action=="is_all")inheritedAll.Add(key);else permissions.Add(key);
            }
            if(scoped&&!ordinary)exact.Add(key);
            if(action!="is_query")continue;
            if(fileScoped||fileOrdinary)fileQueries.Add(key);
            if(fileScoped&&!fileOrdinary)fileExact.Add(key);
        }
        return new(exact,fileQueries,fileExact,inheritedAll);
    }
    /// <summary>同页同动作或原is_all才是有效来源，其它动作不能取消精确限制。</summary>
    private static bool Granted(string[]? values,string action)=>values is not null &&
        (values.Contains(action,StringComparer.Ordinal)||values.Contains("is_all",StringComparer.Ordinal));
}
