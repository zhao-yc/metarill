using System.Collections;
using System.Data.Common;
using Metarill.Core.Exports;
using Metarill.Core.Cascades;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using System.Text.RegularExpressions;
using FreeSql;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>真实生成/严格编译八种存储键组合；R1实际解析只替代ADO/ORM传输，不冒充实库或公开完整包验收。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class CrossTableExcelLosslessGenerationTests
{
    /// <summary>原生成行解析同时存在两个合法目标时拒绝歧义单元格，普通部分路径仍按名称还原。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task Original_excel_rejects_ambiguous_delimiter_boundaries(int sourceStorage)
    {
        const string ns = "Example.PathExcel";
        var catalog = CrossTableExcelImportColumnsTests.Catalog("pathexcel", "string");
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = sourceStorage;
        var control = catalog.ConfigColumns.Single(column => column.Id == "25");
        var detail = JsonNode.Parse(control.ControlDetail)!;
        detail["displayJoiner"] = "::";
        control.ControlDetail = detail.ToJsonString();
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == control.Id).IsShow = 1;
        RedundantMultiNameCacheTests.Published(catalog);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-cross-excel-delimiter");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var runtime = new SharedExcelReadTransport(assembly, ns, "PathexcelSource", sourceCondition: true);
            runtime.Add("PathexcelCountry", Node(11, "国甲"));
            runtime.Add("PathexcelCountry", Node(12, "国甲:"));
            runtime.Add("PathexcelArea", Area(21, ":区甲", 11));
            runtime.Add("PathexcelArea", Area(22, "区甲", 12));
            runtime.Add("PathexcelArea", Area(23, "乙区", 11));
            var before = runtime.Reads.Count;
            var rejected = await Assert.ThrowsAsync<PageImportException>(
                () => runtime.Parse(new() { ["级联"] = "国甲:::区甲::" }));
            Assert.Equal(PageImportError.Relation, rejected.Code);
            Assert.Equal(before, runtime.Reads.Count);
            var valid = await runtime.Parse(new() { ["级联"] = "国甲::乙区::" });
            Assert.Equal("11", valid["countryId"].ToString());
            Assert.Equal("23", valid["areaId"].ToString());
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }

        static Dictionary<string, object?> Node(long id, string name) =>
            new() { ["Id"] = id, ["Name"] = name, ["YzProjectId"] = 9007199254740993L, ["Status"] = 1 };
        static Dictionary<string, object?> Area(long id, string name, long parent)
        {
            var node = Node(id, name);
            node["PathexcelCountryId"] = parent;
            return node;
        }
    }

    /// <summary>根和叶按真实主键显示，中间层仍由原名称和父范围还原。</summary>
    [Theory]
    [InlineData(0,false,false)]
    [InlineData(1,false,false)]
    [InlineData(0,true,false)]
    [InlineData(1,true,false)]
    [InlineData(0,false,true)]
    [InlineData(1,true,true)]
    public async Task Cross_table_levels_can_display_their_primary_ids(int sourceStorage,bool globalRoot,bool legacyId)
    {
        const string ns = "Example.CrossPrimaryLabels";
        var catalog = CrossTableExcelImportColumnsTests.Catalog("primarycross", "string");
        var source = catalog.ConfigTables.Single(table => table.Id == "2");
        source.IsRongyu = sourceStorage;
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        var configured = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == sourcePage.Id && field.ConfigColumnId == "25");
        configured.IsShow = 1;
        var control = catalog.ConfigColumns.Single(column => column.Id == "25");
        var detail = JsonNode.Parse(control.ControlDetail)!;
        var levels = detail["levels"]!.AsArray();
        levels[0]!["nameField"] = "id";
        levels[2]!["nameField"] = "id";
        control.ControlDetail = detail.ToJsonString();
        if (legacyId)
        {
            configured.Extra["controlDetail"] = JsonSerializer.SerializeToElement(control.ControlDetail);
            levels[0]!["idField"] = "ID";
            levels[0]!["nameField"] = "ID";
            levels[0]!["orderBy"] = "ID asc";
            levels[2]!["idField"] = "iD";
            levels[2]!["nameField"] = "iD";
            control.ControlDetail = detail.ToJsonString();
        }
        if (globalRoot)
        {
            var root = catalog.ConfigTables.Single(table => table.Id == "3");
            root.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page => page.ConfigTableId == root.Id).WhereSql = "status=1";
        }
        RedundantMultiNameCacheTests.Published(catalog);

        var model = GenerationModel.Create(catalog, ns);
        var owner = model.Tables.Single(table => table.Source.Id == "2");
        var page = owner.Pages.Single(page => page.Source.Id == sourcePage.Id);
        var read = Assert.Single(CrossTableReadCompilation.ForPage(model, owner, page));
        Assert.Equal(new[] { "id", "name", "id" }, read.Levels.Select(level => level.Name.Source.ColumnName));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-cross-primary-labels");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(ns + ".Generated.Services.PrimarycrossSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("CrossOptions201_25Async"));
            Assert.NotNull(service.GetMethod("CrossPath201_25Async"));
            var code = await File.ReadAllTextAsync(Path.Combine(output, "Services/PrimarycrossSourceService.g.cs"));
            var excelRead = code.Split(" CrossExcelFind201_25Async(int index", 2)[1];
            Assert.Contains("long.TryParse(text", excelRead);
            if (sourceStorage == 0)
            {
                var plan = Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    service.GetField("ReadPlan201", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
                Assert.Contains("country_name", plan.OutputTypes.Keys);
                Assert.Contains("place_name", plan.OutputTypes.Keys);
                return;
            }

            var names = RelationPropagationCompilation.Bindings(model).Concat(RelationPropagationCompilation.DerivedBindings(model));
            Assert.Equal(2, names.Count(binding => binding.Source.Source.Id == "2" && binding.Value.IsId));
            const long country = 9007199254740993, other = 9007199254740994, city = 9007199254740995;
            const string path = "9007199254740993/城区/9007199254740995";
            var actor = new RuntimeActor(901, "跨表主键回显", false, catalog.YzProjectId, sourcePage.YzAdminTypeId);
            using var runtime = new SharedExcelReadTransport(assembly, ns, "PrimarycrossSource", actor: actor);
            Add("Country", country, "国家");
            Add("Country", other, "不可用", status: 0);
            Add("Area", 21L, "城区", "PrimarycrossCountryId", country);
            Add("Place", city, "城市", "PrimarycrossAreaId", 21L);
            var parsed = await runtime.Parse(new() { ["级联"] = path });
            Assert.Equal("9007199254740993", parsed["countryId"].GetString());
            Assert.Equal("9007199254740995", parsed["placeId"].GetString());
            await Assert.ThrowsAsync<PageImportException>(() => runtime.Parse(new() { ["级联"] = "9007199254740994//" }));
            runtime.Add("PrimarycrossSource", new Dictionary<string, object?>
            {
                ["Id"] = 101L, ["Name"] = "业务记录", ["YzProjectId"] = catalog.YzProjectId, ["Status"] = 1,
                ["CountryId"] = country, ["AreaId"] = 21L, ["PlaceId"] = city
            });
            var locks = runtime.Reads.Count(item => item.StartsWith("lock:", StringComparison.Ordinal));
            Assert.Contains(path, Assert.Single((await runtime.Export()).Rows));
            Assert.Equal(locks, runtime.ExportLockCount);

            void Add(string level, long id, string name, string? parentField = null, long? parent = null, int status = 1)
            {
                var values = new Dictionary<string, object?>
                {
                    ["Id"] = id, ["Name"] = name, ["YzProjectId"] = catalog.YzProjectId, ["Status"] = status
                };
                if (parentField is not null) values[parentField] = parent;
                runtime.Add("Primarycross" + level, values);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>只开放原辅助下拉时，候选发布与生成页返回同一个层名称。</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void Legacy_primary_auxiliary_publishes_only_its_cascade_label(int sourceStorage, bool blankOverride)
    {
        var catalog = CrossTableExcelImportColumnsTests.Catalog("auxiliaryid", "string");
        var source = catalog.ConfigTables.Single(table => table.Id == "2");
        source.IsRongyu = sourceStorage;
        var page = catalog.ConfigPages.Single(page => page.Id == "201");
        page.IsImport = 0;
        var cascade = catalog.ConfigColumns.Single(column => column.Id == "25");
        var detail = JsonNode.Parse(cascade.ControlDetail)!;
        detail["levels"]![0]!["nameField"] = "id";
        cascade.ControlDetail = detail.ToJsonString();
        var targetPage = catalog.ConfigPages.Single(page => page.ConfigTableId == "3");
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == page.Id && field.ConfigColumnId == cascade.Id);
        var auxiliary = new ColumnMetadata
        {
            Id = "28", ConfigTableId = source.Id, ColumnName = "country_id", Name = "国家", LogicalType = "int64",
            ControlKind = "List", LinkConfigTableId = "3", ControlDetail = JsonSerializer.Serialize(
                new { tableId = "3", pageId = targetPage.Id, nameField = " \tID\r " })
        };
        var mapping = new PageColumnMetadata { Id = "20128", ConfigPageId = page.Id, ConfigColumnId = "28", IsShow = 1 };
        if (blankOverride)
        {
            // 名称沿用表字段，显式空页面沿用实际关联页。
            auxiliary.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement(targetPage.Id);
            mapping.Extra["controlDetail"] = JsonSerializer.SerializeToElement(
                """{"tableId":" \t ","table":" \r ","pageId":" \t ","nameField":" \n "}""");
        }
        catalog.ConfigColumns.Add(auxiliary);
        catalog.ConfigPageColumns.Add(mapping);
        RedundantMultiNameCacheTests.Published(catalog);

        var model = GenerationModel.Create(catalog, "Example.CascadeAuxiliaryName");
        var readable = model.Tables.Single(table => table.Source.Id == source.Id).Pages.Single(modelPage => modelPage.Source.Id == page.Id)
            .Readable.Select(column => column.Source.ColumnName).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("country_name", readable);
        Assert.True(CrossTableStorageColumns.PublishesPageField(catalog, source, page, "country_name"));
        Assert.DoesNotContain("area_name", readable);
        Assert.False(CrossTableStorageColumns.PublishesPageField(catalog, source, page, "area_name"));
    }

    /// <summary>固定路径按名称原文还原，数据库默认排序规则不能把不同大小写的名称当作重名。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public async Task Excel_paths_use_exact_text_labels_in_both_target_storage_modes(int targetStorage)
    {
        var metadata = CrossTableExcelImportColumnsTests.Catalog("pathexcel","string");
        metadata.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;
        metadata.ConfigTables.Single(table=>table.Id=="3").IsRongyu=targetStorage;
        metadata.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").IsShow=1;
        metadata.ConfigColumns.Add(new(){Id="28",ConfigTableId="2",ColumnName="country_id",Name="祖先ID",LogicalType="string",LinkConfigTableId="3"});
        metadata.ConfigPageColumns.Add(new(){Id="20128",ConfigPageId="201",ConfigColumnId="28",IsShow=0,IsEdit=1,SortNo=30});
        RedundantMultiNameCacheTests.Published(metadata);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-excel-ordinal-name");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            const string ns="Example.PathExcel";
            var output=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(metadata,output,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            if(targetStorage==1)
            {
                await ExerciseParser(assembly,ordinalNames:true);
                return;
            }
            var service=assembly.GetType(ns+".Generated.Services.PathexcelSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var code=await File.ReadAllTextAsync(Path.Combine(output,"Services/PathexcelSourceService.g.cs"));
            var find=code.Split(" CrossExcelFind201_25Async(int index",2)[1].Split("case 1:",2)[0];
            Assert.Contains("""FixedReadFilter.ForTextLabel("name",text)""",find);
            Assert.Contains("CrossTargetRows201_25_0Async(actor,filters,2,currentRead,ct)",find);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }

    /// <summary>八组合实际编译；R1执行解析和导出，R0不假装执行SQL。</summary>
    [Theory]
    [InlineData("string","string",1)][InlineData("string","int64",1)][InlineData("int64","string",1)][InlineData("int64","int64",1)]
    [InlineData("string","string",0)][InlineData("string","int64",0)][InlineData("int64","string",0)][InlineData("int64","int64",0)]
    public async Task Real_generated_import_export_compile_and_R1_parser_restores_all_levels(string sourceType,string parentType,int redundant)
    {
        var catalog=CrossTableExcelImportColumnsTests.Catalog("pathexcel",sourceType);
        foreach(var column in catalog.ConfigColumns.Where(column=>column.Id is "45" or "55"))column.LogicalType=parentType;
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").IsShow=1;
        var cascade=catalog.ConfigColumns.Single(column=>column.Id=="25");
        var definition=JsonNode.Parse(cascade.ControlDetail)!.AsObject();
        definition["displayJoiner"]=" \t";
        cascade.ControlDetail=definition.ToJsonString();
        catalog.ConfigColumns.Add(new(){Id="28",ConfigTableId="2",ColumnName="country_id",Name="祖先ID",LogicalType=sourceType,LinkConfigTableId="3"});
        catalog.ConfigPageColumns.Add(new(){Id="20128",ConfigPageId="201",ConfigColumnId="28",IsShow=0,IsEdit=1,SortNo=30});
        if(redundant==1)
        {
            var scoped=JsonSerializer.Deserialize<Metarill.Core.Metadata.PageMetadata>(JsonSerializer.Serialize(catalog.ConfigPages.Single(page=>page.Id=="201")))!;
            scoped.Id="202";scoped.Extra.Remove("type");scoped.WhereSql+=" AND country_id=@parent_id";catalog.ConfigPages.Add(scoped);
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201").ToArray())
            {var copy=JsonSerializer.Deserialize<Metarill.Core.Metadata.PageColumnMetadata>(JsonSerializer.Serialize(field))!;copy.Id="202"+field.Id;copy.ConfigPageId="202";catalog.ConfigPageColumns.Add(copy);}
            RedundantMultiNameCacheTests.Published(catalog);
        }
        var before=JsonSerializer.Serialize(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-excel-lossless");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generator=new CSharpGenerator();generator.Generate(catalog,Path.Combine(directory,"generated"),"Example.PathExcel");
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            Assert.NotNull(assembly.GetType("Example.PathExcel.Generated.Controllers.PathexcelSourcePage201Controller"));Assert.Equal(before,JsonSerializer.Serialize(catalog));
            if(redundant==1)await ExerciseParser(assembly);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>原页面与 Excel 引用业务键，即使根、区、叶的物理主键完全不同也保持路径。</summary>
    [Theory]
    [InlineData(false, "int64", false)]
    [InlineData(true, "int64", false)]
    [InlineData(false, "int32", false)]
    [InlineData(false, "int32", true)]
    [InlineData(false, "int32", true, true)]
    [InlineData(false, "int32", true, false, true)]
    public async Task Integer_business_keys_reach_original_excel_and_parent_scope(bool legacyCase, string keyType, bool int32Parent,
        bool int32Leaf=false,bool int32Ancestors=false)
    {
        var catalog=CrossTableExcelImportColumnsTests.Catalog("pathexcel","string");
        var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if(int32Leaf)source.LogicalType="int32";
        AddBusinessKeys(catalog,source);
        foreach(var key in catalog.ConfigColumns.Where(column=>column.ColumnName=="business_key")) key.LogicalType=keyType;
        if(int32Parent)
            foreach(var parent in catalog.ConfigColumns.Where(column=>column.Id is "45" or "55")) parent.LogicalType="int32";
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId==source.Id).IsShow=1;
        var scope = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(catalog.ConfigPages.Single(page=>page.Id=="201")))!;
        scope.Id="202";
        scope.Extra.Remove("type");
        scope.WhereSql+=" AND country_id=@parent_id";
        catalog.ConfigPages.Add(scope);
        if(int32Ancestors)
            catalog.ConfigColumns.Add(new(){Id="narrow_area",ConfigTableId="2",ColumnName="area_id",LogicalType="int32"});
        catalog.ConfigColumns.Add(new(){Id="28",ConfigTableId="2",ColumnName="country_id",Name="祖先ID",
            LogicalType=int32Ancestors?"int32":"string",LinkConfigTableId="3"});
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201").ToArray())
        {
            var copy = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            copy.Id="202"+field.Id;
            copy.ConfigPageId="202";
            catalog.ConfigPageColumns.Add(copy);
        }
        foreach(var pageId in new[]{"201","202"})
            catalog.ConfigPageColumns.Add(new(){Id=pageId+"28",ConfigPageId=pageId,ConfigColumnId="28",IsShow=0,IsEdit=1,SortNo=30});
        if (legacyCase)
        {
            catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == source.Id)
                .Extra["controlDetail"] = JsonSerializer.SerializeToElement(source.ControlDetail);
            UseMixedCaseTargetColumns(source);
        }
        RedundantMultiNameCacheTests.Published(catalog);
        var model=GenerationModel.Create(catalog,"Example.PathExcel");
        var generated = model.Tables.Single(table=>table.Source.Id=="2");
        var scoped = generated.Pages.Single(page=>page.Source.Id=="202");
        Assert.Contains("business_key",CrossTableReadCompilation.ForPage(model,generated,scoped).Single().Levels.Select(level=>level.KeyColumn));
        var published=GenerationMetadataPublisher.ForRelations(catalog);
        Assert.Equal(3,published.ConfigIndexes.Count);
        var bindings=RelationPropagationCompilation.Bindings(model);
        Assert.Equal(3,bindings.Count);
        _=Metarill.Data.Relations.RelationMutationPlan.Compile(published,RelationPropagationCompilation.Definitions(bindings));
        Assert.All(bindings,binding=>Assert.Equal("business_key",binding.TargetKey));
        Assert.Equal("business_key",Metarill.Data.Queries.RedundantSharedParents.Compile(catalog,"2","202")["28"].Levels[0].KeyColumn);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-business-key");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);
            await ExerciseParser(await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory), businessKeys:true,
                int32BusinessKeys:keyType=="int32");
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>非冗余行沿业务键还原稀疏层，混用主键时各自匹配，源父及 Excel 使用同一发布定义。</summary>
    [Theory]
    [InlineData(false, "int64", false)]
    [InlineData(true, "int64", false)]
    [InlineData(false, "int32", false)]
    [InlineData(false, "int32", true)]
    [InlineData(false, "int32", true, true)]
    [InlineData(false, "int32", true, false, true)]
    public async Task Integer_business_keys_reach_nonredundant_read_and_excel(bool legacyCase, string keyType, bool int32Parent,
        bool int32Leaf=false,bool int32Root=false)
    {
        var catalog=CrossTableExcelPublicationTests.ParentScopedCatalog("country_id","OverWriteByFirstColumn","edit");
        var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if(int32Leaf)control.LogicalType="int32";
        AddBusinessKeys(catalog,control,primaryLevel:1);
        if(int32Root)catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="country_id").LogicalType="int32";
        foreach(var key in catalog.ConfigColumns.Where(column=>column.ColumnName=="business_key")) key.LogicalType=keyType;
        if (legacyCase) UseMixedCaseTargetColumns(control);
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=0;
        if(int32Parent)
        {
            catalog.ConfigColumns.Single(column=>column.Id=="45").LogicalType="int32";
            catalog.ConfigTables.Single(table=>table.Id=="4").IsRongyu=0;
        }
        const string ns="Example.NonredundantCrossBusinessKey";
        var model=GenerationModel.Create(catalog,ns);
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        var page=Assert.Single(source.Pages);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var bindings=NonRedundantCrossTableCompilation.Bindings(model,source,page);
        var sqlPlan=Metarill.Data.Queries.MySqlNonRedundantReadCompiler.CompileWithCrossTables(catalog,"2",
            ["country_id","country_name","area_id","place_id"],bindings);
        var from=Assert.IsType<string>(sqlPlan.GetType().GetProperty("From",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(sqlPlan));
        Assert.Contains("cross0.`business_key` AS CHAR",from);
        Assert.Contains("cross1.`id` AS CHAR",from);
        Assert.Contains("cross2.`business_key` AS CHAR",from);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-business-key-r0");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if(keyType=="int32")await ExerciseInt32SqlReads(assembly,ns,catalog.YzProjectId,int32Parent);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>执行实际生成的单键、批量和子级候选查询，核对 INT 参数及越界拒绝。</summary>
    private static async Task ExerciseInt32SqlReads(Assembly assembly,string ns,string projectId,bool int32Parent)
    {
        var type=assembly.GetType(ns+".Generated.Services.CxParentExcelSourceService",true)!;
        var plan=Assert.IsType<NonRedundantReadPlan>(type.GetField("CrossTargetPlan201_25_0",
            BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
        var outputs=plan.OutputTypes.ToDictionary(pair=>pair.Key,pair=>pair.Value);
        if(int32Parent)
        {
            var childPlan=Assert.IsType<NonRedundantReadPlan>(type.GetField("CrossTargetPlan201_25_1",
                BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
            foreach(var pair in childPlan.OutputTypes)outputs.TryAdd(pair.Key,pair.Value);
        }
        var transport=new DerivedRuleRecordGenerationTests.Transport(outputs)
        {
            ProjectId=projectId,
            RowValue=(field,sql)=>sql.Contains("FROM `cx_parent_excel_area`",StringComparison.Ordinal)
                ? field switch{"id"=>21L,"name"=>"区甲","cx_parent_excel_country_id"=>int.MaxValue,_=>null}
                : field switch{"id"=>9_007_199_254_740_993L,"business_key"=>int.MaxValue,"name"=>"根节点",_=>null}
        };
        using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
            ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
        var actor=new RuntimeActor(901,"普通整数业务键",false,projectId,"5");
        var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.CxParentExcelSourceMapper",true)!,session)!;
        var service=Activator.CreateInstance(type,session,mapper,new SnowflakeIdGenerator(949),
            Array.Empty<Metarill.Core.Persistence.IRecordMutationObserver>(),Array.Empty<Metarill.Core.Persistence.IRecordMutationGuard>(),
            new ImportOnly(actor,true))!;
        var reader=Assert.IsType<CrossTableReader>(type.GetMethod("CrossReader201_25",BindingFlags.Instance|BindingFlags.NonPublic)!
            .Invoke(service,[actor,false,true]));
        var path=await session.InReadSnapshotAsync(()=>reader.PathAsync(0,int.MaxValue));
        Assert.Equal(("2147483647","根节点"),(path.Path[0].Id,path.Path[0].Name));
        var batch=await session.InReadSnapshotAsync(()=>reader.PathsAsync([(0,(long)int.MaxValue)]));
        Assert.Equal("2147483647",batch[(0,int.MaxValue)].Path[0].Id);
        Assert.Equal(2,transport.Commands.Count);
        Assert.All(transport.Commands,command=>
        {
            Assert.Contains("`business_key`",command.Sql);
            Assert.Contains(command.Values,value=>value is int key&&key==int.MaxValue);
        });
        var outside=(long)int.MaxValue+1;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>session.InReadSnapshotAsync(()=>reader.PathAsync(0,outside)));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>session.InReadSnapshotAsync(()=>reader.PathsAsync([(0,outside)])));
        Assert.Equal(2,transport.Commands.Count);
        if(int32Parent)
        {
            var options=await session.InReadSnapshotAsync(()=>reader.OptionsAsync("地区-二",
                JsonSerializer.SerializeToElement(new{countryId="2147483647"})));
            Assert.Equal(("21","区甲"),(Assert.Single(options).Value,options[0].Name));
            var child=Assert.Single(transport.Commands,command=>command.Sql.Contains("FROM `cx_parent_excel_area`",StringComparison.Ordinal));
            Assert.Contains("`cx_parent_excel_country_id`",child.Sql);
            Assert.Contains(child.Values,value=>value is int key&&key==int.MaxValue);
        }
    }

    /// <summary>32 位父列不能发布为可能溢出的默认 bigint 节点键。</summary>
    [Fact]
    public void Int32_parent_requires_an_int32_previous_key()
    {
        var catalog=CrossTableExcelImportColumnsTests.Catalog("narrowparent","string");
        catalog.ConfigColumns.Single(column=>column.Id=="45").LogicalType="int32";
        var model=GenerationModel.Create(catalog,"Example.NarrowParent");
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        Assert.Empty(CrossTableReadCompilation.ForPage(model,source,Assert.Single(source.Pages)));
    }

    /// <summary>旧 MySQL 列名的大小写由实际目标列决定，配置原文包含三种角色和排序。</summary>
    private static void UseMixedCaseTargetColumns(ColumnMetadata control)
    {
        var definition = JsonNode.Parse(control.ControlDetail)!.AsObject();
        foreach (var node in definition["levels"]!.AsArray().OfType<JsonObject>())
        {
            if (node["idField"] is not null) node["idField"] = "Business_Key";
            if (node["parentField"] is JsonValue parent && parent.TryGetValue<string>(out var field))
                node["parentField"] = field.ToUpperInvariant();
            node["nameField"] = "NaMe";
            node["orderBy"] = "NaMe asc";
        }
        control.ControlDetail = definition.ToJsonString();
    }

    /// <summary>没有按项目证明的唯一索引时拒绝整条跨表路径，不能回退到目标主键。</summary>
    [Theory]
    [InlineData("int64")]
    [InlineData("int32")]
    public void Integer_business_keys_require_a_unique_index(string keyType)
    {
        var catalog=CrossTableReadTests.Catalog();
        AddBusinessKeys(catalog,catalog.ConfigColumns.Single(column=>column.Id=="25"));
        foreach(var key in catalog.ConfigColumns.Where(column=>column.ColumnName=="business_key")) key.LogicalType=keyType;
        catalog.ConfigIndexes.Clear();
        var model=GenerationModel.Create(catalog,"Example.InvalidCrossBusinessKey");
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var result=CrossTableReadCompilation.Resolve(model,table,Assert.Single(table.Pages),table.Columns.Single(column=>column.Source.Id=="25"));
        Assert.Null(result.Definition);
        Assert.Contains("唯一索引",result.Reason);
    }

    /// <summary>逐层使用各自目标表的项目联合唯一键，编译时仍允许同路径混用主键。</summary>
    internal static void AddBusinessKeys(MetadataCatalog catalog, ColumnMetadata control, int? primaryLevel=null, int? onlyLevel=null)
    {
        var detail=JsonNode.Parse(control.ControlDetail)!;
        foreach(var (level,position) in detail["levels"]!.AsArray().Select((item,index)=>(item!,index)))
        {
            if(position==primaryLevel||onlyLevel is int required&&position!=required)continue;
            level["idField"]="business_key";
            var target=catalog.ConfigTables.Single(table=>table.TableName==level["table"]!.GetValue<string>());
            var columnId="business_"+target.Id;
            if(catalog.ConfigColumns.Any(column=>column.Id==columnId))continue;
            catalog.ConfigColumns.Add(new(){Id=columnId,ConfigTableId=target.Id,ColumnName="business_key",LogicalType="int64",IsDbNotNull=1});
            var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&column.ColumnName=="yz_project_id");
            var indexId="business_index_"+target.Id;
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id=indexId,configTableId=target.Id,isUnique=1,indexName="uniq_project_business"}));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id=indexId+"a",configIndexId=indexId,configColumnId=project.Id,sortNo=1}));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id=indexId+"b",configIndexId=indexId,configColumnId=columnId,sortNo=2}));
        }
        control.ControlDetail=detail.ToJsonString();
    }

    /// <summary>同一链混用原主键和文本业务键，原组件接口与 Excel 都保留前导零和大小写。</summary>
    [Theory]
    [InlineData(1,false,"OverWriteByFirstColumn",null,-1,-1,false)]
    [InlineData(1,false,"OnlyNew","country_id",-1,-1,false)]
    [InlineData(1,false,"OverWriteByFirstColumn","country_id",-1,-1,false)]
    [InlineData(1,false,"OverwriteByCascade","area_id",-1,-1,false)]
    [InlineData(1,false,"OnlyNew","place_id",-1,-1,false)]
    [InlineData(0,false,"OnlyNew",null,-1,-1,false)]
    [InlineData(0,false,"OverWriteByFirstColumn",null,-1,-1,false)]
    [InlineData(0,true,"OverWriteByFirstColumn",null,-1,-1,false)]
    [InlineData(0,false,"OnlyNew","country_id",-1,-1,false)]
    [InlineData(0,false,"OverWriteByFirstColumn","country_id",-1,-1,false)]
    [InlineData(0,false,"OverWriteByFirstColumn","area_id",-1,-1,false)]
    [InlineData(0,false,"OnlyNew","place_id",-1,-1,false)]
    [InlineData(0,false,"OverWriteByFirstColumn","country_id",0,1,false)]
    [InlineData(1,false,"OverWriteByFirstColumn","country_id",0,0,false)]
    [InlineData(0,false,"OnlyNew",null,2,0,false)]
    [InlineData(1,false,"OnlyNew","place_id",2,1,false)]
    [InlineData(0,false,"OnlyNew","country_id",-1,-1,true)]
    [InlineData(1,false,"OverWriteByFirstColumn","country_id",-1,-1,true)]
    public async Task Mixed_text_business_keys_use_the_original_page_and_excel(int redundant,bool logicalTarget,string importMode,string? parentColumn,int globalLevel,int globalMode,bool legacyWhitespace)
    {
        var catalog=CrossTableExcelImportColumnsTests.Catalog("pathexcel","string");
        var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
        AddBusinessKeys(catalog,control,primaryLevel:1);
        foreach(var column in catalog.ConfigColumns.Where(column=>column.ColumnName=="business_key"||column.Id=="45"))
        {
            column.LogicalType="string";
            column.ColumnLength="50";
        }
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId==control.Id).IsShow=1;
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        var configuredPage=catalog.ConfigPages.Single(page=>page.Id=="201");
        var leafOverwrite=importMode=="OverwriteByCascade";
        configuredPage.Extra["importMethod"]=JsonSerializer.SerializeToElement(leafOverwrite?"OverWriteByFirstColumn":importMode);
        if(leafOverwrite)control.SortNo=-1;
        if(redundant==1&&parentColumn is not null)
        {
            configuredPage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(importMode=="OnlyNew"?"list":"edit");
            if(parentColumn=="area_id")
                catalog.ConfigColumns.Add(new(){Id="281",ConfigTableId="2",ColumnName="area_id",LogicalType="int64",LinkConfigTableId="4"});
        }
        if(redundant==0)
        {
            catalog.ConfigColumns.Add(new(){Id="281",ConfigTableId="2",ColumnName="area_id",LogicalType="int64",LinkConfigTableId="4"});
            configuredPage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(logicalTarget?"edit":"list");
        }
        if(parentColumn is not null)
        {
            configuredPage.WhereSql+=$" AND {parentColumn}=@parent_id";
            configuredPage.Extra.Remove("type");
            configuredPage.IsNew=configuredPage.IsSave=1;
            if(parentColumn=="country_id")
                catalog.ConfigColumns.Add(new(){Id="282",ConfigTableId="2",ColumnName="country_id",LogicalType="string",LinkConfigTableId="3"});
        }
        if(logicalTarget)
            catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=0;
        if(globalLevel>=0)
            PublishGlobalTextLevel(catalog,globalLevel,globalMode);
        RedundantMultiNameCacheTests.Published(catalog);
        catalog.ConfigMenus.Add(new(){Id="2200",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",Name="来源",Kind="GENERATED_PAGE",ConfigPageId="201"});
        var model=GenerationModel.Create(catalog,"Example.PathExcel");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var bindings=RelationPropagationCompilation.Bindings(model);
        if(redundant==1)
        {
            Assert.Equal(2,bindings.Count(binding=>binding.TargetKey=="business_key"));
            var published=GenerationMetadataPublisher.ForRelations(catalog);
            _=Metarill.Data.Relations.RelationMutationPlan.Compile(published,RelationPropagationCompilation.Definitions(bindings));
        }
        else
        {
            Assert.Empty(bindings);
            var source=model.Tables.Single(table=>table.Source.Id=="2");
            var page=Assert.Single(source.Pages);
            var scopes=NonRedundantCrossTableCompilation.Bindings(model,source,page);
            var sql=Metarill.Data.Queries.MySqlNonRedundantReadCompiler.CompileWithCrossTables(catalog,"2",
                ["country_id","country_name","area_id","place_id"],scopes);
            var from=Assert.IsType<string>(sql.GetType().GetProperty("From",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(sql));
            Assert.Contains("ON BINARY cross2.`business_key`=BINARY",from);
            Assert.Contains("cross1.`pathexcel_country_id` REGEXP CONVERT(0x",from);
            Assert.Contains("ON BINARY CAST(cross1.`id` AS CHAR)=BINARY",from);
            Assert.Contains("b.`place_id` REGEXP CONVERT(0x",from);
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-text-key");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);
            if(leafOverwrite)
            {
                var source=model.Tables.Single(table=>table.Source.Id=="2");
                var page=Assert.Single(source.Pages);
                var import=ImportRenderer.Service(model,source,page);
                Assert.Contains("ApplyTextParent(Scope201(actor, request.ParentId",import);
                Assert.Contains("\"place_id\",key!,businessKey:true).ForUpdate()",import);
                Assert.Contains("PathByKeyAsync(1,SharedR1ParentKey201(request.ParentId).ToString(CultureInfo.InvariantCulture)",import);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if(!logicalTarget&&globalMode!=0)
                await ExerciseParser(assembly,textKeys:true,sparse:redundant==0,parentColumn:parentColumn,globalLevel:globalLevel,legacyWhitespace:legacyWhitespace);
            if(globalMode==0)
            {
                var service=assembly.GetType(model.Namespace+".Generated.Services.PathexcelSourceService",true)!;
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            }
            if(redundant==1&&parentColumn=="country_id"&&importMode=="OnlyNew")
            {
                var probe=NonRedundantApplicationFixture.Start("node",directory);
                probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"CrossTableTextParentVueProbe.mjs"));
                probe.ArgumentList.Add(Path.Combine(directory,"generated/frontend/pages/yzp/pathexcel_source-detail-201.vue"));
                await NonRedundantApplicationFixture.RunAsync(probe);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>仅显式全局层免项目匹配。全局唯一约束必须只包含业务键。</summary>
    private static void PublishGlobalTextLevel(MetadataCatalog catalog,int level,int mode)
    {
        var id=(level+3).ToString();
        var target=catalog.ConfigTables.Single(table=>table.Id==id);
        target.IsRongyu=mode;
        target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigPages.Single(page=>page.ConfigTableId==id).WhereSql="status=1";
        var indexId="business_index_"+id;
        catalog.ConfigIndexColumns.RemoveAll(column=>column.GetProperty("configIndexId").GetString()==indexId&&
            column.GetProperty("configColumnId").GetString()!="business_"+id);
        if(level==2)catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId==id&&column.ColumnName=="yz_project_id");
    }

    /// <summary>真实私有解析器在原DatabaseSession事务中运行；按父/项目/状态过滤，不返回预设成功ID。</summary>
    private static async Task ExerciseParser(Assembly assembly,bool businessKeys=false,bool textKeys=false,bool sparse=false,
        string? parentColumn=null,int globalLevel=-1,bool ordinalNames=false,bool int32BusinessKeys=false,bool legacyWhitespace=false)
    {
        DatabaseSession? currentSession=null;var transport=new TrustedSecurityMemoryProvider();var rows=new Dictionary<Type,List<object>>();var reads=new List<string>();
        object Select(Type type)
        {
            var predicates=new List<Func<object,bool>>();var take=int.MaxValue;object query=null!;
            query=Proxy(typeof(ISelect<>).MakeGenericType(type),(method,args)=>{
                args??=[];
                if(method.Name=="Where")
                {
                    var expression=args!.OfType<LambdaExpression>().SingleOrDefault();
                    if(ordinalNames&&expression?.Body is BinaryExpression
                        {NodeType:ExpressionType.Equal,Left:MemberExpression {Member.Name:"Name"},Right:{Type:var labelType} value}&&labelType==typeof(string))
                    {
                        // 模拟此处的 MySQL 默认不区分大小写排序规则，固定字节查询仍走下面的同名校验。
                        var expected=Expression.Lambda<Func<string?>>(value).Compile()();
                        predicates.Add(row=>StringComparer.OrdinalIgnoreCase.Equals((string?)type.GetProperty("Name")!.GetValue(row),expected));
                    }
                    else if(expression is not null){var predicate=expression.Compile();predicates.Add(row=>(bool)predicate.DynamicInvoke(row)!);}
                    else
                    {
                        // 仅解释本夹具实际发布的单一status等式；未知SQL必须失败，不能静默忽略范围。
                        var sql=Assert.IsType<string>(args[0]);
                        if(textKeys&&sql.StartsWith("EXISTS (",StringComparison.Ordinal))
                        {
                            Assert.StartsWith("EXISTS (SELECT 1 FROM `pathexcel_",sql);
                            Assert.Contains("BINARY ",sql);
                            Assert.Contains("REGEXP CONVERT(0x",sql);
                            Assert.Contains("`a`.`"+parentColumn+"`",sql);
                            reads.Add("published-parent");
                            return query;
                        }
                        if(sql.StartsWith("BINARY ",StringComparison.Ordinal))
                        {
                            var bound=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(args[1]);
                            var prefix=Regex.Match(sql,@"^BINARY \x60([a-z_]+)\x60 IN \((BINARY @[A-Za-z0-9_]+)(,BINARY @[A-Za-z0-9_]+)*\)$");
                            if(!prefix.Success)prefix=Regex.Match(sql,@"^BINARY \(\x60a\x60\.\x60([a-z_]+)\x60\)=BINARY @[A-Za-z0-9_]+$");
                            Assert.True(prefix.Success,sql);
                            var property=string.Concat(prefix.Groups[1].Value.Split('_').Select(part=>char.ToUpperInvariant(part[0])+part[1..]));
                            var member=type.GetProperty(property)!;
                            var values=bound.Values.Select(value=>Assert.IsType<string>(value)).ToHashSet(StringComparer.Ordinal);
                            predicates.Add(row=>member.GetValue(row) is string key&&values.Contains(key));
                            reads.Add("binary:"+property);
                            return query;
                        }
                        var match=Regex.Match(sql,@"^\(*\s*\x60status\x60\s*=\s*@([A-Za-z0-9_]+)\s*\)*$");
                        Assert.True(match.Success,"离线解析器不支持该固定条件SQL");var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(args[1]);Assert.Single(parameters);
                        var expected=Convert.ToInt32(parameters[match.Groups[1].Value],System.Globalization.CultureInfo.InvariantCulture);Assert.Equal(1,expected);
                        predicates.Add(row=>Convert.ToInt32(type.GetProperty("Status")!.GetValue(row),System.Globalization.CultureInfo.InvariantCulture)==expected);reads.Add("scope:status");
                    }
                    return query;
                }
                if(method.Name=="Limit"){take=(int)args![0]!;return query;}
                if(method.Name=="ForUpdate"){Assert.NotNull(currentSession?.CurrentTransaction);reads.Add("lock:"+type.Name);}
                var filtered=rows.GetValueOrDefault(type,[]).Where(row=>predicates.All(predicate=>predicate(row))).Take(take).ToArray();
                if(method.Name=="ToListAsync")
                {var projection=args!.OfType<LambdaExpression>().SingleOrDefault();var output=projection?.ReturnType??type;var list=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(output))!;foreach(var row in filtered)list.Add(projection is null?row:projection.Compile().DynamicInvoke(row));return TaskValue(list.GetType(),list);}
                if(method.Name=="FirstAsync")
                {var projection=args!.OfType<LambdaExpression>().SingleOrDefault();var row=filtered.FirstOrDefault();return TaskValue(projection?.ReturnType??type,row is null||projection is null?row:projection.Compile().DynamicInvoke(row));}
                return query;
            });return query;
        }
        var orm=(IFreeSql)Proxy(typeof(IFreeSql),(method,args)=>method.Name=="Select"?Select(method.GetGenericArguments()[0]):throw new InvalidOperationException("解析测试禁止写ORM或联网"));
        var provider=new ExcelSnapshotTransport(transport,orm);using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline"},orm,provider);currentSession=session;
        var actor=new RuntimeActor(901,"路径解析",false,"9007199254740993","1");var authorization=new ImportOnly(actor,textKeys);
        var mapper=Activator.CreateInstance(assembly.GetType("Example.PathExcel.Generated.Mappers.PathexcelSourceMapper")!,session)!;
        var type=assembly.GetType("Example.PathExcel.Generated.Services.PathexcelSourceService")!;
        var service=Activator.CreateInstance(type,session,mapper,new SnowflakeIdGenerator(949),Array.Empty<Metarill.Core.Persistence.IRecordMutationObserver>(),Array.Empty<Metarill.Core.Persistence.IRecordMutationGuard>(),authorization)!;
        if(ordinalNames)
        {
            Add("Country",11,"North");
            Add("Country",12,"north");
            Assert.Equal("11",Text((await Parse(new Dictionary<string,object?>{{"级联","North//"}}))["countryId"]));
            Assert.Equal("12",Text((await Parse(new Dictionary<string,object?>{{"级联","north"}}))["countryId"]));
            Add("Country",14,"\u00a0");
            Assert.Equal("14",Text((await Parse(new Dictionary<string,object?>{{"级联","\u00a0"}}))["countryId"]));
            Assert.Equal("14",Text((await Parse(new Dictionary<string,object?>{{"级联",null},{"祖先ID","\u00a0"}}))["countryId"]));
            AddSource(101,"原大小写",11,null,null);
            AddSource(102,"原不换行空格",14,null,null);
            var result=await (Task<PageExportRequest>)type.GetMethod("Export201Async")!.Invoke(service,[new PageRequest(),actor,100,CancellationToken.None])!;
            var pathIndex=result.Headers.ToList().IndexOf("级联");
            Assert.Equal(new[]{"North//","\u00a0//"},result.Rows.Select(row=>row[pathIndex]?.ToString()).Order(StringComparer.Ordinal));
            Add("Country",13,"North");
            await Assert.ThrowsAsync<PageImportException>(()=>Parse(new Dictionary<string,object?>{{"级联","North//"}}));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>(Task<PageExportRequest>)type.GetMethod("Export201Async")!
                .Invoke(service,[new PageRequest(),actor,100,CancellationToken.None])!);
            Assert.Contains("binary:Name",reads);
            return;
        }
        if(textKeys){await ExerciseTextPath();return;}
        Add("Country",11,"国甲");Add("Country",12,"国乙");Add("Area",21,"区甲","PathexcelCountryId",11);Add("Area",22,"区乙","PathexcelCountryId",12);Add("Place",31,"城市甲","PathexcelAreaId",21);Add("Place",32,"城市乙","PathexcelAreaId",22);
        Add("Country",14,"国甲",status:0);Add("Country",15,"国甲",project:2);Add("Country",16,"国甲",deleted:true);
        Add("Place",34,"9007199254740993","PathexcelAreaId",21);
        var numeric=await Parse(new Dictionary<string,object?>{{"级联",9007199254740993L}});Assert.Equal("34",Text(numeric["placeId"]));
        foreach(var item in new[]{("国甲/区甲/城市甲","11","21","31"),("国甲//","11",null,null),("国甲/区甲/","11","21",null),("城市甲","11","21","31"),("国甲/区甲","11","21",null)})
        {
            var values=await Parse(new Dictionary<string,object?>{{"名称","样本"},{"级联",item.Item1}});
            Assert.Equal(item.Item2,Text(values["countryId"]));Assert.Equal(item.Item3,Text(values["areaId"]));Assert.Equal(item.Item4,Text(values["placeId"]));
        }
        // 关联上级列使用原导出的名称，物理 ID 只在解析结果中断言。
        var clear=await Parse(new Dictionary<string,object?>{{"级联",null},{"祖先ID","国甲"}});Assert.Equal("11",Text(clear["countryId"]));Assert.Null(Text(clear["placeId"]));
        foreach(var reverse in new[]{false,true})
        {
            var entries=new[]{new KeyValuePair<string,object?>("祖先ID","国乙"),new("级联","国甲//")};
            await Assert.ThrowsAsync<PageImportException>(()=>Parse((reverse?entries.Reverse():entries).ToDictionary(pair=>pair.Key,pair=>pair.Value)));
        }
        await Assert.ThrowsAsync<PageImportException>(()=>Parse(new Dictionary<string,object?>{{"级联","国甲/区乙/城市乙"}}));
        await Assert.ThrowsAsync<PageImportException>(()=>Parse(new Dictionary<string,object?>{{"级联","国甲//"}},"202","12"));
        Assert.Equal("12",Text((await Parse(new Dictionary<string,object?>{{"级联",null}},"202","12"))["countryId"]));
        Assert.Equal("12",Text((await Parse(new Dictionary<string,object?>{{"级联","国乙//"}},"202","12"))["countryId"]));
        await Assert.ThrowsAsync<PageImportException>(()=>Parse(new Dictionary<string,object?>{{"祖先ID","国乙"},{"级联","国乙//"}},"202","12"));
        var locksBeforeExport=reads.Count(value=>value.StartsWith("lock:",StringComparison.Ordinal));
        AddSource(101,"根",11,null,null);AddSource(102,"中",11,21,null);AddSource(103,"叶",11,21,31);
        var exported=await (Task<PageExportRequest>)type.GetMethod("Export201Async")!.Invoke(service,[new PageRequest(),actor,100,CancellationToken.None])!;
        var names=exported.Headers.ToList().IndexOf("名称");var paths=exported.Headers.ToList().IndexOf("级联");Assert.True(names>=0&&paths>=0);
        var cells=exported.Rows.ToDictionary(row=>row[names]!.ToString()!,row=>row[paths]?.ToString());
        Assert.Equal("国甲//",cells["根"]);Assert.Equal("国甲/区甲/",cells["中"]);Assert.Equal("国甲/区甲/城市甲",cells["叶"]);Assert.Equal(1,provider.Snapshots);Assert.Equal(locksBeforeExport,reads.Count(value=>value.StartsWith("lock:",StringComparison.Ordinal)));
        Add("Place",33,"国甲","PathexcelAreaId",21);
        await Assert.ThrowsAsync<PageImportException>(()=>Parse(new Dictionary<string,object?>{{"级联","国甲"}}));
        Assert.Equal("11",Text((await Parse(new Dictionary<string,object?>{{"级联","国甲//"}}))["countryId"]));
        Add("Country",13,"国甲");await Assert.ThrowsAsync<PageImportException>(()=>Parse(new Dictionary<string,object?>{{"级联","国甲//"}}));
        Assert.Contains("scope:status",reads);Assert.Contains(reads,value=>value.StartsWith("lock:",StringComparison.Ordinal));Assert.Empty(transport.Commands);Assert.Equal(7,transport.Rollbacks);
        if(businessKeys)
        {
            var largeKey = int32BusinessKeys ? int.MaxValue : 9_007_199_254_740_995L;
            Add("Country",largeKey,"高位业务键");
            Assert.Equal(largeKey.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Text((await Parse(new Dictionary<string,object?>{{"级联","高位业务键//"}}))["countryId"]));
        }
        return;

        async Task ExerciseTextPath()
        {
            var rootKey=legacyWhitespace?"\u00a0":"001";
            var leafKey=legacyWhitespace?"\u202f":"Leaf-A";
            Add("Country",11,"国甲",key:rootKey);
            Add("Country",12,"国乙",key:"A-01");
            Add("Country",13,"外部",project:2,key:"outside");
            Add("Area",21,"区甲","PathexcelCountryId",rootKey);
            Add("Area",22,"区乙","PathexcelCountryId","A-01");
            Add("Place",31,"城甲","PathexcelAreaId",21,key:leafKey);
            Add("Place",32,"城乙","PathexcelAreaId",22,key:"Leaf-B");
            if(globalLevel==0)
            {
                Add("Country",14,"关闭",status:0,project:2,key:"closed");
                var roots=new CascadeTreeOptionsRequest{LevelKey="country",SelectedPath=JsonSerializer.SerializeToElement(new{})};
                var available=await (Task<IReadOnlyList<CrossTableOption>>)type.GetMethod("CrossOptions201_25Async")!.Invoke(service,[roots,actor,CancellationToken.None])!;
                Assert.Contains(available,item=>item.Id=="outside");
                Assert.DoesNotContain(available,item=>item.Id=="closed");
            }
            var leafRequest=new CascadeTreePathRequest{LeafId=JsonSerializer.SerializeToElement(leafKey)};
            var pathMethod=type.GetMethod("CrossPath201_25Async")!;
            var path=await (Task<CrossTablePath>)pathMethod.Invoke(service,[leafRequest,actor,CancellationToken.None])!;
            Assert.Equal(new[]{rootKey,"21",leafKey},path.Path.Select(node=>node.Id));
            var wrongCase=new CascadeTreePathRequest{LeafId=JsonSerializer.SerializeToElement("leaf-a")};
            await Assert.ThrowsAsync<InvalidOperationException>(()=>(Task<CrossTablePath>)pathMethod.Invoke(service,[wrongCase,actor,CancellationToken.None])!);
            var optionsRequest=new CascadeTreeOptionsRequest{LevelKey="地区-二",SelectedPath=JsonSerializer.SerializeToElement(new{countryId=rootKey})};
            var options=await (Task<IReadOnlyList<CrossTableOption>>)type.GetMethod("CrossOptions201_25Async")!.Invoke(service,[optionsRequest,actor,CancellationToken.None])!;
            Assert.Equal("21",Assert.Single(options).Id);
            var parentKey=parentColumn switch{"country_id"=>rootKey,"area_id"=>"21","place_id"=>leafKey,_=>null};
            if(parentKey is not null)
            {
                await ValidateParent(parentKey);
                if(parentColumn=="area_id")await Assert.ThrowsAsync<ArgumentException>(()=>ValidateParent("021"));
                else await Assert.ThrowsAsync<InvalidOperationException>(()=>ValidateParent(parentColumn=="country_id"?"1":"leaf-a"));

                if(sparse)
                {
                    var filterMethod=type.GetMethod("ReadFilters201",BindingFlags.Static|BindingFlags.NonPublic)!;
                    var filters=Assert.IsAssignableFrom<IReadOnlyList<Metarill.Data.Queries.FixedReadFilter>>(
                        filterMethod.Invoke(null,[new PageRequest{ParentId=parentKey},actor]));
                    var parentFilter=Assert.Single(filters,item=>item.Field==parentColumn);
                    if(parentColumn!="area_id")Assert.Equal(parentKey,Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<string>>(parentFilter.Value)));
                    else Assert.Equal(21L,parentFilter.Value);
                }
            }
            if(parentColumn!="place_id")
            {
                var parsed=await Parse(new Dictionary<string,object?>{{"级联","国甲/区甲/城甲"}},parent:parentKey);
                Assert.Equal(rootKey,Text(parsed["countryId"]));
                Assert.Equal(leafKey,Text(parsed["placeId"]));
                await Assert.ThrowsAsync<PageImportException>(()=>Parse(new Dictionary<string,object?>{{"级联","国甲/区乙/城乙"}},parent:parentKey));
                if(parentColumn is null or "country_id")
                {
                    var rootOnly=await Parse(new Dictionary<string,object?>{{"级联","国甲//"}},parent:parentKey);
                    Assert.Equal(rootKey,Text(rootOnly["countryId"]));
                    Assert.Null(Text(rootOnly["placeId"]));
                }
                if(parentKey is not null)
                    await Assert.ThrowsAsync<PageImportException>(()=>Parse(new Dictionary<string,object?>{{"级联","国乙/区乙/城乙"}},parent:parentKey));
            }

            async Task ValidateParent(string parent)=>await session.InTransactionAsync(async()=>
            {
                var method=type.GetMethod("ValidateParents201Async",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var extra=method.GetParameters().Skip(3).Select(parameter=>(object?)true);
                await (Task)method.Invoke(service,new object?[]{parent,actor,CancellationToken.None}.Concat(extra).ToArray())!;
                return true;
            });
            var entity=AddSource(101,"叶记录","A-01",22,leafKey);
            var normalize=type.GetMethod("NormalizeCross201_25Async",BindingFlags.Instance|BindingFlags.NonPublic)!;
            await session.InTransactionAsync(async()=>
            {
                await (Task)normalize.Invoke(service,[entity,actor,new HashSet<string>{"place_id"},CancellationToken.None,false])!;
                return true;
            });
            Assert.Equal(rootKey,entity.GetType().GetProperty("CountryId")!.GetValue(entity));
            Assert.Equal("21",Convert.ToString(entity.GetType().GetProperty("AreaId")!.GetValue(entity),System.Globalization.CultureInfo.InvariantCulture));
            if(sparse)
            {
                var pack=type.GetMethod("PackCross201_25",BindingFlags.Static|BindingFlags.NonPublic)!;
                var hydrate=type.GetMethod("HydrateStoredCross201_25Async",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var fields=new HashSet<string>{"place_id"};
                pack.Invoke(null,[entity,fields]);
                Assert.Null(entity.GetType().GetProperty("CountryId")!.GetValue(entity));
                Assert.Null(entity.GetType().GetProperty("AreaId")!.GetValue(entity));
                Assert.Equal(leafKey,entity.GetType().GetProperty("PlaceId")!.GetValue(entity));
                await session.InTransactionAsync(async()=>
                {
                    await (Task)hydrate.Invoke(service,[entity,actor,CancellationToken.None])!;
                    return true;
                });
                Assert.Equal(rootKey,entity.GetType().GetProperty("CountryId")!.GetValue(entity));
                Assert.Equal(21L,entity.GetType().GetProperty("AreaId")!.GetValue(entity));
                var middle=AddSource(102,"只到区",rootKey,21,null);
                pack.Invoke(null,[middle,new HashSet<string>{"area_id"}]);
                Assert.Null(middle.GetType().GetProperty("CountryId")!.GetValue(middle));
                Assert.Equal(21L,middle.GetType().GetProperty("AreaId")!.GetValue(middle));
                Assert.Null(middle.GetType().GetProperty("PlaceId")!.GetValue(middle));
                Assert.Empty(transport.Commands);
                return;
            }
            if(parentKey is not null)AddSource(103,"另一个父范围","A-01",22,"Leaf-B");
            var exported=await (Task<PageExportRequest>)type.GetMethod("Export201Async")!.Invoke(service,[new PageRequest{ParentId=parentKey},actor,100,CancellationToken.None])!;
            Assert.Equal("国甲/区甲/城甲",Assert.Single(exported.Rows)[exported.Headers.ToList().IndexOf("级联")]);
            if(parentKey is not null)Assert.Contains("published-parent",reads);
            var filter=new PageRequest{ParentId=parentKey,Filters=new(){{"placeId",JsonSerializer.SerializeToElement(new{placeId=leafKey})}}};
            var matching=await (Task<PageExportRequest>)type.GetMethod("Export201Async")!.Invoke(service,[filter,actor,100,CancellationToken.None])!;
            Assert.Equal("国甲/区甲/城甲",Assert.Single(matching.Rows)[matching.Headers.ToList().IndexOf("级联")]);
            filter.Filters["placeId"]=JsonSerializer.SerializeToElement(new{placeId="leaf-a"});
            var filtered=await (Task<PageExportRequest>)type.GetMethod("Export201Async")!.Invoke(service,[filter,actor,100,CancellationToken.None])!;
            Assert.Empty(filtered.Rows);
            Assert.Contains("binary:PlaceId",reads);
            Assert.Contains("binary:BusinessKey",reads);
            Assert.Contains("binary:PathexcelCountryId",reads);
            if(legacyWhitespace)
            {
                AddSource(104,"只选国家",rootKey,null,"\u001f");
                var partial=await (Task<PageExportRequest>)type.GetMethod("Export201Async")!
                    .Invoke(service,[new PageRequest{ParentId=parentKey},actor,100,CancellationToken.None])!;
                Assert.Equal(2,partial.Rows.Count);
                Assert.Contains(partial.Rows,row=>Equals(row[partial.Headers.ToList().IndexOf("级联")],"国甲//"));
                var restored=await Parse(new Dictionary<string,object?>{{"级联","国甲//"}},parent:parentKey);
                Assert.Equal(rootKey,Text(restored["countryId"]));
                Assert.Null(Text(restored["placeId"]));

                AddSource(105,"缺少地区",rootKey,null,leafKey);
                var broken=await Assert.ThrowsAsync<InvalidOperationException>(()=>(Task<PageExportRequest>)type.GetMethod("Export201Async")!
                    .Invoke(service,[new PageRequest{ParentId=parentKey},actor,100,CancellationToken.None])!);
                Assert.Contains("空洞",broken.Message);
            }
            Assert.Empty(transport.Commands);
        }

        void Add(string name,long id,string label,string? parent=null,object? parentId=null,int status=1,long project=9007199254740993,bool deleted=false,string? key=null)
        {
            var entityType=assembly.GetType("Example.PathExcel.Generated.Entities.Pathexcel"+name)!;var row=Activator.CreateInstance(entityType)!;
            void Set(string field,object? value){var property=entityType.GetProperty(field)!;var destination=Nullable.GetUnderlyingType(property.PropertyType)??property.PropertyType;property.SetValue(row,value is null?null:Convert.ChangeType(value,destination,System.Globalization.CultureInfo.InvariantCulture));}
            Set("Id",businessKeys?9_007_199_254_740_990L+id:id);if(businessKeys||key is not null)Set("BusinessKey",key is not null?key:id);Set("Name",label);if(entityType.GetProperty("YzProjectId") is not null)Set("YzProjectId",project);Set("Status",status);if(deleted)Set("DeleteNo",DateTime.UtcNow);if(parent is not null)Set(parent,parentId);
            if(!rows.TryGetValue(entityType,out var data))rows[entityType]=data=[];data.Add(row);
        }
        object AddSource(long id,string name,object country,object? area,object? place)
        {
            var entityType=assembly.GetType("Example.PathExcel.Generated.Entities.PathexcelSource")!;var row=Activator.CreateInstance(entityType)!;
            foreach(var (field,value) in new (string,object?)[]{("Id",id),("Name",name),("YzProjectId",9007199254740993L),("Status",1),("CountryId",country),("AreaId",area),("PlaceId",place)})
            {var property=entityType.GetProperty(field)!;var destination=Nullable.GetUnderlyingType(property.PropertyType)??property.PropertyType;property.SetValue(row,value is null?null:Convert.ChangeType(value,destination,System.Globalization.CultureInfo.InvariantCulture));}
            if(!rows.TryGetValue(entityType,out var data))rows[entityType]=data=[];data.Add(row);return row;
        }
        async Task<Dictionary<string,JsonElement>> Parse(Dictionary<string,object?> row,string page="201",string? parent=null)
        {
            return await session.InTransactionAsync(async()=>{
                Task task;
                var parameters=new List<object?>{JsonSerializer.SerializeToElement(row),parent,actor};
                var method=type.GetMethod("ParseImport"+page+"Async",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var signature=method.GetParameters();
                // 与原追加入口保持一致：联动解析接收空的历史行，并解析完整数据行。
                if(signature.Any(parameter=>parameter.Name=="existing"))
                {
                    parameters.Add(null);
                    parameters.Add(false);
                }
                if(signature.Any(parameter=>parameter.Name=="readFixedCrossParent"))
                    parameters.Add((Func<Task<IReadOnlyDictionary<string,JsonElement>>>)ReadFixedParent);
                parameters.Add(CancellationToken.None);
                try{task=(Task)method.Invoke(service,parameters.ToArray())!;}
                catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
                await task;return (Dictionary<string,JsonElement>)task.GetType().GetProperty("Result")!.GetValue(task)!;
            });

            async Task<IReadOnlyDictionary<string,JsonElement>> ReadFixedParent()
            {
                var factory=type.GetMethod("CrossReader"+page+"_25",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var reader=(CrossTableReader)factory.Invoke(service,[actor,true,false])!;
                var depth=parentColumn switch{"area_id"=>1,"place_id"=>2,_=>0};
                var path=await reader.PathByKeyAsync(depth,parent);
                var slots=new[]{"countryId","areaId","placeId"};
                return path.Path.Select((node,index)=>(Slot:slots[index],Value:JsonSerializer.SerializeToElement(node.Id)))
                    .ToDictionary(item=>item.Slot,item=>item.Value,StringComparer.Ordinal);
            }
        }
    }
    /// <summary>只记录生成导出是否请求适配器快照，内部ADO仍为离线传输，不证明MySQL隔离或锁。</summary>
    private sealed class ExcelSnapshotTransport(TrustedSecurityMemoryProvider inner,IFreeSql orm):IDatabaseProvider
    {
        internal int Snapshots;
        public string Name=>"mysql";
        public DatabaseCapabilities Capabilities=>inner.Capabilities;
        public void Validate(DatabaseOptions options)=>inner.Validate(options);
        public IFreeSql CreateOrm(DatabaseOptions options)=>orm;
        public DbConnection CreateConnection(DatabaseOptions options)=>inner.CreateConnection(options);
        public string QuoteIdentifier(string identifier)=>inner.QuoteIdentifier(identifier);
        public string ParameterPlaceholder(string name)=>inner.ParameterPlaceholder(name);
        public string BuildSelectForUpdate(string sql)=>inner.BuildSelectForUpdate(sql);
        public ValueTask<DbTransaction> BeginReadSnapshotAsync(DbConnection connection,CancellationToken token=default)
        {Snapshots++;return connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,token);}
        public Task EnsureReadSnapshotAsync(DbTransaction transaction,CancellationToken token=default)=>throw new InvalidOperationException("离线替身不证明嵌套快照");
    }
    /// <summary>统一读取离线回执中的null与精确整数文本。</summary>
    private static string? Text(JsonElement value)=>value.ValueKind==JsonValueKind.Null?null:value.ToString();
    /// <summary>按真实泛型结果构造异步传输，不替代业务方法。</summary>
    private static object TaskValue(Type type,object? value)=>typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null,[value])!;
    /// <summary>仅代理数据库传输接口；业务与生成表达式仍实际执行。</summary>
    private static object Proxy(Type type,Func<MethodInfo,object?[]?,object?> action){var proxy=DispatchProxy.Create(type,typeof(GeneratedMutationGuardRun.CallProxy));((GeneratedMutationGuardRun.CallProxy)proxy).Action=action;return proxy;}
    /// <summary>导入不借用普通CRUD或目标list权；解析器之外的来源授权由公共入口单独验收。</summary>
    private sealed class ImportOnly(RuntimeActor actor,bool permitList):IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string page,string operation)
        {
            if(!permitList||operation!="list"||page is not("201" or "301" or "401" or "501"))
                throw new UnauthorizedAccessException("解析不能增加页面list要求");
        }
    }
}
