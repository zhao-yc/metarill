using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Compatibility;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Menus;

public sealed partial class MenuWorkbenchBusiness
{
    /// <summary>从已保存的原自定义页创建菜单。项目锁保证并发点击只写一条，同后台已有入口优先复用。</summary>
    internal Task<ConfigurationActionReceipt> CreateCustomPageMenuAsync(string pageId, string? expectedDirectory,
        CancellationToken token)
    {
        var actor = authorization.RequireAdministrator();
        var project = ParseMenuId(actor.ProjectId);
        var id = ParseMenuId(pageId);
        if (string.IsNullOrWhiteSpace(expectedDirectory))
            throw new BusinessRuleException("请先选择并保存一级菜单");
        var directory = ParseMenuId(expectedDirectory);
        return WithMenuProjectGateAsync(actor.ProjectId, () => store.Session.InTransactionAsync(async () =>
        {
            await LockMenuProjectAsync(project, token);
            var row = (await store.ReadProjectedForUpdateAsync("config_custom_page",
                ["name", "page_path", "yz_admin_type_id", "config_first_menu_id"],
                new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault()
                ?? throw new BusinessRuleException("请先保存自定义页面");
            if (SqlRowStore.Id(row, "config_first_menu_id") != directory)
                throw new BusinessRuleException("请先选择并保存一级菜单");
            var admin = SqlRowStore.Id(row, "yz_admin_type_id");
            await ConfigurationCustomPageReferenceRules.RequireDirectoryAsync(store, project, admin, directory, token);
            var catalog = await LoadMcpMenuCatalog(project, token);
            var adminId = admin.ToString(CultureInfo.InvariantCulture);
            var existing = catalog.ConfigMenus.Where(menu => menu.Kind == "CUSTOM_PAGE" &&
                menu.YzAdminTypeId == adminId && menu.ConfigCustomPageId == pageId)
                .OrderBy(menu => menu.Id, StringComparer.Ordinal).FirstOrDefault();
            if (existing is not null)
                return new ConfigurationActionReceipt("createMenu", pageId, false, "菜单已存在：" + existing.Name,
                    MenuId: existing.Id, AdminTypeId: adminId);

            var directoryId = directory.ToString(CultureInfo.InvariantCulture);
            var node = new MenuMetadata
            {
                Id = ids.NextId().ToString(CultureInfo.InvariantCulture),
                YzProjectId = actor.ProjectId,
                YzAdminTypeId = adminId,
                Kind = "CUSTOM_PAGE",
                ParentMenuId = directoryId,
                ConfigCustomPageId = pageId,
                Name = SqlRowStore.Text(row, "name"),
                NavigateUrl = CustomRoute(new CustomPageMetadata { PagePath = SqlRowStore.Text(row, "page_path") }),
                SortNo = checked(catalog.ConfigMenus.Where(menu => menu.ParentMenuId == directoryId)
                    .Select(menu => menu.SortNo).DefaultIfEmpty(0).Max() + 10),
                VisibleScheme = "Normal"
            };
            await SaveMenuNodeAsync(catalog, null, node, actor, changedOnly: true, token);
            return new ConfigurationActionReceipt("createMenu", pageId, true, "菜单创建成功：" + node.Name,
                MenuId: node.Id, AdminTypeId: adminId);
        }, token), token);
    }
}
