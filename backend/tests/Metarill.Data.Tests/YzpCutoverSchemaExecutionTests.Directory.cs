using System.Data.Common;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    [Fact]
    public async Task Yzp_directory_conversion_reviews_empty_cells_and_preserves_exact_ids_and_comment()
    {
        var fixture = new CutoverFixture(textDirectory: true);
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var values = Assert.IsType<YzpCutoverDirectoryReview>(review.DirectoryIds);
        Assert.Equal((4L, 1L, 1L, 2L), (values.RowCount, values.NullCount, values.EmptyCount, values.IdCount));
        Assert.NotEqual(values.BeforeSha256, values.ExpectedSha256);
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.Cleanups);
        Assert.Contains("`update_time` = `update_time`", review.Plan.Changes[0].Sql);
        Assert.Contains("bigint NULL COMMENT '旧菜单'", review.Plan.Changes[1].Sql);

        var applied = await service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation);
        Assert.True(applied.Succeeded);
        Assert.Equal(review.Plan.Changes.Count, applied.AppliedStatements);
        Assert.Equal(2, fixture.DirectoryLocks);
        Assert.Equal(1, fixture.Cleanups);
        Assert.Equal(1, fixture.DirectoryCommits);
        Assert.Null(fixture.DirectoryRows[4]);
        Assert.Equal("9007199254740993", fixture.DirectoryRows[5]);
        Assert.Equal("9007199254740994", fixture.DirectoryRows[6]);
        Assert.Contains("bigint COMMENT '旧菜单'", fixture.Definition("config_custom_page"));
        Assert.Empty((await service.PreviewYzpCutoverAsync(fixture.Published)).Plan.Changes);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("0001")]
    [InlineData("9007199254740993.0")]
    [InlineData("9223372036854775808")]
    [InlineData("-1")]
    public async Task Yzp_directory_conversion_rejects_ambiguous_or_out_of_range_values(string invalid)
    {
        var fixture = new CutoverFixture(textDirectory: true);
        fixture.DirectoryRows[6] = invalid;
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.Cleanups);
    }

    [Theory]
    [InlineData("hidden-trigger")]
    [InlineData("trigger")]
    [InlineData("foreign-key")]
    public async Task Yzp_directory_conversion_rejects_unproved_normalization_dependencies(string dependency)
    {
        var fixture = new CutoverFixture(textDirectory: true);
        fixture.DirectoryGrants = dependency != "hidden-trigger";
        fixture.DirectoryTriggers = dependency == "trigger";
        fixture.DirectoryForeignKey = dependency == "foreign-key";
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewYzpCutoverAsync(fixture.Published));
        Assert.Equal(0, fixture.Provider.Ddl);
        Assert.Equal(0, fixture.Cleanups);
    }

    [Fact]
    public async Task Yzp_directory_conversion_rechecks_same_counts_and_changed_id_digest_under_lock()
    {
        var fixture = new CutoverFixture(textDirectory: true) { ChangeDirectoryAtFirstLock = true };
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var error = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Contains("预览后发生变化", error.InnerException!.Message);
        Assert.Equal(0, error.Result.AppliedStatements);
        Assert.Equal(0, fixture.Cleanups);
        Assert.Equal(0, fixture.Provider.Ddl);
    }

    [Fact]
    public async Task Yzp_directory_conversion_can_resume_after_normalization_but_not_confirm_wrong_readback()
    {
        var fixture = new CutoverFixture(textDirectory: true) { FailAttempt = 1 };
        using var session = Session(fixture.Provider);
        var service = new SchemaService(session, expectedServerUuid: fixture.Provider.Uuid);
        var review = await service.PreviewYzpCutoverAsync(fixture.Published);
        var failed = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(review.Plan, review.Confirmation));
        Assert.Equal(1, failed.Result.AppliedStatements);
        Assert.Null(fixture.DirectoryRows[4]);

        fixture.FailAttempt = null;
        fixture.ChangeDirectoryAfterDdl = true;
        var retry = await service.PreviewYzpCutoverAsync(fixture.Published);
        Assert.Equal(0, retry.DirectoryIds!.EmptyCount);
        Assert.NotEqual(review.Confirmation, retry.Confirmation);
        Assert.DoesNotContain(retry.Plan.Changes, change => change.Kind == "normalizeEmptyDirectoryIds");
        var wrong = await Assert.ThrowsAsync<SchemaApplyException>(() => service.ApplyYzpCutoverAsync(retry.Plan, retry.Confirmation));
        Assert.Contains("回读", wrong.InnerException!.Message);
        Assert.Equal(1, wrong.Result.AppliedStatements);
        Assert.Equal(1, fixture.Cleanups);
    }

    private sealed partial class CutoverFixture
    {
        internal SortedDictionary<long, string?> DirectoryRows { get; } =
            new() { [3] = null, [4] = "", [5] = "9007199254740993", [6] = "9007199254740994" };
        internal bool DirectoryGrants { get; set; } = true;
        internal bool DirectoryTriggers { get; set; }
        internal bool DirectoryForeignKey { get; set; }
        internal bool ChangeDirectoryAtFirstLock { get; set; }
        internal bool ChangeDirectoryAfterDdl { get; set; }
        internal int Cleanups { get; private set; }
        internal int DirectoryLocks { get; private set; }
        internal int DirectoryCommits { get; private set; }

        private void AddLegacyDirectory()
        {
            tables["config_custom_page"].Add(new("config_first_menu_id", "varchar(50)", Charset: "utf8mb4",
                Collation: "utf8mb4_bin", Default: "", Comment: "旧菜单"));
            tables["config_custom_page"].Add(new("update_time", "datetime"));
            Provider.SchemaScalar = (sql, _) => sql switch
            {
                "SELECT CURRENT_USER()" => "migration@localhost",
                "SELECT @@SESSION.autocommit" => 1,
                _ when sql.Contains("information_schema.KEY_COLUMN_USAGE", StringComparison.Ordinal) => DirectoryForeignKey ? 1 : 0,
                _ when sql.Contains("information_schema.USER_PRIVILEGES", StringComparison.Ordinal) => DirectoryGrants ? 1 : 0,
                _ when sql.Contains("information_schema.TRIGGERS", StringComparison.Ordinal) => DirectoryTriggers ? 1 : 0,
                _ => null,
            };
            Provider.SchemaWrite = WriteDirectory;
        }

        private int? WriteDirectory(string sql, DbParameterCollection parameters)
        {
            switch (sql)
            {
                case "LOCK TABLES `config_custom_page` WRITE":
                    if (++DirectoryLocks == 1 && ChangeDirectoryAtFirstLock) DirectoryRows[5] = "9007199254740995";
                    return 0;
                case "SET SESSION sql_mode=@mode":
                    Provider.SqlMode = (string)parameters["@mode"].Value!;
                    return 0;
                case "COMMIT":
                    DirectoryCommits++;
                    return 0;
                case "ROLLBACK" or "UNLOCK TABLES" or "SET SESSION autocommit=0" or "SET SESSION autocommit=@value":
                    return 0;
            }
            if (!sql.StartsWith("UPDATE `config_custom_page`", StringComparison.Ordinal)) return null;
            Assert.True(DirectoryLocks > 0);
            var ids = DirectoryRows.Where(row => row.Value == "").Select(row => row.Key).ToArray();
            foreach (var id in ids) DirectoryRows[id] = null;
            Cleanups++;
            return ids.Length;
        }

        private DbDataReader? ReadDirectory(string sql)
        {
            if (sql.StartsWith("SELECT CAST(id AS CHAR)", StringComparison.Ordinal))
            {
                var data = Table("id", "directory");
                foreach (var (id, value) in DirectoryRows)
                    data.Rows.Add(id.ToString(System.Globalization.CultureInfo.InvariantCulture), (object?)value ?? DBNull.Value);
                return data.CreateDataReader();
            }
            if (sql.Contains("LOWER(EXTRA) LIKE '%on update%'", StringComparison.Ordinal))
            {
                var data = Table("name");
                data.Rows.Add("update_time");
                return data.CreateDataReader();
            }
            return null;
        }

        private void ApplyDirectory(string sql)
        {
            Assert.EndsWith(", LOCK=EXCLUSIVE", sql, StringComparison.Ordinal);
            Assert.Contains("STRICT_ALL_TABLES", Provider.SqlMode);
            var columns = tables["config_custom_page"];
            var index = columns.FindIndex(column => column.Name == "config_first_menu_id");
            columns[index] = columns[index] with { Type = "bigint", Charset = null, Collation = null, Default = null };
            if (ChangeDirectoryAfterDdl) DirectoryRows[5] = "9007199254740995";
        }
    }
}
