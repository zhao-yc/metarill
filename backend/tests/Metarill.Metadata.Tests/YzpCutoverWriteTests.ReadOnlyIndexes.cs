using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Cli;
using Xunit;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Metadata.Tests;

public sealed partial class YzpCutoverWriteTests
{
    /// <summary>两张已发布的只读索引页可以接管旧授权，关闭普通删除且保留原查询。</summary>
    [Theory]
    [InlineData("2076977531071803393", "2076977530983813120", "config_index")]
    [InlineData("2076977554350190593", "2076977554320920576", "config_index_column")]
    public async Task Legacy_index_delete_is_closed_during_template_switch(string pageId, string tableId, string tableName)
    {
        var input = PlatformVersionPickerInputs();
        var source = JsonNode.Parse(input.Source)!;
        var published = JsonNode.Parse(input.Published)!;
        var conversion = JsonNode.Parse(input.Conversion)!;
        source["configTables"]!.AsArray().Add(new JsonObject
            { ["id"] = tableId, ["tableName"] = tableName, ["configFirstMenuId"] = "109" });
        source["configPages"]!.AsArray().Add(new JsonObject
            { ["id"] = pageId, ["configTableId"] = tableId, ["configFirstMenuId"] = "109", ["isDelete"] = 1 });
        published["configTables"]!.AsArray().Add(new JsonObject
            { ["id"] = tableId, ["tableName"] = tableName, ["yzProjectId"] = PlatformProjectId });
        published["configPages"]!.AsArray().Add(new JsonObject
        {
            ["id"] = pageId, ["configTableId"] = tableId, ["yzProjectId"] = PlatformProjectId, ["yzAdminTypeId"] = "102",
            ["isNew"] = 0, ["isSave"] = 0, ["isUpdate"] = 0, ["isDelete"] = 0,
        });
        conversion["tableOwners"]!.AsArray().Add(new JsonObject { ["id"] = tableId, ["yzAdminTypeId"] = "102" });
        conversion["pageOwners"]!.AsArray().Add(new JsonObject
            { ["id"] = pageId, ["kind"] = "GENERATED_PAGE", ["yzAdminTypeId"] = "102" });
        var role = conversion["roleGrants"]![0]!;
        role["pagePermissions"]![pageId] = new JsonArray("is_query", "is_delete");
        role["pageGrantDocuments"]![pageId] = new JsonObject
        {
            ["schema"] = "metarill.yzp-page.v1", ["actions"] = new JsonArray("is_query", "is_delete"),
            ["childSourceActions"] = new JsonArray("is_query", "is_delete"),
        };
        var sourceBytes = Bytes(source.ToJsonString());
        conversion["sourceSha256"] = Digest(sourceBytes);
        var conversionBytes = Bytes(conversion.ToJsonString());
        var publishedBytes = Bytes(published.ToJsonString());

        var ordinary = Read(sourceBytes, conversionBytes, publishedBytes);
        Assert.DoesNotContain(ordinary.Owners, row => row.Id == Id(pageId) && row.Values.ContainsKey("is_delete"));
        var plan = Read(sourceBytes, conversionBytes, publishedBytes, switchTemplateVersion: true);
        var grant = Assert.Single(plan.Grants, value => value.Column == "config_page_id" && value.Resource == Id(pageId));
        using var permission = JsonDocument.Parse(grant.Document);
        Assert.Equal("is_query", Assert.Single(permission.RootElement.GetProperty("actions").EnumerateArray()).GetString());
        Assert.Equal("is_query", Assert.Single(permission.RootElement.GetProperty("childSourceActions").EnumerateArray()).GetString());

        var db = VersionPickerTarget(plan);
        var row = db.Rows[("config_page", Id(pageId))];
        row["is_delete"] = 1;
        var preview = await PreviewAsync(plan, Database, db, default);
        var closure = Assert.Single(preview.Changes.Owners, value => value.Row.Id == Id(pageId));
        Assert.Equal(1, closure.From["is_delete"]);
        Assert.Equal(0, closure.Row.Values["is_delete"]);

        row["is_delete"] = 2;
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, db, ReviewDigest(preview), default));
        Assert.Equal(0, db.Writes);
        Assert.Equal(0, db.Commits);
        row["is_delete"] = 1;
        await ApplyAsync(plan, Database, db, ReviewDigest(preview), default);
        Assert.Equal(0, db.Rows[("config_page", Id(pageId))]["is_delete"]);
        Assert.True((await PreviewAsync(plan, Database, db, default)).Changes.Empty);

        var live = new List<Dictionary<string, object?>> { new() { ["id"] = pageId, ["isDelete"] = 0 } };
        YzpCutoverMySqlTarget.RestorePageActionSnapshotProjection(new() { ["configPages"] = live }, plan);
        Assert.Equal(1, live[0]["isDelete"]);
        live[0]["isDelete"] = 2;
        YzpCutoverMySqlTarget.RestorePageActionSnapshotProjection(new() { ["configPages"] = live }, plan);
        Assert.Equal(2, live[0]["isDelete"]);

        published["configPages"]!.AsArray().Single(page => (string?)page!["id"] == pageId)!["isDelete"] = 1;
        var invalid = CheckPublication(sourceBytes, conversionBytes, Bytes(published.ToJsonString()));
        Assert.Contains(invalid.Issues, issue => issue.Id == pageId && issue.Reason == "read-only-index-binding-changed");
    }
}
