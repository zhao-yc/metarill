using System.Runtime.CompilerServices;
using System.Text.Json;
using Metarill.Cli;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed class YzpCutoverSchemaTests
{
    private const string LegacyDatabase = "legacy_yzp_preview";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string SourceRoot = Repository();
    private static readonly Lazy<TableSchema[]> PublishedFileTables = new(() =>
        MySqlSchemaPlanner.Compile(PlatformModel(), LegacyDatabase).Tables.Where(table => table.Name.StartsWith("yz_file_", StringComparison.Ordinal)).ToArray());

    private static readonly Lazy<TableSchema> PublishedLoginAuditTable = new(() =>
        MySqlSchemaPlanner.Compile(PlatformModel(), LegacyDatabase).Tables.Single(table => table.Name == "yz_manager_log"));

    /// <summary>随包的切换前检和源码结构接管生成同一实体、字段及索引指纹。</summary>
    [Fact]
    public void Template_switch_uses_the_same_physical_model_as_structure_upgrade()
    {
        var published = MySqlSchemaPlanner.Compile(YzpCutoverMySqlTarget.PublishedPhysicalModel(), LegacyDatabase);
        var source = MySqlSchemaPlanner.Compile(PlatformModel(), LegacyDatabase);
        Assert.Equal(MySqlSchemaPlanner.Fingerprint(source), MySqlSchemaPlanner.Fingerprint(published));
    }

    /// <summary>项目版本保留原有长标识，旧文本需要在模板切换前纳入结构接管。</summary>
    [Fact]
    public void Legacy_project_template_reference_is_included_in_the_structure_plan()
    {
        const string field = "yz_yzp_version_id";
        var legacy = Legacy();
        var tables = legacy.Schema.Tables.Where(table => table.Name != "yz_project").ToArray();
        var project = RowTable("yz_project", new ColumnSchema(field, "varchar(50)", true)) with
        {
            SnapshotDefinition = "CREATE TABLE `yz_project` (`id` bigint NOT NULL, `yz_yzp_version_id` varchar(50) DEFAULT NULL, PRIMARY KEY (`id`)) ENGINE=InnoDB",
        };
        var preview = YzpCutoverSchemaCommand.Build(Snapshot([.. tables, project]), PlatformModel());
        Assert.Contains(new("convertPlatformReferenceId", "yz_project", field, "varchar(50)", "bigint"), preview.Changes);
        Assert.Contains("yz_project", YzpCutoverSchema.TableNames);
        Assert.DoesNotContain(YzpCutoverSchemaCommand.Build(legacy, PlatformModel()).Changes, change => change.Table == "yz_project");
        var missing = Snapshot([.. tables, RowTable("yz_project")]);
        Assert.Contains($"yz_project.{field}", Assert.Throws<InvalidOperationException>(
            () => YzpCutoverSchemaCommand.Build(missing, PlatformModel())).Message);
    }

    /// <summary>用实际发布模型编译差异。旧表及其额外业务字段不进入变更清单。</summary>
    [Fact]
    public void Legacy_snapshot_reports_only_the_known_foundation_gaps()
    {
        var snapshot = Legacy();
        var preview = YzpCutoverSchemaCommand.Build(snapshot, PlatformModel());
        Assert.False(preview.ReadyForApply);
        Assert.Equal(LegacyDatabase, preview.Database);
        Assert.Equal(snapshot.Fingerprint, preview.SnapshotFingerprint);
        Assert.Equal(19, preview.Changes.Count);
        Assert.Contains(new("addColumn", "config_custom_page", "config_first_menu_id", null, "bigint"), preview.Changes);
        Assert.Equal(["config_menu", "sys_session", "sys_agent_grant", "sys_agent_task"],
            preview.Changes.Where(change => change.Kind == "createTable").Select(change => change.Table));
        Assert.Equal(["config_menu_id", "config_page_id", "config_button_id"],
            preview.Changes.Where(change => change.Table == "yz_role_permission").Select(change => change.Column));
        Assert.All(preview.Changes.Where(change => change.Kind == "addColumn" && change.Column!.EndsWith("_id", StringComparison.Ordinal)),
            change => Assert.Equal("bigint", change.To));
        Assert.Contains(new("addColumn", "config_table", "scope_kind", null, "varchar(30)"), preview.Changes);
        Assert.Contains(new("addColumn", "config_column", "logical_type", null, "varchar(30)"), preview.Changes);
        foreach (var field in new[] { "precision", "scale", "is_empty_string_default" })
            Assert.Contains(new("addColumn", "config_column", field, null, "int"), preview.Changes);
        Assert.Contains(new("addColumn", "config_page_column", "yz_project_id", null, "bigint"), preview.Changes);
        Assert.Contains(new("addColumn", "config_index", "is_unique", null, "int"), preview.Changes);
        Assert.Contains(new("widenColumn", "yz_manager", "password", "varchar(50)", "varchar(255)"), preview.Changes);
        Assert.DoesNotContain(preview.Changes, change => change.Table is "config_first_menu" or "config_second_menu" || change.Column == "legacy_notes");
    }

    [Fact]
    public void Legacy_logical_type_accepts_the_nullable_backfill_stage_and_rejects_an_incompatible_column()
    {
        var snapshot = Legacy();
        var model = PlatformModel();
        var staged = Snapshot(snapshot.Schema.Tables.Select(table => table.Name == "config_column"
            ? table with { Columns = [.. table.Columns, new ColumnSchema("logical_type", "varchar(30)", true)] } : table).ToArray());
        Assert.DoesNotContain(YzpCutoverSchemaCommand.Build(staged, model).Changes, change => change.Column == "logical_type");
        var wrong = Snapshot(snapshot.Schema.Tables.Select(table => table.Name == "config_column"
            ? table with { Columns = [.. table.Columns, new ColumnSchema("logical_type", "int", true)] } : table).ToArray());
        Assert.Contains("逻辑类型列", Assert.Throws<InvalidOperationException>(() => YzpCutoverSchemaCommand.Build(wrong, model)).Message);
    }

    /// <summary>可重跑预检忽略已正确补齐的列，并保留现有的更宽密码列。</summary>
    [Fact]
    public void Already_prepared_structure_needs_no_changes()
    {
        var physical = PlatformModel();
        var compiled = MySqlSchemaPlanner.Compile(physical, LegacyDatabase);
        var tables = compiled.Tables.Select(table => table.Name switch
        {
            "config_page" => table with { Columns = [.. table.Columns, new("config_first_menu_id", "varchar(50)", true)] },
            "yz_role_permission" => table with { Columns = [.. table.Columns, new("config_second_menu_id", "varchar(50)", true)] },
            "yz_manager" => table with { Columns = table.Columns.Select(column => column.Name == "password" ? column with { StoreType = "varchar(400)" } : column).ToArray() },
            _ => table,
        });
        var source = Snapshot([.. tables, RowTable("config_first_menu"), RowTable("config_second_menu", new ColumnSchema("config_first_menu_id", "varchar(50)", true))]);
        Assert.Empty(YzpCutoverSchemaCommand.Build(source, physical).Changes);
    }

    /// <summary>用随包元数据核对旧文本列的扩容，缺少生成代码读取的旧列时报告具体位置。</summary>
    [Theory]
    [InlineData("config_page", "where_sql")]
    [InlineData("yz_role_permission", "permission_values")]
    public void Configuration_text_preview_uses_the_published_capacity_and_reports_missing_fields(string tableName, string columnName)
    {
        var physical = PlatformModel();
        var snapshot = Legacy();
        var narrow = Snapshot(snapshot.Schema.Tables.Select(table => table.Name == tableName
            ? table with { Columns = table.Columns.Select(column => column.Name == columnName ? column with { StoreType = "text" } : column).ToArray() }
            : table).ToArray());
        Assert.Contains(new("widenColumn", tableName, columnName, "text", "longtext"), YzpCutoverSchemaCommand.Build(narrow, physical).Changes);

        var missing = Snapshot(snapshot.Schema.Tables.Select(table => table.Name == tableName
            ? table with { Columns = table.Columns.Where(column => column.Name != columnName).ToArray() } : table).ToArray());
        Assert.Contains($"{tableName}.{columnName}", Assert.Throws<InvalidOperationException>(() => YzpCutoverSchemaCommand.Build(missing, physical)).Message);
    }

    /// <summary>配置文本和账号锁定地址按发布模型扩宽，容量足够的列直接复用。</summary>
    [Fact]
    public void Varchar_capacity_preserves_compatible_yzp_and_repairs_legacy_widths()
    {
        var fields = new Dictionary<(string Table, string Column), string>
        {
            [("config_button", "confirm_msg")] = "varchar(100)", [("config_column", "column_full_name")] = "varchar(200)",
            [("config_page_column", "hint")] = "varchar(100)", [("config_page_column", "description")] = "varchar(500)",
            [("config_page_column", "developer_remarks")] = "varchar(500)", [("yz_manager", "lock_ip")] = "varchar(50)",
        };
        var physical = PlatformModel();
        var legacy = Legacy();
        Assert.DoesNotContain(YzpCutoverSchemaCommand.Build(legacy, physical).Changes,
            change => fields.ContainsKey((change.Table, change.Column ?? "")));

        var previous = Snapshot(legacy.Schema.Tables.Select(table => table with
        {
            Columns = table.Columns.Select(column => fields.ContainsKey((table.Name, column.Name))
                ? column with { StoreType = column.Name == "lock_ip" ? "varchar(1)" : "varchar(50)" } : column).ToArray(),
        }).ToArray());
        var repairs = YzpCutoverSchemaCommand.Build(previous, physical).Changes
            .Where(change => change.Column is not null && fields.ContainsKey((change.Table, change.Column))).ToArray();
        Assert.Equal(fields.Count, repairs.Length);
        Assert.All(repairs, change => Assert.Equal(new("widenColumn", change.Table, change.Column,
            change.Column == "lock_ip" ? "varchar(1)" : "varchar(50)",
            fields[(change.Table, change.Column!)]), change));
    }

    /// <summary>拒绝绑定不一致的快照、旧库来源缺失和现有基础表差异。</summary>
    [Fact]
    public void Drift_and_conflicts_do_not_produce_an_upgrade_preview()
    {
        var physical = PlatformModel();
        var source = Legacy();
        Assert.Throws<InvalidOperationException>(() => YzpCutoverSchemaCommand.Build(source with { Fingerprint = new string('0', 64) }, physical));
        var withoutRoot = Snapshot(source.Schema.Tables.Where(table => table.Name != "config_first_menu").ToArray());
        Assert.Contains("config_first_menu", Assert.Throws<InvalidOperationException>(() => YzpCutoverSchemaCommand.Build(withoutRoot, physical)).Message);
        var existingWrong = Snapshot([.. source.Schema.Tables, RowTable("sys_session")]);
        Assert.Contains("sys_session", Assert.Throws<InvalidOperationException>(() => YzpCutoverSchemaCommand.Build(existingWrong, physical)).Message);
        var unknownColumn = Snapshot(source.Schema.Tables.Select(table => table.Name == "config_page"
            ? table with { Columns = [.. table.Columns, new("yz_admin_type_id", "varchar(50)", true)] } : table).ToArray());
        Assert.Contains("yz_admin_type_id", Assert.Throws<InvalidOperationException>(() => YzpCutoverSchemaCommand.Build(unknownColumn, physical)).Message);
    }

    /// <summary>正常命令入口只读本机快照，输出可重现的审查数据。</summary>
    [Fact]
    public void Command_emits_an_offline_review_without_executable_sql()
    {
        var file = Path.GetTempFileName();
        try
        {
            var bytes = JsonSerializer.Serialize(Legacy(), Json);
            File.WriteAllText(file, bytes);
            using var first = new StringWriter();
            using var again = new StringWriter();
            string[] args = ["cutover", "schema-preview", "--snapshot", file, "--source-root", SourceRoot];
            Assert.Equal(0, YzpCutoverSchemaCommand.Run(args, first));
            Assert.Equal(0, YzpCutoverSchemaCommand.Run(args, again));
            Assert.Equal(first.ToString(), again.ToString());
            Assert.Equal(bytes, File.ReadAllText(file));
            using var result = JsonDocument.Parse(first.ToString());
            Assert.False(result.RootElement.GetProperty("readyForApply").GetBoolean());
            Assert.All(result.RootElement.GetProperty("changes").EnumerateArray(), change => Assert.False(change.TryGetProperty("sql", out _)));
        }
        finally { File.Delete(file); }
    }

    /// <summary>采集入口在创建连接前拒绝无效实例标识或库名绑定。</summary>
    [Fact]
    public async Task Capture_rejects_invalid_server_or_database_binding_before_connecting()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """
                {"Metarill":{"Database":{"Provider":"mysql","ExpectedDatabase":"legacy_yzp_preview",
                  "ConnectionString":"Server=127.0.0.1;Port=1;Database=wrong_database;User ID=offline"}}}
                """);
            using var output = new StringWriter();
            string[] args = ["cutover", "schema-capture", "--settings", file, "--server-uuid", "not-a-uuid"];
            await Assert.ThrowsAsync<ArgumentException>(async () => await YzpCutoverSchemaCommand.RunAsync(args, output));
            args[^1] = "13a90e19-9d86-4660-bf44-a50b66a510c9";
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => YzpCutoverSchemaCommand.RunAsync(args, output));
            Assert.Contains("明确绑定非系统 MySQL 库名", error.Message);
            Assert.Empty(output.ToString());
        }
        finally { File.Delete(file); }
    }

    /// <summary>旧库缺少自定义页查询开关时补齐，否则保留旧字段属性。</summary>
    [Fact]
    public void Legacy_custom_query_column_is_added_only_when_missing()
    {
        var source = Legacy();
        var withoutQuery = Snapshot(source.Schema.Tables.Select(table => table.Name == "config_custom_page"
            ? table with { Columns = table.Columns.Where(column => column.Name != "is_query").ToArray() } : table).ToArray());
        var model = PlatformModel();
        Assert.Contains(new("addColumn", "config_custom_page", "is_query", null, "int"),
            YzpCutoverSchemaCommand.Build(withoutQuery, model).Changes);
        Assert.DoesNotContain(YzpCutoverSchemaCommand.Build(source, model).Changes, change => change.Column == "is_query");
    }

    [Fact]
    public void Existing_text_directory_reports_a_conversion_separate_from_column_additions()
    {
        var source = Legacy();
        var before = Snapshot(source.Schema.Tables.Select(table => table.Name == "config_custom_page"
            ? table with
            {
                Columns = [.. table.Columns, new("config_first_menu_id", "varchar(50)", true)],
                SnapshotDefinition = "CREATE TABLE `config_custom_page` (`id` bigint NOT NULL,`config_first_menu_id` varchar(50) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB",
            } : table).ToArray());

        var plan = YzpCutoverSchemaCommand.Build(before, PlatformModel());

        Assert.Contains(new("convertDirectoryId", "config_custom_page", "config_first_menu_id", "varchar(50)", "bigint"), plan.Changes);
        Assert.False(plan.ReadyForApply);
    }

    /// <summary>用正式发布类型识别旧子页排序号，离线结构只能提出改型。</summary>
    [Fact]
    public void Existing_child_sort_order_requires_a_separately_reviewed_int_conversion()
    {
        var source = Legacy();
        var before = Snapshot(source.Schema.Tables.Select(table => table.Name == "config_child"
            ? table with
            {
                Columns = table.Columns.Select(column => column.Name == "sort_no"
                    ? column with { StoreType = "varchar(50)" } : column).ToArray(),
                SnapshotDefinition = """
                    CREATE TABLE `config_child` (`id` bigint NOT NULL,`parent_config_page_id` bigint DEFAULT NULL,`delete_no` datetime(6) DEFAULT NULL,`sort_no` varchar(50) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB
                    """,
            } : table).ToArray());

        var plan = YzpCutoverSchemaCommand.Build(before, PlatformModel());

        Assert.Contains(new("convertChildSortOrder", "config_child", "sort_no", "varchar(50)", "int"), plan.Changes);
        Assert.False(plan.ReadyForApply);
        var missing = Snapshot(before.Schema.Tables.Where(table => table.Name != "config_child").ToArray());
        Assert.Contains("config_child", Assert.Throws<InvalidOperationException>(() => YzpCutoverSchemaCommand.Build(missing, PlatformModel())).Message);
    }

    /// <summary>按发布模型把原 V8 两个配置选项的整数列接到文本字段。</summary>
    [Fact]
    public void Existing_integer_field_options_match_the_released_text_model_after_conversion()
    {
        var source = Legacy();
        var before = Snapshot(source.Schema.Tables.Select(table => table.Name == "config_column"
            ? table with
            {
                Columns = table.Columns.Select(column => column.Name is "is_copy" or "control_width"
                    ? column with { StoreType = "int" } : column).ToArray(),
                SnapshotDefinition = """
                    CREATE TABLE `config_column` (`id` bigint NOT NULL,`is_copy` int(11) DEFAULT 0,
                    `control_width` int DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB
                    """,
            } : table).ToArray());

        var plan = YzpCutoverSchemaCommand.Build(before, PlatformModel());
        Assert.Contains(new("convertColumnOptionText", "config_column", "is_copy", "int", "varchar(50)"), plan.Changes);
        Assert.Contains(new("convertColumnOptionText", "config_column", "control_width", "int", "varchar(50)"), plan.Changes);
        Assert.False(plan.ReadyForApply);
    }

    /// <summary>从正式发布物理模型核对四个设备引用及旧快照兼容边界。</summary>
    [Fact]
    public void Existing_device_bindings_report_exact_reference_conversions()
    {
        var source = Legacy();
        var model = PlatformModel();
        var before = Snapshot(source.Schema.Tables.Select(table => table.Name switch
        {
            "yz_manager_devices" => table with
            {
                Columns = table.Columns.Select(column => column.Name == "yz_manager_id"
                    ? column with { StoreType = "varchar(50)" } : column).ToArray(),
                SnapshotDefinition = """
                    CREATE TABLE `yz_manager_devices` (`id` bigint NOT NULL,`yz_manager_id` varchar(50) DEFAULT NULL,`token` varchar(500),PRIMARY KEY (`id`)) ENGINE=InnoDB
                    """,
            },
            "yz_manager_devices_project" => table with
            {
                Columns = table.Columns.Select(column => column.Name != "id"
                    ? column with { StoreType = "varchar(50)" } : column).ToArray(),
                SnapshotDefinition = """
                    CREATE TABLE `yz_manager_devices_project` (`id` bigint NOT NULL,`yz_manager_id` varchar(50) DEFAULT NULL,`yz_manager_devices_id` varchar(50) DEFAULT NULL,`yz_project_id` varchar(50) DEFAULT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB
                    """,
            },
            _ => table,
        }).ToArray());

        var plan = YzpCutoverSchemaCommand.Build(before, model);
        Assert.False(plan.ReadyForApply);
        Assert.Equal(new YzpCutoverSchemaCommand.Change[]
        {
            new("convertDeviceReferenceId", "yz_manager_devices", "yz_manager_id", "varchar(50)", "bigint"),
            new("convertDeviceReferenceId", "yz_manager_devices_project", "yz_manager_id", "varchar(50)", "bigint"),
            new("convertDeviceReferenceId", "yz_manager_devices_project", "yz_manager_devices_id", "varchar(50)", "bigint"),
            new("convertDeviceReferenceId", "yz_manager_devices_project", "yz_project_id", "varchar(50)", "bigint"),
        }, plan.Changes.Where(change => change.Table.StartsWith("yz_manager_devices", StringComparison.Ordinal)));
        var missingDevice = Snapshot(before.Schema.Tables.Where(table => table.Name != "yz_manager_devices").ToArray());
        Assert.Contains("yz_manager_devices", Assert.Throws<InvalidOperationException>(() =>
            YzpCutoverSchemaCommand.Build(missingDevice, model)).Message);
    }

    [Fact]
    public async Task Cutover_structure_apply_rejects_an_absent_or_invalid_confirmation_before_connecting()
    {
        using var output = new StringWriter();
        string[] args = ["cutover", "schema-apply", "--settings", "unused-settings", "--server-uuid",
            "11111111-1111-1111-1111-111111111111", "--source-root", "unused-published"];
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync(args, output));
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync([.. args, "--confirm-sha", "bad"], output));
        Assert.Empty(output.ToString());
    }

    /// <summary>原按钮表从实际发布形状核对两项补齐；已存在的自定义页归属保持原样。</summary>
    [Fact]
    public void Legacy_buttons_report_the_type_conversion_and_missing_custom_page_owner()
    {
        var source = Legacy();
        var raw = RowTable("config_button", new ColumnSchema("type", "varchar(50)", true), new("confirm_msg", "varchar(100)", true),
            new("sql", "text", true), new("visible_rule_json", "text", true)) with
        {
            SnapshotDefinition = """
                CREATE TABLE `config_button` (`id` bigint NOT NULL,`type` varchar(50) DEFAULT NULL,`confirm_msg` varchar(100) DEFAULT NULL,`sql` text,`visible_rule_json` text,PRIMARY KEY (`id`)) ENGINE=InnoDB
                """,
        };
        var review = YzpCutoverSchemaCommand.Build(
            Snapshot(source.Schema.Tables.Select(table => table.Name == raw.Name ? raw : table).ToArray()), PlatformModel());
        Assert.Equal(new YzpCutoverSchemaCommand.Change[]
        {
            new("convertButtonType", "config_button", "type", "varchar(50)", "int"),
            new("addColumn", "config_button", "config_custom_page_id", null, "bigint"),
        }, review.Changes.Where(change => change.Table == raw.Name));
    }

    /// <summary>按实际发布模型检查旧索引关联的必填改型以及后台审计列补齐。</summary>
    [Fact]
    public void Legacy_platform_reference_preview_uses_the_published_column_shape()
    {
        var source = Legacy();
        var tables = source.Schema.Tables.Select(table => table.Name switch
        {
            "config_index_column" => table with
            {
                Columns = table.Columns.Select(column => column.Name == "config_index_id"
                    ? column with { StoreType = "varchar(64)" } : column).ToArray(),
                SnapshotDefinition = """
                    CREATE TABLE `config_index_column` (`id` bigint NOT NULL,`config_index_id` varchar(64) NOT NULL,
                    `config_column_id` bigint DEFAULT NULL,`yz_project_id` bigint NOT NULL,PRIMARY KEY (`id`)) ENGINE=InnoDB
                    """,
            },
            "yz_admin_type" => table with { Columns = table.Columns.Where(column => !column.Name.EndsWith("_user_name", StringComparison.Ordinal)).ToArray() },
            _ => table,
        }).ToArray();
        var review = YzpCutoverSchemaCommand.Build(Snapshot(tables), PlatformModel());
        Assert.Contains(new("convertPlatformReferenceId", "config_index_column", "config_index_id", "varchar(64)", "bigint"), review.Changes);
        Assert.Contains(new("addColumn", "yz_admin_type", "insert_user_name", null, "varchar(100)"), review.Changes);
        Assert.Contains(new("addColumn", "yz_admin_type", "update_user_name", null, "varchar(100)"), review.Changes);
    }

    /// <summary>带 A19 历史类型的旧库能走统一接管，当前 BIGINT 列无需二次迁移。</summary>
    [Fact]
    public void Legacy_a19_references_are_converted_to_the_published_bigints()
    {
        var references = new (string Table, string Column)[]
        {
            ("config_child", "child_config_page_id"),
            ("config_column", "link_config_table_id"),
            ("config_column", "link_config_page_id"),
            ("config_page_column", "link_config_table_id"),
            ("config_page_column", "link_config_page_id"),
            ("config_page_column", "combine_super_column_id"),
        };
        var source = Legacy();
        var model = PlatformModel();
        var tables = source.Schema.Tables.Select(table =>
        {
            var old = references.Where(field => field.Table == table.Name).Select(field => field.Column).ToHashSet();
            if (old.Count == 0) return table;
            var columns = table.Columns.Select(field => old.Contains(field.Name) ? field with { StoreType = "varchar(50)" } : field).ToArray();
            var declaration = string.Join(",", old.Order(StringComparer.Ordinal).Select(field => $"`{field}` varchar(50) DEFAULT NULL"));
            return table with
            {
                Columns = columns,
                SnapshotDefinition = $"CREATE TABLE `{table.Name}` (`id` bigint NOT NULL,{declaration},PRIMARY KEY (`id`)) ENGINE=InnoDB",
            };
        }).ToArray();

        var before = YzpCutoverSchemaCommand.Build(Snapshot(tables), model);
        var changes = before.Changes.Where(change => change.Kind == "convertPlatformReferenceId").ToArray();
        Assert.Equal(references.Length, changes.Length);
        foreach (var field in references)
            Assert.Contains(new YzpCutoverSchemaCommand.Change("convertPlatformReferenceId", field.Table, field.Column, "varchar(50)", "bigint"), changes);
        Assert.DoesNotContain(YzpCutoverSchemaCommand.Build(source, model).Changes, change => change.Kind == "convertPlatformReferenceId");
    }

    /// <summary>旧安全模型缺列时，使用当前发布模型补齐精确字段。</summary>
    [Fact]
    public void Legacy_security_preview_adds_project_keys_for_existing_accounts_roles_and_grants()
    {
        var source = Legacy();
        var security = new[] { "yz_role", "yz_role_permission", "yz_manager" };
        var tables = source.Schema.Tables.Select(table => !security.Contains(table.Name) ? table : table with
        {
            Columns = table.Columns.Where(column => column.Name is not ("yz_project_id" or "ding_userid" or "ding_unionid" or "appearance_theme_key")).ToArray(),
        }).ToArray();
        var review = YzpCutoverSchemaCommand.Build(Snapshot(tables), PlatformModel());
        Assert.All(security, table => Assert.Contains(new("addColumn", table, "yz_project_id", null, "bigint"), review.Changes));
        Assert.Contains(new("addColumn", "yz_manager", "appearance_theme_key", null, "varchar(16)"), review.Changes);
        Assert.Contains(new("addColumn", "yz_manager", "ding_userid", null, "varchar(50)"), review.Changes);
        Assert.Contains(new("addColumn", "yz_manager", "ding_unionid", null, "varchar(50)"), review.Changes);
    }

    /// <summary>以真正的随包结构验证账号时间窗和角色授权的目标精度，已经升级的列无需再次规划。</summary>
    [Fact]
    public void Legacy_security_datetime_preview_matches_published_precision()
    {
        var physical = PlatformModel();
        var legacy = Legacy();
        var audit = new[] { "insert_time", "update_time", "delete_no" };
        var fields = new Dictionary<string, string[]>
        {
            ["yz_manager"] = [.. audit, "edit_pwd_time", "last_login_time", "login_rise_time", "login_stop_time", "validity_time"],
            ["yz_role"] = audit,
            ["yz_role_permission"] = audit
        };
        var source = Snapshot(legacy.Schema.Tables.Select(table => fields.TryGetValue(table.Name, out var columns)
            ? table with { Columns = [.. table.Columns, .. columns.Select(column => new ColumnSchema(column,
                column == "last_login_time" ? "datetime(6)" : "datetime", true))] } : table).ToArray());
        var changes = YzpCutoverSchemaCommand.Build(source, physical).Changes
            .Where(change => change.Kind == "widenColumn" && change.Column != "password").ToArray();
        Assert.Equal(13, changes.Length);
        foreach (var (table, columns) in fields)
            foreach (var column in columns.Where(column => column != "last_login_time"))
                Assert.Contains(new YzpCutoverSchemaCommand.Change("widenColumn", table, column, "datetime", "datetime(6)"), changes);
    }

    /// <summary>老库缺登录日志表时按随包定义补建，现有主键不兼容时阻止升级。</summary>
    [Fact]
    public void Legacy_login_audit_preview_creates_missing_table_and_rejects_invalid_primary_key()
    {
        var legacy = Legacy();
        var physical = PlatformModel();
        var missing = Snapshot(legacy.Schema.Tables.Where(table => table.Name != "yz_manager_log").ToArray());
        var plan = YzpCutoverSchemaCommand.Build(missing, physical);
        Assert.Contains(new("createTable", "yz_manager_log", null, null, null), plan.Changes);

        var invalid = Snapshot(legacy.Schema.Tables.Select(table => table.Name == "yz_manager_log"
            ? table with { Columns = table.Columns.Select(column => column.Name == "id" ? column with { StoreType = "int" } : column).ToArray() }
            : table).ToArray());
        Assert.Contains("yz_manager_log", Assert.Throws<InvalidOperationException>(() => YzpCutoverSchemaCommand.Build(invalid, physical)).Message);
    }

    /// <summary>旧库没有文件表时直接按发行结构建表，有旧表时只补明确的列。</summary>
    [Fact]
    public void Legacy_file_structure_supports_both_preexisting_tables_and_new_installation()
    {
        var source = Legacy();
        var tables = source.Schema.Tables.Where(table => !table.Name.StartsWith("yz_file_", StringComparison.Ordinal)).ToArray();
        var preview = YzpCutoverSchemaCommand.Build(Snapshot(tables), PlatformModel());
        Assert.Equal(3, preview.Changes.Count(change => change.Kind == "createTable" && change.Table.StartsWith("yz_file_", StringComparison.Ordinal)));
        var old = RowTable("yz_file_ref", new ColumnSchema("source_config_page_id", "bigint", true));
        var partial = YzpCutoverSchemaCommand.Build(Snapshot([.. tables, old]), PlatformModel());
        Assert.Contains(new("addColumn", "yz_file_ref", "page_id", null, "bigint"), partial.Changes);
        Assert.DoesNotContain(partial.Changes, change => change.Column == "source_config_page_id");
    }

    private static SchemaInspectionSnapshot Legacy() => Snapshot([
        RowTable("config_first_menu"), RowTable("config_second_menu", new ColumnSchema("config_first_menu_id", "varchar(50)", true)),
        RowTable("config_table", [.. new[] { "after_import_sql", "after_save_sql", "before_delete_sql", "document_ready", "group_by",
            "oracle_sql", "order_by", "sql", "sql_grid", "sql_more", "where_sql" }.Select(name => new ColumnSchema(name, "longtext", true))]),
        RowTable("config_page", new ColumnSchema("config_first_menu_id", "varchar(50)", true), new("where_sql", "longtext", true),
            new("config_table_id", "bigint", true), new("parent_config_table_id", "bigint", true),
            new("parent_config_page_id", "bigint", true), new("yz_project_id", "bigint", true), new("export_method", "varchar(50)", true)),
        RowTable("config_child", new ColumnSchema("sort_no", "int", true),
            new("parent_config_page_id", "bigint", true), new("delete_no", "datetime(6)", true), new("child_config_page_id", "bigint", true)),
        RowTable("config_button", new ColumnSchema("type", "int", true), new("config_custom_page_id", "bigint", true),
            new("confirm_msg", "varchar(100)", true), new("sql", "text", true), new("visible_rule_json", "text", true)),
        RowTable("config_custom_page", new ColumnSchema("is_query", "int", false, DefaultSql: "0")),
        RowTable("yz_role_permission", new ColumnSchema("config_second_menu_id", "varchar(50)", true), new("yz_project_id", "bigint", true),
            new("permission_values", "longtext", true)),
        RowTable("yz_role", new ColumnSchema("yz_project_id", "bigint", true)),
        PublishedLoginAuditTable.Value,
        RowTable("config_column", new ColumnSchema("config_table_id", "bigint", true), new("yz_project_id", "bigint", true),
            new("is_copy", "varchar(50)", true), new("control_width", "varchar(50)", true),
            new("link_config_table_id", "bigint", true), new("link_config_page_id", "bigint", true),
            new("align", "varchar(50)", true), new("column_length", "varchar(50)", true), new("column_type", "varchar(50)", true),
            new("match_type", "varchar(50)", true), new("column_full_name", "varchar(200)", true)),
        RowTable("config_page_column", new ColumnSchema("config_column_id", "bigint", true), new("config_page_id", "bigint", true),
            new("link_config_table_id", "bigint", true), new("link_config_page_id", "bigint", true), new("combine_super_column_id", "bigint", true),
            new("match_type", "varchar(50)", true), new("hint", "varchar(100)", true), new("description", "varchar(500)", true),
            new("developer_remarks", "varchar(500)", true)),
        RowTable("config_index", new ColumnSchema("config_table_id", "bigint", false), new("yz_project_id", "bigint", false)),
        RowTable("config_index_column", new ColumnSchema("config_index_id", "bigint", false), new("config_column_id", "bigint", true),
            new("yz_project_id", "bigint", false)),
        RowTable("yz_admin_type", new ColumnSchema("yz_project_id", "bigint", true), new("insert_user_name", "varchar(100)", true),
            new("update_user_name", "varchar(100)", true)),
        RowTable("yz_manager", new ColumnSchema("password", "varchar(50)", true), new("legacy_notes", "varchar(200)", true),
            new("lock_ip", "varchar(50)", true),
            new("yz_project_id", "bigint", true), new("appearance_theme_key", "varchar(16)", true),
            new("ding_userid", "varchar(50)", true), new("ding_unionid", "varchar(50)", true)),
        RowTable("yz_manager_devices", new ColumnSchema("yz_manager_id", "bigint", true), new("token", "varchar(500)", true)),
        RowTable("yz_manager_devices_project", new ColumnSchema("yz_manager_id", "bigint", true),
            new("yz_manager_devices_id", "bigint", true), new("yz_project_id", "bigint", true)),
        RowTable("yz_project", new ColumnSchema("yz_yzp_version_id", "bigint", true)),
        .. PublishedFileTables.Value,
    ]);

    private static TableSchema RowTable(string name, params ColumnSchema[] columns) => new(name, [new("id", "bigint", false, true), .. columns]);

    private static SchemaInspectionSnapshot Snapshot(IReadOnlyList<TableSchema> tables)
    {
        var schema = new DatabaseSchema(LegacyDatabase, tables);
        return new("mysql", schema, MySqlSchemaPlanner.Fingerprint(schema));
    }

    private static MetadataCatalog PlatformModel()
    {
        var metadata = Path.Combine(SourceRoot, "backend", "metadata");
        var registry = new MetadataRegistry(Path.Combine(metadata, "platform.json"), Path.Combine(metadata, "demo.json"));
        return new ProjectPhysicalModels(MetadataRegistry.Load(Path.Combine(metadata, "files.json")),
            MetadataRegistry.Load(Path.Combine(metadata, "security.json")), registry).Compose(registry.Platform);
    }

    private static string Repository([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", ".."));
}
