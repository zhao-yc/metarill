using System.Globalization;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;

namespace Metarill.Data.Schema;

/// <summary>固定旧 YZP 接管结构。离线预检和现场执行使用同一组表、字段及兼容规则。</summary>
public static partial class YzpCutoverSchema
{
    internal const string MenuTable = "config_menu";
    internal const string AccountTable = "yz_manager";
    internal const string RoleTable = "yz_role";
    internal const string RolePermissionTable = "yz_role_permission";
    internal const string WebSessionTable = "sys_session";
    private static readonly string[] FoundationTables = [MenuTable, WebSessionTable, "sys_agent_grant", "sys_agent_task"];
    private static readonly string[] AuditNameColumns =
        ["insert_manager_real_name", "update_manager_real_name", "insert_user_name", "update_user_name"];
    private static readonly (string Table, string Column) LegacyFileDisplayName = ("yz_file_library", "name");
    // V8 的短配置列和账号锁定 IP 按随包模型扩宽，列名与实际用途绑定。
    private static readonly HashSet<(string Table, string Column)> ConfigurationVarcharColumns =
    [
        ("config_button", "confirm_msg"), ("config_column", "align"), ("config_column", "column_full_name"),
        ("config_column", "column_length"), ("config_column", "column_type"), ("config_column", "match_type"),
        ("config_page", "export_method"), ("config_page_column", "description"), ("config_page_column", "developer_remarks"),
        ("config_page_column", "hint"), ("config_page_column", "match_type"),
        ("yz_manager", "lock_ip"),
    ];
    // 旧 V8 建表中的条件、脚本和角色授权文档按当前发布模型核对文本容量。
    private static readonly HashSet<(string Table, string Column)> ConfigurationTextColumns =
    [
        ("config_button", "sql"), ("config_button", "visible_rule_json"), ("config_page", "where_sql"),
        ("config_table", "after_import_sql"), ("config_table", "after_save_sql"),
        ("config_table", "before_delete_sql"), ("config_table", "document_ready"),
        ("config_table", "group_by"), ("config_table", "oracle_sql"), ("config_table", "order_by"),
        ("config_table", "sql"), ("config_table", "sql_grid"), ("config_table", "sql_more"), ("config_table", "where_sql"),
        ("yz_role_permission", "permission_values"),
    ];
    internal const string LoginAuditTable = "yz_manager_log";
    private static IReadOnlyList<string> LoginAuditColumns { get; } = Array.AsReadOnly<string>(
        ["name", "detail", "ip", "yz_manager_id", "yz_manager_name", "action_type", "execute_result",
            "delete_no", "insert_time", "update_time"]);
    private static readonly (string Table, IReadOnlyList<string> Columns)[] CompatibilityColumns =
    [
        ("yz_file_library", ["name", "content_type", "size", "storage_key", "owner_id", "sha256", "upload_expires_at", "insert_user_name", "update_user_name"]),
        ("yz_file_library_folder", ["parent_folder_id", "owner_id", "insert_user_name", "update_user_name"]),
        ("yz_file_ref", ["page_id", "record_id", "field_name", "insert_user_name", "update_user_name"]),
        (LoginAuditTable, LoginAuditColumns),
    ];
    private static readonly (string Table, string[] Columns)[] CutoverColumns =
    [
        ("config_table", ["yz_admin_type_id", "scope_kind"]),
        ("config_page", ["yz_admin_type_id", "config_table_id", "parent_config_table_id", "parent_config_page_id", "yz_project_id"]),
        ("config_child", ["sort_no", "child_config_page_id"]),
        ("config_button", ["type", "config_custom_page_id"]),
        ("config_custom_page", ["yz_admin_type_id", "is_query", "config_first_menu_id"]),
        ("yz_role_permission", ["config_menu_id", "config_page_id", "config_button_id", "yz_project_id"]),
        ("yz_role", ["yz_project_id"]),
        ("config_column", ["logical_type", "precision", "scale", "is_empty_string_default", "config_table_id", "yz_project_id",
            "link_config_table_id", "link_config_page_id", "is_copy", "control_width"]),
        ("config_page_column", ["yz_project_id", "config_column_id", "config_page_id", "link_config_table_id",
            "link_config_page_id", "combine_super_column_id"]),
        ("config_index", ["is_unique", "config_table_id", "yz_project_id"]),
        ("config_index_column", ["config_index_id", "config_column_id", "yz_project_id"]),
        ("yz_admin_type", ["yz_project_id", "insert_user_name", "update_user_name"]),
        ("yz_manager", ["yz_project_id", "appearance_theme_key", "ding_userid", "ding_unionid"]),
        ("yz_manager_devices", ["yz_manager_id"]),
        ("yz_manager_devices_project", ["yz_manager_id", "yz_manager_devices_id", "yz_project_id"]),
        ("yz_project", ["yz_yzp_version_id"]),
    ];

    public static IReadOnlyList<string> TableNames { get; } = Array.AsReadOnly<string>(
        ["config_first_menu", "config_second_menu", .. CutoverColumns.Select(item => item.Table),
            .. FoundationTables, .. CompatibilityColumns.Select(item => item.Table)]);

    public sealed record Change(string Kind, string Table, string? Column, string? From, string? To);
    public sealed record Inspection(string Database, string SnapshotFingerprint, string PlatformSchemaFingerprint, IReadOnlyList<Change> Changes);
    internal sealed record Plan(DatabaseSchema Desired, string PlatformSchemaFingerprint, IReadOnlyList<SchemaChange> Sql, IReadOnlyList<Change> Changes);

    /// <summary>离线快照仅提供差异对象清单，现有物理列的可执行 SQL 在目标连接上生成。</summary>
    public static Inspection Inspect(SchemaInspectionSnapshot snapshot, MetadataCatalog published)
    {
        if (snapshot.Provider != "mysql" || snapshot.Schema is null || snapshot.Schema.Tables is null ||
            snapshot.Fingerprint != MySqlSchemaPlanner.Fingerprint(snapshot.Schema))
            throw new InvalidOperationException("需要带有效摘要的 MySQL 物理快照。");
        var plan = Build(snapshot.Schema, published);
        return new(snapshot.Schema.Database, snapshot.Fingerprint, plan.PlatformSchemaFingerprint, plan.Changes);
    }

    /// <summary>结构计划和模板切换共用基础表的发布模型。只允许规划建表，已有表的差异需显式处理。</summary>
    internal static IReadOnlyList<SchemaChange> CompareFoundation(DatabaseSchema current, TableSchema expected, TableSchema? actual)
    {
        var table = expected.Name;
        if (actual is not null && actual.Name != table)
            throw new InvalidOperationException($"物理表 {actual.Name} 与目标表 {table} 存在大小写冲突。");
        if (actual?.Columns.Any(column => !column.Nullable && !column.Generated && column.DefaultSql is null &&
            !expected.Columns.Any(known => known.Name.Equals(column.Name, StringComparison.OrdinalIgnoreCase))) == true)
            throw new InvalidOperationException($"已有基础表 {table} 含发布模型之外的必填列，需先核对该表的结构。");
        var difference = MySqlSchemaPlanner.Compare(current, new DatabaseSchema(current.Database, [expected]));
        if (difference.Count != 0 && (actual is not null || difference.Count != 1 || difference[0].Kind != "createTable"))
            throw new InvalidOperationException($"已有基础表 {table} 与发布模型有差异，需先核对该表的结构。");
        return difference;
    }

    /// <summary>保留旧表的历史字段与索引，仅要求当前接管字段使用支持的类型。</summary>
    private static TableSchema CompatibilityTarget(TableSchema model, TableSchema? existing,
        IReadOnlyList<string> columns, string description)
    {
        if (existing is null) return model;
        var table = model.Name;
        if (existing.Name != table)
            throw new InvalidOperationException($"物理表 {existing.Name} 与{description}表 {table} 存在大小写冲突。");
        if (table == LoginAuditTable)
        {
            if (RequiredColumn(existing, "id") is not { StoreType: "bigint", PrimaryKey: true, Nullable: false, Generated: false } ||
                existing.Columns.Count(column => column.PrimaryKey) != 1)
                throw new InvalidOperationException($"旧登录审计表 {table} 需要保留唯一的 BIGINT 主键 id。");
            RequireCompatibleLoginAuditWrites(existing);
        }

        // 缺少的历史字段先允许为空，可安全扩宽的旧列在统一步骤处理。
        return new TableSchema(table, columns.Select(column =>
        {
            var expected = RequiredColumn(model, column);
            var stored = existing.Columns.SingleOrDefault(candidate => candidate.Name == column);
            if (stored is null) return expected with { Nullable = true };
            var expandableText = (AuditNameColumns.Contains(column) || (table, column) == LegacyFileDisplayName) &&
                TryVarcharLength(stored.StoreType, out _) && TryVarcharLength(expected.StoreType, out _);
            var expandableTime = IsCutoverDateTime(table, column) &&
                DatetimePrecision(stored.StoreType) >= 0 && DatetimePrecision(expected.StoreType) >= 0;
            if (stored.Generated || stored.PrimaryKey || stored.StoreType != expected.StoreType && !expandableText && !expandableTime)
                throw new InvalidOperationException($"{description}字段 {table}.{column} 与发布模型有差异，需先核对。");
            return stored;
        }).ToArray());
    }

    /// <summary>登录失败记录必须能写入未知账号及活动日志。兼容的历史列和索引继续保留。</summary>
    internal static void VerifyLoginAuditReady(TableSchema published, TableSchema actual)
    {
        var target = CompatibilityTarget(published, actual, LoginAuditColumns, "登录审计");
        foreach (var field in target.Columns)
        {
            var stored = RequiredColumn(actual, field.Name);
            if (IsCutoverDateTime(actual.Name, stored.Name) && ExpandLegacyDateTime(actual, RequiredColumn(published, stored.Name)) is not null)
                throw new InvalidOperationException($"登录审计字段 {actual.Name}.{stored.Name} 的精度需先完成结构接管。");
        }
    }

    /// <summary>切换前确认旧账号字段能保存 C# 密码摘要、锁定 IP 及微秒级登录状态。</summary>
    internal static void VerifyAccountReady(TableSchema published, TableSchema actual)
    {
        VerifySecurityRecordShape(published, actual);
        foreach (var name in new[] { "password", "lock_ip" })
        {
            if (ExpandVarchar(actual, RequiredColumn(published, name), required: true) is not null)
                throw new InvalidOperationException($"旧账号字段 {actual.Name}.{name} 的容量需先完成结构接管。");
        }
    }

    /// <summary>旧角色与授权沿原后台和项目归属读取，每笔授权只写入一个资源字段。</summary>
    internal static void VerifyRoleStorageReady(TableSchema published, TableSchema actual)
    {
        VerifySecurityRecordShape(published, actual);
        if (RequiredColumn(actual, "delete_no") is not { Nullable: true, DefaultSql: null })
            throw new InvalidOperationException($"旧角色或授权字段 {actual.Name}.delete_no 需要允许空值且默认空值。");

        var grants = actual.Name == RolePermissionTable;
        foreach (var name in new[] { "yz_project_id", grants ? "yz_role_id" : "yz_admin_type_id" })
        {
            if (RequiredColumn(actual, name) is not { StoreType: "bigint", PrimaryKey: false, Generated: false })
                throw new InvalidOperationException($"旧角色或授权字段 {actual.Name}.{name} 需要使用可写 BIGINT。");
        }
        if (!grants) return;

        foreach (var name in new[] { "config_menu_id", "config_page_id", "config_button_id" })
        {
            if (RequiredColumn(actual, name) is not { StoreType: "bigint", PrimaryKey: false, Generated: false, Nullable: true, DefaultSql: null })
                throw new InvalidOperationException($"旧授权资源字段 {actual.Name}.{name} 需要使用可写 BIGINT，且允许空值并默认空值。");
        }
        if (ExpandConfigurationText(actual, RequiredColumn(published, "permission_values")) is not null)
            throw new InvalidOperationException($"旧授权字段 {actual.Name}.permission_values 的容量需先完成结构接管。");
    }

    /// <summary>安全记录以实体 BIGINT 标识持久化，已有审计和登录时间须满足发布精度。</summary>
    private static void VerifySecurityRecordShape(TableSchema published, TableSchema actual)
    {
        if (RequiredColumn(actual, "id") is not { StoreType: "bigint", PrimaryKey: true, Nullable: false, Generated: false } ||
            actual.Columns.Count(column => column.PrimaryKey) != 1)
            throw new InvalidOperationException($"旧表 {actual.Name}.id 需要保留单列 BIGINT 主键。");
        foreach (var field in published.Columns.Where(column => IsCutoverDateTime(actual.Name, column.Name)))
        {
            var stored = RequiredColumn(actual, field.Name);
            if (stored.PrimaryKey || stored.Generated || ExpandLegacyDateTime(actual, field) is not null)
                throw new InvalidOperationException($"旧字段 {actual.Name}.{field.Name} 的时间定义需先完成结构接管。");
        }
    }

    /// <summary>结构预览及模板切换均拒绝会阻断失败审计插入或隐藏新日志的现场约束。</summary>
    private static void RequireCompatibleLoginAuditWrites(TableSchema actual)
    {
        if (actual.Columns.SingleOrDefault(column => column.Name == "yz_manager_id") is { Nullable: false })
            throw new InvalidOperationException($"登录审计字段 {actual.Name}.yz_manager_id 需要允许未知账号为空。");
        if (actual.Columns.SingleOrDefault(column => column.Name == "delete_no") is { } deleted &&
            deleted is not { Nullable: true, DefaultSql: null })
            throw new InvalidOperationException($"登录审计字段 {actual.Name}.delete_no 需要允许空值且默认空值。");
        var requiredOutsideInsert = actual.Columns.FirstOrDefault(column =>
            column.Name != "id" && !column.Nullable && !column.Generated && column.DefaultSql is null &&
            !LoginAuditColumns.Contains(column.Name));
        if (requiredOutsideInsert is not null)
            throw new InvalidOperationException($"旧登录审计表 {actual.Name} 的历史字段 {requiredOutsideInsert.Name} 缺少写入所需默认值。");
    }

    /// <summary>已存在的基础表只能核验。旧表仅新增或改型已明确列出的字段。</summary>
    internal static Plan Build(DatabaseSchema current, MetadataCatalog published)
    {
        var platform = MySqlSchemaPlanner.Compile(published, current.Database);
        var actualTables = current.Tables.ToDictionary(table => table.Name, StringComparer.OrdinalIgnoreCase);
        var models = platform.Tables.ToDictionary(table => table.Name, StringComparer.Ordinal);
        TableSchema Required(string table) => actualTables.TryGetValue(table, out var actual) && actual.Name == table
            ? actual : throw new InvalidOperationException($"物理快照缺少精确的旧库表 {table}。");

        _ = Required("config_first_menu");
        _ = RequiredColumn(Required("config_second_menu"), "config_first_menu_id");
        _ = RequiredColumn(Required("config_page"), "config_first_menu_id");
        _ = RequiredColumn(Required("yz_role_permission"), "config_second_menu_id");

        var desired = new List<TableSchema>();
        var statements = new List<SchemaChange>();
        var changes = new List<Change>();
        foreach (var table in FoundationTables)
        {
            var expected = models[table];
            var difference = CompareFoundation(current, expected, actualTables.GetValueOrDefault(table));
            if (difference.Count != 0) changes.Add(new("createTable", table, null, null, null));
            desired.Add(expected);
            statements.AddRange(difference);
        }
        foreach (var (table, columns) in CompatibilityColumns)
        {
            var model = models[table];
            var description = table == LoginAuditTable ? "登录审计" : "文件库";
            var existing = actualTables.GetValueOrDefault(table);
            var target = CompatibilityTarget(model, existing, columns, description);
            foreach (var change in Compare(target))
            {
                if (change.Kind != (existing is null ? "createTable" : "addColumn"))
                    throw new InvalidOperationException($"{description}表 {table} 需要单独核对已有结构。");
                changes.Add(new(change.Kind, table, change.Column, null,
                    change.Column is null ? null : RequiredColumn(target, change.Column).StoreType));
                statements.Add(change);
            }
            desired.Add(target);
        }
        foreach (var (table, columns) in CutoverColumns)
        {
            var existing = Required(table);
            var selected = columns.Select(column =>
            {
                var configured = RequiredColumn(models[table], column);
                // 旧审计列统一在后面的扩宽步骤核对，新增列仍使用发布模型。
                if (AuditNameColumns.Contains(column) && existing.Columns.SingleOrDefault(field => field.Name == column) is { } audit)
                    return audit;
                if (column == "logical_type")
                {
                    // 旧字段尚未分类时保留 NULL，避免加列时把历史数字、关系及时间字段统一赋成 string。
                    var stored = existing.Columns.SingleOrDefault(field => field.Name == column);
                    if (stored is null) return configured with { Nullable = true, DefaultSql = null };
                    if (stored.StoreType != configured.StoreType || stored.Generated || stored.PrimaryKey)
                        throw new InvalidOperationException("字段逻辑类型列与发布模型不兼容，需先核对实际列定义。");
                    return stored;
                }
                if (FindReference(table, column) is { } reference)
                {
                    var stored = reference == DirectoryReference
                        ? existing.Columns.SingleOrDefault(field => field.Name == column)
                        : RequiredColumn(existing, column);
                    if (stored is not null && (reference.ConvertsToText ? stored.StoreType == "int" : TryVarcharLength(stored.StoreType, out _)))
                    {
                        var converted = ConvertReferenceColumn(current, existing, stored, configured, reference);
                        statements.Add(converted.Change);
                        changes.Add(new(reference.ConversionKind, table, column, stored.StoreType, converted.Column.StoreType));
                        return converted.Column;
                    }
                    // 改型失败续跑时，已完成的列保留核验后的默认值和原注释。
                    if (stored is { Generated: false, PrimaryKey: false } &&
                        stored.StoreType == reference.TargetType && configured.StoreType == reference.TargetType &&
                        stored.Nullable == configured.Nullable &&
                        (reference.ConvertsToText || stored.DefaultSql is null || reference.AcceptsValue(stored.DefaultSql)))
                        return stored;
                    if (reference.TargetType == "int")
                        throw new InvalidOperationException($"旧列 {reference.Description} 既不是可接管的文本列，也不是发布模型的可空有符号 INT。");
                }
                // 旧自定义页已可能有查询开关。保留既有默认值及可空性，只核对该列能承载原开关。
                if (column != "is_query" || existing.Columns.SingleOrDefault(field => field.Name == column) is not { } query)
                    return configured;
                if (query.StoreType != configured.StoreType || query.Generated || query.PrimaryKey)
                    throw new InvalidOperationException("旧自定义页查询开关需要先核对实际列定义。");
                return query;
            }).ToArray();
            // 文本列继承表字符集，改型前按同表的全部目标列重新核对受影响的索引键长。
            if (table == "config_column")
                VerifyColumnOptionIndexLengths(existing, selected, statements);
            var target = new TableSchema(table, selected);
            var difference = Compare(target with
            {
                Columns = selected.Where(column => !statements.Any(change => IsReferenceConversion(change) &&
                    change.Table == table && change.Column == column.Name)).ToArray()
            });
            foreach (var change in difference)
            {
                if (change.Kind != "addColumn" || change.Column is null)
                    throw new InvalidOperationException($"现有字段 {table}.{change.Column} 与发布模型有差异，需单独核对。");
                changes.Add(new("addColumn", table, change.Column, null, selected.Single(column => column.Name == change.Column).StoreType));
            }
            desired.Add(target);
            statements.AddRange(difference);
        }

        var manager = Required(AccountTable);
        var password = RequiredColumn(manager, "password");
        var widenedPassword = ExpandVarchar(manager, RequiredColumn(models[manager.Name], password.Name), required: true);
        var desiredPassword = widenedPassword ?? password;
        var managerPlan = desired.FindIndex(table => table.Name == manager.Name);
        desired[managerPlan] = desired[managerPlan] with { Columns = [.. desired[managerPlan].Columns, desiredPassword] };

        // 审计、文件显示名与配置写入使用发布模型的容量，按同表核对受管旧列的扩宽。
        for (var i = 0; i < desired.Count; i++)
        {
            var target = desired[i];
            if (FoundationTables.Contains(target.Name) || !actualTables.TryGetValue(target.Name, out var existing)) continue;
            var model = models[target.Name];
            var optionalVarchars = model.Columns.Where(column => AuditNameColumns.Contains(column.Name) ||
                    (target.Name, column.Name) == LegacyFileDisplayName)
                .Select(column => ExpandVarchar(existing, column, required: false)).OfType<ColumnSchema>();
            var configurationOptions = model.Columns.Where(column => ConfigurationVarcharColumns.Contains((target.Name, column.Name)))
                .Select(column => ExpandVarchar(existing, column, required: true)).OfType<ColumnSchema>();
            var configurationText = model.Columns.Where(column => ConfigurationTextColumns.Contains((target.Name, column.Name)))
                .Select(column => ExpandConfigurationText(existing, column)).OfType<ColumnSchema>();
            var legacyTimes = model.Columns.Where(column => IsCutoverDateTime(target.Name, column.Name))
                .Select(column => ExpandLegacyDateTime(existing, column)).OfType<ColumnSchema>();
            List<ColumnSchema> widths = [.. optionalVarchars, .. configurationOptions, .. configurationText, .. legacyTimes];
            if (existing.Name == manager.Name && widenedPassword is not null) widths.Add(widenedPassword);
            if (widths.Count == 0) continue;
            AddColumnWidenings(existing, target, widths);
            desired[i] = target with
            {
                Columns = [.. target.Columns.Where(column => !widths.Any(widened => widened.Name == column.Name)), .. widths]
            };
        }
        return new(new(current.Database, desired.ToArray()), MySqlSchemaPlanner.Fingerprint(platform), statements.OrderBy(change => IsReferenceConversion(change) ? 0 : 1).ToArray(),
            changes.OrderBy(change => IsConversion(change.Kind) ? 0 : 1).ToArray());

        IReadOnlyList<SchemaChange> Compare(TableSchema expected) =>
            MySqlSchemaPlanner.Compare(current, new DatabaseSchema(current.Database, [expected]));

        void AddColumnWidenings(TableSchema existing, TableSchema desiredColumns, IReadOnlyList<ColumnSchema> widths)
        {
            // 引用和配置改型排在扩宽之前。索引预检以完成这些改型后的类型和字符集为基础。
            var convertedNames = statements.Where(change => change.Table == existing.Name && IsReferenceConversion(change))
                .Select(change => change.Column!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var staged = existing with
            {
                Columns = existing.Columns.Select(column => convertedNames.Contains(column.Name)
                    ? RequiredColumn(desiredColumns, column.Name) : column).ToArray(),
            };
            var target = new TableSchema(existing.Name, widths);
            var edits = MySqlSchemaPlanner.Compare(current with { Tables = [staged] }, new DatabaseSchema(current.Database, [target]));
            if (edits.Count != widths.Count || edits.Any(edit => edit.Kind != "widenColumn" || edit.Column is null))
                throw new InvalidOperationException($"旧表 {existing.Name} 未生成预期的安全扩宽计划。");
            foreach (var edit in edits)
            {
                var original = RequiredColumn(existing, edit.Column!);
                var widened = RequiredColumn(target, edit.Column!);
                // 现场 DDL 只替换 SHOW CREATE 中的类型，保留原列定义的其余选项。
                var statement = edit;
                if (existing.SnapshotDefinition is { } definition)
                {
                    var suffix = ReadColumnDefinitionOptions(definition, original.Name, original.StoreType, current.NoBackslashEscapes);
                    suffix = AuditTimeColumnOptions(original, widened.StoreType, suffix);
                    if (IsVarcharToText(original, widened)) suffix = TextColumnOptions(suffix);
                    statement = edit with { Sql = $"ALTER TABLE {MySqlSchemaPlanner.Quote(existing.Name)} MODIFY COLUMN " +
                        $"{MySqlSchemaPlanner.Quote(original.Name)} {widened.StoreType}{suffix}" };
                }
                statements.Add(statement);
                changes.Add(new("widenColumn", existing.Name, original.Name, original.StoreType, widened.StoreType));
            }
        }
    }

    /// <summary>按实际旧列保留原可空性和默认值，已达到发布容量的 VARCHAR 无需改动。</summary>
    private static ColumnSchema? ExpandVarchar(TableSchema existing, ColumnSchema published, bool required)
    {
        var stored = required ? RequiredColumn(existing, published.Name)
            : existing.Columns.SingleOrDefault(column => column.Name == published.Name);
        if (stored is null) return null;
        if (stored.Generated || stored.PrimaryKey || !TryVarcharLength(stored.StoreType, out var oldLength) ||
            !TryVarcharLength(published.StoreType, out var targetLength))
            throw new InvalidOperationException($"旧字符列 {existing.Name}.{stored.Name} 不是可安全扩宽的 VARCHAR。");
        return oldLength < targetLength ? stored with { StoreType = published.StoreType } : null;
    }

    /// <summary>按 MySQL 文本字节容量扩宽旧配置及角色授权文档，保留旧列的物理属性。</summary>
    private static ColumnSchema? ExpandConfigurationText(TableSchema existing, ColumnSchema published)
    {
        var stored = RequiredColumn(existing, published.Name);
        if (stored.Generated || stored.PrimaryKey || StringColumnShape.TextCapacity(published.StoreType) is not long targetBytes)
            throw new InvalidOperationException($"旧配置列 {existing.Name}.{stored.Name} 不是可安全扩宽的 TEXT 类型。");
        if (StringColumnShape.TextCapacity(stored.StoreType) is long oldBytes)
            return oldBytes < targetBytes ? stored with { StoreType = published.StoreType } : null;
        // 较早发布的按钮配置使用短 VARCHAR，容量、原默认及索引由规划器从实际结构核对。
        if (existing.Name == "config_button" && TryVarcharLength(stored.StoreType, out _))
            return stored with { StoreType = published.StoreType };
        throw new InvalidOperationException($"旧配置列 {existing.Name}.{stored.Name} 不是可安全扩宽的 TEXT 类型。");
    }

    private static ColumnSchema RequiredColumn(TableSchema table, string column) =>
        table.Columns.SingleOrDefault(candidate => candidate.Name == column)
        ?? throw new InvalidOperationException($"结构快照缺少字段 {table.Name}.{column}。");

    private static bool TryVarcharLength(string value, out int length)
    {
        length = 0;
        return value.StartsWith("varchar(", StringComparison.Ordinal) && value.EndsWith(')') &&
            int.TryParse(value.AsSpan(8, value.Length - 9), NumberStyles.None, CultureInfo.InvariantCulture, out length) && length > 0;
    }

    /// <summary>对照 SHOW CREATE 核验原表。核对已确认扩宽的列定义，保留原索引、约束及表选项。</summary>
    internal static void VerifyExistingTables(DatabaseSchema before, DatabaseSchema after, IReadOnlyList<SchemaChange> changes)
    {
        foreach (var old in before.Tables)
        {
            var actual = after.Tables.SingleOrDefault(table => table.Name == old.Name)
                ?? throw new InvalidOperationException($"结构核验缺少原表 {old.Name}。");
            var additions = changes.Where(change => change.Table == old.Name && change.Kind == "addColumn")
                .Select(change => change.Column!).ToHashSet(StringComparer.Ordinal);
            var widenings = changes.Where(change => change.Table == old.Name && change.Kind == "widenColumn");
            var convertedColumns = changes.Where(change => change.Table == old.Name && IsReferenceConversion(change))
                .Select(change => change.Column!);
            var oldDefinition = old.SnapshotDefinition ?? throw new InvalidOperationException("旧表缺少 CREATE 定义。");
            var newDefinition = actual.SnapshotDefinition ?? throw new InvalidOperationException("结构核验缺少 CREATE 定义。");
            var ignoredOld = new HashSet<string>(StringComparer.Ordinal);
            foreach (var widened in widenings)
            {
                var name = widened.Column!;
                var originalColumn = RequiredColumn(old, name);
                var newColumn = RequiredColumn(actual, name);
                var oldSuffix = ReadColumnDefinitionOptions(oldDefinition, name, originalColumn.StoreType, before.NoBackslashEscapes);
                var newSuffix = ReadColumnDefinitionOptions(newDefinition, name, newColumn.StoreType, after.NoBackslashEscapes);
                if (IsVarcharToText(originalColumn, newColumn))
                {
                    oldSuffix = TextColumnOptions(oldSuffix);
                    newSuffix = TextColumnOptions(newSuffix);
                }
                if (AuditTimeColumnOptions(originalColumn, newColumn.StoreType, oldSuffix) !=
                    AuditTimeColumnOptions(newColumn, newColumn.StoreType, newSuffix))
                    throw new InvalidOperationException($"扩宽后字段 {old.Name}.{name} 的原物理属性发生变化。");
                ignoredOld.Add(name);
                additions.Add(name);
            }
            foreach (var converted in convertedColumns)
            {
                ignoredOld.Add(converted);
                additions.Add(converted);
            }
            var sameDefinition = additions.Count == 0 ? oldDefinition == newDefinition :
                MySqlTableDefinition.WithoutColumns(oldDefinition, ignoredOld, before.NoBackslashEscapes) ==
                MySqlTableDefinition.WithoutColumns(newDefinition, additions, after.NoBackslashEscapes);
            if (!sameDefinition)
                throw new InvalidOperationException($"核验发现 {old.Name} 在审核范围外的结构变化。");
        }
    }

    private static string ReadColumnDefinitionOptions(string definition, string column, string type, bool noBackslashEscapes)
    {
        var raw = MySqlTableDefinition.ColumnDefinition(definition, column, noBackslashEscapes ? "NO_BACKSLASH_ESCAPES" : null);
        if (raw is null || !raw.StartsWith(type, StringComparison.OrdinalIgnoreCase) ||
            raw.Length > type.Length && !char.IsWhiteSpace(raw[type.Length]))
            throw new InvalidOperationException($"无法核验字段 {column} 在 CREATE 定义中的原类型。");
        return raw[type.Length..];
    }

    private static bool IsVarcharToText(ColumnSchema original, ColumnSchema target) =>
        TryVarcharLength(original.StoreType, out _) && StringColumnShape.TextCapacity(target.StoreType).HasValue;

    /// <summary>把短列显式 DEFAULT NULL 归一为 TEXT 的隐式 NULL，只变更列定义开头的选项。</summary>
    private static string TextColumnOptions(string options) => NullableTextPrefix().Replace(options, "${charset}");

    [GeneratedRegex(@"\A(?<charset>(?:\s+CHARACTER\s+SET\s+\w+)?(?:\s+COLLATE\s+\w+)?)(?:\s+NULL)?(?:\s+DEFAULT\s+NULL)?(?=\s|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NullableTextPrefix();
}
