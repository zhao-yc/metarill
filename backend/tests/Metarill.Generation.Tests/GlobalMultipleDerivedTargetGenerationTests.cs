using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>全局R0单值名称进入两个原数组控件；候选、原名称数组及完整维护必须同时生成。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GlobalMultipleDerivedTargetGenerationTests
{
    /// <summary>R0/R1、显式/自动名称与内层两种物理键均生成完整模型，逻辑值不交给物理传播器。</summary>
    [Theory][InlineData(0,false,"int64")][InlineData(0,true,"int64")][InlineData(1,false,"int64")][InlineData(1,true,"int64")]
    [InlineData(0,false,"string")][InlineData(0,true,"string")][InlineData(1,false,"string")][InlineData(1,true,"string")]
    public void Global_r0_arrays_generate_candidates_and_complete_mixed_maintenance(int mode,bool automatic,string inner)
    {
        var c=Catalog(mode,automatic,inner);var before=JsonSerializer.Serialize(c);var model=GenerationModel.Create(c,"Example.GlobalMultipleDerivedTarget");Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var table=model.Tables.Single(t=>t.Source.Id=="3");var page=table.Pages.Single(p=>p.Source.Id=="30");var multi=Assert.Single(MultiSelectCompilation.ForPage(model,table,page));var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,page));
        Assert.NotNull(checkbox.Names);
        Assert.Equal("14",multi.Name.Source.Id);Assert.Equal("14",checkbox.Name.Source.Id);Assert.Equal("global_source_global_target_names",multi.Names!.Source.ColumnName);Assert.Equal("selected_global_source_global_target_names",checkbox.Names.Source.ColumnName);
        Assert.DoesNotContain(page.Writable,f=>f.Source.Id==multi.Names.Source.Id||f.Source.Id==checkbox.Names.Source.Id);Assert.DoesNotContain(RelationPropagationCompilation.Bindings(model),b=>b.Source.Source.Id=="3");
        var maintenance=MixedRelationPropagationCompilation.ForModel(model);Assert.DoesNotContain("global_source",maintenance.MixedSourceColumns.Keys);
        if(mode==1){Assert.Contains("global_source",maintenance.MixedTargets);Assert.Contains("global_target",maintenance.MixedTargets);Assert.Equal(new[]{"global_source_global_target_names","selected_global_source_global_target_names"},maintenance.MixedSourceColumns["cached_consumer"].Order(StringComparer.Ordinal));}
        else Assert.DoesNotContain("cached_consumer",maintenance.MixedSourceColumns.Keys);
        Assert.Equal(before,JsonSerializer.Serialize(c));
    }

    /// <summary>全局多选的实际回执和冗余名称缓存共用原关联页。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Global_multi_legacy_page_keeps_the_derived_name(bool pageOverlay)
    {
        var catalog = Catalog(pageOverlay ? 0 : 1, automatic: false, "int64");
        var source = catalog.ConfigTables.Single(item => item.Id == "3");
        var target = catalog.ConfigTables.Single(item => item.Id == "1");
        var column = catalog.ConfigColumns.Single(item => item.Id == "34");
        var page = catalog.ConfigPages.Single(item => item.Id == "30");
        var baseline = Resolve();
        column.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement(baseline.Page.Id);
        if (pageOverlay)
        {
            var field = catalog.ConfigPageColumns.Single(item => item.ConfigPageId == page.Id && item.ConfigColumnId == column.Id);
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("\u001c\u3000");
        }
        else
        {
            var detail = System.Text.Json.Nodes.JsonNode.Parse(column.ControlDetail)!.AsObject();
            detail["pageId"] = " ";
            column.ControlDetail = detail.ToJsonString();
        }
        var current = Resolve();
        Assert.Equal(baseline.Page.Id, current.Page.Id);
        Assert.Equal(baseline.Name.Id, current.Name.Id);
        var model = GenerationModel.Create(catalog, "Example.LegacyGlobalLinkedMulti");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if (!pageOverlay)
            Assert.Contains("global_source_global_target_names",
                MixedRelationPropagationCompilation.ForModel(model).MixedSourceColumns[source.TableName]);

        GlobalMultipleRelationPlan Resolve() => pageOverlay
            ? GlobalMultipleRelationTarget.RequirePage(catalog, source, column, target, page)
            : GlobalMultipleRelationTarget.RequireCached(catalog, source, column, target);
    }

    /// <summary>全局多选和数据库复选可以按同一发布页的真实 int64 主键显示，保留数组、回显和导入导出合同。</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task Global_array_controls_can_display_exact_primary_keys(int mode,bool automatic)
    {
        var catalog=Catalog(mode,automatic,"int64");
        foreach(var column in catalog.ConfigColumns.Where(column=>column.Id is "34" or "38"))
            column.ControlDetail=column.ControlDetail.Replace("global_target_name","id",StringComparison.Ordinal);
        var model=GenerationModel.Create(catalog,"Example.GlobalMultiplePrimaryKey");
        var table=model.Tables.Single(table=>table.Source.Id=="3");
        var page=table.Pages.Single(page=>page.Source.Id=="30");
        if(!automatic)Assert.DoesNotContain(page.Readable,column=>column.Source.Id is "35" or "40");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var multi=Assert.Single(MultiSelectCompilation.ForPage(model,table,page));
        var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,page));
        Assert.True(multi.Name.IsId);
        Assert.Null(multi.Names);
        Assert.True(checkbox.Name.IsId);
        var root=Path.Combine(Path.GetTempPath(),"metarill-global-multiple-primary-key",Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,root,"Example.GlobalMultiplePrimaryKey");
            await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var service=await File.ReadAllTextAsync(Path.Combine(root,"Services/CachedConsumerService.g.cs"));
            Assert.Contains("ReadMultiValue30_34",service);
            Assert.Contains("CheckboxOptions30_38Async",service);
        }
        finally { if(Directory.Exists(root)) Directory.Delete(root,true); }
    }
    /// <summary>同一全局字典的主键页与派生名称页必须保留各自的读取合同和原 Excel 入口。</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(0, false, true)]
    [InlineData(1, false, true)]
    [InlineData(0, true, false, true)]
    [InlineData(1, false, false, true)]
    public async Task Global_array_name_page_can_override_table_primary_key(int mode, bool automatic, bool legacyId = false, bool legacyCheckboxId = false)
    {
        var catalog = Catalog(mode, automatic, "int64");
        var namedPage = catalog.ConfigPages.Single(page => page.Id == "30");
        namedPage.IsImport = namedPage.IsExport = 1;
        // 首列覆盖使用业务名称匹配，多选和复选是随行导入的数组字段。
        catalog.ConfigColumns.Single(column => column.Id == "36").SortNo = -10;
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == namedPage.Id && field.ConfigColumnId == "36").SortNo = -10;
        var idPage = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(namedPage))!;
        idPage.Id = "31";
        idPage.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        idPage.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
        catalog.ConfigPages.Add(idPage);
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == namedPage.Id).ToArray())
        {
            var copy = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            copy.Id = "31_" + field.Id;
            copy.ConfigPageId = idPage.Id;
            catalog.ConfigPageColumns.Add(copy);
            if (field.ConfigColumnId is not ("34" or "38")) continue;
            var relation = catalog.ConfigColumns.Single(column => column.Id == field.ConfigColumnId);
            var legacyPrimaryKey = relation.Id == "34" ? legacyId : legacyCheckboxId;
            var primaryKey = legacyPrimaryKey ? """ \tID\r """ : "id";
            relation.ControlDetail = relation.ControlDetail.Replace("global_target_name", primaryKey, StringComparison.Ordinal);
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"nameField":"global_target_name"}""");
            copy.Extra.Remove("controlDetail");
        }

        const string projectNamespace = "Example.GlobalArrayNamePage";
        var model = GenerationModel.Create(catalog, projectNamespace);
        var table = model.Tables.Single(table => table.Source.Id == "3");
        var names = table.Pages.Single(page => page.Source.Id == namedPage.Id);
        var ids = table.Pages.Single(page => page.Source.Id == idPage.Id);
        var multi = table.Columns.Single(column => column.Source.Id == "34");
        var checkbox = table.Columns.Single(column => column.Source.Id == "38");
        var nameMulti = MultiSelectCompilation.Resolve(model, table, names, multi);
        var nameCheckbox = DatabaseCheckboxCompilation.Resolve(model, table, names, checkbox);
        Assert.True(nameMulti.Definition?.Names?.JsonName == "globalSourceGlobalTargetNames", nameMulti.Reason);
        Assert.True(nameCheckbox.Definition?.Names?.JsonName == "selectedGlobalSourceGlobalTargetNames", nameCheckbox.Reason);
        Assert.True(MultiSelectCompilation.Resolve(model, table, ids, multi).Definition?.Name.IsId);
        Assert.True(DatabaseCheckboxCompilation.Resolve(model, table, ids, checkbox).Definition?.Name.IsId);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-global-array-name-page");
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(root, "generated");
            new CSharpGenerator().Generate(catalog, output, projectNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var nameVo = assembly.GetTypes().Single(type => type.Name == "CachedConsumerPage30Vo");
            var idVo = assembly.GetTypes().Single(type => type.Name == "CachedConsumerPage31Vo");
            Assert.NotNull(nameVo.GetProperty("GlobalSourceGlobalTargetNames"));
            Assert.NotNull(nameVo.GetProperty("SelectedGlobalSourceGlobalTargetNames"));
            Assert.Null(idVo.GetProperty("GlobalSourceGlobalTargetNames"));
            Assert.Null(idVo.GetProperty("SelectedGlobalSourceGlobalTargetNames"));
            var service = assembly.GetTypes().Single(type => type.Name == "CachedConsumerService");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            foreach (var suffix in new[] { "30Async", "31Async" })
            {
                Assert.NotNull(service.GetMethod("Import" + suffix));
                Assert.NotNull(service.GetMethod("Export" + suffix));
            }
            if (mode == 1)
            {
                var maintenance = assembly.GetTypes().Single(type => type.Name == "GeneratedRelationMaintenance")
                    .GetProperty("Catalog")!.GetValue(null)!;
                var plans = (System.Collections.IDictionary)maintenance.GetType()
                    .GetProperty("Plans", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(maintenance)!;
                var plan = plans["3"]!;
                Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                var fields = (System.Collections.IEnumerable)plan.GetType().GetProperty("Fields")!.GetValue(plan)!;
                var targetFields = fields.Cast<object>().Select(field => field.GetType().GetProperty("Name")!.GetValue(field)).ToArray();
                Assert.Contains("global_source_global_target_names", targetFields);
                Assert.Contains("selected_global_source_global_target_names", targetFields);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(root, boundary); }
    }

    /// <summary>显式全局 R0 目标的整数别名同时接入原多选、数据库复选、Excel 和缓存依赖。</summary>
    [Theory]
    [InlineData(0,false,"int64","int32",false)]
    [InlineData(0,true,"string","int64",true)]
    [InlineData(1,false,"string","int64",false)]
    [InlineData(1,false,"int64","int64",false,true)]
    [InlineData(1,true,"int64","int32",true)]
    [InlineData(1,false,"string","datetime",false)]
    [InlineData(0,true,"int64","time",true)]
    [InlineData(1,false,"string","double",true)]
    public async Task Published_global_derived_scalars_keep_original_array_controls(int mode,bool automatic,string inner,string type,bool projectColumn,bool staticFilter=false)
    {
        var catalog=Catalog(mode,automatic,inner);
        if(projectColumn)catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName="yz_project_id",LogicalType="int64"});
        catalog.ConfigColumns.Add(new(){Id="17",ConfigTableId="1",YzProjectId=catalog.YzProjectId,Name="显示编号",ColumnName="display_code",LogicalType=type,
            Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("global_target.reference_code")}});
        catalog.ConfigColumns.Add(new(){Id="25",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="reference_code",LogicalType=type});
        catalog.ConfigPageColumns.Add(new(){Id="1017",ConfigPageId="10",ConfigColumnId="17",YzProjectId=catalog.YzProjectId,IsShow=1});
        if(staticFilter)
            catalog.ConfigPages.Single(page=>page.Id=="10").WhereSql="status=27";
        foreach(var control in catalog.ConfigColumns.Where(item=>item.Id is "34" or "38"))
            control.ControlDetail=control.ControlDetail.Replace("global_target_name","display_code",StringComparison.Ordinal);
        foreach(var cache in catalog.ConfigColumns.Where(item=>item.Id is "35" or "40"))
        {
            cache.ColumnName=cache.ColumnName.Replace("global_target_names","display_codes",StringComparison.Ordinal);
            cache.Extra["columnFullName"]=JsonSerializer.SerializeToElement(cache.Id=="35"?"global_source.display_code":"selected_global_source.display_code");
        }

        const string ns="Example.GlobalDerivedInteger";
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="3");var page=Assert.Single(table.Pages);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);
        Assert.True(Assert.Single(MultiSelectCompilation.ForPage(model,table,page)).TypedLabel);
        Assert.True(Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,page)).DerivedName);
        if(mode==1)
        {
            var maintenance=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("global_target",maintenance.MixedTargets);
            Assert.Equal(2,maintenance.MixedSourceColumns["cached_consumer"].Count);
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-derived-integers");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.CachedConsumerService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import30Async"));Assert.NotNull(service.GetMethod("Export30Async"));
            if(mode==1)
            {
                // 生成的宿主从精简目录重载维护计划，确保回填不会在实际入口再次丢失字典证明。
                var generated=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!;
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                    generated.GetProperty("Catalog")!.GetValue(null));
                Assert.Contains("global_source_display_codes",maintenance.MixedSourceColumns["cached_consumer"]);
                Assert.Contains("global_target",maintenance.MixedTargets);
                var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType()
                    .GetProperty("Plans",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(maintenance));
                var ownerPlan=plans["3"]!;
                Assert.Null(ownerPlan.GetType().GetProperty("Error")!.GetValue(ownerPlan));
                var read=ownerPlan.GetType().GetProperty("Read")!.GetValue(ownerPlan);
                Assert.NotNull(read);
                if(staticFilter)
                {
                    const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                    var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                        read.GetType().GetProperty("Expressions",hidden)!.GetValue(read));
                    Assert.Contains("multi_value.`status`",expressions["global_source_display_codes"]);
                    var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                        read.GetType().GetProperty("Constants",hidden)!.GetValue(read));
                    Assert.Contains(27,parameters.Values);
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>四个交叉模型实际生成完整包、严格构建并挂载原Vue，两次更新保持手写业务和全部受管产物。</summary>
    [Theory][InlineData(0,false,"int64")][InlineData(0,true,"string")][InlineData(1,false,"string")][InlineData(1,true,"int64")]
    public async Task Global_r0_array_full_apps_preserve_original_controls_and_runtime(int mode,bool automatic,string inner)
    {
        var c=Catalog(mode,automatic,inner);var before=JsonSerializer.Serialize(c);var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-multiple-derived-full");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");var repository=NonRedundantApplicationFixture.Root();
        try
        {
            new ApplicationPackager().Create(c,output,"Example.GlobalMultipleDerivedTarget",repository);
            var hand=Path.Combine(output,"backend/generated/Services/CachedConsumerService.cs");await File.WriteAllTextAsync(hand,"namespace Example.GlobalMultipleDerivedTarget.Generated.Services;\npublic partial class CachedConsumerService { /// <summary>验收手写扩展，必须跨重复生成保持。</summary>\npublic string PreservedBusinessRule()=>\"全局R0原业务\"; }\n");
            var saved=await File.ReadAllBytesAsync(hand);var generated=Directory.GetFiles(Path.Combine(output,"backend/generated"),"*.g.cs",SearchOption.AllDirectories).ToDictionary(path=>Path.GetRelativePath(output,path),File.ReadAllBytes);
            var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(c,candidate,"Example.GlobalMultipleDerivedTarget",repository);var updater=new LocalGenerationUpdater();var operations=new[]{"generate-project-config","sync-runtime","generate-all-page"};var plan=updater.Preview(output,candidate,operations);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);
            Assert.Equal(saved,await File.ReadAllBytesAsync(hand));foreach(var file in generated)Assert.Equal(file.Value,await File.ReadAllBytesAsync(Path.Combine(output,file.Key)));
            var repeat=updater.Preview(output,candidate,operations);Assert.Equal("unchanged",updater.Apply(repeat,repeat.PlanSha256).Status);
            Assert.True(File.Exists(Path.Combine(output,"src/Metarill.Core/Metadata/GlobalDerivedRelationSource.cs")));
            Assert.Contains("Name = \"global_target_name\", IsIgnore = true",await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/Entities/GlobalSource.g.cs")));
            var evidence=Path.Combine(repository,".local/global-multiple-derived-builds",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(evidence);
            var build=NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??"dotnet",output);foreach(var arg in new[]{"build","backend/Application.Host/Application.Host.csproj","-c","Release","-warnaserror","--verbosity","quiet","--disable-build-servers"})build.ArgumentList.Add(arg);build.Environment["METARILL_TEST_PROCESS_EVIDENCE_DIRECTORY"]=evidence;await NonRedundantApplicationFixture.RunAsync(build);
            var probe=NonRedundantApplicationFixture.Start("node",output);probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"GlobalMultipleCachedTargetVueProbe.mjs"));probe.ArgumentList.Add(output);probe.Environment["METARILL_TEST_PROCESS_EVIDENCE_DIRECTORY"]=evidence;await NonRedundantApplicationFixture.RunAsync(probe);
            foreach(var file in new[]{"components/yzp-relation-select/yzp-relation-select.vue","components/yzp-file-library/yzp-file-library.vue","common/yzp_runtime/detailLayoutRuntime.js","uni_modules/uni-data-checkbox/components/uni-data-checkbox/uni-data-checkbox.vue","common/yzp_runtime/originalSelectionPageMixin.js"})Assert.Equal(File.ReadAllBytes(Path.Combine(repository,"frontend/metarill_uni_admin",file)),File.ReadAllBytes(Path.Combine(output,"frontend",file)));
            // Production真实HTTP只证明匿名认证边界，不把离线端口当作有效登录或业务执行。
            var hostDirectory=Path.Combine(output,"backend/Application.Host");var host=NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??"dotnet",hostDirectory);host.ArgumentList.Add(Path.Combine(hostDirectory,"bin/Release/net10.0/Application.Host.dll"));host.Environment["ASPNETCORE_ENVIRONMENT"]="Production";host.Environment["DOTNET_ENVIRONMENT"]="Production";host.Environment["Authentication__Mode"]="Web";host.Environment["Authentication__DevelopmentBootstrap__Enabled"]="false";host.Environment["Database__Provider"]="mysql";host.Environment["Database__ExpectedDatabase"]="offline";host.Environment["Database__ConnectionString"]="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1";host.Environment["Files__RootDirectory"]=Path.Combine(directory,"uploads");host.Environment["Exports__RootDirectory"]=Path.Combine(directory,"exports");
            var hostLogs=Path.Combine(repository,".local/global-multiple-derived-hosts",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(hostLogs);host.Environment["METARILL_TEST_PROCESS_EVIDENCE_DIRECTORY"]=hostLogs;
            await using(var running=await FreshHost.StartAsync(host,"/health")){foreach(var action in new[]{"page","importDatas30","initExport","findNameIdGlobalSource34/page"})await FreshWebHttp.SendAsync(running.Client,HttpMethod.Post,"/api/admin/auto/cached_consumer/30/"+action,new{},System.Net.HttpStatusCode.Unauthorized);}
            Assert.Equal(before,JsonSerializer.Serialize(c));
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>无行项目的全局R0服务仍固定发布项目，普通和超级身份切错项目都在连接前拒绝。</summary>
    [Theory][InlineData(0)][InlineData(1)]
    public async Task Actual_array_services_reject_foreign_project_before_connecting(int mode)
    {
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-multiple-derived-actor");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(Catalog(mode,false,"string"),Path.Combine(directory,"generated"),"Example.GlobalMultipleDerivedActor");var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});
            foreach(var administrator in new[]{false,true})foreach(var (name,page) in new[]{("GlobalSource","10"),("GlobalTarget","20"),("CachedConsumer","30")})
            {
                var actor=new RuntimeActor(8,"发布范围观测",administrator,"101","");var mapper=Activator.CreateInstance(assembly.GetType("Example.GlobalMultipleDerivedActor.Generated.Mappers."+name+"Mapper",true)!,session)!;var constructor=assembly.GetType("Example.GlobalMultipleDerivedActor.Generated.Services."+name+"Service",true)!.GetConstructors().Single();
                var service=constructor.Invoke(constructor.GetParameters().Select(parameter=>parameter.ParameterType==typeof(DatabaseSession)?(object)session:parameter.ParameterType.IsInstanceOfType(mapper)?mapper:parameter.ParameterType==typeof(IIdGenerator)?new SnowflakeIdGenerator(909):parameter.ParameterType==typeof(IEnumerable<IRecordMutationObserver>)?Array.Empty<IRecordMutationObserver>():parameter.ParameterType==typeof(IEnumerable<IRecordMutationGuard>)?Array.Empty<IRecordMutationGuard>():null).ToArray());
                foreach(var (action,arguments) in new (string,object?[])[]{("Page",[new PageRequest(),actor,CancellationToken.None]),("Count",[new PageRequest(),actor,CancellationToken.None]),("Detail",[1L,null,actor,CancellationToken.None]),("Export",[new PageRequest(),actor,100,CancellationToken.None])})
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>InvokeAsync(service,action+page+"Async",arguments));
            }
            Assert.Null(session.CurrentTransaction);
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>原公开完整包保持严格门槛，不以隐藏名称、动态目标或伪造全局声明绕开生成校验。</summary>
    [Theory][InlineData("privateProducer")][InlineData("privateTerminal")][InlineData("hiddenName")][InlineData("dynamicPage")][InlineData("credential")][InlineData("fakePath")][InlineData("wrongProject")][InlineData("foreignName")][InlineData("virtualProducerProject")]
    public void Invalid_global_r0_array_application_is_rejected_before_staging(string kind)
    {
        var c=Catalog(0,false,"string");switch(kind)
        {
            case "virtualProducerProject":c.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",YzProjectId="100",ColumnName="yz_project_id",LogicalType="int64",IsVirtualColumn=1});break;
            case "privateProducer":c.ConfigTables.Single(t=>t.Id=="1").Extra.Clear();break;
            case "privateTerminal":c.ConfigTables.Single(t=>t.Id=="2").Extra.Clear();break;
            case "hiddenName":c.ConfigPageColumns.RemoveAll(f=>f.ConfigColumnId=="14");break;
            case "dynamicPage":c.ConfigPages.Single(p=>p.Id=="10").WhereSql="id=@parent_id";break;
            case "credential":c.ConfigColumns.Single(f=>f.Id=="22").ColumnName="password";break;
            case "fakePath":c.ConfigColumns.Single(f=>f.Id=="14").Extra["columnFullName"]=JsonSerializer.SerializeToElement("missing.name");break;
            case "wrongProject":c.ConfigTables.Single(t=>t.Id=="1").YzProjectId="101";break;
            case "foreignName":c.ConfigColumns.Single(f=>f.Id=="34").ControlDetail=c.ConfigColumns.Single(f=>f.Id=="34").ControlDetail.Replace("global_target_name","status",StringComparison.Ordinal);break;
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-multiple-derived-reject");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(c,output,"Example.GlobalMultipleDerivedReject",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output));
    }
    /// <summary>全局R0的物理标签仍走原物理传播；显式／自动名称不会被派生能力混淆。</summary>
    [Theory][InlineData(0,false)][InlineData(0,true)][InlineData(1,false)][InlineData(1,true)]
    public void Global_r0_physical_labels_keep_original_array_ownership(int mode,bool automatic)
    {
        var c=Catalog(mode,automatic,"string");c.ConfigColumns.Add(new(){Id="16",ConfigTableId="1",YzProjectId="100",ColumnName="caption",LogicalType="string",ColumnLength="100"});c.ConfigPageColumns.Add(new(){Id="1016",ConfigPageId="10",ConfigColumnId="16",YzProjectId="100",IsShow=1,IsEdit=1});foreach(var field in c.ConfigColumns.Where(f=>f.Id is "34" or "38"))field.ControlDetail=field.ControlDetail.Replace("global_target_name","caption",StringComparison.Ordinal);foreach(var field in c.ConfigColumns.Where(f=>f.Id is "35" or "40")){field.ColumnName=field.ColumnName.Replace("global_target_names","captions",StringComparison.Ordinal);field.Extra["columnFullName"]=JsonSerializer.SerializeToElement(field.Id=="35"?"global_source.caption":"selected_global_source.caption");}
        var model=GenerationModel.Create(c,"Example.GlobalR0PhysicalArray");Assert.Empty(GenerationCapabilityAudit.Collect(model));var table=model.Tables.Single(t=>t.Source.Id=="3");var page=table.Pages.Single(p=>p.Source.Id=="30");
        var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,page));
        Assert.NotNull(checkbox.Names);
        Assert.Equal("global_source_captions",Assert.Single(MultiSelectCompilation.ForPage(model,table,page)).Names!.Source.ColumnName);Assert.Equal("selected_global_source_captions",checkbox.Names.Source.ColumnName);Assert.Equal(mode==1?2:0,RelationPropagationCompilation.Bindings(model).Count(b=>b.Source.Source.Id=="3"));
    }
    /// <summary>仅解开反射调用的同步异常外壳，不改变真实Service异步错误或数据库行为。</summary>
    private static async Task InvokeAsync(object service,string method,object?[] arguments)
    {
        Task pending;
        try{pending=(Task)service.GetType().GetMethod(method)!.Invoke(service,arguments)!;}
        catch(System.Reflection.TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        await pending;
    }
    /// <summary>只更改中间目标存储模式和真实外键类型，原页面和两控件、文件、导入导出及维护按钮保留。</summary>
    internal static MetadataCatalog Catalog(int mode,bool automatic,string inner)
    {
        var c=GlobalMultipleCachedTargetGenerationTests.Catalog(mode,automatic);c.ConfigTables.Single(t=>t.Id=="1").IsRongyu=0;c.ConfigColumns.Single(f=>f.Id=="13").LogicalType=inner;return c;
    }
}
