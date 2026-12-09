using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverWritePlan
{
    internal sealed record PublicationIssue(string Resource, string Id, string Reason,
        string? OriginalParentId = null, string? OriginalTargetId = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RoleId = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Action = null);
    internal sealed record PublicationReplacement(string[] LegacyMenuIds, string MenuId, string PageId);

    internal sealed record PublicationReview(string Project, string SourceSha256, string PlanSha256, string PublishedSha256,
        int MenuCount, PublicationIssue[] Issues, PublicationReplacement? WorkbenchReplacement, int CopyPickerBindingCount,
        int CustomPickerBindingCount, int CustomPickerSeedCount)
    {
        public bool PublicationAligned => Issues.Length == 0;
    }

    /// <summary>核对引用资源及留用选择页的发布配置，预检和正式写入共用同一套校验。</summary>
    private static PublicationReview ComparePublication(JsonElement source, Conversion plan, MetadataCatalog catalog,
        IReadOnlyDictionary<string, Owner> owners, MenuWorkbenchReplacement? workbench, IReadOnlyList<PickerBinding>? picker,
        bool expectsCustomPicker, CustomPickerPlan? customPicker, string planSha256, string publishedSha256,
        IReadOnlySet<string> removedIndexDelete, IReadOnlyList<PublicationIssue> preliminaryIssues)
    {
        var issues = new List<PublicationIssue>(preliminaryIssues);
        if (picker is null)
            issues.Add(new("copy-menu-picker", PlatformTableCopy.MenuPageId, "binding-changed"));
        if (expectsCustomPicker && customPicker is null)
            issues.Add(new("custom-menu-picker", CustomEditorPageId, "binding-changed"));
        var referencedPages = new HashSet<string>(StringComparer.Ordinal);
        var parentsWithChildren = new HashSet<string>(StringComparer.Ordinal);
        var releasedAdmins = catalog.YzAdminTypes.ToDictionary(admin => admin.Id, StringComparer.Ordinal);
        var activeAdmins = plan.ConfigMenus.Select(menu => menu.YzAdminTypeId)
            .Concat(plan.RoleGrants.Select(role => role.YzAdminTypeId))
            .Concat(plan.TableOwners.Concat(plan.PageOwners).Select(owner => owner.YzAdminTypeId).OfType<string>());
        foreach (var admin in activeAdmins.Distinct(StringComparer.Ordinal))
        {
            if (!releasedAdmins.TryGetValue(admin, out var released))
                issues.Add(new("admin-type", admin, "not-published"));
            else if (released.YzProjectId != plan.YzProjectId)
                issues.Add(new("admin-type", admin, "binding-changed"));
        }
        var oldTables = Index(source, "configTables");
        var oldPages = LegacyPages(source);
        var oldCustom = Index(source, "configCustomPages");
        var oldRoots = Index(source, "configFirstMenus");
        var oldBranches = Index(source, "configSecondMenus");
        var oldMenus = oldRoots.Concat(oldBranches)
            .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        var releasedMenus = catalog.ConfigMenus.ToDictionary(menu => menu.Id, StringComparer.Ordinal);
        foreach (var menu in plan.ConfigMenus)
        {
            if (workbench?.LegacyMenuIds.Contains(menu.Id) == true) continue;
            var original = oldMenus[menu.Id];
            if (!CompareMenuSourceBinding(menu, original)) continue;
            var target = Empty(menu.ConfigPageId) ?? Empty(menu.ConfigCustomPageId);
            if (target is not null)
                RequirePage(target, menu.YzAdminTypeId, Empty(menu.ConfigCustomPageId) is not null ? "CUSTOM_PAGE" : "GENERATED_PAGE");
            if (!releasedMenus.TryGetValue(menu.Id, out var released))
                issues.Add(new("menu", menu.Id, "not-published", Empty(menu.ParentMenuId), target));
            else if (menu.YzProjectId != plan.YzProjectId || released.YzProjectId != menu.YzProjectId ||
                released.YzAdminTypeId != menu.YzAdminTypeId || released.Kind != menu.Kind ||
                Empty(released.ParentMenuId) != Empty(menu.ParentMenuId) ||
                Empty(released.ConfigPageId) != Empty(menu.ConfigPageId) ||
                Empty(released.ConfigCustomPageId) != Empty(menu.ConfigCustomPageId))
                issues.Add(new("menu", menu.Id, "binding-changed", Empty(menu.ParentMenuId), target));
            else
                CompareMenuBehavior(menu, released, original, target);
        }

        var sourceButtons = Index(source, "configButtons");
        var releasedButtons = catalog.ConfigButtons.ToDictionary(button => Text(button, "id") ?? "", StringComparer.Ordinal);
        var checkedButtons = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in plan.RoleGrants)
        {
            foreach (var id in role.PagePermissions.Keys) RequirePage(id, role.YzAdminTypeId);
            foreach (var id in role.ButtonIds)
            {
                if (!sourceButtons.TryGetValue(id, out var old))
                    throw new InvalidOperationException($"按钮 {id} 缺少有效的原配置。");
                var page = Text(old, "configPageId");
                var custom = Text(old, "configCustomPageId");
                if ((page is null) == (custom is null))
                    throw new InvalidOperationException($"按钮 {id} 的原页面绑定不唯一。");
                var target = (page ?? custom)!;
                RequirePage(target, role.YzAdminTypeId, custom is not null ? "CUSTOM_PAGE" : "GENERATED_PAGE");
                if (!checkedButtons.Add(id)) continue;
                if (!releasedButtons.TryGetValue(id, out var published))
                    issues.Add(new("button", id, "not-published", OriginalTargetId: target));
                else if (Text(published, "configPageId") != page || Text(published, "configCustomPageId") != custom ||
                         Text(published, "yzProjectId") != plan.YzProjectId)
                    issues.Add(new("button", id, "binding-changed", OriginalTargetId: target));
                else CompareButtonSettings(id, target, old, published);
            }
        }

        // 管理员可使用未直接出现在普通角色授权中的已发布按钮，仍须核对已有配置。
        foreach (var (id, old) in sourceButtons)
        {
            if (checkedButtons.Contains(id) || !releasedButtons.TryGetValue(id, out var published) ||
                Text(published, "yzProjectId") != plan.YzProjectId) continue;
            var page = Text(old, "configPageId");
            var custom = Text(old, "configCustomPageId");
            if ((page ?? custom) is not { } target || !owners.TryGetValue(target, out var owner) || owner.YzAdminTypeId is null)
                continue;
            if (Text(published, "configPageId") != page || Text(published, "configCustomPageId") != custom)
                issues.Add(new("button", id, "binding-changed", OriginalTargetId: target));
            else CompareButtonSettings(id, target, old, published);
        }

        var replacedPicker = picker is { Count: > 0 } ? PlatformTableCopy.MenuPageId : null;
        var releasedTables = catalog.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var releasedPages = catalog.ConfigPages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        var releasedCustom = catalog.ConfigCustomPages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        CompareChildLinks();
        if (customPicker is not null)
        {
            var oldDirectories = Index(source, "configFirstMenus");
            var convertedMenus = plan.ConfigMenus.ToDictionary(menu => menu.Id, StringComparer.Ordinal);
            // 业务记录保留原目录 ID。新目录必须仍在该项目及其原后台，不能指向另一个层级。
            foreach (var (id, row) in oldCustom)
            {
                var directory = Text(row, "configFirstMenuId");
                if (directory is not null && (!oldDirectories.TryGetValue(directory, out var old) ||
                    !convertedMenus.TryGetValue(directory, out var converted) || converted.Kind != "DIRECTORY" ||
                    Empty(converted.ParentMenuId) is not null || converted.YzProjectId != plan.YzProjectId ||
                    converted.YzAdminTypeId != Text(old, "yzAdminTypeId")))
                    issues.Add(new("custom-page-directory", id, "binding-changed", OriginalTargetId: directory));
            }
        }
        // 独立选择页可能只被字段引用。按原类型识别留用选择页，已审核的替换选择器继续走专用检查。
        var retainedSelectionPages = oldPages.Where(item => item.Key != replacedPicker && releasedPages.ContainsKey(item.Key) &&
            item.Value.TryGetProperty("type", out _) && LegacyPageActionValue(item.Value, "type") is 1 or 2).Select(item => item.Key);
        foreach (var id in referencedPages.Union(retainedSelectionPages, StringComparer.Ordinal))
        {
            var owner = owners[id];
            if (owner.Kind == "CUSTOM_PAGE")
            {
                var path = Text(oldCustom[id], "pagePath");
                var reason = !releasedCustom.TryGetValue(id, out var page) ? "not-published" :
                    page.YzProjectId != plan.YzProjectId || page.YzAdminTypeId != owner.YzAdminTypeId ||
                    page.IsQuery != owner.IsQuery ? "binding-changed" :
                    path is null || path.TrimStart('/') != page.PagePath?.TrimStart('/') ? "path-changed" : null;
                if (reason is not null)
                    issues.Add(new("custom-page", id, reason));
                else
                    ComparePageActions(owner, oldCustom[id]);
                continue;
            }

            var tableId = Text(oldPages[id], "configTableId");
            if (tableId is null || !oldTables.TryGetValue(tableId, out var oldTable))
                throw new InvalidOperationException($"页面 {id} 缺少有效的原表绑定。");
            if (!releasedPages.TryGetValue(id, out var standard))
                issues.Add(new("page", id, "not-published", OriginalTargetId: tableId));
            else if (standard.YzProjectId != plan.YzProjectId || standard.YzAdminTypeId != owner.YzAdminTypeId ||
                     standard.ConfigTableId != tableId)
                issues.Add(new("page", id, "binding-changed", OriginalTargetId: tableId));
            else if (!releasedTables.TryGetValue(tableId, out var table) || table.YzProjectId != plan.YzProjectId ||
                     table.TableName != Text(oldTable, "tableName") ||
                     (table.IsFunctionTable == 1) != (oldTable.TryGetProperty("isFunctionTable", out var function) && function.ToString() == "1"))
                issues.Add(new("page", id, "table-changed", OriginalTargetId: tableId));
            else
            {
                CompareStandardPageEntry(oldPages[id], standard, hasBusinessList: table.IsFunctionTable != 1);
                ComparePageActions(owner, oldPages[id], standard, legacyCanTransfer: table.IsFunctionTable != 1);
            }
        }

        CompareRetainedTableSettings();
        CompareRetainedPageSettings();
        CompareRetainedSelectionLinks();
        CompareRetainedPageFieldRules();
        return new(plan.YzProjectId, plan.SourceSha256, planSha256, publishedSha256, plan.ConfigMenus.Length,
            issues.OrderBy(issue => issue.Resource, StringComparer.Ordinal).ThenBy(issue => issue.Id, StringComparer.Ordinal)
                .ThenBy(issue => issue.RoleId, StringComparer.Ordinal).ThenBy(issue => issue.Reason, StringComparer.Ordinal)
                .ThenBy(issue => issue.Action, StringComparer.Ordinal).ToArray(),
            workbench is null ? null : new(workbench.LegacyMenuIds, workbench.Menu.Id, workbench.PageId), picker?.Count ?? 0,
            customPicker?.Bindings.Count(binding => binding.Legacy.Count != 0) ?? 0, customPicker is null ? 0 : 2);

        // 单表计划应保留旧两表的上一级、所在后台和页面身份，不能只证明转换与发布一致。
        bool CompareMenuSourceBinding(MenuMetadata menu, JsonElement old)
        {
            var root = oldRoots.ContainsKey(menu.Id);
            var firstId = root ? menu.Id : Text(old, "configFirstMenuId");
            var nestedParent = root ? null : Text(old, "parentConfigSecondMenuId");
            var parent = root ? null : nestedParent ?? firstId;
            var parentCaptured = root || old.TryGetProperty("configFirstMenuId", out _) ||
                old.TryGetProperty("parentConfigSecondMenuId", out _);
            var hasGenerated = old.TryGetProperty("configPageId", out _);
            var hasCustom = old.TryGetProperty("configCustomPageId", out _);
            var generated = Text(old, "configPageId");
            var custom = Text(old, "configCustomPageId");
            var count = issues.Count;

            var validNestedParent = nestedParent is null || nestedParent != menu.Id &&
                oldBranches.TryGetValue(nestedParent, out var directory) && Text(directory, "configFirstMenuId") == firstId &&
                Text(directory, "parentConfigSecondMenuId") is null &&
                Text(directory, "configPageId") is null && Text(directory, "configCustomPageId") is null;
            if (parentCaptured && (parent != Empty(menu.ParentMenuId) || firstId is null || !oldRoots.ContainsKey(firstId) || !validNestedParent))
                Changed("parent_menu_id");
            if (firstId is not null && oldRoots.TryGetValue(firstId, out var first) &&
                Text(first, "yzAdminTypeId") != menu.YzAdminTypeId)
                Changed("yz_admin_type_id");
            if ((root || hasGenerated) && generated != Empty(menu.ConfigPageId))
                Changed("config_page_id");
            if ((root || hasCustom) && custom != Empty(menu.ConfigCustomPageId))
                Changed("config_custom_page_id");
            if (root || generated is not null || custom is not null || hasGenerated && hasCustom)
            {
                var kind = generated is not null ? "GENERATED_PAGE" : custom is not null ? "CUSTOM_PAGE" : "DIRECTORY";
                if (menu.Kind != kind) Changed("kind");
            }
            if (generated is not null && Text(old, "configTableId") is { } tableId &&
                oldPages.TryGetValue(generated, out var page) && Text(page, "configTableId") != tableId)
                Changed("config_table_id");
            return issues.Count == count;

            void Changed(string field) => issues.Add(new("menu", menu.Id, "legacy-menu-binding-changed",
                parent, generated ?? custom, Action: field));
        }

        // 既核对转换要写回的值，也核对发布菜单的实际导航设置。差异只报告标识和字段。
        void CompareMenuBehavior(MenuMetadata menu, MenuMetadata released, JsonElement old, string? target)
        {
            if (old.TryGetProperty("name", out _))
                CompareText("name", "name", menu.Name, released.Name);
            CompareText("iconName", "icon_name", menu.IconName, released.IconName);
            CompareText("visibleScheme", "visible_scheme", menu.VisibleScheme, released.VisibleScheme);
            if (menu.SortNo != released.SortNo ||
                old.TryGetProperty("sortNo", out var order) && LegacyIntegerSetting(order, defaultValue: 0, allowEmpty: true) != menu.SortNo)
                Changed("sort_no");

            var expectedHidden = Empty(menu.ParentMenuId) is null && LegacyMenuFlag("isHidden") ? 1 : 0;
            if (menu.IsHidden != expectedHidden || released.IsHidden != expectedHidden) Changed("is_hidden");
            var expectedCount = LegacyMenuFlag("isShowCount") ? 1 : 0;
            if (menu.IsShowCount != expectedCount || released.IsShowCount != expectedCount) Changed("is_show_count");

            if (target is null || OriginalMenuPath(menu, target) is not { } path) return;
            var original = new MenuMetadata { Kind = menu.Kind, NavigateUrl = Text(old, "navigateUrl") }.MatchTargetRoute(path);
            if (original is null || menu.MatchTargetRoute(path) != original || released.MatchTargetRoute(path) != original)
                Changed("navigate_url");

            bool LegacyMenuFlag(string key) => old.TryGetProperty(key, out var value) && value.ToString() == "1";

            void CompareText(string key, string column, string? planned, string? published)
            {
                if (Empty(planned) != Empty(published) || old.TryGetProperty(key, out _) && Text(old, key) != Empty(planned))
                    Changed(column);
            }

            void Changed(string field) => issues.Add(new("menu", menu.Id, "legacy-menu-setting-changed",
                Empty(menu.ParentMenuId), target, Action: field));
        }

        // 原短路由、绝对页路径及其查询参数按同一页面绑定归一后比较。
        string? OriginalMenuPath(MenuMetadata menu, string target)
        {
            if (menu.Kind == "CUSTOM_PAGE")
                return oldCustom.TryGetValue(target, out var custom) && Text(custom, "pagePath") is { } customPath
                    ? "/" + customPath.TrimStart('/') : null;
            if (!oldPages.TryGetValue(target, out var page) || Text(page, "configTableId") is not { } tableId ||
                !oldTables.TryGetValue(tableId, out var table) || Text(table, "tableName") is not { } tableName)
                return null;
            var entry = table.TryGetProperty("isFunctionTable", out var type) && type.ToString() == "1" ? "detail" : "list";
            return $"/pages/yzp/{tableName}-{entry}-{target}";
        }

        // 只报告按钮、页面和变更字段。已有旧快照可能还没有采集这些设置。
        void CompareButtonSettings(string id, string target, JsonElement old, JsonElement published)
        {
            foreach (var (column, key) in YzpCutoverDataCommand.ButtonSettings)
            {
                var digest = YzpCutoverDataCommand.ButtonSettingUsesDigest(column);
                if (!old.TryGetProperty(digest ? key + "Sha256" : key, out var original)) continue;
                published.TryGetProperty(key, out var released);
                // 原确认文案和动作后设置的空文本都采用默认行为，与省略等价。
                var optionalText = column is "confirm_msg" or "after_action";
                var value = Setting(released, optionalText);
                if (digest) value = YzpCutoverDataCommand.ButtonSettingDigest(value);
                if (Setting(original, optionalText) != value ||
                    digest && released.ValueKind is not (JsonValueKind.String or JsonValueKind.Null or JsonValueKind.Undefined))
                    issues.Add(new("button", id, "legacy-button-setting-changed", OriginalTargetId: target, Action: column));
            }

            static string? Setting(JsonElement value, bool optionalText) =>
                value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || optionalText && value.ValueKind == JsonValueKind.String &&
                value.GetString() == "" ? null : value.ToString();
        }

        // 内嵌页即使从未单独授权，也会随原父页访问并参与子页权限计算。
        void CompareChildLinks()
        {
            if (!source.TryGetProperty("configChildren", out _)) return;
            var oldLinks = Index(source, "configChildren");
            var releasedLinks = catalog.ConfigChildren.Where(Active).ToDictionary(row => Text(row, "id") ?? "", StringComparer.Ordinal);
            var retired = workbench?.LegacyPageIds.ToHashSet(StringComparer.Ordinal) ?? [];
            foreach (var (id, row) in oldLinks)
            {
                var parent = Text(row, "parentConfigPageId");
                var child = Text(row, "childConfigPageId");
                if (parent is null || child is null || !owners.TryGetValue(parent, out var owner) ||
                    !owners.TryGetValue(child, out var target) || owner.Kind != "GENERATED_PAGE" || target.Kind != owner.Kind ||
                    owner.YzAdminTypeId is null || owner.YzAdminTypeId != target.YzAdminTypeId)
                {
                    issues.Add(new("child-page-link", id, "legacy-child-binding-invalid", parent, child));
                    continue;
                }
                // 已核实的旧工作台内部关系可缺席，已改为只读选择器的原父页也不再生成旧子页。
                if (retired.Contains(child) && (retired.Contains(parent) || parent == replacedPicker)) continue;
                referencedPages.Add(parent);
                referencedPages.Add(child);
                parentsWithChildren.Add(parent);
                if (!releasedLinks.TryGetValue(id, out var publishedLink))
                    issues.Add(new("child-page-link", id, "not-published", parent, child));
                else if (Text(publishedLink, "parentConfigPageId") != parent || Text(publishedLink, "childConfigPageId") != child ||
                         Text(publishedLink, "yzProjectId") is { } project && project != plan.YzProjectId)
                    issues.Add(new("child-page-link", id, "binding-changed", parent, child));
                else
                {
                    CompareChildSetting("sortNo", "sort_no", defaultValue: null);
                    CompareChildSetting("childPageOpenType", "child_page_open_type", defaultValue: 1);
                }

                void CompareChildSetting(string key, string column, int? defaultValue)
                {
                    if (!row.TryGetProperty(key, out var oldValue)) return;
                    publishedLink.TryGetProperty(key, out var newValue);
                    if (LegacyIntegerSetting(oldValue, defaultValue, allowEmpty: key == "sortNo") !=
                        LegacyIntegerSetting(newValue, defaultValue, allowEmpty: key == "sortNo"))
                        issues.Add(new("child-page-link", id, "legacy-child-setting-changed", parent, child, Action: column));
                }
            }

            foreach (var (id, row) in releasedLinks)
                if (!oldLinks.ContainsKey(id) && Text(row, "parentConfigPageId") is { } parent &&
                    Text(row, "childConfigPageId") is { } child && oldPages.ContainsKey(parent) && oldPages.ContainsKey(child))
                    issues.Add(new("child-page-link", id, "legacy-child-link-added", parent, child));
        }

        // 字典表也可能只通过关联字段参与读写，不能只核对有菜单或独立授权的页面。
        void CompareRetainedTableSettings()
        {
            foreach (var (id, old) in oldTables)
            {
                if (!releasedTables.TryGetValue(id, out var table)) continue;
                if (table.YzProjectId != plan.YzProjectId)
                {
                    Changed("yz_project_id", "legacy-table-binding-changed");
                    continue;
                }
                if (old.TryGetProperty("tableName", out _) && Text(old, "tableName") != table.TableName)
                    Changed("table_name", "legacy-table-binding-changed");
                CompareFlag("isRongyu", "is_rongyu", table.IsRongyu);
                CompareFlag("isView", "is_view", table.IsView);
                CompareFlag("isFunctionTable", "is_function_table", table.IsFunctionTable);

                void CompareFlag(string key, string column, int publishedValue)
                {
                    if (!old.TryGetProperty(key, out var original)) return;
                    var value = original.ToString();
                    if (value is not ("0" or "1"))
                        Changed(column, "legacy-table-setting-invalid");
                    else if ((value == "1" ? 1 : 0) != publishedValue)
                        Changed(column, "legacy-table-setting-changed");
                }

                void Changed(string column, string reason) => issues.Add(new("table", id, reason, Action: column));
            }
        }

        // 单选和多选页可能只有字段引用。保留原归属的发布页必须核对查询和详情规则。
        void CompareRetainedPageSettings()
        {
            var oldAdmins = Index(source, "yzAdminTypes");
            var checkedAdmins = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (id, old) in oldPages)
            {
                if (id == replacedPicker || !releasedPages.TryGetValue(id, out var page) || page.YzProjectId != plan.YzProjectId ||
                    page.ConfigTableId != Text(old, "configTableId") || page.YzAdminTypeId != owners[id].YzAdminTypeId)
                    continue;

                if (old.TryGetProperty("whereSql", out _) && (Text(old, "whereSql")?.Trim() ?? "") != (page.WhereSql?.Trim() ?? ""))
                    Changed("where_sql");
                if (old.TryGetProperty("orderBy", out _) && PageOrder(Text(old, "orderBy")) != PageOrder(page.OrderBy))
                    Changed("order_by");
                if (old.TryGetProperty("readOnlyCondition", out _) && !SameReadOnlyCondition(old, page))
                    Changed("read_only_condition", "legacy-page-detail-changed");
                if (MetadataFormDefault.EmitsDetail(page) &&
                    (!old.TryGetProperty("isNotGenerateDetailPage", out _) || LegacyPageActionValue(old, "isNotGenerateDetailPage") != 1))
                {
                    if (old.TryGetProperty("isAutoBackOnMobileSave", out _))
                    {
                        var autoBack = page.Extra.GetValueOrDefault("isAutoBackOnMobileSave");
                        if ((LegacyPageActionValue(old, "isAutoBackOnMobileSave") == 1) != (autoBack.ValueKind == JsonValueKind.True || autoBack.ToString() == "1"))
                            Changed("is_auto_back_on_mobile_save", "legacy-page-detail-changed");
                    }
                    if (old.TryGetProperty("detailLayoutSha256", out _) &&
                        (Text(old, "detailLayoutSha256") is not { } digest ||
                         digest != YzpCutoverDataCommand.DetailLayoutDigest(page.Extra.GetValueOrDefault("detailLayout").ToString())))
                        Changed("detail_layout", "legacy-page-detail-changed");
                    CompareLayoutOption("cols", "cols", DetailLayoutConfiguration.GridColumns);
                    CompareLayoutOption("detailPageButtonsPosition", "detail_page_buttons_position", DetailLayoutConfiguration.ButtonsPosition);
                }
                if (releasedTables.TryGetValue(page.ConfigTableId, out var table) && table.IsFunctionTable != 1)
                {
                    if (old.TryGetProperty("isSearch", out _) &&
                        (LegacyPageActionValue(old, "isSearch") == 1) != page.AllowsListSearch(catalog.HasListFilterFields(page.Id)))
                        Changed("is_search", "legacy-page-list-changed");
                    if (old.TryGetProperty("isSum", out _) && (LegacyPageActionValue(old, "isSum") == 1) != page.HasListStatistics())
                        Changed("is_sum", "legacy-page-statistics-changed");
                    CompareListOption("pageSize", "page_size", PageMetadata.DefaultPageSize, page.PageSize, 0, PageRequest.MaximumPageSize);
                    CompareListOption("mobileListPageStyleType", "mobile_list_page_style_type", PageMetadata.DefaultMobileListLayout,
                        page.MobileListLayout(), 1, 3);
                }
                if (!old.TryGetProperty("exactDataManageMatchField", out _)) continue;
                var originalMatch = ExactDataManageValues.Field(Text(old, "exactDataManageMatchField"));
                if (originalMatch != ExactDataManageValues.Field(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString()))
                    Changed("exact_data_manage_match_field");
                else if (originalMatch.Length > 0 && checkedAdmins.Add(page.YzAdminTypeId) &&
                         oldAdmins.TryGetValue(page.YzAdminTypeId, out var oldAdmin) && oldAdmin.TryGetProperty("exactDataManageMatchField", out _) &&
                         releasedAdmins.TryGetValue(page.YzAdminTypeId, out var admin) &&
                         ExactDataManageValues.Field(Text(oldAdmin, "exactDataManageMatchField")) !=
                         ExactDataManageValues.Field(admin.Extra.GetValueOrDefault("exactDataManageMatchField").ToString()))
                    issues.Add(new("admin-type", admin.Id, "legacy-page-query-changed", Action: "exact_data_manage_match_field"));

                // 非法布局参数与有效值变更均定位到同一个原详情字段。
                void CompareLayoutOption(string key, string field, Func<JsonElement, int> effectiveValue)
                {
                    if (!old.TryGetProperty(key, out var original)) return;
                    try
                    {
                        if (effectiveValue(original) == effectiveValue(page.Extra.GetValueOrDefault(key))) return;
                    }
                    catch (InvalidOperationException) { }
                    Changed(field, "legacy-page-detail-changed");
                }

                // 留用选择页也有原列表。零页大小表示关闭分页，不能用缺省值覆盖。
                void CompareListOption(string key, string field, int fallback, int published, int minimum, int maximum)
                {
                    if (!old.TryGetProperty(key, out var value)) return;
                    int? original;
                    try { original = LegacyIntegerSetting(value, fallback, allowEmpty: true); }
                    catch (InvalidOperationException) { original = null; }
                    if (original != published || published < minimum || published > maximum)
                        Changed(field, "legacy-page-list-changed");
                }

                // 报告字段和归属，避免在 CLI 差异中输出原业务规则或授权值。
                void Changed(string field, string reason = "legacy-page-query-changed") => issues.Add(new("page", page.Id, reason,
                    OriginalTargetId: page.ConfigTableId, Action: field));
            }
        }

        // 原列明确绑定单选或多选页时，目标页须继续发布，且原列仍指向它。
        void CompareRetainedSelectionLinks()
        {
            if (!source.TryGetProperty("configColumns", out _)) return;
            var original = LegacyColumns(source);
            foreach (var column in catalog.ConfigColumns)
            {
                if (column.YzProjectId != plan.YzProjectId || !original.TryGetValue(column.Id, out var old) ||
                    Text(old, "configTableId") != column.ConfigTableId || Text(old, "linkConfigPageId") is not { } selectionId ||
                    !oldPages.TryGetValue(selectionId, out var selection) || !selection.TryGetProperty("type", out _) ||
                    LegacyPageActionValue(selection, "type") is not (1 or 2))
                    continue;

                var reason = !releasedPages.ContainsKey(selectionId) ? "legacy-selection-page-not-published" :
                    column.Extra.GetValueOrDefault("linkConfigPageId").ToString() != selectionId ? "legacy-selection-page-link-changed" : null;
                if (reason is not null)
                    issues.Add(new("column", column.Id, reason, OriginalParentId: column.ConfigTableId, OriginalTargetId: selectionId,
                        Action: "link_config_page_id"));
            }
        }

        // 先核对留用字段的绑定。列 ID 重建须能证明同一实体、列名及物理属性。
        void CompareRetainedPageFieldRules()
        {
            if (!source.TryGetProperty("configPageColumns", out _)) return;
            var fields = catalog.ConfigPageColumns.ToDictionary(field => field.Id, StringComparer.Ordinal);
            var fieldsByPage = catalog.ConfigPageColumns.ToLookup(field => field.ConfigPageId, StringComparer.Ordinal);
            var oldFields = LegacyPageFields(source);
            var matchedFields = new HashSet<string>(StringComparer.Ordinal);
            var oldColumns = source.TryGetProperty("configColumns", out _) ? LegacyColumns(source) : null;
            var columns = catalog.ConfigColumns.ToDictionary(column => column.Id, StringComparer.Ordinal);
            var pickerFields = (picker ?? []).Where(binding => binding.Target.Table == "config_page_column" &&
                binding.Legacy.ContainsKey("config_column_id"))
                .ToDictionary(binding => binding.Target.Id.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal);
            var approvedFilters = (customPicker?.Bindings ?? []).Where(binding => binding.Target.Table == "config_page_column" &&
                Equals(binding.Target.Values.GetValueOrDefault("is_in_filter"), 1))
                .Select(binding => binding.Target.Id.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
            var approvedControlChanges = (picker ?? []).Concat(customPicker?.Bindings ?? [])
                .Where(binding => binding.Legacy.ContainsKey("control_detail") && binding.Target.Values.ContainsKey("control_detail"))
                .ToDictionary(binding => (binding.Target.Table, binding.Target.Id.ToString(CultureInfo.InvariantCulture)));
            foreach (var (id, old) in oldFields)
            {
                if (Text(old, "configPageId") is not { } oldPageId ||
                    !oldPages.TryGetValue(oldPageId, out var oldPage) || !releasedPages.TryGetValue(oldPageId, out var page) ||
                    page.YzProjectId != plan.YzProjectId || page.YzAdminTypeId != owners[page.Id].YzAdminTypeId)
                    continue;
                var oldColumnId = Text(old, "configColumnId");
                var mappingRecreated = false;
                if (!fields.TryGetValue(id, out var field))
                {
                    if (oldColumns is null || oldColumnId is null || !oldColumns.TryGetValue(oldColumnId, out var original) ||
                        page.ConfigTableId != Text(oldPage, "configTableId") || Text(original, "configTableId") != page.ConfigTableId ||
                        Text(original, "columnName") is not { } columnName || !releasedTables.TryGetValue(page.ConfigTableId, out var table))
                        continue;

                    // 只接续同页、同物理列及同存储性质的重建映射。其它列即使名称相近也不能替代。
                    field = fieldsByPage[page.Id].SingleOrDefault(candidate =>
                        columns.TryGetValue(candidate.ConfigColumnId, out var column) && column.ConfigTableId == page.ConfigTableId &&
                        column.ColumnName == columnName && original.TryGetProperty("isVirtualColumn", out var storage) &&
                        storage.ToString() == column.IsVirtualColumn.ToString(CultureInfo.InvariantCulture));
                    if (field is null)
                    {
                        var usedInList = table.IsFunctionTable != 1 && (LegacyFlag("isInGrid") || LegacyFlag("isInFilter"));
                        var used = usedInList || LegacyDetailEnabled() && LegacyFlag("isInEdit");
                        if (used && !HasReviewedFieldRemoval(table, page, columnName, usedInList))
                            issues.Add(new("page-field", id, "legacy-page-field-not-published",
                                OriginalParentId: page.Id, OriginalTargetId: oldColumnId));
                        continue;
                    }
                    mappingRecreated = true;
                }
                matchedFields.Add(field.Id);
                if (field.ConfigPageId != oldPageId)
                {
                    BindingChanged("config_page_id");
                    continue;
                }
                if (pickerFields.TryGetValue(id, out var confirmedPicker))
                {
                    if (!Equals(confirmedPicker.Target.Values["config_page_id"], oldPageId) ||
                        !Equals(confirmedPicker.Legacy["config_column_id"], oldColumnId) ||
                        !Equals(confirmedPicker.Target.Values["config_column_id"], field.ConfigColumnId))
                        BindingChanged("config_column_id");
                    continue;
                }
                if (page.ConfigTableId != Text(oldPage, "configTableId")) continue;

                if (oldColumnId != field.ConfigColumnId)
                {
                    if (oldColumns is null || !SameColumnIdentity(checkStorageMode: true))
                    {
                        BindingChanged("config_column_id");
                        continue;
                    }
                    // 已审核的列 ID 重建保留已发布规则。原页面字段 ID 也重建时，须重新核对全部原字段设置。
                    if (!mappingRecreated)
                    {
                        CompareFilter();
                        CompareGrid();
                        CompareDetailReadOnly();
                        CompareDetailRequired();
                        CompareDetailColumnSettings();
                        CompareConstantOptions();
                        CompareRelationOptions();
                        continue;
                    }
                }
                if (oldColumns is not null && !SameColumnIdentity(checkStorageMode: false))
                {
                    BindingChanged("config_column_id");
                    continue;
                }

                CompareDefault("initValue", "init_value");
                CompareDefault("queryDefaultValue", "query_default_value");
                CompareFilter();
                CompareGrid();
                CompareDetailDefault();
                CompareDetailReadOnly();
                CompareDetailRequired();
                CompareDetailColumnSettings();
                CompareConstantOptions();
                CompareRelationOptions();
                if (old.TryGetProperty("detailGroupKey", out _) &&
                    (Text(old, "detailGroupKey") ?? "") != field.Extra.GetValueOrDefault("detailGroupKey").ToString())
                    Changed("detail_group_key");
                if (old.TryGetProperty("isInEdit", out _) && (LegacyPageActionValue(old, "isInEdit") == 1) != field.IsVisibleInEdit())
                    Changed("is_in_edit");
                if (old.TryGetProperty("isAutoSaveAfterChange", out _))
                {
                    var autoSave = field.Extra.GetValueOrDefault("isAutoSaveAfterChange");
                    if ((LegacyPageActionValue(old, "isAutoSaveAfterChange") == 1) != (autoSave.ValueKind == JsonValueKind.True || autoSave.ToString() == "1"))
                        Changed("is_auto_save_after_change");
                }

                // 原表单配置决定是否生成筛选项。仅已审核的自定义页入口可补开原关闭项。
                void CompareFilter()
                {
                    if (!old.TryGetProperty("isInFilter", out _)) return;
                    var original = LegacyPageActionValue(old, "isInFilter");
                    var enabled = field.IsListFilterEnabled();
                    if ((original == 1) != enabled && !(enabled && original is (null or 0) && approvedFilters.Contains(id)))
                        Changed("is_in_filter");
                }

                // 原列表和选择页以页面字段开关决定展示。功能表无列表，原动作回显已有明确接管配置。
                void CompareGrid()
                {
                    if (!old.TryGetProperty("isInGrid", out _) || !releasedTables.TryGetValue(page.ConfigTableId, out var table) ||
                        table.IsFunctionTable == 1)
                        return;

                    var original = LegacyPageActionValue(old, "isInGrid");
                    var enabled = field.IsVisibleInGrid();
                    if ((original == 1) != enabled && !(enabled && original is (null or 0) && IsReviewedCustomAction(page, field)))
                        Changed("is_in_grid");

                    // 页脚只使用两侧可见、统计开关已开启的字段。
                    if (original != 1 || !enabled || !old.TryGetProperty("sumKind", out _) ||
                        !oldPage.TryGetProperty("isSum", out _) || LegacyPageActionValue(oldPage, "isSum") != 1 ||
                        !page.HasListStatistics()) return;
                    var originalKind = LegacyPageActionValue(old, "sumKind");
                    if ((originalKind is 1 or 2 or 3 ? originalKind.Value : 0) != field.ListStatisticKind())
                        Changed("sum_kind");
                }

                bool LegacyFlag(string key) => old.TryGetProperty(key, out _) && LegacyPageActionValue(old, key) == 1;
                bool LegacyDetailEnabled() => !oldPage.TryGetProperty("isNotGenerateDetailPage", out _) ||
                    LegacyPageActionValue(oldPage, "isNotGenerateDetailPage") != 1;

                // 只核对两侧实际生成的详情字段，保留列表专用字段和已审核控件替换的边界。
                bool RetainsDetailField() => LegacyFlag("isInEdit") && LegacyDetailEnabled() &&
                    field.IsVisibleInEdit() && MetadataFormDefault.EmitsDetail(page);

                void CompareDetailReadOnly()
                {
                    if (!old.TryGetProperty("isReadOnly", out _) || !RetainsDetailField()) return;
                    var originalWritable = LegacyPageActionValue(old, "isReadOnly") != 1;
                    if (originalWritable != field.IsWritableInEdit())
                        Changed("is_read_only");
                }

                // 原详情的必填是页面字段设置，物理列不可空不代表原页面开启了必填。
                void CompareDetailRequired()
                {
                    if (!old.TryGetProperty("isMust", out _) || !RetainsDetailField()) return;
                    var original = LegacyPageActionValue(old, "isMust") == 1;
                    var required = field.HasRequiredFlag();
                    // 已审核的目录选择器绑定按新菜单模型保存可选目录，沿用发布配置。
                    var optionalDirectory = customPicker is not null && original && !required &&
                        page.Id == CustomEditorPageId && field.Id == CustomDirectoryFieldId &&
                        oldColumnId == CustomDirectoryColumnId && field.ConfigColumnId == CustomDirectoryColumnId;
                    if (original != required && !optionalDirectory)
                        Changed("is_must");
                }

                // 显隐条件来自原表列，也决定当前字段是否参与条件必填。
                void CompareDetailColumnSettings()
                {
                    if (!RetainsDetailField() || oldColumns is null || oldColumnId is null ||
                        !oldColumns.TryGetValue(oldColumnId, out var original) || !columns.TryGetValue(field.ConfigColumnId, out var column))
                        return;

                    if (original.TryGetProperty("controlKind", out _) && (Text(original, "controlKind") ?? "") != (column.ControlKind ?? ""))
                        Changed("control_kind");
                    if (original.TryGetProperty("visibleConditionSha256", out _) &&
                        Text(original, "visibleConditionSha256") !=
                        YzpCutoverDataCommand.ColumnVisibilityDigest(column.Extra.GetValueOrDefault("visibleCondition").ToString()))
                        Changed("visible_condition");

                    ComparePostBack("isAutoPostBack", "is_auto_post_back");
                    ComparePostBack("isAutoPostBackQuery", "is_auto_post_back_query");

                    // 原详情的触发列和依赖列分别保存开关。只允许既定目录选择器开启候选回发。
                    void ComparePostBack(string key, string storage)
                    {
                        if (!original.TryGetProperty(key, out _)) return;
                        var oldFlag = LegacyPageActionValue(original, key);
                        var value = column.Extra.GetValueOrDefault(key);
                        var enabled = value.ValueKind == JsonValueKind.True || value.ToString() == "1";
                        var approvedDirectory = storage == "is_auto_post_back_query" && oldFlag == 0 && enabled &&
                            customPicker is not null && page.Id == CustomEditorPageId && field.Id == CustomDirectoryFieldId &&
                            oldColumnId == CustomDirectoryColumnId && column.Id == CustomDirectoryColumnId;
                        if ((oldFlag == 1) != enabled && !approvedDirectory)
                            Changed(storage);
                    }
                }

                // 列表和只读详情使用表级标签，编辑选项可继承或由本页覆盖。
                void CompareConstantOptions()
                {
                    if (oldColumns is null || oldColumnId is null || !oldColumns.TryGetValue(oldColumnId, out var original) ||
                        Text(original, "controlKind") is not ("ConstList" or "ConstDownList") ||
                        !columns.TryGetValue(field.ConfigColumnId, out var column))
                        return;

                    var detail = RetainsDetailField();
                    var grid = LegacyFlag("isInGrid") && field.IsVisibleInGrid() &&
                        releasedTables.TryGetValue(page.ConfigTableId, out var table) && table.IsFunctionTable != 1;
                    if (!detail && !grid) return;
                    if (Text(original, "controlKind") != column.ControlKind)
                    {
                        if (!detail) Changed("control_kind");
                        return;
                    }
                    if (!original.TryGetProperty("controlDetailSha256", out _)) return;

                    var originalOptions = Text(original, "controlDetailSha256");
                    var publishedOptions = YzpCutoverDataCommand.ButtonSettingDigest(column.ControlDetail);
                    if (originalOptions != publishedOptions)
                    {
                        Changed("control_detail");
                        return;
                    }
                    if (detail && old.TryGetProperty("controlDetailSha256", out _) &&
                        (Text(old, "controlDetailSha256") ?? originalOptions) !=
                        (YzpCutoverDataCommand.PageFieldValueDigest(field.Extra.GetValueOrDefault("controlDetail").ToString()) ?? publishedOptions))
                        Changed("control_detail");
                }

                // 关系读取不能在接管时静默改用另一份候选范围、名称投影和排序。
                void CompareRelationOptions()
                {
                    const string key = "relationControlDetailSha256";
                    if (oldColumns is null || oldColumnId is null || !oldColumns.TryGetValue(oldColumnId, out var original) ||
                        Text(original, "controlKind") is not ("List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CascadeTree") ||
                        !original.TryGetProperty(key, out _) || !columns.TryGetValue(field.ConfigColumnId, out var column))
                        return;

                    var detail = RetainsDetailField();
                    var list = releasedTables.TryGetValue(page.ConfigTableId, out var table) && table.IsFunctionTable != 1;
                    var grid = list && LegacyFlag("isInGrid") && field.IsVisibleInGrid();
                    var filter = list && LegacyFlag("isInFilter") && field.IsListFilterEnabled();
                    if (!detail && !grid && !filter) return;
                    if (Text(original, "controlKind") != column.ControlKind)
                    {
                        if (!detail) Changed("control_kind");
                        return;
                    }

                    var oldBase = Text(original, key);
                    var publishedBase = YzpCutoverDataCommand.RelationControlDigest(column.ControlDetail);
                    if (oldBase != publishedBase && !MatchesApprovedControlChange("config_column", column.Id, oldBase, publishedBase) &&
                        !MatchesApprovedPlatformRelation(oldBase, publishedBase, column))
                    {
                        Changed("control_detail");
                        return;
                    }

                    // 页级覆盖只在编辑与筛选中使用；空白继续继承表列。只读列表仍核对表列定义。
                    if ((!filter && !(detail && !LegacyFlag("isReadOnly") && field.IsWritableInEdit())) ||
                        !old.TryGetProperty(key, out _)) return;
                    var oldOverride = Text(old, key);
                    var publishedOverride = YzpCutoverDataCommand.RelationControlDigest(field.Extra.GetValueOrDefault("controlDetail").ToString());
                    if (oldOverride != publishedOverride && (oldOverride ?? oldBase) != (publishedOverride ?? publishedBase) &&
                        !MatchesApprovedControlChange("config_page_column", field.Id, oldOverride, publishedOverride))
                        Changed("control_detail");
                }

                bool MatchesApprovedControlChange(string table, string targetId, string? originalDigest, string? publishedDigest) =>
                    approvedControlChanges.TryGetValue((table, targetId), out var binding) &&
                    originalDigest == YzpCutoverDataCommand.RelationControlDigest(binding.Legacy["control_detail"] as string) &&
                    publishedDigest == YzpCutoverDataCommand.RelationControlDigest(binding.Target.Values["control_detail"] as string);

                // 原模板选择器及两处配置字段的固定父归属已有发布定义，只允许这些精确改动。
                bool MatchesApprovedPlatformRelation(string? originalDigest, string? publishedDigest, ColumnMetadata column)
                {
                    if (page.YzProjectId != PlatformProjectId || oldColumnId != column.Id) return false;
                    if (page.Id == ProjectVersionPageId && field.Id == ProjectVersionFieldId &&
                        column.Id == TemplateVersionCatalog.VersionColumnId)
                        return originalDigest == YzpCutoverDataCommand.RelationControlDigest(JavaProjectVersionPicker) &&
                            publishedDigest == YzpCutoverDataCommand.RelationControlDigest(CSharpProjectVersionPicker);

                    var owner = (page.Id, column.Id) switch
                    {
                        ("2076977554350190593", "2076977805534564352") => "2076977821456142336",
                        ("6218036784398336", "1676901024774926338") => "1671100304320462849",
                        _ => null
                    };
                    return owner is not null && originalDigest is not null &&
                        originalDigest == YzpCutoverDataCommand.RelationControlDigest(column.ControlDetail, owner);
                }

                // 详情表单的默认值及后端新建初始值各有来源，详情继承表列时核对实际值。
                void CompareDetailDefault()
                {
                    if (!old.TryGetProperty("defaultValueSha256", out _) || !field.IsVisibleInEdit() ||
                        old.TryGetProperty("isInEdit", out _) && LegacyPageActionValue(old, "isInEdit") != 1 ||
                        !MetadataFormDefault.EmitsDetail(page) ||
                        oldPage.TryGetProperty("isNotGenerateDetailPage", out _) && LegacyPageActionValue(oldPage, "isNotGenerateDetailPage") == 1 ||
                        !columns.TryGetValue(field.ConfigColumnId, out var column) || MetadataFormDefault.StartsWithEmptyArray(column) ||
                        column.ControlKind is "CascadeTree" or "Title" or "Tab")
                        return;

                    var original = Text(old, "defaultValueSha256");
                    var configured = MetadataFormDefault.ConfiguredValue(column, field);
                    if (original == YzpCutoverDataCommand.ButtonSettingDigest(configured)) return;

                    // 项目版本的原下拉已有固定 C# 替换，例外仅接受已审核的原值和目标值。
                    if (page.YzProjectId == PlatformProjectId && page.Id == ProjectVersionPageId && field.Id == ProjectVersionFieldId &&
                        field.ConfigColumnId == TemplateVersionCatalog.VersionColumnId &&
                        field.Extra.GetValueOrDefault("defaultValue").ValueKind == JsonValueKind.String &&
                        original == YzpCutoverDataCommand.ButtonSettingDigest(LegacyProjectVersionDefault) &&
                        configured == TemplateVersionCatalog.CurrentId)
                        return;
                    Changed("default_value");
                }

                void CompareDefault(string key, string column)
                {
                    if (!old.TryGetProperty(key + "Sha256", out var original)) return;
                    var released = field.Extra.GetValueOrDefault(key);
                    var value = released.ValueKind switch
                    {
                        JsonValueKind.String => released.GetString(),
                        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => released.GetRawText(),
                        _ => null
                    };
                    if (released.ValueKind is (JsonValueKind.Object or JsonValueKind.Array) ||
                        (original.ValueKind == JsonValueKind.Null ? null : original.GetString()) != YzpCutoverDataCommand.PageFieldValueDigest(value))
                        Changed(column);
                }

                void Changed(string column) => issues.Add(new("page-field", id, "legacy-page-field-rule-changed",
                    OriginalParentId: field.ConfigPageId, OriginalTargetId: field.ConfigColumnId, Action: column));

                void BindingChanged(string column) => issues.Add(new("page-field", id, "legacy-page-field-binding-changed",
                    OriginalParentId: oldPageId, OriginalTargetId: oldColumnId, Action: column));

                bool SameColumnIdentity(bool checkStorageMode) => oldColumnId is not null &&
                    oldColumns!.TryGetValue(oldColumnId, out var original) && columns.TryGetValue(field.ConfigColumnId, out var target) &&
                    Text(original, "configTableId") == page.ConfigTableId && target.ConfigTableId == page.ConfigTableId &&
                    Text(original, "columnName") == target.ColumnName && (!checkStorageMode ||
                        original.TryGetProperty("isVirtualColumn", out var isVirtual) &&
                        isVirtual.ToString() == target.IsVirtualColumn.ToString(CultureInfo.InvariantCulture));
            }

            if (oldColumns is null) return;
            // 原字段绑定已逐一核对。反查发布列表中额外可见的映射，避免未配置的补充列进入列表。
            foreach (var field in catalog.ConfigPageColumns.Where(field => field.IsVisibleInGrid() && !matchedFields.Contains(field.Id)))
            {
                if (field.ConfigPageId == replacedPicker || !releasedPages.TryGetValue(field.ConfigPageId, out var page) ||
                    !oldPages.TryGetValue(page.Id, out var oldPage) || page.ConfigTableId != Text(oldPage, "configTableId") ||
                    page.YzProjectId != plan.YzProjectId || page.YzAdminTypeId != owners[page.Id].YzAdminTypeId ||
                    !releasedTables.TryGetValue(page.ConfigTableId, out var table) || table.IsFunctionTable == 1 ||
                    !columns.TryGetValue(field.ConfigColumnId, out var column) || column.ConfigTableId != table.Id)
                    continue;
                if (!IsReviewedGridAddition(page, field, column, oldColumns))
                    issues.Add(new("page-field", field.Id, "legacy-page-grid-field-added", OriginalParentId: page.Id,
                        OriginalTargetId: column.Id, Action: "is_in_grid"));
            }

            bool IsReviewedCustomAction(PageMetadata page, PageColumnMetadata field) =>
                page.YzProjectId == PlatformProjectId && page.Id == CustomEditorPageId && page.ConfigTableId == CustomEditorTableId &&
                columns.TryGetValue(field.ConfigColumnId, out var column) && (field.Id, column.ColumnName) is
                    ("2122976772341645313", "is_query") or ("2122976772647829505", "is_new") or
                    ("2122976772874321921", "is_update") or ("2122976773155340289", "is_delete") or
                    ("2122976773369249794", "is_export");

            // 只接受已经发布的菜单归属替换及工作台映射，候选身份必须与审核的原页面一致。
            bool IsReviewedGridAddition(PageMetadata page, PageColumnMetadata field, ColumnMetadata column,
                IReadOnlyDictionary<string, JsonElement> originalColumns)
            {
                if (page.YzProjectId != PlatformProjectId) return false;
                if (IsReviewedCustomAction(page, field) ||
                    customPicker is not null && field.Id == customPicker.AdminField.Id && column.Id == customPicker.AdminColumn.Id)
                    return true;
                if (column is { Id: "2300000000013020001", ColumnName: "config_custom_page_id", ControlKind: "List", LinkConfigTableId: CustomEditorTableId } &&
                    (page.Id, field.Id) is ("7097193256583168", "2122976756965326849") or ("1870796062470516738", "2122976756994686977"))
                    return true;
                if (column is not { ColumnName: "yz_admin_type_id", LogicalType: "int64", IsVirtualColumn: 0 } ||
                    (page.Id, field.Id, column.Id) is not (
                        ("6191083005411328", "2200000000000000577", "2200000000000000087") or
                        ("6191175925956608", "2200000000000000594", "2200000000000000105") or
                        ("1868973685063311361", "2200000000000000610", "2200000000000000105") or
                        ("1869016706289577986", "2200000000000000626", "2200000000000000105")))
                    return false;
                return oldFields.Values.Any(old => Text(old, "configPageId") == page.Id &&
                    old.TryGetProperty("isInGrid", out _) && LegacyPageActionValue(old, "isInGrid") == 1 &&
                    Text(old, "configColumnId") is { } id && originalColumns.TryGetValue(id, out var directory) &&
                    Text(directory, "configTableId") == page.ConfigTableId && Text(directory, "columnName") == "config_first_menu_id");
            }
        }

        // 列表点开详情与修改权限分别配置，选择页类型和详情文件也必须与原入口对应。
        void CompareStandardPageEntry(JsonElement old, PageMetadata publishedPage, bool hasBusinessList)
        {
            if (old.TryGetProperty("type", out _))
            {
                var publishedType = int.TryParse(publishedPage.Extra.GetValueOrDefault("type").ToString(), out var kind) ? kind : 0;
                if ((LegacyPageActionValue(old, "type") ?? 0) != publishedType)
                    Changed("type");
            }

            if (old.TryGetProperty("isEdit", out _) &&
                (LegacyPageActionValue(old, "isEdit") == 1) != publishedPage.AllowsListDetail())
                Changed("is_edit");
            var capturedDetailSwitch = old.TryGetProperty("isNotGenerateDetailPage", out _);
            var originalEmitsDetail = !capturedDetailSwitch || LegacyPageActionValue(old, "isNotGenerateDetailPage") != 1;
            var publishedEmitsDetail = MetadataFormDefault.EmitsDetail(publishedPage);
            if (capturedDetailSwitch && originalEmitsDetail != publishedEmitsDetail)
                Changed("is_not_generate_detail_page");

            // 行内详情依赖详情产物；Tab 只影响仍有实际子页的父详情。
            if (hasBusinessList && originalEmitsDetail && publishedEmitsDetail)
            {
                var inline = publishedPage.Extra.GetValueOrDefault("isListEdit");
                if (old.TryGetProperty("isListEdit", out _) &&
                    (LegacyPageActionValue(old, "isListEdit") == 1) != (inline.ValueKind == JsonValueKind.True || inline.ToString() == "1"))
                    Changed("is_list_edit");
                if (parentsWithChildren.Contains(publishedPage.Id) && old.TryGetProperty("childPlace", out _) &&
                    (Text(old, "childPlace") == "Tab") != (publishedPage.Extra.GetValueOrDefault("childPlace").ToString().Trim() == "Tab"))
                    Changed("child_place");
            }

            void Changed(string field) => issues.Add(new("page", publishedPage.Id, "legacy-page-entry-changed",
                OriginalTargetId: publishedPage.ConfigTableId, Action: field));
        }

        // 已采集开关按旧页面的实际动作核对，角色未显式授予该动作也可能通过全权或管理员使用。
        void ComparePageActions(Owner owner, JsonElement old, PageMetadata? publishedPage = null, bool legacyCanTransfer = false)
        {
            var tableId = publishedPage?.ConfigTableId;
            HashSet<string>? actions = null;
            foreach (var (column, key) in LegacyPageActionFlags)
            {
                // 仅接受已核验的两张平台索引页关闭删除的决定。
                if (column == "is_delete" && removedIndexDelete.Contains(owner.Id)) continue;
                CompareFlag(column, key);
            }

            if (publishedPage is null)
            {
                CompareFlag("is_export", "isExport");
                return;
            }

            CompareFlag("is_copy", "isCopy", legacyCanTransfer);
            // C# 仅配置开启标识时沿用标准默认值。首列覆盖、定制导入和详情导出必须明确保留原模式。
            if (old.TryGetProperty("importMethod", out var import))
            {
                var legacyMethod = import.ValueKind == JsonValueKind.String ? import.GetString() : null;
                var publishedMethod = PageExcelPolicy.ImportMethod(publishedPage);
                CompareAction("is_import", import, legacyCanTransfer && !string.IsNullOrWhiteSpace(legacyMethod),
                    legacyMethod == (publishedMethod.Length == 0 ? "OnlyNew" : publishedMethod));
            }
            if (old.TryGetProperty("exportMethod", out var export))
            {
                var legacyMethod = export.ValueKind == JsonValueKind.String ? export.GetString() : null;
                var publishedMethod = PageExcelPolicy.ExportMethod(publishedPage);
                CompareAction("is_export", export, legacyMethod is "list" or "edit",
                    legacyMethod == (publishedMethod.Length == 0 ? "list" : publishedMethod));
            }

            void CompareFlag(string column, string key, bool available = true)
            {
                if (old.TryGetProperty(key, out var value))
                    CompareAction(column, value, available && LegacyPageActionValue(old, key) == 1);
            }

            void CompareAction(string column, JsonElement captured, bool enabled, bool sameMethod = true)
            {
                actions ??= PageActions(catalog, owner, owner.YzAdminTypeId!, plan.YzProjectId);
                var resource = publishedPage is null ? "custom-page" : "page";
                if (enabled != actions.Contains(column))
                {
                    var reason = captured.ValueKind == JsonValueKind.Null ? "legacy-null-action-enabled" : "legacy-action-changed";
                    issues.Add(new(resource, owner.Id, reason, OriginalTargetId: tableId, Action: column));
                }
                else if (enabled && !sameMethod)
                    issues.Add(new(resource, owner.Id, "legacy-excel-method-changed", OriginalTargetId: tableId, Action: column));
            }
        }

        void RequirePage(string id, string admin, string? kind = null)
        {
            if (!owners.TryGetValue(id, out var owner) || owner.YzAdminTypeId != admin ||
                kind is not null && owner.Kind != kind)
                throw new InvalidOperationException($"页面 {id} 的原类型或后台归属与引用不一致。");
            referencedPages.Add(id);
        }
    }

    // 隐式主键保证记录定位。明确配置的编号列和筛选仍须保留实际映射。
    private static bool HasReviewedFieldRemoval(TableMetadata table, PageMetadata page, string columnName, bool usedInList) =>
        columnName == "id" && !usedInList ||
        page.YzProjectId == PlatformProjectId &&
        ((table.TableName is "config_table" or "config_page") && columnName == "config_first_menu_id" ||
            table.TableName == "yz_project" && page.Id == ProjectVersionPageId && columnName == "db_password");

    private static Dictionary<string, JsonElement> Index(JsonElement root, string field) =>
        root.GetProperty(field).EnumerateArray().Where(Active).ToDictionary(row => Text(row, "id") ?? "", StringComparer.Ordinal);

    /// <summary>按标准列表的 DESC 缺省、列名格式及稳定主键排序比对已声明的字段，保留排序项的先后。</summary>
    private static string PageOrder(string? configured)
    {
        var text = configured?.Trim() ?? "";
        var order = new List<string>();
        foreach (var token in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(token, @"^(`?)([A-Za-z_][A-Za-z0-9_]*)\1(?:\s+(asc|desc))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) return text;
            var field = ExactDataManageValues.Field(match.Groups[2].Value);
            var direction = match.Groups[3].Value.Equals("asc", StringComparison.OrdinalIgnoreCase) ? "asc" : "desc";
            order.Add(field + " " + direction);
        }
        if (!order.Any(item => item is "id asc" or "id desc")) order.Add("id desc");
        return string.Join(',', order);
    }

    /// <summary>兼容结构改型前的排序文本和原打开方式缺省值，保留明确的数字设置。</summary>
    private static int? LegacyIntegerSetting(JsonElement value, int? defaultValue, bool allowEmpty)
    {
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || allowEmpty && value.ValueKind == JsonValueKind.String && value.GetString() == "")
            return defaultValue;
        if (value.ValueKind is JsonValueKind.String or JsonValueKind.Number &&
            int.TryParse(value.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            return number;
        throw new InvalidOperationException("旧配置中的排序或打开方式无法按整数核对。");
    }

    /// <summary>空条件与未设置等价，非空条件保留内部字符并按生成器要求核对发布类型。</summary>
    private static bool SameReadOnlyCondition(JsonElement legacyPage, PageMetadata publishedPage)
    {
        var published = publishedPage.Extra.GetValueOrDefault("readOnlyCondition");
        return published.ValueKind is (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String) &&
            (Text(legacyPage, "readOnlyCondition")?.Trim() ?? "") ==
            (published.ValueKind == JsonValueKind.String ? published.GetString()!.Trim() : "");
    }

    private static string? Text(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) ? Empty(value.GetString()) : null;
}
