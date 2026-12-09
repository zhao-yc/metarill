using System.Text.Json.Nodes;
using Xunit;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Metadata.Tests;

public sealed partial class YzpCutoverMenuWorkbenchTests
{
    private const string ExampleCustomPage = "9007199254740993";
    private const string EditorAdmin = "1762777514515656705";

    [Fact]
    public async Task Custom_editor_installs_admin_options_and_keeps_the_original_directory_and_button()
    {
        var (source, conversion, published) = CustomPickerFixture();
        source["configPageColumns"] = new JsonArray(new JsonObject
        {
            ["id"] = CustomDirectoryFieldId, ["configPageId"] = CustomEditorPageId,
            ["configColumnId"] = CustomDirectoryColumnId, ["isInEdit"] = 1, ["isMust"] = 1
        });
        var snapshot = Bytes(source);
        var compiled = PlanBytes(conversion, snapshot);
        var publication = CheckPublication(snapshot, compiled, Bytes(published));
        Assert.True(publication.PublicationAligned);
        Assert.Equal(5, publication.CustomPickerBindingCount);
        Assert.Equal(2, publication.CustomPickerSeedCount);
        var plan = Read(snapshot, compiled, Bytes(published));
        var target = new YzpCutoverWriteTests.MemoryTarget(plan);
        InstallLegacyPicker(plan, target);
        var originalPage = target.Rows[("config_custom_page", Id(ExampleCustomPage))];
        originalPage["config_first_menu_id"] = Root;
        target.Rows[("config_column", Id(CustomDirectoryColumnId))]["sort_no"] = 20;

        var review = await PreviewAsync(plan, Database, target, default);
        Assert.Equal([Id(CustomAdminColumnId), Id(CustomAdminFieldId)], review.Changes.CustomPickerSeeds.Select(row => row.Id));
        var directory = Assert.Single(review.Changes.CustomPickerRebindings, row => row.Id == CustomDirectoryColumnId);
        Assert.Equal("config_menu", directory.To["join_table"]);
        Assert.Equal("bigint", directory.To["column_type"]);
        Assert.Contains("yz_admin_type_id=@formParameters.yzAdminTypeId", Assert.IsType<string>(directory.To["control_detail"]));
        Assert.Contains("\"optionDetailInFilter\":true", Assert.IsType<string>(directory.To["control_detail"]));
        var field = Assert.Single(review.Changes.CustomPickerRebindings, row => row.Id == CustomDirectoryFieldId);
        Assert.Equal("""{"optionDetailField":"yz_admin_type_id"}""", field.To["control_detail"]);
        Assert.Equal(1, field.To["is_in_filter"]);
        Assert.Equal(0, field.To["is_must"]);
        foreach (var (id, _, _, _) in CustomTextFilters)
        {
            var filter = Assert.Single(review.Changes.CustomPickerRebindings, row => row.Id == id);
            Assert.Equal(1, Assert.Single(filter.To).Value);
        }

        await ApplyAsync(plan, Database, target, ReviewDigest(review), default);
        Assert.Equal(Root, target.Rows[("config_custom_page", Id(ExampleCustomPage))]["config_first_menu_id"]);
        Assert.Equal(0, target.Rows[("config_page_column", Id(CustomDirectoryFieldId))]["is_must"]);
        Assert.Equal(20, target.Rows[("config_column", Id(CustomDirectoryColumnId))]["sort_no"]);
        Assert.Equal("/admin/custom/config_custom_page/create_menu", target.Rows[("config_button", 2122980145554919424L)]["sql"]);
        Assert.True((await PreviewAsync(plan, Database, target, default)).Changes.Empty);

        // 已安装详情的库只补筛选配置，保留原目录和按钮绑定。
        target.Rows[("config_column", Id(CustomDirectoryColumnId))]["control_detail"] = PreviousCustomDirectoryControl;
        target.Rows[("config_page_column", Id(CustomDirectoryFieldId))]["is_in_filter"] = 0;
        var filterUpgrade = await PreviewAsync(plan, Database, target, default);
        Assert.Empty(filterUpgrade.Changes.CustomPickerSeeds);
        Assert.Equal(new[] { CustomDirectoryColumnId, CustomDirectoryFieldId },
            filterUpgrade.Changes.CustomPickerRebindings.Select(row => row.Id));
        Assert.Equal("control_detail", Assert.Single(filterUpgrade.Changes.CustomPickerRebindings[0].To).Key);
        Assert.Equal("is_in_filter", Assert.Single(filterUpgrade.Changes.CustomPickerRebindings[1].To).Key);
        await ApplyAsync(plan, Database, target, ReviewDigest(filterUpgrade), default);
        Assert.True((await PreviewAsync(plan, Database, target, default)).Changes.Empty);
    }

    /// <summary>原自定义页固定筛选可补齐关闭或缺省的开关，未知旧配置不能作为审核依据。</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(2, false)]
    public void Publication_preserves_the_reviewed_custom_page_filter_upgrade(int? original, bool aligned)
    {
        var (source, conversion, published) = CustomPickerFixture();
        var (id, column, _, _) = CustomTextFilters[0];
        source["configPageColumns"] = new JsonArray(new JsonObject
        {
            ["id"] = id, ["configPageId"] = CustomEditorPageId, ["configColumnId"] = column,
            ["isInFilter"] = original is { } value ? JsonValue.Create(value) : null,
        });
        var snapshot = Bytes(source);
        var plan = PlanBytes(conversion, snapshot);
        var metadata = Bytes(published);
        var review = CheckPublication(snapshot, plan, metadata);
        Assert.Equal(aligned, review.PublicationAligned);
        if (aligned) Read(snapshot, plan, metadata);
        else Assert.Equal(new PublicationIssue("page-field", id, "legacy-page-field-rule-changed",
            OriginalParentId: CustomEditorPageId, OriginalTargetId: column, Action: "is_in_filter"), Assert.Single(review.Issues));
    }

    [Theory]
    [InlineData("route")]
    [InlineData("option")]
    [InlineData("directory")]
    [InlineData("required")]
    public void Publication_detects_changed_custom_directory_scope_and_button(string scenario)
    {
        var (source, conversion, published) = CustomPickerFixture();
        if (scenario == "route") published["configButtons"]![0]!["sql"] = "/admin/custom/other";
        if (scenario == "required")
            published["configPageColumns"]!.AsArray().Single(row => row!["id"]!.ToString() == CustomDirectoryFieldId)!["isRequired"] = 1;
        if (scenario == "option")
            published["configColumns"]!.AsArray().Single(row => row!["id"]!.ToString() == CustomDirectoryColumnId)!["controlDetail"] =
                """{"table":"config_menu","nameField":"name"}""";
        if (scenario == "directory")
        {
            conversion["configMenus"]![0]!["kind"] = "URL";
            published["configMenus"]![0]!["kind"] = "URL";
        }

        var snapshot = Bytes(source);
        var review = CheckPublication(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        Assert.Contains(review.Issues, issue => issue.Resource == (scenario == "directory" ? "custom-page-directory" : "custom-menu-picker"));
    }

    [Theory]
    [InlineData("seed")]
    [InlineData("button")]
    [InlineData("readback")]
    public async Task Conflict_or_wrong_readback_preserves_custom_picker_and_other_transaction_rows(string scenario)
    {
        var (source, conversion, published) = CustomPickerFixture();
        var snapshot = Bytes(source);
        var plan = Read(snapshot, PlanBytes(conversion, snapshot), Bytes(published));
        var target = new YzpCutoverWriteTests.MemoryTarget(plan);
        InstallLegacyPicker(plan, target);
        var review = await PreviewAsync(plan, Database, target, default);
        if (scenario == "seed")
        {
            var seed = plan.CustomPickerSeeds[0];
            target.Rows.Add((seed.Table, seed.Id), new(seed.Values) { ["delete_no"] = DateTime.UnixEpoch });
        }
        if (scenario == "button") target.Rows[("config_button", 2122980145554919424L)]["sql"] = "/admin/custom/other";
        target.SkipLastCustomPickerBinding = scenario == "readback";

        await Assert.ThrowsAsync<InvalidOperationException>(() => ApplyAsync(plan, Database, target, ReviewDigest(review), default));

        Assert.Equal(0, target.Commits);
        Assert.Equal("config_first_menu", target.Rows[("config_column", Id(CustomDirectoryColumnId))]["join_table"]);
        Assert.DoesNotContain(("config_menu", long.Parse(Workbench)), target.Rows.Keys);
        if (scenario != "readback") Assert.Equal(0, target.Writes);
    }

    private static (JsonObject Source, JsonObject Conversion, JsonObject Published) CustomPickerFixture()
    {
        var (source, conversion, published) = Fixture();
        source["configTables"]!.AsArray().Add(new JsonObject
            { ["id"] = CustomEditorTableId, ["configFirstMenuId"] = Root, ["tableName"] = "config_custom_page" });
        source["configPages"]!.AsArray().Add(new JsonObject
            { ["id"] = CustomEditorPageId, ["configFirstMenuId"] = Root, ["configTableId"] = CustomEditorTableId });
        source["configButtons"]!.AsArray().Add(new JsonObject
            { ["id"] = "2122980145554919424", ["configPageId"] = CustomEditorPageId });
        source["configCustomPages"]!.AsArray().Add(new JsonObject
            { ["id"] = ExampleCustomPage, ["configFirstMenuId"] = Root, ["pagePath"] = "pages/custom/acme" });
        conversion["tableOwners"]!.AsArray().Add(new JsonObject { ["id"] = CustomEditorTableId, ["yzAdminTypeId"] = EditorAdmin });
        conversion["pageOwners"]!.AsArray().Add(new JsonObject
            { ["id"] = CustomEditorPageId, ["kind"] = "GENERATED_PAGE", ["yzAdminTypeId"] = EditorAdmin });
        conversion["pageOwners"]!.AsArray().Add(new JsonObject
            { ["id"] = ExampleCustomPage, ["kind"] = "CUSTOM_PAGE", ["yzAdminTypeId"] = EditorAdmin, ["isQuery"] = 1 });
        return (source, conversion, published);
    }
}
