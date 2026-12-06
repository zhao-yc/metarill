using System.Collections;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FreeSql;
using Metarill.Core.Contracts;
using Metarill.Core.Exports;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Data;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>共享级联的原生成解析／导出实际执行；R0与派生只编译，不用模拟SQL冒充实库。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class CrossTableExcelSharedGenerationTests
{
    private const string Prefix="shared_excel",Namespace="Example.SharedExcel";
    /// <summary>物理R1实际执行路径往返；R1派生与全局物理混合目标另核对完整发布、固定名称计划及原生成编译。</summary>
    [Theory]
    [InlineData("shared-r1")][InlineData("shared-r1", " > ")][InlineData("short-r1")][InlineData("global-r1")][InlineData("global-no-project-r1")]
    [InlineData("shared-r0")][InlineData("short-r0")][InlineData("derived-r1")][InlineData("derived-global-r1")][InlineData("derived-short-r0")]
    [InlineData("shared-r1",null,"edit")][InlineData("derived-global-r1",null,"edit")]
    [InlineData("shared-r1"," > ","edit",true)][InlineData("shared-r0",null,"edit",true)]
    [InlineData("shared-r1",null,"edit",false,true)][InlineData("shared-r0",null,"edit",false,true)]
    [InlineData("shared-r1",null,null,false,false,true)][InlineData("shared-r0",null,null,false,false,true)]
    [InlineData("short-r1",null,null,false,false,true)][InlineData("short-r0",null,null,false,false,true)]
    [InlineData("shared-r1",null,null,false,false,false,true)][InlineData("shared-r0",null,null,false,false,false,true)]
    public async Task Shared_paths_compile_and_physical_R1_roundtrips_original_cells(string profile, string? displayJoiner = null,
        string? exportMode = null,bool explicitAliases = false,bool pagePresentation = false,bool int32Leaf=false,
        bool int32Ancestors=false)
    {
        var definition=Definition(profile);var catalog=Catalog(profile);
        if(int32Leaf)
        {
            var main=catalog.ConfigColumns.Single(column=>column.Id=="25");
            main.LogicalType="int32";
            var leafLevel=definition.Shorter?1:2;
            CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,main,onlyLevel:leafLevel);
            if(definition.Shorter)
            {
                var peer=catalog.ConfigColumns.Single(column=>column.Id=="80");
                CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,peer,onlyLevel:leafLevel);
            }
            catalog.ConfigColumns.Single(column=>column.ColumnName=="business_key").LogicalType="int32";
        }
        if(int32Ancestors)
        {
            foreach(var control in catalog.ConfigColumns.Where(column=>column.Id is "25" or "80").ToArray())
                for(var level=0;level<2;level++)
                    CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,control,onlyLevel:level);
            foreach(var column in catalog.ConfigColumns.Where(column=>column.ColumnName=="business_key"))
                column.LogicalType="int32";
            foreach(var field in new[]{"country_id","area_id"})
            {
                var existing=catalog.ConfigColumns.SingleOrDefault(column=>column.ConfigTableId=="2"&&column.ColumnName==field);
                if(existing is null)
                    catalog.ConfigColumns.Add(new(){Id="narrow_"+field,ConfigTableId="2",ColumnName=field,LogicalType="int32"});
                else
                    existing.LogicalType="int32";
            }
        }
        if(exportMode is not null)
            catalog.ConfigPages.Single(page=>page.Id=="201").Extra["exportMethod"]=JsonSerializer.SerializeToElement(exportMode);
        if (displayJoiner is not null || explicitAliases || pagePresentation)
        {
            var control = catalog.ConfigColumns.Single(column => column.Id == "25");
            var overlay = JsonNode.Parse(control.ControlDetail)!.AsObject();
            if(displayJoiner is not null)overlay["displayJoiner"]=displayJoiner;
            if(explicitAliases)
                foreach(var level in overlay["levels"]!.AsArray().OfType<JsonObject>())
                {
                    var prefix=(level["columnPrefix"]??level["table"])!.GetValue<string>();
                    level["idPropertyName"]=MetadataNames.Camel(prefix+"_id");
                    level["namePropertyName"]=MetadataNames.Camel(prefix+"_name");
                }
            if(pagePresentation)
            {
                var level=overlay["levels"]![0]!.AsObject();
                var key=(level["key"]??level["table"])!.GetValue<string>();
                overlay["labels"]=new JsonObject{[key]="页面国家"};
                level["orderBy"]="name desc";
                level["idField"]="id";
                level["nameField"]="name";
                level["parentField"]=null;
            }
            var field = catalog.ConfigPageColumns.Single(column => column.ConfigPageId == "201" && column.ConfigColumnId == "25");
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay.ToJsonString());
        }
        var before=JsonSerializer.Serialize(catalog);
        var model=GenerationModel.Create(catalog,Namespace);var source=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(source.Pages);
        var compilation=SharedCrossTableCompilation.ForPage(model,source,page);
        Assert.True(compilation.Gaps.Count==0,string.Join("\n",compilation.Gaps.Values));
        var group=Assert.Single(compilation.Groups);Assert.Equal(2,group.Plans.Count);
        if(int32Ancestors)
        {
            Assert.All(group.Plans.SelectMany(plan=>plan.Levels.Take(2)),level=>
            {
                Assert.True(level.Read.Int32Key);
                Assert.Equal("int?",level.Id.Type);
            });
            if(definition.Redundant==0)
            {
                var sparse=SharedCrossTableSparseSelection.Compile(source.Source,"25",
                    catalog.ConfigColumns.Where(column=>column.ConfigTableId=="2"));
                var selected=sparse.PackValidatedPaths(new Dictionary<string,IReadOnlyList<long>>
                    {["25"]=[int.MaxValue,21],["80"]=[int.MaxValue]});
                Assert.Null(selected["country_id"]);
                Assert.Equal(21,Assert.IsType<int>(selected["area_id"]));
                Assert.Equal(new SharedCrossTableStoredNode("area_id",21),Assert.Single(sparse.ReadStored(selected)));
            }
        }
        if(pagePresentation)
        {
            var plan=Assert.Single(group.Plans,item=>item.Read.Source.Source.Id=="25").Read;
            Assert.Equal(new[]{("name",true),("id",false)},plan.Levels[0].Order
                .Select(item=>(item.Column.Source.ColumnName,item.Descending)));
            var sibling=Assert.Single(group.Plans,item=>item.Read.Source.Source.Id!="25").Read;
            Assert.DoesNotContain(sibling.Levels[0].Order,item=>item.Column.Source.ColumnName=="name"&&item.Descending);
        }
        var proof=CrossTableExcelApplicationPreparer.RequireCurrent(catalog,Namespace);
        Assert.Empty(proof.Gaps);
        Assert.Empty(GenerationCapabilityAudit.Collect(GenerationModel.Create(proof.Baseline,Namespace)));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-shared-cross-excel");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");new CSharpGenerator().Generate(catalog,generated,Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            Assert.NotNull(assembly.GetType(Namespace+".Generated.Controllers.SharedExcelSourcePage201Controller"));
            var partial=Path.Combine(generated,"Services/SharedExcelSourceService.cs");await File.AppendAllTextAsync(partial,"\n// 共享Excel保留的手写扩展。\n");var bytes=await File.ReadAllBytesAsync(partial);
            new CSharpGenerator().Generate(catalog,generated,Namespace);Assert.Equal(bytes,await File.ReadAllBytesAsync(partial));Assert.Equal(before,JsonSerializer.Serialize(catalog));
            new FrontendPackager().Validate(catalog);
            if(explicitAliases||pagePresentation)
            {
                var destination=Path.Combine(directory,"application");
                var package=new ApplicationPackager().Create(catalog,destination,Namespace,NonRedundantApplicationFixture.Root());
                Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
                Assert.True(package.FrontendIncluded);
                if(pagePresentation)
                {
                    var detail=await File.ReadAllTextAsync(Path.Combine(destination,"frontend/pages/yzp/shared_excel_source-detail-201.vue"));
                    var control=Regex.Match(detail,@"<yzp-cascade-tree\b[^>]*request-url='[^']*/cascadeTreeOptions25'[^>]*>");
                    Assert.True(control.Success,"完整包未生成原级联控件。");
                    var definitionText=Regex.Match(control.Value,@":definition='([^']+)'");
                    Assert.True(definitionText.Success,"原级联控件缺少定义。");
                    using var pageDefinition=JsonDocument.Parse(System.Net.WebUtility.HtmlDecode(definitionText.Groups[1].Value));
                    Assert.Equal("页面国家",Assert.Single(pageDefinition.RootElement.GetProperty("labels").EnumerateObject()).Value.GetString());
                    var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/SharedExcelSourceService.g.cs"));
                    Assert.Contains(".OrderByDescending(row=>row.Name).OrderBy(row=>row.Id)",service);
                }
            }
            if (definition.Redundant == 1 && definition.Derived)
            {
                var service = assembly.GetType(Namespace + ".Generated.Services.SharedExcelSourceService", true)!;
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
                Assert.NotNull(service.GetMethod("Import201Async"));
                Assert.NotNull(service.GetMethod("Export201Async"));
                var namePlan = Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    service.GetField("CrossTargetPlan201_25_0", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                Assert.Equal("string", namePlan.OutputTypes["name"]);
                Assert.Contains("共享级联", catalog.ConfigMenus.First(menu => menu.ConfigPageId == "201").Name);
            }
            if(definition.Redundant==1&&!definition.Derived)
                await Exercise(assembly,catalog,definition.Shorter,definition.Global,definition.NoProject,displayJoiner ?? "/",int32Leaf,int32Ancestors);
            if(int32Leaf)
            {
                var entity=assembly.GetType(Namespace+".Generated.Entities.SharedExcelSource",true)!;
                Assert.Equal(typeof(int?),entity.GetProperty(definition.Shorter?"AreaId":"PlaceId")!.PropertyType);
                var leaf=Assert.Single(group.Plans,plan=>plan.Read.Source.Source.Id=="25").Read.Levels[^1];
                Assert.True(leaf.Int32Key);
                Assert.Equal("business_key",leaf.KeyColumn);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>文本根和末级与整数层混用，原 Excel 入口保留共享父范围。</summary>
    [Theory]
    [InlineData(null,false,false)][InlineData("country_id",false,false)][InlineData("place_id",true,false)]
    [InlineData(null,false,true)][InlineData("country_id",false,true)][InlineData("place_id",true,true)]
    [InlineData("country_id",false,false,true)][InlineData("place_id",false,false,true)]
    [InlineData("country_id",true,false,true)][InlineData("place_id",true,true,true)]
    [InlineData("country_id",true,false,true,true)][InlineData("place_id",true,true,true,true)]
    [InlineData(null,false,false,false,false,true)]
    [InlineData("country_id",false,false,false,false,true)]
    [InlineData("place_id",false,false,false,false,true)]
    [InlineData(null,true,false,false,false,true)]
    [InlineData("country_id",true,false,false,false,true)]
    [InlineData("place_id",true,false,false,false,true)]
    [InlineData(null,true,false,false,true,true)]
    [InlineData("country_id",true,false,false,true,true)]
    [InlineData("place_id",true,false,false,true,true)]
    [InlineData("country_id",true,false,false,true,true,true)]
    [InlineData("country_id",true,false,true,false,true)]
    [InlineData("place_id",true,false,true,true,true)]
    public async Task Shared_text_keys_drive_original_write_and_workbook(
        string? fixedParent,bool global,bool sparse,bool derived=false,bool account=false,bool globalSource=false,
        bool sparseAccountTarget=false)
    {
        var catalog=Catalog(derived?"derived-r1":global?"global-r1":"shared-r1");
        if(globalSource)
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(sparse)catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;
        var main=catalog.ConfigColumns.Single(column=>column.Id=="25");
        CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,main,primaryLevel:1);
        var warehouse=catalog.ConfigColumns.Single(column=>column.Id=="80");
        var warehouseDetail=JsonNode.Parse(warehouse.ControlDetail)!;
        warehouseDetail["levels"]![0]!["idField"]="business_key";
        warehouse.ControlDetail=warehouseDetail.ToJsonString();
        foreach(var column in catalog.ConfigColumns.Where(column=>column.ColumnName=="business_key"||column.Id=="45"))
        {
            column.LogicalType="string";
            column.ColumnLength="50";
        }
        if(global&&derived)
        {
            GlobalSharedCrossGenerationTests.ApplyGlobals(catalog,mask:1,noProject:false);
            catalog.ConfigTables.Single(table=>table.Id=="6").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page=>page.Id=="601").WhereSql="";
            // 目标页原始父文本由级联层声明关联，普通单选仍沿用自己的主键协议。
            catalog.ConfigColumns.Single(column=>column.Id=="45").LinkConfigTableId="";
        }
        if(global)
            catalog.ConfigIndexColumns.RemoveAll(column=>
                column.GetProperty("configIndexId").GetString()=="business_index_3"&&
                column.GetProperty("configColumnId").GetString()=="33"||
                !derived&&column.GetProperty("configIndexId").GetString()=="business_index_5"&&
                column.GetProperty("configColumnId").GetString()=="53");
        var page=catalog.ConfigPages.Single(page=>page.Id=="201");
        page.IsNew=page.IsSave=1;
        page.Extra.Remove("type");
        if(account)
        {
            if(sparseAccountTarget)catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=0;
            catalog.ConfigColumns.Add(new(){Id="country_owner",ConfigTableId="3",ColumnName="dealer_id",LogicalType="string"});
            catalog.ConfigPages.Single(item=>item.Id=="301").WhereSql+=" AND dealer_id=@current_dealer_id";
            if(!sparse)
            {
                catalog.ConfigColumns.Add(new(){Id="source_owner",ConfigTableId="2",ColumnName="record_dealer_id",LogicalType="int64"});
                page.WhereSql+=" AND record_dealer_id=@current_dealer_id";
            }
        }
        page.Extra["importMethod"]=JsonSerializer.SerializeToElement(fixedParent=="country_id"?"OverWriteByFirstColumn":"OnlyNew");
        page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(fixedParent=="place_id"?"edit":"list");
        if(fixedParent is not null)page.WhereSql+=$" AND {fixedParent}=@parent_id";
        var model=GenerationModel.Create(catalog,Namespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        var group=Assert.Single(SharedCrossTableCompilation.ForPage(model,source,Assert.Single(source.Pages)).Groups);
        Assert.All(group.Coordinator.Branches,branch=>Assert.True(branch.Levels[0].TextKey));
        if(globalSource)
        {
            Assert.True(source.HasScopedGlobalCache);
            var bindings=RelationPropagationCompilation.Bindings(model).Concat(RelationPropagationCompilation.DerivedBindings(model))
                .Where(binding=>binding.Source.Source.Id=="2").ToArray();
            var country=Assert.Single(bindings,binding=>binding.Cache.Source.ColumnName=="country_name");
            Assert.Equal("business_key",country.TargetKey);
            Assert.Equal(account?"301":null,country.CrossTableAccountPageId);
            Assert.Contains(bindings,binding=>binding.Cache.Source.ColumnName=="place_name");
            Assert.Contains(bindings,binding=>binding.Cache.Source.ColumnName=="warehouse_name");
        }
        if(!sparse)
        {
            var bindings=derived||account?RelationPropagationCompilation.DerivedBindings(model):RelationPropagationCompilation.Bindings(model);
            Assert.Contains(bindings,binding=>binding.TargetKey=="business_key");
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-shared-cross-text");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if(globalSource&&global)
            {
                // 使用生成包冻结的目录验证重启后的传播和回填，不能依赖设计态默认值。
                foreach(var name in new[]{"GeneratedRelationMutation","GeneratedRelationMaintenance"})
                    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                        assembly.GetType(Namespace+".Generated."+name,true)!.TypeHandle);
            }
            if(derived)
            {
                var generated=assembly.GetType(Namespace+".Generated.Services.SharedExcelSourceService",true)!;
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(generated.TypeHandle);
                if(!sparse)
                {
                    var maintenance=assembly.GetType(Namespace+".Generated.GeneratedRelationMaintenance",true)!;
                    System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(maintenance.TypeHandle);
                    if(globalSource&&global)
                    {
                        var published=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                            maintenance.GetProperty("Catalog",BindingFlags.Static|BindingFlags.Public)!.GetValue(null));
                        Assert.Contains(Prefix+"_company",published.MixedTargets);
                        Assert.Contains("country_name",published.MixedSourceColumns[Prefix+"_source"]);
                        await VerifyGlobalDerivedRootCandidate(assembly,generated,catalog,account);
                    }
                }
                Assert.NotNull(generated.GetMethod("Import201Async"));
                Assert.NotNull(generated.GetMethod("Export201Async"));
                if(account)
                {
                    var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated","Services","SharedExcelSourceService.g.cs"));
                    Assert.Contains("CrossCondition201_25_0.BindAccount(actor)",code);
                    Assert.Contains("CrossCondition201_80_0.BindAccount(actor)",code);
                }
                return;
            }
            if(sparseAccountTarget)
            {
                var service=assembly.GetType(Namespace+".Generated.Services.SharedExcelSourceService",true)!;
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
                Assert.NotNull(service.GetMethod("Import201Async"));
                Assert.NotNull(service.GetMethod("Export201Async"));
                return;
            }
            var guard=new StopBeforeExcelWrite();
            var actor=account?new RuntimeActor(901,"共享账号级联",false,catalog.YzProjectId,"5"){DealerId=63}:null;
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource",actor:actor,guard:guard,mysqlDialect:true);
            if(account)
            {
                // 候选只开放当前经销商，维护和改名传播随后从已存的业务归属重算。
                Seed("Country",14,"国甲",key:"000001",dealerId:64);
                var wrongOwner=new Dictionary<string,object?>{{"Id",99L},{"Name","同名"},{"YzProjectId",catalog.YzProjectId},
                    {"CountryId","001"},{"CountryName","国甲"},{"AreaId","21"},{"AreaName","区甲"},
                    {"PlaceId","City-A"},{"PlaceName","城甲"},{"WarehouseId","41"},{"WarehouseName","仓甲"},{"RecordDealerId",64L}};
                runtime.Add("SharedExcelSource",wrongOwner);
            }
            Seed("Country",11,"国甲",key:"001");
            Seed("Country",12,"国乙",key:"1");
            if(globalSource&&global)Seed("Country",13,"国甲",key:"0001",status:0);
            Seed("Area",21,"区甲","SharedExcelCountryId","001");
            Seed("Area",22,"区乙","SharedExcelCountryId","1");
            Seed("Place",31,"城甲","SharedExcelAreaId",21,key:"City-A");
            Seed("Place",32,"城乙","SharedExcelAreaId",22,key:"City-B");
            Seed("Warehouse",41,"仓甲","SharedExcelAreaId",21);
            Seed("Warehouse",42,"仓乙","SharedExcelAreaId",22);
            if(!sparse)AddSource(new Dictionary<string,object?>{{"Id",101L},{"Name","同名"},
                {"YzProjectId",catalog.YzProjectId},{"CountryId","001"},{"CountryName","国甲"},{"AreaId","21"},
                {"AreaName","区甲"},{"PlaceId","City-A"},{"PlaceName","城甲"},{"WarehouseId","41"},{"WarehouseName","仓甲"}});
            if(!sparse&&fixedParent=="country_id")
                AddSource(new Dictionary<string,object?>{{"Id",102L},{"Name","同名"},
                    {"YzProjectId",catalog.YzProjectId},{"CountryId","1"},{"CountryName","国乙"},{"AreaId","22"},
                    {"AreaName","区乙"},{"PlaceId","City-B"},{"PlaceName","城乙"},{"WarehouseId","42"},{"WarehouseName","仓乙"}});
            if(globalSource)
            {
                // 另一个项目使用相同首列和文本键，原导出和首列匹配仍只能命中当前项目。
                AddSource(new Dictionary<string,object?>{{"Id",100L},{"Name","同名"},
                    {"YzProjectId","7"},{"CountryId","001"},{"CountryName","国甲"},{"AreaId","21"},
                    {"AreaName","区甲"},{"PlaceId","City-A"},{"PlaceName","城甲"},{"WarehouseId","41"},{"WarehouseName","仓甲"}});
            }
            var parentId=fixedParent switch{"country_id"=>"001","place_id"=>"City-A",_=>null};
            var input=new Dictionary<string,object?>{{"名称","同名"},{"仓库路径","国甲/区甲/仓甲"}};
            if(fixedParent!="place_id")input["主路径"]="国甲/区甲/城甲";
            if(sparse&&fixedParent=="country_id")
            {
                // 覆盖定位使用固定的 MySQL 稀疏查询，离线传输验证相同生成代码的单元格解析和父键。
                var parsed=await runtime.Parse(input,parentId);
                Assert.Equal("City-A",parsed["placeId"].GetString());
                Assert.Equal("001",parsed["countryId"].GetString());
                var otherRoot=new Dictionary<string,object?>(input)
                {
                    ["主路径"]="国乙/区乙/城乙",
                    ["仓库路径"]="国乙/区乙/仓乙"
                };
                await Assert.ThrowsAsync<PageImportException>(()=>runtime.Parse(otherRoot,parentId));
                return;
            }
            var importError=await Record.ExceptionAsync(()=>runtime.Import([input],parentId));
            Assert.True(importError is BusinessRuleException,importError?.ToString());
            Assert.Same(guard.Stop,importError);
            Assert.Equal(fixedParent=="country_id"?RecordMutationOperation.Update:RecordMutationOperation.Create,guard.Validation!.Operation);
            if(fixedParent=="country_id")Assert.Equal(101L,guard.Validation.RecordId);
            var invalid=new Dictionary<string,object?>(input){["仓库路径"]="国乙/区乙/仓乙"};
            await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([invalid],parentId));
            if(sparse)return;
            var exported=await runtime.Export(new PageRequest{ParentId=parentId});
            var row=Assert.Single(exported.Rows);
            Assert.Equal("国甲/区甲/城甲",row[exported.Headers.ToList().IndexOf("主路径")]);
            Assert.Equal("国甲/区甲/仓甲",row[exported.Headers.ToList().IndexOf("仓库路径")]);
            Assert.Contains(runtime.Reads,read=>read=="binary:BusinessKey");
            Assert.Empty(runtime.Transport.Commands);

            void AddSource(Dictionary<string,object?> fields)
            {
                if(account)fields["RecordDealerId"]=63L;
                runtime.Add("SharedExcelSource",fields);
            }
            void Seed(string suffix,long id,string name,string? parent=null,object? parentId=null,string? key=null,int status=1,
                long dealerId=63)
            {
                // 双全局模型的字典来自另一项目，候选仍受自己发布的状态条件约束。
                var dictionaryProject=globalSource&&global?"73":catalog.YzProjectId;
                var row=new Dictionary<string,object?>{{"Id",id},{"Name",name},{"Status",status},{"YzProjectId",dictionaryProject}};
                if(parent is not null)row[parent]=parentId;
                if(key is not null)row["BusinessKey"]=key;
                if(account&&suffix=="Country")row["DealerId"]=dealerId;
                runtime.Add("SharedExcel"+suffix,row);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>通过生成服务本级读取执行真实SQL计划，核对文本键、账号参数与末端名称。</summary>
    private static async Task VerifyGlobalDerivedRootCandidate(Assembly assembly,Type generated,MetadataCatalog catalog,bool account)
    {
        const string key="0007-Ab";
        var plan=Assert.IsType<NonRedundantReadPlan>(
            generated.GetField("CrossTargetPlan201_25_0",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
        var transport=new DerivedRuleRecordGenerationTests.Transport(plan.OutputTypes)
        {
            ProjectId=catalog.YzProjectId,
            RowValue=(field,_)=>field switch{"id"=>11L,"name"=>"总公司甲","business_key"=>key,_=>null}
        };
        using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
            ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
        var mapper=Activator.CreateInstance(assembly.GetType(Namespace+".Generated.Mappers.SharedExcelSourceMapper",true)!,session)!;
        var actor=new RuntimeActor(901,"共享派生名称",false,catalog.YzProjectId,"5"){DealerId=63};
        object[] args=[session,mapper,new SnowflakeIdGenerator(951),Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>()];
        if(generated.GetConstructors().Single().GetParameters().Length==6)args=[..args,new CrossListOnly(actor)];
        var service=Activator.CreateInstance(generated,args)!;
        var method=generated.GetMethod("CrossTargetRows201_25_0Async",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var rows=await session.InTransactionAsync(()=>
            (Task<IReadOnlyList<Metarill.Core.Cascades.TextCascadeTreeNode>>)method.Invoke(service,
                [actor,new[]{FixedReadFilter.ForTextTree("business_key",[key])},1,true,CancellationToken.None])!);
        var row=Assert.Single(rows);
        Assert.Equal(key,row.Key);
        Assert.Equal("总公司甲",row.Name);
        var sql=Assert.Single(transport.Commands);
        Assert.Contains("LEFT JOIN `"+Prefix+"_company`",sql.Sql);
        Assert.Contains("`business_key`",sql.Sql);
        Assert.Contains(key,sql.Values);
        Assert.Equal(account,sql.Sql.Contains("`dealer_id`",StringComparison.Ordinal));
        Assert.Equal(account,sql.Values.Contains("63"));
    }

    /// <summary>跨表级联候选与原 Excel 路径共用标量文本，布尔原始单元格也可还原。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false,"country_id")]
    [InlineData(true,"country_id")]
    [InlineData(false,"place_id",true)]
    [InlineData(true,"place_id",true)]
    public async Task Scalar_cross_labels_roundtrip_in_generated_shared_paths(bool temporal,string? parentField=null,bool global=false)
    {
        var catalog=Catalog("shared-r1");
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        var parentId=parentField switch{"country_id"=>"11","place_id"=>"31",_=>null};
        if(global)GlobalSharedCrossGenerationTests.ApplyGlobals(catalog,15,noProject:true);
        if(parentField is not null)
        {
            page.WhereSql+=$" AND {parentField}=@parent_id";
            page.Extra["importMethod"]=JsonSerializer.SerializeToElement(global?"OverWriteByFirstColumn":"OnlyNew");
            page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(global?"edit":"list");
            catalog.ConfigColumns.Single(column=>column.Id=="22").SortNo=-1;
            catalog.ConfigColumns.Add(new(){Id="9610",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="attachments",Name="附件",LogicalType="string",ColumnLength="max",
                ControlKind="FileLibrary",ControlDetail="""{"accessMode":"PROTECTED","maxCount":3}"""});
            catalog.ConfigPageColumns.Add(new(){Id="2019610",ConfigPageId="201",ConfigColumnId="9610",
                YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
        }
        var country=temporal
            ? (Kind:"date",Value:(object)new DateTime(2026,11,18),Text:"2026-11-18")
            : (Kind:"bool",Value:(object)true,Text:"true");
        var area=temporal
            ? (Kind:"datetime",Value:(object)new DateTime(2026,11,18,13,14,15).AddTicks(1234560),Text:"2026-11-18 13:14:15.123456")
            : (Kind:"decimal",Value:(object)1234567890.123456m,Text:"1234567890.123456");
        var place=temporal
            ? (Kind:"time",Value:(object)new TimeSpan(1,3,12,0).Add(TimeSpan.FromTicks(1234560)),Text:"27:12:00.123456")
            : (Kind:"double",Value:(object)0.125d,Text:"0.125");
        foreach(var (id,kind) in new[]{("32",country.Kind),("42",area.Kind),("52",place.Kind)})
            catalog.ConfigColumns.Single(column=>column.Id==id).LogicalType=kind;
        if(parentField is not null)
        {
            var parent=Assert.Single(RedundantSharedParents.Compile(catalog,"2","201")).Value;
            Assert.Equal(parentField,parent.ColumnName);
            Assert.Equal(global?"501":"301",parent.Levels[^1].PageId);
            Assert.Equal("id",parent.Levels[^1].KeyColumn);
            Assert.Equal(global,parent.Levels[^1].ProjectType is null);
            var files=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
            var published=Assert.Single(files.Catalogs);
            var filePage=published.ConfigPages.Single(item=>item.Id==page.Id);
            var scope=typeof(Metarill.Runtime.Files.FileMetadataContext).GetMethod("PageScope",BindingFlags.Instance|BindingFlags.NonPublic)!;
            Assert.NotNull(scope.Invoke(files,[published,filePage]));
        }
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-typed-cross-excel");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            const long project=9007199254740993L;
            var actor=new RuntimeActor(901,"跨表名称",false,catalog.YzProjectId,"5");
            var guard=new StopBeforeExcelWrite();
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource",actor:actor,
                authorization:new CrossListOnly(actor),guard:guard,mysqlDialect:true);
            Seed("Country",11,country.Value);
            Seed("Area",21,area.Value,"SharedExcelCountryId",11);
            Seed("Place",31,place.Value,"SharedExcelAreaId",21);
            Seed("Warehouse",41,"仓库","SharedExcelAreaId",21);
            runtime.Add("SharedExcelSource",new Dictionary<string,object?>{["Id"]=101L,["Name"]="来源",["YzProjectId"]=project,["CountryId"]=11L,["AreaId"]=21L,["PlaceId"]=31L,["WarehouseId"]=41L});
            if(parentField is not null)
                runtime.Add("SharedExcelSource",new Dictionary<string,object?>{["Id"]=102L,["Name"]="来源",
                    ["YzProjectId"]=project,["CountryId"]=12L,["PlaceId"]=32L});

            void Seed(string target,long id,object name,string? parentProperty=null,long parentKey=0)
            {
                var values=new Dictionary<string,object?>{["Id"]=id,["Name"]=name,["Status"]=1};
                if(!global)values["YzProjectId"]=project;
                if(parentProperty is not null)values[parentProperty]=parentKey;
                runtime.Add("SharedExcel"+target,values);
            }

            var option=Assert.Single(await runtime.CrossOptions("25",new CascadeTreeOptionsRequest{LevelKey="place",
                SelectedPath=JsonSerializer.SerializeToElement(new{countryId="11",areaId="21"})}));
            Assert.Equal("31",option.Id);
            Assert.Equal(place.Text,option.Text);
            var excel=await runtime.Export(new PageRequest{ParentId=parentId});
            var row=Assert.Single(excel.Rows);
            var main=row[excel.Headers.ToList().IndexOf("主路径")];
            var second=row[excel.Headers.ToList().IndexOf("仓库路径")];
            Assert.Equal(string.Join("/",country.Text,area.Text,place.Text),main);
            Assert.Equal(string.Join("/",country.Text,area.Text,"仓库"),second);
            if(parentField is not null)
            {
                // 完整导入入口内部读取固定末级，并将名称首列限制于当前父范围。
                var input=new Dictionary<string,object?>{["名称"]="来源",["仓库路径"]=second};
                if(!global)input["主路径"]=main;
                var stop=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([input],parentId));
                Assert.Same(guard.Stop,stop);
                Assert.Equal(global?RecordMutationOperation.Update:RecordMutationOperation.Create,guard.Validation!.Operation);
                Assert.Contains("warehouse_id",guard.Validation.SubmittedFields);
                if(global)Assert.Equal(101L,guard.Validation.RecordId);
                var bad=new Dictionary<string,object?>(input){["仓库路径"]=string.Join("/",country.Text,area.Text,"无此仓库")};
                await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([bad],parentId));
            }
            else
            {
                AssertSlots(await runtime.Parse(new(){["主路径"]=main,["仓库路径"]=second}),"11","21","31","41",false);
                Assert.Equal("31",Text((await runtime.Parse(new(){["主路径"]=place.Text}))["placeId"]));
                if(!temporal)
                    Assert.Equal("11",Text((await runtime.Parse(new(){["主路径"]=true}))["countryId"]));
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>开放的名称须是真实单值，二进制、JSON 和虚拟字段不能用于父范围证明。</summary>
    [Theory]
    [InlineData("binary",0)]
    [InlineData("json",0)]
    [InlineData("decimal",1)]
    public void Parent_proof_stays_closed_for_unpublished_scalar_labels(string kind,int isVirtual)
    {
        var catalog=Catalog("shared-r1");
        catalog.ConfigPages.Single(item=>item.Id=="201").WhereSql+=" AND country_id=@parent_id";
        var display=catalog.ConfigColumns.Single(column=>column.Id=="32");
        display.LogicalType=kind;
        display.IsVirtualColumn=isVirtual;
        Assert.Throws<NotSupportedException>(()=>RedundantSharedParents.Compile(catalog,"2","201"));
    }

    /// <summary>原下拉与级联共用带类型的字典，Excel 名称仍按层解析并保留高位整数或微秒。</summary>
    [Theory]
    [InlineData("shared-r1","int64",true)]
    [InlineData("shared-r1","decimal",false)]
    [InlineData("shared-r0","datetime",false)]
    [InlineData("shared-r0","bool",true)]
    [InlineData("shared-r1","int32",false,true)]
    [InlineData("shared-r0","time",false,true)]
    [InlineData("shared-r1","decimal",false,true,true)]
    [InlineData("shared-r0","datetime",false,true,true)]
    [InlineData("shared-r1","bool",true,true,true)]
    [InlineData("shared-r0","int64",true,false,true)]
    public Task Typed_dictionary_list_shares_the_original_cascade_level(string profile,string kind,bool root,
        bool explicitName=false,bool hideCascade=false)=>
        CheckSharedDictionaryList(profile,kind,root,explicitName,hideCascade,storedName:false);

    /// <summary>原下拉和共享级联取同一已存单值名称，Excel 只写原层位 ID。</summary>
    [Theory]
    [InlineData("shared-r1","string",true,false)]
    [InlineData("shared-r1","decimal",false,true)]
    [InlineData("shared-r0","string",false,false)]
    [InlineData("shared-r0","decimal",true,true)]
    public Task Stored_dictionary_list_shares_the_original_cascade_level(string profile,string kind,bool root,bool hideCascade)=>
        CheckSharedDictionaryList(profile,kind,root,explicitName:true,hideCascade,storedName:true);

    /// <summary>共用字典同时有独立的已存筛选列时，原下拉和级联按同一发布条件取名。</summary>
    [Theory]
    [InlineData("shared-r0","string",true,false)]
    [InlineData("shared-r1","decimal",false,true)]
    public Task Stored_dictionary_list_keeps_the_published_cached_filter(string profile,string kind,bool root,bool hideCascade)=>
        CheckSharedDictionaryList(profile,kind,root,explicitName:true,hideCascade,storedName:true,storedFilter:true);

    /// <summary>表级下拉与页面覆盖重复字典页的已存条件时，候选和 Excel 共用原固定范围。</summary>
    [Theory]
    [InlineData("shared-r0","string",true,false)]
    [InlineData("shared-r1","decimal",false,true)]
    [InlineData("shared-r1","decimal",true,true,false)]
    public Task Stored_dictionary_list_can_repeat_a_published_cached_filter(string profile,string kind,bool root,bool hideCascade,bool storedName=true)=>
        CheckSharedDictionaryList(profile,kind,root,explicitName:true,hideCascade,storedName,storedFilter:true,repeatFilter:true);

    private static async Task CheckSharedDictionaryList(string profile,string kind,bool root,bool explicitName,bool hideCascade,bool storedName,
        bool storedFilter=false,bool repeatFilter=false)
    {
        var catalog=Catalog(profile);
        var target=root?"country":"area";
        var targetTable=root?"3":"4";
        var fieldName=target+"_id";
        var targetName=catalog.ConfigColumns.Single(column=>column.Id==(root?"32":"42"));
        targetName.LogicalType=kind;
        var labelColumn=storedName?"dict_caption":"caption";
        if(explicitName)
        {
            targetName.ColumnName=labelColumn;
            foreach(var cascade in catalog.ConfigColumns.Where(column=>column.ConfigTableId=="2"&&column.ControlKind=="CascadeTree"))
            {
                var definition=JsonNode.Parse(cascade.ControlDetail)!;
                var entry=definition["levels"]!.AsArray().Single(item=>item!["table"]!.GetValue<string>()==Prefix+"_"+target)!;
                entry["nameField"]=labelColumn;
                cascade.ControlDetail=definition.ToJsonString();
            }
        }
        var source=new ColumnMetadata {Id="282",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName=fieldName,
            LogicalType="string",Name="上级下拉",ControlKind="List",LinkConfigTableId=targetTable,
            ControlDetail=JsonSerializer.Serialize(new {tableId=targetTable,table=Prefix+"_"+target,nameField=targetName.ColumnName,
                whereSql=repeatFilter?"dict_active = 1":""})};
        source.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(root?"301":"401");
        if(storedName||storedFilter)
        {
            var project=catalog.YzProjectId;
            catalog.ConfigTables.Add(new(){Id="99",TableName="shared_excel_caption",YzProjectId=project,IsRongyu=0});
            catalog.ConfigColumns.AddRange([
                new(){Id="9901",ConfigTableId="99",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="9902",ConfigTableId="99",YzProjectId=project,ColumnName="caption",LogicalType=kind},
                new(){Id="9903",ConfigTableId="99",YzProjectId=project,ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id="9904",ConfigTableId="99",YzProjectId=project,ColumnName="active",LogicalType="int32"},
                new(){Id="9905",ConfigTableId=targetTable,YzProjectId=project,ColumnName="dict_id",LogicalType="int64",
                    ControlKind="List",LinkConfigTableId="99",ControlDetail=JsonSerializer.Serialize(new
                    {tableId="99",pageId="990",nameField=storedName?"caption":"active"})}
            ]);
            catalog.ConfigPages.Add(new(){Id="990",ConfigTableId="99",YzProjectId=project,YzAdminTypeId="5",
                WhereSql="yz_project_id=@current_yz_project_id AND active=1"});
            catalog.ConfigPageColumns.Add(new(){Id="9909902",ConfigPageId="990",ConfigColumnId=storedName?"9902":"9904",
                YzProjectId=project,IsShow=1});
            if(storedName)
            {
                targetName.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
                targetName.Extra["columnFullName"]=JsonSerializer.SerializeToElement("dict.caption");
            }
            if(storedFilter)
            {
                catalog.ConfigColumns.Add(new(){Id="9906",ConfigTableId=targetTable,YzProjectId=project,
                    ColumnName="dict_active",LogicalType="int32",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                        ["columnFullName"]=JsonSerializer.SerializeToElement("dict.active")}});
                catalog.ConfigPages.Single(page=>page.Id==(root?"301":"401")).WhereSql+=" AND dict_active=1";
            }
        }
        catalog.ConfigColumns.Add(source);
        var listPlacement=new PageColumnMetadata {Id="201282",ConfigPageId="201",ConfigColumnId="282",IsShow=1,IsEdit=1};
        if(repeatFilter&&hideCascade)
            listPlacement.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"whereSql":"(`DICT_ACTIVE`=1) AND status = 1"}""");
        catalog.ConfigPageColumns.Add(listPlacement);
        if(hideCascade)
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="201"&&field.ConfigColumnId is "25" or "80");
        if(hideCascade&&root)
            catalog.ConfigPages.Single(item=>item.Id=="201").Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        object raw=kind switch
        {
            "string"=>"共享字典全称",
            "int64"=>9_007_199_254_740_995L,
            "int32"=>123_456_789,
            "decimal"=>1234567890.123456m,
            "datetime"=>new DateTime(2026,11,29,13,14,15).AddTicks(1234560),
            "bool"=>true,
            "time"=>new TimeSpan(1,3,12,0).Add(TimeSpan.FromTicks(1234560)),
            _=>throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var label=MultiValueLabel.Text(kind,raw);
        var model=GenerationModel.Create(catalog,Namespace);
        if(storedName||storedFilter)
        {
            var targetEntity=catalog.ConfigTables.Single(table=>table.Id==targetTable);
            var publishedPage=catalog.ConfigPages.Single(page=>page.Id==(root?"301":"401"));
            Assert.True(CrossTableStorageColumns.MatchesDictionaryList(catalog,catalog.ConfigTables.Single(table=>table.Id=="2"),
                source,targetEntity,publishedPage,targetName));
            if(storedFilter)
            {
                var publishedWhere=publishedPage.WhereSql;
                publishedPage.WhereSql=publishedWhere.Replace(" AND dict_active=1","",StringComparison.Ordinal);
                Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileStoredSingleRelation(catalog,targetTable,
                    publishedPage.Id,["id",labelColumn],["id",labelColumn,"dict_active"],storedName?[labelColumn,"dict_active"]:["dict_active"]));
                publishedPage.WhereSql=publishedWhere;
            }
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var table=model.Tables.Single(item=>item.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        var plans=CrossTableWriteCompilation.ForService(model,table,page);
        var level=plans.Single(item=>item.Read.Source.Source.Id=="25").Levels.Single(item=>item.Id.Source.Id=="282");
        var list=OriginalUniappListRenderer.Render(model,table,page);
        var detail=OriginalUniappDetailRenderer.Render(model,table,page,[]);
        Assert.Contains($"relationDisplayText(item.{target}Name)",list);
        if(hideCascade)
        {
            var hiddenNames=new[]{root?"area":"country","place","warehouse"};
            var hiddenFields=hiddenNames.SelectMany(name=>new[]{name+"Id",name+"Name",name+"DisplayText"}).ToHashSet(StringComparer.Ordinal);
            Assert.DoesNotContain(page.Readable,field=>hiddenFields.Contains(field.JsonName));
            Assert.DoesNotContain(page.Writable,field=>hiddenFields.Contains(field.JsonName)||field.JsonName==target+"Name");
            var projections=ReadProjectionCompilation.ForPage(model,table,page);
            foreach(var use in new[]{projections.List,projections.Detail,projections.Selection})
            {
                Assert.Empty(use.Gaps);
                Assert.Contains(use.OutputFields,field=>field.JsonName==target+"Name");
                Assert.DoesNotContain(use.OutputFields,field=>hiddenFields.Contains(field.JsonName)||field.JsonName==target+"Caption");
            }
            var detailProperty=target+(profile=="shared-r1"?"Name":"Id");
            Assert.Contains($"readonlyDisplayText(entity.{detailProperty})",detail);
            Assert.DoesNotContain("<yzp-cascade-tree",detail);
            Assert.DoesNotContain($":model-value='entity.{target}Id'",detail);
        }
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-typed-cascade-list");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(Namespace+".Generated.Services.SharedExcelSourceService",true)!;
            Assert.NotNull(service.GetMethod("Options201_282Async"));
            Assert.NotNull(service.GetMethod("OptionsSelected201_282Async"));
            if(!hideCascade&&profile=="shared-r1")
                await VerifyDictionaryListChange(detail,target,root,directory);
            var actor=new RuntimeActor(901,"标量级联下拉",false,catalog.YzProjectId,"5");
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource",actor:actor,
                authorization:new CrossListOnly(actor,allowExport:true),mysqlDialect:true);
            var property=GenerationModel.Pascal(labelColumn);
            var countryRow=new Dictionary<string,object?> {["Id"]=11L,[root&&explicitName?property:"Name"]=root?raw:"国甲",
                ["YzProjectId"]=catalog.YzProjectId,["Status"]=1};
            var areaRow=new Dictionary<string,object?> {["Id"]=21L,[!root&&explicitName?property:"Name"]=root?"区甲":raw,
                ["YzProjectId"]=catalog.YzProjectId,["Status"]=1,["SharedExcelCountryId"]=11L};
            if(storedFilter)(root?countryRow:areaRow)["DictActive"]=1;
            runtime.Add("SharedExcelCountry",countryRow);
            runtime.Add("SharedExcelArea",areaRow);
            if(storedFilter)
                runtime.Add(root?"SharedExcelCountry":"SharedExcelArea",new Dictionary<string,object?>(root?countryRow:areaRow)
                    { ["Id"]=81L,["DictActive"]=0 });
            if(hideCascade)
            {
                var controller=assembly.GetType(Namespace+".Generated.Controllers."+page.Name+"Controller",true)!;
                Assert.Null(controller.GetMethod("CrossOptions25"));
                var vo=assembly.GetType(Namespace+".Generated.VOs."+page.Name+"Vo",true)!;
                Assert.NotNull(vo.GetProperty(GenerationModel.Pascal(target)+"Name"));
                Assert.Null(vo.GetProperty("PlaceId"));
                Assert.Null(vo.GetProperty("PlaceDisplayText"));
                Assert.Null(vo.GetProperty(GenerationModel.Pascal(target)+"Caption"));
            }
            else
            {
                var options=await runtime.CrossOptions("25",new CascadeTreeOptionsRequest {LevelKey=level.Read.Key,
                    SelectedPath=JsonSerializer.SerializeToElement(root?new Dictionary<string,string>():new() {["countryId"]="11"})});
                Assert.Equal(label,Assert.Single(options).Text);
            }
            var imported=await runtime.Parse(new() {["上级下拉"]=label});
            Assert.Equal(root?"11":"21",imported[root?"countryId":"areaId"].GetString());
            Assert.Equal("11",imported["countryId"].GetString());
            Assert.Null(imported["placeId"].GetString());
            await Assert.ThrowsAsync<PageImportException>(()=>runtime.Parse(new() {["上级下拉"]="无效名称"}));
            var dictionaryReads=0;
            if(storedName||storedFilter||hideCascade&&profile=="shared-r1")
            {
                runtime.Transport.QueryRows=(sql,parameters)=>
                {
                    Assert.Contains("FROM `shared_excel_"+target+"`",sql);
                    Assert.Contains(" AS `id`",sql);
                    Assert.Contains(" AS `"+labelColumn+"`",sql);
                    Assert.Contains("`status`",sql);
                    Assert.Contains("`yz_project_id`",sql);
                    if(storedFilter)
                    {
                        Assert.Matches(@"`dict_active`\s*=\s*@",sql);
                        Assert.DoesNotContain(" AS `dict_active`",sql);
                        if(repeatFilter)Assert.Single(Regex.Matches(sql,@"`dict_active`\s*=\s*@").Cast<Match>());
                    }
                    Assert.Contains(parameters.Cast<DbParameter>(),parameter=>parameter.Value?.ToString()==catalog.YzProjectId);
                    Assert.Contains(parameters.Cast<DbParameter>(),parameter=>Equals(root?11L:21L,parameter.Value));
                    dictionaryReads++;
                    var projection=new System.Data.DataTable();
                    projection.Columns.Add("id",typeof(long));
                    projection.Columns.Add(labelColumn,raw.GetType());
                    projection.Rows.Add(root?11L:21L,raw);
                    return projection;
                };
            }
            if(storedName||storedFilter)
            {
                var selected=await runtime.SelectedOptions("282",new RelationOptionsSelectedRequest {SelectedIds=[root?"11":"21"]});
                Assert.Equal((root?11L:21L,label),Assert.Single(selected));
                Assert.Equal(1,dictionaryReads);
            }
            if(hideCascade&&profile=="shared-r1")
            {
                runtime.Add("SharedExcelSource",new Dictionary<string,object?>
                {
                    ["Id"]=101L,["Name"]="现有记录",["YzProjectId"]=catalog.YzProjectId,
                    ["CountryId"]="11",["AreaId"]=root?null:"21"
                });
                dictionaryReads=0;
                var exported=await runtime.Export();
                Assert.Equal(1,dictionaryReads);
                var index=exported.Headers.ToList().IndexOf("上级下拉");
                Assert.True(index>=0);
                var cell=Assert.IsType<string>(Assert.Single(exported.Rows)[index]);
                Assert.Equal(label,cell);
                var restored=await runtime.Parse(new() {["上级下拉"]=cell});
                Assert.Equal(root?"11":"21",restored[root?"countryId":"areaId"].GetString());
            }
            if(profile=="shared-r1")
            {
                var cache=Assert.Single(RelationPropagationCompilation.Bindings(model),binding=>binding.Foreign.Source.Id=="282");
                Assert.Equal(target+"_name",cache.Cache.Source.ColumnName);
                Assert.Equal("string?",cache.Cache.Type);
                Assert.Equal(kind,cache.Value.Source.LogicalType);
                var mutation=assembly.GetType(Namespace+".Generated.GeneratedRelationMutation",true)!;
                Assert.NotNull(mutation.GetField("Plan",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var generated=assembly.GetType(Namespace+".Generated.GeneratedRelationMaintenance",true)!;
                Assert.NotNull(generated.GetProperty("Catalog")!.GetValue(null));
                if(storedName)
                    Assert.Contains(RelationPropagationCompilation.DerivedBindings(model),
                        binding=>binding.Cache.Source.Id==targetName.Id&&binding.Target.Source.Id=="99");
                if(storedName&&(root||storedFilter))
                {
                    var application=Path.Combine(directory,"application");
                    Assert.True(new ApplicationPackager().Create(catalog,application,Namespace,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                    await NonRedundantApplicationFixture.BuildAsync(application,"restore");
                    await NonRedundantApplicationFixture.BuildAsync(application,"build");
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>执行原详情的完整实体回传，隐藏共享分支由服务清理，旧 HTTP 合同不接收越权字段。</summary>
    [Theory]
    [InlineData("shared-r1",false)]
    [InlineData("shared-r0",false)]
    [InlineData("shared-r1",true)]
    [InlineData("shared-r0",true)]
    public async Task Shared_cascade_detail_keeps_hidden_sibling_out_of_the_save(string profile,bool listOnly)
    {
        var catalog=Catalog(profile);
        var sibling=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="80");
        if(listOnly) sibling.IsEdit=0;
        else catalog.ConfigPageColumns.Remove(sibling);
        var model=GenerationModel.Create(catalog,Namespace);
        var table=model.Tables.Single(item=>item.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        Assert.DoesNotContain(page.DetailColumns,column=>column.Source.Id=="80");
        Assert.Equal(listOnly,page.ListColumns.Any(column=>column.Source.Id=="80"));
        Assert.DoesNotContain(page.Writable,column=>column.JsonName=="warehouseId");
        Assert.Single(SharedCrossTableCompilation.ForPage(model,table,page).Groups);

        var detail=OriginalUniappDetailRenderer.Render(model,table,page,[]);
        var handler=Assert.Single(detail.Split('\n'),line=>line.TrimStart().StartsWith("receiveCascadeTree25(value)",StringComparison.Ordinal));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-hidden-shared-detail");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),Namespace);
            await File.WriteAllTextAsync(Path.Combine(directory,"ObserveSharedEdit.cs"),"""
                using System.Collections.Generic;
                using Metarill.Core.Security;
                namespace Example.SharedExcel.Generated.Services;
                public sealed partial class SharedExcelSourceService
                {
                    public static object? Observed { get; private set; }
                    partial void BeforeSave(Entities.SharedExcelSource entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
                    {
                        Observed=entity;
                    }
                }
                """);
            var script=Path.Combine(directory,"hidden-shared-detail.mjs");
            var payload=Path.Combine(directory,"payload.json");
            await File.WriteAllTextAsync(script,$$"""
                import { writeFileSync } from 'node:fs';
                const form = { entity: { id: '101', name: '原记录', countryId: '11', countryName: '国甲',
                    areaId: '21', areaName: '区甲', placeId: '31', placeName: '城甲' } };
                const methods = { {{handler.Trim()}} };
                methods.receiveCascadeTree25.call(form, { countryId: '12', countryName: '国乙',
                    areaId: '', areaName: '', placeId: '', placeName: '' });
                writeFileSync(process.argv[2], JSON.stringify(form.entity), 'utf8');
                """);
            var probe=NonRedundantApplicationFixture.Start("node",directory);
            probe.ArgumentList.Add(script);
            probe.ArgumentList.Add(payload);
            await NonRedundantApplicationFixture.RunAsync(probe);

            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var controller=assembly.GetType(Namespace+".Generated.Controllers."+page.Name+"Controller",true)!;
            var legacy=Assert.IsType<LegacyPageWriteContract>(controller.GetField("LegacyWrite",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
            var submitted=JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(payload));
            var normalized=legacy.Normalize(submitted,LegacyPageWriteOperation.Update,catalog.YzProjectId,null);
            Assert.Equal("12",normalized.GetProperty("countryId").GetString());
            Assert.False(submitted.TryGetProperty("warehouseId",out _));
            Assert.False(submitted.TryGetProperty("warehouseName",out _));
            Assert.False(normalized.TryGetProperty("warehouseId",out _));
            if(!listOnly)
                Assert.Throws<ArgumentException>(()=>legacy.Normalize(JsonSerializer.SerializeToElement(new {id="101",warehouseId="41"}),
                    LegacyPageWriteOperation.Update,catalog.YzProjectId,null));
            else
                Assert.False(legacy.Normalize(JsonSerializer.SerializeToElement(new {id="101",warehouseId="41"}),
                    LegacyPageWriteOperation.Update,catalog.YzProjectId,null).TryGetProperty("warehouseId",out _));

            var actor=new RuntimeActor(901,"共享详情编辑",false,catalog.YzProjectId,"5");
            var guard=new StopBeforeExcelWrite();
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource",actor:actor,guard:guard,
                authorization:new CrossListOnly(actor,allowSharedUpdate:true),mysqlDialect:true);
            Seed("Country",11,"国甲");
            Seed("Country",12,"国乙");
            Seed("Area",21,"区甲","SharedExcelCountryId",11);
            Seed("Place",31,"城甲","SharedExcelAreaId",21);
            Seed("Warehouse",41,"仓库","SharedExcelAreaId",21);
            runtime.Add("SharedExcelSource",new Dictionary<string,object?>
            {
                ["Id"]=101L,["Name"]="原记录",["YzProjectId"]=catalog.YzProjectId,
                ["CountryId"]=profile=="shared-r1"?"11":null,["AreaId"]=profile=="shared-r1"?"21":null,
                ["PlaceId"]="31",["WarehouseId"]="41"
            });
            Assert.Same(guard.Stop,await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Update(normalized.GetRawText())));
            Assert.Contains("warehouse_id",guard.Validation!.SubmittedFields);
            var service=assembly.GetType(Namespace+".Generated.Services.SharedExcelSourceService",true)!;
            var entity=service.GetProperty("Observed")!.GetValue(null)!;
            Assert.Equal("12",entity.GetType().GetProperty("CountryId")!.GetValue(entity));
            Assert.True(entity.GetType().GetProperty("WarehouseId")!.GetValue(entity) is null or "");

            void Seed(string target,long id,string name,string? parent=null,long parentId=0)
            {
                var row=new Dictionary<string,object?> {["Id"]=id,["Name"]=name,["YzProjectId"]=catalog.YzProjectId,["Status"]=1};
                if(parent is not null) row[parent]=parentId;
                runtime.Add("SharedExcel"+target,row);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>执行真实详情生成的下拉 change 方法，验证原组件事件顺序和共享分支清理。</summary>
    private static async Task VerifyDictionaryListChange(string detail,string target,bool root,string directory)
    {
        var field=target+"Id";
        var method=field+"DetailChange";
        Assert.Contains($":model-value='entity.{field}'",detail);
        Assert.DoesNotContain($"v-model='entity.{field}'",detail);
        var handler=Assert.Single(detail.Split('\n'),line=>line.TrimStart().StartsWith(method+"(item)",StringComparison.Ordinal));
        var checks=$$"""
            import assert from 'node:assert/strict';
            const methods = { {{handler.Trim()}} };
            const field = '{{field}}';
            const label = '{{target}}Name';
            const readOnly = field + 'ReadOnly';
            const old = {
                countryId: '9007199254740993', countryName: '原国家',
                areaId: '9007199254740995', areaName: '原地区',
                placeId: '31', placeName: '城市', warehouseId: '41', warehouseName: '仓库',
                note: '独立字段'
            };
            const change = (state, item) => methods['{{method}}'].call(state, item);

            const same = { entity: { ...old } };
            change(same, { id: old[field], name: '最新名称' });
            assert.deepEqual(same.entity, { ...old, [label]: '最新名称' });

            const readonly = { entity: { ...old }, [readOnly]: true };
            change(readonly, { id: '9007199254740997', name: '只读事件' });
            assert.deepEqual(readonly.entity, old);

            const cleared = { placeId: '', placeName: '', warehouseId: '', warehouseName: '' };
            if ({{root.ToString().ToLowerInvariant()}}) Object.assign(cleared, { areaId: '', areaName: '' });
            for (const item of [{ id: '9007199254740997', name: '新名称' }, undefined]) {
                const changed = { entity: { ...old } };
                change(changed, item);
                assert.deepEqual(changed.entity, { ...old, ...cleared, [field]: item?.id ?? '', [label]: item?.name ?? '' });
            }
            """;
        var script=Path.Combine(directory,"dictionary-list-change.mjs");
        await File.WriteAllTextAsync(script,checks);
        var probe=NonRedundantApplicationFixture.Start("node",directory);
        probe.ArgumentList.Add(script);
        await NonRedundantApplicationFixture.RunAsync(probe);
    }

    /// <summary>按测试入口验证来源动作与级联所需的固定字典页权限。</summary>
    private sealed class CrossListOnly(RuntimeActor actor,bool allowExport=false,bool allowSharedUpdate=false):IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string page,string operation)
        {
            if(allowExport&&operation=="export"){Assert.Equal("201",page);return;}
            if(allowSharedUpdate&&operation=="update"){Assert.Equal("201",page);return;}
            Assert.Equal("list",operation);
            if(allowSharedUpdate&&page=="801")return;
            Assert.Contains(page,new[]{"201","301","401","501"});
        }
    }

    /// <summary>实际生成导入按表字段排序锁定匹配，首列留空时不能从另一条共享路径推断覆盖对象。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redundant_cross_overwrite_uses_the_declared_first_cell(bool pathFirst)
    {
        var catalog=Catalog("short-r1");
        catalog.ConfigPages.Single(page=>page.Id=="201").Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        catalog.ConfigColumns.Single(column=>column.Id==(pathFirst?"25":"22")).SortNo=-1;
        var model=GenerationModel.Create(catalog,Namespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-overwrite");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource");
            const long project=9007199254740993;
            runtime.Add("SharedExcelCountry",new Dictionary<string,object?>{{"Id",11L},{"Name","国甲"},{"Status",1},{"YzProjectId",project}});
            runtime.Add("SharedExcelArea",new Dictionary<string,object?>{{"Id",21L},{"Name","区甲"},{"SharedExcelCountryId",11L},{"YzProjectId",project},{"Status",1}});
            runtime.Add("SharedExcelWarehouse",new Dictionary<string,object?>{{"Id",41L},{"Name","仓甲"},{"SharedExcelAreaId",21L},{"YzProjectId",project},{"Status",1}});
            foreach(var id in new[]{101L,102L,103L})
                runtime.Add("SharedExcelSource",new Dictionary<string,object?>{{"Id",id},{"Name","重名"},{"CountryId",11L},{"AreaId",21L},{"YzProjectId",id==103?project+1:project}});
            var header=pathFirst?"主路径":"名称";
            var row=new Dictionary<string,object?>{{"仓库路径","国甲/区甲/仓甲"},{header,pathFirst?"国甲/区甲":"重名"}};
            var ambiguous=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([row]));
            Assert.Equal((PageImportError.AmbiguousPageOverwrite,(int?)1,header),(ambiguous.Code!.Value,ambiguous.RowNumber,ambiguous.ColumnName));
            Assert.Contains(("SharedExcelSource","ToListAsync",2),runtime.ReadCalls);
            Assert.Contains("lock:SharedExcelSource",runtime.Reads);
            foreach(var value in new object?[]{null,"  ",pathFirst?"国甲/":""})
            {
                row[header]=value;
                var missing=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([row]));
                Assert.Equal((PageImportError.MissingOverwriteKey,(int?)1,header),(missing.Code!.Value,missing.RowNumber,missing.ColumnName));
            }
            row.Remove(header);
            var omitted=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([row]));
            Assert.Equal(PageImportError.MissingOverwriteKey,omitted.Code);
            Assert.Equal(5,runtime.Transport.Rollbacks);
            Assert.Equal(0,runtime.Transport.Commits);
            Assert.Empty(runtime.Transport.Commands);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>单链和共享链的 Excel 共用发布的物理父键，整条固定末级仍由页面绑定。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false,true,"list")]
    [InlineData(true,true,"list")]
    public async Task Redundant_parent_cross_excel_uses_the_bound_source_scope(bool independent,bool int32Leaf=false,
        string leafExportMode="edit")
    {
        var catalog=SharedRedundantParentGenerationTests.Catalog(Prefix,"string","int64",false,0,false);
        if(int32Leaf)
        {
            var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
            control.LogicalType="int32";
            CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,control,onlyLevel:2);
            catalog.ConfigColumns.Single(column=>column.ColumnName=="business_key").LogicalType="int32";
        }
        var leafKey=int32Leaf?int.MaxValue.ToString(CultureInfo.InvariantCulture):"31";
        if(independent)
        {
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="80");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="80"||field.ConfigPageId=="205");
            catalog.ConfigPages.RemoveAll(page=>page.Id=="205");
            catalog.ConfigMenus.RemoveAll(menu=>menu.ConfigPageId=="205");
        }
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId=="91"))
        {field.IsShow=0;field.IsEdit=0;}
        foreach(var (id,name) in new[]{("22","名称"),("25","主路径"),("80","仓库路径")})
        {
            if(independent&&id=="80")continue;
            catalog.ConfigColumns.Single(column=>column.Id==id).Name=name;
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId==id))
            {field.IsShow=1;field.IsEdit=1;}
        }
        catalog.ConfigColumns.Single(column=>column.Id=="22").SortNo=-1;
        foreach(var (id,import,export) in new[]{("202","OnlyNew","list"),("203","OverWriteByFirstColumn","list"),("204",independent?"OverWriteByFirstColumn":"OnlyNew",leafExportMode),("206","OnlyNew","list")})
        {
            var page=catalog.ConfigPages.Single(page=>page.Id==id);
            page.IsImport=1;page.IsExport=1;
            page.Extra["importMethod"]=JsonSerializer.SerializeToElement(import);
            page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(export);
        }
        var model=GenerationModel.Create(catalog,Namespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        if(independent)
        {
            var parents=Metarill.Data.Queries.RedundantSharedParents.Compile(catalog,"2","204");
            Assert.Equal(new[]{"country","area","place"},Assert.Single(parents).Value.Levels.Select(level=>level.Prefix));
            var leafPage=catalog.ConfigPages.Single(page=>page.Id=="204");
            var mode=leafPage.Extra["importMethod"];
            leafPage.Extra["importMethod"]=JsonSerializer.SerializeToElement("unknown");
            Assert.Contains(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,Namespace)),
                gap=>gap.Reason==CrossTableExcelRenderer.ImportAcceptancePending);
            leafPage.Extra["importMethod"]=mode;
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-parent-excel");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var sameName=new Dictionary<string,object?>{{"名称","同名"},{"主路径","国甲/区甲/城甲"}};
            if(independent)
            {
                var appendGuard=new StopBeforeExcelWrite();
                using var append=Runtime(assembly,"202",appendGuard);
                var appended=await Assert.ThrowsAsync<BusinessRuleException>(()=>append.Import([
                    new(){{"名称","追加部分路径"},{"主路径","国甲/区甲/"}}
                ],"11"));
                Assert.Same(appendGuard.Stop,appended);
                Assert.Equal(RecordMutationOperation.Create,appendGuard.Validation!.Operation);
                Assert.Contains("place_id",appendGuard.Validation.SubmittedFields);
                var conflict=await Assert.ThrowsAsync<PageImportException>(()=>append.Import([
                    new(){{"名称","另一根路径"},{"主路径","国乙/区乙/城乙"}}
                ],"11"));
                Assert.Equal(PageImportError.Relation,conflict.Code);
                Assert.Equal(2,append.Transport.Rollbacks);
            }

            var overwriteGuard=new StopBeforeExcelWrite();
            using var middle=Runtime(assembly,"203",overwriteGuard);
            var stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>middle.Import([sameName],"21"));
            Assert.Same(overwriteGuard.Stop,stopped);
            Assert.Equal(RecordMutationOperation.Update,overwriteGuard.Validation!.Operation);
            Assert.Equal(101L,overwriteGuard.Validation.RecordId);
            Assert.Contains(("SharedExcelSource","ToListAsync",1),middle.ReadCalls);
            Assert.Equal(1,middle.Transport.Rollbacks);
            var export=await middle.Export(new PageRequest{ParentId="21"});
            Assert.Equal("国甲/区甲/城甲",Assert.Single(export.Rows)[export.Headers.ToList().IndexOf("主路径")]);
            Assert.Equal(1,middle.Snapshots);
            var locks=middle.Reads.Count(read=>read.StartsWith("lock:",StringComparison.Ordinal));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>middle.Export(new PageRequest{ParentId="99"}));
            Assert.Equal(locks,middle.Reads.Count(read=>read.StartsWith("lock:",StringComparison.Ordinal)));

            var leafGuard=new StopBeforeExcelWrite();
            using var leaf=Runtime(assembly,"204",leafGuard);
            if(int32Leaf)
            {
                // 通过真实生成的业务计数验证过滤和越界校验，避免只检查模板片段。
                var actor=new RuntimeActor(901,"共享Excel解析",false,"9007199254740993","5");
                var count=leaf.GeneratedService.GetType().GetMethod("Count204Async")!;
                var scoped=(Task<long>)count.Invoke(leaf.GeneratedService,[new PageRequest{ParentId=leafKey},actor,CancellationToken.None])!;
                Assert.Equal(1L,await scoped);
                Assert.NotNull(await ReadDetail(101));
                Assert.Null(await ReadDetail(102));
                Assert.Null(await ReadDetail(103));
                var before=leaf.Reads.Count;
                var rolledBack=leaf.Transport.Rollbacks;
                await Assert.ThrowsAsync<ArgumentException>(()=>leaf.Export(new PageRequest{ParentId="2147483648"}));
                Assert.Equal(before,leaf.Reads.Count);
                Assert.Equal(rolledBack+1,leaf.Transport.Rollbacks);

                async Task<object?> ReadDetail(long record)
                {
                    var detail=leaf.GeneratedService.GetType().GetMethod("Detail204Async")!;
                    var task=(Task)detail.Invoke(leaf.GeneratedService,[record,leafKey,actor,CancellationToken.None])!;
                    await task;
                    return task.GetType().GetProperty("Result")!.GetValue(task);
                }
            }
            var importRollbacksBefore=leaf.Transport.Rollbacks;
            var fixedField=await Assert.ThrowsAsync<PageImportException>(()=>leaf.Import([sameName],leafKey));
            Assert.Equal(PageImportError.UnknownHeader,fixedField.Code);
            if(independent)
            {
                var row=new Dictionary<string,object?>{{"名称","同名"}};
                stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>leaf.Import([row],leafKey));
                Assert.Same(leafGuard.Stop,stopped);
                Assert.Equal(RecordMutationOperation.Update,leafGuard.Validation!.Operation);
                Assert.Equal(101L,leafGuard.Validation.RecordId);
                Assert.DoesNotContain("place_id",leafGuard.Validation.SubmittedFields);
                row["名称"]=" ";
                var empty=await Assert.ThrowsAsync<PageImportException>(()=>leaf.Import([row],leafKey));
                Assert.Equal((PageImportError.MissingOverwriteKey,(int?)1,"名称"),(empty.Code!.Value,empty.RowNumber,empty.ColumnName));
            }
            else
            {
                var conflict=await Assert.ThrowsAsync<PageImportException>(()=>leaf.Import([
                    new(){{"名称","越界"},{"仓库路径","国乙/区乙/仓乙"}}
                ],leafKey));
                Assert.Equal((PageImportError.Relation,(int?)1,"仓库路径"),(conflict.Code!.Value,conflict.RowNumber,conflict.ColumnName));
                if(int32Leaf)
                {
                    stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>leaf.Import([
                        new(){{"名称","固定叶范围追加"},{"仓库路径","国甲/区甲/仓甲"}}
                    ],leafKey));
                    Assert.Same(leafGuard.Stop,stopped);
                    Assert.Equal(RecordMutationOperation.Create,leafGuard.Validation!.Operation);
                    // 共享归一化回写父键后，已通过生成服务自身的物理归属复核。
                    Assert.Contains("place_id",leafGuard.Validation.SubmittedFields);
                }
            }
            Assert.Equal(independent?3:int32Leaf?3:2,leaf.Transport.Rollbacks-importRollbacksBefore);
            export=await leaf.Export(new PageRequest{ParentId=leafKey});
            Assert.Equal("国甲/区甲/城甲",Assert.Single(export.Rows)[export.Headers.ToList().IndexOf("主路径")]);

            using var compound=Runtime(assembly,"206");
            export=await compound.Export(new PageRequest{ParentId="11"});
            Assert.Single(export.Rows);
            Assert.Equal(0,compound.ExportLockCount);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }

        // 同名记录横跨不同源父；末级和复合来源条件使用相同数据，避免靠夹具过滤碰巧通过。
        SharedExcelReadTransport Runtime(Assembly assembly,string pageId,IRecordMutationGuard? guard=null)
        {
            var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource",pageId:pageId,guard:guard);
            const long project=9007199254740993;
            Seed("Country",11,"国甲");Seed("Country",12,"国乙");
            Seed("Area",21,"区甲","SharedExcelCountryId",11);Seed("Area",22,"区乙","SharedExcelCountryId",12);
            Seed("Place",31,"城甲","SharedExcelAreaId",21);Seed("Place",32,"城乙","SharedExcelAreaId",22);
            Seed("Warehouse",41,"仓甲","SharedExcelAreaId",21);Seed("Warehouse",42,"仓乙","SharedExcelAreaId",22);
            Source(101,11,21,31,41,11,project);
            Source(102,12,22,32,42,12,project);
            Source(103,11,21,31,41,11,project+1);
            Source(104,11,22,32,42,12,project);
            return runtime;

            void Seed(string suffix,long id,string name,string? parent=null,long parentId=0)
            {
                var values=new Dictionary<string,object?>{{"Id",id},{"Name",name},{"Status",1},{"YzProjectId",project}};
                if(parent is not null)values[parent]=parentId;
                if(int32Leaf&&suffix=="Place")values["BusinessKey"]=PlaceKey(id);
                runtime.Add("SharedExcel"+suffix,values);
            }
            long PlaceKey(long id)=>int32Leaf?int.MaxValue-(id-31):id;
            void Source(long id,long country,long area,long place,long warehouse,long owner,long projectId)
            {
                var values=new Dictionary<string,object?>{{"Id",id},{"Name","同名"},{"CountryId",country},
                    {"AreaId",area},{"PlaceId",PlaceKey(place)},{"OwnerCountryId",owner},{"YzProjectId",projectId}};
                if(!independent)values["WarehouseId"]=warehouse;
                runtime.Add("SharedExcelSource",values);
            }
        }
    }

    /// <summary>非冗余页面的查询和写前锁定用同一 INT 叶键，原 Excel 固定列由路由绑定。</summary>
    [Theory]
    [InlineData(false,"OnlyNew","list")]
    [InlineData(true,"OverWriteByFirstColumn","edit")]
    public async Task Sparse_int32_leaf_drives_the_generated_parent_scope(bool independent,string importMode,string exportMode)
    {
        var catalog=Catalog("shared-r0");
        if(independent)
        {
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="80");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="80");
        }
        var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
        control.LogicalType="int32";
        CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,control,onlyLevel:2);
        catalog.ConfigColumns.Single(column=>column.ColumnName=="business_key").LogicalType="int32";
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
        sourcePage.WhereSql+=" AND place_id=@parent_id";
        sourcePage.Extra.Remove("type");
        sourcePage.IsNew=sourcePage.IsSave=1;
        sourcePage.Extra["importMethod"]=JsonSerializer.SerializeToElement(importMode);
        sourcePage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(exportMode);
        catalog.ConfigColumns.Single(column=>column.Id=="22").SortNo=-1;
        var model=GenerationModel.Create(catalog,Namespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-sparse-int32-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var guard=new StopBeforeExcelWrite();
            using var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource",guard:guard);
            var bound=false;
            runtime.AdditionalFixedPredicate=(entity,sql,parameters)=>
            {
                if(!parameters.TryGetValue("mt_parent_0_value",out var value))return null;
                Assert.Equal("SharedExcelSource",entity.Name);
                Assert.Contains("business_key",sql);
                Assert.Equal(int.MaxValue,Assert.IsType<int>(value));
                bound=true;
                return _=>true;
            };
            var actor=new RuntimeActor(901,"INT 父范围",false,catalog.YzProjectId,"5");
            var type=runtime.GeneratedService.GetType();
            var method=type.GetMethod("Scope201",BindingFlags.Instance|BindingFlags.NonPublic)!;
            Assert.NotNull(method.Invoke(runtime.GeneratedService,[actor,"2147483647",false]));
            Assert.True(bound);
            var read=type.GetMethod("ReadFilters201",BindingFlags.Static|BindingFlags.NonPublic)!;
            var filters=Assert.IsAssignableFrom<IReadOnlyList<FixedReadFilter>>(read.Invoke(null,[new PageRequest{ParentId="2147483647"},actor]));
            Assert.Equal(int.MaxValue,Assert.IsType<int>(Assert.Single(filters,filter=>filter.Field=="place_id").Value));
            var invalid=Assert.Throws<TargetInvocationException>(()=>read.Invoke(null,[new PageRequest{ParentId="2147483648"},actor]));
            Assert.IsType<ArgumentException>(invalid.InnerException);
            var commandsBefore=runtime.Transport.Commands.Count;
            await Assert.ThrowsAsync<ArgumentException>(()=>runtime.Import([new(){{"名称","越界"}}],"2147483648"));
            Assert.Equal(commandsBefore,runtime.Transport.Commands.Count);

            const long project=9007199254740993;
            Seed("Country",11,"国甲");
            Seed("Area",21,"区甲","SharedExcelCountryId",11);
            Seed("Place",31,"城甲","SharedExcelAreaId",21,int.MaxValue);
            if(!independent)
            {
                Seed("Warehouse",41,"仓甲","SharedExcelAreaId",21);
                var stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([
                    new(){{"名称","固定叶范围追加"},{"仓库路径","国甲/区甲/仓甲"}}
                ],"2147483647"));
                Assert.Same(guard.Stop,stopped);
                Assert.Equal(RecordMutationOperation.Create,guard.Validation!.Operation);
            }
            var expectedQuery=0;
            runtime.Transport.QueryRows=(sql,parameters)=>
            {
                Assert.Contains("FROM `shared_excel_source`",sql);
                Assert.Contains("`business_key`",sql);
                Assert.Contains(parameters.Cast<DbParameter>(),parameter=>parameter.Value is int value&&value==int.MaxValue);
                expectedQuery++;
                return new System.Data.DataTable();
            };
            var export=await runtime.Export(new PageRequest{ParentId="2147483647"});
            Assert.Empty(export.Rows);
            Assert.Contains("主路径",export.Headers);
            Assert.Equal(1,expectedQuery);

            void Seed(string suffix,long id,string name,string? parent=null,long parentId=0,int? businessKey=null)
            {
                var fields=new Dictionary<string,object?>{{"Id",id},{"Name",name},{"Status",1},{"YzProjectId",project}};
                if(parent is not null)fields[parent]=parentId;
                if(businessKey is not null)fields["BusinessKey"]=businessKey;
                runtime.Add("SharedExcel"+suffix,fields);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>同一目标表用于根和末级时，原 Excel 按层还原父键、名称及选择深度。</summary>
    [Theory]
    [InlineData(1,false,"OnlyNew","list")]
    [InlineData(1,false,"OverWriteByFirstColumn","edit")]
    [InlineData(0,true,"OverWriteByFirstColumn","edit")]
    [InlineData(1,true,"OnlyNew","list")]
    public async Task Independent_repeated_target_roles_publish_original_excel(int redundant,bool derived,string importMode,string exportMode)
    {
        const string prefix="repeated_excel",rootNamespace="Example.RepeatedExcel",entity="RepeatedExcelSource";
        var catalog=RepeatedTargetExcelCatalog(prefix,redundant,derived);
        catalog.ConfigColumns.Single(column=>column.Id=="25").SortNo=-1;
        var page=catalog.ConfigPages.Single(page=>page.Id=="201");
        page.IsImport=1;page.IsExport=1;
        page.Extra["importMethod"]=JsonSerializer.SerializeToElement(importMode);
        page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(exportMode);
        var model=GenerationModel.Create(catalog,rootNamespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-repeated-target-excel");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),rootNamespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(rootNamespace+".Generated.Services."+entity+"Service",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
            if(derived)
            {
                if(redundant==0)Assert.NotNull(service.GetField("ImportMatchPlan201",BindingFlags.NonPublic|BindingFlags.Static)?.GetValue(null));
                return;
            }

            var guard=new StopBeforeExcelWrite();
            using var runtime=new SharedExcelReadTransport(assembly,rootNamespace,entity,guard:guard);
            const long project=9007199254740993;
            runtime.Add("RepeatedExcelCountry",new Dictionary<string,object?>{{"Id",11L},{"Name","国甲"},{"LeafLabel","城甲"},
                {"RepeatedExcelAreaId",21L},{"YzProjectId",project},{"Status",1}});
            runtime.Add("RepeatedExcelArea",new Dictionary<string,object?>{{"Id",21L},{"Name","区甲"},{"RepeatedExcelCountryId",11L},{"YzProjectId",project},{"Status",1}});
            foreach(var depth in new[]{0,1,2})
                runtime.Add(entity,new Dictionary<string,object?>{{"Id",101L+depth},{"Name","记录"+depth},{"YzProjectId",project},
                    {"CountryId",11L},{"AreaId",depth>=1?21L:null},{"PlaceId",depth==2?11L:null}});

            var export=await runtime.Export();
            var nameIndex=export.Headers.ToList().IndexOf("记录");
            var pathIndex=export.Headers.ToList().IndexOf("路径");
            Assert.True(nameIndex>=0&&pathIndex>=0);
            var texts=export.Rows.ToDictionary(row=>row[nameIndex]!.ToString()!,row=>row[pathIndex]!.ToString()!);
            string[] expected=["国甲//","国甲/区甲/","国甲/区甲/城甲"];
            foreach(var depth in new[]{0,1,2})
            {
                Assert.Equal(expected[depth],texts["记录"+depth]);
                if(importMode=="OverWriteByFirstColumn"&&depth<2)
                {
                    // 末级作为覆盖键时，部分路径仍可导出，但不能从根层的同主键推断末级。
                    var missing=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([new(){{"路径",expected[depth]}}]));
                    Assert.Equal((PageImportError.MissingOverwriteKey,(int?)1,"路径"),(missing.Code!.Value,missing.RowNumber,missing.ColumnName));
                    continue;
                }
                var values=await runtime.Parse(new(){{"路径",expected[depth]}});
                Assert.Equal("11",values["countryId"].ToString());
                Assert.Equal(depth>=1?"21":"",values["areaId"].ToString());
                Assert.Equal(depth==2?"11":"",values["placeId"].ToString());
            }
            await Assert.ThrowsAsync<PageImportException>(()=>runtime.Parse(new(){{"路径","国甲/区甲/国甲"}}));
            Assert.Equal(0,runtime.ExportLockCount);
            var stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([new(){{"路径",expected[2]}}]));
            Assert.Same(guard.Stop,stopped);
            Assert.Equal(importMode=="OnlyNew"?RecordMutationOperation.Create:RecordMutationOperation.Update,guard.Validation!.Operation);
            if(importMode!="OnlyNew")Assert.Equal(103L,guard.Validation.RecordId);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>同一目标表的根和末级可用相同请求ID，但来源筛选和导入只能绑定配置指定的层。</summary>
    [Theory]
    [InlineData(1,false,3)]
    [InlineData(0,false,3)]
    [InlineData(0,true,2)]
    [InlineData(1,true,3)]
    public async Task Repeated_target_roles_bind_the_configured_source_parent(int redundant,bool derived,int depth)
    {
        const string prefix="repeated_excel",rootNamespace="Example.ScopedRepeatedExcel",entity="RepeatedExcelSource";
        var catalog=RepeatedTargetExcelCatalog(prefix,redundant,derived);
        catalog.ConfigColumns.Single(column=>column.Id==(depth==2?"25":"22")).SortNo=-1;
        if(depth==2)
        {
            var tree=catalog.ConfigColumns.Single(column=>column.Id=="25");
            var config=JsonNode.Parse(tree.ControlDetail)!;
            config["levels"]!.AsArray().RemoveAt(1);
            tree.ControlDetail=config.ToJsonString();
            catalog.ConfigColumns.Single(column=>column.Id=="35").LinkConfigTableId="3";
        }
        var source=catalog.ConfigPages.Single(page=>page.Id=="201");
        var scopes=new List<(string Page,string Column,string Parent,string Import,string Export)>
        {
            ("201","country_id","11","OnlyNew","list"),
            ("203","place_id","11","OverWriteByFirstColumn","edit"),
            ("204","place_id","11","OverWriteByFirstColumn","")
        };
        if(depth==3)scopes.Add(("202","area_id","21","OverWriteByFirstColumn","list"));
        else scopes.Add(("205","country_id","11","OverWriteByFirstColumn","edit"));
        foreach(var scope in scopes.Where(item=>item.Page!="201"))
        {
            var page=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(source))!;
            page.Id=scope.Page;
            catalog.ConfigPages.Add(page);
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201").ToArray())
            {
                var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                copy.Id=scope.Page+"_"+field.Id;
                copy.ConfigPageId=scope.Page;
                catalog.ConfigPageColumns.Add(copy);
            }
        }
        foreach(var (id,column,_,import,export) in scopes)
        {
            var page=catalog.ConfigPages.Single(page=>page.Id==id);
            page.WhereSql+=$" AND {column}=@parent_id";
            page.IsImport=1;
            page.Extra["importMethod"]=JsonSerializer.SerializeToElement(import);
            if(export.Length==0)continue;
            page.IsExport=1;
            page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(export);
        }
        var model=GenerationModel.Create(catalog,rootNamespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var importOnly=catalog.ConfigPages.Single(page=>page.Id=="204");
        importOnly.Extra["importMethod"]=JsonSerializer.SerializeToElement("unknown");
        Assert.Contains(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,rootNamespace)),
            gap=>gap.PageId=="204"&&gap.Reason==CrossTableExcelRenderer.ImportAcceptancePending);
        importOnly.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-scoped-repeated-target-excel");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),rootNamespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(rootNamespace+".Generated.Services."+entity+"Service",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var actor=new RuntimeActor(901,"父范围验证",false,catalog.YzProjectId,"5");
            foreach(var (id,column,parent,_,export) in scopes)
            {
                Assert.NotNull(service.GetMethod("Import"+id+"Async"));
                Assert.Equal(export.Length>0,service.GetMethod("Export"+id+"Async") is not null);
                if(redundant==1)
                {
                    var plan=Assert.Single(Metarill.Data.Queries.RedundantSharedParents.Compile(catalog,"2",id)).Value;
                    Assert.Equal(column,plan.ColumnName);
                    Assert.Equal(column[..^3],plan.Levels[^1].Prefix);
                    Assert.Equal(column=="place_id"?depth:column=="area_id"?2:1,plan.Levels.Count);
                    continue;
                }

                var filters=(List<Metarill.Data.Queries.FixedReadFilter>)service.GetMethod("ReadFilters"+id,
                    BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[new PageRequest{ParentId=parent},actor])!;
                var identity=Assert.Single(filters,filter=>filter.Field is "country_id" or "area_id" or "place_id");
                Assert.Equal(column,identity.Field);
                Assert.Equal(parent,identity.Value?.ToString());
                Assert.NotNull(service.GetField("LogicalParentPlan"+id,BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
                if(id=="205")
                {
                    var match=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                        service.GetField("ImportMatchPlan205",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
                    Assert.Equal("string",match.OutputTypes["place_id"]);
                }
            }
            if(derived)return;
            const long project=9007199254740993;
            var appendGuard=new StopBeforeExcelWrite();
            using var root=Runtime("201",appendGuard);
            var conflict=await Assert.ThrowsAsync<PageImportException>(()=>root.Import([
                new(){{"记录","跨父"},{"路径","国乙/区乙/城乙"}}],"11"));
            Assert.Equal((PageImportError.Relation,(int?)1,"路径"),(conflict.Code!.Value,conflict.RowNumber,conflict.ColumnName));
            var appended=await Assert.ThrowsAsync<BusinessRuleException>(()=>root.Import([
                new(){{"记录","部分路径"},{"路径","国甲/区甲/"}}],"11"));
            Assert.Same(appendGuard.Stop,appended);
            Assert.Equal(RecordMutationOperation.Create,appendGuard.Validation!.Operation);
            if(redundant==0)return;

            var list=await root.Export(new PageRequest{ParentId="11"});
            Assert.Equal(2,list.Rows.Count);
            Assert.Empty((await root.Export(new PageRequest{ParentId="14"})).Rows);
            var overwriteGuard=new StopBeforeExcelWrite();
            using var middle=Runtime("202",overwriteGuard);
            var overwritten=await Assert.ThrowsAsync<BusinessRuleException>(()=>middle.Import([
                new(){{"记录","同名"},{"路径","国甲/区甲/城甲"}}],"21"));
            Assert.Same(overwriteGuard.Stop,overwritten);
            Assert.Equal((RecordMutationOperation.Update,103L),(overwriteGuard.Validation!.Operation,overwriteGuard.Validation.RecordId));
            var leafGuard=new StopBeforeExcelWrite();
            using var leaf=Runtime("203",leafGuard);
            var detail=await leaf.Export(new PageRequest{ParentId="11"});
            Assert.Equal("国甲/区甲/城甲",Assert.Single(detail.Rows)[detail.Headers.ToList().IndexOf("路径")]);
            Assert.Equal(0,leaf.ExportLockCount);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>leaf.Export(new PageRequest{ParentId="14"}));
            var fixedColumn=await Assert.ThrowsAsync<PageImportException>(()=>leaf.Import([
                new(){{"记录","同名"},{"路径","国甲/区甲/城甲"}}],"11"));
            Assert.Equal(PageImportError.UnknownHeader,fixedColumn.Code);
            overwritten=await Assert.ThrowsAsync<BusinessRuleException>(()=>leaf.Import([new(){{"记录","同名"}}],"11"));
            Assert.Same(leafGuard.Stop,overwritten);
            Assert.Equal((RecordMutationOperation.Update,103L),(leafGuard.Validation!.Operation,leafGuard.Validation.RecordId));
            Assert.DoesNotContain("place_id",leafGuard.Validation.SubmittedFields);

            SharedExcelReadTransport Runtime(string pageId,IRecordMutationGuard guard)
            {
                var runtime=new SharedExcelReadTransport(assembly,rootNamespace,entity,pageId:pageId,actor:actor,guard:guard);
                runtime.Add("RepeatedExcelCountry",new Dictionary<string,object?>{{"Id",11L},{"Name","国甲"},{"LeafLabel","城甲"},
                    {"RepeatedExcelAreaId",21L},{"YzProjectId",project},{"Status",1}});
                runtime.Add("RepeatedExcelCountry",new Dictionary<string,object?>{{"Id",12L},{"Name","国乙"},{"LeafLabel","城乙"},
                    {"RepeatedExcelAreaId",22L},{"YzProjectId",project},{"Status",1}});
                runtime.Add("RepeatedExcelCountry",new Dictionary<string,object?>{{"Id",14L},{"Name","仅根"},{"YzProjectId",project},{"Status",1}});
                runtime.Add("RepeatedExcelArea",new Dictionary<string,object?>{{"Id",21L},{"Name","区甲"},{"RepeatedExcelCountryId",11L},{"YzProjectId",project},{"Status",1}});
                runtime.Add("RepeatedExcelArea",new Dictionary<string,object?>{{"Id",22L},{"Name","区乙"},{"RepeatedExcelCountryId",12L},{"YzProjectId",project},{"Status",1}});
                if(redundant==1)
                {
                    Source(101,11,null,null,project);
                    Source(103,11,21,11,project);
                    Source(104,12,22,12,project);
                    Source(105,11,21,11,project+1);
                }
                return runtime;

                void Source(long id,long country,long? area,long? leaf,long owner)=>runtime.Add(entity,
                    new Dictionary<string,object?>{{"Id",id},{"Name","同名"},{"CountryId",country},{"AreaId",area},{"PlaceId",leaf},{"YzProjectId",owner}});
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>级联根和末级共享目标表，固定名称与父字段仍属于各自角色。</summary>
    private static MetadataCatalog RepeatedTargetExcelCatalog(string prefix,int redundant,bool derived)
    {
        var catalog=derived?NonRedundantCrossTargetsTests.Catalog(prefix,"string","int64","repeated"):
            RedundantMultiNameCacheTests.Published(CrossTableNameCacheGenerationTests.Catalog(prefix,"string","int64",false));
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        var tree=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if(!derived)
        {
            NonRedundantCrossTargetsTests.RepeatTarget(catalog,prefix,"int64");
            catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",ColumnName="leaf_label",LogicalType="string",ColumnLength="100",YzProjectId=catalog.YzProjectId});
            catalog.ConfigPageColumns.Add(new(){Id="30138",ConfigPageId="301",ConfigColumnId="38",YzProjectId=catalog.YzProjectId});
            var config=JsonNode.Parse(tree.ControlDetail)!;
            config["levels"]![2]!["nameField"]="leaf_label";
            tree.ControlDetail=config.ToJsonString();
        }
        tree.Name="路径";
        catalog.ConfigColumns.Single(column=>column.Id=="22").Name="记录";
        return catalog;
    }

    /// <summary>目标表在同一共享链重复使用时，依旧按两个分支及实际父字段读写原 Excel。</summary>
    [Theory]
    [InlineData("shared-r1",false)]
    [InlineData("short-r0",false)]
    [InlineData("derived-r1",true)]
    [InlineData("derived-short-r0",true)]
    public async Task Shared_repeated_targets_publish_scoped_and_unscoped_excel(string profile,bool derived)
    {
        var catalog=Catalog(profile);
        var table=catalog.ConfigTables.Single(table=>table.Id=="2");
        var shortPath=catalog.ConfigColumns.Single(column=>column.Id=="25").ColumnName=="area_id";
        var nameFirst=derived&&table.IsRongyu==0;
        var main=catalog.ConfigColumns.Single(column=>column.Id=="25");
        var warehouse=catalog.ConfigColumns.Single(column=>column.Id=="80");
        var leafColumn=main.ColumnName;
        catalog.ConfigColumns.Single(column=>column.Id=="22").SortNo=nameFirst?-3:0;
        main.SortNo=-2;
        warehouse.SortNo=-1;
        ConfigureRepeatedRole();

        var original=catalog.ConfigPages.Single(page=>page.Id=="201");
        var pages=new (string Id,string? Parent,string Import,string Export)[]
        {
            ("201",null,"OnlyNew","list"),
            ("202",null,"OverWriteByFirstColumn","edit"),
            ("203","country_id","OnlyNew","list"),
            ("204",shortPath?"country_id":"area_id","OverWriteByFirstColumn","list"),
            ("205",leafColumn,"OverWriteByFirstColumn","edit")
        };
        foreach(var entry in pages)
        {
            var page=original;
            if(entry.Id!="201")
            {
                page=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(original))!;
                page.Id=entry.Id;
                catalog.ConfigPages.Add(page);
                foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201").ToArray())
                {
                    var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                    copy.Id=entry.Id+"_"+field.Id;
                    copy.ConfigPageId=entry.Id;
                    catalog.ConfigPageColumns.Add(copy);
                }
            }
            page.Extra["importMethod"]=JsonSerializer.SerializeToElement(entry.Import);
            page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(entry.Export);
            if(entry.Parent is not null)page.WhereSql+=$" AND {entry.Parent}=@parent_id";
        }
        var model=GenerationModel.Create(catalog,Namespace);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var source=model.Tables.Single(value=>value.Source.Id=="2");
        foreach(var page in source.Pages)
        {
            var group=Assert.Single(SharedCrossTableCompilation.ForPage(model,source,page).Groups);
            Assert.Equal(2,group.Plans.Count);
            Assert.Contains(group.Plans,plan=>plan.Levels.Select(level=>level.Read.Target.Source.Id).Distinct().Count()<plan.Levels.Count);
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-shared-repeated-excel");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),Namespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(Namespace+".Generated.Services.SharedExcelSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            foreach(var (id,parent,_,_) in pages)
            {
                Assert.NotNull(service.GetMethod("Import"+id+"Async"));
                Assert.NotNull(service.GetMethod("Export"+id+"Async"));
                if(table.IsRongyu==0&&parent is not null)
                    Assert.NotNull(service.GetField("LogicalParentPlan"+id,BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null));
            }
            if(table.IsRongyu==0&&!nameFirst)
                foreach(var (id,key) in new[]{("202",leafColumn),("204",leafColumn),("205","warehouse_id")})
                    Assert.Contains(key,Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                        service.GetField("ImportMatchPlan"+id,BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null)).OutputTypes.Keys);
            if(derived)return;

            var first=shortPath?"国甲/区甲":"国甲/区甲/城甲";
            const string second="国甲/区甲/仓甲";
            foreach(var (page,parent) in new (string Page,string? Parent)[]{("201",null),("203","11")})
            {
                var guard=new StopBeforeExcelWrite();
                using var runtime=Runtime(page,guard);
                var conflict=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([
                    new(){{"名称","冲突"},{"主路径",first},{"仓库路径","国乙/区乙/仓乙"}}
                ],parent));
                Assert.Equal(PageImportError.Relation,conflict.Code);
                var added=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([
                    new(){{"名称","追加"},{"主路径",first},{"仓库路径",second}}
                ],parent));
                Assert.Same(guard.Stop,added);
                Assert.Equal(RecordMutationOperation.Create,guard.Validation!.Operation);
                if(table.IsRongyu==1)
                    Assert.Equal(parent is null?3:2,(await runtime.Export(new PageRequest{ParentId=parent})).Rows.Count);
            }

            if(table.IsRongyu==0)
            {
                // 仓库路径也提供了短控件的末级ID。省略首列不能由它推断覆盖键。
                foreach(var (page,parent) in new (string Page,string? Parent)[]{("202",null),("204","11")})
                {
                    using var runtime=Runtime(page,new StopBeforeExcelWrite());
                    var missing=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([
                        new(){{"仓库路径",second}}
                    ],parent));
                    Assert.Equal((PageImportError.MissingOverwriteKey,(int?)1,"主路径"),(missing.Code!.Value,missing.RowNumber,missing.ColumnName));
                }
                return;
            }

            foreach(var (page,parent) in new (string Page,string? Parent)[]{("202",null),("204","21"),("205","11")})
            {
                var guard=new StopBeforeExcelWrite();
                using var runtime=Runtime(page,guard);
                var row=new Dictionary<string,object?>{{"仓库路径",second}};
                if(page!="205")row["主路径"]=first;
                var updated=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([row],parent));
                Assert.Same(guard.Stop,updated);
                Assert.Equal((RecordMutationOperation.Update,103L),(guard.Validation!.Operation,guard.Validation.RecordId));
                var exported=await runtime.Export(new PageRequest{ParentId=parent,SelectedIds=["103"]});
                Assert.Equal(first,Assert.Single(exported.Rows)[exported.Headers.ToList().IndexOf("主路径")]);
                Assert.Equal(second,Assert.Single(exported.Rows)[exported.Headers.ToList().IndexOf("仓库路径")]);
                if(page=="205")
                {
                    row["主路径"]=first;
                    var fixedColumn=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([row],parent));
                    Assert.Equal(PageImportError.UnknownHeader,fixedColumn.Code);
                    await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Export(new PageRequest{ParentId="14"}));
                }
            }

            SharedExcelReadTransport Runtime(string page,IRecordMutationGuard guard)
            {
                var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource",pageId:page,guard:guard);
                const long project=9007199254740993;
                foreach(var (id,name,label,area) in new[]{(11L,"国甲",shortPath?"区甲":"城甲",21L),(12L,"国乙",shortPath?"区乙":"城乙",22L)})
                {
                    var country=new Dictionary<string,object?>{{"Id",id},{"Name",name},{"RepeatLabel",label},{"Status",1},{"YzProjectId",project}};
                    country[shortPath?"SharedExcelCountryId":"SharedExcelAreaId"]=shortPath?id:area;
                    runtime.Add("SharedExcelCountry",country);
                }
                runtime.Add("SharedExcelCountry",new Dictionary<string,object?>{{"Id",14L},{"Name","仅根"},{"Status",1},{"YzProjectId",project}});
                if(!shortPath)
                {
                    runtime.Add("SharedExcelArea",new Dictionary<string,object?>{{"Id",21L},{"Name","区甲"},{"SharedExcelCountryId",11L},{"Status",1},{"YzProjectId",project}});
                    runtime.Add("SharedExcelArea",new Dictionary<string,object?>{{"Id",22L},{"Name","区乙"},{"SharedExcelCountryId",12L},{"Status",1},{"YzProjectId",project}});
                }
                foreach(var (id,name,parent) in new[]{(41L,"仓甲",shortPath?11L:21L),(42L,"仓乙",shortPath?12L:22L)})
                    runtime.Add("SharedExcelWarehouse",new Dictionary<string,object?>{{"Id",id},{"Name",name},{"SharedExcelAreaId",parent},{"Status",1},{"YzProjectId",project}});
                if(table.IsRongyu==1)
                {
                    Source(101,11,null,null,null,project);
                    Source(103,11,21,11,41,project);
                    Source(104,12,22,12,42,project);
                    Source(105,11,21,11,41,project+1);
                }
                return runtime;

                void Source(long id,long country,long? area,long? place,long? storage,long owner)=>runtime.Add("SharedExcelSource",
                    new Dictionary<string,object?>{{"Id",id},{"Name","同名"},{"CountryId",country},{"AreaId",area},{"PlaceId",place},
                        {"WarehouseId",storage},{"YzProjectId",owner}});
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}

        void ConfigureRepeatedRole()
        {
            // 主链末级复用国家表，短主链的末级同时是仓库链的中层。
            var foreign=shortPath?Prefix+"_country_id":Prefix+"_area_id";
            catalog.ConfigColumns.Add(new(){Id="35",ConfigTableId="3",ColumnName=foreign,
                LogicalType=shortPath?"string":"int64",LinkConfigTableId=shortPath?"3":"4",YzProjectId=catalog.YzProjectId});
            catalog.ConfigPageColumns.Add(new(){Id="30135",ConfigPageId="301",ConfigColumnId="35",YzProjectId=catalog.YzProjectId});
            if(!derived)
            {
                catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",ColumnName="repeat_label",LogicalType="string",
                    ColumnLength="100",YzProjectId=catalog.YzProjectId});
                catalog.ConfigPageColumns.Add(new(){Id="30139",ConfigPageId="301",ConfigColumnId="39",YzProjectId=catalog.YzProjectId});
            }
            main.LinkConfigTableId="3";
            SetRole(main,shortPath?1:2);
            if(shortPath)
            {
                SetRole(warehouse,1);
                catalog.ConfigColumns.Single(column=>column.Id=="85").LinkConfigTableId="3";
            }

            void SetRole(ColumnMetadata control,int index)
            {
                var json=JsonNode.Parse(control.ControlDetail)!;
                var level=json["levels"]![index]!;
                level["table"]=Prefix+"_country";
                level["parentField"]=foreign;
                if(!derived)level["nameField"]="repeat_label";
                control.ControlDetail=json.ToJsonString();
            }
        }
    }

    /// <summary>在真实生成写入的 Mapper 调用前取证，离线测试不模拟 FreeSql 写入。</summary>
    internal sealed class StopBeforeExcelWrite:IRecordMutationGuard
    {
        internal BusinessRuleException Stop { get; }=new("测试到达写入前的业务守卫。");
        internal RecordMutationValidation? Validation { get; private set; }
        public Task BeforeMutationAsync(RecordMutationPreparation preparation,CancellationToken cancellationToken=default)=>Task.CompletedTask;
        public Task BeforeWriteAsync(RecordMutationValidation validation,CancellationToken cancellationToken=default)
        {
            Validation=validation;
            throw Stop;
        }
    }

    /// <summary>冗余同页两种级联在原列表或详情列下导出，隐藏祖先仅用于还原路径。</summary>
    [Theory]
    [InlineData("list")]
    [InlineData("edit")]
    public async Task Redundant_mixed_cascades_publish_and_roundtrip_original_excel(string exportMode)
    {
        const string prefix = "mixed_excel";
        const string ns = "Example.MixedRedundantExcel";
        var catalog = CascadeMixedRequiredTests.Catalog(prefix);
        RedundantMultiNameCacheTests.Published(catalog);
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        sourcePage.IsImport = 1;
        sourcePage.IsExport = 1;
        sourcePage.Extra["exportMethod"] = JsonSerializer.SerializeToElement(exportMode);
        catalog.ConfigColumns.AddRange([
            new() { Id="91", ConfigTableId="2", ColumnName="list_note", Name="仅列表列", LogicalType="string" },
            new() { Id="92", ConfigTableId="2", ColumnName="detail_note", Name="仅详情列", LogicalType="string" }
        ]);
        catalog.ConfigPageColumns.AddRange([
            new() { Id="20191", ConfigPageId="201", ConfigColumnId="91", IsShow=1, IsEdit=0 },
            new() { Id="20192", ConfigPageId="201", ConfigColumnId="92", IsShow=0, IsEdit=1 }
        ]);
        foreach (var (id, title) in new[] { ("25", "地区路径"), ("81", "分类路径") })
            catalog.ConfigColumns.Single(column => column.Id == id).Name = title;
        Assert.Empty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog, ns)));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-r1-mixed-cascade-excel");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if(exportMode=="edit")
            {
                var application=Path.Combine(directory,"application");
                Assert.True(new ApplicationPackager().Create(catalog,application,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                var controller=await File.ReadAllTextAsync(Path.Combine(application,
                    "backend/generated/Controllers/MixedExcelSourcePage201Controller.g.cs"));
                Assert.Contains("[HttpPost(\"initExport\")]",controller);
                Assert.Contains("Actor(\"export\")",controller);
            }
            using var runtime = new SharedExcelReadTransport(assembly, ns, "MixedExcelSource");
            runtime.Add("MixedExcelCountry", new Dictionary<string, object?>
                { ["Id"] = 11, ["Name"] = "国家", ["Status"] = 1, ["YzProjectId"] = 9007199254740993L });
            runtime.Add("MixedExcelArea", new Dictionary<string, object?>
                { ["Id"] = 21, ["Name"] = "地区", ["MixedExcelCountryId"] = 11, ["Status"] = 1, ["YzProjectId"] = 9007199254740993L });
            runtime.Add("MixedExcelPlace", new Dictionary<string, object?>
                { ["Id"] = 31, ["Name"] = "地点", ["MixedExcelAreaId"] = 21, ["Status"] = 1, ["YzProjectId"] = 9007199254740993L });
            runtime.Add("MixedExcelTree", new Dictionary<string, object?>
                { ["Id"] = 41, ["Name"] = "分类", ["Status"] = 1, ["YzProjectId"] = 9007199254740993L });
            runtime.Add("MixedExcelTree", new Dictionary<string, object?>
                { ["Id"] = 42, ["Name"] = "子类", ["ParentMixedExcelTreeId"] = 41, ["Status"] = 1, ["YzProjectId"] = 9007199254740993L });
            runtime.Add("MixedExcelSource", new Dictionary<string, object?>
                { ["Id"] = 101, ["CountryId"] = 11, ["AreaId"] = 21, ["PlaceId"] = 31, ["TreeId"] = 42,
                    ["ListNote"] = "列表值", ["DetailNote"] = "详情值", ["YzProjectId"] = 9007199254740993L });
            runtime.Add("MixedExcelSource", new Dictionary<string, object?>
                { ["Id"] = 102, ["CountryId"] = 11, ["DetailNote"] = "异项目", ["YzProjectId"] = 9007199254740994L });

            var excel = await runtime.Export();
            var row = Assert.Single(excel.Rows);
            var detail = exportMode == "edit";
            var header = detail ? "仅详情列" : "仅列表列";
            Assert.DoesNotContain(detail ? "仅列表列" : "仅详情列", excel.Headers);
            Assert.DoesNotContain("countryId",excel.Headers);
            Assert.DoesNotContain("areaId",excel.Headers);
            Assert.Contains(header, excel.Headers);
            Assert.Equal(detail ? "详情值" : "列表值", row[excel.Headers.ToList().IndexOf(header)]);
            Assert.Equal(1, runtime.Snapshots);
            Assert.Equal(0, runtime.ExportLockCount);
            var cross = row[excel.Headers.ToList().IndexOf("地区路径")];
            var self = row[excel.Headers.ToList().IndexOf("分类路径")];
            Assert.Equal("国家/地区/地点", cross);
            Assert.Equal("分类/子类", self);
            var parsed = await runtime.Parse(new() { ["分类路径"] = self, ["地区路径"] = cross });
            Assert.Equal("42", parsed["treeId"].ToString());
            Assert.Equal("11", parsed["countryId"].ToString());
            Assert.Equal("21", parsed["areaId"].ToString());
            Assert.Equal("31", parsed["placeId"].ToString());
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>共享上级的全局派生名称由两个分支使用同一发布页和同一逻辑槽。</summary>
    [Fact]
    public async Task Shared_global_derived_level_has_one_fixed_scope_for_both_paths()
    {
        const string ns = "Example.SharedGlobalDerivedExcel";
        var catalog = Catalog("derived-short-r0");
        var target = catalog.ConfigTables.Single(table => table.Id == "4");
        var producer = catalog.ConfigTables.Single(table => table.Id == "6");
        foreach (var table in new[] { target, producer })
            table.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        catalog.ConfigPages.Single(page => page.ConfigTableId == target.Id).WhereSql = "status=1";
        catalog.ConfigPages.Single(page => page.ConfigTableId == producer.Id).WhereSql = "";
        // 原地区外键用于同一全局候选时，非冗余子表自己的编辑页也需发布实际 List。
        var leafParent = catalog.ConfigColumns.Single(column => column.Id == "55");
        leafParent.ControlKind = "List";
        leafParent.ControlDetail = JsonSerializer.Serialize(new { tableId = target.Id, pageId = "401", nameField = "name" });
        catalog.ConfigColumns.Add(new()
        {
            Id = "shared_company_name", ConfigTableId = target.Id, YzProjectId = catalog.YzProjectId,
            ColumnName = "company_name", LogicalType = "string",
            Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("company.name") }
        });

        var model = GenerationModel.Create(catalog, ns);
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = Assert.Single(source.Pages);
        var group = Assert.Single(SharedCrossTableCompilation.ForPage(model, source, page).Groups);
        Assert.Equal(2, group.Plans.Count);
        Assert.All(group.Plans, plan =>
        {
            Assert.Equal(target.Id, plan.Levels[1].Read.Target.Source.Id);
            Assert.Equal("401", plan.Levels[1].Read.Page.Source.Id);
            Assert.True(plan.Levels[1].Read.DerivedName);
        });
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-shared-global-derived-excel");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(ns + ".Generated.Services.SharedExcelSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>标题只用于独占元数据，原页面生成器／模板及字段归属保持。</summary>
    internal static MetadataCatalog Catalog(string profile)
    {
        var d=Definition(profile);var catalog=SharedCrossTableGenerationTests.Catalog(Prefix,d.Type,d.Parent,d.Shorter,d.Derived);
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=d.Redundant;
        if(d.Global)GlobalSharedCrossGenerationTests.ApplyGlobals(catalog,d.Derived?8:15,d.NoProject);
        var page=catalog.ConfigPages.Single(page=>page.Id=="201");page.IsImport=1;page.IsExport=1;
        foreach(var (id,name) in new[]{("22","名称"),("25","主路径"),("80","仓库路径")})
        {catalog.ConfigColumns.Single(column=>column.Id==id).Name=name;var field=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId==id);field.IsShow=1;field.IsEdit=1;}
        return catalog;
    }
    /// <summary>明确每个组合，不把未执行的派生／R0 SQL写作解析通过。</summary>
    private static (int Redundant,string Type,string Parent,bool Shorter,bool Derived,bool Global,bool NoProject) Definition(string profile)=>profile switch
    {
        "shared-r1"=>(1,"string","int64",false,false,false,false),"short-r1"=>(1,"int64","string",true,false,false,false),
        "global-r1"=>(1,"string","string",false,false,true,false),"global-no-project-r1"=>(1,"int64","int64",true,false,true,true),
        "shared-r0"=>(0,"string","int64",false,false,false,false),"short-r0"=>(0,"int64","string",true,false,false,false),
        "derived-r1"=>(1,"string","int64",false,true,false,false),
        "derived-global-r1"=>(1,"int64","string",false,true,true,false),"derived-short-r0"=>(0,"int64","string",true,true,false,false),
        _=>throw new ArgumentOutOfRangeException(nameof(profile))
    };
    /// <summary>真实解析器处理两条共享路径，空单元格保留另一控件共享祖先，互斥选择整行拒绝。</summary>
    private static async Task Exercise(Assembly assembly,MetadataCatalog catalog,bool shorter,bool global,bool noProject,string joiner,
        bool int32Leaf=false,bool int32Ancestors=false)
    {
        using var runtime=new SharedExcelReadTransport(assembly,Namespace,"SharedExcelSource");
        var primary = shorter ? string.Join(joiner, "国甲", "区甲") : string.Join(joiner, "国甲", "区甲", "城甲");
        var partial = shorter ? primary : string.Join(joiner, "国甲", "区甲", "");
        var root = shorter ? string.Join(joiner, "国甲", "") : string.Join(joiner, "国甲", "", "");
        Seed("Country",11,"国甲");Seed("Country",12,"国乙");Seed("Area",21,"区甲","SharedExcelCountryId",11);Seed("Area",22,"区乙","SharedExcelCountryId",12);
        Seed("Place",31,"城甲","SharedExcelAreaId",21);Seed("Place",32,"城乙","SharedExcelAreaId",22);Seed("Warehouse",41,"仓甲","SharedExcelAreaId",21);Seed("Warehouse",42,"仓乙","SharedExcelAreaId",22);
        Seed("Country",14,"国甲",status:0);Seed("Country",16,"国甲",deleted:true);
        if(!noProject)Seed("Country",19,"跨项目国",project:2);
        foreach(var reverse in new[]{false,true})
        {
            var ordered=new[]{new KeyValuePair<string,object?>("主路径",primary),new("仓库路径","国甲/区甲/仓甲")};
            var values=await runtime.Parse((reverse?ordered.Reverse():ordered).ToDictionary(pair=>pair.Key,pair=>pair.Value));
            AssertSlots(values,"11","21",shorter?null:"31","41",shorter);
            foreach(var conflict in new[]{new[]{"国乙/区乙/仓乙",primary},new[]{"国甲/区甲/仓甲",root}})
            {
                var input=new[]{new KeyValuePair<string,object?>("主路径",conflict[1]),new("仓库路径",conflict[0])};
                await Assert.ThrowsAsync<PageImportException>(()=>runtime.Parse((reverse?input.Reverse():input).ToDictionary(pair=>pair.Key,pair=>pair.Value)));
            }
        }
        AssertSlots(await runtime.Parse(new Dictionary<string,object?>{{"主路径",""},{"仓库路径","国甲/区甲/仓甲"}}),"11","21",null,"41",shorter);
        AssertSlots(await runtime.Parse(new Dictionary<string,object?>{{"主路径",primary},{"仓库路径",""}}),"11","21",shorter?null:"31",null,shorter);
        AssertSlots(await runtime.Parse(new Dictionary<string,object?>{{"主路径",partial},{"仓库路径","国甲/区甲/"}}),"11","21",null,null,shorter);
        AssertSlots(await runtime.Parse(new Dictionary<string,object?>{{"主路径",null},{"仓库路径",""}}),null,null,null,null,shorter);
        var only=await runtime.Parse(new Dictionary<string,object?>{{"主路径",primary}});Assert.False(only.ContainsKey("warehouseId"));
        if(!noProject)
        {
            if(global)Assert.Equal("19",Text((await runtime.Parse(new Dictionary<string,object?>{{"主路径",shorter?"跨项目国/":"跨项目国//"}}))["countryId"]));
            else await Assert.ThrowsAsync<PageImportException>(()=>runtime.Parse(new Dictionary<string,object?>{{"主路径","跨项目国//"}}));
        }
        Source(101,"两条完整",11,21,shorter?null:31,41);Source(102,"主已清末级",11,21,null,41);Source(103,"仓已清末级",11,21,shorter?null:31,null);Source(104,"共同根",11,null,null,null);Source(105,"全部清空",null,null,null,null);
        var locks=runtime.Reads.Count(value=>value.StartsWith("lock:",StringComparison.Ordinal));
        var exported=await runtime.Export();var names=exported.Headers.ToList().IndexOf("名称");var main=exported.Headers.ToList().IndexOf("主路径");var second=exported.Headers.ToList().IndexOf("仓库路径");Assert.True(names>=0&&main>=0&&second>=0);
        var cells=exported.Rows.ToDictionary(row=>row[names]!.ToString()!,row=>(Main:row[main]?.ToString(),Second:row[second]?.ToString()));
        Assert.Equal((primary,"国甲/区甲/仓甲"),cells["两条完整"]);Assert.Equal((partial,"国甲/区甲/仓甲"),cells["主已清末级"]);Assert.Equal((primary,"国甲/区甲/"),cells["仓已清末级"]);Assert.Equal((root,"国甲//"),cells["共同根"]);Assert.Equal(((string?)null,(string?)null),cells["全部清空"]);
        foreach(var pair in cells)
        {
            var values=await runtime.Parse(new Dictionary<string,object?>{{"主路径",pair.Value.Main},{"仓库路径",pair.Value.Second}});
            if(pair.Key=="共同根")AssertSlots(values,"11",null,null,null,shorter);
            else if(pair.Key=="全部清空")AssertSlots(values,null,null,null,null,shorter);
            else AssertSlots(values,"11","21",shorter||pair.Key=="主已清末级"?null:"31",pair.Key=="仓已清末级"?null:"41",shorter);
        }
        Assert.Equal(1,runtime.Snapshots);Assert.Equal(locks,runtime.ExportLockCount);Assert.Empty(runtime.Transport.Commands);
        Assert.Contains("scope:status",runtime.Reads);Assert.Contains(runtime.Reads,value=>value.StartsWith("lock:",StringComparison.Ordinal));
        // 故障放在导出反查的目标列表内：拒权／取消／读取超时必须原样越过输入错误转换。
        foreach(var failure in new Exception[]{new UnauthorizedAccessException("受控拒权"),new OperationCanceledException("受控取消"),new TimeoutException("受控目标读取超时")})
        {
            runtime.FindFailure=failure;var observed=await Record.ExceptionAsync(()=>runtime.Export());
            Assert.Same(failure,observed);Assert.Null(runtime.FindFailure);
        }
        // 导出也必须拒绝同父重名，不能只在导入入口检查唯一性。
        Seed("Warehouse",43,"仓甲","SharedExcelAreaId",21);
        var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Export());
        Assert.True(Assert.IsType<PageImportException>(error.InnerException).IsInputError);Assert.Equal(5,runtime.Snapshots);
        return;
        void Seed(string suffix,long id,string name,string? parent=null,long parentId=0,int status=1,long project=9007199254740993,bool deleted=false)
        {
            var fields=new Dictionary<string,object?>{{"Id",id},{"Name",name},{"Status",status}};
            if(!noProject)fields["YzProjectId"]=project;if(deleted)fields["DeleteNo"]=DateTime.UtcNow;if(parent is not null)fields[parent]=parentId;
            if(int32Leaf&&suffix==(shorter?"Area":"Place")||int32Ancestors&&suffix is ("Country" or "Area"))
            {
                // 让真实主键与选值键不同，防止错误路径恰好用主键通过。
                fields["Id"]=id+1000;
                fields["BusinessKey"]=checked((int)id);
            }
            runtime.Add("SharedExcel"+suffix,fields);
        }
        void Source(long id,string name,long? country,long? area,long? place,long? warehouse)
        {
            var fields=new Dictionary<string,object?>{{"Id",id},{"Name",name},{"YzProjectId",9007199254740993L},{"CountryId",country},{"AreaId",area},{"WarehouseId",warehouse}};if(!shorter)fields["PlaceId"]=place;
            runtime.Add("SharedExcelSource",fields);
        }
    }
    /// <summary>只核对真实解析结果中的ID；短控件没有独立城市槽。</summary>
    private static void AssertSlots(Dictionary<string,JsonElement> values,string? country,string? area,string? place,string? warehouse,bool shorter)
    {Assert.Equal(country,Text(values["countryId"]));Assert.Equal(area,Text(values["areaId"]));if(!shorter)Assert.Equal(place,Text(values["placeId"]));Assert.Equal(warehouse,Text(values["warehouseId"]));}
    /// <summary>精确整数文本和null分开比较。</summary>
    private static string? Text(JsonElement value)=>value.ValueKind==JsonValueKind.Null?null:value.ToString();
}

/// <summary>只替代R1物理ORM读取传输，生成方法及表达式真实执行，未知SQL／接口调用立即失败。</summary>
internal sealed class SharedExcelReadTransport:IDisposable
{
    internal readonly TrustedSecurityMemoryProvider Transport=new();internal readonly List<string> Reads=[];
    internal readonly List<(string Entity,string Method,int Count)> ReadCalls=[];
    private readonly Dictionary<Type,List<object>> rows=[];private readonly Assembly assembly;private readonly string rootNamespace;private readonly Type serviceType;private readonly object service;private readonly SnapshotProvider provider;private readonly string sourceEntity;private readonly bool sourceCondition;private readonly string pageId;
    private readonly RuntimeActor actor;
    internal DatabaseSession Session{get;}
    internal object GeneratedService=>service;
    internal int Snapshots=>provider.Snapshots;
    internal Exception? FindFailure{get;set;}
    internal Action<string,int>? AfterRead{get;set;}
    internal Func<Type,string,IReadOnlyDictionary<string,object?>,Func<object,bool>?>? AdditionalFixedPredicate{get;set;}
    internal bool CaseInsensitiveNameEquality{get;set;}
    internal int ExportLockCount{get;private set;}
    /// <summary>仅用实际生成Mapper与Service；额外目标list授权、ADO写入和网络访问均拒绝。</summary>
    internal SharedExcelReadTransport(Assembly assembly,string rootNamespace,string serviceName,bool sourceCondition=false,string pageId="201",RuntimeActor? actor=null,IRuntimeAuthorization? authorization=null,IRecordMutationGuard? guard=null,bool mysqlDialect=true)
    {
        this.assembly=assembly;this.rootNamespace=rootNamespace;sourceEntity=serviceName;this.sourceCondition=sourceCondition;this.pageId=pageId;this.actor=actor??new(901,"共享Excel解析",false,"9007199254740993","5");
        var orm=(IFreeSql)Proxy(typeof(IFreeSql),(method,args)=>method.Name=="Select"?Select(method.GetGenericArguments()[0]):throw new InvalidOperationException("共享Excel离线读取禁止ORM写入或联网。"));
        provider=new(Transport,orm,mysqlDialect);Session=new(new(){Provider="mysql",ExpectedDatabase="offline"},orm,provider);
        var mapper=Activator.CreateInstance(assembly.GetType(rootNamespace+".Generated.Mappers."+serviceName+"Mapper",true)!,Session)!;
        serviceType=assembly.GetType(rootNamespace+".Generated.Services."+serviceName+"Service",true)!;
        object[] arguments=[Session,mapper,new SnowflakeIdGenerator(951),Array.Empty<IRecordMutationObserver>(),
            guard is null?Array.Empty<IRecordMutationGuard>():new[]{guard}];
        if(serviceType.GetConstructors().Single().GetParameters().Length==6)
            arguments=[..arguments,authorization??new ImportOnly(this.actor)];
        service=Activator.CreateInstance(serviceType,arguments)!;
    }
    /// <summary>只向明确生成类型赋值，未知属性不被忽略；键值转换保持精确整数。</summary>
    internal void Add(string entity,IReadOnlyDictionary<string,object?> fields)
    {
        var type=assembly.GetType(rootNamespace+".Generated.Entities."+entity,true)!;var row=Activator.CreateInstance(type)!;
        foreach(var pair in fields){var property=type.GetProperty(pair.Key)??throw new InvalidOperationException("离线种子属性未生成："+pair.Key);var target=Nullable.GetUnderlyingType(property.PropertyType)??property.PropertyType;property.SetValue(row,pair.Value is null?null:Convert.ChangeType(pair.Value,target,CultureInfo.InvariantCulture));}
        if(!rows.TryGetValue(type,out var values))rows[type]=values=[];values.Add(row);
    }
    /// <summary>真实私有解析加入原会话事务；不直接调用共享工具伪造生成方法已接线。</summary>
    internal Task<Dictionary<string,JsonElement>> Parse(Dictionary<string,object?> row,string? parentId=null)=>Session.InTransactionAsync(async()=>
    {
        var method=serviceType.GetMethod("ParseImport"+pageId+"Async",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var arguments=method.GetParameters().Select(parameter=>parameter.Name switch{"row"=>(object?)JsonSerializer.SerializeToElement(row),"parentId"=>parentId,"actor"=>actor,"existing"=>null,"keyOnly"=>false,"cancellationToken"=>CancellationToken.None,_=>throw new InvalidOperationException("未知生成解析参数。")}).ToArray();
        try{return await (Task<Dictionary<string,JsonElement>>)method.Invoke(service,arguments)!;}
        catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
    });
    /// <summary>通过实际生成的公开入口调用整批导入，仍禁止替身执行未知写入。</summary>
    internal async Task<string> Import(IReadOnlyList<Dictionary<string,object?>> rows,string? parentId=null)
    {
        var method=serviceType.GetMethod("Import"+pageId+"Async")!;
        var requestType=method.GetParameters()[0].ParameterType;
        var request=Activator.CreateInstance(requestType)!;
        requestType.GetProperty("RequestJson")!.SetValue(request,JsonSerializer.SerializeToElement(rows));
        requestType.GetProperty("ParentId")!.SetValue(request,parentId);
        return await (Task<string>)method.Invoke(service,[request,actor,CancellationToken.None])!;
    }
    /// <summary>通过原生成更新入口及实际 DTO JSON 字段存在性提交，不直接调用归一化函数。</summary>
    internal async Task Update(string json,string? parentId=null)
    {
        var method=serviceType.GetMethod("Update"+pageId+"Async")!;
        var request=JsonSerializer.Deserialize(json,method.GetParameters()[0].ParameterType,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await (Task)method.Invoke(service,[request,parentId,actor,CancellationToken.None])!;
    }

    /// <summary>读取实际生成的精确过滤器，不复制权限筛选逻辑。</summary>
    internal IReadOnlyList<FixedReadFilter> ReadFilters(PageRequest request,string operation)=>
        (IReadOnlyList<FixedReadFilter>)serviceType.GetMethod("ReadFilters"+pageId,BindingFlags.Instance|BindingFlags.NonPublic)!
            .Invoke(service,[request,actor,operation])!;

    /// <summary>执行公开树候选入口，核对完整层读取和读快照。</summary>
    internal Task<IReadOnlyList<Metarill.Core.Cascades.CascadeTreeOption>> CascadeOptions(string fieldId,CascadeTreeOptionsRequest request)=>
        (Task<IReadOnlyList<Metarill.Core.Cascades.CascadeTreeOption>>)serviceType.GetMethod("CascadeOptions"+pageId+"_"+fieldId+"Async")!
            .Invoke(service,[request,actor,CancellationToken.None])!;


    /// <summary>执行真实生成的待写来源覆盖，验证同一物理事务与精确键，不制造数据库写入。</summary>
    internal Task<Metarill.Core.Cascades.CrossTablePath> PendingCrossRoot(string fieldId,string key,bool creating)=>
        Session.InTransactionAsync(async()=>
        {
            var type=assembly.GetType(rootNamespace+".Generated.Entities."+sourceEntity,true)!;
            var pending=Activator.CreateInstance(type)!;
            type.GetProperty("Id")!.SetValue(pending,20L);
            type.GetProperty("BusinessKey")!.SetValue(pending,"Root-A");
            type.GetProperty("Name")!.SetValue(pending,"待写名称");
            var factory=serviceType.GetMethod("CrossReader"+pageId+"_"+fieldId,BindingFlags.Instance|BindingFlags.NonPublic)!;
            var reader=(Metarill.Core.Cascades.CrossTableReader)factory.Invoke(service,[actor,true,false,pending,creating])!;
            return await reader.PathByKeyAsync(0,key);
        });

    /// <summary>实际执行生成的写后读取及比较，内存中分别模拟请求实体和数据库行。</summary>
    internal Task VerifyStoredRelation(string method,long recordId,IReadOnlyDictionary<string,object?> fields,string[] submitted,bool creating=false)=>
        Session.InTransactionAsync(async()=>
        {
            var entityType=assembly.GetType(rootNamespace+".Generated.Entities."+sourceEntity,true)!;
            var entity=Activator.CreateInstance(entityType)!;
            entityType.GetProperty("Id")!.SetValue(entity,recordId);
            var project=entityType.GetProperty("YzProjectId")!;
            project.SetValue(entity,Convert.ChangeType(actor.ProjectId,Nullable.GetUnderlyingType(project.PropertyType)??project.PropertyType,
                CultureInfo.InvariantCulture));
            foreach(var (field,value) in fields)entityType.GetProperty(field)!.SetValue(entity,value);
            var verify=serviceType.GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic)!;
            await (Task)verify.Invoke(service,[entity,actor,new HashSet<string>(submitted,StringComparer.Ordinal),creating,CancellationToken.None,true])!;
            return true;
        });

    /// <summary>通过实际生成的单值已选入口读取候选，测试不重写候选查询。</summary>
    internal async Task<IReadOnlyList<(long Id,string? Name)>> SelectedOptions(string fieldId,RelationOptionsSelectedRequest request)
    {
        var method=serviceType.GetMethod("OptionsSelected"+pageId+"_"+fieldId+"Async")!;
        var result=(Task)method.Invoke(service,[request,actor,CancellationToken.None])!;
        await result;
        var rows=(IEnumerable)result.GetType().GetProperty("Result")!.GetValue(result)!;
        return rows.Cast<object>().Select(row=>((long)row.GetType().GetProperty("Id")!.GetValue(row)!,
            (string?)row.GetType().GetProperty("Name")!.GetValue(row))).ToArray();
    }

    /// <summary>通过生成的公开入口读取跨表候选。</summary>
    internal Task<IReadOnlyList<Metarill.Core.Cascades.CrossTableOption>> CrossOptions(string fieldId,CascadeTreeOptionsRequest request)=>
        (Task<IReadOnlyList<Metarill.Core.Cascades.CrossTableOption>>)serviceType.GetMethod("CrossOptions"+pageId+"_"+fieldId+"Async")!
            .Invoke(service,[request,actor,CancellationToken.None])!;

    /// <summary>通过真实生成方法检查公开路径响应，内部 Excel 路径仍走原入口。</summary>
    internal Task<Metarill.Core.Cascades.CascadeTreePath> CascadePath(string fieldId,CascadeTreePathRequest request)=>
        (Task<Metarill.Core.Cascades.CascadeTreePath>)serviceType.GetMethod("CascadePath"+pageId+"_"+fieldId+"Async")!
            .Invoke(service,[request,actor,CancellationToken.None])!;

    /// <summary>公开导出方法实际产生原列及单元格，记录导出结束时的锁数。</summary>
    internal async Task<PageExportRequest> Export(PageRequest? request=null)
    {
        try{return await (Task<PageExportRequest>)serviceType.GetMethod("Export"+pageId+"Async")!.Invoke(service,[request??new PageRequest(),actor,100,CancellationToken.None])!;}
        finally{ExportLockCount=Reads.Count(value=>value.StartsWith("lock:",StringComparison.Ordinal));}
    }
    /// <summary>表达式按真实委托执行；固定SQL只接受明确的状态或来源复合条件，不忽略范围。</summary>
    private object Select(Type type)
    {
        var predicates=new List<Func<object,bool>>();var orders=new List<(Func<object,object?> Key,bool Desc)>();var limit=int.MaxValue;var distinct=false;object query=null!;
        query=Proxy(typeof(ISelect<>).MakeGenericType(type),(method,args)=>
        {
            args??=[];
            if(method.Name is "WithTransaction" or "As")return query;
            if(method.Name=="Where")
            {
                if(args.OfType<LambdaExpression>().SingleOrDefault() is{} expression)
                {
                    if(CaseInsensitiveNameEquality&&expression.Body is BinaryExpression
                        {NodeType:ExpressionType.Equal,Left:MemberExpression {Member.Name:"Name"} name,Right:{Type:var labelType} value}&&labelType==typeof(string))
                    {
                        // 普通等值模拟 MySQL 的不区分大小写排序规则，固定字节谓词仍走 FixedWhere。
                        var expected=Expression.Lambda<Func<string?>>(value).Compile()();
                        var property=type.GetProperty(name.Member.Name)!;
                        predicates.Add(row=>StringComparer.OrdinalIgnoreCase.Equals((string?)property.GetValue(row),expected));
                    }
                    else{var compiled=expression.Compile();predicates.Add(row=>(bool)compiled.DynamicInvoke(row)!);}
                }
                else
                {
                    var sql=Assert.IsType<string>(args[0]);var parameters=args[1] is null
                        ?new Dictionary<string,object?>():Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(args[1]);
                    predicates.Add(FixedWhere(type,sql,parameters));
                }
                return query;
            }
            if(method.Name is "OrderBy" or "OrderByDescending")
            {
                var expression=Assert.Single(args.OfType<LambdaExpression>());var compiled=expression.Compile();orders.Add((row=>compiled.DynamicInvoke(row),method.Name=="OrderByDescending"));return query;
            }
            if(method.Name=="Limit"){limit=Assert.IsType<int>(args[0]);return query;}
            if(method.Name=="Distinct"){distinct=true;return query;}
            if(method.Name=="ForUpdate"){Assert.NotNull(Session.CurrentTransaction);Reads.Add("lock:"+type.Name);return query;}
            if(method.Name is not("ToListAsync" or "FirstAsync" or "ToOneAsync" or "AnyAsync" or "CountAsync"))throw new InvalidOperationException("共享Excel离线传输未实现："+method.Name);
            if(method.Name=="ToListAsync"&&type.Name=="SharedExcelCountry"&&FindFailure is{} failure){FindFailure=null;throw failure;}
            IEnumerable<object> filtered=rows.GetValueOrDefault(type,[]).Where(row=>predicates.All(predicate=>predicate(row)));
            if(method.Name=="AnyAsync")
            {
                var exists=filtered.Any();ReadCalls.Add((type.Name,method.Name,exists?1:0));return Task.FromResult(exists);
            }
            if(method.Name=="CountAsync")
            {
                var count=filtered.Count();ReadCalls.Add((type.Name,method.Name,count));return Task.FromResult((long)count);
            }
            IOrderedEnumerable<object>? ordered=null;foreach(var order in orders)ordered=ordered is null?order.Desc?filtered.OrderByDescending(order.Key):filtered.OrderBy(order.Key):order.Desc?ordered.ThenByDescending(order.Key):ordered.ThenBy(order.Key);
            filtered=(ordered??filtered).Take(limit);var projection=args.OfType<LambdaExpression>().SingleOrDefault();var output=projection?.ReturnType??type;var compiledProjection=projection?.Compile();
            if(method.Name is "FirstAsync" or "ToOneAsync"){var row=filtered.FirstOrDefault();ReadCalls.Add((type.Name,method.Name,row is null?0:1));return TaskValue(output,row is null||compiledProjection is null?row:compiledProjection.DynamicInvoke(row));}
            var projections=filtered.Select(row=>compiledProjection is null?row:compiledProjection.DynamicInvoke(row));
            var list=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(output))!;
            foreach(var value in distinct?projections.Distinct():projections)list.Add(value);
            ReadCalls.Add((type.Name,method.Name,list.Count));AfterRead?.Invoke(type.Name,limit);return TaskValue(list.GetType(),list);
        });return query;
    }
    /// <summary>只解释本夹具定义的常量与经销商等值；未知字段、参数和运算都拒绝。</summary>
    private Func<object,bool> FixedWhere(Type type,string sql,IReadOnlyDictionary<string,object?> parameters)
    {
        if(AdditionalFixedPredicate?.Invoke(type,sql,parameters) is {} predicate)return predicate;
        // 自树文本根允许空白串，这个固定谓词没有 SQL 参数。
        var root=Regex.Match(sql,@"^\(\x60(?<field>[a-z_]+)\x60 IS NULL OR NOT \(\x60\k<field>\x60 REGEXP CONVERT\(0x(?<pattern>[0-9A-F]+) USING utf8mb4\)\)\)$");
        if(root.Success)
        {
            Assert.Empty(parameters);
            var parent=type.GetProperty(GenerationModel.Pascal(root.Groups["field"].Value))!;
            var pattern=new Regex(System.Text.Encoding.UTF8.GetString(Convert.FromHexString(root.Groups["pattern"].Value)));
            return row=>parent.GetValue(row) is not string value||!pattern.IsMatch(value);
        }
        // 文本键按字节精确匹配，数值字符串不得参与隐式等值。
        var binary=Regex.Match(sql,@"^BINARY (?:(?:\(\x60a\x60\.\x60(?<field>[a-z_]+)\x60\))|(?:\x60(?<field>[a-z_]+)\x60))(?:(?:=BINARY @(?<parameter>[A-Za-z0-9_]+))|(?: IN \(BINARY @(?<parameter>[A-Za-z0-9_]+)(?:,BINARY @(?<parameter>[A-Za-z0-9_]+))*\)))$");
        if(binary.Success)
        {
            Assert.Equal(binary.Groups["parameter"].Captures.Count,parameters.Count);
            var accepted=binary.Groups["parameter"].Captures.Select(capture=>Assert.IsType<string>(parameters[capture.Value])).ToHashSet(StringComparer.Ordinal);
            var property=type.GetProperty(GenerationModel.Pascal(binary.Groups["field"].Value))!;
            Reads.Add("binary:"+property.Name);
            return row=>property.GetValue(row) is string value&&accepted.Contains(value);
        }
        if(sql.StartsWith("EXISTS (SELECT 1 FROM `shared_excel_",StringComparison.Ordinal))
        {
            Assert.Equal(sourceEntity,type.Name);
            Assert.Contains("REGEXP CONVERT(0x",sql);
            Assert.Contains("BINARY ",sql);
            // 独立数据层回归验证完整相关谓词；这里的已发布叶子通过生成的 ValidateParents 处理。
            return _=>true;
        }
        if(sql.StartsWith("EXISTS (SELECT 1 FROM `cached_global`",StringComparison.Ordinal))
        {
            Assert.Equal("CachedGlobal",type.Name);
            Assert.Contains("JOIN `lookup`",sql);
            Assert.Contains("b.`id`=`a`.`id`",sql);
            Assert.Contains("`status`",sql);
            var terms=Regex.Matches(sql,@"`name`(?:\s+END)?\s*(LIKE|>=)\s*@([A-Za-z0-9_]+)");
            Assert.True(terms.Count==1,"实时字典必须保留唯一联接条件。"+sql);
            var term=terms[0];
            var accepts=LookupFilter(term.Groups[1].Value,parameters[term.Groups[2].Value]);
            var status=type.GetProperty("Status")!;
            var stores=Regex.Matches(sql,@"`store_id`\s*=\s*@([A-Za-z0-9_]+)").Cast<Match>().ToArray();
            Assert.Equal(actor.StoreId.HasValue?1:0,stores.Length);
            var owned=stores.Length==0?(Func<object,bool>)(_=>true):StoreFilter(parameters[stores[0].Groups[1].Value]);
            return row=>Convert.ToInt32(status.GetValue(row),CultureInfo.InvariantCulture)==1&&accepts(row)&&owned(row);
        }
        // 仅处理本测试明确声明的物理精确范围列，检查参数绑定和真实字段读值。
        const string exactPattern=@"^\x60scope_key\x60 IN \((@[A-Za-z0-9_]+(?:,@[A-Za-z0-9_]+)*)\)$";
        var exact=Regex.Match(sql,exactPattern);
        if(exact.Success)
        {
            Assert.Equal(sourceEntity,type.Name);
            var keys=exact.Groups[1].Value.Split(',').Select(key=>key[1..]).ToArray();
            Assert.Equal(keys.Length,parameters.Count);
            var accepted=keys.Select(key=>parameters[key]).ToArray();
            var property=type.GetProperty("ScopeKey")!;
            return row=>accepted.Contains(property.GetValue(row));
        }
        const string comparison=@"\x60(status|code|amount|dealer_id|record_dealer_id|dict_active|lookup_name|store_id)\x60\s*(>=|=|LIKE)\s*@([A-Za-z0-9_]+)";
        var matches=Regex.Matches(sql,comparison).Cast<Match>().ToArray();var structure=Regex.Replace(Regex.Replace(sql,comparison,"#"),@"\s+","");
        Assert.Matches(@"^\(*#\)*(?:AND\(*#\)*)*$",structure);
        var balance=0;foreach(var value in structure){if(value=='(')balance++;if(value==')')balance--;Assert.True(balance>=0,"固定SQL括号次序无效。");}Assert.Equal(0,balance);
        Assert.Equal(matches.Length,parameters.Count);
        var fields=matches.Select(match=>match.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(fields.Length,fields.Distinct(StringComparer.Ordinal).Count());
        if(fields.Contains("record_dealer_id"))
        {
            Assert.Equal(sourceEntity,type.Name);
            Assert.Equal(new[]{"record_dealer_id"},fields);
        }
        else if(fields.Contains("dealer_id"))
        {
            Assert.Equal("SharedExcelCountry",type.Name);
            Assert.Equal(new[]{"dealer_id","status"},fields);
        }
        else if(fields.Contains("dict_active"))
        {
            Assert.Contains(type.Name,new[]{"SharedExcelCountry","SharedExcelArea"});
            Assert.Equal(new[]{"dict_active","status"},fields);
        }
        else if(fields.Contains("lookup_name"))
        {
            Assert.Equal("CachedGlobal",type.Name);
            Assert.Equal(actor.StoreId.HasValue?new[]{"lookup_name","status","store_id"}:new[]{"lookup_name","status"},fields);
        }
        else if(matches.Length!=1)
        {
            Assert.True(sourceCondition&&type.Name==sourceEntity,"来源复合条件只在明确模型生效。");
            Assert.Contains(new[]{new[]{"amount","code","status"},new[]{"status","store_id"}},allowed=>fields.SequenceEqual(allowed));
        }
        else Assert.Equal("status",fields[0]);
        var tests=new List<Func<object,bool>>();
        foreach(var match in matches)
        {
            var field=match.Groups[1].Value;var operation=match.Groups[2].Value;var expected=parameters[match.Groups[3].Value];
            if(field=="lookup_name")
            {
                tests.Add(LookupFilter(operation,expected));
                Reads.Add("scope:"+field);
                continue;
            }
            if(field=="store_id")
            {
                Assert.Equal("=",operation);
                tests.Add(StoreFilter(expected));
                Reads.Add("scope:"+field);
                continue;
            }
            var property=type.GetProperty(GenerationModel.Pascal(field))??throw new InvalidOperationException("固定条件属性缺失。");
            Assert.Equal(field=="amount"?">=":"=",operation);
            if(field=="code")Assert.Equal("e",Assert.IsType<string>(expected));
            else if(field=="dealer_id")Assert.Equal(Assert.IsType<long>(actor.DealerId).ToString(CultureInfo.InvariantCulture),
                Assert.IsType<string>(expected));
            else if(field=="record_dealer_id")Assert.Equal(Assert.IsType<long>(actor.DealerId),Assert.IsType<long>(expected));
            else Assert.Equal(field=="amount"?0.02m:1m,Convert.ToDecimal(expected,CultureInfo.InvariantCulture));
            tests.Add(row=>property.GetValue(row) is{} value&&(field=="code"?string.Equals(Convert.ToString(value,CultureInfo.InvariantCulture),(string?)expected,StringComparison.Ordinal):operation==">="?Convert.ToDecimal(value,CultureInfo.InvariantCulture)>=Convert.ToDecimal(expected,CultureInfo.InvariantCulture):Convert.ToDecimal(value,CultureInfo.InvariantCulture)==Convert.ToDecimal(expected,CultureInfo.InvariantCulture)));
            Reads.Add("scope:"+field);
        }
        return row=>tests.All(test=>test(row));

        // 合成字典范围必须绑定真实账号的 bigint，另一门店的同名行不能入选。
        Func<object,bool> StoreFilter(object? expected)
        {
            var key=Assert.IsType<long>(expected);
            Assert.Equal(actor.StoreId,key);
            var store=type.GetProperty("StoreId")!;
            return row=>store.GetValue(row) is long value&&value==key;
        }

        // 只解释当前字典模型的两种合成阈值，避免测试替身吞掉未知条件。
        Func<object,bool> LookupFilter(string operation,object? expected)
        {
            var lookup=type.GetProperty("LookupName")!;
            if(operation=="LIKE")
            {
                Assert.Equal("共享%",Assert.IsType<string>(expected));
                return row=>lookup.GetValue(row) is string name&&name.StartsWith("共享",StringComparison.Ordinal);
            }
            Assert.Equal(">=",operation);
            Assert.Equal(1200m,Convert.ToDecimal(expected,CultureInfo.InvariantCulture));
            return row=>lookup.GetValue(row) is decimal amount&&amount>=1200m;
        }
    }
    /// <summary>只释放当前离线会话。</summary>
    public void Dispose()=>Session.Dispose();
    /// <summary>通用异步返回只包装传输结果。</summary>
    private static object TaskValue(Type type,object? value)=>typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null,[value])!;
    /// <summary>只创建传输接口代理，不替换生成业务对象。</summary>
    private static object Proxy(Type type,Func<MethodInfo,object?[]?,object?> action){var proxy=DispatchProxy.Create(type,typeof(GeneratedMutationGuardRun.CallProxy));((GeneratedMutationGuardRun.CallProxy)proxy).Action=action;return proxy;}
    /// <summary>解析／路径导出不增加目标list要求；公共入口来源授权另由正式用例覆盖。</summary>
    private sealed class ImportOnly(RuntimeActor actor):IRuntimeAuthorization
    {public RuntimeActor RequireActor()=>actor;public void RequirePagePermission(string page,string operation)=>throw new UnauthorizedAccessException("离线解析不能新增目标list权限。");}
    /// <summary>快照调用只记录请求，内部仍为离线ADO，不证明MySQL隔离和锁。</summary>
    private sealed class SnapshotProvider(TrustedSecurityMemoryProvider inner,IFreeSql orm,bool mysqlDialect):IDatabaseProvider
    {
        internal int Snapshots;public string Name=>mysqlDialect?"mysql":"offline";public DatabaseCapabilities Capabilities=>inner.Capabilities;
        public void Validate(DatabaseOptions options)=>inner.Validate(options);public IFreeSql CreateOrm(DatabaseOptions options)=>orm;public DbConnection CreateConnection(DatabaseOptions options)=>inner.CreateConnection(options);
        public string QuoteIdentifier(string identifier)=>inner.QuoteIdentifier(identifier);public string ParameterPlaceholder(string name)=>inner.ParameterPlaceholder(name);public string BuildSelectForUpdate(string sql)=>inner.BuildSelectForUpdate(sql);
        public ValueTask<DbTransaction> BeginReadSnapshotAsync(DbConnection connection,CancellationToken token=default){Snapshots++;return connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token);}
        public Task EnsureReadSnapshotAsync(DbTransaction transaction,CancellationToken token=default)=>throw new InvalidOperationException("离线传输不证明嵌套快照。");
    }
}
