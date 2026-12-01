using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>原定向增列、真实反查路径和正反向规划均使用 POINT 物理类型。</summary>
    [Fact]
    public async Task Point_add_and_inspect_use_the_same_physical_definition()
    {
        var provider = new RecordingProvider { TableExists = true };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = PointCatalog();
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.AddColumn, "location");

        var preview = await service.PreviewOperationAsync(scope, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        Assert.Equal("ALTER TABLE `record` ADD COLUMN `location` point NULL", change.Sql);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(0, provider.PointReferenceReads);
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.RelatedColumns["location"] = "point";
        };
        Assert.True((await service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation)).Succeeded);
        Assert.Equal(1, provider.PointReferenceReads);
        var actual = await service.InspectAsync(catalog);
        var observed = Assert.Single(actual.Tables.Single().Columns, column => column.Name == "location");
        Assert.Equal("point", observed.StoreType);
        Assert.Null(observed.SpatialReferenceId);
        Assert.Empty(MySqlSchemaPlanner.Compare(actual, MySqlSchemaPlanner.Compile(catalog, actual.Database)));
        Assert.Equal(1, provider.Ddl);
    }

    /// <summary>显式 SRID 0 和地理 SRID 都须进入结构指纹，同名普通字段计划不能覆盖该约束。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(4326)]
    public async Task Point_srs_is_kept_in_snapshot_and_blocks_in_place_conversion(int srid)
    {
        var provider = new RecordingProvider { TableExists = true };
        provider.RelatedColumns["location"] = "point";
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = PointCatalog();
        var before = await service.InspectSnapshotAsync(catalog);
        provider.PointReference = (uint)srid;
        var after = await service.InspectSnapshotAsync(catalog);

        Assert.Equal((uint)srid, Assert.Single(after.Schema.Tables.Single().Columns, column => column.Name == "location").SpatialReferenceId);
        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PreviewAsync(catalog));
        Assert.Contains("空间约束", error.Message);
        provider.OmitPointReference = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InspectAsync(catalog));
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>不生成未经约定的空间默认值、普通索引或隐性类型转换。</summary>
    [Fact]
    public void Point_column_requires_plain_default_and_spatial_indexes_are_not_normal_indexes()
    {
        var catalog = PointCatalog();
        var point = Assert.Single(catalog.ConfigColumns, item => item.Id == "location");
        point.DefaultValue = "POINT(1 2)";
        Assert.Throws<BusinessRuleException>(() => MySqlSchemaPlanner.Compile(catalog, "direction_offline"));
        point.DefaultValue = "";
        catalog.ConfigIndexColumns.Add(System.Text.Json.JsonSerializer.SerializeToElement(
            new { configIndexId = "index", configColumnId = "location", sortNo = 30, sortDirection = "ASC" }));
        Assert.Contains("POINT", Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compile(catalog, "direction_offline")).Message);
    }

    private static MetadataCatalog PointCatalog()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Add(new() { Id = "location", ConfigTableId = "table", ColumnName = "location", ColumnType = "point", LogicalType = "point" });
        return catalog;
    }
}
