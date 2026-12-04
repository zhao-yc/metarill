using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Generation;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>旧参数走真实唯一后台，保存默认值、原路径文本、字符串 ID 和选择性更新。</summary>
    [Fact]
    public async Task Mcp_custom_page_registration_preserves_defaults_and_update_presence()
    {
        using var f = new Fixture();
        f.Get("yz_project", 1)["name"] = "当前项目";
        var writer = McpCustomPageWriter(f);
        var saved = await writer.CreateAsync("1", null, new("登记", "/pages/custom/register", null, null, null, null, null), default);
        var id = SqlRowStore.Id(saved);
        var textId = id.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(90L, saved["yzAdminTypeId"]);
        Assert.Equal("当前项目", saved["yzProjectName"]);
        Assert.Equal("custom", saved["navigationStyle"]);
        Assert.Equal(0, saved["enablePullDownRefresh"]);
        Assert.Equal(1, saved["isShowLeft"]);
        Assert.Equal(1, saved["isShowTop"]);
        Assert.Equal(0, saved["sortNo"]);
        Assert.Equal("/pages/custom/register", saved["pagePath"]);
        Assert.Equal(textId, JsonSerializer.SerializeToElement(saved, JsonDefaults.Options).GetProperty("id").GetString());
        var before = f.Snapshot();
        await writer.UpdateAsync(textId, new(null, null, null, null, null, null, null), default);
        Assert.Equal(before, f.Snapshot());
        var next = await writer.UpdateAsync(textId, new("改名", null, "", 1, 0, null, -4), default);
        Assert.Equal("改名", next["name"]);
        Assert.Equal("/pages/custom/register", next["pagePath"]);
        Assert.Equal("", next["navigationStyle"]);
        Assert.Equal(1, next["enablePullDownRefresh"]);
        Assert.Equal(0, next["isShowLeft"]);
        Assert.Equal(1, next["isShowTop"]);
        Assert.Equal(-4, next["sortNo"]);
        Assert.False(f.Provider.Rows.ContainsKey("config_menu"));
    }

    /// <summary>拒绝跨项目和歧义后台选择，后台 ID 按完整 Int64 保存。</summary>
    [Fact]
    public async Task Mcp_custom_page_registration_requires_an_owned_backend_and_internal_route()
    {
        using var f = new Fixture();
        f.Add("yz_admin_type", Row(("id", 91L), ("yz_project_id", 2L)));
        f.Add("yz_admin_type", Row(("id", 9007199254740997L), ("yz_project_id", 1L)));
        var writer = McpCustomPageWriter(f);
        var options = new McpCustomPageOptions("页面", "pages/custom/valid", null, null, null, null, null);
        var before = f.Snapshot();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.CreateAsync("2", "91", options, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.CreateAsync("1", "91", options, default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.CreateAsync("1", null, options, default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.CreateAsync("1", "90", options with { PagePath = "pages/custom/../invalid" }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.CreateAsync("1", "90", options with { IsShowTop = 2 }, default));
        Assert.Equal(before, f.Snapshot());
        var saved = await writer.CreateAsync("1", "9007199254740997", options, default);
        Assert.Equal("9007199254740997", JsonSerializer.SerializeToElement(saved, JsonDefaults.Options).GetProperty("yzAdminTypeId").GetString());
    }

    /// <summary>普通更新按既有菜单后台规则回滚，删除拒绝活动导航引用。</summary>
    [Fact]
    public async Task Mcp_custom_page_delete_preserves_active_menu_references_and_update_rollback()
    {
        using var f = new Fixture();
        var writer = McpCustomPageWriter(f);
        var saved = await writer.CreateAsync("1", "90", new("页面", "pages/custom/test", null, null, null, null, null), default);
        var id = SqlRowStore.Id(saved);
        var textId = id.ToString(CultureInfo.InvariantCulture);
        f.Add("config_menu", Row(("id", 92L), ("config_custom_page_id", id), ("yz_project_id", 1L),
            ("yz_admin_type_id", 91L), ("kind", "CUSTOM_PAGE")));
        var before = f.Snapshot();
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.UpdateAsync(textId, new("应回滚", null, null, null, null, null, null), default));
        Assert.Equal(before, f.Snapshot());

        f.Get("config_menu", 92)["yz_admin_type_id"] = 90L;
        before = f.Snapshot();
        var reason = await Assert.ThrowsAsync<BusinessRuleException>(() => writer.DeleteAsync(textId, default));
        Assert.Contains("菜单引用", reason.Message);
        Assert.Equal(before, f.Snapshot());

        var tombstone = new DateTime(2026, 12, 1);
        f.Get("config_menu", 92)["delete_no"] = tombstone;
        Assert.Equal(id, await writer.DeleteAsync(textId, default));
        Assert.IsType<DateTime>(f.Get("config_custom_page", id)["delete_no"]);
        Assert.Equal(tombstone, f.Get("config_menu", 92)["delete_no"]);
    }

    /// <summary>由原配置入口更新路径后，整项目生成请求必须使用同一页面的新路径。</summary>
    [Fact]
    public async Task Published_generation_request_uses_the_current_registered_custom_page_path()
    {
        using var f = new Fixture();
        const long rootId = 92L, menuId = 93L;
        const string oldPath = "/pages/custom/stock_old", newPath = "/pages/custom/stock_new";
        f.Add("config_column", Row(("id", 21L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "id"), ("name", "标识"), ("logical_type", "int64"), ("is_db_not_null", 1)));
        var writer = McpCustomPageWriter(f);
        var registered = await writer.CreateAsync("1", "90", new("库存", oldPath, null, null, null, null, null), default);
        var id = SqlRowStore.Id(registered);
        f.Add("config_menu", Row(("id", rootId), ("kind", "DIRECTORY"), ("yz_project_id", 1L), ("yz_admin_type_id", 90L)));
        f.Add("config_menu", Row(("id", menuId), ("kind", "CUSTOM_PAGE"), ("yz_project_id", 1L), ("yz_admin_type_id", 90L),
            ("parent_menu_id", rootId), ("config_custom_page_id", id), ("navigate_url", oldPath)));
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var before = LocalGenerationUpdater.CreateRequest(await metadata.LoadProjectAsync("1"), "generate-project-config");

        await writer.UpdateAsync(id.ToString(CultureInfo.InvariantCulture), new(null, newPath, null, null, null, null, null), default);
        var snapshot = await metadata.LoadProjectAsync("1");
        var request = LocalGenerationUpdater.CreateRequest(snapshot, "generate-project-config");
        LocalGenerationUpdater.ValidateRequest(request);
        Assert.NotEqual(before.RequestSha256, request.RequestSha256);
        Assert.Equal(newPath, Assert.Single(request.Metadata.ConfigCustomPages).PagePath);
        var menu = Assert.Single(request.Metadata.ConfigMenus, item => item.Id == "93");
        Assert.Equal(newPath, menu.NavigateUrl);
        Assert.Equal(id.ToString(CultureInfo.InvariantCulture), menu.ConfigCustomPageId);
        Assert.Equal("92", menu.ParentMenuId);
        Assert.Equal("90", menu.YzAdminTypeId);
        Assert.Equal(oldPath, f.Get("config_menu", menuId)["navigate_url"]);

        // 手工拼接的离线元数据仍须通过路由一致性检查。
        Assert.Single(snapshot.ConfigMenus, item => item.Id == "93").NavigateUrl = oldPath;
        var error = Assert.Throws<InvalidOperationException>(() => LocalGenerationUpdater.CreateRequest(snapshot, "generate-project-config"));
        Assert.Contains("路由不一致", error.Message);
    }

    private static McpCustomPageConfigurationBusiness McpCustomPageWriter(Fixture f)
    {
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        return new(f.Store, f.Authorization, f.Ids, [security, new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security)], [f.Observer]);
    }

    /// <summary>与原工具一样明确清空一级菜单，保留页面后台归属、现有导航和角色授权。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Mcp_custom_page_can_clear_saved_directory_without_reassigning_owner(string emptyDirectory)
    {
        using var f = new Fixture();
        const long root = 92L, menu = 93L, grant = 94L;
        var writer = McpCustomPageWriter(f);
        var row = await writer.CreateAsync("1", "90", new("登记", "pages/custom/clear_menu", null, null, null, null, null), default);
        var id = SqlRowStore.Id(row);
        var textId = id.ToString(CultureInfo.InvariantCulture);
        f.Add("config_menu", Row(("id", root), ("kind", "DIRECTORY"), ("yz_admin_type_id", 90L), ("yz_project_id", 1L)));
        await writer.SetAuthorizationAsync(textId, "92", 1, null, null, null, null, default);
        f.Add("config_menu", Row(("id", menu), ("kind", "CUSTOM_PAGE"), ("parent_menu_id", root),
            ("config_custom_page_id", id), ("yz_admin_type_id", 90L), ("yz_project_id", 1L)));
        f.Add("yz_role_permission", Row(("id", grant), ("config_page_id", id), ("yz_role_id", 71L),
            ("permission_values", """["is_query"]""")));
        var navigation = JsonSerializer.Serialize(f.Get("config_menu", menu));
        var permission = JsonSerializer.Serialize(f.Get("yz_role_permission", grant));
        var unchanged = await writer.SetAuthorizationAsync(textId, null, null, null, null, null, null, default);
        Assert.Equal(root, unchanged["configFirstMenuId"]);

        // 同一请求的动作校验失败时，明确清空也不能部分写入。
        var before = f.Snapshot();
        var denied = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            writer.SetAuthorizationAsync(textId, emptyDirectory, 0, null, null, null, null, default));
        Assert.Contains("角色动作授权", denied.Message);
        Assert.Equal(before, f.Snapshot());

        var cleared = await writer.SetAuthorizationAsync(textId, emptyDirectory, null, null, null, null, 1, default);
        Assert.Null(cleared["configFirstMenuId"]);
        Assert.Null(f.Get("config_custom_page", id)["config_first_menu_id"]);
        Assert.Equal(90L, cleared["yzAdminTypeId"]);
        Assert.Equal(1, cleared["isQuery"]);
        Assert.Equal(1, cleared["isExport"]);
        Assert.Equal(navigation, JsonSerializer.Serialize(f.Get("config_menu", menu)));
        Assert.Equal(permission, JsonSerializer.Serialize(f.Get("yz_role_permission", grant)));

        before = f.Snapshot();
        await writer.SetAuthorizationAsync(textId, emptyDirectory, null, null, null, null, null, default);
        Assert.Equal(before, f.Snapshot());
        var rebound = await writer.SetAuthorizationAsync(textId, " 92 ", null, null, null, null, null, default);
        Assert.Equal(root, rebound["configFirstMenuId"]);
    }

    /// <summary>明确加入和移除动作，活动权限阻止关闭、换后台和删除登记。</summary>
    [Fact]
    public async Task Mcp_custom_page_actions_are_partial_and_preserve_current_grants()
    {
        using var f = new Fixture();
        var writer = McpCustomPageWriter(f);
        var row = await writer.CreateAsync("1", "90", new("登记", "pages/custom/grants", null, null, null, null, null), default);
        var id = SqlRowStore.Id(row);
        var textId = id.ToString(CultureInfo.InvariantCulture);
        f.Add("yz_admin_type", Row(("id", 91L), ("yz_project_id", 1L)));
        f.Add("config_menu", Row(("id", 92L), ("kind", "DIRECTORY"), ("yz_admin_type_id", 91L), ("yz_project_id", 1L)));
        f.Add("config_menu", Row(("id", 93L), ("kind", "DIRECTORY"), ("yz_admin_type_id", 91L), ("yz_project_id", 2L)));
        Assert.Equal(0, row["isQuery"]);
        var saved = await writer.SetAuthorizationAsync(textId, null, 1, null, 1, null, null, default);
        Assert.Equal(1, saved["isQuery"]);
        Assert.Equal(1, saved["isUpdate"]);
        Assert.Equal(0, saved["isDelete"]);
        f.Add("yz_role_permission", Row(("id", 94L), ("config_page_id", id), ("yz_role_id", 71L), ("permission_values", """["is_update"]""")));
        var before = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.SetAuthorizationAsync(textId, null, null, null, 0, null, null, default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.SetAuthorizationAsync(textId, "92", null, null, null, null, null, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.SetAuthorizationAsync(textId, "93", null, null, null, null, null, default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.DeleteAsync(textId, default));
        Assert.Equal(before, f.Snapshot());
        await writer.SetAuthorizationAsync(textId, null, 0, null, null, null, null, default);
        Assert.Equal(0, f.Get("config_custom_page", id)["is_query"]);
        Assert.Equal(1, f.Get("config_custom_page", id)["is_update"]);
        f.Get("yz_role_permission", 94)["delete_no"] = new DateTime(2026, 12, 1);
        saved = await writer.SetAuthorizationAsync(textId, "92", null, null, 0, null, 1, default);
        Assert.Equal(91L, saved["yzAdminTypeId"]);
        Assert.Equal(0, saved["isUpdate"]);
        Assert.Equal(1, saved["isExport"]);
    }
}
