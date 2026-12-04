using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>稀疏存储的固定祖先条件使用逻辑路径，完整包仍要求后台归属。</summary>
public sealed class NonRedundantCrossTableSparseGateTests
{
    /// <summary>根层物理槽可能为空，筛选应比对逻辑祖先，并且不放开未发布应用。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int64")]
    public async Task Fixed_ancestor_condition_uses_logical_path_and_preserves_package_scope(string type)
    {
        const string projectNamespace = "Example.SparseGate";
        var catalog = CrossTableReadTests.Catalog("sparse_gate", type, type);
        var source = catalog.ConfigTables.Single(table => table.Id == "2");
        source.IsRongyu = 0;
        catalog.ConfigColumns.Single(column => column.Id == "25").LogicalType = type;
        catalog.ConfigPages.Single(page => page.Id == "201").WhereSql += " AND country_id=" +
            (type == "string" ? "'9007199254742001'" : "9007199254742001");
        var plan = MetadataStoragePolicy.ForTable(catalog, source);
        Assert.Equal(new[] { "area_id", "country_id", "place_id" },
            plan.PhysicalColumns.Where(column => column.ColumnName is "country_id" or "area_id" or "place_id")
                .Select(column => column.ColumnName).Order(StringComparer.Ordinal));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-cross-sparse-gate");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Throws<InvalidOperationException>(() => new ApplicationPackager().Create(
                catalog, output, projectNamespace, NonRedundantApplicationFixture.Root()));
            Assert.False(Directory.Exists(output));

            RedundantMultiNameCacheTests.Published(catalog);
            var before = JsonSerializer.Serialize(catalog);
            var model = GenerationModel.Create(catalog, projectNamespace);
            var page = model.Tables.Single(table => table.Source.Id == "2").Pages.Single();
            Assert.Equal(new[] { "country_id" }, page.Condition!.CrossFields);
            Assert.Empty(GenerationCapabilityAudit.Collect(model));
            new FrontendPackager().Validate(catalog);
            new CSharpGenerator().Generate(catalog, output, projectNamespace);
            var code = await File.ReadAllTextAsync(Path.Combine(output, "Services/SparseGateSourceService.g.cs"));
            Assert.Contains("CrossConditionPlan201", code);
            Assert.Contains("9007199254742001", code);
            Assert.Equal(before, JsonSerializer.Serialize(catalog));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }
}
