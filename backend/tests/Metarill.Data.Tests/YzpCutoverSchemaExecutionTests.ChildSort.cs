using System.Data.Common;
using System.Globalization;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>在同一事务式接管入口核对原值、父级内顺序、空串和改型后的重跑。</summary>
    [Fact]
    public async Task Yzp_child_sort_preserves_values_and_published_order()
    {
        var fixture = new CutoverFixture(textChildSort: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var order = Assert.IsType<YzpCutoverChildSortReview>(review.ChildSortOrder);
        Assert.Equal((7, 1, 1, 5), (order.RowCount, order.NullCount, order.EmptyCount, order.NumberCount));
        Assert.NotEqual(order.BeforeSha256, order.ExpectedSha256);
        Assert.Equal(64, order.OrderSha256.Length);
        Assert.Null(review.DeviceReferenceIds);
        Assert.Null(review.DirectoryIds);
        Assert.Equal("normalizeEmptyChildSortOrder", review.Plan.Changes[0].Kind);
        Assert.Equal("ALTER TABLE `config_child` MODIFY COLUMN `sort_no` int NULL DEFAULT -1 COMMENT '子页排序', LOCK=EXCLUSIVE",
            review.Plan.Changes[1].Sql);

        var result = await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.True(result.Succeeded);
        Assert.Equal(21, result.AppliedStatements);
        Assert.Equal(1, fixture.ChildSortCleanups);
        Assert.Null(fixture.ChildSortRows[6].Value);
        Assert.Equal("-2147483648", fixture.ChildSortRows[7].Value);
        Assert.Contains("`sort_no` int DEFAULT '-1' COMMENT '子页排序'", fixture.Definition("config_child"));
        var retry = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Empty(retry.Plan.Changes);
        Assert.Null(retry.ChildSortOrder);
    }

    /// <summary>不能精确对应现有整数协议的旧值停留在预览阶段。</summary>
    [Theory]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    [InlineData("01")]
    [InlineData(" 10")]
    [InlineData("1.0")]
    public async Task Yzp_child_sort_rejects_noncanonical_or_out_of_range_values(string value)
    {
        var fixture = new CutoverFixture(textChildSort: true);
        fixture.ChildSortRows[3] = (10, value);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
        Assert.Contains("不能无损转换为有符号 INT", error.Message);
        Assert.Equal(0, fixture.Provider.Ddl);
    }

    /// <summary>过滤掉已删除记录，活动父页面的字典序或空值顺序发生变化时拒绝。</summary>
    [Theory]
    [InlineData("2")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Yzp_child_sort_rejects_a_visible_order_change_for_either_legacy_case(string? value)
    {
        var fixture = new CutoverFixture(textChildSort: true);
        fixture.ChildSortRows[4] = (10, value);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
        Assert.Contains("会改变已有父页面下的子页顺序", error.Message);
        Assert.Equal(0, fixture.ChildSortCleanups);
        Assert.Equal(0, fixture.Provider.Ddl);
    }

    /// <summary>即使排序号未变，复核仍能发现父级漂移。改型后的回读差异记为已执行但未验收。</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public async Task Yzp_child_sort_binds_parent_order_during_the_locked_apply(bool afterDdl, int applied)
    {
        var fixture = new CutoverFixture(textChildSort: true)
        {
            ChildParentDriftAtLock = !afterDdl,
            ChildParentDriftAfterDdl = afterDdl,
        };
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var error = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Equal(applied, error.Result.AppliedStatements);
        Assert.Contains(afterDdl ? "回读" : "必须重新预览", error.InnerException!.Message);
    }

    private sealed partial class CutoverFixture
    {
        internal SortedDictionary<long, (long Parent, string? Value)> ChildSortRows { get; } = new()
        {
            [3] = (10, "10"), [4] = (10, "20"), [5] = (11, null), [6] = (12, ""),
            [7] = (13, "-2147483648"), [8] = (14, "0"), [9] = (15, "2147483647"),
        };
        internal bool ChildParentDriftAtLock { get; set; }
        internal bool ChildParentDriftAfterDdl { get; set; }
        internal int ChildSortCleanups { get; private set; }
        private int childLocks;

        private void AddChildSort(bool legacy)
        {
            Field("config_child", "sort_no", "int32");
            tables["config_child"].Add(new("parent_config_page_id", "bigint"));
            tables["config_child"].Add(new("delete_no", "datetime"));
            tables["config_child"].Add(legacy
                ? new("sort_no", "varchar(50)", Charset: "utf8mb4", Collation: "utf8mb4_general_ci", Default: "-1", Comment: "子页排序")
                : new("sort_no", "int"));
            if (!legacy) return;

            var priorScalar = Provider.SchemaScalar;
            var priorWrite = Provider.SchemaWrite;
            Provider.SchemaScalar = (sql, parameters) => priorScalar?.Invoke(sql, parameters) ?? (sql switch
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
                switch (sql)
                {
                    case "LOCK TABLES `config_child` WRITE":
                        if (++childLocks == 1 && ChildParentDriftAtLock) ChildSortRows[3] = (16, "10");
                        return 0;
                    case "UPDATE `config_child` SET `sort_no` = NULL WHERE OCTET_LENGTH(`sort_no`) = 0":
                        Assert.True(childLocks > 0);
                        var blanks = ChildSortRows.Where(row => row.Value.Value == "").Select(row => row.Key).ToArray();
                        foreach (var id in blanks) ChildSortRows[id] = (ChildSortRows[id].Parent, null);
                        ChildSortCleanups++;
                        return blanks.Length;
                    case "SET SESSION sql_mode=@mode":
                        Provider.SqlMode = (string)parameters["@mode"].Value!;
                        return 0;
                    default:
                        return priorWrite?.Invoke(sql, parameters) ??
                            (sql is "COMMIT" or "ROLLBACK" or "UNLOCK TABLES" or
                                "SET SESSION autocommit=0" or "SET SESSION autocommit=@value" ? 0 : null);
                }
            };
        }

        private DbDataReader? ReadChildSort(string sql, DbParameterCollection parameters)
        {
            if (sql.StartsWith("SELECT CAST(id AS CHAR),CAST(`sort_no` AS CHAR)", StringComparison.Ordinal))
            {
                var data = Table("id", "sort_no");
                foreach (var (id, row) in ChildSortRows)
                    data.Rows.Add(id.ToString(CultureInfo.InvariantCulture), (object?)row.Value ?? DBNull.Value);
                return data.CreateDataReader();
            }
            if (sql.StartsWith("SELECT CAST(`id` AS CHAR),CAST(`parent_config_page_id` AS CHAR)", StringComparison.Ordinal))
            {
                Assert.Contains("WHERE `delete_no` IS NULL", sql);
                var parent = ChildSortRows.OrderBy(row => row.Value.Parent);
                var ordered = sql.Contains("AS SIGNED", StringComparison.Ordinal)
                    ? parent.ThenBy(row => string.IsNullOrEmpty(row.Value.Value))
                        .ThenBy(row => int.TryParse(row.Value.Value, CultureInfo.InvariantCulture, out var sort) ? sort : 0)
                        .ThenBy(row => row.Key.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal)
                    : parent.ThenBy(row => row.Value.Value, StringComparer.Ordinal).ThenBy(row => row.Key);
                var data = Table("id", "parent_config_page_id");
                foreach (var (id, row) in ordered)
                    data.Rows.Add(id.ToString(CultureInfo.InvariantCulture), row.Parent.ToString(CultureInfo.InvariantCulture));
                return data.CreateDataReader();
            }
            if (sql.Contains("LOWER(EXTRA) LIKE '%on update%'", StringComparison.Ordinal) &&
                parameters["@table"].Value is "config_child")
                return Table("name").CreateDataReader();
            return null;
        }

        private void ApplyChildSort(string sql)
        {
            Assert.EndsWith(", LOCK=EXCLUSIVE", sql, StringComparison.Ordinal);
            Assert.Contains("STRICT_ALL_TABLES", Provider.SqlMode);
            var columns = tables["config_child"];
            var index = columns.FindIndex(value => value.Name == "sort_no");
            columns[index] = columns[index] with { Type = "int", Charset = null, Collation = null };
            if (ChildParentDriftAfterDdl) ChildSortRows[3] = (16, "10");
        }
    }
}
