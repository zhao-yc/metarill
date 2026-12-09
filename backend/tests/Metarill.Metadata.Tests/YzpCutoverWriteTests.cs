using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Cli;
using Metarill.Core.Metadata;
using Metarill.Data;
using Xunit;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverWritePlan;
using static Metarill.Cli.YzpCutoverFileRelations;
using static Metarill.Cli.YzpCutoverFileObjects;

namespace Metarill.Metadata.Tests;

public sealed partial class YzpCutoverWriteTests
{
    private static readonly PhysicalDatabaseIdentity Database = new("mysql", "11111111-1111-1111-1111-111111111111", "yzp_cutover_example");
    private const string OldV8Version = "9007199254740993";

    /// <summary>切换前检查固定发布的会话令牌、授权码和幂等请求键，按实际项目建立预期物理模型。</summary>
    [Fact]
    public void Template_activation_requires_the_fixed_runtime_unique_indexes()
    {
        var schema = YzpCutoverMySqlTarget.TemplateSwitchSchema("101", Database.Database);
        Assert.Equal(Database.Database, schema.Database);
        var tables = schema.Tables.ToDictionary(table => table.Name);
        Assert.Equal(8, tables.Count);
        var menu = tables["config_menu"];
        Assert.Contains(menu.Columns, column => column is { Name: "name", StoreType: "varchar(50)", Nullable: false });
        Assert.Contains(menu.Columns, column => column is { Name: "parent_menu_id", StoreType: "bigint", Nullable: true });
        var menuParent = Assert.Single(menu.Indexes!);
        Assert.Equal("ix_menu_parent", menuParent.Name);
        Assert.False(menuParent.Unique);
        Assert.Equal(["yz_project_id", "yz_admin_type_id", "parent_menu_id", "delete_no", "sort_no"], menuParent.Columns);
        var roles = tables["yz_role"];
        Assert.Contains(roles.Columns, column => column is { Name: "yz_admin_type_id", StoreType: "bigint" });
        var roleGrants = tables["yz_role_permission"];
        Assert.Contains(roleGrants.Columns, column => column is { Name: "permission_values", StoreType: "longtext" });
        foreach (var name in new[] { "config_menu_id", "config_page_id", "config_button_id" })
            Assert.Contains(roleGrants.Columns, column => column.Name == name && column.StoreType == "bigint" && column.Nullable && column.DefaultSql is null);
        var accounts = tables["yz_manager"];
        Assert.Contains(accounts.Columns, column => column is { Name: "password", StoreType: "varchar(255)" });
        Assert.Contains(accounts.Columns, column => column is { Name: "lock_ip", StoreType: "varchar(50)" });
        foreach (var time in new[] { "edit_pwd_time", "last_login_time", "login_rise_time", "login_stop_time", "validity_time", "delete_no", "insert_time", "update_time" })
            Assert.Contains(accounts.Columns, column => column.Name == time && column.StoreType == "datetime(6)");
        var loginAudit = tables["yz_manager_log"];
        Assert.Contains(loginAudit.Columns, column => column is { Name: "yz_manager_id", Nullable: true });
        Assert.Contains(loginAudit.Columns, column => column is { Name: "delete_no", Nullable: true, DefaultSql: null });
        var sessions = tables["sys_session"];
        Assert.Contains(sessions.Columns, column => column is { Name: "account_access_digest", StoreType: "varchar(64)" });
        Assert.Collection(sessions.Indexes!,
            active =>
            {
                Assert.Equal("ix_session_account_active", active.Name);
                Assert.False(active.Unique);
                Assert.Equal(["account_id", "delete_no"], active.Columns);
            },
            token => AssertUnique(token, "ux_session_token", "token_hash"));
        var grants = tables["sys_agent_grant"];
        Assert.Contains(grants.Columns, column => column.Name == "refresh_hash");
        Assert.Collection(grants.Indexes!,
            device => AssertUnique(device, "ux_grant_device", "device_code_hash"),
            user => AssertUnique(user, "ux_grant_user", "user_code"));
        var tasks = tables["sys_agent_task"];
        AssertUnique(Assert.Single(tasks.Indexes!), "ux_task_request", "account_id", "project_id", "request_id");

        static void AssertUnique(Metarill.Data.Schema.IndexSchema index, string name, params string[] columns)
        {
            Assert.Equal(name, index.Name);
            Assert.True(index.Unique);
            Assert.Equal(columns, index.Columns);
        }
    }

    [Fact]
    public void Template_activation_checks_the_current_projects_pending_metadata()
    {
        var checks = YzpCutoverMySqlTarget.LegacyMetadataChecks.ToDictionary(check => check.Field, check => check.Sql);
        Assert.Equal(7, checks.Count);
        Assert.Contains("`logical_type` IS NULL", checks["config_column.logical_type"]);
        Assert.Contains("`precision` IS NULL OR c.`scale` IS NULL", checks["config_column.precision/scale"]);
        Assert.Contains("CAST(f.yz_project_id AS BINARY) <> CAST(@p0 AS BINARY)", checks["config_page_column.yz_project_id"]);
        Assert.Contains("`is_unique` IS NULL", checks["config_index.is_unique"]);
        Assert.Contains("CAST(c.config_table_id AS BINARY)", checks["config_column.logical_type"]);
        Assert.Contains("CAST(f.config_page_id AS BINARY)", checks["config_page_column.yz_project_id"]);
        Assert.Contains("CAST(i.config_table_id AS BINARY)", checks["config_index.is_unique"]);
        Assert.Contains("c.yz_project_id IS NULL", checks["config_column.yz_project_id"]);
        Assert.Contains("i.yz_project_id IS NULL", checks["config_index.yz_project_id"]);
        Assert.Contains("CAST(i.id AS BINARY) = CAST(f.config_index_id AS BINARY)", checks["config_index_column.yz_project_id"]);
        Assert.Contains("CAST(c.config_table_id AS BINARY) = CAST(t.id AS BINARY)", checks["config_index_column.yz_project_id"]);
        Assert.All(checks.Values, sql =>
        {
            Assert.StartsWith("SELECT ", sql);
            Assert.Contains("yz_project_id AS BINARY) = CAST(@p0 AS BINARY)", sql);
            Assert.Contains("delete_no IS NULL", sql);
            Assert.EndsWith("LIMIT 1", sql);
        });
    }
    private static readonly byte[] Source = Bytes("""
        {"schemaVersion":1,"yzProjectId":"101","permissionMode":"RESOURCE",
         "permissionFlags":{"supplementalEnabled":true,"childPageGrantsEnabled":true,"registeredMenuUsesPagePermission":true},
         "yzAdminTypes":[{"id":"102"}],"configFirstMenus":[{"id":"109","yzAdminTypeId":"102"}],"configSecondMenus":[{"id":"110"}],
         "configTables":[{"id":"103","configFirstMenuId":"109","tableName":"record"}],
         "configPages":[{"id":"104","configFirstMenuId":"109","configTableId":"103"},{"id":"105","configFirstMenuId":"109","configTableId":"103"}],
         "configCustomPages":[{"id":"106","configFirstMenuId":"109","pagePath":"pages/custom/editor"}],
         "configButtons":[{"id":"112","configPageId":"104","yzProjectId":"101"}],"yzRoles":[{"id":"107","yzAdminTypeId":"102"}]}
        """);
    private static readonly byte[] Published = Bytes("""
        {"yzProjectId":"101","databaseProvider":"mysql","yzAdminTypes":[{"id":"102","yzProjectId":"101"}],
         "configTables":[{"id":"103","tableName":"record","yzProjectId":"101"}],
         "configPages":[{"id":"104","configTableId":"103","yzProjectId":"101","yzAdminTypeId":"102"},
                        {"id":"105","configTableId":"103","yzProjectId":"101","yzAdminTypeId":"102"}],
         "configCustomPages":[{"id":"106","yzProjectId":"101","yzAdminTypeId":"102","isQuery":1,"pagePath":"/pages/custom/editor"}],
         "configMenus":[{"id":"109","yzProjectId":"101","yzAdminTypeId":"102","kind":"DIRECTORY"},
                        {"id":"110","parentMenuId":"109","yzProjectId":"101","yzAdminTypeId":"102","kind":"GENERATED_PAGE","configPageId":"105"}],
         "configButtons":[{"id":"112","configPageId":"104","yzProjectId":"101"}],
         "configChildren":[{"id":"111","parentConfigPageId":"104","childConfigPageId":"105"}]}
        """);

    /// <summary>转换计划和发布目录同时漂移也不能改动原两表的目录、后台或页面绑定。</summary>
    [Theory]
    [InlineData("aligned", "110", null)]
    [InlineData("move-root", "110", "parent_menu_id")]
    [InlineData("flatten", "110", "parent_menu_id")]
    [InlineData("change-page", "110", "config_page_id")]
    [InlineData("change-to-custom-page", "110", "config_custom_page_id")]
    [InlineData("root-parent", "109", "parent_menu_id")]
    [InlineData("root-admin", "130", "yz_admin_type_id")]
    [InlineData("stored-table", "110", "config_table_id")]
    public void Publication_compares_menu_bindings_with_the_original_snapshot(string scenario, string menuId, string? changedField)
    {
        var source = JsonNode.Parse(Source)!;
        source["yzAdminTypes"]!.AsArray().Add(JsonNode.Parse("""{"id":"132"}"""));
        source["configFirstMenus"]!.AsArray().Add(JsonNode.Parse("""{"id":"130","yzAdminTypeId":"102"}"""));
        source["configSecondMenus"] = JsonNode.Parse("""
            [{"id":"110","configFirstMenuId":"109","parentConfigSecondMenuId":"131","configPageId":"105","configCustomPageId":null,"configTableId":"103"},
             {"id":"131","configFirstMenuId":"109","parentConfigSecondMenuId":null,"configPageId":null,"configCustomPageId":null}]
            """);
        if (scenario == "stored-table") source["configSecondMenus"]![0]!["configTableId"] = "141";
        var snapshot = Bytes(source.ToJsonString());
        var conversion = JsonNode.Parse(Conversion(snapshot))!;
        var published = JsonNode.Parse(Published)!;
        published["yzAdminTypes"]!.AsArray().Add(JsonNode.Parse("""{"id":"132","yzProjectId":"101"}"""));
        foreach (var catalog in new[] { conversion, published })
        {
            var menus = catalog["configMenus"]!.AsArray();
            menus.Add(JsonNode.Parse("""{"id":"130","yzProjectId":"101","yzAdminTypeId":"102","kind":"DIRECTORY"}"""));
            menus.Add(JsonNode.Parse("""{"id":"131","yzProjectId":"101","yzAdminTypeId":"102","kind":"DIRECTORY","parentMenuId":"109"}"""));
            menus.Single(menu => menu!["id"]!.ToString() == "110")!["parentMenuId"] = "131";
            var subject = menus.Single(menu => menu!["id"]!.ToString() == menuId)!;
            switch (scenario)
            {
                case "move-root" or "root-parent": subject["parentMenuId"] = "130"; break;
                case "flatten": subject["parentMenuId"] = "109"; break;
                case "change-page": subject["configPageId"] = "104"; break;
                case "change-to-custom-page":
                    subject["kind"] = "CUSTOM_PAGE";
                    subject["configPageId"] = null;
                    subject["configCustomPageId"] = "106";
                    break;
                case "root-admin": subject["yzAdminTypeId"] = "132"; break;
            }
        }

        var plan = Bytes(conversion.ToJsonString());
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (changedField is null)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }
        var child = menuId == "110";
        Assert.Contains(new PublicationIssue("menu", menuId, "legacy-menu-binding-changed",
            OriginalParentId: child ? "131" : null, OriginalTargetId: child ? "105" : null, Action: changedField), review.Issues);
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
    }

    /// <summary>单表接管仍保留原菜单展示和跳转设置，转换计划或发布目录改变时均不得写入。</summary>
    [Theory]
    [InlineData("name", "\"其它入口\"", "name", false)]
    [InlineData("name", "\"其它入口\"", "name", true)]
    [InlineData("sortNo", "8", "sort_no", false)]
    [InlineData("iconName", "\"folder\"", "icon_name", false)]
    [InlineData("visibleScheme", "\"其它显示条件\"", "visible_scheme", false)]
    [InlineData("isHidden", "1", "is_hidden", false)]
    [InlineData("isShowCount", "0", "is_show_count", false)]
    [InlineData("navigateUrl", "\"/pages/yzp/record-list-105?view=other#top\"", "navigate_url", false)]
    [InlineData("navigateUrl", "\"/pages/yzp/record-list-105?view=original\"", "navigate_url", true)]
    [InlineData("navigateUrl", "\"/pages/yzp/record-list-104?view=original#top\"", "navigate_url", false)]
    [InlineData("navigateUrl", "\"pages/yzp/record-list-105?view=original#top\"", null, false)]
    public void Publication_preserves_original_menu_behavior(string property, string value, string? difference, bool alterPlan)
    {
        var source = JsonNode.Parse(Source)!;
        var original = source["configSecondMenus"]![0]!;
        original["name"] = "原入口";
        original["sortNo"] = "-5";
        original["iconName"] = "list";
        original["visibleScheme"] = "Always";
        original["isShowCount"] = 1;
        original["navigateUrl"] = "record-list-105?view=original#top";
        var snapshot = Bytes(source.ToJsonString());
        var conversion = JsonNode.Parse(Conversion(snapshot))!;
        var published = JsonNode.Parse(Published)!;
        var planned = conversion["configMenus"]!.AsArray().Single(menu => menu!["id"]!.GetValue<string>() == "110")!;
        var released = published["configMenus"]!.AsArray().Single(menu => menu!["id"]!.GetValue<string>() == "110")!;
        foreach (var menu in new[] { planned, released })
        {
            menu["name"] = "原入口";
            menu["sortNo"] = -5;
            menu["iconName"] = "list";
            menu["visibleScheme"] = "Always";
            menu["isShowCount"] = 1;
            menu["navigateUrl"] = "/pages/yzp/record-list-105?view=original#top";
        }
        Assert.True(CheckPublication(snapshot, Bytes(conversion.ToJsonString()), Bytes(published.ToJsonString())).PublicationAligned);

        released[property] = JsonNode.Parse(value);
        if (alterPlan) planned[property] = JsonNode.Parse(value);
        var plan = Bytes(conversion.ToJsonString());
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (difference is null)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }
        Assert.Equal(new PublicationIssue("menu", "110", "legacy-menu-setting-changed",
            OriginalParentId: "109", OriginalTargetId: "105", Action: difference), Assert.Single(review.Issues));
        Assert.DoesNotContain("其它", JsonSerializer.Serialize(review.Issues, YzpCutoverDataCommand.Json));
        Assert.DoesNotContain("?view=", JsonSerializer.Serialize(review.Issues, YzpCutoverDataCommand.Json));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    [Fact]
    public void Write_plan_binds_source_and_publication_and_preserves_empty_override()
    {
        var plan = Create();
        Assert.Equal([109L, 110L], plan.Menus.Select(row => row.Id));
        Assert.Equal(0L, plan.Menus[0].Values["insert_manager_id"]);
        Assert.Equal(4, plan.Owners.Count);
        Assert.Equal(4, plan.Grants.Count);
        var grant = Assert.Single(plan.Grants, grant => grant.Column == "config_page_id" && grant.Resource == 105);
        using var document = JsonDocument.Parse(grant.Document);
        Assert.True(document.RootElement.GetProperty("childOverride").GetBoolean());
        Assert.Empty(document.RootElement.GetProperty("actions").EnumerateArray());
        Assert.Throws<InvalidOperationException>(() => Read([.. Source, (byte)' '], Conversion(), Published));
        Assert.Throws<InvalidOperationException>(() => Read(Source, Conversion(),
            Bytes(Encoding.UTF8.GetString(Published).Replace("\"configPageId\":\"105\"", "\"configPageId\":\"104\"", StringComparison.Ordinal))));
        Assert.Throws<InvalidOperationException>(() => Read(Source,
            Bytes(Encoding.UTF8.GetString(Conversion()).Replace("\"buttonIds\":[\"112\"]", "\"buttonIds\":[\"500\"]", StringComparison.Ordinal)), Published));
    }

    /// <summary>原按钮配置变化须先审查，包含未直接授给普通角色的已发布按钮。</summary>
    [Theory]
    [InlineData("actionType", "action_type", "2", true)]
    [InlineData("sql", "sql", "\"/admin/custom/synthetic-new\"", true)]
    [InlineData("sql", "sql", "null", true)]
    [InlineData("visibleRuleJson", "visible_rule_json", "\"{\\\"synthetic\\\":false}\"", true)]
    [InlineData("visibleRuleJson", "visible_rule_json", "{\"synthetic\":true}", true)]
    [InlineData("name", "name", "\"改名\"", true)]
    [InlineData("isNeedConfirm", "is_need_confirm", "0", true)]
    [InlineData("saveOption", "save_option", "\"NotSave\"", false)]
    [InlineData("place", "place", "\"Grid\"", false)]
    public void Publication_preserves_existing_button_settings(string key, string column, string value, bool roleGrant)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var oldButton = source["configButtons"]![0]!;
        var button = published["configButtons"]![0]!;
        const string target = "/admin/custom/synthetic-original";
        const string rule = "{\"synthetic\":true}";
        oldButton["sqlSha256"] = YzpCutoverDataCommand.ButtonSettingDigest(target);
        oldButton["visibleRuleJsonSha256"] = YzpCutoverDataCommand.ButtonSettingDigest(rule);
        oldButton["actionType"] = "1";
        oldButton["name"] = "原按钮";
        oldButton["isNeedConfirm"] = 1;
        oldButton["confirmMsg"] = "";
        oldButton["afterAction"] = "";
        oldButton["saveOption"] = "Save";
        oldButton["place"] = "Edit";
        button["sql"] = target;
        button["visibleRuleJson"] = rule;
        button["actionType"] = 1;
        button["name"] = "原按钮";
        button["isNeedConfirm"] = 1;
        button["saveOption"] = "Save";
        button["place"] = "Edit";
        var snapshot = Bytes(source.ToJsonString());
        var conversion = JsonNode.Parse(Conversion(snapshot))!;
        if (!roleGrant) conversion["roleGrants"]![0]!["buttonIds"] = new JsonArray();
        var plan = Bytes(conversion.ToJsonString());
        Assert.True(CheckPublication(snapshot, plan, Bytes(published.ToJsonString())).PublicationAligned);

        button[key] = JsonNode.Parse(value);
        var changed = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, changed);
        Assert.Equal(new PublicationIssue("button", "112", "legacy-button-setting-changed", OriginalTargetId: "104", Action: column),
            Assert.Single(review.Issues));
        Assert.DoesNotContain("synthetic", JsonSerializer.Serialize(review));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, changed, switchTemplateVersion: true));
    }

    /// <summary>未分配菜单和页面授权的字典表仍影响关系读写，必须保留原表身份和存储模式。</summary>
    [Theory]
    [InlineData("isRongyu", "is_rongyu", "0", "1", "legacy-table-setting-changed")]
    [InlineData("isRongyu", "is_rongyu", "1", "0", "legacy-table-setting-changed")]
    [InlineData("isRongyu", "is_rongyu", "null", "1", "legacy-table-setting-invalid")]
    [InlineData("isRongyu", "is_rongyu", "2", "1", "legacy-table-setting-invalid")]
    [InlineData("isView", "is_view", "1", "0", "legacy-table-setting-changed")]
    [InlineData("isView", "is_view", "0", "1", "legacy-table-setting-changed")]
    [InlineData("isFunctionTable", "is_function_table", "0", "1", "legacy-table-setting-changed")]
    [InlineData("tableName", "table_name", "\"dictionary\"", "\"changed_dictionary\"", "legacy-table-binding-changed")]
    [InlineData("yzProjectId", "yz_project_id", "\"101\"", "\"202\"", "legacy-table-binding-changed")]
    public void Publication_preserves_retained_dictionary_table_settings(string key, string column, string from, string to, string reason)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var original = JsonNode.Parse("""
            {"id":"118","tableName":"dictionary","configFirstMenuId":"109","yzProjectId":"101","isRongyu":1,"isView":0,"isFunctionTable":0}
            """)!;
        var released = original.DeepClone();
        source["configTables"]!.AsArray().Add(original);
        published["configTables"]!.AsArray().Add(released);
        var initialSnapshot = Bytes(source.ToJsonString());
        var conversion = JsonNode.Parse(Conversion(initialSnapshot))!;
        conversion["tableOwners"]!.AsArray().Add(JsonNode.Parse("""{"id":"118","yzAdminTypeId":"102"}"""));
        Assert.True(CheckPublication(initialSnapshot, Bytes(conversion.ToJsonString()), Bytes(published.ToJsonString())).PublicationAligned);

        original[key] = JsonNode.Parse(from);
        released[key] = JsonNode.Parse(to);
        var snapshot = Bytes(source.ToJsonString());
        conversion["sourceSha256"] = Digest(snapshot);
        var plan = Bytes(conversion.ToJsonString());
        var changed = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, changed);
        Assert.Equal(new PublicationIssue("table", "118", reason, Action: column), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, changed));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, changed, switchTemplateVersion: true));
    }

    /// <summary>按原页与字段的绑定核对规则，差异报告不包含初始值和筛选值。</summary>
    [Theory]
    [InlineData("initValue", "init_value", "\"synthetic-other\"")]
    [InlineData("initValue", "init_value", "null")]
    [InlineData("queryDefaultValue", "query_default_value", "\" synthetic-filter \"")]
    [InlineData("detailGroupKey", "detail_group_key", "\"another\"")]
    [InlineData("isInEdit", "is_in_edit", "0")]
    [InlineData("isInFilter", "is_in_filter", "0")]
    [InlineData("isAutoSaveAfterChange", "is_auto_save_after_change", "false")]
    public void Publication_preserves_retained_page_field_rules(string key, string column, string change)
    {
        var source = JsonNode.Parse(Source)!;
        var released = JsonNode.Parse(Published)!;
        var before = JsonNode.Parse("""
            {"id":"114","configPageId":"105","configColumnId":"119","detailGroupKey":"base","isInEdit":1,"isInFilter":1,"isAutoSaveAfterChange":1}
            """)!;
        var field = before.DeepClone();
        source["configPageColumns"] = new JsonArray(before);
        released["configPageColumns"] = new JsonArray(field);
        const string initial = "synthetic-init", filter = "synthetic-filter";
        before["initValueSha256"] = YzpCutoverDataCommand.PageFieldValueDigest(initial);
        before["queryDefaultValueSha256"] = YzpCutoverDataCommand.PageFieldValueDigest(filter);
        field["initValue"] = initial;
        field["queryDefaultValue"] = filter;
        field["isAutoSaveAfterChange"] = true;
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        Assert.True(CheckPublication(snapshot, plan, Bytes(released.ToJsonString())).PublicationAligned);

        field[key] = JsonNode.Parse(change);
        var changed = Bytes(released.ToJsonString());
        var review = CheckPublication(snapshot, plan, changed);
        Assert.Equal(new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed",
            OriginalParentId: "105", OriginalTargetId: "119", Action: column), Assert.Single(review.Issues));
        Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(review));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, changed, switchTemplateVersion: true));
    }

    /// <summary>原详情字段的实际可编辑状态必须保留，列表专用字段不受详情开关影响。</summary>
    [Theory]
    [InlineData("1", "0", true, true)]
    [InlineData("null", "true", true, true)]
    [InlineData("1", "true", true, false)]
    [InlineData("1", "0", false, false)]
    public void Publication_preserves_retained_detail_field_read_only(string original, string published, bool inEdit, bool blocked)
    {
        var source = JsonNode.Parse(Source)!;
        var released = JsonNode.Parse(Published)!;
        var before = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119"}""")!;
        before["isInEdit"] = inEdit ? 1 : 0;
        var field = before.DeepClone();
        before["isReadOnly"] = JsonNode.Parse(original);
        field["isReadOnly"] = JsonNode.Parse(published);
        source["configPageColumns"] = new JsonArray(before);
        released["configPageColumns"] = new JsonArray(field);
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(released.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);

        if (!blocked)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed",
            OriginalParentId: "105", OriginalTargetId: "119", Action: "is_read_only"), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>接管保留原详情必填开关，兼容别名及空值，列表专用字段继续按原范围发布。</summary>
    [Theory]
    [InlineData("1", "isRequired", "0", true, true)]
    [InlineData("null", "isRequired", "1", true, true)]
    [InlineData("0", "isMust", "true", true, true)]
    [InlineData("1", "isMust", "true", true, false)]
    [InlineData("null", "isRequired", "0", true, false)]
    [InlineData("1", "isRequired", "0", false, false)]
    public void Publication_preserves_retained_detail_field_required(string original, string flag, string value, bool inEdit, bool blocked)
    {
        var source = JsonNode.Parse(Source)!;
        var released = JsonNode.Parse(Published)!;
        var before = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119"}""")!;
        before["isInEdit"] = inEdit ? 1 : 0;
        var field = before.DeepClone();
        before["isMust"] = JsonNode.Parse(original);
        field[flag] = JsonNode.Parse(value);
        source["configPageColumns"] = new JsonArray(before);
        released["configPageColumns"] = new JsonArray(field);
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(released.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);

        if (!blocked)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed",
            OriginalParentId: "105", OriginalTargetId: "119", Action: "is_must"), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>列表启停和可见字段的统计类型独立核对，关闭统计时不比较未生效的字段配置。</summary>
    [Theory]
    [InlineData("1", "0", 1, 1, true, "is_sum")]
    [InlineData("null", "true", null, 1, true, "is_sum")]
    [InlineData("1", "1", 1, 2, true, "sum_kind")]
    [InlineData("1", "1", 3, 2, true, "sum_kind")]
    [InlineData("1", "1", null, 1, true, "sum_kind")]
    [InlineData("1", "true", 1, 1, true, null)]
    [InlineData("1", "1", null, 0, true, null)]
    [InlineData("1", "1", 1, 2, false, null)]
    [InlineData("0", "0", 1, 2, true, null)]
    public void Publication_preserves_original_list_statistics(string original, string published, int? sourceKind,
        int publishedKind, bool visible, string? difference)
    {
        var source = JsonNode.Parse(Source)!;
        var released = JsonNode.Parse(Published)!;
        var oldPage = source["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!;
        var newPage = released["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!;
        oldPage["isSum"] = JsonNode.Parse(original);
        newPage["isSum"] = JsonNode.Parse(published);
        var oldField = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119"}""")!;
        oldField["isInGrid"] = visible ? 1 : 0;
        var newField = oldField.DeepClone();
        oldField["sumKind"] = sourceKind;
        newField["sumKind"] = publishedKind;
        source["configPageColumns"] = new JsonArray(oldField);
        released["configPageColumns"] = new JsonArray(newField);
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(released.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);

        if (difference is null)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        var issue = difference == "is_sum"
            ? new PublicationIssue("page", "105", "legacy-page-statistics-changed", OriginalTargetId: "103", Action: difference)
            : new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed",
                OriginalParentId: "105", OriginalTargetId: "119", Action: difference);
        Assert.Equal(issue, Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>页级筛选总开关单独核对，有字段时保留独立元数据的兼容缺省。</summary>
    [Theory]
    [InlineData(1, "0", true)]
    [InlineData(0, "1", true)]
    [InlineData(null, "omitted", true)]
    [InlineData(null, "null", false)]
    [InlineData(1, "omitted", false)]
    [InlineData(1, "true", false)]
    public void Publication_preserves_original_page_search_switch(int? original, string published, bool changed)
    {
        var source = JsonNode.Parse(Source)!;
        var catalog = JsonNode.Parse(Published)!;
        var oldPage = source["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!;
        var page = catalog["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!;
        oldPage["isSearch"] = original;
        if (published != "omitted") page["isSearch"] = JsonNode.Parse(published);
        catalog["configPageColumns"] = new JsonArray(JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119","isInFilter":1}"""));
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(catalog.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (!changed)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page", "105", "legacy-page-list-changed",
            OriginalTargetId: "103", Action: "is_search"), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>接管核对原列表的有效分页和移动布局，保留关闭分页的零值。</summary>
    [Theory]
    [InlineData(null, 20, 1, 1, "page_size")]
    [InlineData(14, 20, 1, 1, "page_size")]
    [InlineData(0, 15, 1, 1, "page_size")]
    [InlineData(14, 14, 2, 1, "mobile_list_page_style_type")]
    [InlineData(null, 15, 1, null, null)]
    [InlineData(0, 0, 3, 3, null)]
    public void Publication_preserves_original_list_pagination_and_layout(
        int? originalSize, int publishedSize, int originalLayout, int? publishedLayout, string? difference)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var oldPage = source["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!;
        var page = published["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!;
        oldPage["pageSize"] = originalSize;
        oldPage["mobileListPageStyleType"] = originalLayout;
        page["pageSize"] = publishedSize;
        page["mobileListPageStyleType"] = publishedLayout;
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (difference is null)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page", "105", "legacy-page-list-changed",
            OriginalTargetId: "103", Action: difference), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>详情发布保留有效列数、按钮位置和分组顺序，兼容原空布局并拦截坏定义。</summary>
    [Theory]
    [InlineData("rename", "detail_layout")]
    [InlineData("reorder", "detail_layout")]
    [InlineData("disabled-groups", "detail_layout")]
    [InlineData("bad-source", "detail_layout")]
    [InlineData("bad-published", "detail_layout")]
    [InlineData("columns", "cols")]
    [InlineData("buttons", "detail_page_buttons_position")]
    [InlineData("bad-position", "detail_page_buttons_position")]
    [InlineData("equivalent-json", null)]
    [InlineData("defaults", null)]
    [InlineData("no-detail", null)]
    public void Publication_preserves_original_detail_layout(string scenario, string? difference)
    {
        const string layout = """{"version":1,"mode":"tabs","groups":[{"key":"base","name":"synthetic-base"},{"key":"more","name":"synthetic-more"}]}""";
        var source = JsonNode.Parse(Source)!;
        var released = JsonNode.Parse(Published)!;
        var oldPage = source["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!;
        var newPage = released["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!;
        var sourceLayout = scenario switch
        {
            "defaults" => null,
            "bad-source" => "bad-layout",
            "disabled-groups" => layout.Replace("\"tabs\"", "\"none\"", StringComparison.Ordinal),
            _ => layout
        };
        oldPage["detailLayoutSha256"] = YzpCutoverDataCommand.DetailLayoutDigest(sourceLayout);
        oldPage["cols"] = scenario == "defaults" ? 0 : 2;
        oldPage["detailPageButtonsPosition"] = scenario == "defaults" ? 0 : 1;
        newPage["cols"] = scenario == "columns" ? 3 : 2;
        newPage["detailPageButtonsPosition"] = scenario switch { "buttons" or "defaults" => 0, "bad-position" => 2, _ => 1 };
        newPage["detailLayout"] = scenario switch
        {
            "rename" => layout.Replace("synthetic-more", "synthetic-changed", StringComparison.Ordinal),
            "reorder" => """{"version":1,"mode":"tabs","groups":[{"key":"more","name":"synthetic-more"},{"key":"base","name":"synthetic-base"}]}""",
            "equivalent-json" => """{"groups":[{"name":" synthetic-base ","key":"base"},{"name":"synthetic-more","key":"more"}],"version":1,"mode":"tabs"}""",
            "bad-published" or "no-detail" => "{bad-layout}",
            "defaults" or "disabled-groups" => """{"version":1,"mode":"none","groups":[]}""",
            _ => layout
        };
        if (scenario == "no-detail")
        {
            oldPage["isNotGenerateDetailPage"] = 1;
            newPage["isNotGenerateDetailPage"] = 1;
        }

        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(released.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (difference is null)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page", "105", "legacy-page-detail-changed",
            OriginalTargetId: "103", Action: difference), Assert.Single(review.Issues));
        Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(review));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>留用详情的表单参数触发与候选刷新分别核对，原关闭值兼容空值。</summary>
    [Theory]
    [InlineData("isAutoPostBack", "is_auto_post_back", "1", "0", true)]
    [InlineData("isAutoPostBackQuery", "is_auto_post_back_query", "1", "0", true)]
    [InlineData("isAutoPostBackQuery", "is_auto_post_back_query", "null", "true", true)]
    [InlineData("isAutoPostBack", "is_auto_post_back", "1", "true", false)]
    [InlineData("isAutoPostBackQuery", "is_auto_post_back_query", "null", "0", false)]
    public void Publication_preserves_detail_column_form_postback(
        string key, string storage, string oldFlag, string newFlag, bool blocked)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var field = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119","isInEdit":1}""")!;
        var original = JsonNode.Parse("""{"id":"119","configTableId":"103","columnName":"related_id","isVirtualColumn":0,"controlKind":"List"}""")!;
        var target = original.DeepClone();
        original[key] = JsonNode.Parse(oldFlag);
        target[key] = JsonNode.Parse(newFlag);
        source["configPageColumns"] = new JsonArray(field);
        source["configColumns"] = new JsonArray(original);
        published["configPageColumns"] = new JsonArray(field.DeepClone());
        published["configColumns"] = new JsonArray(target);

        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (!blocked)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed",
            OriginalParentId: "105", OriginalTargetId: "119", Action: storage), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>同实体同列重建可继续接管，调换页面、物理列、表或存储性质均须拦截。</summary>
    [Theory]
    [InlineData("same-column-alias", null)]
    [InlineData("same-column-legacy-filter", null)]
    [InlineData("same-column-lost-filter", "is_in_filter")]
    [InlineData("same-column-lost-grid", "is_in_grid")]
    [InlineData("same-id-opened-grid", "is_in_grid")]
    [InlineData("same-column-grid-alias", null)]
    [InlineData("same-column-lost-read-only", "is_read_only")]
    [InlineData("same-column-lost-required", "is_must")]
    [InlineData("same-column-changed-statistic", "sum_kind")]
    [InlineData("same-column-lost-postback", "is_auto_post_back")]
    [InlineData("same-id-changed-control", "control_kind")]
    [InlineData("same-column-changed-visibility", "visible_condition")]
    [InlineData("list-only-visibility", null)]
    [InlineData("same-rule-outer-space", null)]
    [InlineData("same-column-id", null)]
    [InlineData("different-page", "config_page_id")]
    [InlineData("different-column", "config_column_id")]
    [InlineData("different-table", "config_column_id")]
    [InlineData("physical-to-virtual", "config_column_id")]
    [InlineData("same-id-different-name", "config_column_id")]
    [InlineData("missing-column-proof", "config_column_id")]
    public void Publication_verifies_retained_page_field_bindings(string scenario, string? difference)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var oldField = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119","isInFilter":1,"isInEdit":1,"isInGrid":1,"isReadOnly":1}""")!;
        var oldColumn = JsonNode.Parse("""{"id":"119","configTableId":"103","columnName":"related_id","isVirtualColumn":0}""")!;
        const string visibility = """{"logic":"AND","conditions":[{"field":"stage","operator":"eq","value":"synthetic-stage"}]}""";
        var field = oldField.DeepClone();
        oldColumn["controlKind"] = "List";
        oldColumn["visibleConditionSha256"] = YzpCutoverDataCommand.ButtonSettingDigest(visibility);
        var column = oldColumn.DeepClone();
        column.AsObject().Remove("visibleConditionSha256");
        column["visibleCondition"] = visibility;
        source["configPageColumns"] = new JsonArray(oldField);
        if (scenario != "missing-column-proof") source["configColumns"] = new JsonArray(oldColumn);
        published["configPageColumns"] = new JsonArray(field);
        published["configColumns"] = new JsonArray(column);
        if (scenario is not ("same-column-id" or "same-id-different-name" or "same-id-changed-control" or "same-id-opened-grid" or "different-page"))
        {
            column["id"] = "128";
            field["configColumnId"] = "128";
        }
        switch (scenario)
        {
            case "same-column-legacy-filter": field.AsObject().Remove("isInFilter"); field["isSearch"] = 1; break;
            case "same-column-lost-filter": field["isInFilter"] = 0; break;
            case "same-column-lost-grid": field["isInGrid"] = 0; break;
            case "same-id-opened-grid": oldField["isInGrid"] = 0; break;
            case "same-column-grid-alias": field.AsObject().Remove("isInGrid"); field["isShow"] = 1; break;
            case "same-column-lost-read-only": field["isReadOnly"] = 0; break;
            case "same-column-lost-required": oldField["isMust"] = 1; break;
            case "same-column-lost-postback": oldColumn["isAutoPostBack"] = 1; break;
            case "same-column-changed-statistic":
                source["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!["isSum"] = 1;
                published["configPages"]!.AsArray().Single(item => item!["id"]!.ToString() == "105")!["isSum"] = 1;
                oldField["sumKind"] = 2;
                field["sumKind"] = 1;
                break;
            case "same-id-changed-control": column["controlKind"] = "Text"; break;
            case "same-column-changed-visibility": column["visibleCondition"] = ""; break;
            case "list-only-visibility":
                oldField["isInEdit"] = 0;
                field["isInEdit"] = 0;
                column["visibleCondition"] = "";
                break;
            case "same-rule-outer-space": column["visibleCondition"] = " \t" + visibility + " "; break;
            case "different-page": field["configPageId"] = "104"; break;
            case "different-column" or "same-id-different-name": column["columnName"] = "different_id"; break;
            case "different-table": column["configTableId"] = "122"; break;
            case "physical-to-virtual": column["isVirtualColumn"] = 1; break;
        }
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (difference is null)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }
        Assert.Equal(difference is "is_in_filter" or "is_in_grid" or "is_read_only" or "is_must" or "sum_kind" or
            "control_kind" or "visible_condition" or "is_auto_post_back"
                ? new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed",
                    OriginalParentId: "105", OriginalTargetId: field["configColumnId"]!.GetValue<string>(), Action: difference)
                : new PublicationIssue("page-field", "114", "legacy-page-field-binding-changed",
                    OriginalParentId: "105", OriginalTargetId: "119", Action: difference),
            Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>常量映射保留原标签、值和顺序，详情只核对实际生效的覆盖值。</summary>
    [Theory]
    [InlineData("ConstList", 1, 0, null, " \t", null, false)]
    [InlineData("ConstDownList", 1, 0, null, "新页面|1,弹出层|2", null, false)]
    [InlineData("ConstList", 1, 0, null, "新页面|1,弹出层|1", null, true)]
    [InlineData("ConstDownList", 1, 0, "弹出层|2", null, null, true)]
    [InlineData("ConstList", 1, 0, "弹出层|2", "弹出层|2", null, false)]
    [InlineData("ConstDownList", 0, 1, null, null, "弹出层|2,新页面|1", true)]
    [InlineData("ConstList", 0, 1, null, "其它|3", null, false)]
    [InlineData("ConstList", 0, 0, null, null, "其它|3", false)]
    public void Publication_preserves_retained_constant_options(string kind, int detail, int grid,
        string? oldOverride, string? newOverride, string? newBase, bool rejected)
    {
        const string options = "新页面|1,弹出层|2";
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var oldField = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119"}""")!;
        oldField["isInEdit"] = detail;
        oldField["isInGrid"] = grid;
        var field = oldField.DeepClone();
        oldField["controlDetailSha256"] = YzpCutoverDataCommand.PageFieldValueDigest(oldOverride);
        field["controlDetail"] = newOverride;
        var oldColumn = JsonNode.Parse("""{"id":"119","configTableId":"103","columnName":"open_type","isVirtualColumn":0}""")!;
        oldColumn["controlKind"] = kind;
        var column = oldColumn.DeepClone();
        oldColumn["controlDetailSha256"] = YzpCutoverDataCommand.ButtonSettingDigest(options);
        column["controlDetail"] = newBase ?? options;
        source["configPageColumns"] = new JsonArray(oldField);
        source["configColumns"] = new JsonArray(oldColumn);
        published["configPageColumns"] = new JsonArray(field);
        published["configColumns"] = new JsonArray(column);

        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        Assert.Equal(!rejected, review.PublicationAligned);
        if (rejected)
        {
            Assert.Equal(new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed",
                OriginalParentId: "105", OriginalTargetId: "119", Action: "control_detail"), Assert.Single(review.Issues));
            Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
            Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
        }
        else Read(snapshot, plan, metadata);
    }

    /// <summary>关系候选保留实际生效的表与页明细，包括同物理列重建和原只读筛选。</summary>
    [Theory]
    [InlineData("List", "table-condition", true)]
    [InlineData("SelectPage", "page-order", true)]
    [InlineData("MultiSelectPage", "page-order", true)]
    [InlineData("MultiCheckBoxDatabase", "table-condition", true)]
    [InlineData("CascadeTree", "page-order", true)]
    [InlineData("SelectPage", "recreated", true)]
    [InlineData("List", "readonly-filter", true)]
    [InlineData("List", "formatted", false)]
    [InlineData("List", "same-inherited", false)]
    [InlineData("List", "readonly-no-filter", false)]
    public void Publication_preserves_effective_relation_control_definition(string kind, string scenario, bool blocked)
    {
        const string originalBase = """{"table":"dictionary","orderBy":"id","whereSql":"enabled=1"}""";
        const string originalOrdering = """{"table":"dictionary","orderBy":"sort_no","whereSql":"enabled=1"}""";
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var oldField = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119","isInEdit":1,"isInGrid":1}""")!;
        var oldColumn = JsonNode.Parse("""{"id":"119","configTableId":"103","columnName":"related_id","isVirtualColumn":0}""")!;
        oldColumn["controlKind"] = kind;
        oldColumn["relationControlDetailSha256"] = YzpCutoverDataCommand.RelationControlDigest(originalBase);
        oldField["relationControlDetailSha256"] = YzpCutoverDataCommand.RelationControlDigest(scenario switch
        {
            "page-order" or "readonly-filter" or "readonly-no-filter" or "recreated" => originalOrdering,
            "same-inherited" => originalBase,
            _ => null
        });
        if (scenario is "readonly-filter" or "readonly-no-filter")
        {
            oldField["isReadOnly"] = 1;
            oldField["isInFilter"] = scenario == "readonly-filter" ? 1 : 0;
        }

        var field = oldField.DeepClone();
        var column = oldColumn.DeepClone();
        column["controlDetail"] = scenario switch
        {
            "table-condition" => originalBase.Replace("enabled=1", "enabled=0", StringComparison.Ordinal),
            "formatted" => """{ "whereSql": "enabled=1", "orderBy": "id", "table": "dictionary" }""",
            _ => originalBase
        };
        if (scenario is "page-order" or "readonly-filter" or "readonly-no-filter" or "recreated")
            field["controlDetail"] = originalOrdering.Replace("sort_no", "name", StringComparison.Ordinal);
        if (scenario == "recreated")
        {
            field["id"] = "115";
            column["id"] = "128";
            field["configColumnId"] = "128";
        }

        source["configPageColumns"] = new JsonArray(oldField);
        source["configColumns"] = new JsonArray(oldColumn);
        published["configPageColumns"] = new JsonArray(field);
        published["configColumns"] = new JsonArray(column);
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (!blocked)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed",
            OriginalParentId: "105", OriginalTargetId: scenario == "recreated" ? "128" : "119", Action: "control_detail"),
            Assert.Single(review.Issues));
        Assert.DoesNotContain("enabled=1", JsonSerializer.Serialize(review));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
    }

    /// <summary>原已发布字段须能在同一页面定位。同表、同列重建时继续核对实际展示规则。</summary>
    [Theory]
    [InlineData("removed", "legacy-page-field-not-published", null)]
    [InlineData("removed-with-column", "legacy-page-field-not-published", null)]
    [InlineData("recreated", null, null)]
    [InlineData("substituted", "legacy-page-field-not-published", null)]
    [InlineData("recreated-hidden", "legacy-page-field-rule-changed", "is_in_grid")]
    [InlineData("unused", null, null)]
    public void Publication_preserves_active_fields_when_mapping_id_is_missing(string scenario, string? reason, string? action)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var oldField = JsonNode.Parse("""
            {"id":"114","configPageId":"105","configColumnId":"119","isInGrid":1,"isInEdit":1,"isInFilter":0}
            """)!;
        if (scenario == "unused")
        {
            oldField["isInGrid"] = 0;
            oldField["isInEdit"] = 0;
        }
        var oldColumn = JsonNode.Parse("""{"id":"119","configTableId":"103","columnName":"related_id","isVirtualColumn":0}""")!;
        source["configPageColumns"] = new JsonArray(oldField);
        source["configColumns"] = new JsonArray(oldColumn);

        var column = oldColumn.DeepClone();
        if (scenario == "substituted") column["columnName"] = "another_id";
        published["configColumns"] = scenario == "removed-with-column" ? new JsonArray() : new JsonArray(column);
        var field = oldField.DeepClone();
        field["id"] = "115";
        if (scenario == "recreated-hidden") field["isInGrid"] = 0;
        published["configPageColumns"] = scenario is "recreated" or "substituted" or "recreated-hidden"
            ? new JsonArray(field) : new JsonArray();

        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (reason is null)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        var expected = new List<PublicationIssue>
        {
            new("page-field", "114", reason, OriginalParentId: "105", OriginalTargetId: "119", Action: action),
        };
        if (scenario == "substituted")
            expected.Add(new("page-field", "115", "legacy-page-grid-field-added", OriginalParentId: "105",
                OriginalTargetId: "119", Action: "is_in_grid"));
        Assert.Equal(expected, review.Issues);
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>默认回执中的主键不能替代原列表已配置的编号列或编号筛选。</summary>
    [Theory]
    [InlineData(1, 0, true)]
    [InlineData(0, 1, true)]
    [InlineData(0, 0, false)]
    public void Publication_requires_original_id_grid_and_filter_mappings(int grid, int filter, bool blocked)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var field = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119","isInEdit":1}""")!;
        field["isInGrid"] = grid;
        field["isInFilter"] = filter;
        var column = JsonNode.Parse("""{"id":"119","configTableId":"103","columnName":"id","isVirtualColumn":0}""")!;
        source["configColumns"] = new JsonArray(column);
        source["configPageColumns"] = new JsonArray(field);
        published["configColumns"] = new JsonArray(column.DeepClone());
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (!blocked)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page-field", "114", "legacy-page-field-not-published",
            OriginalParentId: "105", OriginalTargetId: "119"), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>原列表未配置的补充列可留给详情，只有新增列表显示会阻止接管。</summary>
    [Theory]
    [InlineData(1, false, true)]
    [InlineData(1, true, true)]
    [InlineData(0, false, false)]
    public void Publication_checks_unmapped_grid_fields(int show, bool newColumn, bool blocked)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var name = JsonNode.Parse("""{"id":"119","configTableId":"103","columnName":"name","isVirtualColumn":0}""")!;
        var extra = JsonNode.Parse("""{"id":"120","configTableId":"103","columnName":"update_time","isVirtualColumn":0}""")!;
        var nameMapping = JsonNode.Parse("""{"id":"114","configPageId":"105","configColumnId":"119","isInGrid":1}""")!;
        var addedMapping = JsonNode.Parse("""{"id":"115","configPageId":"105","configColumnId":"120","isInEdit":1}""")!;
        addedMapping["isShow"] = show;
        source["configColumns"] = newColumn ? new JsonArray(name) : new JsonArray(name, extra);
        source["configPageColumns"] = new JsonArray(nameMapping);
        published["configColumns"] = new JsonArray(name.DeepClone(), extra.DeepClone());
        published["configPageColumns"] = new JsonArray(nameMapping.DeepClone(), addedMapping);
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (!blocked)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }

        Assert.Equal(new PublicationIssue("page-field", "115", "legacy-page-grid-field-added",
            OriginalParentId: "105", OriginalTargetId: "120", Action: "is_in_grid"), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>幂等重跑只排除同一项目接管所建的准确字段种子，其他字段仍受快照核对。</summary>
    [Theory]
    [InlineData("reviewed", 1)]
    [InlineData("renamed", 2)]
    [InlineData("other-table", 2)]
    [InlineData("virtual", 2)]
    [InlineData("link-drift", 2)]
    [InlineData("control-drift", 2)]
    [InlineData("visibility-drift", 2)]
    [InlineData("options-drift", 2)]
    [InlineData("postback-drift", 2)]
    [InlineData("query-drift", 2)]
    public void Snapshot_omits_only_verified_column_seeds(string scenario, int remaining)
    {
        using var source = JsonDocument.Parse("""{"configColumns":[{"id":"119","configTableId":"103","columnName":"original_id","isVirtualColumn":0}]}""");
        var existing = new Dictionary<string, object?>
        {
            ["id"] = "119", ["configTableId"] = "103", ["columnName"] = "original_id", ["isVirtualColumn"] = 0,
        };
        var seed = new Dictionary<string, object?>
        {
            ["id"] = "128", ["configTableId"] = scenario == "other-table" ? "122" : "103",
            ["columnName"] = scenario == "renamed" ? "unreviewed_id" : "new_id", ["isVirtualColumn"] = scenario == "virtual" ? 1 : 0,
            ["linkConfigPageId"] = scenario == "link-drift" ? "106" : "105",
            ["controlKind"] = scenario == "control-drift" ? "Text" : null,
            ["isAutoPostBack"] = scenario == "postback-drift" ? 1 : 0,
            ["isAutoPostBackQuery"] = scenario == "query-drift" ? 1 : 0,
            ["visibleConditionSha256"] = scenario == "visibility-drift" ? YzpCutoverDataCommand.ButtonSettingDigest("synthetic-drift") : null,
            ["controlDetailSha256"] = scenario == "options-drift" ? YzpCutoverDataCommand.ButtonSettingDigest("synthetic-drift") : null,
        };
        var columns = new List<Dictionary<string, object?>> { existing, seed };
        var live = new Dictionary<string, object> { ["configColumns"] = columns };
        Row[] seeds = [new("config_column", 128, new()
        {
            ["config_table_id"] = 103L, ["column_name"] = "new_id", ["is_virtual_column"] = 0, ["link_config_page_id"] = 105L,
        })];
        YzpCutoverMySqlTarget.RestoreFieldSnapshotProjection(live, source.RootElement, [], seeds);
        Assert.Equal(remaining, columns.Count);
        Assert.Same(existing, columns[0]);
    }

    /// <summary>只还原已审核写入的原列选择页链接，现场改绑不能通过相同快照的复核。</summary>
    [Theory]
    [InlineData("103", "target_id", "105", true)]
    [InlineData("103", "target_id", "106", false)]
    [InlineData("122", "target_id", "105", false)]
    [InlineData("103", "other_id", "105", false)]
    public void Snapshot_restores_only_confirmed_column_selection_link(string table, string name, string page, bool restored)
    {
        using var source = JsonDocument.Parse("""
            {"configColumns":[{"id":"119","configTableId":"103","columnName":"target_id","linkConfigPageId":null}]}
            """);
        var actual = new Dictionary<string, object?>
        {
            ["id"] = "119", ["configTableId"] = table, ["columnName"] = name, ["linkConfigPageId"] = page,
        };
        var live = new Dictionary<string, object> { ["configColumns"] = new List<Dictionary<string, object?>> { actual } };
        var binding = new PickerBinding(new("config_column", 119, new()
        {
            ["config_table_id"] = 103L, ["column_name"] = "target_id", ["link_config_page_id"] = 105L,
        }), new());

        YzpCutoverMySqlTarget.RestoreFieldSnapshotProjection(live, source.RootElement, [binding], []);
        Assert.Equal(restored, JsonElement.DeepEquals(JsonSerializer.SerializeToElement(live), source.RootElement));
        if (!restored) Assert.Equal(page, actual["linkConfigPageId"]);
    }

    /// <summary>已经写定的原目录联动可还原为审核旧值，现场修改的开关仍进入快照复核。</summary>
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void Snapshot_restores_only_confirmed_column_postback_query(int current, bool restored)
    {
        using var source = JsonDocument.Parse("""
            {"configColumns":[{"id":"119","configTableId":"103","columnName":"target_id","isAutoPostBackQuery":0}]}
            """);
        var actual = new Dictionary<string, object?>
        {
            ["id"] = "119", ["configTableId"] = "103", ["columnName"] = "target_id", ["isAutoPostBackQuery"] = current,
        };
        var live = new Dictionary<string, object> { ["configColumns"] = new List<Dictionary<string, object?>> { actual } };
        var binding = new PickerBinding(new("config_column", 119, new()
        {
            ["config_table_id"] = 103L, ["column_name"] = "target_id", ["is_auto_post_back_query"] = 1,
        }), new() { ["is_auto_post_back_query"] = 0 });
        YzpCutoverMySqlTarget.RestoreFieldSnapshotProjection(live, source.RootElement, [binding], []);
        Assert.Equal(restored, JsonElement.DeepEquals(JsonSerializer.SerializeToElement(live), source.RootElement));
        if (!restored) Assert.Equal(current, actual["isAutoPostBackQuery"]);
    }

    /// <summary>幂等重跑只还原审核过的选档列及确实新增的种子，现场规则变更仍进入快照比较。</summary>
    [Theory]
    [InlineData("installed")]
    [InlineData("rule-drift")]
    [InlineData("seed-drift")]
    [InlineData("seed-filter-drift")]
    [InlineData("seed-grid-drift")]
    [InlineData("seed-read-only-drift")]
    [InlineData("seed-required-drift")]
    [InlineData("seed-statistic-drift")]
    [InlineData("seed-options-drift")]
    [InlineData("picker-options-drift")]
    [InlineData("filter-drift")]
    [InlineData("unreviewed-binding")]
    [InlineData("existing-seed")]
    public void Snapshot_replays_only_confirmed_seed_and_picker_field_changes(string scenario)
    {
        const string fieldId = "114", seedId = "116", oldColumn = "119", newColumn = "888";
        var baseline = JsonNode.Parse(Source)!;
        var original = JsonNode.Parse("""
            {"id":"114","configPageId":"105","configColumnId":"119","isInEdit":1,"isInFilter":0,
             "initValueSha256":null,"queryDefaultValueSha256":null,"detailGroupKey":null,"isAutoSaveAfterChange":0,
             "controlDetailSha256":null,"relationControlDetailSha256":null}
            """)!;
        var originalFields = new JsonArray(original);
        baseline["configPageColumns"] = originalFields;
        if (scenario == "existing-seed")
            originalFields.Add(JsonNode.Parse("""{"id":"116","configPageId":"105","configColumnId":"117"}"""));
        using var source = JsonDocument.Parse(baseline.ToJsonString());
        var digest = YzpCutoverDataCommand.PageFieldValueDigest("changed original field");
        const string installedDetail = "受审选择页";
        var actual = new Dictionary<string, object?>
        {
            ["id"] = fieldId, ["configPageId"] = "105", ["configColumnId"] = scenario == "unreviewed-binding" ? "999" : newColumn,
            ["isInEdit"] = 0, ["initValueSha256"] = scenario == "rule-drift" ? digest : null, ["queryDefaultValueSha256"] = null,
            ["detailGroupKey"] = null, ["isAutoSaveAfterChange"] = 0, ["isInFilter"] = scenario == "filter-drift" ? 2 : 1,
            ["controlDetailSha256"] = scenario == "picker-options-drift" ? digest : YzpCutoverDataCommand.PageFieldValueDigest(installedDetail),
            ["relationControlDetailSha256"] = scenario == "picker-options-drift" ? digest : YzpCutoverDataCommand.RelationControlDigest(installedDetail),
        };
        var seed = new Dictionary<string, object?>(actual)
        {
            ["id"] = seedId, ["configColumnId"] = "117", ["isInEdit"] = 1,
            ["isInFilter"] = scenario == "seed-filter-drift" ? 1 : 0,
            ["isInGrid"] = scenario == "seed-grid-drift" ? 1 : 0,
            ["isReadOnly"] = scenario == "seed-read-only-drift" ? 1 : 0,
            ["isMust"] = scenario == "seed-required-drift" ? 1 : 0,
            ["sumKind"] = scenario == "seed-statistic-drift" ? 2 : 0,
            ["initValueSha256"] = scenario == "seed-drift" ? digest : null,
            ["controlDetailSha256"] = scenario == "seed-options-drift" ? digest : null,
            ["relationControlDetailSha256"] = scenario == "seed-options-drift" ? digest : null,
        };
        var fields = new List<Dictionary<string, object?>> { actual, seed };
        var live = new Dictionary<string, object> { ["configPageColumns"] = fields };
        var binding = new PickerBinding(new("config_page_column", 114, new()
        {
            ["config_page_id"] = "105", ["config_column_id"] = newColumn, ["is_in_edit"] = 0, ["is_in_filter"] = 1,
            ["control_detail"] = installedDetail,
        }), new() { ["config_column_id"] = oldColumn, ["is_in_edit"] = 1, ["is_in_filter"] = 0 });
        Row[] seeds = [new("config_page_column", 116, new() { ["config_page_id"] = 105L, ["config_column_id"] = 117L, ["is_in_edit"] = 1 })];

        YzpCutoverMySqlTarget.RestoreFieldSnapshotProjection(live, source.RootElement, [binding], seeds);
        Assert.Equal(scenario is "seed-drift" or "seed-filter-drift" or "seed-grid-drift" or "seed-read-only-drift" or
            "seed-required-drift" or "seed-statistic-drift" or "seed-options-drift" or "existing-seed" ? 2 : 1, fields.Count);
        if (scenario == "picker-options-drift") Assert.Equal(digest, actual["controlDetailSha256"]);
        else Assert.Equal(JsonValueKind.Null, Assert.IsType<JsonElement>(actual["controlDetailSha256"]).ValueKind);
        if (scenario == "picker-options-drift") Assert.Equal(digest, actual["relationControlDetailSha256"]);
        else Assert.Equal(JsonValueKind.Null, Assert.IsType<JsonElement>(actual["relationControlDetailSha256"]).ValueKind);
        if (scenario == "unreviewed-binding") Assert.Equal("999", actual["configColumnId"]);
        else Assert.Equal(oldColumn, Assert.IsType<JsonElement>(actual["configColumnId"]).GetString());
        Assert.Equal(1, Assert.IsType<JsonElement>(actual["isInEdit"]).GetInt32());
        if (scenario == "filter-drift") Assert.Equal(2, actual["isInFilter"]);
        else Assert.Equal(0, Assert.IsType<JsonElement>(actual["isInFilter"]).GetInt32());
        Assert.Equal(scenario == "rule-drift" ? digest : null, actual["initValueSha256"]);
        if (scenario == "installed")
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(fields), source.RootElement.GetProperty("configPageColumns")));
    }

    /// <summary>原嵌入子页可从父详情打开，发布预检须保留关系、顺序和打开方式。</summary>
    [Theory]
    [InlineData("missing", "not-published", null)]
    [InlineData("deleted", "not-published", null)]
    [InlineData("retargeted", "binding-changed", null)]
    [InlineData("project", "binding-changed", null)]
    [InlineData("order", "legacy-child-setting-changed", "sort_no")]
    [InlineData("popup", "legacy-child-setting-changed", "child_page_open_type")]
    [InlineData("added", "legacy-child-link-added", null)]
    public void Publication_preserves_captured_child_links(string scenario, string reason, string? field)
    {
        var source = JsonNode.Parse(Source)!;
        source["configChildren"] = JsonNode.Parse("""
            [{"id":"111","parentConfigPageId":"104","childConfigPageId":"105","sortNo":"5","childPageOpenType":null}]
            """);
        var sourceBytes = Bytes(source.ToJsonString());
        var conversion = JsonNode.Parse(Conversion(sourceBytes))!;
        // 原页没有显式子页授权时，父详情仍会经由这条关系显示子页。
        conversion["roleGrants"]![0]!.AsObject().Remove("pageGrantDocuments");
        var conversionBytes = Bytes(conversion.ToJsonString());
        var released = JsonNode.Parse(Published)!;
        var links = released["configChildren"]!.AsArray();
        var link = links[0]!.AsObject();
        link["sortNo"] = 5;
        link["childPageOpenType"] = 1;
        Assert.True(CheckPublication(sourceBytes, conversionBytes, Bytes(released.ToJsonString())).PublicationAligned);
        switch (scenario)
        {
            case "missing": links.Clear(); break;
            case "deleted": link["deleteNo"] = "2026-12-09T01:02:03"; break;
            case "retargeted": link["childConfigPageId"] = "104"; break;
            case "project": link["yzProjectId"] = "201"; break;
            case "order": link["sortNo"] = 6; break;
            case "popup": link["childPageOpenType"] = 2; break;
            case "added": links.Add(JsonNode.Parse("""
                {"id":"114","parentConfigPageId":"105","childConfigPageId":"104"}
                """)); break;
        }
        var changed = Bytes(released.ToJsonString());
        var review = CheckPublication(sourceBytes, conversionBytes, changed);
        Assert.False(review.PublicationAligned);
        var (id, parent, child) = scenario == "added" ? ("114", "105", "104") : ("111", "104", "105");
        Assert.Equal(new PublicationIssue("child-page-link", id, reason, parent, child, Action: field), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(sourceBytes, conversionBytes, changed));
        Assert.Throws<InvalidOperationException>(() => Read(sourceBytes, conversionBytes, changed, switchTemplateVersion: true));
    }

    /// <summary>同一父子关系和原授权下也须保留页签布局与行内编辑方式。</summary>
    [Theory]
    [InlineData("layout-tab", "104", "child_place")]
    [InlineData("layout-stacked", "104", "child_place")]
    [InlineData("inline-enable", "105", "is_list_edit")]
    [InlineData("inline-disable", "105", "is_list_edit")]
    public void Publication_preserves_child_layout_and_inline_list_edit(string scenario, string id, string field)
    {
        var source = JsonNode.Parse(Source)!;
        source["configChildren"] = JsonNode.Parse("""
            [{"id":"111","parentConfigPageId":"104","childConfigPageId":"105"}]
            """);
        var sourceParent = source["configPages"]![0]!;
        var sourceChild = source["configPages"]![1]!;
        var released = JsonNode.Parse(Published)!;
        var publishedParent = released["configPages"]![0]!;
        var publishedChild = released["configPages"]![1]!;
        sourceParent["childPlace"] = scenario == "layout-stacked" ? "Tab" : "OneWithMany";
        publishedParent["childPlace"] = scenario == "layout-stacked" ? "Tab" : "";
        sourceChild["isListEdit"] = scenario == "inline-disable" ? JsonValue.Create(1) : null;
        publishedChild["isListEdit"] = scenario == "inline-disable" ? "1" : 0;
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        Assert.True(CheckPublication(snapshot, plan, Bytes(released.ToJsonString())).PublicationAligned);

        switch (scenario)
        {
            case "layout-tab": publishedParent["childPlace"] = "Tab"; break;
            case "layout-stacked": publishedParent["childPlace"] = "NewPage"; break;
            case "inline-enable": publishedChild["isListEdit"] = 1; break;
            case "inline-disable": publishedChild["isListEdit"] = null; break;
        }
        var changed = Bytes(released.ToJsonString());
        var review = CheckPublication(snapshot, plan, changed);
        Assert.False(review.PublicationAligned);
        Assert.Equal(new PublicationIssue("page", id, "legacy-page-entry-changed", OriginalTargetId: "103", Action: field),
            Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, changed, switchTemplateVersion: true));
    }

    /// <summary>原条件和精确匹配的调整须报告字段，不将表达式或账号配置写入差异。</summary>
    [Theory]
    [InlineData("filter", "page", "105", "where_sql")]
    [InlineData("literal", "page", "105", "where_sql")]
    [InlineData("order", "page", "105", "order_by")]
    [InlineData("default-order", "page", "105", "order_by")]
    [InlineData("match", "page", "105", "exact_data_manage_match_field")]
    [InlineData("manager", "admin-type", "102", "exact_data_manage_match_field")]
    public void Publication_preserves_read_scope_and_order(string scenario, string resource, string id, string field)
    {
        var source = JsonNode.Parse(Source)!;
        var sourcePage = source["configPages"]![1]!;
        var originalAdmin = source["yzAdminTypes"]![0]!;
        sourcePage["whereSql"] = "visible_name='甲 乙'";
        sourcePage["orderBy"] = scenario == "default-order" ? null : "number_no asc";
        sourcePage["exactDataManageMatchField"] = " store_id ";
        originalAdmin["exactDataManageMatchField"] = "storeId";
        var released = JsonNode.Parse(Published)!;
        var page = released["configPages"]![1]!;
        var admin = released["yzAdminTypes"]![0]!;
        page["whereSql"] = " visible_name='甲 乙' ";
        page["orderBy"] = scenario == "default-order" ? " id DESC " : " number_no  ASC, id desc ";
        page["exactDataManageMatchField"] = "storeId";
        admin["exactDataManageMatchField"] = "store_id";
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        Assert.True(CheckPublication(snapshot, plan, Bytes(released.ToJsonString())).PublicationAligned);

        switch (scenario)
        {
            case "filter": page["whereSql"] = null; break;
            case "literal": page["whereSql"] = "visible_name='甲乙'"; break;
            case "order": page["orderBy"] = "number_no desc"; break;
            case "default-order": page["orderBy"] = "id asc"; break;
            case "match": page["exactDataManageMatchField"] = null; break;
            case "manager": admin["exactDataManageMatchField"] = "other_id"; break;
        }
        var changed = Bytes(released.ToJsonString());
        var review = CheckPublication(snapshot, plan, changed);
        Assert.False(review.PublicationAligned);
        Assert.Equal(new PublicationIssue(resource, id, "legacy-page-query-changed", OriginalTargetId: resource == "page" ? "103" : null, Action: field),
            Assert.Single(review.Issues));
        Assert.DoesNotContain("甲乙", JsonSerializer.Serialize(review.Issues));
        Assert.DoesNotContain("other_id", JsonSerializer.Serialize(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, changed, switchTemplateVersion: true));
    }

    /// <summary>接管核对详情只读原文，报告只包含页面及字段。</summary>
    [Theory]
    [InlineData("\"status == '已 归档'\"", "\" status == '已 归档' \"", false)]
    [InlineData("\"status == '已 归档'\"", "\"status == '已归档'\"", true)]
    [InlineData("\"status == '已 归档'\"", null, true)]
    [InlineData("null", "\"status == '已 归档'\"", true)]
    [InlineData("\" \"", "null", false)]
    [InlineData("null", null, false)]
    [InlineData("\"locked\"", "true", true)]
    public void Publication_preserves_detail_read_only_condition(string original, string? published, bool changed)
    {
        var source = JsonNode.Parse(Source)!;
        source["configPages"]![1]!["readOnlyCondition"] = JsonNode.Parse(original);
        var released = JsonNode.Parse(Published)!;
        if (published is not null)
            released["configPages"]![1]!["readOnlyCondition"] = JsonNode.Parse(published);
        CheckDetailPublication(source, released, "read_only_condition", changed);
    }

    /// <summary>保留原移动端保存后的返回规则。没有详情产物的选择页不消费该开关。</summary>
    [Theory]
    [InlineData(1, "true", false, false)]
    [InlineData(1, "\"1\"", false, false)]
    [InlineData(1, null, false, true)]
    [InlineData(null, "1", false, true)]
    [InlineData(0, "false", false, false)]
    [InlineData(1, "0", true, false)]
    public void Publication_preserves_mobile_detail_save_navigation(int? original, string? published, bool withoutDetail, bool changed)
    {
        var source = JsonNode.Parse(Source)!;
        var released = JsonNode.Parse(Published)!;
        var originalPage = source["configPages"]![1]!;
        var publishedPage = released["configPages"]![1]!;
        originalPage["isAutoBackOnMobileSave"] = original;
        if (published is not null) publishedPage["isAutoBackOnMobileSave"] = JsonNode.Parse(published);
        if (withoutDetail)
        {
            originalPage["isNotGenerateDetailPage"] = 1;
            publishedPage["isNotGenerateDetailPage"] = 1;
        }
        CheckDetailPublication(source, released, "is_auto_back_on_mobile_save", changed);
    }

    /// <summary>核对只读报告与实际数据接管入口使用同一份发布校验。</summary>
    private static void CheckDetailPublication(JsonNode source, JsonNode released, string field, bool changed)
    {
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(released.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (!changed)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata, switchTemplateVersion: true);
            return;
        }
        Assert.False(review.PublicationAligned);
        Assert.Equal(new PublicationIssue("page", "105", "legacy-page-detail-changed", OriginalTargetId: "103", Action: field),
            Assert.Single(review.Issues));
        Assert.DoesNotContain("归档", JsonSerializer.Serialize(review.Issues, YzpCutoverDataCommand.Json));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>详情按发布规则取页字段或表字段默认值。空字符串覆盖表默认，空格保留，数组和未渲染字段不取标量默认。</summary>
    [Theory]
    [InlineData("原值", "原值", "其它值", "Text", true, true)]
    [InlineData("原值", "错误值", "原值", "Text", true, false)]
    [InlineData("原值", null, "原值", "Text", true, true)]
    [InlineData("原值", null, "错误值", "Text", true, false)]
    [InlineData("", "", "原值", "Text", true, true)]
    [InlineData(" ", "", "", "Text", true, false)]
    [InlineData("原值", "错误值", "", "FileLibrary", true, true)]
    [InlineData("原值", "错误值", "", "Text", false, true)]
    public void Publication_preserves_effective_detail_default(string original, string? fieldDefault, string tableDefault,
        string control, bool visible, bool aligned)
    {
        var source = JsonNode.Parse(Source)!;
        source["configPageColumns"] = new JsonArray(new JsonObject
        {
            ["id"] = "114", ["configPageId"] = "105", ["configColumnId"] = "119", ["isInEdit"] = visible ? 1 : 0,
            ["defaultValueSha256"] = YzpCutoverDataCommand.ButtonSettingDigest(original),
        });
        var published = JsonNode.Parse(Published)!;
        published["configColumns"] = new JsonArray(new JsonObject
        {
            ["id"] = "119", ["configTableId"] = "103", ["columnName"] = "name", ["controlKind"] = control,
            ["defaultValue"] = tableDefault,
        });
        published["configPageColumns"] = new JsonArray(new JsonObject
        {
            ["id"] = "114", ["configPageId"] = "105", ["configColumnId"] = "119", ["isInEdit"] = visible ? 1 : 0,
            ["defaultValue"] = fieldDefault,
        });
        var snapshot = Bytes(source.ToJsonString());
        var plan = Conversion(snapshot);
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        Assert.Equal(aligned, review.PublicationAligned);
        if (aligned)
        {
            Read(snapshot, plan, metadata);
            return;
        }
        Assert.Equal(new PublicationIssue("page-field", "114", "legacy-page-field-rule-changed", OriginalParentId: "105",
            OriginalTargetId: "119", Action: "default_value"), Assert.Single(review.Issues));
        Assert.DoesNotContain("错误值", JsonSerializer.Serialize(review.Issues, YzpCutoverDataCommand.Json));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>独立选择页可以被表单引用，即使没有菜单或角色直接授权也须保持查询范围。</summary>
    [Fact]
    public void Publication_compares_query_for_a_retained_page_without_direct_grants()
    {
        var source = JsonNode.Parse(Source)!;
        source["configPages"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"113","configFirstMenuId":"109","configTableId":"103","whereSql":"id > 0"}
            """));
        var snapshot = Bytes(source.ToJsonString());
        var conversion = JsonNode.Parse(Conversion(snapshot))!;
        conversion["pageOwners"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"113","kind":"GENERATED_PAGE","yzAdminTypeId":"102"}
            """));
        var released = JsonNode.Parse(Published)!;
        released["configPages"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"113","configTableId":"103","yzProjectId":"101","yzAdminTypeId":"102","whereSql":"id > 1"}
            """));
        var review = CheckPublication(snapshot, Bytes(conversion.ToJsonString()), Bytes(released.ToJsonString()));
        Assert.Equal(new PublicationIssue("page", "113", "legacy-page-query-changed", OriginalTargetId: "103", Action: "where_sql"),
            Assert.Single(review.Issues));
    }

    /// <summary>未从菜单或授权引用的原选择页仍可被关联字段使用，接管须拒绝换绑或改变入口类型。</summary>
    [Theory]
    [InlineData(1, "configTableId", "\"118\"", "binding-changed", null)]
    [InlineData(1, "yzProjectId", "\"119\"", "binding-changed", null)]
    [InlineData(1, "yzAdminTypeId", "\"120\"", "binding-changed", null)]
    [InlineData(1, "type", "0", "legacy-page-entry-changed", "type")]
    [InlineData(2, "type", "1", "legacy-page-entry-changed", "type")]
    public void Publication_preserves_independent_selection_page(int type, string property, string changedValue, string reason, string? action)
    {
        var source = JsonNode.Parse(Source)!;
        var original = JsonNode.Parse("""
            {"id":"113","configFirstMenuId":"109","configTableId":"103"}
            """)!;
        original["type"] = type;
        source["configPages"]!.AsArray().Add(original);
        var snapshot = Bytes(source.ToJsonString());
        var conversion = JsonNode.Parse(Conversion(snapshot))!;
        conversion["pageOwners"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"113","kind":"GENERATED_PAGE","yzAdminTypeId":"102"}
            """));
        var plan = Bytes(conversion.ToJsonString());
        var published = JsonNode.Parse(Published)!;
        published["configTables"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"118","tableName":"other_record","yzProjectId":"101"}
            """));
        var selection = JsonNode.Parse("""
            {"id":"113","configTableId":"103","yzProjectId":"101","yzAdminTypeId":"102"}
            """)!;
        selection["type"] = type;
        published["configPages"]!.AsArray().Add(selection);

        Assert.True(CheckPublication(snapshot, plan, Bytes(published.ToJsonString())).PublicationAligned);
        selection[property] = JsonNode.Parse(changedValue);
        var changed = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, changed);
        Assert.False(review.PublicationAligned);
        Assert.Equal(new PublicationIssue("page", "113", reason, OriginalTargetId: "103", Action: action),
            Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, changed, switchTemplateVersion: true));
    }

    /// <summary>原字段指向的独立选择页必须发布，并且留用字段继续指向同一选择页。</summary>
    [Theory]
    [InlineData(1, false, "113", null)]
    [InlineData(1, true, "113", "legacy-selection-page-not-published")]
    [InlineData(1, false, "104", "legacy-selection-page-link-changed")]
    [InlineData(2, false, null, "legacy-selection-page-link-changed")]
    public void Publication_preserves_original_selection_page_links(int type, bool omitPage, string? publishedLink, string? difference)
    {
        var source = JsonNode.Parse(Source)!;
        source["configPages"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "113", ["configFirstMenuId"] = "109", ["configTableId"] = "103", ["type"] = type,
        });
        source["configColumns"] = JsonNode.Parse("""
            [{"id":"119","configTableId":"103","columnName":"target_id","linkConfigPageId":"113"}]
            """);
        var snapshot = Bytes(source.ToJsonString());
        var conversion = JsonNode.Parse(Conversion(snapshot))!;
        conversion["pageOwners"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"113","kind":"GENERATED_PAGE","yzAdminTypeId":"102"}
            """));
        var plan = Bytes(conversion.ToJsonString());
        var published = JsonNode.Parse(Published)!;
        if (!omitPage)
            published["configPages"]!.AsArray().Add(new JsonObject
            {
                ["id"] = "113", ["configTableId"] = "103", ["yzProjectId"] = "101", ["yzAdminTypeId"] = "102", ["type"] = type,
            });
        published["configColumns"] = new JsonArray(new JsonObject
        {
            ["id"] = "119", ["configTableId"] = "103", ["yzProjectId"] = "101", ["columnName"] = "target_id",
            ["linkConfigPageId"] = publishedLink,
        });
        var metadata = Bytes(published.ToJsonString());
        var review = CheckPublication(snapshot, plan, metadata);
        if (difference is null)
        {
            Assert.True(review.PublicationAligned);
            Read(snapshot, plan, metadata);
            return;
        }
        Assert.Equal(new PublicationIssue("column", "119", difference, OriginalParentId: "103", OriginalTargetId: "113",
            Action: "link_config_page_id"), Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, metadata, switchTemplateVersion: true));
    }

    /// <summary>原关闭动作不能因目标默认值开启，已对齐的目录只在本项目回填原 NULL 开关。</summary>
    [Fact]
    public async Task Legacy_null_standard_page_actions_stay_closed_through_cutover()
    {
        var source = Bytes(Encoding.UTF8.GetString(Source).Replace("\"id\":\"105\",\"configFirstMenuId\":\"109\"",
            "\"id\":\"105\",\"isNew\":null,\"isUpdate\":null,\"isDelete\":null,\"configFirstMenuId\":\"109\"", StringComparison.Ordinal));
        var review = CheckPublication(source, Conversion(source), Published);
        Assert.False(review.PublicationAligned);
        Assert.Equal(new[] { "is_new", "is_update", "is_delete" }.Order(StringComparer.Ordinal),
            review.Issues.Select(issue => issue.Action).OfType<string>().Order(StringComparer.Ordinal));

        var closed = Bytes(Encoding.UTF8.GetString(Published).Replace("\"id\":\"105\",\"configTableId\":\"103\"",
            "\"id\":\"105\",\"isNew\":0,\"isUpdate\":0,\"isDelete\":0,\"configTableId\":\"103\"", StringComparison.Ordinal));
        var plan = Read(source, Conversion(source), closed);
        var db = new MemoryTarget(plan);
        var preview = await PreviewAsync(plan, Database, db, default);
        var page = Assert.Single(preview.Changes.Owners, assignment => assignment.Row.Id == 105);
        Assert.All(new[] { "is_new", "is_update", "is_delete" }, field =>
        {
            Assert.Equal(0, page.Row.Values[field]);
            Assert.Null(page.From[field]);
        });
        Assert.DoesNotContain(preview.Changes.Owners.Single(assignment => assignment.Row.Id == 104).Row.Values,
            item => item.Key.StartsWith("is_", StringComparison.Ordinal));
        await ApplyAsync(plan, Database, db, ReviewDigest(preview), default);
        Assert.True((await PreviewAsync(plan, Database, db, default)).Changes.Empty);

        var live = new List<Dictionary<string, object?>>
        {
            new() { ["id"] = "104", ["isNew"] = 0 },
            new() { ["id"] = "105", ["isNew"] = 0, ["isUpdate"] = 1, ["isDelete"] = 0 },
        };
        YzpCutoverMySqlTarget.RestorePageActionSnapshotProjection(new() { ["configPages"] = live }, plan);
        Assert.Equal(0, live[0]["isNew"]);
        Assert.Null(live[1]["isNew"]);
        Assert.Equal(1, live[1]["isUpdate"]);
        Assert.Null(live[1]["isDelete"]);

        db.Rows[("config_page", 105)]["is_update"] = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => PreviewAsync(plan, Database, db, default));
    }

    /// <summary>页面动作来自原配置，不能仅凭普通角色是否授予此动作判断两端一致。</summary>
    [Theory]
    [InlineData("configPages", "105", "isNew", "isNew", "is_new")]
    [InlineData("configPages", "105", "isUpdate", "isSave", "is_update")]
    [InlineData("configPages", "105", "isDelete", "isDelete", "is_delete")]
    [InlineData("configPages", "105", "isCopy", "isCopy", "is_copy")]
    [InlineData("configPages", "105", "importMethod", "isImport", "is_import")]
    [InlineData("configPages", "105", "exportMethod", "isExport", "is_export")]
    [InlineData("configCustomPages", "106", "isNew", "isNew", "is_new")]
    [InlineData("configCustomPages", "106", "isUpdate", "isUpdate", "is_update")]
    [InlineData("configCustomPages", "106", "isDelete", "isDelete", "is_delete")]
    [InlineData("configCustomPages", "106", "isExport", "isExport", "is_export")]
    public void Publication_preserves_explicit_page_actions_without_role_grants(string collection, string pageId,
        string sourceFlag, string publishedFlag, string action)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        var oldPage = source[collection]!.AsArray().Single(page => (string?)page!["id"] == pageId)!;
        var newPage = published[collection]!.AsArray().Single(page => (string?)page!["id"] == pageId)!;
        var isStandard = collection == "configPages";
        var issue = new PublicationIssue(isStandard ? "page" : "custom-page", pageId, "legacy-action-changed",
            OriginalTargetId: isStandard ? "103" : null, Action: action);
        foreach (var oldValue in new[] { 0, 1 })
        {
            oldPage[sourceFlag] = sourceFlag switch
            {
                "importMethod" => JsonValue.Create(oldValue == 1 ? "OnlyNew" : ""),
                "exportMethod" => JsonValue.Create(oldValue == 1 ? "list" : ""),
                _ => JsonValue.Create(oldValue),
            };
            var sourceBytes = Bytes(source.ToJsonString());
            var plan = Conversion(sourceBytes);
            newPage[publishedFlag] = 1 - oldValue;
            var mismatch = Bytes(published.ToJsonString());
            var review = CheckPublication(sourceBytes, plan, mismatch);
            Assert.Equal(issue, Assert.Single(review.Issues));
            Assert.Throws<InvalidOperationException>(() => Read(sourceBytes, plan, mismatch));

            newPage[publishedFlag] = oldValue;
            var matched = Bytes(published.ToJsonString());
            Assert.True(CheckPublication(sourceBytes, plan, matched).PublicationAligned);
            Assert.DoesNotContain(Read(sourceBytes, plan, matched).Owners, row => row.Id == Id(pageId) && row.Values.ContainsKey(action));
        }
    }

    /// <summary>两端开启同一个 Excel 动作时，首列覆盖和导出字段集合仍必须沿用旧页面。</summary>
    [Theory]
    [InlineData("importMethod", "isImport", "is_import", "OnlyNew", "OverWriteByFirstColumn", true)]
    [InlineData("importMethod", "isImport", "is_import", "OverWriteByFirstColumn", null, true)]
    [InlineData("importMethod", "isImport", "is_import", "OnlyNew", "custom", true)]
    [InlineData("importMethod", "isImport", "is_import", "custom", "OnlyNew", true)]
    [InlineData("importMethod", "isImport", "is_import", "OnlyNew", null, false)]
    [InlineData("importMethod", "isImport", "is_import", "OverWriteByFirstColumn", "OverWriteByFirstColumn", false)]
    [InlineData("importMethod", "isImport", "is_import", "custom", "custom", false)]
    [InlineData("exportMethod", "isExport", "is_export", "edit", "list", true)]
    [InlineData("exportMethod", "isExport", "is_export", "list", "edit", true)]
    [InlineData("exportMethod", "isExport", "is_export", "edit", null, true)]
    [InlineData("exportMethod", "isExport", "is_export", "list", null, false)]
    [InlineData("exportMethod", "isExport", "is_export", "edit", "edit", false)]
    public void Publication_preserves_the_original_excel_method(string methodKey, string enabledFlag, string action,
        string sourceMethod, string? publishedMethod, bool changed)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        source["configPages"]![1]![methodKey] = sourceMethod;
        var publishedPage = published["configPages"]![1]!;
        publishedPage[enabledFlag] = 1;
        if (publishedMethod is not null)
            publishedPage[methodKey] = publishedMethod;
        var sourceBytes = Bytes(source.ToJsonString());
        var plan = Conversion(sourceBytes);
        var publishedBytes = Bytes(published.ToJsonString());
        var review = CheckPublication(sourceBytes, plan, publishedBytes);
        if (changed)
        {
            Assert.Equal(new PublicationIssue("page", "105", "legacy-excel-method-changed", OriginalTargetId: "103", Action: action),
                Assert.Single(review.Issues));
            Assert.Throws<InvalidOperationException>(() => Read(sourceBytes, plan, publishedBytes, switchTemplateVersion: true));
        }
        else
        {
            Assert.True(review.PublicationAligned);
            Assert.Empty(review.Issues);
        }
    }

    /// <summary>页面动作开关一致仍需保留普通页类型、列表查看入口和详情文件。</summary>
    [Theory]
    [InlineData("type", "type", 0, 1)]
    [InlineData("type", "type", 0, 2)]
    [InlineData("isEdit", "is_edit", 0, 1)]
    [InlineData("isEdit", "is_edit", 1, 0)]
    [InlineData("isEdit", "is_edit", null, 1)]
    [InlineData("isNotGenerateDetailPage", "is_not_generate_detail_page", 0, 1)]
    [InlineData("isNotGenerateDetailPage", "is_not_generate_detail_page", 1, 0)]
    public void Publication_preserves_the_original_standard_page_entry(string key, string field, int? original, int released)
    {
        var source = JsonNode.Parse(Source)!;
        var published = JsonNode.Parse(Published)!;
        source["configPages"]![1]![key] = JsonValue.Create(original);
        var publishedPage = published["configPages"]![1]!;
        publishedPage[key] = released;
        var sourceBytes = Bytes(source.ToJsonString());
        var plan = Conversion(sourceBytes);
        var mismatch = Bytes(published.ToJsonString());
        var review = CheckPublication(sourceBytes, plan, mismatch);
        Assert.Equal(new PublicationIssue("page", "105", "legacy-page-entry-changed", OriginalTargetId: "103", Action: field),
            Assert.Single(review.Issues));
        Assert.Throws<InvalidOperationException>(() => Read(sourceBytes, plan, mismatch));

        publishedPage[key] = JsonValue.Create(original);
        var matched = Bytes(published.ToJsonString());
        Assert.True(CheckPublication(sourceBytes, plan, matched).PublicationAligned);
        Assert.DoesNotContain(Read(sourceBytes, plan, matched).Owners, row => row.Id == 105 && row.Values.ContainsKey(field));
    }

    [Fact]
    public void Publication_lists_all_missing_menu_ids_without_exposing_names_and_blocks_write()
    {
        var changed = Encoding.UTF8.GetString(Published)
            .Replace("\"id\":\"109\"", "\"id\":\"209\"", StringComparison.Ordinal)
            .Replace("\"id\":\"110\"", "\"id\":\"210\"", StringComparison.Ordinal);
        var previous = CheckPublication(Source, Conversion(), Published);
        var review = CheckPublication(Source, Conversion(), Bytes(changed));
        Assert.True(previous.PublicationAligned);
        Assert.False(review.PublicationAligned);
        Assert.Equal(2, review.MenuCount);
        Assert.Equal(Digest(Bytes(changed)), review.PublishedSha256);
        Assert.Collection(review.Issues,
            issue => Assert.Equal(new PublicationIssue("menu", "109", "not-published"), issue),
            issue => Assert.Equal(new PublicationIssue("menu", "110", "not-published", "109", "105"), issue));
        Assert.Throws<InvalidOperationException>(() => Read(Source, Conversion(), Bytes(changed)));
    }

    [Theory]
    [InlineData("\"id\":\"102\"", "\"id\":\"202\"", "admin-type", "102", "not-published", null)]
    [InlineData("\"configPageId\":\"104\"", "\"configPageId\":\"105\"", "button", "112", "binding-changed", "104")]
    [InlineData("\"configPageId\":\"104\"", "\"configPageId\":\"104\",\"configCustomPageId\":\"106\"", "button", "112", "binding-changed", "104")]
    [InlineData("\"id\":\"112\",\"configPageId\":\"104\",\"yzProjectId\":\"101\"", "\"id\":\"112\",\"configPageId\":\"104\",\"yzProjectId\":\"201\"", "button", "112", "binding-changed", "104")]
    [InlineData("\"id\":\"112\"", "\"id\":\"212\"", "button", "112", "not-published", "104")]
    [InlineData("\"id\":\"104\",\"configTableId\":\"103\"", "\"id\":\"104\",\"configTableId\":\"203\"", "page", "104", "binding-changed", "103")]
    [InlineData("\"id\":\"105\"", "\"id\":\"205\"", "page", "105", "not-published", "103")]
    [InlineData("\"tableName\":\"record\"", "\"tableName\":\"other_record\"", "page", "104", "table-changed", "103")]
    [InlineData("\"tableName\":\"record\"", "\"tableName\":\"record\",\"isFunctionTable\":1", "page", "104", "table-changed", "103")]
    [InlineData("/pages/custom/editor", "/pages/custom/other", "custom-page", "106", "path-changed", null)]
    [InlineData("\"isQuery\":1", "\"isQuery\":0", "custom-page", "106", "binding-changed", null)]
    public void Publication_rejects_rebound_permission_resources(string original, string replacement,
        string resource, string id, string reason, string? target)
    {
        var changed = Bytes(Encoding.UTF8.GetString(Published).Replace(original, replacement, StringComparison.Ordinal));
        var review = CheckPublication(Source, Conversion(), changed);
        Assert.False(review.PublicationAligned);
        Assert.Contains(new PublicationIssue(resource, id, reason, OriginalTargetId: target), review.Issues);
        Assert.Throws<InvalidOperationException>(() => Read(Source, Conversion(), changed));
    }

    [Fact]
    public async Task Apply_entry_requires_a_review_digest_before_accessing_input_or_database()
    {
        using var output = new StringWriter();
        string[] args = ["cutover", "data-apply", "--settings", "unused-settings", "--server-uuid", Database.ServerId,
            "--snapshot", "unused-source", "--plan", "unused-plan", "--published", "unused-catalog"];
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync(args, output));
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync([.. args, "--switch-template-version"], output));
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync([.. args, "--confirm-sha", "bad"], output));
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync(
            [.. args, "--switch-template-version", "--switch-template-version", "--confirm-sha", new string('a', 64)], output));
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync(
            [.. args, "--backfill-legacy-metadata", "--switch-template-version"], output));
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync(
            [.. args, "--backfill-legacy-metadata", "--backfill-legacy-metadata", "--confirm-sha", new string('a', 64)], output));
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task Project_template_change_is_explicit_reviewed_atomic_and_idempotent()
    {
        var plan = Create(switchTemplateVersion: true);
        var db = new MemoryTarget(plan) { Template = new(OldV8Version, " v8 ") };
        var preview = await PreviewAsync(plan, Database, db, default);
        var version = Assert.IsType<Assignment>(preview.Changes.ProjectVersion);
        Assert.Equal("yz_project", version.Row.Table);
        Assert.Equal(101L, version.Row.Id);
        Assert.Equal(OldV8Version, version.From["yz_yzp_version_id"]);
        Assert.Equal(TemplateVersionCatalog.CurrentId, version.Row.Values["yz_yzp_version_id"]);
        using var receipt = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(preview, YzpCutoverDataCommand.Json));
        Assert.Equal(OldV8Version, receipt.RootElement.GetProperty("changes").GetProperty("projectVersion")
            .GetProperty("from").GetProperty("yz_yzp_version_id").GetString());
        Assert.Equal(0, db.Writes);

        var ordinary = await PreviewAsync(Create(), Database, db, default);
        Assert.Null(ordinary.Changes.ProjectVersion);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, db, ReviewDigest(ordinary), default));
        Assert.Equal(0, db.Writes);
        await ApplyAsync(plan, Database, db, ReviewDigest(preview), default);
        Assert.Equal(new ProjectTemplate(TemplateVersionCatalog.CurrentId, null), db.Template);
        Assert.Equal(11, db.Writes);
        Assert.Equal(1, db.Commits);
        Assert.True((await PreviewAsync(plan, Database, db, default)).Changes.Empty);
        TemplateVersionCatalog.ValidateStoredProjectVersion(db.Template!.Value);
    }

    /// <summary>显式切换时将已发布的全局范围纳入同一审核、写入和回读。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Template_switch_restores_the_reviewed_global_table_scope(string? previous)
    {
        var published = WithGlobalScope(Published);
        var ordinary = Read(Source, Conversion(), published);
        Assert.DoesNotContain(ordinary.Owners, row => row.Values.ContainsKey("scope_kind"));

        var plan = Read(Source, Conversion(), published, switchTemplateVersion: true);
        var db = new MemoryTarget(plan) { Template = new(OldV8Version, "v8") };
        var table = db.Rows[("config_table", 103L)];
        table["scope_kind"] = previous;
        var review = await PreviewAsync(plan, Database, db, default);
        var scope = Assert.Single(review.Changes.Owners, change => change.Row.Values.ContainsKey("scope_kind"));
        Assert.Equal(("config_table", 103L), (scope.Row.Table, scope.Row.Id));
        Assert.Equal(previous, scope.From["scope_kind"]);
        Assert.Equal("global", scope.Row.Values["scope_kind"]);

        table["scope_kind"] = "project";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ApplyAsync(plan, Database, db, ReviewDigest(review), default));
        Assert.Contains("103", error.Message);
        Assert.Contains("scope_kind", error.Message);
        Assert.Equal(0, db.Writes);
        Assert.Equal(0, db.Commits);
        Assert.Equal(OldV8Version, db.Template!.Value);
        Assert.Equal("project", table["scope_kind"]);

        table["scope_kind"] = previous;
        await ApplyAsync(plan, Database, db, ReviewDigest(review), default);
        Assert.Equal("global", db.Rows[("config_table", 103L)]["scope_kind"]);
        Assert.Equal(TemplateVersionCatalog.CurrentId, db.Template!.Value);
        Assert.Equal(1, db.Commits);
        Assert.True((await PreviewAsync(plan, Database, db, default)).Changes.Empty);
    }

    private static byte[] WithGlobalScope(byte[] published) => Bytes(Encoding.UTF8.GetString(published)
        .Replace("\"tableName\":\"record\"", "\"tableName\":\"record\",\"scopeKind\":\"global\"", StringComparison.Ordinal));

    /// <summary>基础表未就绪时可预览普通数据迁移，模板切换在任何写入之前停止。</summary>
    [Theory]
    [InlineData("yz_manager_log")]
    [InlineData("sys_session")]
    [InlineData("sys_agent_grant")]
    [InlineData("sys_agent_task")]
    public async Task Project_template_switch_requires_runtime_storage_before_writing(string table)
    {
        var plan = Create(switchTemplateVersion: true);
        var db = new MemoryTarget(plan) { Template = new(OldV8Version, "v8") };
        var priorReview = await PreviewAsync(plan, Database, db, default);
        db.UnavailableRuntimeTables = [table];

        var ordinary = await PreviewAsync(Create(), Database, db, default);
        Assert.Null(ordinary.Changes.ProjectVersion);
        var blockedPreview = await Assert.ThrowsAsync<InvalidOperationException>(() => PreviewAsync(plan, Database, db, default));
        Assert.Contains(table, blockedPreview.Message);
        var blockedApply = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ApplyAsync(plan, Database, db, ReviewDigest(priorReview), default));
        Assert.Contains(table, blockedApply.Message);
        Assert.Equal(0, db.Writes);
        Assert.Equal(0, db.Commits);
        Assert.Equal(OldV8Version, db.Template?.Value);

        db.UnavailableRuntimeTables = [];
        await ApplyAsync(plan, Database, db, ReviewDigest(priorReview), default);
        Assert.Equal(1, db.Commits);
        Assert.Equal(TemplateVersionCatalog.CurrentId, db.Template?.Value);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(OldV8Version, null)]
    [InlineData(OldV8Version, "v7")]
    [InlineData(OldV8Version, "custom")]
    [InlineData("9007199254740993.0", "v8")]
    public async Task Project_template_change_refuses_unproved_legacy_values(string? value, string? name)
    {
        var plan = Create(switchTemplateVersion: true);
        var db = new MemoryTarget(plan) { Template = value is null ? null : new(value, name) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => PreviewAsync(plan, Database, db, default));
        Assert.Equal(0, db.Writes);
    }

    [Theory]
    [InlineData("value-drift")]
    [InlineData("write")]
    [InlineData("readback")]
    public async Task Project_template_failure_prevents_committing_the_menu_and_role_changes(string scenario)
    {
        var plan = Create(switchTemplateVersion: true);
        var db = new MemoryTarget(plan) { Template = new(OldV8Version, "v8") };
        var preview = await PreviewAsync(plan, Database, db, default);
        if (scenario == "value-drift") db.Template = new("9007199254740994", "v8");
        db.FailAt = scenario == "write" ? 11 : null;
        db.SkipTemplateWrite = scenario == "readback";
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, db, ReviewDigest(preview), default));
        Assert.Equal(0, db.Commits);
        Assert.DoesNotContain(("config_menu", 109L), db.Rows.Keys);
        Assert.Empty(db.Grants);
        Assert.NotEqual(TemplateVersionCatalog.CurrentId, db.Template!.Value);
        if (scenario == "value-drift") Assert.Equal(0, db.Writes);
    }

    /// <summary>目标目录改绑或提交前文件清单变化时，模板、菜单和角色授权均不得提交。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Template_switch_binds_the_attachment_inventory_before_and_after_writing(bool driftDuringWrite)
    {
        var plan = Create(switchTemplateVersion: true);
        var original = new ReadyInventory(1, Digest(Bytes("旧目标目录")), Digest(Bytes("原附件清单")));
        var changed = original with { RootSha256 = Digest(Bytes("不同的目标目录")) };
        var db = new MemoryTarget(plan) { Template = new(OldV8Version, "v8"), AttachmentInventory = original };
        var preview = await PreviewAsync(plan, Database, db, default);
        Assert.Equal(original, preview.AttachmentInventory);

        if (driftDuringWrite) db.ChangedAttachmentInventory = changed;
        else db.AttachmentInventory = changed;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, db, ReviewDigest(preview), default));

        Assert.Contains(driftDuringWrite ? "附件清单" : "重新预览", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, db.Commits);
        Assert.Empty(db.Grants);
        Assert.DoesNotContain(("config_menu", 109L), db.Rows.Keys);
        Assert.Equal(OldV8Version, db.Template!.Value);
        Assert.Equal(driftDuringWrite ? 11 : 0, db.Writes);
    }

    /// <summary>即使目标对象长度和数据库清单保持一致，替换正文也不能提交模板切换。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Template_switch_rejects_changed_attachment_bytes_of_the_same_length(bool driftDuringWrite)
    {
        var plan = Create(switchTemplateVersion: true);
        using var files = new YzpCutoverFileObjectTests.Files();
        Directory.CreateDirectory(files.Roots.Target);
        var path = Path.Combine(files.Roots.Target, "0123456789abcdef0123456789abcdef.blob");
        byte[] original = [11, 22, 33, 44];
        byte[] changed = [11, 22, 33, 45];
        await File.WriteAllBytesAsync(path, original);
        var ready = new ReadyObject("9007199254740995", Path.GetFileName(path), original.Length, Digest(original));
        var db = new MemoryTarget(plan)
        {
            Template = new(OldV8Version, "v8"),
            VerifyAttachmentsAsync = async (readback, token) =>
            {
                if (readback && driftDuringWrite) await File.WriteAllBytesAsync(path, changed, token);
                return await VerifyReadyObjectsAsync(files.Roots.Target, [ready], token);
            }
        };
        var preview = await PreviewAsync(plan, Database, db, default);
        Assert.Equal(1, preview.AttachmentInventory!.Count);

        if (!driftDuringWrite) await File.WriteAllBytesAsync(path, changed);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, db, ReviewDigest(preview), default));

        Assert.Contains(ready.Id, error.Message, StringComparison.Ordinal);
        Assert.Contains("正文", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(files.Roots.Target, error.Message, StringComparison.Ordinal);
        Assert.Equal(0, db.Commits);
        Assert.Empty(db.Grants);
        Assert.DoesNotContain(("config_menu", 109L), db.Rows.Keys);
        Assert.Equal(OldV8Version, db.Template!.Value);
        Assert.Equal(driftDuringWrite ? 11 : 0, db.Writes);
    }

    [Fact]
    public async Task Preview_writes_nothing_and_fresh_review_after_commit_is_a_noop()
    {
        var plan = Create();
        var db = new MemoryTarget(plan);
        var preview = await PreviewAsync(plan, Database, db, default);
        Assert.Equal(2, preview.Changes.Menus.Count);
        Assert.Equal(4, preview.Changes.Owners.Count);
        Assert.Equal(4, preview.Changes.Grants.Count);
        Assert.Equal(0, db.Writes);
        await ApplyAsync(plan, Database, db, ReviewDigest(preview), default);
        Assert.Equal(10, db.Writes);
        Assert.Equal(1, db.Commits);

        var next = await PreviewAsync(plan, Database, db, default);
        Assert.True(next.Changes.Empty);
        await ApplyAsync(plan, Database, db, ReviewDigest(next), default);
        Assert.Equal(10, db.Writes);
        Assert.Equal(2, db.Commits);
    }

    /// <summary>项目归属按同一回执写入，已正确归属的账号无需修改，复查不再重复回填。</summary>
    [Fact]
    public async Task Realm_projects_are_filled_with_the_same_migration_transaction()
    {
        var plan = Create();
        var db = new MemoryTarget(plan)
        {
            RealmRows = [new("yz_manager", "9007199254740993", "102", null), new("yz_manager", "9007199254740994", "102", "101"),
                new("yz_role", "107", "102", null)],
        };
        var preview = await PreviewAsync(plan, Database, db, default);
        Assert.Equal([db.RealmRows[0] with { ProjectId = "101" }, db.RealmRows[2] with { ProjectId = "101" }],
            preview.Changes.RealmProjectBackfills);
        using var review = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(preview, YzpCutoverDataCommand.Json));
        Assert.Equal("9007199254740993", review.RootElement.GetProperty("changes").GetProperty("realmProjectBackfills")[0].GetProperty("id").GetString());
        Assert.Equal(0, db.Writes);
        await ApplyAsync(plan, Database, db, ReviewDigest(preview), default);
        Assert.Equal(12, db.Writes);
        Assert.Equal(1, db.Commits);
        Assert.Equal(4, db.Grants.Count);
        Assert.All(db.RealmRows, row => Assert.Equal("101", row.ProjectId));
        Assert.True((await PreviewAsync(plan, Database, db, default)).Changes.Empty);
    }

    /// <summary>已有跨项目值、审核后后台漂移、写入失败或回读脱离原后台均阻止整笔提交。</summary>
    [Theory]
    [InlineData("conflict")]
    [InlineData("drift")]
    [InlineData("write")]
    [InlineData("readback")]
    public async Task Realm_project_migration_does_not_commit_an_unproved_binding(string scenario)
    {
        var plan = Create();
        var db = new MemoryTarget(plan) { RealmRows = [new("yz_manager", "9007199254740993", "102", null)] };
        var preview = await PreviewAsync(plan, Database, db, default);
        if (scenario == "conflict") db.RealmRows = [db.RealmRows[0] with { ProjectId = "301" }];
        if (scenario == "drift") db.RealmRows = [db.RealmRows[0] with { AdminTypeId = "104" }];
        db.FailAt = scenario == "write" ? 11 : null;
        db.HideRealmReadback = scenario == "readback";
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, db, ReviewDigest(preview), default));
        Assert.Equal(0, db.Commits);
        Assert.Empty(db.Grants);
        Assert.DoesNotContain(("config_menu", 109L), db.Rows.Keys);
        Assert.Equal(scenario == "conflict" ? "301" : null, db.RealmRows[0].ProjectId);
        if (scenario is "conflict" or "drift") Assert.Equal(0, db.Writes);
    }

    /// <summary>目录和引用同菜单事务接续，长 ID 保留。新宿主写入的字段不会被旧库回填覆盖。</summary>
    [Fact]
    public async Task Legacy_file_relations_are_filled_in_place_and_replayed_idempotently()
    {
        var plan = Create();
        var db = new MemoryTarget(plan) { FileRows = LegacyFileRows() };
        var preview = await PreviewAsync(plan, Database, db, default);
        Assert.Equal(2, preview.Changes.FileRelationBackfills.Count);
        Assert.Equal("9007199254740993", preview.Changes.FileRelationBackfills[0].To["parent_folder_id"]);
        Assert.Equal("9223372036854775807", preview.Changes.FileRelationBackfills[1].To["record_id"]);
        Assert.Equal(0, db.Writes);
        await ApplyAsync(plan, Database, db, ReviewDigest(preview), default);
        Assert.Equal(1, db.Commits);
        Assert.Equal("9007199254740995", db.FileRows[1].Values["file_id"]);
        Assert.Equal("attachment", db.FileRows[1].Values["field_name"]);
        Assert.Equal("333", db.FileRows[2].Values["page_id"]);
        Assert.True((await PreviewAsync(plan, Database, db, default)).Changes.Empty);
    }

    /// <summary>已有改绑、存储数据漂移或引用回读丢失时阻止提交。</summary>
    [Theory]
    [InlineData("folder-moved")]
    [InlineData("reference-drift")]
    [InlineData("readback")]
    public async Task Legacy_file_relation_plan_keeps_existing_bindings_when_evidence_changes(string scenario)
    {
        var plan = Create();
        var rows = LegacyFileRows();
        var db = new MemoryTarget(plan) { FileRows = rows };
        var preview = await PreviewAsync(plan, Database, db, default);
        if (scenario == "folder-moved") ((Dictionary<string, object?>)rows[0].Values)["owner_id"] = "301";
        if (scenario == "reference-drift") ((Dictionary<string, object?>)rows[1].Values)["file_id"] = "9007199254740996";
        db.HideFileReadback = scenario == "readback";
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, db, ReviewDigest(preview), default));
        Assert.Equal(0, db.Commits);
        Assert.Empty(db.Grants);
        Assert.Null(db.FileRows[1].Values["page_id"]);
        if (scenario != "readback") Assert.Equal(0, db.Writes);
    }

    private static FileRow[] LegacyFileRows() =>
    [
        new("yz_file_library_folder", "9007199254740994", new Dictionary<string, object?>
        {
            ["yz_project_id"] = "101", ["parent_id"] = "9007199254740993", ["parent_folder_id"] = null,
            ["owner_yz_manager_id"] = "301", ["owner_id"] = null,
        }),
        new("yz_file_ref", "9007199254740998", new Dictionary<string, object?>
        {
            ["yz_project_id"] = "101", ["file_id"] = "9007199254740995",
            ["source_config_page_id"] = "112", ["page_id"] = null,
            ["source_record_id"] = "9223372036854775807", ["record_id"] = null,
            ["source_column_name"] = "attachment", ["field_name"] = null,
        }),
        new("yz_file_ref", "9007199254740999", new Dictionary<string, object?>
        {
            ["yz_project_id"] = "101", ["file_id"] = "9007199254740995",
            ["source_config_page_id"] = null, ["page_id"] = "333", ["source_record_id"] = null, ["record_id"] = "444",
            ["source_column_name"] = null, ["field_name"] = "existing_file",
        }),
    ];

    [Theory]
    [InlineData("database")]
    [InlineData("row")]
    [InlineData("write")]
    [InlineData("readback")]
    public async Task Apply_never_commits_drift_or_a_partial_transaction(string scenario)
    {
        var plan = Create();
        var db = new MemoryTarget(plan);
        var preview = await PreviewAsync(plan, Database, db, default);
        var target = scenario == "database" ? Database with { ServerId = Guid.Empty.ToString("D") } : Database;
        if (scenario == "row") db.Rows[("config_custom_page", 106)]["is_query"] = 1;
        db.FailAt = scenario == "write" ? 3 : null;
        db.SkipLastGrant = scenario == "readback";
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, target, db, ReviewDigest(preview), default));
        Assert.Equal(0, db.Commits);
        Assert.DoesNotContain(("config_menu", 109L), db.Rows.Keys);
        Assert.Empty(db.Grants);
        if (scenario is "row" or "database") Assert.Equal(0, db.Writes);
    }

    [Theory]
    [InlineData("menu-tombstone")]
    [InlineData("foreign-owner")]
    [InlineData("legacy-document-marker")]
    [InlineData("revoked-grant")]
    [InlineData("duplicate-grant")]
    public async Task Preview_rejects_existing_conflicts_and_revoked_target_grants(string scenario)
    {
        var plan = Create();
        var db = new MemoryTarget(plan);
        var grant = plan.Grants[0];
        switch (scenario)
        {
            case "menu-tombstone":
                db.Rows[("config_menu", 109)] = new() { ["delete_no"] = DateTime.UnixEpoch };
                break;
            case "foreign-owner":
                db.Rows[("config_page", 104)]["yz_admin_type_id"] = 200L;
                break;
            case "legacy-document-marker":
                db.Grants.Add(new(grant, "", plan.Project, Deleted: false));
                break;
            case "revoked-grant":
                db.Grants.Add(new(grant, "0", plan.Project, Deleted: true));
                break;
            case "duplicate-grant":
                db.Grants.AddRange([new(grant, "0", plan.Project, Deleted: false), new(grant, "0", plan.Project, Deleted: false)]);
                break;
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => PreviewAsync(plan, Database, db, default));
        Assert.Equal(0, db.Writes);
    }

    private static YzpCutoverWritePlan Create(bool switchTemplateVersion = false, bool backfillLegacyMetadata = false) =>
        Read(Source, Conversion(), Published, switchTemplateVersion, backfillLegacyMetadata);
    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);
    private static byte[] Conversion(byte[]? source = null) => Bytes("""
        {"schemaVersion":1,"readyForApply":false,"sourceSha256":"SOURCE_SHA","yzProjectId":"101",
         "permissionFlags":{"supplementalEnabled":true,"childPageGrantsEnabled":true,"registeredMenuUsesPagePermission":true},
         "configMenus":[{"id":"110","parentMenuId":"109","yzProjectId":"101","yzAdminTypeId":"102","name":"子页","kind":"GENERATED_PAGE","configPageId":"105"},
                        {"id":"109","yzProjectId":"101","yzAdminTypeId":"102","name":"目录","kind":"DIRECTORY","insertManagerId":"0"}],
         "tableOwners":[{"id":"103","yzAdminTypeId":"102"}],
         "pageOwners":[{"id":"104","kind":"GENERATED_PAGE","yzAdminTypeId":"102"},{"id":"105","kind":"GENERATED_PAGE","yzAdminTypeId":"102"},
                       {"id":"106","kind":"CUSTOM_PAGE","yzAdminTypeId":"102","isQuery":1}],
         "roleGrants":[{"roleId":"107","yzAdminTypeId":"102","menuIds":["110"],"buttonIds":["112"],
                        "pagePermissions":{"104":["is_query"],"105":[],"106":[]},
                        "pageGrantDocuments":{"105":{"schema":"metarill.yzp-page.v1","actions":[],"childOverride":true}}}],
         "unassignedCustomPageIds":[]}
        """.Replace("SOURCE_SHA", Digest(source ?? Source), StringComparison.Ordinal));

    /// <summary>模拟事务只在确认提交时发布数据。测试执行真实的摘要比较和回读协调流程。</summary>
    internal sealed class MemoryTarget(YzpCutoverWritePlan plan) : ITargetTransaction
    {
        internal Dictionary<(string, long), Dictionary<string, object?>> Rows { get; private set; } =
            plan.Owners.ToDictionary(row => (row.Table, row.Id), row =>
            {
                var values = row.Values.Keys.ToDictionary(key => key, _ => (object?)null);
                values.Add("delete_no", null);
                return values;
            });
        internal List<FoundGrant> Grants { get; private set; } = [];
        internal ProjectTemplate? Template { get; set; }
        internal YzpCutoverLegacyMetadata.Snapshot? LegacyMetadata { get; set; }
        internal IReadOnlyList<RealmRow> RealmRows { get; set; } = [];
        internal IReadOnlyList<FileRow> FileRows { get; set; } = [];
        internal ReadyInventory? AttachmentInventory { get; set; }
        internal Func<bool, CancellationToken, Task<ReadyInventory>>? VerifyAttachmentsAsync { get; set; }
        internal IReadOnlyList<string> UnavailableRuntimeTables { get; set; } = [];
        internal ReadyInventory? ChangedAttachmentInventory { get; set; }
        private Dictionary<(string, long), Dictionary<string, object?>>? workingRows;
        private List<FoundGrant>? workingGrants;
        private ProjectTemplate? workingTemplate;
        private YzpCutoverLegacyMetadata.Snapshot? workingLegacyMetadata;
        private IReadOnlyList<RealmRow>? workingRealmRows;
        private IReadOnlyList<FileRow>? workingFileRows;
        internal int Writes { get; private set; }
        internal int Commits { get; private set; }
        internal int? FailAt { get; set; }
        internal bool SkipLastGrant { get; set; }
        internal bool SkipTemplateWrite { get; set; }
        internal bool ChangeIndexReadback { get; set; }
        internal bool SkipLastPickerBinding { get; set; }
        internal bool SkipLastCustomPickerBinding { get; set; }
        internal bool HideRealmReadback { get; set; }
        internal bool HideFileReadback { get; set; }

        public async Task<State> ReadAsync(CancellationToken token)
        {
            var inventory = VerifyAttachmentsAsync is { } verify
                ? await verify(workingRows is not null, token)
                : (workingRows is null ? null : ChangedAttachmentInventory) ?? AttachmentInventory;
            return new State(workingRows ?? Rows, workingGrants ?? Grants, workingTemplate ?? Template,
                workingLegacyMetadata ?? LegacyMetadata, workingRealmRows ?? RealmRows, workingFileRows ?? FileRows,
                inventory, UnavailableRuntimeTables);
        }

        public Task WriteAsync(Pending changes, CancellationToken token)
        {
            workingRows = Rows.ToDictionary(entry => entry.Key, entry => new Dictionary<string, object?>(entry.Value));
            workingGrants = [.. Grants];
            foreach (var seed in changes.WorkbenchSeeds.Concat(changes.CustomPickerSeeds))
            {
                Write();
                workingRows.Add((seed.Table, seed.Id), new(seed.Values) { ["delete_no"] = null });
            }
            foreach (var menu in changes.Menus)
            {
                Write();
                workingRows[(menu.Table, menu.Id)] = new(menu.Values) { ["delete_no"] = null };
            }
            foreach (var owner in changes.Owners)
            {
                Write();
                foreach (var (key, value) in owner.Row.Values) workingRows[(owner.Row.Table, owner.Row.Id)][key] = value;
            }
            foreach (var grant in changes.Grants.Take(SkipLastGrant ? changes.Grants.Count - 1 : changes.Grants.Count))
            {
                Write();
                workingGrants.Add(new(grant, "0", plan.Project, Deleted: false));
            }
            foreach (var backfill in changes.MetadataBackfills)
            {
                Write();
                var snapshot = workingLegacyMetadata ?? LegacyMetadata!;
                var id = Id(backfill.Id);
                workingLegacyMetadata = backfill.Table switch
                {
                    "config_column" => snapshot with { Columns = snapshot.Columns.Select(row => row.Id != id ? row : row with
                    {
                        Logical = (string?)backfill.To.GetValueOrDefault("logical_type", row.Logical),
                        Precision = (int?)backfill.To.GetValueOrDefault("precision", row.Precision),
                        Scale = (int?)backfill.To.GetValueOrDefault("scale", row.Scale),
                        Project = (string?)backfill.To.GetValueOrDefault("yz_project_id", row.Project),
                    }).ToArray() },
                    "config_page_column" => snapshot with { PageFields = snapshot.PageFields.Select(row => row.Id != id ? row :
                        row with { Project = (string)backfill.To["yz_project_id"]! }).ToArray() },
                    "config_index" => snapshot with { Indexes = snapshot.Indexes.Select(row => row.Id != id ? row : row with
                    {
                        Unique = ChangeIndexReadback ? 1 - (int)backfill.To["is_unique"]! : (int?)backfill.To.GetValueOrDefault("is_unique", row.Unique),
                        Project = (string?)backfill.To.GetValueOrDefault("yz_project_id", row.Project),
                    }).ToArray() },
                    "config_index_column" => snapshot with { IndexFields = snapshot.IndexFields!.Select(row => row.Id != id ? row :
                        row with { Project = (string)backfill.To["yz_project_id"]! }).ToArray() },
                    _ => throw new InvalidOperationException("测试回填表不在范围内。"),
                };
            }
            if (changes.RealmProjectBackfills.Count != 0)
            {
                var changed = RealmRows.ToList();
                foreach (var realm in changes.RealmProjectBackfills)
                {
                    Write();
                    var index = changed.FindIndex(current => current.Table == realm.Table && current.Id == realm.Id && current.AdminTypeId == realm.AdminTypeId);
                    Assert.True(index >= 0);
                    changed[index] = realm;
                }
                workingRealmRows = HideRealmReadback ? [] : changed;
            }
            if (changes.FileRelationBackfills.Count != 0)
            {
                var changesById = changes.FileRelationBackfills.ToDictionary(row => (row.Table, row.Id));
                var changed = new List<FileRow>();
                foreach (var row in FileRows)
                {
                    if (!changesById.TryGetValue((row.Table, row.Id), out var patch))
                    {
                        changed.Add(row);
                        continue;
                    }
                    Write();
                    var values = new Dictionary<string, object?>(row.Values);
                    foreach (var (key, value) in patch.To) values[key] = value;
                    changed.Add(row with { Values = values });
                }
                workingFileRows = HideFileReadback ? [] : changed;
            }
            foreach (var binding in changes.CopyPickerRebindings.Take(SkipLastPickerBinding ?
                changes.CopyPickerRebindings.Count - 1 : changes.CopyPickerRebindings.Count)
                .Concat(changes.CustomPickerRebindings.Take(SkipLastCustomPickerBinding ?
                    changes.CustomPickerRebindings.Count - 1 : changes.CustomPickerRebindings.Count))
                .Concat(changes.TemplatePickerRebindings))
            {
                Write();
                var row = workingRows[(binding.Table, Id(binding.Id))];
                foreach (var (key, value) in binding.To) row[key] = value;
            }
            if (changes.ProjectVersion is { } template && !SkipTemplateWrite)
            {
                Write();
                workingTemplate = new((string)template.Row.Values["yz_yzp_version_id"]!, null);
            }
            return Task.CompletedTask;

            void Write()
            {
                if (++Writes == FailAt) throw new InvalidOperationException("合成写入失败。");
            }
        }

        public Task CommitAsync(CancellationToken token)
        {
            Commits++;
            if (workingRows is not null) Rows = workingRows;
            if (workingGrants is not null) Grants = workingGrants;
            if (workingTemplate is not null) Template = workingTemplate;
            if (workingLegacyMetadata is not null) LegacyMetadata = workingLegacyMetadata;
            if (workingRealmRows is not null) RealmRows = workingRealmRows;
            if (workingFileRows is not null) FileRows = workingFileRows;
            workingRows = null;
            workingGrants = null;
            workingTemplate = null;
            workingLegacyMetadata = null;
            workingRealmRows = null;
            workingFileRows = null;
            return Task.CompletedTask;
        }
    }
}
