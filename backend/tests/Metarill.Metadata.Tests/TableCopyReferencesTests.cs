using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Runtime.Compatibility;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed class TableCopyReferencesTests
{
    [Fact]
    public void Explicit_references_follow_the_destination_project_without_touching_labels_and_predicates()
    {
        var source = Source();
        var target = Target();
        var remap = new TableCopyReferences(source, target, 90, 9007199254740993, new Dictionary<long, long> { [91] = 9007199254740995 });
        var row = new Dictionary<string, object?> { ["link_table"] = 20, ["link_page"] = 21 };
        remap.Rebind(row, "link_table", "table_name", "link_page", "page_name");
        Assert.Equal("40", row["link_table"]);
        Assert.Equal("41", row["link_page"]);
        Assert.Equal("目标字典", row["table_name"]);
        Assert.Equal("选择字典", row["page_name"]);
        using var detail = JsonDocument.Parse(remap.RebindControl(
            """{"tableId":"90","levels":[{"tableId":"20","pageId":"21","columnId":"91","whereSql":"code='21'","nameField":"label"}]}""", "CascadeTree"));
        var root = detail.RootElement;
        Assert.Equal("9007199254740993", root.GetProperty("tableId").GetString());
        var level = Assert.Single(root.GetProperty("levels").EnumerateArray());
        Assert.Equal("40", level.GetProperty("tableId").GetString());
        Assert.Equal("41", level.GetProperty("pageId").GetString());
        Assert.Equal("9007199254740995", level.GetProperty("columnId").GetString());
        Assert.Equal("code='21'", level.GetProperty("whereSql").GetString());
        Assert.Equal("label", level.GetProperty("nameField").GetString());
    }

    [Fact]
    public void Foreign_sources_and_ambiguous_destination_pages_are_rejected_before_writing()
    {
        var source = Source();
        var target = Target();
        var remap = new TableCopyReferences(source, target, 90, 9007199254740993, new Dictionary<long, long>());
        Assert.Throws<InvalidOperationException>(() => remap.RebindControl("""{"tableId":"40"}""", "List"));
        Assert.Throws<InvalidOperationException>(() => remap.RebindControl("""{"table":"unknown_dictionary"}""", "List"));
        target.ConfigPages.Add(new() { Id = "42", ConfigTableId = "40", Name = "选择字典" });
        Assert.Throws<InvalidOperationException>(() => remap.RebindControl("""{"pageId":"21"}""", "SelectPage"));
        var inconsistent = new Dictionary<string, object?> { ["link_table"] = 90, ["link_page"] = 21 };
        Assert.Throws<InvalidOperationException>(() => remap.Rebind(inconsistent, "link_table", "table_name", "link_page", "page_name"));
    }

    private static MetadataCatalog Source() => new()
    {
        YzProjectId = "1",
        ConfigTables = [new() { Id = "90", TableName = "source_record" }, new() { Id = "20", TableName = "dictionary" }],
        ConfigColumns = [new() { Id = "91", ConfigTableId = "90", ColumnName = "source_key" }],
        ConfigPages = [new() { Id = "21", ConfigTableId = "20", Name = "选择字典" }]
    };

    private static MetadataCatalog Target() => new()
    {
        YzProjectId = "2",
        ConfigTables = [new() { Id = "40", TableName = "dictionary", Name = "目标字典" }],
        ConfigPages = [new() { Id = "41", ConfigTableId = "40", Name = "选择字典" }]
    };
}
