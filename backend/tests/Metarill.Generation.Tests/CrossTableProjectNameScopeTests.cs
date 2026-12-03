using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Metarill.Testing;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>项目内派生层名在候选、列表与缓存使用该层页面实际绑定的下拉。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class CrossTableProjectNameScopeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scoped_dictionary_is_used_by_project_cross_table_names(bool redundant)
    {
        var catalog=Catalog(redundant);
        const string package="Example.LocalCrossDictionary";
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-local-cross-names");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),package);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(package+".Generated.Services.NrCrossFullSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            const BindingFlags plans=BindingFlags.Static|BindingFlags.NonPublic;
            var actor=new RuntimeActor(33,"实际门店",false,catalog.YzProjectId,"5"){StoreId=9007199254740993L};
            var candidate=Assert.IsType<NonRedundantReadPlan>(service.GetField("CrossTargetPlan201_25_0",plans)!.GetValue(null));
            Verify(candidate,actor);
            var code=File.ReadAllText(Path.Combine(directory,"generated/Services/NrCrossFullSourceService.g.cs"));
            Assert.Contains("CrossTargetPlan201_25_0.BindAccount(actor)",code);
            Assert.Contains("return await CrossTargetRows201_25_0Async(actor,filters,2,currentRead,ct)",code);
            Assert.NotNull(service.GetMethod("Export201Async"));
            if(redundant)
            {
                VerifyMaintenance(assembly,package);
            }
            else
            {
                var list=Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan201",plans)!.GetValue(null));
                Verify(list,actor);
                Assert.Contains("ReadPlan201.BindAccount(actor)",code);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>冗余目标按真实存储副本筛选，业务、附件及维护共用物理项目和已发布的页面条件。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public async Task Cross_target_materialized_conditions_survive_publication(bool redundant,bool account)
    {
        const string package="Example.StoredCrossCondition";
        var catalog=StoredConditionCatalog(redundant,account);
        var model=GenerationModel.Create(catalog,package);
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        var page=source.Pages.Single(candidate=>candidate.Source.Id=="201");
        var control=source.Columns.Single(column=>column.Source.Id=="25");
        var proof=CrossTableWriteCompilation.Resolve(model,source,page,control);
        Assert.True(proof.Definition is not null,proof.Reason);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var registry=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
        var frozen=registry.Catalogs.Single();
        Assert.NotNull(registry.GetType().GetMethod("PageScope",BindingFlags.Instance|BindingFlags.NonPublic)!
            .Invoke(registry,[frozen,frozen.ConfigPages.Single(item=>item.Id=="202")]));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-stored-cross-condition");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,package);
            var code=await File.ReadAllTextAsync(Path.Combine(output,"Services/NrCrossFullSourceService.g.cs"));
            Assert.Contains("CrossCondition201_25_0",code);
            Assert.Contains("company_name",code);
            Assert.Contains("CrossExcelFind201_25Async",code);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(package+".Generated.Services.NrCrossFullSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
            if(redundant)
            {
                var type=assembly.GetType(package+".Generated.GeneratedRelationMaintenance",true)!;
                var published=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(type.GetProperty("Catalog")!.GetValue(null));
                var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(published.GetType().GetProperty("Plans",hidden)!.GetValue(published));
                var plan=plans["2"]!;
                Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
                var sql=Assert.IsType<string>(read.GetType().GetProperty("From",hidden)!.GetValue(read));
                Assert.Contains(".`company_name`=@",sql);
                if(account)
                {
                    Assert.Contains("b.`store_id`",sql);
                }
                else
                {
                    var propagation=published.GetType().GetProperty("Propagation",hidden)!.GetValue(published)!;
                    var bindings=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                        propagation.GetType().GetProperty("Bindings",hidden|BindingFlags.Public)!.GetValue(propagation));
                    var binding=Assert.Single(bindings.Cast<object>(),item=>
                        item.GetType().GetProperty("Cache")!.GetValue(item) is "country_name");
                    var condition=binding.GetType().GetProperty("PublishedCondition")!.GetValue(binding);
                    Assert.NotNull(condition);
                    Assert.Contains("company_name",Assert.IsAssignableFrom<IReadOnlyList<string>>(condition.GetType().GetProperty("Fields")!.GetValue(condition)));
                    var mutation=assembly.GetType(package+".Generated.GeneratedRelationMutation",true)!;
                    Assert.NotNull(mutation.GetField("Plan",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                    // 固定条件完整包在独立目录编译，验证生成器与数据运行时版本一致。
                    var app=Path.Combine(directory,"package");
                    new ApplicationPackager().Create(catalog,app,package,NonRedundantApplicationFixture.Root());
                    foreach(var operation in new[]{"restore","build"})
                        await NonRedundantApplicationFixture.BuildAsync(app,operation);
                }
            }
            else
            {
                var read=Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan201",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var mysql=Assert.IsType<MySqlNonRedundantReadPlan>(typeof(NonRedundantReadPlan).GetProperty("MySql",hidden)!.GetValue(read));
                var sql=Assert.IsType<string>(mysql.GetType().GetProperty("From",hidden)!.GetValue(mysql));
                Assert.Contains(".`company_name`",sql);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原级联可显示目标字典的已存联接名称，并沿相同范围导入、导出及维护。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    [InlineData(false,false,true)]
    [InlineData(true,false,true)]
    [InlineData(true,true,true)]
    public async Task Cross_table_uses_published_project_cache_as_display_name(bool redundant,bool account,bool typed)
    {
        const string ns="Example.CrossStoredDisplay";
        var catalog=StoredConditionCatalog(redundant,account);
        // 固定下拉的上游明确使用非冗余字典；纯冗余旧下拉不会登记这个按页维护计划。
        var upstream=catalog.ConfigTables.Single(item=>item.Id=="99");
        upstream.IsRongyu=0;
        var cachedTarget=catalog.ConfigTables.Single(item=>item.Id=="3");
        var foreign=catalog.ConfigColumns.Single(item=>item.Id=="9905");
        var stored=catalog.ConfigColumns.Single(item=>item.Id=="9906");
        var dict=catalog.ConfigPages.Single(item=>item.Id=="301");
        if(typed)
        {
            catalog.ConfigColumns.Add(new(){Id="9909",ConfigTableId="99",YzProjectId=catalog.YzProjectId,
                ColumnName="reference_code",LogicalType="decimal"});
            catalog.ConfigPageColumns.Add(new(){Id="9909909",ConfigPageId="990",ConfigColumnId="9909",
                YzProjectId=catalog.YzProjectId,IsShow=1});
            foreign.ControlDetail="""{"pageId":"990","tableId":"99","nameField":"reference_code"}""";
            stored.ColumnName="company_reference_code";
            stored.LogicalType="decimal";
            stored.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.reference_code");
            dict.WhereSql=dict.WhereSql.Replace("company_name='可见字典'","company_reference_code=12.34",StringComparison.Ordinal);
        }
        else if(!account)
            dict.WhereSql=dict.WhereSql.Replace("company_name='可见字典'","name<>'停用地区'",StringComparison.Ordinal);
        Assert.Equal("990",ProjectScopedSingleRelationTarget.Resolve(catalog,cachedTarget,foreign,upstream)?.Page.Id);
        var control=catalog.ConfigColumns.Single(item=>item.Id=="25");
        var detail=JsonNode.Parse(control.ControlDetail)!;
        detail["levels"]!.AsArray()[0]!["nameField"]=stored.ColumnName;
        control.ControlDetail=detail.ToJsonString();
        var label=new PageColumnMetadata{Id="3019906",ConfigPageId="301",ConfigColumnId="9906",
            YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1};
        catalog.ConfigPageColumns.Add(label);
        var model=GenerationModel.Create(catalog,ns);
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        var page=source.Pages.Single(item=>item.Source.Id=="201");
        var column=source.Columns.Single(item=>item.Source.Id=="25");
        var read=CrossTableReadCompilation.Resolve(model,source,page,column);
        Assert.True(read.Definition is not null,read.Reason);
        Assert.Equal(stored.ColumnName,read.Definition.Levels[0].Name.Source.ColumnName);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-project-cross-stored-display");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var service=assembly.GetType(ns+".Generated.Services.NrCrossFullSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var code=await File.ReadAllTextAsync(Path.Combine(generated,"Services/NrCrossFullSourceService.g.cs"));
            Assert.Contains(typed?"row.CompanyReferenceCode":"row.CompanyName",code);
            Assert.Contains("CrossExcelFind201_25Async",code);
            Assert.NotNull(service.GetMethod("Export201Async"));
            if(redundant)
            {
                var bindings=RelationPropagationCompilation.Bindings(model).Concat(RelationPropagationCompilation.DerivedBindings(model)).ToArray();
                Assert.Contains(bindings,binding=>binding.Cache.Source.ColumnName=="country_name"&&binding.Value.Source.Id==stored.Id);
                Assert.Contains(bindings,binding=>binding.Cache.Source.Id==stored.Id&&binding.Target.Source.Id=="99");
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                    assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                Assert.Contains(stored.ColumnName,maintenance.MixedSourceColumns[read.Definition.Levels[0].Target.Source.TableName]);
                if(!account&&!typed)
                {
                    var app=Path.Combine(root,"package");
                    var package=new ApplicationPackager().Create(catalog,app,ns,NonRedundantApplicationFixture.Root());
                    Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
                    foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(app,operation);
                }
            }
            else
            {
                const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
                var plan=Assert.IsType<NonRedundantReadPlan>(
                    service.GetField("ReadPlan201",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null));
                var sql=Assert.IsType<MySqlNonRedundantReadPlan>(typeof(NonRedundantReadPlan).GetProperty("MySql",instance)!.GetValue(plan));
                var expression=Assert.IsType<string>(sql.GetType().GetMethod("Expression",instance)!.Invoke(sql,["country_name"]));
                Assert.Contains(stored.ColumnName,expression);
                Assert.DoesNotContain("stored_cross_company",Assert.IsType<string>(sql.GetType().GetProperty("From",instance)!.GetValue(sql)));
            }
            label.IsShow=label.IsEdit=0;
            var hidden=GenerationModel.Create(catalog,ns);
            Assert.NotEmpty(GenerationCapabilityAudit.Collect(hidden));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }

    /// <summary>普通级联联接读取实际公开的字典副本，实时与持久化计划沿同一物理值。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(1,false,false)]
    [InlineData(1,false,true)]
    [InlineData(0,true,false)]
    [InlineData(1,true,true)]
    public async Task Cross_scalar_can_use_a_published_stored_dictionary_field(int storage,bool global,bool scopedOrShared)
    {
        const string ns="Example.StoredCascadeProjection";
        var catalog=global
            ?scopedOrShared?GlobalCrossCachedTargetFixture.CreateShared(storage,"string","int64",false)
                :GlobalCrossCachedTargetFixture.Create(storage,0,"string","int64")
            :StoredConditionCatalog(storage==1,scopedOrShared);
        var owner=catalog.ConfigTables.Single(table=>table.Id==(global?"3":"2"));
        var dictionary=catalog.ConfigTables.Single(table=>table.Id==(global?"1":"3"));
        var pageId=global?"30":"201";
        var dictPage=global?"10":"301";
        var role=global&&scopedOrShared?"area":"country";
        var stored=catalog.ConfigColumns.Single(column=>column.Id==(global?"114":"9906"));
        if(global)
        {
            // 级联显示用真实普通名称，本用例读取的是额外的已存联接字段。
            catalog.ConfigColumns.Add(new(){Id="9501",ConfigTableId=dictionary.Id,YzProjectId=catalog.YzProjectId,
                ColumnName="caption",LogicalType="string"});
            catalog.ConfigPageColumns.Add(new(){Id="109501",ConfigPageId=dictPage,ConfigColumnId="9501",
                YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=0});
            foreach(var control in catalog.ConfigColumns.Where(column=>column.ConfigTableId==owner.Id&&column.ControlKind=="CascadeTree"))
            {
                var definition=JsonNode.Parse(control.ControlDetail)!;
                definition["levels"]!.AsArray().Single(level=>level!["table"]!.GetValue<string>()==dictionary.TableName)!["nameField"]="caption";
                control.ControlDetail=definition.ToJsonString();
            }
        }
        else
        {
            catalog.ConfigTables.Single(table=>table.Id=="99").IsRongyu=0;
            catalog.ConfigColumns.Add(new(){Id="9909",ConfigTableId="99",YzProjectId=catalog.YzProjectId,
                ColumnName="reference_code",LogicalType="decimal"});
            catalog.ConfigPageColumns.Add(new(){Id="9909909",ConfigPageId="990",ConfigColumnId="9909",
                YzProjectId=catalog.YzProjectId,IsShow=1});
            catalog.ConfigColumns.Single(column=>column.Id=="9905").ControlDetail="""{"pageId":"990","tableId":"99","nameField":"reference_code"}""";
            stored.ColumnName="company_reference_code";
            stored.LogicalType="decimal";
            stored.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.reference_code");
            var page=catalog.ConfigPages.Single(item=>item.Id==dictPage);
            page.WhereSql=page.WhereSql.Replace("company_name='可见字典'","name<>'停用地区'",StringComparison.Ordinal);
            if(storage==1&&!scopedOrShared)page.WhereSql="";
            catalog.ConfigPageColumns.Add(new(){Id="3019906",ConfigPageId=dictPage,ConfigColumnId=stored.Id,
                YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=0});
        }
        var projection=new ColumnMetadata{Id="9502",ConfigTableId=owner.Id,YzProjectId=catalog.YzProjectId,
            ColumnName=role+"_"+stored.ColumnName,LogicalType=stored.LogicalType,Extra=new()
            { ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement(role+"."+stored.ColumnName) }};
        catalog.ConfigColumns.Add(projection);
        catalog.ConfigPageColumns.Add(new(){Id=pageId+"9502",ConfigPageId=pageId,ConfigColumnId=projection.Id,
            YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=0});
        NonRedundantReads.RequireJoinProjection(catalog,owner,projection);
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-stored-cascade-projection");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
            if(storage==0)
            {
                var serviceName=global?"CrossConsumerService":"NrCrossFullSourceService";
                var service=assembly.GetType(ns+".Generated.Services."+serviceName,true)!;
                foreach(var planPrefix in new[]{"ReadPlan","ExportReadPlan"})
                {
                    var plan=(NonRedundantReadPlan)service.GetField(planPrefix+pageId,BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
                    Assert.Equal(stored.LogicalType,plan.OutputTypes[projection.ColumnName]);
                    plan.RequireScalarLabelOrigin(projection.ColumnName);
                    var sql=(MySqlNonRedundantReadPlan)typeof(NonRedundantReadPlan).GetProperty("MySql",instance)!.GetValue(plan)!;
                    Assert.Contains(".`"+stored.ColumnName+"`",SqlExpression(sql,projection.ColumnName));
                }
            }
            else
            {
                var maintenance=(RelationMaintenanceCatalog)assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!
                    .GetProperty("Catalog")!.GetValue(null)!;
                Assert.Contains(stored.ColumnName,maintenance.MixedSourceColumns[dictionary.TableName]);
                Assert.Contains(projection.ColumnName,maintenance.MixedSourceColumns[owner.TableName]);
                var plans=(System.Collections.IDictionary)typeof(RelationMaintenanceCatalog).GetProperty("Plans",instance)!.GetValue(maintenance)!;
                var consumer=plans[owner.Id]!;
                Assert.Null(consumer.GetType().GetProperty("Error")!.GetValue(consumer));
                var sql=(MySqlNonRedundantReadPlan)consumer.GetType().GetProperty("Read")!.GetValue(consumer)!;
                Assert.Contains(".`"+stored.ColumnName+"`",SqlExpression(sql,projection.ColumnName));
                var reverse=(System.Collections.IEnumerable)sql.GetType().GetProperty("Reverse",instance)!.GetValue(sql)!;
                Assert.Contains(reverse.Cast<object>(),edge=>
                    Equals(dictionary.TableName,edge.GetType().GetProperty("TargetTable")!.GetValue(edge))&&
                    ((IReadOnlyDictionary<string,IReadOnlySet<string>>)edge.GetType().GetProperty("Outputs")!.GetValue(edge)!)
                        .TryGetValue(projection.ColumnName,out var inputs)&&inputs.Contains(stored.ColumnName));
                var bindings=RelationPropagationCompilation.DerivedBindings(GenerationModel.Create(catalog,ns));
                Assert.Contains(bindings,binding=>binding.Cache.Source.Id==projection.Id&&binding.Value.Source.Id==stored.Id&&binding.CrossTableScalarProjection);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}

        var exposed=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==dictPage&&field.ConfigColumnId==stored.Id);
        exposed.IsShow=exposed.IsEdit=0;
        Assert.ThrowsAny<Exception>(()=>NonRedundantReads.RequireJoinProjection(catalog,owner,projection));

        static string SqlExpression(MySqlNonRedundantReadPlan plan,string field)=>(string)plan.GetType()
            .GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(plan,[field])!;
    }

    /// <summary>字典先维护目标自己的持久名称，外层级联再读取该字段。</summary>
    private static MetadataCatalog StoredConditionCatalog(bool redundant,bool account)
    {
        var catalog=NonRedundantCrossFullTests.Catalog("string","int64",true);
        var source=catalog.ConfigTables.Single(table=>table.Id=="2");
        var target=catalog.ConfigTables.Single(table=>table.Id=="3");
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="301");
        source.IsRongyu=redundant?1:0;
        target.IsRongyu=1;
        catalog.ConfigPages.RemoveAll(page=>page.ConfigTableId==source.Id&&page.Id is not ("201" or "202"));
        catalog.ConfigPageColumns.RemoveAll(field=>!catalog.ConfigPages.Any(page=>page.Id==field.ConfigPageId));
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
        sourcePage.IsImport=1;
        sourcePage.IsExport=1;
        targetPage.WhereSql+=" AND company_name='可见字典'";
        if(account)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="9907",ConfigTableId=source.Id,YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"},
                new(){Id="9908",ConfigTableId=target.Id,YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"}
            ]);
            foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id||page.Id==targetPage.Id))
                page.WhereSql+=" AND store_id=@current_store_id";
        }
        catalog.ConfigTables.Add(new(){Id="99",TableName="stored_cross_company",IsRongyu=1,YzProjectId=catalog.YzProjectId});
        catalog.ConfigPages.Add(new(){Id="990",ConfigTableId="99",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",
            WhereSql="yz_project_id=@current_yz_project_id AND active=1",IsSave=1});
        catalog.ConfigColumns.AddRange([
            new(){Id="9901",ConfigTableId="99",YzProjectId=catalog.YzProjectId,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="9902",ConfigTableId="99",YzProjectId=catalog.YzProjectId,ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="9903",ConfigTableId="99",YzProjectId=catalog.YzProjectId,ColumnName="name",LogicalType="string"},
            new(){Id="9904",ConfigTableId="99",YzProjectId=catalog.YzProjectId,ColumnName="active",LogicalType="int32"},
            new(){Id="9905",ConfigTableId=target.Id,YzProjectId=catalog.YzProjectId,ColumnName="company_id",LogicalType="int64",
                ControlKind="List",LinkConfigTableId="99",ControlDetail="""{"pageId":"990","tableId":"99","nameField":"name"}"""},
            new(){Id="9906",ConfigTableId=target.Id,YzProjectId=catalog.YzProjectId,ColumnName="company_name",LogicalType="string",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("company.name")}}
        ]);
        catalog.ConfigPageColumns.Add(new(){Id="9909903",ConfigPageId="990",ConfigColumnId="9903",YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
        return catalog;
    }

    /// <summary>字典可另行公开一项实时联接；读取和回填均沿原字典页覆盖而非表默认条件。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false,true,true)]
    [InlineData(false,true,true,true)]
    public async Task Cross_scalar_reads_a_published_realtime_dictionary_projection(
        bool redundant,bool global,bool projectScoped=false,bool joinedProjectScope=false)
    {
        const string ns="Example.CrossDerivedProjection";
        var catalog=Catalog(redundant);
        var owner=catalog.ConfigTables.Single(table=>table.Id=="2");
        var dictionary=catalog.ConfigTables.Single(table=>table.Id=="3");
        var upstream=catalog.ConfigTables.Single(table=>table.Id=="99");
        var page=catalog.ConfigPages.Single(item=>item.Id=="301");
        // 级联显示普通名称，被选择的数字来自字典自己的实时联接。
        catalog.ConfigColumns.Single(column=>column.ConfigTableId==dictionary.Id&&column.ColumnName=="name").Extra.Clear();
        if(global)
        {
            dictionary.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            upstream.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            // 全局级联可用固定条件；上游联接仍须校验项目及门店。
            if(!projectScoped)page.WhereSql="status=1";
        }
        catalog.ConfigColumns.Add(new(){Id="9503",ConfigTableId=upstream.Id,YzProjectId=catalog.YzProjectId,
            ColumnName="reference_code",LogicalType="decimal"});
        catalog.ConfigPageColumns.Add(new(){Id="9909503",ConfigPageId="990",ConfigColumnId="9503",IsShow=1,
            YzProjectId=catalog.YzProjectId});
        var value=Join("9504",dictionary.Id,"dictionary_reference_code","dictionary.reference_code");
        var projection=Join("9505",owner.Id,"country_reference_code","country.dictionary_reference_code");
        catalog.ConfigColumns.AddRange([value,projection]);
        if(joinedProjectScope)page.WhereSql+=" AND dictionary_reference_code=615.25";
        var exposed=new PageColumnMetadata{Id="3019504",ConfigPageId=page.Id,ConfigColumnId=value.Id,
            IsShow=1,IsEdit=0,YzProjectId=catalog.YzProjectId};
        catalog.ConfigPageColumns.Add(exposed);
        catalog.ConfigPageColumns.Add(new(){Id="2019505",ConfigPageId="201",ConfigColumnId=projection.Id,
            IsShow=1,IsEdit=0,YzProjectId=catalog.YzProjectId});
        if(projectScoped)
        {
            catalog.ConfigPageColumns.Add(new(){Id="2059505",ConfigPageId="205",ConfigColumnId=projection.Id,
                IsShow=1,IsEdit=0,YzProjectId=catalog.YzProjectId});
            Assert.Equal(page.Id,NonRedundantReads.MultiGlobalParentPageId(catalog,owner.Id,"205"));
            const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
            var parentRead=NonRedundantReads.CompileMultiGlobalParent(catalog,owner.Id,"205");
            var parent=MySql(parentRead);
            var scope=(string)parent.GetType().GetProperty("Scope",hidden)!.GetValue(parent)!;
            Assert.Contains("b.`yz_project_id`=@project_scope_number",scope);
            Assert.Contains("b.`delete_no` IS NULL",scope);
            Assert.Contains("b.`status`=",scope);
            Assert.True((bool)parent.GetType().GetProperty("RequiresPublishedProjectIdentity",hidden)!.GetValue(parent)!);
            if(joinedProjectScope)
            {
                var actor=new RuntimeActor(33,"实际门店",false,catalog.YzProjectId,"5"){StoreId=9007199254740993L};
                Assert.Throws<UnauthorizedAccessException>(()=>parentRead.BindAccount(actor with{StoreId=null}));
                var bound=MySql(parentRead.BindAccount(actor));
                var from=(string)bound.GetType().GetProperty("From",hidden)!.GetValue(bound)!;
                var parameters=(IReadOnlyDictionary<string,object?>)bound.GetType().GetProperty("Constants",hidden)!.GetValue(bound)!;
                Assert.Contains("`nr_cross_dictionary`",from);
                Assert.Contains(".`reference_code`",scope);
                Assert.Contains(".`store_id`",scope+from);
                Assert.Contains(615.25m,parameters.Values);
                Assert.Contains(17,parameters.Values);
                Assert.DoesNotContain(7,parameters.Values);
                Assert.Contains(actor.StoreId,parameters.Values);
                // 附件快照也要从两条逻辑父路径恢复同一实际字典页。
                var files=new Metarill.Runtime.Files.FileMetadataContext([catalog]);
                var frozen=Assert.Single(files.Catalogs);
                var fileScope=files.GetType().GetMethod("PageScope",hidden)!
                    .Invoke(files,[frozen,frozen.ConfigPages.Single(item=>item.Id=="205")])!;
                var filePaths=((System.Collections.IEnumerable)fileScope.GetType().GetProperty("Crosses",hidden)!
                    .GetValue(fileScope)!).Cast<object>().ToArray();
                Assert.Equal(2,filePaths.Length);
                foreach(var filePath in filePaths)
                {
                    var bindings=(IReadOnlyList<NonRedundantCrossTableScope>)filePath.GetType().GetProperty("ReadBindings",hidden)!
                        .GetValue(filePath)!;
                    Assert.Equal(page.Id,Assert.Single(bindings).Levels[0].PageId);
                }
            }
            var publishedCondition=page.WhereSql;
            page.WhereSql=publishedCondition.Replace("yz_project_id=@current_yz_project_id",
                "yz_project_id<>@current_yz_project_id",StringComparison.Ordinal);
            Assert.Throws<NotSupportedException>(()=>NonRedundantReads.MultiGlobalParentPageId(catalog,owner.Id,"205"));
            page.WhereSql=publishedCondition;
            new FrontendPackager().Validate(catalog);
        }
        Assert.Contains(upstream.Id,NonRedundantReads.PublishedCrossDerivedProjection(catalog,dictionary,page,value)!);
        NonRedundantReads.RequireJoinProjection(catalog,owner,projection);
        var model=GenerationModel.Create(catalog,ns);
        var source=model.Tables.Single(table=>table.Source.Id==owner.Id);
        foreach(var sourcePage in source.Pages)
        foreach(var control in source.Columns.Where(column=>column.Source.ControlKind=="CascadeTree"))
        {
            var chain=CrossTableWriteCompilation.Resolve(model,source,sourcePage,control);
            Assert.True(chain.Definition is not null,$"级联 {sourcePage.Source.Id}/{control.Source.Id}：{chain.Reason}");
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-derived-projection");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
            if(redundant)
            {
                var maintenance=(RelationMaintenanceCatalog)assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!
                    .GetProperty("Catalog")!.GetValue(null)!;
                Assert.Contains(projection.ColumnName,maintenance.MixedSourceColumns[owner.TableName]);
                Assert.Contains(upstream.TableName,maintenance.MixedTargets);
                var plans=(System.Collections.IDictionary)typeof(RelationMaintenanceCatalog).GetProperty("Plans",instance)!.GetValue(maintenance)!;
                var entry=plans[owner.Id]!;
                Assert.Null(entry.GetType().GetProperty("Error")!.GetValue(entry));
                VerifyFixedProjection((MySqlNonRedundantReadPlan)entry.GetType().GetProperty("Read")!.GetValue(entry)!,true);
            }
            else
            {
                var service=assembly.GetType(ns+".Generated.Services.NrCrossFullSourceService",true)!;
                var actor=new RuntimeActor(33,"实际门店",false,catalog.YzProjectId,"5"){StoreId=9007199254740993L};
                var readPlans=projectScoped
                    ?new[]{"ReadPlan201","ExportReadPlan201","ReadPlan205","ExportReadPlan205"}
                    :new[]{"ReadPlan201","ExportReadPlan201"};
                foreach(var planName in readPlans)
                {
                    var read=(NonRedundantReadPlan)service.GetField(planName,BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
                    Assert.Equal("decimal",read.OutputTypes[projection.ColumnName]);
                    read.RequireScalarLabelOrigin(projection.ColumnName);
                    Assert.True(read.RequiresAccount);
                    VerifyFixedProjection(MySql(read.BindAccount(actor)),false);
                }
                if(projectScoped)
                {
                    // 两个逻辑父范围都进入生成写后校验，两个路径独立应用相同项目绑定。
                    var logical=(NonRedundantReadPlan)service.GetField("LogicalParentPlan205",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
                    var sql=MySql(logical.BindAccount(actor));
                    var keys=(IReadOnlyDictionary<string,string>)sql.GetType().GetProperty("Expressions",instance)!.GetValue(sql)!;
                    var from=(string)sql.GetType().GetProperty("From",instance)!.GetValue(sql)!;
                    Assert.NotEqual(keys["country_id"],keys["secondary_country_id"]);
                    var dictionaryJoins=from.Split(" LEFT JOIN ",StringSplitOptions.None)
                        .Where(join=>join.StartsWith($"`{dictionary.TableName}` ",StringComparison.Ordinal)).ToArray();
                    Assert.Equal(2,dictionaryJoins.Length);
                    foreach(var join in dictionaryJoins)
                    {
                        var alias=join.Split(' ',3)[1];
                        Assert.Contains($"{alias}.`yz_project_id`=@project_scope_number",join);
                        Assert.Contains($"{alias}.`status`",joinedProjectScope?string.Concat(keys.Values):join);
                    }
                    if(joinedProjectScope)
                    {
                        Assert.Contains(".`reference_code`",keys["country_id"]);
                        Assert.Contains(".`reference_code`",keys["secondary_country_id"]);
                    }
                    var generated=File.ReadAllText(Path.Combine(directory,"generated/Services/NrCrossFullSourceService.g.cs"));
                    Assert.Contains("\"country_id\",\"mt_parent_0\"",generated);
                    Assert.Contains("\"secondary_country_id\",\"mt_parent_1\"",generated);
                    Assert.Contains("await VerifyLogicalParent205Async(entity,actor,parentId,cancellationToken)",generated);
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
        exposed.IsShow=0;
        Assert.Null(NonRedundantReads.PublishedCrossDerivedProjection(catalog,dictionary,page,value));
        Assert.ThrowsAny<Exception>(()=>NonRedundantReads.RequireJoinProjection(catalog,owner,projection));

        static MySqlNonRedundantReadPlan MySql(NonRedundantReadPlan read)=>
            (MySqlNonRedundantReadPlan)typeof(NonRedundantReadPlan).GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!
                .GetValue(read)!;

        ColumnMetadata Join(string id,string table,string name,string path)=>new(){Id=id,ConfigTableId=table,
            YzProjectId=catalog.YzProjectId,ColumnName=name,LogicalType="decimal",Extra=new()
            { ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement(path) }};

        void VerifyFixedProjection(MySqlNonRedundantReadPlan sql,bool stored)
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var expression=(string)sql.GetType().GetMethod("Expression",flags)!.Invoke(sql,[projection.ColumnName])!;
            var from=(string)sql.GetType().GetProperty("From",flags)!.GetValue(sql)!;
            Assert.Contains(".`reference_code`",expression);
            Assert.Contains("`nr_cross_dictionary`",from);
            // 回填在 CASE 内限制副本可见性，未命中的上游仍留在物理反查中。
            var condition=stored?expression:from+expression;
            Assert.Contains(".`segment`",condition);
            Assert.Contains(".`store_id`",condition);
            var parameters=(IReadOnlyDictionary<string,object?>)sql.GetType().GetProperty("Constants",flags)!.GetValue(sql)!;
            Assert.Contains(17,parameters.Values);
            Assert.DoesNotContain(7,parameters.Values);
            if(stored)
            {
                Assert.False((bool)sql.GetType().GetProperty("RequiresAccount",flags)!.GetValue(sql)!);
                Assert.Contains("=BINARY CAST(b.`store_id` AS CHAR)",expression);
            }
            else Assert.Contains(9007199254740993L,parameters.Values);
        }
    }

    /// <summary>实际 SQL 使用账号与控件附加谓词。</summary>
    private static void Verify(NonRedundantReadPlan plan,RuntimeActor actor)
    {
        Assert.True(plan.RequiresAccount);
        Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor with{StoreId=null}));
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",flags)!.GetValue(plan.BindAccount(actor))!;
        var sql=Assert.IsType<string>(mysql.GetType().GetProperty("From",flags)!.GetValue(mysql));
        Assert.Contains("nr_cross_dictionary",sql);
        Assert.Contains(".`store_id`",sql);
        Assert.Contains(".`segment`",sql);
        var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(mysql.GetType().GetProperty("Constants",flags)!.GetValue(mysql));
        Assert.Contains(actor.StoreId,constants.Values);
        Assert.Contains(17,constants.Values);
    }

    /// <summary>维护和反查使用来源行门店，字典页覆盖不能只在实时查询中生效。</summary>
    private static void VerifyMaintenance(Assembly assembly,string package)
    {
        var type=assembly.GetType(package+".Generated.GeneratedRelationMaintenance",true)!;
        var catalog=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(type.GetProperty("Catalog")!.GetValue(null));
        Assert.Contains("nr_cross_dictionary",catalog.MixedTargets);
        Assert.Contains("country_name",catalog.MixedSourceColumns["nr_cross_full_source"]);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(catalog.GetType().GetProperty("Plans",flags)!.GetValue(catalog));
        var plan=plans["2"]!;
        Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
        var read=Assert.IsType<MySqlNonRedundantReadPlan>(plan.GetType().GetProperty("Read")!.GetValue(plan));
        Assert.False(Assert.IsType<bool>(read.GetType().GetProperty("RequiresAccount",flags)!.GetValue(read)));
        var expression=Assert.IsType<string>(read.GetType().GetMethod("Expression",flags)!.Invoke(read,["country_name"]));
        Assert.Contains("=BINARY CAST(b.`store_id` AS CHAR)",expression);
        var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(read.GetType().GetProperty("Constants",flags)!.GetValue(read));
        Assert.Contains(17,parameters.Values);
        Assert.DoesNotContain(7,parameters.Values);
    }

    private static MetadataCatalog Catalog(bool redundant)
    {
        var catalog=NonRedundantCrossFullTests.Catalog("string","int64",true);
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
        sourcePage.IsImport=1;
        sourcePage.IsExport=1;
        if(redundant)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;
            catalog.ConfigColumns.Add(new(){Id="9908",ConfigTableId="2",ColumnName="store_id",LogicalType="int64",YzProjectId=catalog.YzProjectId});
            foreach(var recordPage in catalog.ConfigPages.Where(page=>page.ConfigTableId=="2"))
                recordPage.WhereSql+=" AND store_id=@current_store_id";
        }
        var target=catalog.ConfigTables.Single(table=>table.Id=="3");
        target.IsRongyu=0;
        var page=catalog.ConfigPages.Single(item=>item.Id=="301");
        var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&column.ColumnName=="name");
        label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("dictionary.name");
        catalog.ConfigTables.Add(new(){Id="99",TableName="nr_cross_dictionary",IsRongyu=0,YzProjectId=catalog.YzProjectId});
        catalog.ConfigColumns.AddRange([
            new(){Id="9901",ConfigTableId="99",ColumnName="id",LogicalType="int64",IsDbNotNull=1,YzProjectId=catalog.YzProjectId},
            new(){Id="9902",ConfigTableId="99",ColumnName="yz_project_id",LogicalType="int64",YzProjectId=catalog.YzProjectId},
            new(){Id="9903",ConfigTableId="99",ColumnName="name",LogicalType="string",YzProjectId=catalog.YzProjectId},
            new(){Id="9904",ConfigTableId="99",ColumnName="store_id",LogicalType="int64",YzProjectId=catalog.YzProjectId},
            new(){Id="9905",ConfigTableId="99",ColumnName="segment",LogicalType="int32",YzProjectId=catalog.YzProjectId},
            new(){Id="9906",ConfigTableId=target.Id,ColumnName="dictionary_id",LogicalType="int64",ControlKind="List",LinkConfigTableId="99",
                ControlDetail="""{"pageId":"990","whereSql":"segment=7"}""",YzProjectId=catalog.YzProjectId}
        ]);
        catalog.ConfigPages.Add(new(){Id="990",ConfigTableId="99",WhereSql="yz_project_id=@current_yz_project_id AND store_id=@current_store_id",
            YzProjectId=catalog.YzProjectId,YzAdminTypeId=page.YzAdminTypeId});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="9909903",ConfigPageId="990",ConfigColumnId="9903",IsShow=1,IsEdit=1,YzProjectId=catalog.YzProjectId},
            new(){Id="3019906",ConfigPageId="301",ConfigColumnId="9906",IsEdit=1,YzProjectId=catalog.YzProjectId,
                Extra=new(){["controlDetail"]=JsonSerializer.SerializeToElement("""{"whereSql":"segment=17"}""")}}
        ]);
        return catalog;
    }
}
