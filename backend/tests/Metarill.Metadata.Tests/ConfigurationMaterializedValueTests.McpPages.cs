using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    private const string McpDetailTabs = """{"version":1,"mode":"tabs","groups":[{"key":"more","name":"更多"}]}""";

    /// <summary>新建回执保持旧分页文本和长 ID，使用根目录的后台，普通建页无字段或菜单副作用。</summary>
    [Fact]
    public async Task Mcp_pages_create_preserves_defaults_projection_and_menu_ownership()
    {
        using var f = new Fixture();
        f.Get("yz_project", 1)["name"] = "测试项目";
        f.Add("yz_admin_type", Row(("id", 91L), ("yz_project_id", 1L)));
        f.Add("config_menu", Row(("id", 9007199254740997L), ("yz_project_id", 1L), ("yz_admin_type_id", 91L), ("kind", "DIRECTORY")));
        var business = McpPageWriter(f);
        var saved = await business.CreateAsync("10", "1", "9007199254740997",
            JsonSerializer.SerializeToElement(new { name = "选项页", type = 1, detailLayout = McpDetailTabs,
                orderBy = "source_column desc", isListEdit = 1, isLazyQuery = 1, isBeforeGet = 1 }), default);
        var id = SqlRowStore.Id(saved);
        var row = f.Get("config_page", id);
        Assert.Equal("选项页", saved["title"]);
        Assert.Equal("20", saved["pageSize"]);
        Assert.Equal("表", saved["configTableName"]);
        Assert.Equal("测试项目", saved["yzProjectName"]);
        Assert.Equal(91L, saved["yzAdminTypeId"]);
        Assert.Equal("actual_table", row["config_table_table_name"]);
        Assert.Equal(1, row["is_update_edit_columns_only"]);
        Assert.Equal(1, row["is_new"]);
        Assert.Equal(1, row["is_lazy_query"]);
        Assert.Equal(1, row["is_before_get"]);
        Assert.Equal(2, row["mobile_list_page_style_type"]);
        Assert.Equal("source_column desc", row["order_by"]);
        Assert.Equal("tabs", JsonSerializer.Deserialize<JsonElement>(SqlRowStore.Text(row, "detail_layout")).GetProperty("mode").GetString());
        Assert.Equal(id.ToString(CultureInfo.InvariantCulture), JsonSerializer.SerializeToElement(saved, JsonDefaults.Options).GetProperty("id").GetString());
        Assert.Single(f.Provider.Rows["config_menu"]);
        Assert.Single(f.Provider.Rows["config_page_column"]);

        var noMenu = await business.CreateAsync("10", null, null, Patch("""{"name":"普通页","pageSize":"0"}"""), default);
        Assert.Equal(90L, noMenu["yzAdminTypeId"]);
        Assert.Equal("0", noMenu["pageSize"]);
    }

    /// <summary>普通 null 不覆盖布局，已有分组不能被普通修改移除，跨项目和未接通鉴权开关明确拒绝。</summary>
    [Fact]
    public async Task Mcp_pages_update_validates_scope_and_layout_and_rolls_back()
    {
        using var f = new Fixture();
        var business = McpPageWriter(f);
        f.Add("config_menu", Row(("id", 91L), ("yz_project_id", 2L), ("yz_admin_type_id", 90L), ("kind", "DIRECTORY")));
        f.Add("config_menu", Row(("id", 92L), ("yz_project_id", 1L), ("yz_admin_type_id", 90L), ("kind", "DIRECTORY"), ("parent_menu_id", 91L)));
        var row = f.Get("config_page", 30);
        row["title"] = "保留标题";
        row["is_before_get"] = 1;
        row["detail_layout"] = McpDetailTabs;
        f.Get("config_page_column", 40)["detail_group_key"] = "more";
        var snapshot = f.Snapshot();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => business.CreateAsync("10", "2", null, Patch("""{"name":"越权"}"""), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => business.CreateAsync("10", null, "91", Patch("""{"name":"越权"}"""), default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => business.CreateAsync("10", null, "92", Patch("""{"name":"子目录"}"""), default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => business.UpdateAsync("30", Patch("""{"isNoCheck":1}"""), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => business.UpdateAsync("30",
            JsonSerializer.SerializeToElement(new { name = "应回滚", detailLayout = "" }), default));
        Assert.Equal(snapshot, f.Snapshot());
        await Assert.ThrowsAsync<ArgumentException>(() => business.UpdateAsync("30", Patch("""{"pageSize":"1001"}"""), default));
        Assert.Equal(30L, await business.UpdateAsync("30",
            Patch("""{"name":"新名称","detailLayout":null,"title":null,"isBeforeGet":null,"pageSize":"25","mobileListPageStyleType":3}"""), default));
        row = f.Get("config_page", 30);
        Assert.Equal("新名称", row["name"]);
        Assert.Equal("保留标题", row["title"]);
        Assert.Equal(McpDetailTabs, row["detail_layout"]);
        Assert.Equal(25, row["page_size"]);
        Assert.Equal(3, row["mobile_list_page_style_type"]);
        Assert.Equal(1, row["is_before_get"]);
        await business.UpdateAsync("30", Patch("""{"isBeforeGet":0}"""), default);
        Assert.Equal(0, f.Get("config_page", 30)["is_before_get"]);
    }

    /// <summary>页面、字段、按钮、菜单和主子配置在同一事务软删，从属写入失败后全部恢复。</summary>
    [Fact]
    public async Task Mcp_pages_delete_cascades_owned_configuration_and_rolls_back_write_failure()
    {
        using var f = new Fixture();
        var business = McpPageWriter(f);
        f.Add("config_page", Row(("id", 31L), ("yz_project_id", 1L), ("config_table_id", 10L), ("yz_admin_type_id", 90L)));
        f.Add("config_button", Row(("id", 70L), ("yz_project_id", 1L), ("config_page_id", 30L)));
        f.Add("config_menu", Row(("id", 71L), ("yz_project_id", 1L), ("config_page_id", 30L), ("kind", "GENERATED_PAGE")));
        f.Add("config_menu", Row(("id", 74L), ("yz_project_id", 2L), ("config_page_id", 30L), ("kind", "GENERATED_PAGE")));
        f.Add("config_child", Row(("id", 72L), ("yz_project_id", 1L), ("parent_config_page_id", 31L), ("child_config_page_id", 30L)));
        f.Add("config_child", Row(("id", 73L), ("yz_project_id", 1L), ("parent_config_page_id", 30L), ("child_config_page_id", 31L)));
        var snapshot = f.Snapshot();
        f.Provider.SkipWrite = (sql, _) => sql.StartsWith("UPDATE `config_child`", StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => business.DeleteAsync("30", default));
        Assert.Equal(snapshot, f.Snapshot());

        f.Provider.SkipWrite = null;
        Assert.Equal(30L, await business.DeleteAsync("30", default));
        foreach (var (table, id) in new[] { ("config_page", 30L), ("config_page_column", 40L), ("config_button", 70L), ("config_menu", 71L), ("config_child", 72L), ("config_child", 73L) })
            Assert.IsType<DateTime>(f.Get(table, id)["delete_no"]);
        Assert.Null(f.Get("config_page", 31).GetValueOrDefault("delete_no"));
        Assert.Null(f.Get("config_table", 10).GetValueOrDefault("delete_no"));
        Assert.Null(f.Get("config_column", 20).GetValueOrDefault("delete_no"));
        Assert.Null(f.Get("config_menu", 74).GetValueOrDefault("delete_no"));
    }

    /// <summary>测试沿用实际配置守卫、项目锁和配置观察器。</summary>
    private static McpPageConfigurationBusiness McpPageWriter(Fixture f)
    {
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        return new(f.Store, f.Authorization, f.Ids, [security, guard], [f.Observer]);
    }
}
