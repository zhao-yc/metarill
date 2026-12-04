using System.Data;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using FreeSql;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>执行实际生成Scope和ORM SQL，不以解析通过冒充数据库或浏览器范围验收。</summary>
public sealed class PageConditionGenerationTests
{
    /// <summary>隐藏物理条件、精确整数、原LIKE及包含AND/引号的字符串进入参数，不能扩展VO。</summary>
    [Fact]
    public async Task Actual_generated_scope_binds_page_constants_without_exposing_hidden_columns()
    {
        var catalog=Catalog();catalog.ConfigPages[0].WhereSql="(yz_project_id=@current_yz_project_id AND status IN (1,2,NULL)) AND name='A AND B,O''Neil' AND remark IS NULL AND id>=9007199254740993";
        var before=JsonSerializer.Serialize(catalog);var boundary=Path.Combine(Path.GetTempPath(),"metarill-page-conditions");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.PageConditions");var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var session=new DatabaseSession(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});
            var type=assembly.GetType("Example.PageConditions.Generated.Services.CustomerService",true)!;var mapper=Activator.CreateInstance(assembly.GetType("Example.PageConditions.Generated.Mappers.CustomerMapper",true)!,[session]);
            var args=new object?[type.GetConstructors().Single().GetParameters().Length];args[0]=session;args[1]=mapper;args[2]=new SnowflakeIdGenerator(861);args[3]=Array.Empty<IRecordMutationObserver>();var service=Activator.CreateInstance(type,args)!;
            var query=type.GetMethod("Scope101",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(service,[new RuntimeActor(8,"离线SQL",false,"100","5"),null])!;
            var entity=assembly.GetType("Example.PageConditions.Generated.Entities.Customer",true)!;var sql=(string)typeof(PageConditionGenerationTests).GetMethod(nameof(Sql),BindingFlags.Static|BindingFlags.NonPublic)!.MakeGenericMethod(entity).Invoke(null,[query])!;
            Assert.Contains("page_101_",sql);Assert.Contains("IN (",sql,StringComparison.OrdinalIgnoreCase);Assert.Contains("NULL",sql,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("O'Neil",sql);Assert.DoesNotContain("9007199254740993",sql);
            Assert.Null(assembly.GetType("Example.PageConditions.Generated.VOs.CustomerPage101Vo",true)!.GetProperty("Status"));Assert.Equal(before,JsonSerializer.Serialize(catalog));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>未知变量、原生代码、语句及越界类型仍原子拒绝，不能把新增支持当作任意SQL开关。</summary>
    [Theory]
    [InlineData("status=1 OR id=1")][InlineData("status=@current_unknown_id")][InlineData("status>@current_yz_manager_id")][InlineData("status=@current_store_id")][InlineData("status=@formParameters.status")]
    [InlineData("yz_project_id=@parentId")][InlineData("status=@current_yz_project_id")][InlineData("status IN (@parentId,1)")]
    [InlineData("missing=1")][InlineData("status=1.5")][InlineData("status=2147483648")][InlineData("name=1")]
    [InlineData("status=coalesce(1,2)")][InlineData("lqw.eq(1,1)")][InlineData("status=1;DELETE FROM customer")]
    public void Unproved_page_conditions_reject_before_any_generation_write(string definition)
    {
        var catalog=Catalog();catalog.ConfigPages[0].WhereSql=definition;var directory=Path.Combine(Path.GetTempPath(),"metarill-page-rejected",Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,directory,"Example.PageRejected"));Assert.False(Directory.Exists(directory));
    }
    /// <summary>普通与非冗余应用实际编译，写入使用新归属保护，原读取仍按项目且不公开隐藏归属列。</summary>
    [Theory]
    [InlineData(0, "current_admin_type_id")]
    [InlineData(1, "current_admin_type_id")]
    [InlineData(0, "current_yz_admin_type_id")]
    [InlineData(1, "current_yz_admin_type_id")]
    [InlineData(0, "CURRENT_ADMIN_TYPE_ID")]
    public async Task Account_context_is_generated_for_reads_and_writes(int storage, string adminVariable)
    {
        var catalog=Catalog();
        catalog.ConfigTables[0].IsRongyu=storage;
        catalog.ConfigColumns.Add(new(){Id="17",ConfigTableId="1",ColumnName="store_id",LogicalType="int64"});
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="scope_admin_id",LogicalType="int64"});
        catalog.ConfigPages[0].WhereSql+=" AND scope_admin_id=@"+adminVariable;
        catalog.ConfigPages[0].WhereSql+=" AND store_id=@current_store_id";
        catalog.ConfigPages[0].IsNew=catalog.ConfigPages[0].IsSave=catalog.ConfigPages[0].IsDelete=catalog.ConfigPages[0].IsCopy=1;
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-account-page");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.AccountPage");
            var code=File.ReadAllText(Path.Combine(directory,"generated/Services/CustomerService.g.cs"));
            Assert.Contains("PageCondition101.BindAccount(actor)",code);
            Assert.Contains("if (!submitted.Contains(\"store_id\")) entity.StoreId = ",code);
            Assert.Contains("if (entity.StoreId != long.Parse(global::Metarill.Core.Security.AccountConditionVariables.Require(actor, \"current_store_id\")",code);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type=assembly.GetType("Example.AccountPage.Generated.Services.CustomerService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            var response = assembly.GetType("Example.AccountPage.Generated.VOs.CustomerPage101Vo",true)!;
            Assert.Null(response.GetProperty("StoreId"));
            Assert.Contains("if (!submitted.Contains(\"scope_admin_id\")) entity.ScopeAdminId = ",code);
            Assert.Contains("if (entity.ScopeAdminId != long.Parse(global::Metarill.Core.Security.AccountConditionVariables.Require(actor, \"current_admin_type_id\")",code);
            Assert.Null(response.GetProperty("ScopeAdminId"));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>来源控件只可重复目标页已执行的常量，不能以相似字段或更窄来源条件扩大候选。</summary>
    [Theory]
    [InlineData("status=1",true)][InlineData("status=2",false)][InlineData("status>=1",false)]
    [InlineData("status=1 AND yz_project_id=@current_yz_project_id",true)][InlineData("status=1 AND id=1",false)]
    [InlineData("id=@current_yz_admin_type_id",true,"id=@current_admin_type_id")]
    [InlineData("id=@current_admin_type_id",true,"id=@current_yz_admin_type_id")]
    [InlineData("id=@CURRENT_STORE_ID",true,"id=@current_store_id")]
    [InlineData("id=@current_yz_admin_type_id",true,"id=@CURRENT_ADMIN_TYPE_ID")]
    [InlineData("id=@CURRENT_DEALER_ID",false,"id=@current_store_id")]
    public void Selection_proof_requires_each_actual_target_page_term(string extra,bool expected,string targetCondition="status=1")
    {
        var catalog=Catalog();catalog.ConfigPages[0].WhereSql=targetCondition;var model=GenerationModel.Create(catalog,"Example.Proof");var table=Assert.Single(model.Tables);var page=Assert.Single(table.Pages);
        Assert.Equal(expected,FixedPageQueryCompilation.TryProveSelection(model.Catalog,FixedPageQueryCompilation.For(table,page),new("101","name","选择",extra,""),out _));
    }
    /// <summary>候选可重复实际绑定值相同的条件，比较符、字面量及空值语义仍须一致。</summary>
    [Theory]
    [InlineData("bool", "=true", "=1", true)]
    [InlineData("bool", "='0'", "=false", true)]
    [InlineData("bool", "=false", "=1", false)]
    [InlineData("int64", "='9007199254740993'", "=9007199254740993", true)]
    [InlineData("decimal", "=12.5000", "=12.5", true)]
    [InlineData("double", "=1.0000000000000002", "=1.0000000000000004", false)]
    [InlineData("string", "='East'", "='east'", false)]
    [InlineData("string", "=NULL", " IS NULL", false)]
    public void Selection_proof_compares_constants_in_the_published_field_type(
        string logicalType, string controlTerm, string pageTerm, bool accepted)
    {
        var catalog=Catalog();
        catalog.ConfigColumns.Add(new(){Id="99",ConfigTableId="1",ColumnName="published_value",LogicalType=logicalType});
        catalog.ConfigPages[0].WhereSql="published_value"+pageTerm;
        var model=GenerationModel.Create(catalog,"Example.TypedPageProof");
        var table=Assert.Single(model.Tables);
        var page=Assert.Single(table.Pages);
        Assert.Equal(accepted,FixedPageQueryCompilation.TryProveSelection(model.Catalog,FixedPageQueryCompilation.For(table,page),
            new("101","name","选择","published_value"+controlTerm,""),out _));
    }
    /// <summary>非冗余子页写后核对父级与认证账号，允许离开状态筛选并隐藏用于限定范围的字段。</summary>
    [Fact]
    public async Task Nonredundant_hidden_conditions_compile_and_keep_mutation_echo_separate()
    {
        const long id = 9007199254740993L, storeId = 9007199254740995L, dealerId = 9007199254740997L;
        var catalog = NonRedundantGeneratedFixture.Catalog("mt_page_nonred");
        catalog.ConfigPages[0].WhereSql += " AND status=2 AND store_id=@current_store_id AND owner_dealer_id=@current_dealer_id";
        catalog.ConfigColumns.AddRange([
            new() { Id = "1911", ConfigTableId = "1", ColumnName = "store_id", LogicalType = "int64" },
            new() { Id = "1912", ConfigTableId = "1", ColumnName = "owner_dealer_id", LogicalType = "string", ColumnLength = "32" }
        ]);
        var hidden = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "101" && field.ConfigColumnId == "18");
        hidden.IsEdit = 0;
        hidden.IsShow = 0;
        hidden.Extra.Clear();
        var model = GenerationModel.Create(catalog, "Example.PageNonred");
        var table = model.Tables.Single(candidate => candidate.Source.Id == "1");
        var page = table.Pages.Single(candidate => candidate.Source.Id == "101");
        var plan = NonRedundantReadCompilation.ForPage(model, table, page);
        foreach (var field in new[] { "status", "store_id", "owner_dealer_id" })
        {
            Assert.Contains(field, plan.Dependencies);
            Assert.DoesNotContain(plan.Outputs, output => output.Storage == field);
        }
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-page-nonred");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), model.Namespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type = assembly.GetType(model.Namespace + ".Generated.Services.MtPageNonredOrderService", true)!;
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            var receipt = type.GetMethod("MutationResult101Async", instance)!;
            Assert.NotNull(receipt);
            var readPlan = Assert.IsType<NonRedundantReadPlan>(
                type.GetField("ReadPlan101", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
            var storedDealer = dealerId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var stored = new Dictionary<string, object?>
            {
                ["id"] = id, ["yz_project_id"] = 54L, ["group_id"] = 71L, ["name"] = "已保存",
                ["status"] = 3, ["store_id"] = storeId, ["owner_dealer_id"] = storedDealer
            };
            var transport = new TrustedSecurityMemoryProvider { Name = "mysql" };
            transport.QueryRows = (sql, parameters) =>
            {
                Assert.EndsWith(" FOR SHARE", sql);
                var result = new DataTable();
                foreach (var column in readPlan.OutputTypes.Keys) result.Columns.Add(column, typeof(object));
                // 只解释此用例的固定等值参数。没有发给驱动的条件不能替生成服务拦截。
                foreach (var (field, value) in stored)
                {
                    var match = Regex.Match(sql, "`" + field + "`\\s*=\\s*@(?<parameter>[A-Za-z0-9_]+)");
                    if (match.Success && !Equals(value, parameters[match.Groups["parameter"].Value].Value)) return result;
                }
                result.Rows.Add(readPlan.OutputTypes.Keys.Select(column => stored.GetValueOrDefault(column) ?? DBNull.Value).ToArray());
                return result;
            };
            using var session = new DatabaseSession(new(), transport.Orm, transport);
            var mapper = Activator.CreateInstance(assembly.GetType(model.Namespace + ".Generated.Mappers.MtPageNonredOrderMapper", true)!, session);
            object?[] arguments = [session, mapper, new SnowflakeIdGenerator(860),
                Array.Empty<IRecordMutationObserver>(), Array.Empty<IRecordMutationGuard>()];
            var service = Activator.CreateInstance(type, type.GetConstructors().Single().GetParameters().Length == 6 ? [..arguments, null] : arguments)!;
            var actor = new RuntimeActor(8, "非冗余写后范围", false, catalog.YzProjectId, "5")
                { StoreId = storeId, DealerId = dealerId };
            Task<object?> WriteReceipt(RuntimeActor identity, string parentId = "71") =>
                session.InTransactionAsync(async () =>
                {
                    var call = (Task)receipt.Invoke(service, [id, parentId, identity, CancellationToken.None])!;
                    await call;
                    return call.GetType().GetProperty("Result")!.GetValue(call);
                });

            var saved = await WriteReceipt(actor);
            Assert.NotNull(saved);
            Assert.Equal("已保存", saved.GetType().GetProperty("Name")!.GetValue(saved));
            Assert.Null(await WriteReceipt(actor, "72"));
            Assert.Null(await WriteReceipt(actor with { StoreId = storeId + 1 }));
            Assert.Null(await WriteReceipt(actor with { DealerId = dealerId + 1 }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => WriteReceipt(actor with { StoreId = null }));
            Assert.Equal(4, transport.Commands.Count);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }
    /// <summary>原版本无常量的页面不增加静态计划，保持现有生成与运行时路径。</summary>
    [Fact]
    public void Identity_only_page_keeps_the_existing_scope_contract()
    {var model=GenerationModel.Create(Catalog(),"Example.NoConstants");var page=Assert.Single(Assert.Single(model.Tables).Pages);Assert.Null(page.Condition);Assert.Single(page.Scopes);}
    /// <summary>保存按实际目标页锁读，只有原 Excel 名称反查叠加来源控件的独立条件。</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("name LIKE '可用%'", false)]
    [InlineData("name LIKE '其它%'", true)]
    [InlineData("id=@current_yz_admin_type_id", true, true)]
    [InlineData("release_enabled=true", false, false, true)]
    public async Task Multi_selection_keeps_extra_conditions_in_excel_only(string extra, bool hasImportCondition,
        bool accountCondition = false, bool typedCondition = false)
    {
        var catalog=GeneratedMultiSelectContractTests.Catalog();catalog.ConfigPages.Single(p=>p.Id=="301").WhereSql+=" AND name LIKE '可用%'";
        if(typedCondition)
        {
            catalog.ConfigColumns.Add(new(){Id="398",ConfigTableId="3",ColumnName="release_enabled",LogicalType="bool"});
            catalog.ConfigPages.Single(p=>p.Id=="301").WhereSql+=" AND release_enabled=1";
        }
        catalog.ConfigPages.Single(p=>p.Id=="201").IsImport=1;
        var source=catalog.ConfigColumns.Single(c=>c.Id=="25");var definition=System.Text.Json.Nodes.JsonNode.Parse(source.ControlDetail)!;definition["whereSql"]=extra;source.ControlDetail=definition.ToJsonString();
        var model=GenerationModel.Create(catalog,"Example.MultiPageCondition");var table=model.Tables.Single(t=>t.Source.Id=="2");var page=table.Pages.Single(p=>p.Source.Id=="201");
        var compiled=MultiSelectCompilation.Resolve(model,table,page,table.Columns.Single(c=>c.Source.Id=="25"));
        Assert.NotNull(compiled.Definition);
        Assert.Equal(hasImportCondition, compiled.Definition.ImportCondition is not null);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-multi-page-condition");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);
            var service=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/RelationSourceService.g.cs"));
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type=assembly.GetType(model.Namespace+".Generated.Services.RelationSourceService",true)!;

            // 核对保存实际调用的当前读及其冻结 SQL 参数，允许计划随数据访问实现演进。
            var currentRead=System.Text.RegularExpressions.Regex.Match(service,
                @"CurrentRowsAsync\((\w+)\.BindAccount\(actor\)");
            Assert.True(currentRead.Success, "多选保存缺少固定目标页的当前读。");
            const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
            void CheckTargetScope(string field)
            {
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    type.GetField(field,BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null));
                var mysql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                var scope=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",hidden)!.GetValue(mysql));
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(mysql.GetType().GetProperty("Constants",hidden)!.GetValue(mysql));
                var pattern=Assert.Single(constants,entry=>Equals(entry.Value,"可用%"));
                Assert.Contains("LIKE @"+pattern.Key.TrimStart('@'),scope,StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("可用%",scope);
                Assert.DoesNotContain("其它%", constants.Values);
                if(typedCondition)
                {
                    var enabled=Assert.Single(constants,entry=>Equals(entry.Value,true));
                    Assert.Contains("`release_enabled`=@"+enabled.Key.TrimStart('@'),scope,StringComparison.OrdinalIgnoreCase);
                }
            }
            CheckTargetScope(currentRead.Groups[1].Value);

            var importAt=service.IndexOf("private async Task<JsonElement> ImportMulti201_25Async",StringComparison.Ordinal);
            Assert.True(importAt>=0);
            var import=service[importAt..];
            var importRead=System.Text.RegularExpressions.Regex.Match(import,@"PageAsync\((\w+)\.BindAccount\(actor\)");
            Assert.True(importRead.Success, "多选导入缺少固定目标页的当前读。");
            CheckTargetScope(importRead.Groups[1].Value);
            Assert.DoesNotContain("MultiImportCondition201_25.BindVariables",service[..importAt]);
            var planField=type.GetField("MultiImportCondition201_25",BindingFlags.NonPublic|BindingFlags.Static);
            if (!hasImportCondition)
            {
                Assert.Null(planField);
                return;
            }
            Assert.Contains("condition:importCondition,currentRead:true",import);
            var importPlan=Assert.IsType<Metarill.Data.Queries.FixedConditionSqlPlan>(planField!.GetValue(null));
            const long adminTypeId=9007199254740995;
            var bound=accountCondition
                ?importPlan.BindAccount(new RuntimeActor(7,"账号",false,"100",adminTypeId.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                :importPlan.BindVariables(new Dictionary<string,object?>());
            if(accountCondition)Assert.Contains("AccountConditionVariables.Require(actor, \"current_admin_type_id\")",import);
            var clause=bound.GetType().GetMethod("RenderConstants",hidden)!
                .Invoke(bound,[new Metarill.Data.MySqlDatabaseProvider(),"excel",new Func<string,string>(name=>name)])!;
            var arguments=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(clause.GetType().GetProperty("Parameters")!.GetValue(clause));
            Assert.Equal(accountCondition?(object)adminTypeId:"其它%",Assert.Single(arguments).Value);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原弹窗复用目标列表，配置只写或省略相同的主键顺序时都应正常生成。</summary>
    [Theory]
    [InlineData("", "id desc", false, true)]
    [InlineData("name asc", "name asc, id desc", true, true)]
    [InlineData("name asc, id desc", "name asc", false, true)]
    [InlineData("name asc", "name asc, id asc", true, false)]
    [InlineData("name asc", "name desc", false, false)]
    public async Task Multi_selection_compares_the_published_effective_order(string pageOrder, string controlOrder, bool overlay, bool expected)
    {
        var catalog = GeneratedMultiSelectContractTests.Catalog();
        catalog.ConfigPages.Single(page => page.Id == "301").OrderBy = pageOrder;
        var source = catalog.ConfigColumns.Single(column => column.Id == "25");
        if (overlay)
        {
            var field = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == source.Id);
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new { orderBy = controlOrder }));
        }
        else
        {
            var detail = System.Text.Json.Nodes.JsonNode.Parse(source.ControlDetail)!;
            detail["orderBy"] = controlOrder;
            source.ControlDetail = detail.ToJsonString();
        }

        const string ns = "Example.MultiEffectiveOrder";
        var model = GenerationModel.Create(catalog, ns);
        var sourceTable = model.Tables.Single(table => table.Source.Id == "2");
        var sourcePage = sourceTable.Pages.Single(page => page.Source.Id == "201");
        var selection = MultiSelectCompilation.Resolve(model, sourceTable, sourcePage, sourceTable.Columns.Single(column => column.Source.Id == source.Id));
        Assert.True(expected == (selection.Definition is not null), selection.Reason);
        if (!expected)
        {
            Assert.Contains("控件排序与目标页有效默认排序不一致", selection.Reason);
            return;
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-multi-page-order");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, directory, ns);
            var service = await File.ReadAllTextAsync(Path.Combine(directory,"Services/RelationTargetService.g.cs"));
            var order = pageOrder.Length == 0 ? ".OrderByDescending(entity => entity.Id)" : ".OrderBy(entity => entity.Name).OrderByDescending(entity => entity.Id)";
            Assert.Contains("return query" + order, service);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }
    private static string Sql<T>(object query)where T:class=>((ISelect<T>)query).ToSql();
    private static MetadataCatalog Catalog()
    {var catalog=GeneratorTests.Catalog();catalog.ConfigColumns.Add(new(){Id="16",ConfigTableId="1",ColumnName="status",LogicalType="int32"});return catalog;}
}
