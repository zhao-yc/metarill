using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>新增登记和生成按钮分别归属实际页面，更新保持原关联及普通 null 语义。</summary>
    [Fact]
    public async Task Mcp_buttons_register_and_read_both_page_kinds_without_changing_ownership()
    {
        using var f = new Fixture();
        f.Add("config_custom_page", Row(("id", 9007199254740997L), ("yz_project_id", 1L), ("yz_admin_type_id", 90L),
            ("name", "自定义页"), ("page_path", "pages/custom/grants")));
        f.Add("config_custom_page", Row(("id", 91L), ("yz_project_id", 2L), ("yz_admin_type_id", 90L)));
        f.Add("config_custom_page", Row(("id", 92L), ("yz_project_id", 1L)));
        var writer = McpButtonWriter(f);
        var before = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.CreateCustomAsync("91", "外部", null, default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.CreateCustomAsync("92", "无归属", null, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.CreateStandardAsync("30",
            new("原按钮", "Grid", 1, null, null, null, null, "/admin/custom/stock", null, null, null, null), "10", "2", null, default));
        Assert.Equal(before, f.Snapshot());

        var saved = await writer.CreateCustomAsync("9007199254740997", "新盘点", -2, default);
        var id = SqlRowStore.Id(saved);
        var textId = id.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(9007199254740997L, saved["configCustomPageId"]);
        Assert.Equal("自定义页", saved["configCustomPageName"]);
        Assert.Null(saved["configPageId"]);
        Assert.Equal("Edit", saved["place"]);
        Assert.Equal(4, saved["actionType"]);
        Assert.Equal(-2, saved["sortNo"]);
        Assert.Equal("", saved["sql"]);
        Assert.Equal("Normal", saved["visibleScheme"]);
        Assert.Equal("NotSave", saved["saveOption"]);

        var standard = await writer.CreateStandardAsync("30", new("原按钮", "Grid", 1, null, null, null,
            null, "/admin/custom/stock", null, null, null, null), "10", "1", 1, default);
        Assert.Equal(30L, standard["configPageId"]);
        Assert.Equal("原页", standard["configPageName"]);
        Assert.Equal(10L, standard["configTableId"]);
        Assert.Null(standard["configCustomPageId"]);
        Assert.Equal(1, standard["isBatchSelectButton"]);
        var empty = new McpButtonOptions(null, null, null, null, null, null, null, null, null, null, null, null);
        before = f.Snapshot();
        Assert.Equal(id, await writer.UpdateAsync(textId, empty, default));
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(id, await writer.UpdateAsync(textId, empty with { Name = "盘点", SortNo = 0 }, default));
        var row = f.Get("config_button", id);
        Assert.Equal("盘点", row["name"]);
        Assert.Equal(0, row["sort_no"]);
        Assert.Equal(9007199254740997L, row["config_custom_page_id"]);
    }

    /// <summary>在同一事务里，允许明确撤销之后注销；角色和页面原关联在任何拒绝后都保留。</summary>
    [Fact]
    public async Task Mcp_custom_button_and_page_cannot_be_removed_while_they_are_referenced()
    {
        using var f = new Fixture();
        f.Add("config_custom_page", Row(("id", 90L), ("yz_project_id", 1L), ("yz_admin_type_id", 90L),
            ("name", "自定义页"), ("page_path", "pages/custom/grants")));
        f.Add("yz_admin_type", Row(("id", 91L), ("yz_project_id", 1L)));
        f.Add("config_menu", Row(("id", 92L), ("kind", "DIRECTORY"), ("yz_admin_type_id", 91L), ("yz_project_id", 1L)));
        var writer = McpButtonWriter(f);
        var id = SqlRowStore.Id(await writer.CreateCustomAsync("90", "结算", null, default));
        var textId = id.ToString(CultureInfo.InvariantCulture);
        f.Add("yz_role_permission", Row(("id", 93L), ("config_button_id", id), ("yz_role_id", 71L), ("permission_values", "[]")));
        var pages = McpCustomPageWriter(f);
        var before = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.DeleteAsync(textId, default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => pages.DeleteAsync("90", default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => pages.SetAuthorizationAsync("90", "92", null, null, null, null, null, default));
        Assert.Equal(before, f.Snapshot());
        f.Get("yz_role_permission", 93)["delete_no"] = new DateTime(2026, 12, 1);
        Assert.Equal(id, await writer.DeleteAsync(textId, default));
        Assert.IsType<DateTime>(f.Get("config_button", id)["delete_no"]);
        var moved = await pages.SetAuthorizationAsync("90", "92", null, null, null, null, null, default);
        Assert.Equal(91L, moved["yzAdminTypeId"]);
        Assert.Equal(90L, await pages.DeleteAsync("90", default));
    }

    /// <summary>原 sql JSON 归一后写入，改变按钮位置或批选不能留下不可执行的定义。</summary>
    [Fact]
    public async Task Mcp_button_input_configuration_compacts_and_validates_the_merged_options()
    {
        using var fixture = new Fixture();
        var writer = McpButtonWriter(fixture);
        var sql = "{" + new string(' ', 525) +
            """
            "path":"/admin/custom/billing/complete","inputDialog":{"fields":[{"key":"memo","label":"业务说明","type":"textarea"},{"key":"flags","label":"范围","type":"checkbox","options":[{"label":"甲","value":"A"},{"label":"乙","value":"B"}]}]}}
            """;
        var options = new McpButtonOptions("原弹窗", "Edit", 1, null, null, null, null, sql, null, null, "NotSave", null);
        var before = fixture.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.CreateStandardAsync("30", options, "10", "1", 1, default));
        Assert.Equal(before, fixture.Snapshot());
        var record = await writer.CreateStandardAsync("30", options, "10", "1", null, default);
        var normalized = Assert.IsType<string>(record["sql"]);
        Assert.InRange(normalized.Length, 1, 500);
        Assert.Contains("业务说明", normalized);
        Assert.Contains("\"type\":\"checkbox\"", normalized);
        var id = SqlRowStore.Id(record).ToString(CultureInfo.InvariantCulture);
        before = fixture.Snapshot();
        var invalid = options with { Sql = normalized.Replace("\"value\":\"B\"", "\"value\":\"A\"", StringComparison.Ordinal) };
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.UpdateAsync(id, invalid, default));
        Assert.Equal(before, fixture.Snapshot());
        var patch = new McpButtonOptions(null, "Grid", null, null, null, null, null, null, null, null, null, null);
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.UpdateAsync(id, patch, default));
        Assert.Equal(before, fixture.Snapshot());
    }

    private static McpButtonConfigurationBusiness McpButtonWriter(Fixture f)
    {
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        return new(f.Store, new(f.Store, f.Authorization), f.Authorization, f.Ids,
            [security, new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security)], [f.Observer]);
    }
}
