using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Metarill.Testing;
using Xunit;

namespace Metarill.Generation.Tests;

[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class StoredConditionSelfTreeTests
{
    /// <summary>原候选、Excel 路径和缓存维护使用同一发布页；维护从保存行取得账号范围。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Frozen_tree_uses_the_stored_target_filter_at_every_level(bool global, bool account)
    {
        const string application = "Example.StoredConditionTree";
        var catalog = Catalog(global, account);
        var model = GenerationModel.Create(catalog, application);
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var control = table.Columns.Single(item => item.Source.Id == "25");
        var write = CascadeTreeWriteCompilation.Resolve(model, table, page, control);
        Assert.True(write.Definition is not null, write.Reason);
        var binding = Assert.Single(RelationPropagationCompilation.DerivedBindings(model),
            item => item.Source.Source.Id == "2" && item.Foreign.Source.Id == "25");
        Assert.Equal("301", binding.SelfTreePageId);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-stored-condition-tree");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, application);
            var code = await File.ReadAllTextAsync(Path.Combine(generated, "Services/StoredScopeTreeSourceService.g.cs"));
            Assert.Contains("CascadeCondition201_25", code);
            Assert.Contains("company_name", code);
            Assert.Contains("CascadeOptions201_25Async", code);
            Assert.Contains("CascadePath201_25Async", code);
            Assert.Contains("ImportCascade201_25Async", code);
            Assert.Contains("ExcelCascadeTreeId", code);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type = assembly.GetType(application + ".Generated.GeneratedRelationMaintenance", true)!;
            var maintenance = Assert.IsType<RelationMaintenanceCatalog>(type.GetProperty("Catalog")!.GetValue(null));
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var plans = Assert.IsAssignableFrom<System.Collections.IDictionary>(
                maintenance.GetType().GetProperty("Plans", hidden)!.GetValue(maintenance));
            var plan = plans["2"]!;
            Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
            var read = plan.GetType().GetProperty("Read")!.GetValue(plan)!;
            var sql = Assert.IsType<string>(read.GetType().GetMethod("Expression", hidden)!.Invoke(read, ["tree_name"]));
            Assert.Contains("WITH RECURSIVE", sql);
            Assert.True(sql.Split(".`company_name` LIKE", StringSplitOptions.None).Length >= 3, sql);
            Assert.Equal(account, sql.Contains("b.`store_id`", StringComparison.Ordinal));
            Assert.Contains("tree_name", maintenance.MixedSourceColumns["stored_scope_tree_source"]);

            var reverse = Assert.IsAssignableFrom<System.Collections.IEnumerable>(read.GetType().GetProperty("Reverse", hidden)!.GetValue(read));
            var target = Assert.Single(reverse.Cast<object>(), item => item.GetType().GetProperty("TargetTable")!.GetValue(item) as string == "stored_scope_tree_tree");
            var outputs = Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlySet<string>>>(target.GetType().GetProperty("Outputs")!.GetValue(target));
            Assert.Contains("company_name", outputs["tree_name"]);
            var reverseSql = Assert.IsType<string>(target.GetType().GetProperty("TargetPredicate", hidden)!.GetValue(target));
            Assert.DoesNotContain("company_name", reverseSql);
            if (global && account)
            {
                var packaged = Path.Combine(directory, "full");
                new ApplicationPackager().Create(catalog, packaged, application, NonRedundantApplicationFixture.Root());
                foreach (var operation in new[] { "restore", "build" })
                    await NonRedundantApplicationFixture.BuildAsync(packaged, operation);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>实时叶名筛选从生成程序集加载原目标页，并给每层绑定请求账号。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Frozen_realtime_tree_checks_the_stored_filter_for_every_ancestor(bool global)
    {
        const string application = "Example.RealtimeStoredConditionTree";
        var catalog = Catalog(global, account: true);
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 0;
        catalog.ConfigPages.Single(page => page.Id == "201").WhereSql += " AND tree_name LIKE '叶%'";
        var model = GenerationModel.Create(catalog, application);
        var sourcePage = Assert.Single(model.Tables.Single(table => table.Source.Id == "2").Pages);
        Assert.Contains("tree_name", sourcePage.Condition!.SelfTreeFields);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-realtime-stored-condition-tree");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), application);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(application + ".Generated.Services.StoredScopeTreeSourceService", true)!;
            var plan = Assert.IsType<NonRedundantReadPlan>(service.GetField("CrossConditionPlan201",
                BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
            var actor = new RuntimeActor(7, "测试账号", false, catalog.YzProjectId, "5");
            Assert.Throws<UnauthorizedAccessException>(() => plan.BindAccount(actor));
            var entity = assembly.GetTypes().Single(type => type.Name == "StoredScopeTreeSource");
            typeof(StoredConditionSelfTreeTests).GetMethod(nameof(VerifyRealtimeScope), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(entity).Invoke(null, [plan, sourcePage.Condition, actor with { StoreId = 38 }]);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>直接渲染原页面查询，核对递归条件与参数绑定，不连接外部数据库。</summary>
    private static void VerifyRealtimeScope<TEntity>(NonRedundantReadPlan plan, FixedPageCondition condition,
        RuntimeActor actor) where TEntity : class
    {
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" });
        var sqlCondition = FixedConditionSqlPlan.Compile(condition.Syntax, condition.Types).BindAccount(actor);
        var sql = NonRedundantCrossTableScopeSql.ApplyCondition(session.Select<TEntity>(), session, plan.BindAccount(actor),
            sqlCondition, "tree_scope", actor.ProjectId).ToSql();
        Assert.Contains("WITH RECURSIVE", sql);
        Assert.True(sql.Split(".`company_name` LIKE", StringSplitOptions.None).Length >= 3, sql);
        Assert.Contains("`store_id`=@", sql);
        Assert.DoesNotContain("可见%", sql);
    }

    /// <summary>拒绝错误字典终点及无持久账号归属的回填，保持完整生成的授权边界。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rejects_mismatched_cache_or_missing_row_account(bool wrongTerminal)
    {
        var catalog = Catalog(global: true, account: !wrongTerminal);
        if (wrongTerminal)
        {
            catalog.ConfigColumns.Single(column => column.Id == "39").Extra["columnFullName"] =
                JsonSerializer.SerializeToElement("company.id");
            var tree = catalog.ConfigTables.Single(table => table.Id == "3");
            var page = catalog.ConfigPages.Single(item => item.Id == "301");
            var name = catalog.ConfigColumns.Single(column => column.Id == "32");
            Assert.Throws<NotSupportedException>(() => GlobalCrossTableTarget.RequireSelfTreeName(catalog, tree, page, name));
            return;
        }
        catalog.ConfigPages.Single(page => page.Id == "201").WhereSql = "yz_project_id=@current_yz_project_id";
        var model = GenerationModel.Create(catalog, "Example.RejectedTreeScope");
        var source = model.Tables.Single(table => table.Source.Id == "2");
        Assert.NotNull(RedundantSelfTreeSubset.Reason(model, source, Assert.Single(source.Pages)));
    }

    /// <summary>原自树节点可显示同项目已存名称，生成宿主重建实际候选范围及维护。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(false,true,true)]
    [InlineData(true,false,false)]
    [InlineData(true,true,true)]
    public Task Frozen_tree_displays_the_published_project_cache(bool redundant,bool account,bool typed)=>
        CheckPublishedTreeCache(redundant,account,typed,globalTarget:false,globalSource:false);

    /// <summary>项目及全局来源使用全局冗余树的已存文本名称，门店条件可独立于显示列筛选。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(false,true,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    [InlineData(true,true,true)]
    public Task Frozen_tree_displays_the_published_global_text_cache(bool redundant,bool account,bool globalSource)=>
        CheckPublishedTreeCache(redundant,account,typed:false,globalTarget:true,globalSource);

    /// <summary>全局标量名称页只设门店条件时，同样按来源行归属维护祖先路径。</summary>
    [Fact]
    public Task Frozen_global_scalar_tree_keeps_account_only_scope()=>
        CheckPublishedTreeCache(redundant:true,account:true,typed:true,globalTarget:true,globalSource:false);

    /// <summary>自树有固定状态条件时，普通业务来源的全局标量名称沿实际祖先范围回填。</summary>
    [Fact]
    public Task Frozen_global_scalar_tree_keeps_fixed_ancestor_scope()=>
        CheckPublishedTreeCache(redundant:true,account:false,typed:true,globalTarget:true,globalSource:false);

    private static async Task CheckPublishedTreeCache(bool redundant,bool account,bool typed,bool globalTarget,bool globalSource)
    {
        const string ns="Example.StoredTreeName";
        var catalog=Catalog(globalTarget,account);
        var source=catalog.ConfigTables.Single(item=>item.Id=="2");
        var target=catalog.ConfigTables.Single(item=>item.Id=="3");
        var upstream=catalog.ConfigTables.Single(item=>item.Id=="4");
        source.IsRongyu=redundant?1:0;
        if(globalSource)source.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(!globalTarget)
        {
            upstream.IsRongyu=0;
            catalog.ConfigPages.Single(item=>item.Id=="401").WhereSql+=" AND name<>''";
        }
        catalog.ConfigPageColumns.Single(item=>item.Id=="4001").IsShow=1;
        var stored=catalog.ConfigColumns.Single(item=>item.Id=="39");
        var foreign=catalog.ConfigColumns.Single(item=>item.Id=="38");
        var targetPage=catalog.ConfigPages.Single(item=>item.Id=="301");
        if(typed)
        {
            catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",YzProjectId=catalog.YzProjectId,
                ColumnName="reference_code",LogicalType="decimal"});
            catalog.ConfigPageColumns.Add(new(){Id="40145",ConfigPageId="401",ConfigColumnId="45",
                YzProjectId=catalog.YzProjectId,IsShow=1});
            foreign.ControlDetail="""{"pageId":"401","tableId":"4","nameField":"reference_code"}""";
            stored.ColumnName="company_reference_code";
            stored.LogicalType="decimal";
            stored.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.reference_code");
        }
        if(globalTarget)
            targetPage.WhereSql=account?"status=1 AND store_id=@current_store_id":"status=1";
        else if(typed)
            targetPage.WhereSql=targetPage.WhereSql.Replace("company_name LIKE '可见%'","company_reference_code>=12.34",StringComparison.Ordinal);
        else
            targetPage.WhereSql=targetPage.WhereSql.Replace("company_name LIKE '可见%'","status=1",StringComparison.Ordinal);
        Assert.Equal("401",globalTarget?GlobalCachedRelationSource.RequireCache(catalog,target,stored).Page.Id:
            ProjectScopedSingleRelationTarget.Resolve(catalog,target,foreign,upstream)?.Page.Id);
        var display=new PageColumnMetadata{Id="30139",ConfigPageId="301",ConfigColumnId=stored.Id,
            YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1};
        catalog.ConfigPageColumns.Add(display);
        var control=catalog.ConfigColumns.Single(item=>item.Id=="25");
        var detail=JsonNode.Parse(control.ControlDetail)!;
        detail["selfTree"]!["nameField"]=stored.ColumnName;
        control.ControlDetail=detail.ToJsonString();
        var sourcePage=catalog.ConfigPages.Single(item=>item.Id=="201");
        if(!redundant)sourcePage.WhereSql+=" AND tree_name LIKE '12%'";

        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id==source.Id);
        var page=Assert.Single(table.Pages);
        var column=table.Columns.Single(item=>item.Source.Id==control.Id);
        var read=CascadeTreeReadCompilation.Resolve(model,table,page,column);
        Assert.True(read.Definition is not null,read.Reason);
        Assert.Equal(stored.Id,read.Definition.Name.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-project-tree-stored-name");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var code=await File.ReadAllTextAsync(Path.Combine(output,"Services/StoredScopeTreeSourceService.g.cs"));
            Assert.Contains(typed?"row.CompanyReferenceCode":"row.CompanyName",code);
            Assert.Contains("CascadeOptions201_25Async",code);
            Assert.Contains("CascadePath201_25Async",code);
            Assert.Contains("ImportCascade201_25Async",code);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.StoredScopeTreeSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Export201Async"));
            if(redundant)
            {
                var maintain=Assert.IsType<RelationMaintenanceCatalog>(assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!
                    .GetProperty("Catalog")!.GetValue(null));
                Assert.Contains(stored.ColumnName,maintain.MixedSourceColumns["stored_scope_tree_tree"]);
                Assert.Contains("tree_name",maintain.MixedSourceColumns["stored_scope_tree_source"]);
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                    maintain.GetType().GetProperty("Plans",flags)!.GetValue(maintain));
                var plan=plans["2"]!;
                Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                var readPlan=Assert.IsType<MySqlNonRedundantReadPlan>(plan.GetType().GetProperty("Read")!.GetValue(plan));
                var sql=Assert.IsType<string>(readPlan.GetType().GetMethod("Expression",flags)!.Invoke(readPlan,["tree_name"]));
                Assert.Contains("WITH RECURSIVE",sql);
                Assert.Contains(".`"+stored.ColumnName+"`",sql);
                Assert.Equal(account,sql.Contains("b.`store_id`",StringComparison.Ordinal));
                if(globalTarget&&typed&&!account)
                {
                    Assert.True(sql.Split(".`status`",StringSplitOptions.None).Length>=3);
                    var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                        readPlan.GetType().GetProperty("Reverse",flags)!.GetValue(readPlan));
                    Assert.Contains(reverse.Cast<object>(),entry=>
                        entry.GetType().GetProperty("TargetTable")!.GetValue(entry) is "stored_scope_tree_tree"&&
                        entry.GetType().GetProperty("Outputs")!.GetValue(entry) is IReadOnlyDictionary<string,IReadOnlySet<string>> fields&&
                        fields.TryGetValue("tree_name",out var dependencies)&&dependencies.Contains("status"));
                    var publishedCondition=targetPage.WhereSql;
                    targetPage.WhereSql="";
                    Assert.False(SelfTreeCache.UsesWholePath(catalog,source,targetPage.Id,stored.Id));
                    targetPage.WhereSql=publishedCondition;
                }
                if(globalTarget&&account)
                {
                    var original=sourcePage.WhereSql;
                    sourcePage.WhereSql=original.Replace(" AND store_id=@current_store_id","",StringComparison.Ordinal);
                    var error=Assert.Throws<InvalidOperationException>(()=>SelfTreeCache.Compile(catalog,source.Id,control.Id,targetPage.Id));
                    Assert.Contains("物理账号归属",error.Message);
                    sourcePage.WhereSql=original;
                }
                if(!account||globalSource)
                {
                    var package=Path.Combine(directory,"package");
                    new ApplicationPackager().Create(catalog,package,ns,NonRedundantApplicationFixture.Root());
                    foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(package,operation);
                }
            }
            display.IsShow=display.IsEdit=0;
            IReadOnlyList<GenerationCapabilityGap>? gaps=null;
            var rejection=Record.Exception(()=>
                gaps=GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,ns)));
            if(rejection is null)Assert.NotEmpty(gaps!);
            else Assert.IsType<InvalidOperationException>(rejection);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    private static MetadataCatalog Catalog(bool global, bool account)
    {
        var catalog = NonRedundantSelfTreeTests.Catalog("stored_scope_tree");
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 1;
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        var targetPage = catalog.ConfigPages.Single(page => page.Id == "301");
        catalog.ConfigTables.Add(new() { Id = "4", TableName = "stored_scope_tree_company", IsRongyu = 1 });
        var dictionary = catalog.ConfigTables.Single(table => table.Id == "4");
        catalog.ConfigColumns.AddRange([
            new() { Id = "41", ConfigTableId = "4", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "42", ConfigTableId = "4", ColumnName = "name", LogicalType = "string" },
            new() { Id = "43", ConfigTableId = "4", ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "38", ConfigTableId = "3", ColumnName = "company_id", LogicalType = "string", ControlKind = "List",
                LinkConfigTableId = "4", ControlDetail = JsonSerializer.Serialize(new { tableId = "4", pageId = "401", nameField = "name" }) },
            new() { Id = "39", ConfigTableId = "3", ColumnName = "company_name", LogicalType = "string",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("company.name") } }
        ]);
        catalog.ConfigPages.Add(new() { Id = "401", ConfigTableId = "4", WhereSql = global ? "" : "yz_project_id=@current_yz_project_id" });
        catalog.ConfigPageColumns.AddRange([
            new() { Id = "4001", ConfigPageId = "401", ConfigColumnId = "42" },
            new() { Id = "3008", ConfigPageId = "301", ConfigColumnId = "38" }
        ]);
        if (global)
        {
            foreach (var table in new[] { target, dictionary })
                table.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.RemoveAll(column => column.Id is "33" or "43");
            targetPage.WhereSql = "status=1";
        }
        targetPage.WhereSql += " AND company_name LIKE '可见%'";
        if (account)
        {
            catalog.ConfigColumns.AddRange([
                new() { Id = "29", ConfigTableId = "2", ColumnName = "store_id", LogicalType = "int64" },
                new() { Id = "310", ConfigTableId = "3", ColumnName = "store_id", LogicalType = "int64" }
            ]);
            sourcePage.WhereSql += " AND store_id=@current_store_id";
            targetPage.WhereSql += " AND store_id=@current_store_id";
        }
        return RedundantMultiNameCacheTests.Published(catalog);
    }
}
