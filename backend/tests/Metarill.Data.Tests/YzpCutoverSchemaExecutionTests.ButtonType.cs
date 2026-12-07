using System.Data.Common;
using System.Globalization;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>旧按钮值和默认值无损接续，新归属列允许 NULL，重复预览无需改动。</summary>
    [Fact]
    public async Task Yzp_button_type_and_owner_are_prepared_for_existing_buttons()
    {
        var fixture = new CutoverFixture(textButtonType: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var values = Assert.IsType<YzpCutoverButtonTypeReview>(review.ButtonType);
        Assert.Equal((5, 1, 1, 3), (values.RowCount, values.NullCount, values.EmptyCount, values.NumberCount));
        Assert.NotEqual(values.ExpectedSha256, values.BeforeSha256);
        Assert.Equal("normalizeEmptyButtonType", review.Plan.Changes[0].Kind);
        Assert.Equal("ALTER TABLE `config_button` MODIFY COLUMN `type` int NULL DEFAULT 1 COMMENT '按钮类型', LOCK=EXCLUSIVE",
            review.Plan.Changes[1].Sql);
        Assert.Contains(review.Plan.Changes, change => change is { Kind: "addColumn", Table: "config_button", Column: "config_custom_page_id" });
        Assert.Equal("", fixture.ButtonRows[7]);
        Assert.Equal(0, fixture.Provider.Ddl);

        var result = await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.True(result.Succeeded);
        Assert.Equal(22, result.AppliedStatements);
        Assert.Equal(new string?[] { "0", "1", "2", null, null }, fixture.ButtonRows.Values.ToArray());
        Assert.Contains("`config_custom_page_id` bigint", fixture.Definition("config_button"));
        Assert.Contains("`type` int DEFAULT '1' COMMENT '按钮类型'", fixture.Definition("config_button"));
        var retry = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Empty(retry.Plan.Changes);
        Assert.Null(retry.ButtonType);
    }

    /// <summary>预览拒绝无法无损改型的文本，已预览的有效值变化也不能被静默应用。</summary>
    [Theory]
    [InlineData("warn", false)]
    [InlineData("2147483648", false)]
    [InlineData("2", true)]
    public async Task Yzp_button_type_rejects_invalid_values_or_review_drift(string candidate, bool drift)
    {
        var fixture = new CutoverFixture(textButtonType: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        if (drift)
        {
            var review = await service.PreviewYzpCutoverAsync(fixture.Published);
            fixture.ButtonRows[3] = candidate;
            var error = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
            Assert.Contains("必须重新预览", error.InnerException!.Message);
        }
        else
        {
            fixture.ButtonRows[3] = candidate;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
            Assert.Contains("不能无损转换为有符号 INT", error.Message);
        }
        Assert.Equal("", fixture.ButtonRows[7]);
        Assert.Equal(0, fixture.Provider.Ddl);
    }

    private sealed partial class CutoverFixture
    {
        internal SortedDictionary<long, string?> ButtonRows { get; } = new() { [3] = "0", [4] = "1", [5] = "2", [6] = null, [7] = "" };
        private bool buttonsLocked;

        private void AddButtonType(bool legacy)
        {
            Field("config_button", "type", "int32");
            Field("config_button", "config_custom_page_id", "int64");
            tables["config_button"].Add(legacy
                ? new("type", "varchar(50)", Charset: "utf8mb4", Collation: "utf8mb4_general_ci", Default: "1", Comment: "按钮类型")
                : new("type", "int"));
            if (!legacy)
            {
                tables["config_button"].Add(new("config_custom_page_id", "bigint"));
                return;
            }

            ConfigureNumericConversion(sql =>
            {
                if (sql == "LOCK TABLES `config_button` WRITE")
                {
                    buttonsLocked = true;
                    return 0;
                }
                if (sql != "UPDATE `config_button` SET `type` = NULL WHERE OCTET_LENGTH(`type`) = 0") return null;
                Assert.True(buttonsLocked);
                var blanks = ButtonRows.Where(row => row.Value == "").Select(row => row.Key).ToArray();
                foreach (var id in blanks) ButtonRows[id] = null;
                return blanks.Length;
            });
        }

        private DbDataReader? ReadButtonType(string sql, DbParameterCollection parameters)
        {
            if (sql.StartsWith("SELECT CAST(id AS CHAR),CAST(`type` AS CHAR) FROM `config_button`", StringComparison.Ordinal))
            {
                var data = Table("id", "type");
                foreach (var (id, value) in ButtonRows)
                    data.Rows.Add(id.ToString(CultureInfo.InvariantCulture), (object?)value ?? DBNull.Value);
                return data.CreateDataReader();
            }
            if (sql.Contains("LOWER(EXTRA) LIKE '%on update%'", StringComparison.Ordinal) &&
                parameters["@table"].Value is "config_button")
                return Table("name").CreateDataReader();
            return null;
        }

        private void ApplyButtonType(string sql)
        {
            Assert.True(buttonsLocked);
            Assert.EndsWith(", LOCK=EXCLUSIVE", sql, StringComparison.Ordinal);
            Assert.Contains("STRICT_ALL_TABLES", Provider.SqlMode);
            var columns = tables["config_button"];
            var index = columns.FindIndex(column => column.Name == "type");
            columns[index] = columns[index] with { Type = "int", Charset = null, Collation = null };
        }

        // 改型共用严格会话，同表多个列的模拟读取都要收到加锁通知。
        private void ConfigureNumericConversion(Func<string, int?> tableWrite)
        {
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
                if (sql == "SET SESSION sql_mode=@mode")
                {
                    Provider.SqlMode = (string)parameters["@mode"].Value!;
                    return 0;
                }
                var handled = tableWrite(sql);
                if (sql.StartsWith("LOCK TABLES ", StringComparison.Ordinal))
                    return priorWrite?.Invoke(sql, parameters) ?? handled;
                return handled ?? priorWrite?.Invoke(sql, parameters) ??
                    (sql is "COMMIT" or "ROLLBACK" or "UNLOCK TABLES" or
                        "SET SESSION autocommit=0" or "SET SESSION autocommit=@value" ? 0 : null);
            };
        }
    }
}
