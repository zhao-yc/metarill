using System.Data;
using System.Data.Common;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>接管快照从同一已核验连接读全量固定表，允许基础表尚未安装。</summary>
    [Fact]
    public async Task Yzp_cutover_capture_reads_the_full_fixed_inventory_without_writes()
    {
        var fixture = new CutoverFixture();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        await Assert.ThrowsAsync<ArgumentException>(() => service.InspectNamedTablesSnapshotAsync(YzpCutoverSchema.TableNames));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SchemaService(session).CaptureYzpCutoverSchemaAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SchemaService(session, expectedServerUuid: "foreign").CaptureYzpCutoverSchemaAsync());
        var snapshot = await service.CaptureYzpCutoverSchemaAsync();

        var missingFoundations = new[] { "config_menu", "sys_session", "sys_agent_grant", "sys_agent_task" };
        Assert.True(YzpCutoverSchema.TableNames.Count > 16);
        Assert.Equal(YzpCutoverSchema.TableNames.Except(missingFoundations).Order(StringComparer.Ordinal),
            snapshot.Schema.Tables.Select(table => table.Name).Order(StringComparer.Ordinal));
        Assert.Equal(snapshot.Fingerprint, MySqlSchemaPlanner.Fingerprint(snapshot.Schema));
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.Provider.Locks);
    }

    /// <summary>菜单接管前检在目标事务核对物理父列、页面地址容量及菜单树索引。</summary>
    [Theory]
    [InlineData("ready", null)]
    [InlineData("text-parent", "parent_menu_id")]
    [InlineData("short-url", "config_menu")]
    [InlineData("missing-index", "config_menu")]
    [InlineData("wrong-index-order", "ix_menu_parent")]
    public async Task Yzp_cutover_refuses_a_nonconforming_menu_table_before_writes(string shape, string? blockedObject)
    {
        var provider = new RecordingProvider { PhysicalName = "config_menu", TableExists = true };
        provider.RelatedColumns["parent_menu_id"] = shape == "text-parent" ? "varchar(50)" : "bigint";
        provider.RelatedColumns["navigate_url"] = shape == "short-url" ? "varchar(100)" : "varchar(500)";
        provider.RelatedColumns["sort_no"] = "int";
        string[] order = ["parent_menu_id", "sort_no"];
        provider.ReadSchema = (sql, _) =>
        {
            if (!sql.StartsWith("SHOW INDEX FROM ", StringComparison.Ordinal)) return null;
            var result = new DataTable();
            foreach (var name in new[] { "Key_name", "Non_unique", "Seq_in_index", "Column_name", "Collation", "Sub_part", "Index_type", "Visible" })
                result.Columns.Add(name, typeof(object));
            result.Rows.Add("PRIMARY", 0, 1, "id", "A", DBNull.Value, "BTREE", "YES");
            if (shape == "missing-index") return result.CreateDataReader();
            var indexColumns = shape == "wrong-index-order" ? order.Reverse().ToArray() : order;
            for (var i = 0; i < indexColumns.Length; i++)
                result.Rows.Add("ix_menu_parent", 1, i + 1, indexColumns[i], "A", DBNull.Value, "BTREE", "YES");
            return result.CreateDataReader();
        };
        DatabaseSchema expected = new("direction_offline",
        [
            new("config_menu", [new("id", "bigint", false, true), new("parent_menu_id", "bigint", true),
                new("navigate_url", "varchar(500)", true), new("sort_no", "int", true)],
                Indexes: [new("ix_menu_parent", false, order)])
        ]);

        using var session = Session(provider);
        await using var connection = provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        var service = new SchemaService(session);
        if (blockedObject is null)
            await service.VerifyYzpCutoverFoundationsAsync(transaction, expected, default);
        else
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.VerifyYzpCutoverFoundationsAsync(transaction, expected, default));
            Assert.Contains(blockedObject, failure.Message, StringComparison.Ordinal);
        }
        Assert.Equal(1, provider.Begins);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(0, provider.Commits);
    }

    /// <summary>已有任务表仍需与发布模型一致，缺列或幂等键错误时在接管事务写入前拒绝。</summary>
    [Theory]
    [InlineData("ready")]
    [InlineData("missing-table")]
    [InlineData("missing-column")]
    [InlineData("wrong-type")]
    [InlineData("missing-index")]
    [InlineData("non-unique-index")]
    [InlineData("different-index-order")]
    public async Task Yzp_cutover_rejects_incomplete_agent_task_storage_even_when_the_primary_key_matches(string shape)
    {
        var provider = new RecordingProvider { PhysicalName = "sys_agent_task", TableExists = shape != "missing-table" };
        string[] key = ["account_id", "project_id", "request_id"];
        provider.RelatedColumns["account_id"] = shape == "wrong-type" ? "varchar(50)" : "bigint";
        provider.RelatedColumns["project_id"] = "bigint";
        if (shape != "missing-column") provider.RelatedColumns["request_id"] = "varchar(120)";
        provider.ReadSchema = (sql, _) =>
        {
            if (!sql.StartsWith("SHOW INDEX FROM ", StringComparison.Ordinal)) return null;
            Assert.Contains(provider.PhysicalName, sql, StringComparison.Ordinal);
            var result = new DataTable();
            foreach (var name in new[] { "Key_name", "Non_unique", "Seq_in_index", "Column_name", "Collation", "Sub_part", "Index_type", "Visible" })
                result.Columns.Add(name, typeof(object));
            result.Rows.Add("PRIMARY", 0, 1, "id", "A", DBNull.Value, "BTREE", "YES");
            if (shape != "missing-index" && shape != "missing-column")
            {
                var columns = shape == "different-index-order" ? key.Reverse().ToArray() : key;
                for (var index = 0; index < columns.Length; index++)
                    result.Rows.Add("ux_task_request", shape == "non-unique-index" ? 1 : 0,
                        index + 1, columns[index], "A", DBNull.Value, "BTREE", "YES");
            }
            return result.CreateDataReader();
        };
        DatabaseSchema published = new("direction_offline",
        [
            new("sys_agent_task", [new("id", "bigint", false, true), new("account_id", "bigint", true),
                new("project_id", "bigint", true), new("request_id", "varchar(120)", true)],
                Indexes: [new("ux_task_request", true, key)])
        ]);

        using var session = Session(provider);
        await using var connection = provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        var service = new SchemaService(session);
        if (shape == "ready")
            await service.VerifyYzpCutoverFoundationsAsync(transaction, published, default);
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.VerifyYzpCutoverFoundationsAsync(transaction, published, default));
            Assert.Contains("sys_agent_task", error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(1, provider.Begins);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(0, provider.Commits);
    }

    /// <summary>同一目标连接在模板前检拒绝旧账号列，然后允许已有结构接管流程完成后的原请求。</summary>
    [Theory]
    [InlineData("password", "varchar(50)", "varchar(255)")]
    [InlineData("lock_ip", "varchar(1)", "varchar(50)")]
    [InlineData("last_login_time", "datetime", "datetime(6)")]
    public async Task Yzp_cutover_requires_account_storage_widenings_before_template_switch(
        string field, string legacyType, string publishedType)
    {
        var fixture = new CutoverFixture();
        var timeFields = new[] { "edit_pwd_time", "last_login_time", "login_rise_time", "login_stop_time", "validity_time", "delete_no", "insert_time", "update_time" };
        fixture.AddLegacySecurityTimes(timeFields.Select(column => ("yz_manager", column)));
        foreach (var column in timeFields) fixture.SetAccountStorageType(column, "datetime(6)");
        fixture.SetAccountStorageType("password", "varchar(300)");
        fixture.SetAccountStorageType(field, legacyType);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var account = MySqlSchemaPlanner.Compile(fixture.Published, session.Options.ExpectedDatabase)
            .Tables.Single(table => table.Name == "yz_manager");
        DatabaseSchema expected = new(session.Options.ExpectedDatabase, [account]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(VerifyAsync);
        Assert.Contains($"yz_manager.{field}", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.Provider.Commits);

        var preview = await service.PreviewYzpCutoverAsync(fixture.Published);
        var widening = Assert.Single(preview.Plan.Changes, change => change.Table == "yz_manager" && change.Kind == "widenColumn");
        Assert.Equal(field, widening.Column);
        Assert.Contains(publishedType, widening.Sql, StringComparison.Ordinal);
        Assert.True((await service.ApplyYzpCutoverAsync(preview.Plan, preview.Confirmation)).Succeeded);
        await VerifyAsync();
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);

        async Task VerifyAsync()
        {
            await using var connection = fixture.Provider.CreateConnection(session.Options);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
            await service.VerifyYzpCutoverFoundationsAsync(transaction, expected, default);
        }
    }

    /// <summary>角色归属及授权单一资源约束在写入前核对，受管的旧容量和精度可以先走结构升级。</summary>
    [Theory]
    [InlineData("compatible", null, false)]
    [InlineData("legacy-document", "yz_role_permission.permission_values", true)]
    [InlineData("legacy-audit", "yz_role.update_time", true)]
    [InlineData("required-target", "yz_role_permission.config_page_id", false)]
    [InlineData("target-default", "yz_role_permission.config_button_id", false)]
    [InlineData("hidden-new-role", "yz_role.delete_no", false)]
    [InlineData("role-reference-text", "yz_role.yz_admin_type_id", false)]
    public async Task Yzp_cutover_verifies_role_and_grant_storage_before_template_switch(
        string shape, string? blockedField, bool repairable)
    {
        var fixture = new CutoverFixture();
        fixture.SetRoleWriteShape(shape);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var roles = MySqlSchemaPlanner.Compile(fixture.Published, session.Options.ExpectedDatabase).Tables
            .Where(table => table.Name is "yz_role" or "yz_role_permission").ToArray();
        DatabaseSchema expected = new(session.Options.ExpectedDatabase, roles);

        if (blockedField is null)
            await VerifyAsync();
        else
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(VerifyAsync);
            Assert.Contains(blockedField, failure.Message, StringComparison.Ordinal);
        }
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.Provider.Commits);
        if (!repairable) return;

        var preview = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Contains(preview.Plan.Changes, change => change.Kind == "widenColumn" && $"{change.Table}.{change.Column}" == blockedField);
        Assert.True((await service.ApplyYzpCutoverAsync(preview.Plan, preview.Confirmation)).Succeeded);
        await VerifyAsync();
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);

        async Task VerifyAsync()
        {
            await using var connection = fixture.Provider.CreateConnection(session.Options);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
            await service.VerifyYzpCutoverFoundationsAsync(transaction, expected, default);
        }
    }

    /// <summary>目标表保留原审计历史，能够写入未知账号和可见日志才可切换模板。</summary>
    [Theory]
    [InlineData("compatible-history", null, false)]
    [InlineData("required-history", "legacy_rule", true)]
    [InlineData("required-account", "yz_manager_id", true)]
    [InlineData("deleted-default", "delete_no", true)]
    [InlineData("legacy-time", "insert_time", false)]
    [InlineData("wrong-action-type", "action_type", true)]
    [InlineData("missing-result", "execute_result", false)]
    [InlineData("wrong-id-type", "BIGINT", true)]
    public async Task Yzp_cutover_verifies_legacy_login_audit_can_store_visible_failures(
        string shape, string? blockedField, bool rejectedDuringStructurePreview)
    {
        var fixture = new CutoverFixture();
        fixture.SetLoginAuditWriteShape(shape);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var releasedAudit = MySqlSchemaPlanner.Compile(fixture.Published, session.Options.ExpectedDatabase)
            .Tables.Single(table => table.Name == "yz_manager_log");
        DatabaseSchema expected = new(session.Options.ExpectedDatabase, [releasedAudit]);

        if (rejectedDuringStructurePreview)
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
            Assert.Contains("yz_manager_log", failure.Message, StringComparison.Ordinal);
            Assert.Contains(blockedField!, failure.Message, StringComparison.Ordinal);
        }
        else
        {
            var preview = await service.PreviewYzpCutoverAsync(fixture.Published);
            if (blockedField is not null)
                Assert.Contains(preview.Plan.Changes, change => change.Table == "yz_manager_log" && change.Column == blockedField);
        }

        await using var connection = fixture.Provider.CreateConnection(session.Options);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
        if (blockedField is null)
            await service.VerifyYzpCutoverFoundationsAsync(transaction, expected, default);
        else
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.VerifyYzpCutoverFoundationsAsync(transaction, expected, default));
            Assert.Contains("yz_manager_log", failure.Message, StringComparison.Ordinal);
            Assert.Contains(blockedField, failure.Message, StringComparison.Ordinal);
        }

        Assert.Equal(1, fixture.Provider.Begins);
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.Provider.Commits);
    }

    /// <summary>旧元数据和文件库写入较长的审计姓名前，扩宽受管列并保留原定义。</summary>
    [Fact]
    public async Task Yzp_cutover_widens_legacy_audit_names_without_narrowing_or_rewriting_other_columns()
    {
        var fixture = new CutoverFixture();
        fixture.AddLegacyAuditWidthColumns();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var updates = review.Plan.Changes.Where(change => change.Kind == "widenColumn" && change.Column != "password").ToArray();
        Assert.Collection(updates,
            file =>
            {
                Assert.Equal("yz_file_library", file.Table);
                Assert.Equal("update_user_name", file.Column);
                Assert.Contains("varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin", file.Sql);
            },
            insert =>
            {
                Assert.Equal("config_column", insert.Table);
                Assert.Equal("insert_user_name", insert.Column);
                Assert.Contains("varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '旧账号' COMMENT '原创建账号'", insert.Sql);
            },
            update =>
            {
                Assert.Equal("config_column", update.Table);
                Assert.Equal("update_manager_real_name", update.Column);
                Assert.Contains("varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL", update.Sql);
            },
            admin =>
            {
                Assert.Equal("yz_admin_type", admin.Table);
                Assert.Equal("insert_user_name", admin.Column);
                Assert.Equal("ALTER TABLE `yz_admin_type` MODIFY COLUMN `insert_user_name` varchar(100)", admin.Sql);
            });
        Assert.Equal(0, fixture.Provider.Ddl);

        var result = await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.True(result.Succeeded);
        Assert.Equal(review.Plan.Changes.Count, result.AppliedStatements);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
        Assert.Contains("`insert_manager_real_name` varchar(150)", fixture.Definition("config_column"));
        Assert.Contains("`name` varchar(50)", fixture.Definition("config_column"));
    }

    /// <summary>两个列单独扩宽均能容纳，合在同一个旧复合索引中超长时须在生成 DDL 前拒绝。</summary>
    [Fact]
    public async Task Yzp_cutover_checks_combined_audit_width_against_the_existing_index()
    {
        var fixture = new CutoverFixture { AuditSmallPageIndex = true };
        fixture.AddLegacyAuditWidthColumns();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
        Assert.Contains("legacy_audit_names", error.Message);
        Assert.Contains("768", error.Message);
        Assert.Equal(0, fixture.Provider.Ddl);
    }

    /// <summary>旧配置条件和脚本沿用旧列属性，按发布模型扩到 LONGTEXT，续跑时只剩未完成列。</summary>
    [Fact]
    public async Task Yzp_cutover_widens_legacy_configuration_text_and_resumes_partial_ddl()
    {
        var fixture = new CutoverFixture();
        fixture.AddLegacyLongTextColumns();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var updates = review.Plan.Changes.Where(change => change.Kind == "widenColumn" && change.Column != "password").ToArray();
        Assert.Contains(updates, change => change.Table == "yz_role_permission" && change.Column == "permission_values" &&
            change.Sql.EndsWith("COMMENT '原授权文档'", StringComparison.Ordinal));
        Assert.Equal(13, updates.Length);
        Assert.All(updates, change => Assert.Contains("longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin", change.Sql));
        Assert.Contains(updates, change => change.Table == "config_page" && change.Column == "where_sql" &&
            change.Sql.EndsWith("COMMENT '原条件'", StringComparison.Ordinal));
        Assert.DoesNotContain(updates, change => change.Table == "config_button");

        var failedStep = review.Plan.Changes.ToList().IndexOf(updates[1]);
        fixture.FailAttempt = failedStep + 1;
        await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        fixture.FailAttempt = null;

        var remaining = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Equal(review.Plan.Changes.Skip(failedStep).Select(change => change.Sql), remaining.Plan.Changes.Select(change => change.Sql));
        Assert.True((await service.ApplyYzpCutoverAsync(remaining.Plan, remaining.Confirmation)).Succeeded);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
        Assert.Contains("`sql` text", fixture.Definition("config_button"));
        Assert.Contains("`permission_values` longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin COMMENT '原授权文档'",
            fixture.Definition("yz_role_permission"));
    }

    /// <summary>原按钮长文本可从早期 Metarill 的窄列升级，保留选项并支持重复预览。</summary>
    [Fact]
    public async Task Yzp_cutover_upgrades_short_button_text_to_the_original_storage_type()
    {
        var fixture = new CutoverFixture();
        fixture.AddLegacyButtonText();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Equal(new[]
        {
            "ALTER TABLE `config_button` MODIFY COLUMN `sql` text CHARACTER SET utf8mb4 COLLATE utf8mb4_bin COMMENT '原按钮文本 DEFAULT NULL'",
            "ALTER TABLE `config_button` MODIFY COLUMN `visible_rule_json` text CHARACTER SET utf8mb4 COLLATE utf8mb4_bin COMMENT '原按钮文本 DEFAULT NULL'",
        }, review.Plan.Changes.Where(change => change.Table == "config_button" && change.Kind == "widenColumn").Select(change => change.Sql));
        Assert.True((await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation)).Succeeded);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    /// <summary>旧配置选项按发布长度扩宽，保留原列属性并能重复执行预览。</summary>
    [Fact]
    public async Task Yzp_cutover_widens_legacy_configuration_options()
    {
        var fixture = new CutoverFixture();
        fixture.AddLegacyOptionWidths();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var options = review.Plan.Changes.Where(change => change.Kind == "widenColumn" && change.Column != "password").ToArray();
        Assert.Contains(options, change => change.Table == "yz_manager" && change.Column == "lock_ip" &&
            change.Sql.Contains("varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT NULL COMMENT '原配置选项'",
                StringComparison.Ordinal));
        Assert.Equal(7, options.Length);
        Assert.All(options, change =>
        {
            Assert.Contains("varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin", change.Sql);
            Assert.EndsWith("COMMENT '原配置选项'", change.Sql);
        });
        Assert.True((await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation)).Succeeded);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    /// <summary>同一复合索引同时包含 INT 改型和 VARCHAR 扩宽时，按最终类型校验整键。</summary>
    [Fact]
    public async Task Yzp_cutover_checks_option_width_and_text_conversion_in_the_same_key()
    {
        var fixture = new CutoverFixture(integerColumnOptions: true) { OptionsSmallPageIndex = true };
        fixture.AddLegacyOptionWidths();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
        Assert.Contains("legacy_config_options", error.Message);
        Assert.Contains("800", error.Message);
        Assert.Equal(0, fixture.Provider.Ddl);
    }

    /// <summary>审计列提升精度时保留空值和自动填时，子页排序能与两种现有精度的软删除列配合。</summary>
    [Theory]
    [InlineData("datetime")]
    [InlineData("datetime(6)")]
    public async Task Yzp_cutover_widens_audit_time_with_matching_defaults_and_child_sort(string deleteType)
    {
        var fixture = new CutoverFixture(textChildSort: true);
        fixture.AddLegacyAuditTimes(deleteType);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var changes = review.Plan.Changes;
        Assert.Contains(changes, change => change.Kind == "convertChildSortOrder");
        Assert.Contains(changes, change => change.Sql == "ALTER TABLE `config_column` MODIFY COLUMN `insert_time` datetime(6) DEFAULT CURRENT_TIMESTAMP(6) COMMENT '原 DEFAULT CURRENT_TIMESTAMP'");
        Assert.Contains(changes, change => change.Sql == "ALTER TABLE `config_column` MODIFY COLUMN `update_time` datetime(6) DEFAULT CURRENT_TIMESTAMP(6)");
        Assert.Contains(changes, change => change.Sql == "ALTER TABLE `yz_file_ref` MODIFY COLUMN `update_time` datetime(6) DEFAULT NULL");
        Assert.Equal(deleteType == "datetime", changes.Any(change => change.Table == "config_child" && change.Column == "delete_no"));
        Assert.DoesNotContain(changes, change => change.Column == "legacy_time");
        Assert.True((await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation)).Succeeded);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    /// <summary>旧账号和角色聚合的时间列按微秒接管，原默认及注释保持，执行后重复预览无变更。</summary>
    [Fact]
    public async Task Yzp_cutover_widens_security_datetime_columns_and_preserves_null_defaults()
    {
        var fixture = new CutoverFixture();
        var accountState = new[] { "edit_pwd_time", "last_login_time", "login_rise_time", "login_stop_time", "validity_time" };
        var audit = new[] { "insert_time", "update_time", "delete_no" };
        var fields = new[] { "yz_manager", "yz_role", "yz_role_permission" }
            .SelectMany(table => audit.Select(column => (Table: table, Column: column)))
            .Concat(accountState.Select(column => (Table: "yz_manager", Column: column))).ToArray();
        fixture.AddLegacySecurityTimes(fields);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var repairs = review.Plan.Changes.Where(change => change.Kind == "widenColumn" && change.Column != "password").ToArray();
        Assert.Equal(fields.Length, repairs.Length);
        foreach (var (table, column) in fields)
        {
            var repair = Assert.Single(repairs, change => change.Table == table && change.Column == column);
            Assert.Equal($"ALTER TABLE `{table}` MODIFY COLUMN `{column}` datetime(6) DEFAULT NULL COMMENT '原安全时间'", repair.Sql);
        }

        Assert.True((await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation)).Succeeded);
        foreach (var (table, column) in fields)
            Assert.Contains($"`{column}` datetime(6) DEFAULT NULL COMMENT '原安全时间'", fixture.Definition(table));
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    /// <summary>接管保留原失败日志的审计值和列属性，并补齐当前写入依赖的字段。</summary>
    [Fact]
    public async Task Yzp_cutover_preserves_existing_login_audit_and_upgrades_its_write_shape()
    {
        var fixture = new CutoverFixture();
        fixture.UseLegacyLoginAuditShape();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var changes = review.Plan.Changes.Where(change => change.Table == "yz_manager_log").ToArray();
        var additions = Assert.Single(changes, change => change.Kind == "addColumn");
        Assert.Equal("execute_result", additions.Column);
        foreach (var field in new[] { "delete_no", "insert_time", "update_time" })
        {
            var change = Assert.Single(changes, change => change.Column == field);
            Assert.Equal($"ALTER TABLE `yz_manager_log` MODIFY COLUMN `{field}` datetime(6) DEFAULT NULL", change.Sql);
        }
        Assert.Equal(4, changes.Length);
        Assert.True((await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation)).Succeeded);
        Assert.Contains("`legacy_detail` text", fixture.Definition("yz_manager_log"));
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    /// <summary>独立进程可重编译同一摘要，密码扩宽保留原字符集、排序、默认及注释。</summary>
    [Fact]
    public async Task Yzp_cutover_review_recompiles_and_executes_only_the_fixed_structure()
    {
        var fixture = new CutoverFixture();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var again = await new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid).PreviewYzpCutoverAsync(fixture.Published);
        Assert.NotEqual(review.Plan.Id, again.Plan.Id);
        Assert.Equal(review.Confirmation, again.Confirmation);
        Assert.Equal(19, review.Plan.Changes.Count);
        var directory = Assert.Single(review.Plan.Changes, edit => edit.Table == "config_custom_page" && edit.Column == "config_first_menu_id");
        Assert.Equal("ALTER TABLE `config_custom_page` ADD COLUMN `config_first_menu_id` bigint NULL", directory.Sql);
        Assert.DoesNotContain(review.Plan.Changes, edit => edit.Table is "config_first_menu" or "config_second_menu");
        var password = Assert.Single(review.Plan.Changes, edit => edit.Column == "password");
        Assert.Contains("varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL DEFAULT 'old' COMMENT '旧列'", password.Sql);
        Assert.EndsWith("COLUMN_FORMAT DEFAULT", password.Sql);
        var logicalType = Assert.Single(review.Plan.Changes, edit => edit.Column == "logical_type");
        Assert.Equal("ALTER TABLE `config_column` ADD COLUMN `logical_type` varchar(30) NULL", logicalType.Sql);
        var uniqueness = Assert.Single(review.Plan.Changes, edit => edit.Column == "is_unique");
        Assert.Equal("ALTER TABLE `config_index` ADD COLUMN `is_unique` int NULL", uniqueness.Sql);
        var emptyDefault = Assert.Single(review.Plan.Changes, edit => edit.Column == "is_empty_string_default");
        Assert.Equal("ALTER TABLE `config_column` ADD COLUMN `is_empty_string_default` int NOT NULL DEFAULT 0", emptyDefault.Sql);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(review.Plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyYzpCutoverAsync(review.Plan, new string('0', 64)));
        Assert.Equal(0, fixture.Provider.Ddl);

        var applied = await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.True(applied.Succeeded);
        Assert.Equal(19, applied.AppliedStatements);
        Assert.Equal(1, fixture.Provider.Locks);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
        Assert.Contains("legacy retained", fixture.Definition("yz_manager"));
    }

    /// <summary>DDL 的已完成数量来自实际回执。中途失败后只执行重新预览确认的剩余差异。</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(15)]
    public async Task Yzp_cutover_partial_ddl_requires_a_fresh_review_and_resumes_missing_changes(int failAttempt)
    {
        var fixture = new CutoverFixture { FailAttempt = failAttempt };
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var failure = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Equal(failAttempt - 1, failure.Result.AppliedStatements);
        Assert.False(failure.Result.Succeeded);

        fixture.FailAttempt = null;
        var fresh = await service.PreviewYzpCutoverAsync(fixture.Published);
        var remaining = 19 - (failAttempt - 1);
        Assert.Equal(remaining, fresh.Plan.Changes.Count);
        if (failAttempt == 15) Assert.DoesNotContain(fresh.Plan.Changes, change => change.Column == "logical_type");
        Assert.NotEqual(review.Confirmation, fresh.Confirmation);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyYzpCutoverAsync(fresh.Plan, review.Confirmation));
        Assert.Equal(failAttempt, fixture.Provider.Ddl);
        Assert.Equal(remaining, (await service.ApplyYzpCutoverAsync(fresh.Plan, fresh.Confirmation)).AppliedStatements);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Yzp_cutover_checks_unmanaged_schema_before_and_after_ddl(bool after)
    {
        var fixture = new CutoverFixture();
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        if (after) fixture.ChangeOtherTableAt = 19;
        else fixture.AddUnexpectedColumn();
        var error = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Equal(after ? 19 : 0, error.Result.AppliedStatements);
        Assert.Contains(after ? "审核范围外" : "预览后发生变化", error.InnerException!.Message);
    }

    [Fact]
    public async Task Yzp_cutover_rejects_missing_or_foreign_binding_and_binds_index_layout()
    {
        var fixture = new CutoverFixture();
        using var session = Session(fixture.Provider);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SchemaService(session).PreviewYzpCutoverAsync(fixture.Published));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SchemaService(session, expectedServerUuid: "foreign").PreviewYzpCutoverAsync(fixture.Published));
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var original = await service.PreviewYzpCutoverAsync(fixture.Published);
        fixture.Provider.DefaultRowFormat = "COMPRESSED";
        var newLayout = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Equal(original.Plan.BeforeFingerprint, newLayout.Plan.BeforeFingerprint);
        Assert.NotEqual(original.Confirmation, newLayout.Confirmation);
        Assert.Equal(0, fixture.Provider.Ddl);
    }

    /// <summary>旧安全列和密码扩宽在同一计划生成并回读，重复预览时无需再添加。</summary>
    [Fact]
    public async Task Yzp_cutover_fills_missing_security_columns_on_the_existing_tables()
    {
        var fixture = new CutoverFixture(legacySecurityFields: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.All(new[] { "yz_manager", "yz_role", "yz_role_permission" }, table =>
            Assert.Contains(review.Plan.Changes, change => change.Table == table && change.Sql.EndsWith("`yz_project_id` bigint NULL", StringComparison.Ordinal)));
        Assert.Equal(25, review.Plan.Changes.Count);
        Assert.Equal(25, (await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation)).AppliedStatements);
        Assert.Contains("`appearance_theme_key` varchar(16)", fixture.Definition("yz_manager"));
        Assert.Contains("`ding_userid` varchar(50)", fixture.Definition("yz_manager"));
        Assert.Contains("`ding_unionid` varchar(50)", fixture.Definition("yz_manager"));
        Assert.Contains("`password` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin", fixture.Definition("yz_manager"));
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    /// <summary>旧文件表先新增可空的 C# 列，原对象定位和引用字段保持不变。</summary>
    [Fact]
    public async Task Yzp_cutover_prepares_existing_file_tables_without_replacing_legacy_columns()
    {
        var fixture = new CutoverFixture(legacyFileSchema: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var files = review.Plan.Changes.Where(change => change.Table.StartsWith("yz_file_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(18, files.Length);
        Assert.All(files, change =>
        {
            Assert.Equal("addColumn", change.Kind);
            Assert.EndsWith(" NULL", change.Sql, StringComparison.Ordinal);
        });
        Assert.Contains(files, change => change.Column == "name" && change.Sql.Contains("`name` varchar(500)", StringComparison.Ordinal));
        Assert.Equal(37, (await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation)).AppliedStatements);
        Assert.Contains("`object_key` varchar(500)", fixture.Definition("yz_file_library"));
        Assert.Contains("`parent_id` bigint", fixture.Definition("yz_file_library_folder"));
        Assert.Contains("`source_config_page_id` bigint", fixture.Definition("yz_file_ref"));
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    /// <summary>扩宽旧接管列时保留原定义，并在独立预览核对无剩余差异。</summary>
    [Fact]
    public async Task Yzp_cutover_widens_an_existing_file_name_without_changing_its_other_attributes()
    {
        var fixture = new CutoverFixture();
        fixture.SetLegacyFileNameWidth(255);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);

        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var edit = Assert.Single(review.Plan.Changes, change => change.Table == "yz_file_library");
        Assert.Equal("widenColumn", edit.Kind);
        const string declaration = "`name` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin DEFAULT '旧名' COMMENT '原文件名'";
        Assert.Equal("ALTER TABLE `yz_file_library` MODIFY COLUMN " + declaration, edit.Sql);

        await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.Contains(declaration, fixture.Definition("yz_file_library"));
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);

        fixture.SetLegacyFileNameWidth(600);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    /// <summary>模拟只提供 SHOW CREATE、信息模式及 DDL 后状态，实际比较器、结构锁和执行器仍为产品实现。</summary>
    private sealed partial class CutoverFixture
    {
        private sealed record Column(string Name, string Type, bool Nullable = true, string? Charset = null,
            string? Collation = null, string? Default = null, string Comment = "", string Extra = "", bool ExplicitNullDefault = false);
        private static readonly string[] Foundations = ["config_menu", "sys_session", "sys_agent_grant", "sys_agent_task"];
        private readonly Dictionary<string, List<Column>> tables = new(StringComparer.Ordinal);
        internal RecordingProvider Provider { get; } = new();
        internal MetadataCatalog Published { get; } = new() { YzProjectId = "998" };
        internal int? FailAttempt { get; set; }
        internal int? ChangeOtherTableAt { get; set; }
        internal bool AuditSmallPageIndex { get; set; }
        internal bool OptionsSmallPageIndex { get; set; }
        private readonly HashSet<(string Table, string Column)> legacyConfigurationCapacityColumns = [];
        private readonly HashSet<(string Table, string Column)> legacyAuditTimeColumns = [];

        internal CutoverFixture(bool textDirectory = false, bool textDevices = false, bool textChildSort = false,
            bool textButtonType = false, bool textPlatformReferences = false, bool legacySecurityFields = false,
            bool legacyFileSchema = false, bool integerColumnOptions = false)
        {
            foreach (var table in YzpCutoverSchema.TableNames.Except(Foundations))
                tables.Add(table, [new("id", "bigint", false)]);
            tables["config_second_menu"].Add(new("config_first_menu_id", "varchar(50)"));
            tables["config_page"].Add(new("config_first_menu_id", "varchar(50)"));
            tables["yz_role_permission"].Add(new("config_second_menu_id", "varchar(50)"));
            tables["yz_role_permission"].Add(new("permission_values", "longtext"));
            tables["config_custom_page"].Add(new("is_query", "int", false, Default: "0"));
            tables["yz_manager"].Add(new("password", "varchar(50)", false, "utf8mb4", "utf8mb4_bin", "old", "旧列"));
            tables["yz_manager"].Add(new("legacy_note", "varchar(50)", Comment: "legacy retained, )"));
            tables["yz_manager"].Add(new("lock_ip", "varchar(50)"));

            foreach (var table in Foundations.Concat(["config_page", "config_child", "config_button", "config_table", "config_custom_page", "yz_role_permission", "yz_manager", "yz_role",
                "config_column", "config_page_column", "config_index", "config_index_column", "yz_admin_type",
                "yz_manager_devices", "yz_manager_devices_project", "yz_project"]))
            {
                Published.ConfigTables.Add(new() { Id = table, TableName = table });
                Field(table, "id", "int64", required: true);
            }
            foreach (var table in new[] { "config_page", "config_table", "config_custom_page" }) Field(table, "yz_admin_type_id", "int64");
            Field("config_custom_page", "is_query", "int32");
            Field("config_custom_page", "config_first_menu_id", "int64");
            foreach (var column in new[] { "config_menu_id", "config_page_id", "config_button_id" })
                Field("yz_role_permission", column, "int64");
            Field("yz_role_permission", "permission_values", "string", length: "longtext");
            Field("yz_manager", "password", "string", length: "255");
            Field("yz_manager", "lock_ip", "string", length: "50");
            foreach (var table in new[] { "yz_manager", "yz_role", "yz_role_permission" })
            {
                Field(table, "yz_project_id", "int64");
                if (!legacySecurityFields) tables[table].Add(new("yz_project_id", "bigint"));
            }
            foreach (var (column, length) in new[] { ("appearance_theme_key", "16"), ("ding_userid", "50"), ("ding_unionid", "50") })
            {
                Field("yz_manager", column, "string", length: length);
                if (!legacySecurityFields) tables["yz_manager"].Add(new(column, $"varchar({length})"));
            }
            Field("config_table", "scope_kind", "string", length: "30");
            Field("config_column", "logical_type", "string", required: true, length: "30", defaultValue: "string");
            Field("config_column", "precision", "int32");
            Field("config_column", "scale", "int32");
            Field("config_column", "is_empty_string_default", "int32", required: true, defaultValue: "0");
            Field("config_page_column", "yz_project_id", "int64");
            Field("config_index", "is_unique", "int32");
            AddDeviceReferences(textDevices);
            Provider.ReadSchema = Read;
            Provider.ApplyDdl = Apply;
            if (textDirectory) AddLegacyDirectory();
            if (textDevices) ConfigureDeviceReferences();
            AddChildSort(textChildSort);
            AddButtonType(textButtonType);
            AddPlatformReferences(textPlatformReferences);
            AddFileTables(legacyFileSchema);
            AddLoginAuditTable();
            AddColumnOptions(integerColumnOptions);
        }

        private void AddLoginAuditTable()
        {
            Published.ConfigTables.Add(new() { Id = "yz_manager_log", TableName = "yz_manager_log" });
            Field("yz_manager_log", "id", "int64", required: true);
            foreach (var (column, logicalType, length, physicalType) in new[]
            {
                ("name", "string", "200", "varchar(200)"), ("detail", "string", "longtext", "longtext"),
                ("ip", "string", "50", "varchar(50)"), ("yz_manager_name", "string", "50", "varchar(50)"),
                ("yz_manager_id", "int64", "", "bigint"), ("action_type", "int32", "", "int"),
                ("execute_result", "int32", "", "int"),
                ("delete_no", "datetime", "", "datetime(6)"), ("insert_time", "datetime", "", "datetime(6)"),
                ("update_time", "datetime", "", "datetime(6)")
            })
            {
                Field("yz_manager_log", column, logicalType, length: length);
                tables["yz_manager_log"].Add(new(column, physicalType));
            }
        }

        /// <summary>旧审计表采用现场列约束，保留可写的历史扩展并逐项制造不兼容结构。</summary>
        internal void SetLoginAuditWriteShape(string shape)
        {
            var fields = tables["yz_manager_log"];
            fields.Add(new("legacy_details", "text"));
            fields.Add(new("legacy_default", "int", false, Default: "0"));
            switch (shape)
            {
                case "required-history":
                    fields.Add(new("legacy_rule", "int", false));
                    break;
                case "required-account":
                    Replace("yz_manager_id", column => column with { Nullable = false });
                    break;
                case "deleted-default":
                    Replace("delete_no", column => column with { Default = "CURRENT_TIMESTAMP(6)", Extra = "DEFAULT_GENERATED" });
                    break;
                case "legacy-time":
                    Replace("insert_time", column => column with { Type = "datetime" });
                    break;
                case "wrong-action-type":
                    Replace("action_type", column => column with { Type = "varchar(12)" });
                    break;
                case "missing-result":
                    fields.RemoveAll(column => column.Name == "execute_result");
                    break;
                case "wrong-id-type":
                    Replace("id", column => column with { Type = "int" });
                    break;
            }

            void Replace(string name, Func<Column, Column> change)
            {
                var index = fields.FindIndex(column => column.Name == name);
                fields[index] = change(fields[index]);
            }
        }

        internal void UseLegacyLoginAuditShape()
        {
            var fields = tables["yz_manager_log"];
            fields.RemoveAll(column => column.Name is "delete_no" or "insert_time" or "update_time" or "execute_result");
            foreach (var column in new[] { "delete_no", "insert_time", "update_time" })
            {
                fields.Add(new(column, "datetime", ExplicitNullDefault: true));
                legacyAuditTimeColumns.Add(("yz_manager_log", column));
            }
            fields.Add(new("legacy_detail", "text"));
        }

        private void AddFileTables(bool legacy)
        {
            var fields = new Dictionary<string, (string Name, string Type, string Length)[]>
            {
                ["yz_file_library"] = [("name", "string", "500"), ("content_type", "string", "150"), ("size", "int64", ""),
                    ("storage_key", "string", "100"), ("owner_id", "int64", ""), ("sha256", "string", "64"), ("upload_expires_at", "datetime", "")],
                ["yz_file_library_folder"] = [("parent_folder_id", "int64", ""), ("owner_id", "int64", "")],
                ["yz_file_ref"] = [("page_id", "int64", ""), ("record_id", "int64", ""), ("field_name", "string", "100")],
            };
            foreach (var (table, columns) in fields)
            {
                Published.ConfigTables.Add(new() { Id = table, TableName = table });
                Field(table, "id", "int64", required: true);
                foreach (var (name, type, length) in columns.Concat([("insert_user_name", "string", "255"), ("update_user_name", "string", "255")]))
                {
                    Field(table, name, type, required: name is "owner_id" or "page_id" or "record_id", length: length);
                    if (!legacy) tables[table].Add(new(name, type switch { "int64" => "bigint", "datetime" => "datetime(6)", _ => $"varchar({length})" }));
                }
            }
            if (!legacy) return;
            tables["yz_file_library"].Add(new("object_key", "varchar(500)"));
            tables["yz_file_library_folder"].Add(new("parent_id", "bigint"));
            tables["yz_file_ref"].Add(new("source_config_page_id", "bigint"));
        }

        private void Field(string table, string column, string type, bool required = false, string length = "", string defaultValue = "") =>
            Published.ConfigColumns.Add(new() { Id = table + "_" + column, ConfigTableId = table, ColumnName = column,
                LogicalType = type, IsDbNotNull = required ? 1 : 0, ColumnLength = length, DefaultValue = defaultValue });

        internal void AddUnexpectedColumn() => tables["config_first_menu"].Add(new("legacy_change", "int"));

        /// <summary>模拟已有接管别名列，并保留实际 DDL 中的默认值、排序规则及注释。</summary>
        internal void SetLegacyFileNameWidth(int width)
        {
            var columns = tables["yz_file_library"];
            var index = columns.FindIndex(column => column.Name == "name");
            columns[index] = new("name", $"varchar({width})", Charset: "utf8mb4", Collation: "utf8mb4_bin", Default: "旧名", Comment: "原文件名");
        }

        /// <summary>使用原表已有的可空或必填定义，同时保留一个已较宽的审计列和普通名称。</summary>
        internal void AddLegacyAuditWidthColumns()
        {
            foreach (var (name, width, required, value, comment) in new (string, int, bool, string?, string)[]
            {
                ("insert_user_name", 45, false, "旧账号", "原创建账号"),
                ("update_manager_real_name", 50, true, null, ""),
                ("insert_manager_real_name", 150, false, null, ""),
                ("name", 50, false, null, ""),
            })
            {
                Field("config_column", name, "string", length: "100");
                tables["config_column"].Add(new(name, $"varchar({width})", !required, "utf8mb4", "utf8mb4_bin", value, comment));
            }
            var fileColumns = tables["yz_file_library"];
            var audit = fileColumns.FindIndex(column => column.Name == "update_user_name");
            fileColumns[audit] = fileColumns[audit] with { Type = "varchar(50)", Charset = "utf8mb4", Collation = "utf8mb4_bin" };
            var adminColumns = tables["yz_admin_type"];
            var adminAudit = adminColumns.FindIndex(column => column.Name == "insert_user_name");
            adminColumns[adminAudit] = adminColumns[adminAudit] with { Type = "varchar(50)" };
        }

        /// <summary>复刻原建表中的配置 SQL 和脚本字段，按钮 SQL 已符合原存储类型。</summary>
        internal void AddLegacyLongTextColumns()
        {
            foreach (var column in new[] { "after_import_sql", "after_save_sql", "before_delete_sql", "document_ready", "group_by",
                "oracle_sql", "order_by", "sql", "sql_grid", "sql_more", "where_sql" })
                Add("config_table", column);
            Add("config_page", "where_sql");
            var permissions = tables["yz_role_permission"];
            permissions[permissions.FindIndex(column => column.Name == "permission_values")] =
                new("permission_values", "text", Charset: "utf8mb4", Collation: "utf8mb4_bin", Comment: "原授权文档");
            legacyConfigurationCapacityColumns.Add(("yz_role_permission", "permission_values"));
            Field("config_button", "sql", "string", length: "text");
            tables["config_button"].Add(new("sql", "text"));

            void Add(string table, string column)
            {
                Field(table, column, "string", length: "longtext");
                tables[table].Add(new(column, "text", Charset: "utf8mb4", Collation: "utf8mb4_bin", Comment: "原条件"));
                legacyConfigurationCapacityColumns.Add((table, column));
            }
        }

        /// <summary>早期 Metarill 的按钮 SQL 及规则使用无索引、无默认值的短 VARCHAR。</summary>
        internal void AddLegacyButtonText()
        {
            foreach (var (name, width) in new[] { ("sql", 500), ("visible_rule_json", 2000) })
            {
                Field("config_button", name, "string", length: "text");
                tables["config_button"].Add(new(name, $"varchar({width})", Charset: "utf8mb4", Collation: "utf8mb4_bin",
                    Comment: "原按钮文本 DEFAULT NULL", ExplicitNullDefault: true));
                legacyConfigurationCapacityColumns.Add(("config_button", name));
            }
        }

        /// <summary>复刻 V8 的短配置列，附带一个可参与复合索引的旧字段。</summary>
        internal void AddLegacyOptionWidths()
        {
            foreach (var (table, column, length) in new[] { ("config_column", "align", 10), ("config_column", "column_length", 10),
                ("config_column", "column_type", 20), ("config_column", "match_type", 10), ("config_page", "export_method", 10),
                ("config_page_column", "match_type", 10) })
            {
                Field(table, column, "string", length: "50");
                tables[table].Add(new(column, $"varchar({length})", Charset: "utf8mb4", Collation: "utf8mb4_bin", Comment: "原配置选项"));
                legacyConfigurationCapacityColumns.Add((table, column));
            }
            tables["config_column"].Add(new("legacy_label", "varchar(100)", Charset: "utf8mb4", Collation: "utf8mb4_bin"));
            var manager = tables["yz_manager"];
            manager[manager.FindIndex(column => column.Name == "lock_ip")] =
                new("lock_ip", "varchar(1)", Charset: "utf8mb4", Collation: "utf8mb4_bin", Comment: "原配置选项", ExplicitNullDefault: true);
            legacyConfigurationCapacityColumns.Add(("yz_manager", "lock_ip"));
        }

        /// <summary>复刻 V8 的纯当前时间默认和显式 NULL，另外覆盖已经过部分升级的精度。</summary>
        internal void AddLegacyAuditTimes(string deleteType)
        {
            var child = tables["config_child"];
            var deleted = child.FindIndex(column => column.Name == "delete_no");
            child[deleted] = child[deleted] with { Type = deleteType };
            Field("config_child", "delete_no", "datetime");
            legacyAuditTimeColumns.Add(("config_child", "delete_no"));
            Add("config_column", new("insert_time", "datetime", Default: "CURRENT_TIMESTAMP", Comment: "原 DEFAULT CURRENT_TIMESTAMP", Extra: "DEFAULT_GENERATED"));
            Add("config_column", new("update_time", "datetime(3)", Default: "CURRENT_TIMESTAMP(3)", Extra: "DEFAULT_GENERATED"));
            Add("yz_file_ref", new("update_time", "datetime", ExplicitNullDefault: true));
            tables["config_column"].Add(new("legacy_time", "datetime"));
            Field("config_column", "legacy_time", "datetime");

            void Add(string table, Column column)
            {
                Field(table, column.Name, "datetime");
                tables[table].Add(column);
                legacyAuditTimeColumns.Add((table, column.Name));
            }
        }

        /// <summary>复刻旧账号时间窗和角色授权审计列的显式空值定义。</summary>
        internal void AddLegacySecurityTimes(IEnumerable<(string Table, string Column)> fields)
        {
            foreach (var (table, column) in fields)
            {
                Field(table, column, "datetime");
                tables[table].Add(new(column, "datetime", Comment: "原安全时间", ExplicitNullDefault: true));
                legacyAuditTimeColumns.Add((table, column));
            }
        }

        /// <summary>仅更换合成账号列的物理类型，原默认和注释随结构升级验证。</summary>
        internal void SetAccountStorageType(string field, string type)
            => SetExistingColumnType("yz_manager", field, type);

        /// <summary>模拟结构漂移时保留该实体列原有空值、注释及默认信息。</summary>
        internal void SetExistingColumnType(string table, string field, string type)
        {
            var columns = tables[table];
            var index = columns.FindIndex(column => column.Name == field);
            columns[index] = columns[index] with { Type = type };
        }

        /// <summary>模拟旧角色和授权表在已存在、待扩容及不兼容约束下的物理反查结果。</summary>
        internal void SetRoleWriteShape(string shape)
        {
            const string role = "yz_role";
            const string grant = "yz_role_permission";
            Field(role, "yz_admin_type_id", "int64");
            Field(grant, "yz_role_id", "int64");
            tables[role].Add(new("yz_admin_type_id", shape == "role-reference-text" ? "varchar(50)" : "bigint"));
            tables[grant].Add(new("yz_role_id", "bigint"));
            tables[grant].Add(new("config_menu_id", "bigint"));
            tables[grant].Add(new("config_page_id", "bigint", Nullable: shape != "required-target"));
            tables[grant].Add(new("config_button_id", "bigint", Default: shape == "target-default" ? "0" : null));
            var fields = new[] { role, grant }.SelectMany(table => new[] { "delete_no", "insert_time", "update_time" }
                .Select(column => (Table: table, Column: column))).ToArray();
            AddLegacySecurityTimes(fields);
            foreach (var (table, column) in fields)
            {
                var index = tables[table].FindIndex(field => field.Name == column);
                var field = tables[table][index];
                tables[table][index] = field with
                {
                    Type = shape == "legacy-audit" && table == role && column == "update_time" ? "datetime" : "datetime(6)",
                    Default = shape == "hidden-new-role" && table == role && column == "delete_no" ? "CURRENT_TIMESTAMP(6)" : null,
                    Extra = shape == "hidden-new-role" && table == role && column == "delete_no" ? "DEFAULT_GENERATED" : ""
                };
            }
            if (shape != "legacy-document") return;
            var document = tables[grant].FindIndex(column => column.Name == "permission_values");
            tables[grant][document] = tables[grant][document] with { Type = "text" };
            legacyConfigurationCapacityColumns.Add((grant, "permission_values"));
        }

        private void Apply(string sql)
        {
            if (Provider.Ddl == FailAttempt) throw new InvalidOperationException("合成DDL中途失败。");
            var names = sql.Split('`');
            var table = names[1];
            if (sql.StartsWith("CREATE TABLE ", StringComparison.Ordinal)) tables.Add(table, [new("id", "bigint", false)]);
            else if (sql.Contains(" ADD COLUMN ", StringComparison.Ordinal))
            {
                var declaration = names[4].Trim();
                var position = declaration.IndexOf(" DEFAULT ", StringComparison.Ordinal);
                var value = position < 0 ? null : declaration[(position + " DEFAULT ".Length)..].Trim('\'');
                tables[table].Add(new(names[3], declaration.Split(' ')[0],
                    Nullable: !declaration.Contains(" NOT NULL", StringComparison.Ordinal), Default: value));
            }
            else if (table == "yz_manager" && names[3] == "password")
                tables[table][1] = tables[table][1] with { Type = "varchar(255)" };
            else if (table == "config_custom_page" && names[3] == "config_first_menu_id")
                ApplyDirectory(sql);
            else if (DeviceRows.ContainsKey((table, names[3])))
                ApplyDeviceReference(sql, table, names[3]);
            else if (table == "config_child" && names[3] == "sort_no")
                ApplyChildSort(sql);
            else if (table == "config_button" && names[3] == "type")
                ApplyButtonType(sql);
            else if (PlatformRows.ContainsKey((table, names[3])))
                ApplyPlatformReference(sql, table, names[3]);
            else if (table == "config_column" && OptionRows.ContainsKey(names[3]))
                ApplyColumnOption(sql, names[3]);
            else if (legacyAuditTimeColumns.Contains((table, names[3])))
            {
                var columns = tables[table];
                var index = columns.FindIndex(column => column.Name == names[3]);
                var column = columns[index];
                columns[index] = column with { Type = "datetime(6)", Default = column.Default is null ? null : "CURRENT_TIMESTAMP(6)" };
            }
            else if ((table, names[3]) is ("config_column", "insert_user_name" or "update_manager_real_name")
                or ("yz_file_library", "name" or "update_user_name") or ("yz_admin_type", "insert_user_name")
                or ("yz_manager", "lock_ip") || legacyConfigurationCapacityColumns.Contains((table, names[3])))
            {
                var index = tables[table].FindIndex(column => column.Name == names[3]);
                var type = names[4].Trim().Split(' ')[0];
                var column = tables[table][index];
                tables[table][index] = column with { Type = type, ExplicitNullDefault = type != "text" && column.ExplicitNullDefault };
            }
            else throw new InvalidOperationException("出现超出接管范围的DDL。");
            if (Provider.Ddl == ChangeOtherTableAt) AddUnexpectedColumn();
        }

        internal string Definition(string name)
        {
            var columns = tables[name].Select(column =>
                $"`{column.Name}` {column.Type}" + (column.Charset is { } charset ? $" CHARACTER SET {charset} COLLATE {column.Collation}" : "") +
                (column.Nullable ? "" : " NOT NULL") + (column.Default is { } value
                    ? column.Extra == "DEFAULT_GENERATED" ? $" DEFAULT {value}" : $" DEFAULT '{value}'"
                    : column.ExplicitNullDefault ? " DEFAULT NULL" : "") +
                (column.Comment.Length == 0 ? "" : $" COMMENT '{column.Comment}'") +
                (name == "yz_manager" && column.Name == "password" ? " COLUMN_FORMAT DEFAULT" : ""));
            var definitions = columns.Append("PRIMARY KEY (`id`)");
            var indexedAudit = AuditSmallPageIndex && name == "config_column";
            if (indexedAudit) definitions = definitions.Append("KEY `legacy_audit_names` (`insert_user_name`,`update_manager_real_name`)");
            if (OptionsSmallPageIndex && name == "config_column")
                definitions = definitions.Append("KEY `legacy_config_options` (`is_copy`,`column_type`,`legacy_label`)");
            return $"CREATE TABLE `{name}` (\n  " + string.Join(",\n  ", definitions) +
                "\n) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci";
        }

        private DbDataReader? Read(string sql, DbParameterCollection parameters)
        {
            if (ReadChildSort(sql, parameters) is { } child) return child;
            if (ReadButtonType(sql, parameters) is { } button) return button;
            if (ReadPlatformReference(sql, parameters) is { } platform) return platform;
            if (ReadColumnOption(sql) is { } option) return option;
            if (ReadDeviceReference(sql, parameters) is { } device) return device;
            if (ReadDirectory(sql) is { } directory) return directory;
            if (sql.StartsWith("SELECT t.TABLE_TYPE,t.ENGINE", StringComparison.Ordinal))
            {
                var result = Table("table_type", "engine", "row_format", "maxlen", "page_size");
                var name = (string)parameters["@table"].Value!;
                if (tables.ContainsKey(name))
                    result.Rows.Add("BASE TABLE", "InnoDB", "Dynamic", 4, AuditSmallPageIndex || OptionsSmallPageIndex ? 4096 : 16384);
                return result.CreateDataReader();
            }
            if (sql.StartsWith("SELECT COLUMN_NAME,COLUMN_TYPE", StringComparison.Ordinal))
            {
                var result = Table("name", "type", "nullable", "key", "default", "extra", "logical", "charset", "collation", "comment", "maxlen");
                foreach (var column in tables[(string)parameters["@table"].Value!])
                    result.Rows.Add(column.Name, column.Type, column.Nullable ? "YES" : "NO", column.Name == "id" ? "PRI" : "",
                        (object?)column.Default ?? DBNull.Value, column.Extra, column.Type.Split('(')[0], (object?)column.Charset ?? DBNull.Value,
                        (object?)column.Collation ?? DBNull.Value, column.Comment, column.Charset is null ? DBNull.Value : 4);
                return result.CreateDataReader();
            }
            if (sql.StartsWith("SHOW CREATE TABLE ", StringComparison.Ordinal))
            {
                var name = sql.Split('`')[1];
                var result = Table("name", "ddl");
                result.Rows.Add(name, Definition(name));
                return result.CreateDataReader();
            }
            if (sql.StartsWith("SHOW INDEX FROM ", StringComparison.Ordinal))
            {
                var result = Table("Key_name", "Non_unique", "Seq_in_index", "Column_name", "Collation", "Sub_part", "Index_type", "Visible");
                result.Rows.Add("PRIMARY", 0, 1, "id", "A", DBNull.Value, "BTREE", "YES");
                if (AuditSmallPageIndex && sql.Split('`')[1] == "config_column")
                {
                    result.Rows.Add("legacy_audit_names", 1, 1, "insert_user_name", "A", DBNull.Value, "BTREE", "YES");
                    result.Rows.Add("legacy_audit_names", 1, 2, "update_manager_real_name", "A", DBNull.Value, "BTREE", "YES");
                }
                if (OptionsSmallPageIndex && sql.Split('`')[1] == "config_column")
                {
                    result.Rows.Add("legacy_config_options", 1, 1, "is_copy", "A", DBNull.Value, "BTREE", "YES");
                    result.Rows.Add("legacy_config_options", 1, 2, "column_type", "A", DBNull.Value, "BTREE", "YES");
                    result.Rows.Add("legacy_config_options", 1, 3, "legacy_label", "A", DBNull.Value, "BTREE", "YES");
                }
                return result.CreateDataReader();
            }
            return null;
        }

        private static DataTable Table(params string[] fields)
        {
            var table = new DataTable();
            foreach (var field in fields) table.Columns.Add(field, typeof(object));
            return table;
        }
    }
}
