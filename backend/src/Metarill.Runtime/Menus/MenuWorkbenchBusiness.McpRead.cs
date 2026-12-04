using System.Globalization;
using Metarill.Core.Metadata;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Menus;

public sealed partial class MenuWorkbenchBusiness
{
    /// <summary>把同一棵菜单树投影为原一级列表或指定根下的原二级列表。</summary>
    public Task<IReadOnlyList<Dictionary<string, object?>>> ListForMcpAsync(string id, bool first, CancellationToken token)
    {
        var project = RequireMcpProject();
        var key = ParseMenuId(id);
        if (first && key != project) throw MappedMenuUnavailable();
        return store.Session.InReadSnapshotAsync<IReadOnlyList<Dictionary<string, object?>>>(async () =>
        {
            var catalog = await LoadMcpMenuCatalog(project, token);
            var rootId = first ? null : RequireMenu(catalog, key, first: true).Id;
            var scope = catalog.ConfigMenus.ToDictionary(menu => menu.Id, StringComparer.Ordinal);
            return catalog.ConfigMenus.Where(menu => first
                    ? string.IsNullOrEmpty(menu.ParentMenuId)
                    : !string.IsNullOrEmpty(menu.ParentMenuId) && Root(menu, scope).Id == rootId)
                .OrderBy(menu => menu.SortNo).ThenBy(menu => menu.Id, StringComparer.Ordinal)
                .Select(menu => ProjectMenu(catalog, menu, Root(menu, scope), first)).ToArray();
        }, token);
    }

    /// <summary>详情按实际根或后代类别读取，同时保留立即父级和原一级归属。</summary>
    public Task<Dictionary<string, object?>> GetForMcpAsync(string id, bool first, CancellationToken token)
    {
        var project = RequireMcpProject();
        var key = ParseMenuId(id);
        return store.Session.InReadSnapshotAsync(async () =>
        {
            var catalog = await LoadMcpMenuCatalog(project, token);
            var menu = RequireMenu(catalog, key, first);
            var scope = catalog.ConfigMenus.ToDictionary(item => item.Id, StringComparer.Ordinal);
            return ProjectMenu(catalog, menu, Root(menu, scope), first);
        }, token);
    }

    /// <summary>真实网页登录管理员的当前项目是目录范围。</summary>
    private long RequireMcpProject()
    {
        if (authorization.RequireIdentity().GrantId is not null) throw MappedMenuUnavailable();
        return ParseMenuId(authorization.RequireAdministrator().ProjectId);
    }

    /// <summary>沿用菜单工作台对单表树、页面、后台和循环的同一套校验。</summary>
    private async Task<MetadataCatalog> LoadMcpMenuCatalog(long project, CancellationToken token)
    {
        var projectRows = await store.ReadProjectedAsync("yz_project", ["name"], new Dictionary<string, object?> { ["id"] = project }, token);
        var projectRow = projectRows.SingleOrDefault() ?? throw MappedMenuUnavailable();
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        async Task<List<T>> Read<T>(string table, string[] fields) =>
            (await store.ReadProjectedAsync(table, fields, scope, token)).Select(MetadataRepository.DecodeRow<T>).ToList();
        var catalog = new MetadataCatalog
        {
            YzProjectId = project.ToString(CultureInfo.InvariantCulture),
            YzProjectName = SqlRowStore.Text(projectRow, "name"),
            ConfigMenus = await Read<MenuMetadata>("config_menu",
                ["id", "yz_project_id", "yz_admin_type_id", "parent_menu_id", "name", "kind", "config_page_id", "config_custom_page_id",
                 "navigate_url", "icon_name", "sort_no", "is_hidden", "is_show_count", "visible_scheme"]),
            YzAdminTypes = await Read<AdminTypeMetadata>("yz_admin_type", ["id", "name"]),
            ConfigPages = await Read<PageMetadata>("config_page", ["id", "name", "config_table_id", "yz_admin_type_id", "where_sql", "parent_config_page_id"]),
            ConfigTables = await Read<TableMetadata>("config_table", ["id", "name", "table_name", "is_function_table"]),
            ConfigCustomPages = await Read<CustomPageMetadata>("config_custom_page", ["id", "yz_project_id", "name", "yz_admin_type_id", "page_path"])
        };
        Validate(catalog);
        MetadataRepository.ResolveCustomMenuRoutes(catalog);
        return catalog;
    }

    private static MenuMetadata RequireMenu(MetadataCatalog catalog, long id, bool first)
    {
        var key = id.ToString(CultureInfo.InvariantCulture);
        return catalog.ConfigMenus.SingleOrDefault(menu => menu.Id == key && string.IsNullOrEmpty(menu.ParentMenuId) == first)
            ?? throw MappedMenuUnavailable();
    }

    private static long ParseMenuId(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : throw new ArgumentException("项目或菜单标识必须为正整数字符串。");

    private static UnauthorizedAccessException MappedMenuUnavailable() => new("菜单或所属配置不可访问。");

    /// <summary>菜单树通过 Validate 后回溯真实根，不把直接父级误当一级目录。</summary>
    private static MenuMetadata Root(MenuMetadata menu, IReadOnlyDictionary<string, MenuMetadata> scope)
    {
        while (!string.IsNullOrEmpty(menu.ParentMenuId)) menu = scope[menu.ParentMenuId];
        return menu;
    }

    private static Dictionary<string, object?> ProjectMenu(MetadataCatalog catalog, MenuMetadata menu, MenuMetadata root, bool first)
    {
        var result = new Dictionary<string, object?>
        {
            ["id"] = menu.Id, ["yzProjectId"] = menu.YzProjectId, ["yzProjectName"] = catalog.YzProjectName,
            ["yzAdminTypeId"] = menu.YzAdminTypeId,
            ["yzAdminTypeName"] = catalog.YzAdminTypes.Single(admin => admin.Id == menu.YzAdminTypeId).Name,
            ["name"] = menu.Name, ["iconName"] = menu.IconName, ["isHidden"] = menu.IsHidden, ["kind"] = menu.Kind,
            ["sortNo"] = first ? menu.SortNo.ToString(CultureInfo.InvariantCulture) : menu.SortNo
        };
        if (first) return result;

        var page = catalog.ConfigPages.SingleOrDefault(item => item.Id == menu.ConfigPageId);
        var custom = catalog.ConfigCustomPages.SingleOrDefault(item => item.Id == menu.ConfigCustomPageId);
        result["parentMenuId"] = menu.ParentMenuId;
        result["configFirstMenuId"] = root.Id;
        result["configFirstMenuName"] = root.Name;
        result["configPageId"] = page?.Id;
        result["configPageName"] = page?.Name;
        result["configTableId"] = page?.ConfigTableId;
        result["configTableName"] = page is null ? null : catalog.ConfigTables.Single(table => table.Id == page.ConfigTableId).Name;
        result["configCustomPageId"] = custom?.Id;
        result["configCustomPageName"] = custom?.Name;
        result["navigateUrl"] = page is not null && menu.Kind == "GENERATED_PAGE"
            ? menu.ResolveTargetRoute(Route(catalog, page)) : menu.NavigateUrl;
        result["isShowCount"] = menu.IsShowCount == 1 && SupportsCount(catalog, menu) ? 1 : 0;
        return result;
    }
}
