using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed partial class DescendingIndexSchemaTests
{
    /// <summary>物理库尚未变动时，整库和单表确认都必须识别已经修改的目标配置。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("table")]
    public async Task Project_schema_confirmation_rejects_metadata_drift_before_ddl(string? tableId)
    {
        var provider = new RecordingProvider();
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        var plan = await service.PreviewProjectAsync(catalog, tableId);
        var change = Assert.Single(plan.Changes);
        Assert.Equal("createTable", change.Kind);
        provider.ApplyDdl = _ => provider.TableExists = true;
        var field = catalog.ConfigColumns.Single(column => column.Id == "value");
        field.ColumnLength = "80";
        var reads = 0;
        Task<SchemaApplyResult> Apply() => service.ApplyProjectAsync(catalog.YzProjectId, plan, (selected, _) =>
        {
            reads++;
            Assert.Equal(tableId, selected);
            return Task.FromResult(catalog);
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(Apply);
        Assert.Contains("配置结构在预览后发生变化", error.Message);
        field.ColumnLength = "64";
        await Assert.ThrowsAsync<InvalidOperationException>(Apply);
        Assert.Equal(1, reads);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(0, provider.Locks);
    }

    /// <summary>原配置范围来自计划存储，只有领取成功的一次确认能读取最新配置并进入执行。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("table")]
    public async Task Project_schema_confirmation_preserves_valid_ddl_and_consumes_plan_once(string? tableId)
    {
        var provider = new RecordingProvider();
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        var plan = await service.PreviewProjectAsync(catalog, tableId);
        var change = Assert.Single(plan.Changes);
        provider.ApplyDdl = sql =>
        {
            Assert.Equal(change.Sql, sql);
            provider.TableExists = true;
        };

        var checkedMetadata = new TaskCompletionSource<MetadataCatalog>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        Task<MetadataCatalog> Read(string? selected, CancellationToken _)
        {
            reads++;
            Assert.Equal(tableId, selected);
            return checkedMetadata.Task;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyProjectAsync("456", plan, Read));
        Assert.Equal(0, reads);
        var applying = service.ApplyProjectAsync(catalog.YzProjectId, plan, Read);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyProjectAsync(catalog.YzProjectId, plan, Read));
        Assert.Equal(1, reads);
        Assert.Equal(0, provider.Ddl);
        catalog.ConfigTables[0].Name = "仅改变展示名称";
        checkedMetadata.SetResult(catalog);
        var result = await applying;
        Assert.Equal(plan.Id, result.PlanId);
        Assert.Equal(1, result.AppliedStatements);
        Assert.True(result.Succeeded);
        Assert.Equal(1, provider.Ddl);
    }

    /// <summary>被篡改的网页计划在读取配置前拒绝；普通内部计划不进入网页确认。</summary>
    [Fact]
    public async Task Project_schema_confirmation_checks_plan_signature_and_origin()
    {
        var provider = new RecordingProvider();
        using var session = Session(provider);
        var service = new SchemaService(session);
        var catalog = Catalog();
        var plan = await service.PreviewProjectAsync(catalog, "table");
        var internalPlan = await service.PreviewAsync(catalog);
        Task<MetadataCatalog> Read(string? _, CancellationToken token) =>
            throw new InvalidOperationException("测试不允许读取配置。");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyProjectAsync(catalog.YzProjectId, plan with { DesiredFingerprint = "modified" }, Read));
        Assert.Contains("预览计划被修改", error.Message);
        error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyProjectAsync(catalog.YzProjectId, internalPlan, Read));
        Assert.Contains("不属于当前项目预览", error.Message);
        Assert.Equal(0, provider.Ddl);
        Assert.Equal(0, provider.Locks);
    }
}
