using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Testing;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>旧模式标记在存储、生成服务和原组件中使用同一个实际级联。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class LegacyCascadeModeGenerationTests
{
    [Theory]
    [InlineData(true, null, 0)]
    [InlineData(true, "  ", 1)]
    [InlineData(true, "legacy", 0)]
    [InlineData(false, null, 0)]
    [InlineData(false, "legacy", 1)]
    public async Task Legacy_cascade_mode_publishes_the_actual_tree_or_cross_path(bool selfTree, string? mode, int storage)
    {
        const string projectNamespace = "Example.LegacyCascadeMode";
        var catalog = selfTree
            ? RedundantMultiNameCacheTests.Published(CascadeTreeReadTests.Catalog())
            : GlobalCrossCachedTargetFixture.Create(storage, 0, "string", "int64");
        var control = catalog.ConfigColumns.Single(column => column.Id == (selfTree ? "25" : "334"));
        var source = catalog.ConfigTables.Single(table => table.Id == control.ConfigTableId);
        source.IsRongyu = storage;
        var definition = JsonNode.Parse(control.ControlDetail)!.AsObject();
        definition["sourceMode"] = selfTree ? "selfTree" : "crossTable";
        var explicitDetail = definition.ToJsonString();
        definition["sourceMode"] = mode;
        // 跨表原配置可能还保留一个未启用的自树草稿，实际层级始终优先。
        if (!selfTree)
            definition["selfTree"] = new JsonObject { ["table"] = "lookup" };
        control.ControlDetail = definition.ToJsonString();
        var before = JsonSerializer.Serialize(catalog);

        var model = GenerationModel.Create(catalog, projectNamespace);
        var table = model.Tables.Single(table => table.Source.Id == source.Id);
        var page = Assert.Single(table.Pages);
        var field = table.Columns.Single(column => column.Source.Id == control.Id);
        if (selfTree)
            Assert.NotNull(CascadeTreeWriteCompilation.Resolve(model, table, page, field).Definition);
        else
            Assert.NotNull(CrossTableWriteCompilation.Resolve(model, table, page, field).Definition);
        Assert.Equal(selfTree ? "selfTree" : "crossTable",
            CrossTableFrontendProof.ComponentDefinition(JsonSerializer.SerializeToElement(definition)).GetProperty("sourceMode").GetString());
        if (!selfTree)
        {
            var overlay = JsonNode.Parse(explicitDetail)!.AsObject();
            overlay["selfTree"] = definition["selfTree"]!.DeepClone();
            Assert.True(CrossTableStorageColumns.KeepsDefinition(control.ControlDetail, overlay.ToJsonString()));
        }

        new FrontendPackager().Validate(catalog);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-legacy-cascade-mode");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), projectNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(projectNamespace + ".Generated.Services." +
                (selfTree ? "CascadeSourceService" : "CrossConsumerService"), throwOnError: true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.Equal(before, JsonSerializer.Serialize(catalog));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }
}
