using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>固定逻辑父范围从元数据生成，原请求、隐式层位及物理守卫边界一起编译。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class NonRedundantCrossParentTests
{
    /// <summary>四种ID／父键组合的根、中、末级及双控件父范围均实际编译生成服务。</summary>
    [Theory][InlineData("string","string")][InlineData("string","int64")][InlineData("int64","string")][InlineData("int64","int64")]
    public async Task Logical_parents_compile_original_mutations_import_and_private_storage_proofs(string type,string parentType)
    {
        var catalog=Catalog("nr_parent",type,parentType);var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.CrossParent");Assert.NotEmpty(GenerationCapabilityAudit.Collect(model));foreach(var table in model.Tables)foreach(var page in table.Pages)if(table.Source.IsRongyu==0)_=NonRedundantReadCompilation.ForPage(model,table,page);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-parent-compile");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(output,"generated"),model.Namespace);var service=File.ReadAllText(Path.Combine(output,"generated/Services/NrParentSourceService.g.cs"));
            Assert.Contains("LogicalParentScope202",service);Assert.Contains("includeManaged:false",service);Assert.Contains("locking:true",service);Assert.Contains("VerifyLogicalParent202Async",service);
            var preparation=service[service.IndexOf("private IReadOnlyDictionary<string, object?> MutationScopeValues(",StringComparison.Ordinal)..service.IndexOf("private static readonly",service.IndexOf("private IReadOnlyDictionary<string, object?> MutationScopeValues(",StringComparison.Ordinal),StringComparison.Ordinal)];
            Assert.DoesNotContain("[\"country_id\"]",preparation);Assert.DoesNotContain("[\"area_id\"]",preparation);Assert.DoesNotContain("[\"place_id\"]",preparation);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(output);var generated=assembly.GetType(model.Namespace+".Generated.Services.NrParentSourceService")!;
            foreach(var page in new[]{"202","203","204","205"})foreach(var action in new[]{"Create","Update","Copy","Delete","Import"})Assert.NotNull(generated.GetMethods().SingleOrDefault(method=>method.Name==action+page+"Async"));
            Assert.Equal(before,JsonSerializer.Serialize(catalog));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>独立级联子页共用原物理和逻辑父键，写后核验继续绑定来源页的真实账号。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int64")]
    public async Task Mixed_parent_readback_verifies_account_before_notifying(string physicalType)
    {
        const string ns = "Example.MixedParentScope";
        const string entityName = "MixedParentScopeSource";
        const long parentId = 9007199254740993L, storeId = 9007199254740995L;
        var parent = parentId.ToString(CultureInfo.InvariantCulture);
        var catalog = Catalog("mixed_parent_scope", "int64", "int64", explicitAncestor: true);
        catalog.ConfigColumns.Single(column => column.Id == "28").LogicalType = "int64";
        catalog.ConfigColumns.AddRange([
            new() { Id = "9201", ConfigTableId = "2", ColumnName = "owner_country_id", LogicalType = physicalType, LinkConfigTableId = "3" },
            new() { Id = "9202", ConfigTableId = "2", ColumnName = "store_id", LogicalType = "int64" }
        ]);
        var child = catalog.ConfigPages.Single(page => page.Id == "202");
        child.WhereSql += " AND owner_country_id=@parent_id AND store_id=@current_store_id";
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(candidate => candidate.Source.Id == "2");
        var page = table.Pages.Single(candidate => candidate.Source.Id == child.Id);
        Assert.True(NonRedundantCrossParentCompilation.Enabled(model, table, page));
        Assert.Empty(SharedCrossTableCompilation.ForPage(model, table, page).Groups);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-mixed-parent-scope");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, ns);
            var code = await File.ReadAllTextAsync(Path.Combine(generated, "Services/MixedParentScopeSourceService.g.cs"));
            var updateStart = code.IndexOf("Update202Async(", StringComparison.Ordinal);
            Assert.True(updateStart >= 0);
            var verifyAt = code.IndexOf("await VerifyLogicalParent202Async(entity,actor,parentId,cancellationToken);", updateStart, StringComparison.Ordinal);
            var notifyAt = code.IndexOf("await NotifyMixedParentScopeSourceAsync(\"202\",", updateStart, StringComparison.Ordinal);
            Assert.True(verifyAt > updateStart && notifyAt > verifyAt);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor = new RuntimeActor(8, "混合父级范围", false, catalog.YzProjectId, "5") { StoreId = storeId };
            var project = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture);
            object owner = physicalType == "string" ? parent : parentId;
            using var runtime = new SharedExcelReadTransport(assembly, ns, entityName, pageId: "202", actor: actor, mysqlDialect: true);
            var entityType = assembly.GetType(ns + ".Generated.Entities." + entityName, true)!;
            var service = runtime.GeneratedService;
            var verify = service.GetType().GetMethod("VerifyLogicalParent202Async", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var logicalLocks = 0;
            runtime.AdditionalFixedPredicate = (type, sql, parameters) =>
            {
                Assert.Equal(entityType, type);
                Assert.StartsWith("EXISTS (SELECT 1", sql);
                Assert.Contains("`country_id`", sql);
                Assert.Contains("FOR UPDATE", sql);
                Assert.Equal(project, Assert.IsType<long>(parameters["mt_parent_0_project_number"]));
                Assert.Equal(parentId, Assert.IsType<long>(parameters["mt_parent_0_value"]));
                logicalLocks++;
                return row => Equals(type.GetProperty("CountryId")!.GetValue(row), parentId);
            };
            var stored = new Dictionary<string, object?>
            {
                ["Id"] = 51L, ["YzProjectId"] = project, ["CountryId"] = parentId,
                ["OwnerCountryId"] = owner, ["StoreId"] = storeId, ["Status"] = 2
            };
            runtime.Add(entityName, stored);
            runtime.Add(entityName, new Dictionary<string, object?>(stored) { ["Id"] = 52L, ["StoreId"] = storeId + 1 });
            runtime.Add(entityName, new Dictionary<string, object?>(stored) { ["Id"] = 53L, ["OwnerCountryId"] =
                physicalType == "string" ? (parentId + 1).ToString(CultureInfo.InvariantCulture) : parentId + 1 });
            runtime.Add(entityName, new Dictionary<string, object?>(stored) { ["Id"] = 54L, ["CountryId"] = parentId + 1 });
            runtime.Add(entityName, new Dictionary<string, object?>(stored) { ["Id"] = 55L, ["DeleteNo"] = new DateTime(2026, 12, 4) });

            Task Check(long id, RuntimeActor identity) => runtime.Session.InTransactionAsync(async () =>
            {
                var expected = Activator.CreateInstance(entityType)!;
                foreach (var (field, value) in stored) entityType.GetProperty(field)!.SetValue(expected, value);
                entityType.GetProperty("Id")!.SetValue(expected, id);
                await (Task)verify.Invoke(service, [expected, identity, parent, CancellationToken.None])!;
                return true;
            });

            await Check(51, actor);
            foreach (var id in new[] { 53L, 54L, 55L, 52L })
            {
                var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Check(id, actor));
                Assert.Contains("跨表逻辑父归属或实际稀疏存储发生变化", failure.Message);
            }
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Check(51, actor with { StoreId = null }));
            Assert.Equal(5, logicalLocks);
            Assert.Equal(1, runtime.Transport.Commits);
            Assert.Equal(5, runtime.Transport.Rollbacks);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }
    /// <summary>BackendOnly包携带真实运行时，Full仍按未完成的前端／非空路径边界拒绝。</summary>
    [Fact]
    public async Task Backend_package_builds_parent_mutations_with_its_own_runtime()
    {
        var catalog=Catalog("nr_parent_pkg","int64","string",true);var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-parent-package");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try{new ApplicationPackager().Create(catalog,output,"Example.CrossParentPackage",NonRedundantApplicationFixture.Root(),ApplicationPackageMode.BackendOnly);foreach(var action in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,action);Assert.Throws<InvalidOperationException>(()=>new ApplicationPackager().Create(catalog,output+"-full","Example.CrossParentFull",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output+"-full"));}
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }
    /// <summary>原201页之外增加原主子页面父条件，页面字段与交互元数据保持原副本。</summary>
    internal static MetadataCatalog Catalog(string prefix,string type,string parentType,bool explicitAncestor=false,bool physicalDelete=false)
    {
        var catalog=NonRedundantCrossTableExcelTests.Catalog(prefix,type,parentType,explicitAncestor);var original=catalog.ConfigPages.Single(page=>page.Id=="201");original.IsNew=1;original.IsSave=1;original.IsCopy=1;original.IsDelete=1;
        foreach(var (id,condition) in new[]{("202","country_id=@parent_id"),("203","area_id=@parent_id"),("204","place_id=@parent_id"),("205","country_id=@parent_id AND secondary_country_id=@parent_id")})
        {
            var copy=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(original))!;copy.Id=id;copy.WhereSql+=" AND "+condition;catalog.ConfigPages.Add(copy);
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201").ToArray()){var clone=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;clone.Id=id+field.Id;clone.ConfigPageId=id;catalog.ConfigPageColumns.Add(clone);}
        }
        if(physicalDelete){var deleted=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="delete_no");catalog.ConfigColumns.Remove(deleted);catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==deleted.Id);}return catalog;
    }
}
