using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    private const string FixedListDetail = """{"tableId":"12","nameField":"name"}""";
    private const string FixedListWithOwner = """{"tableId":"12","nameField":"name","sourceParentOwnerColumnId":"63"}""";

    /// <summary>原字段事务拒绝不存在、跨项目、已删除及不再是实际物理父边的归属列。</summary>
    [Theory]
    [InlineData("63", "null", false)]
    [InlineData("63", "63", false)]
    [InlineData("63", "\"063\"", true)]
    [InlineData("63", "\"999\"", true)]
    [InlineData("64", "\"64\"", false)]
    [InlineData("foreign", "\"63\"", true)]
    [InlineData("deleted", "\"63\"", true)]
    [InlineData("virtual", "\"63\"", false)]
    [InlineData("conflicting", "\"63\"", true)]
    public async Task Fixed_list_parent_binding_rejects_unusable_owner_before_saving(string scenario, string declaration, bool mcp)
    {
        using var f = new Fixture();
        AddFixedListBindingFixture(f);
        f.Get("config_column", 20)["control_detail"] = FixedListDetail;
        var owner = f.Get("config_column", 63);
        switch (scenario)
        {
            case "foreign": owner["yz_project_id"] = 2L; break;
            case "deleted": owner["delete_no"] = new DateTime(2026, 12, 5); break;
            case "virtual": owner["is_virtual_column"] = 1; break;
            case "conflicting": owner["link_config_table_id"] = 13L; break;
        }
        var detail = """{"tableId":"12","nameField":"name","sourceParentOwnerColumnId":DECLARATION}"""
            .Replace("DECLARATION", declaration, StringComparison.Ordinal);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => mcp
            ? FixedListColumnWriter(f).UpdateAsync("20", JsonSerializer.SerializeToElement(new { controlDetail = detail }), null, default)
            : SaveFixedListDetailViaWeb(f, "config_column", 20, detail));
        Assert.Contains("归属", error.Message);
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>页面可继承指定归属，同时拒绝显式替换、清空或仅在页面新增的声明。</summary>
    [Theory]
    [InlineData("\"64\"", true, false)]
    [InlineData("null", true, true)]
    [InlineData("63", true, false)]
    [InlineData("\"63\"", false, true)]
    public async Task Fixed_list_parent_binding_rejects_page_rebinding(string declaration, bool hasBase, bool mcp)
    {
        using var f = new Fixture();
        AddFixedListBindingFixture(f);
        if (!hasBase) f.Get("config_column", 20)["control_detail"] = FixedListDetail;
        var detail = """{"sourceParentOwnerColumnId":DECLARATION}""".Replace("DECLARATION", declaration, StringComparison.Ordinal);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => mcp
            ? McpPageColumnWriter(f).UpdateAsync("40", JsonSerializer.SerializeToElement(new { controlDetail = detail }), default)
            : SaveFixedListDetailViaWeb(f, "config_page_column", 40, detail));
        Assert.Contains("归属", error.Message);
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>表级绑定、重复声明同一字段、覆盖排序及撤下页面覆盖仍走原保存协议。</summary>
    [Fact]
    public async Task Fixed_list_parent_binding_persists_valid_declaration_and_inherited_overrides()
    {
        using var f = new Fixture();
        AddFixedListBindingFixture(f);
        f.Get("config_column", 20)["control_detail"] = FixedListDetail;
        await FixedListColumnWriter(f).UpdateAsync("20", JsonSerializer.SerializeToElement(new { controlDetail = FixedListWithOwner }), null, default);
        var writer = McpPageColumnWriter(f);
        await writer.UpdateAsync("40", JsonSerializer.SerializeToElement(new
        {
            controlDetail = """{"sourceParentOwnerColumnId":"63"}"""
        }), default);
        const string order = """{"orderBy":"name desc"}""";
        await SaveFixedListDetailViaWeb(f, "config_page_column", 40, order);
        Assert.Equal(order, f.Get("config_page_column", 40)["control_detail"]);
        await SaveFixedListDetailViaWeb(f, "config_page_column", 40, "");
        Assert.Equal("", f.Get("config_page_column", 40)["control_detail"]);
        Assert.Equal(FixedListWithOwner, f.Get("config_column", 20)["control_detail"]);
    }

    /// <summary>直接使用发布元数据验证原索引字段与页面字段的同项目保存检查。</summary>
    [Theory]
    [InlineData("2076977805534564352", "2076977530983813120")]
    [InlineData("1676901024774926338", "6191173858623488")]
    public async Task Fixed_list_parent_binding_accepts_published_platform_metadata(string columnId, string sourceParentId)
    {
        using var f = new Fixture();
        var catalog = f.Registry.Platform;
        var field = catalog.ConfigColumns.Single(column => column.Id == columnId);
        var relevantTables = new[] { field.ConfigTableId, field.LinkConfigTableId, sourceParentId, "6191080026669056" };
        const string targetPage = "6217715532627968";
        foreach (var table in catalog.ConfigTables.Where(table => relevantTables.Contains(table.Id)))
            f.Add("config_table", PublishedRow(table));
        foreach (var column in catalog.ConfigColumns.Where(column => relevantTables.Contains(column.ConfigTableId)))
            f.Add("config_column", PublishedRow(column));
        f.Add("config_page", PublishedRow(catalog.ConfigPages.Single(page => page.Id == targetPage)));
        foreach (var mapping in catalog.ConfigPageColumns.Where(mapping => mapping.ConfigPageId == targetPage))
            f.Add("config_page_column", PublishedRow(mapping));

        var target = await f.Session.InTransactionAsync(() => ConfigurationListRules.ValidateAsync(f.Store, 1, field, null, default));
        Assert.NotNull(target);
        Assert.Equal("config_column", target.Table.TableName);
        Assert.Equal("name", target.NameField);

        static Dictionary<string, object?> PublishedRow<T>(T metadata) where T : MetadataRecord
        {
            var row = JsonSerializer.SerializeToElement(metadata, JsonDefaults.Options).EnumerateObject().ToDictionary(
                property => JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name), property => (object?)SqlValue(property.Value));
            row["yz_project_id"] = 1L;
            return row;

            static object? SqlValue(JsonElement value) => value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
                JsonValueKind.True => 1,
                JsonValueKind.False => 0,
                _ => value.ToString()
            };
        }
    }

    private static void AddFixedListBindingFixture(Fixture f)
    {
        AddFixedListParentOwner(f);
        f.Get("config_column", 20)["link_config_table_id"] = 12L;
        f.Get("config_column", 63)["link_config_table_id"] = 14L;
        foreach (var (id, table, target, name) in new[]
        {
            (66L, 10L, 11L, "source_parent_id"), (67L, 12L, 14L, "dictionary_parent_id"),
            (68L, 11L, 0L, "yz_project_id"), (69L, 14L, 0L, "yz_project_id")
        })
            f.Add("config_column", Row(("id", id), ("yz_project_id", 1L), ("config_table_id", table),
                ("column_name", name), ("name", name), ("logical_type", "int64"), ("column_type", "bigint"),
                ("link_config_table_id", target == 0 ? null : target)));
    }

    private static McpColumnMutationBusiness FixedListColumnWriter(Fixture f)
    {
        var repository = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, repository), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        return new(f.Store, f.Authorization, [new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security)], [f.Observer]);
    }

    /// <summary>原 Web 写入与提交观察器共享事务，验证失败须回滚刚写入的页面选项。</summary>
    private static Task SaveFixedListDetailViaWeb(Fixture f, string table, long id, string detail) => f.Session.InTransactionAsync(async () =>
    {
        var patch = Row(("control_detail", detail));
        Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
        await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
        return true;
    });
}
