using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Runtime.Menus;

public sealed record McpMenuWriteOptions(string? ProjectId = null, string? Name = null, int? SortNo = null,
    string? IconName = null, string? AdminTypeId = null, bool? Hidden = null, string? FirstMenuId = null,
    string? ConfigPageId = null, string? ConfigCustomPageId = null, string? ConfigTableId = null, bool? ShowCount = null);

public sealed partial class MenuWorkbenchBusiness
{
    /// <summary>旧工具用一、二级参数寻址，在同一项目锁内映射到当前单表树并提交。</summary>
    public Task<Dictionary<string, object?>> SaveForMcpAsync(string? menuId, bool first, McpMenuWriteOptions options, CancellationToken token) =>
        MutateForMcpAsync(menuId, first, options, token);

    /// <summary>删除复用工作台的子节点约束和逻辑删除，原 ID 仍可用于回读或审计。</summary>
    public Task<Dictionary<string, object?>> DeleteForMcpAsync(string menuId, bool first, CancellationToken token) =>
        MutateForMcpAsync(menuId, first, null, token);

    private Task<Dictionary<string, object?>> MutateForMcpAsync(string? menuId, bool first, McpMenuWriteOptions? options, CancellationToken token)
    {
        var project = RequireMcpProject();
        if (authorization.RequireIdentity().SessionId <= 0) throw MappedMenuUnavailable();
        var actor = authorization.RequireAdministrator();
        long? currentId = menuId is null ? null : ParseMenuId(menuId);
        if (!string.IsNullOrWhiteSpace(options?.ProjectId) && ParseMenuId(options.ProjectId.Trim()) != project)
            throw MappedMenuUnavailable();
        var projectId = project.ToString(CultureInfo.InvariantCulture);

        return WithMenuProjectGateAsync(projectId, () => store.Session.InTransactionAsync(async () =>
        {
            await LockMenuProjectAsync(project, token);
            var catalog = await LoadMcpMenuCatalog(project, token);
            var current = currentId.HasValue ? RequireMenu(catalog, currentId.Value, first) : null;
            if (options is null)
            {
                await DeleteMenuNodeAsync(catalog, current, actor, mcp: true, token);
                return new Dictionary<string, object?> { ["id"] = current!.Id };
            }

            var node = new MenuMetadata
            {
                Id = current?.Id ?? ids.NextId().ToString(CultureInfo.InvariantCulture), YzProjectId = projectId,
                Name = options.Name ?? current?.Name ?? "", SortNo = options.SortNo ?? current?.SortNo ?? 0,
                IconName = options.IconName ?? current?.IconName,
                IsHidden = options.Hidden is { } hidden ? (hidden ? 1 : 0) : current?.IsHidden ?? 0,
                Kind = current?.Kind ?? "DIRECTORY", ParentMenuId = current?.ParentMenuId,
                YzAdminTypeId = current?.YzAdminTypeId ?? "", ConfigPageId = current?.ConfigPageId,
                ConfigCustomPageId = current?.ConfigCustomPageId, NavigateUrl = current?.NavigateUrl,
                IsShowCount = current?.IsShowCount ?? 0, VisibleScheme = current?.VisibleScheme
            };
            if (first)
                await AssignMcpRootAsync(catalog, node, current, options.AdminTypeId, token);
            else
                AssignMcpChild(catalog, node, current, options);
            await SaveMenuNodeAsync(catalog, current, node, actor, changedOnly: true, token);
            return current is not null
                ? new Dictionary<string, object?> { ["id"] = node.Id }
                : ProjectMenu(catalog, node, Root(node, catalog.ConfigMenus.ToDictionary(item => item.Id)), first);
        }, token), token);
    }

    /// <summary>单表树的根始终属于一个有效后台。跨后台转移只允许没有子节点、目标和授权的空目录。</summary>
    private async Task AssignMcpRootAsync(MetadataCatalog catalog, MenuMetadata node, MenuMetadata? current, string? adminTypeId, CancellationToken token)
    {
        if (current is not null && adminTypeId is null) return;
        if (string.IsNullOrWhiteSpace(adminTypeId))
        {
            if (current is not null || catalog.YzAdminTypes.Count != 1)
                throw new BusinessRuleException("请选择菜单所属后台类型。");
            node.YzAdminTypeId = catalog.YzAdminTypes.Single().Id;
            return;
        }
        var target = ParseMenuId(adminTypeId.Trim()).ToString(CultureInfo.InvariantCulture);
        if (!catalog.YzAdminTypes.Any(admin => admin.Id == target)) throw MappedMenuUnavailable();
        if (current is not null && current.YzAdminTypeId != target)
        {
            if (current.Kind != "DIRECTORY" || catalog.ConfigMenus.Any(child => child.ParentMenuId == current.Id))
                throw new BusinessRuleException("只有空目录可以更换所属后台。");
            var references = await store.ReadProjectedForUpdateAsync("yz_role_permission", ["id"],
                new Dictionary<string, object?> { ["config_menu_id"] = ParseMenuId(current.Id) }, token);
            if (references.Count != 0) throw new BusinessRuleException("菜单仍有角色授权，请先处理引用。");
        }
        node.YzAdminTypeId = target;
    }

    /// <summary>旧一级 ID 始终指向实际根。原地更新保留立即父级，移动仅限原独立同后台菜单。</summary>
    private static void AssignMcpChild(MetadataCatalog catalog, MenuMetadata node, MenuMetadata? current, McpMenuWriteOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.FirstMenuId))
        {
            var targetRoot = RequireMenu(catalog, ParseMenuId(options.FirstMenuId.Trim()), first: true);
            if (targetRoot.Kind != "DIRECTORY") throw new BusinessRuleException("目标一级菜单必须为目录。");
            if (current is null)
            {
                node.ParentMenuId = targetRoot.Id;
                node.YzAdminTypeId = targetRoot.YzAdminTypeId;
            }
            else
            {
                var oldRoot = Root(current, catalog.ConfigMenus.ToDictionary(item => item.Id));
                if (oldRoot.Id != targetRoot.Id)
                {
                    if (targetRoot.YzAdminTypeId != current.YzAdminTypeId)
                        throw new BusinessRuleException("只能移动到同一后台下的一级菜单。");
                    if (current.ParentMenuId != oldRoot.Id || catalog.ConfigMenus.Any(child => child.ParentMenuId == current.Id))
                        throw new BusinessRuleException("此菜单有上级或子菜单，请在菜单管理中调整完整菜单关系。");
                    node.ParentMenuId = targetRoot.Id;
                }
            }
        }
        else if (current is null)
            throw new BusinessRuleException("请选择所属一级菜单。");

        var pageId = MappedOptionalId(options.ConfigPageId);
        var customId = MappedOptionalId(options.ConfigCustomPageId);
        var tableId = MappedOptionalId(options.ConfigTableId);
        if (pageId is not null && customId is not null)
            throw new BusinessRuleException("二级菜单不能同时选择配置页面和自定义页面。");
        if (tableId is not null && pageId is null)
            throw new BusinessRuleException("配置表参数必须与标准页面配合使用。");

        if (pageId is not null)
        {
            var page = catalog.ConfigPages.SingleOrDefault(item => item.Id == pageId && item.YzAdminTypeId == node.YzAdminTypeId)
                ?? throw MappedMenuUnavailable();
            if (tableId is not null && tableId != page.ConfigTableId)
                throw new BusinessRuleException("配置表与所选标准页面不一致。");
            var table = catalog.ConfigTables.SingleOrDefault(item => item.Id == page.ConfigTableId) ?? throw MappedMenuUnavailable();
            MetadataValidation.RequireIdentifier(table.TableName);
            node.Kind = "GENERATED_PAGE";
            node.ConfigPageId = page.Id;
            node.ConfigCustomPageId = null;
            node.NavigateUrl = Route(catalog, page);
        }
        else if (customId is not null)
        {
            var page = catalog.ConfigCustomPages.SingleOrDefault(item => item.Id == customId && item.YzAdminTypeId == node.YzAdminTypeId)
                ?? throw MappedMenuUnavailable();
            node.Kind = "CUSTOM_PAGE";
            node.ConfigPageId = null;
            node.ConfigCustomPageId = page.Id;
            node.NavigateUrl = CustomRoute(page);
            node.IsShowCount = 0;
        }
        if (options.ShowCount is { } show) node.IsShowCount = show ? 1 : 0;
    }

    private static string? MappedOptionalId(string? input) => string.IsNullOrWhiteSpace(input) ? null :
        ParseMenuId(input.Trim()).ToString(CultureInfo.InvariantCulture);
}
