using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverWritePlan
{
    internal const string PlatformProjectId = "1608097412978577409";
    private const string FirstMenuTableId = "1670722093885591553";
    private const string SecondMenuTableId = "1692453113676627970";
    private const string WorkbenchMenuId = "2200000000000000305";
    private const string WorkbenchTableId = "2200000000000000281";
    private const string WorkbenchPageId = "2200000000000099000";
    private const string RoleReference = "workbench-role-reference";
    private const string InvalidGrantDocument = "workbench-role-document-invalid";
    private static readonly (string Menu, string Page, string Table)[] MenuAdministration =
    [
        ("1696344639628570626", "1670722093902368769", FirstMenuTableId),
        ("1871196227772186626", "1871196124827189249", SecondMenuTableId),
    ];
    private static readonly string[] KnownLegacyPages =
        ["1670722093902368769", "1871196124827189249", "1692453113697599489", "2092458141747736577", "2092484830187962370"];

    internal sealed record MenuWorkbenchReplacement(string PageId, string TableId, MenuMetadata Menu,
        string[] LegacyMenuIds, string[] LegacyTableIds, string[] LegacyPageIds);

    /// <summary>平台已确认的双表管理入口只在原普通授权和跨范围关系无依赖时由单表工作台接替。</summary>
    private static MenuWorkbenchReplacement? ResolveMenuWorkbench(JsonElement source, Conversion plan, MetadataCatalog catalog,
        IReadOnlyDictionary<string, MenuMetadata> menus, List<PublicationIssue> issues)
    {
        if (plan.YzProjectId != PlatformProjectId || menus.ContainsKey(WorkbenchMenuId) ||
            catalog.ConfigTables.SingleOrDefault(table => table.Id == WorkbenchTableId) is not
                { TableName: "config_menu", YzProjectId: PlatformProjectId, IsFunctionTable: 0 } ||
            catalog.ConfigPages.SingleOrDefault(page => page.Id == WorkbenchPageId) is not
                { ConfigTableId: WorkbenchTableId, YzProjectId: PlatformProjectId, IsNew: 0, IsSave: 0, IsDelete: 0 } workbench ||
            PageUpdatePolicy.CanUpdate(workbench) ||
            catalog.ConfigMenus.SingleOrDefault(menu => menu.Id == WorkbenchMenuId) is not
                { Kind: "GENERATED_PAGE", ConfigPageId: WorkbenchPageId, YzProjectId: PlatformProjectId, IsHidden: 0 } target ||
            target.YzAdminTypeId != workbench.YzAdminTypeId || Empty(target.ConfigCustomPageId) is not null ||
            target.IsShowCount != 0 || Empty(target.VisibleScheme) is not null ||
            target.MatchTargetRoute("/pages/yzp/config_menu-list-" + WorkbenchPageId) != "/pages/yzp/config_menu-list-" + WorkbenchPageId)
            return null;

        var sourceTables = Index(source, "configTables");
        if (!sourceTables.TryGetValue(FirstMenuTableId, out var first) || Text(first, "tableName") != "config_first_menu" ||
            !sourceTables.TryGetValue(SecondMenuTableId, out var second) || Text(second, "tableName") != "config_second_menu" ||
            !catalog.YzAdminTypes.Any(admin => admin.Id == target.YzAdminTypeId && admin.YzProjectId == plan.YzProjectId))
            return null;

        var sourcePages = Index(source, "configPages");
        var sourceMenus = Index(source, "configSecondMenus");
        foreach (var (menuId, pageId, tableId) in MenuAdministration)
        {
            var originalRoute = "/pages/yzp/" + Text(sourceTables[tableId], "tableName") + "-list-" + pageId;
            if (catalog.ConfigMenus.Any(menu => menu.Id == menuId) || catalog.ConfigPages.Any(page => page.Id == pageId) ||
                !sourceMenus.TryGetValue(menuId, out var sourceMenu) || Text(sourceMenu, "configPageId") != pageId ||
                Text(sourceMenu, "configFirstMenuId") != target.ParentMenuId || Text(sourceMenu, "parentConfigSecondMenuId") is not null ||
                Text(sourceMenu, "configCustomPageId") is not null || Text(sourceMenu, "visibleScheme") is not null ||
                !HasPlainListRoute(sourceMenu, originalRoute) ||
                !sourcePages.TryGetValue(pageId, out var sourcePage) || Text(sourcePage, "configTableId") != tableId ||
                !menus.TryGetValue(menuId, out var menu) || menu.ConfigPageId != pageId ||
                menu.Kind != "GENERATED_PAGE" || menu.ParentMenuId != target.ParentMenuId || menu.YzAdminTypeId != target.YzAdminTypeId ||
                menu.IsShowCount != 0 || Empty(menu.VisibleScheme) is not null ||
                menu.MatchTargetRoute(originalRoute) != originalRoute)
                return null;
        }

        var oldMenuIds = MenuAdministration.Select(item => item.Menu).ToHashSet(StringComparer.Ordinal);
        var oldPageIds = sourcePages.Where(item => Text(item.Value, "configTableId") is FirstMenuTableId or SecondMenuTableId)
            .Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var oldButtonIds = Index(source, "configButtons").Where(item => Contains(oldPageIds, Text(item.Value, "configPageId")))
            .Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        var roleIssues = WorkbenchRoleIssues(source, plan, oldMenuIds, oldPageIds, oldButtonIds);
        issues.AddRange(roleIssues);
        if (roleIssues.Count != 0 || !oldPageIds.IsSubsetOf(KnownLegacyPages) ||
            sourceMenus.Any(item => Contains(oldMenuIds, Text(item.Value, "parentConfigSecondMenuId")) ||
                !oldMenuIds.Contains(item.Key) && Contains(oldPageIds, Text(item.Value, "configPageId"))) ||
            menus.Values.Any(menu => Contains(oldMenuIds, menu.ParentMenuId) ||
                !oldMenuIds.Contains(menu.Id) && Contains(oldPageIds, menu.ConfigPageId)) ||
            source.GetProperty("configChildren").EnumerateArray().Where(Active).Any(link =>
                Contains(oldPageIds, Text(link, "parentConfigPageId")) != Contains(oldPageIds, Text(link, "childConfigPageId"))))
            return null;

        return new(WorkbenchPageId, WorkbenchTableId, target,
            MenuAdministration.Select(item => item.Menu).ToArray(), [FirstMenuTableId, SecondMenuTableId],
            oldPageIds.Where(id => !catalog.ConfigPages.Any(page => page.Id == id)).Order(StringComparer.Ordinal).ToArray());

        static bool Contains(HashSet<string> ids, string? value) => value is not null && ids.Contains(value);
    }

    /// <summary>直接核对旧快照中的跳转。用户自定义的跳转参数和统计入口需要单独处理。</summary>
    private static bool HasPlainListRoute(JsonElement sourceMenu, string route)
    {
        if (sourceMenu.TryGetProperty("isShowCount", out var count) && count.ValueKind != JsonValueKind.Null && count.ToString() != "0")
            return false;
        return new MenuMetadata { Kind = "GENERATED_PAGE", NavigateUrl = Text(sourceMenu, "navigateUrl") }.MatchTargetRoute(route) == route;
    }

    /// <summary>从原授权和转换结果收集阻断替换的角色与资源，只输出标识和原因。</summary>
    private static IReadOnlyCollection<PublicationIssue> WorkbenchRoleIssues(JsonElement source, Conversion plan, HashSet<string> menuIds,
        HashSet<string> pageIds, HashSet<string> buttonIds)
    {
        var issues = new HashSet<PublicationIssue>();
        var flags = plan.PermissionFlags;
        foreach (var role in plan.RoleGrants)
        {
            AddReferences("menu", role.RoleId, role.MenuIds, menuIds);
            AddReferences("button", role.RoleId, role.ButtonIds, buttonIds);
            // 一个显式子页规则也出现在普通动作投影里，只报告一次具体依赖。
            var pages = role.PagePermissions.Keys.Concat(role.PageGrantDocuments?.Keys ?? Enumerable.Empty<string>())
                .Where(pageIds.Contains).Distinct(StringComparer.Ordinal);
            foreach (var page in pages)
            {
                var explicitChild = role.PageGrantDocuments?.TryGetValue(page, out var rule) == true &&
                    rule.ValueKind == JsonValueKind.Object && rule.TryGetProperty("childOverride", out var value) &&
                    value.ValueKind == JsonValueKind.True;
                issues.Add(new(explicitChild ? "child-page-rule" : "page", page, RoleReference, RoleId: role.RoleId));
            }
        }

        var primary = source.GetProperty("yzRolePermissions").EnumerateArray().Where(Active)
            .Where(row => string.IsNullOrWhiteSpace(Text(row, "configSecondMenuId")));
        foreach (var row in primary) CollectDocument(row, supplemental: false);
        if (flags.SupplementalEnabled || flags.ChildPageGrantsEnabled)
        {
            if (source.TryGetProperty("yzRolePageGrants", out var supplements) && supplements.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in supplements.EnumerateArray().Where(Active))
                    CollectDocument(row, supplemental: true);
            }
            else
                issues.Add(new("role-permission-document", "yzRolePageGrants", InvalidGrantDocument));
        }
        return issues;

        void AddReferences(string resource, string? roleId, IEnumerable<string> ids, HashSet<string> known)
        {
            foreach (var id in ids.Where(known.Contains))
                issues.Add(new(resource, id, RoleReference, RoleId: roleId));
        }

        void CollectDocument(JsonElement row, bool supplemental)
        {
            var roleId = Text(row, "yzRoleId");
            var documentId = Text(row, "id") ?? roleId ?? (supplemental ? "yzRolePageGrants" : "yzRolePermissions");
            if (!row.TryGetProperty("permissionValues", out var json) || json.ValueKind != JsonValueKind.String)
            {
                Invalid();
                return;
            }
            try
            {
                using var document = JsonDocument.Parse(json.GetString()!);
                var root = document.RootElement;
                var menus = root.GetProperty("menuIds").EnumerateArray();
                var buttons = root.GetProperty("buttonIds").EnumerateArray();
                var pages = root.GetProperty("pagePermissions").EnumerateObject();
                var hasChildRules = root.TryGetProperty("childPagePermissions", out var children);
                if (root.GetProperty("schema").GetString() != "yzp.permission.v8" ||
                    root.GetProperty("version").GetInt32() != 1 ||
                    menus.Any(value => supplemental || value.ValueKind != JsonValueKind.String) ||
                    buttons.Any(value => value.ValueKind != JsonValueKind.String) ||
                    pages.Any(page => page.Value.ValueKind != JsonValueKind.Array) ||
                    hasChildRules && (!supplemental || children.EnumerateObject().Any(page => page.Value.ValueKind != JsonValueKind.Array)))
                {
                    Invalid();
                    return;
                }

                // 这里已核对两条原菜单都是登记的标准页入口。只有独立菜单模式读取旧 menuIds。
                if (!flags.RegisteredMenuUsesPagePermission && !supplemental)
                    AddReferences("menu", roleId, menus.Select(value => value.GetString()!), menuIds);
                if (!supplemental || flags.SupplementalEnabled)
                {
                    AddReferences("button", roleId, buttons.Select(value => value.GetString()!), buttonIds);
                    AddReferences("page", roleId, pages.Where(page => page.Value.GetArrayLength() != 0).Select(page => page.Name), pageIds);
                }

                // 显式子页的空数组是撤权规则。启用时仍需保留，不能按空的普通授权跳过。
                if (hasChildRules && flags.ChildPageGrantsEnabled)
                    AddReferences("child-page-rule", roleId, children.EnumerateObject().Select(page => page.Name), pageIds);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                Invalid();
            }

            void Invalid() => issues.Add(new("role-permission-document", documentId, InvalidGrantDocument, RoleId: roleId));
        }
    }
}
