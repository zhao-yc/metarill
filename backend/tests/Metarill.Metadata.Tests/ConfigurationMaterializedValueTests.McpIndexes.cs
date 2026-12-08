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
        var updateError = await Assert.ThrowsAsync<RecordWriteRejectedException>(
            () => writer.SaveMcpAsync("10", "yzp_idx_changed", "NORMAL", fields, "61", 1, reader, default));
        Assert.Equal(RecordMutationOperation.Update, updateError.Operation);
        Assert.Equal(before, f.Snapshot());
        await Assert.ThrowsAsync<RecordWriteRejectedException>(() => writer.DeleteIndexAsync("61", default));
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>两个写入入口都先核对最终索引集合。已有重复项允许关闭或保留，不能再启用等价项。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Index_write_rejects_new_exact_duplicate_and_allows_disabling_legacy_one(bool mcp)
    {
        using var f = new Fixture();
        f.Add("config_index", IndexRow(61, 1, 10, "external_title"));
        f.Add("config_index", IndexRow(62, 1, 10, "yzp_idx_legacy"));
        f.Add("config_index_column", IndexChild(63, 61));
        f.Add("config_index_column", IndexChild(64, 62));
        var reader = new ConfigurationMetadataReader(f.Store, f.Authorization);
        var writer = new IndexWorkbenchBusiness(f.Store, f.Authorization, f.Ids);
        var table = JsonSerializer.SerializeToElement(new { configTableId = "10" });
        var original = await writer.SnapshotAsync(table);
        var before = f.Snapshot();
        object Index(string name, int enabled = 1, string? id = null, string? child = null, string direction = "ASC") =>
            new { id = id ?? "", indexName = name, indexType = "NORMAL", isEnabled = enabled,
                columns = new[] { new { id = child ?? "", configColumnId = "20", columnName = "SOURCE_COLUMN",
                    sortNo = 100, sortDirection = direction } } };
        JsonElement Request(string revision, params object[] indexes) =>
            JsonSerializer.SerializeToElement(new { configTableId = "10", revision, indexes });
        Task<IndexWorkbenchSnapshot> Save(params object[] indexes) => writer.SaveAsync(Request(original.Revision, indexes));

        var error = mcp
            ? (InvalidOperationException)await Assert.ThrowsAsync<BusinessRuleException>(() => writer.SaveMcpAsync(
                "10", "yzp_idx_copy", "NORMAL", [new(ConfigColumnId: "20")], null, null, reader, default))
            : await Assert.ThrowsAsync<InvalidOperationException>(() => Save(Index("yzp_idx_legacy", id: "62", child: "64"), Index("yzp_idx_copy")));
        Assert.Contains("yzp_idx_copy", error.Message);
        Assert.Contains("external_title", error.Message);
        Assert.Equal(before, f.Snapshot());

        var retained = await Save(Index("yzp_idx_legacy", id: "62", child: "64"));
        Assert.Equal(1, Assert.Single(retained.Indexes).IsEnabled);
        var repaired = await writer.SaveAsync(Request(retained.Revision,
            Index("yzp_idx_legacy", enabled: 0, id: "62", child: "64"), Index("yzp_idx_desc", direction: "DESC")));
        Assert.Equal(0, Assert.Single(repaired.Indexes, index => index.Id == "62").IsEnabled);
        var distinct = Assert.Single(repaired.Indexes, index => index.IndexName == "yzp_idx_desc");
        var member = Assert.Single(distinct.Columns);
        Assert.Equal("DESC", member.SortDirection);
        var afterRepair = f.Snapshot();
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.SaveAsync(Request(repaired.Revision,
            Index("yzp_idx_legacy", id: "62", child: "64"),
            Index(distinct.IndexName, id: distinct.Id, child: member.Id, direction: "DESC"))));
        Assert.Equal(afterRepair, f.Snapshot());
    }

    /// <summary>原索引入口保护树节点键最后一个有效索引，同次提交可用另一组唯一字段承接。</summary>
    [Theory]
    [InlineData("workbench", true, false)]
    [InlineData("workbench", false, false)]
    [InlineData("mcp", true, true)]
    [InlineData("mcp", false, false)]
    [InlineData("mcpDisable", false, false)]
    [InlineData("delete", true, false)]
    [InlineData("delete", false, true)]
    [InlineData("workbench", false, true, true)]
    [InlineData("delete", true, false, true)]
    public async Task Cascade_node_key_keeps_a_qualifying_unique_index(string entry, bool selfTree, bool overlay, bool int32Key = false)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        var cascade = f.Get("config_column", 20);
        cascade["control_kind"] = "CascadeTree";
        cascade["column_name"] = "department_id";
        cascade["control_detail"] = Detail(overlay ? "other_dictionary" : "country");
        if (overlay) f.Get("config_page_column", 40)["control_detail"] = Detail("country");
        f.Get("config_column", 21)["control_kind"] = "Text";
        f.Get("config_table", 11)["name"] = "节点字典";
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "node_code"), ("name", "节点编码"), ("logical_type", int32Key ? "int32" : "int64"),
            ("column_type", int32Key ? "int" : "bigint"), ("is_db_not_null", 1)));
        f.Add("config_column", Row(("id", 64L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "parent_code"), ("name", "父编码"), ("logical_type", "int64"), ("column_type", "bigint")));
        AddIndex(101, 102, "yzp_uk_nodes");
        var reader = new ConfigurationMetadataReader(f.Store, f.Authorization);
        var writer = new IndexWorkbenchBusiness(f.Store, f.Authorization, f.Ids);
        var table = JsonSerializer.SerializeToElement(new { configTableId = "11" });
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => LoseIndex());
        Assert.Contains("country.node_code", error.Message);
        Assert.Contains("唯一索引", error.Message);
        Assert.Equal(before, f.Snapshot());

        if (entry == "workbench")
        {
            // 整批替换原索引，只要最终仍有合格的唯一索引即可保存。
            var after = await ReplaceIndexes(true);
            var replacement = Assert.Single(after.Indexes);
            Assert.Equal("yzp_uk_replacement", replacement.IndexName);
            Assert.Equal("UNIQUE", replacement.IndexType);
            Assert.NotEqual("101", replacement.Id);
        }
        else
        {
            AddIndex(103, 104, "yzp_uk_backup");
            await LoseIndex();
            Assert.Equal(1, f.Get("config_index", 103)["is_unique"]);
        }

        string Detail(string target) => selfTree
            ? JsonSerializer.Serialize(new { sourceMode = "selfTree",
                selfTree = new { table = target, idField = "node_code", parentField = "parent_code" } })
            : JsonSerializer.Serialize(new
            {
                levels = new[] { new { table = target, idField = "node_code", parentField = "" },
                    new { table = "department", idField = "id", parentField = "country_id" } }
            });

        void AddIndex(long id, long child, string name)
        {
            var row = IndexRow(id, 1, 11, name);
            row["index_type"] = "UNIQUE";
            row["is_unique"] = 1;
            f.Add("config_index", row);
            var member = IndexChild(child, id);
            member["column_name"] = "node_code";
            member["config_column_id"] = 63L;
            f.Add("config_index_column", member);
        }

        async Task<IndexWorkbenchSnapshot> ReplaceIndexes(bool retainUnique)
        {
            var snapshot = await writer.SnapshotAsync(table);
            var indexes = retainUnique
                ? new[] { new { indexName = "yzp_uk_replacement", indexType = "UNIQUE", isEnabled = 1,
                    columns = new[] { new { configColumnId = "63", columnName = "node_code", sortNo = 10, sortDirection = "ASC" } } } }
                : [];
            return await writer.SaveAsync(JsonSerializer.SerializeToElement(new { configTableId = "11", revision = snapshot.Revision, indexes }));
        }

        Task LoseIndex() => entry switch
        {
            "workbench" => ReplaceIndexes(false),
            "mcp" => writer.SaveMcpAsync("11", "yzp_uk_nodes", "UNIQUE", [new(ConfigColumnId: "64")], "101", 1, reader, default),
            "mcpDisable" => writer.SaveMcpAsync("11", "yzp_uk_nodes", "UNIQUE", [new(ConfigColumnId: "63")], "101", 0, reader, default),
            _ => writer.DeleteIndexAsync("101", default)
        };
    }

    private static Dictionary<string, object?> IndexRow(long id, long project, long table, string name) =>
        Row(("id", id), ("yz_project_id", project), ("config_table_id", table), ("index_name", name),
            ("index_type", "NORMAL"), ("is_enabled", 1), ("is_unique", 0));

    private static Dictionary<string, object?> IndexChild(long id, long index) =>
        Row(("id", id), ("yz_project_id", 1L), ("config_index_id", index), ("config_column_id", 20L),
            ("column_name", "source_column"), ("sort_no", 10), ("sort_direction", "ASC"));
}
