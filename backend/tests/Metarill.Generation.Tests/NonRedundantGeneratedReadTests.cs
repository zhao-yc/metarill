using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>正式生成入口的读写分离与手写保护；真实HTTP/SQL另测。</summary>
public sealed class NonRedundantGeneratedReadTests
{
    /// <summary>生成实际 MySQL 查询文本，无需打开数据库连接。</summary>
    private static string SelectionSql<T>(object query) where T:class=>((FreeSql.ISelect<T>)query).ToSql("1");
    /// <summary>实体忽略派生写列，Service使用固定读计划，原完整表单回显继续可回传。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Official_generation_builds_nonredundant_crud_and_protects_handwritten_partial(bool joinedJson)
    {
        var root=Path.Combine(Path.GetTempPath(),"metarill-nonred-generated",Guid.NewGuid().ToString("N"));var catalog=NonRedundantGeneratedFixture.Catalog("mt_nrg_offline");NonRedundantGeneratedFixture.AddSelectionPage(catalog);catalog.ConfigPages[0].IsExport=1;NonRedundantGeneratedFixture.EnableImports(catalog);
        if (joinedJson)
            foreach (var column in catalog.ConfigColumns.Where(column => column.Id is "16" or "25"))
            {
                column.LogicalType = "json";
                column.ColumnType = "json";
            }
        try
        {
            var generated=Path.Combine(root,"generated");var first=new CSharpGenerator().Generate(catalog,generated,"Example.NonRedGenerated");Assert.NotEmpty(first.GeneratedFiles);Assert.DoesNotContain("GeneratedNonRedundantReadCatalog.g.cs",first.GeneratedFiles);Assert.Contains("GeneratedNonRedundantReadCatalog",await File.ReadAllTextAsync(Path.Combine(generated,"GeneratedRegistration.g.cs")));
            var entity=await File.ReadAllTextAsync(Path.Combine(generated,"Entities/MtNrgOfflineOrder.g.cs"));Assert.Contains("Name = \"customer_notes\", IsIgnore = true",entity);Assert.Contains("Name = \"customer_amount\", IsIgnore = true",entity);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtNrgOfflineOrderService.g.cs"));Assert.Contains("GeneratedNonRedundantReadCatalog.Compile",service);Assert.Contains("SelectionSelected102Async",service);Assert.Contains("selectedRows.Count!=selected.Length",service);Assert.Contains("KeyRowsAsync(ReadPlan102,filters,selected",service);Assert.Contains("KeyRowsAsync(ReadPlan101,filters,[id]",service);Assert.Contains("PageAsync(ReadPlan101",service);Assert.DoesNotContain("Query102(",service);Assert.Contains("await ReadDetail101Async(entity.Id,parentId,actor,cancellationToken,true)",service);Assert.Contains("currentRead:currentRead",service);Assert.DoesNotContain("entity.CustomerNotes = source.CustomerNotes",service);
            if (joinedJson) Assert.Contains("new(\"customer_notes\",FixedReadComparison.LikePattern,", service);
            var vo=await File.ReadAllTextAsync(Path.Combine(generated,"VOs/MtNrgOfflineOrderPage101Vo.g.cs"));Assert.Contains("customerName",vo);Assert.DoesNotContain("YzProjectId",vo);Assert.DoesNotContain("GroupId",vo);
            var handwritten=Path.Combine(generated,"Services/MtNrgOfflineOrderService.cs");await File.AppendAllTextAsync(handwritten,"\n// 本次手写保护标记。\n");var before=await File.ReadAllBytesAsync(handwritten);new CSharpGenerator().Generate(catalog,generated,"Example.NonRedGenerated");Assert.Equal(before,await File.ReadAllBytesAsync(handwritten));
            await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    /// <summary>两个业务页共享原稳定名称属性，分别使用表级名称及本页覆盖的简称。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("customer.name")]
    [InlineData("customer_id.name")]
    public async Task Page_list_label_override_retains_original_auxiliary_and_excel_contract(string? displayPath,
        string labelType="string",bool linkedLabel=false,bool append=false)
    {
        var root = Path.Combine(Path.GetTempPath(), "metarill-list-label-override", Guid.NewGuid().ToString("N"));
        var catalog = NonRedundantGeneratedFixture.Catalog("mt_page_label");
        if (displayPath is not null)
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = "118", ConfigTableId = "1", ColumnName = "customer_name", Name = "客户名称",
                LogicalType = "string", ColumnLength = "100",
                Extra = new()
                {
                    ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement(displayPath)
                }
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "101118", ConfigPageId = "101", ConfigColumnId = "118", IsShow = 1,
                Extra = new() { ["isSort"] = JsonSerializer.SerializeToElement(1) }
            });
        }
        var source = catalog.ConfigPages.Single(page => page.Id == "101");
        source.IsExport = 1;
        source.IsImport = 1;
        source.Extra["importMethod"] = JsonSerializer.SerializeToElement("append");
        var copy = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(source))!;
        copy.Id = "104";
        copy.Extra["exportMethod"] = JsonSerializer.SerializeToElement(append?"list":"edit");
        copy.Extra["importMethod"] = JsonSerializer.SerializeToElement(append?"OnlyNew":"OverWriteByFirstColumn");
        catalog.ConfigPages.Add(copy);
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == source.Id).ToArray())
        {
            var second = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            second.Id = copy.Id + field.ConfigColumnId;
            second.ConfigPageId = copy.Id;
            catalog.ConfigPageColumns.Add(second);
        }
        var target = catalog.ConfigColumns.Single(column => column.Id == "25");
        var alias = JsonSerializer.Deserialize<ColumnMetadata>(JsonSerializer.Serialize(target))!;
        alias.Id = "28";
        alias.ColumnName = "short_name";
        alias.Name = "简称";
        alias.LogicalType = labelType;
        catalog.ConfigColumns.Add(alias);
        if(linkedLabel)AddProjectShortNameLink(catalog,storedTerminal:false,labelType);
        catalog.ConfigPageColumns.Add(new() { Id = "20128", ConfigPageId = "201", ConfigColumnId = "28", IsShow = 1 });
        var explicitPage=labelType=="decimal";
        if(explicitPage)
        {
            var alternate=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(catalog.ConfigPages.Single(page=>page.Id=="201")))!;
            alternate.Id="202";
            alternate.WhereSql="amount >= 7";
            catalog.ConfigPages.Add(alternate);
            foreach(var field in catalog.ConfigPageColumns.Where(item=>item.ConfigPageId=="201").ToArray())
            {
                var mapping=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                mapping.Id="202"+mapping.ConfigColumnId;
                mapping.ConfigPageId=alternate.Id;
                catalog.ConfigPageColumns.Add(mapping);
            }
        }
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == copy.Id && field.ConfigColumnId == "15")
            .Extra["controlDetail"] = JsonSerializer.SerializeToElement(explicitPage
                ?"""{"pageId":"202","nameField":"short_name"}"""
                :"""{"nameField":"short_name"}""");
        NonRedundantGeneratedFixture.EnableImports(catalog);
        copy.IsImport = 1;
        try
        {
            var generated = Path.Combine(root, "generated");
            var result = new CSharpGenerator().Generate(catalog, generated, "Example.PageLabel");
            Assert.NotEmpty(result.GeneratedFiles);
            var service = await File.ReadAllTextAsync(Path.Combine(generated, "Services/MtPageLabelOrderService.g.cs"));
            Assert.Contains("DisplayNameColumnId=\"28\"", service);
            Assert.Contains(labelType=="string"?"entity.ShortName":"DerivedOptionsPlan104_15", service);
            foreach (var pageId in new[] { "101", "104" })
            {
                var vo = await File.ReadAllTextAsync(Path.Combine(generated, $"VOs/MtPageLabelOrderPage{pageId}Vo.g.cs"));
                Assert.Contains("customerName", vo);
                Assert.DoesNotContain("customerShortName", vo);
            }
            var originalDetail = await File.ReadAllTextAsync(Path.Combine(generated, "frontend/pages/yzp/mt_page_label_order-detail-104.vue"));
            Assert.Contains("this.entity.customerName=item ? item.name", originalDetail);
            Assert.Contains("readonlyDisplayText(entity.customerName)", originalDetail);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var serviceType = assembly.GetType("Example.PageLabel.Generated.Services.MtPageLabelOrderService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            if(explicitPage)
            {
                foreach(var record in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns)
                    .Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))record.YzProjectId=catalog.YzProjectId;
                catalog.ConfigMenus.Add(new(){Id="901",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",
                    Name="页级标量下拉",Kind="GENERATED_PAGE",ConfigPageId="104"});
                var app=Path.Combine(root,"application");
                var pack=new ApplicationPackager().Create(catalog,app,"Example.PageLabel",NonRedundantApplicationFixture.Root());
                Assert.Equal(ApplicationPackageMode.FullApplication,pack.Mode);
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(app,operation);
            }
            if(labelType!="string")
                AssertScalarListOverride(catalog,serviceType,service,labelType,linkedLabel,explicitPage);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>原下拉可以按页使用物理或联接标量，并保留表级名称的响应字段。</summary>
    [Theory]
    [InlineData(null,"int32",false)]
    [InlineData("customer.name","int64",true)]
    [InlineData("customer_id.name","decimal",true)]
    [InlineData(null,"bool",false)]
    [InlineData(null,"double",false)]
    [InlineData("customer.name","datetime",true)]
    [InlineData(null,"date",false)]
    [InlineData("customer_id.name","time",true)]
    public Task Page_list_scalar_override_retains_original_auxiliary_and_excel_contract(
        string? displayPath,string labelType,bool linkedLabel) =>
        Page_list_label_override_retains_original_auxiliary_and_excel_contract(displayPath,labelType,linkedLabel);

    /// <summary>页级布尔名称也随原追加导入和列表导出启用，false 保留为可查询名称。</summary>
    [Fact]
    public Task Page_list_scalar_override_retains_append_and_list_export() =>
        Page_list_label_override_retains_original_auxiliary_and_excel_contract(null,"bool",append:true);

    /// <summary>加载两页读取计划和固定候选，验证实际原字段、类型以及目标发布范围。</summary>
    private static void AssertScalarListOverride(MetadataCatalog catalog,Type serviceType,string service,string labelType,bool linkedLabel,bool explicitPage)
    {
        const BindingFlags statics=BindingFlags.NonPublic|BindingFlags.Static;
        const BindingFlags instance=BindingFlags.NonPublic|BindingFlags.Instance;
        var baseline=Plan("ReadPlan101");
        var current=Plan("ReadPlan104");
        Assert.Equal("string",baseline.OutputTypes["customer_name"]);
        Assert.Equal("string",current.OutputTypes["customer_name"]);
        Assert.Contains("`name`",Expressions(baseline)["customer_name"]);
        var expression=Expressions(current)["customer_name"];
        Assert.Contains(linkedLabel?"`reference_code`":"`short_name`",expression);
        Assert.Contains(labelType=="bool"?"THEN 'true' ELSE 'false'":" AS CHAR)",expression);
        var candidate=Plan("DerivedOptionsPlan104_15");
        Assert.Equal(labelType,candidate.OutputTypes["short_name"]);
        Assert.Contains("DerivedOptionsRows104_15Async",service);
        Assert.Contains("ImportRelation104_15Async",service);
        Assert.Contains("Export104Async",service);
        Assert.Contains("Export101Async",service);
        Assert.Matches("""scope\.Filters\.Add\(new\("short_name",\s*FixedReadComparison\.Equal,\s*key\)\)""",service);
        Assert.Contains(labelType is "int32" or "int64"?"FixedReadComparison.IntegerLabelContains":"FixedReadComparison.TypedLabelContains",service);
        var label=ScalarLabelExample(labelType);
        object value=labelType switch
        {
            "int32"=>int.MaxValue, "int64"=>9007199254740993L, _=>MultiValueLabel.Parse(labelType,label)
        };
        var option=serviceType.GetMethod("ReadDerivedOption104_15",statics)!.Invoke(null,
            [new Dictionary<string,object?> {["id"]=9007199254740995L,["short_name"]=value}])!;
        var wire=JsonSerializer.SerializeToElement(option,option.GetType(),Metarill.Runtime.JsonDefaults.Options);
        Assert.Equal("9007199254740995",wire.GetProperty("id").GetString());
        Assert.Equal(label,wire.GetProperty("name").GetString());
        if(explicitPage)
        {
            var sql=candidate.GetType().GetProperty("MySql",instance)!.GetValue(candidate)!;
            var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(sql.GetType().GetField("constants",instance)!.GetValue(sql));
            Assert.Contains("停用品牌",constants.Values);
            var pageCondition=Assert.IsType<Metarill.Data.Queries.FixedConditionSqlPlan>(
                serviceType.GetField("OptionsPageCondition104_15",statics)!.GetValue(null));
            var columns=Expressions(candidate);
            var rendered=pageCondition.GetType().GetMethod("RenderConstants",instance)!.Invoke(pageCondition,
                [new MySqlDatabaseProvider(),"options",new Func<string,string>(name=>columns[name])])!;
            var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                rendered.GetType().GetProperty("Parameters")!.GetValue(rendered));
            Assert.Equal(7m,Assert.Single(parameters.Values));
            Assert.Contains("condition=OptionsPageCondition104_15",service);
            var businessSql=current.GetType().GetProperty("MySql",instance)!.GetValue(current)!;
            var businessConstants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                businessSql.GetType().GetField("constants",instance)!.GetValue(businessSql));
            Assert.Contains(7m,businessConstants.Values);
        }

        var model=GenerationModel.Create(catalog,"Example.PageLabel");
        var table=model.Tables.Single(item=>item.Source.Id=="1");
        var page=table.Pages.Single(item=>item.Source.Id=="104");
        var scope=Assert.Single(NonRedundantReadCompilation.ProjectSingleTargets(model,table,page,["customer_name"]),item=>item.ColumnId=="15");
        Assert.Equal(explicitPage?"202":"201",scope.PageId);
        Assert.Equal("104",scope.SourcePageId);
        Assert.Throws<InvalidOperationException>(()=>NonRedundantReadCompilation.CompilePage(model,table,["customer_name"],[],[],
            [scope with {SourcePageId="101"}],[]));
        var field=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==scope.PageId&&item.ConfigColumnId=="28");
        field.IsShow=field.IsEdit=0;
        Assert.Throws<InvalidOperationException>(()=>NonRedundantReadCompilation.CompilePage(model,table,["customer_name"],[],[],[scope],[]));

        Metarill.Data.Queries.NonRedundantReadPlan Plan(string name)=>
            Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(serviceType.GetField(name,statics)!.GetValue(null));
        static IReadOnlyDictionary<string,string> Expressions(Metarill.Data.Queries.NonRedundantReadPlan plan)
        {
            var sql=plan.GetType().GetProperty("MySql",instance)!.GetValue(plan)!;
            return Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(sql.GetType().GetProperty("Expressions",instance)!.GetValue(sql));
        }
    }

    /// <summary>页面可用同项目字典发布的整数编号作为原单选名称。</summary>
    [Theory]
    [InlineData(true,false,"int64")]
    [InlineData(false,true,"int64")]
    [InlineData(true,true,"int32")]
    public Task Select_page_can_override_the_name_with_a_published_integer(bool declaredDisplay,bool linkedLabel,string labelType) =>
        Select_page_label_override_keeps_the_filter_and_selection_receipt(declaredDisplay,linkedLabel,labelType:labelType);

    /// <summary>原单选仍用同一个名称字段，按字典实际类型传递标量。</summary>
    [Theory]
    [InlineData(true,false,"bool")]
    [InlineData(true,true,"decimal")]
    [InlineData(false,true,"datetime")]
    [InlineData(true,true,"double")]
    [InlineData(true,false,"date")]
    [InlineData(true,false,"time")]
    public Task Select_page_can_override_the_name_with_a_published_scalar(bool declaredDisplay,bool linkedLabel,string scalarType) =>
        Select_page_label_override_keeps_the_filter_and_selection_receipt(declaredDisplay,linkedLabel,labelType:scalarType);

    /// <summary>原单选按实际页面名称显示、筛选并解析Excel，两个页面使用同一响应属性。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true,true)]
    [InlineData(false,true)]
    [InlineData(true,true,true)]
    [InlineData(false,true,true)]
    public async Task Select_page_label_override_keeps_the_filter_and_selection_receipt(bool declaredDisplay,bool linkedLabel=false,bool storedTerminal=false,
        string? labelType=null)
    {
        var catalog = NonRedundantApplicationFixture.Catalog("mt_single_page_label");
        if (!declaredDisplay)
        {
            catalog.ConfigColumns.RemoveAll(column => column.Id == "111");
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "111");
        }
        catalog.ConfigColumns.Add(new()
        {
            Id = "28", ConfigTableId = "2", YzProjectId = catalog.YzProjectId,
            ColumnName = "short_name", Name = "简称", LogicalType = labelType??"string", ColumnLength = "100"
        });
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "20128", ConfigPageId = "201", ConfigColumnId = "28", YzProjectId = catalog.YzProjectId, IsShow = 1
        });
        var alternatePage=linkedLabel&&!declaredDisplay;
        if(linkedLabel) AddProjectShortNameLink(catalog,storedTerminal,labelType);
        if(alternatePage)
        {
            // 另一张发布页仍属于同一实体，但绑定自己的固定筛选。
            var published=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(
                catalog.ConfigPages.Single(item=>item.Id=="201")))!;
            published.Id="202";
            published.WhereSql+=" AND amount >= 7";
            catalog.ConfigPages.Add(published);
            foreach(var field in catalog.ConfigPageColumns.Where(item=>item.ConfigPageId=="201").ToArray())
            {
                var mapping=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                mapping.Id="202"+mapping.ConfigColumnId;
                mapping.ConfigPageId=published.Id;
                catalog.ConfigPageColumns.Add(mapping);
            }
        }
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId is "104" or "105" && field.ConfigColumnId == "15"))
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(alternatePage
                ?"""{"pageId":"202","nameField":"short_name"}"""
                :"""{"nameField":"short_name"}""");
        catalog.ConfigPages.Single(page => page.Id == "104").Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
        if(labelType is not null)catalog.ConfigPages.Single(page=>page.Id=="105").IsExport=1;
        var model = GenerationModel.Create(catalog, "Example.SinglePageLabel");
        var table = model.Tables.Single(item => item.Source.Id == "1");
        var page = table.Pages.Single(item => item.Source.Id == "104");
        var filter = Assert.Single(SelectionNameFilterCompilation.ForPage(model, table, page).Bindings);
        Assert.Equal("customerName", filter.FilterKey);
        Assert.Equal(SelectionNameFilterKind.JoinedScalarLike, filter.Kind);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var projection = ReadProjectionCompilation.ForPage(model, table, page);
        Assert.True(projection.Detail.CanCompile, string.Join(" / ", projection.Detail.Gaps.Select(gap => gap.Reason)));
        Assert.True(projection.List.CanCompile, string.Join(" / ", projection.List.Gaps.Select(gap => gap.Reason)));
        Assert.Contains(projection.Detail.OutputFields, field => field.JsonName == "customerName");
        Assert.Contains(projection.List.OutputFields, field => field.JsonName == "customerName");

        var root = Path.Combine(Path.GetTempPath(), "metarill-single-page-label", Guid.NewGuid().ToString("N"));
        try
        {
            var package = new ApplicationPackager().Create(catalog, Path.Combine(root, "application"),
                model.Namespace, NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication, package.Mode);
            Assert.True(package.FrontendIncluded);
            // 生成项目的编译目录独立于完整包，避免 SDK 的默认递归包含两套源码。
            var probe = Path.Combine(root, "probe");
            var generated = Path.Combine(probe, "generated");
            new CSharpGenerator().Generate(catalog, generated, model.Namespace);
            var detail = await File.ReadAllTextAsync(Path.Combine(generated, "frontend/pages/yzp/mt_single_page_label_order-detail-104.vue"));
            var callback=labelType switch
            {
                "int32" => "row.shortName==null?null:String(row.shortName)",
                null or "int64" => "row.shortName",
                _ => """row.$selectionLabels?.["shortName"]??null"""
            };
            Assert.Contains("this.entity.customerName="+callback,detail);
            Assert.Contains("selected-name-field=\"shortName\"", detail);
            var list = await File.ReadAllTextAsync(Path.Combine(generated, "frontend/pages/yzp/mt_single_page_label_order-list-104.vue"));
            Assert.Contains("customerName", list);
            var service = await File.ReadAllTextAsync(Path.Combine(generated, "Services/MtSinglePageLabelOrderService.g.cs"));
            Assert.Contains("DisplayNameColumnId=\"28\"", service);
            Assert.Contains(linkedLabel||labelType is not null?"DerivedOptionsPlan104_15":"entity.ShortName",service);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(probe);
            var serviceType=assembly.GetType("Example.SinglePageLabel.Generated.Services.MtSinglePageLabelOrderService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            if(linkedLabel)AssertProjectShortNamePlan(model,table,page,serviceType,service,alternatePage,labelType);
            if(labelType is not null)
            {
                AssertScalarSelectionPlan(model,table,page,serviceType,service,alternatePage,linkedLabel,labelType);
                if(labelType is not ("int32" or "int64"))
                {
                    var candidatePageId=alternatePage?"202":"201";
                    var candidate = await File.ReadAllTextAsync(Path.Combine(generated,$"frontend/pages/yzp/mt_single_page_label_party-list-{candidatePageId}.vue"));
                    Assert.Contains("res.map?.selectionLabels",candidate);
                    Assert.Contains("Object.defineProperty(row,'$selectionLabels'",candidate);
                    if(labelType is "decimal" or "datetime")
                    {
                        var node=NonRedundantApplicationFixture.Start("node",root);
                        var label=labelType=="decimal"?"9007199254740993.12345678":"2026-11-20 12:23:34.123456";
                        var wireValue=labelType=="decimal"?"9007199254740992":JsonSerializer.Serialize("2026-11-20 12:23:34");
                        foreach(var argument in new[]{Path.Combine(NonRedundantApplicationFixture.TestDirectory(),
                                "SingleSelectionScalarReceiptProbe.mjs"),Path.Combine(root,"application"),candidatePageId,label,wireValue})
                            node.ArgumentList.Add(argument);
                        await NonRedundantApplicationFixture.RunAsync(node);
                    }
                }
                if(alternatePage)
                    foreach(var operation in new[]{"restore","build"})
                        await NonRedundantApplicationFixture.BuildAsync(Path.Combine(root,"application"),operation);
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>同项目派生简称联到真实字典，来源业务页、字典和末端均有独立项目及发布范围。</summary>
    private static void AddProjectShortNameLink(MetadataCatalog catalog,bool storedTerminal,string? labelType=null)
    {
        var project=catalog.YzProjectId;
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;
        catalog.ConfigTables.Add(new(){Id="4",TableName="mt_single_page_label_brand",YzProjectId=project,IsRongyu=storedTerminal?1:0});
        catalog.ConfigPages.Add(new(){Id="401",ConfigTableId="4",YzProjectId=project,YzAdminTypeId="5",WhereSql="name <> '停用品牌'"});
        catalog.ConfigColumns.AddRange([
            new(){Id="41",ConfigTableId="4",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="42",ConfigTableId="4",YzProjectId=project,ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="43",ConfigTableId="4",YzProjectId=project,ColumnName="name",LogicalType="string"},
            new(){Id="44",ConfigTableId="4",YzProjectId=project,ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="29",ConfigTableId="2",YzProjectId=project,ColumnName="brand_id",LogicalType="int64",LinkConfigTableId="4",
                ControlKind="List",ControlDetail="""{"pageId":"401","tableId":"4","nameField":"name"}"""}
        ]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="40141",ConfigPageId="401",ConfigColumnId="41",YzProjectId=project,IsShow=1},
            new(){Id="40143",ConfigPageId="401",ConfigColumnId="43",YzProjectId=project,IsShow=1},
            new(){Id="20129",ConfigPageId="201",ConfigColumnId="29",YzProjectId=project,IsShow=1}
        ]);
        var label=catalog.ConfigColumns.Single(column=>column.Id=="28");
        label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        if(labelType is not null)
            catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",YzProjectId=project,ColumnName="reference_code",LogicalType=labelType});
        label.Extra["columnFullName"]=JsonSerializer.SerializeToElement(labelType is null?"brand.name":"brand.reference_code");
    }

    /// <summary>从生成程序集检查真正用于业务读取及导入的固定计划。</summary>
    private static void AssertProjectShortNamePlan(GenerationModel model,TableModel table,PageModel page,Type serviceType,
        string service,bool alternatePage,string? labelType=null)
    {
        const System.Reflection.BindingFlags statics=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
        const System.Reflection.BindingFlags instance=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(serviceType.GetField("ReadPlan104",statics)!.GetValue(null));
        var sql=read.GetType().GetProperty("MySql",instance)!.GetValue(read)!;
        var from=Assert.IsType<string>(sql.GetType().GetProperty("From",instance)!.GetValue(sql));
        Assert.Contains("`mt_single_page_label_brand`",from);
        Assert.Contains("`group_id`",from);
        Assert.Contains("`yz_project_id`",from);
        Assert.Contains("`delete_no`",from);
        var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(sql.GetType().GetField("constants",instance)!.GetValue(sql));
        Assert.Contains("停用品牌",constants.Values);
        if(alternatePage)Assert.Contains(7m,constants.Values);
        var baseline=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(serviceType.GetField("ReadPlan101",statics)!.GetValue(null));
        var baselineSql=baseline.GetType().GetProperty("MySql",instance)!.GetValue(baseline)!;
        Assert.DoesNotContain("`mt_single_page_label_brand`",Assert.IsType<string>(
            baselineSql.GetType().GetProperty("From",instance)!.GetValue(baselineSql)));
        foreach(var pageId in new[]{"104","105"})
        {
            var excel=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                serviceType.GetField("DerivedOptionsPlan"+pageId+"_15",statics)!.GetValue(null));
            Assert.Equal(labelType??"string",excel.OutputTypes["short_name"]);
            var candidateSql=excel.GetType().GetProperty("MySql",instance)!.GetValue(excel)!;
            var candidateConstants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                candidateSql.GetType().GetField("constants",instance)!.GetValue(candidateSql));
            Assert.Contains("停用品牌",candidateConstants.Values);
        }
        if(labelType is null)Assert.Contains("""scope.Filters.Add(new("short_name",FixedReadComparison.Equal,cell.ToString().Trim()))""",service);
        var scope=Assert.Single(NonRedundantReadCompilation.ProjectSingleTargets(model,table,page,["customer_name"]),item=>item.ColumnId=="15");
        Assert.Equal(alternatePage?"202":"201",scope.PageId);
        var forged=scope with{DisplayNameColumnId="25"};
        Assert.Throws<InvalidOperationException>(()=>NonRedundantReadCompilation.CompilePage(model,table,
            ["id","customer_name"],[],[],[forged],[]));
        var nested=Assert.Single(scope.NestedTargets);
        var wrongSource=scope with{NestedTargets=[nested with{SourcePageId="301"}]};
        Assert.Throws<InvalidOperationException>(()=>NonRedundantReadCompilation.CompilePage(model,table,
            ["id","customer_name"],[],[],[wrongSource],[]));
    }

    /// <summary>标量回执保持精度，业务查询仍投影文本名称，Excel 以真实列类型匹配。</summary>
    private static void AssertScalarSelectionPlan(GenerationModel model,TableModel table,PageModel page,Type serviceType,
        string service,bool alternatePage,bool linkedLabel,string labelType)
    {
        const System.Reflection.BindingFlags statics=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
        const System.Reflection.BindingFlags instance=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        foreach(var pageId in new[]{"104","105"})
        {
            var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(serviceType.GetField("ReadPlan"+pageId,statics)!.GetValue(null));
            Assert.Equal("string",read.OutputTypes["customer_name"]);
            var sql=read.GetType().GetProperty("MySql",instance)!.GetValue(read)!;
            var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                sql.GetType().GetProperty("Expressions",instance)!.GetValue(sql));
            Assert.Contains(linkedLabel?"`reference_code`":"`short_name`",expressions["customer_name"]);
            Assert.Contains(labelType=="bool"?"THEN 'true' ELSE 'false'":" AS CHAR)",expressions["customer_name"]);
            Assert.NotNull(serviceType.GetMethod("Export"+pageId+"Async"));
            Assert.Contains("var rowsCustomerId=await DerivedOptionsRows"+pageId+"_15Async",service);
        }
        Assert.Matches("""scope\.Filters\.Add\(new\("short_name",\s*FixedReadComparison\.Equal,\s*key\)\)""",service);
        var target=model.Tables.Single(item=>item.Source.Id=="2");
        var dictionary=target.Pages.Single(item=>item.Source.Id==(alternatePage?"202":"201"));
        var vo=serviceType.Assembly.GetType(model.Namespace+".Generated.VOs."+dictionary.Name+"Vo",true)!;
        if(labelType is "int32" or "int64")
        {
            Assert.Contains(labelType=="int64"?"long.TryParse(label,":"int.TryParse(label,",service);
            Assert.Contains("NonRedundantReads.Value<"+(labelType=="int64"?"long?":"int?")+
                ">(row,\"short_name\")?.ToString(CultureInfo.InvariantCulture)",service);
            var integer=labelType=="int64"?"9007199254740993":"2147483647";
            var selected=JsonSerializer.Deserialize("{\"shortName\":\""+integer+"\"}",vo,Metarill.Runtime.JsonDefaults.Options)!;
            var wire=JsonSerializer.SerializeToElement(selected,vo,Metarill.Runtime.JsonDefaults.Options).GetProperty("shortName");
            if(labelType=="int64")Assert.Equal(integer,wire.GetString());
            else Assert.Equal(int.MaxValue,wire.GetInt32());
        }
        else
        {
            Assert.Contains("MultiValueLabel.Parse(\""+labelType+"\",cell.ToString().Trim())",service);
            Assert.Contains("MultiValueLabel.Text(\""+labelType+"\",NonRedundantReads.Value<",service);
            AssertScalarSelectionReceipt(model,dictionary,vo,labelType);
        }

        var scope=Assert.Single(NonRedundantReadCompilation.ProjectSingleTargets(model,table,page,["customer_name"]),item=>item.ColumnId=="15");
        Assert.Equal("104",scope.SourcePageId);
        var visibility=model.Catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==dictionary.Source.Id&&field.ConfigColumnId=="28");
        visibility.IsShow=visibility.IsEdit=0;
        Assert.Throws<InvalidOperationException>(()=>NonRedundantReadCompilation.CompilePage(model,table,["customer_name"],[],[],[scope],[]));
    }

    /// <summary>执行生成控制器的标签回执，逐字核对精确文本、空值和未使用列的边界。</summary>
    private static void AssertScalarSelectionReceipt(GenerationModel model,PageModel page,Type vo,string type)
    {
        var label=ScalarLabelExample(type);
        var rows=Array.CreateInstance(vo,2);
        const long recordId=9007199254740995;
        for(var index=0;index<rows.Length;index++)
        {
            var row=Activator.CreateInstance(vo)!;
            vo.GetProperty("Id")!.SetValue(row,recordId+index);
            if(index==0)vo.GetProperty("ShortName")!.SetValue(row,MultiValueLabel.Parse(type,label));
            rows.SetValue(row,index);
        }
        var controller=vo.Assembly.GetType(model.Namespace+".Generated.Controllers."+page.Name+"Controller",true)!;
        var receipt=controller.GetMethod("SelectionLabels",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[rows]);
        var byId=Assert.IsType<Dictionary<string,Dictionary<string,string?>>>(receipt);
        Assert.Equal(new KeyValuePair<string,string?>("shortName",label),Assert.Single(byId["9007199254740995"]));
        Assert.Equal(new KeyValuePair<string,string?>("shortName",null),Assert.Single(byId["9007199254740996"]));
    }

    /// <summary>用覆盖实际精度边界的标量检查各选择回执。</summary>
    private static string ScalarLabelExample(string type)=>type switch
    {
        "int32"=>"2147483647", "int64"=>"9007199254740993", "bool"=>"false", "decimal"=>"9007199254740993.12345678",
        "double"=>"1e-8", "date"=>"2026-11-20", "datetime"=>"2026-11-20 12:23:34.123456", "time"=>"-100:02:03.123456",
        _=>throw new ArgumentException("测试使用的选择标签类型无效。",nameof(type))
    };

    /// <summary>旧主键写法在全局单选的字段定义和页面覆盖中沿用同一发布范围。</summary>
    [Theory]
    [InlineData(0,0,true,false)]
    [InlineData(0,0,false,false)]
    [InlineData(1,0,true,true)]
    [InlineData(1,1,false,false)]
    public Task Global_single_legacy_id_preserves_web_filter_and_excel(int storage,int targetStorage,bool fieldId,bool rowProject) =>
        Single_id_display_preserves_exact_web_filter_and_excel(storage,targetStorage,global:true,fieldId:fieldId,
            globalSource:true,rowProject:rowProject,legacyId:true);

    /// <summary>项目内单选的原页面覆盖可继续用旧主键写法，保留已有名称副本。</summary>
    [Theory]
    [InlineData(0,0)]
    [InlineData(0,1)]
    [InlineData(1,0)]
    [InlineData(1,1)]
    public Task Project_single_legacy_id_preserves_web_filter_and_excel(int storage,int targetStorage) =>
        Single_id_display_preserves_exact_web_filter_and_excel(storage,targetStorage,legacyId:true);

    /// <summary>原单选用 ID 显示时，原筛选和 Excel 使用物理外键并保留独立目标父范围。</summary>
    [Theory]
    [InlineData(0,1)]
    [InlineData(0,0)]
    [InlineData(1,1)]
    [InlineData(0,0,true)]
    [InlineData(0,1,true,true)]
    [InlineData(1,0,true,true,true)]
    [InlineData(1,1,true)]
    [InlineData(0,0,true,false,true)]
    [InlineData(0,0,true,true,false,true)]
    [InlineData(0,1,true,true,false,true,true)]
    [InlineData(0,0,true,false,false,true,true)]
    [InlineData(0,1,true,false,false,true)]
    [InlineData(1,0,true,true,false,true)]
    [InlineData(1,1,true,true,false,true,true)]
    [InlineData(1,0,true,false,false,true,true)]
    [InlineData(1,1,true,false,false,true)]
    [InlineData(1,0,true,true,false,true,true)]
    [InlineData(1,1,true,true,false,true)]
    [InlineData(1,0,true,false,false,true)]
    [InlineData(1,1,true,false,false,true,true)]
    [InlineData(1,0,true,true,false,true,false,true)]
    [InlineData(1,0,true,true,false,true,true,true)]
    [InlineData(1,1,true,true,false,true,false,true)]
    [InlineData(1,1,true,true,false,true,true,true)]
    [InlineData(1,0,true,false,false,true,false,true)]
    [InlineData(1,0,true,false,false,true,true,true)]
    [InlineData(1,1,true,false,false,true,false,true)]
    [InlineData(1,1,true,false,false,true,true,true)]
    [InlineData(1,0,true,false,false,false,true,true)]
    [InlineData(1,0,true,true,false,false,true,true)]
    [InlineData(1,1,true,false,false,false,true,true)]
    [InlineData(1,1,true,true,false,false,true,true)]
    public async Task Single_id_display_preserves_exact_web_filter_and_excel(
        int storage,int targetStorage,bool global=false,bool fieldId=false,bool accountParent=false,
        bool globalSource=false,bool rowProject=false,bool fixedOnly=false,bool legacyId=false)
    {
        var catalog=NonRedundantApplicationFixture.Catalog("mt_single_id");
        var idDisplay=legacyId?" \tID\r ":"id";
        catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=storage;
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=targetStorage;
        if(global)
        {
            // 全局选档使用原 type=1 页面，没有目标行项目列时仍执行发布条件。
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.RemoveAll(column=>column.Id is "22" or "16" or "17" || fieldId&&column.Id=="111");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "22" or "16" or "17" ||
                fieldId&&field.ConfigColumnId=="111");
            foreach(var sourcePage in catalog.ConfigPages.Where(page=>page.ConfigTableId=="1"))
                sourcePage.OrderBy="id desc";
            var target=catalog.ConfigPages.Single(page=>page.Id=="201");
            catalog.ConfigColumns.Add(new(){Id="212",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="status",LogicalType="int32"});
            target.WhereSql="status=83";
            if(accountParent)
            {
                catalog.ConfigColumns.Add(new(){Id="213",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                    ColumnName="store_id",LogicalType="int64"});
                target.WhereSql+=" AND group_id=@parent_id AND store_id=@current_store_id";
            }
            if(fieldId)
            {
                var foreign=catalog.ConfigColumns.Single(column=>column.Id=="15");
                foreign.ControlDetail=JsonSerializer.Serialize(new{pageId="201",nameField=idDisplay});
                foreign.LinkConfigTableId="";
            }
        }
        if(globalSource)
        {
            // 全局来源组合使用独立字典，隔离本次主键显示与既有普通项目父级。
            catalog.ConfigTables.Single(table=>table.Id=="1").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            var omitted = rowProject ? new[] { "19", "27" } : new[] { "12", "19", "27" };
            catalog.ConfigColumns.RemoveAll(column => omitted.Contains(column.Id));
            // 这组只消费字典的 type=1 页，源表未参与 type=2 多选。
            catalog.ConfigPages.RemoveAll(page => page.Id == "102");
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == "102" || omitted.Contains(field.ConfigColumnId));
            foreach(var sourcePage in catalog.ConfigPages.Where(page=>page.ConfigTableId=="1"))
                sourcePage.WhereSql=rowProject?"yz_project_id=@current_yz_project_id":"";
            if(storage==1&&!fixedOnly)
            {
                // 复用全局单选已支持的账号范围，并保留原固定状态过滤。
                catalog.ConfigColumns.Add(new(){Id="213",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                    ColumnName="store_id",LogicalType="int64"});
                catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql+=" AND store_id=@current_store_id";
                if(!fieldId)
                {
                    // 冗余名称回填从实际业务行取归属，所有该表入口必须写入同一归属。
                    catalog.ConfigColumns.Add(new(){Id="113",ConfigTableId="1",YzProjectId=catalog.YzProjectId,
                        ColumnName="store_id",LogicalType="int64"});
                    foreach(var sourcePage in catalog.ConfigPages.Where(page=>page.ConfigTableId=="1"))
                        sourcePage.WhereSql=rowProject?sourcePage.WhereSql+" AND store_id=@current_store_id":"store_id=@current_store_id";
                }
            }
        }

        // R1 对照保留原名称缓存，本用例只在 ID 页开启筛选。
        if(storage==1)
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId=="15"))
                field.Extra.Remove("isSearch");
        if(fixedOnly&&!fieldId)
            catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="101"&&field.ConfigColumnId=="15")
                .Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        foreach(var field in catalog.ConfigPageColumns.Where(field=>(field.ConfigPageId is "104" or "105")&&field.ConfigColumnId=="15"&&!fieldId))
            field.Extra["controlDetail"]=JsonSerializer.SerializeToElement(new{nameField=idDisplay});
        var page=catalog.ConfigPages.Single(page=>page.Id=="104");page.IsExport=1;
        page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(targetStorage==0?"list":"edit");
        catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId=="15")
            .Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        const string ns="Example.SingleIdDisplay";
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(table=>table.Source.Id=="1");
        var actual=table.Pages.Single(page=>page.Source.Id=="104");
        if (globalSource)
        {
            Assert.True(table.IsGlobal);
            Assert.Equal(rowProject, FixedPageQueryCompilation.For(table,actual).IdentityScopes
                .Any(scope=>scope.Source=="project"&&scope.Column.Source.ColumnName=="yz_project_id"));
        }
        var selection=NonRedundantSelectionCompilation.Resolve(model,table,actual,table.Columns.Single(column=>column.Source.Id=="15"));
        Assert.True(selection.Name.IsId);
        Assert.Equal("201",selection.TargetPage.Source.Id);
        if (fixedOnly)
        {
            var relation=Assert.Single(RelationCompilation.ForPage(model,actual), candidate=>candidate.SourceColumn.Source.Id=="15");
            Assert.True(relation.FixedGlobalSelection);
            Assert.False(NonRedundantReadCompilation.UsesProjectSingleRead(relation));
        }
        Assert.Empty(SelectionNameFilterCompilation.ForPage(model,table,actual).Gaps);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if (storage == 1 && !global)
            Assert.Contains("customer_name", MixedRelationPropagationCompilation.ForModel(model)
                .MixedSourceColumns["mt_single_id_order"]);
        if(storage==1&&globalSource)
        {
            var binding=Assert.Single(GlobalCachedSourceCompilation.ForModel(model),
                candidate=>candidate.Source.Source.Id=="1"&&candidate.Foreign.Source.Id=="15");
            var caches=MixedRelationPropagationCompilation.ForModel(model)
                .MixedSourceColumns.GetValueOrDefault("mt_single_id_order",[]);
            if(fieldId)
            {
                Assert.Null(binding.Cache);
                Assert.Empty(caches);
                Assert.DoesNotContain(table.Columns,column=>column.Source.ColumnName=="customer_id_id");
            }
            else
            {
                Assert.Equal("customer_name",binding.Cache?.Source.ColumnName);
                Assert.Contains("customer_name",caches);
            }
        }
        if(fixedOnly&&!fieldId)
        {
            // 同一实际字典页同时决定原名称筛选和名称重算，改状态也要触发反查。
            var namedPage=table.Pages.Single(candidate=>candidate.Source.Id=="101");
            var namedFilter=SelectionNameFilterCompilation.ForPage(model,table,namedPage);
            Assert.Empty(namedFilter.Gaps);
            Assert.Contains(namedFilter.Bindings,filter=>filter.Source.Source.Id=="15"&&filter.FilterKey=="customerName");
            var cachePlan=Assert.Single(RelationPropagationCompilation.DerivedBindings(model),
                candidate=>candidate.Cache.Source.ColumnName=="customer_name");
            Assert.Equal("201",cachePlan.ScopedSinglePageId);
            var definitions=RelationPropagationCompilation.Definitions([cachePlan]);
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.NonPublic;
            var refresh=typeof(Metarill.Data.Queries.MySqlNonRedundantReadCompiler)
                .GetMethod("CompileRefresh",flags|System.Reflection.BindingFlags.Static)!
                .Invoke(null,[catalog,"1",new[]{"customer_name"},definitions,null])!;
            var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                refresh.GetType().GetProperty("Constants",flags|System.Reflection.BindingFlags.Instance)!.GetValue(refresh));
            Assert.Contains(83,constants.Values);
            var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                refresh.GetType().GetProperty("Reverse",flags|System.Reflection.BindingFlags.Instance)!.GetValue(refresh));
            Assert.Contains(reverse.Cast<object>(),reference=>
                reference.GetType().GetProperty("Outputs")!.GetValue(reference) is
                    IReadOnlyDictionary<string,IReadOnlySet<string>> dependencies &&
                dependencies.TryGetValue("customer_name",out var fields)&&fields.Contains("status"));
        }
        var root=Path.Combine(Path.GetTempPath(),"metarill-single-id",Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var list=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/mt_single_id_order-list-104.vue"));
            Assert.Contains("filters.customerId",list);
            Assert.DoesNotContain("filters.customerName",list);
            var detail=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/mt_single_id_order-detail-104.vue"));
            Assert.Contains("selected-name-field=\"id\"",detail);
            Assert.Contains("readonlyDisplayText(entity.customerId)",detail);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtSingleIdOrderService.g.cs"));
            if(global&&!fieldId)
            {
                var original=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/mt_single_id_order-detail-101.vue"));
                Assert.Contains("selected-name-field=\"name\"",original);
            }
            Assert.Contains("case \"customerId\":",service);
            Assert.Contains("ImportRelation105_15Async",service);
            Assert.Contains("namesCustomerId",service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var serviceType=assembly.GetType(ns+".Generated.Services.MtSingleIdOrderService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            if(global)
            {
                const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic;
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    serviceType.GetField("DerivedOptionsPlan104_15",hidden|System.Reflection.BindingFlags.Static)!.GetValue(null));
                var requiresAccount=accountParent||globalSource&&storage==1&&!fixedOnly;
                Assert.Equal(requiresAccount,plan.RequiresAccount);
                if(requiresAccount)plan=plan.BindAccount(new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5")
                    {StoreId=9007199254740993L});
                var sql=plan.GetType().GetProperty("MySql",hidden|System.Reflection.BindingFlags.Instance)!.GetValue(plan)!;
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    sql.GetType().GetProperty("Constants",hidden|System.Reflection.BindingFlags.Instance)!.GetValue(sql));
                Assert.Contains(83,constants.Values);
                if(requiresAccount)Assert.Contains(9007199254740993L,constants.Values);
                var option=serviceType.GetMethod("ReadDerivedOption104_15",hidden|System.Reflection.BindingFlags.Static)!
                    .Invoke(null,[new Dictionary<string,object?>{["id"]=9007199254740993L}]);
                var jsonOptions=new JsonSerializerOptions(JsonSerializerDefaults.Web);
                jsonOptions.Converters.Add(new Metarill.Core.Contracts.StringLongJsonConverter());
                var json=JsonSerializer.SerializeToElement(option,jsonOptions);
                foreach(var key in new[]{"id","name","value","text"})
                    Assert.Equal("9007199254740993",json.GetProperty(key).GetString());
            }
            if(storage==0)
            {
                var request=new Metarill.Core.Contracts.PageRequest
                {
                    Filters=new(){{"customerId",JsonSerializer.SerializeToElement("9007199254740993")}}
                };
                var actor=new Metarill.Core.Security.RuntimeActor(1,"单选 ID",false,catalog.YzProjectId,"5");
                var filters=(IReadOnlyList<Metarill.Data.Queries.FixedReadFilter>)serviceType
                    .GetMethod("ReadFilters104",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!
                    .Invoke(null,[request,actor])!;
                var filter=Assert.Single(filters,item=>item.Field=="customer_id");
                Assert.Equal(Metarill.Data.Queries.FixedReadComparison.Equal,filter.Comparison);
                Assert.Equal(9007199254740993L,Assert.IsType<long>(filter.Value));
                if (rowProject)
                {
                    var project = Assert.Single(filters, item => item.Field == "yz_project_id");
                    Assert.Equal(54L, Assert.IsType<long>(project.Value));
                }
            }
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),
                ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    /// <summary>同一行项目字典的原单选、导出及普通业务各取自己的范围，显式项目条件继续生效。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(0,true,true)]
    [InlineData(1,false,true)]
    [InlineData(1,true,false)]
    public Task Stored_global_single_with_constants_keeps_candidate_and_business_scopes(int storage,bool idLabel,bool textProject)=>
        VerifyStoredGlobalSelectionScopes(storage,idLabel,textProject,unfiltered:false);

    /// <summary>原单选实际引用仅按当前项目限定的字典页时，保留原候选、名称和工作簿入口。</summary>
    [Theory]
    [InlineData(0,0,false,false)]
    [InlineData(0,1,true,true)]
    [InlineData(1,0,false,true)]
    [InlineData(1,1,true,false)]
    public async Task Global_single_can_use_actually_published_project_dictionary(
        int sourceStorage,int targetStorage,bool textProject,bool literal)
    {
        const string ns="Example.GlobalSingleProjectDictionary";
        const string prefix="mt_single_project_dictionary";
        var catalog=NonRedundantApplicationFixture.Catalog(prefix);
        var owner=catalog.ConfigTables.Single(item=>item.Id=="1");
        owner.IsRongyu=sourceStorage;
        var target=catalog.ConfigTables.Single(item=>item.Id=="2");
        target.IsRongyu=targetStorage;
        target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var excluded=new HashSet<string>(["16","17","27"],StringComparer.Ordinal);
        catalog.ConfigColumns.RemoveAll(item=>excluded.Contains(item.Id));
        catalog.ConfigPages.RemoveAll(item=>item.Id=="102");
        catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigPageId=="102"||excluded.Contains(item.ConfigColumnId));
        foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId=="1"))page.OrderBy="id desc";
        var published=catalog.ConfigPages.Single(item=>item.Id=="201");
        published.WhereSql="yz_project_id=@current_yz_project_id"+(literal?" AND amount>=1":"");
        published.IsExport=1;
        var detailPage=catalog.ConfigPages.Single(item=>item.Id=="104");
        detailPage.IsExport=1;
        detailPage.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        if(textProject)catalog.ConfigColumns.Single(item=>item.Id=="22").LogicalType="string";
        var foreign=catalog.ConfigColumns.Single(item=>item.Id=="15");
        var idDisplay=sourceStorage==0&&targetStorage==1;
        if(idDisplay)
        {
            catalog.ConfigColumns.RemoveAll(item=>item.Id=="111");
            catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigColumnId=="111");
        }
        foreign.ControlDetail=JsonSerializer.Serialize(new{pageId="201",tableId="2",nameField=idDisplay?"id":"name",whereSql=published.WhereSql});
        var proof=sourceStorage==0?GlobalSingleRelationTarget.Require(catalog,owner,foreign,target):
            GlobalSingleRelationTarget.RequireCached(catalog,owner,foreign,target);
        Assert.Equal(published.Id,proof.Page.Id);
        Assert.True(proof.ProjectSelectionPage);
        Assert.Null(proof.Parent);
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var selector=new SelectionControlDefinition("201",idDisplay?"id":"name","选择",published.WhereSql,"");
        var dictionary=model.Tables.Single(item=>item.Source.Id=="2");
        var selectedPage=dictionary.Pages.Single(item=>item.Source.Id=="201");
        var query=FixedPageQueryCompilation.For(dictionary,selectedPage);
        Assert.True(FixedPageQueryCompilation.TryProveSelection(model.Catalog,query,selector,out var reason),reason);
        Assert.False(FixedPageQueryCompilation.TryProveSelection(model.Catalog,query,
            selector with{WhereSql=selector.WhereSql+" AND amount = 999"},out _));

        var projectMarker=textProject?"@project_scope_text":"@project_scope_number";
        const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
        var candidate=Metarill.Data.Queries.MySqlNonRedundantReadCompiler.CompileGlobalCandidate(model.Catalog,"2","201",["id","name"]);
        var sqlScope=Assert.IsType<string>(candidate.GetType().GetProperty("Scope",hidden)!.GetValue(candidate));
        Assert.Contains("yz_project_id",sqlScope);
        Assert.Contains(projectMarker,sqlScope);
        Assert.DoesNotContain("group_id",sqlScope);
        Assert.Equal(literal,sqlScope.Contains("amount",StringComparison.Ordinal));
        if(sourceStorage==0&&!idDisplay)
        {
            // 业务详情解析名称时也把项目约束放到目标联接中，不能只缩小字典列表。
            var sourceRead=Metarill.Data.Queries.MySqlNonRedundantReadCompiler.Compile(model.Catalog,"1",["customer_name"]);
            var sourceSql=Assert.IsType<string>(sourceRead.GetType().GetProperty("From",hidden)!.GetValue(sourceRead));
            Assert.Contains("yz_project_id",sourceSql);
            Assert.Contains(projectMarker,sourceSql);
            Assert.True(Assert.IsType<bool>(sourceRead.GetType()
                .GetProperty("RequiresPublishedProjectIdentity",hidden)!.GetValue(sourceRead)));
        }

        if(sourceStorage==1)
        {
            // 回填依据真实来源外键，目标项目列和固定条件同样进入副本表达式。
            var cache=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("customer_name",cache.MixedSourceColumns[owner.TableName]);
            Assert.Contains(target.TableName,cache.MixedTargets);
            var plans=cache.GetType().GetProperty("Plans",hidden)!.GetValue(cache)!;
            var entry=Assert.IsAssignableFrom<System.Collections.IEnumerable>(plans).Cast<object>()
                .Single(item=>Equals(item.GetType().GetProperty("Key")!.GetValue(item),"1"));
            var tablePlan=entry.GetType().GetProperty("Value")!.GetValue(entry)!;
            var read=tablePlan.GetType().GetProperty("Read")!.GetValue(tablePlan)!;
            var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                read.GetType().GetProperty("Expressions",hidden)!.GetValue(read));
            Assert.Contains("yz_project_id",expressions["customer_name"]);
            Assert.Contains(projectMarker,expressions["customer_name"]);
            Assert.Equal(literal,expressions["customer_name"].Contains("amount",StringComparison.Ordinal));
        }

        var root=Path.Combine(Path.GetTempPath(),"metarill-single-project-dictionary",Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var sourceService=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtSingleProjectDictionaryOrderService.g.cs"));
            foreach(var method in new[]{"ImportRelation103_15Async","ImportRelation105_15Async","Export101Async","Export104Async"})
                Assert.Contains(method,sourceService);
            var detail=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/mt_single_project_dictionary_order-detail-104.vue"));
            Assert.Contains(idDisplay?"selected-name-field=\"id\"":"selected-name-field=\"name\"",detail);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            foreach(var serviceName in new[]{"MtSingleProjectDictionaryOrderService","MtSingleProjectDictionaryPartyService"})
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                    assembly.GetType(ns+".Generated.Services."+serviceName,true)!.TypeHandle);
            if(targetStorage==1)
            {
                using var session=new DatabaseSession(new()
                {
                    Provider="mysql",ExpectedDatabase="offline",
                    ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"
                });
                var generatedSql=CreateDictionarySql(assembly,ns,"MtSingleProjectDictionaryParty",session);
                var actor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
                var actual=generatedSql("Query201",[new PageRequest(),actor]);
                Assert.Contains("yz_project_id",actual);
                if(literal)Assert.Contains("amount",actual);
            }
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    /// <summary>原单选也须执行字典页实际声明的项目与账号等值。</summary>
    [Theory]
    [InlineData(0,0,"store")]
    [InlineData(1,0,"merchant")]
    [InlineData(0,1,"merchant")]
    [InlineData(1,1,"store")]
    public async Task Global_single_can_use_published_project_and_account_dictionary(int sourceStorage,int targetStorage,string ownership)
    {
        const string ns="Example.GlobalSingleProjectAccount";
        var catalog=NonRedundantApplicationFixture.Catalog("mt_single_project_account");
        var owner=catalog.ConfigTables.Single(item=>item.Id=="1");
        owner.IsRongyu=sourceStorage;
        var target=catalog.ConfigTables.Single(item=>item.Id=="2");
        target.IsRongyu=targetStorage;
        target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var removed=new HashSet<string>(["16","17","27"],StringComparer.Ordinal);
        catalog.ConfigColumns.RemoveAll(item=>removed.Contains(item.Id));
        catalog.ConfigPages.RemoveAll(item=>item.Id=="102");
        catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigPageId=="102"||removed.Contains(item.ConfigColumnId));
        var field=ownership+"_id";
        var scope=field+"=@current_"+field;
        catalog.ConfigColumns.AddRange([
            new(){Id="112",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName=field,LogicalType="int64"},
            new(){Id="28",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName=field,LogicalType="int64"}
        ]);
        foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId=="1"))
        {
            page.OrderBy="id desc";
            page.WhereSql=(page.WhereSql.Length>0?page.WhereSql+" AND ":"")+scope;
        }
        var published=catalog.ConfigPages.Single(item=>item.Id=="201");
        published.WhereSql="yz_project_id=@current_yz_project_id AND "+scope+" AND amount>=1";
        published.IsExport=1;
        var foreign=catalog.ConfigColumns.Single(item=>item.Id=="15");
        var proof=sourceStorage==0?GlobalSingleRelationTarget.Require(catalog,owner,foreign,target):
            GlobalSingleRelationTarget.RequireCached(catalog,owner,foreign,target);
        Assert.Equal(published.Id,proof.Page.Id);
        Assert.True(proof.ProjectSelectionPage);
        Assert.True(proof.ScopedAccount);
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var candidate=Metarill.Data.Queries.NonRedundantReads.CompileGlobalCandidate(model.Catalog,"2","201",["id","name"]);
        Assert.True(candidate.RequiresAccount);
        var actor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
        Assert.Throws<UnauthorizedAccessException>(()=>candidate.BindAccount(actor));
        const long ownerId=9007199254740993L;
        actor=ownership=="store"?actor with{StoreId=ownerId}:actor with{MerchantId=ownerId};
        var bound=candidate.BindAccount(actor);
        Assert.False(bound.RequiresAccount);
        const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
        var actual=bound.GetType().GetProperty("MySql",hidden)!.GetValue(bound)!;
        var sqlScope=Assert.IsType<string>(actual.GetType().GetProperty("Scope",hidden)!.GetValue(actual));
        Assert.Contains("yz_project_id",sqlScope);
        Assert.Contains(field,sqlScope);
        Assert.Contains("amount",sqlScope);
        var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
            actual.GetType().GetProperty("Constants",hidden)!.GetValue(actual));
        Assert.Contains(ownerId,parameters.Values);

        if(sourceStorage==1)
        {
            var cache=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("customer_name",cache.MixedSourceColumns[owner.TableName]);
            Assert.Contains(target.TableName,cache.MixedTargets);
            var plans=cache.GetType().GetProperty("Plans",hidden)!.GetValue(cache)!;
            var item=Assert.IsAssignableFrom<System.Collections.IEnumerable>(plans).Cast<object>()
                .Single(entry=>Equals(entry.GetType().GetProperty("Key")!.GetValue(entry),"1"));
            var tablePlan=item.GetType().GetProperty("Value")!.GetValue(item)!;
            var read=tablePlan.GetType().GetProperty("Read")!.GetValue(tablePlan)!;
            var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                read.GetType().GetProperty("Expressions",hidden)!.GetValue(read));
            var name=expressions["customer_name"];
            Assert.Contains("yz_project_id",name);
            Assert.Contains("b."+field,name.Replace("\x60","",StringComparison.Ordinal));
            Assert.Contains("amount",name);
        }
        var root=Path.Combine(Path.GetTempPath(),"metarill-single-project-account",Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtSingleProjectAccountOrderService.g.cs"));
            foreach(var method in new[]{"ImportRelation103_15Async","ImportRelation105_15Async","Export101Async"})
                Assert.Contains(method,service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            foreach(var name in new[]{"MtSingleProjectAccountOrderService","MtSingleProjectAccountPartyService"})
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                    assembly.GetType(ns+".Generated.Services."+name,true)!.TypeHandle);
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    /// <summary>原下拉的页级名称与发布范围一起冻结，项目内与显式全局来源使用同一控件。</summary>
    [Theory]
    [InlineData(false,1,false,"int32")]
    [InlineData(true,0,false,"int64")]
    [InlineData(false,0,true,"decimal")]
    [InlineData(true,0,true,"datetime")]
    [InlineData(false,1,false,"bool")]
    [InlineData(true,0,false,"date")]
    [InlineData(false,0,false,"double")]
    [InlineData(true,0,true,"time")]
    [InlineData(false,0,true,"string")]
    public Task Global_list_page_label_uses_the_published_dictionary(bool globalSource,int targetStorage,bool linkedLabel,string labelType)=>
        CheckListPageLabel(globalSource,targetStorage,linkedLabel,labelType,storedSource:false,globalTarget:true);

    /// <summary>原下拉使用页级候选名称，冗余来源按表级名称写入、传播和回填。</summary>
    [Theory]
    [InlineData(false,true,1,false,"bool")]
    [InlineData(true,true,1,false,"int64")]
    [InlineData(false,true,0,true,"decimal")]
    [InlineData(true,true,0,true,"string")]
    [InlineData(false,false,1,false,"time")]
    [InlineData(false,false,0,false,"datetime")]
    public Task Stored_list_page_label_retains_the_canonical_cache(bool globalSource,bool globalTarget,int targetStorage,
        bool linkedLabel,string labelType)=>
        CheckListPageLabel(globalSource,targetStorage,linkedLabel,labelType,storedSource:true,globalTarget);

    /// <summary>项目与全局字典的下拉全称副本允许跨页使用等价布尔条件，拒绝不同值。</summary>
    [Theory]
    [InlineData(false,"true")]
    [InlineData(true,"true")]
    [InlineData(false,"false")]
    [InlineData(true,"false")]
    public Task Stored_list_name_cache_accepts_equal_typed_conditions(bool globalTarget,string checkboxValue)=>
        CheckListPageLabel(false,globalTarget?0:1,false,globalTarget?"string":"time",
            storedSource:true,globalTarget,checkboxValue);

    private static async Task CheckListPageLabel(bool globalSource,int targetStorage,bool linkedLabel,string labelType,
        bool storedSource,bool globalTarget,string? checkboxValue=null)
    {
        const string ns="Example.GlobalListPageLabel";
        var catalog=NonRedundantApplicationFixture.Catalog("mt_global_list_label");
        var owner=catalog.ConfigTables.Single(item=>item.Id=="1");
        var target=catalog.ConfigTables.Single(item=>item.Id=="2");
        owner.IsRongyu=storedSource?1:0;
        target.IsRongyu=targetStorage;
        if(globalTarget)target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        else if(targetStorage==1)catalog.ConfigTables.Single(item=>item.Id=="3").IsRongyu=0;
        var removed=new HashSet<string>(["16","17","27"],StringComparer.Ordinal);
        var storage=catalog.ConfigColumns.Single(column=>column.Id=="111");
        if(storedSource)
            foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="1"&&page.Id!="102"))
            {
                if(!catalog.ConfigPageColumns.Any(item=>item.ConfigPageId==page.Id&&item.ConfigColumnId==storage.Id))
                    catalog.ConfigPageColumns.Add(new(){Id=page.Id+storage.Id,ConfigPageId=page.Id,ConfigColumnId=storage.Id,
                        YzProjectId=catalog.YzProjectId,IsShow=1});
            }
        if(globalSource)
        {
            owner.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            removed.Add("12");
            var sourceKey=catalog.ConfigColumns.Single(column=>column.Id=="19");
            sourceKey.ControlKind="";
            sourceKey.ControlDetail="";
        }
        catalog.ConfigColumns.RemoveAll(item=>removed.Contains(item.Id));
        catalog.ConfigPages.RemoveAll(item=>item.Id=="102");
        catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigPageId=="102"||removed.Contains(item.ConfigColumnId));
        foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId=="1"))
        {
            page.OrderBy="id desc";
            if(globalSource)page.WhereSql="";
        }
        var published=catalog.ConfigPages.Single(item=>item.Id=="201");
        published.Extra["type"]=JsonSerializer.SerializeToElement(0);
        published.WhereSql="yz_project_id=@current_yz_project_id AND amount>=1";
        var accountScope=labelType=="bool";
        if(accountScope)
        {
            const string store="store_id=@current_store_id";
            catalog.ConfigColumns.AddRange([
                new(){Id="112",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"},
                new(){Id="28",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"}
            ]);
            foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId=="1"))
                page.WhereSql=(page.WhereSql.Length>0?page.WhereSql+" AND ":"")+store;
            published.WhereSql+=" AND "+store;
        }
        var alias=new ColumnMetadata{Id="22080",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
            ColumnName="short_name",LogicalType=labelType};
        catalog.ConfigColumns.Add(alias);
        if(linkedLabel)AddPublishedShortNameLink(catalog,stored:true,declaredTable:true,labelType=="string"?null:labelType);
        catalog.ConfigPageColumns.Add(new(){Id="20122080",ConfigPageId="201",ConfigColumnId=alias.Id,
            YzProjectId=catalog.YzProjectId,IsShow=1});
        var alternatePage=!storedSource&&labelType=="decimal";
        if(alternatePage)
        {
            var alternate=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(published))!;
            alternate.Id="202";
            alternate.WhereSql+=" AND amount<=700";
            catalog.ConfigPages.Add(alternate);
            foreach(var field in catalog.ConfigPageColumns.Where(item=>item.ConfigPageId=="201").ToArray())
            {
                var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                copy.Id="202"+copy.ConfigColumnId;
                copy.ConfigPageId=alternate.Id;
                catalog.ConfigPageColumns.Add(copy);
            }
        }
        var foreign=catalog.ConfigColumns.Single(item=>item.Id=="15");
        foreign.ControlKind="List";
        foreign.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("201");
        if(checkboxValue is not null)
        {
            catalog.ConfigColumns.Add(new(){Id="29",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="release_enabled",LogicalType="bool"});
            var detail=System.Text.Json.Nodes.JsonNode.Parse(foreign.ControlDetail)!.AsObject();
            detail["whereSql"]="release_enabled=1";
            foreign.ControlDetail=detail.ToJsonString();
        }
        var expectedPage=alternatePage?"202":"201";
        foreach(var field in catalog.ConfigPageColumns.Where(item=>item.ConfigPageId is "104" or "105"&&item.ConfigColumnId=="15"))
            field.Extra["controlDetail"]=JsonSerializer.SerializeToElement(checkboxValue is not null
                ?JsonSerializer.Serialize(new {nameField="short_name",whereSql="release_enabled="+checkboxValue})
                :alternatePage
                ?"""{"pageId":"202","nameField":"short_name"}"""
                :"""{"nameField":"short_name"}""");
        catalog.ConfigPages.Single(page=>page.Id=="104").IsExport=1;
        catalog.ConfigPages.Single(page=>page.Id=="104").Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        catalog.ConfigPages.Single(page=>page.Id=="105").IsExport=1;
        var actualSource=catalog.ConfigPages.Single(page=>page.Id=="104");
        if(checkboxValue=="false")
        {
            var error=Assert.Throws<InvalidOperationException>(()=>ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,foreign,target));
            Assert.Contains("来源页附加条件必须一致",error.Message);
            return;
        }
        if(checkboxValue is not null)
            Assert.Equal("release_enabled",Assert.Single(ProjectScopedSingleRelationTarget.ControlScope(catalog,owner,foreign,target).Terms).Field);
        if(globalTarget)
        {
            var proof=storedSource?GlobalSingleRelationTarget.RequireCachedForPage(catalog,owner,foreign,target,actualSource):
                GlobalSingleRelationTarget.RequireRealtimeForPage(catalog,owner,foreign,target,actualSource);
            Assert.Equal(expectedPage,proof.Page.Id);
            Assert.Equal(alias.Id,proof.Name.Id);
            Assert.True(proof.UsesListPageScope);
        }
        else Assert.Equal("24",ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target)?.Name.Id);

        var root=Path.Combine(Path.GetTempPath(),"metarill-global-list-page-label",Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var serviceType=assembly.GetType(ns+".Generated.Services.MtGlobalListLabelOrderService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtGlobalListLabelOrderService.g.cs"));
            var detail=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/mt_global_list_label_order-detail-104.vue"));
            Assert.Contains("<zxz-uni-data-select",detail);
            Assert.Contains("this.entity.customerName=item ? item.name",detail);
            var model=GenerationModel.Create(catalog,ns);
            Assert.Empty(GenerationCapabilityAudit.Collect(model));
            if(storedSource)AssertStoredListPageLabel(model,assembly,serviceType,service,linkedLabel,labelType);
            else AssertGlobalListPageLabel(model,serviceType,service,labelType,expectedPage,linkedLabel,accountScope);
            if(alternatePage||storedSource&&labelType=="decimal")
            {
                var app=Path.Combine(root,"application");
                var package=new ApplicationPackager().Create(catalog,app,ns,NonRedundantApplicationFixture.Root());
                Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(app,operation);
            }
            if(storedSource)
            {
                var overrideField=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId=="104"&&item.ConfigColumnId=="15");
                var original=overrideField.Extra["controlDetail"];
                overrideField.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"tableId":"3","nameField":"short_name"}""");
                if(globalTarget)
                    Assert.Throws<InvalidOperationException>(()=>GlobalSingleRelationTarget.RequireCachedForPage(catalog,owner,foreign,target,actualSource));
                else
                    Assert.Throws<InvalidOperationException>(()=>ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target));
                overrideField.Extra["controlDetail"]=original;
            }
            var field=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==expectedPage&&item.ConfigColumnId==alias.Id);
            field.IsShow=field.IsEdit=0;
            if(!storedSource)
                Assert.Throws<InvalidOperationException>(()=>GlobalSingleRelationTarget.RequireRealtimeForPage(catalog,owner,foreign,target,actualSource));
            else if(globalTarget)
                Assert.Throws<InvalidOperationException>(()=>GlobalSingleRelationTarget.RequireCachedForPage(catalog,owner,foreign,target,actualSource));
            else
                Assert.Throws<InvalidOperationException>(()=>ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    private static void AssertStoredListPageLabel(GenerationModel model,Assembly assembly,Type serviceType,
        string service,bool linkedLabel,string labelType)
    {
        var canonical=Assert.Single(RelationPropagationCompilation.DerivedBindings(model),binding=>binding.Foreign.Source.Id=="15");
        Assert.Equal("name",canonical.Value.Source.ColumnName);
        Assert.Equal("customer_name",canonical.Cache.Source.ColumnName);
        var table=model.Tables.Single(item=>item.Source.Id=="1");
        var defaultPage=table.Pages.Single(item=>item.Source.Id=="101");
        Assert.Equal("name",Assert.Single(RelationCompilation.ForPage(model,defaultPage),item=>item.SourceColumn.Source.Id=="15")
            .NameColumn.Source.ColumnName);
        var catalog=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
            assembly.GetType(model.Namespace+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
        Assert.Contains("customer_name",catalog.MixedSourceColumns[table.Source.TableName]);
        foreach(var id in new[]{"104","105"})
        {
            var page=table.Pages.Single(item=>item.Source.Id==id);
            var candidate=Assert.Single(RelationCompilation.ForPage(model,page,forExcel:true),
                item=>item.SourceColumn.Source.Id=="15");
            Assert.Equal("short_name",candidate.NameColumn.Source.ColumnName);
            Assert.Equal("201",candidate.TargetPage.Source.Id);
            Assert.Contains("ImportRelation"+id+"_15Async",service);
            Assert.Contains("Export"+id+"Async",service);
            if(linkedLabel||labelType!="string")
            {
                const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Static;
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    serviceType.GetField("DerivedOptionsPlan"+id+"_15",flags)!.GetValue(null));
                Assert.Equal(labelType,plan.OutputTypes["short_name"]);
                Assert.Equal(labelType=="bool",plan.RequiresAccount);
            }
        }
    }

    /// <summary>实际选项、工作簿及两个业务页的读取计划必须同时保留目标发布范围。</summary>
    private static void AssertGlobalListPageLabel(GenerationModel model,Type serviceType,string service,string labelType,
        string pageId,bool linkedLabel,bool accountScope)
    {
        const BindingFlags statics=BindingFlags.NonPublic|BindingFlags.Static;
        const BindingFlags instance=BindingFlags.NonPublic|BindingFlags.Instance;
        var defaultRead=Plan("ReadPlan101");
        Assert.Contains("`name`",Expression(defaultRead,"customer_name"));
        foreach(var id in new[]{"104","105"})
        {
            var business=Plan("ReadPlan"+id);
            Assert.Equal("string",business.OutputTypes["customer_name"]);
            Assert.Contains(linkedLabel?(labelType=="string"?"`name`":"`reference_code`"):"`short_name`",
                Expression(business,"customer_name"));
            var from=(string)Sql(business).GetType().GetProperty("From",instance)!.GetValue(Sql(business))!;
            Assert.Contains("amount",from);
            Assert.Contains("yz_project_id",from);
            var candidate=Plan("DerivedOptionsPlan"+id+"_15");
            Assert.Equal(labelType,candidate.OutputTypes["short_name"]);
            Assert.Equal(accountScope,candidate.RequiresAccount);
            var actor=new RuntimeActor(7,"测试身份",false,model.Catalog.YzProjectId,"5");
            if(accountScope)Assert.Throws<UnauthorizedAccessException>(()=>candidate.BindAccount(actor));
            var scoped=Sql(candidate.BindAccount(actor with{StoreId=9007199254740993L}));
            var predicate=(string)scoped.GetType().GetProperty("Scope",instance)!.GetValue(scoped)!;
            Assert.Contains("amount",predicate);
            Assert.Contains("@project_scope_number",predicate);
            Assert.Equal(accountScope,predicate.Contains("store_id",StringComparison.Ordinal));
            if(linkedLabel||pageId=="202")
            {
                var values=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    scoped.GetType().GetProperty("Constants",instance)!.GetValue(scoped)).Values;
                if(linkedLabel)Assert.Contains("停用品牌",values);
                if(pageId=="202")Assert.Contains(700m,values);
            }
            Assert.Contains("ImportRelation"+id+"_15Async",service);
            Assert.Contains("var rowsCustomerId=await DerivedOptionsRows"+id+"_15Async",service);
        }
        if(labelType!="string")
            Assert.Matches("""scope\.Filters\.Add\(new\("short_name",\s*FixedReadComparison\.Equal,\s*key\)\)""",service);
        var table=model.Tables.Single(item=>item.Source.Id=="1");
        var page=table.Pages.Single(item=>item.Source.Id=="104");
        var bound=Assert.Single(NonRedundantReadCompilation.ProjectSingleTargets(model,table,page,["customer_name"]),item=>item.ColumnId=="15");
        Assert.Equal("104",bound.SourcePageId);
        Assert.Equal(pageId,bound.PageId);
        Assert.Throws<InvalidOperationException>(()=>NonRedundantReadCompilation.CompilePage(model,table,["customer_name"],[],[],
            [bound with{SourcePageId="101"}],[]));

        Metarill.Data.Queries.NonRedundantReadPlan Plan(string name)=>
            Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(serviceType.GetField(name,statics)!.GetValue(null));
        static object Sql(Metarill.Data.Queries.NonRedundantReadPlan plan)=>plan.GetType().GetProperty("MySql",instance)!.GetValue(plan)!;
        static string Expression(Metarill.Data.Queries.NonRedundantReadPlan plan,string field)
        {
            var sql=Sql(plan);
            return Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                sql.GetType().GetProperty("Expressions",instance)!.GetValue(sql))[field];
        }
    }

    /// <summary>原 List 下拉的真实发布页按当前项目及实际账号过滤，继续提供候选和工作簿入口。</summary>
    [Theory]
    [InlineData(0,0,"0",false,false)]
    [InlineData(0,1,"1",true,false)]
    [InlineData(1,0,"0",false,true)]
    [InlineData(1,1,"1",true,true)]
    [InlineData(0,0,"1",true,true)]
    [InlineData(1,1,"0",false,false)]
    public async Task Global_list_can_use_published_project_dictionary(int sourceStorage,int targetStorage,
        string pageType,bool textProject,bool accountScope)
    {
        const string ns="Example.GlobalListProjectDictionary";
        var catalog=NonRedundantApplicationFixture.Catalog("mt_list_project_dictionary");
        var owner=catalog.ConfigTables.Single(item=>item.Id=="1");
        owner.IsRongyu=sourceStorage;
        var target=catalog.ConfigTables.Single(item=>item.Id=="2");
        target.IsRongyu=targetStorage;
        target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var removed=new HashSet<string>(["16","17","27"],StringComparer.Ordinal);
        catalog.ConfigColumns.RemoveAll(item=>removed.Contains(item.Id));
        catalog.ConfigPages.RemoveAll(item=>item.Id=="102");
        catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigPageId=="102"||removed.Contains(item.ConfigColumnId));
        foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId=="1"))page.OrderBy="id desc";
        var published=catalog.ConfigPages.Single(item=>item.Id=="201");
        published.Extra["type"]=JsonSerializer.SerializeToElement(pageType);
        published.WhereSql="yz_project_id=@current_yz_project_id AND amount>=1";
        published.IsExport=1;
        if(textProject)catalog.ConfigColumns.Single(item=>item.Id=="22").LogicalType="string";
        if(accountScope)
        {
            const string store="store_id=@current_store_id";
            catalog.ConfigColumns.AddRange([
                new(){Id="112",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"},
                new(){Id="28",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"}
            ]);
            foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId=="1"))
                page.WhereSql=(page.WhereSql.Length>0?page.WhereSql+" AND ":"")+store;
            published.WhereSql+=" AND "+store;
        }
        var foreign=catalog.ConfigColumns.Single(item=>item.Id=="15");
        foreign.ControlKind="List";
        foreign.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("201");
        var sourcePage=catalog.ConfigPages.Single(item=>item.Id=="101");
        var detailPage=catalog.ConfigPages.Single(item=>item.Id=="104");
        detailPage.IsExport=1;
        detailPage.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        var proof=sourceStorage==0?GlobalSingleRelationTarget.Require(catalog,owner,foreign,target,sourcePage):
            GlobalSingleRelationTarget.RequireCached(catalog,owner,foreign,target);
        Assert.Equal(published.Id,proof.Page.Id);
        Assert.True(proof.UsesListPageScope);
        Assert.True(proof.ProjectSelectionPage);
        Assert.Equal(accountScope,proof.ScopedAccount);
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var projectMarker=textProject?"@project_scope_text":"@project_scope_number";

        const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
        const long storeId=9007199254740993L;
        var actor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
        var candidate=Metarill.Data.Queries.NonRedundantReads.CompileGlobalCandidate(model.Catalog,"2","201",["id","name"]);
        Assert.Equal(accountScope,candidate.RequiresAccount);
        if(accountScope)Assert.Throws<UnauthorizedAccessException>(()=>candidate.BindAccount(actor));
        var bound=candidate.BindAccount(actor with{StoreId=storeId});
        var actual=bound.GetType().GetProperty("MySql",hidden)!.GetValue(bound)!;
        var scope=Assert.IsType<string>(actual.GetType().GetProperty("Scope",hidden)!.GetValue(actual));
        Assert.Contains("yz_project_id",scope);
        Assert.Contains(projectMarker,scope);
        Assert.Contains("amount",scope);
        Assert.Equal(accountScope,scope.Contains("store_id",StringComparison.Ordinal));
        if(accountScope)
        {
            var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                actual.GetType().GetProperty("Constants",hidden)!.GetValue(actual));
            Assert.Contains(storeId,parameters.Values);
        }

        if(sourceStorage==0)
        {
            var source=Metarill.Data.Queries.MySqlNonRedundantReadCompiler.Compile(model.Catalog,"1",["customer_name"]);
            var from=Assert.IsType<string>(source.GetType().GetProperty("From",hidden)!.GetValue(source));
            Assert.Contains(projectMarker,from);
            Assert.Contains("amount",from);
            Assert.Equal(accountScope,from.Contains("store_id",StringComparison.Ordinal));
        }
        else
        {
            var cache=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("customer_name",cache.MixedSourceColumns[owner.TableName]);
            Assert.Contains(target.TableName,cache.MixedTargets);
            var plans=cache.GetType().GetProperty("Plans",hidden)!.GetValue(cache)!;
            var item=Assert.IsAssignableFrom<System.Collections.IEnumerable>(plans).Cast<object>()
                .Single(entry=>Equals(entry.GetType().GetProperty("Key")!.GetValue(entry),"1"));
            var tablePlan=item.GetType().GetProperty("Value")!.GetValue(item)!;
            var read=tablePlan.GetType().GetProperty("Read")!.GetValue(tablePlan)!;
            var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                read.GetType().GetProperty("Expressions",hidden)!.GetValue(read));
            var name=expressions["customer_name"].Replace("\x60","",StringComparison.Ordinal);
            Assert.Contains(projectMarker,name);
            Assert.Contains("amount",name);
            Assert.Equal(accountScope,name.Contains("b.store_id",StringComparison.Ordinal));
        }

        var root=Path.Combine(Path.GetTempPath(),"metarill-list-project-dictionary",Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtListProjectDictionaryOrderService.g.cs"));
            foreach(var method in new[]{"OptionsPage101_15Async","OptionsSelected101_15Async","ImportRelation103_15Async",
                         "ImportRelation105_15Async","Export101Async","Export104Async"})
                Assert.Contains(method,service);
            var detail=await File.ReadAllTextAsync(Path.Combine(generated,
                "frontend/pages/yzp/mt_list_project_dictionary_order-detail-104.vue"));
            Assert.Contains("<zxz-uni-data-select",detail);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            foreach(var name in new[]{"MtListProjectDictionaryOrderService","MtListProjectDictionaryPartyService"})
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                    assembly.GetType(ns+".Generated.Services."+name,true)!.TypeHandle);
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    /// <summary>原 List 绑定业务字典页时，项目限制可与实际物理父级共同使用。</summary>
    [Theory]
    [InlineData(0,0,false,false)]
    [InlineData(0,1,true,false)]
    [InlineData(1,0,false,true)]
    [InlineData(1,1,true,true)]
    public Task Global_list_can_use_business_dictionary_with_project_and_parent(
        int sourceStorage,int targetStorage,bool globalParent,bool textProject)=>
        VerifyGlobalListBusinessParent(sourceStorage,targetStorage,globalParent,projectScope:true,textProject,literal:true);

    /// <summary>原下拉按实际物理父级限定全局字典，也可叠加发布的联接条件。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(0,true,true)]
    [InlineData(1,false,true)]
    [InlineData(1,true,false)]
    public Task Global_list_joined_condition_keeps_physical_parent(int sourceStorage,bool globalParent,bool projectScope)=>
        VerifyGlobalListBusinessParent(sourceStorage,0,globalParent,projectScope,textProject:projectScope,
            literal:true,accountScope:!projectScope,joinedControl:true);

    /// <summary>字典页面自身的联接条件可与已发布物理父和项目或账号范围共用。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(0,true,true)]
    [InlineData(1,false,true)]
    [InlineData(1,true,false)]
    public Task Global_list_page_join_keeps_physical_parent(int sourceStorage,bool globalParent,bool projectScope)=>
        VerifyGlobalListBusinessParent(sourceStorage,0,globalParent,projectScope,textProject:projectScope,
            literal:true,accountScope:!projectScope,joinedControl:true,conditionOnPage:true);

    /// <summary>原下拉的联接名称必须沿两种真实父范围保留冗余字典页条件。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Global_list_linked_name_keeps_stored_dictionary_scope(bool globalParent)=>
        VerifyGlobalListBusinessParent(0,0,globalParent,projectScope:false,textProject:false,literal:true,linkedDisplay:true);

    /// <summary>校验原下拉、生成的字典读写和名称维护是否共用实际父记录。</summary>
    private static async Task VerifyGlobalListBusinessParent(int sourceStorage,int targetStorage,
        bool globalParent,bool projectScope,bool textProject,bool literal,bool accountScope=false,bool joinedControl=false,
        bool conditionOnPage=false,bool linkedDisplay=false)
    {
        const string ns="Example.GlobalListProjectParent";
        var catalog=NonRedundantApplicationFixture.Catalog("mt_list_project_parent");
        var extraControl=sourceStorage==0&&targetStorage==1&&globalParent;
        var owner=catalog.ConfigTables.Single(item=>item.Id=="1");
        owner.IsRongyu=sourceStorage;
        var target=catalog.ConfigTables.Single(item=>item.Id=="2");
        target.IsRongyu=targetStorage;
        target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var removed=new HashSet<string>(["16","17"],StringComparer.Ordinal);
        if(!projectScope)removed.Add("22");
        if(globalParent)
        {
            catalog.ConfigTables.Single(item=>item.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            removed.Add("32");
            catalog.ConfigPages.Single(item=>item.Id=="301").WhereSql="name <> '停用父记录'";
            var parentKey=catalog.ConfigColumns.Single(item=>item.Id=="19");
            parentKey.ControlKind="";
            parentKey.ControlDetail="";
        }
        catalog.ConfigColumns.RemoveAll(item=>removed.Contains(item.Id));
        catalog.ConfigPages.RemoveAll(item=>item.Id=="102");
        catalog.ConfigPageColumns.RemoveAll(item=>item.ConfigPageId=="102"||removed.Contains(item.ConfigColumnId));
        foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId=="1"))page.OrderBy="id desc";
        var published=catalog.ConfigPages.Single(item=>item.Id=="201");
        published.Extra["type"]=JsonSerializer.SerializeToElement(0);
        if(projectScope)published.WhereSql+=" AND yz_project_id=@current_yz_project_id";
        if(literal)published.WhereSql+=" AND amount>=1";
        if(accountScope)
        {
            const string store="store_id=@current_store_id";
            catalog.ConfigColumns.AddRange([
                new(){Id="112",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"},
                new(){Id="28",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="store_id",LogicalType="int64"}
            ]);
            foreach(var page in catalog.ConfigPages.Where(item=>item.ConfigTableId=="1"))
                page.WhereSql=(page.WhereSql.Length>0?page.WhereSql+" AND ":"")+store;
            published.WhereSql+=" AND "+store;
        }
        published.IsExport=1;
        var storedGlobalStatistics=targetStorage==1&&globalParent;
        if(storedGlobalStatistics)
        {
            published.Extra["isSum"]=JsonSerializer.SerializeToElement(1);
            var amount=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&column.ColumnName=="amount");
            var field=catalog.ConfigPageColumns.SingleOrDefault(column=>column.ConfigPageId==published.Id&&column.ConfigColumnId==amount.Id);
            if(field is null)
            {
                field=new(){Id=published.Id+amount.Id,YzProjectId=catalog.YzProjectId,
                    ConfigPageId=published.Id,ConfigColumnId=amount.Id};
                catalog.ConfigPageColumns.Add(field);
            }
            field.IsShow=1;
            field.Extra["isInGrid"]=JsonSerializer.SerializeToElement(1);
            field.Extra["sumKind"]=JsonSerializer.SerializeToElement(1);
        }
        if(textProject)catalog.ConfigColumns.Single(item=>item.Id=="22").LogicalType="string";
        var foreign=catalog.ConfigColumns.Single(item=>item.Id=="15");
        foreign.ControlKind="List";
        if(extraControl)
            foreign.ControlDetail="""{"pageId":"201","tableId":"2","nameField":"name","whereSql":"amount<=500"}""";
        if(joinedControl||linkedDisplay)
        {
            var project=catalog.YzProjectId;
            catalog.ConfigTables.Add(new(){Id="5",YzProjectId=project,TableName="mt_list_project_parent_area",
                IsRongyu=1,Extra={["scopeKind"]=JsonSerializer.SerializeToElement("global")}});
            catalog.ConfigColumns.AddRange([
                new(){Id="51",ConfigTableId="5",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id="52",ConfigTableId="5",YzProjectId=project,ColumnName="name",LogicalType="string"},
                new(){Id="53",ConfigTableId="5",YzProjectId=project,ColumnName="active",LogicalType="int32"},
                new(){Id="290",ConfigTableId="2",YzProjectId=project,ColumnName="area_id",LogicalType="int64",
                    ControlKind="List",LinkConfigTableId="5",ControlDetail="""{"pageId":"501","tableId":"5","nameField":"name"}"""},
                new(){Id="291",ConfigTableId="2",YzProjectId=project,ColumnName="area_name",LogicalType="string",
                    Extra={["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                        ["columnFullName"]=JsonSerializer.SerializeToElement("area.name")}}
            ]);
            catalog.ConfigPages.Add(new(){Id="501",ConfigTableId="5",YzProjectId=project,YzAdminTypeId="5",
                WhereSql="active=1",Extra={["type"]=JsonSerializer.SerializeToElement(1)}});
            catalog.ConfigPageColumns.AddRange([
                new(){Id="50152",ConfigPageId="501",ConfigColumnId="52",YzProjectId=project,IsShow=1},
                new(){Id="201290",ConfigPageId="201",ConfigColumnId="290",YzProjectId=project,IsShow=1}
            ]);
            catalog.ConfigMenus.Add(new(){Id="8501",ConfigPageId="501",YzProjectId=project,YzAdminTypeId="5",
                Kind="GENERATED_PAGE",Name="地区"});
            const string condition="area_name <> '隐藏地区'";
            foreign.ControlDetail=JsonSerializer.Serialize(new{pageId="201",tableId="2",
                nameField=linkedDisplay?"area_name":"name",whereSql=conditionOnPage||linkedDisplay?"":condition});
            if(conditionOnPage)published.WhereSql+=" AND "+condition;
            if(linkedDisplay)
            {
                catalog.ConfigPageColumns.Add(new(){Id="201291",ConfigPageId="201",ConfigColumnId="291",YzProjectId=project,IsShow=1});
                var display=catalog.ConfigColumns.Single(item=>item.Id=="111");
                display.ColumnName="customer_area_name";
                display.Extra["columnFullName"]=JsonSerializer.SerializeToElement("customer.area_name");
            }
        }
        foreign.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("201");
        var sourcePage=catalog.ConfigPages.Single(item=>item.Id=="101");
        var proof=sourceStorage==0?GlobalSingleRelationTarget.Require(catalog,owner,foreign,target,sourcePage):
            GlobalSingleRelationTarget.RequireCached(catalog,owner,foreign,target);
        Assert.Equal(published.Id,proof.Page.Id);
        Assert.Equal("group_id",proof.PhysicalParent?.Target.ColumnName);
        Assert.Equal("19",proof.SourceParent?.Column.Id);
        // 独立表单的目标父来自本行字段。列表没有该上下文，筛选使用真实同父列表。
        foreach(var field in catalog.ConfigPageColumns.Where(item=>item.ConfigPageId is "104" or "105"&&item.ConfigColumnId==foreign.Id))
            field.Extra.Remove("isSearch");
        var detailPage=catalog.ConfigPages.Single(item=>item.Id=="104");
        detailPage.IsExport=1;
        detailPage.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");

        Assert.True(proof.UsesListPageScope);
        Assert.Equal(projectScope,proof.ProjectSelectionPage);
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var projectMarker=textProject?"@project_scope_text":"@project_scope_number";
        const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
        var candidate=Metarill.Data.Queries.NonRedundantReads.CompileGlobalCandidate(model.Catalog,"2","201",["id","name"]);
        Assert.Equal(accountScope,candidate.RequiresAccount);
        const long storeId=9007199254740993L;
        var actor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
        if(accountScope)Assert.Throws<UnauthorizedAccessException>(()=>candidate.BindAccount(actor));
        var bound=candidate.BindAccount(actor with{StoreId=storeId});
        var read=bound.GetType().GetProperty("MySql",hidden)!.GetValue(bound)!;
        var scope=Assert.IsType<string>(read.GetType().GetProperty("Scope",hidden)!.GetValue(read));
        if(accountScope)
        {
            Assert.Contains("store_id",scope);
            var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                read.GetType().GetProperty("Constants",hidden)!.GetValue(read));
            Assert.Contains(storeId,constants.Values);
        }
        // 全局字典可以不含项目列，普通父表仍须独立按项目查找其实际父记录。
        Assert.Equal(projectScope,scope.Contains("b.`yz_project_id`",StringComparison.Ordinal));
        if(projectScope)Assert.Contains(projectMarker,scope);
        if(!globalParent)Assert.Contains("@project_scope_number",scope);
        Assert.Contains("group_id",scope);
        Assert.Equal(literal,scope.Contains("amount",StringComparison.Ordinal));
        Assert.Equal("group_id",read.GetType().GetProperty("RequiredMultiParent",hidden)!.GetValue(read));
        if(sourceStorage==0)
        {
            var source=Metarill.Data.Queries.MySqlNonRedundantReadCompiler.Compile(model.Catalog,"1",
                [linkedDisplay?"customer_area_name":"customer_name"]);
            var from=Assert.IsType<string>(source.GetType().GetProperty("From",hidden)!.GetValue(source));
            if(projectScope)Assert.Contains(projectMarker,from);
            Assert.Contains("group_id",from);
            if(literal)Assert.Contains("amount",from);
            if(accountScope)Assert.Contains("store_id",from);
            if(conditionOnPage)Assert.Contains("mt_list_project_parent_area",from);
        }
        else
        {
            var cache=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("customer_name",cache.MixedSourceColumns[owner.TableName]);
            Assert.Contains(target.TableName,cache.MixedTargets);
            Assert.Contains("mt_list_project_parent_group",cache.MixedTargets);
            var plans=cache.GetType().GetProperty("Plans",hidden)!.GetValue(cache)!;
            var item=Assert.IsAssignableFrom<System.Collections.IEnumerable>(plans).Cast<object>()
                .Single(entry=>Equals(entry.GetType().GetProperty("Key")!.GetValue(entry),"1"));
            var tablePlan=item.GetType().GetProperty("Value")!.GetValue(item)!;
            var cacheRead=tablePlan.GetType().GetProperty("Read")!.GetValue(tablePlan)!;
            var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                cacheRead.GetType().GetProperty("Expressions",hidden)!.GetValue(cacheRead));
            var name=expressions["customer_name"].Replace("\x60","",StringComparison.Ordinal);
            if(projectScope)Assert.Contains(projectMarker,name);
            Assert.Contains("b.group_id",name);
            if(literal)Assert.Contains("amount",name);
            if(accountScope)Assert.Contains("b.store_id",name);
            if(conditionOnPage)
            {
                Assert.Contains("mt_list_project_parent_area",cache.MixedTargets);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    cacheRead.GetType().GetProperty("Constants",hidden)!.GetValue(cacheRead));
                Assert.Contains(constants,pair=>Equals(pair.Value,"隐藏地区")&&name.Contains(pair.Key,StringComparison.Ordinal));
            }
        }

        var root=Path.Combine(Path.GetTempPath(),"metarill-list-project-parent",Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtListProjectParentOrderService.g.cs"));
            foreach(var method in new[]{"OptionsPage101_15Async","OptionsSelected101_15Async",
                "ImportRelation103_15Async","ImportRelation105_15Async","Export101Async","Export104Async"})
                Assert.Contains(method,service);
            if(globalParent)Assert.Contains("OptionsGlobalParent104_15.BindAccount(actor)",service);
            var dictionary=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtListProjectParentPartyService.g.cs"));
            if(targetStorage==0)
            {
                // 字典页面直接访问可走普通业务读取；专用候选计划只为发布资格已证明的页面生成。
                var dictionaryModel=model.Tables.Single(item=>item.Source.Id==target.Id);
                var dictionaryPage=dictionaryModel.Pages.Single(item=>item.Source.Id==published.Id);
                Assert.Contains(NonRedundantReadCompilation.GlobalSingleParentPage(dictionaryModel,dictionaryPage)
                    ?"CompileGlobalSingleParentPage":"ReadPlan201",dictionary);
            }
            if(globalParent)Assert.Contains("ValidateParents201Async",dictionary);
            if(storedGlobalStatistics)
            {
                var start=dictionary.IndexOf(" Statistics201Async(",StringComparison.Ordinal);
                Assert.True(start>=0,"未生成列表汇总。");
                var end=dictionary.IndexOf("\n    ///",start,StringComparison.Ordinal);
                var statistics=end<0?dictionary[start..]:dictionary[start..end];
                Assert.Contains("InReadSnapshotAsync",statistics);
                var parentCheck=statistics.IndexOf("ValidateParents201Async(request.ParentId",StringComparison.Ordinal);
                Assert.True(parentCheck>=0&&parentCheck<statistics.IndexOf(".SumAsync",StringComparison.Ordinal));
                var controller=await File.ReadAllTextAsync(Path.Combine(generated,
                    "Controllers/MtListProjectParentPartyPage201Controller.g.cs"));
                Assert.Contains("service.InPageReadSnapshot201Async(actor",controller);
                Assert.DoesNotContain("DatabaseSession readSession",controller);
            }
            if(conditionOnPage)Assert.Contains("CrossConditionPlan201",dictionary);
            var detail=await File.ReadAllTextAsync(Path.Combine(generated,
                "frontend/pages/yzp/mt_list_project_parent_order-detail-104.vue"));
            Assert.Contains("<zxz-uni-data-select",detail);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            foreach(var name in new[]{"MtListProjectParentOrderService","MtListProjectParentPartyService"})
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                    assembly.GetType(ns+".Generated.Services."+name,true)!.TypeHandle);
            if(linkedDisplay)
                AssertLinkedListPlans(assembly.GetType(ns+".Generated.Services.MtListProjectParentOrderService",true)!,service);
            if(extraControl)
            {
                // 目标父只绑定一次，控件的附加条件仍限制原名称回显。
                var type=assembly.GetType(ns+".Generated.Services.MtListProjectParentOrderService",true)!;
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    type.GetField("ReadPlan101",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null));
                Assert.Equal(accountScope,plan.RequiresAccount);
                if(accountScope)Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor));
                plan=plan.BindAccount(actor with{StoreId=storeId});
                var mysql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                    mysql.GetType().GetProperty("Expressions",hidden)!.GetValue(mysql));
                Assert.Contains("amount",expressions["customer_name"]);
                var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    mysql.GetType().GetProperty("Constants",hidden)!.GetValue(mysql));
                Assert.Contains(500m,parameters.Values);
                if(accountScope)Assert.Contains(storeId,parameters.Values);
            }
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    /// <summary>生成服务的候选、回读和 Excel 都应以实际下游页约束名称。</summary>
    private static void AssertLinkedListPlans(Type serviceType,string service)
    {
        const BindingFlags instance=BindingFlags.NonPublic|BindingFlags.Instance;
        const BindingFlags statics=BindingFlags.NonPublic|BindingFlags.Static;
        foreach(var field in new[]{"ReadPlan101","ReadPlan104","DerivedOptionsPlan101_15","DerivedOptionsPlan103_15",
            "DerivedOptionsPlan104_15","DerivedOptionsPlan105_15"})
        {
            var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(serviceType.GetField(field,statics)!.GetValue(null));
            var sql=read.GetType().GetProperty("MySql",instance)!.GetValue(read)!;
            var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                sql.GetType().GetProperty("Expressions",instance)!.GetValue(sql));
            var label=expressions[field.StartsWith("Read",StringComparison.Ordinal)?"customer_area_name":"area_name"];
            Assert.Contains("active",label);
            Assert.Contains("`name`",label);
        }
        Assert.Contains("""scope.Filters.Add(new("area_name",FixedReadComparison.Equal,cell.ToString().Trim()))""",service);
    }

    /// <summary>原 List 绑定全局业务字典页时，只按实际物理父级和常量限定候选。</summary>
    [Theory]
    [InlineData(0,0,false,false)]
    [InlineData(0,1,true,false)]
    [InlineData(1,0,false,true)]
    [InlineData(1,1,true,true)]
    public Task Global_list_can_use_global_business_dictionary_with_fixed_parent(
        int sourceStorage,int targetStorage,bool globalParent,bool literal)=>
        VerifyGlobalListBusinessParent(sourceStorage,targetStorage,globalParent,projectScope:false,textProject:false,literal);

    /// <summary>全局业务字典同时绑定独立物理父级、认证账号和固定字段。</summary>
    [Theory]
    [InlineData(0,0,false)]
    [InlineData(0,1,true)]
    [InlineData(1,0,true)]
    [InlineData(1,1,false)]
    public Task Global_list_business_dictionary_combines_fixed_parent_and_account(
        int sourceStorage,int targetStorage,bool globalParent)=>
        VerifyGlobalListBusinessParent(sourceStorage,targetStorage,globalParent,projectScope:false,textProject:false,literal:true,accountScope:true);

    /// <summary>普通冗余来源的固定字典同时验证整数和字符串项目列、名称及主键显示。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task Project_cache_selects_from_managed_fixed_global_dictionary(bool idLabel,bool textProject)=>
        VerifyStoredGlobalSelectionScopes(1,idLabel,textProject,unfiltered:false,projectSource:true);
    /// <summary>无条件字典只在实际发布的详情单选入口被引用时作为全局候选读取。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(0,true,true)]
    [InlineData(1,false,true)]
    [InlineData(1,true,false)]
    public Task Stored_global_single_with_unfiltered_page_keeps_candidate_and_business_scopes(int storage,bool idLabel,bool textProject)=>
        VerifyStoredGlobalSelectionScopes(storage,idLabel,textProject,unfiltered:true);

    /// <summary>共用生成、工作簿入口和业务项目隔离检查。</summary>
    private static async Task VerifyStoredGlobalSelectionScopes(int storage,bool idLabel,bool textProject,bool unfiltered,bool projectSource=false)
    {
        const string ns="Example.GlobalFixedDictionary", prefix="mt_fixed_dictionary";
        const string fixedRange="amount >= 1 AND name <> '停用客户'";
        var catalog=NonRedundantApplicationFixture.Catalog(prefix);
        var owner=catalog.ConfigTables.Single(table=>table.Id=="1");
        owner.IsRongyu=storage;
        var dictionary=catalog.ConfigTables.Single(table=>table.Id=="2");
        dictionary.IsRongyu=1;
        dictionary.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var removed=new HashSet<string>(["16","17","27"],StringComparer.Ordinal);
        if(idLabel)removed.Add("111");
        if(storage==1&&!unfiltered&&!projectSource)
        {
            owner.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            removed.Add("19");
        }
        catalog.ConfigColumns.RemoveAll(column=>removed.Contains(column.Id));
        catalog.ConfigPages.RemoveAll(page=>page.Id=="102");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="102"||removed.Contains(field.ConfigColumnId));
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="1"))
        {
            page.OrderBy="id desc";
            if(storage==1&&!unfiltered&&!projectSource)page.WhereSql="yz_project_id=@current_yz_project_id";
        }
        if(idLabel)catalog.ConfigColumns.Single(column=>column.Id=="15").ControlDetail=
            """{"pageId":"201","nameField":"id"}""";
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="201");
        targetPage.WhereSql=unfiltered?"":fixedRange;
        targetPage.IsExport=1;
        var sourceDetail=catalog.ConfigPages.Single(page=>page.Id=="104");
        sourceDetail.IsExport=1;
        sourceDetail.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        AddManagedPartyDictionary(catalog,prefix,textProject);
        // 同表显式项目页和无条件页用于核对各自的候选范围。
        foreach(var (id,type,where) in new[]
        {
            ("203",1,fixedRange+" AND yz_project_id=@current_yz_project_id"),
            ("204",1,"")
        })
        {
            catalog.ConfigPages.Add(new()
            {
                Id=id,ConfigTableId="2",YzAdminTypeId="5",YzProjectId=catalog.YzProjectId,WhereSql=where,
                Extra=new(){{"type",JsonSerializer.SerializeToElement(type)}}
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id=id+"24",ConfigPageId=id,ConfigColumnId="24",YzProjectId=catalog.YzProjectId,IsShow=1
            });
        }
        var model=GenerationModel.Create(catalog,ns);
        var target=model.Tables.Single(table=>table.Source.Id=="2");
        Assert.NotNull(FixedPageQueryCompilation.ManagedGlobalProject(target));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if((unfiltered||projectSource)&&storage==1&&!idLabel)
        {
            var cache=Assert.Single(RelationPropagationCompilation.DerivedBindings(model),
                binding=>binding.Source.Source.Id=="1"&&binding.Cache.Source.ColumnName=="customer_name");
            Assert.Equal("201",cache.ScopedSinglePageId);
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-fixed-global-dictionary");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var targetService=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtFixedDictionaryPartyService.g.cs"));
            var ownerService=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtFixedDictionaryOrderService.g.cs"));
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            using var session=new DatabaseSession(new()
            {
                Provider="mysql",ExpectedDatabase="offline",
                ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"
            });
            var sql=CreateDictionarySql(assembly,ns,"MtFixedDictionaryParty",session);
            var actor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
            var request=new PageRequest();
            var candidate=sql("Query201",[request,actor]);
            Assert.DoesNotContain("yz_project_id",candidate);
            Assert.Contains("delete_no",candidate);
            Assert.Equal(!unfiltered,candidate.Contains("amount",StringComparison.Ordinal));
            Assert.Equal(!unfiltered,candidate.Contains("name",StringComparison.Ordinal));
            Assert.Contains("yz_project_id",sql("Scope201",[actor,null]));
            Assert.Contains("yz_project_id",sql("Query201",[request,actor,false]));
            foreach(var suffix in new[]{"202","203","204"})
                Assert.Contains("yz_project_id",sql("Query"+suffix,[request,actor]));
            Assert.Contains("Query201(request, actor, candidateRows: false)",targetService);
            Assert.Contains("Scope202(actor, parentId)",targetService);
            Assert.Contains("Query201(request, actor).CountAsync",targetService);

            var definition=new SelectionControlDefinition("201",idLabel?"id":"name","选择",targetPage.WhereSql,"");
            var plan=FixedPageQueryCompilation.For(target,target.Pages.Single(page=>page.Source.Id=="201"));
            Assert.True(FixedPageQueryCompilation.TryProveSelection(model.Catalog,plan,definition,out _));
            var projectOnly=definition with{WhereSql="yz_project_id=@current_yz_project_id"};
            Assert.False(FixedPageQueryCompilation.TryProveSelection(model.Catalog,plan,projectOnly,out _));
            var explicitPage=FixedPageQueryCompilation.For(target,target.Pages.Single(page=>page.Source.Id=="203"));
            Assert.True(FixedPageQueryCompilation.TryProveSelection(model.Catalog,explicitPage,projectOnly with{PageId="203"},out _));

            Assert.Contains("ImportRelation103_15Async",ownerService);
            Assert.Contains("ImportRelation105_15Async",ownerService);
            Assert.Contains("Export101Async",ownerService);
            Assert.Contains("Export104Async",ownerService);
            var ownerType=assembly.GetType(ns+".Generated.Services.MtFixedDictionaryOrderService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(ownerType.TypeHandle);
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
            if(unfiltered&&storage==0&&!idLabel)VerifyUnfilteredCandidatePublication(catalog,ns);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }

    /// <summary>验证同一候选页的真实引用、项目条件优先及功能表的固定引用。</summary>
    private static void VerifyUnfilteredCandidatePublication(MetadataCatalog catalog,string ns)
    {
        var setting=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId=="101"&&item.ConfigColumnId=="15");
        setting.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"whereSql":"yz_project_id=@current_yz_project_id"}""");
        Assert.False(Published());
        setting.Extra.Remove("controlDetail");
        foreach(var field in catalog.ConfigPageColumns.Where(item=>item.ConfigColumnId=="15"))field.IsEdit=0;
        Assert.False(Published());

        catalog.ConfigTables.Add(new()
        {
            Id="5",TableName="mt_fixed_dictionary_form",YzProjectId=catalog.YzProjectId,IsFunctionTable=1
        });
        catalog.ConfigPages.Add(new(){Id="501",ConfigTableId="5",YzAdminTypeId="5",YzProjectId=catalog.YzProjectId});
        var selector=new ColumnMetadata
        {
            Id="51",ConfigTableId="5",YzProjectId=catalog.YzProjectId,ColumnName="review_id",LogicalType="int64",
            IsVirtualColumn=1,ControlKind="SelectPage",ControlDetail="""{"pageId":"201","nameField":"id"}"""
        };
        catalog.ConfigColumns.Add(selector);
        catalog.ConfigPageColumns.Add(new()
        {
            Id="50151",ConfigPageId="501",ConfigColumnId="51",YzProjectId=catalog.YzProjectId,IsEdit=1
        });
        Assert.True(Published());
        selector.LinkConfigTableId="3";
        Assert.False(Published());

        bool Published()=>GenerationModel.Create(catalog,ns).Tables.Single(item=>item.Source.Id=="2")
            .Pages.Single(item=>item.Source.Id=="201").PublishedUnfilteredSelectionCandidate;
    }

    /// <summary>增加一层已发布字典，让原字典同时承担有真实项目归属的业务读取和写入。</summary>
    private static void AddManagedPartyDictionary(MetadataCatalog catalog,string prefix,bool textProject)
    {
        if(textProject)catalog.ConfigColumns.Single(column=>column.Id=="22").LogicalType="string";
        catalog.ConfigTables.Add(new()
        {
            Id="4",TableName=prefix+"_category",YzProjectId=catalog.YzProjectId,IsRongyu=1,
            Extra=new(){{"scopeKind",JsonSerializer.SerializeToElement("global")}}
        });
        catalog.ConfigColumns.AddRange([
            new(){Id="41",ConfigTableId="4",YzProjectId=catalog.YzProjectId,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="42",ConfigTableId="4",YzProjectId=catalog.YzProjectId,ColumnName="status",LogicalType="int32"},
            new(){Id="28",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="category_id",LogicalType="int64",
                LinkConfigTableId="4",ControlKind="SelectPage",ControlDetail="""{"pageId":"401","nameField":"id"}"""}
        ]);
        catalog.ConfigPages.Add(new()
        {
            Id="401",ConfigTableId="4",YzAdminTypeId="5",YzProjectId=catalog.YzProjectId,WhereSql="status=1",
            Extra=new(){{"type",JsonSerializer.SerializeToElement(1)}}
        });
        catalog.ConfigPageColumns.Add(new()
        {
            Id="40141",ConfigPageId="401",ConfigColumnId="41",YzProjectId=catalog.YzProjectId,IsShow=1
        });
        catalog.ConfigPages.Add(new()
        {
            Id="202",ConfigTableId="2",YzAdminTypeId="5",YzProjectId=catalog.YzProjectId,IsSave=1,IsExport=1
        });
        catalog.ConfigPageColumns.Add(new()
        {
            Id="20224",ConfigPageId="202",ConfigColumnId="24",YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1
        });
    }

    /// <summary>调用已生成的查询方法，并使用 FreeSql 构造 SQL，无需数据库连接。</summary>
    internal static Func<string,object?[],string> CreateDictionarySql(Assembly assembly,string ns,string entityName,DatabaseSession session,
        IRuntimeAuthorization? authorization=null)
    {
        var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers."+entityName+"Mapper",true)!,session);
        var type=assembly.GetType(ns+".Generated.Services."+entityName+"Service",true)!;
        var constructor=type.GetConstructors().Single();
        var arguments=WithDefaults(constructor,[session,mapper,new SnowflakeIdGenerator(),Array.Empty<IRecordMutationObserver>()]);
        if(authorization is not null)
            arguments[constructor.GetParameters().Single(parameter=>parameter.ParameterType==typeof(IRuntimeAuthorization)).Position]=authorization;
        var service=constructor.Invoke(arguments);
        return (name,values)=>
        {
            var method=type.GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!;
            var query=method.Invoke(service,WithDefaults(method,values));
            var toSql=typeof(NonRedundantGeneratedReadTests).GetMethod(nameof(SelectionSql),BindingFlags.Static|BindingFlags.NonPublic)!
                .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]);
            return Assert.IsType<string>(toSql.Invoke(null,[query]));
        };

        static object?[] WithDefaults(MethodBase method,object?[] values)=>
            values.Concat(method.GetParameters().Skip(values.Length).Select(parameter=>parameter.DefaultValue)).ToArray();
    }

    /// <summary>不配置账号条件时，原单选仍统一按已发布的物理父范围处理所有入口。</summary>
    [Theory]
    [InlineData(0,false,false,false)]
    [InlineData(0,true,false,true)]
    [InlineData(1,false,false,true)]
    [InlineData(1,true,false,false)]
    [InlineData(1,true,true,false)]
    [InlineData(1,true,true,true)]
    [InlineData(0,false,false,true,true)]
    [InlineData(0,true,false,true,true)]
    [InlineData(1,false,false,true,true)]
    [InlineData(1,true,true,true,true)]
    [InlineData(0,false,false,false,false,true)]
    [InlineData(0,true,false,true,false,true)]
    [InlineData(1,false,false,true,false,true)]
    [InlineData(1,true,false,false,false,true)]
    [InlineData(1,true,true,false,false,true)]
    [InlineData(1,true,true,true,true,true)]
    [InlineData(0,false,false,false,false,true,true)]
    [InlineData(1,true,true,true,true,true,true)]
    [InlineData(0,false,false,false,false,true,false,true)]
    [InlineData(0,true,false,true,false,true,true,true,true)]
    [InlineData(1,false,true,false,true,true,true,true,true)]
    [InlineData(1,true,true,true,true,true,false,true)]
    public Task Global_single_with_only_physical_parent_keeps_selection_workbook_and_cache(
        int storage,bool globalParent,bool globalSource,bool idLabel,bool excelOverride=false,bool storedTarget=false,bool textParent=false,
        bool managedTarget=false,bool textProject=false)=>
        CheckGlobalSingleWithPhysicalParent(storage,globalParent,globalSource,idLabel,excelOverride,storedTarget,textParent,managedTarget,textProject);

    /// <summary>已发布的原单选同时绑定当前项目和真实物理父键。</summary>
    [Theory]
    [InlineData(0,false,false,false,false,false)]
    [InlineData(0,true,true,true,false,true)]
    [InlineData(1,false,true,false,false,true)]
    [InlineData(1,true,false,false,false,false)]
    [InlineData(0,false,true,true,true,true)]
    [InlineData(1,true,true,false,true,true)]
    public Task Global_single_with_project_and_physical_parent_keeps_selection_workbook_and_cache(
        int storage,bool globalParent,bool globalSource,bool idLabel,bool storedTarget,bool textProject)=>
        CheckGlobalSingleWithPhysicalParent(storage,globalParent,globalSource,idLabel,excelOverride:false,storedTarget,
            textParent:textProject,managedTarget:false,textProject,projectScope:true);

    /// <summary>普通和显式全局来源使用同一目标页简称，实际父范围及表级副本不因简称而变化。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task Global_cached_single_can_use_published_text_label(bool globalSource,bool storedTarget)=>
        CheckGlobalSingleWithPhysicalParent(1,globalParent:true,globalSource,idLabel:false,excelOverride:false,storedTarget,
            textParent:false,managedTarget:false,textProject:false,alternateLabel:true);

    /// <summary>全局有范围副本的页级标量仅用于回执及工作簿，维护仍取表级文本。</summary>
    [Theory]
    [InlineData(false,true,false,"datetime")]
    [InlineData(true,false,true,"time")]
    [InlineData(false,false,false,"double")]
    [InlineData(true,false,true,"date")]
    public Task Global_cached_single_uses_scalar_and_preserves_cache(bool globalSource,bool storedTarget,bool linkedLabel,string labelType)=>
        CheckGlobalSingleWithPhysicalParent(1,globalParent:true,globalSource,idLabel:false,excelOverride:false,storedTarget,
            textParent:false,managedTarget:false,textProject:false,alternateLabel:true,linkedLabel:linkedLabel,
            storedTerminal:globalSource,terminalTableDeclared:globalSource,alternateType:labelType);

    /// <summary>非冗余来源的列表、详情与筛选实时读取同一字典页的简称，保留原名称键及物理父范围。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task Global_realtime_single_can_use_published_text_label(bool globalSource,bool storedTarget)=>
        CheckGlobalSingleWithPhysicalParent(0,globalParent:true,globalSource,idLabel:false,excelOverride:false,storedTarget,
            textParent:false,managedTarget:false,textProject:false,alternateLabel:true);

    /// <summary>读取派生简称时，保留下游字典的已发布条件，其他业务页照常返回全称。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task Global_realtime_single_can_use_linked_text_label(bool globalSource,bool storedTerminal)=>
        CheckGlobalSingleWithPhysicalParent(0,globalParent:true,globalSource,idLabel:false,excelOverride:false,storedTarget:false,
            textParent:false,managedTarget:false,textProject:false,alternateLabel:true,linkedLabel:true,storedTerminal:storedTerminal);

    /// <summary>普通和全局来源均按全局字典实际页投影标量名称。</summary>
    [Theory]
    [InlineData(false,true,false,"int32")]
    [InlineData(true,false,false,"int64")]
    [InlineData(false,false,true,"decimal")]
    [InlineData(true,false,true,"datetime")]
    [InlineData(false,true,false,"bool")]
    [InlineData(true,false,true,"date")]
    [InlineData(false,false,false,"double")]
    [InlineData(true,true,false,"time")]
    public Task Global_realtime_single_can_use_scoped_scalar_label(bool globalSource,bool storedTarget,bool linkedLabel,string labelType)=>
        CheckGlobalSingleWithPhysicalParent(0,globalParent:true,globalSource,idLabel:false,excelOverride:false,storedTarget,
            textParent:false,managedTarget:false,textProject:false,alternateLabel:true,linkedLabel:linkedLabel,
            storedTerminal:globalSource,terminalTableDeclared:globalSource,alternateType:labelType);

    /// <summary>内层全局下拉同时声明实体与页时，简称仍受该冗余字典页限制。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false,true)]
    public Task Global_realtime_single_linked_label_keeps_explicit_stored_dictionary_page(bool globalSource,bool excelOverride=false)=>
        CheckGlobalSingleWithPhysicalParent(0,globalParent:true,globalSource,idLabel:false,excelOverride,storedTarget:false,
            textParent:false,managedTarget:false,textProject:false,alternateLabel:true,linkedLabel:true,storedTerminal:true,
            terminalTableDeclared:true);

    /// <summary>表级默认联接名称和页级简称同样保留已发布的冗余末端条件。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,true)]
    public Task Global_realtime_single_default_linked_name_keeps_stored_dictionary_page(bool globalSource,bool automaticName)=>
        CheckGlobalSingleWithPhysicalParent(0,globalParent:true,globalSource,idLabel:false,excelOverride:false,storedTarget:false,
            textParent:false,managedTarget:false,textProject:false,linkedLabel:true,storedTerminal:true,terminalTableDeclared:true,
            defaultLinkedName:true,automaticName:automaticName);

    /// <summary>全局目标维持已发布的父级、显示列和原工作簿范围，空白配置沿用表字段。</summary>
    [Theory]
    [InlineData("\u001c\u3000")]
    [InlineData("""{"pageId":"\u001c","nameField":"\u001c","whereSql":"\u001c"}""")]
    public Task Global_selection_keeps_original_scope_when_page_detail_is_blank(string overlay) =>
        CheckGlobalSingleWithPhysicalParent(0,globalParent:true,globalSource:false,idLabel:false,excelOverride:false,
            storedTarget:false,textParent:false,managedTarget:false,textProject:false,inheritedOverlay:overlay);

    private static async Task CheckGlobalSingleWithPhysicalParent(
        int storage,bool globalParent,bool globalSource,bool idLabel,bool excelOverride,bool storedTarget,bool textParent,
        bool managedTarget,bool textProject,bool projectScope=false,bool alternateLabel=false,bool linkedLabel=false,
        bool storedTerminal=false,bool terminalTableDeclared=false,bool defaultLinkedName=false,bool automaticName=false,
        string? alternateType=null,string? inheritedOverlay=null)
    {
        const string ns="Example.GlobalPhysicalParent";
        var catalog=NonRedundantApplicationFixture.Catalog("mt_parent_only");
        var owner=catalog.ConfigTables.Single(table=>table.Id=="1");
        var target=catalog.ConfigTables.Single(table=>table.Id=="2");
        owner.IsRongyu=storage;
        target.IsRongyu=storedTarget?1:0;
        target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(globalSource)owner.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var removed=new HashSet<string>(["16","17"],StringComparer.Ordinal);
        if(!managedTarget&&!projectScope)removed.Add("22");
        if(idLabel||automaticName)removed.Add("111");
        if(globalParent)
        {
            var parent=catalog.ConfigTables.Single(table=>table.Id=="3");
            parent.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            removed.Add("32");
            catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql="name <> '停用父记录'";
        }
        if(globalParent||projectScope&&globalSource)
        {
            // 源父字段只提供真实物理 ID，避免在单选用例里再引入另一个名称下拉。
            var sourceKey=catalog.ConfigColumns.Single(column=>column.Id=="19");
            sourceKey.ControlKind="";
            sourceKey.ControlDetail="";
        }
        catalog.ConfigColumns.RemoveAll(column=>removed.Contains(column.Id));
        catalog.ConfigPages.RemoveAll(page=>page.Id=="102");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="102"||removed.Contains(field.ConfigColumnId));
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="1"))page.OrderBy="id desc";
        if(idLabel)catalog.ConfigColumns.Single(column=>column.Id=="15").ControlDetail=
            """{"pageId":"201","tableId":"2","nameField":"id"}""";
        if(excelOverride)
            foreach(var field in catalog.ConfigPageColumns.Where(field=>(field.ConfigPageId is "104" or "105")&&field.ConfigColumnId=="15"))
                field.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"whereSql":"amount >= 12.34"}""");
        if(textParent)catalog.ConfigColumns.Single(column=>column.Id=="27").LogicalType="string";
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="201");
        if(storedTarget||projectScope)targetPage.WhereSql+=" AND amount >= 1";
        if(projectScope)
        {
            targetPage.WhereSql+=" AND yz_project_id = @current_yz_project_id";
            if(textProject)catalog.ConfigColumns.Single(column=>column.Id=="22").LogicalType="string";
            var foreign=catalog.ConfigColumns.Single(column=>column.Id=="15");
            var label=idLabel?"id":"name";
            foreign.ControlDetail=JsonSerializer.Serialize(new{pageId="201",tableId="2",nameField=label,whereSql=targetPage.WhereSql});
        }
        targetPage.IsExport=1;
        if(alternateLabel||defaultLinkedName)
        {
            catalog.ConfigColumns.Add(new(){Id="22080",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="short_name",LogicalType=alternateType??"string"});
            if(linkedLabel)AddPublishedShortNameLink(catalog,storedTerminal,terminalTableDeclared,alternateType);
            catalog.ConfigPageColumns.Add(new(){Id="20122080",ConfigPageId="201",ConfigColumnId="22080",
                YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=0});
        }
        if(defaultLinkedName)
        {
            catalog.ConfigColumns.Single(column=>column.Id=="15").ControlDetail=
                """{"pageId":"201","tableId":"2","nameField":"short_name"}""";
            if(!automaticName)
            {
                var declared=catalog.ConfigColumns.Single(column=>column.Id=="111");
                declared.ColumnName="customer_short_name";
                declared.Extra["columnFullName"]=JsonSerializer.SerializeToElement("customer.short_name");
            }
        }
        if(alternateLabel)
        {
            // 非冗余对照页保留默认名称，用于验证两个页面各自生成固定的读取计划。
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId=="15"&&
                (storage==1||field.ConfigPageId is "104" or "105")))
                field.Extra["controlDetail"]=JsonSerializer.SerializeToElement(excelOverride&&field.ConfigPageId is ("104" or "105")
                    ?"""{"nameField":"short_name","whereSql":"amount >= 12.34"}"""
                    :"""{"nameField":"short_name"}""");
            var mapping=catalog.ConfigPageColumns.Single(field=>field.Id=="20122080");
            mapping.IsShow=0;
            var sourceColumn=catalog.ConfigColumns.Single(column=>column.Id=="15");
            var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="104");
            if(storage==1)
                Assert.Throws<InvalidOperationException>(()=>GlobalSingleRelationTarget.RequireCachedForPage(catalog,owner,sourceColumn,target,sourcePage));
            else
                Assert.Throws<InvalidOperationException>(()=>GlobalSingleRelationTarget.RequireRealtimeForPage(catalog,owner,sourceColumn,target,sourcePage));
            mapping.IsShow=1;
        }
        if(managedTarget)AddManagedPartyDictionary(catalog,"mt_parent_only",textProject);
        if(inheritedOverlay is not null)
        {
            var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="104");
            var sourceColumn=catalog.ConfigColumns.Single(column=>column.Id=="15");
            var baseline=GlobalSingleRelationTarget.RequireRealtimeForPage(catalog,owner,sourceColumn,target,sourcePage);
            catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==sourcePage.Id&&field.ConfigColumnId==sourceColumn.Id)
                .Extra["controlDetail"]=JsonSerializer.SerializeToElement(inheritedOverlay);
            var current=GlobalSingleRelationTarget.RequireRealtimeForPage(catalog,owner,sourceColumn,target,sourcePage);
            Assert.Equal(baseline.Page.Id,current.Page.Id);
            Assert.Equal(baseline.Name.Id,current.Name.Id);
            Assert.Equal(baseline.Parent?.Target.Id,current.Parent?.Target.Id);
            Assert.Equal(baseline.SourceParent?.Column.Id,current.SourceParent?.Column.Id);
        }
        var independent=catalog.ConfigPages.Single(page=>page.Id=="104");
        independent.IsExport=1;
        independent.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        if(alternateType is not null)catalog.ConfigPages.Single(page=>page.Id=="105").IsExport=1;
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(table=>table.Source.Id=="1");
        var source=model.Catalog.ConfigColumns.Single(column=>column.Id=="15");
        var binding=GlobalSingleRelationTargetForStorage();
        Assert.Equal("group_id",binding.Parent?.Target.ColumnName);
        Assert.Equal("19",binding.SourceParent?.Column.Id);
        Assert.False(binding.ScopedAccount);
        if(alternateLabel)
        {
            Assert.Equal("name",binding.Name.ColumnName);
            var page=table.Pages.Single(item=>item.Source.Id=="104");
            var dictionary=model.Tables.Single(item=>item.Source.Id==target.Id);
            var foreign=table.Columns.Single(item=>item.Source.Id==source.Id);
            var effective=RelationCompilation.GlobalTargetForPage(model,table,page,foreign,dictionary);
            Assert.Equal(binding.Page.Id,effective.Page.Id);
            Assert.Equal("short_name",effective.Name.ColumnName);
            var selection=NonRedundantSelectionCompilation.Resolve(model,table,page,foreign);
            Assert.Equal("customerName",selection.DisplayOverride!.JsonName);
            var cell=Assert.Single(RelationCompilation.ForPage(model,page,forExcel:true),item=>item.SourceColumn==foreign);
            Assert.Equal("short_name",cell.NameColumn.Source.ColumnName);
        }

        var root=Path.Combine(Path.GetTempPath(),"metarill-parent-only",Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtParentOnlyOrderService.g.cs"));
            var targetService=await File.ReadAllTextAsync(Path.Combine(generated,"Services/MtParentOnlyPartyService.g.cs"));
            if(managedTarget)
            {
                var dictionary=model.Tables.Single(item=>item.Source.Id=="2");
                Assert.NotNull(FixedPageQueryCompilation.ManagedGlobalProject(dictionary));
                var candidatePage=dictionary.Pages.Single(item=>item.Source.Id=="201");
                var plan=FixedPageQueryCompilation.For(dictionary,candidatePage);
                var definition=new SelectionControlDefinition("201",idLabel?"id":"name","选择","group_id=@parentId AND amount>=1","");
                Assert.True(FixedPageQueryCompilation.TryProveSelection(model.Catalog,plan,definition,out _));
                Assert.False(FixedPageQueryCompilation.TryProveSelection(model.Catalog,plan,
                    definition with{WhereSql="yz_project_id=@current_yz_project_id"},out _));
                Assert.Contains("Scope201(RuntimeActor actor, string? parentId, bool candidateRows=false)",targetService);
                Assert.Contains("Query201(PageRequest request, RuntimeActor actor, bool candidateRows=true)",targetService);
                Assert.Contains("if (!candidateRows) query = query.Where(entity => entity.YzProjectId",targetService);
                Assert.Contains("Query201(request, actor, candidateRows: false)",targetService);
                Assert.Contains("Scope201(actor, parentId)",targetService);
                Assert.Contains("Scope202(RuntimeActor actor, string? parentId)",targetService);
                Assert.Contains("var query = Scope202(actor, request.ParentId)",targetService);
                Assert.Contains("Scope202(actor, parentId)",targetService);
            }
            if(storedTarget)
            {
                Assert.Contains("ValidateParents201Async(request.ParentId, actor, cancellationToken, locking:false)",targetService);
                Assert.Contains("ValidateParents201Async(parentId, actor, cancellationToken, locking:false)",targetService);
                Assert.Contains("ValidateParents201Async(request.ParentId, actor, cancellationToken, locking: false)",targetService);
                Assert.Contains("PageCondition201",targetService);
                Assert.Contains("if(targetParentId is not null&&targetParentId!=parentId)",service);
                if(textParent)
                {
                    Assert.Contains("ApplyTextParent(query,session,\"group_id\",parentId!)",targetService);
                    Assert.Contains("ApplyTextParent(query,session,\"group_id\",targetParentId!)",service);
                }
            }
            else Assert.Contains("CompileGlobalSingleParentPage",targetService);
            Assert.Contains("ImportRelation103_15Async",service);
            Assert.Contains("ImportRelation105_15Async",service);
            Assert.Contains("Export101Async",service);
            Assert.Contains("Export104Async",service);
            if(globalParent)Assert.Contains("OptionsGlobalParent104_15.BindAccount(actor)",service);
            var detail=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/mt_parent_only_order-detail-104.vue"));
            Assert.Contains(":parent_id=\"originalSelectionParent15\"", detail);
            Assert.Contains("const parent=String(this.entity.groupId??'');", detail);
            var label=idLabel?"id":alternateLabel||defaultLinkedName?"shortName":"name";
            Assert.Contains($"selected-name-field=\"{label}\"",detail);
            if(alternateLabel)
                Assert.Contains(alternateType switch
                {
                    null or "int64" => "this.entity.customerName=row.shortName;",
                    "int32" => "this.entity.customerName=row.shortName==null?null:String(row.shortName);",
                    _ => """this.entity.customerName=row.$selectionLabels?.["shortName"]??null;"""
                },detail);
            if(alternateType is not (null or "int32" or "int64"))
            {
                var picker=await File.ReadAllTextAsync(Path.Combine(generated,"frontend/pages/yzp/mt_parent_only_party-list-201.vue"));
                Assert.Contains("res.map?.selectionLabels",picker);
                Assert.Contains("Object.defineProperty(row,'$selectionLabels'",picker);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var candidateType=assembly.GetType(ns+".Generated.Services.MtParentOnlyPartyService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(candidateType.TypeHandle);
            if(managedTarget)
            {
                // 用已生成的查询表达式生成 MySQL SQL，区分原弹窗、详情及写入、导出和独立业务页。
                using var session=new DatabaseSession(new()
                {
                    Provider="mysql",ExpectedDatabase="offline",
                    ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"
                });
                var sql=CreateDictionarySql(assembly,ns,"MtParentOnlyParty",session);
                var actor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
                var parentId="9007199254740995";
                var request=new PageRequest{ParentId=parentId};
                var candidateSql=sql("Query201",[request,actor]);
                Assert.DoesNotContain("yz_project_id",candidateSql);
                Assert.Contains("group_id",candidateSql);
                Assert.Contains("amount",candidateSql);
                Assert.Contains("delete_no",candidateSql);
                Assert.Contains("yz_project_id",sql("Scope201",[actor,parentId]));
                Assert.Contains("yz_project_id",sql("Query201",[request,actor,false]));
                Assert.Contains("yz_project_id",sql("Query202",[new PageRequest(),actor]));
            }
            var serviceType=assembly.GetType(ns+".Generated.Services.MtParentOnlyOrderService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic;
            if(defaultLinkedName)AssertDefaultLinkedSelectionPlans(serviceType,service,table,model);
            if(alternateLabel&&storage==0)
            {
                const System.Reflection.BindingFlags instance=hidden|System.Reflection.BindingFlags.Instance;
                const System.Reflection.BindingFlags members=hidden|System.Reflection.BindingFlags.Static;
                var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(serviceType.GetField("ReadPlan104",members)!.GetValue(null));
                var sql=read.GetType().GetProperty("MySql",instance)!.GetValue(read)!;
                var names=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                    sql.GetType().GetProperty("Expressions",instance)!.GetValue(sql));
                Assert.Contains(linkedLabel?(alternateType is null?"`name`":"`reference_code`"):"`short_name`",names["customer_name"]);
                var joins=Assert.IsType<string>(sql.GetType().GetProperty("From",instance)!.GetValue(sql));
                Assert.Contains("`group_id`",joins);
                Assert.Contains("`delete_no`",joins);
                if(storedTarget)Assert.Contains("`amount`",joins);
                var baseline=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    serviceType.GetField("ReadPlan101",members)!.GetValue(null));
                var baselineSql=baseline.GetType().GetProperty("MySql",instance)!.GetValue(baseline)!;
                var baselineNames=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                    baselineSql.GetType().GetProperty("Expressions",instance)!.GetValue(baselineSql));
                Assert.Contains("`name`",baselineNames["customer_name"]);
                Assert.DoesNotContain("`short_name`",baselineNames["customer_name"]);
                if(linkedLabel)
                {
                    Assert.Contains("`mt_parent_only_brand`",joins);
                    Assert.Contains("`brand_id`",joins);
                    var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                        sql.GetType().GetField("constants",instance)!.GetValue(sql));
                    Assert.Contains("停用品牌",constants.Values);
                    Assert.NotEqual(baselineNames["customer_name"],names["customer_name"]);
                    Assert.DoesNotContain("`mt_parent_only_brand`",Assert.IsType<string>(
                        baselineSql.GetType().GetProperty("From",instance)!.GetValue(baselineSql)));
                    foreach(var pageId in new[]{"104","105"})
                    {
                        var excelPlan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                            serviceType.GetField("DerivedOptionsPlan"+pageId+"_15",members)!.GetValue(null));
                        Assert.Equal(alternateType??"string",excelPlan.OutputTypes["short_name"]);
                        var candidateSql=excelPlan.GetType().GetProperty("MySql",instance)!.GetValue(excelPlan)!;
                        var candidateConstants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                            candidateSql.GetType().GetField("constants",instance)!.GetValue(candidateSql));
                        Assert.Contains("停用品牌",candidateConstants.Values);
                    }
                    if(alternateType is null)
                        Assert.Contains(excelOverride
                            ?"""filters.Add(new("short_name",FixedReadComparison.Equal,label))"""
                            :"""scope.Filters.Add(new("short_name",FixedReadComparison.Equal,cell.ToString().Trim()))""",service);
                }
                var alternatePage=table.Pages.Single(page=>page.Source.Id=="104");
                if(alternateType is not null)
                {
                    var filter=Assert.Single(SelectionNameFilterCompilation.ForPage(model,table,alternatePage).Bindings);
                    Assert.Equal("customerName",filter.FilterKey);
                    Assert.Equal(SelectionNameFilterKind.JoinedScalarLike,filter.Kind);
                    AssertGlobalScalarSelectionPlans(serviceType,service,model,alternateType);
                }
                var bound=Assert.Single(NonRedundantReadCompilation.ProjectSingleTargets(model,table,alternatePage,["customer_name"]),
                    item=>item.ColumnId=="15");
                var invalid=bound with{DisplayNameColumnId="24"};
                Assert.Throws<InvalidOperationException>(()=>NonRedundantReadCompilation.CompilePage(model,table,
                    ["id","customer_name"],[],[],[invalid],[]));
                if(linkedLabel)
                {
                    var nested=Assert.Single(bound.NestedTargets);
                    Assert.Equal("201",nested.SourcePageId);
                    var wrongPage=bound with{NestedTargets=[nested with{SourcePageId="301"}]};
                    Assert.Throws<InvalidOperationException>(()=>NonRedundantReadCompilation.CompilePage(model,table,
                        ["id","customer_name"],[],[],[wrongPage],[]));
                }
            }
            var candidate=storedTarget
                ?Metarill.Data.Queries.NonRedundantReads.CompileGlobalCandidate(catalog,"2","201",idLabel?["id"]:["id","name"])
                :Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    candidateType.GetField("CandidateReadPlan201",hidden|System.Reflection.BindingFlags.Static)!.GetValue(null));
            Assert.False(candidate.RequiresAccount);
            var mysql=candidate.GetType().GetProperty("MySql",hidden|System.Reflection.BindingFlags.Instance)!.GetValue(candidate)!;
            Assert.Equal("group_id",mysql.GetType().GetProperty("RequiredMultiParent",hidden|System.Reflection.BindingFlags.Instance)!.GetValue(mysql));
            if(linkedLabel)
            {
                var published=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    mysql.GetType().GetField("constants",hidden|System.Reflection.BindingFlags.Instance)!.GetValue(mysql));
                Assert.Contains("停用品牌",published.Values);
            }
            if(projectScope)
            {
                var scope=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",hidden|System.Reflection.BindingFlags.Instance)!.GetValue(mysql));
                Assert.Contains("yz_project_id",scope);
                Assert.Contains(textProject?"@project_scope_text":"@project_scope_number",scope);
                Assert.Contains("group_id",scope);
                Assert.Contains("amount",scope);
                var dictionary=model.Tables.Single(item=>item.Source.Id=="2");
                var published=dictionary.Pages.Single(item=>item.Source.Id=="201");
                var query=FixedPageQueryCompilation.For(dictionary,published);
                var selector=new SelectionControlDefinition("201",idLabel?"id":"name","选择",targetPage.WhereSql,"");
                Assert.True(FixedPageQueryCompilation.TryProveSelection(model.Catalog,query,selector,out var reason),reason);
                Assert.False(FixedPageQueryCompilation.TryProveSelection(model.Catalog,query,
                    selector with{WhereSql=selector.WhereSql+" AND amount > 9"},out _));
                var withoutProject=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(published.Source))!;
                withoutProject.WhereSql=withoutProject.WhereSql.Replace(" AND yz_project_id = @current_yz_project_id","",StringComparison.Ordinal);
                var otherPage=published with{Source=withoutProject,Scopes=published.Scopes.Where(item=>item.Source!="project").ToArray()};
                var otherDictionary=dictionary with{Pages=[otherPage]};
                Assert.False(FixedPageQueryCompilation.TryProveSelection(model.Catalog,
                    FixedPageQueryCompilation.For(otherDictionary,otherPage),selector,out _));
                if(storedTarget)
                {
                    using var session=new DatabaseSession(new()
                    {
                        Provider="mysql",ExpectedDatabase="offline",
                        ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"
                    });
                    var sql=CreateDictionarySql(assembly,ns,"MtParentOnlyParty",session);
                    var actor=new RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
                    var candidateSql=sql("Query201",[new PageRequest{ParentId="9007199254740995"},actor]);
                    Assert.Contains("yz_project_id",candidateSql);
                    Assert.Contains("group_id",candidateSql);
                    Assert.Contains("amount",candidateSql);
                }
            }
            if(excelOverride&&storedTarget)
            {
                foreach(var pageId in new[]{"104","105"})
                {
                    Assert.Contains("SingleImportCondition"+pageId+"_15.BindVariables",service);
                    Assert.Contains("importCondition.ApplyConstants(query,session,\"single_control_import_"+pageId+"_15\")",service);
                }
            }
            if(excelOverride&&!storedTarget)
            {
                const System.Reflection.BindingFlags instance=hidden|System.Reflection.BindingFlags.Instance;
                const System.Reflection.BindingFlags members=hidden|System.Reflection.BindingFlags.Static;
                var options=serviceType.GetField("DerivedOptionsPlan104_15",members)!.GetValue(null)!;
                // 原交互仍只使用目标页；附加金额字段进入两个 Excel 匹配计划。
                var optionsSql=options.GetType().GetProperty("MySql",instance)!.GetValue(options)!;
                var optionFields=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                    optionsSql.GetType().GetProperty("Expressions",instance)!.GetValue(optionsSql));
                Assert.DoesNotContain("amount",optionFields.Keys);
                foreach(var pageId in new[]{"104","105"})
                {
                    var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                        serviceType.GetField("SingleImportReadPlan"+pageId+"_15",members)!.GetValue(null));
                    Assert.Equal("int64",read.OutputTypes["id"]);
                    var match=Assert.IsType<Metarill.Data.Queries.MySqlNonRedundantReadPlan>(
                        read.GetType().GetProperty("MySql",instance)!.GetValue(read));
                    Assert.Equal(linkedLabel?["id","short_name"]:["id"],match.Outputs);
                    var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                        match.GetType().GetProperty("Expressions",instance)!.GetValue(match));
                    Assert.Contains("amount",expressions.Keys);
                    if(linkedLabel)
                    {
                        var published=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                            match.GetType().GetField("constants",instance)!.GetValue(match));
                        Assert.Contains("停用品牌",published.Values);
                    }
                    Assert.Equal("group_id",match.GetType().GetProperty("RequiredMultiParent",instance)!.GetValue(match));
                    var condition=Assert.IsType<Metarill.Data.Queries.FixedConditionSqlPlan>(
                        serviceType.GetField("SingleImportCondition"+pageId+"_15",members)!.GetValue(null));
                    var clause=condition.GetType().GetMethod("RenderConstants",instance)!.Invoke(condition,
                        [new Metarill.Data.MySqlDatabaseProvider(),"excel",new Func<string,string>(name=>expressions[name])])!;
                    var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                        clause.GetType().GetProperty("Parameters")!.GetValue(clause));
                    Assert.Equal(12.34m,Assert.Single(parameters.Values));
                    Assert.Contains("SingleImportCondition"+pageId+"_15.BindVariables",service);
                }
            }
            if(storage==1&&!idLabel)
            {
                var cache=MixedRelationPropagationCompilation.ForModel(model);
                Assert.Contains("customer_name",cache.MixedSourceColumns[table.Source.TableName]);
                Assert.Contains("mt_parent_only_group",cache.MixedTargets);
                if(alternateLabel)
                {
                    var canonical=Assert.Single(RelationPropagationCompilation.DerivedBindings(model),item=>item.Foreign.Source.Id=="15");
                    Assert.Equal("name",canonical.Value.Source.ColumnName);
                    if(alternateType is null)Assert.Contains("ShortName",service);
                    var published=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                        assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                    Assert.Contains("customer_name",published.MixedSourceColumns[table.Source.TableName]);
                    if(alternateType is not null)
                    {
                        var actualPage=table.Pages.Single(page=>page.Source.Id=="104");
                        var filter=Assert.Single(SelectionNameFilterCompilation.ForPage(model,table,actualPage).Bindings);
                        Assert.Equal("customerName",filter.FilterKey);
                        Assert.Equal(SelectionNameFilterKind.ScalarLike,filter.Kind);
                        AssertGlobalScalarSelectionPlans(serviceType,service,model,alternateType,realtime:false);
                    }
                }
                if(projectScope)
                {
                    const System.Reflection.BindingFlags members=hidden|System.Reflection.BindingFlags.Instance;
                    var plans=cache.GetType().GetProperty("Plans",members)!.GetValue(cache)!;
                    var entries=Assert.IsAssignableFrom<System.Collections.IEnumerable>(plans).Cast<object>();
                    var sourcePlan=entries.Single(item=>Equals(item.GetType().GetProperty("Key")!.GetValue(item),"1"));
                    var tablePlan=sourcePlan.GetType().GetProperty("Value")!.GetValue(sourcePlan)!;
                    var read=tablePlan.GetType().GetProperty("Read")!.GetValue(tablePlan)!;
                    var expressions=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                        read.GetType().GetProperty("Expressions",members)!.GetValue(read));
                    Assert.Contains("yz_project_id",expressions["customer_name"]);
                    Assert.Contains(textProject?"@project_scope_text":"@project_scope_number",expressions["customer_name"]);
                    Assert.Contains("group_id",expressions["customer_name"]);
                    Assert.Contains("amount",expressions["customer_name"]);
                }
            }
            var package=new ApplicationPackager().Create(catalog,Path.Combine(root,"application"),ns,NonRedundantApplicationFixture.Root());
            Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
            if((alternateLabel||defaultLinkedName)&&globalSource&&(storedTarget||linkedLabel&&storedTerminal))
                foreach(var operation in new[]{"restore","build"})
                    await NonRedundantApplicationFixture.BuildAsync(Path.Combine(root,"application"),operation);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}

        GlobalSingleRelationPlan GlobalSingleRelationTargetForStorage()=>storage==0
            ?GlobalSingleRelationTarget.Require(catalog,owner,source,target)
            :GlobalSingleRelationTarget.RequireCached(catalog,owner,source,target);
    }

    /// <summary>原名称键投影文本，工作簿按实际全局字典列绑定，回执保留精确值。</summary>
    private static void AssertGlobalScalarSelectionPlans(Type serviceType,string service,GenerationModel model,string labelType,bool realtime=true)
    {
        const BindingFlags statics=BindingFlags.NonPublic|BindingFlags.Static;
        const BindingFlags instance=BindingFlags.NonPublic|BindingFlags.Instance;
        foreach(var pageId in new[]{"104","105"})
        {
            if(realtime)
            {
                var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(serviceType.GetField("ReadPlan"+pageId,statics)!.GetValue(null));
                Assert.Equal("string",read.OutputTypes["customer_name"]);
            }
            var candidate=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                serviceType.GetField("DerivedOptionsPlan"+pageId+"_15",statics)!.GetValue(null));
            Assert.Equal(labelType,candidate.OutputTypes["short_name"]);
            var sql=candidate.GetType().GetProperty("MySql",instance)!.GetValue(candidate)!;
            Assert.Equal("group_id",sql.GetType().GetProperty("RequiredMultiParent",instance)!.GetValue(sql));
            Assert.Contains("var rowsCustomerId=await DerivedOptionsRows"+pageId+"_15Async",service);
        }
        Assert.Matches("""scope\.Filters\.Add\(new\("short_name",\s*FixedReadComparison\.Equal,\s*key\)\)""",service);
        if(labelType is "int32" or "int64")return;
        Assert.Contains("MultiValueLabel.Parse(\""+labelType+"\",cell.ToString().Trim())",service);
        var dictionary=model.Tables.Single(table=>table.Source.Id=="2").Pages.Single(page=>page.Source.Id=="201");
        var vo=serviceType.Assembly.GetType(model.Namespace+".Generated.VOs."+dictionary.Name+"Vo",true)!;
        AssertScalarSelectionReceipt(model,dictionary,vo,labelType);
    }

    /// <summary>验证默认名称的已存回显、筛选和 Excel 均由生成的固定 SQL 读取。</summary>
    private static void AssertDefaultLinkedSelectionPlans(Type serviceType,string service,TableModel table,GenerationModel model)
    {
        const System.Reflection.BindingFlags statics=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
        const System.Reflection.BindingFlags instance=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        foreach(var pageId in new[]{"101","104"})
        {
            var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                serviceType.GetField("ReadPlan"+pageId,statics)!.GetValue(null));
            Assert.Equal("string",read.OutputTypes["customer_short_name"]);
            var sql=read.GetType().GetProperty("MySql",instance)!.GetValue(read)!;
            var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                sql.GetType().GetField("constants",instance)!.GetValue(sql));
            Assert.Contains("停用品牌",constants.Values);
            Assert.Contains("停用父记录",constants.Values);
            var page=table.Pages.Single(page=>page.Source.Id==pageId);
            var filter=Assert.Single(SelectionNameFilterCompilation.ForPage(model,table,page).Bindings,item=>item.FilterKey=="customerShortName");
            Assert.Equal("customer_short_name",filter.StorageColumn.Source.ColumnName);
        }
        foreach(var pageId in new[]{"103","104","105"})
        {
            var excel=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                serviceType.GetField("DerivedOptionsPlan"+pageId+"_15",statics)!.GetValue(null));
            Assert.Equal("string",excel.OutputTypes["short_name"]);
            var sql=excel.GetType().GetProperty("MySql",instance)!.GetValue(excel)!;
            var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                sql.GetType().GetField("constants",instance)!.GetValue(sql));
            Assert.Contains("停用品牌",constants.Values);
        }
        Assert.Contains("""scope.Filters.Add(new("short_name",FixedReadComparison.Equal,cell.ToString().Trim()))""",service);
    }

    /// <summary>简称经过另一份显式全局字典，实际发布页排除停用品牌。</summary>
    private static void AddPublishedShortNameLink(MetadataCatalog catalog,bool stored,bool declaredTable,string? labelType=null)
    {
        var project=catalog.YzProjectId;
        catalog.ConfigTables.Add(new(){Id="4",TableName="mt_parent_only_brand",YzProjectId=project,
            IsRongyu=stored?1:0,Extra=new(){{"scopeKind",JsonSerializer.SerializeToElement("global")}}});
        catalog.ConfigPages.Add(new(){Id="401",ConfigTableId="4",YzProjectId=project,YzAdminTypeId="5",
            WhereSql="name <> '停用品牌'"});
        catalog.ConfigColumns.AddRange([
            new(){Id="41",ConfigTableId="4",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="42",ConfigTableId="4",YzProjectId=project,ColumnName="delete_no",LogicalType="datetime"},
            new(){Id="43",ConfigTableId="4",YzProjectId=project,ColumnName="name",LogicalType="string"},
            new(){Id="22081",ConfigTableId="2",YzProjectId=project,ColumnName="brand_id",LogicalType="int64",
                ControlKind="List",ControlDetail=declaredTable
                    ?"""{"tableId":"4","pageId":"401","nameField":"name"}"""
                    :"""{"pageId":"401","nameField":"name"}"""}
        ]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="40141",ConfigPageId="401",ConfigColumnId="41",YzProjectId=project,IsShow=1},
            new(){Id="40143",ConfigPageId="401",ConfigColumnId="43",YzProjectId=project,IsShow=1},
            new(){Id="20122081",ConfigPageId="201",ConfigColumnId="22081",YzProjectId=project,IsShow=1}
        ]);
        var label=catalog.ConfigColumns.Single(column=>column.Id=="22080");
        label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        if(labelType is not null)
            catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",YzProjectId=project,ColumnName="reference_code",LogicalType=labelType});
        label.Extra["columnFullName"]=JsonSerializer.SerializeToElement(labelType is null?"brand.name":"brand.reference_code");
    }

    /// <summary>原普通下拉按真实主键显示，候选、回显、筛选及两种工作簿入口继续走本项目同父范围。</summary>
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, false)]
    [InlineData(1, 1, true)]
    [InlineData(1, 0, true)]
    [InlineData(0, 0, false, true)]
    [InlineData(0, 1, true, true)]
    [InlineData(1, 0, true, true)]
    [InlineData(1, 1, false, true)]
    [InlineData(0, 0, true, true, true)]
    [InlineData(1, 0, false, true, true)]
    public async Task List_id_display_preserves_scoped_options_and_workbook(
        int sourceStorage, int targetStorage, bool pageOverride, bool global=false, bool accountParent=false)
    {
        var catalog = NonRedundantGeneratedFixture.Catalog("mt_list_id");
        NonRedundantGeneratedFixture.EnableSingleSelection(catalog, targetParent: !global || accountParent);
        NonRedundantGeneratedFixture.EnableImports(catalog);
        foreach (var item in catalog.ConfigTables) item.YzProjectId = catalog.YzProjectId;
        foreach (var item in catalog.ConfigPages) item.YzProjectId = catalog.YzProjectId;
        foreach (var item in catalog.ConfigColumns) item.YzProjectId = catalog.YzProjectId;
        catalog.ConfigTables.Single(table => table.Id == "1").IsRongyu = sourceStorage;
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = targetStorage;
        var source = catalog.ConfigColumns.Single(column => column.Id == "15");
        source.ControlKind = "List";
        source.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("201");
        source.ControlDetail = JsonSerializer.Serialize(new
        {
            tableId = "2", table = "mt_list_id_party", nameField = pageOverride ? "name" : "id"
        });
        var targetPage=catalog.ConfigPages.Single(page => page.Id == "201");
        var alternatePage=global&&accountParent&&pageOverride&&sourceStorage==0;
        targetPage.Extra.Remove("type");
        if (global)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            // 字典无行项目列，目标页条件仍须进入固定候选。保留名称页的原模式以核对页级显示覆盖。
            catalog.ConfigColumns.RemoveAll(column=>column.Id is "22" or "16" or "17" || !pageOverride&&column.Id=="111");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "22" or "16" or "17" ||
                !pageOverride&&field.ConfigColumnId=="111");
            foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="1"))
                page.OrderBy="id desc";
            catalog.ConfigColumns.Add(new(){Id="212",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="status",LogicalType="int32"});
            targetPage.WhereSql="status=83";
            if(accountParent)
            {
                catalog.ConfigColumns.Add(new(){Id="213",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                    ColumnName="store_id",LogicalType="int64"});
                targetPage.WhereSql+=" AND group_id=@parent_id AND store_id=@current_store_id";
            }
        }
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "101");
        sourcePage.IsExport = 1;
        sourcePage.Extra["exportMethod"] = JsonSerializer.SerializeToElement(targetStorage == 0 ? "list" : "edit");
        var field = catalog.ConfigPageColumns.Single(item => item.ConfigPageId == sourcePage.Id && item.ConfigColumnId == source.Id);
        field.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        if (pageOverride)
        {
            if(alternatePage)
            {
                // 同一字典的一张页按主键显示，另一张仍按名称显示并使用独立发布范围。
                var alternative=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(targetPage))!;
                alternative.Id="202";
                alternative.WhereSql=targetPage.WhereSql.Replace("status=83","status=97",StringComparison.Ordinal);
                catalog.ConfigPages.Add(alternative);
                foreach(var fieldSetting in catalog.ConfigPageColumns.Where(item=>item.ConfigPageId==targetPage.Id).ToArray())
                {
                    var clone=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(fieldSetting))!;
                    clone.Id="202"+clone.ConfigColumnId;
                    clone.ConfigPageId="202";
                    catalog.ConfigPageColumns.Add(clone);
                }
            }
            foreach (var setting in catalog.ConfigPageColumns.Where(item => item.ConfigColumnId == source.Id))
                setting.Extra["controlDetail"] = JsonSerializer.SerializeToElement(alternatePage
                    ? """{"nameField":"id","pageId":"202"}""" : """{"nameField":"id"}""");
            var namePage = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(sourcePage))!;
            namePage.Id = "104";
            namePage.IsImport = namePage.IsExport = 0;
            catalog.ConfigPages.Add(namePage);
            foreach (var setting in catalog.ConfigPageColumns.Where(item => item.ConfigPageId == sourcePage.Id).ToArray())
            {
                var clone = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(setting))!;
                clone.Id = namePage.Id + clone.ConfigColumnId;
                clone.ConfigPageId = namePage.Id;
                clone.Extra.Remove("controlDetail");
                catalog.ConfigPageColumns.Add(clone);
            }
        }

        const string ns = "Example.ListIdDisplay";
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(item => item.Source.Id == "1");
        var pageModel = table.Pages.Single(page => page.Source.Id == "101");
        var relation = Assert.Single(RelationCompilation.ForPage(model, pageModel),
            item => item.SourceColumn.Source.Id == source.Id);
        Assert.True(relation.NameColumn.IsId);
        Assert.Equal(alternatePage?"202":"201",relation.TargetPage.Source.Id);
        Assert.Equal(!global||accountParent,relation.TargetPage.Scopes.Any(scope=>scope.Source=="parent"));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var root = Path.Combine(Path.GetTempPath(), "metarill-list-id", Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(root, "generated");
            new CSharpGenerator().Generate(catalog, generated, ns);
            var list = await File.ReadAllTextAsync(Path.Combine(generated, "frontend/pages/yzp/mt_list_id_order-list-101.vue"));
            Assert.Contains("filters.customerId", list);
            Assert.Contains("relationDisplayText(item.customerId)", list);
            var detail = await File.ReadAllTextAsync(Path.Combine(generated, "frontend/pages/yzp/mt_list_id_order-detail-101.vue"));
            Assert.Contains("readonlyDisplayText(entity.customerId)", detail);
            Assert.Contains("<zxz-uni-data-select", detail);
            Assert.DoesNotContain("this.entity.customerName=item", detail);
            if (pageOverride)
            {
                var nameList = await File.ReadAllTextAsync(Path.Combine(generated, "frontend/pages/yzp/mt_list_id_order-list-104.vue"));
                Assert.Contains("relationDisplayText(item.customerName)", nameList);
            }
            var service = await File.ReadAllTextAsync(Path.Combine(generated, "Services/MtListIdOrderService.g.cs"));
            Assert.Contains("ImportRelation101_15Async", service);
            Assert.Contains("ImportRelation103_15Async", service);
            Assert.Contains("namesCustomerId", service);
            if (!global || accountParent) Assert.Contains("originalCandidateValues.CustomerId", service);
            Assert.Contains("IntegerLabelContains",service);
            Assert.Contains("new(\"id\", FixedReadComparison.Equal, key)",service);
            if (!global || accountParent) Assert.Contains("filters.Add(new(\"group_id\",FixedReadComparison.Equal", service);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var serviceType = assembly.GetType(ns + ".Generated.Services.MtListIdOrderService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(serviceType.TypeHandle);
            if (global)
            {
                const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic;
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    serviceType.GetField("DerivedOptionsPlan101_15",hidden | System.Reflection.BindingFlags.Static)!.GetValue(null));
                Assert.Equal(accountParent,plan.RequiresAccount);
                if(accountParent)
                    plan=plan.BindAccount(new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5")
                        {StoreId=9007199254740993L});
                var sql=plan.GetType().GetProperty("MySql",hidden | System.Reflection.BindingFlags.Instance)!.GetValue(plan)!;
                var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    sql.GetType().GetProperty("Constants",hidden | System.Reflection.BindingFlags.Instance)!.GetValue(sql));
                Assert.Contains(alternatePage?97:83,parameters.Values);
                if(alternatePage)Assert.DoesNotContain(83,parameters.Values);
                if(accountParent)Assert.Contains(9007199254740993L,parameters.Values);
            }
            if(sourceStorage==0)
            {
                var request=new Metarill.Core.Contracts.PageRequest
                {
                    ParentId="123",
                    Filters=new(){{"customerId",JsonSerializer.SerializeToElement("9007199254740993")}}
                };
                var actor=new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,catalog.YzProjectId,"5");
                var filters=Assert.IsAssignableFrom<IReadOnlyList<Metarill.Data.Queries.FixedReadFilter>>(serviceType
                    .GetMethod("ReadFilters101",System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .Invoke(null,[request,actor]));
                var filter=Assert.Single(filters,item=>item.Field=="customer_id");
                Assert.Equal(Metarill.Data.Queries.FixedReadComparison.Equal,filter.Comparison);
                Assert.Equal(9007199254740993L,Assert.IsType<long>(filter.Value));
            }
            var readOption = serviceType.GetMethod("ReadDerivedOption101_15",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var option = readOption.Invoke(null, [new Dictionary<string, object?> { ["id"] = 9007199254740993L }]);
            var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            jsonOptions.Converters.Add(new Metarill.Core.Contracts.StringLongJsonConverter());
            var json = JsonSerializer.SerializeToElement(option, jsonOptions);
            foreach (var key in new[] { "id", "name", "value", "text" })
                Assert.Equal("9007199254740993", json.GetProperty(key).GetString());
            Assert.Equal(ApplicationPackageMode.FullApplication, new ApplicationPackager().Create(catalog,
                Path.Combine(root, "application"), ns, NonRedundantApplicationFixture.Root()).Mode);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>未接线原功能不能以静默退化方式生成；公开完整包仍保留能力门槛。</summary>
    [Theory]
    [InlineData("global")][InlineData("select")][InlineData("derivedJsonFilter")][InlineData("conflictingTarget")][InlineData("effectiveOverride")]
    public void Unsupported_usages_still_reject_before_files(string usage)
    {
        var catalog=NonRedundantGeneratedFixture.Catalog("mt_nrg_offline");if(usage=="global")catalog.ConfigTables[0].Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");else if(usage=="select")catalog.ConfigColumns.Single(column=>column.ColumnName=="customer_id").ControlKind="SelectPage";else if(usage=="derivedJsonFilter")
        {
            // B394 支持物理 JSON。派生 JSON 仍须由编译器拒绝。
            var filter=catalog.ConfigColumns.Single(column=>column.Id=="14");
            filter.LogicalType="json";
            filter.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            filter.Extra["columnFullName"]=JsonSerializer.SerializeToElement("customer.notes");
        }else if(usage=="conflictingTarget")catalog.ConfigColumns.Single(column=>column.ColumnName=="customer_id").LinkConfigTableId="3";else catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="101"&&field.ConfigColumnId=="15").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"nameField\":\"unpublished_label\"}");
        var root=Path.Combine(Path.GetTempPath(),"metarill-nonred-reject",Guid.NewGuid().ToString("N"));Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,root,"Example.NonRedGenerated"));Assert.False(Directory.Exists(root));
    }
    /// <summary>自动名称即使被标为可编辑，也不能成为物理导入列。</summary>
    [Fact]
    public void Nonredundant_import_rejects_conflicting_display_columns_before_files()
    {
        var catalog=NonRedundantGeneratedFixture.Catalog("mt_nrg_offline");catalog.ConfigPages[0].IsImport=1;
        catalog.ConfigColumns.Add(new(){Id="111",ConfigTableId="1",ColumnName="customer_name",Name="客户名称",LogicalType="string",ColumnLength="100"});
        catalog.ConfigPageColumns.Add(new(){Id="101111",ConfigPageId="101",ConfigColumnId="111",IsEdit=1});
        var directory=Path.Combine(Path.GetTempPath(),"metarill-nonred-import-physical",Guid.NewGuid().ToString("N"));
        var error=Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,directory,"Example.NonRedImport"));
        Assert.Contains("关联显示别名与真实业务字段冲突",error.Message);Assert.False(Directory.Exists(directory));
    }
    /// <summary>选择页不能以未声明项目归属的表形成不受限回读。</summary>
    [Fact]
    public void Nonredundant_selection_without_project_scope_rejects_before_writes()
    {
        var catalog=NonRedundantGeneratedFixture.Catalog("mt_nrg_offline");NonRedundantGeneratedFixture.AddSelectionPage(catalog);catalog.ConfigColumns.RemoveAll(column=>column.Id=="12");catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="12");var directory=Path.Combine(Path.GetTempPath(),"metarill-nonred-selection-scope",Guid.NewGuid().ToString("N"));Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,directory,"Example.NonRedSelection"));Assert.False(Directory.Exists(directory));
    }
    /// <summary>无有效变化的原页覆盖继续兼容，不能因JSON格式不同拒绝。</summary>
    [Theory]
    [InlineData("{}")][InlineData("{ \"nameField\": \"name\", \"table\": \"mt_nrg_offline_party\", \"tableId\": \"2\" }")]
    public void Equivalent_page_overrides_keep_the_same_relation(string overlay)
    {
        var catalog=NonRedundantGeneratedFixture.Catalog("mt_nrg_offline");catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="101"&&field.ConfigColumnId=="15").Extra["controlDetail"]=JsonSerializer.SerializeToElement(overlay);var root=Path.Combine(Path.GetTempPath(),"metarill-nonred-overrides",Guid.NewGuid().ToString("N"));try{Assert.NotEmpty(new CSharpGenerator().Generate(catalog,root,"Example.NonRedGenerated").GeneratedFiles);}finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}

/// <summary>同一元数据样本同时驱动生成、DDL及实际HTTP，隐藏项目/父键不加入VO。</summary>
internal static class NonRedundantGeneratedFixture
{
    /// <summary>所有表和页面来自同一测试元数据，不手写业务CRUD。</summary>
    internal static MetadataCatalog Catalog(string prefix)
    {
        var catalog=new MetadataCatalog{YzProjectId="54",ConfigTables=[new(){Id="1",TableName=prefix+"_order",IsRongyu=0},new(){Id="2",TableName=prefix+"_party"},new(){Id="3",TableName=prefix+"_group"}],YzAdminTypes=[new(){Id="5",YzProjectId="54"}],ConfigPages=[new(){Id="101",ConfigTableId="1",YzAdminTypeId="5",WhereSql="group_id=@parent_id",OrderBy="customer_notes asc,id desc",IsCopy=1,Extra=new(){{"isSum",JsonSerializer.SerializeToElement(1)}}},new(){Id="201",ConfigTableId="2",YzAdminTypeId="5"},new(){Id="301",ConfigTableId="3",YzAdminTypeId="5"}]};
        catalog.ConfigColumns=[C("11","1","id","int64"),C("12","1","yz_project_id","int64"),C("13","1","delete_no","datetime"),C("14","1","name"),C("15","1","customer_id","int64"),C("16","1","customer_notes"),C("17","1","customer_amount","decimal"),C("18","1","status","int32"),C("19","1","group_id","int64"),C("110","1","private_payload"),C("21","2","id","int64"),C("22","2","yz_project_id","int64"),C("23","2","delete_no","datetime"),C("24","2","name"),C("25","2","notes"),C("26","2","amount","decimal"),C("31","3","id","int64"),C("32","3","yz_project_id","int64"),C("33","3","delete_no","datetime"),C("34","3","name")];
        var customer=catalog.ConfigColumns.Single(column=>column.Id=="15");customer.ControlKind="List";customer.LinkConfigTableId="2";customer.ControlDetail=JsonSerializer.Serialize(new{tableId="2",table=prefix+"_party",nameField="name"});catalog.ConfigColumns.Single(column=>column.Id=="19").LinkConfigTableId="3";
        foreach(var (id,path) in new[]{("16","customer.notes"),("17","customer.amount")})catalog.ConfigColumns.Single(column=>column.Id==id).Extra=new(){{"isJoinColumn",JsonSerializer.SerializeToElement(1)},{"columnFullName",JsonSerializer.SerializeToElement(path)}};
        foreach(var page in catalog.ConfigPages)foreach(var column in catalog.ConfigColumns.Where(column=>column.ConfigTableId==page.ConfigTableId))
        {var visible=column.ColumnName is not("yz_project_id" or "group_id" or "delete_no");catalog.ConfigPageColumns.Add(new(){Id=page.Id+column.Id,ConfigPageId=page.Id,ConfigColumnId=column.Id,IsShow=visible&&column.ColumnName!="private_payload"?1:0,IsEdit=visible?1:0,Extra=new(){{"isSearch",JsonSerializer.SerializeToElement(column.ColumnName is "name" or "customer_notes"?1:0)},{"isSort",JsonSerializer.SerializeToElement(visible?1:0)},{"sumKind",JsonSerializer.SerializeToElement(column.ColumnName=="customer_amount"?1:column.ColumnName=="status"?2:0)}}});}
        return catalog;
    }
    /// <summary>原type=2独立页只增加读取合同，不启用多值关系字段或改变前端流程。</summary>
    internal static void AddSelectionPage(MetadataCatalog catalog)
    {
        var source=catalog.ConfigPages.Single(page=>page.Id=="101");var selection=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(source))!;selection.Id="102";selection.IsNew=0;selection.IsSave=0;selection.IsDelete=0;selection.IsCopy=0;selection.Extra["type"]=JsonSerializer.SerializeToElement(2);catalog.ConfigPages.Add(selection);
        var fields=catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="101").Select(field=>JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!).ToArray();foreach(var field in fields){field.Id="102"+field.Id;field.ConfigPageId="102";catalog.ConfigPageColumns.Add(field);}
    }
    /// <summary>原单选页与显式派生辅助名；可选同父候选验证实际父范围接线。</summary>
    internal static void EnableSingleSelection(MetadataCatalog catalog,bool targetParent)
    {
        var source=catalog.ConfigColumns.Single(column=>column.Id=="15");source.ControlKind="SelectPage";
        source.ControlDetail=JsonSerializer.Serialize(new{pageId="201",tableId="2",table=catalog.ConfigTables.Single(table=>table.Id=="2").TableName,nameField="name"});
        catalog.ConfigPages.Single(page=>page.Id=="201").Extra["type"]=JsonSerializer.SerializeToElement(1);
        catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="101"&&field.ConfigColumnId=="15").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        var display=C("111","1","customer_name");display.Extra=new(){{"isJoinColumn",JsonSerializer.SerializeToElement(1)},{"columnFullName",JsonSerializer.SerializeToElement("customer.name")}};catalog.ConfigColumns.Add(display);
        catalog.ConfigPageColumns.Add(new(){Id="101111",ConfigPageId="101",ConfigColumnId="111",IsEdit=1,IsShow=0});
        if(targetParent)
        {
            var parent=C("27","2","group_id","int64");parent.LinkConfigTableId="3";catalog.ConfigColumns.Add(parent);
            catalog.ConfigPageColumns.Add(new(){Id="20127",ConfigPageId="201",ConfigColumnId="27"});catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="group_id=@parent_id";
        }
    }
    /// <summary>独立目标父来自本对象物理外键，不借来源parentId；整行导入通过独立开关启用。</summary>
    internal static void AddMappedSinglePage(MetadataCatalog catalog)
    {
        var source=catalog.ConfigPages.Single(page=>page.Id=="101");var mapped=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(source))!;
        mapped.Id="104";mapped.WhereSql="";mapped.IsImport=0;mapped.Extra.Remove("importMethod");catalog.ConfigPages.Add(mapped);
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="101").Select(field=>JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!).ToArray())
        {field.Id="104"+field.Id;field.ConfigPageId="104";if(field.ConfigColumnId=="19")field.IsEdit=1;catalog.ConfigPageColumns.Add(field);}
    }
    /// <summary>跨父追加与覆盖保持同一Excel接口，目标父来自整行或锁定原对象。</summary>
    internal static void EnableMappedImports(MetadataCatalog catalog)
    {
        var group=catalog.ConfigColumns.Single(column=>column.Id=="19");group.ControlKind="List";group.DefaultValue="71";
        group.ControlDetail=JsonSerializer.Serialize(new{tableId="3",table=catalog.ConfigTables.Single(table=>table.Id=="3").TableName,nameField="name"});
        var source=catalog.ConfigPages.Single(page=>page.Id=="104");source.IsImport=1;
        var overwrite=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(source))!;
        overwrite.Id="105";overwrite.IsNew=0;overwrite.IsSave=0;overwrite.IsDelete=0;overwrite.IsCopy=0;overwrite.IsExport=0;
        overwrite.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");catalog.ConfigPages.Add(overwrite);
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="104").Select(field=>JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!).ToArray())
        {field.Id="105"+field.Id;field.ConfigPageId="105";catalog.ConfigPageColumns.Add(field);}
    }
    /// <summary>追加与覆盖分别沿用原导入开关；覆盖页不额外开放普通新增/编辑按钮。</summary>
    internal static void EnableImports(MetadataCatalog catalog)
    {
        var source=catalog.ConfigPages.Single(page=>page.Id=="101");source.IsImport=1;
        catalog.ConfigColumns.Single(column=>column.Id=="14").Name="记录名";
        // 原V8覆盖键按表字段排序选首个可导入列，页面排序不能另换匹配键。
        catalog.ConfigColumns.Single(column=>column.Id=="14").SortNo=-1;
        catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="101"&&field.ConfigColumnId=="14").SortNo=-1;
        var overwrite=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(source))!;
        overwrite.Id="103";overwrite.IsNew=0;overwrite.IsSave=0;overwrite.IsDelete=0;overwrite.IsCopy=0;overwrite.IsExport=0;overwrite.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");catalog.ConfigPages.Add(overwrite);
        var fields=catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="101").Select(field=>JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!).ToArray();
        foreach(var field in fields){field.Id="103"+field.Id;field.ConfigPageId="103";catalog.ConfigPageColumns.Add(field);}
    }
    /// <summary>只声明逻辑类型和长度，具体DDL仍走正式SchemaService。</summary>
    private static ColumnMetadata C(string id,string table,string name,string type="string")=>new(){Id=id,ConfigTableId=table,ColumnName=name,Name=name,LogicalType=type,ColumnLength="100",IsDbNotNull=name=="id"?1:0};
}
