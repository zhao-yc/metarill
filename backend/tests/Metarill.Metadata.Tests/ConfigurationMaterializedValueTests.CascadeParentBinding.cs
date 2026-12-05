using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>已有的自树和跨表父列只能保留与当前层一致的物理关联，含页面实际覆盖。</summary>
    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(false, false, false, true)]
    public async Task Published_cascade_parent_binding_survives_original_field_save(bool selfTree, bool overlay,
        bool mcp, bool join)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        foreach (var (id, name) in new[] { (12L, "department"), (13L, "other_tree"), (14L, "other_department") })
            f.Add("config_table", Row(("id", id), ("yz_project_id", 1L), ("table_name", name)));
        var ownerId = selfTree ? 11L : 12L;
        var parent = selfTree ? "parent_country_id" : "country_id";
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", ownerId),
            ("name", "级联父字段"), ("column_name", parent), ("logical_type", "int64"), ("column_type", "bigint"),
            ("control_kind", "Text"), ("is_virtual_column", 0), ("is_join_column", 0), ("link_config_table_id", 11L)));

        var source = f.Get("config_column", 20);
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = Definition(overlay ? (selfTree ? "other_tree" : "other_department") : (selfTree ? "country" : "department"));
        if (overlay) f.Get("config_page_column", 40)["control_detail"] = Definition(selfTree ? "country" : "department");
        var repository = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, repository), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var pageId = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6217714881724416").Id;
        var writer = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => mcp
            ? writer.UpdateAsync("64", JsonSerializer.SerializeToElement(new { linkConfigTableId = "13" }), null, default)
            : SaveViaWeb(join ? Row(("is_join_column", 1)) : Row(("link_config_table_id", 13L))));
        Assert.Contains($"级联目标字段 {(selfTree ? "country" : "department")}.{parent}", failure.Message);
        if (overlay) Assert.Contains("页面 30 的字段覆盖", failure.Message);
        Assert.Equal(before, f.Snapshot());

        await SaveViaWeb(Row(("link_config_table_id", null), ("name", "按级联配置识别父级")));
        Assert.Null(f.Get("config_column", 64)["link_config_table_id"]);
        await SaveViaWeb(Row(("link_config_table_id", 11L)));
        Assert.Equal(11L, f.Get("config_column", 64)["link_config_table_id"]);

        string Definition(string target) => selfTree
            ? JsonSerializer.Serialize(new { sourceMode = "selfTree", selfTree = new { table = target, parentField = parent } })
            : JsonSerializer.Serialize(new { levels = new[] { new { table = "country", parentField = "", columnPrefix = "country" },
                new { table = target, parentField = parent, columnPrefix = "department" } } });

        Task SaveViaWeb(Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
        {
            var actor = f.Authorization.RequireAdministrator();
            var transaction = f.Session.CurrentTransaction!;
            var original = new Dictionary<string, object?>(f.Get("config_column", 64));
            var current = new Dictionary<string, object?>(original);
            foreach (var (key, value) in patch) current[key] = value;
            const RecordMutationOperation operation = RecordMutationOperation.Update;
            await guard.BeforeMutationAsync(new(pageId, "config_column", operation, actor, transaction));
            await guard.BeforeWriteAsync(new(pageId, "config_column", operation, 64L, actor, original, current,
                patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 64, patch));
            await f.Observer.BeforeCommitAsync(new(pageId, "config_column", 64, actor.ProjectId, patch, false, transaction));
            return true;
        });
    }
}
