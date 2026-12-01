using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Runtime;
using Xunit;

namespace Metarill.Generation.Tests;

[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class PointGenerationTests
{
    /// <summary>实际编译生成项目，调用原 CRUD 和导入服务，区分字段省略与清空。</summary>
    [Fact]
    public async Task Generated_point_crud_and_excel_share_the_wkt_contract()
    {
        var catalog = GeneratorTests.Catalog();
        AddPoint(catalog);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-point-generation");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            object Request(string operation, string json) => JsonSerializer.Deserialize(json,
                assembly.GetType("Example.GuardContract.Generated.DTOs.CustomerPage101" + operation + "Request", true)!, JsonDefaults.Options)!;

            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            var request = Request("Create", """{"name":"客户甲","location":"srid=4326;point (123.125 -40.5)"}""");
            var created = await Invoke(service, "Create101Async", request, null, run.Actor, CancellationToken.None);
            Assert.Equal("SRID=4326;POINT(123.125 -40.5)",
                JsonSerializer.SerializeToElement(created, JsonDefaults.Options).GetProperty("location").GetString());
            Assert.Throws<JsonException>(() => Request("Update", """{"id":"1","location":[1,2]}"""));

            var omitted = Request("Update", """{"id":"1","remark":"其他字段"}""");
            var cleared = Request("Update", """{"id":"1","location":null}""");
            var property = omitted.GetType().GetProperty("Location")!;
            Assert.False(Assert.IsType<Optional<string?>>(property.GetValue(omitted)).IsSpecified);
            var optional = Assert.IsType<Optional<string?>>(property.GetValue(cleared));
            Assert.True(optional.IsSpecified);
            Assert.Null(optional.Value);
            var updated = await Invoke(service, "Update101Async", cleared, null, run.Actor, CancellationToken.None);
            Assert.Equal(JsonValueKind.Null, JsonSerializer.SerializeToElement(updated, JsonDefaults.Options).GetProperty("location").ValueKind);

            var parsed = Assert.IsType<Dictionary<string, JsonElement>>(await Invoke(service, "ParseImport101Async",
                JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["名称"] = "导入", ["坐标"] = "point (.5 1e2)" }),
                null, run.Actor, CancellationToken.None));
            Assert.Equal("POINT(0.5 100)", parsed["location"].GetString());
            var error = await Assert.ThrowsAsync<PageImportException>(() => Invoke(service, "ParseImport101Async",
                JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["名称"] = "非法", ["坐标"] = "POINT(1,2)" }),
                null, run.Actor, CancellationToken.None));
            Assert.Equal(PageImportError.Point, error.Code);
            Assert.Equal("坐标", error.ColumnName);

            var views = Directory.EnumerateFiles(generated, "*.vue", SearchOption.AllDirectories).Select(File.ReadAllText).ToArray();
            Assert.Contains(views, source => source.Contains("<uni-easyinput") &&
                source.Contains("v-model='entity.location' maxlength='-1'"));
            Assert.Equal("POINT(1 2)", MetadataPageInitialValue.Parse(catalog.ConfigColumns[^1], " point(1 2) "));
        }
        finally
        {
            await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>非冗余页面的固定查询和 VO 使用同一坐标文本，原生几何字节不进入页面。</summary>
    [Fact]
    public async Task Nonredundant_point_projection_and_filter_are_generated()
    {
        var catalog = NonRedundantGeneratedFixture.Catalog("mt_point_nr");
        AddPoint(catalog);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-point-nonred");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var table = catalog.ConfigTables[0];
            var page = catalog.ConfigPages[0];
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.PointRead");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var name = GenerationModel.Pascal(table.TableName);
            var type = assembly.GetType("Example.PointRead.Generated.Services." + name + "Service", true)!;
            var service = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
            var read = type.GetMethod("ReadFilters" + page.Id, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic)!;
            var actor = new Metarill.Core.Security.RuntimeActor(8, "测试", true, catalog.YzProjectId, "1");
            var request = new PageRequest { ParentId = "71", Filters = new() { ["location"] = JsonSerializer.SerializeToElement("point (1 2)") } };
            var filters = Assert.IsType<List<FixedReadFilter>>(read.Invoke(service, [request, actor]));
            Assert.Contains(filters, filter => filter.Field == "location" && Equals(filter.Value, "POINT(1 2)"));

            var vo = assembly.GetType("Example.PointRead.Generated.VOs." + name + "Page" + page.Id + "Vo", true)!;
            var fromRow = vo.GetMethod("FromReadRow")!;
            var model = GenerationModel.Create(catalog, "Example.PointRead");
            var source = model.Tables.Single(candidate => candidate.Source.Id == table.Id);
            var projection = NonRedundantReadCompilation.ForPage(model, source, source.Pages.Single(candidate => candidate.Source.Id == page.Id));
            var row = projection.Outputs.ToDictionary(output => output.Storage, _ => (object?)null);
            row["id"] = 1L;
            row["location"] = "SRID=4326;POINT(123 -4)";
            var value = fromRow.Invoke(null, [row]);
            Assert.Equal("SRID=4326;POINT(123 -4)",
                JsonSerializer.SerializeToElement(value, vo, JsonDefaults.Options).GetProperty("location").GetString());
        }
        finally
        {
            await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>独立包须携带点值合同和适配器，部署端可以直接从包内编译。</summary>
    [Fact]
    public async Task Standalone_point_application_builds_from_its_own_sources()
    {
        var source = NonRedundantApplicationFixture.Root();
        var catalog = JsonSerializer.Deserialize<MetadataCatalog>(
            await File.ReadAllTextAsync(Path.Combine(source, "backend/metadata/demo.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        AddPoint(catalog);
        catalog.ConfigPages[0].Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-point-package");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "application");
            new ApplicationPackager().Create(catalog, output, "Example.PointApplication", source);
            Assert.True(File.Exists(Path.Combine(output, "src/Metarill.Core/Contracts/PointFieldValue.cs")));
            Assert.True(File.Exists(Path.Combine(output, "src/Metarill.Data/MySqlPointSql.cs")));
            var service = Assert.Single(Directory.EnumerateFiles(output, "DemoCustomerService.g.cs", SearchOption.AllDirectories));
            Assert.Contains("entity => entity.Location, key)", await File.ReadAllTextAsync(service));
            await NonRedundantApplicationFixture.BuildAsync(output, "restore");
            await NonRedundantApplicationFixture.BuildAsync(output, "build");
        }
        finally
        {
            await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    private static void AddPoint(MetadataCatalog catalog)
    {
        var table = catalog.ConfigTables[0];
        var page = catalog.ConfigPages[0];
        page.IsImport = 1;
        page.IsExport = 1;
        page.Extra["exportMethod"] = JsonSerializer.SerializeToElement("list");
        catalog.ConfigColumns.Add(new()
        {
            Id = "9900", ConfigTableId = table.Id, ColumnName = "location", Name = "坐标",
            LogicalType = "point", ColumnType = "point", YzProjectId = catalog.YzProjectId
        });
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "9901", ConfigPageId = page.Id, ConfigColumnId = "9900", IsEdit = 1, IsShow = 1,
            Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1), ["searchType"] = JsonSerializer.SerializeToElement("equal") },
            YzProjectId = catalog.YzProjectId
        });
    }

    private static async Task<object?> Invoke(object service, string method, params object?[] arguments)
    {
        try
        {
            var operation = (Task)service.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(service, arguments)!;
            await operation;
            return operation.GetType().GetProperty("Result")?.GetValue(operation);
        }
        catch (TargetInvocationException error) when (error.InnerException is { } inner)
        {
            ExceptionDispatchInfo.Capture(inner).Throw();
            throw;
        }
    }
}
