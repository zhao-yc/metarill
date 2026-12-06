using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Cascades;
using Metarill.Core.Contracts;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>完整路径Excel协议与实际生成编译，不使用ID或同名叶子捷径。</summary>
public sealed class CascadeTreeExcelTests
{
    /// <summary>多字符分隔符和数字名称按原格式反查，重复层级明确拒绝。</summary>
    [Fact]
    public async Task Full_path_resolves_unique_levels_and_numeric_names_without_id_fallback()
    {
        var nodes=new[]{new CascadeTreeNode(9007199254740993,"1234",null),new(2,"叶/区","9007199254740993"),new(3,"另一根",null),new(4,"叶/区","3")};
        Task<IReadOnlyList<CascadeTreeNode>> Find(string name,long? parent,CancellationToken ct)=>Task.FromResult<IReadOnlyList<CascadeTreeNode>>(nodes.Where(node=>node.Name==name&&node.ParentId==parent?.ToString()).ToArray());
        Assert.Equal(2,await CascadeTreeExcelPath.ResolveAsync("1234 > 叶/区"," > ",Find));Assert.Equal(4,await CascadeTreeExcelPath.ResolveAsync("另一根 > 叶/区"," > ",Find));
        await Assert.ThrowsAsync<PageImportException>(()=>CascadeTreeExcelPath.ResolveAsync("叶/区"," > ",Find));
        await Assert.ThrowsAsync<PageImportException>(()=>CascadeTreeExcelPath.ResolveAsync("1234"," > ",(_,_,_)=>Task.FromResult<IReadOnlyList<CascadeTreeNode>>([nodes[0],nodes[2]])));
        var path=new CascadeTreePath([new("9007199254740993","1234"),new("2","叶/区")],"不可信预计算值");Assert.Equal("1234 > 叶/区",CascadeTreeExcelPath.Format(path," > "));
        Assert.Throws<InvalidOperationException>(()=>CascadeTreeExcelPath.Format(path,"/"));Assert.Throws<InvalidOperationException>(()=>CascadeTreeExcelPath.Format(null,"/"));
        Assert.Throws<InvalidOperationException>(()=>CascadeTreeExcelPath.Format(new([new("1"," 空白 ")],""),"/"));
    }
    /// <summary>重叠分隔符不能让 Excel 路径落到另一棵树。整数键和文本键在查询前执行同样的校验。</summary>
    [Fact]
    public async Task Overlapping_self_tree_separator_rejects_two_paths_before_lookup()
    {
        const string joiner = ">>";
        const string ambiguous = "根甲>>>叶";
        var left = new CascadeTreePath([new("1", "根甲"), new("2", ">叶")], ambiguous);
        var right = new CascadeTreePath([new("3", "根甲>"), new("4", "叶")], ambiguous);
        var nodes = new CascadeTreeNode[] { new(1, "根甲", null), new(2, ">叶", "1"), new(3, "根甲>", null), new(4, "叶", "3"), new(5, ">", null) };
        var lookups = 0;
        Task<IReadOnlyList<CascadeTreeNode>> Find(string name, long? parent, CancellationToken token)
        {
            lookups++;
            return Task.FromResult<IReadOnlyList<CascadeTreeNode>>(nodes.Where(node => node.Name == name && node.ParentId == parent?.ToString()).ToArray());
        }
        Task<IReadOnlyList<TextCascadeTreeNode>> FindText(string name, string? parent, CancellationToken token)
        {
            lookups++;
            return Task.FromResult<IReadOnlyList<TextCascadeTreeNode>>(nodes.Where(node => node.Name == name && node.ParentId == parent)
                .Select(node => new TextCascadeTreeNode(node.Id.ToString(), node.Id, node.Name, node.ParentId)).ToArray());
        }

        await Assert.ThrowsAsync<PageImportException>(() => CascadeTreeExcelPath.ResolveAsync(ambiguous, joiner, Find));
        await Assert.ThrowsAsync<PageImportException>(() => CascadeTreeExcelPath.ResolveTextAsync(ambiguous, joiner, FindText));
        Assert.Equal(0, lookups);
        Assert.Throws<InvalidOperationException>(() => CascadeTreeExcelPath.Format(left, joiner));
        Assert.Throws<InvalidOperationException>(() => CascadeTreeExcelPath.Format(right, joiner));

        Assert.Equal(4, await CascadeTreeExcelPath.ResolveAsync(" >> 根甲> >> 叶 >> ", joiner, Find));
        Assert.Equal("2", await CascadeTreeExcelPath.ResolveTextAsync("根甲 > >叶", " > ", FindText));
        Assert.Equal(5, await CascadeTreeExcelPath.ResolveAsync(">>>", joiner, Find));
    }

    /// <summary>只读导出必须拒绝同父同名路径，并允许不同父节点下的相同名称。</summary>
    [Theory]
    [InlineData("list", true, false)]
    [InlineData("edit", false, true)]
    [InlineData("list", true, false, true)]
    [InlineData("edit", true, true, true)]
    public async Task Self_tree_export_requires_its_path_to_restore_the_same_node(string mode, bool imports, bool textKey,
        bool overlappingSeparator = false)
    {
        const string ns = "Example.TreeExcelRoundTrip";
        var catalog = Catalog("roundtree", textKey ? "string" : "int64", textKey ? "string" : "int64");
        var page = catalog.ConfigPages.Single(page => page.Id == "201");
        page.IsExport = 1;
        page.IsImport = imports ? 1 : 0;
        page.Extra["exportMethod"] = JsonSerializer.SerializeToElement(mode);
        var field = catalog.ConfigColumns.Single(column => column.Id == "25");
        var separator = overlappingSeparator ? ">>" : "/";
        if (overlappingSeparator)
        {
            var definition = JsonNode.Parse(field.ControlDetail)!.AsObject();
            definition["displayJoiner"] = separator;
            field.ControlDetail = definition.ToJsonString();
        }
        if (textKey)
        {
            field.ControlDetail = field.ControlDetail.Replace("\"idField\":\"id\"", "\"idField\":\"node_key\"", StringComparison.Ordinal);
            catalog.ConfigColumns.Add(new() { Id = "38", ConfigTableId = "3", ColumnName = "node_key",
                LogicalType = "string", ColumnLength = "48", IsDbNotNull = 1 });
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new { id = "71", configTableId = "3",
                indexName = "uq_tree_roundtrip_key", isUnique = 1, isEnabled = 1 }));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new { id = "711", configIndexId = "71",
                configColumnId = "38", sortNo = 1 }));
        }
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-self-tree-roundtrip");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var runtime = new SharedExcelReadTransport(assembly, ns, "RoundtreeSource", mysqlDialect: true);
            var project = catalog.YzProjectId;
            runtime.Add("RoundtreeSource", new Dictionary<string, object?> { ["Id"] = 101L, ["Name"] = "来源",
                ["YzProjectId"] = project, ["TreeId"] = textKey ? "Leaf-01" : 11L });
            Seed(1, "根甲", "Root-01", textKey ? " " : null);
            Seed(2, "根乙", "Root-02");
            Seed(11, "同名叶", "Leaf-01", textKey ? "Root-01" : 1L);
            Seed(21, "同名叶", "Leaf-02", textKey ? "Root-02" : 2L);
            Seed(13, "同名叶", "Hidden-01", textKey ? "Root-01" : 1L, status: 0);
            var file = await runtime.Export();
            Assert.Contains($"根甲{separator}同名叶", Assert.Single(file.Rows));
            Assert.Equal(0, runtime.ExportLockCount);
            if (overlappingSeparator)
            {
                using var overwrite = new SharedExcelReadTransport(assembly, ns, "RoundtreeSource", pageId: "202", mysqlDialect: true);
                overwrite.Add("RoundtreeSource", new Dictionary<string, object?> { ["Id"] = 101L, ["Name"] = "来源",
                    ["YzProjectId"] = project, ["TreeId"] = textKey ? "Leaf-01" : 11L });
                var input = new Dictionary<string, object?> { ["记录名"] = "来源", ["树路径"] = "根甲>>>同名叶" };
                Seed(14, ">同名叶", "Leaf-04", textKey ? "Root-01" : 1L);
                Seed(3, "根甲>", "Root-03");
                Seed(31, "同名叶", "Leaf-31", textKey ? "Root-03" : 3L);
                var readCount = runtime.ReadCalls.Count;
                await Assert.ThrowsAsync<PageImportException>(() => runtime.Import([input]));
                await Assert.ThrowsAsync<PageImportException>(() => overwrite.Import([input]));
                Assert.DoesNotContain(runtime.ReadCalls.Skip(readCount), call => call.Entity == "RoundtreeTree");
                Assert.DoesNotContain(overwrite.ReadCalls, call => call.Entity == "RoundtreeTree");

                // 实际导出记录指向重叠路径的左侧，原版反查恰好能够通过，仍必须拒绝生成歧义单元格。
                runtime.Add("RoundtreeSource", new Dictionary<string, object?> { ["Id"] = 102L, ["Name"] = "歧义来源",
                    ["YzProjectId"] = project, ["TreeId"] = textKey ? "Leaf-04" : 14L });
                var overlapError = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.Export());
                Assert.Contains("不能唯一还原原节点", overlapError.Message);
                return;
            }
            Seed(12, "同名叶", "Leaf-03", textKey ? "Root-01" : 1L);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.Export());
            Assert.Contains("不能唯一还原原节点", error.Message);
            Assert.Equal(0, runtime.ExportLockCount);

            void Seed(long id, string name, string key, object? parent = null, int status = 1)
            {
                var fields = new Dictionary<string, object?> { ["Id"] = id, ["Name"] = name,
                    ["YzProjectId"] = project, ["Status"] = status, ["ParentRoundtreeTreeId"] = parent };
                if (textKey) fields["NodeKey"] = key;
                runtime.Add("RoundtreeTree", fields);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>自树首列经名称路径解析后，按发布的文本业务键精确覆盖原记录。</summary>
    [Fact]
    public async Task Self_tree_first_column_matches_the_resolved_text_key_by_bytes()
    {
        const string application="Example.FirstTextTree";
        const string key="\u202f";
        var catalog=Catalog("firsttree","string","string");
        catalog.ConfigColumns.Single(column=>column.Id=="25").SortNo=-1;
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog,"3","25","string");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-self-tree-first-key");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),application);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var guard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
            using var runtime=new SharedExcelReadTransport(assembly,application,"FirsttreeSource",pageId:"202",guard:guard,mysqlDialect:true);
            runtime.Add("FirsttreeTree",new Dictionary<string,object?>
            {
                ["Id"]=11L,["YzProjectId"]=catalog.YzProjectId,["Name"]="根",["Status"]=1,["NodeBusinessKey"]=key
            });
            runtime.Add("FirsttreeSource",new Dictionary<string,object?>
            {
                ["Id"]=51L,["YzProjectId"]=catalog.YzProjectId,["Name"]="旧行",["TreeId"]=key
            });
            var stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([new(){["树路径"]="根",["记录名"]="更新"}]));
            Assert.Same(guard.Stop,stopped);
            Assert.Equal(51L,guard.Validation!.RecordId);
            Assert.Equal(Metarill.Core.Persistence.RecordMutationOperation.Update,guard.Validation.Operation);
            Assert.Contains("binary:TreeId",runtime.Reads);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>真实生成服务在数据库排序规则忽略大小写时，仍按原名称读取每级节点。</summary>
    [Theory]
    [InlineData(false, "list")]
    [InlineData(true, "edit")]
    public async Task Physical_self_tree_excel_matches_text_names_before_limiting_candidates(bool textKey, string exportMethod)
    {
        const string application = "Example.OrdinalSelfTree";
        var catalog = Catalog("ordinaltree", textKey ? "string" : "int64", textKey ? "string" : "int64");
        var page = catalog.ConfigPages.Single(page => page.Id == "201");
        page.IsExport = 1;
        page.Extra["exportMethod"] = JsonSerializer.SerializeToElement(exportMethod);
        if (textKey)
            NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog, "3", "25", "string");

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-self-tree-ordinal-label");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), application);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var runtime = new SharedExcelReadTransport(assembly, application, "OrdinaltreeSource") { CaseInsensitiveNameEquality = true };
            using var overwrite = new SharedExcelReadTransport(assembly, application, "OrdinaltreeSource", pageId: "202")
                { CaseInsensitiveNameEquality = true };
            Seed(1, "North", "Root-A", null);
            Seed(2, "north", "Root-B", null);
            Seed(11, "Cafe", "Leaf-A", textKey ? "Root-A" : 1L);
            Seed(12, "cafe", "Leaf-B", textKey ? "Root-A" : 1L);
            Seed(21, "Cafe", "Leaf-C", textKey ? "Root-B" : 2L);
            foreach (var transport in new[] { runtime, overwrite })
            {
                transport.Add("OrdinaltreeSource", new Dictionary<string, object?> { ["Id"] = 101L, ["Name"] = "来源",
                    ["YzProjectId"] = catalog.YzProjectId, ["TreeId"] = textKey ? "Leaf-A" : 11L });
                Assert.Equal(textKey ? "Leaf-A" : "11", (await transport.Parse(Row("North/Cafe")))["treeId"].ToString());
                Assert.Equal(textKey ? "Leaf-B" : "12", (await transport.Parse(Row("North/cafe")))["treeId"].ToString());
                Assert.Equal(textKey ? "Leaf-C" : "21", (await transport.Parse(Row("north/Cafe")))["treeId"].ToString());
                var error = await Assert.ThrowsAsync<PageImportException>(() => transport.Import([Row("north/CAFE")]));
                Assert.Equal(PageImportError.Relation, error.Code);
                Assert.Contains("binary:Name", transport.Reads);
            }
            var importLockCount = runtime.Reads.Count(read => read.StartsWith("lock:", StringComparison.Ordinal));
            Assert.Contains("North/Cafe", Assert.Single((await runtime.Export()).Rows));
            Assert.Equal(importLockCount, runtime.ExportLockCount);

            Seed(13, "Cafe", "Leaf-D", textKey ? "Root-A" : 1L);
            foreach (var transport in new[] { runtime, overwrite })
            {
                var error = await Assert.ThrowsAsync<PageImportException>(() => transport.Import([Row("North/Cafe")]));
                Assert.Equal(PageImportError.Relation, error.Code);
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.Export());

            static Dictionary<string, object?> Row(string path) => new() { ["记录名"] = "来源", ["树路径"] = path };
            void Seed(long id, string name, string key, object? parent)
            {
                var values = new Dictionary<string, object?> { ["Id"] = id, ["Name"] = name,
                    ["YzProjectId"] = catalog.YzProjectId, ["Status"] = 1, ["ParentOrdinaltreeTreeId"] = parent };
                if (textKey) values["NodeBusinessKey"] = key;
                runtime.Add("OrdinaltreeTree", values);
                overwrite.Add("OrdinaltreeTree", values);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>追加/覆盖均编译内部导入动作，普通写入继续检查目标list，不接受客户端动作选择。</summary>
    [Theory]
    [InlineData("string","string")]
    [InlineData("string","int64")]
    [InlineData("int64","string")]
    [InlineData("int64","int64")]
    public async Task Actual_generated_import_and_export_compile_for_all_id_types(string sourceType,string parentType)
    {
        var catalog=Catalog("excel",sourceType,parentType);var saved=JsonSerializer.Serialize(catalog);var boundary=Path.Combine(Path.GetTempPath(),"metarill-cascade-excel");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.CascadeExcel");var source=File.ReadAllText(Path.Combine(directory,"generated/Services/ExcelSourceService.g.cs"));Assert.Contains("ImportCascade201_25Async",source);Assert.Contains("ExcelCascadeTreeId(entity)",source);Assert.Contains("cascadeOperation != RecordMutationOperation.Import",source);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);Assert.NotNull(assembly.GetType("Example.CascadeExcel.Generated.Controllers.ExcelSourcePage201Controller"));Assert.Equal(saved,JsonSerializer.Serialize(catalog));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>原自树允许使用已声明的唯一业务键，业务行、候选和 XLSX 全部保留该键。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(1,"string",false)]
    [InlineData(0,"string",true)]
    [InlineData(1,"string",true)]
    [InlineData(0,"int64",false,true)]
    [InlineData(1,"string",true,true)]
    [InlineData(0,"int64",false,false,true)]
    [InlineData(1,"string",true,true,true)]
    [InlineData(0,"int64",false,false,false,true)]
    [InlineData(1,"string",false,true,false,true)]
    [InlineData(1,"string",false,false,false,true,true)]
    public async Task Ordinary_self_tree_uses_its_unique_business_node_key(
        int targetMode,string sourceType,bool textKey,bool keyAsName=false,bool legacyCase=false,bool int32Key=false,bool int32Parent=false)
    {
        const string ns="Example.TreeBusinessKey";
        var catalog=RedundantMultiNameCacheTests.Published(Catalog("businesskey",sourceType,textKey?"string":int32Parent?"int32":"int64"));
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=targetMode;
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="2"))page.Extra.Remove("type");
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId=="26"))
            field.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        var selection=catalog.ConfigColumns.Single(column=>column.Id=="25");
        selection.ControlDetail=selection.ControlDetail.Replace("\"idField\":\"id\"","\"idField\":\"node_key\"",StringComparison.Ordinal);
        catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
            ColumnName="node_key",LogicalType=textKey?"string":int32Key?"int32":"int64",ColumnLength="48",IsDbNotNull=1});
        if(keyAsName)
        {
            catalog.ConfigPageColumns.Add(new(){Id="30138",ConfigPageId="301",ConfigColumnId="38",IsEdit=1});
            UseBusinessKeyAsLabel(catalog);
        }
        catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id="71",configTableId="3",indexName="uq_tree_node_key",
            isUnique=1,isEnabled=1,yzProjectId=catalog.YzProjectId}));
        if(targetMode==0)catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="711",configIndexId="71",
            configColumnId="33",sortNo=10,yzProjectId=catalog.YzProjectId}));
        catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="712",configIndexId="71",configColumnId="38",
            sortNo=20,yzProjectId=catalog.YzProjectId}));

        if (legacyCase)
        {
            var definition = JsonNode.Parse(selection.ControlDetail)!;
            var tree = definition["selfTree"]!.AsObject();
            tree["idField"] = "Node_Key";
            tree["parentField"] = tree["parentField"]!.GetValue<string>().ToUpperInvariant();
            tree["nameField"] = keyAsName ? "NODE_KEY" : "NaMe";
            tree["orderBy"] = keyAsName ? "NODE_KEY asc" : "NaMe asc";
            selection.ControlDetail = definition.ToJsonString();
        }

        var model=GenerationModel.Create(catalog,ns);
        var owner=model.Tables.Single(table=>table.Source.Id=="2");
        var pageModel=owner.Pages.Single(page=>page.Source.Id=="201");
        var read=CascadeTreeReadCompilation.Resolve(model,owner,pageModel,owner.Columns.Single(column=>column.Source.Id=="25"));
        Assert.True(read.Definition is not null,read.Reason);
        if (keyAsName) Assert.Equal(read.Definition!.Key, read.Definition.Name);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-self-tree-business-key");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var service=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/BusinesskeySourceService.g.cs"));
            if(textKey)
            {
                Assert.Contains("TextCascadeTreeSql.Match",service);
                Assert.Contains(".Where(row=>row.Id>after)",service);
                Assert.Contains("FixedReadFilter.ForTextTree(\"tree_id\",ids)",service);
                Assert.Contains("CascadeTreeExcelPath.ResolveTextAsync",service);
                if (keyAsName) Assert.Contains("\"mt_tree_excel_name_201_25\",[text]", service);
            }
            else
            {
                Assert.Contains(int32Key?"Where(row=>row.NodeKey==(int)id)":"Where(row=>row.NodeKey==id)",service);
                Assert.Contains(int32Key?"row.NodeKey>(int)after":"row.NodeKey>after",service);
                Assert.Contains("keys.Contains(row.NodeKey!.Value)",service);
            }
            Assert.Contains("await CascadeReader201_25(actor,true,false,requireTargetList).PathAsync",service);
            Assert.Contains("ImportCascade201_25Async",service);
            Assert.Contains("ImportCascade202_25Async",service);
            Assert.Contains("ExcelCascadeTreeId(entity)",service);
            if(int32Parent)
            {
                Assert.Contains("checked((int)parentId.Value)",service);
                Assert.Contains("parents.Select(id=>checked((int)id))",service);
                Assert.Contains("rows.Select(value=>(long)value!.Value).ToHashSet()",service);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var serviceType=assembly.GetType(ns+".Generated.Services.BusinesskeySourceService",true)!;
            foreach(var member in new[]{"ReadPlan201","ExportReadPlan201"})
            {
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    serviceType.GetField(member,System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.GetValue(null));
                var mysql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                var leaf=Assert.IsType<string>(mysql.GetType().GetMethod("Expression",hidden)!.Invoke(mysql,["tree_name"]));
                Assert.Contains("`node_key`",leaf);
                if (keyAsName) Assert.Contains(".`node_key`", leaf);
                if(textKey)Assert.Contains("IS NULL OR NOT (",leaf);
            }
            var app=Path.Combine(directory,"app");
            Assert.True(new ApplicationPackager().Create(catalog,app,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(app,operation);
        }
        finally { if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary); }

        if(int32Parent)
        {
            var upperKey=catalog.ConfigColumns.Single(column=>column.Id=="38");
            upperKey.LogicalType="int64";
            var wide=GenerationModel.Create(catalog,ns);
            var wideOwner=wide.Tables.Single(table=>table.Source.Id=="2");
            var tooNarrow=CascadeTreeReadCompilation.Resolve(wide,wideOwner,wideOwner.Pages.Single(page=>page.Source.Id=="201"),
                wideOwner.Columns.Single(column=>column.Source.Id=="25"));
            Assert.Null(tooNarrow.Definition);
            Assert.Contains("父字段类型",tooNarrow.Reason);
            upperKey.LogicalType="int32";
        }

        catalog.ConfigIndexes.Clear();
        var missing=GenerationModel.Create(catalog,ns);
        var table=missing.Tables.Single(item=>item.Source.Id=="2");
        var unproven=CascadeTreeReadCompilation.Resolve(missing,table,table.Pages.Single(item=>item.Source.Id=="201"),
            table.Columns.Single(item=>item.Source.Id=="25"));
        Assert.Null(unproven.Definition);
    }

    /// <summary>R1整包必须下发固定字典条件、写前业务键和可加载的维护目录。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(1,"string",false)]
    [InlineData(0,"string",true)]
    [InlineData(1,"string",true)]
    [InlineData(0,"int64",false,true)]
    [InlineData(1,"string",true,true)]
    public async Task Redundant_self_tree_business_key_builds_with_maintenance_and_old_key_snapshot(int targetMode,string sourceType,bool textKey,bool keyAsName=false)
    {
        const string ns="Example.RedundantTreeBusinessKey";
        var catalog=RedundantMultiNameCacheTests.Published(Catalog("cachekey",sourceType,textKey?"string":"int64"));
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=targetMode;
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="2"))page.Extra.Remove("type");
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="301");
        targetPage.IsSave=1;
        targetPage.IsDelete=1;
        catalog.ConfigColumns.Single(column=>column.Id=="25").ControlDetail=
            catalog.ConfigColumns.Single(column=>column.Id=="25").ControlDetail.Replace("\"idField\":\"id\"","\"idField\":\"node_key\"",StringComparison.Ordinal);
        catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
            ColumnName="node_key",LogicalType=textKey?"string":"int64",ColumnLength="48",IsDbNotNull=1});
        catalog.ConfigPageColumns.Add(new(){Id="30138",ConfigPageId="301",ConfigColumnId="38",IsEdit=1});
        if(keyAsName)UseBusinessKeyAsLabel(catalog);
        catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id="71",configTableId="3",indexName="uq_tree_node_key",
            isUnique=1,isEnabled=1,yzProjectId=catalog.YzProjectId}));
        if(targetMode==0)catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="711",configIndexId="71",
            configColumnId="33",sortNo=10,yzProjectId=catalog.YzProjectId}));
        catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="712",configIndexId="71",configColumnId="38",
            sortNo=20,yzProjectId=catalog.YzProjectId}));

        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cache-business-key");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/CachekeyTreeService.g.cs"));
            Assert.Contains("[\"node_key\"] = entity.NodeKey",service);
            Assert.Contains("previousRelationKeys: previousRelationKeys",service);
            var consumer=await File.ReadAllTextAsync(Path.Combine(generated,"Services/CachekeySourceService.g.cs"));
            Assert.Contains("ImportCascade201_25Async",consumer);
            Assert.Contains("ImportCascade202_25Async",consumer);
            Assert.Contains("ExcelCascadeTreeId(entity)",consumer);
            Assert.DoesNotContain("previousRelationKeys",consumer);
            if(textKey)Assert.Contains("query=TextCascadeTreeSql.Match(query,session,\"tree_id\"",consumer);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var declaration=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!;
            var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(declaration.GetProperty("Catalog")!.GetValue(null));
            var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
            var sourcePlan=plans["2"] ?? throw new InvalidOperationException("生成目录缺少来源表维护计划。");
            Assert.Null(sourcePlan.GetType().GetProperty("Error")!.GetValue(sourcePlan));
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>自树以实体主键为显示名，所有名称解析沿原字典页和权限范围。</summary>
    [Theory]
    [InlineData(0,0,false,false)]
    [InlineData(1,1,false,false)]
    [InlineData(0,1,true,false)]
    [InlineData(1,0,true,false)]
    [InlineData(0,0,false,true)]
    [InlineData(1,0,true,true)]
    public async Task Self_tree_primary_id_can_be_the_display_name(int sourceStorage,int targetStorage,bool globalTarget,bool legacyId)
    {
        const string ns = "Example.PrimaryTreeLabel";
        var catalog = RedundantMultiNameCacheTests.Published(Catalog("primary_label", "int64", "int64"));
        var source = catalog.ConfigTables.Single(table => table.Id == "2");
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        source.IsRongyu = sourceStorage;
        target.IsRongyu = targetStorage;
        foreach (var page in catalog.ConfigPages.Where(page => page.ConfigTableId == source.Id))
            page.Extra.Remove("type");
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        sourcePage.IsExport = 1;
        var targetPage = catalog.ConfigPages.Single(page => page.Id == "301");
        if (globalTarget)
        {
            target.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            targetPage.WhereSql = "status=1";
        }
        var field = catalog.ConfigColumns.Single(column => column.Id == "25");
        field.ControlDetail = field.ControlDetail.Replace("\"nameField\":\"name\"", "\"nameField\":\"id\"", StringComparison.Ordinal);
        if (legacyId)
        {
            var sourceField = catalog.ConfigPageColumns.Single(column => column.ConfigPageId == sourcePage.Id && column.ConfigColumnId == field.Id);
            sourceField.Extra["controlDetail"] = JsonSerializer.SerializeToElement(field.ControlDetail);
            var legacy = JsonNode.Parse(field.ControlDetail)!;
            legacy["selfTree"]!["idField"] = "ID";
            legacy["selfTree"]!["nameField"] = "iD";
            legacy["selfTree"]!["orderBy"] = "ID asc";
            field.ControlDetail = legacy.ToJsonString();
        }
        var targetId = catalog.ConfigColumns.Single(column => column.ConfigTableId == target.Id && column.ColumnName == "id");
        if (globalTarget && targetStorage == 0)
        {
            // 独立全局非冗余字典的父控件绑定自身已发布的自树。
            var parent = catalog.ConfigColumns.Single(column => column.Id == "35");
            parent.ControlKind = "CascadeTree";
            parent.ControlDetail = field.ControlDetail;
        }
        // 保留原隐式 ID 投影，字典无需重复配置只读主键列。
        catalog.ConfigPageColumns.RemoveAll(column => column.ConfigPageId == targetPage.Id && column.ConfigColumnId == targetId.Id);

        var model = GenerationModel.Create(catalog, ns);
        var owner = model.Tables.Single(table => table.Source.Id == source.Id);
        var pageModel = owner.Pages.Single(page => page.Source.Id == sourcePage.Id);
        var tree = CascadeTreeReadCompilation.Resolve(model, owner, pageModel, owner.Columns.Single(column => column.Source.Id == field.Id));
        Assert.True(tree.Definition?.Name.IsId == true, tree.Reason);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-tree-primary-label");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(ns + ".Generated.Services.PrimaryLabelSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("CascadePath201_25Async"));
            Assert.NotNull(service.GetMethod("Import202Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));

            using var runtime = new SharedExcelReadTransport(assembly, ns, "PrimaryLabelSource");
            const long root = 9007199254740993L, leaf = 9007199254740995L, hidden = 9007199254740997L;
            const string path = "9007199254740993/9007199254740995";
            Seed(root, null);
            Seed(leaf, root);
            Seed(hidden, root, 0);
            var header = ImportRenderer.Header(owner.Columns.Single(column => column.Source.Id == field.Id));
            Assert.Equal("9007199254740995", (await runtime.Parse(new() { [header] = path }))["treeId"].GetString());
            await Assert.ThrowsAsync<PageImportException>(() =>
                runtime.Parse(new() { [header] = "9007199254740993/9007199254740997" }));
            if (sourceStorage == 1)
            {
                var binding = Assert.Single(SelfTreePropagationCompilation.ForTable(model, owner));
                Assert.Equal("id", binding.Value.Source.ColumnName);
                Assert.Equal("301", binding.SelfTreePageId);
                runtime.Add("PrimaryLabelSource", new Dictionary<string, object?>
                {
                    ["Id"] = 101L, ["Name"] = "来源", ["YzProjectId"] = catalog.YzProjectId, ["TreeId"] = leaf,
                    ["TreeName"] = "9007199254740995"
                });
                var locksBeforeExport = runtime.Reads.Count(read => read.StartsWith("lock:", StringComparison.Ordinal));
                Assert.True(locksBeforeExport > 0);
                Assert.Contains(path, Assert.Single((await runtime.Export()).Rows));
                Assert.Equal(locksBeforeExport, runtime.ExportLockCount);
            }

            void Seed(long id, long? parent, int status = 1) =>
                runtime.Add("PrimaryLabelTree", new Dictionary<string, object?>
                {
                    ["Id"] = id, ["Name"] = "实际名称", ["YzProjectId"] = catalog.YzProjectId,
                    ["Status"] = status, ["ParentPrimaryLabelTreeId"] = parent
                });
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>原控件使用同一个物理字段作节点键和显示名，父键仍独立。</summary>
    private static void UseBusinessKeyAsLabel(Metarill.Core.Metadata.MetadataCatalog catalog)
    {
        var field = catalog.ConfigColumns.Single(column => column.Id == "25");
        Assert.Contains("\"nameField\":\"name\"", field.ControlDetail);
        field.ControlDetail = field.ControlDetail.Replace("\"nameField\":\"name\"", "\"nameField\":\"node_key\"", StringComparison.Ordinal);
    }

    /// <summary>原字节键贯通父对象、候选、后代、回显和 Excel，前导零、字母大小写及空格保留。</summary>
    [Fact]
    public async Task Text_key_cascade_round_trips_original_tokens()
    {
        var nodes=new TextCascadeTreeNode[]
        {
            new("001",10,"根一"," \t"),new("1",20,"根二",null),new("Ab ",30,"\u00a0","001"),new("ab ",40,"子","1")
        };
        var reader=new TextSelfTreeReader(
            (parent,_)=>Task.FromResult<IReadOnlyList<TextCascadeTreeNode>>(nodes.Where(node=>
                (string.IsNullOrWhiteSpace(node.ParentKey)?null:node.ParentKey)==parent).ToArray()),
            (keys,_)=>Task.FromResult<IReadOnlySet<string>>(nodes.Select(node=>node.ParentKey).OfType<string>().Where(keys.Contains).ToHashSet()),
            (keys,_)=>Task.FromResult<IReadOnlyList<TextCascadeTreeNode>>(nodes.Where(node=>keys.Contains(node.Key)).ToArray()),
            (keys,after,take,_)=>Task.FromResult<IReadOnlyList<TextCascadeTreeNode>>(nodes.Where(node=>
                node.Cursor>after&&node.ParentKey is {} parent&&keys.Contains(parent)).Take(take).ToArray()),"/");
        Assert.Equal("001",new CascadeTreeOptionsRequest{SelectedPath=JsonSerializer.SerializeToElement(new{parentId="001"})}.ParseTextParent());
        Assert.Equal("Ab ",TextSelfTreeReader.FilterId(JsonSerializer.SerializeToElement(new{treeId="Ab "}),"treeId","treeName"));
        Assert.Equal("1e2",JsonSerializer.Deserialize<CascadeTreePathRequest>("""{"LeafId":1e2}""")!.ParseTextLeaf());
        Assert.Equal(new[]{"001","1"},(await reader.OptionsAsync(null)).Select(option=>option.Id));
        var child = Assert.Single(await reader.OptionsAsync("001"));
        Assert.Equal("Ab ", child.Id);
        Assert.Equal("\u00a0", child.Name);
        Assert.Equal(new[]{"001","Ab "},await reader.FilterIdsAsync("001",false));
        Assert.Equal(new[]{"1","ab "},await reader.FilterIdsAsync("1",false));
        var path=await reader.PathAsync("Ab ");
        Assert.Equal("根一/\u00a0",path.DisplayText);
        Assert.Equal(path.DisplayText,(await reader.DisplayAsync(["Ab "]))["Ab "]);
        Assert.Equal(path.DisplayText,CascadeTreeExcelPath.Format(path,"/"));
        Assert.Equal("Ab ",await CascadeTreeExcelPath.ResolveTextAsync(path.DisplayText,"/",(name,parent,_)=>
            Task.FromResult<IReadOnlyList<TextCascadeTreeNode>>(nodes.Where(node=>node.Name==name&&
                (string.IsNullOrWhiteSpace(node.ParentKey)?null:node.ParentKey)==parent).ToArray())));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>reader.PathAsync("Ab"));
    }

    /// <summary>导入页无普通新增/编辑入口；覆盖按明确第一物理业务字段，不改变原页面协议。</summary>
    internal static Metarill.Core.Metadata.MetadataCatalog Catalog(string prefix="excel",string sourceType="string",string parentType="int64")
    {
        var catalog=CascadeTreeViewCompilationTests.Catalog(prefix,sourceType,parentType);
        foreach(var column in catalog.ConfigColumns){column.Name=column.ColumnName;if(column.ConfigTableId=="2")column.SortNo=column.Id switch{"22"=>1,"25"=>2,"27"=>3,_=>0};}
        catalog.ConfigColumns.Single(column=>column.Id=="22").Name="记录名";catalog.ConfigColumns.Single(column=>column.Id=="25").Name="树路径";catalog.ConfigColumns.Single(column=>column.Id=="27").Name="金额";
        var page=catalog.ConfigPages.Single(page=>page.Id=="201");page.IsImport=1;page.IsNew=0;page.IsSave=0;
        var overwrite=JsonSerializer.Deserialize<Metarill.Core.Metadata.PageMetadata>(JsonSerializer.Serialize(page))!;overwrite.Id="202";overwrite.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");catalog.ConfigPages.Add(overwrite);
        foreach(var old in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201").ToArray()){var field=JsonSerializer.Deserialize<Metarill.Core.Metadata.PageColumnMetadata>(JsonSerializer.Serialize(old))!;field.Id="202"+old.Id;field.ConfigPageId="202";catalog.ConfigPageColumns.Add(field);}return catalog;
    }
}
