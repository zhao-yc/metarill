using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Cli;
using Xunit;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Metadata.Tests;

public sealed class YzpCutoverMenuWorkbenchTests
{
    private const string Root = "1669251197366845441";
    private const string FirstMenu = "1696344639628570626";
    private const string SecondMenu = "1871196227772186626";
    private const string Workbench = "2200000000000000305";
    private const string WorkbenchPage = "2200000000000099000";

    /// <summary>只生成一条单表管理导航。普通角色授权和保留的选择页归属继续使用原来的范围。</summary>
    [Fact]
    public void Confirmed_menu_replacement_preserves_root_and_never_grants_new_privileges()
    {
        var (source, conversion, published) = Fixture();
        var snapshot = Bytes(source);
        var plan = PlanBytes(conversion, snapshot);
        var review = CheckPublication(snapshot, plan, Bytes(published));
        Assert.True(review.PublicationAligned);
        var replacement = Assert.IsType<PublicationReplacement>(review.WorkbenchReplacement);
        Assert.Equal([FirstMenu, SecondMenu], replacement.LegacyMenuIds);
        Assert.Equal(Workbench, replacement.MenuId);
        var write = Read(snapshot, plan, Bytes(published));
        Assert.Equal([long.Parse(Root), long.Parse(Workbench)], write.Menus.Select(row => row.Id));
        Assert.Equal(long.Parse(Root), write.Menus[1].Values["parent_menu_id"]);
        Assert.Equal(long.Parse(WorkbenchPage), write.Menus[1].Values["config_page_id"]);
        Assert.Empty(write.Grants);
        Assert.Equal(2092484830187962370L, Assert.Single(write.Owners).Id);
    }

    [Fact]
    public void Installing_workbench_does_not_relax_legacy_snapshot_comparison()
    {
        var (source, conversion, published) = Fixture();
        var snapshot = Bytes(source);
        var plan = Read(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        var workbench = Assert.IsType<MenuWorkbenchReplacement>(plan.MenuWorkbench);
        var tables = new List<Dictionary<string, object?>> { new() { ["id"] = workbench.TableId }, new() { ["id"] = "1670722093885591553" } };
        var pages = new List<Dictionary<string, object?>> { new() { ["id"] = workbench.PageId }, new() { ["id"] = "2092484830187962370" } };
        var input = new Dictionary<string, object> { ["configTables"] = tables, ["configPages"] = pages };
        YzpCutoverMySqlTarget.OmitInstalledWorkbenchFromLegacySnapshot(input, plan.Source, workbench);
        Assert.Equal("1670722093885591553", Assert.Single(tables)["id"]);
        Assert.Equal("2092484830187962370", Assert.Single(pages)["id"]);

        pages.Insert(0, new() { ["id"] = workbench.PageId });
        source["configPages"]!.AsArray().Add(new JsonObject { ["id"] = workbench.PageId });
        using var existing = JsonDocument.Parse(Bytes(source));
        YzpCutoverMySqlTarget.OmitInstalledWorkbenchFromLegacySnapshot(input, existing.RootElement, workbench);
        Assert.Equal(2, pages.Count);
    }

    [Theory]
    [InlineData("source-page-grant")]
    [InlineData("source-button-grant")]
    [InlineData("source-menu-grant")]
    [InlineData("plan-grant")]
    [InlineData("source-route-parameters")]
    [InlineData("cross-page")]
    [InlineData("foreign-parent")]
    [InlineData("writable-workbench")]
    public void Replacement_refuses_legacy_dependencies_or_changed_published_binding(string scenario)
    {
        var (source, conversion, published) = Fixture();
        var oldGrant = JsonNode.Parse("""
            {"schema":"yzp.permission.v8","version":1,"menuIds":[],"pagePermissions":{},"buttonIds":[]}
            """)!.AsObject();
        if (scenario == "source-page-grant")
            oldGrant["pagePermissions"]!["1670722093902368769"] = new JsonArray(JsonValue.Create("is_query"));
        if (scenario == "source-button-grant") oldGrant["buttonIds"]!.AsArray().Add("2124849416857849856");
        if (scenario == "source-menu-grant") oldGrant["menuIds"]!.AsArray().Add(FirstMenu);
        if (scenario.StartsWith("source-", StringComparison.Ordinal))
            source["yzRolePermissions"]!.AsArray().Add(new JsonObject
                { ["id"] = "507", ["yzRoleId"] = "502", ["permissionValues"] = oldGrant.ToJsonString() });
        if (scenario == "plan-grant") conversion["roleGrants"]![0]!["menuIds"]!.AsArray().Add(FirstMenu);
        if (scenario == "source-route-parameters")
            source["configSecondMenus"]![0]!["navigateUrl"] = "config_first_menu-list-1670722093902368769?filter=custom";
        if (scenario == "cross-page") source["configChildren"]![0]!["childConfigPageId"] = "501";
        if (scenario == "foreign-parent") published["configMenus"]![1]!["parentMenuId"] = "508";
        if (scenario == "writable-workbench") published["configPages"]![0]!["isUpdate"] = 1;

        var snapshot = Bytes(source);
        var plan = PlanBytes(conversion, snapshot);
        var review = CheckPublication(snapshot, plan, Bytes(published));
        Assert.Null(review.WorkbenchReplacement);
        Assert.False(review.PublicationAligned);
        Assert.Equal(4, review.Issues.Length);
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, Bytes(published)));
    }

    private static (JsonObject Source, JsonObject Conversion, JsonObject Published) Fixture() =>
    (
        JsonNode.Parse("""
        {"schemaVersion":1,"yzProjectId":"1608097412978577409","permissionMode":"RESOURCE",
         "permissionFlags":{"supplementalEnabled":false,"childPageGrantsEnabled":false,"registeredMenuUsesPagePermission":false},
         "yzAdminTypes":[{"id":"1762777514515656705"}],
         "configFirstMenus":[{"id":"1669251197366845441","yzAdminTypeId":"1762777514515656705"}],
         "configSecondMenus":[{"id":"1696344639628570626","configFirstMenuId":"1669251197366845441","configPageId":"1670722093902368769"},
                              {"id":"1871196227772186626","configFirstMenuId":"1669251197366845441","configPageId":"1871196124827189249"}],
         "configTables":[{"id":"1670722093885591553","configFirstMenuId":"1669251197366845441","tableName":"config_first_menu"},
                         {"id":"1692453113676627970","configFirstMenuId":"1669251197366845441","tableName":"config_second_menu"}],
         "configPages":[{"id":"1670722093902368769","configFirstMenuId":"1669251197366845441","configTableId":"1670722093885591553"},
                        {"id":"1871196124827189249","configFirstMenuId":"1669251197366845441","configTableId":"1692453113676627970"},
                        {"id":"2092484830187962370","configFirstMenuId":"1669251197366845441","configTableId":"1670722093885591553"}],
         "configButtons":[{"id":"2124849416857849856","configPageId":"1670722093902368769"}],
         "configChildren":[{"id":"505","parentConfigPageId":"1670722093902368769","childConfigPageId":"1871196124827189249"}],
         "configCustomPages":[],"yzRoles":[{"id":"502","yzAdminTypeId":"1762777514515656705"}],"yzRolePermissions":[]}
        """)!.AsObject(),
        JsonNode.Parse("""
        {"schemaVersion":1,"readyForApply":false,"yzProjectId":"1608097412978577409",
         "permissionFlags":{"supplementalEnabled":false,"childPageGrantsEnabled":false,"registeredMenuUsesPagePermission":false},
         "configMenus":[{"id":"1669251197366845441","yzProjectId":"1608097412978577409","yzAdminTypeId":"1762777514515656705","kind":"DIRECTORY","name":"管理"},
                        {"id":"1696344639628570626","parentMenuId":"1669251197366845441","yzProjectId":"1608097412978577409","yzAdminTypeId":"1762777514515656705","kind":"GENERATED_PAGE","configPageId":"1670722093902368769"},
                        {"id":"1871196227772186626","parentMenuId":"1669251197366845441","yzProjectId":"1608097412978577409","yzAdminTypeId":"1762777514515656705","kind":"GENERATED_PAGE","configPageId":"1871196124827189249"}],
         "tableOwners":[{"id":"1670722093885591553","yzAdminTypeId":"1762777514515656705"},{"id":"1692453113676627970","yzAdminTypeId":"1762777514515656705"}],
         "pageOwners":[{"id":"1670722093902368769","kind":"GENERATED_PAGE","yzAdminTypeId":"1762777514515656705"},
                       {"id":"1871196124827189249","kind":"GENERATED_PAGE","yzAdminTypeId":"1762777514515656705"},
                       {"id":"2092484830187962370","kind":"GENERATED_PAGE","yzAdminTypeId":"1762777514515656705"}],
         "roleGrants":[{"roleId":"502","yzAdminTypeId":"1762777514515656705","menuIds":[],"buttonIds":[],"pagePermissions":{}}],
         "unassignedCustomPageIds":[]}
        """)!.AsObject(),
        JsonNode.Parse("""
        {"yzProjectId":"1608097412978577409","databaseProvider":"mysql",
         "yzAdminTypes":[{"id":"1762777514515656705","yzProjectId":"1608097412978577409"}],
         "configTables":[{"id":"2200000000000000281","tableName":"config_menu","yzProjectId":"1608097412978577409"}],
         "configPages":[{"id":"2200000000000099000","configTableId":"2200000000000000281","yzProjectId":"1608097412978577409",
                         "yzAdminTypeId":"1762777514515656705","isNew":0,"isSave":0,"isUpdate":0,"isDelete":0},
                        {"id":"2092484830187962370","configTableId":"2200000000000000281","yzProjectId":"1608097412978577409",
                         "yzAdminTypeId":"1762777514515656705","type":1}],
         "configMenus":[{"id":"1669251197366845441","yzProjectId":"1608097412978577409","yzAdminTypeId":"1762777514515656705","kind":"DIRECTORY"},
                        {"id":"2200000000000000305","parentMenuId":"1669251197366845441","configPageId":"2200000000000099000",
                         "yzProjectId":"1608097412978577409","yzAdminTypeId":"1762777514515656705","kind":"GENERATED_PAGE","name":"菜单"}]}
        """)!.AsObject()
    );

    private static byte[] PlanBytes(JsonObject conversion, byte[] snapshot)
    {
        conversion["sourceSha256"] = Digest(snapshot);
        return Bytes(conversion);
    }

    private static byte[] Bytes(JsonNode value) => Encoding.UTF8.GetBytes(value.ToJsonString());
}
