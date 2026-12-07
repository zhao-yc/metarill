using System.Data.Common;
using System.Globalization;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>按原 INT 值和主键核对两列改型，覆盖宽度、复制默认值、NULL 和已转换后重试。</summary>
    [Fact]
    public async Task Yzp_column_options_preserve_signed_values_defaults_and_comments()
    {
        var fixture = new CutoverFixture(integerColumnOptions: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var options = Assert.IsAssignableFrom<IReadOnlyList<YzpCutoverColumnOptionReview>>(review.ColumnOptionText);
        Assert.Equal(new[] { "is_copy", "control_width" }, options.Select(item => item.Column));
        Assert.All(options, item =>
        {
            Assert.Equal((4, 1, 3), (item.RowCount, item.NullCount, item.NumberCount));
            Assert.Equal(item.BeforeSha256, item.ExpectedSha256);
        });
        Assert.Equal(new[]
        {
            "ALTER TABLE `config_column` MODIFY COLUMN `is_copy` varchar(50) NULL DEFAULT '0' COMMENT '复制', LOCK=EXCLUSIVE",
            "ALTER TABLE `config_column` MODIFY COLUMN `control_width` varchar(50) NULL COMMENT '控件宽度', LOCK=EXCLUSIVE",
        }, review.Plan.Changes.Where(change => change.Kind == "convertColumnOptionText").Select(change => change.Sql));
        Assert.DoesNotContain(review.Plan.Changes, change => change.Table == "config_column" && change.Sql.StartsWith("UPDATE ", StringComparison.Ordinal));
        Assert.Equal(0, fixture.Provider.Ddl);

        var result = await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.True(result.Succeeded);
        Assert.Equal(new string?[] { "0", "1", null, "2" }, fixture.OptionRows["is_copy"].Values);
        Assert.Equal(new string?[] { "-2147483648", "0", null, "2147483647" }, fixture.OptionRows["control_width"].Values);

        fixture.SetTextWidth();
        var retry = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Empty(retry.Plan.Changes);
        Assert.Null(retry.ColumnOptionText);
    }

    /// <summary>加锁后发现原值漂移即停止，保留两列的原结构。</summary>
    [Fact]
    public async Task Yzp_column_option_rejects_changed_value_before_ddl()
    {
        var fixture = new CutoverFixture(integerColumnOptions: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        fixture.OptionRows["is_copy"][3] = "1";

        var error = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Contains("必须重新预览", error.InnerException!.Message);
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Contains("`is_copy` int", fixture.Definition("config_column"));
    }

    private sealed partial class CutoverFixture
    {
        internal Dictionary<string, SortedDictionary<long, string?>> OptionRows { get; } = new()
        {
            ["is_copy"] = new() { [3] = "0", [4] = "1", [5] = null, [6] = "2" },
            ["control_width"] = new() { [3] = "-2147483648", [4] = "0", [5] = null, [6] = "2147483647" },
        };
        private bool optionsLocked;

        private void AddColumnOptions(bool legacy)
        {
            Field("config_column", "is_copy", "string", length: "50");
            Field("config_column", "control_width", "string", length: "50");
            var type = legacy ? "int" : "varchar(50)";
            tables["config_column"].Add(new("is_copy", type, Default: "0", Comment: "复制"));
            tables["config_column"].Add(new("control_width", type, Comment: "控件宽度"));
            if (!legacy) return;
            ConfigureNumericConversion(sql =>
            {
                if (sql != "LOCK TABLES `config_column` WRITE") return null;
                optionsLocked = true;
                return 0;
            });
        }

        private DbDataReader? ReadColumnOption(string sql)
        {
            foreach (var (column, rows) in OptionRows)
            {
                if (sql != $"SELECT CAST(id AS CHAR),CAST(`{column}` AS CHAR) FROM `config_column` ORDER BY id") continue;
                var data = Table("id", column);
                foreach (var (id, value) in rows)
                    data.Rows.Add(id.ToString(CultureInfo.InvariantCulture), (object?)value ?? DBNull.Value);
                return data.CreateDataReader();
            }
            return null;
        }

        private void ApplyColumnOption(string sql, string name)
        {
            Assert.True(optionsLocked);
            Assert.Contains("STRICT_ALL_TABLES", Provider.SqlMode);
            Assert.EndsWith(", LOCK=EXCLUSIVE", sql, StringComparison.Ordinal);
            var columns = tables["config_column"];
            var index = columns.FindIndex(column => column.Name == name);
            columns[index] = columns[index] with { Type = "varchar(50)", Charset = "utf8mb4", Collation = "utf8mb4_unicode_ci" };
        }

        internal void SetTextWidth()
        {
            OptionRows["control_width"][3] = "100%";
            var columns = tables["config_column"];
            var index = columns.FindIndex(column => column.Name == "control_width");
            columns[index] = columns[index] with { Default = "100%" };
        }
    }
}
