using System.Reflection;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>真实生成候选、读图和 Excel 名称入口共用带逻辑条件的发布页。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class NestedCrossCandidateGenerationTests
{
    [Theory]
    [InlineData(false,"ordinary")]
    [InlineData(true,"ordinary")]
    [InlineData(false,"row-project")]
    [InlineData(true,"without-project")]
    [InlineData(false,"cached-ordinary")]
    [InlineData(true,"cached-global")]
    [InlineData(false,"ordinary",true)]
    [InlineData(true,"without-project",true)]
    [InlineData(false,"cached-ordinary",true)]
    [InlineData(true,"cached-global",true)]
    [InlineData(false,"ordinary",false,true)]
    [InlineData(false,"row-project",false,true)]
    [InlineData(true,"without-project",true,true)]
    [InlineData(false,"cached-ordinary",true,true)]
    [InlineData(true,"cached-global",false,true)]
    [InlineData(true,"cached-global",true,true)]
    [InlineData(false,"cached-ordinary",true,true,true)]
    [InlineData(true,"cached-global",false,true,true)]
    [InlineData(true,"cached-global",true,true,true)]
    [InlineData(true,"cached-global",false,true,true,true)]
    [InlineData(true,"cached-global",true,true,true,true)]
    [InlineData(false,"ordinary",true,true,false,true)]
    [InlineData(true,"cached-ordinary",true,true,false,true)]
    [InlineData(false,"row-project",false,false,false,false,true)]
    [InlineData(true,"cached-global",true,false,false,false,true)]
    public async Task Logical_target_page_keeps_nested_scope_after_metadata_publication(
        bool shared,string mode,bool selfTreeScope=false,bool textKey=false,bool globalSource=false,bool joinedFilter=false,
        bool projectLevel=false)
    {
        const string ns="Example.NestedCrossScope";
        var catalog=Catalog(shared,mode,selfTreeScope);
        if(globalSource)
            catalog.ConfigTables.Single(table=>table.Id=="90").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(textKey)PublishOuterTextRoot(catalog,mode,selfTreeScope);
        var projectJoinedCondition=joinedFilter&&mode!="cached-global";
        if(joinedFilter)PublishJoinedCondition(catalog,selfTreeScope&&mode!="ordinary",projectJoinedCondition);
        if(projectLevel)
        {
            var dictionary=catalog.ConfigPages.Single(page=>page.Id=="201");
            dictionary.WhereSql+=" AND yz_project_id=@current_yz_project_id";
            dictionary.Extra["type"]=JsonSerializer.SerializeToElement(1);
            if(!catalog.ConfigColumns.Any(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id"))
                catalog.ConfigColumns.Add(new(){Id="8901",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                    ColumnName="yz_project_id",LogicalType="int64"});
        }
        var before=JsonSerializer.Serialize(catalog);
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="90");
        var page=Assert.Single(table.Pages);
        var control=table.Columns.Single(column=>column.Source.Id=="9004");
        var proof=CrossTableWriteCompilation.Resolve(model,table,page,control);
        Assert.True(proof.Definition is not null,proof.Reason);
        var plans=CrossTableWriteCompilation.ForService(model,table,page);
        var plan=Assert.Single(plans,item=>item.Read.Source.Source.Id=="9004");
        if(mode=="cached-global"||shared&&selfTreeScope)Assert.Single(SharedCrossTableCompilation.ForPage(model,table,page).Groups);
        else Assert.Single(plans);
        Assert.Equal(textKey,plan.Read.Levels[0].TextKey);
        Assert.True(selfTreeScope?FixedPageConditionCompilation.HasSelfTreeFields(plan.Read.Levels[0].Page):
            FixedPageConditionCompilation.HasCrossFields(plan.Read.Levels[0].Page));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var cached=mode.StartsWith("cached-",StringComparison.Ordinal);
        if(cached)
        {
            var maintenance=MixedRelationPropagationCompilation.ForModel(model);
            if(globalSource)Assert.True(table.HasScopedGlobalCache);
            Assert.Contains("outer_root_name",maintenance.MixedSourceColumns[table.Source.TableName]);
            Assert.Contains(maintenance.MixedTargets,target=>target.Contains(selfTreeScope?"visibility":"country",StringComparison.Ordinal));
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-nested-scope");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var service=await File.ReadAllTextAsync(Path.Combine(output,"Services/ScopedCandidateOuterService.g.cs"));
            Assert.Contains("CompileCrossLevelCandidate(\"2\",\"201\"",service);
            Assert.Contains("CrossTargetPlan900_9004_0.BindAccount(actor)",service);
            Assert.Contains("CrossTargetRows900_9004_0Async(actor,",service);
            Assert.Contains("reader.CurrentRowsAsync(plan,bound",service);
            Assert.Contains("CrossExcelFind900_9004Async",service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type=assembly.GetType(ns+".Generated.Services.ScopedCandidateOuterService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            if(mode=="row-project")
            {
                var inner=model.Tables.Single(item=>item.Source.Id=="2");
                var candidateType=assembly.GetType(ns+".Generated.Services."+inner.Name+"Service",true)!;
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(candidateType.TypeHandle);
                const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
                var candidate=Assert.IsType<NonRedundantReadPlan>(candidateType.GetField("CandidateReadPlan201",flags)!.GetValue(null));
                var business=Assert.IsType<NonRedundantReadPlan>(candidateType.GetField("ReadPlan202",flags)!.GetValue(null));
                Assert.Null(candidateType.GetField("CandidateReadPlan202",flags));
                Assert.Null(candidateType.GetField("PageMultiGlobalParent202",flags));
                Assert.Contains("b.`yz_project_id`=@project_scope_number",Scope(business));
                Assert.Equal(projectLevel,Scope(candidate).Contains("b.`yz_project_id`=@project_scope_number",StringComparison.Ordinal));
                var actor=new Metarill.Core.Security.RuntimeActor(1,"范围测试",false,catalog.YzProjectId,"5");
                Assert.Throws<UnauthorizedAccessException>(()=>candidate.BindAccount(actor));
                candidate.BindAccount(actor with{StoreId=9007199254740993L});
                var innerService=await File.ReadAllTextAsync(Path.Combine(output,$"Services/{inner.Name}Service.g.cs"));
                Assert.Contains("LogicalParentScope202",innerService);
                Assert.Contains("await VerifyLogicalParent202Async(entity,actor,parentId,cancellationToken)",innerService);
                Assert.Throws<NotSupportedException>(()=>GlobalCrossTableTarget.RequireCrossTableCandidate(
                    catalog,inner.Source,catalog.ConfigPages.Single(item=>item.Id=="202")));
            }
            var targetPlan=(NonRedundantReadPlan)type.GetField("CrossTargetPlan900_9004_0",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
            Assert.Equal(textKey?new[]{"id","name","business_key"}:new[]{"id","name"},targetPlan.OutputTypes.Keys);
            if(projectLevel)Assert.Contains("b.`yz_project_id`=@project_scope_number",Scope(targetPlan));
            if(joinedFilter)Assert.Contains(".`availability`",Scope(targetPlan));
            if(projectJoinedCondition)
            {
                Assert.Contains(".`is_listed`",PlanSql(targetPlan,"From")+Scope(targetPlan));
                Assert.Contains(".`yz_project_id`",Scope(targetPlan));
            }
            if(textKey)
            {
                Assert.Contains("FixedReadFilter.ForTextTree(\"business_key\",",service);
                Assert.Contains("PathByKeyAsync",service);
                var actor=new Metarill.Core.Security.RuntimeActor(1,"账号范围",false,catalog.YzProjectId,"5");
                Assert.Throws<UnauthorizedAccessException>(()=>targetPlan.BindAccount(actor));
                targetPlan.BindAccount(actor with {StoreId=9007199254740993L,MerchantId=33});
            }
            if(selfTreeScope&&!cached)
            {
                var read=Assert.IsType<NonRedundantReadPlan>(type.GetField("ReadPlan900",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(read)!;
                var sql=Assert.IsType<string>(mysql.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(mysql,["outer_root_name"]));
                Assert.Contains("WITH RECURSIVE",sql);
                Assert.Contains(".`visibility_id`",sql);
                Assert.Contains(".`store_id`=@",sql);
                if(projectJoinedCondition)
                {
                    Assert.Contains(".`availability`",sql);
                    Assert.Contains(".`is_listed`",PlanSql(read,"From")+sql);
                }
                Assert.DoesNotContain("不可选路径",sql);
                var actor=new Metarill.Core.Security.RuntimeActor(12,"候选测试",false,catalog.YzProjectId,"5");
                Assert.Throws<UnauthorizedAccessException>(()=>read.BindAccount(actor));
                read.BindAccount(actor with{StoreId=9007199254740993L});
                Assert.Contains("LogicalParentScope900",service);
                Assert.Contains("Export900Async",service);
                var registry=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
                var frozen=registry.Catalogs.Single();
                var fileScope=registry.GetType().GetMethod("PageScope",BindingFlags.Instance|BindingFlags.NonPublic)!
                    .Invoke(registry,[frozen,frozen.ConfigPages.Single(item=>item.Id=="900")]);
                Assert.NotNull(fileScope);
            }
            if(cached)
            {
                Assert.Contains("RecursiveCandidate=global::",service);
                Assert.Contains("RedundantSharedParentScopeSql.Apply(query",service);
                Assert.Contains("VerifySharedR1Parent900Async",service);
                Assert.Single(SharedRedundantParentCompilation.AccountPlans(model,table,page));
                var maintenance=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!;
                var published=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(maintenance.GetProperty("Catalog")!.GetValue(null));
                Assert.Contains("outer_root_name",published.MixedSourceColumns[table.Source.TableName]);
                if(textKey)Assert.Contains("business_key",published.MixedTargetKeys(plan.Read.Levels[0].Target.Source.TableName));
                Assert.Contains(published.MixedTargets,target=>target.Contains(selfTreeScope?"visibility":"country",StringComparison.Ordinal));
                if(joinedFilter)Assert.Contains("scoped_candidate_company",published.MixedTargets);
                var entity=assembly.GetType(ns+".Generated.Entities.ScopedCandidateOuter",true)!;
                using var database=new Metarill.Data.DatabaseSession(new(){ExpectedDatabase="offline",
                    ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused"});
                var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.ScopedCandidateOuterMapper",true)!,[database]);
                var arguments=new object?[type.GetConstructors().Single().GetParameters().Length];
                arguments[0]=database;arguments[1]=mapper;
                arguments[2]=new Metarill.Core.Security.SnowflakeIdGenerator(864);
                arguments[3]=Array.Empty<Metarill.Core.Persistence.IRecordMutationObserver>();
                var instance=Activator.CreateInstance(type,arguments)!;
                var scope=type.GetMethod("Scope900",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var account=new Metarill.Core.Security.RuntimeActor(1,"父范围测试",false,catalog.YzProjectId,"5"){StoreId=9007199254740993L,MerchantId=33};
                var parent=textKey&&mode=="cached-global"?"root-001":"9007199254742000";
                var query=scope.Invoke(instance,[account,parent,false])!;
                var sql=(string)GetType().GetMethod(nameof(Sql),BindingFlags.Static|BindingFlags.NonPublic)!.MakeGenericMethod(entity).Invoke(null,[query])!;
                Assert.Contains("r1_page_0_0_recursive_mt_candidate_",sql);
                Assert.Contains("rp0",sql);
                if(projectLevel)Assert.Contains("rp0.`yz_project_id`",sql);
                if(joinedFilter)Assert.Contains(".`availability`",sql);
                if(projectJoinedCondition)
                {
                    Assert.Contains(".`is_listed`",sql);
                    Assert.Contains("a.`yz_project_id`",sql);
                    AssertJoinedMaintenance(published);
                }
                if(globalSource)
                {
                    Assert.Contains("a.`yz_project_id`",sql);
                    Assert.IsType<UnauthorizedAccessException>(Assert.Throws<TargetInvocationException>(()=>
                        scope.Invoke(instance,[account with{ProjectId="999"},parent,false])).InnerException);
                    Assert.NotNull(assembly.GetType(ns+".Generated.GeneratedRelationMutation",true)!
                        .GetField("Plan",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                }
                if(textKey)Assert.Contains("BINARY rp0.`business_key`",sql);
                Assert.DoesNotContain("不可选路径",sql);
                Assert.IsType<UnauthorizedAccessException>(Assert.Throws<TargetInvocationException>(()=>
                    scope.Invoke(instance,[account with{StoreId=null},parent,false])).InnerException);
                var registry=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
                var frozen=registry.Catalogs.Single();
                Assert.NotNull(registry.GetType().GetMethod("PageScope",BindingFlags.Instance|BindingFlags.NonPublic)!
                    .Invoke(registry,[frozen,frozen.ConfigPages.Single(item=>item.Id=="900")]));
            }
            if(mode is "row-project" or "without-project" or "cached-global")
            {
                var actor=new Metarill.Core.Security.RuntimeActor(1,"异项目账号",false,"999","5"){StoreId=9007199254740993L,MerchantId=33};
                using var session=new Metarill.Data.DatabaseSession(new(){ExpectedDatabase="offline",
                    ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused"});
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>new NonRedundantReader(session)
                    .RowsAsync(targetPlan.BindAccount(actor),[],[],1,projectId:actor.ProjectId));
            }
            if(shared||mode=="row-project")
            {
                // 完整应用重新生成必须识别新增运行时文件，也要重新证明精简目录里的候选范围。
                var packager=new ApplicationPackager();
                var root=NonRedundantApplicationFixture.Root();
                var installed=Path.Combine(directory,"installed");
                var candidate=Path.Combine(directory,"candidate");
                packager.Create(catalog,installed,ns,root);
                packager.Create(catalog,candidate,ns,root);
                var updater=new LocalGenerationUpdater();
                var update=updater.Preview(installed,candidate,["sync-runtime","generate-all-page"]);
                Assert.True(update.CanApply);
                Assert.Equal("unchanged",updater.Apply(update,update.PlanSha256).Status);
                if(textKey&&mode=="cached-global"&&!selfTreeScope||projectJoinedCondition&&cached)
                {
                    foreach(var operation in new[]{"restore","build"})
                        await NonRedundantApplicationFixture.BuildAsync(candidate,operation);
                }
            }
            Assert.Equal(before,JsonSerializer.Serialize(catalog));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>两个逻辑父路径都使用全局字典实际发布的项目和递归筛选。</summary>
    [Theory]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public async Task Compound_global_parent_preserves_project_and_recursive_dictionary_scope(bool selfTree,bool nestedCross)
    {
        const string ns="Example.CompoundRecursiveParent";
        var catalog=Catalog(false,"row-project",selfTree);
        var dictionary=catalog.ConfigPages.Single(page=>page.Id=="201");
        dictionary.Extra["type"]=JsonSerializer.SerializeToElement(1);
        dictionary.WhereSql+=" AND yz_project_id=@current_yz_project_id";
        if(selfTree&&nestedCross)dictionary.WhereSql+=" AND country_name <> '禁用国家'";
        var outer=catalog.ConfigPages.Single(page=>page.Id=="900");
        if(!selfTree)
        {
            outer.WhereSql+=" AND outer_root_id=@parent_id";
            catalog.ConfigColumns.Add(new(){Id="9010",ConfigTableId="90",YzProjectId=catalog.YzProjectId,
                ColumnName="attachments",LogicalType="string",ColumnLength="max",ControlKind="FileLibrary",
                ControlDetail="""{"accessMode":"PROTECTED","maxCount":3}"""});
            catalog.ConfigPageColumns.Add(new(){Id="9009010",ConfigPageId=outer.Id,ConfigColumnId="9010",
                YzProjectId=catalog.YzProjectId,IsEdit=1,IsShow=1});
        }
        outer.WhereSql+=" AND second_root_id=@parent_id";
        var original=catalog.ConfigColumns.Single(column=>column.Id=="9004");
        catalog.ConfigColumns.Add(new(){Id="9005",ConfigTableId="90",YzProjectId=catalog.YzProjectId,
            ColumnName="second_leaf_id",LogicalType=original.LogicalType,ControlKind=original.ControlKind,
            LinkConfigTableId=original.LinkConfigTableId,ControlDetail=original.ControlDetail
                .Replace("\"outer_root\"","\"second_root\"",StringComparison.Ordinal)
                .Replace("\"outer_leaf\"","\"second_leaf\"",StringComparison.Ordinal)});
        catalog.ConfigPageColumns.Add(new(){Id="9009005",ConfigPageId=outer.Id,ConfigColumnId="9005",
            YzProjectId=catalog.YzProjectId,IsEdit=1,IsShow=1});

        Assert.Equal(dictionary.Id,NonRedundantReads.MultiGlobalParentPageId(catalog,"90",outer.Id));
        var parent=NonRedundantReads.CompileMultiGlobalParent(catalog,"90",outer.Id);
        var actor=new Metarill.Core.Security.RuntimeActor(1,"实际门店",false,catalog.YzProjectId,"5"){StoreId=9007199254740993L};
        Assert.Throws<UnauthorizedAccessException>(()=>parent.BindAccount(actor with{StoreId=null}));
        var bound=parent.BindAccount(actor);
        var scope=Scope(bound);
        Assert.Contains("b.`yz_project_id`=@project_scope_number",scope);
        Assert.Contains("b.`store_id`",scope);
        if(selfTree)
        {
            Assert.Contains("WITH RECURSIVE",scope);
            Assert.Contains("`scoped_candidate_visibility`",scope);
            // 具备项目列的共享字典仍须显式绑定发布项目，才能读取项目内自树。
            var publishedCondition=dictionary.WhereSql;
            dictionary.WhereSql=publishedCondition.Replace(" AND yz_project_id=@current_yz_project_id","",StringComparison.Ordinal);
            Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileMultiGlobalParent(catalog,"90",outer.Id));
            dictionary.WhereSql=publishedCondition;
        }
        if(nestedCross)Assert.Contains("nr_cross_full_country",PlanSql(bound,"From"));
        new FrontendPackager().Validate(catalog);
        var files=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
        var frozen=Assert.Single(files.Catalogs);
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var fileScope=files.GetType().GetMethod("PageScope",hidden)!
            .Invoke(files,[frozen,frozen.ConfigPages.Single(item=>item.Id==outer.Id)])!;
        var filePaths=(System.Collections.IEnumerable)fileScope.GetType().GetProperty("Crosses",hidden)!.GetValue(fileScope)!;
        Assert.Equal(2,filePaths.Cast<object>().Count());

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-compound-recursive-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.ScopedCandidateOuterService",true)!;
            const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
            foreach(var field in new[]{"CrossTargetPlan900_9004_0","CrossTargetPlan900_9005_0"})
            {
                var plan=Assert.IsType<NonRedundantReadPlan>(service.GetField(field,flags)!.GetValue(null));
                Assert.Contains("b.`yz_project_id`=@project_scope_number",Scope(plan.BindAccount(actor)));
            }
            var source=await File.ReadAllTextAsync(Path.Combine(output,"Services/ScopedCandidateOuterService.g.cs"));
            Assert.Contains("\"outer_root_id\",\"mt_parent_0\"",source);
            Assert.Contains("\"second_root_id\",\"mt_parent_1\"",source);
            Assert.Contains("await VerifyLogicalParent900Async(entity,actor,parentId,cancellationToken)",source);
            Assert.Contains("Export900Async",source);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>读取实际编译出的根表条件，核对普通页和候选页各自的行归属。</summary>
    private static string Scope(NonRedundantReadPlan plan)=>PlanSql(plan,"Scope");

    private static string PlanSql(NonRedundantReadPlan plan,string property)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",flags)!.GetValue(plan)!;
        return Assert.IsType<string>(mysql.GetType().GetProperty(property,flags)!.GetValue(mysql));
    }

    /// <summary>冻结维护计划保留字典的筛选列与可见列，避免改名或失效后漏掉来源行。</summary>
    private static void AssertJoinedMaintenance(Metarill.Data.Relations.RelationMaintenanceCatalog published)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(published.GetType().GetProperty("Plans",hidden)!.GetValue(published));
        var plan=plans["90"]!;
        Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
        var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
        var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(read.GetType().GetProperty("Reverse",hidden)!.GetValue(read));
        var fields=reverse.Cast<object>()
            .Where(entry=>entry.GetType().GetProperty("TargetTable")!.GetValue(entry) is "scoped_candidate_company")
            .Select(entry=>Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(
                entry.GetType().GetProperty("Outputs")!.GetValue(entry)))
            .SelectMany(outputs=>outputs.GetValueOrDefault("outer_root_name")??new HashSet<string>(StringComparer.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("availability",fields);
        Assert.Contains("is_listed",fields);
    }

    private static string Sql<T>(FreeSql.ISelect<T> query) where T:class=>query.ToSql();

    /// <summary>实际候选页同时包含级联范围、固定联接条件和账号等值，覆盖物理及联接显示名。</summary>
    private static void PublishJoinedCondition(MetadataCatalog catalog,bool joinedName,bool projectScoped)
    {
        const string companyId="94";
        const string companyPageId="940";
        var project=catalog.YzProjectId;
        var candidate=catalog.ConfigPages.Single(page=>page.Id=="201");
        candidate.WhereSql+=" AND company_available=1";
        var company=new TableMetadata{Id=companyId,TableName="scoped_candidate_company",YzProjectId=project,IsRongyu=1};
        var companyPage=new PageMetadata{Id=companyPageId,ConfigTableId=companyId,YzProjectId=project,YzAdminTypeId="5",Name="原联接字典"};
        if(projectScoped)
        {
            companyPage.WhereSql="yz_project_id=@current_yz_project_id AND is_listed=1";
            catalog.ConfigColumns.AddRange([
                new(){Id="9404",ConfigTableId=companyId,YzProjectId=project,ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id="9405",ConfigTableId=companyId,YzProjectId=project,ColumnName="is_listed",LogicalType="int32"}
            ]);
        }
        else company.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigTables.Add(company);
        catalog.ConfigColumns.AddRange([
            new(){Id="9401",ConfigTableId=companyId,YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="9402",ConfigTableId=companyId,YzProjectId=project,ColumnName="name",LogicalType="string"},
            new(){Id="9403",ConfigTableId=companyId,YzProjectId=project,ColumnName="availability",LogicalType="int32"},
            new(){Id="9411",ConfigTableId="2",YzProjectId=project,ColumnName="company_id",LogicalType="int64",
                ControlKind="List",LinkConfigTableId=companyId,
                ControlDetail="""{"tableId":"94","pageId":"940","nameField":"name"}"""},
            new(){Id="9412",ConfigTableId="2",YzProjectId=project,ColumnName="company_available",LogicalType="int32",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("company.availability")}}
        ]);
        catalog.ConfigPages.Add(companyPage);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="9409402",YzProjectId=project,ConfigPageId=companyPageId,ConfigColumnId="9402",IsShow=1},
            new(){Id="9409403",YzProjectId=project,ConfigPageId=companyPageId,ConfigColumnId="9403",IsShow=1}
        ]);
        if(!joinedName)return;
        var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="name");
        label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.name");
    }

    /// <summary>共享根的文本键只替换节点身份，内层逻辑字段和账号范围保持原发布配置。</summary>
    private static void PublishOuterTextRoot(MetadataCatalog catalog,string mode,bool selfTreeScope)
    {
        var target=catalog.ConfigTables.Single(table=>table.Id=="2");
        const string keyId="nested_business_key";
        const string indexId="nested_business_index";
        catalog.ConfigColumns.Add(new(){Id=keyId,ConfigTableId=target.Id,ColumnName="business_key",
            LogicalType="string",ColumnLength="50",IsDbNotNull=1,YzProjectId=catalog.YzProjectId});
        catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id=indexId,configTableId=target.Id,isUnique=1}));
        var global=GlobalCrossTableTarget.Declared(target);
        if(!global)
        {
            var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&column.ColumnName=="yz_project_id");
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id=indexId+"_project",configIndexId=indexId,configColumnId=project.Id,sortNo=1}));
        }
        catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id=indexId+"_key",configIndexId=indexId,configColumnId=keyId,sortNo=global?1:2}));
        foreach(var column in catalog.ConfigColumns.Where(column=>column.ConfigTableId=="90"&&column.ControlKind=="CascadeTree"))
        {
            var definition=System.Text.Json.Nodes.JsonNode.Parse(column.ControlDetail)!;
            definition["levels"]![0]!["idField"]="business_key";
            column.ControlDetail=definition.ToJsonString();
        }
        catalog.ConfigColumns.Add(new(){Id="9008",ConfigTableId="90",ColumnName="outer_root_id",
            LogicalType="string",ColumnLength="50",YzProjectId=catalog.YzProjectId});
        foreach(var column in catalog.ConfigColumns.Where(column=>column.Id is "9104" or "9204"))
        {
            column.LogicalType="string";
            column.ColumnLength="50";
            if(global)column.LinkConfigTableId="";
        }
        if(!mode.StartsWith("cached-",StringComparison.Ordinal)&&!selfTreeScope)
            catalog.ConfigPages.Single(page=>page.Id=="900").WhereSql+=" AND outer_root_id=@parent_id";
    }

    private static MetadataCatalog Catalog(bool shared,string mode,bool selfTreeScope)
    {
        var catalog=shared?SharedCrossTableSparseGenerationTests.Catalog("string","int64"):
            NonRedundantCrossFullTests.Catalog("string","int64",false);
        // 无父参数的原目标页保留可见名称，父子页面继续由原范围区分。
        var inner=catalog.ConfigTables.Single(item=>item.Id=="2");
        var innerPage=catalog.ConfigPages.Single(item=>item.Id=="201");
        var logicalName=selfTreeScope?"visibility_name":"country_name";
        innerPage.WhereSql+=$" AND {logicalName} <> '不可选路径' AND store_id=@current_store_id";
        if(mode is "row-project" or "without-project" or "cached-global")
        {
            inner.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            innerPage.WhereSql=$"{logicalName} <> '不可选路径' AND store_id=@current_store_id";
        }
        if(mode=="row-project")
        {
            // 复制的父级业务页仍按项目读取，仅原目标页发布全局候选。
            Assert.Contains(innerPage.Extra.GetValueOrDefault("type").ToString(),new[]{"1","2"});
            foreach(var sibling in catalog.ConfigPages.Where(page=>page.ConfigTableId==inner.Id&&page.Id!=innerPage.Id))
                sibling.Extra.Remove("type");
        }
        if(mode is "without-project" or "cached-global")
        {
            var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId==inner.Id&&column.ColumnName=="yz_project_id");
            catalog.ConfigColumns.Remove(project);
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==project.Id);
        }
        catalog.ConfigColumns.Add(new(){Id="8900",ConfigTableId=inner.Id,ColumnName="store_id",LogicalType="int64"});
        catalog.ConfigTables.AddRange([
            new(){Id="90",TableName="scoped_candidate_outer",IsRongyu=0},
            new(){Id="91",TableName="scoped_candidate_leaf",IsRongyu=1}
        ]);
        foreach(var id in new[]{"90","91"})
        {
            catalog.ConfigColumns.AddRange([
                new(){Id=id+"01",ConfigTableId=id,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id=id+"02",ConfigTableId=id,ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id=id+"03",ConfigTableId=id,ColumnName="name",Name="记录名",LogicalType="string",SortNo=-1}
            ]);
            catalog.ConfigPages.Add(new(){Id=id+"0",ConfigTableId=id,Name="原候选页",YzAdminTypeId="5",
                WhereSql="yz_project_id=@current_yz_project_id",IsNew=1,IsSave=1,
                IsImport=id=="90"?1:0,IsExport=id=="90"?1:0});
            catalog.ConfigMenus.Add(new(){Id="800"+id,YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",Name="原候选",Kind="GENERATED_PAGE",ConfigPageId=id+"0"});
        }
        if(mode.StartsWith("cached-",StringComparison.Ordinal))
        {
            catalog.ConfigTables.Single(table=>table.Id=="90").IsRongyu=1;
            catalog.ConfigColumns.Add(new(){Id="9009",ConfigTableId="90",ColumnName="store_id",LogicalType="int64"});
            var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="900");
            sourcePage.WhereSql+=" AND store_id=@current_store_id AND "+
                (mode=="cached-global"?"outer_root_id":"outer_leaf_id")+"=@parent_id";
            catalog.ConfigColumns.Add(new(){Id="9010",ConfigTableId="90",ColumnName="attachments",Name="附件",
                LogicalType="string",ColumnLength="max",ControlKind="FileLibrary",
                ControlDetail="{\"accessMode\":\"PROTECTED\",\"maxCount\":3}"});
        }
        catalog.ConfigColumns.Add(new(){Id="9104",ConfigTableId="91",ColumnName="root_id",LogicalType="int64",LinkConfigTableId=inner.Id});
        catalog.ConfigColumns.Add(new(){Id="9004",ConfigTableId="90",ColumnName="outer_leaf_id",Name="跨表候选",
            LogicalType="int64",ControlKind="CascadeTree",LinkConfigTableId="91",
            ControlDetail=JsonSerializer.Serialize(new
            {
                sourceMode="crossTable",
                levels=new object[]{
                    new{table=inner.TableName,columnPrefix="outer_root",nameField="name"},
                    new{table="scoped_candidate_leaf",columnPrefix="outer_leaf",nameField="name",parentField="root_id"}
                }
            })});
        if(mode=="cached-global"||selfTreeScope&&shared)
        {
            // 两条分支共享同一个递归候选层，验证生成、路径投影和附件父级共用该范围。
            catalog.ConfigTables.Add(new(){Id="92",TableName="scoped_candidate_alternate",IsRongyu=1});
            foreach(var column in catalog.ConfigColumns.Where(item=>item.ConfigTableId=="91").ToArray())
            {
                var copy=JsonSerializer.Deserialize<ColumnMetadata>(JsonSerializer.Serialize(column))!;
                copy.Id="92"+column.Id[2..];
                copy.ConfigTableId="92";
                catalog.ConfigColumns.Add(copy);
            }
            catalog.ConfigPages.Add(new(){Id="920",ConfigTableId="92",Name="原备用候选页",YzAdminTypeId="5",
                WhereSql="yz_project_id=@current_yz_project_id",IsNew=1,IsSave=1});
            var control=catalog.ConfigColumns.Single(item=>item.Id=="9004");
            catalog.ConfigColumns.Add(new(){Id="9005",ConfigTableId="90",ColumnName="outer_alt_id",Name="备用候选",
                LogicalType="int64",ControlKind="CascadeTree",LinkConfigTableId="92",
                ControlDetail=control.ControlDetail.Replace("scoped_candidate_leaf","scoped_candidate_alternate",StringComparison.Ordinal)
                    .Replace("outer_leaf","outer_alt",StringComparison.Ordinal)});
        }
        if(selfTreeScope)
        {
            var global=mode is "without-project" or "cached-global";
            var cached=mode.StartsWith("cached-",StringComparison.Ordinal);
            var visibility=new TableMetadata{Id="93",TableName="scoped_candidate_visibility",IsRongyu=1};
            if(global)visibility.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigTables.Add(visibility);
            catalog.ConfigColumns.AddRange([
                new(){Id="9301",ConfigTableId="93",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="9302",ConfigTableId="93",ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id="9303",ConfigTableId="93",ColumnName="name",LogicalType="string"},
                new(){Id="9304",ConfigTableId="93",ColumnName="parent_id",LogicalType="int64",LinkConfigTableId="93"},
                new(){Id="9305",ConfigTableId="93",ColumnName="status",LogicalType="int32"},
                new(){Id="8999",ConfigTableId=inner.Id,ColumnName="visibility_id",LogicalType="int64",ControlKind="CascadeTree",
                    LinkConfigTableId="93",ControlDetail="""{"sourceMode":"selfTree","selfTree":{"table":"scoped_candidate_visibility","parentField":"parent_id"}}"""}
            ]);
            if(!cached)
            {
                catalog.ConfigColumns.Add(new(){Id="9010",ConfigTableId="90",ColumnName="attachments",Name="附件",LogicalType="string",ColumnLength="max",
                    ControlKind="FileLibrary",ControlDetail="""{"accessMode":"PROTECTED","maxCount":3}"""});
                catalog.ConfigPages.Single(page=>page.Id=="900").WhereSql+=" AND outer_root_id=@parent_id";
            }
            else if(!global)
            {
                catalog.ConfigColumns.AddRange([
                    new(){Id="9306",ConfigTableId="93",ColumnName="merchant_id",LogicalType="int64"},
                    new(){Id="9011",ConfigTableId="90",ColumnName="merchant_id",LogicalType="int64"}
                ]);
                catalog.ConfigPages.Single(page=>page.Id=="900").WhereSql+=" AND merchant_id=@current_merchant_id";
            }
            if(!global)catalog.ConfigColumns.Add(new(){Id="8998",ConfigTableId=inner.Id,ColumnName="visibility_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("visibility.name")}});
            var condition=global?"status=1":"yz_project_id=@current_yz_project_id AND status=1";
            if(cached&&!global)condition+=" AND merchant_id=@current_merchant_id";
            catalog.ConfigPages.Add(new(){Id="930",ConfigTableId="93",YzAdminTypeId="5",WhereSql=condition});
        }
        foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId is "90" or "91" or "92" or "93"))
            foreach(var column in catalog.ConfigColumns.Where(item=>item.ConfigTableId==page.ConfigTableId&&item.ColumnName!="yz_project_id"))
                catalog.ConfigPageColumns.Add(new(){Id=page.Id+column.Id,ConfigPageId=page.Id,ConfigColumnId=column.Id,IsEdit=1,IsShow=1});
        foreach(var record in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns)
            .Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns).Where(record=>record.YzProjectId.Length==0))
            record.YzProjectId=catalog.YzProjectId;
        return catalog;
    }
}
