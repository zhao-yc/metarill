using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>非冗余多选以物理ID数组存储，生成VO和名称筛选沿原接口；不修改页面或名称缓存。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class NonRedundantMultiSelectionTests
{
    /// <summary>真实生成并编译，名称不进入请求／物理列，固定筛选在SQL分页之前处理。</summary>
    [Theory]
    [InlineData(false,false)][InlineData(true,false)][InlineData(false,true)][InlineData(true,true)]
    public async Task Generates_nonredundant_multi_without_persisting_names(bool searchable,bool automatic)
    {
        var catalog=Catalog();if(automatic){catalog.ConfigColumns.RemoveAll(column=>column.Id=="27");catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="27");}if(searchable)catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-nonred-multi");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.NonRedMulti");
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var entity=assembly.GetType("Example.NonRedMulti.Generated.Entities.RelationSource",true)!;
            var names=entity.GetProperty("TargetNames");if(automatic)Assert.Null(names);else{var column=Assert.IsType<FreeSql.DataAnnotations.ColumnAttribute>(names!.GetCustomAttribute<FreeSql.DataAnnotations.ColumnAttribute>());Assert.True(column.IsIgnore);}
            var vo=assembly.GetType("Example.NonRedMulti.Generated.VOs.RelationSourcePage201Vo")??assembly.GetTypes().Single(type=>type.Name=="RelationSourcePage201Vo");
            Assert.Equal(typeof(JsonElement?),vo.GetProperty("TargetNames")!.PropertyType);Assert.Equal(typeof(JsonElement?),vo.GetProperty("TargetIds")!.PropertyType);
            var request=assembly.GetTypes().Single(type=>type.Name=="RelationSourcePage201CreateRequest");Assert.Null(request.GetProperty("TargetNames"));
            var source=File.ReadAllText(Path.Combine(directory,"generated/Services/RelationSourceService.g.cs"));
            Assert.DoesNotContain("entity.TargetNames =",source);
            // 同父条件由固定计划执行，保存仍必须走事务内当前读。
            Assert.Contains("CurrentRowsAsync(MultiDerivedPlan201_25.BindAccount(actor)",source);
            Assert.DoesNotContain("target_names",MetadataStoragePolicy.ForTable(catalog,catalog.ConfigTables.Single(table=>table.Id=="2")).PhysicalColumns.Select(field=>field.ColumnName));
            await RunOriginalVueProbe(Path.Combine(directory,"generated"));
            if(searchable)
            {
                var service=assembly.GetTypes().Single(type=>type.Name=="RelationSourceService");
                var filters=(IReadOnlyList<FixedReadFilter>)service.GetMethod("ReadFilters201",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[new PageRequest{ParentId="71",Filters=new(){{"targetNames",JsonSerializer.SerializeToElement("中文_%!引号'")}}},new RuntimeActor(1,"多选合同",false,"54","5")])!;
                var filter=Assert.Single(filters,item=>item.Field=="target_names");Assert.Equal(FixedReadComparison.JsonArrayAnyContains,filter.Comparison);Assert.Equal("中文_%!引号'",filter.Value);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>原多选配置简称后保留同一个名称数组，筛选和 Excel 一起编译。</summary>
    [Theory]
    [InlineData(false, 1, "string", "string")]
    [InlineData(true, 0, "string", "string")]
    [InlineData(false, 1, "int64", "string")]
    [InlineData(true, 0, "date", "string")]
    [InlineData(false, 1, "string", "decimal")]
    [InlineData(true, 0, "string", "time")]
    [InlineData(false, 0, "string", "string", "baseline")]
    [InlineData(false, 0, "string", "string", "display")]
    [InlineData(true, 0, "string", "decimal", "display")]
    [InlineData(false, 1, "string", "string", "", true)]
    [InlineData(true, 0, "string", "string", "display", true)]
    public async Task Multi_page_override_keeps_the_original_name_array(bool automatic,int targetStorage,
        string baselineType,string displayType,string derived="",bool legacyNameCase=false)
    {
        var catalog=derived.Length==0?Catalog():DerivedLabelCatalog(derived);
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=targetStorage;
        catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="name").LogicalType=baselineType;
        if(automatic)
        {
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="27");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="27");
        }
        var display=new ColumnMetadata{Id="39",ConfigTableId="3",ColumnName="short_name",Name="简称",LogicalType=displayType,
            ColumnLength=displayType=="string"?"100":""};
        if(derived=="display")
        {
            catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",ColumnName="reference_code",LogicalType=displayType});
            display.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            display.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.reference_code");
        }
        catalog.ConfigColumns.Add(display);
        catalog.ConfigPageColumns.Add(new(){Id="3009",ConfigPageId="301",ConfigColumnId="39",IsShow=1});
        var settings=catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25");
        settings.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        settings.Extra["controlDetail"]=JsonSerializer.SerializeToElement(legacyNameCase
            ? """{"nameField":"SHORT_NAME"}""" : """{"nameField":"short_name"}""");
        if(legacyNameCase)
        {
            var relationColumn=catalog.ConfigColumns.Single(column=>column.Id=="25");
            var definition=JsonNode.Parse(relationColumn.ControlDetail)!.AsObject();
            definition["nameField"]="NAME";
            relationColumn.ControlDetail=definition.ToJsonString();
        }
        var source=catalog.ConfigPages.Single(page=>page.Id=="201");source.IsImport=1;source.IsExport=1;
        if(automatic)
        {
            source.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            source.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        }
        if(catalog.YzAdminTypes.Count==0)catalog.YzAdminTypes.Add(new(){Id="5",Name="多选后台",YzProjectId=catalog.YzProjectId});
        foreach(var page in catalog.ConfigPages)page.YzAdminTypeId="5";
        catalog.ConfigMenus.Add(new(){Id="9001",Name="来源",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",
            Kind="GENERATED_PAGE",ConfigPageId="201"});
        foreach(var record in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns).Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))
            record.YzProjectId=catalog.YzProjectId;
        var model=GenerationModel.Create(catalog,"Example.MultiPageLabel");
        var table=model.Tables.Single(table=>table.Source.Id=="2");var pageModel=table.Pages.Single();
        var relation=MultiSelectCompilation.Resolve(model,table,pageModel,table.Columns.Single(column=>column.Source.Id=="25"));
        Assert.True(relation.Definition is not null,relation.Reason);
        var filters=SelectionNameFilterCompilation.ForPage(model,table,pageModel);
        Assert.Empty(filters.Gaps);
        var filter=Assert.Single(filters.Bindings);
        Assert.Equal("targetNames",filter.FilterKey);
        Assert.Equal(SelectionNameFilterKind.JoinedJsonArrayAnyLike,filter.Kind);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-multi-page-label");var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,model.Namespace);
            var detail=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/relation_source-detail-201.vue"));
            Assert.Contains("selected-name-field=\"shortName\"",detail);
            Assert.Contains("selectedNames=\"entity.targetNames\"",detail);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/RelationSourceService.g.cs"));
            Assert.Contains("target_names", service);
            Assert.Contains("new(\"short_name\",FixedReadComparison.Equal",service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var serviceType=assembly.GetType("Example.MultiPageLabel.Generated.Services.RelationSourceService",true)!;
            var plan=Assert.IsType<NonRedundantReadPlan>(
                serviceType.GetField("MultiDerivedPlan201_25",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
            Assert.Equal(displayType,plan.OutputTypes["short_name"]);
            if(derived=="display")
            {
                var read=Assert.IsType<NonRedundantReadPlan>(
                    serviceType.GetField("ReadPlan201",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(read)!;
                var filtersByColumn=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(mysql.GetType()
                    .GetProperty("ArrayNamePredicates",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(mysql));
                Assert.Contains("`reference_code`",filtersByColumn["target_names"]);
            }
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),
                model.Namespace,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
            Assert.True(package.FrontendIncluded);
            if(derived=="display")
            {
                var published=catalog.ConfigPageColumns.Single(field=>field.Id=="3009");
                published.IsShow=0;
                published.IsEdit=0;
                Assert.Throws<InvalidOperationException>(()=>NonRedundantReads.CompileProjectPage(catalog,"2",["target_names"],
                    [],[],[],[new("25","201","301",true)]));
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }

    /// <summary>表级只显示 ID 时，名称页仍使用同一字典的实际字段，另外一页继续显示 ID。</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, true)]
    public async Task Multi_named_page_can_override_table_primary_key(bool nonRedundant, bool automatic, bool derived, bool legacyId = false)
    {
        var catalog = derived ? DerivedLabelCatalog("baseline") : Catalog();
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = nonRedundant ? 0 : 1;
        catalog.ConfigTables.Single(table => table.Id == "3").IsRongyu = derived ? 0 : 1;
        var relation = catalog.ConfigColumns.Single(column => column.Id == "25");
        relation.ControlDetail = legacyId
            ? """{"pageId":"301","nameField":" \tID\r "}"""
            : """{"pageId":"301","nameField":"id"}""";
        if (automatic)
        {
            catalog.ConfigColumns.RemoveAll(column => column.Id == "27");
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "27");
        }
        else
        {
            var names = catalog.ConfigColumns.Single(column => column.Id == "27");
            names.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
            names.Extra["columnFullName"] = JsonSerializer.SerializeToElement("target.name");
        }

        var namedPage = catalog.ConfigPages.Single(page => page.Id == "201");
        namedPage.IsImport = namedPage.IsExport = 1;
        var idPage = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(namedPage))!;
        idPage.Id = "203";
        idPage.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        idPage.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
        catalog.ConfigPages.Add(idPage);
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == namedPage.Id).ToArray())
        {
            var sibling = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            sibling.Id = "id_" + field.Id;
            sibling.ConfigPageId = idPage.Id;
            sibling.Extra.Remove("controlDetail");
            catalog.ConfigPageColumns.Add(sibling);
            if (field.ConfigColumnId != relation.Id) continue;
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"nameField":"name"}""");
            field.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
            sibling.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        }
        if (!derived) RedundantMultiNameCacheTests.Published(catalog);

        const string projectNamespace = "Example.MultiNamedPage";
        var model = GenerationModel.Create(catalog, projectNamespace);
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var ids = source.Columns.Single(column => column.Source.Id == relation.Id);
        var withNames = source.Pages.Single(page => page.Source.Id == "201");
        var withIds = source.Pages.Single(page => page.Source.Id == "203");
        var nameDefinition = MultiSelectCompilation.Resolve(model, source, withNames, ids);
        Assert.True(nameDefinition.Definition?.Names?.JsonName == "targetNames", nameDefinition.Reason);
        var idDefinition = MultiSelectCompilation.Resolve(model, source, withIds, ids);
        Assert.True(idDefinition.Definition?.Name.IsId == true, idDefinition.Reason);
        Assert.DoesNotContain(withIds.Readable, column => column.JsonName == "targetNames");
        Assert.Contains(SelectionNameFilterCompilation.ForPage(model, source, withNames).Bindings,
            binding => binding.FilterKey == "targetNames");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-multi-named-page");
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(root, "generated");
            new CSharpGenerator().Generate(catalog, output, projectNamespace);
            var front = Path.Combine(output, "frontend/pages/yzp");
            var namesDetail = File.ReadAllText(Path.Combine(front, "relation_source-detail-201.vue"));
            var idsDetail = File.ReadAllText(Path.Combine(front, "relation_source-detail-203.vue"));
            Assert.Contains("selected-name-field=\"name\"", namesDetail);
            Assert.Contains("selectedNames=\"entity.targetNames\"", namesDetail);
            Assert.Contains("selected-name-field=\"id\"", idsDetail);
            Assert.Contains("selectedNames=\"entity.targetIds\"", idsDetail);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            Assert.NotNull(assembly.GetTypes().Single(type => type.Name == "RelationSourcePage201Vo").GetProperty("TargetNames"));
            Assert.Null(assembly.GetTypes().Single(type => type.Name == "RelationSourcePage203Vo").GetProperty("TargetNames"));
            var service = assembly.GetTypes().Single(type => type.Name == "RelationSourceService");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
            Assert.NotNull(service.GetMethod("Import203Async"));
            Assert.NotNull(service.GetMethod("Export203Async"));
            if (nonRedundant)
            {
                var read = Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan201", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                var mysql = typeof(NonRedundantReadPlan).GetProperty("MySql", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(read)!;
                var predicates = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(mysql.GetType()
                    .GetProperty("ArrayNamePredicates", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(mysql));
                Assert.Contains("`name`", predicates["target_names"]);
                Assert.Contains(derived ? "`relation_company`" : "`relation_target`", predicates["target_names"]);
            }
            else
            {
                var cache = Assert.Single(MultiNameWriteCompilation.ForTable(model, source));
                Assert.Equal("target_names", cache.Cache.Source.ColumnName);
                Assert.Equal("name", cache.Value.Source.ColumnName);
                DatabaseCheckboxGenerationTests.AssertTargetNameMaintenance(assembly);
                var generated = File.ReadAllText(Path.Combine(output, "Services/RelationSourceService.g.cs"));
                var start = generated.IndexOf("private async Task ValidateMulti203_25Async", StringComparison.Ordinal);
                Assert.True(start >= 0);
                var save = generated[start..generated.IndexOf("\n    }", start, StringComparison.Ordinal)];
                Assert.Contains("selected.Select(id => names[id])", save);
                Assert.Contains("MultiCachePlan203_25_0.BindAccount(actor)", save);
                Assert.Contains("Value<string?>(row,\"name\")", save);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(root, boundary); }

        if (nonRedundant && !automatic && !derived)
        {
            // 数据层单独拒绝隐藏的字典名称，即使有精简包中的固定绑定。
            var label = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "301" && field.ConfigColumnId == "32");
            label.IsShow = label.IsEdit = 0;
            label.Extra.Remove("isInGrid");
            label.Extra.Remove("isInEdit");
            Assert.Throws<InvalidOperationException>(() => NonRedundantReads.CompileProjectPage(catalog, "2", ["target_names"],
                [], [], [], [new("25", "201", "301", nameDefinition.Definition!.UsesTargetPageScope)]));
        }
        if (!nonRedundant && !derived)
        {
            // 共用物理副本的另一页不得把当前锁读切到不同字典。
            var dictionary = catalog.ConfigPages.Single(page => page.Id == "301");
            dictionary.WhereSql = "";
            var narrower = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(dictionary))!;
            narrower.Id = "303";
            narrower.WhereSql = "name LIKE '审定%'";
            catalog.ConfigPages.Add(narrower);
            foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == dictionary.Id).ToArray())
            {
                var copy = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                copy.Id = "303_" + field.Id;
                copy.ConfigPageId = narrower.Id;
                catalog.ConfigPageColumns.Add(copy);
            }
            catalog.ConfigPageColumns.Single(field => field.ConfigPageId == idPage.Id && field.ConfigColumnId == relation.Id)
                .Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"pageId":"303"}""");
            var failure = Assert.Throws<InvalidOperationException>(() => GenerationModel.Create(catalog, projectNamespace));
            Assert.Contains("同一固定字典页", failure.Message);
        }
    }

    /// <summary>复用原固定联接字典，分别把联接字段放在表级名称或页级显示。</summary>
    private static MetadataCatalog DerivedLabelCatalog(string derived)
    {
        var catalog=DerivedMultiNamesTests.Catalog("relation",false);
        catalog.ConfigPages.RemoveAll(page=>page.Id=="202");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="202");
        if(derived=="display")
        {
            var baseline=catalog.ConfigColumns.Single(column=>column.Id=="32");
            baseline.Extra.Remove("isJoinColumn");
            baseline.Extra.Remove("columnFullName");
        }
        return catalog;
    }

    /// <summary>实际编译挂载原Vue模板，验证确认/取消/长ID和只读迟到；不是浏览器验收。</summary>
    private static async Task RunOriginalVueProbe(string output,[System.Runtime.CompilerServices.CallerFilePath]string source="")
    {
        var start=new System.Diagnostics.ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true,StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(source)!,"GeneratedMultiSelectVueProbe.mjs"));start.ArgumentList.Add(output);
        using var process=System.Diagnostics.Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));try{await process.WaitForExitAsync(timeout.Token);}catch(Exception error){await SharedSourceBuildGate.StopOwnProcessAsync(process,stdout,stderr,error);throw;}Assert.True(process.ExitCode==0,await stdout+await stderr);
    }
    /// <summary>正式FullApplication装配并从包内基础源码构建，不能只让仓库引用构建通过。</summary>
    [Theory]
    [InlineData(false,false)][InlineData(true,false)][InlineData(true,true)]
    public async Task Full_multi_application_builds_with_explicit_or_automatic_names(bool automatic,bool independentParent)
    {
        var catalog=Catalog();if(automatic){catalog.ConfigColumns.RemoveAll(column=>column.Id=="27");catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="27");}
        foreach(var record in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns).Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))record.YzProjectId=catalog.YzProjectId;
        catalog.YzAdminTypes.Add(new(){Id="5",Name="多选后台",YzProjectId=catalog.YzProjectId});foreach(var page in catalog.ConfigPages)page.YzAdminTypeId="5";
        catalog.ConfigMenus.Add(new(){Id="9001",Name="来源",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",Kind="GENERATED_PAGE",ConfigPageId="201"});
        var pageSource=catalog.ConfigPages.Single(page=>page.Id=="201");pageSource.IsImport=1;pageSource.IsExport=1;
        if(independentParent)
        {
            pageSource.WhereSql="yz_project_id=@current_yz_project_id";
            pageSource.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            catalog.ConfigPageColumns.Add(new(){Id="2004",ConfigPageId="201",ConfigColumnId="26",IsShow=1,IsEdit=1,
                YzProjectId=catalog.YzProjectId});
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-nonred-multi-package");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");
        try
        {
            Assert.Empty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,"Example.MultiApplication")));
            var package=new ApplicationPackager().Create(catalog,output,"Example.MultiApplication",NonRedundantApplicationFixture.Root());Assert.True(package.FrontendIncluded);
            var service=await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/Services/RelationSourceService.g.cs"));
            Assert.Contains("originalCandidateValues.TargetIds",service);
            Assert.Contains("originalCandidateValues.ParentId",service);
            if(independentParent)
            {
                Assert.Contains("if (creating || submitted.Contains(\"target_ids\") || submitted.Contains(\"parent_id\")) await ValidateMulti201_25Async",service);
                Assert.Matches(@"await Update201(?:Core)?Async\(update,",service);
            }
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(output,"src/Metarill.Data/Queries/MySqlNonRedundantReadPlan.cs")),await File.ReadAllBytesAsync(Path.Combine(NonRedundantApplicationFixture.Root(),"backend/src/Metarill.Data/Queries/MySqlNonRedundantReadPlan.cs")));
            using var capabilities=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/generation-capabilities.json")));var subset=Assert.Single(capabilities.RootElement.GetProperty("supportedControlSubsets").EnumerateArray());Assert.Equal("nonRedundant",subset.GetProperty("storageMode").GetString());Assert.True(subset.GetProperty("nonRedundantSupported").GetBoolean());Assert.False(subset.GetProperty("renamePropagationSupported").GetBoolean());
            var handwritten=Path.Combine(output,"backend/generated/Services/RelationSourceService.cs");await File.AppendAllTextAsync(handwritten,"\n// 非冗余多选包手写保护标记。\n");var bytes=await File.ReadAllBytesAsync(handwritten);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(catalog,candidate,"Example.MultiApplication",NonRedundantApplicationFixture.Root());
            var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(bytes,await File.ReadAllBytesAsync(handwritten));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>借用其它关系路径／真实物理名称列必须拒绝，不能将旧名称继续持久化或串目标。</summary>
    [Theory]
    [InlineData("physical")][InlineData("wrongPath")][InlineData("credential")][InlineData("nameOverride")][InlineData("targetOverride")]
    public void Rejects_unproven_names_before_writing(string scenario)
    {
        var catalog=Catalog();var names=catalog.ConfigColumns.Single(column=>column.Id=="27");
        if(scenario=="physical")names.Extra.Clear();
        if(scenario=="wrongPath")names.Extra["columnFullName"]=JsonSerializer.SerializeToElement("parent.name");
        if(scenario=="credential")catalog.ConfigColumns.Single(column=>column.Id=="32").ColumnName="password";
        if(scenario=="nameOverride")
        {
            // 合法的物理文本已支持覆盖，未在目标页发布的文本仍必须拒绝生成。
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="301"&&field.ConfigColumnId=="35");
            catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"nameField\":\"alias\"}");
        }
        if(scenario=="targetOverride"){catalog.ConfigColumns.Single(column=>column.Id=="25").LinkConfigTableId="";catalog.ConfigPages.Single(page=>page.Id=="101").Extra["type"]=JsonSerializer.SerializeToElement(2);catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"pageId\":\"101\"}");}
        var output=Path.Combine(Path.GetTempPath(),"metarill-nonred-multi-reject",Guid.NewGuid().ToString("N"));Assert.ThrowsAny<Exception>(()=>new CSharpGenerator().Generate(catalog,output,"Example.NonRedMulti"));Assert.False(Directory.Exists(output));
    }
    /// <summary>沿既有多选元数据，仅将名称改成明确只读联接，保持原页与范围。</summary>
    internal static MetadataCatalog Catalog(string prefix="relation")
    {
        var catalog=GeneratedMultiSelectContractTests.Catalog(prefix);catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;
        var name=catalog.ConfigColumns.Single(column=>column.Id=="27");name.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("target.name");
        return catalog;
    }
}
