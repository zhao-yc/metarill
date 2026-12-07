using System.Text.Json;
using Metarill.Cli;
using Xunit;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverLegacyMetadata;

namespace Metarill.Metadata.Tests;

public sealed partial class YzpCutoverWriteTests
{
    private const long ExactId = 9007199254740993;

    [Fact]
    public async Task Backfill_keeps_the_legacy_contract_and_inserts_only_missing_markers_in_one_transaction()
    {
        var plan = Create(switchTemplateVersion: true, backfillLegacyMetadata: true);
        var source = LegacyFixture();
        var target = new MemoryTarget(plan) { Template = new(OldV8Version, "v8"), LegacyMetadata = source };

        var preview = await PreviewAsync(plan, Database, target, default);
        Assert.True(preview.BackfillLegacyMetadata);
        Assert.NotNull(preview.Changes.ProjectVersion);
        var changes = preview.Changes.MetadataBackfills;
        Assert.Equal(6, changes.Count);
        Assert.Equal("string", changes[0].To["logical_type"]);
        Assert.Equal("int32", changes[1].To["logical_type"]);
        Assert.Equal("decimal", changes[2].To["logical_type"]);
        Assert.Equal(4, changes[2].To["scale"]);
        Assert.DoesNotContain("precision", changes[2].To.Keys);
        Assert.Equal("101", changes[3].To["yz_project_id"]);
        Assert.Equal(0, changes[4].To["is_unique"]);
        Assert.Equal(1, changes[5].To["is_unique"]);
        using var receipt = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(preview, YzpCutoverDataCommand.Json));
        Assert.Equal("9007199254740993", receipt.RootElement.GetProperty("changes").GetProperty("metadataBackfills")[0].GetProperty("id").GetString());
        Assert.Equal(0, target.Writes);

        var ordinary = await PreviewAsync(Create(switchTemplateVersion: true), Database, target, default);
        Assert.Empty(ordinary.Changes.MetadataBackfills);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, target, ReviewDigest(ordinary), default));
        Assert.Equal(0, target.Writes);
        await ApplyAsync(plan, Database, target, ReviewDigest(preview), default);
        Assert.Equal(1, target.Commits);
        Assert.Equal(source.Columns[^1], target.LegacyMetadata!.Columns[^1]);
        Assert.Equal(14, target.LegacyMetadata.Columns[2].Precision);
        Assert.Equal(4, target.LegacyMetadata.Columns[2].Scale);
        Assert.True((await PreviewAsync(plan, Database, target, default)).Changes.Empty);
    }

    [Theory]
    [InlineData("old-evidence")]
    [InlineData("mid-write")]
    [InlineData("valid-but-wrong-readback")]
    public async Task Backfill_rejects_evidence_drift_failures_and_wrong_readback_without_committing(string scenario)
    {
        var plan = Create(switchTemplateVersion: true, backfillLegacyMetadata: true);
        var source = LegacyFixture();
        var target = new MemoryTarget(plan) { Template = new(OldV8Version, "v8"), LegacyMetadata = source };
        var review = await PreviewAsync(plan, Database, target, default);
        if (scenario == "old-evidence")
            target.LegacyMetadata = source with { Columns = [source.Columns[0] with { Physical = "varchar" }, .. source.Columns.Skip(1)] };
        target.FailAt = scenario == "mid-write" ? 13 : null;
        target.ChangeIndexReadback = scenario == "valid-but-wrong-readback";

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, target, ReviewDigest(review), default));
        Assert.Equal(0, target.Commits);
        Assert.Empty(target.Grants);
        Assert.Null(target.LegacyMetadata!.Columns[0].Logical);
        Assert.Equal(OldV8Version, target.Template!.Value);
        if (scenario == "old-evidence") Assert.Equal(0, target.Writes);
    }

    [Fact]
    public void Blank_type_uses_only_an_explicit_published_type_of_the_same_field_identity()
    {
        var published = ReadPublishedTypes(Bytes("""
            {"configColumns":[
                {"id":"9007199254740993","configTableId":"103","columnName":"code_id","yzProjectId":"101","logicalType":"string"},
                {"id":"9007199254740994","configTableId":"103","columnName":"tag_id","yzProjectId":"101"},
                {"id":"9007199254740995","configTableId":"103","columnName":"amount","yzProjectId":"202","logicalType":"decimal"}
            ]}
            """), "101");
        Assert.Single(published);
        var field = LegacyFixture().Columns[0] with { Physical = "" };
        Assert.Equal("string", Assert.Single(YzpCutoverLegacyMetadata.Compare("101", published, new([field], [], []))).To["logical_type"]);
        foreach (var different in new[] { field with { Id = ExactId + 1 }, field with { Table = 203 }, field with { Name = "other_id" } })
            Assert.Throws<InvalidOperationException>(() => YzpCutoverLegacyMetadata.Compare("101", published, new([different], [], [])));
    }

    [Fact]
    public void Platform_type_uses_observed_storage_when_legacy_control_disagrees()
    {
        var types = new Dictionary<(long, long, string), string> { [(103, ExactId, "code_id")] = "int64" };
        var field = LegacyFixture().Columns[0];
        Assert.Throws<InvalidOperationException>(() => YzpCutoverLegacyMetadata.Compare("101", types, new([field], [], [])));
        var proven = field with { Observed = new("bigint", "bigint") };
        Assert.Equal("int64", Assert.Single(YzpCutoverLegacyMetadata.Compare("101", types, new([proven], [], []))).To["logical_type"]);
        var decimalField = new Column(ExactId, 103, "amount", "decimal", "", null, null, null, new("decimal", "decimal(22,7)"), Project: "101");
        var amount = Assert.Single(YzpCutoverLegacyMetadata.Compare("101", types, new([decimalField], [], [])));
        Assert.Equal(22, amount.To["precision"]);
        Assert.Equal(7, amount.To["scale"]);
    }

    /// <summary>物理改型完成后匹配同一旧排序字段，旧文本控件声明不必改写。</summary>
    [Fact]
    public void Platform_child_sort_metadata_backfill_requires_observed_int()
    {
        const long table = 1679390851269271554;
        const long id = 1679391146179174402;
        var types = new Dictionary<(long, long, string), string> { [(table, id, "sort_no")] = "int32" };
        var field = new Column(id, table, "sort_no", "nvarchar", "50", null, null, null, new("varchar", "varchar(50)"), Project: "101");
        Assert.Throws<InvalidOperationException>(() => Compare("101", types, new([field], [], [])));

        var afterDdl = field with { Observed = new("int", "int") };
        var change = Assert.Single(Compare("101", types, new([afterDdl], [], [])));
        Assert.Equal("1679391146179174402", change.Id);
        Assert.Equal("logical_type", Assert.Single(change.To).Key);
        Assert.Equal("int32", change.To["logical_type"]);
        Assert.Empty(Compare("101", types, new([afterDdl with { Logical = "int32" }], [], [])));
    }

    [Theory]
    [InlineData("unknown-physical")]
    [InlineData("contradictory-physical")]
    [InlineData("missing-length")]
    [InlineData("conflicting-precision")]
    [InlineData("page-project")]
    [InlineData("index-type")]
    [InlineData("index-marker")]
    public async Task Backfill_refuses_unresolved_source_metadata_before_writes(string scenario)
    {
        var plan = Create(switchTemplateVersion: true, backfillLegacyMetadata: true);
        var source = LegacyFixture();
        source = scenario switch
        {
            "unknown-physical" => source with { Columns = [source.Columns[0] with { Physical = "geometry" }] },
            "contradictory-physical" => source with { Columns = [source.Columns[2] with { Observed = new("decimal", "decimal(14,2)") }] },
            "missing-length" => source with { Columns = [source.Columns[2] with { Length = null }] },
            "conflicting-precision" => source with { Columns = [source.Columns[2] with { Precision = 5 }] },
            "page-project" => source with { PageFields = [new(ExactId, 104, "202")] },
            "index-type" => source with { Indexes = [new(ExactId, 103, "FULLTEXT", null)] },
            _ => source with { Indexes = [new(ExactId, 103, "UNIQUE", 2)] },
        };
        var target = new MemoryTarget(plan) { Template = new(OldV8Version, "v8"), LegacyMetadata = source };
        await Assert.ThrowsAsync<InvalidOperationException>(() => PreviewAsync(plan, Database, target, default));
        Assert.Equal(0, target.Writes);
    }

    /// <summary>旧字段在逻辑类型透传或已回填的情况下仍补项目，索引字段与其父索引使用同一父表。</summary>
    [Fact]
    public async Task Parent_projects_are_preserved_across_field_and_index_reads()
    {
        var plan = Create(switchTemplateVersion: true, backfillLegacyMetadata: true);
        var snapshot = LegacyOwnership();
        var target = new MemoryTarget(plan) { Template = new(OldV8Version, "v8"), LegacyMetadata = snapshot };
        var review = await PreviewAsync(plan, Database, target, default);
        var updates = review.Changes.MetadataBackfills;
        Assert.Equal(["config_column", "config_index", "config_index_column"], updates.Select(update => update.Table).ToArray());
        Assert.All(updates, row => Assert.Equal("101", Assert.Single(row.To).Value));
        Assert.Equal("103", updates[0].From["config_table_id"]);
        Assert.Equal("9007199254740993", updates[2].From["config_column_id"]);
        await ApplyAsync(plan, Database, target, ReviewDigest(review), default);
        Assert.Equal(1, target.Commits);
        Assert.Equal("101", target.LegacyMetadata!.Columns[0].Project);
        Assert.Equal("101", target.LegacyMetadata.Indexes[0].Project);
        Assert.Equal("101", target.LegacyMetadata.IndexFields![0].Project);
        Assert.True((await PreviewAsync(plan, Database, target, default)).Changes.Empty);
    }

    /// <summary>跨项目值与另一表的索引字段不得被重新归属。审核后父级变化停止执行。</summary>
    [Theory]
    [InlineData("column-project")]
    [InlineData("index-project")]
    [InlineData("index-field-project")]
    [InlineData("index-field-table")]
    [InlineData("parent-drift")]
    public async Task Parent_project_backfill_stops_when_legacy_relationships_conflict(string scenario)
    {
        var plan = Create(backfillLegacyMetadata: true);
        var snapshot = LegacyOwnership();
        var target = new MemoryTarget(plan) { LegacyMetadata = snapshot };
        var review = await PreviewAsync(plan, Database, target, default);
        target.LegacyMetadata = scenario switch
        {
            "column-project" => snapshot with { Columns = [snapshot.Columns[0] with { Project = "202" }] },
            "index-project" => snapshot with { Indexes = [snapshot.Indexes[0] with { Project = "202" }] },
            "index-field-project" => snapshot with { IndexFields = [snapshot.IndexFields![0] with { Project = "202" }] },
            "index-field-table" => snapshot with { IndexFields = [snapshot.IndexFields![0] with { Table = 203 }] },
            _ => snapshot with { Columns = [snapshot.Columns[0] with { Table = 203 }],
                Indexes = [snapshot.Indexes[0] with { Table = 203 }], IndexFields = [snapshot.IndexFields![0] with { Table = 203 }] },
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, target, ReviewDigest(review), default));
        Assert.Equal(0, target.Writes);
        Assert.Equal(0, target.Commits);
    }

    private static Snapshot LegacyOwnership() => new(
        [new(ExactId, 103, "code_id", "nvarchar", "24", "string", null, null)], [],
        [new(ExactId + 1, 103, "NORMAL", 0)],
        [new(ExactId + 2, ExactId + 1, 103, ExactId, null)]);

    private static Snapshot LegacyFixture() => new(
        [new(ExactId, 103, "code_id", "nvarchar", "24", null, null, null, Project: "101"),
         new(ExactId + 1, 103, "tag_id", "int", "", " ", null, null, Project: "101"),
         new(ExactId + 2, 103, "amount", "decimal", "14,4", null, 14, null, Project: "101"),
         new(ExactId + 3, 103, "rate", "double", "", "double", null, null, Project: "101")],
        [new(ExactId, 104, null), new(ExactId + 1, 105, "101")],
        [new(ExactId, 103, "NORMAL", null, "101"), new(ExactId + 1, 103, " UNIQUE ", null, "101"), new(ExactId + 2, 103, "NORMAL", 0, "101")]);
}
