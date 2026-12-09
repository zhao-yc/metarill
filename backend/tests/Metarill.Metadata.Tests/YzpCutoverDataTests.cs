using System.Data;
using System.Text.Json;
using Metarill.Cli;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed class YzpCutoverDataTests
{
    /// <summary>授权解释规则没有可隐式推断的开关，项目 ID 必须精确字符串化。</summary>
    [Fact]
    public void Source_policy_requires_the_original_authorization_flags()
    {
        const string json = """
            {"yzProjectId":"9007199254740993","permissionMode":"RESOURCE","permissionFlags":{
              "supplementalEnabled":false,"childPageGrantsEnabled":true,"registeredMenuUsesPagePermission":true}}
            """;
        var result = YzpCutoverDataCommand.ReadSourcePolicy(System.Text.Encoding.UTF8.GetBytes(json));
        Assert.Equal("9007199254740993", result.YzProjectId);
        Assert.True(result.PermissionFlags.ChildPageGrantsEnabled);
        Assert.False(result.PermissionFlags.SupplementalEnabled);
        Assert.Throws<InvalidOperationException>(() => Parse(json.Replace(",\"registeredMenuUsesPagePermission\":true", "", StringComparison.Ordinal)));
        Assert.Throws<InvalidOperationException>(() => Parse(json.Replace("\"9007199254740993\"", "9007199254740993", StringComparison.Ordinal)));
        Assert.Throws<InvalidOperationException>(() => Parse(json.Replace("RESOURCE", "LEGACY", StringComparison.Ordinal)));
        Assert.Throws<InvalidOperationException>(() => Parse(json.Replace("9007199254740993", "09223372036854775807", StringComparison.Ordinal)));
        static void Parse(string value) => YzpCutoverDataCommand.ReadSourcePolicy(System.Text.Encoding.UTF8.GetBytes(value));
    }

    /// <summary>缺列旧表和新增空列后的表生成相同快照，有值的自定义页按钮保留原归属。</summary>
    [Fact]
    public async Task Legacy_button_capture_preserves_project_scope_and_snapshot_shape()
    {
        var query = YzpCutoverDataCommand.Queries(new(false, false, false)).Single(item => item.Property == "configButtons");
        var legacy = YzpCutoverDataCommand.ButtonCaptureSql(hasCustomPageId: false);
        var current = YzpCutoverDataCommand.ButtonCaptureSql(hasCustomPageId: true);
        Assert.Equal(query.Sql, current);
        Assert.Contains("NULL AS `config_custom_page_id`", legacy);
        Assert.DoesNotContain("t.config_custom_page_id", legacy);
        Assert.Contains("OR CAST(t.config_custom_page_id AS BINARY) IN (SELECT CAST(id AS BINARY) FROM config_custom_page", current);
        Assert.All(new[] { legacy, current }, sql =>
        {
            Assert.Contains("FROM `config_button` t WHERE t.delete_no IS NULL AND (CAST(t.yz_project_id AS BINARY) = CAST(@project AS BINARY)", sql);
            Assert.Contains("OR CAST(t.config_page_id AS BINARY) IN (SELECT CAST(id AS BINARY) FROM config_page", sql);
            Assert.EndsWith("ORDER BY t.`id`", sql);
        });

        using var table = new DataTable();
        foreach (var field in query.Fields) table.Columns.Add(field, typeof(object));
        var original = table.Rows.Add(9007199254740993L, DBNull.Value, 9007199254740994L, DBNull.Value);
        original["type"] = "";
        original["action_type"] = 1;
        original["is_need_confirm"] = true;
        original["sql"] = "/admin/custom/synthetic-private-action";
        original["visible_rule_json"] = "{\"synthetic\":true}";
        var upgraded = table.Rows.Add(9007199254740993L, DBNull.Value, 9007199254740994L, DBNull.Value);
        upgraded.ItemArray = original.ItemArray;
        upgraded["type"] = DBNull.Value;
        var customPage = table.Rows.Add(9007199254740995L, 9007199254740996L, DBNull.Value, 9007199254740997L);
        customPage["visible_rule_json"] = "";
        await using var reader = table.CreateDataReader();
        var rows = await YzpCutoverDataCommand.ReadRowsAsync(query, reader, default);
        Assert.Equal("9007199254740993", rows[0]["id"]);
        Assert.Equal("9007199254740994", rows[0]["configPageId"]);
        Assert.True(rows[0].ContainsKey("configCustomPageId"));
        Assert.Null(rows[0]["configCustomPageId"]);
        Assert.Equal(JsonSerializer.Serialize(rows[0]), JsonSerializer.Serialize(rows[1]));
        Assert.Equal("9007199254740997", rows[2]["configCustomPageId"]);
        Assert.Null(rows[2]["visibleRuleJsonSha256"]);
        Assert.Equal("1", rows[0]["actionType"]);
        Assert.Equal(1, rows[0]["isNeedConfirm"]);
        Assert.Equal(YzpCutoverDataCommand.ButtonSettingDigest((string)original["sql"]), rows[0]["sqlSha256"]);
        Assert.Equal(YzpCutoverDataCommand.ButtonSettingDigest((string)original["visible_rule_json"]), rows[0]["visibleRuleJsonSha256"]);
        Assert.DoesNotContain("synthetic", JsonSerializer.Serialize(rows));
        Assert.All(new[] { legacy, current }, sql =>
            Assert.All(YzpCutoverDataCommand.ButtonSettings, item => Assert.Contains($"t.`{item.Column}`", sql)));
    }

    /// <summary>导出固定项目字段与原权限制品，补充授权表仅在原宿主实际启用时读取。</summary>
    [Theory]
    [InlineData(false, false, 12)]
    [InlineData(false, true, 13)]
    [InlineData(true, false, 13)]
    public void Projects_and_roles_are_bound_without_selecting_account_data(bool supplemental, bool child, int count)
    {
        var queries = YzpCutoverDataCommand.Queries(new(supplemental, child, true));
        Assert.Equal(count, queries.Count);
        Assert.All(queries, query =>
        {
            Assert.StartsWith("SELECT ", query.Sql);
            Assert.Contains("@project", query.Sql);
            Assert.DoesNotContain("SELECT *", query.Sql);
            Assert.DoesNotContain("password", query.Sql);
            Assert.DoesNotContain("token", query.Sql);
            Assert.DoesNotContain("yz_manager", query.Sql);
        });
        var pages = queries.Single(query => query.Property == "configPages");
        Assert.Contains("config_first_menu WHERE delete_no IS NULL", pages.Sql);
        Assert.Contains("is_edit", pages.Fields);
        Assert.Contains("is_not_generate_detail_page", pages.Fields);
        Assert.Contains("is_list_edit", pages.Fields);
        Assert.Contains("child_place", pages.Fields);
        Assert.Contains("where_sql", pages.Fields);
        Assert.Contains("order_by", pages.Fields);
        Assert.Contains("exact_data_manage_match_field", pages.Fields);
        Assert.Contains("read_only_condition", pages.Fields);
        Assert.Contains("is_auto_back_on_mobile_save", pages.Fields);
        Assert.Contains("exact_data_manage_match_field", queries.Single(query => query.Property == "yzAdminTypes").Fields);
        Assert.Contains("config_first_menu_id", queries.Single(query => query.Property == "configTables").Fields);
        var children = queries.Single(query => query.Property == "configChildren");
        Assert.Contains("CAST(t.parent_config_page_id AS BINARY) IN (SELECT CAST(id AS BINARY) FROM config_page", children.Sql);
        Assert.Contains("sort_no", children.Fields);
        Assert.Contains("child_page_open_type", children.Fields);
        Assert.Contains("CAST(t.yz_role_id AS BINARY) IN (SELECT CAST(id AS BINARY) FROM yz_role WHERE delete_no IS NULL",
            queries.Single(query => query.Property == "yzRolePermissions").Sql);
        Assert.Contains("yz_admin_type WHERE delete_no IS NULL AND CAST(yz_project_id AS BINARY) = CAST(@project AS BINARY)",
            queries.Single(query => query.Property == "yzRolePermissions").Sql);
        Assert.Equal(supplemental || child, queries.Any(query => query.Table == "yz_role_page_grant"));
    }

    /// <summary>从项目的活动父表采集列身份，兼容原文本 ID 和改型后的 BIGINT。</summary>
    [Fact]
    public async Task Column_capture_preserves_identity_storage_kind_and_selection_link()
    {
        var query = YzpCutoverDataCommand.Queries(new(false, false, false)).Single(item => item.Property == "configColumns");
        Assert.Contains("CAST(t.config_table_id AS BINARY) IN (SELECT CAST(id AS BINARY) FROM config_table", query.Sql);
        Assert.Equal(new[] { "id", "config_table_id", "column_name", "is_virtual_column", "link_config_page_id",
            "control_kind", "visible_condition", "control_detail", "is_auto_post_back", "is_auto_post_back_query" }, query.Fields);
        using var table = new DataTable();
        foreach (var field in query.Fields) table.Columns.Add(field, typeof(object));
        const string condition = """{"logic":"OR","conditions":[{"field":"stage","operator":"eq","value":"synthetic-stage"}]}""";
        table.Rows.Add(9007199254740993L, "9007199254740995", "related_id", (byte)0, "9007199254740997", "List", condition, " synthetic-control ", (byte)1, (short)0);
        table.Rows.Add(9007199254740993L, 9007199254740995L, "related_id", false, 9007199254740997L, "List", " \t" + condition, " synthetic-control ", true, false);
        table.Rows.Add(9007199254740998L, 9007199254740995L, "customer_id", 0, "", DBNull.Value, " ", "");
        table.Rows.Add(9007199254740998L, 9007199254740995L, "customer_id", 0, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
        await using var reader = table.CreateDataReader();
        var rows = await YzpCutoverDataCommand.ReadRowsAsync(query, reader, default);
        Assert.Equal(JsonSerializer.Serialize(rows[0]), JsonSerializer.Serialize(rows[1]));
        Assert.Equal("9007199254740993", rows[0]["id"]);
        Assert.Equal("9007199254740995", rows[0]["configTableId"]);
        Assert.Equal(0, rows[0]["isVirtualColumn"]);
        Assert.Equal("9007199254740997", rows[0]["linkConfigPageId"]);
        Assert.Equal("List", rows[0]["controlKind"]);
        Assert.Equal(1, rows[0]["isAutoPostBack"]);
        Assert.Equal(0, rows[0]["isAutoPostBackQuery"]);
        Assert.Null(rows[2]["isAutoPostBack"]);
        Assert.Null(rows[2]["isAutoPostBackQuery"]);
        Assert.Equal(YzpCutoverDataCommand.ButtonSettingDigest(condition), rows[0]["visibleConditionSha256"]);
        Assert.Null(rows[2]["linkConfigPageId"]);
        Assert.Null(rows[2]["visibleConditionSha256"]);
        Assert.Equal(YzpCutoverDataCommand.ButtonSettingDigest(" synthetic-control "), rows[0]["controlDetailSha256"]);
        Assert.Equal(YzpCutoverDataCommand.RelationControlDigest(" synthetic-control "), rows[0]["relationControlDetailSha256"]);
        Assert.Null(rows[2]["controlDetailSha256"]);
        Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(rows));
        Assert.Equal(JsonSerializer.Serialize(rows[2]), JsonSerializer.Serialize(rows[3]));
    }

    /// <summary>从实际页归属读取字段，默认值仅保存摘要，原详情文本保留空格差异。</summary>
    [Fact]
    public async Task Page_field_capture_preserves_rule_identity_without_copying_values()
    {
        var query = YzpCutoverDataCommand.Queries(new(false, false, false)).Single(item => item.Property == "configPageColumns");
        Assert.Contains("CAST(t.config_page_id AS BINARY) IN (SELECT CAST(id AS BINARY) FROM config_page", query.Sql);
        Assert.Contains("t.`is_read_only`", query.Sql);
        Assert.Contains("t.`is_must`", query.Sql);
        Assert.Contains("t.`sum_kind`", query.Sql);
        Assert.Contains("t.`is_in_grid`", query.Sql);
        Assert.Equal(query.Sql, YzpCutoverDataCommand.PageFieldCaptureSql(true));
        Assert.Equal(query.Sql.Replace("t.`detail_group_key`", "NULL AS `detail_group_key`", StringComparison.Ordinal),
            YzpCutoverDataCommand.PageFieldCaptureSql(false));
        using var table = new DataTable();
        foreach (var field in query.Fields) table.Columns.Add(field, typeof(object));
        table.Rows.Add(9007199254740993L, "9007199254740995", 9007199254740997L, "synthetic-init", "synthetic-filter",
            "synthetic-detail", "base", true, (byte)1, (byte)1, (short)1, (short)1, "synthetic-control|1", (byte)1, (short)2);
        table.Rows.Add(9007199254740999L, "9007199254740995", "", " \t", DBNull.Value, " \t", "", 1, DBNull.Value, DBNull.Value, DBNull.Value, 0, " \t");
        await using var reader = table.CreateDataReader();
        var rows = await YzpCutoverDataCommand.ReadRowsAsync(query, reader, default);
        Assert.Equal("9007199254740993", rows[0]["id"]);
        Assert.Equal("9007199254740995", rows[0]["configPageId"]);
        Assert.Equal("9007199254740997", rows[0]["configColumnId"]);
        Assert.Equal(YzpCutoverDataCommand.PageFieldValueDigest("synthetic-init"), rows[0]["initValueSha256"]);
        Assert.Equal(YzpCutoverDataCommand.PageFieldValueDigest("synthetic-filter"), rows[0]["queryDefaultValueSha256"]);
        Assert.Equal(YzpCutoverDataCommand.ButtonSettingDigest("synthetic-detail"), rows[0]["defaultValueSha256"]);
        Assert.Equal(YzpCutoverDataCommand.ButtonSettingDigest("synthetic-control|1"), rows[0]["controlDetailSha256"]);
        Assert.Equal(YzpCutoverDataCommand.RelationControlDigest("synthetic-control|1"), rows[0]["relationControlDetailSha256"]);
        Assert.Null(rows[1]["relationControlDetailSha256"]);
        Assert.Null(rows[1]["controlDetailSha256"]);
        Assert.Equal("base", rows[0]["detailGroupKey"]);
        Assert.Equal(1, rows[0]["isInEdit"]);
        Assert.Equal(1, rows[0]["isInGrid"]);
        Assert.Equal(1, rows[0]["isInFilter"]);
        Assert.Equal(1, rows[0]["isReadOnly"]);
        Assert.Equal(1, rows[0]["isMust"]);
        Assert.Equal(2, rows[0]["sumKind"]);
        Assert.Equal(1, rows[0]["isAutoSaveAfterChange"]);
        Assert.Null(rows[1]["configColumnId"]);
        Assert.Null(rows[1]["initValueSha256"]);
        Assert.Null(rows[1]["queryDefaultValueSha256"]);
        Assert.Equal(YzpCutoverDataCommand.ButtonSettingDigest(" \t"), rows[1]["defaultValueSha256"]);
        Assert.NotNull(rows[1]["defaultValueSha256"]);
        Assert.Null(rows[1]["isInGrid"]);
        Assert.Null(rows[1]["isInFilter"]);
        Assert.Null(rows[1]["isReadOnly"]);
        Assert.Null(rows[1]["isMust"]);
        Assert.Null(rows[1]["sumKind"]);
        Assert.Null(rows[1]["detailGroupKey"]);
        Assert.DoesNotContain("synthetic-", JsonSerializer.Serialize(rows));
    }

    /// <summary>关系定义摘要允许 JSON 格式差异，但数组顺序和候选条件不可忽略。</summary>
    [Fact]
    public void Relation_control_digest_orders_object_keys_without_erasing_values()
    {
        const string original = """{"whereSql":"a = 1","meta":{"type":"fixed","keys":["name","code"]}}""";
        const string reordered = """{ "meta": { "keys": ["name", "code"], "type": "fixed" }, "whereSql": "a = 1" }""";
        Assert.Equal(YzpCutoverDataCommand.RelationControlDigest(original), YzpCutoverDataCommand.RelationControlDigest(reordered));
        Assert.NotEqual(YzpCutoverDataCommand.RelationControlDigest(original),
            YzpCutoverDataCommand.RelationControlDigest(original.Replace("a = 1", "a = 2", StringComparison.Ordinal)));
        Assert.NotEqual(YzpCutoverDataCommand.RelationControlDigest(original),
            YzpCutoverDataCommand.RelationControlDigest(original.Replace("""["name","code"]""", """["code","name"]""", StringComparison.Ordinal)));
        Assert.Null(YzpCutoverDataCommand.RelationControlDigest(" \t "));
        Assert.NotEqual(YzpCutoverDataCommand.RelationControlDigest("{invalid"),
            YzpCutoverDataCommand.RelationControlDigest("{another-invalid"));
    }

    /// <summary>表模式和视图标记成为接管快照字段，保留旧库整数、明确空值及长表 ID。</summary>
    [Fact]
    public async Task Table_capture_preserves_storage_and_entity_flags()
    {
        var query = YzpCutoverDataCommand.Queries(new(false, false, false)).Single(item => item.Property == "configTables");
        using var table = new DataTable();
        foreach (var field in query.Fields) table.Columns.Add(field, typeof(object));
        table.Rows.Add(9007199254740993L, 101L, "dictionary", 102L, (byte)0, true, (short)1);
        table.Rows.Add(9007199254740995L, 101L, "legacy_entry", 102L, 0, 0, DBNull.Value);
        await using var reader = table.CreateDataReader();
        var rows = await YzpCutoverDataCommand.ReadRowsAsync(query, reader, default);
        Assert.Equal("9007199254740993", rows[0]["id"]);
        Assert.Equal(0, rows[0]["isFunctionTable"]);
        Assert.Equal(1, rows[0]["isView"]);
        Assert.Equal(1, rows[0]["isRongyu"]);
        Assert.Null(rows[1]["isRongyu"]);
        Assert.Contains("t.`is_view`, t.`is_rongyu`", query.Sql);
    }

    /// <summary>空串改为 NULL 后，原采集与目标复核看到同一快照，普通业务文本不受影响。</summary>
    [Fact]
    public async Task Platform_reference_capture_keeps_identical_values_across_conversion()
    {
        var query = YzpCutoverDataCommand.Queries(new(false, false, false)).Single(item => item.Property == "configPages");
        using var table = new DataTable();
        foreach (var field in query.Fields) table.Columns.Add(field, typeof(object));
        table.Rows.Add(9007199254740993L, "", "9007199254740995", "", 0, 1, 1, 0, "list", 0, "", 1, 0);
        table.Rows.Add(9007199254740993L, DBNull.Value, 9007199254740995L, "", 0, 1, 1, 0, "list", 0, "", 1, 0);
        await using var reader = table.CreateDataReader();
        var rows = await YzpCutoverDataCommand.ReadRowsAsync(query, reader, default);
        Assert.Equal(JsonSerializer.Serialize(rows[0]), JsonSerializer.Serialize(rows[1]));
        Assert.Equal("9007199254740995", rows[0]["configTableId"]);
        Assert.Null(rows[0]["yzProjectId"]);
        Assert.Equal("", rows[0]["configFirstMenuId"]);
        Assert.Equal("", rows[0]["importMethod"]);
    }

    /// <summary>结构改型前后的子页顺序和打开方式生成相同的快照值。</summary>
    [Fact]
    public async Task Child_capture_preserves_settings_across_sort_type_upgrade()
    {
        var query = YzpCutoverDataCommand.Queries(new(false, false, false)).Single(item => item.Property == "configChildren");
        using var table = new DataTable();
        foreach (var field in query.Fields) table.Columns.Add(field, typeof(object));
        table.Rows.Add(9007199254740993L, 101L, 104L, 105L, "5", 2);
        table.Rows.Add(9007199254740993L, 101L, 104L, 105L, 5, 2);
        table.Rows.Add(9007199254740995L, 101L, 104L, 105L, "", DBNull.Value);
        table.Rows.Add(9007199254740995L, 101L, 104L, 105L, DBNull.Value, DBNull.Value);
        await using var reader = table.CreateDataReader();
        var rows = await YzpCutoverDataCommand.ReadRowsAsync(query, reader, default);
        Assert.Equal(JsonSerializer.Serialize(rows[0]), JsonSerializer.Serialize(rows[1]));
        Assert.Equal(JsonSerializer.Serialize(rows[2]), JsonSerializer.Serialize(rows[3]));
        Assert.Equal("9007199254740993", rows[0]["id"]);
        Assert.Equal("5", rows[0]["sortNo"]);
        Assert.Equal("2", rows[0]["childPageOpenType"]);
        Assert.Null(rows[2]["sortNo"]);
        Assert.Null(rows[2]["childPageOpenType"]);
    }

    /// <summary>以驱动可能读出的整数、字符标识、布尔和空值检查与 Node 转换器的 JSON 字段契约。</summary>
    [Fact]
    public async Task Projected_row_preserves_large_ids_nullable_legacy_keys_and_switch_types()
    {
        var query = YzpCutoverDataCommand.Queries(new(false, false, false)).Single(item => item.Property == "configPages");
        using var table = new DataTable();
        foreach (var field in query.Fields) table.Columns.Add(field, typeof(object));
        table.Rows.Add(9007199254740993L, "9007199254740994", 9007199254740995L,
            DBNull.Value, (short)0, true, (byte)1, DBNull.Value, "list", (sbyte)0, "overwrite", DBNull.Value, (byte)1, (byte)1, "Tab",
            "visible_name='甲 乙'", "number_no asc", "store_id", " status == '已 归档' ", (byte)1, (short)1, (short)2, (byte)1,
            """{"groups":[{"key":"base","name":"synthetic-group"}],"mode":"tabs","version":1}""", 0, (short)2, DBNull.Value);
        await using var reader = table.CreateDataReader();
        using var result = JsonDocument.Parse(JsonSerializer.Serialize(await YzpCutoverDataCommand.ReadRowsAsync(query, reader, default)));
        var row = Assert.Single(result.RootElement.EnumerateArray());
        Assert.Equal("9007199254740993", row.GetProperty("id").GetString());
        Assert.Equal("9007199254740994", row.GetProperty("yzProjectId").GetString());
        Assert.Equal("9007199254740995", row.GetProperty("configTableId").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("configFirstMenuId").ValueKind);
        Assert.Equal(1, row.GetProperty("isNew").GetInt32());
        Assert.Equal(0, row.GetProperty("isCopy").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("isDelete").ValueKind);
        Assert.Equal("overwrite", row.GetProperty("importMethod").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("isEdit").ValueKind);
        Assert.Equal(1, row.GetProperty("isNotGenerateDetailPage").GetInt32());
        Assert.Equal(1, row.GetProperty("isListEdit").GetInt32());
        Assert.Equal("Tab", row.GetProperty("childPlace").GetString());
        Assert.Equal("visible_name='甲 乙'", row.GetProperty("whereSql").GetString());
        Assert.Equal("number_no asc", row.GetProperty("orderBy").GetString());
        Assert.Equal("store_id", row.GetProperty("exactDataManageMatchField").GetString());
        Assert.Equal(" status == '已 归档' ", row.GetProperty("readOnlyCondition").GetString());
        Assert.Equal(1, row.GetProperty("isAutoBackOnMobileSave").GetInt32());
        Assert.Equal(1, row.GetProperty("isSum").GetInt32());
        Assert.Equal(2, row.GetProperty("cols").GetInt32());
        Assert.Equal(1, row.GetProperty("detailPageButtonsPosition").GetInt32());
        Assert.Equal(0, row.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, row.GetProperty("mobileListPageStyleType").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("isSearch").ValueKind);
        var digest = YzpCutoverDataCommand.DetailLayoutDigest(
            """{"version":1,"mode":"tabs","groups":[{"key":"base","name":"synthetic-group"}]}""");
        Assert.NotNull(digest);
        Assert.Equal(digest, row.GetProperty("detailLayoutSha256").GetString());
        Assert.Equal(YzpCutoverDataCommand.ButtonSettingDigest(
            """{"Version":1,"Mode":"none","Groups":[]}"""), YzpCutoverDataCommand.DetailLayoutDigest(null));
        Assert.False(row.TryGetProperty("detailLayout", out _));
        Assert.DoesNotContain("synthetic-group", row.GetRawText());
        Assert.Equal(query.Sql, YzpCutoverDataCommand.StandardPageCaptureSql(true));
        Assert.Equal(query.Sql.Replace("t.`detail_layout`", "NULL AS `detail_layout`", StringComparison.Ordinal),
            YzpCutoverDataCommand.StandardPageCaptureSql(false));
    }
}
