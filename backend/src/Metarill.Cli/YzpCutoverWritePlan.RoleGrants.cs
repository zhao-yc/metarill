using System.Text;
using System.Text.Json;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverWritePlan
{
    private static readonly HashSet<string> LegacyRoleActions = new(StringComparer.Ordinal)
    {
        "is_all", "is_query", "is_new", "is_update", "is_delete", "is_export", "is_copy", "is_import",
    };

    private sealed record LegacyRoleDocument(string[] MenuIds, string[] ButtonIds,
        Dictionary<string, string[]> Pages, Dictionary<string, string[]> Children);

    private sealed record ExpectedRoleRule(bool ChildOverride, HashSet<string> ChildSourceActions);

    /// <summary>按原 V8 授权文档核对转换结果，包括同角色的补充授权和显式空子页覆盖。</summary>
    private static IReadOnlyCollection<PublicationIssue> CompareLegacyRoleProjection(JsonElement source, Conversion conversion)
    {
        if (!source.TryGetProperty("yzRolePermissions", out _)) return [];
        var issues = new List<PublicationIssue>();
        var flags = conversion.PermissionFlags;
        var roles = Index(source, "yzRoles");
        var primary = ReadDocuments("yzRolePermissions", supplemental: false);
        var supplements = flags.SupplementalEnabled || flags.ChildPageGrantsEnabled
            ? ReadDocuments("yzRolePageGrants", supplemental: true)
            : new Dictionary<string, LegacyRoleDocument>(StringComparer.Ordinal);
        if (issues.Count != 0) return issues;

        var standardPages = LegacyPages(source);
        IEnumerable<JsonElement> links = source.TryGetProperty("configChildren", out _) ? Index(source, "configChildren").Values : [];
        var parents = links
            .Select(row => (Parent: Text(row, "parentConfigPageId"), Child: Text(row, "childConfigPageId")))
            .Where(pair => SupportsRoleActions(pair.Parent) && SupportsRoleActions(pair.Child))
            .ToLookup(pair => pair.Child!, pair => pair.Parent!, StringComparer.Ordinal);
        var menus = conversion.ConfigMenus.ToDictionary(menu => menu.Id, StringComparer.Ordinal);
        var menusByAdmin = conversion.ConfigMenus.ToLookup(menu => menu.YzAdminTypeId, StringComparer.Ordinal);

        foreach (var role in conversion.RoleGrants)
        {
            if (Text(roles[role.RoleId], "yzAdminTypeId") != role.YzAdminTypeId)
            {
                Changed("role", role.RoleId, "yz_admin_type_id");
                continue;
            }
            var original = primary.GetValueOrDefault(role.RoleId);
            var supplement = supplements.GetValueOrDefault(role.RoleId);
            var childRules = flags.ChildPageGrantsEnabled ? supplement?.Children : null;
            var directSupplement = flags.SupplementalEnabled ? supplement : null;
            var pages = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var rules = new Dictionary<string, ExpectedRoleRule>(StringComparer.Ordinal);

            MergeActions(original?.Pages);
            MergeActions(directSupplement?.Pages);
            foreach (var (page, actions) in pages)
            {
                if (!standardPages.ContainsKey(page) || childRules?.ContainsKey(page) == true) continue;
                var sources = ActionSet(original?.Pages.GetValueOrDefault(page));
                if (!sources.SetEquals(actions)) rules.Add(page, new(false, sources));
            }
            foreach (var (page, actions) in childRules ?? [])
            {
                pages[page] = ActionSet(actions);
                rules[page] = new(true, ActionSet(null));
            }

            var expectedMenus = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in original?.MenuIds ?? [])
                if (!flags.RegisteredMenuUsesPagePermission || menus.GetValueOrDefault(id)?.Kind == "DIRECTORY")
                    expectedMenus.Add(id);
            foreach (var menu in menusByAdmin[role.YzAdminTypeId])
            {
                if (menu.Kind == "DIRECTORY" || !flags.RegisteredMenuUsesPagePermission && menu.Kind == "GENERATED_PAGE" ||
                    (menu.ConfigPageId ?? menu.ConfigCustomPageId) is not { } page)
                    continue;
                var inherited = flags.ChildPageGrantsEnabled && menu.Kind == "GENERATED_PAGE" &&
                    childRules?.ContainsKey(page) != true && parents[page].Any(parent =>
                        CanQuery(childRules?.GetValueOrDefault(parent) ?? original?.Pages.GetValueOrDefault(parent)));
                if (CanQuery(pages.GetValueOrDefault(page)) || inherited) expectedMenus.Add(menu.Id);
            }

            CompareResources("menu", expectedMenus, role.MenuIds);
            CompareResources("button", (original?.ButtonIds ?? []).Concat(directSupplement?.ButtonIds ?? []), role.ButtonIds);
            foreach (var page in pages.Keys.Union(role.PagePermissions.Keys, StringComparer.Ordinal))
            {
                // 无动作且无显式规则的空投影不会写入权限表。
                var planned = role.PagePermissions.GetValueOrDefault(page);
                if (pages.TryGetValue(page, out var expected) ? planned is null || !expected.SetEquals(planned) : planned?.Length > 0)
                    Changed("page", page, "actions");
            }
            foreach (var page in rules.Keys.Union(role.PageGrantDocuments?.Keys ?? Enumerable.Empty<string>(), StringComparer.Ordinal))
            {
                if (!rules.TryGetValue(page, out var expected) ||
                    role.PageGrantDocuments?.TryGetValue(page, out var planned) != true ||
                    !MatchesRoleRule(expected, planned))
                    Changed("page-grant-rule", page, "page_grant_document");
            }

            void MergeActions(Dictionary<string, string[]>? document)
            {
                foreach (var (page, actions) in document ?? [])
                {
                    if (actions.Length == 0) continue;
                    if (!pages.TryGetValue(page, out var set)) pages.Add(page, set = ActionSet(null));
                    set.UnionWith(actions);
                }
            }

            void CompareResources(string resource, IEnumerable<string> expected, IEnumerable<string> planned)
            {
                var difference = ActionSet(expected);
                difference.SymmetricExceptWith(planned);
                foreach (var resourceId in difference) Changed(resource, resourceId, null);
            }

            void Changed(string resource, string id, string? action) =>
                issues.Add(new(resource, id, "legacy-role-projection-changed", RoleId: role.RoleId, Action: action));
        }
        return issues;

        bool SupportsRoleActions(string? id) => id is not null && standardPages.TryGetValue(id, out var page) &&
            (!page.TryGetProperty("type", out _) || LegacyPageActionValue(page, "type") is not (1 or 2));

        Dictionary<string, LegacyRoleDocument> ReadDocuments(string collection, bool supplemental)
        {
            var result = new Dictionary<string, LegacyRoleDocument>(StringComparer.Ordinal);
            if (!source.TryGetProperty(collection, out var rows)) return result;
            foreach (var row in rows.EnumerateArray().Where(Active))
            {
                if (!supplemental && !string.IsNullOrWhiteSpace(Text(row, "configSecondMenuId"))) continue;
                var roleId = Text(row, "yzRoleId");
                try
                {
                    if (roleId is not null && roles.ContainsKey(roleId) && !result.ContainsKey(roleId))
                    {
                        result.Add(roleId, ReadLegacyRoleDocument(row, supplemental));
                        continue;
                    }
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
                {
                    // 报告定位信息，避免将旧授权原文写入预检回执。
                }
                issues.Add(new("role-permission-document", Text(row, "id") ?? roleId ?? collection,
                    "legacy-role-document-invalid", RoleId: roleId));
            }
            return result;
        }
    }

    /// <summary>只读取可确认的 V8 文档，普通和补充授权共用同一套结构检查。</summary>
    private static LegacyRoleDocument ReadLegacyRoleDocument(JsonElement row, bool supplemental)
    {
        var json = Text(row, "permissionValues");
        if (json is null || Encoding.UTF8.GetByteCount(json) > 65535) throw new FormatException();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var hasChildren = root.TryGetProperty("childPagePermissions", out var children);
        if (!HasProperties(root, hasChildren ? ["schema", "version", "menuIds", "buttonIds", "pagePermissions", "childPagePermissions"]
                : ["schema", "version", "menuIds", "buttonIds", "pagePermissions"]) ||
            root.GetProperty("schema").GetString() != "yzp.permission.v8" || root.GetProperty("version").GetInt32() != 1 ||
            hasChildren && !supplemental)
            throw new FormatException();
        var menuIds = ReadIds(root.GetProperty("menuIds"));
        if (supplemental && menuIds.Length != 0) throw new FormatException();
        return new(menuIds, ReadIds(root.GetProperty("buttonIds")), ReadPages(root.GetProperty("pagePermissions")),
            hasChildren ? ReadPages(children) : new(StringComparer.Ordinal));

        static string[] ReadIds(JsonElement value)
        {
            var ids = ReadStrings(value);
            foreach (var id in ids) _ = Id(id);
            return ids;
        }

        static Dictionary<string, string[]> ReadPages(JsonElement value)
        {
            var pages = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var page in value.EnumerateObject())
            {
                _ = Id(page.Name);
                var actions = ReadStrings(page.Value);
                if (!actions.All(LegacyRoleActions.Contains) || !pages.TryAdd(page.Name, actions)) throw new FormatException();
            }
            return pages;
        }
    }

    /// <summary>核对决定子页继承的结构，并与普通授权动作校验互补。</summary>
    private static bool MatchesRoleRule(ExpectedRoleRule expected, JsonElement planned)
    {
        var key = expected.ChildOverride ? "childOverride" : "childSourceActions";
        if (planned.ValueKind != JsonValueKind.Object || !HasProperties(planned, ["schema", "actions", key]) ||
            planned.GetProperty("schema").ValueKind != JsonValueKind.String || planned.GetProperty("schema").GetString() != "metarill.yzp-page.v1")
            return false;
        var value = planned.GetProperty(key);
        return expected.ChildOverride ? value.ValueKind == JsonValueKind.True :
            value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) &&
            expected.ChildSourceActions.SetEquals(ReadStrings(value));
    }

    private static bool HasProperties(JsonElement value, string[] expected)
    {
        var actual = value.EnumerateObject().Select(property => property.Name).ToArray();
        return actual.Length == expected.Length && ActionSet(actual).SetEquals(expected);
    }

    private static string[] ReadStrings(JsonElement value) =>
        value.EnumerateArray().Select(item => item.GetString() ?? throw new FormatException()).ToArray();

    private static HashSet<string> ActionSet(IEnumerable<string>? items) => new(items ?? [], StringComparer.Ordinal);

    private static bool CanQuery(IEnumerable<string>? actions) =>
        actions?.Any(action => action is "is_query" or "is_all") == true;
}
