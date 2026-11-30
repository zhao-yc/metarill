using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>整行依赖由元数据编译；循环先拒绝，固定目标父和覆盖首列不受页面/JSON排序影响。</summary>
public sealed class ImportDependencyTests
{
    /// <summary>父本身也是名称关系，仍先解析父；匹配键按表排序并递归包含其依赖。</summary>
    [Fact]
    public async Task Match_key_dependencies_follow_table_order_not_page_order()
    {
        var catalog=Fixture();catalog.ConfigColumns.Single(column=>column.Id=="15").SortNo=-10;
        var model=GenerationModel.Create(catalog,"Example.ImportDependency");var table=model.Tables.Single(table=>table.Source.Id=="1");
        var plan=ImportDependencyCompilation.ForPage(model,table,table.Pages.Single(page=>page.Source.Id=="105"));
        Assert.Equal(new[]{"15","19"},plan.MatchFields.Order());Assert.True(plan.Order.ToList().FindIndex(column=>column.Source.Id=="19")<plan.Order.ToList().FindIndex(column=>column.Source.Id=="15"));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-import-match-dependency");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try{new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);Assert.NotNull(assembly.GetType("Example.ImportDependency.Generated.Services.MtImportDepOrderService",true)!.GetMethod("Import105Async"));}
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>两个名称字段互为目标父时不能产生半套文件，存储模式不改变此约束。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Cyclic_parent_dependency_rejects_before_writing_files(int storageMode)
    {
        var catalog=Fixture();catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=storageMode;
        var customer=catalog.ConfigColumns.Single(column=>column.Id=="15");customer.ControlKind="List";customer.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("201");
        catalog.ConfigColumns.Single(column=>column.Id=="19").Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("301");
        catalog.ConfigColumns.Add(new(){Id="35",ConfigTableId="3",ColumnName="customer_id",Name="候选所属对象",LogicalType="int64",LinkConfigTableId="2"});
        catalog.ConfigPageColumns.Add(new(){Id="30135",ConfigPageId="301",ConfigColumnId="35"});catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql="customer_id=@parent_id";
        var model=GenerationModel.Create(catalog,"Example.ImportDependency");var table=model.Tables.Single(table=>table.Source.Id=="1");
        Assert.Contains("循环",Assert.Throws<InvalidOperationException>(()=>ImportDependencyCompilation.ForPage(model,table,table.Pages.Single(page=>page.Source.Id=="104"))).Message);
        var directory=Path.Combine(Path.GetTempPath(),"metarill-import-cycle",Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,directory,model.Namespace));Assert.False(Directory.Exists(directory));
    }
    /// <summary>只读目标父可来自声明默认或原对象，但客户端不能通过Excel覆盖；执行真实生成解析器且不连接数据库。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Readonly_parent_default_compiles_and_cannot_be_submitted_as_an_update(int storageMode)
    {
        var catalog=Fixture();catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=storageMode;
        if(storageMode==1){var customer=catalog.ConfigColumns.Single(column=>column.Id=="15");customer.ControlKind="List";customer.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("201");}
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId=="19"&&field.ConfigPageId is "104" or "105")){field.IsEdit=0;field.IsShow=1;}
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-import-readonly-parent");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.ImportDependency");var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type=assembly.GetType("Example.ImportDependency.Generated.Services.MtImportDepOrderService",true)!;var constructor=type.GetConstructors().Single();var arguments=new object?[constructor.GetParameters().Length];
            // 纯行解析器不连接数据库，但仍提供宿主正常注入的空观察器／守卫集合。
            foreach(var parameter in constructor.GetParameters())
            {
                if(parameter.ParameterType==typeof(IEnumerable<IRecordMutationObserver>))arguments[parameter.Position]=Array.Empty<IRecordMutationObserver>();
                if(parameter.ParameterType==typeof(IEnumerable<IRecordMutationGuard>))arguments[parameter.Position]=Array.Empty<IRecordMutationGuard>();
            }
            var service=constructor.Invoke(arguments);var parse=type.GetMethod("ParseImport105Async",BindingFlags.NonPublic|BindingFlags.Instance)!;var actor=new RuntimeActor(1,"离线依赖",false,"54","5");
            var entity=Activator.CreateInstance(assembly.GetType("Example.ImportDependency.Generated.Entities.MtImportDepOrder",true)!)!;
            var values=await Call("{\"记录名\":\"只提交名称\"}",entity);Assert.Equal(new[]{"name"},values.Keys);
            var error=await Assert.ThrowsAsync<PageImportException>(()=>Call("{\"group_id\":72}",entity));Assert.Equal(PageImportError.UnknownHeader,error.Code);
            // 原对象的显式空父不能退回声明默认71；这一路在访问任何数据库之前就应拒绝。
            error=await Assert.ThrowsAsync<PageImportException>(()=>Call("{\"customer_id\":\"A甲\"}",entity));Assert.Equal(PageImportError.Relation,error.Code);Assert.Equal("customer_id",error.ColumnName);
            /// <summary>只调用正式生成的行解析器，未注入数据库，不能冒充候选或事务实库验证。</summary>
            Task<Dictionary<string,JsonElement>> Call(string json,object existing)=>(Task<Dictionary<string,JsonElement>>)parse.Invoke(service,[JsonSerializer.Deserialize<JsonElement>(json),null,actor,existing,false,CancellationToken.None])!;
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>Excel 追加和首列覆盖解析关系时，从默认或旧记录取得完整表单上下文。</summary>
    [Fact]
    public void Whitespace_column_defaults_feed_both_contextual_excel_import_modes()
    {
        const string storedDefault = " \t ";
        var catalog = Fixture();
        catalog.ConfigColumns.Add(new()
        {
            Id = "130", ConfigTableId = "1", ColumnName = "allowed", LogicalType = "string", DefaultValue = storedDefault
        });
        var relation = catalog.ConfigColumns.Single(column => column.Id == "15");
        relation.ControlKind = "List";
        relation.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("201");
        relation.ControlDetail = """{"tableId":"2","nameField":"name","whereSql":"name LIKE @formParameters.allowed"}""";
        foreach (var page in catalog.ConfigPages.Where(page => page.ConfigTableId == "1"))
            catalog.ConfigPageColumns.Add(new()
            {
                Id = page.Id + "130", ConfigPageId = page.Id, ConfigColumnId = "130", IsShow = 1, IsEdit = 1
            });

        var model = GenerationModel.Create(catalog, "Example.ImportDependency");
        var table = model.Tables.Single(table => table.Source.Id == "1");
        foreach (var id in new[] { "104", "105" })
        {
            var page = table.Pages.Single(page => page.Source.Id == id);
            var source = ImportRenderer.Service(model, table, page);
            Assert.Contains($"relationContext[\"allowed\"] = JsonSerializer.SerializeToElement(existing is null ? {JsonSerializer.Serialize(storedDefault)} : existing.Allowed, JsonOptions);",
                source);
        }
    }

    /// <summary>原追加与首列覆盖使用新增门店归属作为名称匹配上下文，且不把它写入 DTO。</summary>
    [Fact]
    public async Task Account_scope_defaults_feed_excel_candidate_resolution()
    {
        var catalog = Fixture();
        catalog.ConfigColumns.AddRange([
            new() { Id = "130", ConfigTableId = "1", ColumnName = "store_id", LogicalType = "int64", DefaultValue = "72" },
            new() { Id = "230", ConfigTableId = "2", ColumnName = "store_id", LogicalType = "int64" }
        ]);
        var relation = catalog.ConfigColumns.Single(column => column.Id == "15");
        relation.ControlKind = "List";
        relation.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("201");
        relation.ControlDetail = """{"tableId":"2","nameField":"name","whereSql":"store_id=@formParameters.storeId"}""";
        foreach (var page in catalog.ConfigPages.Where(page => page.ConfigTableId == "1"))
        {
            page.WhereSql = string.IsNullOrWhiteSpace(page.WhereSql)
                ? "store_id=@current_store_id" : page.WhereSql + " AND store_id=@current_store_id";
            catalog.ConfigPageColumns.Add(new()
            {
                Id = page.Id + "130", ConfigPageId = page.Id, ConfigColumnId = "130", IsShow = 1
            });
        }
        catalog.ConfigPageColumns.Add(new() { Id = "201230", ConfigPageId = "201", ConfigColumnId = "230", IsShow = 1 });

        const string ns = "Example.ImportDependency";
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-import-actor-default");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, ns);
            var code = await File.ReadAllTextAsync(Path.Combine(output, "Services/MtImportDepOrderService.g.cs"));
            var scopedValue = "long.Parse(global::Metarill.Core.Security.AccountConditionVariables.Require(actor, \"current_store_id\"), CultureInfo.InvariantCulture)";
            var expected = "relationContext[\"storeId\"] = JsonSerializer.SerializeToElement(existing is null ? " + scopedValue + " : existing.StoreId, JsonOptions);";
            foreach (var id in new[] { "104", "105" })
            {
                var start = code.IndexOf(">> ParseImport" + id + "Async", StringComparison.Ordinal);
                Assert.True(start >= 0);
                var end = code.IndexOf("\n    }", start, StringComparison.Ordinal);
                Assert.Contains(expected, code[start..end]);
            }
            Assert.Contains("if (!submitted.Contains(\"store_id\")) entity.StoreId = " + scopedValue, code);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type = assembly.GetType(ns + ".Generated.Services.MtImportDepOrderService", true)!;
            var constructor = type.GetConstructors().Single();
            var arguments = new object?[constructor.GetParameters().Length];
            foreach (var parameter in constructor.GetParameters())
            {
                if (parameter.ParameterType == typeof(IEnumerable<IRecordMutationObserver>)) arguments[parameter.Position] = Array.Empty<IRecordMutationObserver>();
                if (parameter.ParameterType == typeof(IEnumerable<IRecordMutationGuard>)) arguments[parameter.Position] = Array.Empty<IRecordMutationGuard>();
            }
            var service = constructor.Invoke(arguments);
            var authorized = new RuntimeActor(1, "门店导入", false, "54", "5") { StoreId = 9007199254740993L };
            var noStore = new RuntimeActor(2, "无门店", false, "54", "5");
            var existing = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Entities.MtImportDepOrder", true)!)!;
            existing.GetType().GetProperty("StoreId")!.SetValue(existing, 9007199254740993L);
            foreach (var id in new[] { "104", "105" })
            {
                var parse = type.GetMethod("ParseImport" + id + "Async", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var row = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["记录名"] = "原行" });
                Task<Dictionary<string, JsonElement>> Parse(RuntimeActor actor, object? stored, bool keyOnly = false) =>
                    (Task<Dictionary<string, JsonElement>>)parse.Invoke(service, [row, null, actor, stored, keyOnly, CancellationToken.None])!;
                Assert.Equal(new[] { "name" }, (await Parse(authorized, null)).Keys);
                Assert.Equal(new[] { "name" }, (await Parse(authorized, existing)).Keys);
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Parse(noStore, null, keyOnly: id == "105"));
            }
        }
        finally { if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>首列匹配不读取无关的新增初始值，匹配旧记录后沿用锁定的原依赖。</summary>
    [Fact]
    public async Task Overwrite_key_only_skips_unrelated_account_page_initializer()
    {
        const string ns = "Example.ImportDependency";
        var catalog = Fixture();
        catalog.ConfigColumns.Single(column => column.ConfigTableId == "1" && column.ColumnName == "name").SortNo = -20;
        catalog.ConfigPages.Single(page => page.Id == "105").IsExport = 1;
        catalog.ConfigColumns.Add(new()
        {
            Id = "131", ConfigTableId = "1", ColumnName = "export_note", Name = "导出摘要", LogicalType = "text"
        });
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "105131", ConfigPageId = "105", ConfigColumnId = "131", IsShow = 1, IsEdit = 0
        });
        catalog.ConfigColumns.AddRange([
            new() { Id = "130", ConfigTableId = "1", ColumnName = "scope_code", LogicalType = "int32" },
            new() { Id = "230", ConfigTableId = "2", ColumnName = "scope_code", LogicalType = "int32" }
        ]);
        var relation = catalog.ConfigColumns.Single(column => column.Id == "15");
        relation.ControlKind = "List";
        relation.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("201");
        relation.ControlDetail = """{"tableId":"2","nameField":"name","whereSql":"scope_code=@formParameters.scopeCode"}""";
        catalog.ConfigPageColumns.Add(new() { Id = "201230", ConfigPageId = "201", ConfigColumnId = "230", IsShow = 1 });
        foreach (var page in catalog.ConfigPages.Where(page => page.ConfigTableId == "1"))
            catalog.ConfigPageColumns.Add(new()
            {
                Id = page.Id + "130", ConfigPageId = page.Id, ConfigColumnId = "130", IsShow = 1, IsEdit = 1,
                Extra = new() { ["initValue"] = JsonSerializer.SerializeToElement("current_store_id") }
            });
        var boundary = Path.Combine(Path.GetTempPath(), "maid");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type = assembly.GetType(ns + ".Generated.Services.MtImportDepOrderService", true)!;
            var constructor = type.GetConstructors().Single();
            var arguments = new object?[constructor.GetParameters().Length];
            foreach (var parameter in constructor.GetParameters())
            {
                if (parameter.ParameterType == typeof(IEnumerable<IRecordMutationObserver>)) arguments[parameter.Position] = Array.Empty<IRecordMutationObserver>();
                if (parameter.ParameterType == typeof(IEnumerable<IRecordMutationGuard>)) arguments[parameter.Position] = Array.Empty<IRecordMutationGuard>();
            }
            var service = constructor.Invoke(arguments);
            var parse = type.GetMethod("ParseImport105Async", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var actor = new RuntimeActor(1, "覆盖导入", true, "54", "5") { StoreId = 2147483648L };
            var existing = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Entities.MtImportDepOrder", true)!)!;
            existing.GetType().GetProperty("ScopeCode")!.SetValue(existing, 17);
            var row = JsonSerializer.SerializeToElement(new Dictionary<string, string>
            {
                ["记录名"] = "匹配名称", ["导出摘要"] = "只供展示"
            });
            Task<Dictionary<string, JsonElement>> Parse(object? stored, bool keyOnly) =>
                (Task<Dictionary<string, JsonElement>>)parse.Invoke(service, [row, null, actor, stored, keyOnly, CancellationToken.None])!;
            Assert.Equal("匹配名称", (await Parse(null, true))["name"].GetString());
            Assert.Equal(new[] { "name" }, (await Parse(existing, false)).Keys);
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Parse(null, false));
            Assert.Contains("scope_code", error.Message);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>固定夹具与实际MySQL专项相同，不手写业务CRUD。</summary>
    private static Metarill.Core.Metadata.MetadataCatalog Fixture()
    {var catalog=NonRedundantGeneratedFixture.Catalog("mt_import_dep");NonRedundantGeneratedFixture.EnableSingleSelection(catalog,true);NonRedundantGeneratedFixture.EnableImports(catalog);NonRedundantGeneratedFixture.AddMappedSinglePage(catalog);NonRedundantGeneratedFixture.EnableMappedImports(catalog);return catalog;}
}
