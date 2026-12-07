using System.Data.Common;
using System.Globalization;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>四个原绑定分表执行。保持高位 ID、交叉引用及 Token 列定义，支持重复预览。</summary>
    [Fact]
    public async Task Yzp_device_references_convert_only_the_approved_columns()
    {
        var fixture = new CutoverFixture(textDirectory: true, textDevices: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.NotNull(review.DirectoryIds);
        Assert.Equal(4, review.DeviceReferenceIds!.Count);
        Assert.All(review.DeviceReferenceIds, entry =>
        {
            Assert.Equal((4L, 1L, 1L, 2L), (entry.Values.RowCount, entry.Values.NullCount, entry.Values.EmptyCount, entry.Values.IdCount));
            Assert.NotEqual(entry.Values.BeforeSha256, entry.Values.ExpectedSha256);
        });
        Assert.Equal(4, review.Plan.Changes.Count(change => change.Kind == YzpCutoverSchema.DeviceReferenceConversion));
        Assert.Equal(4, review.Plan.Changes.Count(change => change.Kind == YzpCutoverSchema.DeviceReferenceNormalization));
        Assert.DoesNotContain(review.Plan.Changes, change => change.Kind.Contains("Device", StringComparison.Ordinal) &&
            change.Sql.Contains("token", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.DeviceCleanups);

        var applied = await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.True(applied.Succeeded);
        Assert.Equal(review.Plan.Changes.Count, applied.AppliedStatements);
        Assert.Equal(6, fixture.DeviceLocks);
        Assert.Equal(4, fixture.DeviceCleanups);
        Assert.All(fixture.DeviceRows.Values, rows =>
            Assert.Equal(new string?[] { null, null, "9007199254740993", "9223372036854775807" }, rows.Values));
        var device = fixture.Definition("yz_manager_devices");
        Assert.Contains("token` varchar(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin COMMENT '原设备凭据'", device);
        Assert.Contains("yz_manager_id` bigint DEFAULT '9007199254740993' COMMENT '原绑定'", device);
        var retry = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Null(retry.DeviceReferenceIds);
        Assert.Empty(retry.Plan.Changes);
    }

    /// <summary>无法无损转换的引用在预览阶段阻止整个计划，空值清理不得依赖隐式转换。</summary>
    [Theory]
    [InlineData("yz_manager_devices", "yz_manager_id", "01")]
    [InlineData("yz_manager_devices_project", "yz_manager_id", " ")]
    [InlineData("yz_manager_devices_project", "yz_manager_devices_id", "9223372036854775808")]
    [InlineData("yz_manager_devices_project", "yz_project_id", "0")]
    public async Task Yzp_device_references_reject_ambiguous_legacy_ids(string table, string column, string invalid)
    {
        var fixture = new CutoverFixture(textDevices: true);
        fixture.DeviceRows[(table, column)][6] = invalid;
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
        Assert.Contains($"{table}.{column}", failure.Message);
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.DeviceCleanups);
    }

    [Fact]
    public async Task Yzp_device_reference_plan_rejects_same_count_drift_at_first_lock()
    {
        var fixture = new CutoverFixture(textDevices: true) { ChangeDeviceAtFirstLock = true };
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var failure = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Contains("预览后发生变化", failure.InnerException!.Message);
        Assert.Equal(0, failure.Result.AppliedStatements);
        Assert.Equal(0, fixture.Provider.Ddl);
    }

    [Fact]
    public async Task Yzp_device_reference_plan_resumes_after_one_column_and_the_next_cleanup_commit()
    {
        var fixture = new CutoverFixture(textDevices: true) { FailAttempt = 2 };
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var failure = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Equal(3, failure.Result.AppliedStatements);
        var retry = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Equal(3, retry.DeviceReferenceIds!.Count);
        Assert.Equal(0, retry.DeviceReferenceIds.First().Values.EmptyCount);
        Assert.Equal(2, retry.Plan.Changes.Count(change => change.Kind == YzpCutoverSchema.DeviceReferenceNormalization));
        await service.ApplyYzpCutoverAsync(retry.Plan, retry.Confirmation);
        Assert.Equal(4, fixture.DeviceCleanups);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    [Fact]
    public async Task Yzp_device_reference_plan_checks_an_earlier_column_after_the_last_relock()
    {
        var fixture = new CutoverFixture(textDevices: true) { ChangeEarlierDeviceReferenceAfterDdl = true };
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var failure = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Contains("yz_manager_devices_project.yz_manager_id", failure.InnerException!.Message);
        Assert.Contains("回读", failure.InnerException.Message);
        Assert.Equal(8, failure.Result.AppliedStatements);
    }

    private sealed partial class CutoverFixture
    {
        internal Dictionary<(string Table, string Column), SortedDictionary<long, string?>> DeviceRows { get; } = [];
        internal bool ChangeDeviceAtFirstLock { get; set; }
        internal bool ChangeEarlierDeviceReferenceAfterDdl { get; set; }
        internal int DeviceLocks { get; private set; }
        internal int DeviceCleanups { get; private set; }

        private void AddDeviceReferences(bool legacy)
        {
            foreach (var reference in YzpCutoverSchema.LegacyReferences.Where(reference => reference != YzpCutoverSchema.DirectoryReference))
            {
                Field(reference.Table, reference.Column, "int64");
                var isDeviceOwner = reference.Table == "yz_manager_devices";
                tables[reference.Table].Add(legacy
                    ? new(reference.Column, "varchar(50)", Charset: "utf8mb4", Collation: "utf8mb4_bin",
                        Default: isDeviceOwner ? "9007199254740993" : "", Comment: "原绑定")
                    : new(reference.Column, "bigint", Comment: "原绑定"));
                if (legacy) DeviceRows[(reference.Table, reference.Column)] =
                    new() { [3] = null, [4] = "", [5] = "9007199254740993", [6] = "9223372036854775807" };
            }
            tables["yz_manager_devices"].Add(new("token", "varchar(500)", Charset: "utf8mb4", Collation: "utf8mb4_bin", Comment: "原设备凭据"));
            tables["yz_manager_devices_project"].Add(new("update_time", "datetime"));
        }

        private void ConfigureDeviceReferences()
        {
            var oldScalar = Provider.SchemaScalar;
            var oldWrite = Provider.SchemaWrite;
            Provider.SchemaScalar = (sql, parameters) => oldScalar?.Invoke(sql, parameters) ?? (sql switch
            {
                "SELECT CURRENT_USER()" => "migration@localhost",
                "SELECT @@SESSION.autocommit" => 1,
                _ when sql.Contains("information_schema.KEY_COLUMN_USAGE", StringComparison.Ordinal) => 0,
                _ when sql.Contains("information_schema.USER_PRIVILEGES", StringComparison.Ordinal) => 1,
                _ when sql.Contains("information_schema.TRIGGERS", StringComparison.Ordinal) => 0,
                _ => null,
            });
            Provider.SchemaWrite = (sql, parameters) =>
            {
                if (sql.StartsWith("LOCK TABLES `yz_manager_devices", StringComparison.Ordinal))
                {
                    if (++DeviceLocks == 1 && ChangeDeviceAtFirstLock)
                        DeviceRows[("yz_manager_devices", "yz_manager_id")][5] = "9007199254740994";
                    return 0;
                }
                if (sql.StartsWith("UPDATE `yz_manager_devices", StringComparison.Ordinal))
                {
                    Assert.True(DeviceLocks > 0);
                    var names = sql.Split('`');
                    var rows = DeviceRows[(names[1], names[3])];
                    Assert.Contains($"OCTET_LENGTH(`{names[3]}`) = 0", sql);
                    if (names[1] == "yz_manager_devices_project") Assert.Contains("`update_time` = `update_time`", sql);
                    var ids = rows.Where(row => row.Value == "").Select(row => row.Key).ToArray();
                    foreach (var id in ids) rows[id] = null;
                    DeviceCleanups++;
                    return ids.Length;
                }
                if (oldWrite?.Invoke(sql, parameters) is int written) return written;
                if (sql == "SET SESSION sql_mode=@mode")
                {
                    Provider.SqlMode = (string)parameters["@mode"].Value!;
                    return 0;
                }
                return sql is "COMMIT" or "ROLLBACK" or "UNLOCK TABLES" or "SET SESSION autocommit=0" or "SET SESSION autocommit=@value"
                    ? 0 : null;
            };
        }

        private DbDataReader? ReadDeviceReference(string sql, DbParameterCollection parameters)
        {
            if (sql.StartsWith("SELECT CAST(id AS CHAR)", StringComparison.Ordinal))
            {
                var names = sql.Split('`');
                if (!DeviceRows.TryGetValue((names[3], names[1]), out var rows)) return null;
                var data = Table("id", "value");
                foreach (var (id, value) in rows)
                    data.Rows.Add(id.ToString(CultureInfo.InvariantCulture), (object?)value ?? DBNull.Value);
                return data.CreateDataReader();
            }
            if (sql.Contains("LOWER(EXTRA) LIKE '%on update%'", StringComparison.Ordinal) &&
                parameters["@table"].Value is string table && table.StartsWith("yz_manager_devices", StringComparison.Ordinal))
            {
                var data = Table("name");
                if (table == "yz_manager_devices_project") data.Rows.Add("update_time");
                return data.CreateDataReader();
            }
            return null;
        }

        private void ApplyDeviceReference(string sql, string table, string column)
        {
            Assert.EndsWith(", LOCK=EXCLUSIVE", sql, StringComparison.Ordinal);
            Assert.Contains("STRICT_ALL_TABLES", Provider.SqlMode);
            var columns = tables[table];
            var index = columns.FindIndex(value => value.Name == column);
            var old = columns[index];
            columns[index] = old with { Type = "bigint", Charset = null, Collation = null,
                Default = string.IsNullOrEmpty(old.Default) ? null : old.Default };
            if (ChangeEarlierDeviceReferenceAfterDdl && table == "yz_manager_devices_project" && column == "yz_project_id")
                DeviceRows[(table, "yz_manager_id")][5] = "9007199254740994";
        }
    }
}
