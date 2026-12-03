using System.Text.Json;
using Metarill.Runtime;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Metarill.Agent.Tests;

public sealed class MenuWorkbenchMutationTests
{
    private const long Root = 4810, Menu = 4811, CurrentPage = 4812, NextPage = 4813, Table = 4814;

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
        var context = new DefaultHttpContext();
        context.Items[typeof(AuthenticatedIdentity)] = await f.Identity();
        var authorization = new HttpRuntimeAuthorization(new RequestContext(context), f.Registry);
        var business = new MenuWorkbenchBusiness(f.Store, new MetadataRepository(f.Store, f.Registry), authorization, f.Ids);
        var snapshot = await business.SnapshotAsync(f.PlatformProject, f.PlatformAdmin);
        return (business, new()
        {
            Id = Menu.ToString(), ProjectId = f.PlatformProject, AdminTypeId = f.PlatformAdmin, Revision = Revision(snapshot),
            Name = "原菜单", Kind = "GENERATED_PAGE", ParentId = Root.ToString(), TargetPageId = CurrentPage.ToString()
        });
    }

    private static string Revision(object result) => JsonSerializer.SerializeToElement(result, JsonDefaults.Options)
        .GetProperty("revision").GetString()!;

    private sealed class RequestContext(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
    }
}
