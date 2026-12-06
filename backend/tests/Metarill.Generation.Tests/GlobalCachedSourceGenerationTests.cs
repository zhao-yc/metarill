using System.Collections;
using System.Reflection;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Files;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>固定原V8完整样板证明无项目列来源，不移除文件、主子页、按钮或名称副本。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GlobalCachedSourceGenerationTests
{
    /// <summary>候选合并必须命中原直接父角色，仍生成自定义ORM的回退，其他目标范围走原查询。</summary>
    [Fact]
    public void Direct_parent_constant_candidate_combines_only_the_same_parent_role()
    {
        var metadata=Catalog();
        metadata.ConfigPages.Single(page=>page.Id=="81002").WhereSql="name<>'范围外合同'";
        metadata.ConfigPages.Single(page=>page.Id=="81003").IsImport=1;
        var model=GenerationModel.Create(metadata,"Example.GlobalSource");
        var table=model.Tables.Single(item=>item.Source.TableName=="sample_contract_line");
        var page=Assert.Single(table.Pages);
        var relation=Assert.Single(RelationCompilation.ForPage(model,page,true),item=>item.SourceColumn.Source.ColumnName=="sample_contract_id");
        Assert.True(GlobalCachedParentCompilation.CanCombineCandidate(model,table,page,relation));
        Assert.True(GlobalCachedParentCompilation.CanDeferAppendCandidate(model,table,page));
        Assert.False(GlobalCachedParentCompilation.CanCombineCandidate(model,table,page,relation with { TargetParents=[relation.Target] }));
        Assert.False(GlobalCachedParentCompilation.CanCombineCandidate(model,table,page,relation with { SourceParents=[] }));
        var rendered=BackendRenderer.Render(model).Single(file=>file.Path=="Services/SampleContractLineService.g.cs").Content;
        var parentReader=rendered.Split("private async Task ValidateGlobalCachedParent81003_82008Async",StringSplitOptions.None)[1]
            .Split("    }",StringSplitOptions.None)[0];
        Assert.Contains("ApplyConstants(query,session",parentReader);
        Assert.Contains("await ValidateParents81003Async(request.ParentId, actor, cancellationToken, locking:false);",rendered);
        Assert.Contains("MySqlExactParentCandidate.RequireAsync",rendered);
        Assert.Contains("session.InScalarCacheImportTransactionAsync",rendered);
        Assert.Contains("OptionsScope81003_82008Async",rendered);
        Assert.Contains("lockedParentId == relationIds1[0].ToString(CultureInfo.InvariantCulture)",rendered);
        Assert.Equal(2,rendered.Split("lockedParentId: parentId",StringSplitOptions.None).Length-1);
        Assert.Contains("MySqlExactParentCandidate.TryRecheckAsync",rendered);
        Assert.Contains("MySqlExactParentCandidate.RequireCandidate(status)",rendered);
        Assert.Contains("HasBeforeSave81003 || HasAfterSaveHooks || ids is not SnowflakeIdGenerator",rendered);
        Assert.Contains(">(RecordMutationOperation.Create) == true ? null : new Metarill.Data.Queries.MySqlExactParentCandidate.ImportRecheck()", rendered);
        Assert.Contains("GetMethod(\"AfterAdd\"",rendered);
        Assert.Contains("GetMethod(\"AfterSave\"",rendered);
        Assert.Contains("await ValidateParents81003Async(parentId, actor, cancellationToken);",rendered);
        Assert.Contains("HoldsSharedImportParent",rendered);
        Assert.Contains("TryLockSharedAppendParentAsync",rendered);
        Assert.Contains("reuseInitialParentLock: canPackRows && !sharedParentLocked && rowNumber == 1",rendered);
        Assert.Contains("reuseInitialParentLock && canDeferParent && Metarill.Data.Queries.MySqlExactParentCandidate.CanReuseInitialImportLock(session)",rendered);
        Assert.Contains("result is null && !reuseParent && !Metarill.Data.Queries.MySqlExactParentCandidate.HoldsSharedImportParent",rendered);
        Assert.Contains("guard.RequiresWriteValidation(\"sample_contract_line\")",rendered);
        Assert.Contains("MySqlExactParentCandidate.PlanBatch",rendered);
        Assert.Contains("deferParentCandidate: deferredParent is not null",rendered);
        Assert.Contains("if (deferredParent is not null && insertedCache is null)",rendered);
        Assert.Contains("TryInsertScalarSourceAsync",rendered);
        Assert.Contains("if (insertedCache is null) RecordWriteRejectedException.RequireOne(await mapper.InsertAsync",rendered);
        Assert.Contains("var relationPatch=insertedCache ?? await",rendered);
        Assert.Contains("guards.All(guard => guard.CanBufferScalarAppend(\"sample_contract_line\"))",rendered);
        Assert.Contains("observers.All(observer => observer.CanBufferScalarAppend",rendered);
        Assert.Contains("TryInsertPackedScalarSourceAsync",rendered);
        Assert.Contains("return PageImportException.Input(PageImportError.Required, row, fieldName, error);",rendered);
        Assert.Contains("if (flushEarlierRows is not null) await flushEarlierRows();",rendered);
        Assert.Contains("queuePackedRow(entity, deferredParent, PersistAsync);",rendered);
        Assert.True(rendered.IndexOf("await ValidateMutationAsync(\"81003\", RecordMutationOperation.Create",StringComparison.Ordinal) <
            rendered.IndexOf("TryInsertScalarSourceAsync",StringComparison.Ordinal));

        // 有实际文本默认值时，继续走原逐行校验，避免批量路径把已赋值的缓存当作未赋值。
        var cache = GlobalCachedSourceCompilation.ForModel(model).Single(plan => plan.Source.Source.Id == table.Source.Id).Cache;
        Assert.NotNull(cache);
        cache.Source.DefaultValue = " \t ";
        var withDefault = GenerationModel.Create(metadata, "Example.GlobalSource");
        var tableWithDefault = withDefault.Tables.Single(candidate => candidate.Source.Id == table.Source.Id);
        Assert.False(GlobalCachedParentCompilation.CanDeferAppendCandidate(withDefault, tableWithDefault, Assert.Single(tableWithDefault.Pages)));
        cache.Source.DefaultValue = "";

        // 同一批量样板增加名称条件后，逐行必须执行名称刷新和必填，不能直接接管多行。
        var remarks=metadata.ConfigColumns.Single(column=>column.ConfigTableId==table.Source.Id&&column.ColumnName=="remarks");
        metadata.ConfigPageColumns.Add(new(){Id="8851",ConfigPageId=page.Source.Id,ConfigColumnId=cache.Source.Id,
            YzProjectId=metadata.YzProjectId,IsShow=1,IsEdit=0});
        metadata.ConfigPageColumns.Single(field=>field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==remarks.Id).IsRequired=1;
        remarks.Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
        {
            conditions=new[]{new {field=cache.Source.ColumnName,@operator="isNotBlank"}}
        });
        var withRequired=GenerationModel.Create(metadata,"Example.GlobalSource");
        var requiredTable=withRequired.Tables.Single(item=>item.Source.Id==table.Source.Id);
        var requiredPage=Assert.Single(requiredTable.Pages);
        Assert.True(GlobalCachedParentCompilation.CanBatchAppendInsert(withRequired,requiredTable,requiredPage));
        Assert.False(GlobalCachedParentCompilation.CanDeferAppendCandidate(withRequired,requiredTable,requiredPage));
        var requiredCode=BackendRenderer.Render(withRequired).Single(file=>file.Path=="Services/SampleContractLineService.g.cs").Content;
        Assert.DoesNotContain("TryInsertPackedScalarSourceAsync",requiredCode);
        Assert.Contains("await NotifySampleContractLineAsync",requiredCode);

        metadata.ConfigPages.Single(item=>item.Id=="81003").Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        var overwrite=GenerationModel.Create(metadata,"Example.GlobalSource");
        var overwriteTable=overwrite.Tables.Single(item=>item.Source.TableName=="sample_contract_line");
        var overwritePage=Assert.Single(overwriteTable.Pages);
        Assert.Null(GlobalCachedParentCompilation.ForAppendRecheck(overwrite,overwriteTable,overwritePage));
        Assert.False(GlobalCachedParentCompilation.CanDeferAppendCandidate(overwrite,overwriteTable,overwritePage));
    }

    /// <summary>默认文件观察者只能为发布目录中无物理文件列的精确页面放行。</summary>
    [Fact]
    public void File_observer_allows_only_the_published_non_file_page()
    {
        var observer=new FileReferenceMutationObserver(null!,new FileMetadataContext([Catalog()]),null!,null!);
        Assert.True(observer.CanBufferScalarAppend("81003","sample_contract_line"));
        Assert.False(observer.CanBufferScalarAppend("81002","sample_contract"));
        Assert.False(observer.CanBufferScalarAppend("81003","sample_contract"));
        Assert.False(observer.CanBufferScalarAppend("missing","sample_contract_line"));
        Assert.False(((IRecordMutationObserver)new UnknownObserver()).CanBufferScalarAppend("81003","sample_contract_line"));
    }

    private sealed class UnknownObserver : IRecordMutationObserver
    {
        public Task BeforeCommitAsync(RecordMutationContext context,CancellationToken cancellationToken=default) => Task.CompletedTask;
    }

    /// <summary>实际编译生成服务，证明未实现的 partial 消失，手写实现保留时禁用提前计算候选。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Compiled_append_recheck_detects_a_handwritten_rule(bool withHook)
    {
        var metadata=Catalog();
        metadata.ConfigPages.Single(page=>page.Id=="81002").WhereSql="name<>'范围外合同'";
        metadata.ConfigPages.Single(page=>page.Id=="81003").IsImport=1;
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-source-parent-hook");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(metadata,generated,"Example.GlobalParentHook");
            if(withHook)
                await File.WriteAllTextAsync(Path.Combine(generated,"Services","SampleContractLine.cs"),"""
namespace Example.GlobalParentHook.Generated.Services;
public partial class SampleContractLineService
{
    partial void BeforeSave(Example.GlobalParentHook.Generated.Entities.SampleContractLine entity,
        Metarill.Core.Security.RuntimeActor actor, bool creating, System.Collections.Generic.ISet<string> submittedFields)
    {
        entity.SampleContractId = "4";
    }
}
""");
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType("Example.GlobalParentHook.Generated.Services.SampleContractLineService",true)!;
            var gate=service.GetField("HasBeforeSave81003",BindingFlags.Static|BindingFlags.NonPublic);
            Assert.NotNull(gate);
            Assert.Equal(withHook,Assert.IsType<bool>(gate.GetValue(null)));
        }
        finally
        {
            if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }

    /// <summary>全目录形成维护和反向传播，隐式名称仅加入原响应，不添加额外控件。</summary>
    [Fact]
    public void Original_sample_compiles_complete_cache_and_page_model_without_mutation()
    {
        var c=Catalog();var before=JsonSerializer.Serialize(c);var model=GenerationModel.Create(c,"Example.GlobalSource");Assert.Empty(GenerationCapabilityAudit.Collect(model));
        Assert.Equal(3,model.Tables.Count);Assert.Equal(46,c.ConfigColumns.Count);Assert.Equal(3,c.ConfigButtons.Count);Assert.Single(c.ConfigChildren);
        foreach(var table in model.Tables.Where(table=>table.Source.TableName!="sample_customer"))
        {
            var page=Assert.Single(table.Pages);var cache=Assert.Single(table.Columns,column=>column.Source.Extra.ContainsKey("columnFullName"));
            var foreign=table.Columns.Single(column=>column.Source.ControlKind=="List");Assert.Equal(page.Readable.Contains(foreign),page.Readable.Contains(cache));Assert.DoesNotContain(cache,page.Writable);Assert.DoesNotContain(cache,page.ListColumns);Assert.DoesNotContain(cache,page.DetailColumns);
            var proof=GlobalCachedRelationSource.RequireCache(c,table.Source,cache.Source);Assert.Equal("name",proof.Name.ColumnName);
        }
        var maintenance=MixedRelationPropagationCompilation.ForModel(model);Assert.Contains("sample_customer",maintenance.MixedTargets);Assert.Contains("sample_contract",maintenance.MixedTargets);
        Assert.Equal(new[]{"sample_customer_name"},maintenance.MixedSourceColumns["sample_contract"]);Assert.Equal(new[]{"sample_contract_name"},maintenance.MixedSourceColumns["sample_contract_line"]);
        // 原样板合同明细必须在合同只改备注时命中直接缓存计划。
        var consumers=((IEnumerable)Property(Property(maintenance,"Mixed"),"Consumers")).Cast<object>();
        var line=consumers.Single(consumer=>(string)Property(Property(Property(consumer,"Table"),"Option"),"TableName")=="sample_contract_line");
        // 固定原子页必须走合并锁读，否则减少命令的优化不会覆盖正式性能场景。
        var exactSource=typeof(RelationMaintenanceExecutor).GetMethod("CanLockExactScalarSource",BindingFlags.Static|BindingFlags.NonPublic)!;
        Assert.True((bool)exactSource.Invoke(null,[Property(line,"Table")])!);
        var lineRead=Property(line,"Read");
        var scalarTarget=Property(lineRead,"ScalarCacheTarget");
        Assert.Equal("sample_contract",Property(scalarTarget,"Table"));
        Assert.Contains("REGEXP_LIKE",Assert.IsType<string>(Property(scalarTarget,"Predicate")));
        var reverses=((IEnumerable)Property(lineRead,"Reverse")).Cast<object>();
        var contract=Assert.Single(reverses,reverse=>(string)Property(reverse,"TargetTable")=="sample_contract");
        Assert.Equal("sample_contract_name",Assert.Single((IReadOnlySet<string>)Property(contract,"DirectSaveOutputs")));
        Assert.Equal(before,JsonSerializer.Serialize(c));
    }

    /// <summary>原页面可独立排序，生成候选复用该排序，名称副本继续维护表级名称。</summary>
    [Theory]
    [InlineData("81002", "82004", "sample_contract", "sample_customer_name", false)]
    [InlineData("81003", "82008", "sample_contract_line", "sample_contract_name", true)]
    public async Task Page_list_order_keeps_the_published_cache(string pageId, string fieldId, string tableName,
        string cacheName, bool fullPageConfiguration)
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(field => field.Id == fieldId);
        var detail = fullPageConfiguration
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(source.ControlDetail)!
            : new Dictionary<string, string>();
        detail["orderBy"] = "name asc";
        var pageField = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == pageId && field.ConfigColumnId == fieldId);
        // 原样板通过页面开关控制子页字段，旧 IsShow 不覆盖已显式声明的显示开关。
        pageField.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        pageField.Extra["controlDetail"] = JsonSerializer.SerializeToElement(detail);
        const string projectNamespace = "Example.GlobalListPageOrder";
        var model = GenerationModel.Create(catalog, projectNamespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var table = model.Tables.Single(item => item.Source.TableName == tableName);
        var relation = Assert.Single(RelationCompilation.ForPage(model, Assert.Single(table.Pages)),
            item => item.SourceColumn.Source.Id == fieldId);
        Assert.Equal(new[] { ("name", false), ("id", false) },
            relation.OptionsOrder!.Select(item => (item.Column.Source.ColumnName, item.Descending)));
        var binding = Assert.Single(GlobalCachedSourceCompilation.ForModel(model), item => item.Foreign.Source.Id == fieldId);
        Assert.Equal(binding.Page.Source.Id, relation.TargetPage.Source.Id);
        Assert.Equal(cacheName, binding.Cache!.Source.ColumnName);
        var maintenance = MixedRelationPropagationCompilation.ForModel(model);
        Assert.Contains(cacheName, maintenance.MixedSourceColumns[tableName]);
        Assert.Contains(binding.Target.Source.TableName, maintenance.MixedTargets);
        var code = BackendRenderer.Render(model).Single(file => file.Path == $"Services/{table.Name}Service.g.cs").Content;
        Assert.Contains($"OptionsPage{pageId}_{fieldId}Async", code);
        Assert.Contains($"OptionsSelected{pageId}_{fieldId}Async", code);
        Assert.True(code.Contains(".OrderBy(entity => entity.Name).OrderBy(entity => entity.Id)", StringComparison.Ordinal) ||
            code.Contains("""[new("name", false), new("id", false)]""", StringComparison.Ordinal));
        if (fullPageConfiguration)
        {
            var boundary = Path.Combine(Path.GetTempPath(), "metarill-global-list-page-order");
            var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
            try
            {
                Assert.True(new ApplicationPackager().Create(catalog, output, projectNamespace,
                    NonRedundantApplicationFixture.Root()).FrontendIncluded);
                await NonRedundantApplicationFixture.BuildAsync(output, "restore");
                await NonRedundantApplicationFixture.BuildAsync(output, "build");
            }
            finally
            {
                if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
            }
        }
    }

    /// <summary>原下拉可以覆盖或清空辅助字段，候选显示沿原页面，名称副本仍使用表级名称。</summary>
    [Theory]
    [InlineData("remarks", "remarks")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public async Task Page_list_auxiliary_detail_does_not_change_the_published_cache(string? configured, string? expected)
    {
        var catalog = Catalog();
        var foreign = catalog.ConfigColumns.Single(column => column.Id == "82004");
        var definition = System.Text.Json.Nodes.JsonNode.Parse(foreign.ControlDetail)!.AsObject();
        definition[ListOptionDetailDefinition.Key] = "name";
        definition[ListOptionDetailDefinition.FilterKey] = true;
        foreign.ControlDetail = definition.ToJsonString();
        var field = catalog.ConfigPageColumns.Single(item => item.Id == "83004");
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(new { optionDetailField = configured, orderBy = "name desc" });

        const string projectNamespace = "Example.GlobalListAuxiliaryDetail";
        var model = GenerationModel.Create(catalog, projectNamespace);
        var table = model.Tables.Single(item => item.Source.Id == foreign.ConfigTableId);
        var page = Assert.Single(table.Pages);
        var relation = Assert.Single(RelationCompilation.ForPage(model, page), item => item.SourceColumn.Source.Id == foreign.Id);
        Assert.Equal(expected, relation.OptionDetail?.Column.Source.ColumnName);
        Assert.Equal("name", relation.NameColumn.Source.ColumnName);
        Assert.Equal(("name", true), (relation.OptionsOrder![0].Column.Source.ColumnName, relation.OptionsOrder[0].Descending));
        Assert.Contains("sample_customer_name", MixedRelationPropagationCompilation.ForModel(model).MixedSourceColumns["sample_contract"]);

        var hasDetail = expected is not null;
        var detailPage = OriginalUniappDetailRenderer.Render(model, table, page, []);
        var listPage = OriginalUniappListRenderer.Render(model, table, page);
        var code = BackendRenderer.Render(model).Single(file => file.Path == "Services/SampleContractService.g.cs").Content;
        Assert.Equal(hasDetail, detailPage.Contains("show-option-detail", StringComparison.Ordinal));
        Assert.Equal(hasDetail, listPage.Contains("show-option-detail", StringComparison.Ordinal));
        Assert.Equal(hasDetail, code.Contains("if (request.IncludeOptionDetail)", StringComparison.Ordinal));
        Assert.Equal(hasDetail, code.Contains("Detail = entity.Remarks", StringComparison.Ordinal));
        if (hasDetail)
        {
            var boundary = Path.Combine(Path.GetTempPath(), "metarill-global-list-auxiliary");
            var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
            try
            {
                Assert.True(new ApplicationPackager().Create(catalog, output, projectNamespace,
                    NonRedundantApplicationFixture.Root()).FrontendIncluded);
                await NonRedundantApplicationFixture.BuildAsync(output, "restore");
                await NonRedundantApplicationFixture.BuildAsync(output, "build");
            }
            finally
            {
                if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
            }
        }
    }
    /// <summary>新全局维护计划以及反向事件在建连接前拒绝目录外项目，投影复制不能遗失身份约束。</summary>
    [Fact]
    public async Task Wrong_project_rejects_read_statistics_and_mutation_before_connection()
    {
        var model=GenerationModel.Create(Catalog(),"Example.GlobalSource");var maintenance=MixedRelationPropagationCompilation.ForModel(model);
        var plans=((IEnumerable)Property(maintenance,"Plans")).Cast<object>();var table=plans.Single(pair=>(string)Property(pair,"Key")=="810000000000000012");var state=Property(table,"Value");Assert.Null(NullableProperty(state,"Error"));
        var plan=Assert.IsType<MySqlNonRedundantReadPlan>(Property(state,"Read"));Assert.True((bool)Property(plan,"RequiresPublishedProjectIdentity"));Assert.DoesNotContain("yz_project_id",(string)Property(plan,"Scope"));Assert.Contains("delete_no",(string)Property(plan,"Scope"));
        var projected=(MySqlNonRedundantReadPlan)typeof(MySqlNonRedundantReadPlan).GetMethod("ForCacheFields",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(plan,[new HashSet<string>{"sample_customer_name"}])!;Assert.True((bool)Property(projected,"RequiresPublishedProjectIdentity"));
        using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});var reader=new MySqlNonRedundantReader(session);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>reader.ReadPageAsync(plan,[],[],1,20,projectId:"810000000000000002"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>reader.ReadStatisticsAsync(plan,[],[],projectId:"810000000000000002"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>reader.ReadRowsAsync(projected,[],[],1,projectId:"810000000000000002"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>new ProjectRelationMutationPropagator(session).AfterMutationAsync(maintenance,"sample_customer",1,"810000000000000002",new HashSet<string>{"name"},false,false));Assert.Null(session.CurrentTransaction);
    }
    /// <summary>完整发布包实际独立编译；再生成保持partial业务规则、原组件和所有生成文件稳定。</summary>
    [Fact]
    public async Task Original_full_package_builds_and_regenerates_without_replacing_handwritten_rule()
    {
        var c=Catalog();var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-source-full");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var root=NonRedundantApplicationFixture.Root();var output=Path.Combine(directory,"application");try
        {
            Assert.True(new ApplicationPackager().Create(c,output,"Example.GlobalSource",root).FrontendIncluded);
            var hand=Path.Combine(output,"backend/generated/Services/SampleContractService.cs");await File.WriteAllTextAsync(hand,HandwrittenRule());var saved=await File.ReadAllBytesAsync(hand);
            var generated=Directory.GetFiles(Path.Combine(output,"backend/generated"),"*",SearchOption.AllDirectories).Where(path=>path.EndsWith(".g.cs",StringComparison.Ordinal)).ToDictionary(path=>Path.GetRelativePath(output,path),File.ReadAllBytes);
            var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(c,candidate,"Example.GlobalSource",root);var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(saved,await File.ReadAllBytesAsync(hand));
            foreach(var pair in generated)Assert.Equal(pair.Value,await File.ReadAllBytesAsync(Path.Combine(output,pair.Key)));
            var repeated=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.Equal("unchanged",updater.Apply(repeated,repeated.PlanSha256).Status);
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            foreach(var name in new[]{"yzp-file-library","yzp-relation-select"})Assert.Equal(File.ReadAllBytes(Path.Combine(root,"frontend/metarill_uni_admin/components",name,name+".vue")),File.ReadAllBytes(Path.Combine(output,"frontend/components",name,name+".vue")));
            var service=File.ReadAllText(Path.Combine(output,"backend/generated/Services/SampleContractService.g.cs"));Assert.Contains("actor.ProjectId!=\"810000000000000001\"",service);Assert.Contains("entity.SampleCustomerName",service);
            Assert.Contains("entity.InsertManagerRealName = actor.AccountRealName;",service);
            Assert.Contains("entity.UpdateManagerRealName = actor.AccountRealName;",service);
            Assert.DoesNotContain("entity.InsertUserName =",service);
            Assert.DoesNotContain("entity.UpdateUserName =",service);
            Assert.DoesNotContain("submitted.Add(\"update_user_name\")",service);
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>原Text为空类型别名，通配选择配置原样输出；未知或混合通配仍在写文件前拒绝。</summary>
    [Theory][InlineData("*")][InlineData("image,file,video")][InlineData("audio")][InlineData("*,image")]
    public async Task Original_text_and_file_modes_preserve_controls_or_reject(string accept)
    {
        var c=Catalog();var file=c.ConfigColumns.Single(column=>column.ControlKind=="FileLibrary");file.ControlDetail=JsonSerializer.Serialize(new{accept,accessMode="PROTECTED",maxCount=5});var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-source-controls");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));try
        {
            if(accept is "audio" or "*,image"){Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(c,directory,"Example.GlobalSource"));Assert.False(Directory.Exists(directory));return;}
            var generator=new CSharpGenerator();generator.Generate(c,directory,"Example.GlobalSource");var pages=Directory.GetFiles(Path.Combine(directory,"frontend/pages/yzp"),"*.vue").ToDictionary(path=>Path.GetFileName(path)!,File.ReadAllBytes);Assert.Contains(pages.Values,bytes=>System.Text.Encoding.UTF8.GetString(bytes).Contains("accept='"+accept+"'",StringComparison.Ordinal));
            foreach(var column in c.ConfigColumns.Where(column=>column.ControlKind=="Text"))column.ControlKind="";generator.Generate(c,directory,"Example.GlobalSource");foreach(var pair in pages)Assert.Equal(pair.Value,File.ReadAllBytes(Path.Combine(directory,"frontend/pages/yzp",pair.Key!)));
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>实际编译生成服务，普通和超级身份都不能用目录外项目读取全局记录。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Generated_service_rejects_wrong_project_before_query_execution(bool administrator)
    {
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-source-actor");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));try
        {
            new CSharpGenerator().Generate(Catalog(),Path.Combine(directory,"generated"),"Example.GlobalSourceActor");await File.WriteAllTextAsync(Path.Combine(directory,"generated/Services/SampleContractService.cs"),HandwrittenRule().Replace("Example.GlobalSource","Example.GlobalSourceActor",StringComparison.Ordinal));var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});
            var actor=new RuntimeActor(8,"真实范围校验",administrator,"810000000000000002","");
            foreach(var (name,page) in new[]{("SampleCustomer","81001"),("SampleContract","81002"),("SampleContractLine","81003")})
            {
                var mapper=Activator.CreateInstance(assembly.GetType("Example.GlobalSourceActor.Generated.Mappers."+name+"Mapper",true)!,session)!;
                var constructor=assembly.GetType("Example.GlobalSourceActor.Generated.Services."+name+"Service",true)!.GetConstructors().Single();
                var service=constructor.Invoke(constructor.GetParameters().Select(parameter=>parameter.ParameterType==typeof(DatabaseSession)?(object)session:parameter.ParameterType.IsInstanceOfType(mapper)?mapper:parameter.ParameterType==typeof(IIdGenerator)?new SnowflakeIdGenerator(902):parameter.ParameterType==typeof(IEnumerable<IRecordMutationObserver>)?Array.Empty<IRecordMutationObserver>():parameter.ParameterType==typeof(IEnumerable<IRecordMutationGuard>)?Array.Empty<IRecordMutationGuard>():null).ToArray());
                var query = service.GetType().GetMethod("Page" + page + "Async")!;
                // 查询可能在返回 Task 前拒绝，直接对照生成入口抛出的实际异常。
                await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await (Task)query.Invoke(
                    service, BindingFlags.DoNotWrapExceptions, null, [new PageRequest(), actor, CancellationToken.None], null)!);
                if(name=="SampleContract")
                {
                    var entity=Activator.CreateInstance(assembly.GetType("Example.GlobalSourceActor.Generated.Entities.SampleContract",true)!)!;var amount=entity.GetType().GetProperty("Amount")!;amount.SetValue(entity,-0.01m);
                    var hook = service.GetType().GetMethod("BeforeSave", BindingFlags.Instance | BindingFlags.NonPublic, null,
                        [entity.GetType(), typeof(RuntimeActor), typeof(bool), typeof(ISet<string>)], null)!;
                    var failure=Assert.Throws<TargetInvocationException>(()=>hook.Invoke(service,[entity,actor,true,new HashSet<string>()]));Assert.Equal("合同金额不能小于零",Assert.IsType<BusinessRuleException>(failure.InnerException).Message);
                    foreach(var value in new decimal?[]{0m,null}){amount.SetValue(entity,value);hook.Invoke(service,[entity,actor,false,new HashSet<string>()]);}Assert.Equal("v8-sample-preserved",service.GetType().GetMethod("SampleBusinessSentinel")!.Invoke(service,null));
                }
            }
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>无项目列全局父只在原List发布证明成立时省略项目谓词；缺证明不能降级放行。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public void File_parent_scope_reuses_published_global_source_proof(bool unproven)
    {
        var c=Catalog();var child=c.ConfigTables.Single(table=>table.TableName=="sample_contract_line");var page=c.ConfigPages.Single(page=>page.ConfigTableId==child.Id);
        var file=JsonSerializer.Deserialize<ColumnMetadata>(JsonSerializer.Serialize(c.ConfigColumns.Single(column=>column.ControlKind=="FileLibrary")))!;file.Id="89001";file.ConfigTableId=child.Id;c.ConfigColumns.Add(file);
        c.ConfigPageColumns.Add(new(){Id="89002",ConfigPageId=page.Id,ConfigColumnId=file.Id,YzProjectId=c.YzProjectId,IsShow=1,IsEdit=1});if(unproven)child.Extra.Remove("scopeKind");
        var context=new FileMetadataContext([c]);var snapshot=Assert.Single(context.Catalogs);var frozenPage=snapshot.ConfigPages.Single(item=>item.Id==page.Id);var method=typeof(FileMetadataContext).GetMethod("PageScope",BindingFlags.Instance|BindingFlags.NonPublic)!;
        if(unproven){var error=Assert.Throws<TargetInvocationException>(()=>method.Invoke(context,[snapshot,frozenPage]));Assert.IsType<NotSupportedException>(error.InnerException);return;}
        var scope=method.Invoke(context,[snapshot,frozenPage])!;var parent=Assert.Single(((IEnumerable)Property(scope,"Parents")).Cast<object>());Assert.Null(NullableProperty(parent,"Project"));Assert.True((bool)Property(parent,"HasSoftDelete"));
    }
    /// <summary>缺副本、表页发布或关系定义冲突在完整生成之前拒绝，不留下部分后端或页面。</summary>
    [Theory][InlineData("missingCache")][InlineData("wrongPath")][InlineData("unknownControl")][InlineData("sourceProject")][InlineData("targetPage")][InlineData("overlay")][InlineData("orderWithDifferentTable")][InlineData("orderWithUnknownField")][InlineData("auxiliaryFieldMissing")][InlineData("auxiliaryConflictingTable")]
    public void Unproven_source_never_writes_partial_application(string kind)
    {
        var c=Catalog();var source=c.ConfigTables.Single(table=>table.TableName=="sample_contract");var foreign=c.ConfigColumns.Single(column=>column.ConfigTableId==source.Id&&column.ControlKind=="List");var cache=c.ConfigColumns.Single(column=>column.ConfigTableId==source.Id&&column.Extra.ContainsKey("columnFullName"));
        if(kind=="missingCache")c.ConfigColumns.Remove(cache);if(kind=="wrongPath")cache.Extra["columnFullName"]=JsonSerializer.SerializeToElement("sample_customer.password");if(kind=="unknownControl")c.ConfigColumns.Single(column=>column.ConfigTableId==source.Id&&column.ColumnName=="name").ControlKind="UnknownInput";if(kind=="sourceProject")source.YzProjectId="810000000000000002";if(kind=="targetPage")c.ConfigPages.Single(page=>page.Id=="81001").YzProjectId="810000000000000002";if(kind=="overlay")c.ConfigPageColumns.Single(field=>field.ConfigColumnId==foreign.Id).Extra["controlDetail"]=JsonSerializer.SerializeToElement("{}");
        var raw = kind switch
        {
            "orderWithDifferentTable" => """{"orderBy":"name asc","table":"sample_contract"}""",
            "orderWithUnknownField" => """{"orderBy":"unpublished_field asc"}""",
            "auxiliaryFieldMissing" => """{"optionDetailField":"unpublished_field"}""",
            "auxiliaryConflictingTable" => """{"optionDetailField":"remarks","table":"sample_contract"}""",
            _ => null
        };
        if (raw is not null)
            c.ConfigPageColumns.Single(field => field.ConfigColumnId == foreign.Id).Extra["controlDetail"] =
                JsonSerializer.SerializeToElement(raw);
        var directory=Path.Combine(Path.GetTempPath(),"metarill-global-source-reject",Guid.NewGuid().ToString("N"));Assert.ThrowsAny<Exception>(()=>new CSharpGenerator().Generate(c,directory,"Example.GlobalSourceReject"));Assert.False(Directory.Exists(directory));
    }
    /// <summary>固定公开样板来自已冻结Java原元数据及实际DDL转换，不读本机私有配置。</summary>
    internal static MetadataCatalog Catalog()=>JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"Fixtures/v8-global-cached-sample.json")),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    /// <summary>金额规则属于手写partial，再生成不能覆盖；由后续真实保存验收验证回滚行为。</summary>
    internal static string HandwrittenRule()=>"""
using Example.GlobalSource.Generated.Entities;
using Metarill.Core.Security;
using Metarill.Core.Contracts;
namespace Example.GlobalSource.Generated.Services;
/// <summary>原样板手写金额校验。</summary>
public partial class SampleContractService
{
    /// <summary>原样板手写扩展的保留标记。</summary>
    public string SampleBusinessSentinel()=>"v8-sample-preserved";
    /// <summary>对象校验在原事务内运行，负金额不能写入。</summary>
    partial void BeforeSave(SampleContract entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
    {
        if(entity.Amount is{} amount&&amount<0)throw new BusinessRuleException("合同金额不能小于零");
    }
}
""";
    /// <summary>只观察冻结计划的私有只读属性，不扩宽生产API。</summary>
    private static object Property(object target,string name)=>NullableProperty(target,name)??throw new InvalidOperationException("测试计划属性不存在："+name);
    private static object? NullableProperty(object target,string name)=>target.GetType().GetProperty(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!.GetValue(target);
}
