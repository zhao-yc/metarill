using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Security;

public static partial class PrincipalRolePolicy
{
    /// <summary>自定义页不授予标准CRUD或继承权。保留逐角色动作与按钮，避免拼接多个角色形成新操作。</summary>
    private static CustomPagePermissionContext EvaluateCustomPages(IReadOnlyList<SecurityResourceCatalog> catalogs,
        IReadOnlyList<SecurityCustomPageResource>? current, string project, string admin, bool super, IReadOnlySet<string> roles,
        IReadOnlySet<string> scopedRoles, IReadOnlyList<Dictionary<string, object?>> grantRows)
    {
        var published = Owned(catalogs.SelectMany(catalog => catalog.CustomPages));
        if (published.Count == 0) return CustomPagePermissionContext.Empty;
        var declared = current is null ? published : Owned(current);
        var resources = new Dictionary<string, CustomPagePermission>(StringComparer.Ordinal);
        foreach (var (id, page) in declared)
        {
            if (!published.TryGetValue(id, out var fixedPage) || page.Route != fixedPage.Route) continue;
            resources.Add(id, new(page.Actions.Intersect(fixedPage.Actions).ToHashSet(StringComparer.Ordinal),
                page.ButtonIds.Intersect(fixedPage.ButtonIds).ToHashSet(StringComparer.Ordinal)));
        }
        if (resources.Count == 0) return CustomPagePermissionContext.Empty;
        var duplicateButtons = resources.Values.SelectMany(page => page.Buttons).GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var buttonPages = resources.Values.SelectMany(page => page.Buttons.Where(id => !duplicateButtons.Contains(id)).Select(id => (id, page)))
            .ToDictionary(item => item.id, item => item.page, StringComparer.Ordinal);
        foreach (var page in resources.Values) page.Buttons.ExceptWith(duplicateButtons);
        if (!super)
        {
            foreach (var row in grantRows)
            {
                var role = SqlRowStore.Text(row, "yz_role_id");
                if (!roles.Contains(role) || row.GetValueOrDefault("delete_no") is not null ||
                    !EmptyId(SqlRowStore.Text(row, "config_menu_id"))) continue;
                var grantProject = SqlRowStore.Text(row, "yz_project_id");
                if (!EmptyId(grantProject) && grantProject != project) continue;
                var pageId = SqlRowStore.Text(row, "config_page_id");
                var buttonId = SqlRowStore.Text(row, "config_button_id");
                if (EmptyId(buttonId) && resources.TryGetValue(pageId, out var page))
                {
                    var actions = PermissionValues(SqlRowStore.Text(row, "permission_values")).Where(page.Actions.Contains);
                    page.ForRole(role, scopedRoles.Contains(role)).Actions.UnionWith(actions);
                }
                else if (EmptyId(pageId) && buttonPages.TryGetValue(buttonId, out var owner))
                    owner.ForRole(role, scopedRoles.Contains(role)).Buttons.Add(buttonId);
            }
        }
        return new(resources, super);

        Dictionary<string, SecurityCustomPageResource> Owned(IEnumerable<SecurityCustomPageResource> definitions) =>
            definitions.Where(page => page.ProjectId == project && page.AdminTypeId == admin)
                .GroupBy(page => page.Id, StringComparer.Ordinal).Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
    }

    private static bool EmptyId(string value) => value is "" or "0";
}
