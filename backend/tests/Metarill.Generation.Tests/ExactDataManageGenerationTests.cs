using System.Reflection;
using System.Text.Json;
using FreeSql;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>执行实际生成程序集与ORM SQL，不连接数据库；不能代替正式Web/实库范围验收。</summary>
public sealed class ExactDataManageGenerationTests
{
    /// <summary>普通及含联接读取模型实际编译；隐藏匹配依赖只附加到SQL，不进入VO。</summary>
    [Theory]
    [InlineData(false,false)][InlineData(true,false)][InlineData(false,true)][InlineData(true,true)]
    public async Task Actual_generated_scope_is_parameterized_and_operation_specific(bool nonredundant,bool timeMatch)
    {
        var catalog=Catalog(nonredundant);
        var matchName=timeMatch?"shift_time":Match(nonredundant);
        if(timeMatch)
        {
            catalog.ConfigColumns.Add(new(){Id="194800",ConfigTableId="1",ColumnName=matchName,LogicalType="time",YzProjectId=catalog.YzProjectId});
            catalog.ConfigPages.Single(item=>item.Id=="101").Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(matchName);
        }
        var model=GenerationModel.Create(catalog,"Example.ExactScope");var table=model.Tables.Single(table=>table.Source.Id=="1");var page=table.Pages.Single(page=>page.Source.Id=="101");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-exact-scope");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);
            var source=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services",table.Name+"Service.g.cs"));
            Assert.Contains("RecordMutationOperation.Import ? \"import\" : \"update\"",source);
            Assert.Contains("\"export\"",source);Assert.Contains("\"delete\"",source);Assert.Contains("\"copy\"",source);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="metarill_business_test",ConnectionString="Server=127.0.0.1;Database=metarill_business_test;User ID=unused;Password=unused;"});
            var actor=new RuntimeActor(1,"离线范围",false,catalog.YzProjectId,page.Source.YzAdminTypeId);var authorization=new Authorization(actor);
            var matchText=timeMatch?"""["-30:01:02.123456","12:00:00"]""":"""["只允许甲","只允许乙"]""";
            authorization.Value=matchText;
            var entity=assembly.GetType(model.Namespace+".Generated.Entities."+table.Name,true)!;var serviceType=assembly.GetType(model.Namespace+".Generated.Services."+table.Name+"Service",true)!;
            var mapper=Activator.CreateInstance(assembly.GetType(model.Namespace+".Generated.Mappers."+table.Name+"Mapper",true)!,[session]);
            var service=Activator.CreateInstance(serviceType,[session,mapper,new SnowflakeIdGenerator(862),Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),authorization])!;
            var scope=serviceType.GetMethod("Scope101",BindingFlags.Instance|BindingFlags.NonPublic)!;var parent=nonredundant?"71":null;
            string Sql(string operation)=>(string)typeof(ExactDataManageGenerationTests).GetMethod(nameof(TypedSql),BindingFlags.NonPublic|BindingFlags.Static)!.MakeGenericMethod(entity).Invoke(null,[scope.Invoke(service,[actor,parent,operation])!])!;
            var sql=Sql("update");Assert.Contains("`"+matchName+"`",sql);Assert.DoesNotContain("只允许甲",sql);Assert.DoesNotContain("只允许乙",sql);Assert.DoesNotContain("-30:01:02.123456",sql);Assert.Contains("IN",sql,StringComparison.OrdinalIgnoreCase);Assert.Equal("update",authorization.LastOperation);
            authorization.Restricted=false;var wide=Sql("detail");Assert.DoesNotContain("`"+matchName+"` IN",wide,StringComparison.OrdinalIgnoreCase);Assert.Equal("detail",authorization.LastOperation);
            authorization.Restricted=true;authorization.Value="[]";var empty=System.Text.RegularExpressions.Regex.Replace(Sql("delete"),@"\s+","");Assert.True(empty.Contains("1=2")||empty.Contains("1=0")||empty.Contains("0=1"));
            authorization.Value=matchText;
            if(nonredundant)
            {
                Assert.Null(serviceType.GetMethod("MutationResult101Async",BindingFlags.Public|BindingFlags.Instance));
                var mutationResult=serviceType.GetMethod("MutationResult101Async",BindingFlags.NonPublic|BindingFlags.Instance)!;
                await Assert.ThrowsAsync<InvalidOperationException>(async()=>await (Task)mutationResult.Invoke(service,[1L,parent,actor,CancellationToken.None])!);
                Assert.DoesNotContain(serviceType.GetMethods(),method=>method.GetParameters().Any(parameter=>parameter.Name=="authorizationOperation"));
                var compiled=NonRedundantReadCompilation.ForPage(model,table,page);Assert.Contains(matchName,compiled.Dependencies);Assert.DoesNotContain(compiled.Outputs,output=>output.Storage==matchName);
                var filters=(List<FixedReadFilter>)serviceType.GetMethod("ReadFilters101",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(service,[new PageRequest{ParentId=parent},actor,"export"])!;
                var exact=Assert.Single(filters,filter=>filter.Field==matchName);Assert.Equal(FixedReadComparison.In,exact.Comparison);var expected=timeMatch?new object?[]{SqlTimeValue.ParseText("-30:01:02.123456"),TimeSpan.FromHours(12)}:["只允许甲","只允许乙"];
                Assert.Equal(expected,Assert.IsAssignableFrom<IReadOnlyList<object?>>(exact.Value));Assert.Equal("export",authorization.LastOperation);
            }
            else
            {
                var request=new PageRequest();var query=serviceType.GetMethod("Query101",BindingFlags.Instance|BindingFlags.NonPublic)!;
                query.Invoke(service,[request,actor,"export"]);Assert.Equal("export",authorization.LastOperation);
                authorization.Value="[{}]";var error=Assert.Throws<TargetInvocationException>(()=>scope.Invoke(service,[actor,parent,"update"]));Assert.IsType<ArgumentException>(error.InnerException);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>冗余业务页的精确范围和原独立自树共用已发布后端，Excel 走原追加、覆盖与两种导出。</summary>
    [Theory]
    [InlineData(false,"string")]
    [InlineData(true,"int64")]
    public Task Redundant_independent_self_tree_keeps_physical_exact_scope_in_full_packages(bool parented,string type) =>
        RunPhysicalSelfTreeScope(parented,type,nonRedundant:false);

    /// <summary>普通非冗余页的隐含物理精确字段参与 SQL，仍由原自树按真实祖先链回显。</summary>
    [Theory]
    [InlineData(false,"string")]
    [InlineData(true,"int64")]
    public Task Nonredundant_independent_self_tree_keeps_physical_exact_scope_in_full_packages(bool parented,string type) =>
        RunPhysicalSelfTreeScope(parented,type,nonRedundant:true);

    /// <summary>共享和带行项目的全局业务表，均沿原自树与模板使用物理精确权限。</summary>
    [Theory]
    [InlineData(false,"string","shared")]
    [InlineData(false,"int64","int64")]
    [InlineData(true,"int64","string")]
    public Task Global_nonredundant_self_tree_keeps_physical_exact_scope_in_full_packages(bool parented,string type,string sourceScope) =>
        RunPhysicalSelfTreeScope(parented,type,nonRedundant:true,sourceScope);

    /// <summary>来源保留行项目时，原业务页可以叠加权限并继续限定在同项目的自树。</summary>
    [Theory]
    [InlineData(false,"string","int64")]
    [InlineData(true,"int64","string")]
    public Task Global_nonredundant_business_exact_scope_keeps_project_tree(bool parented,string type,string sourceScope) =>
        RunPhysicalSelfTreeScope(parented,type,nonRedundant:true,sourceScope,projectTree:true);

    /// <summary>同一项目自树实际叶名可作为精确权限字段，权限随完整可见祖先链读取。</summary>
    [Theory]
    [InlineData(false,"string","int64")]
    [InlineData(true,"int64","string")]
    public Task Global_nonredundant_business_exact_scope_uses_project_tree_leaf(bool parented,string type,string sourceScope) =>
        RunPhysicalSelfTreeScope(parented,type,nonRedundant:true,sourceScope,projectTree:true,leafMatch:true);

    /// <summary>带真实父级的叶名精确业务页生成原附件控件及其后端。</summary>
    [Fact]
    public Task Global_nonredundant_exact_tree_leaf_with_attachments_builds_full_package() =>
        RunPhysicalSelfTreeScope(true,"int64",nonRedundant:true,"string",projectTree:true,leafMatch:true,attachments:true);

    /// <summary>叶名精确条件不能改变原 List 父级已经发布的页面覆盖。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true,true)]
    [InlineData(false,true,true)]
    [InlineData(true,true,false,"flat")]
    [InlineData(false,true,true,"nested")]
    [InlineData(true,true,false,"flat",true)]
    [InlineData(false,true,true,"nested",true)]
    [InlineData(true,true,false,"flat",false,true)]
    [InlineData(false,true,true,"nested",true,true)]
    [InlineData(true,true,false,"flat",false,true,true)]
    [InlineData(false,true,true,"nested",true,true,true)]
    [InlineData(true,true,false,"flat",false,true,false,true)]
    [InlineData(false,true,true,"nested",true,true,false,true)]
    [InlineData(true,true,false,"flat",false,true,false,true,true)]
    [InlineData(false,true,true,"nested",true,true,false,true,true)]
    [InlineData(true,true,false,"flat",false,true,true,true,false,true)]
    [InlineData(false,true,true,"nested",true,true,true,true,false,true)]
    public Task Global_nonredundant_exact_tree_leaf_with_overridden_global_parent_builds_full_package(bool implicitProject,
        bool parentControl=false,bool parentUpper=false,string? formSlot=null,bool controlUpper=false,bool exactParent=false,
        bool projectTreeParent=false,bool joinedParent=false,bool sourceTreeCondition=false,bool parentTreeCondition=false) =>
        RunPhysicalSelfTreeScope(true,"string",nonRedundant:true,"int64",projectTree:true,leafMatch:true,attachments:true,
            globalParent:true,implicitProject:implicitProject,parentControl:parentControl,parentUpper:parentUpper,formSlot:formSlot,
            controlUpper:controlUpper,exactParent:exactParent,projectTreeParent:projectTreeParent,joinedParent:joinedParent,
            sourceTreeCondition:sourceTreeCondition,parentTreeCondition:parentTreeCondition);

    /// <summary>派生匹配的全局业务页仍可生成原附件和 Excel 入口。</summary>
    [Theory]
    [InlineData(true,"string")]
    [InlineData(false,"int64")]
    public Task Global_nonredundant_exact_join_with_attachments_builds_full_package(bool implicitProject,string sourceScope) =>
        RunPhysicalSelfTreeScope(true,"string",nonRedundant:true,sourceScope,projectTree:true,leafMatch:true,attachments:true,
            globalParent:true,implicitProject:implicitProject,parentControl:true,parentUpper:!implicitProject,
            formSlot:implicitProject?"flat":"nested",exactParent:true,joinedParent:true,sourceMatchJoin:true);

    /// <summary>两个存储模式共用目录和原 Excel 入口，分别核对物理锁定与非冗余读取。</summary>
    private static async Task RunPhysicalSelfTreeScope(bool parented,string type,bool nonRedundant,string? sourceScope=null,
        bool projectTree=false,bool leafMatch=false,bool attachments=false,bool globalParent=false,bool implicitProject=false,
        bool parentControl=false,bool parentUpper=false,string? formSlot=null,bool controlUpper=false,bool exactParent=false,
        bool projectTreeParent=false,bool joinedParent=false,bool sourceTreeCondition=false,bool parentTreeCondition=false,
        bool sourceMatchJoin=false)
    {
        var prefix = nonRedundant ? "r0_exact_tree" : "r1_exact_tree";
        var catalog = RedundantMultiNameCacheTests.Published(parented
            ? CascadeTreeSourceParentTests.Catalog(prefix,type)
            : CascadeTreeExcelTests.Catalog(prefix,type,type));
        if(sourceMatchJoin)
        {
            // 附件模型只验证独立父级与联接精确匹配，去掉原树控件的候选配置。
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="301"||field.ConfigColumnId is "25" or "26");
            catalog.ConfigPages.RemoveAll(page=>page.ConfigTableId=="3");
            catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="3"||column.Id is "25" or "26");
            catalog.ConfigTables.RemoveAll(candidate=>candidate.Id=="3");
        }
        var match = sourceMatchJoin ? "region_name" : leafMatch ? "tree_name" :
            sourceScope is not null ? "scope_key" : nonRedundant ? "scope_code" : "name";
        if (nonRedundant)
        {
            catalog.ConfigTables.Single(candidate=>candidate.Id=="2").IsRongyu=0;
            if(!leafMatch) catalog.ConfigColumns.Add(new ColumnMetadata
            {
                Id="29",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName=match,LogicalType="string",DefaultValue="只允许甲"
            });
        }
        var sourcePages = catalog.ConfigPages.Where(page=>page.ConfigTableId=="2").OrderBy(page=>page.Id).ToArray();
        foreach (var metadata in sourcePages)
        {
            if(nonRedundant) metadata.Extra["type"]=JsonSerializer.SerializeToElement(0);
            if(sourceScope is not null) metadata.WhereSql=parented?$"{prefix}_owner_id=@parent_id":"";
            metadata.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(match);
            metadata.Extra["exportMethod"]=JsonSerializer.SerializeToElement(metadata.Id=="201"?"list":"edit");
            metadata.IsCopy=metadata.IsDelete=metadata.IsNew=metadata.IsSave=metadata.IsExport=1;
        }
        if(sourceScope is not null)
        {
            catalog.ConfigTables.Single(item=>item.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            if(!projectTree)
            {
                catalog.ConfigTables.Single(item=>item.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                catalog.ConfigPages.Single(item=>item.Id=="301").WhereSql="status=1";
            }
            var project=catalog.ConfigColumns.Single(item=>item.ConfigTableId=="2"&&item.ColumnName=="yz_project_id");
            if(sourceScope=="shared")catalog.ConfigColumns.Remove(project);
            else project.LogicalType=sourceScope;
        }
        if(globalParent)
        {
            var owner=catalog.ConfigTables.Single(item=>item.Id=="4");
            owner.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.RemoveAll(item=>item.ConfigTableId==owner.Id&&item.ColumnName=="yz_project_id");
            var foreign=catalog.ConfigColumns.Single(item=>item.Id=="28");
            foreign.ControlKind="List";
            foreign.ControlDetail="""{"tableId":"4","pageId":"401","nameField":"name"}""";
            if(parentControl)catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId=owner.Id,ColumnName="manager_id",
                LogicalType="int64",YzProjectId=catalog.YzProjectId});
            foreach(var (id,where) in new[]{("401","name='默认父页'"),("402","name='当前父页'")})
            {
                catalog.ConfigPages.Add(new(){Id=id,ConfigTableId=owner.Id,YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",WhereSql=where});
                catalog.ConfigPageColumns.Add(new(){Id=id+"42",ConfigPageId=id,ConfigColumnId="42",
                    YzProjectId=catalog.YzProjectId,IsShow=1});
            }
            if(parentUpper||controlUpper)AddPublishedDivision(catalog,prefix,sourcePages,parentUpper);
            if(exactParent)
            {
                if(projectTreeParent)
                {
                    var tree=catalog.ConfigColumns.Single(column=>column.Id=="25");
                    owner.IsRongyu=0;
                    catalog.ConfigColumns.AddRange([
                        new(){Id="43",ConfigTableId=owner.Id,ColumnName="yz_project_id",LogicalType="string",YzProjectId=catalog.YzProjectId},
                        new(){Id="493",ConfigTableId=owner.Id,ColumnName="access_tree_id",LogicalType="string",LinkConfigTableId=tree.LinkConfigTableId,
                            ControlKind="CascadeTree",ControlDetail=tree.ControlDetail,YzProjectId=catalog.YzProjectId}
                    ]);
                    foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId==owner.Id))
                        page.WhereSql+=" AND yz_project_id=@current_yz_project_id";
                }
                if(joinedParent)AddPublishedParentMatchJoin(catalog,owner,prefix);
                if(!projectTreeParent&&!joinedParent)catalog.ConfigColumns.Add(new(){Id="491",ConfigTableId=owner.Id,ColumnName="access_tag",LogicalType="string",YzProjectId=catalog.YzProjectId});
                catalog.ConfigPages.Single(item=>item.Id=="402").Extra["exactDataManageMatchField"]=
                    JsonSerializer.SerializeToElement(projectTreeParent?"accessTreeName":joinedParent?"regionName":"accessTag");
            }
            var listWhere=parentControl?"manager_id=@current_yz_manager_id AND name <> '下拉排除'":"";
            if(formSlot is not null)
            {
                catalog.ConfigColumns.AddRange([
                    new(){Id="293",ConfigTableId="2",ColumnName="scope_label",LogicalType="string",YzProjectId=catalog.YzProjectId},
                    new(){Id="49",ConfigTableId="4",ColumnName="scope_label",LogicalType="string",YzProjectId=catalog.YzProjectId}
                ]);
                listWhere+=" AND scope_label=@formParameters."+(formSlot=="nested"?MetadataNames.Camel(prefix+"_source")+".":"")+"scopeLabel";
            }
            if(controlUpper)listWhere+=" AND division_id=@parentId";
            if(parentTreeCondition)
            {
                // 旧模板把辅助名称写成联接字段，生成仍应按父字典实际自树求值。
                catalog.ConfigColumns.Add(new(){Id="494",ConfigTableId=owner.Id,ColumnName="access_tree_name",LogicalType="string",
                    YzProjectId=catalog.YzProjectId,Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1)}});
                listWhere+=" AND access_tree_name <> '父树外' AND region_name <> '父区域外'";
            }
            foreach(var sourcePage in sourcePages)
            {
                if(!implicitProject)sourcePage.WhereSql+=" AND yz_project_id=@current_yz_project_id";
                if(sourceTreeCondition)sourcePage.WhereSql+=" AND tree_name <> '业务树外'";
                if(joinedParent)
                {
                    sourcePage.WhereSql+=" AND region_name <> '业务区外'";
                    catalog.ConfigPageColumns.Add(new(){Id=sourcePage.Id+"294",ConfigPageId=sourcePage.Id,ConfigColumnId="294",
                        YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1,
                        Extra=new(){["controlDetail"]=JsonSerializer.SerializeToElement("""{"pageId":"602"}""")}});
                }
                if(formSlot is not null)
                    catalog.ConfigPageColumns.Add(new(){Id=sourcePage.Id+"293",ConfigPageId=sourcePage.Id,ConfigColumnId="293",
                        YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
                catalog.ConfigPageColumns.Single(item=>item.ConfigColumnId==foreign.Id&&item.ConfigPageId==sourcePage.Id)
                    .Extra["controlDetail"]=JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new{pageId="402",whereSql=listWhere}));
                Assert.Equal("402",GlobalSingleRelationTarget.Require(catalog,catalog.ConfigTables.Single(item=>item.Id=="2"),
                    foreign,owner,sourcePage).Page.Id);
                Assert.Equal("402",NonRedundantReads.MultiGlobalParentPageId(catalog,"2",sourcePage.Id));
            }
        }
        if(attachments)
        {
            catalog.ConfigColumns.Add(new(){Id="291",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="attachments",Name="附件",LogicalType="string",ColumnLength="max",ControlKind="FileLibrary",SortNo=10,
                ControlDetail="""{"accessMode":"PROTECTED","maxCount":2,"extensions":[".txt"]}"""});
            foreach(var page in sourcePages)
                catalog.ConfigPageColumns.Add(new(){Id=page.Id+"291",ConfigPageId=page.Id,ConfigColumnId="291",
                    YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
        }
        catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("realName");
        var model = GenerationModel.Create(catalog,"Example.RedundantExactTree");
        var table = model.Tables.Single(candidate=>candidate.Source.Id=="2");
        var boundary = Path.Combine(Path.GetTempPath(),"metarill-r1-self-exact");
        var directory = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            if(projectTree&&!sourceMatchJoin)
            {
                NonRedundantReadPlan CompileCandidate() =>
                    NonRedundantReads.CompileGlobalExactSingleCandidate(catalog,"2","201",["id","tree_id"],[]);
                if(globalParent&&!implicitProject&&!exactParent)
                {
                    // 显式发布项目等值范围的候选可以使用项目内树，查询仍须绑定来源父键和项目。
                    var plan=CompileCandidate();
                    Assert.Equal(new[]{"id","tree_id"},plan.OutputTypes.Keys);
                    var transport=new DerivedRuleRecordGenerationTests.Transport(plan.OutputTypes)
                    {
                        ProjectId=catalog.YzProjectId,
                        HasRow=false
                    };
                    using var candidateSession=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
                        ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
                    var reader=new NonRedundantReader(candidateSession);
                    var candidateActor=new RuntimeActor(9007199254741971,"候选范围回归",false,catalog.YzProjectId,"5")
                    {
                        StoreId=9007199254741972
                    };
                    var rows=await candidateSession.InReadSnapshotAsync(()=>reader.KeyRowsAsync(plan.BindAccount(candidateActor),
                        [new(prefix+"_owner_id",FixedReadComparison.Equal,"71")],
                        [DerivedRuleRecordGenerationTests.Transport.Id],projectId:candidateActor.ProjectId));
                    Assert.Empty(rows);
                    var command=Assert.Single(transport.Commands);
                    Assert.Contains("b.`yz_project_id`",command.Sql);
                    Assert.Contains("b.`"+prefix+"_owner_id`",command.Sql);
                    Assert.Contains(command.Values,value=>Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)==candidateActor.ProjectId);
                    Assert.Contains(command.Values,value=>Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)=="71");
                    if(parentUpper)Assert.Contains(command.Values,value=>Equals(value,candidateActor.StoreId));
                }
                else
                    // 未发布同项目范围或父字典自身要求精确授权时，通用候选入口继续拒绝。
                    Assert.Throws<NotSupportedException>(()=>CompileCandidate());
            }
            if(parentTreeCondition)
                foreach(var sourcePage in table.Pages)
                {
                    _=NonRedundantReadCompilation.ForPage(model,table,sourcePage);
                    var relation=RelationCompilation.ForPage(model,sourcePage).Single(item=>item.TargetPage.Source.Id=="402");
                    Assert.Equal("access_tree_name",Assert.Single(relation.Conditions!.SelfTreeFields));
                    Assert.Equal("region_name",Assert.Single(relation.Conditions.JoinedFields));
                }
            Assert.Empty(GenerationCapabilityAudit.Collect(model));
            var app = Path.Combine(directory,"app");
            Assert.True(new ApplicationPackager().Create(catalog,app,model.Namespace,NonRedundantApplicationFixture.Root()).FrontendIncluded);
            foreach (var operation in new[]{"restore","build"})
                await NonRedundantApplicationFixture.BuildAsync(app,operation);
            var generated=Path.Combine(app,"backend/generated");
            var code=await File.ReadAllTextAsync(Path.Combine(generated,"Services",table.Name+"Service.g.cs"));
            Assert.Contains(joinedParent?"Scope202(actor, request.ParentId, \"import\",locking:true)":
                "Scope202(actor, request.ParentId, \"import\")",code);
            var view=await File.ReadAllTextAsync(Path.Combine(app,"frontend","pages","yzp",prefix+"_source-detail-201.vue"));
            if(!sourceMatchJoin)
            {
                Assert.Contains("ImportCascade201_25Async",code);
                Assert.Contains("ImportCascade202_25Async",code);
                Assert.Contains("ExcelCascadeTreeId(entity)",code);
                Assert.Contains("relationAuthorization.RequirePagePermission(\"301\",\"list\")",code);
                Assert.Contains("yzp-cascade-tree",view);
            }
            if(attachments)
            {
                Assert.Contains("<yzp-file-library v-model='entity.attachments'",view);
                Assert.Contains("attachments",code);
                if(sourceMatchJoin)
                {
                    Assert.Contains("CompileGlobalExactSingleMatch(\"2\",\"201\",\"region_name\"",code);
                    // 用完整包实际下发的目录重建附件计划，精确匹配列只参与权限计算。
                    var metadata=await File.ReadAllTextAsync(Path.Combine(app,"backend/metadata/project.json"));
                    var published=JsonSerializer.Deserialize<MetadataCatalog>(metadata,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                    var fileContext=new Metarill.Runtime.Files.FileMetadataContext([published]);
                    var frozen=Assert.Single(fileContext.Catalogs);
                    var attachment=frozen.ConfigColumns.Single(column=>column.Id=="291");
                    var compile=fileContext.GetType().GetMethod("DerivedExactPlan",BindingFlags.Instance|BindingFlags.NonPublic)!;
                    foreach(var sourcePage in frozen.ConfigPages.Where(page=>page.ConfigTableId=="2"))
                    {
                        var plan=Assert.IsType<NonRedundantReadPlan>(compile.Invoke(fileContext,[frozen,sourcePage,attachment]));
                        Assert.Equal(sourceScope,plan.OutputTypes["yz_project_id"]);
                        Assert.Contains("attachments",plan.OutputTypes.Keys);
                        Assert.DoesNotContain("region_name",plan.OutputTypes.Keys);
                        Assert.True(plan.RequiresAccount);
                    }
                }
                if(parentControl)
                {
                    Assert.Contains("CandidateReadPlan201.BindAccount(actor)",code);
                    Assert.Contains("ExportReadPlan201.BindAccount(actor)",code);
                    Assert.Contains("ExportReadPlan202.BindAccount(actor)",code);
                }
                if(controlUpper&&!parentUpper)Assert.Contains("CompileControlGlobalParent(\"4\",\"402\",[\"46\"])",code);
                if(exactParent)
                {
                    Assert.Contains("CompileExactGlobalListParent(\"2\",\"201\")",code);
                    Assert.Contains("PageMultiGlobalParent201.ExistsAsync(session,multiParentKey,actor,relationAuthorization,locking,cancellationToken)",code);
                    Assert.Contains("ValidateParents201Async(request.ParentId,actor,cancellationToken,locking:false)",code);
                    Assert.Contains("ValidateParents201Async(parentId,actor,cancellationToken,locking:currentRead)",code);
                    Assert.Contains("ValidateParents202Async(request.ParentId, actor, cancellationToken, locking: false)",code);
                    var start=code.IndexOf(" ReadAgentRecord201Async(",StringComparison.Ordinal);
                    Assert.True(start>=0);
                    var end=code.IndexOf("\n    }",start,StringComparison.Ordinal);
                    var agentRead=code[start..end];
                    Assert.Contains("InReadSnapshotAsync",agentRead);
                    Assert.Contains("ValidateParents201Async(parentId,actor,cancellationToken,locking:false)",agentRead);
                    Assert.Contains("return await Scope201(",agentRead);
                }
                if(projectTreeParent)
                    Assert.Matches("CompileGlobalExactSingleCandidate\\(\"4\",\"402\"[^\\r\\n]+projectBusinessRows:true\\)",code);
                return;
            }

            // 用真实 ORM 翻译生成范围。误开数据库连接必须立刻失败。
            var offline=Path.Combine(directory,"offline");
            new CSharpGenerator().Generate(catalog,Path.Combine(offline,"generated"),model.Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(offline);
            using var orm=new FreeSqlBuilder().UseConnectionFactory(DataType.MySql,
                ()=>throw new InvalidOperationException("离线精确自树回归禁止连接数据库。")).UseAutoSyncStructure(false).Build();
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Database=offline;User ID=unused;"},orm);
            var actor=new RuntimeActor(1,"固定自树范围",false,catalog.YzProjectId,"5");
            var authorization=new Authorization(actor,"201");
            if(leafMatch)authorization.Value="""["活动节点","只允许乙"]""";
            var serviceType=assembly.GetType(model.Namespace+".Generated.Services."+table.Name+"Service",true)!;
            var entity=assembly.GetType(model.Namespace+".Generated.Entities."+table.Name,true)!;
            var mapperType=assembly.GetType(model.Namespace+".Generated.Mappers."+table.Name+"Mapper",true)!;
            object CreateService(DatabaseSession current,Authorization auth)
            {
                var mapper=Activator.CreateInstance(mapperType,current)!;
                return Activator.CreateInstance(serviceType,[current,mapper,new SnowflakeIdGenerator(842),
                    Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),auth])!;
            }
            var service=CreateService(session,authorization);
            var scope=serviceType.GetMethod("Scope201",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var render=typeof(ExactDataManageGenerationTests).GetMethod(nameof(TypedSql),BindingFlags.NonPublic|BindingFlags.Static)!.MakeGenericMethod(entity);
            object?[] ScopeArguments(string operation,bool locking=false)=>leafMatch
                ?[actor,parented?"71":null,operation,locking]:[actor,parented?"71":null,operation];
            string Sql(string operation)=>(string)render.Invoke(null,[scope.Invoke(service,ScopeArguments(operation))!])!;
            foreach (var operation in new[]{"list","detail","export","update","delete","copy","import"})
            {
                var sql=Sql(operation);
                Assert.Equal(operation,authorization.LastOperation);
                if(leafMatch)
                {
                    Assert.Contains("WITH RECURSIVE",sql);
                    Assert.Contains("b.`yz_project_id`=@",sql);
                    Assert.Contains(".`delete_no` IS NULL",sql);
                    Assert.DoesNotContain(".`tree_name`",sql);
                    Assert.Contains("_value_0",sql);
                }
                else Assert.Contains("`"+match+"` IN",sql,StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("只允许甲",sql);
                if(leafMatch)Assert.DoesNotContain("活动节点",sql);
                Assert.Equal(sourceScope!="shared",sql.Contains("`yz_project_id`",StringComparison.Ordinal));
                if(parented) Assert.Contains("`"+prefix+"_owner_id`",sql);
            }
            if(nonRedundant)
            {
                var read=serviceType.GetMethod("ReadFilters201",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var request=new PageRequest{ParentId=parented?"71":null};
                foreach(var operation in new[]{"list","detail","export"})
                {
                    var candidate=sourceScope is not null;
                    object?[] args=read.GetParameters().Length==4?[request,actor,operation,candidate]:[request,actor,operation];
                    var filters=(List<FixedReadFilter>)read.Invoke(service,args)!;
                    Assert.Equal(operation,authorization.LastOperation);
                    var range=Assert.Single(filters,item=>item.Field==match);
                    Assert.Equal(FixedReadComparison.In,range.Comparison);
                    Assert.Equal(new object?[]{leafMatch?"活动节点":"只允许甲","只允许乙"},Assert.IsAssignableFrom<IReadOnlyList<object?>>(range.Value));
                    Assert.Equal(sourceScope is null,filters.Any(item=>item.Field=="yz_project_id"));
                    if(parented)Assert.Contains(filters,item=>item.Field==prefix+"_owner_id");
                }
                var vo=assembly.GetType(model.Namespace+".Generated.VOs."+table.Pages.Single(page=>page.Source.Id=="201").Name+"Vo",true)!;
                if(!leafMatch)Assert.Null(vo.GetProperty(GenerationModel.Pascal(match)));
            }
            if(leafMatch)
            {
                var denied=Assert.Throws<TargetInvocationException>(()=>scope.Invoke(service,ScopeArguments("update",locking:true)));
                Assert.IsType<InvalidOperationException>(denied.InnerException);
                Assert.Contains("真实写事务",denied.InnerException!.Message);

                // 用原会话事务生成实际写前 SQL。连接和事务由离线传输提供，不执行 SQL 或数据修改。
                using var transport=new SharedExcelReadTransport(assembly,model.Namespace,table.Name,
                    actor:actor,authorization:authorization,mysqlDialect:true);
                using var current=new DatabaseSession(session.Options,orm,transport.Session.Provider);
                foreach(var (id,operation) in new[]{("201","update"),("202","import")})
                {
                    var writeAuthorization=new Authorization(actor,id){Value=authorization.Value};
                    var writeService=CreateService(current,writeAuthorization);
                    var writeScope=serviceType.GetMethod("Scope"+id,BindingFlags.Instance|BindingFlags.NonPublic)!;
                    var statement=await current.InTransactionAsync(()=>
                        Task.FromResult((string)render.Invoke(null,[writeScope.Invoke(writeService,ScopeArguments(operation,locking:true))!])!));
                    Assert.Equal(operation,writeAuthorization.LastOperation);
                    Assert.Contains("FOR SHARE",statement);
                    Assert.Contains("FOR UPDATE)",statement);
                    Assert.Contains("b.`yz_project_id`=@",statement);
                    Assert.DoesNotContain("活动节点",statement);
                }
            }
            authorization.Value="[]";
            var empty=System.Text.RegularExpressions.Regex.Replace(Sql("update"),@"\s+","");
            Assert.True(empty.Contains("1=2")||empty.Contains("1=0")||empty.Contains("0=1"));
            if(sourceScope is not null)
                await VerifyGlobalTreeEndpoints(assembly,model,table,actor,sourceScope,parented,projectTree,leafMatch);
        }
        finally
        {
            if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }

    /// <summary>父字典用页级覆盖的实际区域联接终点匹配精确权限。</summary>
    private static void AddPublishedParentMatchJoin(MetadataCatalog catalog,TableMetadata owner,string prefix)
    {
        owner.IsRongyu=0;
        catalog.ConfigTables.Add(new(){Id="6",TableName=prefix+"_region",IsRongyu=0,YzProjectId=catalog.YzProjectId,
            Extra=new(){["scopeKind"]=JsonSerializer.SerializeToElement("global")}});
        catalog.ConfigColumns.AddRange([
            new(){Id="61",ConfigTableId="6",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="62",ConfigTableId="6",ColumnName="name",LogicalType="string"},
            new(){Id="63",ConfigTableId="6",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="64",ConfigTableId="6",ColumnName="store_id",LogicalType="int64"},
            new(){Id="65",ConfigTableId="6",ColumnName="region_scope",LogicalType="string"},
            new(){Id="491",ConfigTableId=owner.Id,ColumnName="region_id",LogicalType="int64",LinkConfigTableId="6",
                ControlKind="List",ControlDetail="""{"tableId":"6","pageId":"601","nameField":"name"}"""},
            new(){Id="492",ConfigTableId=owner.Id,ColumnName="region_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("region.name")}},
            new(){Id="294",ConfigTableId="2",ColumnName="region_id",LogicalType="int64",LinkConfigTableId="6",
                ControlKind="List",ControlDetail="""{"tableId":"6","pageId":"601","nameField":"name"}"""},
            new(){Id="295",ConfigTableId="2",ColumnName="region_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("region.name")}}
        ]);
        catalog.ConfigPages.AddRange([
            new(){Id="601",ConfigTableId="6",YzAdminTypeId="5",YzProjectId=catalog.YzProjectId,WhereSql="region_scope='默认区域页'"},
            new(){Id="602",ConfigTableId="6",YzAdminTypeId="5",YzProjectId=catalog.YzProjectId,WhereSql="region_scope='实际区域页' AND store_id=@current_store_id"}
        ]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="60162",ConfigPageId="601",ConfigColumnId="62",YzProjectId=catalog.YzProjectId,IsShow=1},
            new(){Id="60262",ConfigPageId="602",ConfigColumnId="62",YzProjectId=catalog.YzProjectId,IsShow=1},
            new(){Id="402491",ConfigPageId="402",ConfigColumnId="491",YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1,
                Extra=new(){["controlDetail"]=JsonSerializer.SerializeToElement("""{"pageId":"602"}""")}}
        ]);
    }

    /// <summary>用原页面字段发布独立上级，来源与父页分别使用整数和文本外键。</summary>
    private static void AddPublishedDivision(MetadataCatalog catalog,string prefix,IReadOnlyList<PageMetadata> sourcePages,bool pageUpper)
    {
        const string control="""{"tableId":"5","pageId":"501","nameField":"name"}""";
        catalog.ConfigTables.Add(new(){Id="5",TableName=prefix+"_division",IsRongyu=1,YzProjectId=catalog.YzProjectId,
            Extra=new(){["scopeKind"]=JsonSerializer.SerializeToElement("global")}});
        catalog.ConfigColumns.AddRange([
            new(){Id="51",ConfigTableId="5",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="52",ConfigTableId="5",ColumnName="name",LogicalType="string"},
            new(){Id="53",ConfigTableId="5",ColumnName="store_id",LogicalType="int64"},
            new(){Id="54",ConfigTableId="5",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="292",ConfigTableId="2",ColumnName="division_id",LogicalType="int64",LinkConfigTableId="5",
                ControlKind="List",ControlDetail=control},
            new(){Id="46",ConfigTableId="4",ColumnName="division_id",LogicalType="string",LinkConfigTableId="5",
                ControlKind="List",ControlDetail=control},
            new(){Id="47",ConfigTableId="4",ColumnName="division_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("division.name")}},
            new(){Id="48",ConfigTableId="4",ColumnName="store_id",LogicalType="int64"}
        ]);
        catalog.ConfigPages.Add(new(){Id="501",ConfigTableId="5",YzAdminTypeId="5",YzProjectId=catalog.YzProjectId,
            WhereSql="store_id=@current_store_id"});
        // 冗余名称维护从父字典行取得门店归属，两个实际页面须声明同一个物理字段。
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="4"))page.WhereSql+=" AND store_id=@current_store_id";
        if(pageUpper)catalog.ConfigPages.Single(page=>page.Id=="402").WhereSql+=" AND division_id=@parentId";
        catalog.ConfigPageColumns.AddRange([
            new(){Id="50152",ConfigPageId="501",ConfigColumnId="52",YzProjectId=catalog.YzProjectId,IsShow=1},
            new(){Id="40246",ConfigPageId="402",ConfigColumnId="46",YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1}
        ]);
        foreach(var page in sourcePages)
            catalog.ConfigPageColumns.Add(new(){Id=page.Id+"292",ConfigPageId=page.Id,ConfigColumnId="292",
                YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
    }

    /// <summary>让原详情、两种 Excel 导出和首列覆盖分别执行实际生成的入口，离线只替换数据传输。</summary>
    private static async Task VerifyGlobalTreeEndpoints(Assembly assembly,GenerationModel model,TableModel table,
        RuntimeActor actor,string sourceScope,bool parented,bool projectTree,bool leafMatch)
    {
        const long nodeId=9007199254740995;
        var parent=parented?"71":null;
        var parentField="r0_exact_tree_owner_id";
        var tree=table.Columns.Single(column=>column.Source.ColumnName=="tree_id");
        foreach(var page in table.Pages)
        {
            var id=page.Source.Id;
            var authorization=new Authorization(actor,id);
            if(leafMatch)authorization.Value="""["活动节点","只允许乙"]""";
            using var runtime=new SharedExcelReadTransport(assembly,model.Namespace,table.Name,pageId:id,
                actor:actor,authorization:authorization,mysqlDialect:true);
            runtime.Add("R0ExactTreeTree",new Dictionary<string,object?>
                {["Id"]=nodeId,["Name"]="活动节点",["Status"]=1,["YzProjectId"]=projectTree?actor.ProjectId:"2"});
            if(projectTree)
                runtime.Add("R0ExactTreeTree",new Dictionary<string,object?>
                    {["Id"]=nodeId+1,["Name"]="活动节点",["Status"]=1,["YzProjectId"]="2"});
            if(parented)
                runtime.Add("R0ExactTreeOwner",new Dictionary<string,object?>{["Id"]=71L,["YzProjectId"]=actor.ProjectId});
            var reads=0;
            runtime.Transport.QueryRows=(sql,parameters)=>
            {
                var from=" FROM `"+table.Source.TableName+"` b";
                Assert.Contains(from,sql);
                var fromIndex=sql.IndexOf(from,StringComparison.Ordinal);
                var where=sql[fromIndex..];
                if(leafMatch)
                {
                    Assert.Contains("WITH RECURSIVE",where);
                    Assert.Contains(".`delete_no` IS NULL",where);
                    Assert.DoesNotContain("b.`tree_name`",where);
                }
                else Assert.Contains("b.`scope_key` IN",where);
                var allowed=leafMatch?"活动节点":"只允许甲";
                Assert.DoesNotContain(allowed,sql);
                Assert.Contains(parameters.Cast<System.Data.Common.DbParameter>(),parameter=>Equals(parameter.Value,allowed));
                var projectParameter=sourceScope=="int64"?"project_scope_number":"project_scope_text";
                Assert.Equal(sourceScope!="shared",where.Contains("b.`yz_project_id`=@"+projectParameter,StringComparison.Ordinal));
                if(sourceScope!="shared")
                    Assert.Equal(actor.ProjectId,Convert.ToString(parameters[projectParameter].Value,System.Globalization.CultureInfo.InvariantCulture));
                if(parented)
                {
                    Assert.Contains("b.`"+parentField+"`=",where);
                    Assert.Contains("FROM `r0_exact_tree_owner`",where);
                }
                var statement=sql[..fromIndex];
                Assert.DoesNotContain("AS `scope_key`",statement);
                var result=new System.Data.DataTable();
                foreach(System.Text.RegularExpressions.Match field in System.Text.RegularExpressions.Regex.Matches(statement,@" AS `([a-z0-9_]+)`"))
                    if(!result.Columns.Contains(field.Groups[1].Value))result.Columns.Add(field.Groups[1].Value,typeof(object));
                var row=result.NewRow();
                row["id"]=101L;
                row["name"]="许可记录";
                row["tree_id"]=tree.Type=="string?"?nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture):(object)nodeId;
                result.Rows.Add(row);
                reads++;
                return result;
            };
            var export=await runtime.Export(new PageRequest{ParentId=parent});
            Assert.Contains("活动节点",Assert.Single(export.Rows));
            Assert.Equal("export",authorization.LastOperation);
            if(id=="201")
            {
                var service=runtime.GeneratedService;
                var detail=(Task)service.GetType().GetMethod("Detail201Async")!.Invoke(service,[101L,parent,actor,CancellationToken.None])!;
                await detail;
                var value=detail.GetType().GetProperty("Result")!.GetValue(detail)!;
                Assert.Equal("活动节点",value.GetType().GetProperty("TreeName")!.GetValue(value));
                Assert.Equal("detail",authorization.LastOperation);
                Assert.Equal(2,reads);
                if(projectTree)
                {
                    var options=await runtime.CascadeOptions(tree.Source.Id,new(){LevelKey="selfTree-0"});
                    Assert.Equal(nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture),Assert.Single(options).Id);
                }
                Assert.Equal("导入成功0条数据",await runtime.Import([],parent));
                Assert.Equal(nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    (await runtime.Parse(new(){[ImportRenderer.Header(tree)]="活动节点"},parent))["treeId"].GetString());
            }
            else if(!leafMatch)
            {
                Assert.Equal(1,reads);
                foreach(var (key,scope,project) in new[]{(101L,"只允许甲",actor.ProjectId),
                    (102L,"越权",actor.ProjectId),(103L,"只允许甲","2")})
                {
                    if(project=="2"&&sourceScope=="shared")continue;
                    var source=new Dictionary<string,object?>{["Id"]=key,["Name"]="许可记录",["ScopeKey"]=scope};
                    if(sourceScope!="shared")source["YzProjectId"]=project;
                    if(parented)source["R0ExactTreeOwnerId"]=parent;
                    runtime.Add(table.Name,source);
                }
                // 终止在首次匹配之后，确保在线写入和后续回显不会由离线替身模拟。
                runtime.AfterRead=(entity,limit)=>
                {
                    if(entity==table.Name&&limit==2)throw new InvalidOperationException("已观察首列匹配");
                };
                await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([new(){["记录名"]="许可记录"}],parent));
                var match=runtime.ReadCalls.Last(call=>call.Entity==table.Name&&call.Method=="ToListAsync");
                Assert.Equal(1,match.Count);
                Assert.Equal("import",authorization.LastOperation);
            }
        }
    }

    /// <summary>树名称缓存、未声明字段及精确目标页不能借来源页物理范围证明发布。</summary>
    [Theory]
    [InlineData("tree_name")]
    [InlineData("missing_column")]
    [InlineData("exact_target_page")]
    public void Redundant_self_tree_does_not_publish_unproven_exact_scope(string field)
    {
        var catalog=RedundantPhysicalSelfTreeTests.Catalog("r1_exact_guard","string","int64","single");
        var page=catalog.ConfigPages.Single(candidate=>candidate.Id==(field=="exact_target_page"?"301":"201"));
        page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(field=="exact_target_page"?"name":field);
        catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("realName");
        var output=Path.Combine(Path.GetTempPath(),"metarill-r1-exact-guard",Guid.NewGuid().ToString("N"));
        Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(catalog,output,"Example.GuardExactTree",NonRedundantApplicationFixture.Root()));
        Assert.False(Directory.Exists(output));
    }

    /// <summary>隐藏派生匹配参与实际生成程序集的读取过滤及私有锁计划，不进入本页VO。</summary>
    [Theory]
    [InlineData(false,true)][InlineData(true,true)][InlineData(true,false)]
    public async Task Derived_match_compiles_as_hidden_read_dependency_and_separate_lock_plan(bool scopedTarget,bool withParent)
    {
        var catalog=Catalog(true);
        var metadataPage=catalog.ConfigPages.Single(page=>page.Id=="101");
        metadataPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("customer_notes");
        const long storeId=9007199254741993;
        if(scopedTarget)
        {
            catalog.ConfigTables.Single(target=>target.Id=="2").IsRongyu=0;
            catalog.ConfigColumns.AddRange([
                new(){Id="217",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"},
                new(){Id="218",ConfigTableId="2",ColumnName="status",LogicalType="int32"}
            ]);
            // 有父的单选页与无父的 List 页都按实际目标页匹配角色值。
            var targetPage=catalog.ConfigPages.Single(target=>target.Id=="201");
            if(!withParent)
            {
                targetPage.WhereSql="";
                targetPage.Extra["type"]=JsonSerializer.SerializeToElement(0);
                catalog.ConfigColumns.Single(column=>column.Id=="15").ControlKind="List";
            }
            targetPage.WhereSql+=(withParent?" AND ":"")+"store_id=@current_store_id AND status=2";
        }
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="101"&&field.ConfigColumnId=="16")){field.IsShow=0;field.IsEdit=0;field.Extra["isInGrid"]=JsonSerializer.SerializeToElement(0);field.Extra["isInEdit"]=JsonSerializer.SerializeToElement(0);}
        var model=GenerationModel.Create(catalog,"Example.DerivedScope");var table=model.Tables.Single(table=>table.Source.Id=="1");var page=table.Pages.Single(page=>page.Source.Id=="101");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-exact-scope");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="metarill_business_test",ConnectionString="Server=127.0.0.1;Database=metarill_business_test;User ID=unused;Password=unused;"});
            var actor=new RuntimeActor(1,"离线派生范围",false,catalog.YzProjectId,page.Source.YzAdminTypeId){StoreId=scopedTarget?storeId:null};var authorization=new Authorization(actor);
            var type=assembly.GetType(model.Namespace+".Generated.Services."+table.Name+"Service",true)!;var mapper=Activator.CreateInstance(assembly.GetType(model.Namespace+".Generated.Mappers."+table.Name+"Mapper",true)!,[session]);
            var service=Activator.CreateInstance(type,[session,mapper,new SnowflakeIdGenerator(862),Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),authorization])!;
            var plan=Assert.IsType<NonRedundantReadPlan>(type.GetField("ExactReadPlan101",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));Assert.Equal("string",Assert.Single(plan.OutputTypes).Value);Assert.Equal("customer_notes",Assert.Single(plan.OutputTypes).Key);
            var filters=(List<FixedReadFilter>)type.GetMethod("ReadFilters101",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(service,[new PageRequest{ParentId="71"},actor,"export"])!;
            Assert.Single(filters,filter=>filter.Field=="customer_notes"&&filter.Comparison==FixedReadComparison.In);Assert.Equal("export",authorization.LastOperation);
            var vo=assembly.GetType(model.Namespace+".Generated.VOs."+page.Name+"Vo",true)!;Assert.Null(vo.GetProperty("CustomerNotes"));
            // 反射调用须显式占位可选参数，保留生成方法默认启用真实事务锁的合同。
            var scope=type.GetMethod("Scope101",BindingFlags.NonPublic|BindingFlags.Instance)!;var locking=Assert.Single(scope.GetParameters().Skip(3));Assert.Equal("exactLocking",locking.Name);Assert.True(locking.IsOptional);Assert.Equal(true,locking.DefaultValue);
            var error=Assert.Throws<TargetInvocationException>(()=>scope.Invoke(service,[actor,"71","update",Type.Missing]));Assert.IsType<InvalidOperationException>(error.InnerException);Assert.Contains("真实写事务",error.InnerException!.Message);
            if(scopedTarget)
            {
                // 执行实际生成的不加锁记录入口，核对写前锁定复用的同一个匹配计划。
                var entity=assembly.GetType(model.Namespace+".Generated.Entities."+table.Name,true)!;
                var toSql=typeof(ExactDataManageGenerationTests).GetMethod(nameof(TypedSql),BindingFlags.NonPublic|BindingFlags.Static)!.MakeGenericMethod(entity);
                string Sql(RuntimeActor current,string operation)=>(string)toSql.Invoke(null,
                    [scope.Invoke(service,[current,"71",operation,false])!])!;
                foreach(var operation in new[]{"update","delete","copy","import"})
                {
                    var sql=Sql(actor,operation);
                    Assert.Equal(operation,authorization.LastOperation);
                    Assert.Contains(".`store_id`",sql);
                    Assert.Contains(".`status`",sql);
                    Assert.Matches(@"@mt_e_\w+_constant_\w+",sql);
                    Assert.DoesNotContain(storeId.ToString(),sql);
                    Assert.DoesNotContain("只允许甲",sql);
                    Assert.Equal(withParent,sql.Contains("BINARY CAST(b.`group_id` AS CHAR)",StringComparison.Ordinal));
                    Assert.DoesNotContain("FOR UPDATE",sql,StringComparison.OrdinalIgnoreCase);
                }
                authorization.Actor=actor with{StoreId=null};
                var denied=Assert.Throws<TargetInvocationException>(()=>Sql(authorization.Actor,"update"));
                Assert.IsType<UnauthorizedAccessException>(denied.InnerException);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>未配置精确字段的旧页面不增加授权依赖、参数或调用；源元数据不变。</summary>
    [Fact]
    public void Existing_unconfigured_pages_keep_the_original_service_contract()
    {
        var catalog=GeneratorTests.Catalog();var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.NoExact");var source=BackendRenderer.Render(model).Single(file=>file.Path=="Services/CustomerService.g.cs").Content;
        Assert.DoesNotContain("ResolveExactDataManage",source);Assert.DoesNotContain("string authorizationOperation",source);Assert.Equal(before,JsonSerializer.Serialize(catalog));
    }
    /// <summary>坏声明、缺后台或未知字段均在渲染期拒绝，不输出看似成功的无限制查询。</summary>
    [Theory]
    [InlineData("expression")][InlineData("missing-field")][InlineData("missing-admin")][InlineData("array-field")]
    public void Unproven_scope_declarations_do_not_silently_disappear(string scenario)
    {
        var catalog=Catalog(false);var page=catalog.ConfigPages[0];
        switch(scenario)
        {
            case "expression":page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("name OR 1=1");break;
            case "missing-field":page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("unknown");break;
            case "missing-admin":catalog.YzAdminTypes.Clear();break;
            case "array-field":catalog.ConfigColumns.Single(column=>column.ColumnName=="name").ControlKind="FileLibrary";break;
        }
        var model=GenerationModel.Create(catalog,"Example.InvalidExact");
        var expected=scenario switch{"expression"=>typeof(ArgumentException),"array-field"=>typeof(NotSupportedException),_=>typeof(InvalidOperationException)};
        var error=Assert.Throws(expected,()=>BackendRenderer.Render(model).ToArray());Assert.Contains("精确管理",error.Message);
    }
    /// <summary>实际生成的单选 Excel 读取目标页的派生匹配计划，普通候选保持原入口。</summary>
    [Theory]
    [InlineData(false, "OnlyNew", "list", false)]
    [InlineData(true, "OverWriteByFirstColumn", "edit", false)]
    [InlineData(false, "OnlyNew", "list", true)]
    [InlineData(true, "OverWriteByFirstColumn", "edit", true)]
    public async Task Redundant_selection_excel_uses_target_derived_exact_plan(bool fixedTarget, string importMode,
        string exportMode, bool derivedDisplay)
    {
        const string generatedNamespace = "Example.ExcelDerivedExact";
        var catalog = RedundantMultiNameCacheTests.Published(RelationOptionsContractTests.Catalog());
        catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement("realName");
        catalog.ConfigTables.Single(table => table.Id == "3").IsRongyu = 0;
        catalog.ConfigTables.Single(table => table.Id == "1").IsRongyu = 0;
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        sourcePage.WhereSql = "yz_project_id=@current_yz_project_id";
        sourcePage.IsImport = sourcePage.IsExport = 1;
        sourcePage.Extra["importMethod"] = JsonSerializer.SerializeToElement(importMode);
        sourcePage.Extra["exportMethod"] = JsonSerializer.SerializeToElement(exportMode);
        var foreign = catalog.ConfigColumns.Single(column => column.Id == "25");
        foreign.ControlKind = "SelectPage";
        foreign.ControlDetail = JsonSerializer.Serialize(new { pageId = "301", tableId = "3",
            nameField = derivedDisplay ? "parent_alias" : "name" });
        foreign.Name = "目标名称";
        foreign.SortNo = -10;

        var targetPage = catalog.ConfigPages.Single(page => page.Id == "301");
        targetPage.WhereSql = "yz_project_id=@current_yz_project_id" + (fixedTarget ? " AND status=3" : "");
        targetPage.Extra["type"] = JsonSerializer.SerializeToElement(1);
        targetPage.Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement("parent_name");
        var innerForeign = catalog.ConfigColumns.Single(column => column.Id == "36");
        innerForeign.ControlKind = "List";
        innerForeign.ControlDetail = """{"tableId":"1","nameField":"name"}""";
        innerForeign.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("101");
        if (fixedTarget)
        {
            catalog.ConfigPages.Single(page => page.Id == "101").WhereSql += " AND store_id=@current_store_id";
            catalog.ConfigColumns.Add(new() { Id = "15", ConfigTableId = "1", YzProjectId = catalog.YzProjectId,
                ColumnName = "store_id", LogicalType = "int64" });
        }
        catalog.ConfigColumns.AddRange([
            new() { Id = "37", ConfigTableId = "3", YzProjectId = catalog.YzProjectId, ColumnName = "parent_name", LogicalType = "string",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("parent.name") } },
            new() { Id = "38", ConfigTableId = "3", YzProjectId = catalog.YzProjectId, ColumnName = "status", LogicalType = "int32" }
        ]);
        if (derivedDisplay)
        {
            catalog.ConfigColumns.AddRange([
                new() { Id = "16", ConfigTableId = "1", YzProjectId = catalog.YzProjectId, ColumnName = "alias", LogicalType = "string" },
                new() { Id = "39", ConfigTableId = "3", YzProjectId = catalog.YzProjectId, ColumnName = "parent_alias", LogicalType = "string",
                    Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("parent.alias") } }
            ]);
            catalog.ConfigPageColumns.Add(new() { Id = "30139", ConfigPageId = "301", ConfigColumnId = "39",
                YzProjectId = catalog.YzProjectId, IsEdit = 0 });
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-single-excel-exact");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, generatedNamespace);
            new FrontendPackager().Validate(catalog);
            var source = await File.ReadAllTextAsync(Path.Combine(generated, "Services/RelationSourceService.g.cs"));
            Assert.Contains("DerivedOptionsRows201_25Async(request.ParentId,groupTargetId.Key",source);
            Assert.Contains("cancellationToken,locking:true",source);
            Assert.Contains("condition:scope.Condition,currentRead:true",source);
            Assert.Contains("RelationTargetService.ExactReadPlan301",source);
            Assert.Contains("actor, cancellationToken, true, false",source);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var session = new DatabaseSession(new()
            {
                Provider = "mysql",
                ExpectedDatabase = "metarill_business_test",
                ConnectionString = "Server=127.0.0.1;Database=metarill_business_test;User ID=unused;Password=unused;"
            });
            var actor = new RuntimeActor(1, "单选 Excel 权限", false, catalog.YzProjectId, sourcePage.YzAdminTypeId)
            {
                StoreId = 9007199254741987
            };
            var authorization = new Authorization(actor, "301");
            var type = assembly.GetType(generatedNamespace + ".Generated.Services.RelationSourceService", true)!;
            var mapper = Activator.CreateInstance(assembly.GetType(generatedNamespace + ".Generated.Mappers.RelationSourceMapper", true)!, [session]);
            var service = Activator.CreateInstance(type, [session, mapper, new SnowflakeIdGenerator(862),
                Array.Empty<IRecordMutationObserver>(), Array.Empty<IRecordMutationGuard>(), authorization])!;
            var targetType = assembly.GetType(generatedNamespace + ".Generated.Services.RelationTargetService", true)!;
            var match = Assert.IsType<NonRedundantReadPlan>(targetType.GetField("ExactReadPlan301", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
            Assert.Equal("parent_name", Assert.Single(match.OutputTypes).Key);
            {
                var names = Assert.IsType<NonRedundantReadPlan>(type.GetField("DerivedOptionsPlan201_25",
                    BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
                Assert.Equal(new[] { "id", derivedDisplay?"parent_alias":"name" }.Order(),names.OutputTypes.Keys.Order());
                var bound = names.BindAccount(actor);
                var mysql = typeof(NonRedundantReadPlan).GetProperty("MySql", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bound)!;
                var expression = mysql.GetType().GetMethod("Expression", BindingFlags.Instance | BindingFlags.NonPublic)!;
                if(derivedDisplay)Assert.Contains(".\u0060alias\u0060",(string)expression.Invoke(mysql,["parent_alias"])!);
                Assert.Contains(".\u0060name\u0060", (string)expression.Invoke(mysql, ["parent_name"])!);
                if (fixedTarget)
                {
                    var parameters = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(mysql.GetType()
                        .GetProperty("Constants", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(mysql));
                    Assert.Contains(actor.StoreId, parameters.Values);
                }
                var derivedScope = type.GetMethod("DerivedOptionsScope201_25Async", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var scoped = (Task<(List<FixedReadFilter> Filters, FixedConditionSqlPlan? Condition)>)derivedScope.Invoke(service,
                    [null, null, actor, CancellationToken.None, null, false])!;
                var result = await scoped;
                var exact = Assert.Single(result.Filters, filter => filter.Field == "parent_name");
                Assert.Equal(FixedReadComparison.In, exact.Comparison);
                Assert.Equal(new object?[] { "只允许甲", "只允许乙" }, Assert.IsAssignableFrom<IReadOnlyList<object?>>(exact.Value));
                Assert.Equal("list", authorization.LastOperation);

                var importer = type.GetMethod("ImportRelation201_25Async", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var rejected = (Task)importer.Invoke(service, [JsonSerializer.SerializeToElement("候选"), null, actor, CancellationToken.None])!;
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => rejected);
                authorization.Value = "[]";
                var emptyScope = (Task<(List<FixedReadFilter> Filters, FixedConditionSqlPlan? Condition)>)derivedScope.Invoke(service,
                    [null, null, actor, CancellationToken.None, null, false])!;
                Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>((await emptyScope).Filters.Single(filter => filter.Field == "parent_name").Value));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>独立和共享级联权限按目标页逻辑值匹配，联接名称沿实际中间页读取。</summary>
    [Theory]
    [InlineData(false, "countryId", "country_id")]
    [InlineData(true, "countryId", "country_id")]
    [InlineData(true, "countryName", "country_name")]
    [InlineData(false, "countryId", "country_id", "country_name")]
    [InlineData(true, "countryName", "country_name", "area_name")]
    [InlineData(false, "countryId", "country_id", "country_name", true)]
    [InlineData(true, "countryName", "country_name", "area_name", true)]
    [InlineData(false, "areaId", "area_id", null, true, true)]
    [InlineData(false, "areaId", "area_id", "country_name", true, true)]
    [InlineData(true, "areaName", "area_name", "country_name", false, true, true)]
    [InlineData(false, "name", "name", null, true, true, false, true)]
    [InlineData(true, "dictionaryName", "dictionary_name", "country_name", true, true, true, true)]
    [InlineData(false, "areaId", "area_id", "country_name", true, true, false, true)]
    [InlineData(true, "areaName", "area_name", "country_name", true, true, true, true)]
    [InlineData(false, "name", "name", null, true, true, false, false,0)]
    [InlineData(true, "dictionaryName", "dictionary_name", "country_name", true, true, true, false,0)]
    [InlineData(false, "countryName", "country_name", null, true, false, false, false,0,true)]
    [InlineData(false, "countryName", "country_name", null, true, false, false, false,1,true)]
    [InlineData(false, "name", "name", "country_name", true, true, false, false,0,true,true)]
    [InlineData(true, "name", "name", "area_name", true, true, true, false,1,true,true)]
    [InlineData(false, "name", "name", "country_name", true, true, false, false,1,false,true,true)]
    [InlineData(false, "name", "name", "country_name", true, true, false, false,1,true,true,true,true)]
    [InlineData(true, "dictionaryName", "dictionary_name", "area_name", true, true, true, false,1,true,true)]
    [InlineData(false, "countryName", "country_name", null, true, false, false, false,0,true,true)]
    [InlineData(true, "areaName", "area_name", null, true, false, false, false,1,true,true)]
    [InlineData(false, "placeId", "place_id", "country_name", true, true, false, false,1,true,true)]
    [InlineData(false, "countryName", "country_name", null, true, false, false, true,0,false,true)]
    [InlineData(true, "areaName", "area_name", null, true, true, false, true,1,true,true)]
    public async Task Selection_excel_uses_target_cascade_exact_plan(bool shared, string key, string field,
        string? fixedField = null, bool physicalName = false, bool logicalParent = false, bool independentParent = false,
        bool list=false,int sourceMode=1,bool importCondition=false,bool globalTarget=false,bool globalAncestor=false,bool globalSource=false)
    {
        const string generatedNamespace = "Example.ExcelCascadeExact";
        var catalog = shared ? SharedCrossExactScopeGenerationTests.Catalog(key)
            : RedundantMultiNameCacheTests.Published(NonRedundantCrossTableGenerationTests.Catalog("exact_single", "string", "int64"));
        var targetPage = catalog.ConfigPages.Single(page => page.Id == "201");
        targetPage.Extra["type"] = JsonSerializer.SerializeToElement(list?0:1);
        targetPage.Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement(key);
        if(globalTarget)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            targetPage.WhereSql="id > 0";
            targetPage.IsExport=1;
        }
        if(globalAncestor)
        {
            catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            foreach(var parentPage in catalog.ConfigPages.Where(page=>page.ConfigTableId=="3"))
                parentPage.WhereSql="";
        }
        if (fixedField is not null) targetPage.WhereSql += $" AND {fixedField}='固定候选'";
        if (logicalParent) targetPage.WhereSql += " AND country_id=@parent_id";
        var project = catalog.YzProjectId;
        var admin = targetPage.YzAdminTypeId;
        var label = physicalName ? "name" : "dictionary_name";
        catalog.YzAdminTypes.Single(type => type.Id == admin).Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement("realName");
        catalog.ConfigTables.AddRange([
            new() { Id = "990", YzProjectId = project, TableName = "exact_excel_dictionary", IsRongyu = 0 },
            new() { Id = "991", YzProjectId = project, TableName = "exact_excel_consumer", IsRongyu = sourceMode }
        ]);
        catalog.ConfigColumns.AddRange([
            new() { Id = "99001", YzProjectId = project, ConfigTableId = "990", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "99002", YzProjectId = project, ConfigTableId = "990", ColumnName = "name", LogicalType = "string" },
            new() { Id = "99003", YzProjectId = project, ConfigTableId = "990", ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "99004", YzProjectId = project, ConfigTableId = "990", ColumnName = "store_id", LogicalType = "int64" },
            new() { Id = "99101", YzProjectId = project, ConfigTableId = "991", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "99102", YzProjectId = project, ConfigTableId = "991", ColumnName = "target_id", LogicalType = "int64",
                Name = "目标名称", LinkConfigTableId = "2", ControlKind = list?"List":"SelectPage",
                ControlDetail = JsonSerializer.Serialize(new { pageId = "201", tableId = "2", nameField = label,
                    whereSql = importCondition?"area_name <> '仅选档排除'":"" }),
                Extra=new(){["linkConfigPageId"]=JsonSerializer.SerializeToElement("201")} },
            new() { Id = "99103", YzProjectId = project, ConfigTableId = "991", ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "99005", YzProjectId = project, ConfigTableId = "2", ColumnName = "dictionary_id", LogicalType = "int64",
                LinkConfigTableId = "990", ControlKind = "List", ControlDetail = """{"tableId":"990","nameField":"name"}""",
                Extra = new() { ["linkConfigPageId"] = JsonSerializer.SerializeToElement("9901") } },
            new() { Id = "99006", YzProjectId = project, ConfigTableId = "2", ColumnName = "dictionary_name", LogicalType = "string",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("dictionary.name") } }
        ]);
        catalog.ConfigPages.AddRange([
            new() { Id = "9901", YzProjectId = project, YzAdminTypeId = admin, ConfigTableId = "990",
                WhereSql = "yz_project_id=@current_yz_project_id" + (shared ? " AND store_id=@current_store_id" : "") },
            new() { Id = "9911", YzProjectId = project, YzAdminTypeId = admin, ConfigTableId = "991",
                WhereSql = "yz_project_id=@current_yz_project_id", IsImport = 1, IsExport = 1,
                Extra = new() { ["importMethod"] = JsonSerializer.SerializeToElement(shared ? "OverWriteByFirstColumn" : "OnlyNew"),
                    ["exportMethod"] = JsonSerializer.SerializeToElement(shared ? "edit" : "list") } }
        ]);
        catalog.ConfigPageColumns.AddRange([
            new() { Id = "99012", YzProjectId = project, ConfigPageId = "9901", ConfigColumnId = "99002" },
            new() { Id = "99112", YzProjectId = project, ConfigPageId = "9911", ConfigColumnId = "99102" },
            new() { Id = "20199006", YzProjectId = project, ConfigPageId = "201", ConfigColumnId = "99006", IsEdit = 0 }
        ]);
        if(globalTarget)
        {
            // 全局目标的公开联接也必须沿已发布目标；字典不是项目私有表。
            catalog.ConfigTables.Single(table=>table.Id=="990").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page=>page.Id=="9901").WhereSql=field=="dictionary_name"?
                "store_id=@current_store_id":"";
        }
        if (logicalParent)
        {
            catalog.ConfigColumns.Add(new() { Id = "99104", YzProjectId = project, ConfigTableId = "991",
                ColumnName = "country_id", Name = "父级", LogicalType = "int64", LinkConfigTableId = "3" });
            if (independentParent)
                catalog.ConfigPageColumns.Add(new() { Id = "99114", YzProjectId = project, ConfigPageId = "9911", ConfigColumnId = "99104" });
            else
                catalog.ConfigPages.Single(page => page.Id == "9911").WhereSql += " AND country_id=@parent_id";
            Assert.Throws<NotSupportedException>(() => NonRedundantReads.CompileCrossPageCandidate(catalog, "2", "201", ["id"], []));
        }
        if(globalSource)
        {
            catalog.ConfigTables.Single(table=>table.Id=="991").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="99103");
            catalog.ConfigPages.Single(page=>page.Id=="9911").WhereSql="country_id=@parent_id";
            catalog.ConfigColumns.Add(new(){Id="99105",ConfigTableId="991",YzProjectId=project,
                ColumnName="target_name",LogicalType="string",Extra=new()
                {
                    ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=JsonSerializer.SerializeToElement("target.name")
                }});
        }
        var model = GenerationModel.Create(catalog, generatedNamespace);
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var exact = ExactDataManageCompilation.Resolve(model, table, table.Pages.Single(item => item.Source.Id == "201"))!;
        Assert.Equal(field is "name" or "dictionary_name"?0:shared?2:1,exact.CrossPlans?.Count??0);
        Assert.Equal(field, exact.Column.Source.ColumnName);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-single-excel-cross-exact");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), generatedNamespace);
            new FrontendPackager().Validate(catalog);
            var source = await File.ReadAllTextAsync(Path.Combine(directory, "generated/Services/ExactExcelConsumerService.g.cs"));
            Assert.Contains(globalTarget?"CompileGlobalExactSingleCandidate":logicalParent ? "CompileExactSingleParentCandidate" :
                fixedField is not null||importCondition ? "CompileRelationMembership" : shared ? "CompileProjectPage" : "CompileCross", source);
            if (logicalParent)
            {
                Assert.Contains(list&&importCondition
                    ?"ApplyCondition(query,session,DerivedOptionsPlan9911_99102.BindAccount(actor)"
                    :"ApplyCandidate(query,session,DerivedOptionsPlan9911_99102.BindAccount(actor)", source);
                Assert.Contains("""ResolveExactDataManage("201", "list", "real_name")""", source);
                Assert.Contains(exact.Derived?"Service.ExactReadPlan201":"ExactDataManageSql.Apply(",source);
                Assert.Contains(independentParent ? "relationContext.TryGetValue(\"countryId\"" : "targetParentId??=parentId", source);
            }
            if (fixedField is not null)
            {
                if (!logicalParent) Assert.Contains("ApplyCondition(query,session,DerivedOptionsPlan9911_99102.BindAccount(actor)", source);
                Assert.Contains(exact.Derived?"Service.ExactReadPlan201":"ExactDataManageSql.Apply(",source);
                if(exact.Derived)Assert.Contains("locking:locking",source);
            }
            Assert.Contains("DerivedOptionsRows9911_99102Async(request.ParentId,groupTargetId.Key", source);
            Assert.Contains(importCondition&&!list?"scope.Condition.And(importCondition)":"condition:scope.Condition,currentRead:true",source);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor = new RuntimeActor(1, "级联精确范围", false, project, admin) { StoreId = 9007199254741987 };
            const long number = 9007199254741989;
            var nameField = field.EndsWith("_name", StringComparison.Ordinal);
            var authorization = new Authorization(actor, "201") { Value = nameField ? "[\"范围甲\"]" : "[\"9007199254741989\"]" };
            using var session = new DatabaseSession(new()
            {
                Provider = "mysql", ExpectedDatabase = "metarill_business_test",
                ConnectionString = "Server=127.0.0.1;Database=metarill_business_test;User ID=unused;Password=unused;"
            });
            var type = assembly.GetType(generatedNamespace + ".Generated.Services.ExactExcelConsumerService", true)!;
            var mapper = Activator.CreateInstance(assembly.GetType(generatedNamespace + ".Generated.Mappers.ExactExcelConsumerMapper", true)!, [session]);
            var service = Activator.CreateInstance(type, [session, mapper, new SnowflakeIdGenerator(862),
                Array.Empty<IRecordMutationObserver>(), Array.Empty<IRecordMutationGuard>(), authorization])!;
            var plan = Assert.IsType<NonRedundantReadPlan>(type.GetField("DerivedOptionsPlan9911_99102",
                BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
            Assert.Equal(new[] { "id", label }.Order(), plan.OutputTypes.Keys.Order());
            var mysql = typeof(NonRedundantReadPlan).GetProperty("MySql", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(plan.BindAccount(actor))!;
            if(exact.CrossPlans is not null)
            {
                var expression=typeof(ExactDataManageSql).GetMethod("CrossExpression",BindingFlags.Static|BindingFlags.NonPublic)!;
                var sql=(string)expression.Invoke(null,[mysql,field])!;
                Assert.Contains("CASE WHEN",sql,StringComparison.OrdinalIgnoreCase);
                Assert.NotEqual($"b.\u0060{field}\u0060",sql);
                if(globalTarget)
                {
                    var targetType=assembly.GetType(generatedNamespace+".Generated.Services."+table.Name+"Service",true)!;
                    var writePlan=Assert.IsType<NonRedundantReadPlan>(targetType.GetField("ExactReadPlan201",
                        BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null));
                    Assert.Equal(new[]{field},writePlan.OutputTypes.Keys);
                    var write=typeof(NonRedundantReadPlan).GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!
                        .GetValue(writePlan.BindAccount(actor));
                    Assert.Contains("CASE WHEN",(string)expression.Invoke(null,[write,field])!);
                    Assert.Null(write!.GetType().GetProperty("RequiredMultiParent",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(write));
                }
            }
            else
            {
                var expression=mysql.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!;
                Assert.Equal(!exact.Derived,(string)expression.Invoke(mysql,[field])! == $"b.\u0060{field}\u0060");
            }
            if (logicalParent)
            {
                var parentField = mysql.GetType().GetProperty("RequiredMultiParent", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.Equal("country_id", parentField.GetValue(mysql));
                if(globalTarget)
                {
                    Assert.Contains("CandidateReadPlan201=",File.ReadAllText(Path.Combine(directory,"generated/Services/"+table.Name+"Service.g.cs")));
                    Assert.Contains("ExportReadPlan201=",File.ReadAllText(Path.Combine(directory,"generated/Services/"+table.Name+"Service.g.cs")));
                    if(globalAncestor)Assert.Contains("OptionsGlobalParent9911_99102",source);
                    if(exact.Derived)
                    {
                        Assert.Contains("ExactReadPlan201.BindAccount(actor)",source);
                        if(exact.CrossPlans is null)Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor with{StoreId=null}));
                    }
                    if(globalSource)
                    {
                        var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(assembly
                            .GetType(generatedNamespace+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                        Assert.Contains("target_name",maintenance.MixedSourceColumns["exact_excel_consumer"]);
                    }
                }
                var entityType = assembly.GetType(generatedNamespace + ".Generated.Entities." + table.Name, true)!;
                var query = typeof(ExactDataManageGenerationTests).GetMethod(nameof(TypedParentSql),
                    BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(entityType);
                var parentSql = (string)query.Invoke(null, [session, plan, actor, "9007199254741991"])!;
                Assert.Contains("combined_parent_parent", parentSql);
                Assert.DoesNotContain("9007199254741991", parentSql);
                Assert.Contains("WHERE", parentSql, StringComparison.OrdinalIgnoreCase);
                var parentGuard = typeof(MySqlNonRedundantReader).GetMethod("RequireMultiParentFilter",
                    BindingFlags.Static | BindingFlags.NonPublic)!;
                var rejected = Assert.Throws<TargetInvocationException>(() => parentGuard.Invoke(null,
                    [mysql, new[] { FixedReadFilter.ForCrossExact(field, [number]) }]));
                Assert.IsType<InvalidOperationException>(rejected.InnerException);
                return;
            }
            var scope = type.GetMethod("DerivedOptionsScope9911_99102Async", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var scoped = (Task<(List<FixedReadFilter> Filters, FixedConditionSqlPlan? Condition)>)scope.Invoke(service,
                [null, null, actor, CancellationToken.None, null, false])!;
            var result = await scoped;
            if (fixedField is not null)
            {
                var condition = Assert.IsType<FixedConditionSqlPlan>(result.Condition);
                using var command = new MySqlConnector.MySqlCommand();
                var predicate = condition.BindConstants(command, session, "fixed_target");
                Assert.Contains("\u0060" + fixedField + "\u0060", predicate);
                Assert.Contains("固定候选", command.Parameters.Cast<System.Data.Common.DbParameter>().Select(parameter => parameter.Value));
                Assert.DoesNotContain("固定候选", predicate);
                var logicalSql = mysql.GetType().GetMethod("Expression", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.NotEqual($"b.\u0060{fixedField}\u0060", (string)logicalSql.Invoke(mysql, [fixedField])!);
            }
            var filter = Assert.Single(result.Filters, candidate => candidate.Field == field);
            Assert.Equal("list", authorization.LastOperation);
            Assert.Equal(FixedReadComparison.In, filter.Comparison);
            object value = exact.Column.Type == "long?" ? number : nameField ? "范围甲" : "9007199254741989";
            Assert.Equal(new object?[] { value }, Assert.IsAssignableFrom<IReadOnlyList<object?>>(filter.Value));
            Assert.True((bool)typeof(FixedReadFilter).GetProperty("SharedExact", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(filter)!);
            if(globalTarget)
            {
                authorization.Value="[]";
                var empty=await (Task<(List<FixedReadFilter> Filters,FixedConditionSqlPlan? Condition)>)scope.Invoke(service,
                    [null,null,actor,CancellationToken.None,null,false])!;
                Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(Assert.Single(empty.Filters,item=>item.Field==field).Value));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>标准模型和非冗余正式应用模型共用同一已发布后台声明，不手写业务实体。</summary>
    internal static MetadataCatalog Catalog(bool nonredundant)
    {
        var catalog=nonredundant?NonRedundantApplicationFixture.Catalog("mt_exact_nr"):GeneratorTests.Catalog();
        if(!nonredundant)catalog.YzAdminTypes.Add(new(){Id="10",YzProjectId=catalog.YzProjectId});
        var page=catalog.ConfigPages.Single(page=>page.Id=="101");if(!nonredundant)page.YzAdminTypeId="10";
        if(nonredundant)
        {
            // 原夹具该字段在编辑页可见；本专项显式关闭两个原标志，才用于证明纯隐藏范围依赖。
            var column=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="1"&&column.ColumnName==Match(true));
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="101"&&field.ConfigColumnId==column.Id))
            {field.IsShow=0;field.IsEdit=0;field.Extra["isInGrid"]=JsonSerializer.SerializeToElement(0);field.Extra["isInEdit"]=JsonSerializer.SerializeToElement(0);}
        }
        page.IsCopy=1;page.IsExport=1;page.IsImport=1;page.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(Match(nonredundant));
        catalog.YzAdminTypes.Single(admin=>admin.Id==page.YzAdminTypeId).Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("realName");return catalog;
    }
    /// <summary>非冗余样本使用隐藏物理列，证明范围不会顺便扩充响应字段。</summary>
    private static string Match(bool nonredundant)=>nonredundant?"private_payload":"name";
    /// <summary>由FreeSql实际解析实体表达式，测试不复制SQL渲染算法。</summary>
    private static string TypedSql<T>(object query)where T:class=>((ISelect<T>)query).ToSql();
    /// <summary>检查真实适配器对逻辑父参数的相关查询，验证过程无需打开数据库连接。</summary>
    private static string TypedParentSql<T>(DatabaseSession session, NonRedundantReadPlan plan, RuntimeActor actor, string parent) where T : class =>
        NonRedundantCrossTableScopeSql.ApplyCandidate(session.Select<T>(), session, plan.BindAccount(actor),
            "combined_parent", actor.ProjectId, false, parent).ToSql();

    /// <summary>原单值控件共用隐藏叶名权限，单选专用条件只影响导入，下拉条件随每个入口绑定。</summary>
    [Theory]
    [InlineData(0,false,false,"SelectPage",false)]
    [InlineData(1,false,false,"SelectPage",false)]
    [InlineData(0,false,true,"SelectPage",false)]
    [InlineData(0,true,true,"SelectPage",false)]
    [InlineData(1,true,false,"SelectPage",false)]
    [InlineData(0,false,false,"List",false)]
    [InlineData(1,false,false,"List",false)]
    [InlineData(0,false,true,"List",false)]
    [InlineData(0,true,true,"List",false)]
    [InlineData(1,false,true,"List",true)]
    [InlineData(1,true,true,"List",true)]
    [InlineData(0,false,false,"SelectPage",false,true)]
    [InlineData(1,true,true,"SelectPage",false,true)]
    [InlineData(0,false,false,"List",false,true)]
    [InlineData(1,true,true,"List",false,true)]
    [InlineData(0,false,true,"List",false,false,true)]
    [InlineData(1,false,true,"List",true,false,true)]
    [InlineData(0,false,true,"List",false,true,true)]
    [InlineData(1,false,true,"List",true,true,true)]
    [InlineData(0,false,true,"List",false,true,true,true)]
    [InlineData(1,false,true,"List",true,true,true,true)]
    [InlineData(0,false,true,"List",false,true,true,true,true)]
    [InlineData(1,false,true,"List",true,true,true,true,true)]
    [InlineData(0,false,true,"SelectPage",false,true,true,true,true)]
    [InlineData(1,false,true,"SelectPage",true,true,true,true,true)]
    public async Task Tree_exact_single_selection_uses_published_page(int storage,bool logicalParent,bool controlCondition,string controlKind,bool cached,
        bool globalTarget=false,bool mixedLegacyConditions=false,bool joinedDisplay=false,bool globalProject=false)
    {
        const string ns="Example.SingleTreeExact";
        var catalog=RedundantMultiNameCacheTests.Published(
            NonRedundantCrossTableGenerationTests.Catalog("single_tree_exact","string","int64"));
        var project=catalog.YzProjectId;
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="201");
        var admin=targetPage.YzAdminTypeId;
        var list=controlKind=="List";
        var label=joinedDisplay?"region_name":"name";
        targetPage.Extra["type"]=JsonSerializer.SerializeToElement(list?0:1);
        targetPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("tree_name");
        if(globalTarget)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            targetPage.WhereSql=globalProject?"yz_project_id=@current_yz_project_id AND id > 0":"id > 0";
        }
        if(logicalParent)targetPage.WhereSql+=" AND country_id=@parent_id";
        catalog.YzAdminTypes.Single(item=>item.Id==admin).Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");

        catalog.ConfigTables.AddRange([
            new(){Id="980",YzProjectId=project,TableName="single_tree_nodes",IsRongyu=1},
            new(){Id="981",YzProjectId=project,TableName="single_tree_consumer",IsRongyu=storage}
        ]);
        var conditions=controlCondition?(list?"tree_name <> '候选排除' AND name = @formParameters.name":"tree_name <> '仅导入排除'"):"";
        if(mixedLegacyConditions)conditions+=" AND region_name <> '控件区域排除'";
        catalog.ConfigColumns.AddRange([
            new(){Id="98001",ConfigTableId="980",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="98002",ConfigTableId="980",YzProjectId=project,ColumnName="name",LogicalType="string"},
            new(){Id="98003",ConfigTableId="980",YzProjectId=project,ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="98004",ConfigTableId="980",YzProjectId=project,ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="98005",ConfigTableId="980",YzProjectId=project,ColumnName="parent_single_tree_nodes_id",
                LinkConfigTableId="980",LogicalType="int64"},
            new(){Id="98006",ConfigTableId="980",YzProjectId=project,ColumnName="store_id",LogicalType="int64"},
            new(){Id="98007",ConfigTableId="2",YzProjectId=project,ColumnName="tree_id",LogicalType="string",
                LinkConfigTableId="980",ControlKind="CascadeTree",ControlDetail=JsonSerializer.Serialize(new
                {
                    sourceMode="selfTree",displayJoiner="/",selfTree=new{table="single_tree_nodes",idField="id",nameField="name",
                        parentField="parent_single_tree_nodes_id",rootMode="blank",filterMatchMode="selfAndDescendants"}
                })},
            new(){Id="98101",ConfigTableId="981",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="98102",ConfigTableId="981",YzProjectId=project,ColumnName="name",LogicalType="string",SortNo=1},
            new(){Id="98103",ConfigTableId="981",YzProjectId=project,ColumnName="target_id",LogicalType="int64",SortNo=2,Name="目标名称",
                LinkConfigTableId="2",ControlKind=controlKind,ControlDetail=JsonSerializer.Serialize(new
                {pageId="201",tableId="2",nameField=label,whereSql=conditions}),
                Extra=new(){["linkConfigPageId"]=JsonSerializer.SerializeToElement("201")}},
            new(){Id="98104",ConfigTableId="981",YzProjectId=project,ColumnName="yz_project_id",LogicalType="int64"}
        ]);
        if(logicalParent)catalog.ConfigColumns.Add(new(){Id="98105",ConfigTableId="981",YzProjectId=project,ColumnName="country_id",
            LogicalType="int64",LinkConfigTableId="3"});
        catalog.ConfigPages.AddRange([
            new(){Id="9801",ConfigTableId="980",YzProjectId=project,YzAdminTypeId=admin,
                WhereSql="yz_project_id=@current_yz_project_id AND store_id=@current_store_id"},
            new(){Id="9811",ConfigTableId="981",YzProjectId=project,YzAdminTypeId=admin,IsImport=1,IsExport=1,
                WhereSql="yz_project_id=@current_yz_project_id"+(logicalParent?" AND country_id=@parent_id":""),
                Extra=new(){["importMethod"]=JsonSerializer.SerializeToElement(storage==0?"OnlyNew":"OverWriteByFirstColumn"),
                    ["exportMethod"]=JsonSerializer.SerializeToElement(storage==0?"list":"edit")}}
        ]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="98012",ConfigPageId="9801",ConfigColumnId="98002",YzProjectId=project},
            new(){Id="98015",ConfigPageId="9801",ConfigColumnId="98005",YzProjectId=project},
            new(){Id="98112",ConfigPageId="9811",ConfigColumnId="98102",YzProjectId=project},
            new(){Id="98113",ConfigPageId="9811",ConfigColumnId="98103",YzProjectId=project}
        ]);

        if(mixedLegacyConditions)
        {
            // 复用旧模板的树叶联接标记，另外保留一条带独立门店范围的真实联接。
            targetPage.WhereSql+=" AND tree_name <> '页面树排除' AND region_name <> '页面区域排除'";
            var regionTable=new TableMetadata{Id="982",YzProjectId=project,TableName="single_tree_region",IsRongyu=0};
            if(globalTarget)regionTable.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigTables.Add(regionTable);
            catalog.ConfigColumns.AddRange([
                new(){Id="98008",ConfigTableId="2",YzProjectId=project,ColumnName="tree_name",LogicalType="string",
                    Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1)}},
                new(){Id="98201",ConfigTableId="982",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="98202",ConfigTableId="982",YzProjectId=project,ColumnName="name",LogicalType="string"},
                new(){Id="98203",ConfigTableId="982",YzProjectId=project,ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id="98204",ConfigTableId="982",YzProjectId=project,ColumnName="store_id",LogicalType="int64"},
                new(){Id="98205",ConfigTableId="2",YzProjectId=project,ColumnName="region_id",LogicalType="int64",
                    LinkConfigTableId="982",ControlKind="List",ControlDetail="""{"tableId":"982","pageId":"9821","nameField":"name"}"""},
                new(){Id="98206",ConfigTableId="2",YzProjectId=project,ColumnName="region_name",LogicalType="string",
                    Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("region.name")}}
            ]);
            catalog.ConfigPages.Add(new(){Id="9821",ConfigTableId="982",YzProjectId=project,YzAdminTypeId=admin,
                WhereSql=(globalTarget?"":"yz_project_id=@current_yz_project_id AND ")+"store_id=@current_store_id AND name <> '区域字典停用'"});
            catalog.ConfigPageColumns.Add(new(){Id="98212",ConfigPageId="9821",ConfigColumnId="98202",YzProjectId=project});
            if(joinedDisplay)catalog.ConfigPageColumns.Add(new(){Id="20198206",ConfigPageId=targetPage.Id,ConfigColumnId="98206",YzProjectId=project,IsShow=1});
        }

        if(globalTarget&&!globalProject)
        {
            catalog.ConfigTables.Single(table=>table.Id=="980").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page=>page.Id=="9801").WhereSql="name <> '停用节点'";
        }
        else if(globalProject)catalog.ConfigPages.Single(page=>page.Id=="9801").WhereSql+=" AND name <> '停用节点'";
        if(cached)
        {
            // 树节点按账号门店限制时，名称副本必须从持久来源行取得同一门店。
            catalog.ConfigColumns.Add(new(){Id="98107",ConfigTableId="981",YzProjectId=project,ColumnName="store_id",LogicalType="int64"});
            catalog.ConfigPages.Single(page=>page.Id=="9811").WhereSql+=" AND store_id=@current_store_id";
            catalog.ConfigColumns.Add(new(){Id="98106",ConfigTableId="981",YzProjectId=project,ColumnName="target_"+label,
                LogicalType="string",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=JsonSerializer.SerializeToElement("target."+label)}});
            catalog.ConfigPageColumns.Add(new(){Id="98116",ConfigPageId="9811",ConfigColumnId="98106",YzProjectId=project,IsEdit=0});
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-single-tree-exact");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            new FrontendPackager().Validate(catalog);
            var servicePath=Path.Combine(directory,"generated/Services/SingleTreeConsumerService.g.cs");
            var source=await File.ReadAllTextAsync(servicePath);
            Assert.Contains(globalTarget?"CompileGlobalExactSingleCandidate":logicalParent?"CompileExactSingleParentCandidate":"CompileRelationMembership",source);
            Assert.Contains("Service.ExactReadPlan201",source);
            Assert.Contains("""ResolveExactDataManage("201", "list", "real_name")""",source);
            Assert.Contains("actor, cancellationToken, true, false",source);
            Assert.Contains("DerivedOptionsRows9811_98103Async",source);
            Assert.Contains("currentRead:true",source);
            Assert.Equal(controlCondition&&!list,source.Contains("scope.Condition.And(importCondition)",StringComparison.Ordinal));
            Assert.Equal(controlCondition&&list,source.Contains("var bound=OptionsCondition9811_98103.BindVariables",StringComparison.Ordinal));
            Assert.DoesNotContain("SingleImportReadPlan9811_98103",source);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if(cached)
            {
                var runtime=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!;
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(runtime.TypeHandle);
            }
            var type=assembly.GetType(ns+".Generated.Services.SingleTreeConsumerService",true)!;
            const BindingFlags staticFlags=BindingFlags.NonPublic|BindingFlags.Static;
            const BindingFlags instanceFlags=BindingFlags.NonPublic|BindingFlags.Instance;
            var plan=Assert.IsType<NonRedundantReadPlan>(type.GetField("DerivedOptionsPlan9811_98103",staticFlags)!.GetValue(null));
            var actor=new RuntimeActor(1,"叶名权限测试",false,project,admin){StoreId=9007199254741987};
            if(!globalTarget)Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor with {StoreId=null}));
            Assert.Equal(new[]{"id",label},plan.OutputTypes.Keys.Order());
            var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",instanceFlags)!.GetValue(plan.BindAccount(actor))!;
            var expression=Assert.IsType<string>(mysql.GetType().GetMethod("Expression",instanceFlags)!.Invoke(mysql,["tree_name"]));
            Assert.Contains("WITH RECURSIVE",expression);
            if(globalTarget)
            {
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    mysql.GetType().GetProperty("Constants",instanceFlags)!.GetValue(mysql));
                Assert.Contains("停用节点",constants.Values);
            }
            else Assert.Contains("`store_id`=@",expression);
            Assert.Contains("`delete_no` IS NULL",expression);
            if(mixedLegacyConditions)
            {
                var region=Assert.IsType<string>(mysql.GetType().GetMethod("Expression",instanceFlags)!.Invoke(mysql,["region_name"]));
                Assert.Contains(".`name`",region);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    mysql.GetType().GetProperty("Constants",instanceFlags)!.GetValue(mysql));
                Assert.Contains("区域字典停用",constants.Values);
                Assert.Contains(actor.StoreId,constants.Values);
            }
            if(globalProject)
            {
                // 实时回显和回填都须执行字典的项目、树叶与联接条件。回填的门店来自来源行。
                const string cacheField="target_region_name";
                object scopedRead;
                if(cached)
                {
                    var model=GenerationModel.Create(catalog,ns);
                    var binding=Assert.Single(RelationPropagationCompilation.DerivedBindings(model),item=>
                        item.Source.Source.Id=="981"&&item.Cache.Source.ColumnName==cacheField);
                    var definitions=RelationPropagationCompilation.Definitions([binding]);
                    var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,definitions);
                    var refresh=typeof(MySqlNonRedundantReadCompiler).GetMethod("CompileRefresh",staticFlags)!;
                    scopedRead=refresh.Invoke(null,[published,"981",new[]{cacheField},definitions,null])!;
                    var propagation=MixedRelationPropagationCompilation.ForModel(model);
                    Assert.Contains(cacheField,propagation.MixedSourceColumns["single_tree_consumer"]);
                    Assert.Contains("single_tree_nodes",propagation.MixedTargets);
                    Assert.Contains("single_tree_region",propagation.MixedTargets);
                }
                else
                {
                    var readback=Assert.IsType<NonRedundantReadPlan>(type.GetField("ReadPlan9811",staticFlags)!.GetValue(null));
                    scopedRead=typeof(NonRedundantReadPlan).GetProperty("MySql",instanceFlags)!.GetValue(readback.BindAccount(actor))!;
                }
                var readType=scopedRead.GetType();
                var from=Assert.IsType<string>(readType.GetProperty("From",instanceFlags)!.GetValue(scopedRead));
                var display=Assert.IsType<string>(readType.GetMethod("Expression",instanceFlags)!.Invoke(scopedRead,[cacheField]));
                var sql=from+display;
                Assert.Contains("`single_tree_nodes`",sql);
                Assert.Contains("`single_tree_region`",sql);
                Assert.Contains("WITH RECURSIVE",sql);
                Assert.True(System.Text.RegularExpressions.Regex.Matches(sql,@"`yz_project_id`=@project_scope_(number|text)").Count>=2);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(readType.GetProperty("Constants",instanceFlags)!.GetValue(scopedRead));
                foreach(var value in new[]{"页面树排除","页面区域排除","区域字典停用","停用节点"})
                    Assert.Contains(constants,pair=>Equals(pair.Value,value)&&sql.Contains(pair.Key,StringComparison.Ordinal));
                if(cached)Assert.Contains("b.`store_id`",sql);
                else Assert.Contains(constants,pair=>Equals(pair.Value,actor.StoreId)&&sql.Contains(pair.Key,StringComparison.Ordinal));
            }
            Type? dictionaryType=null;
            if(globalTarget)
            {
                dictionaryType=assembly.GetTypes().Single(service=>service.Name.EndsWith("Service",StringComparison.Ordinal)&&
                        service.GetField("ExactReadPlan201",staticFlags) is not null);
                var write=Assert.IsType<NonRedundantReadPlan>(dictionaryType.GetField("ExactReadPlan201",staticFlags)!.GetValue(null));
                Assert.Equal(new[]{"tree_name"},write.OutputTypes.Keys);
                var writeSql=typeof(NonRedundantReadPlan).GetProperty("MySql",instanceFlags)!.GetValue(write.BindAccount(actor))!;
                var writeConstants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    writeSql.GetType().GetProperty("Constants",instanceFlags)!.GetValue(writeSql));
                Assert.Contains("停用节点",writeConstants.Values);
            }
            if(logicalParent)
            {
                Assert.Equal("country_id",mysql.GetType().GetProperty("RequiredMultiParent",instanceFlags)!.GetValue(mysql));
                return;
            }
            var transport=new DerivedRuleRecordGenerationTests.Transport(plan.OutputTypes){ProjectId=project,HasRow=false};
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
                ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
            var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.SingleTreeConsumerMapper",true)!,[session]);
            var authorization=new Authorization(actor,"201");
            var service=Activator.CreateInstance(type,[session,mapper,new SnowflakeIdGenerator(862),
                Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),authorization])!;
            var read=type.GetMethod("DerivedOptionsScope9811_98103Async",instanceFlags)!;
            var formValues=list&&controlCondition?new Dictionary<string,object?>{{"formParameters.name","表单名称"}}:null;
            var result=await (Task<(List<FixedReadFilter> Filters,FixedConditionSqlPlan? Condition)>)read.Invoke(service,
                [null,null,actor,CancellationToken.None,formValues,false])!;
            if(list&&controlCondition)
            {
                using var command=new MySqlConnector.MySqlCommand();
                var predicate=Assert.IsType<FixedConditionSqlPlan>(result.Condition).BindConstants(command,session,"list_exact");
                Assert.Contains("表单名称",command.Parameters.Cast<System.Data.Common.DbParameter>().Select(parameter=>parameter.Value));
                Assert.Contains("候选排除",command.Parameters.Cast<System.Data.Common.DbParameter>().Select(parameter=>parameter.Value));
                if(mixedLegacyConditions)
                {
                    var values=command.Parameters.Cast<System.Data.Common.DbParameter>().Select(parameter=>parameter.Value).ToArray();
                    Assert.Contains("控件区域排除",values);
                    if(globalTarget)
                    {
                        // 全局页的固定条件固化在字典计划，控件条件随实际请求绑定。
                        var rows=type.GetMethod("DerivedOptionsRows9811_98103Async",instanceFlags)!;
                        await session.InReadSnapshotAsync(async()=>
                        {
                            await (Task)rows.Invoke(service,[null,null,actor,new long[]{9007199254740993},CancellationToken.None,formValues])!;
                            return true;
                        });
                        var query=Assert.Single(transport.Commands);
                        Assert.Contains("页面树排除",query.Values);
                        Assert.Contains("页面区域排除",query.Values);
                        Assert.Contains("控件区域排除",query.Values);
                        Assert.Contains("区域字典停用",query.Values);
                        Assert.Contains(actor.StoreId,query.Values);
                        Assert.Contains("表单名称",query.Values);
                        if(globalProject)
                        {
                            Assert.Contains("`yz_project_id`",query.Sql);
                            Assert.Contains(query.Values,value=>Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)==project);
                        }
                    }
                    else
                    {
                        Assert.Contains("页面树排除",values);
                        Assert.Contains("页面区域排除",values);
                    }
                }
                Assert.DoesNotContain("表单名称",predicate);
            }
            var exact=Assert.Single(result.Filters,item=>item.Field=="tree_name");
            Assert.Equal(FixedReadComparison.In,exact.Comparison);
            Assert.Equal(new object?[]{"只允许甲","只允许乙"},Assert.IsAssignableFrom<IReadOnlyList<object?>>(exact.Value));
            Assert.Equal("list",authorization.LastOperation);
            if(globalProject&&!list)
            {
                if(!cached)
                {
                    var shared=JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
                    var sharedPage=shared.ConfigPages.Single(page=>page.Id=="201");
                    sharedPage.WhereSql=sharedPage.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
                    var rejected=Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileGlobalExactSingleCandidate(
                        shared,"2","201",["id",label],["tree_name"],null));
                    Assert.Contains("全局共享候选要求显式全局的内部目标树",rejected.Message);
                }
                // 原选择弹层和 Excel 分别执行本身的公开分页及导入解析，核对 SQL 中的共同页面范围。
                var dictionaryMapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers."+
                    dictionaryType!.Name[..^"Service".Length]+"Mapper",true)!,session)!;
                var dictionary=Activator.CreateInstance(dictionaryType,[session,dictionaryMapper,new SnowflakeIdGenerator(863),
                    Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),authorization])!;
                transport.CountResult=0;
                await session.InReadSnapshotAsync(async()=>
                {
                    var pageRequest=new PageRequest{PageNo=1,PageSize=20};
                    await (Task)dictionaryType.GetMethod("Page201Async")!.Invoke(dictionary,[pageRequest,actor,CancellationToken.None])!;
                    var rows=type.GetMethod("DerivedOptionsRows9811_98103Async",instanceFlags)!;
                    await (Task)rows.Invoke(service,[null,null,actor,new long[]{9007199254740993},CancellationToken.None,null])!;
                    return true;
                });
                Assert.Equal(3,transport.Commands.Count);
                Assert.Contains(9007199254740993L,transport.Commands[^1].Values);
                foreach(var command in transport.Commands)CheckSinglePageSql(command.Sql,command.Values,import:false);
                transport.Commands.Clear();transport.HasRow=true;transport.CountResult=1;
                transport.RowValue=(field,_)=>field=="id"?9007199254740993L:field=="region_name"?"区域甲":null;
                await session.InTransactionAsync(async()=>
                {
                    var import=type.GetMethod("ImportRelation9811_98103Async",instanceFlags)!;
                    var imported=await (Task<JsonElement>)import.Invoke(service,[JsonSerializer.SerializeToElement("区域甲"),null,actor,CancellationToken.None])!;
                    Assert.Equal("9007199254740993",imported.GetString());
                    Assert.Equal(2,transport.Commands.Count);
                    foreach(var command in transport.Commands)
                    {
                        Assert.Same(session.CurrentTransaction,command.Transaction);
                        CheckSinglePageSql(command.Sql,command.Values,import:true);
                    }
                    return true;
                });

                void CheckSinglePageSql(string sql,object?[] values,bool import)
                {
                    Assert.Contains("`single_tree_nodes`",sql);
                    Assert.Contains("`single_tree_region`",sql);
                    Assert.Contains("`yz_project_id`",sql);
                    Assert.Contains(values,value=>Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)==project);
                    Assert.Contains(actor.StoreId,values);
                    foreach(var condition in new[]{"页面树排除","页面区域排除","只允许甲","只允许乙"})Assert.Contains(condition,values);
                    Assert.Equal(import,values.Contains("仅导入排除"));
                    Assert.Equal(import,values.Contains("控件区域排除"));
                    Assert.Equal(import,sql.Contains("FOR SHARE",StringComparison.OrdinalIgnoreCase));
                }
            }
            authorization.Value="[]";
            result=await (Task<(List<FixedReadFilter> Filters,FixedConditionSqlPlan? Condition)>)read.Invoke(service,
                [null,null,actor,CancellationToken.None,formValues,false])!;
            Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(Assert.Single(result.Filters,item=>item.Field=="tree_name").Value));
            if(globalProject)
            {
                var full=Path.Combine(directory,"full");
                Assert.True(new ApplicationPackager().Create(catalog,full,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(full,operation);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原下拉的物理值及固定联接权限覆盖两种存储、隐藏默认值与 Excel 入口。</summary>
    [Theory]
    [InlineData(0,0,false,false,false)]
    [InlineData(1,1,false,false,false)]
    [InlineData(1,1,false,true,false)]
    [InlineData(0,1,false,false,false)]
    [InlineData(0,0,true,false,false)]
    [InlineData(1,0,true,true,false)]
    [InlineData(1,0,false,false,true)]
    [InlineData(0,0,false,false,false,true)]
    [InlineData(1,1,false,true,false,true)]
    [InlineData(0,1,false,false,false,true)]
    [InlineData(0,0,true,false,false,true,true)]
    [InlineData(0,0,false,false,false,true,true)]
    [InlineData(1,1,false,false,false,true,true)]
    [InlineData(1,0,true,false,false,true,true)]
    [InlineData(1,0,true,true,false,true)]
    [InlineData(1,0,false,false,true,true)]
    [InlineData(0,1,false,false,false,true,true,1)]
    [InlineData(1,1,false,false,false,true,true,2)]
    [InlineData(0,0,false,false,false,true,true,1)]
    [InlineData(1,0,false,false,false,true,true,2)]
    [InlineData(1,0,false,false,true,true,false,3)]
    [InlineData(1,0,false,true,false,true,false,4)]
    [InlineData(0,0,true,false,false,true,true,1)]
    [InlineData(1,0,true,false,false,true,true,2)]
    [InlineData(1,0,true,true,false,true,true,4)]
    [InlineData(0,0,false,false,false,false,false,1)]
    [InlineData(1,1,false,false,false,false,false,2)]
    [InlineData(0,0,false,false,true,false,false,3)]
    [InlineData(1,0,false,true,false,false,false,4)]
    [InlineData(0,0,true,false,false,false,false,3)]
    [InlineData(1,0,true,false,false,false,true,3)]
    [InlineData(0,0,true,false,false,false,false,3,true)]
    [InlineData(1,0,true,false,false,false,true,3,true)]
    [InlineData(0,0,true,false,false,true,false,1,true)]
    [InlineData(1,0,true,false,false,true,true,4,true)]
    [InlineData(0,0,false,false,false,true,true,3,true)]
    [InlineData(1,0,true,true,false,true,true,4,true)]
    [InlineData(0,0,true,false,false,false,true,3,false,true)]
    [InlineData(1,0,true,false,false,false,true,3,false,true)]
    [InlineData(0,0,true,true,false,false,true,4,false,true)]
    [InlineData(1,0,true,true,false,false,true,4,true,true)]
    [InlineData(0,0,false,false,false,true,true,1,false,false,true)]
    [InlineData(1,0,false,false,false,true,true,1,false,false,true)]
    [InlineData(0,0,false,false,false,true,true,0,false,false,true)]
    [InlineData(1,0,false,false,false,true,true,0,false,false,true)]
    public async Task Single_exact_scope_uses_physical_or_joined_match(int sourceMode,int targetMode,bool joined,bool parent,bool hidden,
        bool selection=false,bool importCondition=false,int globalTarget=0,bool joinedPage=false,bool joinedControl=false,
        bool joinedImport=false)
    {
        const string ns="Example.ListExactMatch";
        var catalog=RedundantMultiNameCacheTests.Published(RelationOptionsContractTests.Catalog());
        var source=catalog.ConfigTables.Single(table=>table.Id=="2");
        var target=catalog.ConfigTables.Single(table=>table.Id=="3");
        source.IsRongyu=sourceMode;
        target.IsRongyu=targetMode;
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="301");
        var sourceField=catalog.ConfigColumns.Single(column=>column.Id=="25");
        var match=joined?"parent_name":"rank_no";
        if(!parent)sourcePage.WhereSql=targetPage.WhereSql="yz_project_id=@current_yz_project_id";
        if(globalTarget!=0)
        {
            target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            targetPage.WhereSql="rank_no >= 0";
            if(globalTarget==2)
            {
                var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="yz_project_id").Id;
                catalog.ConfigColumns.RemoveAll(column=>column.Id==project);
                catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==project);
            }
            if(globalTarget>=3)
            {
                if(parent)targetPage.WhereSql+=" AND parent_id=@parent_id";
                catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
                    ColumnName="store_id",LogicalType="int64"});
                targetPage.WhereSql+=" AND store_id=@current_store_id";
            }
        }
        var where=parent?"parent_id=@parentId AND rank_no > 0":importCondition?
            joined&&selection?"parent_name <> '排除导入'":"rank_no > 0":"";
        if(selection)
        {
            sourceField.ControlKind="SelectPage";
            targetPage.Extra["type"]=JsonSerializer.SerializeToElement(1);
            if(parent)targetPage.WhereSql+=" AND rank_no > 0";
        }
        if(globalTarget is 2 or 3&&!selection)targetPage.Extra["type"]=JsonSerializer.SerializeToElement(0);
        if(globalTarget!=0&&parent&&importCondition)where+=" AND parent_name <> '排除导入'";
        if(joinedControl)where+=" AND parent_name <> '控件排除'";
        if(joinedImport)where="parent_name <> '仅导入排除'";
        sourceField.ControlDetail=JsonSerializer.Serialize(new{tableId="3",pageId="301",nameField="name",whereSql=where});
        catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("realName");
        targetPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(match);
        catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",YzProjectId=catalog.YzProjectId,ColumnName="rank_no",LogicalType="int64"});
        if(joined||joinedPage||joinedImport)
        {
            catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=0;
            var parentColumn=catalog.ConfigColumns.Single(column=>column.Id=="36");
            parentColumn.ControlKind="List";
            parentColumn.ControlDetail="""{"tableId":"1","nameField":"name"}""";
            parentColumn.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("101");
            var parentPage=catalog.ConfigPages.Single(page=>page.Id=="101");
            if(globalTarget==0)parentPage.WhereSql+=" AND store_id=@current_store_id";
            else
            {
                catalog.ConfigTables.Single(table=>table.Id=="1").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                parentPage.WhereSql="store_id=@current_store_id";
                if(!parent)catalog.ConfigColumns.RemoveAll(column=>column.Id=="26");
                catalog.ConfigPageColumns.Add(new(){Id="30136",ConfigPageId="301",ConfigColumnId="36",
                    YzProjectId=catalog.YzProjectId,IsShow=0,IsEdit=0,
                    Extra=new(){["controlDetail"]=JsonSerializer.SerializeToElement(
                        JsonSerializer.Serialize(new{whereSql="name <> '源页限定'"}))}});
            }
            catalog.ConfigColumns.AddRange([
                new(){Id="15",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"},
                new(){Id="37",ConfigTableId="3",YzProjectId=catalog.YzProjectId,ColumnName="parent_name",LogicalType="string",
                    Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("parent.name")}}
            ]);
        }
        if(joinedPage)targetPage.WhereSql+=" AND parent_name <> '页面排除'";
        if(joinedControl&&sourceMode==1)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="27",ConfigTableId="2",ColumnName="target_name",LogicalType="string",YzProjectId=catalog.YzProjectId,
                    Extra={["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("target.name")}},
                new(){Id="28",ConfigTableId="2",ColumnName="store_id",LogicalType="int64",YzProjectId=catalog.YzProjectId}
            ]);
            catalog.ConfigPageColumns.Add(new(){Id="20127",ConfigPageId="201",ConfigColumnId="27",YzProjectId=catalog.YzProjectId,IsShow=1});
            sourcePage.WhereSql+=" AND store_id=@current_store_id";
        }
        if(hidden)
        {
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25");
            sourceField.DefaultValue="9007199254741989";
        }
        else
        {
            sourcePage.IsImport=sourcePage.IsExport=1;
            sourcePage.Extra["importMethod"]=JsonSerializer.SerializeToElement(sourceMode==0?"OnlyNew":"OverWriteByFirstColumn");
            sourcePage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(sourceMode==0?"list":"edit");
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-list-exact-match");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            new FrontendPackager().Validate(catalog);
            var serviceText=await File.ReadAllTextAsync(Path.Combine(generated,"Services/RelationSourceService.g.cs"));
            Assert.Contains("""ResolveExactDataManage("301", "list", "real_name")""",serviceText);
            Assert.Contains("actor, cancellationToken, true, false",serviceText);
            Assert.Contains(joined?"ExactDataManageSql.ApplyDerived":"ExactDataManageSql.Apply(",serviceText);
            // 已发布的物理父范围也会为冗余字典生成公开候选入口。
            var visible=!hidden&&(!selection||sourceMode==0||parent||globalTarget!=0);
            Assert.Equal(visible,serviceText.Contains("public Task<PageResult<GeneratedOption>> OptionsPage201_25Async",StringComparison.Ordinal));
            Assert.Equal(importCondition&&selection,serviceText.Contains("scope.Condition.And(importCondition)",StringComparison.Ordinal));
            if(!hidden)
            {
                Assert.Contains("currentRead:true",serviceText);
                Assert.Contains("DerivedOptionsRows201_25Async(request.ParentId,groupTargetId.Key",serviceText);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            const BindingFlags plans=BindingFlags.NonPublic|BindingFlags.Static;
            const BindingFlags internals=BindingFlags.NonPublic|BindingFlags.Instance;
            var type=assembly.GetType(ns+".Generated.Services.RelationSourceService",true)!;
            var plan=Assert.IsType<NonRedundantReadPlan>(type.GetField("DerivedOptionsPlan201_25",plans)!.GetValue(null));
            Assert.Equal(new[]{"id","name"},plan.OutputTypes.Keys.Order());
            var actor=new RuntimeActor(19,"下拉权限测试",false,catalog.YzProjectId,targetPage.YzAdminTypeId){StoreId=9007199254741987};
            if(joinedImport)
            {
                var withoutStore=actor with {StoreId=null};
                Assert.False(plan.RequiresAccount);
                Assert.Same(plan,plan.BindAccount(withoutStore));
                var importPlan=Assert.IsType<NonRedundantReadPlan>(type.GetField("DerivedImportPlan201_25",plans)!.GetValue(null));
                Assert.Equal(plan.OutputTypes.Keys.Order(),importPlan.OutputTypes.Keys.Order());
                Assert.True(importPlan.RequiresAccount);
                Assert.Throws<UnauthorizedAccessException>(()=>importPlan.BindAccount(withoutStore));
                var importSql=typeof(NonRedundantReadPlan).GetProperty("MySql",internals)!.GetValue(importPlan.BindAccount(actor))!;
                var expression=Assert.IsType<string>(importSql.GetType().GetMethod("Expression",internals)!.Invoke(importSql,["parent_name"]));
                Assert.Contains(".`name`",expression);
                var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    importSql.GetType().GetProperty("Constants",internals)!.GetValue(importSql));
                if(globalTarget!=0)Assert.Contains("源页限定",parameters.Values);
                Assert.Contains(actor.StoreId,parameters.Values);
                Assert.Contains("PageAsync(DerivedImportPlan201_25.BindAccount(actor),scope.Filters",serviceText);
                Assert.Contains("scope.Condition.And(importCondition),currentRead:true",serviceText);
                Assert.Contains("relationAuthorization.RequirePagePermission(\"201\", \"import\");",serviceText);
                actor=withoutStore;
            }
            if(joined||joinedPage||globalTarget>=3)Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor with {StoreId=null}));
            var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",internals)!.GetValue(plan.BindAccount(actor))!;
            var sql=Assert.IsType<string>(mysql.GetType().GetMethod("Expression",internals)!.Invoke(mysql,[match]));
            Assert.Equal(!joined,sql=="b.`rank_no`");
            if(joinedControl)
            {
                Assert.Contains("NonRedundantCrossTableScopeSql.ApplyCondition(query,session,DerivedOptionsPlan201_25.BindAccount(actor)",serviceText);
                var joinedConditions=Assert.IsAssignableFrom<IReadOnlySet<string>>(mysql.GetType()
                    .GetProperty("ControlConditionJoins",internals)!.GetValue(mysql));
                Assert.Contains("parent_name",joinedConditions);
                object SavedNameRead()
                {
                    if(sourceMode==0)
                    {
                        var read=Assert.IsType<NonRedundantReadPlan>(type.GetField("ReadPlan201",plans)!.GetValue(null));
                        return typeof(NonRedundantReadPlan).GetProperty("MySql",internals)!.GetValue(read.BindAccount(actor))!;
                    }
                    var maintenance=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!
                        .GetProperty("Catalog")!.GetValue(null)!;
                    var cachePlans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType()
                        .GetProperty("Plans",internals)!.GetValue(maintenance));
                    var sourcePlan=cachePlans["2"]!;
                    return sourcePlan.GetType().GetProperty("Read")!.GetValue(sourcePlan)!;
                }
                var saved=SavedNameRead();
                var nameSql=Assert.IsType<string>(saved.GetType().GetMethod("Expression",internals)!.Invoke(saved,["target_name"]));
                var from=Assert.IsType<string>(saved.GetType().GetProperty("From",internals)!.GetValue(saved));
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    saved.GetType().GetProperty("Constants",internals)!.GetValue(saved));
                var savedSql=from+nameSql;
                Assert.Contains(constants,pair=>Equals(pair.Value,"控件排除")&&savedSql.Contains(pair.Key,StringComparison.Ordinal));
                if(joinedPage)Assert.Contains(constants,pair=>Equals(pair.Value,"页面排除")&&savedSql.Contains(pair.Key,StringComparison.Ordinal));
                if(sourceMode==1)
                {
                    var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(saved.GetType()
                        .GetProperty("Reverse",internals)!.GetValue(saved));
                    Assert.Contains(reverse.Cast<object>(),item=>
                        Equals("relation_parent",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                        Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(item.GetType()
                            .GetProperty("Outputs")!.GetValue(item)).TryGetValue("target_name",out var fields)&&fields.Contains("name"));
                }
            }
            if(globalTarget!=0)
            {
                Assert.Contains("CompileGlobalExactSingleCandidate(\"3\",\"301\"",serviceText);
                var scope=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",internals)!.GetValue(mysql));
                Assert.DoesNotContain("b.`yz_project_id`",scope);
                if(parent&&!joined)Assert.Contains("rmulti_parent.`yz_project_id`",scope);
                Assert.Contains("rank_no",scope);
                if(joinedPage)
                {
                    var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                        mysql.GetType().GetProperty("Constants",internals)!.GetValue(mysql));
                    Assert.Contains(constants,pair=>Equals(pair.Value,"页面排除")&&scope.Contains(pair.Key,StringComparison.Ordinal));
                }
                if(parent)Assert.Equal("parent_id",mysql.GetType().GetProperty("RequiredMultiParent",internals)!.GetValue(mysql));
                // 没有精确权限接线的通用全局读取入口仍拒绝这个页面。
                Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileGlobalCandidate(catalog,target.Id,targetPage.Id,["id","name"]));
                var targetCode=await File.ReadAllTextAsync(Path.Combine(generated,"Services/RelationTargetService.g.cs"));
                Assert.Contains("ResolveExactDataManage(\"301\",",targetCode);
                if(joinedPage)
                {
                    Assert.Contains("CrossConditionPlan301",targetCode);
                    var targetType=assembly.GetType(ns+".Generated.Services.RelationTargetService",true)!;
                    var conditionRead=Assert.IsType<NonRedundantReadPlan>(targetType.GetField("CrossConditionPlan301",plans)!.GetValue(null));
                    Assert.Throws<UnauthorizedAccessException>(()=>conditionRead.BindAccount(actor with{StoreId=null}));
                    var conditionScope=typeof(NonRedundantReadPlan).GetProperty("MySql",internals)!.GetValue(conditionRead.BindAccount(actor))!;
                    var conditionSql=Assert.IsType<string>(conditionScope.GetType().GetMethod("Expression",internals)!.Invoke(conditionScope,["parent_name"]));
                    Assert.Contains(".`name`",conditionSql);
                }
                if(joined)
                {
                    Assert.Contains("RelationTargetService.ExactReadPlan301.BindAccount(actor)",serviceText);
                    var targetType=assembly.GetType(ns+".Generated.Services.RelationTargetService",true)!;
                    var writePlan=Assert.IsType<NonRedundantReadPlan>(targetType.GetField("ExactReadPlan301",plans)!.GetValue(null));
                    Assert.Equal(new[]{"parent_name"},writePlan.OutputTypes.Keys);
                    Assert.Throws<UnauthorizedAccessException>(()=>writePlan.BindAccount(actor with{StoreId=null}));
                    var writeSql=typeof(NonRedundantReadPlan).GetProperty("MySql",internals)!.GetValue(writePlan.BindAccount(actor))!;
                    Assert.Null(writeSql.GetType().GetProperty("RequiredMultiParent",internals)!.GetValue(writeSql));
                    var writeScope=Assert.IsType<string>(writeSql.GetType().GetProperty("Scope",internals)!.GetValue(writeSql));
                    Assert.DoesNotContain("b.`yz_project_id`",writeScope);
                    foreach(var compiledPlan in new[]{mysql,writeSql})
                    {
                        var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                            compiledPlan.GetType().GetProperty("Constants",internals)!.GetValue(compiledPlan));
                        Assert.Contains("源页限定",parameters.Values);
                        Assert.Contains(actor.StoreId,parameters.Values);
                    }
                    Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileGlobalExactSingleMatch(catalog,target.Id,targetPage.Id,"id"));
                }
            }
            if(joinedPage||joinedControl||joinedImport)
            {
                var app=Path.Combine(directory,"app");
                Assert.True(new ApplicationPackager().Create(catalog,app,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(app,operation);
            }
            if(parent)return;
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="metarill_business_test",
                ConnectionString="Server=127.0.0.1;Database=metarill_business_test;User ID=unused;Password=unused;"});
            var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.RelationSourceMapper",true)!,[session]);
            const long identifier=9007199254741989;
            var authorization=new Authorization(actor,"301"){Value=joined?"[\"只允许甲\"]":"[\"9007199254741989\"]"};
            var service=Activator.CreateInstance(type,[session,mapper,new SnowflakeIdGenerator(862),
                Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),authorization])!;
            var read=type.GetMethod("DerivedOptionsScope201_25Async",internals)!;
            var result=await (Task<(List<FixedReadFilter> Filters,FixedConditionSqlPlan? Condition)>)read.Invoke(service,
                [null,null,actor,CancellationToken.None,null,false])!;
            var exact=Assert.Single(result.Filters,item=>item.Field==match);
            Assert.Equal(FixedReadComparison.In,exact.Comparison);
            Assert.Equal(joined?(object)"只允许甲":identifier,Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<object?>>(exact.Value)));
            if(importCondition&&selection)Assert.Null(result.Condition);
            if(importCondition&&!selection)
            {
                using var conditionCommand=new MySqlConnector.MySqlCommand();
                var predicate=Assert.IsType<FixedConditionSqlPlan>(result.Condition).BindConstants(conditionCommand,session,"global_list_exact");
                Assert.Contains("`rank_no`",predicate);
            }
            if(globalTarget!=0)
            {
                Assert.Equal("list",authorization.LastOperation);
                authorization.Value="[]";
                var empty=await (Task<(List<FixedReadFilter> Filters,FixedConditionSqlPlan? Condition)>)read.Invoke(service,
                    [null,null,actor,CancellationToken.None,null,false])!;
                Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<object?>>(Assert.Single(empty.Filters,item=>item.Field==match).Value));
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>范围测试替身仅提供服务端值，和实际Web认证/范围聚合的验收分开。</summary>
    private sealed class Authorization(RuntimeActor actor, string expectedPage = "101"):IRuntimeAuthorization
    {
        internal bool Restricted=true;internal string Value="[\"只允许甲\",\"只允许乙\"]";internal string LastOperation="";
        internal RuntimeActor Actor=actor;
        /// <summary>返回当前测试身份，可切换为缺少归属的真实登录形状。</summary>
        public RuntimeActor RequireActor()=>Actor;
        /// <summary>本类只测试计划消费，不冒充角色权限决策。</summary>
        public void RequirePagePermission(string pageId,string operation){}
        /// <summary>记录计划传来的固定动作，并提供原JSON数组形状。</summary>
        public ExactDataManageValues ResolveExactDataManage(string pageId,string operation,string managerField)
        {Assert.Equal(expectedPage,pageId);Assert.Equal("real_name",managerField);LastOperation=operation;return Restricted?new(true,JsonSerializer.SerializeToElement(Value)):ExactDataManageValues.Unrestricted;}
    }
}
