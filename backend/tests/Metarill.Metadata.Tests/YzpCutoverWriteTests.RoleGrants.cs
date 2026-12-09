using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Metadata.Tests;

public sealed partial class YzpCutoverWriteTests
{
    /// <summary>直接授权、补充授权和子页空覆盖分别沿用原宿主的开启状态。</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Publication_keeps_the_original_effective_role_projection(bool supplemental, bool childRules)
    {
        var (snapshot, plan) = RoleProjectionInputs(supplemental, childRules);
        var conversion = Bytes(plan.ToJsonString());
        Assert.True(CheckPublication(snapshot, conversion, Published).PublicationAligned);
        Read(snapshot, conversion, Published);
    }

    /// <summary>旧授权的有效动作和子页来源均进入预检，差异报告只给出角色、资源和字段。</summary>
    [Theory]
    [InlineData("page", "page", "104", "actions")]
    [InlineData("button", "button", "112", null)]
    [InlineData("menu", "menu", "110", null)]
    [InlineData("parent-sources", "page-grant-rule", "104", "page_grant_document")]
    [InlineData("empty-child", "page-grant-rule", "105", "page_grant_document")]
    public void Publication_reports_original_role_permissions_missing_from_conversion(string scenario, string resource, string id, string? field)
    {
        var (snapshot, plan) = RoleProjectionInputs(supplemental: true, childRules: scenario != "menu");
        var role = plan["roleGrants"]![0]!;
        switch (scenario)
        {
            case "page":
                role["pagePermissions"]!.AsObject().Remove("104");
                role["pageGrantDocuments"]!.AsObject().Remove("104");
                break;
            case "button":
                role["buttonIds"] = new JsonArray();
                break;
            case "menu":
                role["menuIds"] = new JsonArray();
                break;
            case "parent-sources":
                role["pageGrantDocuments"]!.AsObject().Remove("104");
                break;
            case "empty-child":
                role["pagePermissions"]!.AsObject().Remove("105");
                role["pageGrantDocuments"]!.AsObject().Remove("105");
                break;
        }

        var conversion = Bytes(plan.ToJsonString());
        var review = CheckPublication(snapshot, conversion, Published);
        Assert.Contains(new PublicationIssue(resource, id, "legacy-role-projection-changed", RoleId: "107", Action: field), review.Issues);
        Assert.DoesNotContain("permissionValues", JsonSerializer.Serialize(review));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, conversion, Published));
    }

    /// <summary>使用同一合成角色的普通和补充文档，独立构造转换所需的行为对照。</summary>
    private static (byte[] Snapshot, JsonNode Plan) RoleProjectionInputs(bool supplemental, bool childRules)
    {
        var source = JsonNode.Parse(Source)!;
        source["permissionFlags"]!["supplementalEnabled"] = supplemental;
        source["permissionFlags"]!["childPageGrantsEnabled"] = childRules;
        source["configChildren"] = JsonNode.Parse("""[{"id":"111","parentConfigPageId":"104","childConfigPageId":"105"}]""");
        source["yzRolePermissions"] = new JsonArray(new JsonObject
        {
            ["id"] = "117", ["yzRoleId"] = "107", ["configSecondMenuId"] = null,
            ["permissionValues"] = """
                {"schema":"yzp.permission.v8","version":1,"menuIds":["110"],"pagePermissions":{"104":["is_query"],"105":["is_query"]},"buttonIds":["112"]}
                """,
        });
        source["yzRolePageGrants"] = new JsonArray(new JsonObject
        {
            ["yzRoleId"] = "107",
            ["permissionValues"] = """
                {"schema":"yzp.permission.v8","version":1,"menuIds":[],"pagePermissions":{"104":["is_update"],"106":["is_query"]},"buttonIds":[],"childPagePermissions":{"105":[]}}
                """,
        });
        var snapshot = Bytes(source.ToJsonString());
        var plan = JsonNode.Parse(Conversion(snapshot))!;
        plan["permissionFlags"] = source["permissionFlags"]!.DeepClone();
        var role = plan["roleGrants"]![0]!;
        role["menuIds"] = childRules ? new JsonArray() : new JsonArray(JsonValue.Create("110"));
        role["pagePermissions"] = new JsonObject
        {
            ["104"] = supplemental ? new JsonArray(JsonValue.Create("is_query"), JsonValue.Create("is_update")) : new JsonArray(JsonValue.Create("is_query")),
            ["105"] = childRules ? new JsonArray() : new JsonArray(JsonValue.Create("is_query")),
        };
        if (supplemental) role["pagePermissions"]!["106"] = new JsonArray(JsonValue.Create("is_query"));
        var rules = new JsonObject();
        if (supplemental)
            rules["104"] = JsonNode.Parse("""{"schema":"metarill.yzp-page.v1","actions":["is_query","is_update"],"childSourceActions":["is_query"]}""");
        if (childRules)
            rules["105"] = JsonNode.Parse("""{"schema":"metarill.yzp-page.v1","actions":[],"childOverride":true}""");
        role["pageGrantDocuments"] = rules;
        return (snapshot, plan);
    }
}
