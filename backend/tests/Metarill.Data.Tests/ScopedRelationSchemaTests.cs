using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>自树按实际存储模式创建，冗余名称和节点 ID 一起生效。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Scoped_self_tree_add_matches_full_table_storage(int redundant)
    {
        var provider = new RecordingProvider { TableExists = true };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        catalog.ConfigTables.Single().IsRongyu = redundant;
        catalog.ConfigColumns.Add(new()
        {
            Id = "tree", ConfigTableId = "table", ColumnName = "node_id", LogicalType = "int64", ControlKind = "CascadeTree",
            ControlDetail = """{"sourceMode":"selfTree","selfTree":{"table":"nodes","parentField":"parent_id"}}"""
        });
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.AddColumn, "tree");
        var preview = await service.PreviewOperationAsync(scope, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(redundant == 1
            ? "ALTER TABLE `record` ADD COLUMN `node_id` bigint NULL, ADD COLUMN `node_name` varchar(50) NULL"
            : "ALTER TABLE `record` ADD COLUMN `node_id` bigint NULL", change.Sql);
        if (redundant == 1) Assert.Equal(["node_id", "node_name"], change.AffectedColumns);
        else Assert.Null(change.AffectedColumns);
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.RelatedColumns["node_id"] = "bigint";
            if (redundant == 1) provider.RelatedColumns["node_name"] = "varchar(50)";
        };
        Assert.True((await service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation)).Succeeded);
        Assert.Equal(1, provider.Ddl);
        Assert.Empty((await service.PreviewOperationAsync(scope, catalog)).Plan.Changes);
    }

    /// <summary>改列既扩宽原列，也填补原配置确定的多选、复选或单选名称列。</summary>
    [Theory]
    [InlineData("MultiSelectPage", "choice_ids", "choice_labels", "longtext", false)]
    [InlineData("MultiCheckBoxDatabase", "choice_ids", "choice_labels", "longtext", false)]
    [InlineData("List", "choice_id", "choice_label", "varchar(28)", true)]
    [InlineData("SelectPage", "choice_id", "choice_label", "varchar(28)", true)]
    public async Task Scoped_relation_modify_repairs_a_missing_companion_with_one_ddl(string control, string primary, string companion,
        string companionType, bool declared)
    {
        var provider = new RecordingProvider { TableExists = true };
        provider.RelatedColumns[primary] = "varchar(32)";
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        catalog.ConfigColumns.Add(new()
        {
            Id = "choices", ConfigTableId = "table", ColumnName = primary, ControlKind = control, LogicalType = "string",
            ColumnLength = "64", ControlDetail = """{"nameField":"label"}"""
        });
        if (declared)
            catalog.ConfigColumns.Add(new() { Id = "label", ConfigTableId = "table", ColumnName = companion, LogicalType = "string", ColumnLength = "28" });
        catalog.ConfigColumns.Add(new() { Id = "unrelated", ConfigTableId = "table", ColumnName = "unrelated", LogicalType = "int64" });
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.ModifyColumn, "choices");
        var preview = await service.PreviewOperationAsync(scope, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        Assert.Equal("modifyColumns", change.Kind);
        Assert.Equal([primary, companion], change.AffectedColumns);
        Assert.Equal($"ALTER TABLE `record` MODIFY COLUMN `{primary}` varchar(64) NULL, ADD COLUMN `{companion}` {companionType} NULL", change.Sql);
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.RelatedColumns[primary] = "varchar(64)";
            provider.RelatedColumns[companion] = companionType;
        };
        Assert.Equal(1, (await service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation)).AppliedStatements);

        var dropScope = scope with { Kind = SchemaOperationKind.DropColumn };
        SetDropFixtureDefinition(provider);
        var drop = Assert.Single((await service.PreviewOperationAsync(dropScope, catalog)).Plan.Changes);
        if (declared)
        {
            Assert.Equal(primary, drop.Column);
            Assert.DoesNotContain(companion, drop.Sql);
        }
        else Assert.Equal([primary, companion], drop.AffectedColumns);
        Assert.Equal(1, provider.Ddl);
    }

    /// <summary>跨表删除保留共用祖先，按两种存储模式核验实际占用列及附属列外键。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Scoped_shared_cross_table_drop_preserves_other_branch_and_checks_every_removed_column(int redundant)
    {
        var provider = new RecordingProvider { TableExists = true };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        catalog.ConfigTables.Single().IsRongyu = redundant;
        var city = CrossTree("city", [("country", ""), ("district", "country_id"), ("city", "district_id")]);
        var warehouse = CrossTree("warehouse", [("country", ""), ("warehouse", "country_id")]);
        catalog.ConfigColumns.AddRange([city, warehouse]);
        var target = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.DropColumn, "city");
        var physical = MySqlSchemaPlanner.Compile(catalog, "direction_offline").Tables.Single();
        foreach (var col in physical.Columns.Where(column => column.Name is not ("id" or "value")))
            provider.RelatedColumns.Add(col.Name, col.StoreType);
        SetDropFixtureDefinition(provider);
        var preview = await service.PreviewOperationAsync(target, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        string[] removed = redundant == 1
            ? ["city_id", "city_name", "district_id", "district_name"] : ["city_id", "district_id"];
        Assert.Equal(removed, change.AffectedColumns);
        Assert.DoesNotContain("country", change.Sql);
        Assert.DoesNotContain("warehouse", change.Sql);

        catalog.ConfigColumns.Remove(warehouse);
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() =>
            service.ApplyOperationAsync(target, catalog, preview.Plan.Id, preview.Confirmation));
        catalog.ConfigColumns.Add(warehouse);
        Assert.Equal(0, provider.Ddl);

        provider.ForeignKeyColumn = removed[^1];
        var blocked = await Assert.ThrowsAsync<SchemaApplyException>(() =>
            service.ApplyOperationAsync(target, catalog, preview.Plan.Id, preview.Confirmation));
        Assert.Equal(0, blocked.Result.AppliedStatements);
        Assert.Equal(removed, provider.DropColumnsChecked.TakeLast(removed.Length));
        provider.ForeignKeyColumn = null;
        var valid = await service.PreviewOperationAsync(target, catalog);
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            foreach (var column in removed) Assert.True(provider.RelatedColumns.Remove(column));
            SetDropFixtureDefinition(provider);
        };
        Assert.Equal(1, (await service.ApplyOperationAsync(target, catalog, valid.Plan.Id, valid.Confirmation)).AppliedStatements);
        Assert.Contains("country_id", provider.RelatedColumns.Keys);
        Assert.Contains("warehouse_id", provider.RelatedColumns.Keys);
        Assert.Equal(0, provider.RelatedColumns.Keys.Count(name => name.StartsWith("district", StringComparison.Ordinal)));
    }

    /// <summary>同一实际节点仍是其他分支的中间层时，按该节点配置删列也不能绕过共用保护。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Scoped_drop_rejects_a_primary_column_used_as_a_shared_intermediate_node(int redundant)
    {
        var provider = new RecordingProvider { TableExists = true };
        using var session = Session(provider);
        var catalog = Catalog();
        catalog.ConfigTables.Single().IsRongyu = redundant;
        var district = CrossTree("district", [("country", ""), ("district", "country_id")]);
        var city = CrossTree("city", [("country", ""), ("district", "country_id"), ("city", "district_id")]);
        catalog.ConfigColumns.AddRange([district, city]);
        var service = new SchemaService(session);
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.DropColumn, "district");

        var rejected = await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope, catalog));
        Assert.Contains("其他关系", rejected.Message);
        Assert.Equal(0, provider.CreatedCommands);
        Assert.Equal(0, provider.Ddl);
    }

    private static ColumnMetadata CrossTree(string id, (string Table, string Parent)[] path) => new()
    {
        Id = id, ConfigTableId = "table", ColumnName = id + "_id", LogicalType = "int64", ControlKind = "CascadeTree",
        ControlDetail = JsonSerializer.Serialize(new
        {
            sourceMode = "crossTable",
            levels = path.Select(level => new { table = level.Table, parentField = level.Parent })
        })
    };

    /// <summary>模拟 SHOW CREATE 的列和索引结构，删列后的核对仍由真实服务执行。</summary>
    private static void SetDropFixtureDefinition(RecordingProvider provider) => provider.CreateDefinition =
        "CREATE TABLE `record` (\n  `id` bigint NOT NULL,\n  `value` varchar(64) DEFAULT NULL,\n" +
        string.Concat(provider.RelatedColumns.Select(pair => $"  `{pair.Key}` {pair.Value} DEFAULT NULL,\n")) +
        "  PRIMARY KEY (`id`),\n  KEY `yzp_idx_value` (`value` DESC,`id`)\n) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";
}
