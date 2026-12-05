using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>普通 null 与空补丁保持原值，改名、旧选项及显式清空在同一项目内生效。</summary>
    [Fact]
    public async Task Mcp_column_patch_preserves_presence_and_synchronizes_page_and_index_names()
    {
        using var f = new Fixture();
        AddMcpColumnTarget(f);
        AddSourceIndex(f);
        var row = f.Get("config_column", 20);
        const long id = 9007199254740997L;
        row["id"] = id;
        f.Get("config_page_column", 40)["config_column_id"] = id;
        f.Get("config_index_column", 101)["config_column_id"] = id;
        row["description"] = "保留";
        row["width"] = "150";
        row["control_width"] = "12rem";
        row["default_value"] = "历史";
        var business = McpColumnWriter(f);
        const string source = "9007199254740997";
        var snapshot = f.Snapshot();
        Assert.Equal(id, await business.UpdateAsync(source, Patch("""{"description":null}"""), null, default));
        Assert.Equal(snapshot, f.Snapshot());

        var values = Patch("""
            {"name":"显示字段","columnName":"display_code","sortNo":-7,"description":null,"isCopy":"  ",
             "linkConfigTableId":"9007199254740993","linkConfigPageId":"9007199254740995","trimOption":"trim"}
            """);
        Assert.Equal(id, await business.UpdateAsync(source, values, ["controlWidth", "width", "controlWidth"], default));
        var saved = f.Get("config_column", id);
        Assert.Equal("显示字段", saved["name"]);
        Assert.Equal("保留", saved["description"]);
        Assert.Equal("历史", saved["default_value"]);
        Assert.Equal("0", saved["is_copy"]);
        Assert.Equal("trim", saved["trim_option"]);
        Assert.Null(saved["control_width"]);
        Assert.Null(saved["width"]);
        Assert.Equal(McpTargetTable, SqlRowStore.Id(saved, "link_config_table_id"));
        Assert.Equal(McpTargetPage, SqlRowStore.Id(saved, "link_config_page_id"));
        Assert.Equal("display_code", f.Get("config_page_column", 40)["config_column_column_name"]);
        Assert.Equal(-7, f.Get("config_page_column", 40)["config_column_sort_no"]);
        Assert.Equal("显示字段", f.Get("config_index_column", 101)["config_column_name"]);
        Assert.Equal("display_code", f.Get("config_index_column", 101)["column_name"]);
        await business.UpdateAsync(source, Patch("{}"), ["linkConfigTableId", "linkConfigPageId", "trimOption"], default);
        Assert.Null(saved["link_config_table_id"]);
        Assert.Null(saved["link_config_page_id"]);
        Assert.Null(saved["trim_option"]);
    }

    /// <summary>必填项、并列清空、非法候选、越权及索引存储冲突均拒绝，全部保留原配置。</summary>
    [Fact]
    public async Task Mcp_column_patch_rejects_invalid_clear_and_conflicting_scope()
    {
        using var f = new Fixture();
        AddSourceIndex(f);
        f.Add("config_table", Row(("id", 99L), ("yz_project_id", 2L), ("name", "另一项目")));
        f.Get("config_column", 20)["column_type"] = "decimal";
        f.Get("config_column", 20)["logical_type"] = "decimal";
        f.Get("config_column", 20)["column_length"] = "18,2";
        var business = McpColumnWriter(f);
        var snapshot = f.Snapshot();
        foreach (var forbidden in new[] { "name", "isAutoPostBackQuery", "yzProjectId", "configTableId" })
            await Assert.ThrowsAsync<ArgumentException>(() => business.UpdateAsync("20", Patch("{}"), [forbidden], default));
        await Assert.ThrowsAsync<ArgumentException>(() => business.UpdateAsync("20", Patch("""{"description":""}"""),
            ["description"], default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => business.UpdateAsync("20", Patch("{}"), ["columnLength"], default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => business.UpdateAsync("20", Patch("""{"linkConfigTableId":"99"}"""), null, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => business.UpdateAsync("99", Patch("{}"), null, default));
        foreach (var flag in new[] { """{"isJoinColumn":1}""", """{"isVirtualColumn":1}""" })
            await Assert.ThrowsAsync<BusinessRuleException>(() => business.UpdateAsync("20", Patch(flag), null, default));
        Assert.Equal(snapshot, f.Snapshot());

        await business.UpdateAsync("20", Patch("""{"columnLength":"23,5"}"""), null, default);
        Assert.Equal("decimal", f.Get("config_column", 20)["logical_type"]);
        Assert.Equal(23, f.Get("config_column", 20)["precision"]);
        Assert.Equal(5, f.Get("config_column", 20)["scale"]);
        await business.UpdateAsync("20", Patch("""{"columnType":"double"}"""), null, default);
        Assert.Equal("double", f.Get("config_column", 20)["column_type"]);
        Assert.Equal("double", f.Get("config_column", 20)["logical_type"]);
    }

    /// <summary>索引拒绝、页面字段写入未命中和正常逻辑删除都经过真实回滚边界。</summary>
    [Fact]
    public async Task Mcp_column_delete_checks_references_and_rolls_back_page_failure()
    {
        using var f = new Fixture();
        var business = McpColumnWriter(f);
        AddSourceIndex(f, deleted: true);
        var snapshot = f.Snapshot();
        var blocked = await Assert.ThrowsAsync<BusinessRuleException>(() => business.DeleteAsync("20", default));
        Assert.Contains("字段已被索引引用", blocked.Message);
        Assert.Equal(snapshot, f.Snapshot());
        f.Get("config_index_column", 101)["delete_no"] = new DateTime(2026, 12, 1);
        snapshot = f.Snapshot();
        f.Provider.SkipWrite = (sql, _) => sql.StartsWith("UPDATE `config_page_column`", StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => business.DeleteAsync("20", default));
        Assert.Equal(snapshot, f.Snapshot());

        f.Provider.SkipWrite = null;
        Assert.Equal(20L, await business.DeleteAsync("20", default));
        Assert.IsType<DateTime>(f.Get("config_column", 20)["delete_no"]);
        Assert.IsType<DateTime>(f.Get("config_page_column", 40)["delete_no"]);
        Assert.Null(f.Get("config_page", 30).GetValueOrDefault("delete_no"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => business.DeleteAsync("20", default));
    }

    private static JsonElement Patch(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    /// <summary>原字段页和 MCP 修改字段定义时保护仍被引用的业务节点键。</summary>
    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, false, true, true, true)]
    [InlineData(false, true, false, false, true)]
    [InlineData(false, true, true, false, false, true)]
    [InlineData(true, false, false, false, false, true)]
    public async Task Cascade_node_key_retains_usable_field_on_column_update(
        bool selfTree, bool mcp, bool overlay, bool changeControl, bool legacyCase = false, bool int32Key = false)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        var cascade = f.Get("config_column", 20);
        cascade["control_kind"] = "CascadeTree";
        cascade["control_detail"] = Detail(overlay ? "other_dictionary" : "country");
        if (overlay) f.Get("config_page_column", 40)["control_detail"] = Detail("country");
        f.Get("config_column", 21)["control_kind"] = "Text";
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "node_code"), ("name", "节点编码"), ("column_type", changeControl ? "varchar" : int32Key ? "int" : "bigint"),
            ("logical_type", changeControl ? "string" : int32Key ? "int32" : "int64"),
            ("control_kind", "Text"), ("is_db_not_null", 1)));
        f.Add("config_column", Row(("id", 64L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "parent_code"), ("logical_type", changeControl ? "string" : "int64"), ("column_type", changeControl ? "varchar" : "bigint")));
        var label = f.Get("config_column", 62);
        label["column_type"] = "varchar";
        label["control_kind"] = "Text";
        label["name"] = "显示名称";
        label["is_db_not_null"] = 1;
        f.Add("config_index", Row(("id", 101L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("index_name", "yzp_uk_node"), ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 102L), ("config_index_id", 101L), ("config_column_id", 63L),
            ("yz_project_id", 1L), ("sort_no", 10)));
        var writer = McpColumnWriter(f);
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization,
                new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                    new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var field = changeControl ? "control_kind" : "is_db_not_null";
        var requested = changeControl ? (object)"FileLibrary" : 0;
        if (changeControl)
        {
            await Save(63, "TextArea");
            Assert.Equal("TextArea", SqlRowStore.Text(f.Get("config_column", 63), field));
        }

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(63, requested));
        Assert.Contains("级联节点键 country.node_code", error.Message);
        Assert.Contains(changeControl ? "标量控件" : "非空约束", error.Message);
        Assert.Equal(before, f.Snapshot());

        // 显示名称仍可设为可空，解除节点引用后可以按原要求编辑节点字段。
        if (!changeControl)
        {
            await Save(62, 0);
            Assert.Equal(0L, SqlRowStore.Id(f.Get("config_column", 62), field));
        }
        f.Get("config_column", 20)["control_kind"] = "Text";
        await Save(63, requested);
        Assert.Equal(requested.ToString(), SqlRowStore.Text(f.Get("config_column", 63), field));

        string Detail(string target) => selfTree
            ? JsonSerializer.Serialize(new { sourceMode = "selfTree",
                selfTree = new { table = target, idField = legacyCase ? "NODE_CODE" : "node_code", parentField = "parent_code" } })
            : JsonSerializer.Serialize(new
            {
                levels = new[] { new { table = target, idField = legacyCase ? "NODE_CODE" : "node_code", parentField = "" },
                    new { table = "department", idField = "id", parentField = "country_id" } }
            });

        Task Save(long id, object value) => mcp
            ? writer.UpdateAsync(id.ToString(CultureInfo.InvariantCulture),
                JsonSerializer.SerializeToElement(new Dictionary<string, object> { [changeControl ? "controlKind" : "isDbNotNull"] = value }), null, default)
            : f.Session.InTransactionAsync(async () =>
            {
                const string page = "6217715532627968";
                const RecordMutationOperation operation = RecordMutationOperation.Update;
                var actor = f.Authorization.RequireAdministrator();
                var transaction = f.Session.CurrentTransaction!;
                var original = new Dictionary<string, object?>(f.Get("config_column", id));
                original.TryAdd("is_virtual_column", 0);
                original.TryAdd("is_join_column", 0);
                var current = new Dictionary<string, object?>(original) { [field] = value };
                var patch = Row((field, value));
                await guard.BeforeMutationAsync(new(page, "config_column", operation, actor, transaction));
                await guard.BeforeWriteAsync(new(page, "config_column", operation, id, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", id, patch));
                await f.Observer.BeforeCommitAsync(f.Context("config_column", id, patch));
                return true;
            });
    }

    /// <summary>测试复用正式事务守卫及元数据观察器。</summary>
    private static McpColumnMutationBusiness McpColumnWriter(Fixture f)
    {
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        return new(f.Store, f.Authorization, [security, guard], [f.Observer]);
    }

    private static void AddSourceIndex(Fixture f, bool deleted = false)
    {
        f.Add("config_index", Row(("id", 100L), ("config_table_id", 10L), ("yz_project_id", 1L), ("index_name", "ix_source"),
            ("delete_no", deleted ? new DateTime(2026, 12, 1) : null)));
        f.Add("config_index_column", Row(("id", 101L), ("config_index_id", 100L), ("config_column_id", 20L), ("yz_project_id", 1L),
            ("column_name", "source_column"), ("config_column_name", "源字段")));
    }
}
