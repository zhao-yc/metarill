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
        IReadOnlyDictionary<string, MenuMetadata> menus)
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
        if (!oldPageIds.IsSubsetOf(KnownLegacyPages) ||
            sourceMenus.Any(item => Contains(oldMenuIds, Text(item.Value, "parentConfigSecondMenuId")) ||
                !oldMenuIds.Contains(item.Key) && Contains(oldPageIds, Text(item.Value, "configPageId"))) ||
            menus.Values.Any(menu => Contains(oldMenuIds, menu.ParentMenuId) ||
                !oldMenuIds.Contains(menu.Id) && Contains(oldPageIds, menu.ConfigPageId)) ||
            source.GetProperty("configChildren").EnumerateArray().Where(Active).Any(link =>
                Contains(oldPageIds, Text(link, "parentConfigPageId")) != Contains(oldPageIds, Text(link, "childConfigPageId"))) ||
            plan.RoleGrants.Any(role => role.MenuIds.Any(oldMenuIds.Contains) || role.PagePermissions.Keys.Any(oldPageIds.Contains) ||
                role.PageGrantDocuments?.Keys.Any(oldPageIds.Contains) == true || role.ButtonIds.Any(oldButtonIds.Contains)) ||
            OriginalGrantsReference(source, plan, oldMenuIds, oldPageIds, oldButtonIds))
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

    /// <summary>独立复核原文档的有效引用，避免离线转换漏掉授权，也避免未启用的历史配置阻止替换。</summary>
    private static bool OriginalGrantsReference(JsonElement source, Conversion plan, HashSet<string> menuIds,
        HashSet<string> pageIds, HashSet<string> buttonIds)
    {
        var flags = plan.PermissionFlags;
        var primary = source.GetProperty("yzRolePermissions").EnumerateArray().Where(Active)
            .Where(row => string.IsNullOrWhiteSpace(Text(row, "configSecondMenuId")));
        if (primary.Any(row => References(row, supplemental: false))) return true;
        return (flags.SupplementalEnabled || flags.ChildPageGrantsEnabled) &&
            (!source.TryGetProperty("yzRolePageGrants", out var supplements) ||
                supplements.EnumerateArray().Where(Active).Any(row => References(row, supplemental: true)));

        bool References(JsonElement row, bool supplemental)
        {
            var json = Text(row, "permissionValues");
            if (json is null) return true;
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.GetProperty("schema").GetString() != "yzp.permission.v8" ||
                    root.GetProperty("version").GetInt32() != 1)
                    return true;

                // 这里已核对两条原菜单都是登记的标准页入口。只有独立菜单模式读取旧 menuIds。
                if (root.GetProperty("menuIds").EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String ||
                    supplemental || !flags.RegisteredMenuUsesPagePermission && menuIds.Contains(value.GetString()!)))
                    return true;
                var buttons = root.GetProperty("buttonIds").EnumerateArray();
                var pages = root.GetProperty("pagePermissions").EnumerateObject();
                var ordinary = !supplemental || flags.SupplementalEnabled;
                if (buttons.Any(value => value.ValueKind != JsonValueKind.String || ordinary && buttonIds.Contains(value.GetString()!)) ||
                    pages.Any(value => value.Value.ValueKind != JsonValueKind.Array ||
                        ordinary && pageIds.Contains(value.Name) && value.Value.GetArrayLength() != 0))
                    return true;

                // 显式子页的空数组是撤权规则。启用时仍需保留，不能按空的普通授权跳过。
                return root.TryGetProperty("childPagePermissions", out var children) &&
                    (!supplemental || children.EnumerateObject().Any(value => value.Value.ValueKind != JsonValueKind.Array ||
                        flags.ChildPageGrantsEnabled && pageIds.Contains(value.Name)));
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                return true;
            }
        }
    }
}
