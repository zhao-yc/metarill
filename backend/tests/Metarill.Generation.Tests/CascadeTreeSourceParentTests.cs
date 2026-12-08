using System.Globalization;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net;
using System.Text.Json;
using ClosedXML.Excel;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Data.Schema;
using Metarill.Core.Exports;
using Metarill.Runtime.Exports;
using Metarill.Runtime.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>来源父归属不改变原级联候选合同；源数据仍由标准页面范围强制隔离。</summary>
public sealed class CascadeTreeSourceParentTests
{
    /// <summary>两种父键类型均实际生成编译，不能仅移除能力提示却留下拒绝代码。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int64")]
    public async Task Parented_source_compiles_existing_scopes_and_fixed_tree_contract(string type)
    {
        var catalog=Catalog("parented",type);var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.CascadeParent");var table=model.Tables.Single(t=>t.Source.Id=="2");
        foreach(var page in table.Pages){Assert.Single(CascadeTreeReadCompilation.ForPage(model,table,page));Assert.Single(CascadeTreeWriteCompilation.ForService(model,table,page));}
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cascade-source-parent");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.CascadeParent");
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);Assert.NotNull(assembly.GetType("Example.CascadeParent.Generated.Controllers.ParentedSourcePage201Controller"));
            Assert.Equal(before,JsonSerializer.Serialize(catalog));Assert.Contains(GenerationCapabilityAudit.Collect(model),gap=>gap.Reason.Contains("CascadeTree")&&gap.Reason.Contains("完整应用"));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>独立树的整数业务节点同时作为来源固定父级时，必须读取真实业务键及其祖先。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(0,"shared")]
    [InlineData(1,"shared")]
    [InlineData(0,"project")]
    [InlineData(1,"project")]
    [InlineData(0,"ordinary","int64")]
    [InlineData(1,"ordinary","string")]
    [InlineData(0,"project","string")]
    [InlineData(1,"shared","int64")]
    public async Task Independent_numeric_tree_choice_drives_the_original_source_parent(int storage,string targetScope="ordinary",string sourceType="int32")
    {
        const string ns="Example.FixedTreeParent";
        var narrow=sourceType=="int32";
        var max=narrow?int.MaxValue:long.MaxValue;
        var maxText=max.ToString(CultureInfo.InvariantCulture);
        var overflow=narrow?"2147483648":"9223372036854775808";
        var catalog=RedundantMultiNameCacheTests.Published(NonRedundantSelfTreeTests.Catalog("fixed_tree_parent",sourceType,"int64"));
        var table=catalog.ConfigTables.Single(item=>item.Id=="2");
        table.IsRongyu=storage;
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog,"3","25",narrow?"int32":"int64");
        var targetPage=catalog.ConfigPages.Single(item=>item.Id=="301");
        if(targetScope!="ordinary")
            catalog.ConfigTables.Single(item=>item.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(targetScope=="shared")
            targetPage.WhereSql="status=1";
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.WhereSql+=" AND tree_id=@parent_id";
        page.Extra.Remove("type");
        page.IsNew=page.IsSave=page.IsExport=page.IsImport=1;
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-int32-tree-source-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor=new RuntimeActor(901,"自树来源父级",false,catalog.YzProjectId,"5");
            using var runtime=new SharedExcelReadTransport(assembly,ns,"FixedTreeParentSource",actor:actor);
            Add(51,11,null);
            Add(52,max,11);
            Add(53,max-1,12);
            Add(54,13,null,"8");
            Add(55,14,13);
            var method=runtime.GeneratedService.GetType().GetMethod("ValidateParents201Async",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            await Read(maxText,false);
            Assert.Equal(2,runtime.ReadCalls.Count(call=>call.Entity=="FixedTreeParentTree"));
            var reads=runtime.ReadCalls.Count;
            await Assert.ThrowsAsync<ArgumentException>(()=>Read("0"+maxText,false));
            await Assert.ThrowsAsync<ArgumentException>(()=>Read(overflow,false));
            await Assert.ThrowsAsync<ArgumentException>(()=>runtime.Import([new(){{"名称","越界"}}],overflow));
            await Assert.ThrowsAsync<ArgumentException>(()=>runtime.Export(new PageRequest{ParentId=overflow}));
            Assert.Equal(reads,runtime.ReadCalls.Count);
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>Read("52",false));
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>Read((max-1).ToString(CultureInfo.InvariantCulture),false));
            await runtime.Session.InTransactionAsync(async()=>
            {
                await Read(maxText,true);
                return true;
            });
            Assert.Equal(2,runtime.Reads.Count(read=>read=="lock:FixedTreeParentTree"));
            if(targetScope=="shared")await Read("14",false);
            else await Assert.ThrowsAsync<RecordParentScopeException>(()=>Read("14",false));

            async Task Read(string parent,bool locking)=>
                await (Task)method.Invoke(runtime.GeneratedService,[parent,actor,CancellationToken.None,locking])!;
            void Add(long row,long key,long? parent,string? project=null)
            {
                runtime.Add("FixedTreeParentTree",new Dictionary<string,object?>{
                    ["Id"]=row,["NodeBusinessKey"]=key,["Name"]="树节点"+key,["Status"]=1,
                    ["YzProjectId"]=long.Parse(project??catalog.YzProjectId,CultureInfo.InvariantCulture),
                    ["ParentFixedTreeParentTreeId"]=parent});
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原父详情向子页传业务文本，查询、导入校验和导出使用完整树路径。</summary>
    [Theory]
    [InlineData(0,"ordinary")]
    [InlineData(1,"ordinary")]
    [InlineData(0,"project")]
    [InlineData(1,"shared")]
    [InlineData(0,"shared",true)]
    [InlineData(1,"project",true)]
    public async Task Independent_text_tree_choice_drives_the_original_source_parent(int storage,string targetScope,bool globalExact=false)
    {
        const string ns="Example.TextTreeParent";
        const string node=" 001-A & ";
        const string root="00-Root";
        const string hiddenParent="Missing-root";
        var catalog=RedundantMultiNameCacheTests.Published(NonRedundantSelfTreeTests.Catalog("text_tree_parent","string","string"));
        var table=catalog.ConfigTables.Single(item=>item.Id=="2");
        table.IsRongyu=storage;
        if(globalExact)table.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var authorization=globalExact?NonRedundantSelfTreeTests.PublishSourceExactScope(catalog):null;
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog,"3","25","string");
        var targetPage=catalog.ConfigPages.Single(item=>item.Id=="301");
        if(targetScope!="ordinary")
            catalog.ConfigTables.Single(item=>item.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(targetScope=="shared")
            targetPage.WhereSql="status=1";
        targetPage.IsNew=targetPage.IsSave=1;
        catalog.ConfigPageColumns.Add(new(){Id="parent_business",ConfigPageId="301",ConfigColumnId="alternate_tree_key",IsShow=1,IsEdit=1});
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.WhereSql+=" AND tree_id=@parent_id";
        page.Extra.Remove("type");
        page.IsNew=page.IsSave=page.IsExport=page.IsImport=1;
        catalog.ConfigChildren.Add(JsonSerializer.SerializeToElement(new{
            id="child_tree",parentConfigPageId="301",childConfigPageId="201",childPageOpenType=2,yzProjectId=catalog.YzProjectId}));
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var child=Assert.Single(ChildrenCompilation.Compile(model));
        Assert.Equal("node_business_key",child.ParentBusinessKey?.Source.ColumnName);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-text-tree-source-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var sourceController = Assert.Single(assembly.GetTypes(), type =>
                type.GetCustomAttributes(typeof(GeneratedAgentWriteAccessAttribute), false)
                    .OfType<GeneratedAgentWriteAccessAttribute>().Any(access => access.PageId == "201"));
            var sourceAccess = Assert.Single(sourceController.GetCustomAttributes(typeof(GeneratedAgentWriteAccessAttribute), false)
                .OfType<GeneratedAgentWriteAccessAttribute>());
            Assert.True(sourceAccess.PreservesTextParentKey);
            var controllerCode = await File.ReadAllTextAsync(Path.Combine(output, "Controllers", sourceController.Name + ".g.cs"));
            Assert.Contains("parentId ??= HttpContext?.Request.Query[\"parentId\"].FirstOrDefault();", controllerCode);
            var actor=authorization?.RequireActor()??new RuntimeActor(901,"文本树来源父级",false,catalog.YzProjectId,"5");
            using var runtime=new SharedExcelReadTransport(assembly,ns,"TextTreeParentSource",actor:actor,authorization:authorization);
            Add(51,root,null);
            Add(52,node,root);
            Add(53,"broken",hiddenParent);
            Add(54,"foreign-root",null,"8");
            Add(55,"foreign-branch","foreign-root");
            var service=runtime.GeneratedService;
            var method=service.GetType().GetMethod("ValidateParents201Async",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            await Validate(node,false);
            Assert.Equal(2,runtime.ReadCalls.Count(call=>call.Entity=="TextTreeParentTree"));
            var reads=runtime.ReadCalls.Count;
            await Assert.ThrowsAsync<ArgumentException>(()=>Validate("  ",false));
            await Assert.ThrowsAsync<ArgumentException>(()=>runtime.Import([new(){{"名称","空白"}}],"  "));
            await Assert.ThrowsAsync<ArgumentException>(()=>runtime.Export(new PageRequest{ParentId="  "}));
            Assert.Equal(reads,runtime.ReadCalls.Count);
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>Validate(node.Trim(),false));
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>Validate(node.ToLowerInvariant(),false));
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>Validate("52",false));
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>Validate("broken",false));
            if(targetScope=="shared")await Validate("foreign-branch",false);
            else await Assert.ThrowsAsync<RecordParentScopeException>(()=>Validate("foreign-branch",false));
            await runtime.Session.InTransactionAsync(async()=>
            {
                await Validate(node,true);
                return true;
            });
            Assert.Equal(2,runtime.Reads.Count(read=>read=="lock:TextTreeParentTree"));
            Assert.Equal("导入成功0条数据",await runtime.Import([],node));
            if(storage==1)
            {
                AddSource(101,node,"原样命中");
                AddSource(102,node.Trim(),"空格不同");
                AddSource(103,node.ToLowerInvariant(),"大小写不同");
                if(globalExact)AddSource(104,node,"其他权限行","其他范围");
                var export=await runtime.Export(new PageRequest{ParentId=node});
                Assert.Contains("原样命中",Assert.Single(export.Rows));
            }
            else
            {
                var filters=service.GetType().GetMethod("ReadFilters201",
                    System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                var request=new PageRequest{ParentId=node};
                var bound=Assert.IsAssignableFrom<IReadOnlyList<FixedReadFilter>>(globalExact?
                    filters.Invoke(service,[request,actor,"list",true]):filters.Invoke(null,[request,actor]));
                Assert.Equal(new[]{node},Assert.IsAssignableFrom<IReadOnlyList<string>>(
                    Assert.Single(bound,filter=>filter.Field=="tree_id").Value));
                if(globalExact)
                    Assert.Equal("许可范围",Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<object?>>(
                        Assert.Single(bound,filter=>filter.Field=="scope_key").Value)));
            }

            var compiled=model.Tables.Single(item=>item.Source.Id=="2");
            var sourcePage=compiled.Pages.Single();
            var list=OriginalUniappListRenderer.Render(model,compiled,sourcePage);
            var detail=OriginalUniappDetailRenderer.Render(model,compiled,sourcePage,[]);
            Assert.Contains("this.isMissingListParent()",list);
            Assert.Contains("encodeURIComponent(this.parent_id)",detail);
            var parentDetail=OriginalUniappDetailRenderer.Render(model,
                model.Tables.Single(item=>item.Source.Id=="3"),child.Parent,[child]);
            Assert.Contains("nodeBusinessKey",parentDetail);
            Assert.Contains("isTextParentKey(value)?value",parentDetail);
            var code=await File.ReadAllTextAsync(Path.Combine(output,"Services/TextTreeParentSourceService.g.cs"));
            Assert.Contains(@"entity.TreeId = parentId!;",code);
            Assert.Contains(@"parentId!,businessKey:true",code);

            async Task Validate(string parent,bool locking)=>
                await (Task)method.Invoke(service,[parent,actor,CancellationToken.None,locking])!;
            void Add(long row,string key,string? parent,string? project=null)=>
                runtime.Add("TextTreeParentTree",new Dictionary<string,object?>{
                    ["Id"]=row,["NodeBusinessKey"]=key,["Name"]="树节点"+row,["Status"]=1,
                    ["YzProjectId"]=long.Parse(project??catalog.YzProjectId,CultureInfo.InvariantCulture),
                    ["ParentTextTreeParentTreeId"]=parent});
            void AddSource(long row,string key,string name,string exactValue="许可范围")
            {
                var values=new Dictionary<string,object?>{
                    ["Id"]=row,["TreeId"]=key,["TreeName"]="树名",["Name"]=name,
                    ["YzProjectId"]=long.Parse(catalog.YzProjectId,CultureInfo.InvariantCulture)};
                if(globalExact)values["ScopeKey"]=exactValue;
                runtime.Add("TextTreeParentSource",values);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原复选使用实际自树父节点，目标可以独立发布，也可以沿用同一父键。</summary>
    [Theory]
    [InlineData(0,"string",false)]
    [InlineData(1,"string",false)]
    [InlineData(0,"int32",false)]
    [InlineData(1,"int32",false)]
    [InlineData(0,"int64",false)]
    [InlineData(1,"int64",false)]
    [InlineData(0,"string",true)]
    [InlineData(1,"string",true)]
    [InlineData(0,"int32",true)]
    [InlineData(1,"int32",true)]
    [InlineData(0,"int64",true)]
    [InlineData(1,"int64",true)]
    [InlineData(0,"string",true,0)]
    [InlineData(1,"string",true,0)]
    [InlineData(0,"int32",true,0)]
    [InlineData(1,"int32",true,0)]
    [InlineData(0,"int64",true,0)]
    [InlineData(1,"int64",true,0)]
    public Task Checkbox_uses_the_actual_self_tree_page_parent(int storage,string keyType,bool scopedDictionary,int dictionaryStorage=1)=>
        VerifyCheckbox(storage,keyType,scopedDictionary,dictionaryStorage,"ordinary");

    /// <summary>共享树允许外项目的可见祖先，按项目发布的树逐层限制项目。</summary>
    [Theory]
    [InlineData(0,0,"string","shared")]
    [InlineData(0,1,"int32","shared")]
    [InlineData(1,0,"int64","shared")]
    [InlineData(1,1,"int32","shared")]
    [InlineData(0,0,"int32","project")]
    [InlineData(0,1,"int64","project")]
    [InlineData(1,0,"string","project")]
    [InlineData(1,1,"int64","project")]
    public Task Original_checkbox_uses_the_global_self_tree_business_parent(int storage,int dictionaryStorage,string keyType,string treeScope)=>
        VerifyCheckbox(storage,keyType,true,dictionaryStorage,treeScope);

    /// <summary>复选绑定真实账号门店，保留字典的树父范围和原 Excel 入口。</summary>
    [Theory]
    [InlineData(0,0,"string","ordinary")]
    [InlineData(1,1,"int32","ordinary")]
    [InlineData(0,1,"int64","shared")]
    [InlineData(1,0,"string","shared")]
    [InlineData(0,0,"int32","project")]
    [InlineData(1,1,"int64","project")]
    public Task Original_checkbox_verifies_the_account_scoped_self_tree_parent(int storage,int dictionaryStorage,string keyType,string treeScope)=>
        VerifyCheckbox(storage,keyType,true,dictionaryStorage,treeScope,accountScoped:true);

    /// <summary>原复选同时限制实际树父键和固定字典的角色范围。</summary>
    [Theory]
    [InlineData(0,0,"string","ordinary")]
    [InlineData(0,1,"int32","project")]
    [InlineData(1,0,"int64","shared")]
    [InlineData(1,1,"string","shared")]
    public Task Original_checkbox_verifies_exact_dictionary_and_self_tree_parent(int storage,int dictionaryStorage,string keyType,string treeScope)=>
        VerifyCheckbox(storage,keyType,true,dictionaryStorage,treeScope,exactScope:true);

    /// <summary>复选使用字典页的物理名称副本筛选，仍按实际树、项目和角色选值。</summary>
    [Theory]
    [InlineData(0,"int32","ordinary",false)]
    [InlineData(1,"string","shared",true)]
    public Task Original_checkbox_uses_stored_filter_and_self_tree_parent(int storage,string keyType,string treeScope,bool exactScope)=>
        VerifyCheckbox(storage,keyType,true,1,treeScope,exactScope:exactScope,storedFilter:true);

    /// <summary>原数据库复选的全局字典仍按实际项目和同一发布树父键读取与保存。</summary>
    [Theory]
    [InlineData(0, "int32", false)]
    [InlineData(1, "string", false)]
    [InlineData(0, "string", true)]
    [InlineData(1, "int32", true)]
    public Task Project_bound_global_checkbox_dictionary_uses_the_same_tree_parent(int storage, string keyType, bool accountScoped) =>
        VerifyCheckbox(storage, keyType, true, 0, "shared", accountScoped:accountScoped, globalDictionary:true);

    /// <summary>来源和字典分别发布为全局时，按同一个项目、业务树父键和可选账号范围处理多值记录。</summary>
    [Theory]
    [InlineData(true, 0, "int32", false)]
    [InlineData(true, 1, "string", false)]
    [InlineData(true, 0, "string", true)]
    [InlineData(true, 1, "int32", true)]
    [InlineData(false, 0, "int32", false)]
    [InlineData(false, 1, "string", false)]
    [InlineData(false, 0, "string", true)]
    [InlineData(false, 1, "int32", true)]
    public Task Global_business_source_uses_project_bound_multi_dictionary_with_same_parent(
        bool checkbox, int storage, string keyType, bool accountScoped) =>
        checkbox
            ? VerifyCheckbox(storage, keyType, true, 0, "shared", accountScoped:accountScoped, globalDictionary:true, globalSource:true)
            : VerifyMultiSelect(storage, 0, keyType, "shared", accountScoped:accountScoped, globalDictionary:true, globalSource:true);

    /// <summary>冗余字典按实际发布项目选择同一自树业务父级，继续使用原多值入口。</summary>
    [Theory]
    [InlineData(true, 0, "int32", false)]
    [InlineData(true, 1, "string", true)]
    [InlineData(false, 0, "string", true)]
    [InlineData(false, 1, "int32", false)]
    public Task Project_bound_stored_global_multi_dictionary_uses_the_same_tree_parent(
        bool checkbox,int storage,string keyType,bool accountScoped)=>
        checkbox
            ? VerifyCheckbox(storage,keyType,true,1,"shared",accountScoped:accountScoped,globalDictionary:true)
            : VerifyMultiSelect(storage,1,keyType,"shared",accountScoped:accountScoped,globalDictionary:true);

    /// <summary>来源及冗余字典各按实际发布项目和同一树父级约束原多值入口。</summary>
    [Theory]
    [InlineData(true, 0, "int32", false)]
    [InlineData(true, 1, "string", true)]
    [InlineData(false, 0, "string", true)]
    [InlineData(false, 1, "int32", false)]
    public Task Global_business_source_uses_project_bound_stored_multi_dictionary_with_same_parent(
        bool checkbox,int storage,string keyType,bool accountScoped)=>
        checkbox
            ? VerifyCheckbox(storage,keyType,true,1,"shared",accountScoped:accountScoped,globalDictionary:true,globalSource:true)
            : VerifyMultiSelect(storage,1,keyType,"shared",accountScoped:accountScoped,globalDictionary:true,globalSource:true);

    /// <summary>同父字典的项目与树父键范围和实际角色精确匹配一同生效。</summary>
    [Theory]
    [InlineData(true, 0, 0, "int32")]
    [InlineData(true, 1, 1, "string")]
    [InlineData(false, 0, 1, "string")]
    [InlineData(false, 1, 0, "int32")]
    public Task Project_bound_global_multi_dictionary_combines_role_exact_scope_and_tree_parent(
        bool checkbox,int storage,int dictionaryStorage,string keyType)=>
        checkbox
            ? VerifyCheckbox(storage,keyType,true,dictionaryStorage,"shared",exactScope:true,globalDictionary:true)
            : VerifyMultiSelect(storage,dictionaryStorage,keyType,"shared",exactScope:true,globalDictionary:true);

    /// <summary>冗余复选的备用页使用自身精确权限，并沿同一个自树父级维护缓存。</summary>
    [Theory]
    [InlineData(0,"string")]
    [InlineData(0,"int32")]
    [InlineData(0,"int64")]
    [InlineData(1,"string")]
    [InlineData(1,"int32")]
    [InlineData(1,"int64")]
    public Task Stored_checkbox_global_exact_alternate_keeps_the_same_tree_parent(int dictionaryStorage,string keyType) =>
        VerifyCheckbox(1,keyType,true,dictionaryStorage,"shared",exactScope:true,globalDictionary:true,alternateDictionary:true);

    /// <summary>非冗余复选使用全局备用页自身的项目、角色、固定筛选和自树业务父键。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int32")]
    [InlineData("int64")]
    public Task Live_checkbox_global_exact_alternate_keeps_the_same_tree_parent(string keyType) =>
        VerifyCheckbox(0,keyType,true,1,"shared",exactScope:true,globalDictionary:true,alternateDictionary:true);

    private static async Task VerifyCheckbox(int storage,string keyType,bool scopedDictionary,int dictionaryStorage,string treeScope,
        bool accountScoped=false,bool exactScope=false,bool storedFilter=false,bool globalDictionary=false,bool globalSource=false,
        bool alternateDictionary=false)
    {
        const string ns="Example.CheckboxTreeParent";
        var alternateLiveScope=alternateDictionary&&storage==0;
        var sharedTreeWithoutProject=!globalDictionary&&treeScope=="shared"&&storage==1&&dictionaryStorage==1;
        var text=keyType=="string";
        object root=text?"00-root":11L;
        object leaf=text?" 001-A & ":keyType=="int32"?int.MaxValue:long.MaxValue;
        var leafId=Convert.ToString(leaf,CultureInfo.InvariantCulture)!;
        var catalog=NonRedundantSelfTreeTests.Catalog("checkbox_tree_parent",keyType,text?"string":"int64");
        var sourceTable=catalog.ConfigTables.Single(item=>item.Id=="2");
        sourceTable.IsRongyu=storage;
        if(globalSource)ConfigureGlobalMultiSource(catalog,sourceTable);
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.WhereSql+=" AND tree_id=@parent_id";
        page.Extra.Remove("type");
        page.IsNew=page.IsSave=page.IsImport=page.IsExport=1;
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog,"3","25",keyType);
        ConfigureMultiTreeScope(catalog,treeScope,sharedTreeWithoutProject);
        if(treeScope=="project")page.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        catalog.ConfigTables.Add(new(){Id="4",TableName="checkbox_tree_parent_tag",IsRongyu=dictionaryStorage});
        if (globalDictionary)
            catalog.ConfigTables.Single(item => item.Id == "4").Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        catalog.ConfigColumns.AddRange([
            new(){Id="28",ConfigTableId="2",ColumnName="tag_ids",Name="标签",LogicalType="string",
                ColumnLength="max",LinkConfigTableId="4",ControlKind="MultiCheckBoxDatabase",
                ControlDetail="""{"tableId":"4","pageId":"401","nameField":"name"}""",
                Extra=new(){["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox")}},
            new(){Id="41",ConfigTableId="4",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="42",ConfigTableId="4",ColumnName="name",LogicalType="string"},
            new(){Id="43",ConfigTableId="4",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="44",ConfigTableId="4",ColumnName="delete_no",LogicalType="datetime"}
        ]);
        var targetPage=new PageMetadata{Id="401",ConfigTableId="4",WhereSql="yz_project_id=@current_yz_project_id"};
        catalog.ConfigPages.Add(targetPage);
        if(accountScoped)AddMultiAccountScope(catalog,page,targetPage);
        if(exactScope)AddMultiExactScope(catalog,targetPage);
        if(scopedDictionary)
        {
            var treeColumn=catalog.ConfigColumns.Single(item=>item.ConfigTableId=="2"&&item.ColumnName=="tree_id");
            catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",ColumnName="tree_id",Name="字典树节点",
                LogicalType=treeColumn.LogicalType,ColumnLength=treeColumn.ColumnLength,
                LinkConfigTableId="3",ControlKind="CascadeTree",ControlDetail=treeColumn.ControlDetail});
            targetPage.WhereSql+=" AND tree_id=@parent_id";
            // 原控件附带的父条件与目标发布页一致，由同一真实业务键绑定。
            catalog.ConfigColumns.Single(item=>item.Id=="28").ControlDetail=
                """{"tableId":"4","pageId":"401","nameField":"name","whereSql":"tree_id=@parentId"}""";
        }
        if(storedFilter)AddStoredMultiFilter(catalog,targetPage);
        catalog.ConfigPageColumns.Add(new(){Id="40142",ConfigPageId="401",ConfigColumnId="42"});
        var sourceField=new PageColumnMetadata{Id="20128",ConfigPageId="201",ConfigColumnId="28",IsShow=1,IsEdit=1,
            Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}};
        catalog.ConfigPageColumns.Add(sourceField);
        PageMetadata? alternate=null;
        if(alternateDictionary)
        {
            alternate=new(){Id="402",ConfigTableId="4",WhereSql=targetPage.WhereSql,Extra=new(targetPage.Extra)};
            catalog.ConfigPages.Add(alternate);
            catalog.ConfigPageColumns.Add(new(){Id="40242",ConfigPageId="402",ConfigColumnId="42"});
            sourceField.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"pageId":"402"}""");
            page.Extra["importMethod"]=JsonSerializer.SerializeToElement(keyType=="int64"?"OverWriteByFirstColumn":"OnlyNew");
            if(keyType=="int64")page.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
            if(alternateLiveScope)
            {
                catalog.ConfigColumns.Add(new(){Id="406",ConfigTableId="4",ColumnName="option_stage",LogicalType="int32"});
                targetPage.WhereSql+=" AND option_stage=1";
                alternate.WhereSql+=" AND option_stage=2";
            }
        }
        RedundantMultiNameCacheTests.Published(catalog);
        if(exactScope)catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
        var actor=new RuntimeActor(901,"复选来源树",false,catalog.YzProjectId,"5"){StoreId=accountScoped?TreeStore:null};
        if (globalDictionary&&dictionaryStorage==0&&!exactScope)
        {
            Assert.NotNull(MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,
                catalog.ConfigTables.Single(item => item.Id == "4"), targetPage));
            Assert.Throws<NotSupportedException>(() => NonRedundantReads.CompileScopedCheckboxLabel(
                catalog, "4", "401", "name", ["id", "name", "tree_id"], [], exact:false));
        }
        if((!globalDictionary||dictionaryStorage==0&&!exactScope)&&(treeScope!="ordinary"||accountScoped||exactScope||storedFilter))
            AssertCandidateTreePlan(NonRedundantReads.CompileScopedCheckboxLabel(catalog,"4","401","name",["id","name"],[],
                exact:exactScope&&dictionaryStorage==0),
                treeScope,accountScoped?actor:null,storedFilter);
        var model=GenerationModel.Create(catalog,ns);
        var owner=model.Tables.Single(item=>item.Source.Id=="2");
        var modelPage=owner.Pages.Single();
        var checkbox=DatabaseCheckboxCompilation.Resolve(model,owner,modelPage,owner.Columns.Single(item=>item.Source.Id=="28"));
        Assert.True(checkbox.Definition is not null,checkbox.Reason);
        Assert.True(checkbox.Definition!.SelfTreeSource);
        Assert.Equal(scopedDictionary,checkbox.Definition.SharedSelfTreeParent is not null);
        if(alternate is not null)
        {
            Assert.Equal(alternate.Id,checkbox.Definition.NameTargetPage?.Source.Id);
            Assert.NotNull(checkbox.Definition.ExactTarget);
            if(storage==1)
                Assert.Equal(targetPage.Id,GlobalMultipleRelationTarget.RequireCached(catalog,sourceTable,
                    catalog.ConfigColumns.Single(item=>item.Id=="28"),catalog.ConfigTables.Single(item=>item.Id=="4")).Page.Id);
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var list=OriginalUniappListRenderer.Render(model,owner,modelPage);
        Assert.Contains("/admin/auto/checkbox_tree_parent_source/201/findNameIdTag28",list);
        Assert.Contains("\"requiresParent\":true",list);
        if(text)Assert.Contains("\"textParent\":true",list);
        var detail=OriginalUniappDetailRenderer.Render(model,owner,modelPage,[]);
        Assert.Contains("parentId:that.parent_id",detail);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-checkbox-tree-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var authorization=new CheckboxSourceAuthorization(actor,allowTargetList:exactScope,exactScope:exactScope,
                targetPageId:alternate?.Id??targetPage.Id);
            using var runtime=new SharedExcelReadTransport(assembly,ns,"CheckboxTreeParentSource",actor:actor,authorization:authorization);
            if(accountScoped||exactScope||storedFilter)BindMultiStoreFixture(runtime,storedFilter);
            AddTree(51,root,null,treeScope=="shared"?"8":catalog.YzProjectId);
            AddTree(52,leaf,root);
            AddTree(53,text?"incomplete":13L,text?"missing":12L);
            if(treeScope=="project")AddTree(54,text?"missing":12L,null,"8");
            AddTag(71,"标签甲",catalog.YzProjectId);
            AddTag(72,globalDictionary ? "标签甲" : "其它项目标签","8");
            AddTag(73,"已删除标签",catalog.YzProjectId,deleted:true);
            if(accountScoped||exactScope)AddTag(76,"标签甲",catalog.YzProjectId,store:TreeStore+1);
            if(storedFilter)AddTag(77,"标签甲",catalog.YzProjectId);
            if(scopedDictionary)
            {
                AddTag(74,"标签甲",catalog.YzProjectId,treeKey:root);
                if(text)AddTag(75,"去掉空格的不同键",catalog.YzProjectId,treeKey:leafId.Trim());
            }
            var usesGlobalSql=alternateDictionary&&checkbox.Definition.DerivedName;
            if(usesGlobalSql)
                runtime.Transport.QueryRows=ReadGlobalCheckboxRows;
            if(alternateLiveScope)
            {
                AddTag(79,"标签甲",catalog.YzProjectId,optionStage:1);
                var existingPredicate=runtime.AdditionalFixedPredicate;
                runtime.AdditionalFixedPredicate=(type,sql,parameters)=>
                {
                    if(!sql.Contains("`option_stage`",StringComparison.Ordinal))
                        return existingPredicate?.Invoke(type,sql,parameters);
                    Assert.Equal("CheckboxTreeParentTag",type.Name);
                    var match=System.Text.RegularExpressions.Regex.Match(sql,@"^\(`option_stage`=@(?<parameter>\w+)\)$");
                    Assert.True(match.Success,sql);
                    var stage=Assert.Single(parameters);
                    Assert.Equal(match.Groups["parameter"].Value,stage.Key);
                    Assert.Equal(2,Convert.ToInt32(stage.Value,CultureInfo.InvariantCulture));
                    return row=>Equals(2,type.GetProperty("OptionStage")!.GetValue(row));
                };
            }

            var service=runtime.GeneratedService;
            if(globalSource&&storage==0)AssertGlobalMultiSourceReadScope(service,actor,leafId,text);
            var method=service.GetType().GetMethod("CheckboxOptions201_28Async")!;
            Assert.Equal("71",Assert.Single(await Read(leafId)).Id);
            Assert.Equal("71",Assert.Single(await Read(leafId,scopedDictionary?[71,72,73,74]:[71,72,73])).Id);
            Assert.Empty(await Read(leafId,[]));
            if(accountScoped||exactScope)Assert.Empty(await Read(leafId,[76]));
            if(storedFilter)Assert.Empty(await Read(leafId,[77]));
            if(alternateLiveScope)Assert.Empty(await Read(leafId,[79]));
            if(scopedDictionary)
                Assert.Equal("74",Assert.Single(await Read(Convert.ToString(root,CultureInfo.InvariantCulture)!)).Id);
            var reads=runtime.ReadCalls.Count;
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>Read("52"));
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>Read(text?"incomplete":"13"));
            await Assert.ThrowsAsync<ArgumentException>(()=>Read(" "));
            Assert.DoesNotContain(runtime.ReadCalls.Skip(reads),call=>call.Entity=="CheckboxTreeParentTag");

            var input=storage==0?"标签甲":"71";
            var imported=await runtime.Parse(new(){["标签"]=new[]{input}},leafId);
            Assert.Equal("71",Assert.Single(imported["tagIds"].EnumerateArray()).GetString());

            var entityType=assembly.GetType(ns+".Generated.Entities.CheckboxTreeParentSource",true)!;
            var entity=Activator.CreateInstance(entityType)!;
            entityType.GetProperty("Id")!.SetValue(entity,101L);
            if(accountScoped)entityType.GetProperty("StoreId")!.SetValue(entity,TreeStore);
            var parent=entityType.GetProperty("TreeId")!;
            parent.SetValue(entity,Convert.ChangeType(leaf,Nullable.GetUnderlyingType(parent.PropertyType)??parent.PropertyType,
                CultureInfo.InvariantCulture));
            entity.GetType().GetProperty("TagIds")!.SetValue(entity,"[\"71\"]");
            var validate=service.GetType().GetMethod("ValidateCheckbox201_28Async",
                System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            await runtime.Session.InTransactionAsync(async()=>
            {
                await (Task)validate.Invoke(service,[entity,actor,new HashSet<string>(),CancellationToken.None,null])!;
                return true;
            });
            Assert.Contains("lock:CheckboxTreeParentTree",runtime.Reads);
            if(usesGlobalSql)
                Assert.Contains(runtime.Transport.Commands,sql=>sql.Contains(" FROM `checkbox_tree_parent_tag` b",StringComparison.Ordinal)&&
                    (sql.Contains("FOR SHARE",StringComparison.Ordinal)||sql.Contains("FOR UPDATE",StringComparison.Ordinal)));
            else Assert.Contains("lock:CheckboxTreeParentTag",runtime.Reads);
            if(globalDictionary)await RejectTag(72);
            if(accountScoped||exactScope)await RejectTag(76);
            if(storedFilter)await RejectTag(77);
            if(alternateLiveScope)await RejectTag(79);
            if(storage==1)
            {
                Assert.Equal("标签甲",ReadExportedItem(Assert.IsType<string>(entityType.GetProperty("TagNames")!.GetValue(entity))));
                SeedMultiSource(runtime,catalog,leaf,"标签甲",accountScoped,globalSource);
                var exported=await runtime.Export(new PageRequest{ParentId=leafId});
                var column=Assert.Single(Enumerable.Range(0,exported.Headers.Count),index=>exported.Headers[index]=="标签");
                Assert.Equal("71",ReadExportedItem(Assert.IsType<string>(Assert.Single(exported.Rows)[column])));
            }
            else
            {
                var entities=Array.CreateInstance(entityType,1);
                entities.SetValue(entity,0);
                var export=service.GetType().GetMethod("ExportCheckbox201_28Async",
                    System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                var exported=await runtime.Session.InReadSnapshotAsync(()=>
                    (Task<IReadOnlyDictionary<long,string?>>)export.Invoke(service,[entities,actor,CancellationToken.None])!);
                Assert.Equal("标签甲",ReadExportedItem(Assert.IsType<string>(exported[101L])));
            }
            if(scopedDictionary)AssertSharedNamePlan(assembly,service.GetType(),storage,treeScope:treeScope,
                actor:accountScoped?actor:null,exactDictionary:exactScope,storedFilter:storedFilter,globalDictionary:globalDictionary,
                alternateLiveScope:alternateLiveScope);
            if(exactScope)
            {
                authorization.AllowExactMatches=false;
                Assert.Empty(await Read(leafId));
            }
            if(alternate is not null&&text)
            {
                alternate.WhereSql=alternateLiveScope ? "tree_id=@parent_id AND option_stage=2" : alternate.WhereSql+" AND name='不同范围'";
                var mismatch=GenerationModel.Create(catalog,ns);
                var source=mismatch.Tables.Single(table=>table.Source.Id=="2");
                var rejected=DatabaseCheckboxCompilation.Resolve(mismatch,source,Assert.Single(source.Pages),
                    source.Columns.Single(column=>column.Source.Id=="28"));
                Assert.Null(rejected.Definition);
                if(!alternateLiveScope)Assert.Contains("同一名称、同一父键及相同范围",rejected.Reason);
            }

            async Task RejectTag(long id)
            {
                entityType.GetProperty("TagIds")!.SetValue(entity,JsonSerializer.Serialize(new[]{id.ToString(CultureInfo.InvariantCulture)}));
                await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Session.InTransactionAsync(async()=>
                {
                    await (Task)validate.Invoke(service,[entity,actor,new HashSet<string>(),CancellationToken.None,null])!;
                    return true;
                }));
                entityType.GetProperty("TagIds")!.SetValue(entity,"[\"71\"]");
            }

            static string? ReadExportedItem(string cell)=>
                Assert.Single(JsonSerializer.Deserialize<JsonElement>(cell).EnumerateArray()).GetString();

            // 全局精确复选使用生成的 SQL，同时核对计数与投影取得同一项目、角色和业务父键。
            System.Data.DataTable? ReadGlobalCheckboxRows(string sql,System.Data.Common.DbParameterCollection parameters)
            {
                if(!sql.Contains(" FROM `checkbox_tree_parent_tag` b",StringComparison.Ordinal))return null;
                AssertTreeSql(sql,"shared");
                Assert.Contains("b.`delete_no` IS NULL",sql);
                Assert.Contains("b.`yz_project_id`=@project_scope_number",sql);
                Assert.Equal(actor.ProjectId,Convert.ToString(parameters["project_scope_number"].Value,CultureInfo.InvariantCulture));
                var values=parameters.Cast<System.Data.Common.DbParameter>().Select(item=>item.Value).ToArray();
                var rootId=Convert.ToString(root,CultureInfo.InvariantCulture);
                var parentId=Assert.Single(values.Select(value=>Convert.ToString(value,CultureInfo.InvariantCulture)).Distinct(),
                    value=>value==leafId||value==rootId);
                var id=parentId==leafId?71L:74L;
                var member=System.Text.RegularExpressions.Regex.Match(sql,@"b\.\x60id\x60 IN \((?<keys>@filter_\d+_\d+(?:,@filter_\d+_\d+)*)\)");
                var selected=!member.Success||member.Groups["keys"].Value.Split(',')
                    .Any(key=>Equals(id,parameters[key[1..]].Value));
                var permitted=!sql.Contains("1=0",StringComparison.Ordinal);
                if(permitted)
                {
                    Assert.Contains("b.`store_id`",sql);
                    Assert.Contains(TreeStore,values);
                }
                var rows=new System.Data.DataTable();
                if(sql.StartsWith("SELECT COUNT(*)",StringComparison.Ordinal))
                {
                    rows.Columns.Add("count",typeof(long));
                    rows.Rows.Add(selected&&permitted?1L:0L);
                }
                else
                {
                    rows.Columns.Add("id",typeof(long));
                    rows.Columns.Add("name",typeof(string));
                    if(selected&&permitted)rows.Rows.Add(id,"标签甲");
                }
                return rows;
            }

            Task<IReadOnlyList<DatabaseCheckboxOption>> Read(string parentId,long[]? selected=null)=>
                (Task<IReadOnlyList<DatabaseCheckboxOption>>)method.Invoke(service,
                    [new DatabaseCheckboxOptionsRequest(parentId,null,selected),actor,CancellationToken.None])!;
            void AddTree(long id,object key,object? parentKey,string? project=null)=>
                SeedMultiTreeNode(runtime,id,key,parentKey,sharedTreeWithoutProject?null:project??catalog.YzProjectId);
            void AddTag(long id,string name,string project,bool deleted=false,object? treeKey=null,long store=TreeStore,int optionStage=2)
            {
                var fields=new Dictionary<string,object?>{
                    ["Id"]=id,["Name"]=name,["YzProjectId"]=long.Parse(project,CultureInfo.InvariantCulture),
                    ["DeleteNo"]=deleted?new DateTime(2026,12,6):null};
                if(scopedDictionary)fields["TreeId"]=treeKey??leaf;
                if(accountScoped||exactScope)fields["StoreId"]=store;
                if(storedFilter)fields["LabelRecordTitle"]=id==77?"隐藏字典":"有效字典";
                if(alternateLiveScope)fields["OptionStage"]=optionStage;
                runtime.Add("CheckboxTreeParentTag",fields);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>全局来源的固定读取用实际项目和树父业务键，字典候选范围独立处理。</summary>
    private static void AssertGlobalMultiSourceReadScope(object service,RuntimeActor actor,string parentId,bool textKey)
    {
        const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
        var read=service.GetType().GetMethod("ReadFilters201",hidden)!;
        var filters=Assert.IsAssignableFrom<IReadOnlyList<FixedReadFilter>>(
            read.Invoke(null,[new PageRequest{ParentId=parentId},actor]));
        var project=Assert.Single(filters,filter=>filter.Field=="yz_project_id");
        Assert.Equal(FixedReadComparison.Equal,project.Comparison);
        Assert.Equal(long.Parse(actor.ProjectId,CultureInfo.InvariantCulture),Assert.IsType<long>(project.Value));
        var parent=Assert.Single(filters,filter=>filter.Field=="tree_id");
        Assert.Equal(textKey?FixedReadComparison.In:FixedReadComparison.Equal,parent.Comparison);
        if(textKey)Assert.Equal(parentId,Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<string>>(parent.Value)));
        else Assert.Equal(parentId,Convert.ToString(parent.Value,CultureInfo.InvariantCulture));
    }

    /// <summary>兼容读与冻结维护目录均比较实际父列，祖先变化进入名称副本的反查。</summary>
    private static void AssertSharedNamePlan(System.Reflection.Assembly assembly,Type service,int storage,bool checkExport=false,
        string treeScope="ordinary",RuntimeActor? actor=null,bool exactDictionary=false,bool joinedDictionary=false,
        bool alternateDictionary=false,bool storedFilter=false,bool joinedFilter=false,bool globalDictionary=false,
        bool alternateLiveScope=false)
    {
        const System.Reflection.BindingFlags instancePlan=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        const System.Reflection.BindingFlags staticPlan=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
        object read;
        if(storage==0)
        {
            read=ReadSql("ReadPlan201");
            if(checkExport)CheckSql(ReadSql("ExportReadPlan201"));
        }
        else
        {
            var catalog=assembly.GetTypes().Single(type=>type.Name=="GeneratedRelationMaintenance").GetProperty("Catalog")!.GetValue(null)!;
            var entries=(System.Collections.IDictionary)catalog.GetType().GetProperty("Plans",instancePlan)!.GetValue(catalog)!;
            var plan=entries["2"]!;
            Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
            read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
            var reverse=(System.Collections.IEnumerable)read.GetType().GetProperty("Reverse",instancePlan)!.GetValue(read)!;
            Assert.Contains(reverse.Cast<object>(),item=>
                Equals("checkbox_tree_parent_tree",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> outputs&&
                outputs.ContainsKey("tag_names")&&
                item.GetType().GetProperty("NodeKey",instancePlan)!.GetValue(item) is {} key&&
                Equals("node_business_key",key.GetType().GetProperty("Column")!.GetValue(key))&&
                Equals(treeScope=="shared"?"":"int64",key.GetType().GetProperty("ProjectType")!.GetValue(key)));
            if(globalDictionary)
                Assert.Contains(reverse.Cast<object>(),item=>
                    Equals("checkbox_tree_parent_tag",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                    item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> fields&&
                    fields.TryGetValue("tag_names",out var dependencies)&&dependencies.Contains("yz_project_id"));
            if(storedFilter)
                Assert.Contains(reverse.Cast<object>(),item=>
                    Equals("checkbox_tree_parent_tag",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                    item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> fields&&
                    fields.TryGetValue("tag_names",out var dependencies)&&dependencies.Contains("label_record_title"));
            if(joinedDictionary)
                Assert.Contains(reverse.Cast<object>(),item=>
                    Equals("checkbox_tree_parent_label",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                    item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> fields&&
                    fields.TryGetValue("tag_names",out var dependencies)&&dependencies.Contains("title"));
            if(actor is not null)
            {
                var impacted=Assert.IsAssignableFrom<IReadOnlyList<string>>(read.GetType()
                    .GetProperty("SourceDependencies",instancePlan)!.GetValue(read));
                Assert.Contains("store_id",impacted);
                var projections=Assert.IsAssignableFrom<System.Collections.IDictionary>(read.GetType()
                    .GetProperty("MultiProjections",instancePlan)!.GetValue(read));
                var projection=projections["tag_names"]!;
                var owner=projection.GetType().GetProperty("Owner")!.GetValue(projection)!;
                var fields=Assert.IsAssignableFrom<IReadOnlyList<string>>(owner.GetType().GetProperty("Fields")!.GetValue(owner));
                Assert.Contains("store_id",fields);
                var alias=Assert.IsType<string>(owner.GetType().GetProperty("Alias")!.GetValue(owner));
                var scope=Assert.IsType<string>(projection.GetType().GetProperty("TargetScope")!.GetValue(projection));
                Assert.Contains(alias+".`store_id`",scope);
                Assert.Contains(reverse.Cast<object>(),item=>
                    Equals("checkbox_tree_parent_tag",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                    item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> outputs&&
                    outputs.TryGetValue("tag_names",out var values)&&values.Contains("store_id")&&values.Contains("name"));
            }
        }
        CheckSql(read);

        object ReadSql(string name)
        {
            var plan=Assert.IsType<NonRedundantReadPlan>(service.GetField(name,staticPlan)!.GetValue(null));
            if(actor is not null)
            {
                Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor with{StoreId=null}));
                plan=plan.BindAccount(actor);
                var bound=plan.GetType().GetProperty("MySql",instancePlan)!.GetValue(plan)!;
                var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    bound.GetType().GetProperty("Constants",instancePlan)!.GetValue(bound));
                Assert.Contains(parameters.Values,value=>Equals(actor.StoreId,value));
            }
            return plan.GetType().GetProperty("MySql",instancePlan)!.GetValue(plan)!;
        }

        void CheckSql(object plan)
        {
            var sql=Assert.IsType<string>(plan.GetType().GetMethod("Expression",instancePlan)!.Invoke(plan,["tag_names"]));
            AssertTreeSql(sql,treeScope);
            Assert.Contains("BINARY CAST(multi_value.`tree_id` AS CHAR)=BINARY CAST(",sql);
            if(globalDictionary)Assert.Contains("multi_value.`yz_project_id`",sql);
            if(actor is not null)Assert.Contains("multi_value.`store_id`",sql);
            if(exactDictionary)Assert.DoesNotContain("multi_value.`store_id`",sql);
            if(joinedDictionary)Assert.Contains("LEFT JOIN `checkbox_tree_parent_label`",sql);
            if(storedFilter)AssertStoredMultiCondition(plan,sql);
            if(joinedFilter)
            {
                Assert.Matches(@"\w+\.\x60title\x60\s*=\s*@\w+",sql);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    plan.GetType().GetProperty("Constants",instancePlan)!.GetValue(plan));
                Assert.Contains("联接标签",constants.Values);
            }
            if(alternateDictionary)
            {
                Assert.Contains(".`short_title`",sql);
                Assert.DoesNotContain(".`title`",sql);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    plan.GetType().GetProperty("Constants",instancePlan)!.GetValue(plan));
                Assert.Contains(constants.Values,value=>Equals(value,93)||Equals(value,93L));
                Assert.DoesNotContain(constants.Values,value=>Equals(value,47)||Equals(value,47L));
            }
            if(alternateLiveScope)
            {
                var stage=System.Text.RegularExpressions.Regex.Match(sql,@"multi_value\.`option_stage`\s*=\s*@(?<key>\w+)");
                Assert.True(stage.Success,sql);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    plan.GetType().GetProperty("Constants",instancePlan)!.GetValue(plan));
                Assert.Equal(2,Convert.ToInt32(constants[stage.Groups["key"].Value],CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>独立候选计划必须要求原父键，并按业务键校验完整祖先链。</summary>
    private static void AssertCandidateTreePlan(NonRedundantReadPlan plan,string treeScope,RuntimeActor? actor=null,
        bool storedFilter=false)
    {
        const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        if(actor is not null)
        {
            Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor with{StoreId=null}));
            plan=plan.BindAccount(actor);
        }
        var mysql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
        Assert.Equal("tree_id",mysql.GetType().GetProperty("RequiredMultiParent",hidden)!.GetValue(mysql));
        var sql=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",hidden)!.GetValue(mysql));
        Assert.Matches(@"`?b`?\.`yz_project_id`",sql);
        if(actor is not null)
        {
            Assert.Contains("b.`store_id`",sql);
            var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                mysql.GetType().GetProperty("Constants",hidden)!.GetValue(mysql));
            Assert.Contains(parameters.Values,value=>Equals(actor.StoreId,value));
        }
        AssertTreeSql(sql,treeScope);
        if(storedFilter)AssertStoredMultiCondition(mysql,sql);
    }

    /// <summary>SQL 使用实际字典物理副本及绑定常量，避免绕到上游字典重新计算筛选值。</summary>
    private static void AssertStoredMultiCondition(object mysql,string sql)
    {
        const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        Assert.Contains(".`label_record_title`",sql);
        Assert.DoesNotContain("JOIN `single_tree_parent_label`",sql);
        var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
            mysql.GetType().GetProperty("Constants",hidden)!.GetValue(mysql));
        Assert.Contains("有效字典",parameters.Values);
    }

    private static void AssertTreeSql(string sql,string treeScope)
    {
        Assert.Contains("WITH RECURSIVE",sql);
        Assert.Contains("node_business_key",sql);
        if(treeScope=="shared")Assert.DoesNotMatch(@"\w*tree\d+_(leaf|ancestor)\.`yz_project_id`",sql);
        if(treeScope=="project")
        {
            Assert.Matches(@"\w*tree\d+_leaf\.`yz_project_id`",sql);
            Assert.Matches(@"\w*tree\d+_ancestor\.`yz_project_id`",sql);
        }
    }

    /// <summary>真正生成原弹窗、写校验、名称投影及导入服务，保留文本原值和整数位宽。</summary>
    [Theory]
    [InlineData(0,0,"string")]
    [InlineData(0,1,"string")]
    [InlineData(1,0,"string")]
    [InlineData(1,1,"string")]
    [InlineData(0,0,"int32")]
    [InlineData(0,1,"int32")]
    [InlineData(1,0,"int32")]
    [InlineData(1,1,"int32")]
    [InlineData(0,0,"int64")]
    [InlineData(0,1,"int64")]
    [InlineData(1,0,"int64")]
    [InlineData(1,1,"int64")]
    public Task Original_popup_shares_the_published_self_tree_business_parent(int sourceStorage,int targetStorage,string keyType)=>
        VerifyMultiSelect(sourceStorage,targetStorage,keyType,"ordinary");

    /// <summary>原多选弹窗、保存和 Excel 使用同一发布树，名称计划保持树的项目边界。</summary>
    [Theory]
    [InlineData(0,0,"int32","shared")]
    [InlineData(0,1,"int64","shared")]
    [InlineData(1,0,"string","shared")]
    [InlineData(1,1,"string","shared")]
    [InlineData(0,0,"int64","project")]
    [InlineData(0,1,"string","project")]
    [InlineData(1,0,"int32","project")]
    [InlineData(1,1,"int32","project")]
    public Task Original_popup_uses_the_global_self_tree_business_parent(int sourceStorage,int targetStorage,string keyType,string treeScope)=>
        VerifyMultiSelect(sourceStorage,targetStorage,keyType,treeScope);

    /// <summary>原弹窗只接受同一真实自树父键和登录门店对应的候选。</summary>
    [Theory]
    [InlineData(0,0,"int32","ordinary")]
    [InlineData(1,1,"string","ordinary")]
    [InlineData(0,1,"int64","shared")]
    [InlineData(1,0,"string","shared")]
    [InlineData(0,0,"int64","project")]
    [InlineData(1,1,"int32","project")]
    public Task Original_popup_verifies_the_account_scoped_self_tree_parent(int sourceStorage,int targetStorage,string keyType,string treeScope)=>
        VerifyMultiSelect(sourceStorage,targetStorage,keyType,treeScope,accountScoped:true);

    /// <summary>多选已选值及保存与 Excel 使用同一角色集合和业务父键。</summary>
    [Theory]
    [InlineData(0,0,"int32","ordinary")]
    [InlineData(0,1,"int64","shared")]
    [InlineData(1,0,"string","shared")]
    [InlineData(1,1,"int32","project")]
    public Task Original_popup_verifies_exact_dictionary_and_self_tree_parent(int sourceStorage,int targetStorage,string keyType,string treeScope)=>
        VerifyMultiSelect(sourceStorage,targetStorage,keyType,treeScope,exactScope:true);

    /// <summary>原多选同样复用已保存的字典筛选条件。</summary>
    [Theory]
    [InlineData(0,"int64","ordinary",true)]
    [InlineData(1,"int32","project",false)]
    public Task Original_popup_uses_stored_filter_and_self_tree_parent(int storage,string keyType,string treeScope,bool exactScope)=>
        VerifyMultiSelect(storage,1,keyType,treeScope,exactScope:exactScope,storedFilter:true);

    /// <summary>原多选的全局字典按实际项目、发布父键及可选账号条件选择和回读。</summary>
    [Theory]
    [InlineData(0, "int32", false)]
    [InlineData(1, "string", false)]
    [InlineData(0, "string", true)]
    [InlineData(1, "int32", true)]
    public Task Project_bound_global_multiselect_dictionary_uses_the_same_tree_parent(
        int sourceStorage, string keyType, bool accountScoped) =>
        VerifyMultiSelect(sourceStorage, 0, keyType, "shared", accountScoped:accountScoped, globalDictionary:true);

    /// <summary>冗余原多选可切换发布同一已存名称和同一树父范围的备用候选页。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int32")]
    [InlineData("int64")]
    public Task Stored_multiselect_alternate_dictionary_keeps_the_same_tree_parent(string keyType) =>
        VerifyMultiSelect(1, 1, keyType, "ordinary", alternateStoredDictionary:true);

    /// <summary>全局精确备用页与表级字典共用发布自树父级和名称副本。</summary>
    [Theory]
    [InlineData(0,"string")]
    [InlineData(0,"int32")]
    [InlineData(0,"int64")]
    [InlineData(1,"string")]
    [InlineData(1,"int32")]
    [InlineData(1,"int64")]
    public Task Stored_multiselect_global_exact_alternate_keeps_the_same_tree_parent(int dictionaryStorage,string keyType) =>
        VerifyMultiSelect(1,dictionaryStorage,keyType,"shared",exactScope:true,globalDictionary:true,alternateStoredDictionary:true);

    /// <summary>非冗余业务页实时读取实际备用字典的自树键及其独立固定条件。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int32")]
    [InlineData("int64")]
    public Task Live_multiselect_alternate_stored_dictionary_uses_its_own_tree_scope(string keyType) =>
        VerifyMultiSelect(0, 1, keyType, "ordinary", alternateStoredDictionary:true);

    /// <summary>非冗余原多选使用全局备用页独立发布的同一业务树父范围。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int32")]
    [InlineData("int64")]
    public Task Live_multiselect_global_exact_alternate_keeps_the_same_tree_parent(string keyType) =>
        VerifyMultiSelect(0,1,keyType,"shared",exactScope:true,globalDictionary:true,alternateStoredDictionary:true);

    private static async Task VerifyMultiSelect(int sourceStorage,int targetStorage,string keyType,string treeScope,
        bool accountScoped=false,bool exactScope=false,bool storedFilter=false,bool globalDictionary=false,bool globalSource=false,
        bool alternateStoredDictionary=false)
    {
        const string ns="Example.PopupTreeParent";
        var alternateLiveScope=alternateStoredDictionary&&sourceStorage==0;
        var alternateGlobalCache=alternateStoredDictionary&&sourceStorage==1&&globalDictionary;
        var sharedTreeWithoutProject=!globalDictionary&&treeScope=="shared"&&sourceStorage==1&&targetStorage==1;
        var text=keyType=="string";
        object root=text?"00-root":11L;
        object leaf=text?" 001-A & ":keyType=="int32"?int.MaxValue:long.MaxValue;
        var parentId=Convert.ToString(leaf,CultureInfo.InvariantCulture)!;
        var catalog=NonRedundantSelfTreeTests.Catalog("checkbox_tree_parent",keyType,text?"string":"int64");
        var sourceTable=catalog.ConfigTables.Single(item=>item.Id=="2");
        sourceTable.IsRongyu=sourceStorage;
        if(globalSource)ConfigureGlobalMultiSource(catalog,sourceTable);
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.WhereSql+=" AND tree_id=@parent_id";
        page.Extra.Remove("type");
        page.IsNew=page.IsSave=page.IsImport=page.IsExport=1;
        if(alternateStoredDictionary&&globalDictionary)
        {
            page.Extra["importMethod"]=JsonSerializer.SerializeToElement(keyType=="int64"?"OverWriteByFirstColumn":"OnlyNew");
            if(keyType=="int64")page.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        }
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog,"3","25",keyType);
        ConfigureMultiTreeScope(catalog,treeScope,sharedTreeWithoutProject);
        if(treeScope=="project")page.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        var treeColumn=catalog.ConfigColumns.Single(item=>item.Id=="25");
        catalog.ConfigTables.Add(new(){Id="4",TableName="checkbox_tree_parent_tag",IsRongyu=targetStorage});
        if (globalDictionary)
            catalog.ConfigTables.Single(item => item.Id == "4").Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        catalog.ConfigColumns.AddRange([
            new(){Id="28",ConfigTableId="2",ColumnName="tag_ids",Name="标签",LogicalType="string",ColumnLength="max",
                LinkConfigTableId="4",ControlKind="MultiSelectPage",ControlDetail="""{"pageId":"401","nameField":"name"}"""},
            new(){Id="41",ConfigTableId="4",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="42",ConfigTableId="4",ColumnName="name",Name="标签名称",LogicalType="string"},
            new(){Id="43",ConfigTableId="4",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="44",ConfigTableId="4",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="45",ConfigTableId="4",ColumnName="tree_id",LogicalType=treeColumn.LogicalType,
                ColumnLength=treeColumn.ColumnLength,LinkConfigTableId="3",ControlKind="CascadeTree",ControlDetail=treeColumn.ControlDetail}
        ]);
        var targetPage=new PageMetadata{Id="401",ConfigTableId="4",WhereSql="yz_project_id=@current_yz_project_id AND tree_id=@parent_id",
            Extra=new(){["type"]=JsonSerializer.SerializeToElement(2)}};
        catalog.ConfigPages.Add(targetPage);
        if(accountScoped)AddMultiAccountScope(catalog,page,targetPage);
        if(exactScope)AddMultiExactScope(catalog,targetPage);
        if(storedFilter)AddStoredMultiFilter(catalog,targetPage);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="40142",ConfigPageId="401",ConfigColumnId="42",IsShow=1,IsEdit=1},
            new(){Id="20128",ConfigPageId="201",ConfigColumnId="28",IsShow=1,IsEdit=1}
        ]);
        if(alternateStoredDictionary)
        {
            if(!globalDictionary)AddSingleTreeLabelCatalog(catalog,storedFilter:false);
            var pageSettings=new Dictionary<string,JsonElement>(targetPage.Extra);
            targetPage=new(){Id="402",ConfigTableId="4",WhereSql="tree_id=@parent_id AND yz_project_id=@current_yz_project_id",
                Extra=pageSettings};
            catalog.ConfigPages.Add(targetPage);
            catalog.ConfigPageColumns.Add(new(){Id="40242",ConfigPageId=targetPage.Id,ConfigColumnId="42",IsShow=1,IsEdit=1});
            catalog.ConfigPageColumns.Single(field=>field.Id=="20128").Extra["controlDetail"]=
                JsonSerializer.SerializeToElement("""{"pageId":"402"}""");
            if(alternateLiveScope)
            {
                // 同父记录分别归默认和备用字典，Excel 的同名反查必须按本页区分。
                catalog.ConfigColumns.Add(new(){Id="49",ConfigTableId="4",ColumnName="option_stage",LogicalType="int32"});
                catalog.ConfigPages.Single(item=>item.Id=="401").WhereSql+=" AND option_stage=1";
                targetPage.WhereSql+=" AND option_stage=2";
                if(keyType=="int64")page.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
            }
        }
        RedundantMultiNameCacheTests.Published(catalog);
        if(exactScope)catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
        var model=GenerationModel.Create(catalog,ns);
        var owner=model.Tables.Single(item=>item.Source.Id=="2");
        var sourcePage=owner.Pages.Single();
        var actor=new RuntimeActor(901,"同父多选",false,catalog.YzProjectId,"5"){StoreId=accountScoped?TreeStore:null};
        if (globalDictionary&&targetStorage==0&&!exactScope)
            Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileScopedMultiLabel(
                catalog,"4","401","name",["id","name","tree_id"],[]));
        if((!globalDictionary||targetStorage==0&&!exactScope)&&(treeScope!="ordinary"||accountScoped||exactScope||storedFilter))
            AssertCandidateTreePlan(exactScope&&targetStorage==0
                ?NonRedundantReads.CompileExactMultiLabel(catalog,"4","401","name",["id","name"],[])
                :NonRedundantReads.CompileScopedMultiLabel(catalog,"4","401","name",["id","name"],[]),
                treeScope,accountScoped?actor:null,storedFilter);
        var result=MultiSelectCompilation.Resolve(model,owner,sourcePage,owner.Columns.Single(item=>item.Source.Id=="28"));
        Assert.True(result.Definition is {SameParent:true,SharedSelfTreeParent:not null},result.Reason);
        Assert.Equal(targetPage.Id,result.Definition.TargetPage.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var detail=OriginalUniappDetailRenderer.Render(model,owner,sourcePage,[]);
        Assert.Contains("multiTargetParent('tagIds')",detail);
        Assert.Contains($"checkbox_tree_parent_tag-list-{targetPage.Id}.vue",detail);
        if(text)Assert.Contains(",[\"tagIds\"])",detail);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-multi-tree-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var authorization=new CheckboxSourceAuthorization(actor,allowTargetList:true,exactScope:exactScope,targetPageId:targetPage.Id);
            using var runtime=new SharedExcelReadTransport(assembly,ns,"CheckboxTreeParentSource",actor:actor,authorization:authorization);
            using var target=new SharedExcelReadTransport(assembly,ns,"CheckboxTreeParentTag",pageId:targetPage.Id,actor:actor,
                authorization:exactScope?authorization:null);
            foreach(var fixture in new[]{runtime,target})
            {
                SeedTree(fixture,51,root,null,treeScope=="shared"?"8":catalog.YzProjectId);
                SeedTree(fixture,52,leaf,root,catalog.YzProjectId);
                if(treeScope=="project")
                {
                    SeedTree(fixture,53,text?"foreign-root":12L,null,"8");
                    SeedTree(fixture,54,text?"foreign-leaf":13L,text?"foreign-root":12L,catalog.YzProjectId);
                }
                SeedTag(fixture,71,leaf);
                SeedTag(fixture,72,root);
                if(accountScoped||exactScope||storedFilter)BindMultiStoreFixture(fixture,storedFilter);
                if(accountScoped||exactScope)SeedTag(fixture,76,leaf,TreeStore+1);
                if(storedFilter)SeedTag(fixture,77,leaf);
                if(alternateLiveScope)
                {
                    SeedTag(fixture,79,leaf);
                    var existingPredicate=fixture.AdditionalFixedPredicate;
                    fixture.AdditionalFixedPredicate=(type,sql,values)=>
                    {
                        if(!sql.Contains("`option_stage`",StringComparison.Ordinal))
                            return existingPredicate?.Invoke(type,sql,values);
                        Assert.Equal("CheckboxTreeParentTag",type.Name);
                        var stage=Convert.ToInt32(Assert.Single(values).Value,CultureInfo.InvariantCulture);
                        Assert.Equal(2,stage);
                        return row=>Equals(stage,type.GetProperty("OptionStage")!.GetValue(row));
                    };
                }
                if(globalDictionary)SeedTag(fixture,78,leaf,project:"8");
            }
            var targetType=target.GeneratedService.GetType();
            const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var validateParent=targetType.GetMethod($"ValidateSelectionParents{targetPage.Id}Async",hidden)!;
            await (Task)validateParent.Invoke(target.GeneratedService,[parentId,actor,CancellationToken.None])!;
            await Assert.ThrowsAsync<RecordParentScopeException>(()=>
                (Task)validateParent.Invoke(target.GeneratedService,["52",actor,CancellationToken.None])!);
            if(treeScope=="project")
                await Assert.ThrowsAsync<RecordParentScopeException>(()=>
                    (Task)validateParent.Invoke(target.GeneratedService,[text?"foreign-leaf":"13",actor,CancellationToken.None])!);
            if(targetStorage==1)
            {
                var read=targetType.GetMethod($"SelectionSelected{targetPage.Id}Async")!;
                async Task<System.Collections.IEnumerable> Selected(params string[] ids)
                {
                    var task=(Task)read.Invoke(target.GeneratedService,[new SelectionRowsRequest{ParentId=parentId,SelectedIds=[..ids]},
                        actor,CancellationToken.None])!;
                    await task;
                    return (System.Collections.IEnumerable)task.GetType().GetProperty("Result")!.GetValue(task)!;
                }
                Assert.Single((await Selected("71")).Cast<object>());
                await Assert.ThrowsAsync<InvalidOperationException>(()=>Selected("72"));
                if(globalDictionary)
                    await Assert.ThrowsAsync<InvalidOperationException>(()=>Selected("78"));
                if(globalDictionary||alternateLiveScope)
                {
                    var count=await (Task<long>)targetType.GetMethod($"Count{targetPage.Id}Async")!.Invoke(target.GeneratedService,
                        [new PageRequest{ParentId=parentId},actor,CancellationToken.None])!;
                    Assert.Equal(1L,count);
                }
                if(accountScoped||exactScope)await Assert.ThrowsAsync<InvalidOperationException>(()=>Selected("76"));
                if(storedFilter)await Assert.ThrowsAsync<InvalidOperationException>(()=>Selected("77"));
                if(alternateLiveScope)await Assert.ThrowsAsync<InvalidOperationException>(()=>Selected("79"));
            }
            else
            {
                var readFilters=targetType.GetMethod($"ReadFilters{targetPage.Id}",hidden|System.Reflection.BindingFlags.Static)!;
                var request=new PageRequest{ParentId=parentId};
                object?[] filterArguments = (globalDictionary,exactScope) switch
                {
                    (true,true) => [request,actor,"list",true],
                    (true,false) => [request,actor,true],
                    (false,true) => [request,actor,"list"],
                    _ => [request,actor]
                };
                var filters=Assert.IsAssignableFrom<IReadOnlyList<FixedReadFilter>>(
                    readFilters.Invoke(readFilters.IsStatic?null:target.GeneratedService,filterArguments));
                if (globalDictionary)
                {
                    var candidate=Assert.IsType<NonRedundantReadPlan>(targetType.GetField($"CandidateReadPlan{targetPage.Id}",
                        hidden|System.Reflection.BindingFlags.Static)!.GetValue(null));
                    AssertCandidateTreePlan(candidate,treeScope,accountScoped?actor:null);
                    await ExerciseGlobalMultiOptionReads(target,actor,parentId,exactScope,targetPage.Id);
                }
                if(exactScope)
                {
                    var exact=Assert.Single(filters,item=>item.Field=="store_id");
                    Assert.Equal(TreeStore,Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<object?>>(exact.Value)));
                }
                var filter=Assert.Single(filters,item=>item.Field=="tree_id");
                if(text)Assert.Equal(parentId,Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<string>>(filter.Value)));
                else Assert.Equal(parentId,Convert.ToString(filter.Value,CultureInfo.InvariantCulture));
            }
            var imported=await runtime.Parse(new(){["标签"]=new[]{"同名标签"}},parentId);
            Assert.Equal("71",Assert.Single(imported["tagIds"].EnumerateArray()).GetString());
            var service=runtime.GeneratedService;
            if(globalSource&&sourceStorage==0)AssertGlobalMultiSourceReadScope(service,actor,parentId,text);
            var type=assembly.GetType(ns+".Generated.Entities.CheckboxTreeParentSource",true)!;
            var entity=Activator.CreateInstance(type)!;
            var parent=type.GetProperty("TreeId")!;
            parent.SetValue(entity,Convert.ChangeType(leaf,Nullable.GetUnderlyingType(parent.PropertyType)??parent.PropertyType,
                CultureInfo.InvariantCulture));
            var idsProperty=type.GetProperty("TagIds")!;
            var validate=service.GetType().GetMethod("ValidateMulti201_28Async",hidden)!;
            await Validate("[\"71\"]");
            if(alternateStoredDictionary&&sourceStorage==1)
            {
                var names=Assert.IsType<string>(type.GetProperty("TagNames")!.GetValue(entity));
                Assert.Equal("同名标签",Assert.Single(JsonSerializer.Deserialize<string[]>(names)!));
            }
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate("[\"72\"]"));
            if(globalDictionary)await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate("[\"78\"]"));
            if(accountScoped||exactScope)await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate("[\"76\"]"));
            if(storedFilter)await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate("[\"77\"]"));
            if(alternateLiveScope)await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate("[\"79\"]"));
            Assert.Contains("lock:CheckboxTreeParentTree",runtime.Reads);
            Assert.Contains("lock:CheckboxTreeParentTag",runtime.Reads);
            AssertSharedNamePlan(assembly,service.GetType(),sourceStorage,checkExport:true,treeScope:treeScope,
                actor:accountScoped?actor:null,exactDictionary:exactScope,storedFilter:storedFilter,globalDictionary:globalDictionary,
                alternateLiveScope:alternateLiveScope);
            if((treeScope!="ordinary"||accountScoped||alternateStoredDictionary)&&sourceStorage==1)
            {
                SeedMultiSource(runtime,catalog,leaf,"同名标签",accountScoped,globalSource);
                var exported=await runtime.Export(new PageRequest{ParentId=parentId});
                var column=Assert.Single(Enumerable.Range(0,exported.Headers.Count),index=>exported.Headers[index]=="标签");
                var cell=Assert.IsType<string>(Assert.Single(exported.Rows)[column]);
                Assert.Equal("71",Assert.Single(JsonSerializer.Deserialize<JsonElement>(cell).EnumerateArray()).GetString());
            }
            if(treeScope=="shared"&&sourceStorage==0&&targetStorage==0&&!accountScoped&&!exactScope&&!globalDictionary)
            {
                UseOtherTreeTopology(catalog,keyType);
                var mismatch=Assert.Throws<InvalidOperationException>(()=>NonRedundantReads.CompileProjectPage(
                    catalog,"2",["tag_names"],[],[],[],[new("28","201","401",true)]));
                Assert.Contains("同一全局自树父路径",mismatch.Message);
            }

            if(exactScope)
            {
                authorization.AllowExactMatches=false;
                await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate("[\"71\"]"));
                if(alternateGlobalCache&&text)
                {
                    var originalConditions=targetPage.WhereSql;
                    targetPage.WhereSql+=" AND name='不同范围'";
                    var rejected=GenerationModel.Create(catalog,ns);
                    var source=rejected.Tables.Single(item=>item.Source.Id=="2");
                    var gap=MultiSelectCompilation.Resolve(rejected,source,source.Pages.Single(),source.Columns.Single(item=>item.Source.Id=="28"));
                    Assert.Null(gap.Definition);
                    Assert.Contains("同一名称、同一父键及相同范围",gap.Reason);
                    targetPage.WhereSql=originalConditions;
                }
                if(alternateLiveScope&&globalDictionary&&text)
                {
                    var originalConditions=targetPage.WhereSql;
                    targetPage.WhereSql="tree_id=@parent_id AND option_stage=2";
                    var rejected=GenerationModel.Create(catalog,ns);
                    var source=rejected.Tables.Single(item=>item.Source.Id=="2");
                    Assert.Null(MultiSelectCompilation.Resolve(rejected,source,source.Pages.Single(),
                        source.Columns.Single(item=>item.Source.Id=="28")).Definition);
                    targetPage.WhereSql=originalConditions;
                }
                // 树选择位本身不可兼作这条物理角色范围的匹配列。
                targetPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("tree_id");
                Assert.Null(MultiTargetParentScope.CompileProjectSelfTreeMultiPage(catalog,
                    catalog.ConfigTables.Single(item=>item.Id=="4"),targetPage));
            }

            Task Validate(string ids)=>runtime.Session.InTransactionAsync(async()=>
            {
                idsProperty.SetValue(entity,ids);
                await (Task)validate.Invoke(service,[entity,actor,new HashSet<string>(),true,CancellationToken.None,null])!;
                return true;
            });
            void SeedTree(SharedExcelReadTransport fixture,long id,object value,object? parentValue,string project)=>
                SeedMultiTreeNode(fixture,id,value,parentValue,sharedTreeWithoutProject?null:project);
            void SeedTag(SharedExcelReadTransport fixture,long id,object treeKey,long store=TreeStore,string? project=null)
            {
                var fields=new Dictionary<string,object?>{
                    ["Id"]=id,["TreeId"]=treeKey,["Name"]="同名标签",["YzProjectId"]=project??catalog.YzProjectId};
                if(accountScoped||exactScope)fields["StoreId"]=store;
                if(storedFilter)fields["LabelRecordTitle"]=id==77?"隐藏字典":"有效字典";
                if(alternateLiveScope)fields["OptionStage"]=id==79?1:2;
                fixture.Add("CheckboxTreeParentTag",fields);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原分页和已选回读经过真实生成方法，离线传输核对实际 SQL 作用域与绑定参数。</summary>
    private static async Task ExerciseGlobalMultiOptionReads(SharedExcelReadTransport target, RuntimeActor actor, string parentId,
        bool exactRole=false,string pageId="401")
    {
        target.Transport.QueryRows=(sql,parameters)=>
        {
            if(!sql.Contains(" FROM `checkbox_tree_parent_tag` b",StringComparison.Ordinal))return null;
            AssertTreeSql(sql,"shared");
            Assert.Contains("b.\x60yz_project_id\x60=@project_scope_number",sql);
            var values=parameters.Cast<System.Data.Common.DbParameter>().Select(parameter=>parameter.Value).ToArray();
            Assert.Equal(actor.ProjectId,Convert.ToString(parameters["project_scope_number"].Value,CultureInfo.InvariantCulture));
            Assert.Contains(values,value=>Convert.ToString(value,CultureInfo.InvariantCulture)==parentId);
            var scopedStore=exactRole?TreeStore:actor.StoreId;
            if(scopedStore is {} store)
            {
                Assert.Contains("b.\x60store_id\x60",sql);
                Assert.Contains(values,value=>Equals(store,value));
            }
            var rows=new System.Data.DataTable();
            if(sql.StartsWith("SELECT COUNT(*)",StringComparison.Ordinal))
            {
                rows.Columns.Add("count",typeof(long));
                rows.Rows.Add(1L);
            }
            else
            {
                rows.Columns.Add("id",typeof(long));
                rows.Columns.Add("name",typeof(string));
                if(!values.Contains(78L))rows.Rows.Add(71L,"同名标签");
            }
            return rows;
        };

        var generated=target.GeneratedService;
        var type=generated.GetType();
        var paged=(Task)type.GetMethod($"Page{pageId}Async")!.Invoke(generated,
            [new PageRequest { ParentId=parentId, PageNo=1, PageSize=10 },actor,CancellationToken.None])!;
        await paged;
        var page=paged.GetType().GetProperty("Result")!.GetValue(paged)!;
        Assert.Single(Assert.IsAssignableFrom<System.Collections.IEnumerable>(
            page.GetType().GetProperty("Records")!.GetValue(page)).Cast<object>());
        var selected=Assert.Single((await Selected("71",parentId)).Cast<object>());
        Assert.Equal(71L,selected.GetType().GetProperty("Id")!.GetValue(selected));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Selected("78",parentId));
        var commands=target.Transport.Commands.Count;
        await Assert.ThrowsAsync<RecordParentScopeException>(()=>Selected("71","52"));
        Assert.Equal(commands,target.Transport.Commands.Count);

        async Task<System.Collections.IEnumerable> Selected(string id,string key)
        {
            var task=(Task)type.GetMethod($"SelectionSelected{pageId}Async")!.Invoke(generated,
                [new SelectionRowsRequest { ParentId=key, SelectedIds=[id] },actor,CancellationToken.None])!;
            await task;
            return Assert.IsAssignableFrom<System.Collections.IEnumerable>(task.GetType().GetProperty("Result")!.GetValue(task));
        }
    }

    /// <summary>非冗余字典的固定名称条件沿实际联接和自树父键执行。</summary>
    [Theory]
    [InlineData(false,0,"int32","ordinary")]
    [InlineData(true,1,"string","shared")]
    [InlineData(true,0,"int64","project",true)]
    public Task Original_multi_choice_uses_joined_filter_and_self_tree_parent(bool checkbox,int storage,string keyType,string treeScope,
        bool physicalName=false)=>
        Derived_dictionary_names_use_the_shared_self_tree_parent(checkbox,storage,keyType,treeScope,exactScope:false,
            joinedFilter:true,physicalName:physicalName);

    /// <summary>从真实联接终点取名称，同时用实际发布树约束候选、保存和 Excel。</summary>
    [Theory]
    [InlineData(false,0,"int32","ordinary",false)]
    [InlineData(false,1,"string","shared",false)]
    [InlineData(false,0,"int64","project",true)]
    [InlineData(false,1,"string","project",true)]
    [InlineData(true,0,"string","ordinary",false)]
    [InlineData(true,1,"int64","shared",true)]
    [InlineData(true,0,"string","project",true)]
    [InlineData(true,1,"int32","project",false)]
    [InlineData(false,0,"string","shared",false,true)]
    [InlineData(false,0,"int32","project",true,true)]
    [InlineData(true,0,"int64","ordinary",false,true)]
    [InlineData(true,0,"string","project",true,true)]
    public async Task Derived_dictionary_names_use_the_shared_self_tree_parent(bool checkbox,int storage,string keyType,
        string treeScope,bool exactScope,bool pageOverride=false,bool joinedFilter=false,bool physicalName=false)
    {
        const string ns="Example.DerivedSelfTreeParent";
        const string label="联接标签";
        var text=keyType=="string";
        object root=text?"00-root":11L;
        object leaf=text?" 001-A & ":keyType=="int32"?int.MaxValue:long.MaxValue;
        var parentId=Convert.ToString(leaf,CultureInfo.InvariantCulture)!;
        var catalog=NonRedundantSelfTreeTests.Catalog("checkbox_tree_parent",keyType,text?"string":"int64");
        catalog.ConfigTables.Single(item=>item.Id=="2").IsRongyu=storage;
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.WhereSql+=" AND tree_id=@parent_id";
        page.Extra.Remove("type");
        page.IsNew=page.IsSave=page.IsImport=page.IsExport=1;
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog,"3","25",keyType);
        ConfigureMultiTreeScope(catalog,treeScope);
        var tree=catalog.ConfigColumns.Single(item=>item.Id=="25");
        catalog.ConfigTables.AddRange([
            new(){Id="4",TableName="checkbox_tree_parent_tag",IsRongyu=0},
            new(){Id="5",TableName="checkbox_tree_parent_label",IsRongyu=1}
        ]);
        catalog.ConfigColumns.AddRange([
            new(){Id="28",ConfigTableId="2",ColumnName="tag_ids",Name="标签",LogicalType="string",ColumnLength="max",
                LinkConfigTableId="4",ControlKind=checkbox?"MultiCheckBoxDatabase":"MultiSelectPage",
                ControlDetail="""{"pageId":"401","nameField":"name"}"""},
            new(){Id="41",ConfigTableId="4",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="42",ConfigTableId="4",ColumnName="name",LogicalType="string",Extra=new(){
                ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                ["columnFullName"]=JsonSerializer.SerializeToElement("label_record.title")}},
            new(){Id="43",ConfigTableId="4",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="44",ConfigTableId="4",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="45",ConfigTableId="4",ColumnName="tree_id",LogicalType=tree.LogicalType,
                ColumnLength=tree.ColumnLength,LinkConfigTableId="3",ControlKind="CascadeTree",ControlDetail=tree.ControlDetail},
            new(){Id="47",ConfigTableId="4",ColumnName="label_record_id",LogicalType="int64",LinkConfigTableId="5",
                ControlKind="List",ControlDetail="""{"tableId":"5","pageId":"501","nameField":"title"}"""},
            new(){Id="51",ConfigTableId="5",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="52",ConfigTableId="5",ColumnName="title",LogicalType="string"},
            new(){Id="53",ConfigTableId="5",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="54",ConfigTableId="5",ColumnName="delete_no",LogicalType="datetime"}
        ]);
        var dictionary=new PageMetadata{Id="401",ConfigTableId="4",WhereSql="yz_project_id=@current_yz_project_id AND tree_id=@parent_id"};
        if(!checkbox)dictionary.Extra["type"]=JsonSerializer.SerializeToElement(2);
        if(physicalName)
        {
            var joined=catalog.ConfigColumns.Single(column=>column.Id=="42");
            joined.Id="48";
            joined.ColumnName="label_record_title";
            catalog.ConfigColumns.Add(new(){Id="42",ConfigTableId="4",ColumnName="name",LogicalType="string"});
        }
        if(joinedFilter)dictionary.WhereSql+=physicalName?" AND label_record_title='联接标签'":" AND name='联接标签'";
        catalog.ConfigPages.AddRange([dictionary,new(){Id="501",ConfigTableId="5",WhereSql="yz_project_id=@current_yz_project_id"}]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="40142",ConfigPageId="401",ConfigColumnId="42",IsShow=1},
            new(){Id="40147",ConfigPageId="401",ConfigColumnId="47",IsShow=1},
            new(){Id="50152",ConfigPageId="501",ConfigColumnId="52",IsShow=1},
            new(){Id="20128",ConfigPageId="201",ConfigColumnId="28",IsShow=1,IsEdit=1}
        ]);
        if(pageOverride)
            dictionary=AddAlternateTreeDictionary(catalog,dictionary);
        if(exactScope)AddMultiExactScope(catalog,dictionary);
        RedundantMultiNameCacheTests.Published(catalog);
        if(exactScope)catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");

        var model=GenerationModel.Create(catalog,ns);
        var source=model.Tables.Single(item=>item.Source.Id=="2");
        var sourcePage=source.Pages.Single();
        var column=source.Columns.Single(item=>item.Source.Id=="28");
        if(checkbox)
        {
            var compiled=DatabaseCheckboxCompilation.Resolve(model,source,sourcePage,column);
            Assert.True(compiled.Definition is {DerivedName:true,SharedSelfTreeParent:not null},compiled.Reason);
        }
        else
        {
            var compiled=MultiSelectCompilation.Resolve(model,source,sourcePage,column);
            Assert.True(compiled.Definition is {SharedSelfTreeParent:not null},compiled.Reason);
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-derived-tree-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor=new RuntimeActor(901,"派生名称同父",false,catalog.YzProjectId,"5");
            using var runtime=new SharedExcelReadTransport(assembly,ns,"CheckboxTreeParentSource",actor:actor,
                authorization:new CheckboxSourceAuthorization(actor,allowTargetList:true,exactScope:exactScope,
                    targetPageId:dictionary.Id));
            if(pageOverride)
            {
                // 生成的复选先建立同一候选作用域，替身也核对实际绑定的字典槽位。
                runtime.AdditionalFixedPredicate=(type,sql,values)=>
                {
                    var match=System.Text.RegularExpressions.Regex.Match(sql,@"^\(`dictionary_slot`=@(?<key>\w+)\)$");
                    if(!match.Success)return null;
                    Assert.Equal("CheckboxTreeParentTag",type.Name);
                    Assert.Equal(93,Convert.ToInt32(values[match.Groups["key"].Value],CultureInfo.InvariantCulture));
                    return row=>Equals(93,type.GetProperty("DictionarySlot")!.GetValue(row));
                };
            }
            SeedMultiTreeNode(runtime,51,root,null,treeScope=="shared"?"8":catalog.YzProjectId);
            SeedMultiTreeNode(runtime,52,leaf,root,catalog.YzProjectId);
            var readNames=0;
            var lockedNames=0;
            runtime.Transport.QueryRows=(sql,parameters)=>ReadDictionary(sql,parameters,validateTreeSql:true);

            System.Data.DataTable? ReadDictionary(string sql,System.Data.Common.DbParameterCollection parameters,bool validateTreeSql)
            {
                if(!sql.Contains(" FROM `checkbox_tree_parent_tag` b",StringComparison.Ordinal))
                    return null;
                var join=System.Text.RegularExpressions.Regex.Match(sql,@"LEFT JOIN \x60checkbox_tree_parent_label\x60 (?<alias>\w+) ON");
                Assert.True(join.Success,sql);
                var alias=join.Groups["alias"].Value;
                Assert.Contains(alias+".`yz_project_id`",sql);
                Assert.Contains(alias+".`delete_no` IS NULL",sql);
                if(validateTreeSql)AssertTreeSql(sql,treeScope);
                if(text)Assert.Matches(@"BINARY\s*\(b\.\x60tree_id\x60\)\s*=\s*BINARY\s*@",sql);
                else Assert.Matches(@"b\.\x60tree_id\x60\s*=\s*@",sql);
                var values=parameters.Cast<System.Data.Common.DbParameter>().Select(parameter=>parameter.Value).ToArray();
                Assert.Contains(values,value=>Convert.ToString(value,CultureInfo.InvariantCulture)==parentId);
                if(exactScope)Assert.Contains(TreeStore,values);
                if(joinedFilter)
                {
                    var condition=System.Text.RegularExpressions.Regex.Match(sql,
                        $@"\b{alias}\.\x60title\x60\s*=\s*@(?<key>\w+)");
                    Assert.True(condition.Success,sql);
                    Assert.Contains(parameters.Cast<System.Data.Common.DbParameter>(),parameter=>
                        parameter.ParameterName.TrimStart('@')==condition.Groups["key"].Value&&Equals(label,parameter.Value));
                }
                if(pageOverride)
                {
                    if(!sql.StartsWith("SELECT COUNT(*)",StringComparison.Ordinal))
                        Assert.Contains(alias+".`short_title`",sql);
                    Assert.DoesNotContain(alias+".`title`",sql);
                    Assert.Contains(values,value=>Equals(value,93)||Equals(value,93L));
                    Assert.DoesNotContain(values,value=>Equals(value,47)||Equals(value,47L));
                }
                readNames++;
                if(sql.Contains("FOR UPDATE",StringComparison.Ordinal)||sql.Contains("FOR SHARE",StringComparison.Ordinal))
                {
                    Assert.NotNull(runtime.Session.CurrentTransaction);
                    lockedNames++;
                }
                var denied=values.Any(value=>Equals(value,76L));
                var rows=new System.Data.DataTable();
                if(sql.StartsWith("SELECT COUNT(*)",StringComparison.Ordinal))
                {
                    rows.Columns.Add("count",typeof(long));
                    rows.Rows.Add(denied?0L:1L);
                }
                else if(validateTreeSql)
                {
                    rows.Columns.Add("id",typeof(long));
                    var displayColumn=pageOverride&&checkbox?"short_name":"name";
                    if(pageOverride&&checkbox)Assert.Contains(" AS `short_name`",sql);
                    rows.Columns.Add(displayColumn,typeof(string));
                    if(!denied)rows.Rows.Add(71L,label);
                }
                else
                {
                    // 目标原页面的回显投影比源字段名称反查更宽，按本次 SQL 实际选择列返回样本。
                    var projection=sql[..sql.IndexOf(" FROM `checkbox_tree_parent_tag` b",StringComparison.Ordinal)];
                    var fields=System.Text.RegularExpressions.Regex.Matches(projection,@" AS \x60(?<field>\w+)\x60");
                    var valuesForRow=new List<object>();
                    foreach(System.Text.RegularExpressions.Match field in fields)
                    {
                        var columnName=field.Groups["field"].Value;
                        object value=columnName switch
                        {
                            "id"=>71L,
                            "label_record_id"=>81L,
                            "name" or "label_record_title" or "label_record_id_name"=>label,
                            _=>throw new InvalidOperationException("原多选回读出现未声明的夹具列："+columnName)
                        };
                        rows.Columns.Add(columnName,value.GetType());
                        valuesForRow.Add(value);
                    }
                    if(!denied)rows.Rows.Add(valuesForRow.ToArray());
                }
                return rows;
            }

            var service=runtime.GeneratedService;
            if(checkbox)
            {
                var options=service.GetType().GetMethod("CheckboxOptions201_28Async")!;
                var read=(Task<IReadOnlyList<DatabaseCheckboxOption>>)options.Invoke(service,
                    [new DatabaseCheckboxOptionsRequest(parentId,null,[71]),actor,CancellationToken.None])!;
                var selected=Assert.Single(await read);
                Assert.Equal("71",selected.Id);
                Assert.Equal(label,selected.Name);
            }
            if(joinedFilter&&!checkbox)
            {
                using var target=new SharedExcelReadTransport(assembly,ns,"CheckboxTreeParentTag",pageId:"401",actor:actor);
                SeedMultiTreeNode(target,51,root,null,catalog.YzProjectId);
                SeedMultiTreeNode(target,52,leaf,root,catalog.YzProjectId);
                // 原弹窗先验证并读取真实父树，再根据同一个父键和字典条件回读已选项。
                target.Transport.QueryRows=(sql,parameters)=>ReadDictionary(sql,parameters,validateTreeSql:false);
                var selected=target.GeneratedService.GetType().GetMethod("SelectionSelected401Async")!;
                async Task<System.Collections.IEnumerable> ReadSelected(string id,string requestedParent)
                {
                    var read=(Task)selected.Invoke(target.GeneratedService,
                        [new SelectionRowsRequest{ParentId=requestedParent,SelectedIds=[id]},actor,CancellationToken.None])!;
                    await read;
                    return (System.Collections.IEnumerable)read.GetType().GetProperty("Result")!.GetValue(read)!;
                }
                Assert.Single((await ReadSelected("71",parentId)).Cast<object>());
                Assert.Contains(target.ReadCalls,call=>call.Entity=="CheckboxTreeParentTree");
                await Assert.ThrowsAsync<InvalidOperationException>(()=>ReadSelected("76",parentId));
                var reads=readNames;
                await Assert.ThrowsAsync<RecordParentScopeException>(()=>ReadSelected("71","52"));
                Assert.Equal(reads,readNames);
            }
            var imported=await runtime.Parse(new(){["标签"]=new[]{checkbox&&storage==1?"71":label}},parentId);
            Assert.Equal("71",Assert.Single(imported["tagIds"].EnumerateArray()).GetString());

            var entityType=assembly.GetType(ns+".Generated.Entities.CheckboxTreeParentSource",true)!;
            var entity=Activator.CreateInstance(entityType)!;
            var parent=entityType.GetProperty("TreeId")!;
            parent.SetValue(entity,Convert.ChangeType(leaf,Nullable.GetUnderlyingType(parent.PropertyType)??parent.PropertyType,
                CultureInfo.InvariantCulture));
            const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var validate=service.GetType().GetMethod((checkbox?"ValidateCheckbox":"ValidateMulti")+"201_28Async",hidden)!;
            await Validate("[\"71\"]");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate("[\"76\"]"));
            if(storage==1)
            {
                var saved=Assert.IsType<string>(entityType.GetProperty("TagNames")!.GetValue(entity));
                Assert.Equal(label,Assert.Single(JsonSerializer.Deserialize<JsonElement>(saved).EnumerateArray()).GetString());
                SeedMultiSource(runtime,catalog,leaf,label,false);
                var exported=await runtime.Export(new PageRequest{ParentId=parentId});
                var columnIndex=Assert.Single(Enumerable.Range(0,exported.Headers.Count),index=>exported.Headers[index]=="标签");
                var cell=Assert.IsType<string>(Assert.Single(exported.Rows)[columnIndex]);
                Assert.Equal("71",Assert.Single(JsonSerializer.Deserialize<JsonElement>(cell).EnumerateArray()).GetString());
            }
            if(checkbox&&(pageOverride||joinedFilter&&storage==0))
            {
                // 实际复选名称导出还会按原名反查，证明工作簿再次导入能还原同一个 ID。
                var export=service.GetType().GetMethod("ExportCheckbox201_28Async",hidden)!;
                entityType.GetProperty("Id")!.SetValue(entity,101L);
                entityType.GetProperty("TagIds")!.SetValue(entity,"[\"71\"]");
                var entities=Array.CreateInstance(entityType,1);
                entities.SetValue(entity,0);
                var exported=await runtime.Session.InTransactionAsync(async()=>
                    await (Task<IReadOnlyDictionary<long,string?>>)export.Invoke(service,
                        export.GetParameters().Length==4
                            ?[entities,actor,parentId,CancellationToken.None]
                            :[entities,actor,CancellationToken.None])!);
                Assert.Equal(label,Assert.Single(JsonSerializer.Deserialize<string[]>(exported[101L]!)!));
            }
            Assert.True(readNames>=3);
            Assert.True(lockedNames>=2);
            AssertSharedNamePlan(assembly,service.GetType(),storage,checkExport:!checkbox,treeScope:treeScope,
                exactDictionary:exactScope,joinedDictionary:true,alternateDictionary:pageOverride,joinedFilter:joinedFilter);

            Task Validate(string ids)=>runtime.Session.InTransactionAsync(async()=>
            {
                entityType.GetProperty("TagIds")!.SetValue(entity,ids);
                await (Task)validate.Invoke(service,checkbox
                    ?[entity,actor,new HashSet<string>(),CancellationToken.None,null]
                    :[entity,actor,new HashSet<string>(),true,CancellationToken.None,null])!;
                return true;
            });
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>备用字典复用自树父列，单独发布自己的联接简称和固定过滤。</summary>
    private static PageMetadata AddAlternateTreeDictionary(MetadataCatalog catalog,PageMetadata dictionary)
    {
        catalog.ConfigColumns.AddRange([
            new(){Id="48",ConfigTableId="4",ColumnName="dictionary_slot",LogicalType="int32"},
            new(){Id="49",ConfigTableId="4",ColumnName="short_name",LogicalType="string",Extra=new(){
                ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                ["columnFullName"]=JsonSerializer.SerializeToElement("label_record.short_title")}},
            new(){Id="55",ConfigTableId="5",ColumnName="short_title",LogicalType="string"}
        ]);
        var alternate=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(dictionary))!;
        alternate.Id="402";
        alternate.WhereSql+=" AND dictionary_slot=93";
        dictionary.WhereSql+=" AND dictionary_slot=47";
        catalog.ConfigPages.Add(alternate);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="40249",ConfigPageId="402",ConfigColumnId="49",IsShow=1},
            new(){Id="40247",ConfigPageId="402",ConfigColumnId="47",IsShow=1},
            new(){Id="50155",ConfigPageId="501",ConfigColumnId="55",IsShow=1}
        ]);
        catalog.ConfigPageColumns.Single(item=>item.Id=="20128").Extra["controlDetail"]=
            JsonSerializer.SerializeToElement("""{"pageId":"402","nameField":"short_name"}""");
        return alternate;
    }

    private const long TreeStore=9007199254740997;

    /// <summary>来源和字典通过各自的物理字段读取同一登录账号属性。</summary>
    private static void AddMultiAccountScope(MetadataCatalog catalog,PageMetadata source,PageMetadata target)
    {
        source.WhereSql+=" AND store_id=@current_store_id";
        target.WhereSql+=" AND store_id=@current_store_id";
        catalog.ConfigColumns.Add(new(){Id="30",ConfigTableId=source.ConfigTableId,ColumnName="store_id",LogicalType="int64"});
        catalog.ConfigColumns.Add(new(){Id="46",ConfigTableId=target.ConfigTableId,ColumnName="store_id",LogicalType="int64"});
    }

    /// <summary>原字典页在固定条件中使用已落库的联接名称副本。</summary>
    private static void AddStoredMultiFilter(MetadataCatalog catalog,PageMetadata targetPage)
    {
        AddSingleTreeLabelCatalog(catalog,storedFilter:true);
        targetPage.WhereSql+=" AND label_record_title='有效字典'";
    }

    /// <summary>字典使用角色精确范围，同时保留来源页已有权限。</summary>
    private static void AddMultiExactScope(MetadataCatalog catalog,PageMetadata target)
    {
        target.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("store_id");
        catalog.ConfigColumns.Add(new(){Id="46",ConfigTableId=target.ConfigTableId,ColumnName="store_id",LogicalType="int64"});
    }

    /// <summary>替身解释本夹具的门店范围与已存名称条件，核对绑定类型及精度。</summary>
    private static void BindMultiStoreFixture(SharedExcelReadTransport runtime,bool storedFilter=false)
    {
        runtime.AdditionalFixedPredicate=(type,sql,values)=>
        {
            if(sql=="1=0")
            {
                Assert.Empty(values);
                return _=>false;
            }
            if(storedFilter&&sql.Contains("`label_record_title`",StringComparison.Ordinal))
            {
                Assert.Equal("CheckboxTreeParentTag",type.Name);
                Assert.Equal("有效字典",Assert.Single(values).Value);
                return row=>Equals("有效字典",type.GetProperty("LabelRecordTitle")!.GetValue(row));
            }
            var match=System.Text.RegularExpressions.Regex.Match(sql,@"^\s*\(*\x60store_id\x60\s*(?:=\s*@(?<key>\w+)|IN\s*\(\s*@(?<key>\w+)\s*\))\)*\s*$");
            if(!match.Success)return null;
            Assert.Contains(type.Name,new[]{"CheckboxTreeParentSource","CheckboxTreeParentTag"});
            Assert.Single(values);
            var store=Assert.IsType<long>(values[match.Groups["key"].Value]);
            Assert.Equal(TreeStore,store);
            var column=type.GetProperty("StoreId")!;
            return row=>Equals(store,column.GetValue(row));
        };
    }

    /// <summary>全局冗余来源沿用显式物理名称副本，非冗余来源继续由控件生成实时名称。</summary>
    private static void ConfigureGlobalMultiSource(MetadataCatalog catalog,TableMetadata source)
    {
        source.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(source.IsRongyu!=1)return;
        catalog.ConfigColumns.Add(new(){Id="29",ConfigTableId=source.Id,ColumnName="tag_names",Name="标签名称",
            LogicalType="string",ColumnLength="max",Extra=new(){
                ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                ["columnFullName"]=JsonSerializer.SerializeToElement("tag.name")}});
        catalog.ConfigPageColumns.Add(new(){Id="20129",ConfigPageId="201",ConfigColumnId="29",IsShow=1});
    }

    private static void SeedMultiSource(SharedExcelReadTransport runtime,MetadataCatalog catalog,object leaf,string label,bool accountScoped,
        bool includeForeignProject=false)
    {
        var fields=new Dictionary<string,object?>{
            ["Id"]=101L,["Name"]="有效来源",["TreeId"]=leaf,["TreeName"]="叶节点",["TagIds"]="[\"71\"]",
            ["TagNames"]=JsonSerializer.Serialize(new[]{label}),["YzProjectId"]=catalog.YzProjectId};
        if(accountScoped)fields["StoreId"]=TreeStore;
        runtime.Add("CheckboxTreeParentSource",fields);
        if(accountScoped)
        {
            fields["Id"]=102L;
            fields["StoreId"]=TreeStore+1;
            runtime.Add("CheckboxTreeParentSource",fields);
        }
        if(includeForeignProject)
        {
            fields["Id"]=103L;
            fields["YzProjectId"]="8";
            if(accountScoped)fields["StoreId"]=TreeStore;
            runtime.Add("CheckboxTreeParentSource",fields);
        }
    }

    /// <summary>只有树是全局表，来源与多值字典仍属于自己的项目。</summary>
    private static void ConfigureMultiTreeScope(MetadataCatalog catalog,string treeScope,bool withoutProject=false)
    {
        if(treeScope=="ordinary")return;
        catalog.ConfigTables.Single(item=>item.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(treeScope=="shared")catalog.ConfigPages.Single(item=>item.Id=="301").WhereSql="status=1";
        if(!withoutProject)return;
        var project=catalog.ConfigColumns.Single(item=>item.ConfigTableId=="3"&&item.ColumnName=="yz_project_id");
        catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigColumnId==project.Id);
        catalog.ConfigColumns.Remove(project);
    }

    private static void SeedMultiTreeNode(SharedExcelReadTransport fixture,long id,object key,object? parent,string? project)
    {
        var fields=new Dictionary<string,object?>{
            ["Id"]=id,["NodeBusinessKey"]=key,["Name"]="树节点"+id,["Status"]=1,["ParentCheckboxTreeParentTreeId"]=parent};
        if(project is not null)fields["YzProjectId"]=project;
        fixture.Add("CheckboxTreeParentTree",fields);
    }

    /// <summary>保持节点业务键及发布页，单独变更字典的祖先列。</summary>
    private static void UseOtherTreeTopology(MetadataCatalog catalog,string keyType)
    {
        catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",ColumnName="other_parent_id",
            LogicalType=keyType,LinkConfigTableId="3",YzProjectId=catalog.YzProjectId});
        catalog.ConfigPageColumns.Add(new(){Id="30138",ConfigPageId="301",ConfigColumnId="38",
            IsShow=1,YzProjectId=catalog.YzProjectId});
        var targetTree=catalog.ConfigColumns.Single(column=>column.Id=="45");
        var definition=System.Text.Json.Nodes.JsonNode.Parse(targetTree.ControlDetail)!;
        definition["selfTree"]!["parentField"]="other_parent_id";
        targetTree.ControlDetail=definition.ToJsonString();
    }

    /// <summary>原下拉与选档共用树的业务键。真实生成后的父节点、保存外键和 Excel 反查须一致。</summary>
    [Theory]
    [InlineData(0,0,"string","List",false)]
    [InlineData(0,1,"int32","List",false)]
    [InlineData(1,0,"int64","List",false)]
    [InlineData(1,1,"string","List",false)]
    [InlineData(0,0,"int32","SelectPage",false)]
    [InlineData(0,1,"int64","SelectPage",false)]
    [InlineData(1,0,"string","SelectPage",false)]
    [InlineData(1,1,"string","SelectPage",false)]
    [InlineData(0,0,"string","List",true)]
    [InlineData(0,1,"int32","List",true)]
    [InlineData(1,0,"int64","List",true)]
    [InlineData(1,1,"string","List",true)]
    [InlineData(0,0,"int32","SelectPage",true)]
    [InlineData(0,1,"int64","SelectPage",true)]
    [InlineData(1,0,"string","SelectPage",true)]
    [InlineData(1,1,"string","SelectPage",true)]
    public Task Original_single_choice_uses_the_shared_self_tree_business_parent(
        int sourceStorage,int targetStorage,string keyType,string control,bool accountScoped)=>
        VerifySingleChoice(sourceStorage,targetStorage,keyType,control,accountScoped,"ordinary");

    /// <summary>全局共享与按项目发布的树共用原关系入口，查询和名称计划都保留真实树范围。</summary>
    [Theory]
    [InlineData(0,0,"string","List",false,"shared")]
    [InlineData(0,1,"int32","SelectPage",true,"shared")]
    [InlineData(1,0,"int64","List",false,"shared")]
    [InlineData(1,1,"string","SelectPage",true,"shared")]
    [InlineData(0,0,"int32","SelectPage",false,"project")]
    [InlineData(0,1,"int64","List",true,"project")]
    [InlineData(1,0,"string","SelectPage",true,"project")]
    [InlineData(1,1,"string","List",false,"project")]
    public Task Original_single_choice_verifies_the_global_self_tree_business_parent(
        int sourceStorage,int targetStorage,string keyType,string control,bool accountScoped,string treeScope)=>
        VerifySingleChoice(sourceStorage,targetStorage,keyType,control,accountScoped,treeScope);

    /// <summary>实际单值字典的角色范围与来源发布树的业务键同时生效。</summary>
    [Theory]
    [InlineData(0,0,"string","List","shared")]
    [InlineData(0,1,"int32","SelectPage","project")]
    [InlineData(1,0,"int64","SelectPage","shared")]
    [InlineData(1,1,"string","List","project")]
    public Task Original_single_choice_verifies_exact_dictionary_and_self_tree_parent(
        int sourceStorage,int targetStorage,string keyType,string control,string treeScope)=>
        VerifySingleChoice(sourceStorage,targetStorage,keyType,control,false,treeScope,exactScope:true);

    /// <summary>原单选名称联接沿实际字典页和来源共用的自树父键读取。</summary>
    [Theory]
    [InlineData(0,"string","List","shared",false)]
    [InlineData(0,"int32","SelectPage","project",true)]
    [InlineData(1,"int64","List","ordinary",true)]
    [InlineData(1,"string","SelectPage","project",false)]
    public Task Original_single_choice_uses_joined_label_and_self_tree_parent(
        int sourceStorage,string keyType,string control,string treeScope,bool exactScope)=>
        VerifySingleChoice(sourceStorage,0,keyType,control,false,treeScope,exactScope,joinedLabel:true);

    /// <summary>跨过非冗余中间字典后，单值名称仍使用末端物理字典的实际范围。</summary>
    [Theory]
    [InlineData(0,"int32","SelectPage","project",false)]
    [InlineData(1,"int64","List","ordinary",true)]
    [InlineData(1,"string","SelectPage","project",false)]
    public Task Original_single_choice_uses_nested_label_and_self_tree_parent(
        int sourceStorage,string keyType,string control,string treeScope,bool exactScope)=>
        VerifySingleChoice(sourceStorage,0,keyType,control,false,treeScope,exactScope,joinedLabel:true,nestedLabel:true);

    /// <summary>原字典已保存的显示副本可以与实际自树父键、物理角色范围共同限定候选。</summary>
    [Theory]
    [InlineData(0,"int32","List","project",true)]
    [InlineData(1,"string","SelectPage","shared",true)]
    [InlineData(0,"int64","List","ordinary",false)]
    [InlineData(1,"int32","SelectPage","ordinary",true)]
    public Task Original_single_choice_uses_stored_filter_and_self_tree_parent(
        int sourceStorage,string keyType,string control,string treeScope,bool exactScope)=>
        VerifySingleChoice(sourceStorage,1,keyType,control,false,treeScope,exactScope:exactScope,storedFilter:true);

    /// <summary>原单值关系以实时联接筛选同父字典，显示名仍来自原物理字段。</summary>
    [Theory]
    [InlineData(0,"int32","List","ordinary",false)]
    [InlineData(1,"string","SelectPage","shared",false)]
    [InlineData(1,"int64","List","project",true)]
    public Task Original_single_choice_uses_joined_filter_and_self_tree_parent(
        int sourceStorage,string keyType,string control,string treeScope,bool exactScope)=>
        VerifySingleChoice(sourceStorage,0,keyType,control,false,treeScope,exactScope:exactScope,joinedFilter:true);

    /// <summary>显式按项目发布的全局字典沿用来源的自树业务父键。</summary>
    [Theory]
    [InlineData(0,"int32","List")]
    [InlineData(1,"string","SelectPage")]
    public Task Original_single_choice_uses_project_bound_global_dictionary_under_self_tree_parent(
        int sourceStorage,string keyType,string control)=>
        VerifySingleChoice(sourceStorage,0,keyType,control,false,"shared",globalDictionary:true);

    /// <summary>按项目发布的全局业务页验证原单选字典的同一树父与实际行项目。</summary>
    [Theory]
    [InlineData("int32","List",true)]
    [InlineData("string","SelectPage",false)]
    public Task Original_global_source_uses_project_bound_global_single_dictionary_under_self_tree_parent(
        string keyType,string control,bool overridePage)=>
        VerifySingleChoice(0,0,keyType,control,false,"shared",globalDictionary:true,overridePage:overridePage,globalSource:true);

    /// <summary>带项目列的全局冗余业务页按同一树父和实际字典页维护名称副本。</summary>
    [Theory]
    [InlineData("int32","List",true)]
    [InlineData("string","SelectPage",false)]
    public Task Original_global_cached_source_maintains_project_bound_single_dictionary_under_self_tree_parent(
        string keyType,string control,bool overridePage)=>
        VerifySingleChoice(1,0,keyType,control,false,"shared",globalDictionary:true,overridePage:overridePage,globalSource:true);

    /// <summary>原下拉、选档分别按实际发布项目读取同一自树父键下的全局冗余字典。</summary>
    [Theory]
    [InlineData(0,"int32","List",false,false)]
    [InlineData(1,"string","SelectPage",true,false)]
    [InlineData(0,"string","SelectPage",false,true)]
    [InlineData(1,"int32","List",true,true)]
    public Task Original_single_choice_uses_project_bound_global_stored_dictionary_under_self_tree_parent(
        int sourceStorage,string keyType,string control,bool accountScoped,bool globalSource)=>
        VerifySingleChoice(sourceStorage,1,keyType,control,accountScoped,"shared",globalDictionary:true,globalSource:globalSource);

    /// <summary>原单值字典同时使用真实项目、自树业务父键及实际角色允许值。</summary>
    [Theory]
    [InlineData(0,0,"int32","List",false)]
    [InlineData(1,1,"string","SelectPage",false)]
    [InlineData(0,1,"string","List",true)]
    [InlineData(1,0,"int32","SelectPage",true)]
    public Task Original_single_choice_combines_global_exact_dictionary_and_self_tree_parent(
        int sourceStorage,int targetStorage,string keyType,string control,bool globalSource)=>
        VerifySingleChoice(sourceStorage,targetStorage,keyType,control,false,"shared",exactScope:true,
            globalDictionary:true,globalSource:globalSource);

    private static async Task VerifySingleChoice(
        int sourceStorage,int targetStorage,string keyType,string control,bool accountScoped,string treeScope,bool exactScope=false,
        bool joinedLabel=false,bool nestedLabel=false,bool storedFilter=false,bool joinedFilter=false,bool globalDictionary=false,
        bool overridePage=false,bool globalSource=false)
    {
        const string ns="Example.SingleTreeParent";
        var text=keyType=="string";
        object root=text?"00-root":11L;
        object leaf=text?" 001-A & ":keyType=="int32"?int.MaxValue:long.MaxValue;
        var parentId=Convert.ToString(leaf,CultureInfo.InvariantCulture)!;
        var catalog=NonRedundantSelfTreeTests.Catalog("single_tree_parent",keyType,keyType);
        var sourceTable=catalog.ConfigTables.Single(item=>item.Id=="2");
        sourceTable.IsRongyu=sourceStorage;
        if(globalSource)sourceTable.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.WhereSql+=" AND tree_id=@parent_id";
        page.Extra.Remove("type");
        page.IsNew=page.IsSave=page.IsImport=page.IsExport=1;
        page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(control=="SelectPage"?"edit":"list");
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog,"3","25",keyType);
        if(treeScope!="ordinary")
            catalog.ConfigTables.Single(item=>item.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(treeScope=="shared")
            catalog.ConfigPages.Single(item=>item.Id=="301").WhereSql="status=1";
        var treeColumn=catalog.ConfigColumns.Single(item=>item.Id=="25");
        var dictionary=new TableMetadata{Id="4",TableName="single_tree_parent_tag",IsRongyu=targetStorage};
        if(globalDictionary)dictionary.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigTables.Add(dictionary);
        catalog.ConfigColumns.AddRange([
            new(){Id="28",ConfigTableId="2",ColumnName="tag_id",Name="标签",LogicalType="int64",LinkConfigTableId="4",
                ControlKind=control,ControlDetail="""{"tableId":"4","pageId":"401","nameField":"name"}""",
                Extra=new(){["linkConfigPageId"]=JsonSerializer.SerializeToElement("401")}},
            new(){Id="29",ConfigTableId="2",ColumnName="tag_name",Name="标签名称",LogicalType="string",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("tag.name")}},
            new(){Id="41",ConfigTableId="4",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="42",ConfigTableId="4",ColumnName="name",Name="标签名称",LogicalType="string"},
            new(){Id="43",ConfigTableId="4",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="44",ConfigTableId="4",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="45",ConfigTableId="4",ColumnName="tree_id",LogicalType=treeColumn.LogicalType,
                ColumnLength=treeColumn.ColumnLength,LinkConfigTableId="3",ControlKind="CascadeTree",ControlDetail=treeColumn.ControlDetail}
        ]);
        var targetPage=new PageMetadata{Id="401",ConfigTableId="4",WhereSql="yz_project_id=@current_yz_project_id AND tree_id=@parent_id",
            Extra=new(){["type"]=JsonSerializer.SerializeToElement(globalDictionary&&control=="List"?0:1)}};
        catalog.ConfigPages.Add(targetPage);
        if(accountScoped)
        {
            page.WhereSql+=" AND store_id=@current_store_id";
            targetPage.WhereSql+=" AND store_id=@current_store_id";
            catalog.ConfigColumns.Add(new(){Id="30",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"});
            catalog.ConfigColumns.Add(new(){Id="46",ConfigTableId="4",ColumnName="store_id",LogicalType="int64"});
        }
        catalog.ConfigPageColumns.AddRange([
            new(){Id="40142",ConfigPageId="401",ConfigColumnId="42",IsShow=1,IsEdit=1},
            new(){Id="20128",ConfigPageId="201",ConfigColumnId="28",IsShow=1,IsEdit=1},
            new(){Id="20129",ConfigPageId="201",ConfigColumnId="29",IsShow=1}
        ]);
        if(overridePage)
        {
            var foreign=catalog.ConfigColumns.Single(column=>column.Id=="28");
            foreign.ControlDetail="""{"tableId":"4","pageId":"402","nameField":"name"}""";
            foreign.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("402");
            catalog.ConfigPages.Add(new(){Id="402",ConfigTableId="4",WhereSql=targetPage.WhereSql+" AND name='其他字典'",
                Extra=new(){["type"]=targetPage.Extra["type"]}});
            catalog.ConfigPageColumns.Add(new(){Id="40242",ConfigPageId="402",ConfigColumnId="42",IsShow=1,IsEdit=1});
            catalog.ConfigPageColumns.Single(field=>field.Id=="20128").Extra["controlDetail"]=
                JsonSerializer.SerializeToElement("""{"pageId":"401"}""");
        }
        if(exactScope)AddMultiExactScope(catalog,targetPage);
        if(joinedLabel||storedFilter||joinedFilter)AddSingleTreeLabelCatalog(catalog,storedFilter||joinedFilter);
        if(storedFilter||joinedFilter)targetPage.WhereSql+=" AND label_record_title='有效字典'";
        if(nestedLabel)AddIntermediateSingleTreeDictionary(catalog);
        RedundantMultiNameCacheTests.Published(catalog);
        if(exactScope)catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
        var model=GenerationModel.Create(catalog,ns);
        var owner=model.Tables.Single(item=>item.Source.Id=="2");
        var sourcePage=owner.Pages.Single();
        var relation=Assert.Single(RelationCompilation.ForPage(model,sourcePage,true),item=>item.SourceColumn.Source.Id=="28");
        Assert.NotNull(relation.SharedSelfTreeParent);
        Assert.Equal("401",relation.TargetPage.Source.Id);
        Assert.True(ControlRenderer.RelationContext(sourcePage,relation,false).SameParent);
        if(exactScope&&targetStorage==1&&!globalDictionary)
            Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompilePhysicalSingleTreeRelation(
                catalog,"4","401",["id","tree_id"],["store_id"]));
        if(storedFilter)
            Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompilePhysicalSingleTreeRelation(
                catalog,"4","401",["id","label_record_title"],["store_id"]));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var detail=OriginalUniappDetailRenderer.Render(model,owner,sourcePage,[]);
        if(control=="SelectPage")Assert.Contains(":parent_id=\"parent_id\"",detail);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-single-tree-parent");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            const long store=9007199254740997;
            var actor=new RuntimeActor(901,"同父单选",false,catalog.YzProjectId,"5"){StoreId=accountScoped?store:null};
            var authorization=new CheckboxSourceAuthorization(actor,allowTargetList:true,allowTreeList:true,exactScope:exactScope);
            using var runtime=new SharedExcelReadTransport(assembly,ns,"SingleTreeParentSource",actor:actor,authorization:authorization);
            if(exactScope||joinedLabel||storedFilter||joinedFilter||globalDictionary)
                BindSingleTreeDictionary(runtime,parentId,text,targetStorage==1||globalDictionary?treeScope:null,
                    exactScope,joinedLabel,nestedLabel,storedFilter,joinedFilter,
                    dictionaryProject:globalDictionary?catalog.YzProjectId:null);
            // 另一项目的祖先在共享树可见，按项目发布时只能验证本项目的完整路径。
            const string otherProject="8";
            object foreignRoot=text?"外部根":13L;
            object foreignLeaf=text?"外部祖先下的节点":14L;
            var foreignKey=Convert.ToString(foreignLeaf,CultureInfo.InvariantCulture)!;
            SeedTree(runtime);
            SeedTag(71L,leaf,store);
            SeedTag(72L,root,store);
            if(exactScope)SeedTag(73L,leaf,store+1);
            if(storedFilter||joinedFilter||globalDictionary)SeedTag(74L,leaf,store,globalDictionary?otherProject:null);
            if(accountScoped)
            {
                SeedTag(73L,leaf,store+1);
                // 验证原生成服务绑定的 bigint 值，替身只执行本用例声明的门店等值。
                runtime.AdditionalFixedPredicate=(entityType,sql,values)=>
                {
                    var match=System.Text.RegularExpressions.Regex.Match(sql,@"^\s*\(*\x60store_id\x60\s*=\s*@(?<key>\w+)\)*\s*$");
                    if(!match.Success)return null;
                    Assert.Contains(entityType.Name,new[]{"SingleTreeParentSource","SingleTreeParentTag"});
                    Assert.Single(values);
                    var bound=Assert.IsType<long>(values[match.Groups["key"].Value]);
                    Assert.Equal(store,bound);
                    var column=entityType.GetProperty("StoreId")!;
                    return row=>Equals(bound,column.GetValue(row));
                };
            }
            if(control=="SelectPage")
            {
                using var target=new SharedExcelReadTransport(assembly,ns,"SingleTreeParentTag",pageId:"401",actor:actor,
                    authorization:exactScope?authorization:null);
                SeedTree(target);
                if(globalDictionary&&targetStorage==1)
                {
                    SeedTag(71L,leaf,store,fixture:target);
                    SeedTag(72L,root,store,fixture:target);
                    SeedTag(74L,leaf,store,otherProject,target);
                    if(accountScoped||exactScope)SeedTag(73L,leaf,store+1,fixture:target);
                }
                const System.Reflection.BindingFlags targetMethods=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var verify=target.GeneratedService.GetType().GetMethod("ValidateParents401Async",targetMethods)!;
                await (Task)verify.Invoke(target.GeneratedService,[parentId,actor,CancellationToken.None,false])!;
                await Assert.ThrowsAsync<RecordParentScopeException>(()=>
                    (Task)verify.Invoke(target.GeneratedService,["52",actor,CancellationToken.None,false])!);
                if(treeScope=="project")await Assert.ThrowsAsync<RecordParentScopeException>(()=>
                    (Task)verify.Invoke(target.GeneratedService,[foreignKey,actor,CancellationToken.None,false])!);
                if(joinedFilter||globalDictionary)
                {
                    BindSingleTreeDictionary(target,parentId,text,globalDictionary?treeScope:null,exactScope,false,false,false,
                        joinedFilter:joinedFilter,popupPage:true,dictionaryProject:globalDictionary?catalog.YzProjectId:null,
                        accountStore:accountScoped?store:null);
                    var count=target.GeneratedService.GetType().GetMethod("Count401Async")!;
                    Task<long> Count(string key)=>(Task<long>)count.Invoke(target.GeneratedService,
                        [new PageRequest{ParentId=key},actor,CancellationToken.None])!;
                    Assert.Equal(1L,await Count(parentId));
                    if(globalDictionary&&exactScope)
                    {
                        authorization.AllowExactMatches=false;
                        Assert.Equal(0L,await Count(parentId));
                        authorization.AllowExactMatches=true;
                    }
                    await Assert.ThrowsAsync<RecordParentScopeException>(()=>Count("52"));
                }
            }
            if(control=="List")
            {
                var selected=await runtime.SelectedOptions("28",new(){ParentId=parentId,SelectedIds=["71"]});
                Assert.Equal((71L,"同名标签"),Assert.Single(selected));
                await Assert.ThrowsAsync<InvalidOperationException>(()=>
                    runtime.SelectedOptions("28",new(){ParentId=parentId,SelectedIds=["72"]}));
                if(accountScoped||exactScope)await Assert.ThrowsAsync<InvalidOperationException>(()=>
                    runtime.SelectedOptions("28",new(){ParentId=parentId,SelectedIds=["73"]}));
                if(storedFilter||joinedFilter||globalDictionary)await Assert.ThrowsAsync<InvalidOperationException>(()=>
                    runtime.SelectedOptions("28",new(){ParentId=parentId,SelectedIds=["74"]}));
                await Assert.ThrowsAsync<ArgumentException>(()=>
                    runtime.SelectedOptions("28",new(){ParentId=parentId,TargetParentId="51",SelectedIds=["71"]}));
                if(treeScope=="project")await Assert.ThrowsAsync<RecordParentScopeException>(()=>
                    runtime.SelectedOptions("28",new(){ParentId=foreignKey,SelectedIds=["71"]}));
            }
            var imported=await runtime.Parse(new(){["标签"]="同名标签"},parentId);
            Assert.Equal("71",imported["tagId"].GetString());

            var service=runtime.GeneratedService;
            var type=assembly.GetType(ns+".Generated.Entities.SingleTreeParentSource",true)!;
            var entity=Activator.CreateInstance(type)!;
            var parent=type.GetProperty("TreeId")!;
            parent.SetValue(entity,Convert.ChangeType(leaf,Nullable.GetUnderlyingType(parent.PropertyType)??parent.PropertyType,
                CultureInfo.InvariantCulture));
            var foreign=type.GetProperty("TagId")!;
            const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var validate=service.GetType().GetMethod("ValidateRelations201Async",hidden)!;
            if(accountScoped)type.GetProperty("StoreId")!.SetValue(entity,store);
            await Validate(71L);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate(72L));
            if(accountScoped||exactScope)await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate(73L));
            if(storedFilter||joinedFilter||globalDictionary)await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate(74L));
            if(exactScope)
            {
                authorization.AllowExactMatches=false;
                await Assert.ThrowsAsync<InvalidOperationException>(()=>Validate(71L));
                authorization.AllowExactMatches=true;
            }
            Assert.Contains("lock:SingleTreeParentTree",runtime.Reads);
            if(!exactScope&&!joinedLabel&&!joinedFilter)Assert.Contains("lock:SingleTreeParentTag",runtime.Reads);
            AssertSingleNamePlans(assembly,service.GetType(),sourceStorage,accountScoped?actor:null,treeScope,
                joinedLabel,nestedLabel,storedFilter,joinedFilter,globalDictionary,globalSource);
            if(sourceStorage==1)
            {
                var sourceService=await File.ReadAllTextAsync(Path.Combine(directory,"generated","Services","SingleTreeParentSourceService.g.cs"));
                Assert.Contains("ProjectRelationMutationPropagator(session).AfterMutationAsync",sourceService);
                Assert.Contains("entity.TagName=Metarill.Data.Queries.NonRedundantReads.Value<string?>",sourceService);
                SeedSource(81L,71L,store);
                SeedSource(82L,72L,store);
                if(globalSource)SeedSource(85L,71L,store,otherProject);
                if(accountScoped)
                {
                    SeedSource(83L,73L,store);
                    SeedSource(84L,71L,store+1);
                }
                var export=await runtime.Export(new PageRequest{ParentId=parentId});
                var label=Array.IndexOf(export.Headers.ToArray(),"标签");
                Assert.True(label>=0);
                Assert.Single(export.Rows,row=>Equals("同名标签",row[label]));
                Assert.Equal(accountScoped?2:1,export.Rows.Count(row=>row[label] is null));
                Assert.Equal(accountScoped?3:2,export.Rows.Count);
            }

            if(treeScope=="shared"&&sourceStorage==0&&targetStorage==0)
            {
                // 相同业务键不能掩盖不同拓扑。直接重建读取计划也必须识别不一致。
                UseOtherTreeTopology(catalog,keyType);
                var mismatch=Assert.Throws<InvalidOperationException>(()=>NonRedundantReads.CompileProjectPage(
                    catalog,"2",["tag_name"],[],[],[new("28","401","25"){SourcePageId="201"}]));
                Assert.Contains("同一全局自树父路径",mismatch.Message);
            }

            void SeedTree(SharedExcelReadTransport fixture)
            {
                Add(51L,root,null,treeScope=="shared"?otherProject:catalog.YzProjectId);
                Add(52L,leaf,root,catalog.YzProjectId);
                if(treeScope=="project")
                {
                    Add(53L,foreignRoot,null,otherProject);
                    Add(54L,foreignLeaf,foreignRoot,catalog.YzProjectId);
                }

                void Add(long id,object key,object? upper,string project)=>fixture.Add("SingleTreeParentTree",
                    new Dictionary<string,object?>{["Id"]=id,["NodeBusinessKey"]=key,["Name"]="树节点"+id,
                        ["Status"]=1,["YzProjectId"]=project,["ParentSingleTreeParentTreeId"]=upper});
            }

            void SeedTag(long id,object key,long storeId,string? project=null,SharedExcelReadTransport? fixture=null)
            {
                var fields=new Dictionary<string,object?>{
                    ["Id"]=id,["TreeId"]=key,["Name"]="同名标签",["YzProjectId"]=project??catalog.YzProjectId};
                if(accountScoped||exactScope)fields["StoreId"]=storeId;
                if(storedFilter)fields["LabelRecordTitle"]=id==74L?"已停用":"有效字典";
                (fixture??runtime).Add("SingleTreeParentTag",fields);
            }

            void SeedSource(long id,long tag,long storeId,string? project=null)
            {
                var fields=new Dictionary<string,object?>{
                    ["Id"]=id,["TreeId"]=leaf,["TagId"]=tag,["TagName"]="旧名称",["YzProjectId"]=project??catalog.YzProjectId};
                if(accountScoped)fields["StoreId"]=storeId;
                runtime.Add("SingleTreeParentSource",fields);
            }

            Task Validate(long id)=>runtime.Session.InTransactionAsync(async()=>
            {
                foreign.SetValue(entity,id);
                var arguments=validate.GetParameters().Select(parameter=>parameter.Name switch
                {
                    "entity"=>entity,"actor"=>actor,"creating"=>true,"submitted"=>new HashSet<string>{"tag_id"},
                    "cancellationToken"=>CancellationToken.None,_ when parameter.HasDefaultValue=>parameter.DefaultValue,
                    _=>throw new InvalidOperationException("未识别原生成保存校验参数："+parameter.Name)
                }).ToArray();
                await (Task)validate.Invoke(service,arguments)!;
                return true;
            });
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>替身按固定计划验证父键、角色绑定和锁，从同一可见集合返回名称及 ID。</summary>
    private static void BindSingleTreeDictionary(SharedExcelReadTransport runtime,string parentId,bool text,string? physicalTreeScope,
        bool exactScope,bool joinedLabel,bool nestedLabel,bool storedFilter,bool joinedFilter=false,bool popupPage=false,
        string? dictionaryProject=null,long? accountStore=null)
    {
        runtime.AdditionalFixedPredicate=(type,sql,values)=>
        {
            if(sql=="1=0")return _=>false;
            if(accountStore is {} expected)
            {
                var store=System.Text.RegularExpressions.Regex.Match(sql,@"^\s*\(*\x60store_id\x60\s*=\s*@(?<key>\w+)\)*\s*$");
                if(store.Success)
                {
                    Assert.Equal("SingleTreeParentTag",type.Name);
                    Assert.Equal(expected,Assert.IsType<long>(values[store.Groups["key"].Value]));
                    return row=>Equals(expected,type.GetProperty("StoreId")!.GetValue(row));
                }
            }
            if(joinedFilter&&sql.StartsWith("EXISTS (SELECT 1 FROM `single_tree_parent_tag` b",StringComparison.Ordinal))
            {
                Assert.Equal("SingleTreeParentTag",type.Name);
                Assert.Contains("b.`id`=`a`.`id`",sql);
                AssertJoin(sql,values);
                if(sql.Contains("FOR UPDATE",StringComparison.Ordinal))Assert.NotNull(runtime.Session.CurrentTransaction);
                return row=>!Equals(74L,type.GetProperty("Id")!.GetValue(row));
            }
            if(storedFilter&&sql.Contains("`label_record_title`",StringComparison.Ordinal))
            {
                Assert.Equal("SingleTreeParentTag",type.Name);
                Assert.Equal("有效字典",Assert.Single(values).Value);
                return row=>Equals("有效字典",type.GetProperty("LabelRecordTitle")!.GetValue(row));
            }
            var match=System.Text.RegularExpressions.Regex.Match(sql,@"^\x60store_id\x60\s*IN\s*\(\s*@(?<key>\w+)\s*\)$");
            if(!match.Success)return null;
            Assert.Equal("SingleTreeParentTag",type.Name);
            var allowed=Assert.IsType<long>(values[match.Groups["key"].Value]);
            Assert.Equal(TreeStore,allowed);
            return row=>Equals(allowed,type.GetProperty("StoreId")!.GetValue(row));
        };
        runtime.Transport.QueryRows=(sql,parameters)=>
        {
            if(!sql.Contains(" FROM `single_tree_parent_tag` b",StringComparison.Ordinal))return null;
            if(sql.Contains("1=0",StringComparison.Ordinal))return Rows(sql,false);
            if(physicalTreeScope is not null)AssertTreeSql(sql,physicalTreeScope);
            if(text)Assert.Matches(popupPage
                ?@"BINARY\s*\(b\.\x60tree_id\x60\)\s+IN\s*\(BINARY\s+@"
                :@"BINARY\s*\(b\.\x60tree_id\x60\)\s*=\s*BINARY\s*@",sql);
            else Assert.Matches(@"b\.\x60tree_id\x60\s*=\s*@",sql);
            var values=parameters.Cast<System.Data.Common.DbParameter>().Select(parameter=>parameter.Value).ToArray();
            Assert.Contains(values,value=>Convert.ToString(value,CultureInfo.InvariantCulture)==parentId);
            if(dictionaryProject is not null)
            {
                Assert.Contains("b.`yz_project_id`=@project_scope_number",sql);
                Assert.Contains(long.Parse(dictionaryProject,CultureInfo.InvariantCulture),values);
            }
            if(exactScope)
            {
                Assert.Contains("b.`store_id`",sql);
                Assert.Contains(TreeStore,values);
            }
            if(joinedLabel||joinedFilter)
                AssertJoin(sql,parameters.Cast<System.Data.Common.DbParameter>().ToDictionary(
                    parameter=>parameter.ParameterName.TrimStart('@'),parameter=>(object?)parameter.Value));
            if(storedFilter)
            {
                Assert.Contains("b.`label_record_title`",sql);
                Assert.Contains("有效字典",values);
                Assert.DoesNotContain("JOIN `single_tree_parent_label`",sql);
            }
            if(nestedLabel)
            {
                Assert.Contains("LEFT JOIN `single_tree_parent_intermediate`",sql);
                Assert.Contains(".`middle_status`",sql);
                Assert.Contains(values,value=>Equals(value,23)||Equals(value,23L));
            }
            if(sql.Contains("FOR UPDATE",StringComparison.Ordinal)||sql.Contains("FOR SHARE",StringComparison.Ordinal))
                Assert.NotNull(runtime.Session.CurrentTransaction);
            return Rows(sql,values.Contains(71L)||!values.Any(value=>Equals(value,72L)||Equals(value,73L)||Equals(value,74L)));

            static System.Data.DataTable Rows(string sql,bool visible)
            {
                var rows=new System.Data.DataTable();
                if(sql.StartsWith("SELECT COUNT(*)",StringComparison.Ordinal))
                {
                    rows.Columns.Add("count",typeof(long));
                    rows.Rows.Add(visible?1L:0L);
                }
                else
                {
                    rows.Columns.Add("id",typeof(long));
                    rows.Columns.Add("name",typeof(string));
                    if(visible)rows.Rows.Add(71L,"同名标签");
                }
                return rows;
            }
        };
        // 实体范围与固定候选查询都要绑定实际下游字典页及其联接条件。
        void AssertJoin(string sql,IReadOnlyDictionary<string,object?> parameters)
        {
            var join=System.Text.RegularExpressions.Regex.Match(sql,@"LEFT JOIN \x60single_tree_parent_label\x60 (?<alias>\w+) ON");
            var alias=join.Groups["alias"].Value;
            Assert.True(join.Success,sql);
            Assert.Contains(alias+".`yz_project_id`",sql);
            Assert.Contains(alias+".`delete_no` IS NULL",sql);
            Assert.Contains(alias+".`label_status`",sql);
            Assert.Contains(parameters.Values,value=>Equals(value,17)||Equals(value,17L));
            if(!joinedFilter)return;
            var match=System.Text.RegularExpressions.Regex.Match(sql,$@"\b{alias}\.\x60title\x60\s*=\s*@(?<key>\w+)");
            Assert.True(match.Success,sql);
            Assert.Equal("有效字典",parameters[match.Groups["key"].Value]);
        }
    }

    /// <summary>发布单值联接终点，验证实时名称或保存后的字典筛选副本。</summary>
    private static void AddSingleTreeLabelCatalog(MetadataCatalog catalog,bool storedFilter)
    {
        var display=catalog.ConfigColumns.Single(column=>column.Id=="42");
        if(storedFilter)
        {
            display=new(){Id="48",ConfigTableId="4",ColumnName="label_record_title",LogicalType="string"};
            catalog.ConfigColumns.Add(display);
        }
        display.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        display.Extra["columnFullName"]=JsonSerializer.SerializeToElement("label_record.title");
        catalog.ConfigTables.Add(new(){Id="5",TableName="single_tree_parent_label",IsRongyu=1});
        catalog.ConfigColumns.AddRange([
            new(){Id="47",ConfigTableId="4",ColumnName="label_record_id",LogicalType="int64",LinkConfigTableId="5",
                ControlKind="List",ControlDetail="""{"tableId":"5","pageId":"501","nameField":"title"}"""},
            new(){Id="51",ConfigTableId="5",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="52",ConfigTableId="5",ColumnName="title",LogicalType="string"},
            new(){Id="53",ConfigTableId="5",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="54",ConfigTableId="5",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="55",ConfigTableId="5",ColumnName="label_status",LogicalType="int32"}
        ]);
        catalog.ConfigPages.Add(new(){Id="501",ConfigTableId="5",WhereSql="yz_project_id=@current_yz_project_id AND label_status=17"});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="40147",ConfigPageId="401",ConfigColumnId="47",IsShow=1},
            new(){Id="50152",ConfigPageId="501",ConfigColumnId="52",IsShow=1}
        ]);
    }

    /// <summary>中间字典也发布自己的状态条件，名称终点仍由固定物理字典读取。</summary>
    private static void AddIntermediateSingleTreeDictionary(MetadataCatalog catalog)
    {
        var foreign=catalog.ConfigColumns.Single(column=>column.Id=="47");
        foreign.LinkConfigTableId="6";
        foreign.ControlDetail="""{"tableId":"6","pageId":"601","nameField":"title"}""";
        catalog.ConfigTables.Add(new(){Id="6",TableName="single_tree_parent_intermediate",IsRongyu=0});
        catalog.ConfigColumns.AddRange([
            new(){Id="61",ConfigTableId="6",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="62",ConfigTableId="6",ColumnName="title",LogicalType="string",Extra=new(){
                ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                ["columnFullName"]=JsonSerializer.SerializeToElement("display_record.title")}},
            new(){Id="63",ConfigTableId="6",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="64",ConfigTableId="6",ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="65",ConfigTableId="6",ColumnName="middle_status",LogicalType="int32"},
            new(){Id="66",ConfigTableId="6",ColumnName="display_record_id",LogicalType="int64",LinkConfigTableId="5",
                ControlKind="List",ControlDetail="""{"tableId":"5","pageId":"501","nameField":"title"}"""}
        ]);
        catalog.ConfigPages.Add(new(){Id="601",ConfigTableId="6",WhereSql="yz_project_id=@current_yz_project_id AND middle_status=23"});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="60162",ConfigPageId="601",ConfigColumnId="62",IsShow=1},
            new(){Id="60166",ConfigPageId="601",ConfigColumnId="66",IsShow=1}
        ]);
    }

    /// <summary>生成宿主从精简目录重建名称计划。读取、导出与持久副本使用树路径，逆向键使用真实节点业务列。</summary>
    private static void AssertSingleNamePlans(System.Reflection.Assembly assembly,Type service,int storage,
        RuntimeActor? scopedActor,string treeScope,bool joinedLabel=false,bool nestedLabel=false,bool storedFilter=false,bool joinedFilter=false,
        bool projectDictionary=false,bool projectSource=false)
    {
        const System.Reflection.BindingFlags internalInstance=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        const System.Reflection.BindingFlags internalStatic=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
        if(storage==0)
        {
            foreach(var field in new[]{"ReadPlan201","ExportReadPlan201"})
            {
                var plan=Assert.IsType<NonRedundantReadPlan>(service.GetField(field,internalStatic)!.GetValue(null));
                if(scopedActor is not null)
                    Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(scopedActor with{StoreId=null}));
                var bound=scopedActor is null?plan:plan.BindAccount(scopedActor);
                var sql=bound.GetType().GetProperty("MySql",internalInstance)!.GetValue(bound)!;
                CheckSql(sql);
                if(scopedActor is not null)
                {
                    var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                        sql.GetType().GetProperty("Constants",internalInstance)!.GetValue(sql));
                    Assert.Contains(parameters.Values,value=>Equals(scopedActor.StoreId,value));
                }
            }
            return;
        }
        var catalog=assembly.GetTypes().Single(type=>type.Name=="GeneratedRelationMaintenance").GetProperty("Catalog")!.GetValue(null)!;
        var entries=(System.Collections.IDictionary)catalog.GetType().GetProperty("Plans",internalInstance)!.GetValue(catalog)!;
        var entry=entries["2"]!;
        Assert.Null(entry.GetType().GetProperty("Error")!.GetValue(entry));
        var read=entry.GetType().GetProperty("Read")!.GetValue(entry)!;
        CheckSql(read);
        var reverse=(System.Collections.IEnumerable)read.GetType().GetProperty("Reverse",internalInstance)!.GetValue(read)!;
        if(projectSource&&projectDictionary)
            Assert.Contains(reverse.Cast<object>(),item=>
                Equals("single_tree_parent_tag",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> fields&&
                fields.TryGetValue("tag_name",out var dependencies)&&dependencies.IsSupersetOf(["name","yz_project_id","tree_id","delete_no"]));
        Assert.Contains(reverse.Cast<object>(),item=>
            Equals("single_tree_parent_tree",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
            item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> outputs&&
            outputs.ContainsKey("tag_name")&&
            item.GetType().GetProperty("NodeKey",internalInstance)!.GetValue(item) is {} key&&
            Equals("node_business_key",key.GetType().GetProperty("Column")!.GetValue(key)));
        if(joinedLabel||joinedFilter)
        {
            // 字典从可见变为不可见后仍能按原外键定位已保存的消费者。
            var terminal=Assert.Single(reverse.Cast<object>(),item=>
                Equals("single_tree_parent_label",item.GetType().GetProperty("TargetTable")!.GetValue(item)));
            var outputs=Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(
                terminal.GetType().GetProperty("Outputs")!.GetValue(terminal));
            Assert.Contains("title",outputs["tag_name"]);
            Assert.Contains("label_status",outputs["tag_name"]);
            Assert.Contains(nestedLabel?".`display_record_id`":".`label_record_id`",Assert.IsType<string>(
                terminal.GetType().GetProperty("ForeignExpression")!.GetValue(terminal)));
            Assert.DoesNotContain(".`label_status`",Assert.IsType<string>(
                terminal.GetType().GetProperty("From")!.GetValue(terminal)));
        }
        if(storedFilter)
            Assert.Contains(reverse.Cast<object>(),item=>
                Equals("single_tree_parent_tag",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> outputs&&
                outputs.TryGetValue("tag_name",out var fields)&&fields.Contains("label_record_title"));
        if(nestedLabel)
        {
            var intermediate=Assert.Single(reverse.Cast<object>(),item=>
                Equals("single_tree_parent_intermediate",item.GetType().GetProperty("TargetTable")!.GetValue(item)));
            var outputs=Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(
                intermediate.GetType().GetProperty("Outputs")!.GetValue(intermediate));
            Assert.Contains("middle_status",outputs["tag_name"]);
            Assert.Contains("display_record_id",outputs["tag_name"]);
        }
        if(treeScope!="ordinary")
            Assert.Contains(reverse.Cast<object>(),item=>
                Equals("single_tree_parent_tree",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                item.GetType().GetProperty("NodeKey",internalInstance)!.GetValue(item) is {} key&&
                Equals(treeScope=="project"?"int64":"",key.GetType().GetProperty("ProjectType")!.GetValue(key)));
        if(scopedActor is not null)
        {
            var ownerFields=Assert.IsAssignableFrom<IReadOnlySet<string>>(
                read.GetType().GetProperty("CascadeCacheOwnerFields",internalInstance)!.GetValue(read));
            Assert.Contains("store_id",ownerFields);
            Assert.Contains(reverse.Cast<object>(),item=>
                Equals("single_tree_parent_tag",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> outputs&&
                outputs.TryGetValue("tag_name",out var fields)&&fields.Contains("store_id")&&fields.Contains("name"));
        }

        void CheckSql(object plan)
        {
            var sql=Assert.IsType<string>(plan.GetType().GetMethod("Expression",internalInstance)!.Invoke(plan,["tag_name"]))+
                Assert.IsType<string>(plan.GetType().GetMethod("FromForFields",internalInstance)!.Invoke(plan,[new[]{"tag_name"}]));
            Assert.Contains("WITH RECURSIVE",sql);
            Assert.Contains("node_business_key",sql);
            Assert.Contains("tree_id` AS CHAR)=BINARY CAST(",sql);
            if(projectDictionary)Assert.Matches(@"\w+\.\x60yz_project_id\x60\s*=\s*@project_scope_number",sql);
            if(projectSource)
            {
                var scope=Assert.IsType<string>(plan.GetType().GetProperty("Scope",internalInstance)!.GetValue(plan));
                Assert.Contains("b.`yz_project_id`=@project_scope_number",scope);
                Assert.Matches(@"\br\d+\.\x60yz_project_id\x60\s*=\s*@project_scope_number",sql);
            }
            if(storedFilter)
            {
                Assert.Contains(".`label_record_title`",sql);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    plan.GetType().GetProperty("Constants",internalInstance)!.GetValue(plan));
                Assert.Contains("有效字典",constants.Values);
            }
            if(joinedLabel||joinedFilter)
            {
                Assert.Contains(".`title`",sql);
                Assert.Contains(".`label_status`",sql);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    plan.GetType().GetProperty("Constants",internalInstance)!.GetValue(plan));
                Assert.Contains(constants.Values,value=>Equals(value,17)||Equals(value,17L));
                if(joinedFilter)Assert.Contains("有效字典",constants.Values);
                if(nestedLabel)
                {
                    Assert.Contains(".`middle_status`",sql);
                    Assert.Contains(constants.Values,value=>Equals(value,23)||Equals(value,23L));
                }
            }
            if(treeScope=="shared")Assert.DoesNotMatch(@"\w*tree\d+_(leaf|ancestor)\.`yz_project_id`",sql);
            if(treeScope=="project")
            {
                Assert.Matches(@"\w*tree\d+_leaf\.`yz_project_id`",sql);
                Assert.Matches(@"\w*tree\d+_ancestor\.`yz_project_id`",sql);
            }
            if(scopedActor is not null)
            {
                Assert.Contains("`store_id`",sql);
                if(storage==1)Assert.Matches(@"BINARY CAST\(\w+\.`store_id` AS CHAR\)=BINARY CAST\(\w+\.`store_id` AS CHAR\)",sql);
            }
        }
    }

    private sealed class CheckboxSourceAuthorization(RuntimeActor actor,bool allowTargetList=false,bool allowTreeList=false,
        bool exactScope=false,string targetPageId="401"):IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        internal bool AllowExactMatches{get;set;}=true;
        public ExactDataManageValues ResolveExactDataManage(string pageId,string operation,string managerField)
        {
            if(exactScope&&pageId==targetPageId&&operation=="list"&&managerField=="real_name")
                return new(true,AllowExactMatches?JsonSerializer.SerializeToElement(TreeStore.ToString(CultureInfo.InvariantCulture)):null);
            throw new UnauthorizedAccessException();
        }
        public void RequirePagePermission(string pageId,string operation)
        {
            if(operation=="list"&&(allowTargetList&&pageId==targetPageId||allowTreeList&&pageId=="301"))return;
            if(pageId!="201"||operation is not("list" or "import" or "export"))
                throw new UnauthorizedAccessException();
        }
    }

    /// <summary>两种来源父键/树键共用三表，归属列仍来自页面whereSql而非级联请求。</summary>
    internal static MetadataCatalog Catalog(string prefix,string type)
    {
        var catalog=CascadeTreeExcelTests.Catalog(prefix,type,type);var owner=prefix+"_owner";catalog.ConfigTables.Add(new(){Id="4",TableName=owner,IsRongyu=1});
        catalog.ConfigColumns.AddRange([new(){Id="41",ConfigTableId="4",ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id="42",ConfigTableId="4",ColumnName="name",LogicalType="string"},new(){Id="43",ConfigTableId="4",ColumnName="yz_project_id",LogicalType="int64"},new(){Id="44",ConfigTableId="4",ColumnName="delete_no",LogicalType="datetime"}]);
        catalog.ConfigColumns.Add(new(){Id="28",ConfigTableId="2",ColumnName=owner+"_id",Name="归属ID",LogicalType=type,LinkConfigTableId="4",SortNo=4});
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="2")){page.WhereSql+=" AND "+owner+"_id=@parent_id";catalog.ConfigPageColumns.Add(new(){Id=page.Id+"28",ConfigPageId=page.Id,ConfigColumnId="28"});}
        var source=catalog.ConfigPages.Single(page=>page.Id=="201");source.IsNew=1;source.IsSave=1;source.IsCopy=1;source.IsDelete=1;
        return catalog;
    }
}

/// <summary>真实生成HTTP与Server-200三张独占随机表；测试身份不等同正式登录或浏览器。</summary>
public sealed class CascadeTreeSourceParentMySqlTests
{
    private const long Project=9007199254740993;
    private const long First=9007199254742001;
    /// <summary>固定实例身份后才允许建样本；字符串与整数归属分别执行。</summary>
    [StandaloneExportMySqlFact]
    public async Task Original_parented_CRUD_filter_export_and_import_preserve_owner_boundaries()
    {
        using var settings=JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("METARILL_TEST_SETTINGS")!));var options=settings.RootElement.GetProperty("Metarill").GetProperty("BusinessDatabase").Deserialize<DatabaseOptions>(new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;var cs=new MySqlConnectionStringBuilder(options.ConnectionString);
        if(options.Provider!="mysql"||options.ExpectedDatabase!="metarill_business_test"||cs.Database!=options.ExpectedDatabase||cs.Server!="deve-server.yinzon.com"||cs.Port!=3306)throw new InvalidOperationException("仅允许Server-200隔离业务库。");
        using var pin=JsonDocument.Parse(await File.ReadAllTextAsync(Environment.GetEnvironmentVariable("METARILL_ROLE_READ_INSTANCE_PIN")!));await using(var connection=new MySqlConnection(options.ConnectionString)){await connection.OpenAsync();await using var command=connection.CreateCommand();command.CommandText="SELECT DATABASE(),@@hostname,@@server_uuid";await using var reader=await command.ExecuteReaderAsync();Assert.True(await reader.ReadAsync()&&reader.GetString(0)==options.ExpectedDatabase&&reader.GetString(1)==pin.RootElement.GetProperty("expectedHostname").GetString()&&reader.GetString(2)==pin.RootElement.GetProperty("expectedServerUuid").GetString(),"实例pin不符，未建样本。");}
        foreach(var type in new[]{"string","int64"})await Exercise(options,type);
    }
    /// <summary>覆盖完整来源用途、真实路径Excel和父记录事务锁；失败先保存证据再清理。</summary>
    internal static async Task Exercise(DatabaseOptions options,string type,bool nonRedundant=false,bool automatic=false)
    {
        var nonce=Guid.NewGuid().ToString("N");var prefix=(nonRedundant?"mt_nrpar_":"mt_csp_")+nonce[..12];var catalog=nonRedundant?NonRedundantParentedSelfTreeTests.Catalog(prefix,type,automatic):CascadeTreeSourceParentTests.Catalog(prefix,type);var root=Environment.GetEnvironmentVariable("METARILL_REPOSITORY_ROOT")!;var evidence=Path.Combine(root,(nonRedundant?".local/nonredundant-parented-self-tree/http-":".local/cascade-source-parent/mysql-")+nonce);Directory.CreateDirectory(evidence);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cascade-source-parent-mysql");var directory=Path.Combine(boundary,nonce);WebApplication? app=null;var created=false;var verified=false;var observer=new ProbeObserver();using var session=new DatabaseSession(options);var schema=new SchemaService(session);var names=catalog.ConfigTables.Select(table=>table.TableName).ToArray();
        await File.WriteAllTextAsync(Path.Combine(evidence,"intent.json"),JsonSerializer.Serialize(new{nonce,type,nonRedundant,automatic,names,database=options.ExpectedDatabase,verified=false}));
        try
        {
            Assert.Empty((await schema.InspectAsync(catalog)).Tables);var plan=await schema.PreviewAsync(catalog);Assert.Equal(3,plan.Changes.Count);created=true;Assert.True((await schema.ApplyAsync(plan)).Succeeded);
            var owner=prefix+"_owner";var tree=prefix+"_tree";var source=prefix+"_source";var ownerColumn=owner+"_id";var ownerJson=GenerationModel.Camel(ownerColumn);var a=(First+1000).ToString();var b=(First+1001).ToString();
            object Key(long id)=>type=="string"?id.ToString(CultureInfo.InvariantCulture):id;
            foreach(var item in new[]{(First+1000,Project,(object?)null),(First+1001,Project,(object?)null),(First+1002,Project+1,(object?)null),(First+1003,Project,(object?)new DateTime(2026,1,1))})await Execute(session,"INSERT INTO `"+owner+"` (id,name,yz_project_id,delete_no) VALUES (@id,'父',@project,@deleted)",("id",item.Item1),("project",item.Item2),("deleted",item.Item3));
            await Execute(session,"INSERT INTO `"+tree+"` (id,name,yz_project_id,`parent_"+tree+"_id`,status) VALUES (@id,'根',@project,NULL,1),(@child,'子',@project,@parent,1)",("id",First),("child",First+1),("project",Project),("parent",Key(First)));
            foreach(var item in new[]{(First+2000,First+1000,10L),(First+2001,First+1001,20L)})await Execute(session,"INSERT INTO `"+source+"` (id,name,yz_project_id,tree_id"+(nonRedundant?"":",tree_name")+",amount,`"+ownerColumn+"`) VALUES (@id,'同名',@project,@tree"+(nonRedundant?"":",'历史名'")+",@amount,@owner)",("id",item.Item1),("project",Project),("tree",Key(First+1)),("amount",item.Item3),("owner",Key(item.Item2)));
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.CascadeParentProbe");var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:"+port);
            var exports=new ExcelPageExportService(new(){RootDirectory=Path.Combine(directory,"exports"),MaxRows=1000});builder.Services.AddSingleton<IPageExportService>(exports);builder.Services.AddSingleton<IRecordMutationObserver>(observer);builder.Services.AddHttpContextAccessor();builder.Services.AddSingleton(session);builder.Services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(944));builder.Services.AddScoped<IRuntimeAuthorization>(provider=>new ProbeAuthorization(provider.GetRequiredService<IHttpContextAccessor>()));assembly.GetType("Example.CascadeParentProbe.Generated.GeneratedRegistration",true)!.GetMethod("AddGeneratedServices")!.Invoke(null,[builder.Services,null]);
            builder.Services.AddControllers().AddApplicationPart(assembly).AddJsonOptions(config=>config.JsonSerializerOptions.Converters.Add(new StringLongJsonConverter()));app=builder.Build();app.Use(async(context,next)=>{try{await next();}catch(Exception error)when(error is ArgumentException or UnauthorizedAccessException or InvalidOperationException or PageImportException){context.Response.StatusCode=400;await context.Response.WriteAsJsonAsync(R<string>.Error(error.Message));}});app.MapControllers();app.MapGet("/test-export/{ticket}",async(string ticket)=>{var content=await exports.OpenDownloadAsync(ticket);return Results.Stream(content.Stream,content.ContentType,content.FileName);});await app.StartAsync();
            using var client=new HttpClient{BaseAddress=new Uri("http://127.0.0.1:"+port),Timeout=TimeSpan.FromSeconds(30)};var endpoint="/api/admin/auto/"+source+"/201/";
            async Task<JsonElement> Post(string action,object body)=>JsonSerializer.Deserialize<JsonElement>(await(await client.PostAsJsonAsync(endpoint+action,body)).Content.ReadAsStringAsync());
            async Task<JsonElement> Import(string parent,params object[] rows)=>JsonSerializer.Deserialize<JsonElement>(await(await client.PostAsJsonAsync(endpoint.Replace("/201/","/202/")+"importDatas202",new{parentId=parent,requestJson=rows})).Content.ReadAsStringAsync());
            async Task<JsonElement> Delete(string parent,string id){using var request=new HttpRequestMessage(HttpMethod.Delete,endpoint.TrimEnd('/')+"?parentId="+parent){Content=JsonContent.Create(new{id})};return JsonSerializer.Deserialize<JsonElement>(await(await client.SendAsync(request)).Content.ReadAsStringAsync());}
            async Task<string> State(){using var independent=new DatabaseSession(options);return JsonSerializer.Serialize((await new SqlRowStore(independent,catalog).ReadIncludingDeletedAsync(source)).OrderBy(row=>SqlRowStore.Id(row)));}
            object Row(string name,string? path,long amount)=>new Dictionary<string,object?>{{"记录名",name},{"树路径",path},{"金额",amount}};
            var filters=new{treeId=new{treeId=First.ToString(),treeName="不作为查询"}};
            foreach(var parent in new[]{a,b}){var page=await Post("page",new{parentId=parent,filters});var rows=Data(page).GetProperty("records").EnumerateArray().ToArray();Assert.Single(rows);Assert.Equal(parent,rows[0].GetProperty(ownerJson).ToString());Assert.Equal("根/子",rows[0].GetProperty("treeIdDisplayText").GetString());Assert.Equal(parent==a?10:20,decimal.Parse(page.GetProperty("map").GetProperty("statistics").GetProperty("amount").GetProperty("total").ToString(),CultureInfo.InvariantCulture));Assert.Equal(1,long.Parse(Data(await Post("count",new{parentId=parent,filters})).ToString()));}
            Assert.Equal(500,(await Post("page",new{})).GetProperty("code").GetInt32());Assert.Equal(500,(await Post("count",new{parentId="' OR 1=1"})).GetProperty("code").GetInt32());
            Assert.Equal(500,(await Post("selection/selected",new{parentId=a,selectedIds=new[]{(First+2000).ToString(),(First+2001).ToString()}})).GetProperty("code").GetInt32());var selected=Data(await Post("selection/selected",new{parentId=a,selectedIds=new[]{(First+2000).ToString()}})).EnumerateArray().ToArray();Assert.Single(selected);Assert.Equal((First+2000).ToString(),selected[0].GetProperty("id").GetString());
            using(var response=await client.GetAsync(endpoint+"detail/"+(First+2001)+"?parentId="+a))Assert.Equal(JsonValueKind.Null,JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync()).GetProperty("data").ValueKind);
            // 原候选不携来源父键，不读取来源记录；仍必须通过来源页与固定目标页的list权限。
            Assert.Single(Data(await Post("cascadeTreeOptions25",new{levelKey="selfTree-0",selectedPath=new{parentId=""}})).EnumerateArray());Assert.Equal("根/子",Data(await Post("cascadeTreePath25",new{leafId=(First+1).ToString()})).GetProperty("displayText").GetString());
            client.DefaultRequestHeaders.Add("denyTarget","1");Assert.Equal(500,(await Post("cascadeTreeOptions25",new{levelKey="selfTree-0",selectedPath=new{parentId=""}})).GetProperty("code").GetInt32());Data(await Post("page",new{parentId=a,filters}));client.DefaultRequestHeaders.Remove("denyTarget");
            var ticket=Data(await Post("initExport",new{parentId=a,filters})).GetString()!;using(var workbook=new XLWorkbook(new MemoryStream(await client.GetByteArrayAsync("/test-export/"+ticket)))){var sheet=workbook.Worksheet(1);Assert.Equal(2,sheet.LastRowUsed()!.RowNumber());Assert.Contains(sheet.Row(2).CellsUsed(),cell=>cell.GetString()=="根/子");}
            var saved=Data(await Post("add?parentId="+a,new{name="新增",treeId=(First+1).ToString(),amount=3}));Assert.Equal(a,saved.GetProperty(ownerJson).ToString());Assert.Equal("子",saved.GetProperty("treeName").GetString());var id=saved.GetProperty("id").GetString()!;
            var before=await State();Assert.Equal(500,(await Post("update?parentId="+a,new{id=(First+2001).ToString(),treeId=First.ToString()})).GetProperty("code").GetInt32());Assert.Equal(before,await State());
            Assert.Equal(500,(await Post("update?parentId="+a,new Dictionary<string,object?>{{"id",id},{ownerJson,b}})).GetProperty("code").GetInt32());Assert.Equal(before,await State());
            Data(await Post("copy/"+id+"?parentId="+a,new{}));Data(await Post("update?parentId="+a,new{id,treeId=(string?)null}));
            foreach(var bad in new[]{"",(First+1002).ToString(),(First+1003).ToString(),(First+1004).ToString()}){before=await State();Assert.Equal(500,(await Post("add?parentId="+bad,new{name="拒绝父",treeId=First.ToString()})).GetProperty("code").GetInt32());Assert.Equal(before,await State());}
            // 原HTTP父键仅可回显当前上下文，冲突不得写入；DELETE仍限定当前父组并留下墓碑。
            before=await State();Assert.Equal(500,(await Post("add?parentId="+a,new Dictionary<string,object?>{{"name","冲突父键"},{"treeId",First.ToString()},{ownerJson,b}})).GetProperty("code").GetInt32());Assert.Equal(before,await State());
            var rebound=Data(await Post("add?parentId="+a,new Dictionary<string,object?>{{"name","归属回显"},{"treeId",First.ToString()},{ownerJson,a}}));Assert.Equal(a,rebound.GetProperty(ownerJson).ToString());
            before=await State();Assert.Equal(500,(await Delete(a,(First+2001).ToString())).GetProperty("code").GetInt32());Assert.Equal(before,await State());Data(await Delete(a,rebound.GetProperty("id").GetString()!));Assert.NotNull((await new SqlRowStore(session,catalog).ReadIncludingDeletedAsync(source)).Single(row=>SqlRowStore.Id(row)==long.Parse(rebound.GetProperty("id").GetString()!))["delete_no"]);
            client.DefaultRequestHeaders.Add("importOnly","1");Assert.Equal(200,(await Import(a,Row("同名","根",88))).GetProperty("code").GetInt32());client.DefaultRequestHeaders.Remove("importOnly");
            var persisted=await new SqlRowStore(session,catalog).ReadIncludingDeletedAsync(source);Assert.Equal(88,Convert.ToInt64(persisted.Single(row=>SqlRowStore.Id(row)==First+2000)["amount"]));Assert.Equal(20,Convert.ToInt64(persisted.Single(row=>SqlRowStore.Id(row)==First+2001)["amount"]));
            before=await State();Assert.Equal(500,(await Import(a,Row("先写","根/子",1),Row("后错","不存在",2))).GetProperty("code").GetInt32());Assert.Equal(before,await State());Assert.Equal(500,(await Import(a,Row("先写","根/子",1),Row("通知故障","根/子",2))).GetProperty("code").GetInt32());Assert.Equal(before,await State());
            Assert.Equal(500,(await Import((First+1002).ToString(),Row("越权父","根",1))).GetProperty("code").GetInt32());Assert.Equal(before,await State());
            var pending=Post("add?parentId="+a,new{name="锁持有",treeId=First.ToString()});try{await observer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));await using var independent=new MySqlConnection(options.ConnectionString);await independent.OpenAsync();await using(var timeout=independent.CreateCommand()){timeout.CommandText="SET SESSION innodb_lock_wait_timeout=1";await timeout.ExecuteNonQueryAsync();}await using var transaction=await independent.BeginTransactionAsync();await using var update=independent.CreateCommand();update.Transaction=transaction;update.CommandText="UPDATE `"+owner+"` SET name='竞争父' WHERE id=@id";update.Parameters.AddWithValue("id",First+1000);Assert.Equal(1205,(await Assert.ThrowsAsync<MySqlException>(()=>update.ExecuteNonQueryAsync())).Number);await transaction.RollbackAsync();}finally{observer.Release.TrySetResult();await pending;}Data(await pending);await Execute(session,"UPDATE `"+owner+"` SET name='已释放父' WHERE id=@id",("id",First+1000));
            if(nonRedundant)
            {
                // 真实子页203沿原父参数，两个树与多选同事务重算，所有名称均不能成为物理存储。
                var sourceSchema=(await schema.InspectAsync(catalog)).Tables.Single(table=>table.Name==source);Assert.DoesNotContain(sourceSchema.Columns,column=>column.Name is "tree_name" or "secondary_tree_name" or "owner_names" or "related_owner_name"||column.Name==owner+"_name");
                await Execute(session,"UPDATE `"+owner+"` SET name=@name WHERE id=@id",("id",First+1000),("name","父甲"));await Execute(session,"UPDATE `"+owner+"` SET name=@name WHERE id=@id",("id",First+1001),("name","父乙"));
                var childEndpoint=endpoint.Replace("/201/","/203/");async Task<JsonElement> Child(string action,object value)=>JsonSerializer.Deserialize<JsonElement>(await(await client.PostAsJsonAsync(childEndpoint+action,value)).Content.ReadAsStringAsync());
                var mixed=Data(await Child("add?parentId="+a,new{name="混合新增",treeId=(First+1).ToString(),secondaryTreeId=First.ToString(),ownerIds=new[]{a,b},relatedOwnerId=b,amount=55}));var mixedId=mixed.GetProperty("id").GetString()!;AssertMixed(mixed);Assert.Equal("父甲",mixed.GetProperty(GenerationModel.Camel(owner+"_name")).GetString());var copy=Data(await Child("copy/"+mixedId+"?parentId="+a,new{}));AssertMixed(copy);Assert.NotEqual(mixedId,copy.GetProperty("id").GetString());
                var echoed=mixed.EnumerateObject().ToDictionary(item=>item.Name,item=>(object?)item.Value.Clone());echoed["treeName"]="伪造";echoed["secondaryTreeName"]="伪造";echoed["ownerNames"]=new[]{"伪造"};echoed["relatedOwnerName"]="伪造";echoed["secondaryTreeIdDisplayText"]="伪造路径";echoed["name"]="混合整表单";AssertMixed(Data(await Child("update?parentId="+a,echoed)));AssertMixed(Data(await Child("update?parentId="+a,new{id=mixedId,name="省略组合保持"})));
                // 两棵树同一真实目标改名后立即回显，来源持久化快照不改变；目标list拒绝仍不改变已授权来源读取。
                before=await State();await Execute(session,"UPDATE `"+tree+"` SET name=@name WHERE id=@id",("id",First),("name","当前新根"));client.DefaultRequestHeaders.Add("denyTarget","1");try{using var detail=await client.GetAsync(childEndpoint+"detail/"+mixedId+"?parentId="+a);var fresh=Data(JsonSerializer.Deserialize<JsonElement>(await detail.Content.ReadAsStringAsync()));Assert.Equal("当前新根/子",fresh.GetProperty("treeIdDisplayText").GetString());Assert.Equal("当前新根",fresh.GetProperty("secondaryTreeIdDisplayText").GetString());Assert.Equal(before,await State());}finally{client.DefaultRequestHeaders.Remove("denyTarget");await Execute(session,"UPDATE `"+tree+"` SET name=@name WHERE id=@id",("id",First),("name","根"));}
                Data(await Child("add?parentId="+b,new{name="另一父组",treeId=(First+1).ToString(),secondaryTreeId=First.ToString(),ownerIds=new[]{b},amount=99}));var combined=new Dictionary<string,object?>{{"treeId",new{treeId=First.ToString(),treeName="忽略"}},{"secondaryTreeId",new{secondaryTreeId=First.ToString(),secondaryTreeName="忽略"}},{"ownerIds",a},{"ownerNames","父甲"}};var page=await Child("page",new{parentId=a,filters=combined});var filtered=Data(page).GetProperty("records").EnumerateArray().ToArray();Assert.Equal(2,filtered.Length);Assert.All(filtered,row=>Assert.Equal(a,row.GetProperty(ownerJson).ToString()));Assert.Equal(110,decimal.Parse(page.GetProperty("map").GetProperty("statistics").GetProperty("amount").GetProperty("total").ToString(),CultureInfo.InvariantCulture));
                var mixedTicket=Data(await Child("initExport",new{parentId=a,filters=combined})).GetString()!;using(var workbook=new XLWorkbook(new MemoryStream(await client.GetByteArrayAsync("/test-export/"+mixedTicket)))){var sheet=workbook.Worksheet(1);Assert.Equal(3,sheet.LastRowUsed()!.RowNumber());var header=sheet.Row(1).CellsUsed().ToDictionary(cell=>cell.GetString(),cell=>cell.Address.ColumnNumber);Assert.Equal("根",sheet.Cell(2,header["另一棵树"]).GetString());Assert.Equal("父乙",sheet.Cell(2,header["独立关系"]).GetString());Assert.Equal(new[]{"父甲","父乙"},JsonSerializer.Deserialize<string[]>(sheet.Cell(2,header["多个父记录"]).GetString()));}
                before=await State();Assert.Equal(500,(await Child("update?parentId="+b,new{id=mixedId,secondaryTreeId=First.ToString()})).GetProperty("code").GetInt32());Assert.Equal(before,await State());Assert.Equal(500,(await Child("update?parentId="+a,new{id=mixedId,secondaryTreeId=(First+9999).ToString()})).GetProperty("code").GetInt32());Assert.Equal(before,await State());Assert.Equal(500,(await Child("update?parentId="+a,new{id=mixedId,ownerIds=new[]{(First+1002).ToString()}})).GetProperty("code").GetInt32());Assert.Equal(before,await State());Assert.Equal(500,(await Child("update?parentId="+a,new{id=mixedId,name="通知故障",treeId=First.ToString(),secondaryTreeId=(First+1).ToString(),ownerIds=Array.Empty<string>()})).GetProperty("code").GetInt32());Assert.Equal(before,await State());
                var cleared=Data(await Child("update?parentId="+a,new{id=mixedId,secondaryTreeId=(string?)null,ownerIds=(string[]?)null}));Assert.Equal(JsonValueKind.Null,cleared.GetProperty("secondaryTreeName").ValueKind);Assert.Equal("",cleared.GetProperty("secondaryTreeIdDisplayText").GetString());Assert.Equal(JsonValueKind.Null,cleared.GetProperty("ownerIds").ValueKind);Assert.Empty(cleared.GetProperty("ownerNames").EnumerateArray());Assert.Equal("子",cleared.GetProperty("treeName").GetString());
                object MixedRow(string name,string second,string names)=>new Dictionary<string,object?>{{"记录名",name},{"树路径","根/子"},{"另一棵树",second},{"多个父记录",names},{"独立关系","父甲"},{"金额",11}};
                client.DefaultRequestHeaders.Add("importOnly","1");try{Assert.Equal(200,(await Import(a,MixedRow("混合导入","根","[\"父乙\"]"))).GetProperty("code").GetInt32());}finally{client.DefaultRequestHeaders.Remove("importOnly");}var imported=(await new SqlRowStore(session,catalog).ReadAsync(source)).Single(row=>Equals(row["name"],"混合导入"));Assert.Equal(new[]{b},JsonSerializer.Deserialize<string[]>((string)imported["owner_ids"]!));Assert.Equal(First,Convert.ToInt64(imported["secondary_tree_id"],CultureInfo.InvariantCulture));Assert.Equal(First+1000,Convert.ToInt64(imported["related_owner_id"],CultureInfo.InvariantCulture));
                before=await State();Assert.Equal(500,(await Import(a,MixedRow("组合先写","根","[\"父甲\"]"),MixedRow("组合后错","不存在","[\"父乙\"]"))).GetProperty("code").GetInt32());Assert.Equal(before,await State());Assert.Equal(500,(await Import(a,MixedRow("组合先写","根","[\"父甲\"]"),MixedRow("通知故障","根","[\"父乙\"]"))).GetProperty("code").GetInt32());Assert.Equal(before,await State());
                // 同一父ID别名导入须覆盖已存在的规范外键行，不新建重名孤行。
                var importedId=SqlRowStore.Id(imported);Assert.Equal(200,(await Import("0"+a,MixedRow("混合导入","根/子","[\"父甲\"]"))).GetProperty("code").GetInt32());var sameImport=(await new SqlRowStore(session,catalog).ReadAsync(source)).Single(row=>Equals(row["name"],"混合导入"));Assert.Equal(importedId,SqlRowStore.Id(sameImport));Assert.Equal(a,Convert.ToString(sameImport[ownerColumn],CultureInfo.InvariantCulture));
                // 父上下文与旧整表单合同共用整数身份，字符串存储不得保留数字别名造成父页无法回读。
                var aliasParent="0"+a;var alias=Data(await Child("add?parentId="+aliasParent,new{name="父ID数字别名",treeId=First.ToString(),relatedOwnerId="0"+b}));var aliasId=alias.GetProperty("id").GetString()!;Assert.Equal(a,alias.GetProperty(ownerJson).ToString());Assert.Equal(b,alias.GetProperty("relatedOwnerId").GetString());Assert.Equal("父乙",alias.GetProperty("relatedOwnerName").GetString());using(var detail=await client.GetAsync(childEndpoint+"detail/"+aliasId+"?parentId="+a))Assert.Equal(aliasId,Data(JsonSerializer.Deserialize<JsonElement>(await detail.Content.ReadAsStringAsync())).GetProperty("id").GetString());var aliasEcho=alias.EnumerateObject().ToDictionary(item=>item.Name,item=>(object?)item.Value.Clone());aliasEcho["name"]="数字别名回显";Assert.Equal(a,Data(await Child("update?parentId="+aliasParent,aliasEcho)).GetProperty(ownerJson).ToString());var aliasRows=Data(await Child("page",new{parentId=aliasParent})).GetProperty("records").EnumerateArray().ToArray();Assert.Contains(aliasRows,row=>row.GetProperty("id").GetString()==aliasId);
                client.DefaultRequestHeaders.Add("denySource","1");try{Assert.Equal(500,(await Child("page",new{parentId=a})).GetProperty("code").GetInt32());Assert.Equal(500,(await Child("cascadeTreePath80",new{leafId=First.ToString()})).GetProperty("code").GetInt32());}finally{client.DefaultRequestHeaders.Remove("denySource");}
                void AssertMixed(JsonElement row){Assert.Equal(b,row.GetProperty("relatedOwnerId").GetString());Assert.Equal("父乙",row.GetProperty("relatedOwnerName").GetString());Assert.Equal("子",row.GetProperty("treeName").GetString());Assert.Equal("根/子",row.GetProperty("treeIdDisplayText").GetString());Assert.Equal("根",row.GetProperty("secondaryTreeName").GetString());Assert.Equal("根",row.GetProperty("secondaryTreeIdDisplayText").GetString());Assert.Equal(new[]{a,b},row.GetProperty("ownerIds").EnumerateArray().Select(item=>item.GetString()));Assert.Equal(new[]{"父甲","父乙"},row.GetProperty("ownerNames").EnumerateArray().Select(item=>item.GetString()));}
            }
            client.DefaultRequestHeaders.Add("denySource","1");Assert.Equal(500,(await Post("page",new{parentId=a})).GetProperty("code").GetInt32());Assert.Equal(500,(await Post("cascadeTreePath25",new{leafId=First.ToString()})).GetProperty("code").GetInt32());
            verified=true;await File.WriteAllTextAsync(Path.Combine(evidence,"verified.json"),JsonSerializer.Serialize(new{nonce,type,nonRedundant,automatic,mixedSelfTreesAndMultiSelect=nonRedundant,verified,realGeneratedHttp=true,realMySql=true,sourceParentScope=true,sharedTargetCandidates=true,importWholeBatchRollback=true,parentLock1205=true,browser=false}));
        }
        catch(Exception error){await File.WriteAllTextAsync(Path.Combine(evidence,"failure.json"),JsonSerializer.Serialize(new{type=error.GetType().Name,error.Message,failedTestPreserved=true}));throw;}
        finally
        {
            observer.Release.TrySetResult();if(app is not null){await app.StopAsync();await app.DisposeAsync();}
            if(created){using var cleanup=new DatabaseSession(options);if((await new SchemaService(cleanup).PreviewAsync(catalog)).Changes.Count!=0)throw new InvalidOperationException("自有三表结构漂移，保留现场。");foreach(var name in names)await Execute(cleanup,"DROP TABLE "+cleanup.Provider.QuoteIdentifier(name));await using var independent=cleanup.Provider.CreateConnection(options);await independent.OpenAsync();foreach(var name in names){await using var command=independent.CreateCommand();command.CommandText="SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name=@name";var parameter=command.CreateParameter();parameter.ParameterName="name";parameter.Value=name;command.Parameters.Add(parameter);Assert.Equal(0,Convert.ToInt32(await command.ExecuteScalarAsync()));}await File.WriteAllTextAsync(Path.Combine(evidence,"cleanup.json"),JsonSerializer.Serialize(new{nonce,names,verified,independentTableAbsenceChecked=true,remaining=0}));}
            await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }
    /// <summary>原事务观察者仅对固定样本触发等待或失败，不伪造数据库结果。</summary>
    private sealed class ProbeObserver:IRecordMutationObserver
    {
        public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Release{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>有界等待保证失败测试不会无限持锁。</summary>
        public async Task BeforeCommitAsync(RecordMutationContext context,CancellationToken cancellationToken=default){if(!context.SubmittedFields.TryGetValue("name",out var name))return;if(Equals(name,"通知故障"))throw new InvalidOperationException("固定通知故障");if(Equals(name,"锁持有")){Entered.TrySetResult();await Release.Task.WaitAsync(TimeSpan.FromSeconds(25),cancellationToken);}}
    }
    /// <summary>固定Actor仅由宿主建立，测试头只能减权。</summary>
    private sealed class ProbeAuthorization(IHttpContextAccessor accessor):IRuntimeAuthorization
    {
        /// <summary>客户端父ID不作为项目身份。</summary>
        public RuntimeActor RequireActor()=>new(944,"来源父范围验收",false,Project.ToString(),"1");
        /// <summary>独立撤销来源、目标或普通写入动作，保持导入动作独立。</summary>
        public void RequirePagePermission(string pageId,string operation){var headers=accessor.HttpContext!.Request.Headers;if(headers.ContainsKey("denySource")&&pageId is "201" or "202" or "203"||headers.ContainsKey("denyTarget")&&pageId=="301"&&operation=="list"||headers.ContainsKey("importOnly")&&(operation is "create" or "update"||pageId is "301" or "401" or "402"&&operation=="list"))throw new UnauthorizedAccessException("固定测试撤权。");}
    }
    /// <summary>错误响应不能作为业务成功数据使用。</summary>
    private static JsonElement Data(JsonElement value){Assert.True(value.GetProperty("code").GetInt32()==200,value.ToString());return value.GetProperty("data");}
    /// <summary>固定随机样本SQL全部参数化，不接受HTTP动态SQL。</summary>
    private static async Task Execute(DatabaseSession session,string sql,params(string Name,object? Value)[] parameters){await using var connection=session.Provider.CreateConnection(session.Options);await connection.OpenAsync();await using var command=connection.CreateCommand();command.CommandText=sql;foreach(var(name,value)in parameters){var parameter=command.CreateParameter();parameter.ParameterName=name;parameter.Value=value??DBNull.Value;command.Parameters.Add(parameter);}await command.ExecuteNonQueryAsync();}
}
