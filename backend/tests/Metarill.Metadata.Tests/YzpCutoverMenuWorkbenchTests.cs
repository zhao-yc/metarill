using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Cli;
using Metarill.Data;
using Xunit;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Metadata.Tests;

public sealed partial class YzpCutoverMenuWorkbenchTests
{
    private const string Root = "1669251197366845441";
    private const string FirstMenu = "1696344639628570626";
    private const string SecondMenu = "1871196227772186626";
    private const string FirstPage = "1670722093902368769";
    private const string SecondPage = "1871196124827189249";
    private const string Workbench = "2200000000000000305";
    private const string WorkbenchPage = "2200000000000099000";
    private static readonly PhysicalDatabaseIdentity Database = new("mysql", "11111111-1111-1111-1111-111111111111", "yzp_cutover_example");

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
        Assert.Contains(write.Owners, row => row.Id == 2092484830187962370L);
        Assert.Equal(9, review.CopyPickerBindingCount);
        Assert.Equal(9, write.CopyPickerBindings.Count);
        Assert.Equal(52, write.WorkbenchSeeds.Count);
        Assert.Equal(new[] { "config_table", "config_column", "config_index", "config_index_column", "config_page", "config_page_column" },
            write.WorkbenchSeeds.Select(row => row.Table).Distinct());
    }

    [Fact]
    public async Task Workbench_seeds_and_menu_share_review_and_commit_and_preserve_existing_records()
    {
        var (source, conversion, published) = Fixture();
        var snapshot = Bytes(source);
        var plan = Read(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        var target = new YzpCutoverWriteTests.MemoryTarget(plan);
        InstallLegacyPicker(plan, target);
        var seed = plan.WorkbenchSeeds[0];
        var first = await PreviewAsync(plan, Database, target, default);
        Assert.Equal(52, first.Changes.WorkbenchSeeds.Count);
        Assert.Equal(0, target.Writes);

        target.Rows.Add((seed.Table, seed.Id), new(seed.Values) { ["delete_no"] = null });
        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, target, ReviewDigest(first), default));
        Assert.Equal(0, target.Writes);
        var review = await PreviewAsync(plan, Database, target, default);
        Assert.Equal(51, review.Changes.WorkbenchSeeds.Count);
        await ApplyAsync(plan, Database, target, ReviewDigest(review), default);
        Assert.Equal(1, target.Commits);
        Assert.Equal(65, target.Writes);
        Assert.True((await PreviewAsync(plan, Database, target, default)).Changes.Empty);
        Assert.Equal("config_menu", target.Rows[(seed.Table, seed.Id)]["table_name"]);
    }

    [Fact]
    public void Workbench_seed_preserves_deletion_marker_as_an_insert_guard()
    {
        var (source, conversion, published) = Fixture();
        var snapshot = Bytes(source);
        var plan = PlanBytes(conversion, snapshot);
        published["configPages"]![0]!["deleteNo"] = null;
        var valid = Read(snapshot, plan, Bytes(published));
        Assert.All(valid.WorkbenchSeeds, row => Assert.False(row.Values.ContainsKey("delete_no")));
        published["configPages"]![0]!["deleteNo"] = "2026-12-08 10:00:00";
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, Bytes(published)));
    }

    [Theory]
    [InlineData("different")]
    [InlineData("deleted")]
    [InlineData("write-failed")]
    public async Task Workbench_seed_conflict_or_failure_cannot_commit_a_partial_installation(string scenario)
    {
        var (source, conversion, published) = Fixture();
        var snapshot = Bytes(source);
        var plan = Read(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        var target = new YzpCutoverWriteTests.MemoryTarget(plan);
        InstallLegacyPicker(plan, target);
        var expected = plan.WorkbenchSeeds[0];
        var review = await PreviewAsync(plan, Database, target, default);
        if (scenario == "write-failed")
            target.FailAt = 53;
        else
            target.Rows.Add((expected.Table, expected.Id), new(expected.Values)
            {
                ["delete_no"] = scenario == "deleted" ? DateTime.UnixEpoch : null,
                ["table_name"] = scenario == "different" ? "unexpected" : "config_menu"
            });

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, target, ReviewDigest(review), default));
        Assert.Equal(0, target.Commits);
        Assert.DoesNotContain(("config_menu", long.Parse(Workbench)), target.Rows.Keys);
        if (scenario == "write-failed") Assert.DoesNotContain((expected.Table, expected.Id), target.Rows.Keys);
        else Assert.Equal(0, target.Writes);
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
    [InlineData("source-invalid-document")]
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
                { ["id"] = "507", ["yzRoleId"] = "502", ["permissionValues"] = scenario == "source-invalid-document" ? "原文无效" : oldGrant.ToJsonString() });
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
        Assert.Equal(4, review.Issues.Count(issue => issue.RoleId is null && issue.Resource != "child-page-link"));
        Assert.Equal(new PublicationIssue("child-page-link", "505", scenario == "cross-page" ? "legacy-child-binding-invalid" : "not-published",
            FirstPage, scenario == "cross-page" ? "501" : "1871196124827189249"),
            Assert.Single(review.Issues, issue => issue.Resource == "child-page-link"));
        var roleIssue = scenario switch
        {
            "source-page-grant" => new PublicationIssue("page", FirstPage, "workbench-role-reference", RoleId: "502"),
            "source-button-grant" => new PublicationIssue("button", "2124849416857849856", "workbench-role-reference", RoleId: "502"),
            "source-menu-grant" or "plan-grant" => new PublicationIssue("menu", FirstMenu, "workbench-role-reference", RoleId: "502"),
            "source-invalid-document" => new PublicationIssue("role-permission-document", "507", "workbench-role-document-invalid", RoleId: "502"),
            _ => null,
        };
        if (roleIssue is null) Assert.DoesNotContain(review.Issues, issue => issue.RoleId is not null);
        else Assert.Equal(roleIssue, Assert.Single(review.Issues, issue => issue.RoleId is not null));
        Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, Bytes(published)));
    }

    /// <summary>按原规则区分有效引用与历史残留，允许替换时也不给任何角色增权。</summary>
    [Theory]
    [InlineData("registered-menu-only", true)]
    [InlineData("empty-primary-page", true)]
    [InlineData("registered-menu-with-query", false)]
    [InlineData("disabled-supplement-page", true)]
    [InlineData("enabled-supplement-page", false)]
    [InlineData("disabled-child-override", true)]
    [InlineData("enabled-child-override", false)]
    public void Replacement_respects_the_original_host_permission_switches(string scenario, bool aligns)
    {
        var (source, conversion, published) = Fixture();
        var supplemental = scenario.Contains("supplement", StringComparison.Ordinal) || scenario.Contains("override", StringComparison.Ordinal);
        var document = JsonNode.Parse("""
            {"schema":"yzp.permission.v8","version":1,"menuIds":[],"pagePermissions":{},"buttonIds":[]}
            """)!.AsObject();
        if (scenario.StartsWith("registered-menu", StringComparison.Ordinal))
            document["menuIds"]!.AsArray().Add(FirstMenu);
        if (scenario is "registered-menu-with-query" or "disabled-supplement-page" or "enabled-supplement-page")
            document["pagePermissions"]![FirstPage] = new JsonArray(JsonValue.Create("is_query"));
        if (scenario == "empty-primary-page")
            document["pagePermissions"]![FirstPage] = new JsonArray();
        if (scenario.Contains("override", StringComparison.Ordinal))
            document["childPagePermissions"] = new JsonObject { [SecondPage] = new JsonArray() };

        var flags = source["permissionFlags"]!;
        flags["registeredMenuUsesPagePermission"] = scenario.StartsWith("registered-menu", StringComparison.Ordinal);
        flags["supplementalEnabled"] = scenario is "enabled-supplement-page" or "disabled-child-override";
        flags["childPageGrantsEnabled"] = scenario is "disabled-supplement-page" or "enabled-child-override";
        conversion["permissionFlags"] = flags.DeepClone();
        var row = new JsonObject { ["yzRoleId"] = "502", ["permissionValues"] = document.ToJsonString() };
        if (supplemental)
            source["yzRolePageGrants"] = new JsonArray(row);
        else
        {
            row["id"] = "507";
            source["yzRolePermissions"]!.AsArray().Add(row);
        }

        var snapshot = Bytes(source);
        // 保持转换中的角色结果为空，确认原授权原文可独立拦截遗漏。
        var plan = PlanBytes(conversion, snapshot);
        var catalog = Bytes(published);
        var review = CheckPublication(snapshot, plan, catalog);
        Assert.Equal(aligns, review.PublicationAligned);
        if (aligns)
        {
            Assert.IsType<PublicationReplacement>(review.WorkbenchReplacement);
            Assert.Empty(review.Issues);
            Assert.Empty(Read(snapshot, plan, catalog).Grants);
        }
        else
        {
            Assert.Null(review.WorkbenchReplacement);
            var expected = scenario == "enabled-child-override"
                ? new PublicationIssue("child-page-rule", SecondPage, "workbench-role-reference", RoleId: "502")
                : new PublicationIssue("page", FirstPage, "workbench-role-reference", RoleId: "502");
            Assert.Equal(expected, Assert.Single(review.Issues, issue => issue.RoleId is not null));
            Assert.Throws<InvalidOperationException>(() => Read(snapshot, plan, catalog));
        }
    }

    /// <summary>离线命令返回每个受影响角色的精确 ID，多处证据指向同一授权时去重。</summary>
    [Fact]
    public async Task Publication_command_reports_each_blocking_role_and_resource_once()
    {
        const string otherRole = "9007199254740993";
        const string oldButton = "2124849416857849856";
        var (source, conversion, published) = Fixture();
        var role = source["yzRoles"]![0]!.DeepClone();
        role["id"] = otherRole;
        source["yzRoles"]!.AsArray().Add(role);
        var convertedRole = conversion["roleGrants"]![0]!.DeepClone();
        convertedRole["roleId"] = otherRole;
        conversion["roleGrants"]!.AsArray().Add(convertedRole);
        conversion["roleGrants"]![0]!["menuIds"]!.AsArray().Add(FirstMenu);
        var original = source["yzRolePermissions"]!.AsArray();
        original.Add(new JsonObject { ["id"] = "507", ["yzRoleId"] = "502", ["permissionValues"] = $$"""
            {"schema":"yzp.permission.v8","version":1,"menuIds":["{{FirstMenu}}"],"pagePermissions":{},"buttonIds":["{{oldButton}}"]}
            """ });
        original.Add(new JsonObject { ["id"] = "508", ["yzRoleId"] = otherRole, ["permissionValues"] = $$"""
            {"schema":"yzp.permission.v8","version":1,"menuIds":[],"pagePermissions":{"{{SecondPage}}":["is_query"]},"buttonIds":["{{oldButton}}"]}
            """ });

        var directory = Directory.CreateTempSubdirectory("metarill-publication-roles-");
        try
        {
            var snapshotPath = Path.Combine(directory.FullName, "snapshot.json");
            var planPath = Path.Combine(directory.FullName, "plan.json");
            var publishedPath = Path.Combine(directory.FullName, "published.json");
            var snapshot = Bytes(source);
            File.WriteAllBytes(snapshotPath, snapshot);
            File.WriteAllBytes(planPath, PlanBytes(conversion, snapshot));
            File.WriteAllBytes(publishedPath, Bytes(published));
            using var output = new StringWriter();
            string[] args = ["cutover", "publication-check", "--snapshot", snapshotPath, "--plan", planPath, "--published", publishedPath];

            Assert.Equal(3, await YzpCutoverSchemaCommand.RunAsync(args, output));
            using var report = JsonDocument.Parse(output.ToString());
            var issues = report.RootElement.GetProperty("issues").EnumerateArray().Where(issue => issue.TryGetProperty("roleId", out _))
                .Select(issue => (issue.GetProperty("roleId").GetString(), issue.GetProperty("resource").GetString(),
                    issue.GetProperty("id").GetString(), issue.GetProperty("reason").GetString())).ToArray();
            Assert.Equal(new (string?, string?, string?, string?)[]
            {
                ("502", "button", oldButton, "workbench-role-reference"),
                (otherRole, "button", oldButton, "workbench-role-reference"),
                ("502", "menu", FirstMenu, "workbench-role-reference"),
                (otherRole, "page", SecondPage, "workbench-role-reference"),
            }, issues);
            Assert.DoesNotContain("permissionValues", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("is_query", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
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
                         {"id":"1692453113676627970","configFirstMenuId":"1669251197366845441","tableName":"config_second_menu"},
                         {"id":"1762697476550234114","configFirstMenuId":"1669251197366845441","tableName":"copy_table"}],
         "configPages":[{"id":"1670722093902368769","configFirstMenuId":"1669251197366845441","configTableId":"1670722093885591553"},
                        {"id":"1871196124827189249","configFirstMenuId":"1669251197366845441","configTableId":"1692453113676627970"},
                        {"id":"2092484830187962370","configFirstMenuId":"1669251197366845441","configTableId":"1670722093885591553",
                         "isNew":1,"isUpdate":1,"isDelete":1},
                        {"id":"1762697476680257537","configFirstMenuId":"1669251197366845441","configTableId":"1762697476550234114"}],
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
         "tableOwners":[{"id":"1670722093885591553","yzAdminTypeId":"1762777514515656705"},{"id":"1692453113676627970","yzAdminTypeId":"1762777514515656705"},
                        {"id":"1762697476550234114","yzAdminTypeId":"1762777514515656705"}],
         "pageOwners":[{"id":"1670722093902368769","kind":"GENERATED_PAGE","yzAdminTypeId":"1762777514515656705"},
                       {"id":"1871196124827189249","kind":"GENERATED_PAGE","yzAdminTypeId":"1762777514515656705"},
                       {"id":"2092484830187962370","kind":"GENERATED_PAGE","yzAdminTypeId":"1762777514515656705"},
                       {"id":"1762697476680257537","kind":"GENERATED_PAGE","yzAdminTypeId":"1762777514515656705"}],
         "roleGrants":[{"roleId":"502","yzAdminTypeId":"1762777514515656705","menuIds":[],"buttonIds":[],"pagePermissions":{}}],
         "unassignedCustomPageIds":[]}
        """)!.AsObject(),
        WithPhysicalModels(JsonNode.Parse("""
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
        """)!.AsObject())
    );

    /// <summary>使用当前正式种子的物理列、页面字段及索引，测试不会用简化模型通过真实写入约束。</summary>
    private static JsonObject WithPhysicalModels(JsonObject fixture)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        for (; root is not null; root = root.Parent)
        {
            var path = Path.Combine(root.FullName, "backend", "metadata", "platform.json");
            if (!File.Exists(path)) continue;
            var published = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            foreach (var key in new[] { "configTables", "configColumns", "configPageColumns", "configIndexes", "configIndexColumns" })
                fixture[key] = published[key]!.DeepClone();
            var pages = published["configPages"]!.AsArray();
            fixture["configPages"]![1] = pages.Single(page => page!["id"]!.GetValue<string>() == "2092484830187962370")!.DeepClone();
            fixture["configPages"]!.AsArray().Add(pages.Single(page => page!["id"]!.GetValue<string>() == "1762697476680257537")!.DeepClone());
            fixture["configPages"]!.AsArray().Add(pages.Single(page => page!["id"]!.GetValue<string>() == CustomEditorPageId)!.DeepClone());
            fixture["configButtons"] = new JsonArray(published["configButtons"]!.AsArray()
                .Single(button => button!["id"]!.GetValue<string>() == "2122980145554919424")!.DeepClone());
            return fixture;
        }
        throw new InvalidOperationException("无法定位正式平台元数据。");
    }

    private static byte[] PlanBytes(JsonObject conversion, byte[] snapshot)
    {
        conversion["sourceSha256"] = Digest(snapshot);
        return Bytes(conversion);
    }

    private static byte[] Bytes(JsonNode value) => Encoding.UTF8.GetBytes(value.ToJsonString());
}
