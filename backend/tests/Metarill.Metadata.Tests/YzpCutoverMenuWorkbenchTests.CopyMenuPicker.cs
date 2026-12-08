using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Cli;
using Xunit;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Metadata.Tests;

public sealed partial class YzpCutoverMenuWorkbenchTests
{
    /// <summary>只读选择器确定接替后，允许省略原详情曾嵌入的已下线工作台子页。</summary>
    [Fact]
    public void Picker_replacement_drops_only_its_retired_detail_link()
    {
        var (source, conversion, published) = Fixture();
        source["configChildren"]!.AsArray().Add(JsonNode.Parse("""
            {"id":"514","parentConfigPageId":"2092484830187962370","childConfigPageId":"1871196124827189249"}
            """));
        var snapshot = Bytes(source);
        var plan = PlanBytes(conversion, snapshot);
        Assert.True(CheckPublication(snapshot, plan, Bytes(published)).PublicationAligned);

        var field = published["configPageColumns"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == "2092484832490635266")!;
        field["configColumnId"] = "2200000000000000294";
        var rejected = CheckPublication(snapshot, plan, Bytes(published));
        Assert.Contains(rejected.Issues, issue => issue.Resource == "copy-menu-picker");
        Assert.Contains(rejected.Issues, issue => issue.Resource == "child-page-link" && issue.Id == "514");
    }

    [Fact]
    public async Task Picker_rebinds_the_original_ids_and_clears_only_the_old_control_override()
    {
        var (source, conversion, published) = Fixture();
        var snapshot = Bytes(source);
        var plan = Read(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        var target = new YzpCutoverWriteTests.MemoryTarget(plan);
        InstallLegacyPicker(plan, target);
        target.Rows[("config_page_column", 1762697713650044929)]["description"] = "保留原说明";

        var review = await PreviewAsync(plan, Database, target, default);
        var changes = review.Changes.CopyPickerRebindings;
        Assert.Equal(9, changes.Count);
        Assert.Equal("2092484830187962370", changes[0].Id);
        Assert.Equal("2200000000000000281", changes[0].To["config_table_id"]);
        Assert.Equal(0, changes[0].To["is_new"]);
        Assert.Equal("config_menu", changes[1].To["join_table"]);
        Assert.Equal("2092484830187962370", changes[1].To["link_config_page_id"]);
        Assert.Equal("", Assert.Single(changes[2].To).Value);
        Assert.All(changes.Skip(3), row => Assert.Equal(0, row.To["is_in_edit"]));
        await ApplyAsync(plan, Database, target, ReviewDigest(review), default);
        Assert.Equal(1, target.Commits);
        Assert.Equal("保留原说明", target.Rows[("config_page_column", 1762697713650044929)]["description"]);
        Assert.True((await PreviewAsync(plan, Database, target, default)).Changes.Empty);
    }

    [Theory]
    [InlineData("drift")]
    [InlineData("deleted")]
    [InlineData("write")]
    [InlineData("readback")]
    public async Task Picker_conflict_failure_or_missing_readback_cannot_commit_workbench_or_rebindings(string scenario)
    {
        var (source, conversion, published) = Fixture();
        var snapshot = Bytes(source);
        var plan = Read(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        var target = new YzpCutoverWriteTests.MemoryTarget(plan);
        InstallLegacyPicker(plan, target);

        var review = await PreviewAsync(plan, Database, target, default);
        var field = target.Rows[("config_page_column", 1762697713650044929)];
        if (scenario == "drift") field["control_detail"] = """{"table":"other_table"}""";
        if (scenario == "deleted") field["delete_no"] = DateTime.UnixEpoch;
        target.FailAt = scenario == "write" ? 65 : null;
        target.SkipLastPickerBinding = scenario == "readback";

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, target, ReviewDigest(review), default));
        Assert.Equal(0, target.Commits);
        Assert.DoesNotContain(("config_menu", long.Parse(Workbench)), target.Rows.Keys);
        Assert.Equal("1670722093885591553", target.Rows[("config_page", 2092484830187962370)]["config_table_id"]);
        if (scenario is "deleted" or "drift") Assert.Equal(0, target.Writes);
    }

    [Theory]
    [InlineData("control")]
    [InlineData("table")]
    [InlineData("field")]
    public void Publication_reports_an_incompatible_original_picker_replacement(string scenario)
    {
        var (source, conversion, published) = Fixture();
        var configuration = published["configColumns"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == "1762697713180282881")!;
        var field = published["configPageColumns"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == "2092484832490635266")!;
        if (scenario == "control") configuration["controlDetail"] = """{"pageId":"101","nameField":"name"}""";
        if (scenario == "table") published["configPages"]![1]!["configTableId"] = "103";
        if (scenario == "field") field["configColumnId"] = "2200000000000000294";

        var snapshot = Bytes(source);
        var review = CheckPublication(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        Assert.Contains(review.Issues, issue => issue.Resource == "copy-menu-picker" && issue.Id == "2092484830187962370");
    }

    [Fact]
    public void Snapshot_projection_replays_only_the_planned_original_picker_values()
    {
        var (source, conversion, published) = Fixture();
        var original = source["configPages"]!.AsArray().Single(row => (string?)row!["id"] == "2092484830187962370")!;
        original["isEdit"] = 0;
        original["isNotGenerateDetailPage"] = 0;
        original["whereSql"] = "name='旧目录'";
        original["orderBy"] = "id desc";
        var snapshot = Bytes(source);
        var plan = Read(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        var actual = new Dictionary<string, object?>
        {
            ["id"] = "2092484830187962370", ["configTableId"] = "2200000000000000281",
            ["isNew"] = 0, ["isUpdate"] = 0, ["isDelete"] = 0, ["isCopy"] = 1,
            ["isEdit"] = 1, ["isNotGenerateDetailPage"] = 1,
            ["whereSql"] = "", ["orderBy"] = "sort_no asc", ["exactDataManageMatchField"] = "changed_id",
        };
        var data = new Dictionary<string, object> { ["configPages"] = new List<Dictionary<string, object?>> { actual } };
        YzpCutoverMySqlTarget.RestorePickerSnapshotProjection(data, plan.Source, plan.CopyPickerBindings[0].Target);
        Assert.Equal("1670722093885591553", Assert.IsType<JsonElement>(actual["configTableId"]).GetString());
        Assert.Equal(1, Assert.IsType<JsonElement>(actual["isNew"]).GetInt32());
        Assert.Equal(1, actual["isCopy"]);
        Assert.Equal(0, Assert.IsType<JsonElement>(actual["isEdit"]).GetInt32());
        Assert.Equal(0, Assert.IsType<JsonElement>(actual["isNotGenerateDetailPage"]).GetInt32());
        Assert.Equal("name='旧目录'", Assert.IsType<JsonElement>(actual["whereSql"]).GetString());
        Assert.Equal("id desc", Assert.IsType<JsonElement>(actual["orderBy"]).GetString());
        Assert.Equal("changed_id", actual["exactDataManageMatchField"]);

        actual["configTableId"] = "101";
        actual["isEdit"] = 2;
        actual["whereSql"] = "name='其他目录'";
        actual["orderBy"] = "id asc";
        YzpCutoverMySqlTarget.RestorePickerSnapshotProjection(data, plan.Source, plan.CopyPickerBindings[0].Target);
        Assert.Equal("101", actual["configTableId"]);
        Assert.Equal(2, actual["isEdit"]);
        Assert.Equal("name='其他目录'", actual["whereSql"]);
        Assert.Equal("id asc", actual["orderBy"]);
    }

    private static void InstallLegacyPicker(YzpCutoverWritePlan plan, YzpCutoverWriteTests.MemoryTarget target)
    {
        foreach (var binding in plan.CopyPickerBindings.Concat(plan.CustomPickerBindings))
        {
            var row = binding.Target;
            var key = (row.Table, row.Id);
            if (!target.Rows.TryGetValue(key, out var actual))
                target.Rows[key] = actual = new() { ["delete_no"] = null };
            foreach (var field in row.Values)
                actual[field.Key] = binding.Legacy.GetValueOrDefault(field.Key,
                    binding.OptionalLegacy?.Contains(field.Key) == true ? null : field.Value);
        }
    }
}
