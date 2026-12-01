using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    private const string CaptionWithIndex = """
        CREATE TABLE `record` (
          `id` bigint NOT NULL,
          `value` varchar(64) DEFAULT NULL,
          `caption` varchar(24) DEFAULT NULL,
          PRIMARY KEY (`id`),
          KEY `yzp_idx_value` (`value` DESC,`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
        """;

    /// <summary>删除目标绑定真实会话和配置。删表后只读核零，再预览返回零条语句。</summary>
    [Fact]
    public async Task Scoped_drop_table_applies_only_the_confirmed_target_then_checks_absence()
    {
        var provider = new RecordingProvider { TableExists = true };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.DropTable, "table");
        var preview = await service.PreviewOperationAsync(scope, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        Assert.Equal("DROP TABLE `record`", change.Sql);
        Assert.Equal(0, provider.Ddl);
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() =>
            service.ApplyOperationAsync(scope with { SessionId = 3 }, catalog, preview.Plan.Id, preview.Confirmation));
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.TableExists = false;
        };
        var result = await service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation);
        Assert.Equal(1, result.AppliedStatements);
        Assert.Equal(4, provider.DropDependencyReads);
        Assert.Empty((await service.PreviewOperationAsync(scope, catalog)).Plan.Changes);
        Assert.Equal(1, provider.Ddl);
        Assert.True(Assert.Single(service.History).Succeeded);
    }

    /// <summary>同库别名不能绕过平台保护。即使不同库通过预览，执行连接的新归属仍会拦截。</summary>
    [Fact]
    public async Task Scoped_drop_table_rejects_platform_identity_at_preview_and_under_lock()
    {
        var provider = new RecordingProvider { TableExists = true, CaseMode = 1 };
        using var session = Session(provider);
        var catalog = Catalog();
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.DropTable, "table");
        var target = await new SchemaService(session).InspectTargetIdentityAsync();
        var protectedTarget = target;
        var service = new SchemaService(session, protectedDropTableTarget: _ => Task.FromResult(protectedTarget));
        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope, catalog));
        protectedTarget = target with { Fingerprint = "another-instance" };
        var preview = await service.PreviewOperationAsync(scope, catalog);
        protectedTarget = target;
        var error = await Assert.ThrowsAsync<SchemaApplyException>(() =>
            service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation));
        Assert.IsType<SchemaOperationRejectedException>(error.InnerException);
        Assert.Equal(0, error.Result.AppliedStatements);
        Assert.Equal(0, provider.Ddl);
    }

    /// <summary>单列删除既核验列消失，也核验索引、约束及表定义未被顺带改动。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scoped_drop_column_checks_complete_remaining_table_definition(bool drift)
    {
        var provider = new RecordingProvider { TableExists = true, ExtraColumnExists = true, CreateDefinition = CaptionWithIndex };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = CatalogWithCaption();
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.DropColumn, "caption");
        var preview = await service.PreviewOperationAsync(scope, catalog);
        var change = Assert.Single(preview.Plan.Changes);
        Assert.Equal("ALTER TABLE `record` DROP COLUMN `caption`", change.Sql);
        Assert.Equal(0, provider.Ddl);
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.ExtraColumnExists = false;
            provider.CreateDefinition = CaptionWithIndex.Replace("  `caption` varchar(24) DEFAULT NULL,\n", "", StringComparison.Ordinal);
            if (drift) provider.CreateDefinition += " COMMENT='changed'";
        };

        Task<SchemaApplyResult> Apply() => service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation);
        if (drift)
            Assert.Equal(1, (await Assert.ThrowsAsync<SchemaApplyException>(Apply)).Result.AppliedStatements);
        else
        {
            Assert.True((await Apply()).Succeeded);
            var absent = await service.PreviewOperationAsync(scope, catalog);
            Assert.Empty(absent.Plan.Changes);
            Assert.Equal(0, (await service.ApplyOperationAsync(scope, catalog, absent.Plan.Id, absent.Confirmation)).AppliedStatements);
        }
        Assert.Equal(1, provider.Ddl);
        Assert.Equal(!drift, service.History.Last().Succeeded);
    }

    /// <summary>预览和确认都拦截依赖。外键或视图可在目标表定义保持原样时从其他对象新增。</summary>
    [Theory]
    [InlineData("foreignKey")]
    [InlineData("view")]
    [InlineData("checksDisabled")]
    public async Task Scoped_drop_rechecks_database_dependencies_after_preview(string dependency)
    {
        var provider = new RecordingProvider { TableExists = true, ExtraColumnExists = true, CreateDefinition = CaptionWithIndex };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = CatalogWithCaption();
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.DropColumn, "caption");
        var preview = await service.PreviewOperationAsync(scope, catalog);
        provider.ForeignKeyDependency = dependency == "foreignKey";
        provider.ViewDependency = dependency == "view";
        provider.ForeignKeyChecks = dependency == "checksDisabled" ? 0 : 1;

        await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope, catalog));
        var error = await Assert.ThrowsAsync<SchemaApplyException>(() =>
            service.ApplyOperationAsync(scope, catalog, preview.Plan.Id, preview.Confirmation));
        Assert.IsType<SchemaOperationRejectedException>(error.InnerException);
        Assert.Equal(0, error.Result.AppliedStatements);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(1, provider.Locks);
    }

    /// <summary>索引及 SQL 中的 CHECK 依赖与系统字段不得由物理单列操作隐式改变。</summary>
    [Fact]
    public async Task Scoped_drop_column_cannot_implicitly_remove_an_index_check_or_system_column()
    {
        var provider = new RecordingProvider { TableExists = true, ExtraColumnExists = true,
            CreateDefinition = CaptionWithIndex.Replace("  PRIMARY KEY", "  CONSTRAINT `length_check` CHECK (length(`caption`) < 4),\n  PRIMARY KEY", StringComparison.Ordinal) };
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = CatalogWithCaption();
        catalog.ConfigColumns.Add(new() { Id = "system", ConfigTableId = "table", ColumnName = "delete_no", LogicalType = "datetime" });
        var scope = new SchemaOperationScope("123", 1, 2, SchemaOperationKind.DropColumn, "caption");
        Assert.Contains("依赖", (await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope, catalog))).Message);
        Assert.Contains("索引", (await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope with { ObjectId = "value" }, catalog))).Message);
        Assert.Contains("系统", (await Assert.ThrowsAsync<SchemaOperationRejectedException>(() => service.PreviewOperationAsync(scope with { ObjectId = "system" }, catalog))).Message);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(0, provider.DropDependencyReads);
    }

    /// <summary>夹具指定业务列与系统、索引字段分开，保留同一真实规划器和结构核验。</summary>
    private static MetadataCatalog CatalogWithCaption()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Add(new() { Id = "caption", ConfigTableId = "table", ColumnName = "caption", LogicalType = "string", ColumnLength = "24" });
        return catalog;
    }
}
