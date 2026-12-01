using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>建表只编译选中表的完整物理定义，已有同结构可以再次核验。</summary>
    [Fact]
    public async Task Scoped_create_table_only_executes_the_selected_table()
    {
        var provider = new RecordingProvider();
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        catalog.ConfigTables.Add(new() { Id = "other", TableName = "excluded" });
        catalog.ConfigColumns.Add(new() { Id = "other_id", ConfigTableId = "other", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 });
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.CreateTable, "table");

        var preview = await service.PreviewOperationAsync(scope, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        Assert.Equal("createTable", change.Kind);
        Assert.Equal("record", change.Table);
        Assert.Contains("INDEX `yzp_idx_value` (`value` DESC, `id`)", change.Sql);
        Assert.DoesNotContain("excluded", change.Sql);
        Assert.Equal(0, provider.Ddl);
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.TableExists = true;
        };

        Assert.Equal(1, (await service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation)).AppliedStatements);
        var second = await service.PreviewOperationAsync(scope, catalog);
        Assert.Empty(second.Plan.Changes);
        Assert.Equal(0, (await service.ApplyOperationAsync(scope, catalog, second.Plan.Id, second.Confirmation)).AppliedStatements);
        Assert.Equal(1, provider.Ddl);
        Assert.All(service.History, item => Assert.True(item.Succeeded));
    }

    /// <summary>字段计划不受其他待增字段影响，会话、动作和最新配置均参与确认。</summary>
    [Fact]
    public async Task Scoped_add_column_is_bound_to_session_confirmation_and_current_definition()
    {
        var provider = new RecordingProvider { TableExists = true };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        var caption = new ColumnMetadata { Id = "caption", ConfigTableId = "table", ColumnName = "caption", LogicalType = "string", ColumnLength = "24" };
        catalog.ConfigColumns.Add(caption);
        catalog.ConfigColumns.Add(new() { Id = "extra", ConfigTableId = "table", ColumnName = "excluded", LogicalType = "string", ColumnLength = "32" });
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.AddColumn, "caption");

        var preview = await service.PreviewOperationAsync(scope, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        Assert.Equal("ALTER TABLE `record` ADD COLUMN `caption` varchar(24) NULL", change.Sql);
        Task<SchemaApplyResult> Apply(SchemaOperationScope candidate, string? digest = null) =>
            service.ApplyOperationAsync(candidate, catalog, preview.Plan.Id, digest ?? preview.Confirmation);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(preview.Plan));
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => Apply(scope with { SessionId = 3 }));
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => Apply(scope with { AccountId = 4 }));
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => Apply(scope with { ObjectId = "value" }));
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => Apply(scope with { Kind = SchemaOperationKind.ModifyColumn }));
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => Apply(scope, "invalid"));
        caption.ColumnLength = "25";
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => Apply(scope));
        caption.ColumnLength = "24";
        Assert.Equal(0, provider.Ddl);

        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.ExtraColumnExists = true;
        };
        Assert.Equal(1, (await Apply(scope)).AppliedStatements);
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => Apply(scope));
        Assert.Equal(1, provider.Ddl);
        Assert.True(Assert.Single(service.History).Succeeded);
    }

    /// <summary>现有字段允许安全扩宽，方向错误与收窄不产生 DDL。</summary>
    [Fact]
    public async Task Scoped_modify_column_verifies_widening_and_preserves_other_structure()
    {
        var provider = new RecordingProvider { TableExists = true, ValueStoreType = "varchar(32)", ExtraColumnExists = true };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.ModifyColumn, "value");

        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope with { Kind = SchemaOperationKind.AddColumn }, catalog));
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope with { ObjectId = "id" }, catalog));
        var preview = await service.PreviewOperationAsync(scope, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        Assert.Equal("ALTER TABLE `record` MODIFY COLUMN `value` varchar(64) NULL", change.Sql);
        Assert.Equal(0, provider.Ddl);
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.ValueStoreType = "varchar(64)";
        };

        Assert.Equal(1, (await service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation)).AppliedStatements);
        catalog.ConfigColumns.Single(column => column.Id == "value").ColumnLength = "32";
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope, catalog));
        Assert.Equal(1, provider.Ddl);
        Assert.True(Assert.Single(service.History).Succeeded);
    }

    /// <summary>预览后的物理结构改变会在 MySQL 锁内拒绝并记录，单列之外的变更会在执行后检出。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Scoped_operation_records_drift_at_the_corresponding_stage(bool afterDdl, bool indexDrift)
    {
        var provider = new RecordingProvider { TableExists = true, ValueStoreType = "varchar(32)" };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.ModifyColumn, "value");
        var catalog = Catalog();
        var preview = await service.PreviewOperationAsync(scope, catalog);
        if (afterDdl)
        {
            provider.ApplyDdl = _ =>
            {
                provider.ValueStoreType = "varchar(64)";
                if (indexDrift) provider.PrefixLength = 10;
                else provider.ExtraColumnExists = true;
            };
        }
        else
        {
            provider.ExtraColumnExists = true;
        }

        var error = await Assert.ThrowsAsync<SchemaApplyException>(
            () => service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation));
        Assert.Equal(afterDdl ? 1 : 0, error.Result.AppliedStatements);
        Assert.Equal(error.Result.AppliedStatements, provider.Ddl);
        Assert.False(Assert.Single(service.History).Succeeded);
        Assert.Equal(1, provider.Locks);
    }
}
