using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Runtime.Metadata;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>原工具按稳定优先级生成联合索引，替换目标字段且保留其它索引与审计内容。</summary>
    [Fact]
    public async Task Mcp_index_changes_only_the_target_definition_and_revises_the_workbench()
    {
        using var f = new Fixture();
        f.Add("config_column", Row(("id", 21L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "extra_column"), ("name", "附加字段"), ("logical_type", "string"), ("column_type", "varchar")));
        f.Add("config_index", IndexRow(61, 1, 10, "yzp_idx_keep"));
        f.Add("config_index", IndexRow(62, 1, 10, "ux_foundation"));
        f.Add("config_index_column", IndexChild(63, 61));
        f.Add("config_index_column", IndexChild(64, 62));
        var sibling = JsonSerializer.Serialize(new[] { f.Get("config_index", 61), f.Get("config_index", 62),
            f.Get("config_index_column", 63), f.Get("config_index_column", 64) });
        var reader = new ConfigurationMetadataReader(f.Store, f.Authorization);
        var writer = new IndexWorkbenchBusiness(f.Store, f.Authorization, f.Ids);
        var previous = await writer.SnapshotAsync(JsonSerializer.SerializeToElement(new { configTableId = "10" }));

        var created = await writer.SaveMcpAsync("10", "yzp_uk_active", "unique",
            [new(ConfigColumnId: "20"), new(ColumnName: "extra_column", SortNo: 1, SortDirection: "desc")], null, null, reader, default);
        var id = Assert.IsType<long>(created["id"]);
        var columns = Assert.IsType<Dictionary<string, object?>[]>(created["columns"]);
        Assert.Equal(10L, created["configTableId"]);
        Assert.Equal(1L, created["yzProjectId"]);
        Assert.Equal("UNIQUE", created["indexType"]);
        Assert.Equal(1, created["isEnabled"]);
        Assert.Equal(["extra_column", "source_column"], columns.Select(column => column["columnName"]));
        Assert.Equal(["DESC", "ASC"], columns.Select(column => column["sortDirection"]));
        Assert.Equal([10, 20], columns.Select(column => column["sortNo"]));
        Assert.Equal(1, f.Get("config_index", id)["is_unique"]);

        var idText = id.ToString(CultureInfo.InvariantCulture);
        var changed = await writer.SaveMcpAsync("10", "yzp_idx_active", "NORMAL",
            [new(Id: "63", YzProjectId: "2", ConfigIndexId: "61", ConfigColumnId: "21")], idText, 0, reader, default);
        var active = Assert.Single(Assert.IsType<Dictionary<string, object?>[]>(changed["columns"]));
        var activeId = Assert.IsType<long>(active["id"]);
        Assert.Equal(id, changed["id"]);
        Assert.Equal(0, changed["isEnabled"]);
        Assert.Equal(21L, active["configColumnId"]);
        Assert.NotEqual(63L, activeId);
        Assert.All(columns, column => Assert.IsType<DateTime>(f.Get("config_index_column", Assert.IsType<long>(column["id"]))["delete_no"]));
        await Assert.ThrowsAsync<MetadataRevisionConflictException>(() => writer.SaveAsync(JsonSerializer.SerializeToElement(new
        {
            configTableId = "10", revision = previous.Revision, indexes = Array.Empty<object>()
        })));

        var beforeDelete = await writer.SnapshotAsync(JsonSerializer.SerializeToElement(new { configTableId = "10" }));
        Assert.Equal(id, await writer.DeleteIndexAsync(idText, default));
        Assert.IsType<DateTime>(f.Get("config_index", id)["delete_no"]);
        Assert.IsType<DateTime>(f.Get("config_index_column", activeId)["delete_no"]);
        Assert.Equal(sibling, JsonSerializer.Serialize(new[] { f.Get("config_index", 61), f.Get("config_index", 62),
            f.Get("config_index_column", 63), f.Get("config_index_column", 64) }));
        await Assert.ThrowsAsync<MetadataRevisionConflictException>(() => writer.SaveAsync(JsonSerializer.SerializeToElement(new
        {
            configTableId = "10", revision = beforeDelete.Revision, indexes = Array.Empty<object>()
        })));

        // 原 Web 入口仍按版本全量替换托管列表，已带回 ID 的字段保持归属。
        var current = await writer.SnapshotAsync(JsonSerializer.SerializeToElement(new { configTableId = "10" }));
        var web = await writer.SaveAsync(JsonSerializer.SerializeToElement(new
        {
            configTableId = "10", revision = current.Revision,
            indexes = new[] { new { id = "61", indexName = "yzp_idx_kept", indexType = "NORMAL", isEnabled = 1,
                columns = new[] { new { id = "63", configColumnId = "20", columnName = "source_column", sortNo = 10, sortDirection = "ASC" } } } }
        }));
        Assert.Equal("63", Assert.Single(Assert.Single(web.Indexes).Columns).Id);
        Assert.Equal("ux_foundation", f.Get("config_index", 62)["index_name"]);
    }

    /// <summary>跨表索引、基础索引和物理字段不匹配均拒绝，末段失败需要撤销整次聚合写入。</summary>
    [Fact]
    public async Task Mcp_index_rejects_scope_changes_and_rolls_back_partial_writes()
    {
        using var f = new Fixture();
        f.Add("config_index", IndexRow(61, 1, 10, "yzp_idx_target"));
        f.Add("config_index", IndexRow(62, 1, 10, "ux_foundation"));
        f.Add("config_index", IndexRow(63, 2, 15, "yzp_idx_other"));
        f.Add("config_index_column", IndexChild(64, 61));
        var otherTable = new Dictionary<string, object?>(f.Get("config_table", 10)) { ["id"] = 16L, ["table_name"] = "second_table" };
        f.Add("config_table", otherTable);
        var reader = new ConfigurationMetadataReader(f.Store, f.Authorization);
        var writer = new IndexWorkbenchBusiness(f.Store, f.Authorization, f.Ids);
        McpIndexColumnInput[] fields = [new(ConfigColumnId: "20")];

        var before = f.Snapshot();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.SaveMcpAsync("16", "yzp_idx_target", "NORMAL", fields, "61", 1, reader, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.DeleteIndexAsync("63", default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.DeleteIndexAsync("62", default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.SaveMcpAsync("10", "yzp_idx_target", "NORMAL", fields, null, 1, reader, default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.SaveMcpAsync("10", "yzp_idx_target", "NORMAL",
            [new(ConfigColumnId: "20", ColumnName: "different_column")], "61", 1, reader, default));
        Assert.Equal(before, f.Snapshot());

        f.Provider.SkipWrite = (sql, _) => sql.StartsWith("INSERT INTO `config_index_column`", StringComparison.Ordinal);
        var insertError = await Assert.ThrowsAsync<RecordWriteRejectedException>(
            () => writer.SaveMcpAsync("10", "yzp_idx_changed", "NORMAL", fields, "61", 1, reader, default));
        Assert.Equal(RecordMutationOperation.Create, insertError.Operation);
        Assert.Equal(before, f.Snapshot());
        f.Provider.SkipWrite = (sql, _) => sql.StartsWith("UPDATE `config_index`", StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.SaveMcpAsync("10", "yzp_idx_changed", "NORMAL", fields, "61", 1, reader, default));
        Assert.Equal(before, f.Snapshot());
        await Assert.ThrowsAsync<RecordWriteRejectedException>(() => writer.DeleteIndexAsync("61", default));
        Assert.Equal(before, f.Snapshot());
    }

    private static Dictionary<string, object?> IndexRow(long id, long project, long table, string name) =>
        Row(("id", id), ("yz_project_id", project), ("config_table_id", table), ("index_name", name),
            ("index_type", "NORMAL"), ("is_enabled", 1), ("is_unique", 0));

    private static Dictionary<string, object?> IndexChild(long id, long index) =>
        Row(("id", id), ("yz_project_id", 1L), ("config_index_id", index), ("config_column_id", 20L),
            ("column_name", "source_column"), ("sort_no", 10), ("sort_direction", "ASC"));
}
