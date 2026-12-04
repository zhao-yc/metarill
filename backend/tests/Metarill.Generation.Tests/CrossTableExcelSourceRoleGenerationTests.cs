using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>来源参与固定层图时按角色取名；同表／同ID仍保留各层父键和部分选择深度。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class CrossTableExcelSourceRoleGenerationTests
{
    private const string Prefix="source_excel",Namespace="Example.SourceExcel",Entity="SourceExcelSource";
    /// <summary>来源在根、中、末层单次或重复出现时，实际执行生成的导出及导入，写前由守卫记录将要执行的动作。</summary>
    [Theory]
    [InlineData(1,"string","int64",false,"list","OnlyNew",false)]
    [InlineData(2,"int64","string",false,"edit","OverWriteByFirstColumn",false)]
    [InlineData(4,"string","string",false,"list","OverWriteByFirstColumn",true)]
    [InlineData(3,"string","int64",true,"list","OnlyNew",false)]
    [InlineData(5,"int64","string",true,"edit","OverWriteByFirstColumn",false)]
    [InlineData(6,"string","string",true,"edit","OnlyNew",false)]
    [InlineData(7,"int64","int64",true,"list","OverWriteByFirstColumn",true)]
    [InlineData(3,"int64","int64",false,"edit","OnlyNew",false)]
    [InlineData(5,"string","string",false,"list","OverWriteByFirstColumn",false)]
    [InlineData(6,"int64","string",false,"edit","OverWriteByFirstColumn",true)]
    [InlineData(7,"string","int64",false,"list","OnlyNew",false)]
    public async Task Physical_source_roles_roundtrip_original_excel(int mask,string type,string parent,bool custom,string exportMode,string importMode,bool leafKey)
    {
        var roles=SourceRoles(mask);
        var catalog=roles.Length==1
            ? RedundantMultiNameCacheTests.Published(CrossTableSourceGraphTests.Catalog(Prefix,roles[0],type,parent))
            : RedundantRepeatedCrossSourceTests.Catalog(Prefix,mask,type,parent,custom);
        Enable(catalog,exportMode,importMode,leafKey);
        await Build(catalog,async(assembly,model)=>
        {
            var guard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,Entity,sourceCondition:true,guard:guard);
            var source=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(source.Pages);var plan=Assert.Single(CrossTableWriteCompilation.ForService(model,source,page));
            Assert.Equal(roles.Length,plan.Levels.Count(level=>level.Read.Target.Source.Id=="2"));
            var names=plan.Levels.Select((level,index)=>level.Read.Target.Source.Id=="2"?(custom?new[]{"国甲","区甲","城甲"}[index]:"源甲"):new[]{"国甲","区甲","城甲"}[index]).ToArray();
            var fields=Base(11,"源甲");foreach(var (level,index) in plan.Levels.Select((level,index)=>(level,index)).Where(item=>item.level.Read.Target.Source.Id=="2"))
            {fields[level.Read.Name.Property]=names[index];if(level.Read.Parent is{} parentColumn)fields[parentColumn.Property]=11L;}
            runtime.Add(Entity,fields);
            foreach(var level in plan.Levels.Where(level=>level.Read.Target.Source.Id!="2"))
            {
                var index=plan.Levels.ToList().IndexOf(level);var target=new Dictionary<string,object?>{{"Id",11L},{"Name",names[index]},{"YzProjectId",9007199254740993L},{"Status",1}};
                if(level.Read.Parent is{} parentColumn)target[parentColumn.Property]=11L;runtime.Add(level.Read.Target.Name,target);
            }
            // 同名来源行分别违背每一个真实条件，合法路径必须仍只有一条候选。
            foreach(var (id,kind) in new[]{(12L,"status"),(13L,"code"),(14L,"amount"),(15L,"deleted"),(16L,"project")})
            {
                var hidden=new Dictionary<string,object?>(fields){["Id"]=id};
                if(kind=="status")hidden["Status"]=0;if(kind=="code")hidden["Code"]="d";if(kind=="amount")hidden["Amount"]=0.01m;if(kind=="deleted")hidden["DeleteNo"]=DateTime.UtcNow;if(kind=="project")hidden["YzProjectId"]=2L;runtime.Add(Entity,hidden);
            }
            var paths=new[]{names[0]+"//",names[0]+"/"+names[1]+"/",string.Join("/",names)};
            for(var depth=0;depth<3;depth++)await AssertParsedDepth(paths[depth],depth);
            if(custom||roles.Length==1&&roles[0]!=2)AssertSlots(await Parse(names[2]),2);
            else if(roles.Length>1)await Assert.ThrowsAsync<PageImportException>(()=>Parse("源甲"));
            await Assert.ThrowsAsync<PageImportException>(()=>Parse("不存在/错误/层级"));
            var firstRole=roles[0];if(custom)
            {var wrong=names.ToArray();wrong[firstRole]="源甲";await Assert.ThrowsAsync<PageImportException>(()=>Parse(string.Join("/",wrong)));}
            for(var depth=0;depth<3;depth++)
            {
                var display=Base(101+depth,new[]{"根展示","中展示","叶展示"}[depth]);
                foreach(var (level,index) in plan.Levels.Select((level,index)=>(level,index)))display[level.Id.Property]=index<=depth?11L:null;
                runtime.Add(Entity,display);
            }
            var before=runtime.Reads.Count(value=>value.StartsWith("lock:",StringComparison.Ordinal));
            var exported=await runtime.Export(new PageRequest{SelectedIds=["101","102","103"]});
            var nameIndex=exported.Headers.ToList().IndexOf("名称");var pathIndex=exported.Headers.ToList().IndexOf("级联");Assert.True(nameIndex>=0&&pathIndex>=0);
            var cells=exported.Rows.ToDictionary(row=>row[nameIndex]!.ToString()!,row=>row[pathIndex]?.ToString());Assert.Equal(3,cells.Count);
            for(var depth=0;depth<3;depth++)
            {
                var name=new[]{"根展示","中展示","叶展示"}[depth];
                Assert.Equal(paths[depth],cells[name]);await AssertParsedDepth(cells[name]!,depth);
            }
            Assert.Equal(1,runtime.Snapshots);Assert.Equal(before,runtime.ExportLockCount);Assert.Empty(runtime.Transport.Commands);
            foreach(var field in new[]{"status","code","amount"})Assert.Contains("scope:"+field,runtime.Reads);

            var overwrite=importMode=="OverWriteByFirstColumn";
            if(overwrite)
            {
                var missing=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([
                    leafKey?new(){{"名称","叶展示"},{"级联",paths[1]}}:new(){{"级联",paths[2]}}]));
                Assert.Equal((PageImportError.MissingOverwriteKey,(int?)1,leafKey?"级联":"名称"),
                    (missing.Code.GetValueOrDefault(),missing.RowNumber,missing.ColumnName));
                Assert.Null(guard.Validation);
            }
            var importedName=overwrite?"叶展示":"追加";
            var stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([
                new(){{"名称",importedName},{"级联",overwrite?cells[importedName]:paths[1]}}]));
            Assert.Same(guard.Stop,stopped);
            Assert.Equal(overwrite?RecordMutationOperation.Update:RecordMutationOperation.Create,guard.Validation!.Operation);
            if(overwrite)Assert.Equal(103L,guard.Validation.RecordId);
            Assert.Empty(runtime.Transport.Commands);
            return;
            Task<Dictionary<string,JsonElement>> Parse(string text)=>runtime.Parse(new Dictionary<string,object?>{{"级联",text}});
            async Task AssertParsedDepth(string text,int depth)
            {
                if(leafKey&&depth<2)
                {
                    var error=await Assert.ThrowsAsync<PageImportException>(()=>Parse(text));
                    Assert.Equal(PageImportError.MissingOverwriteKey,error.Code);
                }
                else AssertSlots(await Parse(text),depth);
            }
        });
    }
    /// <summary>非冗余物理、派生、混合名称实际生成；逻辑覆盖与导出保留原页面条件的依赖列。</summary>
    [Theory]
    [InlineData(1,"physical","list","OnlyNew",false)]
    [InlineData(2,"derived","edit","OverWriteByFirstColumn",false)]
    [InlineData(4,"physical","list","OverWriteByFirstColumn",true)]
    [InlineData(3,"physical","edit","OverWriteByFirstColumn",true)]
    [InlineData(5,"derived","list","OverWriteByFirstColumn",false)]
    [InlineData(7,"mixed","edit","OnlyNew",false)]
    public Task Sparse_source_role_Excel_compiles_with_original_source_conditions(int mask,string mode,string exportMode,string importMode,bool leafKey)
    {
        var roles=SourceRoles(mask);
        var catalog=roles.Length==1
            ? NonRedundantCrossSourceTests.Catalog(Prefix,roles[0],"string","int64",mode=="derived")
            : RepeatedCrossSourceTests.Catalog(Prefix,mask,"string","int64",mode);
        Enable(catalog,exportMode,importMode,leafKey);
        return Build(catalog,(assembly,model)=>
        {
            var source=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(source.Pages);
            var path=Assert.Single(CrossTableWriteCompilation.ForService(model,source,page));
            Assert.Equal(roles.Length,path.Levels.Count(level=>level.Read.Target.Source.Id=="2"));
            var service=assembly.GetType(Namespace+".Generated.Services."+Entity+"Service",true)!;
            Assert.NotNull(service.GetMethod("Import201Async"));
            var export=ReadPlan("ExportReadPlan201");
            Assert.All(new[]{"country_id","area_id","place_id"},column=>Assert.Contains(column,export.OutputTypes.Keys));
            if(leafKey)Assert.Equal("string",ReadPlan("ImportMatchPlan201").OutputTypes["place_id"]);
            return Task.CompletedTask;
            Metarill.Data.Queries.NonRedundantReadPlan ReadPlan(string name)=>Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                service.GetField(name,BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
        });
    }

    /// <summary>使用专用业务父页与不带父参数的原候选页，验证同表目标不会继承来源请求范围。</summary>
    [Theory]
    [InlineData(1,1,0,"list","OnlyNew",false)]
    [InlineData(7,1,1,"edit","OverWriteByFirstColumn",true)]
    [InlineData(4,1,2,"edit","OverWriteByFirstColumn",false)]
    [InlineData(1,0,0,"list","OnlyNew",false)]
    [InlineData(7,0,1,"edit","OverWriteByFirstColumn",true)]
    [InlineData(4,0,2,"edit","OverWriteByFirstColumn",false)]
    [InlineData(1,0,1,"list","OverWriteByFirstColumn",true,"4")]
    [InlineData(3,1,2,"edit","OverWriteByFirstColumn",false,"5")]
    [InlineData(1,1,0,"list","OnlyNew",false,null,null,true)]
    [InlineData(1,1,1,"list","OnlyNew",false,"4",null,true)]
    [InlineData(4,1,2,"edit","OverWriteByFirstColumn",false,null,null,true)]
    [InlineData(3,1,2,"edit","OverWriteByFirstColumn",false,"5",null,true)]
    [InlineData(1,1,0,"list","OnlyNew",false,null,"scope_key")]
    [InlineData(1,1,1,"edit","OverWriteByFirstColumn",false,"4","scope_key")]
    [InlineData(1,0,0,"list","OnlyNew",false,null,"scope_key")]
    [InlineData(3,0,1,"edit","OverWriteByFirstColumn",true,null,"country_id")]
    [InlineData(4,0,1,"list","OverWriteByFirstColumn",true,null,"area_name")]
    public Task Scoped_source_role_excel_uses_actual_parent_path(int mask,int redundant,int depth,string exportMode,string importMode,bool leafKey,string? globalId=null,string? exactField=null,bool ordinary=false)
    {
        var roles=SourceRoles(mask);
        var catalog=(redundant,roles.Length) switch
        {
            (1,1)=>RedundantMultiNameCacheTests.Published(CrossTableSourceGraphTests.Catalog(Prefix,roles[0])),
            (1,_)=>RedundantRepeatedCrossSourceTests.Catalog(Prefix,mask,"string","int64",true),
            (0,1)=>NonRedundantCrossSourceTests.Catalog(Prefix,roles[0],"string","int64",false),
            _=>RepeatedCrossSourceTests.Catalog(Prefix,mask,"string","int64","derived")
        };
        if(globalId is not null)MarkGlobal(catalog,globalId);
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
        var candidate=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(sourcePage))!;
        candidate.Id="202";
        catalog.ConfigPages.Add(candidate);
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201"&&field.ConfigColumnId!="25").ToArray())
        {
            var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            copy.Id+="candidate";copy.ConfigPageId=candidate.Id;catalog.ConfigPageColumns.Add(copy);
        }
        var parentColumn=new[]{"country_id","area_id","place_id"}[depth];
        sourcePage.WhereSql+=" AND "+parentColumn+"=@parent_id";
        Enable(catalog,exportMode,importMode,leafKey);
        if(ordinary)
        {
            sourcePage.Extra["type"]=JsonSerializer.SerializeToElement(1);
            sourcePage.Extra["isSum"]=JsonSerializer.SerializeToElement(1);
            var amount=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="83");
            amount.IsShow=1;
            amount.Extra["sumKind"]=JsonSerializer.SerializeToElement(1);
        }
        var exact=ConfigureExact(catalog,sourcePage,exactField);
        ColumnMetadata? file=null;
        if(redundant==0&&exactField is "country_id" or "area_name")
        {
            file=new(){Id="904",ConfigTableId="2",ColumnName="attachments",LogicalType="string",ColumnLength="max",
                ControlKind="FileLibrary",ControlDetail="{\"accessMode\":\"PROTECTED\"}",YzProjectId=catalog.YzProjectId};
            catalog.ConfigColumns.Add(file);
        }

        return Build(catalog,async(assembly,model)=>
        {
            var source=model.Tables.Single(table=>table.Source.Id=="2");var page=source.Pages.Single(page=>page.Source.Id=="201");
            var path=Assert.Single(CrossTableWriteCompilation.ForService(model,source,page));
            Assert.All(path.Levels.Where(level=>level.Read.Target.Source.Id=="2"),level=>Assert.Equal("202",level.Read.Page.Source.Id));
            if(globalId is not null)Assert.Equal(globalId,Assert.Single(path.Levels,level=>level.Read.Target.IsGlobal).Read.Target.Source.Id);
            if(redundant==0)
            {
                var service=assembly.GetType(Namespace+".Generated.Services."+Entity+"Service",true)!;
                Assert.NotNull(service.GetMethod("Import201Async"));
                Assert.NotNull(service.GetField("LogicalParentPlan201",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
                Assert.NotNull(service.GetField("ExportReadPlan201",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
                if(leafKey)Assert.NotNull(service.GetField("ImportMatchPlan201",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
                if(exact is not null)AssertExactFilters(assembly,exact,exactField!,"11");
                if(file is not null)
                {
                    var registry=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
                    var method=registry.GetType().GetMethod("DerivedExactPlan",BindingFlags.Instance|BindingFlags.NonPublic)!;
                    Assert.NotNull(method.Invoke(registry,[catalog,sourcePage,file]));
                }
                return;
            }

            var guard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
            var actor=exact?.Actor??new RuntimeActor(901,"来源父路径",false,"9007199254740993","5");
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,Entity,sourceCondition:true,actor:actor,authorization:exact,guard:guard);
            var physicalParents=Metarill.Data.Queries.RedundantSharedParents.Compile(catalog,"2","201");
            var parentLevels=Assert.Single(physicalParents).Value.Levels;
            Assert.Equal(path.Levels.Take(depth+1).Select(level=>level.Read.Page.Source.Id),
                parentLevels.Select(level=>level.PageId));
            Seed(11,"甲");
            Seed(12,"乙");
            var first=Base(103,"同名");var other=Base(104,"同名");
            foreach(var level in path.Levels){first[level.Id.Property]=11L;other[level.Id.Property]=12L;}
            if(exact is not null)
            {
                first["ScopeKey"]="11";other["ScopeKey"]="11";
                runtime.Add(Entity,new Dictionary<string,object?>(first){["Id"]=105L,["ScopeKey"]="外部范围"});
            }
            runtime.Add(Entity,first);runtime.Add(Entity,other);
            var fullPath=string.Join("/",Names("甲"));
            var exported=await runtime.Export(new PageRequest{ParentId="11"});
            Assert.Equal(fullPath,Assert.Single(exported.Rows)[exported.Headers.ToList().IndexOf("级联")]);
            Assert.Equal(0,runtime.ExportLockCount);

            if(depth<2)
            {
                var conflict=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([
                    new(){{"名称","跨父"},{"级联",string.Join("/",Names("乙"))}}],"11"));
                Assert.Equal(PageImportError.Relation,conflict.Code);
                Assert.Null(guard.Validation);
            }
            var overwrite=importMode=="OverWriteByFirstColumn";
            var row=new Dictionary<string,object?>{{"名称",overwrite?"同名":"追加"}};
            if(depth<2)row.Add("级联",fullPath);
            var stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([row],"11"));
            Assert.Same(guard.Stop,stopped);
            Assert.Equal(overwrite?RecordMutationOperation.Update:RecordMutationOperation.Create,guard.Validation!.Operation);
            if(overwrite)Assert.Equal(103L,guard.Validation.RecordId);
            if(exact is not null)Assert.Equal(new[]{"export","import"},exact.Operations.Distinct().ToArray());
            if(ordinary)await VerifyOrdinaryReads();
            Assert.Empty(runtime.Transport.Commands);

            // 业务行仍存在时，普通页读取同样受实际候选页的父节点状态约束。
            async Task VerifyOrdinaryReads()
            {
                Seed(13,"丙",inactiveParent:true);
                var inactiveParentRow=Base(105,"停用父级下的原记录");
                foreach(var level in path.Levels)inactiveParentRow[level.Id.Property]=13L;
                runtime.Add(Entity,inactiveParentRow);
                var service=runtime.GeneratedService;
                var serviceType=service.GetType();
                var detail=serviceType.GetMethod("Detail201Async")!;
                var token=CancellationToken.None;
                var snapshots=runtime.Snapshots;
                var locks=runtime.Reads.Count(read=>read.StartsWith("lock:",StringComparison.Ordinal));
                var visible=(Task)detail.Invoke(service,[103L,"11",actor,token])!;
                await visible;
                Assert.NotNull(visible.GetType().GetProperty("Result")!.GetValue(visible));

                var inactiveParent=new PageRequest{ParentId="13"};
                var list=serviceType.GetMethod("Page201Async")!;
                var pageResultType=list.ReturnType.GenericTypeArguments.Single();
                var empty=Activator.CreateInstance(pageResultType,Array.CreateInstance(pageResultType.GenericTypeArguments.Single(),0),0L,0L,1,20)!;
                var reads=new[]
                {
                    (detail,new object?[]{105L,"13",actor,token}),
                    (list,new object?[]{inactiveParent,actor,token}),
                    (serviceType.GetMethod("Count201Async")!,new object?[]{inactiveParent,actor,token}),
                    (serviceType.GetMethod("Statistics201Async",BindingFlags.Instance|BindingFlags.NonPublic)!,
                        new object?[]{inactiveParent,actor,empty,token})
                };
                foreach(var (method,arguments) in reads)
                {
                    var rejection=await Assert.ThrowsAsync<InvalidOperationException>(()=>(Task)method.Invoke(service,arguments)!);
                    Assert.Contains("不在当前可读范围",rejection.Message);
                }
                Assert.Equal(snapshots+reads.Length+1,runtime.Snapshots);
                Assert.Equal(locks,runtime.Reads.Count(read=>read.StartsWith("lock:",StringComparison.Ordinal)));
            }

            string[] Names(string label)=>path.Levels.Select((level,index)=>
                level.Read.Target.Source.Id=="2"&&roles.Length==1?"源"+label:new[]{"国","区","城"}[index]+label).ToArray();
            void Seed(long id,string label,bool inactiveParent=false)
            {
                var fields=Base(id,"源"+label);var names=Names(label);
                foreach(var (level,index) in path.Levels.Select((level,index)=>(level,index)))
                {
                    var target=level.Read.Target.Source.Id=="2"?fields:new Dictionary<string,object?>
                        {{"Id",id},{"Name",names[index]},{"YzProjectId",level.Read.Target.IsGlobal?800L:9007199254740993L},{"Status",1}};
                    target[level.Read.Name.Property]=names[index];
                    if(inactiveParent&&index==depth)target["Status"]=0;
                    if(level.Read.Parent is{} parent)target[parent.Property]=id;
                    if(level.Read.Target.Source.Id!="2")runtime.Add(level.Read.Target.Name,target);
                }
                runtime.Add(Entity,fields);
            }
        });
    }

    /// <summary>两条分支共用同表祖先或在单个末级使用同表。覆盖到候选行自身时验证实际来源覆盖。</summary>
    [Theory]
    [InlineData(1,true,false,false,"list","OnlyNew")]
    [InlineData(1,false,true,true,"edit","OverWriteByFirstColumn")]
    [InlineData(1,true,true,true,"list","OverWriteByFirstColumn")]
    [InlineData(0,true,false,false,"edit","OnlyNew")]
    [InlineData(0,true,true,true,"list","OverWriteByFirstColumn")]
    [InlineData(0,true,true,false,"edit","OverWriteByFirstColumn",true)]
    [InlineData(1,true,false,false,"list","OnlyNew",false,"8")]
    [InlineData(1,true,true,true,"edit","OverWriteByFirstColumn",false,"4")]
    [InlineData(0,true,true,true,"list","OverWriteByFirstColumn",false,"4")]
    [InlineData(0,true,false,true,"edit","OnlyNew",false,"4",true)]
    [InlineData(1,false,true,true,"edit","OverWriteByFirstColumn",false,null,false,"scope_key")]
    [InlineData(0,true,true,true,"list","OverWriteByFirstColumn",false,"4",false,"country_id")]
    [InlineData(0,true,true,false,"edit","OnlyNew",true,null,false,"country_name")]
    [InlineData(0,true,true,false,"edit","OverWriteByFirstColumn",true,null,false,null,true)]
    [InlineData(0,true,true,true,"list","OnlyNew",true,null,false,null,true)]
    public Task Shared_source_role_excel_uses_coordinated_paths(int redundant,bool sourceRoot,bool sourceLeaf,bool scoped,string exportMode,string importMode,bool derived=false,string? globalId=null,bool sparseGlobal=false,string? exactField=null,bool textKey=false)
    {
        var catalog=SharedCrossTableGenerationTests.Catalog(Prefix,"string","int64");
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        if(globalId is not null)MarkGlobal(catalog,globalId,sparseGlobal);
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
        if(sourceRoot)catalog.ConfigColumns.Single(column=>column.Id=="45").LinkConfigTableId="2";
        if(sourceLeaf)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="901",ConfigTableId="2",ColumnName="target_area_id",LogicalType="int64",LinkConfigTableId=globalId=="4"&&redundant==0?"":"4",YzProjectId=catalog.YzProjectId},
                new(){Id="902",ConfigTableId="2",ColumnName="branch_label",Name="分支名称",LogicalType="string",YzProjectId=catalog.YzProjectId}]);
            foreach(var id in new[]{"901","902"})
                catalog.ConfigPageColumns.Add(new(){Id="201"+id,ConfigPageId="201",ConfigColumnId=id,YzProjectId=catalog.YzProjectId});
        }
        foreach(var column in catalog.ConfigColumns.Where(column=>column.Id is "25" or "80"))
        {
            var definition=JsonNode.Parse(column.ControlDetail)!;
            if(sourceRoot)definition["levels"]![0]!["table"]=Prefix+"_source";
            if(sourceLeaf&&column.Id=="25")
            {
                definition["levels"]![2]!["table"]=Prefix+"_source";
                definition["levels"]![2]!["parentField"]="target_area_id";
                definition["levels"]![2]!["nameField"]="branch_label";
                column.LinkConfigTableId="2";
            }
            column.ControlDetail=definition.ToJsonString();
        }
        if(textKey)
        {
            var source=catalog.ConfigTables.Single(table=>table.Id=="2");
            var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId==source.Id&&column.ColumnName=="yz_project_id");
            catalog.ConfigColumns.Add(new(){Id="role_key",ConfigTableId=source.Id,ColumnName="business_key",
                LogicalType="string",ColumnLength="50",IsDbNotNull=1,YzProjectId=catalog.YzProjectId});
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id="role_index",configTableId=source.Id,isUnique=1}));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="role_index_project",configIndexId="role_index",configColumnId=project.Id,sortNo=1}));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="role_index_key",configIndexId="role_index",configColumnId="role_key",sortNo=2}));
            catalog.ConfigColumns.Single(column=>column.Id=="45").LogicalType="string";
            foreach(var column in catalog.ConfigColumns.Where(column=>column.Id is "25" or "80"))
            {
                var definition=JsonNode.Parse(column.ControlDetail)!;
                definition["levels"]![0]!["idField"]="business_key";
                if(column.Id=="25")definition["levels"]![2]!["idField"]="business_key";
                column.ControlDetail=definition.ToJsonString();
            }
        }
        if(derived)
        {
            // 非冗余同表名称来自独立物理外键，保存后才取得实际名称。
            var label=catalog.ConfigColumns.Single(column=>column.Id=="902");
            label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.name");
            catalog.ConfigTables.Add(new(){Id="91",TableName=Prefix+"_company",IsRongyu=1,YzProjectId=catalog.YzProjectId});
            catalog.ConfigColumns.AddRange([
                new(){Id="911",ConfigTableId="91",ColumnName="id",LogicalType="int64",IsDbNotNull=1,YzProjectId=catalog.YzProjectId},
                new(){Id="912",ConfigTableId="91",ColumnName="name",LogicalType="string",YzProjectId=catalog.YzProjectId},
                new(){Id="913",ConfigTableId="91",ColumnName="yz_project_id",LogicalType="int64",YzProjectId=catalog.YzProjectId},
                new(){Id="903",ConfigTableId="2",ColumnName="company_id",LogicalType="int64",LinkConfigTableId="91",YzProjectId=catalog.YzProjectId}]);
        }
        if(scoped||exactField is not null)
        {
            // 同表候选使用固定候选页，避免以来源页的精确范围作为候选页。
            var candidate=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(sourcePage))!;
            candidate.Id="202";catalog.ConfigPages.Add(candidate);
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201"&&field.ConfigColumnId is not ("25" or "80")).ToArray())
            {
                var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                copy.Id+="candidate";copy.ConfigPageId=candidate.Id;catalog.ConfigPageColumns.Add(copy);
            }
            if(scoped)sourcePage.WhereSql+=" AND area_id=@parent_id";
        }
        var overwrite=importMode=="OverWriteByFirstColumn";
        var leafKey=redundant==0&&overwrite;
        Enable(catalog,exportMode,importMode,leafKey);
        catalog.ConfigColumns.Single(column=>column.Id=="80").Name="备用";
        var peer=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="80");
        peer.IsShow=1;peer.IsEdit=1;peer.Extra["isDetailShow"]=JsonSerializer.SerializeToElement(1);
        var exact=ConfigureExact(catalog,sourcePage,exactField);

        return Build(catalog,async(assembly,model)=>
        {
            var table=model.Tables.Single(table=>table.Source.Id=="2");var page=table.Pages.Single(page=>page.Source.Id=="201");
            var group=Assert.Single(SharedCrossTableCompilation.ForPage(model,table,page).Groups);
            Assert.Equal(2,group.Plans.Count);
            if(textKey)
            {
                Assert.All(group.Plans, plan=>Assert.True(plan.Read.Levels[0].TextKey));
                Assert.True(group.Plans.Single(plan=>plan.Read.Source.Source.Id=="25").Read.Levels[2].TextKey);
            }
            if(globalId is not null)
                Assert.All(group.Plans.SelectMany(plan=>plan.Levels).Where(level=>level.Read.Target.Source.Id==globalId),
                    level=>Assert.True(level.Read.Target.IsGlobal));
            if(derived)Assert.Contains(group.Plans.SelectMany(plan=>plan.Levels),level=>level.Read.DerivedName&&level.Read.Target.Source.Id=="2");
            if(redundant==0)
            {
                var service=assembly.GetType(Namespace+".Generated.Services."+Entity+"Service",true)!;
                Assert.NotNull(service.GetMethod("Import201Async"));
                Assert.NotNull(service.GetField("ExportReadPlan201",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
                if(scoped)Assert.NotNull(service.GetField("LogicalParentPlan201",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
                if(leafKey)Assert.NotNull(service.GetField("ImportMatchPlan201",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
                if(exact is not null)AssertExactFilters(assembly,exact,exactField!,scoped?"11":null);
                return;
            }
            var guard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,Entity,actor:exact?.Actor,authorization:exact,guard:guard);
            var primary=group.Plans.Single(plan=>plan.Read.Source.Source.Id=="25");
            var warehouse=group.Plans.Single(plan=>plan.Read.Source.Source.Id=="80");
            var row=new Dictionary<string,object?>{{"Id",11L},{"Name","来源甲"},{"YzProjectId",9007199254740993L}};
            if(sourceLeaf){row["TargetAreaId"]=11L;row["BranchLabel"]="城甲";}
            foreach(var level in group.Plans.SelectMany(plan=>plan.Levels))row[level.Id.Property]=11L;
            if(exact is not null)
            {
                row["ScopeKey"]="11";
                runtime.Add(Entity,new Dictionary<string,object?>(row){["Id"]=105L,["ScopeKey"]="外部范围",["BranchLabel"]=null});
            }
            runtime.Add(Entity,row);
            Seed(primary,"国甲","区甲","城甲");Seed(warehouse,"国甲","区甲","仓甲");
            var rootName=sourceRoot?"来源甲":"国甲";var first=rootName+"/区甲/城甲";var second=rootName+"/区甲/仓甲";
            var parentId=scoped?"11":null;
            var exported=await runtime.Export(new PageRequest{ParentId=parentId});
            var cells=Assert.Single(exported.Rows);
            Assert.Equal(first,cells[exported.Headers.ToList().IndexOf("级联")]);
            Assert.Equal(second,cells[exported.Headers.ToList().IndexOf("备用")]);
            var stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([
                new(){{"名称",overwrite?"来源甲":"新记录"},{"级联",first},{"备用",second}}],parentId));
            Assert.Same(guard.Stop,stopped);
            Assert.Equal(overwrite?RecordMutationOperation.Update:RecordMutationOperation.Create,guard.Validation!.Operation);
            if(overwrite)Assert.Equal(11L,guard.Validation.RecordId);
            if(exact is not null)Assert.Equal(new[]{"export","import"},exact.Operations.Distinct().ToArray());
            Assert.Empty(runtime.Transport.Commands);

            void Seed(CrossTableWriteModel plan,params string[] names)
            {
                var targets=plan.Levels.Select((level,index)=>(level,index))
                    .Where(item=>item.level.Read.Target.Source.Id!="2"&&(plan==primary||item.index==2));
                foreach(var (level,index) in targets)
                {
                    var target=new Dictionary<string,object?>{{"Id",11L},{"Name",names[index]},{"YzProjectId",level.Read.Target.IsGlobal?800L:9007199254740993L},{"Status",1}};
                    if(level.Read.Parent is{} parent)target[parent.Property]=11L;
                    runtime.Add(level.Read.Target.Name,target);
                }
            }
        });
    }

    /// <summary>范围值只来自测试授权器。范围页与同表候选页不会借用彼此的动作权限。</summary>
    private static ExcelScope? ConfigureExact(MetadataCatalog catalog,PageMetadata page,string? field)
    {
        if(field is null)return null;
        if(field=="scope_key")catalog.ConfigColumns.Add(new(){Id="905",ConfigTableId="2",ColumnName=field,
            LogicalType="string",YzProjectId=catalog.YzProjectId});
        page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(field);
        catalog.YzAdminTypes.Single(admin=>admin.Id==page.YzAdminTypeId).Extra["exactDataManageMatchField"]=
            JsonSerializer.SerializeToElement("realName");
        return new();
    }

    /// <summary>实际生成的非冗余过滤器分别消费导入和导出动作，范围字段保持为内部依赖。</summary>
    private static void AssertExactFilters(Assembly assembly,ExcelScope scope,string field,string? parentId)
    {
        using var runtime=new SharedExcelReadTransport(assembly,Namespace,Entity,actor:scope.Actor,authorization:scope);
        foreach(var operation in new[]{"import","export"})
        {
            var filters=runtime.ReadFilters(new PageRequest{ParentId=parentId},operation);
            Assert.Single(filters,filter=>filter.Field==field&&filter.Comparison==FixedReadComparison.In);
        }
        Assert.Equal(new[]{"import","export"},scope.Operations);
    }

    /// <summary>只允许来源的导入和导出权限，检查生成代码传入的实际动作。</summary>
    private sealed class ExcelScope:IRuntimeAuthorization
    {
        internal RuntimeActor Actor {get;}=new(901,"精确范围",false,"9007199254740993","5");
        internal List<string> Operations {get;}=[];
        public RuntimeActor RequireActor()=>Actor;
        public void RequirePagePermission(string page,string operation)
        {
            Assert.Equal("201",page);Assert.Contains(operation,new[]{"import","export"});Operations.Add(operation);
        }
        public ExactDataManageValues ResolveExactDataManage(string page,string operation,string field)
        {
            RequirePagePermission(page,operation);Assert.Equal("real_name",field);
            return new(true,JsonSerializer.SerializeToElement("11"));
        }
    }

    /// <summary>显式全局候选采用固定状态条件，测试数据使用与来源不同的项目值。</summary>
    private static void MarkGlobal(MetadataCatalog catalog,string tableId,bool sparse=false)
    {
        var target=catalog.ConfigTables.Single(table=>table.Id==tableId);
        target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(sparse)target.IsRongyu=0;
        catalog.ConfigPages.Single(page=>page.ConfigTableId==tableId).WhereSql="status=1";
    }

    /// <summary>使用与生产一致的字段例，测试可按表级顺序选物理文本或逻辑末级为首列。</summary>
    private static void Enable(MetadataCatalog catalog,string exportMode,string importMode,bool leafKey)
    {
        var page=catalog.ConfigPages.Single(page=>page.Id=="201");page.IsImport=1;page.IsExport=1;
        page.Extra["importMethod"]=JsonSerializer.SerializeToElement(importMode);
        page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(exportMode);
        foreach(var (id,name) in new[]{("22","名称"),("25","级联")})
        {
            var column=catalog.ConfigColumns.Single(column=>column.Id==id);column.Name=name;
            if(id==(leafKey?"25":"22"))column.SortNo=-1;
            var field=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId==id);
            field.IsShow=1;field.IsEdit=1;field.Extra["isDetailShow"]=JsonSerializer.SerializeToElement(1);
        }
    }

    /// <summary>按层位展开同一来源表的候选角色。</summary>
    private static int[] SourceRoles(int mask)=>Enumerable.Range(0,3).Where(index=>(mask&(1<<index))!=0).ToArray();

    /// <summary>验证公开 Full 的生成门禁、实际编译以及再次生成时对手写 partial 的保护。</summary>
    private static async Task Build(MetadataCatalog catalog,Func<Assembly,GenerationModel,Task> exercise)
    {
        var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,Namespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-source-role-excel");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var generated=Path.Combine(directory,"generated");
        try
        {
            new CSharpGenerator().Generate(catalog,generated,Namespace);var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var hand=Path.Combine(generated,"Services/"+Entity+"Service.cs");await File.AppendAllTextAsync(hand,"\n// 来源角色Excel手写扩展必须保留。\n");var retained=await File.ReadAllBytesAsync(hand);new CSharpGenerator().Generate(catalog,generated,Namespace);Assert.Equal(retained,await File.ReadAllBytesAsync(hand));
            Assert.Equal(before,JsonSerializer.Serialize(catalog));
            await exercise(assembly,model);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>来源节点与消费行均服从原项目、status、code和金额下限，不绕过复合来源条件。</summary>
    private static Dictionary<string,object?> Base(long id,string name)=>new(){{"Id",id},{"Name",name},{"YzProjectId",9007199254740993L},{"Status",1},{"Code","e"},{"Amount",1m}};
    /// <summary>同表各层的相同整数ID按固定深度分别还原，未选择后段保持null。</summary>
    private static void AssertSlots(Dictionary<string,JsonElement> values,int depth)
    {var columns=new[]{"countryId","areaId","placeId"};for(var index=0;index<3;index++)Assert.Equal(index<=depth?"11":null,values[columns[index]].ValueKind==JsonValueKind.Null?null:values[columns[index]].ToString());}
}
