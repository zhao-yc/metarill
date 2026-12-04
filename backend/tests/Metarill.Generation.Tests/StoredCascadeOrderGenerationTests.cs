using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Testing;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>字典已落库的联接副本可以独立排序，原路径名称和维护仍取显示字段。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class StoredCascadeOrderGenerationTests
{
    [Theory]
    [InlineData(false, true, 0)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 0)]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 0)]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 0)]
    [InlineData(true, false, 1)]
    public async Task Published_cascade_orders_by_a_stored_join_without_replacing_the_label(bool selfTree, bool global, int storage)
    {
        const string projectNamespace = "Example.StoredCascadeOrder";
        var catalog = GlobalCrossCachedTargetFixture.Create(storage, 0, "string", "int64");
        var target = catalog.ConfigTables.Single(table => table.Id == "1");
        var source = catalog.ConfigColumns.Single(column => column.Id == "334");
        catalog.ConfigColumns.Add(new() { Id = "115", ConfigTableId = "1", YzProjectId = "100", ColumnName = "name", LogicalType = "string" });
        catalog.ConfigPageColumns.Add(new() { Id = "10_115", ConfigPageId = "10", ConfigColumnId = "115", YzProjectId = "100", IsShow = 1 });
        if (!global)
        {
            foreach (var dictionary in catalog.ConfigTables.Where(table => table.Id is "1" or "2"))
            {
                dictionary.Extra.Remove("scopeKind");
                catalog.ConfigColumns.Add(new() { Id = dictionary.Id + "03", ConfigTableId = dictionary.Id,
                    YzProjectId = "100", ColumnName = "yz_project_id", LogicalType = "int64" });
                catalog.ConfigPages.Single(page => page.ConfigTableId == dictionary.Id).WhereSql += " AND yz_project_id=@current_yz_project_id";
            }
        }

        if (selfTree)
        {
            source.ControlDetail = """
                {"sourceMode":"selfTree","selfTree":{"table":"cached_global","nameField":"name",
                "parentField":"parent_node_id","orderBy":"lookupName DESC, id ASC"}}
                """;
            source.LinkConfigTableId = target.Id;
            catalog.ConfigColumns.Add(new() { Id = "116", ConfigTableId = "1", YzProjectId = "100",
                ColumnName = "parent_node_id", LogicalType = "int64", LinkConfigTableId = "1" });
            catalog.ConfigPageColumns.Add(new() { Id = "10_116", ConfigPageId = "10", ConfigColumnId = "116", YzProjectId = "100", IsShow = 1 });
        }
        else
        {
            var settings = JsonNode.Parse(source.ControlDetail)!;
            settings["levels"]![0]!["nameField"] = "name";
            settings["levels"]![0]!["orderBy"] = "lookupName DESC, id ASC";
            source.ControlDetail = settings.ToJsonString();
        }

        var model = GenerationModel.Create(catalog, projectNamespace);
        var owner = model.Tables.Single(table => table.Source.Id == "3");
        var page = Assert.Single(owner.Pages);
        var control = owner.Columns.Single(column => column.Source.Id == source.Id);
        if (selfTree)
        {
            var result = CascadeTreeReadCompilation.Resolve(model, owner, page, control);
            Assert.True(result.Definition is not null, result.Reason);
            Assert.False(result.Definition.DerivedOrder);
            Assert.Equal("name", result.Definition.Name.Source.ColumnName);
        }
        else
        {
            var result = CrossTableReadCompilation.Resolve(model, owner, page, control);
            Assert.True(result.Definition is not null, result.Reason);
            var level = result.Definition.Levels[0];
            Assert.False(level.DerivedOrder);
            Assert.Equal("name", level.Name.Source.ColumnName);
        }
        Assert.True(MetadataStoragePolicy.ForTable(catalog, target).IsPhysical(catalog.ConfigColumns.Single(column => column.Id == "114")));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-stored-cascade-order");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, projectNamespace);
            var code = await File.ReadAllTextAsync(Path.Combine(output, "Services/CrossConsumerService.g.cs"));
            Assert.Contains(".OrderByDescending(row=>row.LookupName).OrderBy(row=>row.Id)", code);
            Assert.Contains("Name=row.Name", code);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(projectNamespace + ".Generated.Services.CrossConsumerService", throwOnError: true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }
}
