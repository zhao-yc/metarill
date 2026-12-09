using System.Buffers;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Metadata;
using Metarill.Data;
using MySqlConnector;

namespace Metarill.Cli;

/// <summary>在一个只读事务中采集单项目的旧菜单及授权材料，供离线转换。</summary>
internal static class YzpCutoverDataCommand
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private const string Audit = "insert_time update_time insert_manager_id update_manager_id insert_manager_real_name update_manager_real_name";
    // 改型前后的 ID 均比较完整十进制字节，避免 VARCHAR 与 BIGINT 混合时丢掉雪花 ID 低位。
    private const string ProjectIdMatch = "CAST(yz_project_id AS BINARY) = CAST(@project AS BINARY)";
    private const string ProjectScope = "CAST(t.yz_project_id AS BINARY) = CAST(@project AS BINARY)";
    private const string Admins = "SELECT CAST(id AS BINARY) FROM yz_admin_type WHERE delete_no IS NULL AND " + ProjectIdMatch;
    private const string Roots = "SELECT CAST(id AS BINARY) FROM config_first_menu WHERE delete_no IS NULL AND (" +
        ProjectIdMatch + " OR CAST(yz_admin_type_id AS BINARY) IN (" + Admins + "))";
    private const string PageScope = "(" + ProjectIdMatch + " OR CAST(config_first_menu_id AS BINARY) IN (" + Roots + "))";
    private const string Pages = "SELECT CAST(id AS BINARY) FROM config_page WHERE delete_no IS NULL AND " + PageScope;
    private const string CustomPages = "SELECT CAST(id AS BINARY) FROM config_custom_page WHERE delete_no IS NULL AND " + PageScope;
    private const string Tables = "SELECT CAST(id AS BINARY) FROM config_table WHERE delete_no IS NULL AND " + ProjectIdMatch;
    private const string Roles = "SELECT CAST(id AS BINARY) FROM yz_role WHERE delete_no IS NULL AND CAST(yz_admin_type_id AS BINARY) IN (" + Admins + ")";
    private const string ButtonScope = ProjectScope + " OR CAST(t.config_page_id AS BINARY) IN (" + Pages + ")";

    internal sealed record SourceFlags(
        [property: JsonRequired] bool SupplementalEnabled,
        [property: JsonRequired] bool ChildPageGrantsEnabled,
        [property: JsonRequired] bool RegisteredMenuUsesPagePermission);

    internal sealed record SourcePolicy(
        [property: JsonRequired] string YzProjectId,
        [property: JsonRequired] string PermissionMode,
        [property: JsonRequired] SourceFlags PermissionFlags);

    internal sealed record Query(string Property, string Table, string Columns, string Where, bool WithSoftDelete = true)
    {
        internal string[] Fields { get; } = Columns.Split(' ');
        internal string Sql => $"SELECT {string.Join(", ", Fields.Select(name => "t.`" + name + "`"))} FROM `{Table}` t WHERE " +
            (WithSoftDelete ? "t.delete_no IS NULL AND " : "") + $"({Where}) ORDER BY t.`{Fields[0]}`";
    }

    // 发布预检按实际按钮字段定位差异，动作正文和显示表达式只写入摘要。
    internal static readonly (string Column, string Key)[] ButtonSettings =
    [
        ("name", "name"), ("type", "type"), ("place", "place"), ("action_type", "actionType"),
        ("sort_no", "sortNo"), ("is_need_confirm", "isNeedConfirm"), ("confirm_msg", "confirmMsg"),
        ("visible_scheme", "visibleScheme"), ("save_option", "saveOption"), ("after_action", "afterAction"),
        ("is_batch_select_button", "isBatchSelectButton"), ("is_auto_close_after_action", "isAutoCloseAfterAction"),
        ("sql", "sql"), ("visible_rule_json", "visibleRuleJson")
    ];

    private static readonly Query Buttons = new("configButtons", "config_button", "id yz_project_id config_page_id config_custom_page_id " +
        string.Join(' ', ButtonSettings.Select(item => item.Column)),
        ButtonScope + " OR CAST(t.config_custom_page_id AS BINARY) IN (" + CustomPages + ")");
    private static readonly Query PageFields = new("configPageColumns", "config_page_column",
        "id config_page_id config_column_id init_value query_default_value default_value detail_group_key is_in_edit is_in_grid is_in_filter is_read_only is_auto_save_after_change control_detail is_must sum_kind",
        "CAST(t.config_page_id AS BINARY) IN (" + Pages + ")");

    private static readonly Query StandardPages = new("configPages", "config_page",
        "id yz_project_id config_table_id config_first_menu_id type is_new is_update is_delete export_method is_copy import_method is_edit is_not_generate_detail_page is_list_edit child_place where_sql order_by exact_data_manage_match_field read_only_condition is_auto_back_on_mobile_save is_sum cols detail_page_buttons_position detail_layout page_size mobile_list_page_style_type is_search",
        PageScope);

    // 需要通过父级收集未冗余写入项目 ID 的旧记录，并让离线工具发现错误的跨项目引用。
    private static readonly Query[] SourceQueries =
    [
        new("yzAdminTypes", "yz_admin_type", "id yz_project_id exact_data_manage_match_field", ProjectScope),
        new("configFirstMenus", "config_first_menu", "id yz_project_id yz_admin_type_id name sort_no icon_name is_hidden " + Audit,
            ProjectScope + " OR CAST(t.yz_admin_type_id AS BINARY) IN (" + Admins + ")"),
        new("configSecondMenus", "config_second_menu",
            "id yz_project_id config_first_menu_id parent_config_second_menu_id name sort_no icon_name config_table_id config_page_id config_custom_page_id navigate_url is_show_count visible_scheme " + Audit,
            ProjectScope + " OR CAST(t.config_first_menu_id AS BINARY) IN (" + Roots + ")"),
        new("configTables", "config_table", "id yz_project_id table_name config_first_menu_id is_function_table is_view is_rongyu", ProjectScope),
        new("configColumns", "config_column", "id config_table_id column_name is_virtual_column link_config_page_id control_kind visible_condition control_detail is_auto_post_back is_auto_post_back_query",
            "CAST(t.config_table_id AS BINARY) IN (" + Tables + ")"),
        StandardPages,
        PageFields,
        new("configCustomPages", "config_custom_page", "id yz_project_id config_first_menu_id page_path is_new is_update is_delete is_export", PageScope),
        Buttons,
        new("configChildren", "config_child", "id yz_project_id parent_config_page_id child_config_page_id sort_no child_page_open_type",
            ProjectScope + " OR CAST(t.parent_config_page_id AS BINARY) IN (" + Pages + ")"),
        new("yzRoles", "yz_role", "id yz_admin_type_id", "CAST(t.yz_admin_type_id AS BINARY) IN (" + Admins + ")"),
        new("yzRolePermissions", "yz_role_permission", "id yz_role_id config_second_menu_id permission_values", "CAST(t.yz_role_id AS BINARY) IN (" + Roles + ")"),
    ];
    private static readonly Query Supplement = new("yzRolePageGrants", "yz_role_page_grant", "yz_role_id permission_values",
        "CAST(t.yz_role_id AS BINARY) IN (" + Roles + ")", WithSoftDelete: false);

    internal static IReadOnlyList<Query> Queries(SourceFlags flags) =>
        flags.SupplementalEnabled || flags.ChildPageGrantsEnabled ? [.. SourceQueries, Supplement] : SourceQueries;

    /// <summary>旧表没有自定义页面归属时以 NULL 投影，其他按钮字段与升级后使用同一列序。</summary>
    internal static string ButtonCaptureSql(bool hasCustomPageId) => hasCustomPageId ? Buttons.Sql :
        "SELECT " + string.Join(", ", Buttons.Fields.Select(field => field == "config_custom_page_id"
            ? "NULL AS `config_custom_page_id`" : "t.`" + field + "`")) + " " +
        "FROM `config_button` t WHERE t.delete_no IS NULL AND (" + ButtonScope + ") ORDER BY t.`id`";

    /// <summary>早期 V8 没有详情分组列，字段仍属于未分组的原详情。</summary>
    internal static string PageFieldCaptureSql(bool hasDetailGroup) => hasDetailGroup ? PageFields.Sql :
        PageFields.Sql.Replace("t.`detail_group_key`", "NULL AS `detail_group_key`", StringComparison.Ordinal);

    /// <summary>较早的 V8 在详情布局字段启用前按普通布局生成。</summary>
    internal static string StandardPageCaptureSql(bool hasDetailLayout) => hasDetailLayout ? StandardPages.Sql :
        StandardPages.Sql.Replace("t.`detail_layout`", "NULL AS `detail_layout`", StringComparison.Ordinal);

    internal static async Task<int> RunAsync(string[] args, TextWriter output)
    {
        if (args.Length != 8 || args[2] != "--settings" || args[4] != "--server-uuid" || args[6] != "--source-policy" ||
            !Guid.TryParseExact(args[5], "D", out var uuid))
            throw new ArgumentException("用法：metarill cutover data-capture --settings 私有数据库配置.json --server-uuid MySQL服务器UUID --source-policy 原授权规则.json");

        var policy = ReadSourcePolicy(File.ReadAllBytes(args[7]));
        var options = YzpCutoverSchemaCommand.ReadDatabaseSettings(args[3]);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Dictionary<string, object> snapshot;
        try { snapshot = await CaptureAsync(options, uuid, policy, deadline.Token); }
        catch (Exception error) when (error is DbException or OperationCanceledException)
        { throw new InvalidOperationException("旧菜单或角色授权读取失败，请核对旧表结构、MySQL 连接和只读权限。"); }
        output.WriteLine(JsonSerializer.Serialize(snapshot, Json));
        return 0;
    }

    internal static SourcePolicy ReadSourcePolicy(ReadOnlySpan<byte> json)
    {
        SourcePolicy? policy;
        try { policy = JsonSerializer.Deserialize<SourcePolicy>(json, Json); }
        catch (JsonException) { throw new InvalidOperationException("必须明确填写旧宿主的授权模式和三项授权规则。"); }
        if (policy?.PermissionMode != "RESOURCE" || policy.PermissionFlags is null ||
            !long.TryParse(policy.YzProjectId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
            policy.YzProjectId != id.ToString(CultureInfo.InvariantCulture))
            throw new InvalidOperationException("快照只采集明确启用 RESOURCE 的旧 YZP V8 项目，项目 ID 须为 BIGINT 字符串。");
        return policy;
    }

    private static async Task<Dictionary<string, object>> CaptureAsync(DatabaseOptions options, Guid uuid, SourcePolicy policy, CancellationToken token)
    {
        var provider = new MySqlDatabaseProvider();
        await using var connection = (MySqlConnection)provider.CreateConnection(options);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
        var identity = await provider.ReadPhysicalDatabaseIdentityAsync(options, transaction, token);
        if (identity.ServerId != uuid.ToString("D")) throw new InvalidOperationException("MySQL服务器身份与调用方审查范围不符。");
        var snapshot = await ReadSnapshotAsync(connection, transaction, provider, policy, upgraded: null, lockRows: false, token);
        await transaction.CommitAsync(token);
        return snapshot;
    }

    /// <summary>写入前在同一事务复读原数据。升级后只比较原授权行，新类型引用行不进入旧快照。</summary>
    internal static async Task<Dictionary<string, object>> ReadSnapshotAsync(DbConnection connection, DbTransaction transaction,
        MySqlDatabaseProvider provider, SourcePolicy policy, bool? upgraded, bool lockRows, CancellationToken token)
    {
        var queries = Queries(policy.PermissionFlags);
        foreach (var table in queries.Select(query => query.Table).Prepend("yz_project").Order(StringComparer.Ordinal))
            await RequireSnapshotTableAsync(table, connection, transaction, provider, token);
        var hasCustomPageId = await HasSnapshotColumnAsync(Buttons, "config_custom_page_id", connection, transaction, provider, token);
        var hasDetailGroup = await HasSnapshotColumnAsync(PageFields, "detail_group_key", connection, transaction, provider, token);
        var hasDetailLayout = await HasSnapshotColumnAsync(StandardPages, "detail_layout", connection, transaction, provider, token);
        if (!hasCustomPageId && upgraded == true)
            throw new InvalidOperationException("目标库缺少按钮自定义页面归属列，请先完成接管结构计划。");
        if (upgraded is null)
        {
            await using var shape = Command("SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() " +
                "AND BINARY TABLE_NAME = 'yz_role_permission' AND COLUMN_NAME IN ('config_menu_id','config_page_id','config_button_id')",
                connection, transaction, provider);
            var columns = Convert.ToInt32(await shape.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
            if (columns is not (0 or 3)) throw new InvalidOperationException("旧权限表处于未完成的结构升级，请先核对三个目标引用列。");
            upgraded = columns == 3;
        }

        var lockClause = lockRows ? " FOR UPDATE" : "";
        await using (var project = Command("SELECT id FROM yz_project WHERE id = CAST(@project AS SIGNED) AND delete_no IS NULL" + lockClause, connection, transaction, provider, "@project", policy.YzProjectId))
        {
            var actual = Convert.ToString(await project.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
            if (actual != policy.YzProjectId) throw new InvalidOperationException("指定的旧项目不存在或已删除。");
        }

        var snapshot = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["schemaVersion"] = 1, ["yzProjectId"] = policy.YzProjectId,
            ["permissionMode"] = policy.PermissionMode, ["permissionFlags"] = policy.PermissionFlags,
            ["yzRolePageGrants"] = Array.Empty<object>(),
        };
        foreach (var query in queries)
        {
            var actual = upgraded == true && query.Table == "yz_role_permission"
                ? query with { Where = "(" + query.Where + ") AND t.config_menu_id IS NULL AND t.config_page_id IS NULL AND t.config_button_id IS NULL" }
                : query;
            var sql = query == Buttons ? ButtonCaptureSql(hasCustomPageId) :
                query == PageFields ? PageFieldCaptureSql(hasDetailGroup) :
                query == StandardPages ? StandardPageCaptureSql(hasDetailLayout) : actual.Sql;
            await using var command = Command(sql + lockClause, connection, transaction, provider, "@project", policy.YzProjectId);
            await using var reader = await command.ExecuteReaderAsync(token);
            snapshot[query.Property] = await ReadRowsAsync(query, reader, token);
        }
        return snapshot;
    }

    /// <summary>直接解析列引用。只有明确缺列才按旧结构读取，权限或连接错误继续上报。</summary>
    private static async Task<bool> HasSnapshotColumnAsync(Query query, string column, DbConnection connection, DbTransaction transaction,
        MySqlDatabaseProvider provider, CancellationToken token)
    {
        await using var probe = Command("SELECT " + provider.QuoteIdentifier(column) + " FROM " +
            provider.QuoteIdentifier(query.Table) + " LIMIT 0", connection, transaction, provider);
        try
        {
            _ = await probe.ExecuteScalarAsync(token);
            return true;
        }
        catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.BadFieldError)
        {
            return false;
        }
    }

    /// <summary>先取得各表的读元数据锁，再检查实体类型。读取期间的结构变化不能混入快照。</summary>
    internal static async Task RequireSnapshotTableAsync(string table, DbConnection connection, DbTransaction transaction,
        MySqlDatabaseProvider provider, CancellationToken token)
    {
        await using var probe = Command("SELECT 1 FROM " + provider.QuoteIdentifier(table) + " LIMIT 0", connection, transaction, provider);
        _ = await probe.ExecuteScalarAsync(token);
        await using var type = Command("SELECT ENGINE FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = @table AND TABLE_TYPE = 'BASE TABLE'",
            connection, transaction, provider, "@table", table);
        if (!string.Equals(Convert.ToString(await type.ExecuteScalarAsync(token), CultureInfo.InvariantCulture), "InnoDB", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"旧快照要求使用准确的 InnoDB 实体表 {table}。");
    }

    private static DbCommand Command(string sql, DbConnection connection, DbTransaction transaction, MySqlDatabaseProvider provider,
        string? parameter = null, string? value = null)
    {
        var command = provider.CreateCommand(connection);
        command.Transaction = transaction;
        command.CommandText = sql;
        if (parameter is null) return command;
        var field = command.CreateParameter();
        field.ParameterName = parameter;
        field.Value = value;
        command.Parameters.Add(field);
        return command;
    }

    /// <summary>字段按固定投影写入，BIGINT 标识在 JSON 中保留为字符串。</summary>
    internal static async Task<List<Dictionary<string, object?>>> ReadRowsAsync(Query query, DbDataReader reader, CancellationToken token)
    {
        var fields = query.Fields;
        var names = fields.Select(CamelCase).ToArray();
        var results = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(token))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var index = 0; index < fields.Length; index++)
            {
                var field = fields[index];
                var value = reader.GetValue(index);
                // 原快照应用与结构改型一致的空值编码，保留其它历史值供接管检查。
                if (value is "" && (query.Table, field) is
                    ("config_page", "yz_project_id" or "config_table_id") or ("yz_admin_type", "yz_project_id") or
                    ("config_column", "link_config_page_id") or
                    ("config_page_column", "config_column_id" or "detail_group_key") or
                    ("config_child", "sort_no") or ("config_button", "type"))
                    value = DBNull.Value;
                if (query.Table == "config_button" && ButtonSettingUsesDigest(field))
                {
                    row.Add(names[index] + "Sha256", value == DBNull.Value ? null : ButtonSettingDigest(Convert.ToString(value, CultureInfo.InvariantCulture)));
                    continue;
                }
                if (field == "control_detail" && query.Table is ("config_column" or "config_page_column"))
                {
                    // 表级选项保留文案原文，页级纯空白表示继承原表设置。
                    var detail = value == DBNull.Value ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
                    row.Add(names[index] + "Sha256", query.Table == "config_page_column"
                        ? PageFieldValueDigest(detail) : ButtonSettingDigest(detail));
                    row.Add("relationControlDetailSha256", RelationControlDigest(detail));
                    continue;
                }
                if (query.Table == "config_column" && field == "visible_condition")
                {
                    row.Add(names[index] + "Sha256", ColumnVisibilityDigest(value == DBNull.Value ? null : Convert.ToString(value, CultureInfo.InvariantCulture)));
                    continue;
                }
                if (query.Table == "config_page_column" && field is ("init_value" or "query_default_value" or "default_value"))
                {
                    var valueText = value == DBNull.Value ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
                    // 原详情文本默认值保留空格，初始值和筛选默认值才按 Java 空白规则折叠。
                    row.Add(names[index] + "Sha256", field == "default_value" ? ButtonSettingDigest(valueText) : PageFieldValueDigest(valueText));
                    continue;
                }
                if (query.Table == "config_page" && field == "detail_layout")
                {
                    row.Add("detailLayoutSha256", DetailLayoutDigest(value == DBNull.Value ? null : Convert.ToString(value, CultureInfo.InvariantCulture)));
                    continue;
                }
                row.Add(names[index], value == DBNull.Value ? null :
                    field is "type" or "sum_kind" or "cols" or "detail_page_buttons_position" or "page_size" or "mobile_list_page_style_type" || field.StartsWith("is_", StringComparison.Ordinal)
                    ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    : value is DateTime timestamp ? timestamp : Convert.ToString(value, CultureInfo.InvariantCulture));
            }
            results.Add(row);
        }
        return results;
    }

    /// <summary>原动作及显示条件按原始 UTF-8 内容核对，缺省和空文本都表示无内容。</summary>
    internal static bool ButtonSettingUsesDigest(string field) => field is "sql" or "visible_rule_json";

    internal static string? ButtonSettingDigest(string? value) => string.IsNullOrEmpty(value) ? null :
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>详情字段条件只采集摘要，兼容未配置和 JSON 外围空白。</summary>
    internal static string? ColumnVisibilityDigest(string? value) => ButtonSettingDigest(value?.Trim());

    /// <summary>仅保存原布局的结构摘要，空布局与默认布局等价，分组仍按原顺序序列化。</summary>
    internal static string? DetailLayoutDigest(string? value)
    {
        // 摘要不使用带缩进的输出设置，跨系统复核无需依赖本机换行。
        try { return ButtonSettingDigest(JsonSerializer.Serialize(DetailLayoutConfiguration.Parse(value))); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>关系控件只采集选项定义摘要。对象属性顺序不影响审核，数组顺序和值保留。</summary>
    internal static string? RelationControlDigest(string? value) => RelationControlDigest(value, null);

    /// <summary>仅在已审核平台字段上允许省略指定的补充归属，余下配置仍逐项校验。</summary>
    internal static string? RelationControlDigest(string? value, string? approvedParentOwnerId)
    {
        if (JavaWhitespace.IsBlank(value)) return null;
        try
        {
            using var document = JsonDocument.Parse(value!);
            var root = document.RootElement;
            var omitParent = approvedParentOwnerId is not null && root.ValueKind == JsonValueKind.Object &&
                FixedListParentOwner.Read(root) == approvedParentOwnerId &&
                root.EnumerateObject().Count(p => p.NameEquals(FixedListParentOwner.PropertyName)) == 1;
            var buffer = new ArrayBufferWriter<byte>();
            using var writer = new Utf8JsonWriter(buffer);
            WriteRelationSetting(writer, root, omitParent);
            writer.Flush();
            return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
        }
        catch (JsonException)
        {
            // 历史文本保留原字节摘要，变化不能被当成相同的空配置。
            return ButtonSettingDigest(value);
        }
    }

    private static void WriteRelationSetting(Utf8JsonWriter writer, JsonElement value, bool omitParent = false)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
            {
                if (omitParent && property.NameEquals(FixedListParentOwner.PropertyName)) continue;
                writer.WritePropertyName(property.Name);
                WriteRelationSetting(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) WriteRelationSetting(writer, item);
            writer.WriteEndArray();
        }
        else
            value.WriteTo(writer);
    }

    /// <summary>初始值及筛选默认值按原空白规则核对，快照保留摘要及原字段身份。</summary>
    internal static string? PageFieldValueDigest(string? value) => JavaWhitespace.IsBlank(value) ? null : ButtonSettingDigest(value);

    private static string CamelCase(string name)
    {
        var parts = name.Split('_');
        return parts[0] + string.Concat(parts.Skip(1).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
    }
}
