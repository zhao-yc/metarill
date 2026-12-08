using System.Text.Json;
using Metarill.Runtime;
using Metarill.Runtime.Compatibility;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Metarill.Agent.Tests;

public sealed class MenuWorkbenchMutationTests
{
    private const long Root = 4810, Menu = 4811, CurrentPage = 4812, NextPage = 4813, Table = 4814;
    private const long OtherRoot = 4816, NestedDirectory = 4817;

    /// <summary>正常认证后，导航保留授权页面的上级目录，隐藏空分组及只有不可见页面的分组。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Navigation_prunes_groups_using_visible_children_and_real_role(bool super)
    {
        using var f = new PrincipalRealmFixture(super: super);
        const long emptyRoot = 4830, hiddenRoot = 4831, emptyNested = 4832, hiddenPage = 4833;
        var project = long.Parse(f.PlatformProject);
        var admin = long.Parse(f.PlatformAdmin);
        var published = f.Registry.Platform.ConfigMenus.Where(menu => menu.Kind == "GENERATED_PAGE" &&
            menu.YzAdminTypeId == f.PlatformAdmin).Select(menu => long.Parse(menu.Id)).Take(3).ToArray();
        f.Add("config_table", ("id", Table), ("yz_project_id", project), ("table_name", "menu_navigation_record"));
        foreach (var pageId in new[] { CurrentPage, NextPage, hiddenPage })
            f.Add("config_page", ("id", pageId), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("name", "页面"), ("config_table_id", Table));
        foreach (var id in new[] { Root, OtherRoot, emptyRoot, hiddenRoot })
            f.Add("config_menu", ("id", id), ("yz_project_id", project), ("yz_admin_type_id", admin), ("name", "分组"), ("kind", "DIRECTORY"));
        foreach (var id in new[] { NestedDirectory, emptyNested })
            f.Add("config_menu", ("id", id), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("name", "子目录"), ("kind", "DIRECTORY"), ("parent_menu_id", Root));
        foreach (var (id, pageId, parent, hidden) in new[]
        {
            (published[0], CurrentPage, NestedDirectory, 0), (published[1], NextPage, OtherRoot, 0), (published[2], hiddenPage, hiddenRoot, 1)
        })
            f.Add("config_menu", ("id", id), ("yz_project_id", project), ("yz_admin_type_id", admin), ("name", "入口"),
                ("kind", "GENERATED_PAGE"), ("parent_menu_id", parent), ("config_page_id", pageId), ("is_hidden", hidden));
        f.Add("yz_role_permission", ("id", 4834L), ("yz_role_id", 10L), ("yz_project_id", project), ("config_menu_id", published[0]));
        var business = new MenuWorkbenchBusiness(f.Store, new MetadataRepository(f.Store, f.Registry), await Authorize(f), f.Ids);

        var navigation = JsonSerializer.SerializeToElement(await business.NavigationAsync(), JsonDefaults.Options);
        var roots = navigation.EnumerateArray().ToArray();
        Assert.Equal(super ? new[] { Root.ToString(), OtherRoot.ToString() } : [Root.ToString()],
            roots.Select(node => node.GetProperty("menu_id").GetString()));
        var folders = roots[0].GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(super ? new[] { NestedDirectory.ToString(), emptyNested.ToString() } : [NestedDirectory.ToString()],
            folders.Select(node => node.GetProperty("menu_id").GetString()));
        var entry = Assert.Single(folders[0].GetProperty("children").EnumerateArray());
        Assert.Equal(published[0].ToString(), entry.GetProperty("menu_id").GetString());
        Assert.Equal(CurrentPage.ToString(), entry.GetProperty("target").GetProperty("pageId").GetString());
        Assert.Equal(9, f.Provider.Rows["config_menu"].Count);
    }

    /// <summary>原 Web 保存入口必须保留一级分组身份，含子项的目录不能整体跨组。</summary>
    [Theory]
    [InlineData("branch", "含子菜单的目录不能跨分组移动")]
    [InlineData("root-down", "一级分组不能改成页面或移动到其他节点下")]
    [InlineData("root-as-page", "一级分组不能改成页面或移动到其他节点下")]
    [InlineData("nested-up", "请选择有效的上级分组或目录")]
    [InlineData("root-with-parent", "一级分组不能改成页面或移动到其他节点下")]
    [InlineData("new-root-page", "请选择有效的上级分组或目录")]
    public async Task Menu_workbench_preserves_group_boundaries(string move, string message)
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        AddSecondGroupAndDirectory(f);
        var root = move is "root-down" or "root-with-parent" or "root-as-page";
        request.Id = move == "new-root-page" ? "" : (root ? OtherRoot : NestedDirectory).ToString();
        request.Kind = move switch
        {
            "nested-up" or "root-with-parent" => "FIRST_MENU",
            "root-as-page" or "new-root-page" => "GENERATED_PAGE",
            _ => "DIRECTORY"
        };
        request.TargetPageId = NextPage.ToString();
        request.ParentId = move is "nested-up" or "root-as-page" or "new-root-page" ? null : (root ? Root : OtherRoot).ToString();
        request.Revision = Revision(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin));
        var original = JsonSerializer.Serialize(f.Provider.Rows["config_menu"]);
        f.Provider.Commands.Clear();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(request));
        Assert.Contains(message, error.Message);
        Assert.Equal(original, JsonSerializer.Serialize(f.Provider.Rows["config_menu"]));
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("UPDATE `config_menu`", StringComparison.Ordinal) ||
            sql.StartsWith("INSERT INTO `config_menu`", StringComparison.Ordinal));
    }

    /// <summary>仍允许同组改名和独立页跨组移动，原 ID 与导航授权继续对应。</summary>
    [Fact]
    public async Task Menu_workbench_can_rename_directory_and_move_leaf_between_groups()
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        AddSecondGroupAndDirectory(f);
        f.Add("yz_role_permission", ("id", 4820L), ("yz_role_id", 10L), ("config_menu_id", Menu),
            ("yz_project_id", long.Parse(f.PlatformProject)));
        var authorization = JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]);
        request.Id = NestedDirectory.ToString();
        request.Kind = "DIRECTORY";
        request.TargetPageId = null;
        request.Name = "组内改名";
        request.Revision = Revision(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin));

        request.Revision = Revision(await business.SaveAsync(request));
        Assert.Equal("组内改名", f.Row("config_menu", NestedDirectory)["name"]);
        request.Id = Menu.ToString();
        request.Kind = "GENERATED_PAGE";
        request.Name = "原菜单";
        request.TargetPageId = CurrentPage.ToString();
        request.ParentId = OtherRoot.ToString();
        await business.SaveAsync(request);
        Assert.Equal(OtherRoot, f.Row("config_menu", Menu)["parent_menu_id"]);
        Assert.Equal(CurrentPage, f.Row("config_menu", Menu)["config_page_id"]);
        Assert.Equal(authorization, JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]));
    }

    private static void AddSecondGroupAndDirectory(PrincipalRealmFixture fixture)
    {
        var project = long.Parse(fixture.PlatformProject);
        var admin = long.Parse(fixture.PlatformAdmin);
        fixture.Add("config_menu", ("id", OtherRoot), ("yz_project_id", project), ("yz_admin_type_id", admin),
            ("name", "另一组"), ("kind", "DIRECTORY"));
        fixture.Add("config_menu", ("id", NestedDirectory), ("yz_project_id", project), ("yz_admin_type_id", admin),
            ("name", "带子项的目录"), ("kind", "DIRECTORY"), ("parent_menu_id", Root));
        fixture.Row("config_menu", Menu)["parent_menu_id"] = NestedDirectory;
    }

    /// <summary>旧短路径的参数随当前目标回读，旧表名或旧页面类型上的参数不会带到新地址。</summary>
    [Theory]
    [InlineData("sample_menu_record-list-4812?status=active#list", false, "/pages/yzp/sample_menu_record-list-4812?status=active#list")]
    [InlineData("/pages/yzp/previous_table-list-4812?status=active", false, "/pages/yzp/sample_menu_record-list-4812")]
    [InlineData("/pages/yzp/sample_menu_record-list-4812?status=active", true, "/pages/yzp/sample_menu_record-detail-4812")]
    public async Task Menu_effective_route_and_count_follow_current_target(string stored, bool function, string expected)
    {
        using var f = new PrincipalRealmFixture();
        var (business, _) = await Setup(f);
        f.Row("config_table", Table)["is_function_table"] = function ? 1 : 0;
        f.Row("config_menu", Menu)["navigate_url"] = stored;
        f.Row("config_menu", Menu)["is_show_count"] = 1;

        var tree = JsonSerializer.SerializeToElement(await business.NavigationAsync(), JsonDefaults.Options);
        var node = Assert.Single(tree[0].GetProperty("children").EnumerateArray());
        Assert.Equal(expected, node.GetProperty("target").GetProperty("route").GetString());
        Assert.Equal(function ? 0 : 1, node.GetProperty("isShowCount").GetInt32());

        var detail = await business.GetForMcpAsync(Menu.ToString(), first: false, CancellationToken.None);
        Assert.Equal(expected, detail["navigateUrl"]);
        Assert.Equal(function ? 0 : 1, detail["isShowCount"]);
        Assert.Equal(stored, f.Row("config_menu", Menu)["navigate_url"]);
        Assert.Equal(1, f.Row("config_menu", Menu)["is_show_count"]);
    }

    /// <summary>同目标编辑保留原参数，改绑才更新持久路径。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Menu_edit_preserves_route_parameters_until_rebound(bool mcp)
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        const string initial = "sample_menu_record-list-4812?status=active";
        f.Row("config_menu", Menu)["navigate_url"] = initial;
        request.Revision = Revision(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin));
        request.Name = "原入口改名";

        if (mcp) await business.SaveForMcpAsync(request.Id, first: false,
            new(Name: request.Name, ConfigPageId: request.TargetPageId), CancellationToken.None);
        else await business.SaveAsync(request);
        Assert.Equal(initial, f.Row("config_menu", Menu)["navigate_url"]);

        request.Revision = Revision(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin));
        request.TargetPageId = NextPage.ToString();
        if (mcp) await business.SaveForMcpAsync(request.Id, first: false, new(ConfigPageId: request.TargetPageId), CancellationToken.None);
        else await business.SaveAsync(request);
        Assert.Equal("/pages/yzp/sample_menu_record-list-4813", f.Row("config_menu", Menu)["navigate_url"]);
    }

    /// <summary>页面已选用一级菜单但尚无导航入口时，原入口仍需保护已保存的目录引用。</summary>
    [Theory]
    [InlineData("web-delete")]
    [InlineData("mcp-delete")]
    [InlineData("mcp-move")]
    public async Task Saved_custom_page_directory_protects_menu_group(string entry)
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        var project = long.Parse(f.PlatformProject);
        var admin = long.Parse(f.PlatformAdmin);
        const long otherAdmin = 4840, customPage = 4841, deletedPage = 4842, unrelatedPage = 4843;
        f.Add("yz_admin_type", ("id", otherAdmin), ("yz_project_id", project), ("name", "另一个后台"));
        f.Add("config_menu", ("id", OtherRoot), ("yz_project_id", project), ("yz_admin_type_id", admin),
            ("name", "业务分组"), ("kind", "DIRECTORY"));
        foreach (var (page, directory) in new[] { (customPage, OtherRoot), (deletedPage, OtherRoot), (unrelatedPage, Root) })
            f.Add("config_custom_page", ("id", page), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("name", "自定义页"), ("page_path", $"pages/custom/sample_{page}"), ("config_first_menu_id", directory));
        f.Row("config_custom_page", deletedPage)["delete_no"] = DateTime.UtcNow;
        request.Id = OtherRoot.ToString();
        request.Kind = "FIRST_MENU";
        request.ParentId = null;
        request.TargetPageId = null;
        request.Name = "分组仍可改名";
        request.Revision = Revision(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin));
        request.Revision = Revision(await business.SaveAsync(request));

        Task Mutate() => entry switch
        {
            "mcp-delete" => business.DeleteForMcpAsync(request.Id, first: true, CancellationToken.None),
            "mcp-move" => business.SaveForMcpAsync(request.Id, first: true, new(AdminTypeId: otherAdmin.ToString()), CancellationToken.None),
            _ => business.SaveAsync(request, deleting: true)
        };

        f.Provider.Commands.Clear();
        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(Mutate);
        Assert.Contains("自定义页面", error.Message);
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("UPDATE `config_menu`", StringComparison.Ordinal));
        Assert.Equal(admin, f.Row("config_menu", OtherRoot)["yz_admin_type_id"]);
        Assert.Null(f.Row("config_menu", OtherRoot).GetValueOrDefault("delete_no"));
        Assert.Equal(OtherRoot, f.Row("config_custom_page", customPage)["config_first_menu_id"]);

        f.Row("config_custom_page", customPage)["config_first_menu_id"] = null;
        await Mutate();
        if (entry == "mcp-move") Assert.Equal(otherAdmin, f.Row("config_menu", OtherRoot)["yz_admin_type_id"]);
        else Assert.NotNull(f.Row("config_menu", OtherRoot)["delete_no"]);
        Assert.Equal(Root, f.Row("config_custom_page", unrelatedPage)["config_first_menu_id"]);
    }

    /// <summary>候选和三个写入入口都按真实父参数判断，拒绝后保留原树和授权。</summary>
    [Theory]
    [InlineData("web", "where_sql", "parent_ref=@parent_id")]
    [InlineData("web", "where_sql", "parent_ref=@ParentId")]
    [InlineData("web", "parent_config_page_id", "4812")]
    [InlineData("mcp", "where_sql", "parent_ref=@parent_id")]
    [InlineData("mcp", "where_sql", "parent_ref=@ParentId")]
    [InlineData("mcp", "parent_config_page_id", "4812")]
    [InlineData("shortcut", "where_sql", "parent_ref=@ParentId")]
    public async Task Independent_menu_rejects_pages_requiring_parent(string entry, string field, string value)
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        f.Row("config_page", NextPage)[field] = value;
        var snapshot = JsonSerializer.SerializeToElement(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin), JsonDefaults.Options);
        request.Revision = snapshot.GetProperty("revision").GetString()!;
        request.TargetPageId = NextPage.ToString();
        var originalMenu = JsonSerializer.Serialize(f.Provider.Rows["config_menu"]);
        f.Provider.Commands.Clear();

        async Task Save(string? menuId)
        {
            if (entry == "shortcut") await (await Shortcut(f)).CreateMenuAsync(request.TargetPageId);
            else if (entry == "mcp") await business.SaveForMcpAsync(menuId, first: false,
                new(FirstMenuId: Root.ToString(), ConfigPageId: request.TargetPageId, Name: request.Name), CancellationToken.None);
            else
            {
                request.Id = menuId ?? "";
                await business.SaveAsync(request);
            }
        }

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Save(null));
        Assert.Contains(entry == "shortcut" ? "子表不能创建菜单" : "子表页面不能创建独立菜单入口", error.Message);
        if (entry != "shortcut")
        {
            error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Save(Menu.ToString()));
            Assert.Contains("子表页面不能创建独立菜单入口", error.Message);
        }
        Assert.DoesNotContain(snapshot.GetProperty("targets").EnumerateArray(), target => target.GetProperty("id").GetString() == request.TargetPageId);
        Assert.Equal(originalMenu, JsonSerializer.Serialize(f.Provider.Rows["config_menu"]));
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("UPDATE `config_menu`", StringComparison.Ordinal) ||
            sql.StartsWith("INSERT INTO `config_menu`", StringComparison.Ordinal));
    }

    /// <summary>固定文字中的变量拼写仍可创建菜单，已绑定子页能回显并继续按原菜单 ID 编辑。</summary>
    [Fact]
    public async Task Independent_menu_keeps_literal_conditions_and_existing_child_binding()
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        f.Row("config_page", CurrentPage)["where_sql"] = "parent_ref=@parent_id";
        f.Row("config_page", NextPage)["where_sql"] = "note='含有 @parent_id 的文字'";
        f.Row("config_page", NextPage)["parent_config_page_id"] = "0";
        var snapshot = JsonSerializer.SerializeToElement(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin), JsonDefaults.Options);
        var targetIds = snapshot.GetProperty("targets").EnumerateArray().Select(target => target.GetProperty("id").GetString());
        Assert.Equal(new[] { CurrentPage.ToString(), NextPage.ToString() }, targetIds.Order(StringComparer.Ordinal));

        request.Revision = snapshot.GetProperty("revision").GetString()!;
        request.Name = "已有子页仍可改名";
        await business.SaveAsync(request);
        await business.SaveForMcpAsync(request.Id, first: false, new(Name: "原 MCP 可继续改名"), CancellationToken.None);
        Assert.Equal(CurrentPage, f.Row("config_menu", Menu)["config_page_id"]);
        Assert.Equal("原 MCP 可继续改名", f.Row("config_menu", Menu)["name"]);

        var shortcut = await Shortcut(f);
        var opened = await shortcut.CreateMenuAsync(NextPage.ToString());
        Assert.True(opened.Created);
        var again = await shortcut.CreateMenuAsync(NextPage.ToString());
        Assert.False(again.Created);
        Assert.Equal(opened.MenuId, again.MenuId);
    }

    /// <summary>用户按实际目标选菜单，页面路由和能力改变时须重读快照后保存。</summary>
    [Theory]
    [InlineData("config_custom_page", "page_path", "pages/custom/renamed")]
    [InlineData("config_custom_page", "name", "改名后的自定义页")]
    [InlineData("config_table", "table_name", "renamed_menu_record")]
    [InlineData("config_table", "is_function_table", 1)]
    public async Task Menu_snapshot_revision_follows_the_target_catalog(string table, string field, object updated)
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        const long custom = 4815;
        f.Add("config_custom_page", ("id", custom), ("yz_project_id", long.Parse(f.PlatformProject)),
            ("yz_admin_type_id", long.Parse(f.PlatformAdmin)), ("name", "原自定义页"), ("page_path", "pages/custom/original"));
        request.Revision = Revision(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin));
        request.Name = "保存的菜单名";
        f.Row(table, table == "config_table" ? Table : custom)[field] = updated;
        f.Provider.Commands.Clear();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(request));
        Assert.Contains("YZP_CONFLICT", error.Message);
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("UPDATE `config_menu`", StringComparison.Ordinal));
        Assert.Equal("原菜单", f.Row("config_menu", Menu)["name"]);
        var refreshed = Revision(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin));
        Assert.NotEqual(request.Revision, refreshed);
        request.Revision = refreshed;
        await business.SaveAsync(request);
        Assert.Equal(request.Name, f.Row("config_menu", Menu)["name"]);
    }

    /// <summary>功能表菜单直达原详情；Web 和 MCP 都依据真实表类型校验数量角标。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Menu_function_page_opens_detail_and_rejects_new_count_flags(bool mcp)
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        f.Row("config_table", Table)["is_function_table"] = 1;
        f.Row("config_menu", Menu)["is_show_count"] = 1;
        var snapshot = JsonSerializer.SerializeToElement(await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin), JsonDefaults.Options);
        var option = Assert.Single(snapshot.GetProperty("targets").EnumerateArray(), item => item.GetProperty("id").GetString() == NextPage.ToString());
        Assert.Equal("/pages/yzp/sample_menu_record-detail-4813", option.GetProperty("route").GetString());
        Assert.False(option.GetProperty("showCountSupported").GetBoolean());
        var root = Assert.Single(snapshot.GetProperty("tree").EnumerateArray());
        Assert.False(Assert.Single(root.GetProperty("children").EnumerateArray()).GetProperty("showCount").GetBoolean());
        Assert.Equal(1, f.Row("config_menu", Menu)["is_show_count"]);
        var navigation = JsonSerializer.SerializeToElement(await business.NavigationAsync(), JsonDefaults.Options);
        var current = Assert.Single(Assert.Single(navigation.EnumerateArray()).GetProperty("children").EnumerateArray());
        Assert.Equal(0, current.GetProperty("isShowCount").GetInt32());
        var target = current.GetProperty("target");
        Assert.Equal("/pages/yzp/sample_menu_record-detail-4812", target.GetProperty("route").GetString());
        Assert.True(!target.TryGetProperty("countEndpoint", out var endpoint) || endpoint.ValueKind == JsonValueKind.Null);

        request.Id = "";
        request.Revision = snapshot.GetProperty("revision").GetString()!;
        request.TargetPageId = NextPage.ToString();
        request.ShowCount = true;
        async Task Save()
        {
            if (mcp) await business.SaveForMcpAsync(null, first: false,
                new(FirstMenuId: Root.ToString(), ConfigPageId: request.TargetPageId, Name: request.Name, ShowCount: request.ShowCount), CancellationToken.None);
            else await business.SaveAsync(request);
        }

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(Save);
        Assert.Contains("不支持菜单角标", error.Message);
        Assert.DoesNotContain(f.Provider.Rows["config_menu"], row => Equals(row.GetValueOrDefault("config_page_id"), NextPage));

        request.ShowCount = false;
        await Save();
        var created = Assert.Single(f.Provider.Rows["config_menu"], row => Equals(row.GetValueOrDefault("config_page_id"), NextPage));
        Assert.Equal(0, created["is_show_count"]);
    }

    /// <summary>原 Web 和 MCP 都保护仍有导航授权的入口。独立页面授权允许保留，移除导航授权后可以重试。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Live_menu_grant_protects_delete_and_rebinding(bool delete, bool mcp)
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        var project = long.Parse(f.PlatformProject);
        f.Add("yz_role_permission", ("id", 4820L), ("yz_role_id", 10L), ("config_menu_id", Menu), ("yz_project_id", project));
        f.Add("yz_role_permission", ("id", 4821L), ("yz_role_id", 10L), ("config_page_id", CurrentPage),
            ("permission_values", "[\"is_query\"]"), ("yz_project_id", project));
        var grants = JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]);

        request.Name = "仍可正常改名";
        request.Revision = Revision(await business.SaveAsync(request));
        Assert.Equal(request.Name, f.Row("config_menu", Menu)["name"]);
        Assert.Equal(grants, JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]));
        request.TargetPageId = NextPage.ToString();

        async Task Mutate()
        {
            if (!mcp) await business.SaveAsync(request, deleting: delete);
            else if (delete) await business.DeleteForMcpAsync(request.Id, first: false, CancellationToken.None);
            else await business.SaveForMcpAsync(request.Id, first: false, new(ConfigPageId: request.TargetPageId), CancellationToken.None);
        }

        var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(Mutate);
        Assert.Contains("角色授权", error.Message);
        Assert.Equal(CurrentPage, f.Row("config_menu", Menu)["config_page_id"]);
        Assert.Null(f.Row("config_menu", Menu).GetValueOrDefault("delete_no"));
        Assert.Equal(grants, JsonSerializer.Serialize(f.Provider.Rows["yz_role_permission"]));

        f.Row("yz_role_permission", 4820L)["delete_no"] = DateTime.UtcNow;
        await Mutate();
        if (delete) Assert.NotNull(f.Row("config_menu", Menu)["delete_no"]);
        else Assert.Equal(NextPage, f.Row("config_menu", Menu)["config_page_id"]);
        Assert.Null(f.Row("yz_role_permission", 4821L).GetValueOrDefault("delete_no"));
    }

    /// <summary>原 Web 编辑和删除取得实际写入回执。未改动的表单可以保存，实际改动失败可用同一草稿重试。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Menu_web_reports_missing_write_and_can_retry(bool delete)
    {
        using var f = new PrincipalRealmFixture();
        var (business, request) = await Setup(f);
        f.Provider.Commands.Clear();
        f.Provider.ReturnsZeroWithoutWriting = sql => sql.StartsWith("UPDATE `config_menu`", StringComparison.Ordinal);

        var unchanged = await business.SaveAsync(request);
        Assert.Equal(request.Revision, Revision(unchanged));
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("UPDATE `config_menu`", StringComparison.Ordinal));
        request.Name = "更新后的菜单";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => business.SaveAsync(request, deleting: delete));
        Assert.Contains(delete ? "菜单未删除" : "菜单未更新", error.Message);
        Assert.Equal("原菜单", f.Row("config_menu", Menu)["name"]);
        Assert.Null(f.Row("config_menu", Menu).GetValueOrDefault("delete_no"));

        f.Provider.ReturnsZeroWithoutWriting = null;
        var saved = await business.SaveAsync(request, deleting: delete);
        Assert.NotEqual(request.Revision, Revision(saved));
        if (delete) Assert.NotNull(f.Row("config_menu", Menu)["delete_no"]);
        else Assert.Equal(request.Name, f.Row("config_menu", Menu)["name"]);
    }

    /// <summary>同后台、同项目菜单及两个目标页使用实际工作台和数据库仓储，命令由内存传输记录。</summary>
    private static async Task<(MenuWorkbenchBusiness Business, MenuSaveRequest Request)> Setup(PrincipalRealmFixture f)
    {
        var project = long.Parse(f.PlatformProject);
        var admin = long.Parse(f.PlatformAdmin);
        f.Add("config_table", ("id", Table), ("yz_project_id", project), ("table_name", "sample_menu_record"));
        foreach (var page in new[] { CurrentPage, NextPage })
            f.Add("config_page", ("id", page), ("yz_project_id", project), ("yz_admin_type_id", admin),
                ("name", "目标页"), ("config_table_id", Table));
        f.Add("config_menu", ("id", Root), ("yz_project_id", project), ("yz_admin_type_id", admin), ("name", "菜单组"), ("kind", "DIRECTORY"));
        f.Add("config_menu", ("id", Menu), ("yz_project_id", project), ("yz_admin_type_id", admin), ("name", "原菜单"),
            ("kind", "GENERATED_PAGE"), ("parent_menu_id", Root), ("config_page_id", CurrentPage));
        var business = new MenuWorkbenchBusiness(f.Store, new MetadataRepository(f.Store, f.Registry), await Authorize(f), f.Ids);
        var snapshot = await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin);
        return (business, new()
        {
            Id = Menu.ToString(), ProjectId = f.PlatformProject, AdminTypeId = f.PlatformAdmin, Revision = Revision(snapshot),
            Name = "原菜单", Kind = "GENERATED_PAGE", ParentId = Root.ToString(), TargetPageId = CurrentPage.ToString()
        });
    }

    private static async Task<ConfigurationActionsBusiness> Shortcut(PrincipalRealmFixture fixture) => new(fixture.Store,
        fixture.Registry, new MetadataRepository(fixture.Store, fixture.Registry), await Authorize(fixture), fixture.Ids,
        new ConfigurationMutationObserver(fixture.Store, fixture.Registry, fixture.Ids));

    private static async Task<HttpRuntimeAuthorization> Authorize(PrincipalRealmFixture fixture)
    {
        var context = new DefaultHttpContext();
        context.Items[typeof(AuthenticatedIdentity)] = await fixture.Identity();
        return new(new RequestContext(context), fixture.Registry);
    }

    private static string Revision(object result) => JsonSerializer.SerializeToElement(result, JsonDefaults.Options)
        .GetProperty("revision").GetString()!;

    private sealed class RequestContext(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
    }
}
