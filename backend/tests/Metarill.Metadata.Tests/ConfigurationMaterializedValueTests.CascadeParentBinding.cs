using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Data.Queries;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>页级名称须由原候选页开放，原网页和 MCP 保存均保留失败前的配置。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cross_table_page_name_save_uses_the_original_dictionary_page(bool mcp)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = 0;
        var source = f.Get("config_column", 20);
        source["control_kind"] = "CascadeTree";
        source["column_name"] = "place_id";
        source["column_type"] = "bigint";
        source["logical_type"] = "int64";
        source["control_detail"] = Definition("name");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        f.Get("config_page_column", 40)["is_in_grid"] = 1;
        f.Get("config_page_column", 40)["control_detail"] = "";
        AddColumn(21, 10, "id");
        AddColumn(22, 10, "yz_project_id");
        foreach (var (id, table) in new[] { (11L, "country"), (12L, "place") })
        {
            f.Add("config_table", Row(("id", id), ("yz_project_id", 1L), ("table_name", table), ("is_rongyu", 1)));
            AddColumn(id * 10, id, "id");
            AddColumn(id * 10 + 1, id, "yz_project_id");
            AddColumn(id * 10 + 2, id, "name", "string");
            f.Add("config_page", Row(("id", id + 20), ("yz_project_id", 1L), ("config_table_id", id)));
            Publish(id + 100, id + 20, id * 10 + 2);
        }
        AddColumn(123, 12, "country_id");
        AddColumn(124, 12, "page_label", "string");
        AddColumn(125, 12, "other_label", "string");
        Publish(320, 32, 123);
        Publish(321, 32, 124);
        f.Add("config_page", Row(("id", 33L), ("yz_project_id", 1L), ("config_table_id", 12L)));
        Publish(330, 33, 123);
        Publish(331, 33, 125);
        Publish(332, 33, 124, visible: false);

        var repository = new MetadataRepository(f.Store, f.Registry);
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry,
                new PlatformSecurityCurrentResources(f.Store, repository), new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var writer = new McpPageColumnConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var before = f.Snapshot();
        foreach (var badName in new[] { "missing_label", "other_label" })
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(Definition(badName)));
            Assert.Contains("同一字典页", error.Message);
            Assert.Contains(badName, error.Message);
            Assert.Equal(before, f.Snapshot());
        }

        var valid = Definition("page_label");
        await Save(valid);
        Assert.Equal(valid, f.Get("config_page_column", 40)["control_detail"]);
        Assert.Equal(Definition("name"), f.Get("config_column", 20)["control_detail"]);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var other = await workbench.PageFieldsAsync("33");
        await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(
            new[] { new { id = "332", isInGrid = 1, isInEdit = 0 } }), other.Revision);
        await Save(valid);
        var catalog = await repository.LoadProjectAsync("1");
        var owner = catalog.ConfigTables.Single(table => table.Id == "10");
        var page = catalog.ConfigPages.Single(candidate => candidate.Id == "30");
        var plan = NonRedundantReads.CompilePageMembership(catalog, owner, page, ["place_name"],
            new HashSet<string> { "place_name" }, new HashSet<string>());
        Assert.Equal("int64", plan.OutputTypes["id"]);

        var saved = f.Snapshot();
        var snapshot = await workbench.PageFieldsAsync("32");
        await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(
            JsonSerializer.SerializeToElement(new[] { new { id = "321", isInGrid = 0, isInEdit = 0 } }), snapshot.Revision));
        Assert.Equal(saved, f.Snapshot());
        other = await workbench.PageFieldsAsync("33");
        await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(
            new[] { new { id = "332", isInGrid = 0, isInEdit = 0 } }), other.Revision);
        await Save(Definition("id"));
        Assert.Equal(Definition("id"), f.Get("config_page_column", 40)["control_detail"]);
        await Save("");
        Assert.Equal("", f.Get("config_page_column", 40)["control_detail"]);

        Task Save(string detail) => mcp
            ? writer.UpdateAsync("40", JsonSerializer.SerializeToElement(new { controlDetail = detail }), default)
            : f.Session.InTransactionAsync(async () =>
            {
                const string table = "config_page_column";
                const long id = 40;
                var configTable = f.Registry.Platform.ConfigTables.Single(item => item.TableName == table);
                var platformPage = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == configTable.Id);
                var actor = f.Authorization.RequireAdministrator();
                var transaction = f.Session.CurrentTransaction!;
                const RecordMutationOperation operation = RecordMutationOperation.Update;
                await guard.BeforeMutationAsync(new(platformPage.Id, table, operation, actor, transaction));
                var original = new Dictionary<string, object?>(f.Get(table, id));
                var current = new Dictionary<string, object?>(original) { ["control_detail"] = detail };
                var patch = Row(("control_detail", detail));
                await guard.BeforeWriteAsync(new(platformPage.Id, table, operation, id, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
                Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
                await f.Observer.BeforeCommitAsync(new(platformPage.Id, table, id, actor.ProjectId, patch, false, transaction));
                return true;
            });

        static string Definition(string name) => JsonSerializer.Serialize(new
        {
            sourceMode = "crossTable",
            levels = new[]
            {
                new { table = "country", parentField = "", nameField = "name" },
                new { table = "place", parentField = "country_id", nameField = name }
            }
        });

        void AddColumn(long id, long table, string name, string type = "int64") =>
            f.Add("config_column", Row(("id", id), ("config_table_id", table), ("yz_project_id", 1L), ("column_name", name),
                ("logical_type", type), ("column_type", type == "string" ? "nvarchar" : "bigint"),
                ("is_db_not_null", name == "id" ? 1 : 0)));

        void Publish(long id, long pageId, long columnId, bool visible = true) =>
            f.Add("config_page_column", Row(("id", id), ("config_page_id", pageId), ("config_column_id", columnId),
                ("yz_project_id", 1L), ("is_in_grid", visible ? 1 : 0), ("is_in_edit", visible ? 1 : 0)));
    }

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
