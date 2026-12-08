using System.Data.Common;
using System.Data;
using System.Globalization;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>已安装基础表时，仍要挡住剩余的旧长关联列，直到原结构计划执行完成。</summary>
    [Theory]
    [InlineData("config_page", "config_table_id")]
    [InlineData("yz_project", "yz_yzp_version_id")]
    public async Task Yzp_template_switch_requires_the_entire_structure_plan_to_be_finished(string table, string column)
    {
        var fixture = new CutoverFixture(textPlatformReferences: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var initial = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.True((await service.ApplyYzpCutoverAsync(initial.Plan, initial.Confirmation)).Succeeded);
        var menu = MySqlSchemaPlanner.Compile(fixture.Published, session.Options.ExpectedDatabase).Tables
            .Single(candidate => candidate.Name == "config_menu");
        DatabaseSchema foundations = new(session.Options.ExpectedDatabase, [menu]);
        await VerifyAsync(switching: true);

        fixture.SetExistingColumnType(table, column, "varchar(50)");
        await VerifyAsync(switching: false);
        var writes = fixture.Provider.Ddl;
        var commits = fixture.Provider.Commits;
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyAsync(switching: true));
        Assert.Contains($"{table}.{column}", failure.Message, StringComparison.Ordinal);
        Assert.Equal(writes, fixture.Provider.Ddl);
        Assert.Equal(commits, fixture.Provider.Commits);

        var remainder = await service.PreviewYzpCutoverAsync(fixture.Published);
        var conversion = Assert.Single(remainder.Plan.Changes, change => change.Kind == "convertPlatformReferenceId");
        Assert.Equal((table, column), (conversion.Table, conversion.Column));
        Assert.True((await service.ApplyYzpCutoverAsync(remainder.Plan, remainder.Confirmation)).Succeeded);
        await VerifyAsync(switching: true);
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);

        async Task VerifyAsync(bool switching)
        {
            await using var connection = fixture.Provider.CreateConnection(session.Options);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.Serializable);
            await service.VerifyYzpCutoverFoundationsAsync(transaction, foundations, default, switching ? fixture.Published : null);
        }
    }

    /// <summary>平台旧引用和子页排序号可一起改型，保留长 ID、可空性及原注释。</summary>
    [Fact]
    public async Task Yzp_platform_references_preserve_bigint_precision_and_required_columns()
    {
        var fixture = new CutoverFixture(textPlatformReferences: true, textChildSort: true);
        var childIds = fixture.PlatformRows[("config_child", "child_config_page_id")];
        foreach (var id in fixture.ChildSortRows.Keys)
            childIds.TryAdd(id, null);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var references = Assert.IsAssignableFrom<IReadOnlyList<YzpCutoverReferenceReview>>(review.PlatformReferenceIds);
        Assert.Equal(21, references.Count);
        var version = Assert.Single(references, reference => reference.Table == "yz_project");
        Assert.Equal("yz_yzp_version_id", version.Column);
        Assert.Equal((3, 0, 1, 2), (version.Values.RowCount, version.Values.NullCount, version.Values.EmptyCount, version.Values.IdCount));
        var child = Assert.Single(references, reference => reference.Table == "config_child");
        Assert.Equal("child_config_page_id", child.Column);
        Assert.Equal((7, 4, 1, 2), (child.Values.RowCount, child.Values.NullCount, child.Values.EmptyCount, child.Values.IdCount));
        var sort = Assert.IsType<YzpCutoverChildSortReview>(review.ChildSortOrder);
        Assert.Equal((7, 1, 1, 5), (sort.RowCount, sort.NullCount, sort.EmptyCount, sort.NumberCount));
        Assert.Equal(17, review.Plan.Changes.Count(change => change.Kind == "normalizeEmptyPlatformReferenceIds"));
        Assert.Equal(4, review.Plan.Changes.Count(change => change.Kind == "convertPlatformReferenceId" &&
            change.Sql.Contains("bigint NOT NULL", StringComparison.Ordinal)));
        Assert.All(references, reference => Assert.Equal(2, reference.Values.IdCount));
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal("", fixture.PlatformRows[("config_page", "parent_config_page_id")][5]);

        var applied = await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.True(applied.Succeeded);
        Assert.Equal(61, applied.AppliedStatements);
        Assert.Contains("`yz_yzp_version_id` bigint COMMENT '原配置引用'", fixture.Definition("yz_project"));
        Assert.Contains("`config_index_id` bigint NOT NULL COMMENT '原配置引用'", fixture.Definition("config_index_column"));
        Assert.Contains("`insert_user_name` varchar(100)", fixture.Definition("yz_admin_type"));
        Assert.Contains("`update_user_name` varchar(100)", fixture.Definition("yz_admin_type"));
        Assert.All(fixture.PlatformRows.Values, values =>
        {
            Assert.Equal("9007199254740993", values[3]);
            Assert.Equal("9223372036854775807", values[4]);
            Assert.DoesNotContain("", values.Values);
        });
        var retry = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Empty(retry.Plan.Changes);
        Assert.Null(retry.PlatformReferenceIds);
    }

    /// <summary>旧必填引用含空串时暂停预审，任何列都不进入写入。</summary>
    [Fact]
    public async Task Yzp_platform_required_reference_rejects_empty_before_changes()
    {
        var fixture = new CutoverFixture(textPlatformReferences: true);
        fixture.PlatformRows[("config_index_column", "config_index_id")][3] = "";
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
        Assert.Contains("config_index_column.config_index_id", error.Message);
        Assert.Contains("必填列", error.Message);
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal("", fixture.PlatformRows[("config_page", "parent_config_page_id")][5]);
    }

    private sealed partial class CutoverFixture
    {
        internal Dictionary<(string Table, string Column), SortedDictionary<long, string?>> PlatformRows { get; } = [];
        private string? lockedPlatformTable;

        private void AddPlatformReferences(bool legacy)
        {
            foreach (var reference in YzpCutoverSchema.PlatformReferences)
            {
                Field(reference.Table, reference.Column, "int64", required: !reference.Nullable);
                var oldType = reference.Column == "config_index_id" ? "varchar(64)" : "varchar(50)";
                tables[reference.Table].Add(legacy
                    ? new(reference.Column, oldType, reference.Nullable, Charset: "utf8mb4", Collation: "utf8mb4_bin", Comment: "原配置引用")
                    : new(reference.Column, "bigint", reference.Nullable));
                if (!legacy) continue;
                var values = new SortedDictionary<long, string?> { [3] = "9007199254740993", [4] = "9223372036854775807" };
                if (reference.Nullable) values[5] = "";
                PlatformRows.Add((reference.Table, reference.Column), values);
            }
            foreach (var field in new[] { "insert_user_name", "update_user_name" })
            {
                Field("yz_admin_type", field, "string", length: "100");
                if (!legacy) tables["yz_admin_type"].Add(new(field, "varchar(100)"));
            }
            if (legacy) ConfigureNumericConversion(WritePlatformReference);
        }

        private int? WritePlatformReference(string sql)
        {
            if (sql.StartsWith("LOCK TABLES `", StringComparison.Ordinal))
            {
                var table = sql.Split('`')[1];
                if (!PlatformRows.Keys.Any(entry => entry.Table == table)) return null;
                lockedPlatformTable = table;
                return 0;
            }
            if (!sql.StartsWith("UPDATE `", StringComparison.Ordinal)) return null;
            var names = sql.Split('`');
            if (!PlatformRows.TryGetValue((names[1], names[3]), out var rows)) return null;
            Assert.Equal(lockedPlatformTable, names[1]);
            Assert.Contains($"OCTET_LENGTH(`{names[3]}`) = 0", sql);
            var blanks = rows.Where(row => row.Value == "").Select(row => row.Key).ToArray();
            foreach (var key in blanks) rows[key] = null;
            return blanks.Length;
        }

        private DbDataReader? ReadPlatformReference(string sql, DbParameterCollection parameters)
        {
            if (sql.StartsWith("SELECT CAST(id AS CHAR)", StringComparison.Ordinal))
            {
                var parts = sql.Split('`');
                if (!PlatformRows.TryGetValue((parts[3], parts[1]), out var rows)) return null;
                var data = Table("id", "value");
                foreach (var (id, value) in rows)
                    data.Rows.Add(id.ToString(CultureInfo.InvariantCulture), (object?)value ?? DBNull.Value);
                return data.CreateDataReader();
            }
            if (sql.Contains("LOWER(EXTRA) LIKE '%on update%'", StringComparison.Ordinal) &&
                PlatformRows.Keys.Any(entry => entry.Table == (string)parameters["@table"].Value!))
                return Table("name").CreateDataReader();
            return null;
        }

        private void ApplyPlatformReference(string sql, string table, string column)
        {
            Assert.Equal(lockedPlatformTable, table);
            Assert.EndsWith(", LOCK=EXCLUSIVE", sql, StringComparison.Ordinal);
            Assert.Contains("STRICT_ALL_TABLES", Provider.SqlMode);
            var columns = tables[table];
            var index = columns.FindIndex(value => value.Name == column);
            columns[index] = columns[index] with { Type = "bigint", Charset = null, Collation = null };
        }
    }
}
