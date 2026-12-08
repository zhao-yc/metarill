using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed class IndexCompilationSafetyTests
{
    private static MetadataCatalog Catalog(int? enabled = 1, string direction = "ASC") => new()
    {
        ConfigTables = [new() { Id = "table", TableName = "mt_index_record" }],
        ConfigColumns = [new() { Id = "id", ConfigTableId = "table", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 }],
        ConfigIndexes = [enabled is { } flag ? JsonSerializer.SerializeToElement(new { id = "index", configTableId = "table", indexName = "yzp_idx_id", isUnique = 0, isEnabled = flag }) : JsonSerializer.SerializeToElement(new { id = "index", configTableId = "table", indexName = "yzp_idx_id", isUnique = 0 })],
        ConfigIndexColumns = [JsonSerializer.SerializeToElement(new { configIndexId = "index", configColumnId = "id", sortNo = 10, sortDirection = direction })]
    };
    [Fact]
    public void DisabledIndexNeverCreatesOrDropsPhysicalIndexes()
    {
        var enabled = MySqlSchemaPlanner.Compile(Catalog(), "db"); var disabled = MySqlSchemaPlanner.Compile(Catalog(0), "db");
        Assert.Empty(disabled.Tables[0].Indexes!); Assert.Empty(MySqlSchemaPlanner.Compare(enabled, disabled));
        var create = Assert.Single(MySqlSchemaPlanner.Compare(new("db", []), disabled)); Assert.DoesNotContain("INDEX", create.Sql);
    }
    [Fact]
    public void DescendingOrUnknownDirectionCannotSilentlyBecomeAscending()
    {
        var descending=MySqlSchemaPlanner.Compile(Catalog(direction:"DESC"),"db");
        Assert.Equal("DESC",Assert.Single(Assert.Single(descending.Tables[0].Indexes!).Directions!));
        Assert.Contains("`id` DESC",Assert.Single(MySqlSchemaPlanner.Compare(new("db",[]),descending)).Sql);
        Assert.Throws<NotSupportedException>(() => MySqlSchemaPlanner.Compile(Catalog(direction: "random"), "db"));
        Assert.Empty(MySqlSchemaPlanner.Compile(Catalog(0, "DESC"), "db").Tables[0].Indexes!);
    }
    [Fact]
    public void LegacyMissingEnabledRemainsEnabledAndUnknownFlagIsRejected()
    {
        Assert.Single(MySqlSchemaPlanner.Compile(Catalog(null), "db").Tables[0].Indexes!);
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compile(Catalog(2), "db"));
    }

    /// <summary>跨文本类型扩容先核对原最大字节数、索引和默认值，避免丢数据或改变索引。</summary>
    [Fact]
    public void Only_unindexed_varchar_without_default_can_expand_to_a_large_enough_text()
    {
        var column = new ColumnSchema("rules", "varchar(2000)", true);
        var table = new TableSchema("record", [column], Indexes: []);
        var target = new DatabaseSchema("db", [new("record", [column with { StoreType = "text" }])]);
        var change = Assert.Single(MySqlSchemaPlanner.Compare(new("db", [table]), target));
        Assert.Equal("ALTER TABLE `record` MODIFY COLUMN `rules` text NULL", change.Sql);
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(new("db",
            [table with { Columns = [column with { StoreType = "varchar(20000)" }] }]), target));
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(new("db",
            [table with { Columns = [column with { DefaultSql = "'old'" }] }]), target));
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(new("db",
            [table with { Indexes = [new("legacy_rules", false, ["rules"])] }]), target));
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(new("db",
            [table with { Indexes = [new("legacy_expression", false, ["<expression>"])] }]), target));
        var indexedTarget = target with { Tables = [target.Tables[0] with { Indexes = [new("new_rules", false, ["rules"])] }] };
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(new("db", [table]), indexedTarget));
    }
}
