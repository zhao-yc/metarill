using System.Reflection;
using System.Data;
using System.Data.Common;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Testing;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>同一元数据证明级联根/中/末全局缓存名称的候选、读写、维护和完整包没有分叉。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GlobalCrossCachedTargetGenerationTests
{
    /// <summary>普通业务页中的原下拉和级联共用全局发布字典，只维护当前层名称。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,true)]
    public Task Global_dictionary_list_can_share_an_original_cross_level(int mode,bool shared)=>
        VerifySharedDictionary(mode,shared,derived:false);

    /// <summary>共用的全局非冗余字典必须从实际联接读取名称，原下拉和级联使用同一发布页。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,true)]
    public Task Global_derived_dictionary_list_can_share_an_original_cross_level(int mode,bool shared)=>
        VerifySharedDictionary(mode,shared,derived:true);

    /// <summary>项目内字典的联接名称按实际项目范围供原下拉和级联共同使用。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,true)]
    public Task Project_derived_dictionary_list_can_share_an_original_cross_level(int mode,bool shared)=>
        VerifySharedDictionary(mode,shared,derived:true,projectScoped:true);

    /// <summary>原下拉重复发布页的全局名称副本筛选时，候选、回读和 Excel 使用同一个条件。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,true)]
    public Task Shared_global_dictionary_list_keeps_the_published_cache_filter(int mode,bool shared)=>
        VerifySharedDictionary(mode,shared,derived:false,nameFilter:true);

    /// <summary>非冗余字典的实时联接筛选在级联、下拉和 Excel 一起按实际发布页执行。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(1,true,false)]
    [InlineData(0,false,true)]
    [InlineData(1,true,true)]
    public Task Shared_derived_dictionary_list_keeps_the_published_join_filter(int mode,bool shared,bool projectScoped)=>
        VerifySharedDictionary(mode,shared,derived:true,projectScoped:projectScoped,nameFilter:true);

    /// <summary>共用下拉重复门店条件时，发布页仍以当前账号限定候选和 Excel。</summary>
    [Theory]
    [InlineData(0,false,true,false)]
    [InlineData(1,true,false,false)]
    [InlineData(0,false,true,true)]
    [InlineData(1,true,true,true)]
    public Task Shared_dictionary_list_keeps_the_published_account_filter(int mode,bool shared,bool derived,bool projectScoped)=>
        VerifySharedDictionary(mode,shared,derived,projectScoped,nameFilter:true,accountFilter:true);

    /// <summary>项目内下拉和级联重复声明项目等值时，真实候选和 Excel 仍按当前项目归属。</summary>
    [Theory]
    [InlineData(0,false,"int64")]
    [InlineData(1,true,"string")]
    public Task Shared_dictionary_list_keeps_the_explicit_project_filter(int mode,bool shared,string projectType)=>
        VerifySharedDictionary(mode,shared,derived:true,projectScoped:true,nameFilter:true,projectType:projectType);

    private static async Task VerifySharedDictionary(int mode,bool shared,bool derived,bool projectScoped=false,bool nameFilter=false,
        bool accountFilter=false,string? projectType=null)
    {
        const string ns="Example.SharedGlobalDictionary";
        var catalog=shared?GlobalCrossCachedTargetFixture.CreateShared(mode,"string","int64",shorter:false):
            GlobalCrossCachedTargetFixture.Create(mode,0,"string","int64");
        if(derived)catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=0;
        if(projectScoped)
        {
            foreach(var table in catalog.ConfigTables.Where(table=>table.Id is "1" or "2"))
            {
                table.Extra.Remove("scopeKind");
                catalog.ConfigColumns.Add(new(){Id=table.Id+"03",ConfigTableId=table.Id,YzProjectId="100",
                    ColumnName="yz_project_id",LogicalType=table.Id=="1"?projectType??"int64":"int64"});
            }
        }
        var role=shared?"area":"country";
        var levelField=role+"_id";
        var label=catalog.ConfigColumns.Single(column=>column.Id=="114");
        object raw=shared?1234567890.123456m:"共享名称";
        if(shared)
        {
            label.LogicalType="decimal";
            catalog.ConfigColumns.Single(column=>column.Id=="205").LogicalType="decimal";
        }
        var fixedFilter=shared?"lookup_name >= 1200":"lookup_name LIKE '共享%'";
        if(nameFilter)catalog.ConfigPages.Single(page=>page.Id=="10").WhereSql+=" AND "+fixedFilter;
        const string projectWhere="yz_project_id=@current_yz_project_id";
        if(projectType is not null)catalog.ConfigPages.Single(page=>page.Id=="10").WhereSql+=" AND "+projectWhere;
        const string accountWhere="store_id=@current_store_id";
        if(accountFilter)
        {
            foreach(var (tableId,pageId) in new[]{("1","10"),("3","30")})
            {
                catalog.ConfigColumns.Add(new(){Id=tableId+"66",ConfigTableId=tableId,YzProjectId="100",ColumnName="store_id",LogicalType="int64"});
                var published=catalog.ConfigPages.Single(page=>page.Id==pageId);
                published.WhereSql=string.Join(" AND ",new[]{published.WhereSql,accountWhere}.Where(value=>!string.IsNullOrWhiteSpace(value)));
            }
        }
        var listWhere=(nameFilter?fixedFilter:"status=1")+(accountFilter?" AND "+accountWhere:"")+
            (projectType is not null?" AND "+projectWhere:"");
        var list=new ColumnMetadata { Id="340",ConfigTableId="3",YzProjectId="100",ColumnName=levelField,LogicalType="string",
            Name="共享字典下拉",ControlKind="List",LinkConfigTableId="1",
            ControlDetail=JsonSerializer.Serialize(new {tableId="1",table="cached_global",pageId="10",nameField="lookup_name",
                whereSql=listWhere}) };
        catalog.ConfigColumns.Add(list);
        catalog.ConfigPageColumns.Add(new(){Id="30_340",ConfigPageId="30",ConfigColumnId=list.Id,YzProjectId="100",IsShow=1,IsEdit=1});

        var model=GenerationModel.Create(catalog,ns);
        var owner=model.Tables.Single(table=>table.Source.Id=="3");
        var page=Assert.Single(owner.Pages);
        var control=owner.Columns.Single(column=>column.Source.Id=="334");
        var write=CrossTableWriteCompilation.Resolve(model,owner,page,control);
        Assert.True(write.Definition is not null,write.Reason);
        var level=Assert.Single(write.Definition.Levels,item=>item.Id.Source.Id==list.Id);
        Assert.Equal("10",level.Read.Page.Source.Id);
        Assert.Equal(derived,level.Read.DerivedName);
        Assert.Equal(role+"_name",level.Name.Source.ColumnName);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-shared-global-dictionary");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var service=assembly.GetType(ns+".Generated.Services.CrossConsumerService",true)!;
            Assert.NotNull(service.GetMethod("OptionsSelected30_340Async"));
            Assert.NotNull(service.GetMethod("CrossOptions30_334Async"));
            var actor=new RuntimeActor(901,"全局级联下拉",false,"100","9") { StoreId=accountFilter?9007199254740993L:null };
            using var runtime=new SharedExcelReadTransport(assembly,ns,"CrossConsumer",pageId:"30",actor:actor,
                authorization:new CrossDictionaryAuthorization(actor),mysqlDialect:true);
            var id=shared?21L:11L;
            var row=new Dictionary<string,object?> { ["Id"]=id,["LookupName"]=raw,["Status"]=1 };
            if(accountFilter)row["StoreId"]=actor.StoreId;
            if(projectType is not null)row["YzProjectId"]=ProjectValue(actor.ProjectId);
            if(shared)
            {
                row["CountryId"]=11L;
                runtime.Add("CrossOtherA",new Dictionary<string,object?> { ["Id"]=11L,["Name"]="国甲",["YzProjectId"]=100L,["Status"]=1 });
            }
            runtime.Add("CachedGlobal",row);
            var denied=new Dictionary<string,object?>(row) { ["Id"]=91L,["Status"]=nameFilter?1:0,
                ["LookupName"]=nameFilter&&!accountFilter&&projectType is null?(shared?0m:"不匹配名称"):raw };
            if(accountFilter)denied["StoreId"]=actor.StoreId+1;
            if(projectType is not null)denied["YzProjectId"]=ProjectValue("101");
            runtime.Add("CachedGlobal",denied);
            long? selectedId=null;
            if(derived||nameFilter||accountFilter)runtime.Transport.QueryRows=ReadDictionary;
            var request=new CascadeTreeOptionsRequest { LevelKey=role,
                SelectedPath=JsonSerializer.SerializeToElement(shared?new Dictionary<string,string> { ["countryId"]="11" }:new()) };
            var candidate=await runtime.CrossOptions("334",request);
            var expected=MultiValueLabel.Text(label.LogicalType,raw);
            Assert.Equal(expected,Assert.Single(candidate).Text);
            var imported=await runtime.Parse(new() { ["共享字典下拉"]=expected });
            Assert.Equal(id.ToString(),imported[role+"Id"].GetString());
            // 已选回读必须保留发布页的状态筛选，不能借全局目标加载停用业务数据。
            runtime.Transport.QueryRows=ReadDictionary;
            selectedId=id;
            var selected=await runtime.SelectedOptions("340",new RelationOptionsSelectedRequest { SelectedIds=[id.ToString()] });
            Assert.Equal((id,expected),Assert.Single(selected));
            selectedId=91L;
            var hidden=await Assert.ThrowsAsync<InvalidOperationException>(()=>
                runtime.SelectedOptions("340",new RelationOptionsSelectedRequest { SelectedIds=["91"] }));
            Assert.Contains("不在当前可选范围",hidden.Message);
            if(accountFilter)
            {
                var missing=actor with{StoreId=null};
                using var noStore=new SharedExcelReadTransport(assembly,ns,"CrossConsumer",pageId:"30",actor:missing,
                    authorization:new CrossDictionaryAuthorization(missing),mysqlDialect:true);
                if(shared)noStore.Add("CrossOtherA",new Dictionary<string,object?> { ["Id"]=11L,["Name"]="国甲",["YzProjectId"]=100L,["Status"]=1 });
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>noStore.CrossOptions("334",request));
            }
            if(mode==1)
            {
                if(accountFilter)
                {
                    var maintenance=MixedRelationPropagationCompilation.ForModel(model);
                    Assert.Contains(role+"_name",maintenance.MixedSourceColumns["cross_consumer"]);
                }
                else
                {
                    var bindings=RelationPropagationCompilation.Bindings(model).Concat(RelationPropagationCompilation.DerivedBindings(model));
                    var binding=Assert.Single(bindings,item=>item.Source.Source.Id=="3"&&item.Foreign.Source.Id==list.Id);
                    Assert.Equal(role+"_name",binding.Cache.Source.ColumnName);
                    Assert.Equal(projectScoped?null:"10",binding.CrossTablePageId);
                }
                var output=Path.Combine(root,"package");
                new ApplicationPackager().Create(catalog,output,ns,NonRedundantApplicationFixture.Root());
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            }

            // 按生成查询的投影返回字典行。派生名称必须经过实际联接，而不是读取 R0 中不存在的物理列。
            DataTable ReadDictionary(string sql,DbParameterCollection parameters)
            {
                Assert.Contains("FROM `cached_global`",sql);
                Assert.Contains("`status`",sql);
                Assert.Contains(" AS `lookup_name`",sql);
                if(projectScoped)
                {
                    Assert.Contains("`yz_project_id`",sql);
                    Assert.Contains(parameters.Cast<DbParameter>(),parameter=>parameter.Value?.ToString()==catalog.YzProjectId);
                }
                else Assert.DoesNotContain("`yz_project_id`",sql);
                if(derived)Assert.Contains("JOIN `lookup`",sql);
                Assert.Contains(parameters.Cast<DbParameter>(),parameter=>parameter.Value?.ToString()=="1");
                if(nameFilter)
                {
                    var op=shared?">=":"LIKE";
                    var field=derived?"name":"lookup_name";
                    Assert.Single(System.Text.RegularExpressions.Regex.Matches(sql,$@"`{field}`(?:\s+END)?\s*{op}\s*@").Cast<System.Text.RegularExpressions.Match>());
                    Assert.Contains(parameters.Cast<DbParameter>(),parameter=>parameter.Value?.ToString()==(shared?"1200":"共享%"));
                }
                if(accountFilter)
                {
                    var account=Assert.Single(System.Text.RegularExpressions.Regex.Matches(sql,
                        @"`store_id`\s*=\s*@([A-Za-z0-9_]+)").Cast<System.Text.RegularExpressions.Match>());
                    Assert.Equal(actor.StoreId,Assert.IsType<long>(parameters.Cast<DbParameter>()
                        .Single(parameter=>parameter.ParameterName.TrimStart('@')==account.Groups[1].Value).Value));
                }
                if(projectType is not null)
                {
                    // 核对根字典的项目谓词，不借内层联接携带的同项目参数证明外层隔离。
                    var scopes=System.Text.RegularExpressions.Regex.Matches(sql,@"(?<![A-Za-z0-9_])(?:b|`b`)\.`yz_project_id`\s*=\s*@([A-Za-z0-9_]+)")
                        .Cast<System.Text.RegularExpressions.Match>().ToArray();
                    Assert.NotEmpty(scopes);
                    Assert.All(scopes,scope=>Assert.Equal(ProjectValue(actor.ProjectId),parameters.Cast<DbParameter>()
                        .Single(parameter=>parameter.ParameterName.TrimStart('@')==scope.Groups[1].Value).Value));
                }
                if(selectedId.HasValue)Assert.Contains(parameters.Cast<DbParameter>(),parameter=>Equals(selectedId.Value,parameter.Value));
                var rows=new DataTable();
                rows.Columns.Add("id",typeof(long));
                rows.Columns.Add("lookup_name",raw.GetType());
                var includeParent=sql.Contains(" AS `country_id`",StringComparison.Ordinal);
                if(includeParent)rows.Columns.Add("country_id",typeof(long));
                if(selectedId!=91L)rows.Rows.Add(includeParent?[id,raw,11L]:[id,raw]);
                return rows;
            }

            // 原项目标识按根字典列型绑定，字符串不经过数字往返。
            object ProjectValue(string id)=>projectType=="string"?id:long.Parse(id,System.Globalization.CultureInfo.InvariantCulture);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }

    /// <summary>列表辅助名称仍可显示，但只有实际开放字段的页面能提供原跨表级联和 Excel 范围。</summary>
    [Theory]
    [InlineData(0,0)]
    [InlineData(1,1)]
    public async Task Stored_cross_name_selects_the_explicit_dictionary_page(int mode,int role)
    {
        const string ns="Example.CrossExplicitDictionary";
        var catalog=GlobalCrossCachedTargetFixture.Create(mode,role,"string","int64");
        catalog.ConfigPages.Add(new(){Id="11",ConfigTableId="1",YzProjectId="100",YzAdminTypeId="9",WhereSql="status=2"});
        catalog.ConfigPageColumns.Add(new(){Id="11_113",ConfigPageId="11",ConfigColumnId="113",YzProjectId="100"});
        if(role>0)
            catalog.ConfigPageColumns.Add(new(){Id="11_parent",ConfigPageId="11",ConfigColumnId="p"+role,YzProjectId="100"});
        var model=GenerationModel.Create(catalog,ns);
        var target=model.Tables.Single(table=>table.Source.Id=="1");
        var auxiliary=target.Pages.Single(page=>page.Source.Id=="11");
        Assert.Contains(auxiliary.Readable,column=>column.Source.Id=="114");
        Assert.DoesNotContain(auxiliary.ListColumns.Concat(auxiliary.DetailColumns),column=>column.Source.Id=="114");
        var owner=model.Tables.Single(table=>table.Source.Id=="3");
        var page=Assert.Single(owner.Pages);
        var control=owner.Columns.Single(column=>column.Source.Id=="334");
        var read=CrossTableReadCompilation.Resolve(model,owner,page,control);
        Assert.True(read.Definition is not null,read.Reason);
        Assert.Equal("10",read.Definition.Levels[role].Page.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-explicit-dictionary");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(root,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var actor=new RuntimeActor(901,"级联字典测试",false,"100","9");
            using var runtime=new SharedExcelReadTransport(assembly,ns,"CrossConsumer",pageId:"30",actor:actor,
                authorization:new CrossDictionaryAuthorization(actor),mysqlDialect:true);
            var names=new[]{"国甲","区甲","城甲"};
            var keys=new[]{"country","area","place"};
            for(var index=0;index<keys.Length;index++)
            {
                var level=read.Definition.Levels[index];
                var row=new Dictionary<string,object?> { ["Id"]=11L+index*10, ["Status"]=1,
                    [level.Name.Property]=names[index] };
                if(!level.Target.IsGlobal)row["YzProjectId"]=100L;
                if(index>0)row[level.Parent!.Property]=1L+index*10;
                runtime.Add(level.Target.Name,row);
                if(index!=role)continue;
                row["Id"]=91L;
                row["Status"]=2;
                row[level.Name.Property]="其他字典页";
                runtime.Add(level.Target.Name,row);
            }
            var selectedPath=role==0?new Dictionary<string,string>():new() { ["countryId"]="11" };
            var options=await runtime.CrossOptions("334",new CascadeTreeOptionsRequest { LevelKey=keys[role],
                SelectedPath=JsonSerializer.SerializeToElement(selectedPath) });
            Assert.Equal(names[role],Assert.Single(options).Text);
            var path=string.Join('/',names);
            var parsed=await runtime.Parse(new() { ["区域"]=path });
            Assert.Equal("31",parsed["placeId"].GetString());
            if(mode==1)
            {
                runtime.Add("CrossConsumer",new Dictionary<string,object?> { ["Id"]=101L,["YzProjectId"]=100L,
                    ["CountryId"]="11",["AreaId"]="21",["PlaceId"]="31" });
                var exported=await runtime.Export();
                var column=exported.Headers.ToList().IndexOf("区域");
                Assert.True(column>=0);
                Assert.Equal(path,Assert.IsType<string>(Assert.Single(exported.Rows)[column]));
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(assembly.GetType(
                    ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                Assert.Contains("lookup_name",maintenance.MixedSourceColumns["cached_global"]);
                var output=Path.Combine(root,"package");
                new ApplicationPackager().Create(catalog,output,ns,NonRedundantApplicationFixture.Root());
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            }

            var extra=new PageColumnMetadata { Id="11_114",ConfigPageId="11",ConfigColumnId="114",YzProjectId="100" };
            catalog.ConfigPageColumns.Add(extra);
            Assert.NotEmpty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,ns)));
            catalog.ConfigPageColumns.Remove(extra);
            var published=catalog.ConfigPageColumns.Single(column=>column.Id=="10_114");
            published.IsShow=published.IsEdit=0;
            Assert.NotEmpty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,ns)));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }

    /// <summary>离线回执只允许原业务页面和参与路径的真实字典页。</summary>
    private sealed class CrossDictionaryAuthorization(RuntimeActor actor):IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string page,string operation)
        {
            if(operation=="export"){Assert.Equal("30",page);return;}
            Assert.Equal("list",operation);
            Assert.Contains(page,new[]{"10","30","40","50"});
        }
    }

    /// <summary>全局层条件直接读取已发布的名称副本，覆盖首、中、末层和按来源行回填。</summary>
    [Theory]
    [InlineData(0,0,false)]
    [InlineData(1,1,false)]
    [InlineData(1,2,true)]
    [InlineData(0,0,false,"int64")]
    [InlineData(1,1,false,"string")]
    [InlineData(1,2,true,"int64")]
    public async Task Global_stored_cross_condition_is_kept_in_reads_and_maintenance(int mode,int role,bool account,
        string? projectType=null)
    {
        const string application="Example.GlobalStoredCrossCondition";
        var catalog=GlobalCrossCachedTargetFixture.Create(mode,role,"string","int64");
        var target=catalog.ConfigPages.Single(page=>page.Id=="10");
        var source=catalog.ConfigPages.Single(page=>page.Id=="30");
        target.WhereSql+=" AND lookup_name LIKE '可选%'";
        if(projectType is not null)
        {
            // 此处测试项目限定的物理名称，避免把字典自身的普通全局名称副本配置带入。
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="113");
            catalog.ConfigPageColumns.RemoveAll(column=>column.ConfigColumnId=="113");
            var name=catalog.ConfigColumns.Single(column=>column.Id=="114");
            name.Extra.Remove("isJoinColumn");
            name.Extra.Remove("columnFullName");
            catalog.ConfigColumns.Add(new(){Id="103",ConfigTableId="1",YzProjectId="100",ColumnName="yz_project_id",LogicalType=projectType});
            if(mode==0)catalog.ConfigTables.Single(item=>item.Id=="1").IsRongyu=0;
            target.WhereSql+=" AND yz_project_id=@current_yz_project_id";
        }
        if(account)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="166",ConfigTableId="1",YzProjectId="100",ColumnName="store_id",LogicalType="int64"},
                new(){Id="366",ConfigTableId="3",YzProjectId="100",ColumnName="store_id",LogicalType="int64"}
            ]);
            target.WhereSql+=" AND store_id=@current_store_id";
            source.WhereSql+=" AND store_id=@current_store_id";
        }

        var model=GenerationModel.Create(catalog,application);
        var table=model.Tables.Single(item=>item.Source.Id=="3");
        var page=Assert.Single(table.Pages);
        var control=table.Columns.Single(column=>column.Source.Id=="334");
        var proof=CrossTableWriteCompilation.Resolve(model,table,page,control);
        Assert.True(proof.Definition is not null,proof.Reason);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var before=JsonSerializer.Serialize(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-stored-cross-condition");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,application);
            var code=await File.ReadAllTextAsync(Path.Combine(generated,"Services/CrossConsumerService.g.cs"));
            Assert.Contains($"CrossCondition30_334_{role}",code);
            Assert.Contains("CrossExcelResolve",code);
            if(projectType is not null)
                Assert.Contains("query=query.Where(row=>row.YzProjectId=="+
                    (projectType=="string"?"actor.ProjectId":"long.Parse(actor.ProjectId,CultureInfo.InvariantCulture)")+");",code);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(application+".Generated.Services.CrossConsumerService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
            var projectPredicate=projectType=="string"?".`yz_project_id`=@project_scope_text":".`yz_project_id`=@project_scope_number";
            if(mode==0)
            {
                var read=Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan30",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var mysql=Assert.IsType<MySqlNonRedundantReadPlan>(typeof(NonRedundantReadPlan).GetProperty("MySql",hidden)!.GetValue(read));
                var sql=Assert.IsType<string>(mysql.GetType().GetProperty("From",hidden)!.GetValue(mysql));
                Assert.Contains(".`lookup_name` LIKE",sql);
                if(projectType is not null)Assert.Contains(projectPredicate,CrossJoin(sql));
            }
            else
            {
                var type=assembly.GetType(application+".Generated.GeneratedRelationMaintenance",true)!;
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(type.GetProperty("Catalog")!.GetValue(null));
                var cache=new[]{"country_name","area_name","place_name"}[role];
                if(account)
                {
                    var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
                    var plan=plans["3"]!;
                    Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                    var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
                    var from=Assert.IsType<string>(read.GetType().GetProperty("From",hidden)!.GetValue(read));
                    Assert.Contains(".`lookup_name` LIKE",from);
                    Assert.Contains("b.`store_id`",from);
                    if(projectType is not null)Assert.Contains(projectPredicate,CrossJoin(from));
                    Assert.Contains(cache,maintenance.MixedSourceColumns["cross_consumer"]);
                }
                else
                {
                    var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
                    var plan=plans["3"]!;
                    Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                    var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
                    var from=Assert.IsType<string>(read.GetType().GetProperty("From",hidden)!.GetValue(read));
                    Assert.Contains(".`lookup_name` LIKE",CrossJoin(from));
                    if(projectType is not null)Assert.Contains(projectPredicate,CrossJoin(from));
                    var propagation=maintenance.GetType().GetProperty("Propagation",hidden)!.GetValue(maintenance)!;
                    var values=Assert.IsAssignableFrom<System.Collections.IEnumerable>(propagation.GetType().GetProperty("Bindings",hidden)!.GetValue(propagation));
                    var binding=Assert.Single(values.Cast<object>(),item=>item.GetType().GetProperty("Cache")!.GetValue(item) as string==cache);
                    var condition=binding.GetType().GetProperty("PublishedCondition")!.GetValue(binding);
                    Assert.NotNull(condition);
                    if(projectType is not null)
                        Assert.True(Assert.IsType<bool>(binding.GetType().GetProperty("PublishedTargetProject")!.GetValue(binding)));
                    Assert.Contains("lookup_name",Assert.IsAssignableFrom<IReadOnlyList<string>>(condition.GetType().GetProperty("Fields")!.GetValue(condition)));
                    var generatedMutation=assembly.GetType(application+".Generated.GeneratedRelationMutation",true)!;
                    Assert.NotNull(generatedMutation.GetField("Plan",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                    var app=Path.Combine(directory,"full");
                    new ApplicationPackager().Create(catalog,app,application,NonRedundantApplicationFixture.Root());
                    foreach(var operation in new[]{"restore","build"})
                        await NonRedundantApplicationFixture.BuildAsync(app,operation);
                }
            }
            Assert.Equal(before,JsonSerializer.Serialize(catalog));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}

        static string CrossJoin(string from)=>Assert.Single(from.Split(" LEFT JOIN "),
            part=>part.StartsWith("`cached_global` ",StringComparison.Ordinal));
    }

    /// <summary>即使显示使用物理字段，筛选副本仍须通过同一实际字典的终点证明。</summary>
    [Fact]
    public void Global_stored_cross_condition_rejects_a_mismatched_terminal()
    {
        var catalog=GlobalCrossCachedTargetFixture.Create(0,0,"string","int64");
        var table=catalog.ConfigTables.Single(record=>record.Id=="1");
        var page=catalog.ConfigPages.Single(record=>record.Id=="10");
        page.WhereSql+=" AND lookup_name LIKE '可选%'";
        var cache=catalog.ConfigColumns.Single(column=>column.Id=="114");
        cache.Extra["columnFullName"]=JsonSerializer.SerializeToElement("lookup.status");
        Assert.Throws<NotSupportedException>(()=>GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,table,page));
    }

    /// <summary>用生成的真实筛选和排序方法验证独立／共享路径及全局目标账号范围。</summary>
    [Theory]
    [InlineData(false, "list")]
    [InlineData(true, "edit")]
    public async Task R0_cross_level_names_filter_and_order_by_the_published_path(bool shared, string exportMode)
    {
        const string application = "Example.CrossNameQueries";
        var catalog = shared
            ? GlobalCrossCachedTargetFixture.CreateShared(0, "string", "int64", shorter: true)
            : GlobalCrossCachedTargetFixture.Create(0, 2, "int64", "string");
        var configuredPage = catalog.ConfigPages.Single(page => page.Id == "30");
        configuredPage.Extra["exportMethod"] = JsonSerializer.SerializeToElement(exportMode);
        var orderedName = shared ? "area_name" : "place_name";
        var orderedKey = GenerationModel.Camel(orderedName);
        configuredPage.OrderBy = shared ? orderedName + ", id asc" : orderedName;
        catalog.ConfigPages.Single(page => page.Id == "10").WhereSql += " AND store_id=@current_store_id";
        catalog.ConfigColumns.Add(new()
        {
            Id = "166", ConfigTableId = "1", YzProjectId = "100", ColumnName = "store_id",
            Name = "门店", LogicalType = "int64"
        });
        foreach (var (id, field, label, match) in new[]
        {
            ("371", "country_name", "国家名称", "like"),
            ("372", orderedName, "末级名称", "exact")
        })
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = id, ConfigTableId = "3", YzProjectId = "100", ColumnName = field,
                Name = label, LogicalType = "string", ControlKind = "Text"
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "30_" + id, ConfigPageId = "30", ConfigColumnId = id, YzProjectId = "100",
                IsShow = 1, IsEdit = 1, Extra = new()
                {
                    ["isSearch"] = JsonSerializer.SerializeToElement(1),
                    ["isSort"] = JsonSerializer.SerializeToElement(1),
                    ["searchType"] = JsonSerializer.SerializeToElement(match)
                }
            });
        }
        var model = GenerationModel.Create(catalog, application);
        var table = model.Tables.Single(table => table.Source.Id == "3");
        var page = table.Pages.Single(item => item.Source.Id == "30");
        var plan = NonRedundantReadCompilation.ForPage(model, table, page);
        Assert.Contains("country_name", plan.Dependencies);
        Assert.Contains(orderedName, plan.Dependencies);
        Assert.DoesNotContain(page.Writable, column => column.Source.ColumnName == orderedName);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-r0-cross-name-queries");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var generated = Path.Combine(directory, "generated");
        try
        {
            new CSharpGenerator().Generate(catalog, generated, application);
            var list = File.ReadAllText(Path.Combine(generated, "frontend/pages/yzp/cross_consumer-list-30.vue"));
            var source = File.ReadAllText(Path.Combine(generated, "Services/CrossConsumerService.g.cs"));
            Assert.Contains("countryName", list);
            Assert.Contains(orderedKey, list);
            Assert.Contains("yzp-cascade-tree", list);
            Assert.Contains("StatisticsAsync(ReadPlan30.BindAccount(actor)", source);
            Assert.Contains("RowsAsync(ExportReadPlan30.BindAccount(actor)", source);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(application + ".Generated.Services.CrossConsumerService", throwOnError: true)!;
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var lookup = service.GetMethod("ReadFilters30", flags)!;
            var order = service.GetMethod("ReadOrder30", flags)!;
            var actor = new RuntimeActor(57, "测试账号", false, "100", "9") { StoreId = 31 };
            var request = new PageRequest
            {
                Filters = new()
                {
                    ["countryName"] = JsonSerializer.SerializeToElement("国%甲"),
                    [orderedKey] = JsonSerializer.SerializeToElement("末级乙")
                }
            };
            var filters = Assert.IsAssignableFrom<IReadOnlyList<FixedReadFilter>>(lookup.Invoke(null, [request, actor]));
            var ancestor = Assert.Single(filters, filter => filter.Field == "country_name");
            Assert.Equal(FixedReadComparison.LikePattern, ancestor.Comparison);
            Assert.Equal("国%甲", ancestor.Value);
            var leaf = Assert.Single(filters, filter => filter.Field == orderedName);
            Assert.Equal(FixedReadComparison.Equal, leaf.Comparison);
            Assert.Equal("末级乙", leaf.Value);
            Assert.Equal(new[] { new FixedReadOrder(orderedName, true), new FixedReadOrder("id", !shared) },
                Assert.IsAssignableFrom<IReadOnlyList<FixedReadOrder>>(order.Invoke(null, [request])));
            request.OrderBy = new() { Column = "countryName", Order = "ascending" };
            FixedReadOrder[] expected = shared
                ? [new("country_name"), new(orderedName, true), new("id")]
                : [new("country_name"), new(orderedName, true)];
            Assert.Equal(expected, Assert.IsAssignableFrom<IReadOnlyList<FixedReadOrder>>(order.Invoke(null, [request])));

            foreach (var field in new[] { "ReadPlan30", "ExportReadPlan30" })
            {
                var runtimePlan = Assert.IsType<NonRedundantReadPlan>(service.GetField(field, flags)!.GetValue(null));
                Assert.NotSame(runtimePlan, runtimePlan.BindAccount(actor));
                Assert.Throws<UnauthorizedAccessException>(() => runtimePlan.BindAccount(actor with { StoreId = null }));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>同一固定条件生成到读取、写入锁、业务按钮、覆盖导入和带附件的完整应用。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fixed_cross_page_conditions_generate_for_reads_mutations_import_and_files(bool shared)
    {
        const string application="Example.LogicalPageCondition";
        var catalog=shared?GlobalCrossCachedTargetFixture.CreateShared(0,"string","int64",shorter:true)
            :GlobalCrossCachedTargetFixture.Create(0,2,"int64","string");
        var source=catalog.ConfigPages.Single(page=>page.Id=="30");
        var name=shared?"warehouse_name":"place_name";
        var country=shared?"'9007199254740993'":"9007199254740993";
        source.WhereSql+=$" AND country_id={country} AND {name} LIKE '甲%乙' AND name <> '隐藏'";
        source.IsDelete=1;
        catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="name").SortNo=-10;
        source.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        source.Extra["exportMethod"]=JsonSerializer.SerializeToElement(shared?"edit":"list");
        var target=catalog.ConfigPages.Single(page=>page.Id=="10");
        target.WhereSql+=" AND store_id=@current_store_id";
        catalog.ConfigColumns.Add(new(){Id="166",ConfigTableId="1",ColumnName="store_id",YzProjectId="100",LogicalType="int64"});
        var model=GenerationModel.Create(catalog,application);
        var table=model.Tables.Single(table=>table.Source.Id=="3");
        var page=Assert.Single(table.Pages);
        Assert.Equal(new[]{"country_id",name},page.Condition!.CrossFields.Order(StringComparer.Ordinal));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-r0-cross-page-condition");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        var generated=Path.Combine(directory,"generated");
        try
        {
            new CSharpGenerator().Generate(catalog,generated,application);
            var code=File.ReadAllText(Path.Combine(generated,"Services/CrossConsumerService.g.cs"));
            Assert.Contains("CrossConditionPlan30.BindAccount(actor),PageCondition30",code);
            Assert.Contains("ApplyCondition(query,session",code);
            Assert.Contains("locking:true).Where",code);
            Assert.Contains("ReadAgentRecord30Async",code);
            Assert.Contains("ButtonRecordQuery30",code);
            Assert.Contains("Import30Async",code);
            Assert.Contains("Export30Async",code);
            Assert.Contains("RowsAsync(ExportReadPlan30.BindAccount(actor)",code);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(application+".Generated.Services.CrossConsumerService",true)!;
            const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
            var plan=Assert.IsType<NonRedundantReadPlan>(service.GetField("CrossConditionPlan30",flags)!.GetValue(null));
            Assert.Equal(new[]{"id"},plan.OutputTypes.Keys);
            var actor=new RuntimeActor(29,"测试用户",false,"100","9");
            Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor));
            Assert.NotSame(plan,plan.BindAccount(actor with{StoreId=38}));
        }
        finally {await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>混合字符串与整数的跨表链沿原候选、路径、Excel 和维护执行。</summary>
    [Theory]
    [InlineData(0,"physical","int32")]
    [InlineData(1,"physical","int64")]
    [InlineData(0,"derived","int64")]
    [InlineData(1,"derived","int32")]
    [InlineData(0,"cached","int32")]
    [InlineData(1,"cached","int64")]
    [InlineData(0,"shared","int64")]
    [InlineData(1,"shared","int32")]
    [InlineData(0,"own","int64")]
    [InlineData(1,"repeated","int32")]
    public async Task Integer_cross_level_drives_original_paths_and_workbook(int mode,string shape,string type)
    {
        const string application = "Example.IntegerCrossLevel";
        const string prefix = "integer_cross";
        var catalog = shape switch
        {
            "cached" => GlobalCrossCachedTargetFixture.Create(mode,1,"string","int64",true),
            "shared" => SharedCrossParentGenerationTests.Catalog(prefix,"string","int64",shorter:true),
            "derived" => NonRedundantCrossTargetsTests.Catalog(prefix,"string","int64","mixed"),
            "own" => NonRedundantCrossSourceTests.Catalog(prefix,1,"string","int64",false),
            "repeated" => RedundantRepeatedCrossSourceTests.Catalog(prefix,5,"string","int64",custom:true),
            _ => RedundantMultiNameCacheTests.Published(CrossTableNameCacheGenerationTests.Catalog(prefix,"string","int64",false))
        };
        var ownerId = shape == "cached" ? "3" : "2";
        var pageId = shape == "cached" ? "30" : "201";
        catalog.ConfigTables.Single(table => table.Id == ownerId).IsRongyu = mode;
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == pageId);
        sourcePage.IsImport = sourcePage.IsExport = 1;

        var names = shape switch
        {
            "cached" => catalog.ConfigColumns.Where(column => column.Id == "114" || column.ConfigTableId == "2" && column.ColumnName == "name"),
            "own" => catalog.ConfigColumns.Where(column => column.ConfigTableId == ownerId && column.ColumnName == "name"),
            "repeated" => catalog.ConfigColumns.Where(column => column.Id is "280" or "282"),
            _ => catalog.ConfigColumns.Where(column => column.ColumnName == "name" &&
                (column.ConfigTableId == "4" || shape == "derived" && column.ConfigTableId == "6"))
        };
        Assert.NotEmpty(names);
        foreach (var name in names) name.LogicalType = type;

        var model = GenerationModel.Create(catalog,application);
        var owner = model.Tables.Single(table => table.Source.Id == ownerId);
        var page = owner.Pages.Single(candidate => candidate.Source.Id == pageId);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var plans = CrossTableWriteCompilation.ForService(model,owner,page);
        Assert.NotEmpty(plans);
        Assert.All(plans,plan => Assert.Contains(plan.Levels,level => level.Read.Name.Source.LogicalType == type && level.Name.Type == "string?"));
        if (mode == 1)
        {
            var maintenance = MixedRelationPropagationCompilation.ForModel(model);
            var tables = (System.Collections.IDictionary)typeof(Metarill.Data.Relations.RelationMaintenanceCatalog)
                .GetProperty("Plans",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(maintenance)!;
            var result = tables[ownerId]!;
            Assert.Null(result.GetType().GetProperty("Error")!.GetValue(result));
        }

        var boundary = Path.Combine(Path.GetTempPath(),"metarill-integer-cross-level");
        var directory = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,application);
            var service = await File.ReadAllTextAsync(Path.Combine(output,"Services",owner.Name+"Service.g.cs"));
            Assert.Contains((type == "int32" ? "int" : "long")+".TryParse(text,NumberStyles.AllowLeadingSign",service);
            Assert.Contains("!=text)return [];",service);
            Assert.Contains("CrossExcelResolve",service);
            Assert.Contains("?.ToString(CultureInfo.InvariantCulture)",service);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var generated = assembly.GetType(application+".Generated.Services."+owner.Name+"Service",throwOnError:true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(generated.TypeHandle);
        }
        finally
        {
            if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }

    /// <summary>八个模式保持物理父键、各级固定页、三个缓存及原文件/维护/导入导出入口。</summary>
    [Theory][InlineData(0,0,"string","string",false)][InlineData(1,0,"string","string",false)][InlineData(0,1,"string","int64",false)][InlineData(1,1,"string","int64",false)]
    [InlineData(0,2,"int64","string",false)][InlineData(1,2,"int64","string",false)][InlineData(0,0,"int64","int64",true)][InlineData(1,0,"int64","int64",true)]
    public void Cached_roles_have_complete_generation_and_maintenance(int mode,int role,string key,string parent,bool allGlobal)
    {
        var c=GlobalCrossCachedTargetFixture.Create(mode,role,key,parent,allGlobal);var before=JsonSerializer.Serialize(c);var model=GenerationModel.Create(c,"Example.GlobalCrossCachedTarget");var gaps=GenerationCapabilityAudit.Collect(model);Assert.Empty(gaps);CrossTableExcelApplicationPreparer.RequireCurrent(c,model.Namespace);var table=model.Tables.Single(x=>x.Source.Id=="3");var page=table.Pages.Single(x=>x.Source.Id=="30");var chain=Assert.Single(CrossTableReadCompilation.ForPage(model,table,page));Assert.Equal(3,chain.Levels.Count);Assert.Equal("114",chain.Levels[role].Name.Source.Id);Assert.Equal("10",chain.Levels[role].Page.Source.Id);
        var bindings=RelationPropagationCompilation.Bindings(model).Where(x=>x.Source.Source.Id=="3").ToArray();Assert.Equal(mode==1?3:0,bindings.Length);if(mode==1)Assert.Contains(bindings,x=>x.Value.Source.Id=="114"&&x.CrossTablePageId=="10");var maintenance=MixedRelationPropagationCompilation.ForModel(model);Assert.Contains("lookup_name",maintenance.MixedSourceColumns["cached_global"]);Assert.Contains(page.Writable,x=>x.Source.Id=="339");Assert.Equal(before,JsonSerializer.Serialize(c));
    }
    /// <summary>保留原导入导出，内部包继续拒绝更新；公开 R0／R1 均经原三动作升级。</summary>
    [Theory][InlineData(0,0,"string","string",false)][InlineData(1,1,"string","int64",false)][InlineData(0,2,"int64","string",false)][InlineData(1,0,"int64","int64",true)]
    public async Task Unpublished_prepared_application_builds_and_runs_original_cascade_with_cached_names(int mode,int role,string key,string parent,bool allGlobal)
    {
        var c=GlobalCrossCachedTargetFixture.Create(mode,role,key,parent,allGlobal);var repository=NonRedundantApplicationFixture.Root();var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-cross-cached-target");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");
        try
        {
            var publication=Path.Combine(directory,"published");new ApplicationPackager().Create(c,publication,"Example.GlobalCrossCachedTarget",repository);
            var prepared=new CrossTableExcelApplicationPreparer().Prepare(c,output,"Example.GlobalCrossCachedTarget",repository);Assert.Empty(prepared.BackendGaps);Assert.False(File.Exists(Path.Combine(output,".metarill-package.json")));using(var marker=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output,CrossTableExcelApplicationPreparer.Marker)))){Assert.False(marker.RootElement.GetProperty("readyForPublication").GetBoolean());Assert.Equal("web-database-v1",marker.RootElement.GetProperty("authenticationProfile").GetString());}
            var actual=JsonSerializer.Deserialize<MetadataCatalog>(await File.ReadAllTextAsync(Path.Combine(output,"backend/metadata/project.json")),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;Assert.Equal(1,actual.ConfigPages.Single(x=>x.Id=="30").IsImport);Assert.Equal(1,actual.ConfigPages.Single(x=>x.Id=="30").IsExport);
            var hand=Path.Combine(output,"backend/generated/Services/CrossConsumerService.cs");await File.WriteAllTextAsync(hand,"namespace Example.GlobalCrossCachedTarget.Generated.Services;\npublic partial class CrossConsumerService { /// <summary>手写规则必须受重复生成保护。</summary>\npublic string PreservedBusinessRule()=>\"原手写规则\"; }\n");var bytes=await File.ReadAllBytesAsync(hand);for(var round=0;round<2;round++){new CSharpGenerator().Generate(c,Path.Combine(output,"backend/generated"),"Example.GlobalCrossCachedTarget");Assert.Equal(bytes,await File.ReadAllBytesAsync(hand));}
            var ordinary=Path.Combine(directory,"ordinary");var baseline=CrossTableExcelApplicationPreparer.RequireCurrent(c,"Example.GlobalCrossCachedTarget").Baseline;new ApplicationPackager().Create(baseline,ordinary,"Example.GlobalCrossCachedTarget",repository);Assert.ThrowsAny<Exception>(()=>new LocalGenerationUpdater().Preview(ordinary,output,["generate-project-config","sync-runtime","generate-all-page"]));
            {
                // 历史内部准备包仍不能交给更新器；公开Full候选走原三动作并保留本机手写扩展。
                var targetHand=Path.Combine(ordinary,"backend/generated/Services/CrossConsumerService.cs");await File.AppendAllTextAsync(targetHand,"\n// 更新公开R0路径Excel时保留旧工程业务。\n");var retained=await File.ReadAllBytesAsync(targetHand);
                var updater=new LocalGenerationUpdater();var pages=updater.Preview(ordinary,publication,["generate-all-page"]);Assert.False(pages.CanApply);Assert.Contains("generate-project-config",pages.RequiredActions);
                var plan=updater.Preview(ordinary,publication,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);Assert.Equal("committed",updater.Apply(plan,plan.PlanSha256).Status);Assert.Equal(retained,await File.ReadAllBytesAsync(targetHand));
                var updated=JsonSerializer.Deserialize<MetadataCatalog>(await File.ReadAllTextAsync(Path.Combine(ordinary,"backend/metadata/project.json")),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;Assert.Equal(1,updated.ConfigPages.Single(page=>page.Id=="30").IsImport);Assert.Equal(1,updated.ConfigPages.Single(page=>page.Id=="30").IsExport);
            }
            var build=NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??"dotnet",output);foreach(var arg in new[]{"build","backend/Application.Host/Application.Host.csproj","-c","Release","-warnaserror","--verbosity","quiet","--disable-build-servers"})build.ArgumentList.Add(arg);await NonRedundantApplicationFixture.RunAsync(build);
            var probe=NonRedundantApplicationFixture.Start("node",output);probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"GlobalCrossCachedTargetVueProbe.mjs"));probe.ArgumentList.Add(output);await NonRedundantApplicationFixture.RunAsync(probe);
            // 正式Production/Web匿名请求应先在身份边界401，不访问不可达离线库；这不是正式登录或业务验收。
            var hostDirectory=Path.Combine(output,"backend/Application.Host");var host=NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??"dotnet",hostDirectory);host.ArgumentList.Add(Path.Combine(hostDirectory,"bin/Release/net10.0/Application.Host.dll"));host.Environment["ASPNETCORE_ENVIRONMENT"]="Production";host.Environment["DOTNET_ENVIRONMENT"]="Production";host.Environment["Authentication__Mode"]="Web";host.Environment["Authentication__DevelopmentBootstrap__Enabled"]="false";host.Environment["Database__Provider"]="mysql";host.Environment["Database__ExpectedDatabase"]="offline";host.Environment["Database__ConnectionString"]="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1";host.Environment["Files__RootDirectory"]=Path.Combine(directory,"uploads");host.Environment["Exports__RootDirectory"]=Path.Combine(directory,"exports");
            var hostLogs=Path.Combine(repository,".local/global-cross-cached-target-hosts",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(hostLogs);host.Environment["METARILL_TEST_PROCESS_EVIDENCE_DIRECTORY"]=hostLogs;
            await using(var running=await FreshHost.StartAsync(host,"/health")){foreach(var action in new[]{"page","importDatas30","initExport","cascadeTreeOptions334"})await FreshWebHttp.SendAsync(running.Client,HttpMethod.Post,"/api/admin/auto/cross_consumer/30/"+action,new{},System.Net.HttpStatusCode.Unauthorized);}
            foreach(var file in new[]{"components/yzp-cascade-tree/yzp-cascade-tree.vue","common/yzp_runtime/detailLayoutRuntime.js"})Assert.Equal(File.ReadAllBytes(Path.Combine(repository,"frontend/metarill_uni_admin",file)),File.ReadAllBytes(Path.Combine(output,"frontend",file)));
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>缓存字段不能伪造上游发布、页归属、标量父键或原物理条件，完整包在落盘前拒绝。</summary>
    [Theory][InlineData("producerProject")][InlineData("privateTerminal")][InlineData("pageForeign")][InlineData("pageVariable")][InlineData("cacheCondition")][InlineData("path")][InlineData("parentJoin")][InlineData("fakeOther")]
    public void Invalid_cached_role_rejects_complete_package_before_staging(string kind)
    {
        var c=GlobalCrossCachedTargetFixture.Create(1,1,"string","int64",true);
        switch (kind)
        {
            case "producerProject":
                c.ConfigColumns.Add(new(){Id="199",ConfigTableId="1",YzProjectId="100",ColumnName="yz_project_id",LogicalType="int64"});
                break;
            case "privateTerminal":
                c.ConfigTables.Single(table=>table.Id=="2").Extra.Clear();
                break;
            case "pageForeign":
                c.ConfigPages.Single(page=>page.Id=="10").YzProjectId="101";
                break;
            case "pageVariable":
                c.ConfigPages.Single(page=>page.Id=="10").WhereSql="id=@parent_id";
                break;
            case "cacheCondition":
                // 已发布的派生名称可参与固定条件，未定义的名称字段仍不得发布。
                c.ConfigPages.Single(page=>page.Id=="10").WhereSql="unpublished_lookup='甲'";
                break;
            case "path":
                c.ConfigColumns.Single(column=>column.Id=="114").Extra["columnFullName"]=JsonSerializer.SerializeToElement("unknown.name");
                break;
            case "parentJoin":
                c.ConfigColumns.Single(column=>column.Id=="p1").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
                break;
            case "fakeOther":
                c.ConfigColumns.Single(column=>column.Id=="405").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
                break;
        }
        var output=Path.Combine(Path.GetTempPath(),"metarill-global-cross-cached-invalid",Guid.NewGuid().ToString("N"));Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(c,output,"Example.InvalidGlobalCrossCachedTarget",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output));
    }
}
