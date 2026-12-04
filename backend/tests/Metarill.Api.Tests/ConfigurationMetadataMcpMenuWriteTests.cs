using Metarill.Api.Mcp;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Api.Tests;

public sealed partial class ConfigurationMetadataMcpTests
{
    /// <summary>菜单详情和列表都返回当前登记路径，兼容数据库里保存过旧路由的入口。</summary>
    [Fact]
    public async Task Legacy_menu_reads_current_custom_page_route_in_both_projections()
    {
        using var fixture = new ReadFixture();
        var token = CancellationToken.None;
        var (menus, auth) = (fixture.Menus, fixture.Authorization);
        var detail = Success(await ConfigurationMetadataMcpTools.GetSecondMenu(Id(Menu + 3), menus, auth, Logger, token));
        var list = await menus.ListForMcpAsync(Id(Menu), first: false, token);
        Assert.Equal("/pages/custom/demo", detail.GetProperty("navigateUrl").GetString());
        Assert.Equal("/pages/custom/demo", Assert.Single(list, row => Equals(row["id"], Id(Menu + 3)))["navigateUrl"]);
        Assert.Empty(fixture.Provider.MenuWrites);
    }

    /// <summary>六个原工具操作实际单表树，原地改名、移动、重绑和逻辑删除可经原只读工具回读。</summary>
    [Fact]
    public async Task Legacy_menu_tools_save_move_rebind_and_delete_the_same_node()
    {
        using var fixture = new ReadFixture();
        fixture.Provider.EnableMenuWrites = true;
        fixture.Provider.AddCustomPage(Custom + 1, "pages/custom/unbound");
        var (menus, auth) = (fixture.Menus, fixture.Authorization);
        var token = CancellationToken.None;
        var root = Success(await ConfigurationMetadataMcpTools.CreateFirstMenu(Id(Project), " 新目录 ", menus, auth, Logger, token, sortNo: "12", iconName: "folder"));
        var rootId = root.GetProperty("id").GetString()!;
        Assert.Equal("12", root.GetProperty("sortNo").GetString());
        Assert.Equal(Id(Admin), root.GetProperty("yzAdminTypeId").GetString());
        Assert.Equal("新目录", root.GetProperty("name").GetString());
        Success(await ConfigurationMetadataMcpTools.UpdateFirstMenu(rootId, menus, auth, Logger, token,
            name: "已改目录", isHidden: 1));
        var savedRoot = Success(await ConfigurationMetadataMcpTools.GetFirstMenu(rootId, menus, auth, Logger, token));
        Assert.Equal("已改目录", savedRoot.GetProperty("name").GetString());
        Assert.Equal(1, savedRoot.GetProperty("isHidden").GetInt32());
        Assert.Equal("folder", savedRoot.GetProperty("iconName").GetString());

        var child = Success(await ConfigurationMetadataMcpTools.CreateSecondMenu(rootId, "客户管理", menus, auth, Logger, token,
            sortNo: -2, configPageId: Id(Page + 1), configCustomPageId: "", configTableId: Id(Table), isShowCount: 1));
        var childId = child.GetProperty("id").GetString()!;
        Assert.Equal("/pages/yzp/fixture_table-list-" + Id(Page + 1), child.GetProperty("navigateUrl").GetString());
        Assert.Equal(Id(Table), child.GetProperty("configTableId").GetString());
        Assert.Equal(-2, child.GetProperty("sortNo").GetInt32());
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.DeleteFirstMenu(rootId, menus, auth, Logger, token));

        var receipt = Success(await ConfigurationMetadataMcpTools.UpdateSecondMenu(childId, menus, auth, Logger, token,
            firstMenuId: Id(Menu), configPageId: "", configCustomPageId: ""));
        Assert.Equal(childId, receipt.GetProperty("id").GetString());
        var changed = fixture.Provider.MenuWrites.Last().Fields.Keys.Order(StringComparer.Ordinal);
        Assert.Equal(["parent_menu_id", "update_manager_id", "update_time"], changed);
        var moved = Success(await ConfigurationMetadataMcpTools.GetSecondMenu(childId, menus, auth, Logger, token));
        Assert.Equal(Id(Menu), moved.GetProperty("configFirstMenuId").GetString());
        Assert.Equal(Id(Page + 1), moved.GetProperty("configPageId").GetString());
        Assert.Equal(child.GetProperty("navigateUrl").GetString(), moved.GetProperty("navigateUrl").GetString());

        Success(await ConfigurationMetadataMcpTools.UpdateSecondMenu(childId, menus, auth, Logger, token, configCustomPageId: Id(Custom + 1)));
        var rebound = Success(await ConfigurationMetadataMcpTools.GetSecondMenu(childId, menus, auth, Logger, token));
        Assert.Equal("/pages/custom/unbound", rebound.GetProperty("navigateUrl").GetString());
        Assert.Equal(Id(Custom + 1), rebound.GetProperty("configCustomPageId").GetString());
        Assert.Equal(0, rebound.GetProperty("isShowCount").GetInt32());

        Success(await ConfigurationMetadataMcpTools.DeleteSecondMenu(childId, menus, auth, Logger, token));
        Success(await ConfigurationMetadataMcpTools.DeleteFirstMenu(rootId, menus, auth, Logger, token));
        Forbidden(await ConfigurationMetadataMcpTools.GetSecondMenu(childId, menus, auth, Logger, token));
        Forbidden(await ConfigurationMetadataMcpTools.GetFirstMenu(rootId, menus, auth, Logger, token));
        Assert.Equal(7, fixture.Provider.MenuWrites.Count);
        Assert.NotNull(fixture.Provider.MenuWrites[^1].Fields["delete_no"]);
        Assert.NotNull(fixture.Provider.MenuWrites[^2].Fields["delete_no"]);
    }

    /// <summary>同一页面被占用时，原新增和改绑都不能绕过项目事务，已绑入口仍可改名。</summary>
    [Fact]
    public async Task Legacy_menu_tools_reject_an_occupied_page_without_changing_the_existing_binding()
    {
        using var fixture = new ReadFixture();
        fixture.Provider.EnableMenuWrites = true;
        var (menus, auth) = (fixture.Menus, fixture.Authorization);
        var token = CancellationToken.None;

        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateSecondMenu(Id(Menu), "重复标准页", menus, auth,
            Logger, token, configPageId: Id(Page)));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateSecondMenu(Id(Menu), "重复自定义页", menus, auth,
            Logger, token, configCustomPageId: Id(Custom)));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.UpdateSecondMenu(Id(Menu + 3), menus, auth,
            Logger, token, configPageId: Id(Page)));
        Assert.Empty(fixture.Provider.MenuWrites);

        Success(await ConfigurationMetadataMcpTools.UpdateSecondMenu(Id(Menu + 2), menus, auth, Logger, token,
            name: "改名但保留页面", configPageId: Id(Page)));
        var fields = Assert.Single(fixture.Provider.MenuWrites).Fields.Keys;
        Assert.Contains("name", fields);
        Assert.DoesNotContain("config_page_id", fields);
    }

    /// <summary>验证项目、后台、树层级和导航绑定错误在写入前拒绝。</summary>
    [Fact]
    public async Task Legacy_menu_tools_reject_mismatched_references_and_preserve_nested_nodes()
    {
        using var fixture = new ReadFixture();
        fixture.Provider.EnableMenuWrites = true;
        fixture.Provider.AddAdmin(Admin + 2);
        var (menus, auth) = (fixture.Menus, fixture.Authorization);
        var token = CancellationToken.None;
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity with { GrantId = 9 };
        Forbidden(await ConfigurationMetadataMcpTools.DeleteSecondMenu(Id(Menu + 3), menus, auth, Logger, token));
        Assert.Equal(0, fixture.Provider.Reads);
        fixture.Context.Items[typeof(AuthenticatedIdentity)] = fixture.Identity;

        Forbidden(await ConfigurationMetadataMcpTools.CreateFirstMenu(Id(Project + 1), "越界", menus, auth, Logger, token));
        Error("YZP_INVALID_ARGUMENT", await ConfigurationMetadataMcpTools.CreateFirstMenu(Id(Project), "非法排序", menus, auth, Logger, token, sortNo: "abc"));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateFirstMenu(Id(Project), "未选后台", menus, auth, Logger, token));
        Forbidden(await ConfigurationMetadataMcpTools.CreateSecondMenu(Id(Menu + 4), "异项目", menus, auth, Logger, token));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateSecondMenu(Id(Menu), "双目标", menus, auth, Logger, token,
            configPageId: Id(Page), configCustomPageId: Id(Custom)));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.CreateSecondMenu(Id(Menu), "表不匹配", menus, auth, Logger, token,
            configPageId: Id(Page), configTableId: Id(Table + 1)));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.DeleteSecondMenu(Id(Menu + 1), menus, auth, Logger, token));
        Assert.Empty(fixture.Provider.MenuWrites);

        var another = Success(await ConfigurationMetadataMcpTools.CreateFirstMenu(Id(Project), "另一目录", menus, auth, Logger, token, adminTypeId: Id(Admin)));
        var anotherId = another.GetProperty("id").GetString()!;
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.UpdateSecondMenu(Id(Menu + 2), menus, auth, Logger, token, firstMenuId: anotherId));
        Success(await ConfigurationMetadataMcpTools.UpdateSecondMenu(Id(Menu + 2), menus, auth, Logger, token, firstMenuId: Id(Menu)));
        Assert.Single(fixture.Provider.MenuWrites);

        Success(await ConfigurationMetadataMcpTools.UpdateFirstMenu(anotherId, menus, auth, Logger, token, adminTypeId: Id(Admin + 2)));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.UpdateSecondMenu(Id(Menu + 3), menus, auth, Logger, token, firstMenuId: anotherId));
        Forbidden(await ConfigurationMetadataMcpTools.CreateSecondMenu(anotherId, "跨后台页面", menus, auth, Logger, token, configPageId: Id(Page)));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.UpdateFirstMenu(anotherId, menus, auth, Logger, token, adminTypeId: ""));
        fixture.Provider.AddMenuGrant(long.Parse(anotherId));
        Error("YZP_VALIDATION_FAILED", await ConfigurationMetadataMcpTools.UpdateFirstMenu(anotherId, menus, auth, Logger, token, adminTypeId: Id(Admin)));
        Assert.Equal(2, fixture.Provider.MenuWrites.Count);
        Assert.Equal(Id(Menu + 1), Success(await ConfigurationMetadataMcpTools.GetSecondMenu(Id(Menu + 2), menus, auth, Logger, token))
            .GetProperty("parentMenuId").GetString());
    }
}
