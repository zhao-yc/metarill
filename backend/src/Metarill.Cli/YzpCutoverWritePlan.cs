using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Metadata;

namespace Metarill.Cli;

/// <summary>把已审核的离线转换绑定原快照及目标发布目录，并编译到固定的写入字段。</summary>
internal sealed partial class YzpCutoverWritePlan
{
    private static readonly JsonSerializerOptions Json = YzpCutoverDataCommand.Json;

    internal sealed record Row(string Table, long Id, Dictionary<string, object?> Values);
    internal sealed record Grant(long Role, string Column, long Resource, string Document);
    internal sealed record Owner(string Id, string? YzAdminTypeId, string? Kind = null, int? IsQuery = null);
    internal sealed record RoleGrant(string RoleId, string YzAdminTypeId,
        string[] MenuIds, Dictionary<string, string[]> PagePermissions, string[] ButtonIds,
        Dictionary<string, JsonElement>? PageGrantDocuments = null);

    internal static IReadOnlyList<(string Column, string SnapshotKey)> LegacyPageActionFlags { get; } =
        Array.AsReadOnly<(string, string)>([("is_new", "isNew"), ("is_update", "isUpdate"), ("is_delete", "isDelete")]);

    private static readonly (string PageId, string TableId, string TableName)[] ReadOnlyIndexPages =
        [("2076977531071803393", "2076977530983813120", "config_index"),
         ("2076977554350190593", "2076977554320920576", "config_index_column")];

    private sealed record Conversion(int SchemaVersion, [property: JsonRequired] bool ReadyForApply,
        string YzProjectId, string SourceSha256, YzpCutoverDataCommand.SourceFlags PermissionFlags, MenuMetadata[] ConfigMenus,
        Owner[] TableOwners, Owner[] PageOwners, RoleGrant[] RoleGrants, string[] UnassignedCustomPageIds);

    internal required string Project { get; init; }
    internal required string PlanSha256 { get; init; }
    internal required string PublishedSha256 { get; init; }
    internal required JsonElement Source { get; init; }
    internal required YzpCutoverDataCommand.SourcePolicy Policy { get; init; }
    internal required IReadOnlyList<Row> Menus { get; init; }
    internal required IReadOnlyList<Row> Owners { get; init; }
    internal required IReadOnlyList<Grant> Grants { get; init; }
    internal required IReadOnlyList<long> Roles { get; init; }
    internal bool SwitchTemplateVersion { get; init; }
    internal IReadOnlyDictionary<(long Table, long Column, string Name), string>? LegacyColumnTypes { get; init; }
    internal MenuWorkbenchReplacement? MenuWorkbench { get; init; }
    internal IReadOnlyList<Row> WorkbenchSeeds { get; init; } = [];
    internal IReadOnlyList<PickerBinding> CopyPickerBindings { get; init; } = [];
    internal IReadOnlyList<PickerBinding> CustomPickerBindings { get; init; } = [];
    internal IReadOnlyList<PickerBinding> TemplatePickerBindings { get; init; } = [];
    internal IReadOnlyList<Row> CustomPickerSeeds { get; init; } = [];

    internal static YzpCutoverWritePlan Read(byte[] snapshot, byte[] conversion, byte[] published, bool switchTemplateVersion = false,
        bool backfillLegacyMetadata = false)
    {
        var plan = Compile(snapshot, conversion, published, switchTemplateVersion, backfillLegacyMetadata, out var review);
        return plan ?? throw new InvalidOperationException(
            $"有 {review.Issues.Length} 项发布目录差异。请用 metarill cutover publication-check 查看标识、原绑定和原因。");
    }

    internal static PublicationReview CheckPublication(byte[] snapshot, byte[] conversion, byte[] published)
    {
        _ = Compile(snapshot, conversion, published, false, false, out var review);
        return review;
    }

    private static YzpCutoverWritePlan? Compile(byte[] snapshot, byte[] conversion, byte[] published, bool switchTemplateVersion,
        bool backfillLegacyMetadata, out PublicationReview review)
    {
        using var source = JsonDocument.Parse(Utf8(snapshot));
        var policy = YzpCutoverDataCommand.ReadSourcePolicy(Encoding.UTF8.GetBytes(source.RootElement.GetRawText()));
        var plan = JsonSerializer.Deserialize<Conversion>(Utf8(conversion), Json)
            ?? throw new InvalidOperationException("接管转换计划为空。");
        if (plan.SchemaVersion != 1 || plan.ReadyForApply || plan.SourceSha256 != Digest(snapshot) ||
            plan.YzProjectId != policy.YzProjectId || plan.PermissionFlags != policy.PermissionFlags)
            throw new InvalidOperationException("接管转换与原快照的项目、规则或摘要不一致。");
        if (plan.ConfigMenus is null || plan.TableOwners is null || plan.PageOwners is null || plan.RoleGrants is null ||
            plan.UnassignedCustomPageIds is null)
            throw new InvalidOperationException("接管转换缺少完整的菜单、归属或角色材料。");
        var catalog = JsonSerializer.Deserialize<MetadataCatalog>(Utf8(published), Json);
        if (catalog is null || catalog.YzProjectId != policy.YzProjectId || catalog.DatabaseProvider != "mysql" || catalog.BackendTarget != "csharp")
            throw new InvalidOperationException("目标发布目录必须是同项目 C#／MySQL 元数据。");

        var root = source.RootElement;
        var menus = plan.ConfigMenus.ToDictionary(menu => menu.Id, StringComparer.Ordinal);
        var owners = plan.PageOwners.ToDictionary(owner => owner.Id, StringComparer.Ordinal);
        var roles = ActiveIds(root, "yzRoles");
        RequireCoverage(menus.Keys, ActiveIds(root, "configFirstMenus").Concat(ActiveIds(root, "configSecondMenus")), "菜单");
        RequireCoverage(plan.TableOwners.Select(owner => owner.Id), ActiveIds(root, "configTables"), "配置表");
        RequireCoverage(plan.PageOwners.Where(owner => owner.Kind == "GENERATED_PAGE").Select(owner => owner.Id),
            ActiveIds(root, "configPages"), "标准页");
        RequireCoverage(plan.PageOwners.Where(owner => owner.Kind == "CUSTOM_PAGE").Select(owner => owner.Id)
            .Concat(plan.UnassignedCustomPageIds), ActiveIds(root, "configCustomPages"), "自定义页");
        RequireCoverage(plan.RoleGrants.Select(role => role.RoleId), roles, "角色");

        var admins = ActiveIds(root, "yzAdminTypes").ToHashSet(StringComparer.Ordinal);
        void RequireAdmin(string? id)
        {
            if (id is null || !admins.Contains(id))
                throw new InvalidOperationException("后台归属超出原快照。");
        }
        var roleOwners = root.GetProperty("yzRoles").EnumerateArray().Where(Active)
            .ToDictionary(role => role.GetProperty("id").GetString()!, role => role.GetProperty("yzAdminTypeId").GetString(), StringComparer.Ordinal);
        foreach (var role in plan.RoleGrants)
        {
            RequireAdmin(role.YzAdminTypeId);
            if (roleOwners[role.RoleId] != role.YzAdminTypeId)
                throw new InvalidOperationException("角色的归属与原快照不一致。");
        }
        foreach (var owner in plan.PageOwners) RequireAdmin(owner.YzAdminTypeId);
        foreach (var owner in plan.TableOwners.Where(owner => owner.YzAdminTypeId is not null)) RequireAdmin(owner.YzAdminTypeId);
        ValidateOwnership(root, plan);
        foreach (var menu in menus.Values) RequireAdmin(menu.YzAdminTypeId);
        foreach (var role in plan.RoleGrants)
            if (role.MenuIds is null || role.PagePermissions is null || role.ButtonIds is null)
                throw new InvalidOperationException("角色转换缺少完整的资源类型。");
        var publicationIssues = new List<PublicationIssue>();
        var workbench = ResolveMenuWorkbench(root, plan, catalog, menus, publicationIssues);
        var picker = workbench is null ? [] : ResolveCopyPicker(root, catalog, workbench);
        var oldStandardPages = LegacyPages(root);
        var oldTables = Index(root, "configTables");
        var expectsCustomPicker = workbench is not null && oldStandardPages.ContainsKey(CustomEditorPageId);
        var customPicker = expectsCustomPicker ? ResolveCustomPicker(root, catalog, workbench!) : null;
        var removedIndexDelete = ResolveLegacyIndexDelete(plan.YzProjectId, catalog, owners, oldStandardPages, oldTables, publicationIssues);
        review = ComparePublication(root, plan, catalog, owners, workbench, picker, expectsCustomPicker, customPicker,
            Digest(conversion), Digest(published), removedIndexDelete, publicationIssues);
        if (!review.PublicationAligned) return null;
        var projectionIssues = CompareLegacyRoleProjection(root, plan);
        if (projectionIssues.Count != 0)
        {
            review = review with { Issues = projectionIssues.OrderBy(issue => issue.RoleId, StringComparer.Ordinal)
                .ThenBy(issue => issue.Resource, StringComparer.Ordinal).ThenBy(issue => issue.Id, StringComparer.Ordinal).ToArray() };
            return null;
        }

        var writes = new List<Row>();
        var publishedGlobals = catalog.ConfigTables.Where(table => switchTemplateVersion && GlobalCrossTableTarget.Declared(table))
            .ToDictionary(table => table.Id, StringComparer.Ordinal);
        foreach (var owner in plan.TableOwners.Where(owner => workbench?.LegacyTableIds.Contains(owner.Id) != true &&
                     owner.Id != workbench?.TableId))
        {
            var row = OwnerRow("config_table", owner);
            // 只采信审核目录里同项目、同实体的显式全局声明，旧表结构不用于推断访问范围。
            if (publishedGlobals.TryGetValue(owner.Id, out var table))
            {
                var old = oldTables[owner.Id];
                if (table.YzProjectId != plan.YzProjectId || table.TableName != Text(old, "tableName") ||
                    (table.IsFunctionTable == 1) != (old.TryGetProperty("isFunctionTable", out var function) && function.ToString() == "1"))
                    throw new InvalidOperationException($"全局表配置 {owner.Id} 的发布实体或项目与原快照不一致。");
                row.Values.Add("scope_kind", "global");
            }
            writes.Add(row);
        }
        foreach (var owner in plan.PageOwners)
        {
            if (workbench?.LegacyPageIds.Contains(owner.Id) == true || owner.Id == workbench?.PageId) continue;
            if (owner.Kind == "GENERATED_PAGE" && owner.IsQuery is null)
            {
                var row = OwnerRow("config_page", owner);
                foreach (var (column, key) in LegacyPageActionFlags)
                    if (IsExplicitNull(oldStandardPages[owner.Id], key)) row.Values.Add(column, 0);
                if (switchTemplateVersion && removedIndexDelete.Contains(owner.Id)) row.Values.Add("is_delete", 0);
                writes.Add(row);
            }
            else if (owner.Kind == "CUSTOM_PAGE" && owner.IsQuery is 0 or 1)
            {
                var row = OwnerRow("config_custom_page", owner);
                row.Values.Add("is_query", owner.IsQuery);
                writes.Add(row);
            }
            else throw new InvalidOperationException("页面归属计划类型无效。");
        }

        var grants = new List<Grant>();
        foreach (var role in plan.RoleGrants.OrderBy(role => Id(role.RoleId)))
        {
            var roleId = Id(role.RoleId);
            foreach (var menuId in role.MenuIds)
            {
                if (!menus.TryGetValue(menuId, out var menu) || menu.YzAdminTypeId != role.YzAdminTypeId || Empty(menu.ParentMenuId) is null)
                    throw new InvalidOperationException("角色菜单授权超出当前后台。");
                grants.Add(new(roleId, "config_menu_id", Id(menuId), "[]"));
            }
            foreach (var button in role.ButtonIds)
                grants.Add(new(roleId, "config_button_id", Id(button), "[]"));
            foreach (var (pageId, actions) in role.PagePermissions)
            {
                var owner = owners[pageId];
                var enabled = PageActions(catalog, owner, role.YzAdminTypeId, plan.YzProjectId);
                if (actions is null || actions.Distinct(StringComparer.Ordinal).Count() != actions.Length)
                    throw new InvalidOperationException($"角色 {role.RoleId} 的页面动作为空或重复。");
                var accepted = removedIndexDelete.Contains(pageId) ? actions.Where(action => action != "is_delete").ToArray() : actions;
                if (accepted.Any(action => !enabled.Contains(action)))
                    throw new InvalidOperationException($"角色 {role.RoleId} 的页面动作未在目标目录发布。");
                if (role.PageGrantDocuments?.TryGetValue(pageId, out var rule) == true)
                    grants.Add(new(roleId, "config_page_id", Id(pageId), Rule(catalog, owner, actions, accepted, rule)));
                else if (accepted.Length > 0)
                    grants.Add(new(roleId, "config_page_id", Id(pageId), JsonSerializer.Serialize(accepted.Order(StringComparer.Ordinal))));
            }
            if (role.PageGrantDocuments?.Keys.Any(page => !role.PagePermissions.ContainsKey(page)) == true)
                throw new InvalidOperationException("页面接管规则缺少对应的页面动作。");
        }
        if (grants.Select(Key).Distinct().Count() != grants.Count)
            throw new InvalidOperationException("角色授权计划包含重复对象。");
        if (workbench is not null)
        {
            foreach (var legacy in workbench.LegacyMenuIds) menus.Remove(legacy);
            menus.Add(workbench.Menu.Id, workbench.Menu);
        }
        return new()
        {
            Project = plan.YzProjectId, PlanSha256 = review.PlanSha256, PublishedSha256 = review.PublishedSha256,
            Source = root.Clone(), Policy = policy, SwitchTemplateVersion = switchTemplateVersion, MenuWorkbench = workbench,
            LegacyColumnTypes = backfillLegacyMetadata ? YzpCutoverLegacyMetadata.ReadPublishedTypes(published, plan.YzProjectId) : null,
            WorkbenchSeeds = workbench is null ? [] : BuildWorkbenchSeeds(catalog, workbench),
            CopyPickerBindings = picker!,
            CustomPickerBindings = customPicker?.Bindings ?? [],
            TemplatePickerBindings = switchTemplateVersion && plan.YzProjectId == PlatformProjectId ? ResolveTemplatePicker(root, catalog) : [],
            CustomPickerSeeds = customPicker is null ? [] :
                [.. SeedRows(catalog, "config_column", [customPicker.AdminColumn]),
                 .. SeedRows(catalog, "config_page_column", [customPicker.AdminField])],
            Menus = menus.Values.OrderBy(menu => Depth(menu, menus)).ThenBy(menu => Id(menu.Id)).Select(MenuRow).ToArray(),
            Owners = writes.OrderBy(row => row.Table, StringComparer.Ordinal).ThenBy(row => row.Id).ToArray(),
            Grants = grants.OrderBy(grant => grant.Role).ThenBy(grant => grant.Column, StringComparer.Ordinal).ThenBy(grant => grant.Resource).ToArray(),
            Roles = roles.Select(Id).Order().ToArray(),
        };
    }

    /// <summary>后台更新只沿原一级菜单推导，避免离线计划改写无关后台归属。</summary>
    private static void ValidateOwnership(JsonElement source, Conversion plan)
    {
        var roots = source.GetProperty("configFirstMenus").EnumerateArray().Where(Active)
            .ToDictionary(row => row.GetProperty("id").GetString()!, row => row.GetProperty("yzAdminTypeId").GetString(), StringComparer.Ordinal);
        Check("configTables", plan.TableOwners);
        Check("configPages", plan.PageOwners.Where(owner => owner.Kind == "GENERATED_PAGE"));
        Check("configCustomPages", plan.PageOwners.Where(owner => owner.Kind == "CUSTOM_PAGE")
            .Concat(plan.UnassignedCustomPageIds.Select(id => new Owner(id, null))));

        void Check(string field, IEnumerable<Owner> owners)
        {
            var rows = source.GetProperty(field).EnumerateArray().Where(Active)
                .ToDictionary(row => row.GetProperty("id").GetString()!, StringComparer.Ordinal);
            foreach (var owner in owners)
            {
                var row = rows[owner.Id];
                var parent = row.TryGetProperty("configFirstMenuId", out var value) ? value.GetString() : null;
                if (string.IsNullOrWhiteSpace(parent) ? owner.YzAdminTypeId is not null :
                    !roots.TryGetValue(parent, out var admin) || admin != owner.YzAdminTypeId)
                    throw new InvalidOperationException($"配置 {owner.Id} 的后台归属与原一级目录不一致。");
            }
        }
    }

    /// <summary>只接管两张已确认的索引详情。原表、发布表或只读状态不符时停止，避免迁移其他页面的删除开关和授权。</summary>
    private static HashSet<string> ResolveLegacyIndexDelete(string project, MetadataCatalog catalog,
        IReadOnlyDictionary<string, Owner> owners, IReadOnlyDictionary<string, JsonElement> oldPages,
        IReadOnlyDictionary<string, JsonElement> oldTables, List<PublicationIssue> issues)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (project != PlatformProjectId) return result;
        foreach (var (pageId, tableId, tableName) in ReadOnlyIndexPages)
        {
            if (!oldPages.TryGetValue(pageId, out var old)) continue;
            if (Text(old, "configTableId") != tableId || !oldTables.TryGetValue(tableId, out var oldTable) ||
                Text(oldTable, "tableName") != tableName ||
                oldTable.TryGetProperty("isFunctionTable", out var legacyFunction) && legacyFunction.ToString() == "1" ||
                !catalog.ConfigTables.Any(table => table.Id == tableId && table.YzProjectId == project &&
                    table.TableName == tableName && table.IsFunctionTable == 0) ||
                !catalog.ConfigPages.Any(page => page.Id == pageId && page.YzProjectId == project &&
                    page.YzAdminTypeId == owners[pageId].YzAdminTypeId && page.ConfigTableId == tableId &&
                    page.IsNew == 0 && page.IsSave == 0 && page.IsDelete == 0 && !PageUpdatePolicy.CanUpdate(page)))
            {
                issues.Add(new("page", pageId, "read-only-index-binding-changed", OriginalTargetId: tableId, Action: "is_delete"));
                continue;
            }
            if (old.TryGetProperty("isDelete", out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var flag) && flag == 1)
                result.Add(pageId);
        }
        return result;
    }

    /// <summary>先校验完整旧规则，再移除已停用的动作及其继承来源，保留显式空覆盖的语义。</summary>
    private static string Rule(MetadataCatalog catalog, Owner owner, string[] originalActions, string[] actions, JsonElement rule)
    {
        if (owner.Kind != "GENERATED_PAGE" || rule.ValueKind != JsonValueKind.Object || rule.EnumerateObject().Count() != 3 ||
            !rule.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String || schema.GetString() != "metarill.yzp-page.v1" ||
            !rule.TryGetProperty("actions", out var values) || !JsonElement.DeepEquals(values, JsonSerializer.SerializeToElement(originalActions)))
            throw new InvalidOperationException("接管页面规则与已审核动作不一致。");
        if (rule.TryGetProperty("childOverride", out var child) && child.ValueKind == JsonValueKind.True &&
            catalog.ConfigChildren.Any(item => item.TryGetProperty("childConfigPageId", out var id) && id.ToString() == owner.Id))
            return JsonSerializer.Serialize(new { schema = "metarill.yzp-page.v1", actions, childOverride = true });
        if (rule.TryGetProperty("childSourceActions", out var sources) && sources.ValueKind == JsonValueKind.Array &&
            sources.EnumerateArray().All(action => action.ValueKind == JsonValueKind.String && originalActions.Contains(action.GetString(), StringComparer.Ordinal)))
            return JsonSerializer.Serialize(new
            {
                schema = "metarill.yzp-page.v1", actions,
                childSourceActions = sources.EnumerateArray().Select(action => action.GetString())
                    .Where(action => actions.Contains(action, StringComparer.Ordinal)).ToArray(),
            });
        throw new InvalidOperationException("接管页面规则缺少已发布的父子关系或携带额外的继承动作。");
    }

    private static HashSet<string> PageActions(MetadataCatalog catalog, Owner owner, string admin, string project)
    {
        if (admin != owner.YzAdminTypeId) throw new InvalidOperationException("页面授权超出角色后台。");
        if (owner.Kind == "CUSTOM_PAGE")
        {
            var custom = catalog.ConfigCustomPages.SingleOrDefault(page => page.Id == owner.Id &&
                page.YzProjectId == project && page.YzAdminTypeId == admin && page.IsQuery == owner.IsQuery)
                ?? throw new InvalidOperationException($"自定义页 {owner.Id} 未以相同的归属及查询开关发布。");
            var actions = new HashSet<string>(StringComparer.Ordinal);
            if (custom.IsQuery == 1) actions.Add("is_query");
            if (custom.IsNew == 1) actions.Add("is_new");
            if (custom.IsUpdate == 1) actions.Add("is_update");
            if (custom.IsDelete == 1) actions.Add("is_delete");
            if (custom.IsExport == 1) actions.Add("is_export");
            return actions;
        }
        var page = catalog.ConfigPages.SingleOrDefault(page => page.Id == owner.Id && page.YzProjectId == project && page.YzAdminTypeId == admin)
            ?? throw new InvalidOperationException($"页面 {owner.Id} 未以相同的项目和后台发布。");
        var table = catalog.ConfigTables.Single(table => table.Id == page.ConfigTableId);
        var result = new HashSet<string>(StringComparer.Ordinal) { "is_query", "is_all" };
        if (page.IsNew == 1) result.Add("is_new");
        if (PageUpdatePolicy.CanUpdate(page)) result.Add("is_update");
        if (page.IsDelete == 1) result.Add("is_delete");
        if (PageExcelPolicy.CanExport(page)) result.Add("is_export");
        if (PageExcelPolicy.SupportsRecordTransfer(table) && page.IsCopy == 1) result.Add("is_copy");
        if (PageExcelPolicy.SupportsRecordTransfer(table) && PageExcelPolicy.CanImport(page)) result.Add("is_import");
        return result;
    }

    private static Row OwnerRow(string table, Owner owner) =>
        new(table, Id(owner.Id), new() { ["yz_admin_type_id"] = OptionalId(owner.YzAdminTypeId) });

    /// <summary>原 V8 的 NULL 开关等效关闭，旧快照缺键时保持未采集状态。</summary>
    private static bool IsExplicitNull(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Null;

    internal static IReadOnlyDictionary<string, JsonElement> LegacyPages(JsonElement source) => Index(source, "configPages");
    internal static IReadOnlyDictionary<string, JsonElement> LegacyPageFields(JsonElement source) => Index(source, "configPageColumns");
    internal static IReadOnlyDictionary<string, JsonElement> LegacyColumns(JsonElement source) => Index(source, "configColumns");

    internal static int? LegacyPageActionValue(JsonElement page, string key)
    {
        var value = page.GetProperty(key);
        return value.ValueKind == JsonValueKind.Null ? null : value.GetInt32();
    }

    private static Row MenuRow(MenuMetadata menu)
    {
        var values = new Dictionary<string, object?>
        {
            ["yz_project_id"] = Id(menu.YzProjectId), ["yz_admin_type_id"] = Id(menu.YzAdminTypeId),
            ["parent_menu_id"] = OptionalId(menu.ParentMenuId), ["name"] = menu.Name, ["kind"] = menu.Kind,
            ["config_page_id"] = OptionalId(menu.ConfigPageId), ["config_custom_page_id"] = OptionalId(menu.ConfigCustomPageId),
            ["navigate_url"] = menu.NavigateUrl, ["sort_no"] = menu.SortNo, ["icon_name"] = menu.IconName,
            ["is_hidden"] = menu.IsHidden, ["is_show_count"] = menu.IsShowCount, ["visible_scheme"] = menu.VisibleScheme,
        };
        foreach (var (json, sql) in new[] { ("insertTime", "insert_time"), ("updateTime", "update_time"),
            ("insertManagerId", "insert_manager_id"), ("updateManagerId", "update_manager_id"),
            ("insertManagerRealName", "insert_manager_real_name"), ("updateManagerRealName", "update_manager_real_name") })
        {
            if (!menu.Extra.TryGetValue(json, out var value) || value.ValueKind == JsonValueKind.Null) continue;
            values[sql] = sql.EndsWith("_time", StringComparison.Ordinal) ? value.GetDateTime() :
                sql.EndsWith("_id", StringComparison.Ordinal) ? AuditId(value.GetString()) : value.GetString();
        }
        return new("config_menu", Id(menu.Id), values);
    }

    private static int Depth(MenuMetadata menu, IReadOnlyDictionary<string, MenuMetadata> menus)
    {
        var depth = 0;
        while (Empty(menu.ParentMenuId) is { } parent)
        {
            if (++depth > 2 || !menus.TryGetValue(parent, out var group) || group.YzAdminTypeId != menu.YzAdminTypeId || group.Kind != "DIRECTORY")
                throw new InvalidOperationException("菜单树存在循环、跨后台或超出三级的归属。");
            menu = group;
        }
        return depth;
    }

    private static void RequireCoverage(IEnumerable<string> actual, IEnumerable<string> source, string label)
    {
        if (!actual.Order(StringComparer.Ordinal).SequenceEqual(source.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw new InvalidOperationException($"接管计划的{label}范围与原快照不一致。");
    }

    private static IEnumerable<string> ActiveIds(JsonElement root, string table) =>
        root.GetProperty(table).EnumerateArray().Where(Active).Select(row => row.GetProperty("id").GetString()!);
    private static bool Active(JsonElement row) => !row.TryGetProperty("deleteNo", out var deleted) || deleted.ValueKind == JsonValueKind.Null;
    private static string? Empty(string? id) => string.IsNullOrEmpty(id) ? null : id;
    private static long? OptionalId(string? id) => Empty(id) is { } value ? Id(value) : null;
    private static long? AuditId(string? id) => string.IsNullOrWhiteSpace(id) ? null :
        long.TryParse(id, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value :
        throw new InvalidOperationException("原菜单审计标识无法按 BIGINT 保留。");
    internal static long Id(string id) => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
        value > 0 && value.ToString(CultureInfo.InvariantCulture) == id
            ? value : throw new InvalidOperationException("接管计划含无效 BIGINT 标识。");
    internal static (long, string, long) Key(Grant grant) => (grant.Role, grant.Column, grant.Resource);
    internal static string Digest(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));
    private static string Utf8(byte[] bytes) => Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
}
