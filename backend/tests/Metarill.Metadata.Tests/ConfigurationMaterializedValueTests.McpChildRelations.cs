using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>编号、两端页面、默认值和删除都从相同项目的真实记录取得。</summary>
    [Fact]
    public async Task Mcp_child_relations_save_legacy_defaults_list_and_logically_delete()
    {
        using var f = new Fixture();
        const long child = 9007199254740997L;
        f.Add("config_page", ChildPage(child, 1, 10));
        f.Get("yz_project", 1)["name"] = "原项目";
        var reader = new ConfigurationMetadataReader(f.Store, f.Authorization);
        var writer = McpChildWriter(f, reader);
        var saved = await writer.CreateAsync("30", child.ToString(CultureInfo.InvariantCulture), " ", null, null, default);
        var id = SqlRowStore.Id(saved);
        Assert.Equal(30L, saved["parentConfigPageId"]);
        Assert.Equal(child, saved["childConfigPageId"]);
        Assert.Equal("原项目", saved["yzProjectName"]);
        Assert.Equal("原页", saved["parentConfigPageName"]);
        Assert.Equal("子页", saved["childConfigPageName"]);
        Assert.Equal("0", saved["sortNo"]);
        Assert.Equal(1, saved["childPageOpenType"]);
        Assert.Equal(0, f.Get("config_child", id)["sort_no"]);
        Assert.Equal(8L, f.Get("config_child", id)["insert_manager_id"]);
        Assert.StartsWith("SELECT", f.Provider.Reads[0].Sql);
        Assert.Contains("FROM `yz_project`", f.Provider.Reads[0].Sql);
        Assert.EndsWith("FOR UPDATE", f.Provider.Reads[0].Sql);
        Assert.All(f.Provider.Reads, read => Assert.Same(f.Provider.Reads[0].Transaction, read.Transaction));

        var visible = Assert.Single(await reader.ListAsync(ConfigurationMetadataKind.Child, "30", default));
        Assert.Equal(id, visible["id"]);
        Assert.Equal(id, await writer.DeleteAsync(id.ToString(CultureInfo.InvariantCulture), default));
        Assert.IsType<DateTime>(f.Get("config_child", id)["delete_no"]);
        Assert.Equal("子页", f.Get("config_page", child)["name"]);
        Assert.Empty(await reader.ListAsync(ConfigurationMetadataKind.Child, "30", default));

        var dialog = await writer.CreateAsync("30", child.ToString(CultureInfo.InvariantCulture), "-17", 2, "1", default);
        Assert.Equal("-17", dialog["sortNo"]);
        Assert.Equal(2, dialog["childPageOpenType"]);
    }

    /// <summary>跨项目和无效配置不落库，保存回读失败与删除零行均回滚。</summary>
    [Fact]
    public async Task Mcp_child_relations_reject_other_projects_and_roll_back_unconfirmed_writes()
    {
        using var f = new Fixture();
        f.Add("config_page", ChildPage(31, 2, 10));
        f.Add("config_page", ChildPage(32, 1, 999));
        f.Add("config_page", ChildPage(33, 1, 10));
        f.Get("config_page", 33)["delete_no"] = new DateTime(2026, 12, 1);
        f.Add("config_child", Row(("id", 95L), ("yz_project_id", 2L), ("parent_config_page_id", 30L),
            ("child_config_page_id", 31L)));
        var writer = McpChildWriter(f, new(f.Store, f.Authorization));
        var before = f.Snapshot();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.CreateAsync("30", "31", null, null, null, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.CreateAsync("30", "33", null, null, null, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.CreateAsync("30", "32", null, null, null, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.CreateAsync("30", "32", null, null, "2", default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.DeleteAsync("95", default));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.CreateAsync("30", "31", "2147483648", null, null, default));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.CreateAsync("30", "31", null, 0, null, default));
        Assert.Equal(before, f.Snapshot());

        f.Add("config_page", ChildPage(34, 1, 10));
        var saved = await writer.CreateAsync("30", "34", null, null, null, default);
        var id = SqlRowStore.Id(saved).ToString(CultureInfo.InvariantCulture);
        before = f.Snapshot();
        f.Provider.SkipWrite = (sql, _) => sql.StartsWith("UPDATE `config_child`", StringComparison.Ordinal);
        await Assert.ThrowsAsync<RecordWriteRejectedException>(() => writer.DeleteAsync(id, default));
        Assert.Equal(before, f.Snapshot());
    }

    private static Dictionary<string, object?> ChildPage(long id, long project, long table) =>
        Row(("id", id), ("yz_project_id", project), ("config_table_id", table), ("name", "子页"));

    private static McpChildRelationBusiness McpChildWriter(Fixture f, ConfigurationMetadataReader reader)
    {
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        return new(f.Store, reader, f.Authorization, f.Ids,
            [security, new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security)], [f.Observer]);
    }
}
