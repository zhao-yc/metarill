using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>非冗余自树沿原生成器和控件，只持久化叶子ID并批量派生名称／完整路径。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class NonRedundantSelfTreeTests
{
    /// <summary>业务表沿自树节点读取已配置的普通字段，生成读取和维护目录均保留实际节点页。</summary>
    [Theory]
    [InlineData(0, "project")]
    [InlineData(1, "project")]
    [InlineData(0, "global")]
    [InlineData(1, "global")]
    [InlineData(0, "global-project")]
    [InlineData(1, "global-project")]
    [InlineData(0, "global", true)]
    [InlineData(0, "global-project", true)]
    [InlineData(1, "global", true)]
    [InlineData(1, "global-project", true)]
    [InlineData(0, "project", true)]
    [InlineData(1, "project", true)]
    [InlineData(0, "project", true, true)]
    [InlineData(1, "global-project", true, true)]
    public async Task Ordinary_join_reloads_own_self_tree_node_from_generated_catalog(int storage, string scope,
        bool globalSource = false, bool legacyPath = false)
    {
        const string projectNamespace = "Example.OwnTree";
        var catalog = Catalog("own_tree", automatic: true);
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = storage;
        catalog.ConfigColumns.AddRange([
            new() { Id = "27", ConfigTableId = "2", ColumnName = "leaf_status", Name = "节点状态", LogicalType = "int32",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement(legacyPath ? " \t TrEe_ID.StAtUs \r\n" : "tree.status") } },
            new() { Id = "28", ConfigTableId = "2", ColumnName = "store_id", LogicalType = "int64" },
            new() { Id = "38", ConfigTableId = "3", ColumnName = "store_id", LogicalType = "int64" }
        ]);
        foreach (var page in catalog.ConfigPages) page.WhereSql += " AND store_id=@current_store_id";
        catalog.ConfigPageColumns.Add(new() { Id = "20127", ConfigPageId = "201", ConfigColumnId = "27", IsShow = 1, IsEdit = 0,
            Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1) } });
        PublishJoinedTreeDictionary(catalog, scope);
        if (globalSource)
        {
            catalog.ConfigTables.Single(table => table.Id == "2").Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            if (scope == "project") RedundantMultiNameCacheTests.Published(catalog);
            if (scope == "global")
            {
                catalog.ConfigColumns.RemoveAll(column => column.ConfigTableId == "2" && column.ColumnName == "yz_project_id");
                catalog.ConfigPages.Single(page => page.Id == "201").WhereSql = "store_id=@current_store_id";
            }
        }
        if (scope != "project" || globalSource) new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-own-tree");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), projectNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if (storage == 0)
            {
                var service = assembly.GetType(projectNamespace + ".Generated.Services.OwnTreeSourceService", true)!;
                foreach (var field in new[] { "ReadPlan201", "ExportReadPlan201" })
                {
                    var plan = (NonRedundantReadPlan)service.GetField(field, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                    Assert.Equal("int32", plan.OutputTypes["leaf_status"]);
                    Assert.True(plan.RequiresAccount);
                    plan.RequireScalarLabelOrigin("leaf_status");
                }
            }
            else
            {
                var maintenance = (Metarill.Data.Relations.RelationMaintenanceCatalog)assembly
                    .GetType(projectNamespace + ".Generated.GeneratedRelationMaintenance", true)!
                    .GetProperty("Catalog")!.GetValue(null)!;
                Assert.Contains("leaf_status", maintenance.MixedSourceColumns["own_tree_source"]);
                Assert.Contains("own_tree_tree", maintenance.MixedTargets);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>真实生成的读取和维护目录均能在宿主初始化时重建自树叶名联接。</summary>
    [Theory]
    [InlineData(0, "project")]
    [InlineData(1, "project")]
    [InlineData(0, "global")]
    [InlineData(1, "global")]
    [InlineData(0, "global-project")]
    [InlineData(1, "global-project")]
    [InlineData(0, "global", true)]
    [InlineData(1, "global", true)]
    [InlineData(0, "global-project", true)]
    [InlineData(1, "global-project", true)]
    [InlineData(0, "project", true)]
    [InlineData(1, "project", true)]
    [InlineData(0, "global", true, true)]
    [InlineData(1, "global", true, true)]
    [InlineData(0, "global-project", true, true)]
    [InlineData(1, "global-project", true, true)]
    [InlineData(0, "project", true, true)]
    [InlineData(1, "project", true, true)]
    public Task Ordinary_join_reloads_self_tree_scope_from_generated_catalog(int storage, string scope,
        bool globalIntermediate = false, bool scalarOnly = false) =>
        VerifyJoinedSelfTree(storage,scope,globalIntermediate,scalarOnly,globalSource:false);

    /// <summary>全局消费者按实际中间页面和树字典生成读取及冗余维护目录。</summary>
    [Theory]
    [InlineData(0,"global",false)]
    [InlineData(1,"global",false)]
    [InlineData(0,"global",true)]
    [InlineData(1,"global",true)]
    [InlineData(0,"global-project",false)]
    [InlineData(1,"global-project",false)]
    [InlineData(0,"global-project",true)]
    [InlineData(1,"global-project",true)]
    [InlineData(0,"project",false)]
    [InlineData(1,"project",false)]
    [InlineData(0,"project",true)]
    [InlineData(1,"project",true)]
    [InlineData(0,"global-project",false,true)]
    [InlineData(1,"project",true,true)]
    public Task Global_consumer_reloads_a_join_through_an_actual_self_tree_page(int storage,string scope,bool scalarOnly,
        bool legacyPath=false) =>
        VerifyJoinedSelfTree(storage,scope,globalIntermediate:true,scalarOnly,globalSource:true,legacyPath:legacyPath);

    /// <summary>冗余中间记录的叶名和普通字段仍使用实际的树范围与维护目录。</summary>
    [Theory]
    [InlineData(0,"global",false,false,"List")]
    [InlineData(1,"global",true,false,"List")]
    [InlineData(0,"global",true,true,"SelectPage")]
    [InlineData(1,"global",false,true,"SelectPage")]
    [InlineData(0,"global-project",true,false,"SelectPage")]
    [InlineData(1,"global-project",false,false,"SelectPage")]
    [InlineData(0,"global-project",false,true,"List")]
    [InlineData(1,"global-project",true,true,"List")]
    [InlineData(0,"project",false,true,"SelectPage")]
    [InlineData(1,"project",true,true,"List")]
    public Task Tree_join_reloads_a_published_stored_intermediate(int storage,string scope,bool scalarOnly,bool globalSource,
        string intermediateControl) => VerifyJoinedSelfTree(storage,scope,globalIntermediate:true,scalarOnly,globalSource,
        storedIntermediate:true,intermediateControl:intermediateControl);

    /// <summary>只有常量范围的共享中间页也须在生成宿主重建固定联接。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public Task Tree_join_reloads_a_fixed_stored_intermediate(int storage) => VerifyJoinedSelfTree(storage,"global",
        globalIntermediate:true,scalarOnly:false,globalSource:false,storedIntermediate:true,fixedIntermediate:true);

    /// <summary>项目内冗余中间页的叶名和普通字段仍须按实际字典及登录账号联接。</summary>
    [Theory]
    [InlineData(0,"project",false,"List")]
    [InlineData(1,"project",true,"SelectPage")]
    [InlineData(0,"global",true,"SelectPage")]
    [InlineData(1,"global",false,"List")]
    [InlineData(0,"global-project",false,"SelectPage")]
    [InlineData(1,"global-project",true,"List")]
    [InlineData(0,"project",true,"List",true)]
    [InlineData(1,"global-project",true,"List",true)]
    public Task Tree_join_reloads_a_project_stored_intermediate(int storage,string scope,bool scalarOnly,string intermediateControl,
        bool legacyPath=false) =>
        VerifyJoinedSelfTree(storage,scope,globalIntermediate:false,scalarOnly,globalSource:false,
            storedIntermediate:true,intermediateControl:intermediateControl,legacyPath:legacyPath);

    /// <summary>项目内非冗余中间页有原账号或常量过滤时，生成包读取和维护都保留实际选中的页面。</summary>
    [Theory]
    [InlineData(0,"project",false,"List")]
    [InlineData(1,"project",true,"SelectPage")]
    [InlineData(0,"global",true,"SelectPage")]
    [InlineData(1,"global",false,"List")]
    [InlineData(0,"global-project",false,"SelectPage")]
    [InlineData(1,"global-project",true,"List")]
    [InlineData(0,"global",false,"List",true)]
    [InlineData(1,"global",true,"SelectPage",true)]
    public Task Tree_join_reloads_a_project_realtime_intermediate(int storage,string scope,bool scalarOnly,string intermediateControl,
        bool fixedIntermediate=false) => VerifyJoinedSelfTree(storage,scope,globalIntermediate:false,scalarOnly,globalSource:false,
            intermediateControl:intermediateControl,fixedIntermediate:fixedIntermediate,projectRealtimeIntermediate:true);

    /// <summary>标准发布入口重建全局业务来源经项目内中间页的实时读取和缓存维护。</summary>
    [Theory]
    [InlineData(0,"project",false,false,"List")]
    [InlineData(1,"project",true,true,"SelectPage")]
    [InlineData(0,"global",true,true,"SelectPage")]
    [InlineData(1,"global-project",false,false,"List")]
    public Task Global_business_join_reloads_a_project_intermediate(int storage,string scope,bool scalarOnly,bool storedIntermediate,
        string intermediateControl) => VerifyJoinedSelfTree(storage,scope,globalIntermediate:false,scalarOnly,globalSource:true,
            storedIntermediate,intermediateControl,projectRealtimeIntermediate:!storedIntermediate);

    /// <summary>正式生成入口接通全局树联接 ID 的自动副列、回显和传播，不增加提交字段。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public Task Global_tree_join_id_companion_is_published_with_generated_web_and_maintenance(bool explicitCompanion,
        bool legacyPath=false) =>
        VerifyJoinedSelfTree(1,"global-project",globalIntermediate:true,scalarOnly:true,globalSource:true,
            joinedId:true,explicitCompanion:explicitCompanion,legacyPath:legacyPath);

    private static async Task VerifyJoinedSelfTree(int storage,string scope,bool globalIntermediate,bool scalarOnly,bool globalSource,
        bool storedIntermediate=false,string intermediateControl="List",bool fixedIntermediate=false,bool projectRealtimeIntermediate=false,
        bool joinedId=false,bool explicitCompanion=false,bool legacyPath=false)
    {
        const string projectNamespace = "Example.JoinedTree";
        var output = joinedId ? "source_branch_id" : scalarOnly ? "source_status" : "source_label";
        var outputType = joinedId ? "int64" : scalarOnly ? "int32" : "string";
        var path = legacyPath
            ? " \t SoUrCe_ID." + (joinedId ? "TrEe_ID.BrAnCh_ID" : scalarOnly ? "TrEe_ID.StAtUs" : "TrEe_NaMe") + " \r\n"
            : joinedId ? "source.tree.branch_id" : scalarOnly ? "source.tree.status" : "source.tree_name";
        var catalog = Catalog("joined_tree", "int64");
        if (legacyPath) catalog.ConfigColumns.Single(column => column.Id == "26").Extra["columnFullName"] =
            JsonSerializer.SerializeToElement(" \t TrEe_ID.NaMe \r\n");
        if(joinedId)catalog.ConfigColumns.AddRange([
            new() { Id = "380", ConfigTableId = "3", ColumnName = "branch_id", LogicalType = "int64" },
            new() { Id = "381", ConfigTableId = "3", ColumnName = "branch_name", LogicalType = "string", ColumnLength = "80" }
        ]);
        catalog.ConfigTables.Add(new() { Id = "4", TableName = "joined_tree_consumer", IsRongyu = storage });
        catalog.ConfigColumns.AddRange([
            new() { Id = "41", ConfigTableId = "4", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "42", ConfigTableId = "4", ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "43", ConfigTableId = "4", ColumnName = "source_id", LogicalType = "int64", LinkConfigTableId = "2" },
            new() { Id = "44", ConfigTableId = "4", ColumnName = output, Name = scalarOnly ? "节点状态" : "树叶名称", LogicalType = outputType,
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement(path) } },
            new() { Id = "45", ConfigTableId = "4", ColumnName = "store_id", LogicalType = "int64" },
            new() { Id = "38", ConfigTableId = "3", ColumnName = "store_id", LogicalType = "int64" }
        ]);
        catalog.ConfigPages.Single(page => page.Id == "301").WhereSql += " AND store_id=@current_store_id";
        catalog.ConfigPages.Add(new() { Id = "401", ConfigTableId = "4", IsExport = 1, WhereSql = "store_id=@current_store_id" });
        catalog.ConfigPageColumns.Add(new() { Id = "40144", ConfigPageId = "401", ConfigColumnId = "44", IsShow = 1, IsEdit = 0,
            Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1) } });
        if(explicitCompanion)
        {
            catalog.ConfigColumns.Add(new(){Id="47",ConfigTableId="4",ColumnName="source_branch_name",LogicalType="string",
                ControlKind="Text",ColumnLength="96"});
            catalog.ConfigPageColumns.Add(new(){Id="40147",ConfigPageId="401",ConfigColumnId="47",IsShow=1,IsEdit=0});
        }
        PublishJoinedTreeDictionary(catalog, scope);
        if(fixedIntermediate)
        {
            catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql="status=1";
            catalog.ConfigPages.Single(page=>page.Id=="401").WhereSql="";
        }
        if (globalIntermediate||storedIntermediate||projectRealtimeIntermediate)
        {
            if(scope=="project")RedundantMultiNameCacheTests.Published(catalog);
            var intermediate=catalog.ConfigTables.Single(table => table.Id == "2");
            if(globalIntermediate)intermediate.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            var relation = catalog.ConfigColumns.Single(column => column.Id == "43");
            relation.ControlKind = intermediateControl;
            relation.ControlDetail = "{\"tableId\":\"2\",\"pageId\":\"201\",\"nameField\":\"name\"}";
            catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == (scalarOnly ? "25" : "26")).IsShow = 1;
            if (globalIntermediate&&scope=="global")
            {
                catalog.ConfigColumns.RemoveAll(column => column.Id == "23");
                catalog.ConfigPages.Single(page => page.Id == "201").WhereSql = "";
            }
            if(storedIntermediate||projectRealtimeIntermediate)
            {
                intermediate.IsRongyu=storedIntermediate?1:0;
                catalog.ConfigColumns.Add(new(){Id="28",ConfigTableId=intermediate.Id,ColumnName="store_id",LogicalType="int64"});
                var dictionary=catalog.ConfigPages.Single(page=>page.Id=="201");
                var ownerScope=fixedIntermediate?"store_id=1":"store_id=@current_store_id";
                dictionary.WhereSql=string.Join(" AND ",new[]{dictionary.WhereSql,ownerScope}.Where(term=>term.Length>0));
                if(intermediateControl=="SelectPage")dictionary.Extra["type"]=JsonSerializer.SerializeToElement(1);
                if(!scalarOnly)
                    catalog.ConfigPages.Add(new(){Id="202",ConfigTableId=intermediate.Id,YzProjectId=dictionary.YzProjectId,
                        YzAdminTypeId=dictionary.YzAdminTypeId,WhereSql=dictionary.WhereSql});
            }
            catalog.ConfigPageColumns.Add(new() { Id = "40143", ConfigPageId = "401", ConfigColumnId = "43", IsShow = 1, IsEdit = 0 });
        }
        if(globalSource)
        {
            catalog.ConfigTables.Single(table=>table.Id=="4").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            if(scope=="global"&&globalIntermediate)catalog.ConfigColumns.RemoveAll(column=>column.Id=="42");
            else catalog.ConfigPages.Single(page=>page.Id=="401").WhereSql+=" AND yz_project_id=@current_yz_project_id";
        }
        if(storage==1&&(globalSource||storedIntermediate||projectRealtimeIntermediate))
            catalog.ConfigColumns.Add(new() { Id="46",ConfigTableId="4",ColumnName="source_name",LogicalType="string",
                    Extra=new() { ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                        ["columnFullName"]=JsonSerializer.SerializeToElement("source.name") } });
        if (scope != "project" || globalIntermediate || storedIntermediate || projectRealtimeIntermediate) new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-joined-tree");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), projectNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if (storage == 0)
            {
                var service = assembly.GetType(projectNamespace + ".Generated.Services.JoinedTreeConsumerService", true)!;
                var plan = (NonRedundantReadPlan)service.GetField("ReadPlan401", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                Assert.Equal(outputType, plan.OutputTypes[output]);
                Assert.Equal(!fixedIntermediate,plan.RequiresAccount);
                plan.RequireScalarLabelOrigin(output);
                var generated = await File.ReadAllTextAsync(Path.Combine(directory, "generated/Services/JoinedTreeConsumerService.g.cs"));
                if(!fixedIntermediate)
                {
                    Assert.Contains("ReadPlan401.BindAccount(actor)", generated);
                    Assert.Contains("ExportReadPlan401.BindAccount(actor)", generated);
                }
                if(storedIntermediate&&!globalIntermediate||projectRealtimeIntermediate)
                {
                    const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
                    var mysql=typeof(NonRedundantReadPlan).GetProperty("MySql",hidden)!.GetValue(plan)!;
                    var sql=mysql.GetType().GetProperty("From",hidden)!.GetValue(mysql)!.ToString()+
                        mysql.GetType().GetMethod("Expression",hidden)!.Invoke(mysql,[output]);
                    Assert.Contains(".`store_id`",sql);
                    Assert.Contains("WITH RECURSIVE",sql);
                    if(storedIntermediate&&!scalarOnly)Assert.Contains("r0.`tree_name`",sql);
                }
            }
            else
            {
                var maintenance = (Metarill.Data.Relations.RelationMaintenanceCatalog)assembly
                    .GetType(projectNamespace + ".Generated.GeneratedRelationMaintenance", true)!
                    .GetProperty("Catalog")!.GetValue(null)!;
                Assert.True(maintenance.MixedSourceColumns.TryGetValue("joined_tree_consumer", out var fields));
                Assert.Contains(output, fields);
                Assert.Contains("joined_tree_source", maintenance.MixedTargets);
                Assert.Contains("joined_tree_tree", maintenance.MixedTargets);
                if(joinedId)
                {
                    Assert.Contains("source_branch_name",fields);
                    var vo=assembly.GetType(projectNamespace+".Generated.VOs.JoinedTreeConsumerPage401Vo",true)!;
                    var dto=assembly.GetType(projectNamespace+".Generated.DTOs.JoinedTreeConsumerPage401CreateRequest",true)!;
                    Assert.Equal(typeof(string),vo.GetProperty("SourceBranchName")!.PropertyType);
                    Assert.Null(dto.GetProperty("SourceBranchName"));
                }
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>通过原发布字段登记共享或按项目限定的树字典。</summary>
    private static void PublishJoinedTreeDictionary(MetadataCatalog catalog, string scope)
    {
        if (scope == "project") return;
        var tree = catalog.ConfigTables.Single(table => table.Id == "3");
        tree.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        if (scope == "global")
            catalog.ConfigPages.Single(page => page.Id == "301").WhereSql = "status=1 AND store_id=@current_store_id";
        RedundantMultiNameCacheTests.Published(catalog);
    }

    /// <summary>两种ID及父键交叉编译，显式／隐式名称都不写数据库、严格DTO或手写扩展。</summary>
    [Theory]
    [InlineData("string","string",false)][InlineData("string","int64",false)]
    [InlineData("int64","string",false)][InlineData("int64","int64",false)]
    [InlineData("string","string",true)][InlineData("string","int64",true)]
    [InlineData("int64","string",true)][InlineData("int64","int64",true)]
    [InlineData("string","int64",false,true)]
    public async Task Generates_scoped_reads_filters_and_only_physical_selected_id(string sourceType,string parentType,bool automatic,
        bool legacyPath=false)
    {
        var catalog=Catalog("nr_tree",sourceType,parentType,automatic);
        if (legacyPath) catalog.ConfigColumns.Single(column => column.Id == "26").Extra["columnFullName"] =
            JsonSerializer.SerializeToElement(" \t TrEe_ID.NaMe \r\n");
        var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.NonRedTree");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);
        Assert.DoesNotContain(MetadataStoragePolicy.ForTable(catalog,table.Source).PhysicalColumns,column=>column.ColumnName=="tree_name");Assert.DoesNotContain(page.Writable,column=>column.Source.ColumnName=="tree_name");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-nonred-self");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var entity=assembly.GetTypes().Single(type=>type.Name=="NrTreeSource");var attribute=entity.GetProperty("TreeName")!.GetCustomAttributes(typeof(FreeSql.DataAnnotations.ColumnAttribute),false).Cast<FreeSql.DataAnnotations.ColumnAttribute>().Single();Assert.True(attribute.IsIgnore);
            var create=assembly.GetTypes().Single(type=>type.Name=="NrTreeSourcePage201CreateRequest");Assert.Null(create.GetProperty("TreeName"));var vo=assembly.GetTypes().Single(type=>type.Name=="NrTreeSourcePage201Vo");Assert.NotNull(vo.GetProperty("TreeName"));Assert.NotNull(vo.GetProperty("TreeIdDisplayText"));
            var service=File.ReadAllText(Path.Combine(directory,"generated/Services/NrTreeSourceService.g.cs"));Assert.Contains("ReadCascadeFilters201Async",service);Assert.Contains("ProjectRead201Async",service);Assert.Contains("PathsAsync",service);Assert.Contains("session.InReadSnapshotAsync",service);Assert.Equal(before,JsonSerializer.Serialize(catalog));
            // 固定非冗余独立目标子集解除控件门禁；完整包仍要求显式项目／后台发布目录。
            Assert.DoesNotContain(GenerationCapabilityAudit.Collect(model),gap=>gap.Column=="tree_id");
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>全局树按固定目标条件发布，来源继续按项目；非物理名称和带项目变量的目标仍拒绝。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    [InlineData(false,true,true,"string")]
    [InlineData(true,true,true,"int64")]
    [InlineData(true,true,true,"string",true)]
    [InlineData(true,true,true,"int64",true)]
    [InlineData(false,true,true,null,false,true)]
    [InlineData(true,true,true,"int64",false,true)]
    [InlineData(true,true,true,"string",true,true)]
    public async Task Explicit_global_self_tree_publishes_with_original_fixed_scope(bool keepsProjectColumn,bool redundantSource,bool globalSource=false,string? sourceProjectType=null,bool projectTarget=false,bool exact=false)
    {
        var catalog = RedundantMultiNameCacheTests.Published(Catalog("nr_tree", automatic: true));
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        if (!projectTarget) target.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        var targetPage = catalog.ConfigPages.Single(page => page.ConfigTableId == target.Id);
        if (!keepsProjectColumn)
        {
            var project = catalog.ConfigColumns.Single(column => column.ConfigTableId == target.Id && column.ColumnName == "yz_project_id");
            catalog.ConfigColumns.Remove(project);
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == project.Id);
        }
        targetPage.WhereSql = projectTarget && sourceProjectType=="string"
            ? "yz_project_id=@current_yz_project_id AND status=1" : "status=1";
        if (!catalog.ConfigColumns.Any(column => column.ConfigTableId == target.Id && column.ColumnName == "status"))
            catalog.ConfigColumns.Add(new() { Id = "global_tree_status", ConfigTableId = target.Id, ColumnName = "status", LogicalType = "int32" });
        if(redundantSource)catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;
        if(globalSource)
        {
            catalog.ConfigTables.Single(table=>table.Id=="2").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            if(sourceProjectType is null)
                catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id");
            else
            {
                catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id").LogicalType=sourceProjectType;
                catalog.ConfigPages.Single(page=>page.Id=="201").IsDelete=1;
            }
            // 未声明显式项目条件时，生成的来源范围也必须使用真实行项目。
            catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="";
        }
        var authorization=exact?PublishSourceExactScope(catalog):null;
        var model = GenerationModel.Create(catalog, "Example.GlobalTree");
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = Assert.Single(source.Pages);
        var scope = CascadeTreeReadRenderer.Service(model, source, page);
        Assert.Contains("CascadeScope201_25", scope);
        Assert.Contains("RequirePagePermission(\"301\",\"list\")", scope);
        if(projectTarget)Assert.Contains("row.YzProjectId",scope);
        else Assert.DoesNotContain("row.YzProjectId", scope);
        if(redundantSource)Assert.Equal(targetPage.Id,Assert.Single(SelfTreePropagationCompilation.ForTable(model,source)).SelfTreePageId);
        if(globalSource)
        {
            Assert.True(GlobalCachedSourceCompilation.BindsActor(model));
            Assert.Contains("nr_tree_tree",MixedRelationPropagationCompilation.ForModel(model).MixedTargets);
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-global-self-tree");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), model.Namespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(model.Namespace + ".Generated.Services.NrTreeSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            if(globalSource)
            {
                var validate=service.GetMethod("ValidateActor",BindingFlags.NonPublic|BindingFlags.Static)!;
                var wrong=new RuntimeActor(1,"其它项目",true,"1","5");
                var refused=Assert.Throws<TargetInvocationException>(()=>validate.Invoke(null,[wrong]));
                Assert.IsType<UnauthorizedAccessException>(refused.InnerException);
            }
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
            using var runtime = new SharedExcelReadTransport(assembly, model.Namespace, "NrTreeSource",
                actor:authorization?.RequireActor(),authorization:authorization);
            AddNode(11, "上级");
            AddNode(12, "启用子项", 11);
            AddNode(13, "禁用子项", 11, 0);
            if(projectTarget)
            {
                AddNode(14,"启用子项",11,project:"2");
                AddNode(15,"其他项目子项",11,project:"2");
            }
            var header = ImportRenderer.Header(source.Columns.Single(column => column.Source.Id == "25"));
            var value = await runtime.Parse(new() { [header] = "上级/启用子项" });
            Assert.Equal("12", value["treeId"].GetString());
            await Assert.ThrowsAsync<Metarill.Core.Contracts.PageImportException>(() => runtime.Parse(new() { [header] = "上级/禁用子项" }));
            if(projectTarget)
                await Assert.ThrowsAsync<Metarill.Core.Contracts.PageImportException>(()=>runtime.Parse(new(){[header]="上级/其他项目子项"}));

            if(sourceProjectType is not null)
            {
                Assert.Equal("yz_project_id",Assert.Single(FixedPageQueryCompilation.For(source,page).IdentityScopes).Column.Source.ColumnName);
                var code=File.ReadAllText(Path.Combine(directory,"generated/Services/NrTreeSourceService.g.cs"));
                Assert.Equal(4,code.Split("不能修改来源记录项目归属。",StringSplitOptions.None).Length-1);
                Assert.Contains("entity.YzProjectId = long.Parse(actor.ProjectId",code);
                AddSource(100L,"本项目",catalog.YzProjectId,"许可范围");
                AddSource(101L,"其他项目","2","许可范围");
                if(exact)AddSource(102L,"其他权限范围",catalog.YzProjectId,"其他范围");
                var row=Assert.Single((await runtime.Export()).Rows);
                Assert.Contains("本项目",row);
                Assert.Contains("上级/启用子项",row);
            }
            else if(exact)
            {
                AddSource(100L,"共享许可行",null,"许可范围");
                AddSource(102L,"其他权限范围",null,"其他范围");
                Assert.Contains("共享许可行",Assert.Single((await runtime.Export()).Rows));
            }
            if(exact)
            {
                Assert.Equal("export",authorization!.LastScopeOperation);
                Assert.DoesNotContain("scope_key",ImportRenderer.Columns(page).Select(column=>column.Source.ColumnName));
                var vo=assembly.GetType(model.Namespace+".Generated.VOs."+page.Name+"Vo",true)!;
                Assert.Null(vo.GetProperty("ScopeKey"));
                var denial=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Update("""{"id":"102","name":"越出范围"}"""));
                Assert.Contains("数据不存在或无权限",denial.Message);
                Assert.Equal("update",authorization.LastScopeOperation);
                if(sourceProjectType is null)
                {
                    // 根目录的发布校验不能把自动叶名或联接缓存当成来源行的权限字段。
                    var metadata=catalog.ConfigPages.Single(item=>item.Id=="201");
                    var savedMatch=metadata.Extra["exactDataManageMatchField"];
                    var column=catalog.ConfigColumns.Single(item=>item.ColumnName=="scope_key");
                    try
                    {
                        metadata.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("tree_name");
                        Assert.Throws<NotSupportedException>(()=>GlobalCachedRelationSource.RequireSelfTree(catalog,source.Source));
                        metadata.Extra["exactDataManageMatchField"]=savedMatch;
                        column.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
                        Assert.Throws<NotSupportedException>(()=>GlobalCachedRelationSource.RequireSelfTree(catalog,source.Source));
                    }
                    finally
                    {
                        metadata.Extra["exactDataManageMatchField"]=savedMatch;
                        column.Extra.Remove("isJoinColumn");
                    }
                }
            }

            void AddSource(long id,string name,string? project,string scope)
            {
                var values=new Dictionary<string,object?>{["Id"]=id,["Name"]=name,["TreeId"]="12"};
                if(project is not null)values["YzProjectId"]=project;
                if(exact)values["ScopeKey"]=scope;
                runtime.Add("NrTreeSource",values);
            }

            // 全局候选允许不同归属的节点；项目内候选使用同一启用条件并要求真实行项目。
            void AddNode(long id, string name, long? parent = null, int status = 1, string? project=null)
            {
                var row = new Dictionary<string, object?>
                    { ["Id"] = id, ["Name"] = name, ["ParentNrTreeTreeId"] = parent, ["Status"] = status };
                if (keepsProjectColumn) row["YzProjectId"] = project??(projectTarget?catalog.YzProjectId:"2");
                runtime.Add("NrTreeTree", row);
            }

            if (keepsProjectColumn && !projectTarget)
            {
                // 限定当前项目的全局树要求业务来源也能证明真实行项目。
                targetPage.WhereSql = "yz_project_id=@current_yz_project_id";
                if (globalSource && sourceProjectType is null)
                {
                    var failure = Assert.Throws<InvalidOperationException>(() => new FrontendPackager().Validate(catalog));
                    Assert.Contains("限定项目的树需要来源表保留真实行项目归属", failure.Message);
                }
                else
                {
                    new FrontendPackager().Validate(catalog);
                }
            }
            targetPage.WhereSql = "status=@parent_id";
            Assert.Throws<InvalidOperationException>(() => new FrontendPackager().Validate(catalog));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>全局唯一业务键与来源行项目独立证明，公开候选、Excel 和维护使用同一目标。</summary>
    [Theory]
    [InlineData("int64",0,"ordinary",false,true)]
    [InlineData("string",0,"shared",false,false)]
    [InlineData("int64",1,"ordinary",false,false)]
    [InlineData("string",1,"shared",false,true)]
    [InlineData("string",1,"rowProject",false,false)]
    [InlineData("int64",1,"rowProject",true,true)]
    [InlineData("string",0,"rowProject",true,true)]
    [InlineData("string",0,"ordinary",false,true,0)]
    public async Task Global_self_tree_business_keys_keep_target_and_source_scopes(
        string keyType,int sourceStorage,string sourceScope,bool projectTarget,bool targetKeepsProject,int targetStorage=1)
    {
        const string ns="Example.GlobalTreeBusinessKey";
        var catalog=Catalog("global_business",parentType:keyType,automatic:true);
        var source=catalog.ConfigTables.Single(table=>table.Id=="2");
        var target=catalog.ConfigTables.Single(table=>table.Id=="3");
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="301");
        source.IsRongyu=sourceStorage;
        target.IsRongyu=targetStorage;
        if(!projectTarget)target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(sourceScope!="ordinary")
        {
            source.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            sourcePage.WhereSql=sourceScope=="rowProject"&&sourceStorage==0?"yz_project_id=@current_yz_project_id":"";
            if(sourceScope=="shared")catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id");
        }
        var targetProject=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="yz_project_id");
        if(!targetKeepsProject)
        {
            catalog.ConfigColumns.Remove(targetProject);
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==targetProject.Id);
        }
        targetPage.WhereSql="status=1";
        if(!catalog.ConfigColumns.Any(column=>column.ConfigTableId=="3"&&column.ColumnName=="status"))
            catalog.ConfigColumns.Add(new(){Id="global_business_status",ConfigTableId="3",ColumnName="status",LogicalType="int32"});
        targetPage.IsSave=1;
        targetPage.IsDelete=1;
        AddBusinessTreeKey(catalog,"3","25",keyType);
        if(targetStorage==0)
        {
            var parent=catalog.ConfigColumns.Single(column=>column.Id=="35");
            parent.ControlKind="CascadeTree";
            parent.ControlDetail=catalog.ConfigColumns.Single(column=>column.Id=="25").ControlDetail;
        }
        if(projectTarget)
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="project_index_member",configIndexId="alternate_tree_index",
                configColumnId=targetProject.Id,sortNo=20,yzProjectId=catalog.YzProjectId}));
        catalog.ConfigPageColumns.Add(new(){Id="301business",ConfigPageId="301",ConfigColumnId="alternate_tree_key",IsEdit=1});
        RedundantMultiNameCacheTests.Published(catalog);
        var model=GenerationModel.Create(catalog,ns);
        var sourceModel=model.Tables.Single(table=>table.Source.Id=="2");
        var pageModel=sourceModel.Pages.Single(page=>page.Source.Id=="201");
        var definition=CascadeTreeReadCompilation.Resolve(model,sourceModel,pageModel,sourceModel.Columns.Single(column=>column.Source.Id=="25"));
        Assert.True(definition.Definition is not null,definition.Reason);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-business-key");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type=assembly.GetType(ns+".Generated.Services.GlobalBusinessSourceService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            var code=await File.ReadAllTextAsync(Path.Combine(output,"Services/GlobalBusinessSourceService.g.cs"));
            Assert.Contains("RequirePagePermission(\"301\",\"list\")",code);
            Assert.Contains("ImportCascade201_25Async",code);
            Assert.Contains("ExcelCascadeTreeId(entity)",code);
            var scope=CascadeTreeReadRenderer.Service(model,sourceModel,pageModel);
            Assert.Equal(projectTarget,scope.Contains("row.YzProjectId",StringComparison.Ordinal));
            if(keyType=="string")Assert.Contains("ParseTextLeaf()",code);
            else
            {
                using var runtime=new SharedExcelReadTransport(assembly,ns,"GlobalBusinessSource");
                var dataProject=projectTarget?catalog.YzProjectId:"2";
                AddNode(11,111,"上级",null,dataProject);
                AddNode(12,112,"子项",111,dataProject);
                if(projectTarget)AddNode(13,112,"其它项目子项",111,"2");
                var header=ImportRenderer.Header(sourceModel.Columns.Single(column=>column.Source.Id=="25"));
                Assert.Equal("112",(await runtime.Parse(new(){[header]="上级/子项"}))["treeId"].GetString());
                if(projectTarget)
                    await Assert.ThrowsAsync<PageImportException>(()=>runtime.Parse(new(){[header]="上级/其它项目子项"}));

                void AddNode(long id,long key,string name,long? parent,string projectId)
                {
                    var row=new Dictionary<string,object?>
                        {["Id"]=id,["NodeBusinessKey"]=key,["Name"]=name,["Status"]=1,["ParentGlobalBusinessTreeId"]=parent};
                    if(targetKeepsProject)row["YzProjectId"]=projectId;
                    runtime.Add("GlobalBusinessTree",row);
                }
            }
            if(sourceStorage==1)
            {
                var targetCode=await File.ReadAllTextAsync(Path.Combine(output,"Services/GlobalBusinessTreeService.g.cs"));
                Assert.Contains("[\"node_business_key\"] = entity.NodeBusinessKey",targetCode);
                DerivedSelfTreeTests.AssertBusinessKeyMaintenance(assembly,ns,"2","global_business_tree",nameTable:null,
                    expectedProjectType:projectTarget?targetProject.LogicalType:"");
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }

        if(!projectTarget&&targetKeepsProject)
        {
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="project_index_member",configIndexId="alternate_tree_index",
                configColumnId=targetProject.Id,sortNo=20,yzProjectId=catalog.YzProjectId}));
            Assert.Throws<NotSupportedException>(()=>CascadeTreeStorageColumns.ResolveNodeKey(catalog,target,"node_business_key"));
            Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog));
        }
        if(projectTarget)
        {
            sourcePage.WhereSql="";
            catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id");
            Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog));
        }
    }

    /// <summary>候选、Excel 反查和导出的非字符串名称使用同一精确文本合同。</summary>
    [Theory]
    [InlineData("bool",true)]
    [InlineData("decimal",false)]
    [InlineData("double",true)]
    [InlineData("date",false)]
    [InlineData("datetime",true)]
    [InlineData("time",false)]
    [InlineData("bool",true,true)]
    [InlineData("double",true,true)]
    [InlineData("time",true,true)]
    [InlineData("string",true,true)]
    public async Task Scalar_self_tree_labels_roundtrip_through_generated_options_and_excel(string kind,bool globalTarget,bool cachedLabel=false)
    {
        var catalog=Catalog("typed_tree",automatic:true);
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=1;
        if(globalTarget)
        {
            var target=catalog.ConfigTables.Single(table=>table.Id=="3");
            target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql="status=1";
        }
        var label=catalog.ConfigColumns.Single(column=>column.Id=="32");
        label.LogicalType=kind;
        if(cachedLabel)ConfigurePublishedLabelCache(catalog,label);
        RedundantMultiNameCacheTests.Published(catalog);
        const string ns="Example.TypedSelfTree";
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        (object value,string expected)=kind switch
        {
            "string"=>("已存集团名称","已存集团名称"),
            "bool" when cachedLabel=>((object)false,"false"),
            "bool"=>((object)true,"true"),
            "decimal"=>((object)1234567890.123456m,"1234567890.123456"),
            "double"=>((object)0.125d,"0.125"),
            "date"=>((object)new DateTime(2026,11,18),"2026-11-18"),
            "datetime"=>((object)new DateTime(2026,11,18,13,14,15).AddTicks(1234560),"2026-11-18 13:14:15.123456"),
            "time"=>((object)new TimeSpan(1,3,12,0).Add(TimeSpan.FromTicks(1234560)),"27:12:00.123456"),
            _=>throw new InvalidOperationException("未知测试名称类型。")
        };
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-typed-self-tree");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor=new RuntimeActor(9,"自树候选",false,catalog.YzProjectId,"5");
            using var runtime=new SharedExcelReadTransport(assembly,ns,"TypedTreeSource",actor:actor,
                authorization:new CascadeTreeReadTests.TreeListOnly(actor));
            const long key=9007199254740998;
            var fields=new Dictionary<string,object?>{["Id"]=key,[GenerationModel.Pascal(label.ColumnName)]=value,["Status"]=1};
            if(!cachedLabel)fields["YzProjectId"]=catalog.YzProjectId;
            runtime.Add("TypedTreeTree",fields);
            runtime.Add("TypedTreeSource",new Dictionary<string,object?>{["Id"]=1L,["Name"]="来源",["TreeId"]=key,["YzProjectId"]=catalog.YzProjectId});
            var request=new CascadeTreeOptionsRequest{LevelKey="selfTree-0",SelectedPath=JsonSerializer.SerializeToElement(new{parentId=""})};
            var option=Assert.Single(await runtime.CascadeOptions("25",request));
            Assert.Equal(expected,option.Name);
            Assert.Equal(option.Name,option.Text);
            Assert.Equal("9007199254740998",option.Id);
            var path=await runtime.CascadePath("25",new(){LeafId=JsonSerializer.SerializeToElement(option.Id)});
            Assert.Equal(expected,Assert.Single(path.Path).Name);
            var header=ImportRenderer.Header(model.Tables.Single(table=>table.Source.Id=="2").Columns.Single(column=>column.Source.Id=="25"));
            var row=await runtime.Parse(new(){[header]=kind=="bool"?value:expected});
            Assert.Equal(option.Id,row["treeId"].GetString());
            Assert.Contains(expected,Assert.Single((await runtime.Export()).Rows));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }


    /// <summary>树只读叶名来自独立的全局 List 同类型物理副本，保留真实父字段及发布页。</summary>
    private static void ConfigurePublishedLabelCache(MetadataCatalog catalog,ColumnMetadata label)
    {
        catalog.ConfigColumns.RemoveAll(column=>column.Id=="33");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="33");
        label.ColumnName="dict_name";
        label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("dict.name");
        var control=catalog.ConfigColumns.Single(column=>column.Id=="25");
        control.ControlDetail=control.ControlDetail.Replace("\"nameField\":\"name\"","\"nameField\":\"dict_name\"",StringComparison.Ordinal);
        catalog.ConfigTables.Add(new(){Id="6",TableName="typed_tree_dict",IsRongyu=1,
            Extra=new(){["scopeKind"]=JsonSerializer.SerializeToElement("global")}});
        catalog.ConfigColumns.AddRange([
            new(){Id="38",ConfigTableId="3",ColumnName="dict_id",LogicalType="int64",ControlKind="List",LinkConfigTableId="6",
                ControlDetail="{\"tableId\":\"6\",\"pageId\":\"601\",\"nameField\":\"name\"}"},
            new(){Id="61",ConfigTableId="6",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="62",ConfigTableId="6",ColumnName="name",LogicalType=label.LogicalType}
        ]);
        catalog.ConfigPages.Add(new(){Id="601",ConfigTableId="6"});
        catalog.ConfigPageColumns.Add(new(){Id="60162",ConfigPageId="601",ConfigColumnId="62",IsShow=1});
    }

    /// <summary>只有物理账号条件时，独立包仍要保留来源页的归属证明。</summary>
    [Fact]
    public void Project_tree_account_filter_keeps_source_scope_in_published_metadata()
    {
        var catalog=Catalog("account_tree",automatic:true);
        var source=catalog.ConfigTables.Single(table=>table.Id=="2");
        source.IsRongyu=1;
        source.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        foreach(var page in catalog.ConfigPages)page.WhereSql="yz_project_id=@current_yz_project_id AND store_id=@current_store_id";
        catalog.ConfigColumns.AddRange([
            new(){Id="2010",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"},
            new(){Id="3010",ConfigTableId="3",ColumnName="store_id",LogicalType="int64"}
        ]);
        RedundantMultiNameCacheTests.Published(catalog);
        var model=GenerationModel.Create(catalog,"Example.ProjectAccountTree");
        var binding=Assert.Single(RelationPropagationCompilation.DerivedBindings(model));
        Assert.Equal("301",binding.SelfTreePageId);
        var definitions=RelationPropagationCompilation.Definitions([binding]);
        var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,definitions);
        Assert.Contains("@current_store_id",published.ConfigPages.Single(page=>page.Id=="201").WhereSql);
        Assert.Contains("@current_store_id",published.ConfigPages.Single(page=>page.Id=="301").WhereSql);
        Assert.Contains("tree_name",MixedRelationPropagationCompilation.ForModel(model).MixedSourceColumns["account_tree_source"]);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
    }

    /// <summary>独立父项和树目标分别限定范围，Excel 和 CRUD 共用同一生成父校验。</summary>
    [Theory]
    [InlineData("string", "OnlyNew")]
    [InlineData("int64", "OverWriteByFirstColumn")]
    [InlineData("string", "OnlyNew", "int64")]
    [InlineData("int64", "OverWriteByFirstColumn", "string")]
    [InlineData("string", "OnlyNew", "int64", true)]
    [InlineData("int64", "OverWriteByFirstColumn", "string", true)]
    [InlineData("string", "OnlyNew", null, false, true)]
    [InlineData("int64", "OverWriteByFirstColumn", "string", false, true)]
    [InlineData("string", "OnlyNew", "int64", true, true)]
    [InlineData("int64", "OverWriteByFirstColumn", "string", true, true)]
    public async Task Global_cached_self_tree_honors_independent_published_parent(string foreignType, string importMode, string? projectType=null, bool projectParent=false,bool exact=false)
    {
        const string ns = "Example.GlobalTreeParent";
        var catalog = Catalog("parent_tree", automatic: true);
        foreach (var table in catalog.ConfigTables)
            table.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 1;
        if(projectType is null)catalog.ConfigColumns.RemoveAll(column => column.ConfigTableId == "2" && column.ColumnName == "yz_project_id");
        else catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id").LogicalType=projectType;
        var page = catalog.ConfigPages.Single(item => item.Id == "201");
        page.WhereSql = "family_id=@parent_id";
        page.IsDelete = 1;
        page.Extra["importMethod"] = JsonSerializer.SerializeToElement(importMode);
        catalog.ConfigPages.Single(item => item.Id == "301").WhereSql = "status=1";
        catalog.ConfigTables.Add(new()
        {
            Id = "4", TableName = "parent_tree_family", IsRongyu = 1,
            Extra = new() { ["scopeKind"] = JsonSerializer.SerializeToElement("global") }
        });
        catalog.ConfigColumns.AddRange([
            new() { Id = "41", ConfigTableId = "4", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "42", ConfigTableId = "4", ColumnName = "name", LogicalType = "string" },
            new() { Id = "43", ConfigTableId = "4", ColumnName = "status", LogicalType = "int32" },
            new() { Id = "44", ConfigTableId = "4", ColumnName = "delete_no", LogicalType = "datetime" },
            new()
            {
                Id = "271", ConfigTableId = "2", ColumnName = "family_id", LogicalType = foreignType,
                LinkConfigTableId = "4", ControlKind = "List",
                ControlDetail = JsonSerializer.Serialize(new { tableId = "4", pageId = "401", nameField = "name" })
            },
            new()
            {
                Id = "272", ConfigTableId = "2", ColumnName = "family_name", LogicalType = "string",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("family.name") }
            }
        ]);
        if(projectParent)
        {
            catalog.ConfigTables.Single(table=>table.Id=="4").Extra.Remove("scopeKind");
            catalog.ConfigColumns.Add(new(){Id="45",ConfigTableId="4",ColumnName="yz_project_id",LogicalType=foreignType});
        }
        catalog.ConfigPages.Add(new() { Id = "401", ConfigTableId = "4", WhereSql = projectParent?"yz_project_id=@current_yz_project_id AND status=1":"status=1" });
        catalog.ConfigPageColumns.Add(new() { Id = "4001", ConfigPageId = "401", ConfigColumnId = "42" });
        RedundantMultiNameCacheTests.Published(catalog);
        var authorization=exact?PublishSourceExactScope(catalog):null;

        var model = GenerationModel.Create(catalog, ns);
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var compiledPage = Assert.Single(source.Pages);
        var parent = Assert.IsType<GlobalCachedSourceBinding>(GlobalCachedParentCompilation.ForSelfTree(model, source, compiledPage));
        Assert.Equal("401", parent.Page.Source.Id);
        Assert.Equal("271", parent.Foreign.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        if(projectType is not null)
        {
            var published=RelationPropagationCompilation.PublishedCascadePages(model,RelationPropagationCompilation.Definitions(
                RelationPropagationCompilation.DerivedBindings(model)),out _);
            Assert.Contains("201",published);
            Assert.Contains("401",published);
            var maintenance=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("family_name",maintenance.MixedSourceColumns["parent_tree_source"]);
            Assert.Contains("tree_name",maintenance.MixedSourceColumns["parent_tree_source"]);
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-global-self-tree-parent");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, ns);
            var code = File.ReadAllText(Path.Combine(output, "Services/ParentTreeSourceService.g.cs"));
            Assert.Contains("GlobalTreeParentCondition201_271", code);
            if(exact)Assert.Contains("await ValidateGlobalCachedParent201_271Async(parentId,actor,locking,cancellationToken);",code);
            Assert.Contains("await ValidateParents201Async(request.ParentId, actor, cancellationToken", code);
            Assert.Contains("await ValidateParents201Async(parentId,actor,cancellationToken);", code);
            var parentValue = "long.Parse(parentId!, CultureInfo.InvariantCulture)" + (foreignType == "string" ? ".ToString(CultureInfo.InvariantCulture)" : "");
            Assert.Equal(2, code.Split($"if(entity.FamilyId!={parentValue})", StringSplitOptions.None).Length - 1);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var runtime = new SharedExcelReadTransport(assembly, ns, "ParentTreeSource",
                actor:authorization?.RequireActor(),authorization:authorization,mysqlDialect:true);
            const string accepted = "9007199254741991";
            const string disabled = "9007199254741992";
            const string removed = "9007199254741993";
            const string secondParent = "9007199254741995";
            const string foreignProjectParent = "9007199254741996";
            AddParent(accepted,1);
            AddParent(disabled,0);
            AddParent(removed,1,new DateTime(2026,10,1));
            AddParent(secondParent,1);
            if(projectParent)AddParent(foreignProjectParent,1,project:"2");

            void AddParent(string id,int status,DateTime? deleted=null,string? project=null)
            {
                var values=new Dictionary<string,object?>{["Id"]=id,["Status"]=status,["DeleteNo"]=deleted};
                if(projectParent)values["YzProjectId"]=project??catalog.YzProjectId;
                runtime.Add("ParentTreeFamily",values);
            }
            AddSource(1L,"允许行",accepted,catalog.YzProjectId);
            AddSource(2L,"其他父行",secondParent,catalog.YzProjectId);
            if(projectType is not null)AddSource(3L,"其他项目行",accepted,"2");
            if(projectParent)AddSource(4L,"引用了其他项目的父记录",foreignProjectParent,catalog.YzProjectId);
            if(exact)AddSource(5L,"其他权限范围",accepted,catalog.YzProjectId,"其他范围");
            if(foreignType=="string")AddSource(6L,"补零的父键","0"+accepted,catalog.YzProjectId);

            void AddSource(long id,string name,string family,string project,string scope="许可范围")
            {
                var values=new Dictionary<string,object?>{["Id"]=id,["Name"]=name,["FamilyId"]=family};
                if(projectType is not null)values["YzProjectId"]=project;
                if(exact)values["ScopeKey"]=scope;
                runtime.Add("ParentTreeSource",values);
            }

            var export = await runtime.Export(new PageRequest { ParentId = accepted });
            Assert.Contains("允许行", Assert.Single(export.Rows));
            Assert.Equal(0, runtime.ExportLockCount);
            Assert.True(runtime.Snapshots > 0);
            foreach (var excluded in new[] { disabled, removed, "9007199254741994", foreignProjectParent })
            {
                await Assert.ThrowsAsync<RecordParentScopeException>(() => runtime.Export(new PageRequest { ParentId = excluded }));
                await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.Import([], excluded));
            }
            await Assert.ThrowsAsync<ArgumentException>(() => runtime.Export(new PageRequest { ParentId = "0" + accepted }));
            Assert.Equal("导入成功0条数据", await runtime.Import([], accepted));
            Assert.Contains("lock:ParentTreeFamily", runtime.Reads);
            if(exact)
            {
                var denial=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Update("""{"id":"5","name":"越出范围"}""",accepted));
                Assert.Contains("数据不存在或无权限",denial.Message);
                Assert.Equal("update",authorization!.LastScopeOperation);
                if(importMode=="OverWriteByFirstColumn")
                {
                    // 同一父记录下加入同名但无权限的行，只观察真实覆盖查找，先于数据库写入停止。
                    AddSource(7L,"允许行",accepted,catalog.YzProjectId,"其他范围");
                    var title=ImportRenderer.Header(source.Columns.Single(column=>column.Source.ColumnName=="name"));
                    runtime.AfterRead=(entity,limit)=>
                    {
                        if(entity=="ParentTreeSource"&&limit==2)throw new InvalidOperationException("已核对原覆盖范围");
                    };
                    try
                    {
                        await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([new(){[title]="允许行"}],accepted));
                    }
                    finally { runtime.AfterRead=null; }
                    var match=runtime.ReadCalls.Last(call=>call.Entity=="ParentTreeSource"&&call.Method=="ToListAsync");
                    Assert.Equal(1,match.Count);
                    Assert.Equal("import",authorization.LastScopeOperation);
                }
                if(projectParent&&importMode=="OverWriteByFirstColumn")
                {
                    var app=Path.Combine(directory,"full-package");
                    Assert.True(new ApplicationPackager().Create(catalog,app,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                    await FunctionTableGenerationTests.BuildFullAsync(app);
                    var vue=File.ReadAllText(Path.Combine(app,"frontend/pages/yzp/parent_tree_source-detail-201.vue"));
                    Assert.Contains("yzp-cascade-tree",vue);
                }
            }

            catalog.ConfigPages.Single(item => item.Id == "401").WhereSql = "status=@parent_id";
            var rejected = Assert.Throws<NotSupportedException>(() => new FrontendPackager().Validate(catalog));
            Assert.Contains("条件", rejected.Message);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>同一全局表的直接父项和独立书签共用祖先结构，普通写入仍按存在的行项目列限制。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true,"int64")]
    [InlineData(false,"string")]
    [InlineData(false,"string",1)]
    public async Task Global_same_table_tree_and_bookmark_keep_generated_topology(bool rowProject,string? keyType=null,int storage=0)
    {
        const string ns="Example.GlobalOwnTree";
        var catalog=RedundantMultiNameCacheTests.Published(CascadeTreeSameRowTests.Catalog("published_tree",parentType:keyType??"int64"));
        var table=Assert.Single(catalog.ConfigTables);
        table.IsRongyu=storage;
        table.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(!rowProject)catalog.ConfigColumns.RemoveAll(column=>column.ColumnName=="yz_project_id");
        if(keyType is not null)AddBusinessTreeKey(catalog,table.Id,"6",keyType);
        var parent=catalog.ConfigColumns.Single(column=>column.ColumnName=="parent_id");
        parent.ControlKind="CascadeTree";
        parent.ControlDetail=catalog.ConfigColumns.Single(column=>column.ColumnName=="bookmark_id").ControlDetail;
        foreach(var page in catalog.ConfigPages)page.WhereSql=page.Id=="202"?"status=1":"";
        var project=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(project));
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-own-tree");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var code=File.ReadAllText(Path.Combine(generated,"Services/PublishedTreeNodeService.g.cs"));
            Assert.Contains("CascadeTopology202_5",code);
            Assert.Contains("CascadeReader202_6",code);
            Assert.Equal(rowProject,code.Contains("query.Where(entity=>entity.YzProjectId==",StringComparison.Ordinal));
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.PublishedTreeNodeService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("CascadeOptions202_5Async"));
            Assert.NotNull(service.GetMethod("CascadePath202_6Async"));
            Assert.NotNull(service.GetMethod("Import203Async"));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>目标页逻辑条件进入原候选、图、写入与 Excel，并随发布目录冻结。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(false,false,true)]
    [InlineData(false,true,true)]
    [InlineData(true,false,true)]
    [InlineData(true,false,true,true)]
    [InlineData(false,false,true,true)]
    [InlineData(false,true,true,true)]
    [InlineData(false,true,true,true,"decimal")]
    [InlineData(false,false,false,false,"string",true)]
    [InlineData(false,true,false,false,"string",true)]
    [InlineData(true,false,false,false,"string",true)]
    [InlineData(true,false,false,false,"string",true,true)]
    [InlineData(true,false,false,true,"string",true)]
    [InlineData(false,true,true,false,"string",true)]
    [InlineData(false,false,true,true,"string",true)]
    [InlineData(true,false,true,false,"string",true)]
    [InlineData(true,false,true,true,"string",true)]
    [InlineData(false,false,false,false,"string",true,false,"int64")]
    [InlineData(false,true,false,false,"string",true,false,"string")]
    [InlineData(false,true,false,false,"decimal",false,false,"int64")]
    [InlineData(false,false,false,false,"string",false,false,"string")]
    [InlineData(false,false,true,false,"string",true,false,"int64")]
    [InlineData(false,true,true,false,"string",true,false,"string")]
    [InlineData(false,true,true,false,"decimal",false,false,"int64")]
    [InlineData(false,false,true,false,"string",false,false,"string")]
    [InlineData(false,true,true,false,"string",true,false,"string","int64")]
    [InlineData(true,false,true,false,"string",true,false,"string")]
    [InlineData(true,true,true,true,"string",true,false,"int64")]
    [InlineData(true,false,false,false,"string",true,false,"string",null,true)]
    [InlineData(true,true,true,true,"string",true,false,"int64",null,true)]
    [InlineData(false,false,false,false,"string",true,false,"string",null,true)]
    [InlineData(false,true,true,false,"string",true,false,"int64",null,true)]
    [InlineData(true,false,false,false,"string",true,false,null,null,false,true)]
    [InlineData(true,false,true,false,"string",true,false,"string",null,false,true)]
    [InlineData(true,true,true,true,"string",true,false,"int64",null,true,true)]
    [InlineData(true,false,false,false,"string",false,false,null,null,false,true)]
    [InlineData(true,false,true,true,"string",false,false,"string",null,true,true)]
    [InlineData(true,false,false,false,"string",true,false,null,null,false,true,"int64")]
    [InlineData(true,false,true,true,"string",true,false,"string","int64",false,true,"string")]
    public async Task Fixed_cascade_condition_checks_every_self_tree_node(bool global,bool derivedName,bool cache=false,bool globalSource=false,string nameKind="string",bool selfTreeCondition=false,bool globalSelection=false,string? businessKey=null,string? innerKey=null,bool joinedCondition=false,bool projectScope=false,string? privateInnerProjectType=null)
    {
        const string ns="Example.FixedSelfTreeNode";
        var catalog=selfTreeCondition?Catalog("scoped_tree",automatic:true):
            NonRedundantCrossTableGenerationTests.Catalog("scoped_tree","string","int64");
        var target=catalog.ConfigTables.Single(table=>table.Id=="2");
        var targetPage=catalog.ConfigPages.Single(page=>page.ConfigTableId==target.Id);
        if(global)target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        // 原业务页可以同时作为自树字典，保留该页已发布的跨表名称条件。
        if(projectScope&&!selfTreeCondition)targetPage.Extra.Remove("type");
        var scopeName=selfTreeCondition?"tree_name":"country_name";
        targetPage.WhereSql=(global&&!projectScope?"":"yz_project_id=@current_yz_project_id AND ")+scopeName+" <> '限制节点' AND store_id=@current_store_id";
        if(selfTreeCondition)
        {
            var leafPage=catalog.ConfigPages.Single(page=>page.Id=="301");
            if(global)
            {
                if(privateInnerProjectType is null)
                {
                    catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
                    leafPage.WhereSql="status=1";
                }
                else
                    catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="yz_project_id").LogicalType=privateInnerProjectType;
                if(globalSelection)
                    targetPage.Extra["type"]=JsonSerializer.SerializeToElement(2);
                else if(!projectScope)
                    catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id");
            }
            else
            {
                leafPage.WhereSql+=" AND merchant_id=@current_merchant_id";
                catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",ColumnName="merchant_id",LogicalType="int64"});
            }
        }
        catalog.ConfigColumns.AddRange([
            new(){Id="27",ConfigTableId="2",ColumnName="node_parent_id",LogicalType="int64"},
            new(){Id="28",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"},
            new(){Id="29",ConfigTableId="2",ColumnName="country_name",LogicalType="string"},
            new(){Id="91",ConfigTableId="9",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="92",ConfigTableId="9",ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="93",ConfigTableId="9",ColumnName="name",LogicalType="string"},
            new(){Id="94",ConfigTableId="9",ColumnName="node_id",LogicalType="string",ControlKind="CascadeTree",LinkConfigTableId="2",
                ControlDetail=JsonSerializer.Serialize(new{sourceMode="selfTree",selfTree=new{table=target.TableName,parentField="node_parent_id",nameField=derivedName?"company_title":"name"}})},
            new(){Id="95",ConfigTableId="9",ColumnName="node_name",LogicalType="string"}
        ]);
        catalog.ConfigTables.Add(new(){Id="9",TableName="scoped_tree_consumer",IsRongyu=cache?1:0});
        catalog.ConfigPages.Add(new(){Id="901",ConfigTableId="9",IsExport=1,IsImport=1,
            WhereSql=cache?(globalSource&&global&&!projectScope?"":"yz_project_id=@current_yz_project_id AND ")+"store_id=@current_store_id":""});
        if(globalSource)
        {
            catalog.ConfigTables.Single(item=>item.Id=="9").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            if(global&&!projectScope)catalog.ConfigColumns.RemoveAll(column=>column.Id=="92");
        }
        if(cache)
        {
            catalog.ConfigColumns.Add(new(){Id="96",ConfigTableId="9",ColumnName="store_id",LogicalType="int64"});
            if(selfTreeCondition&&!global)
            {
                catalog.ConfigColumns.Add(new(){Id="97",ConfigTableId="9",ColumnName="merchant_id",LogicalType="int64"});
                catalog.ConfigPages.Single(page=>page.Id=="901").WhereSql+=" AND merchant_id=@current_merchant_id";
            }
        }
        catalog.ConfigPageColumns.Add(new(){Id="20127",ConfigPageId="201",ConfigColumnId="27"});
        if(businessKey is not null)
        {
            AddBusinessTreeKey(catalog,target.Id,"94",businessKey);
            catalog.ConfigColumns.Single(column=>column.Id=="27").LogicalType=businessKey;
            if(cache)
            {
                targetPage.IsSave=1;
                targetPage.IsDelete=1;
                catalog.ConfigPageColumns.Add(new(){Id="201business",ConfigPageId="201",ConfigColumnId="alternate_tree_key",IsEdit=1});
            }
        }
        if(innerKey is not null)
        {
            AddBusinessTreeKey(catalog,"3","25",innerKey,"_inner");
            var innerPage=catalog.ConfigPages.Single(page=>page.Id=="301");
            innerPage.IsSave=1;
            innerPage.IsDelete=1;
            catalog.ConfigPageColumns.Add(new(){Id="301business",ConfigPageId="301",ConfigColumnId="alternate_tree_key_inner",IsEdit=1});
            if(privateInnerProjectType is not null)
            {
                var project=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="yz_project_id");
                catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="alternate_tree_index_project_inner",
                    configIndexId="alternate_tree_index_inner",configColumnId=project.Id,sortNo=0,yzProjectId=catalog.YzProjectId}));
            }
        }
        foreach(var id in new[]{"93","94","95"})
            catalog.ConfigPageColumns.Add(new(){Id="901"+id,ConfigPageId="901",ConfigColumnId=id,IsShow=1,IsEdit=id=="95"?0:1,
                Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(id=="95"?1:0)}});
        if(derivedName)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="210",ConfigTableId="2",ColumnName="company_id",LogicalType="int64",ControlKind="List",LinkConfigTableId="3",
                    ControlDetail=JsonSerializer.Serialize(new{tableId="3",pageId="301",nameField=nameKind=="string"?"name":"typed_title"})},
                new(){Id="211",ConfigTableId="2",ColumnName="company_title",LogicalType=nameKind,
                    Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement(nameKind=="string"?"company.name":"company.typed_title")}}
            ]);
            if(nameKind!="string")
            {
                catalog.ConfigColumns.Add(new(){Id="3910",ConfigTableId="3",ColumnName="typed_title",LogicalType=nameKind});
                catalog.ConfigPageColumns.Add(new(){Id="3013910",ConfigPageId="301",ConfigColumnId="3910"});
            }
            catalog.ConfigPageColumns.Add(new(){Id="201211",ConfigPageId="201",ConfigColumnId="211",IsShow=1,IsEdit=0});
        }
        if(joinedCondition)PublishTreeJoinedCondition(catalog,targetPage,global);
        RedundantMultiNameCacheTests.Published(catalog);
        var model=GenerationModel.Create(catalog,ns);
        var consumer=model.Tables.Single(table=>table.Source.Id=="9");
        var tree=CascadeTreeReadCompilation.Resolve(model,consumer,Assert.Single(consumer.Pages),
            consumer.Columns.Single(column=>column.Source.Id=="94"));
        Assert.True(tree.Definition is not null,tree.Reason);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        if(cache)
        {
            var binding=Assert.Single(RelationPropagationCompilation.DerivedBindings(model),item=>item.Source.Source.Id=="9");
            Assert.Equal("201",binding.SelfTreePageId);
            var maintenance=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("scoped_tree_source",maintenance.MixedTargets);
            Assert.Contains(selfTreeCondition?"scoped_tree_tree":"scoped_tree_country",maintenance.MixedTargets);
            Assert.Contains("node_name",maintenance.MixedSourceColumns["scoped_tree_consumer"]);
            if(joinedCondition)Assert.Contains("scoped_tree_company",maintenance.MixedTargets);
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-scoped-tree-candidate");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var code=File.ReadAllText(Path.Combine(generated,"Services/ScopedTreeConsumerService.g.cs"));
            Assert.Contains(projectScope&&!selfTreeCondition?"CompileSelfTreePageCandidate(\"2\",\"201\"":"CompileCrossPageCandidate(\"2\",\"201\"",code);
            Assert.Contains("ApplyCandidate(query,session,DerivedCascadePlan901_94.BindAccount(actor)",code);
            Assert.Contains("CurrentRowsAsync(DerivedCascadePlan901_94.BindAccount(actor)",code);
            Assert.Contains("DerivedCascadeRows901_94Async",code);
            Assert.Contains("AllRowsAsync(DerivedCascadePlan901_94.BindAccount(actor)",code);
            Assert.Contains("DerivedCascadeOrder901_94,null,false,ct",code);
            if(businessKey is not null)
            {
                Assert.Contains("node_business_key",code);
                if(businessKey=="string")
                {
                    Assert.Contains("FixedReadFilter.ForTextTreeRoot",code);
                    Assert.Contains("CascadeTreeExcelPath.ResolveTextAsync",code);
                }
                else Assert.Contains("new(\"node_business_key\",FixedReadComparison.Greater,after)",code);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.ScopedTreeConsumerService",true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("CascadeOptions901_94Async"));
            Assert.NotNull(service.GetMethod("CascadePath901_94Async"));
            Assert.NotNull(service.GetMethod("Import901Async"));
            Assert.NotNull(service.GetMethod("Export901Async"));
            if(projectScope)
            {
                const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
                var candidate=Assert.IsType<NonRedundantReadPlan>(service.GetField("DerivedCascadePlan901_94",flags)!.GetValue(null));
                var scope=ReadScope(candidate);
                Assert.Contains("b.`yz_project_id`=@project_scope_number",scope);
                Assert.Contains("b.`store_id`=@",scope);
                if(privateInnerProjectType is not null)AssertPrivateTreeScope(scope,privateInnerProjectType);
                if(!selfTreeCondition)
                {
                    var native=ReadMySql(candidate);
                    var expression=Assert.IsType<string>(native.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!
                        .Invoke(native,[scopeName]));
                    Assert.Contains(expression,scope);
                    var from=Assert.IsType<string>(native.GetType().GetProperty("From",BindingFlags.Instance|BindingFlags.NonPublic)!
                        .GetValue(native));
                    Assert.Contains("`scoped_tree_country`",from);
                }
            }
            if(cache&&businessKey is not null)
            {
                var stored=DerivedSelfTreeTests.AssertBusinessKeyMaintenance(assembly,ns,"9","scoped_tree_source",
                    selfTreeCondition?"scoped_tree_tree":"scoped_tree_country");
                var label=Assert.IsType<string>(stored.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!
                    .Invoke(stored,["node_name"]));
                Assert.Contains("WITH RECURSIVE",label);
                Assert.Contains("`node_business_key`",label);
                Assert.Contains("b.`store_id`",label);
                if(projectScope)
                {
                    Assert.True(label.Split(".`yz_project_id`=@project_scope_number",StringSplitOptions.None).Length>=3);
                    Assert.False(Assert.IsType<bool>(stored.GetType().GetProperty("RequiresAccount",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(stored)));
                    if(globalSource)Assert.Contains("b.`yz_project_id`=@project_scope_number",label);
                }
                if(privateInnerProjectType is not null)AssertPrivateTreeScope(label,privateInnerProjectType);
                if(joinedCondition)
                {
                    Assert.True(label.Split(".`availability`",StringSplitOptions.None).Length>=3);
                    const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
                    var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(stored.GetType().GetProperty("Reverse",hidden)!.GetValue(stored));
                    var company=Assert.Single(reverse.Cast<object>(),entry=>
                        entry.GetType().GetProperty("TargetTable")!.GetValue(entry) is "scoped_tree_company");
                    var fields=Assert.IsAssignableFrom<IReadOnlyDictionary<string,IReadOnlySet<string>>>(
                        company.GetType().GetProperty("Outputs")!.GetValue(company));
                    Assert.Contains("availability",fields["node_name"]);
                    if(!global)
                    {
                        Assert.Contains("is_listed",fields["node_name"]);
                        Assert.Contains(".`merchant_id`",label);
                        Assert.Contains(".`yz_project_id`",label);
                    }
                }
                var targetService=await File.ReadAllTextAsync(Path.Combine(generated,"Services/ScopedTreeSourceService.g.cs"));
                Assert.Contains("[\"node_business_key\"] = entity.NodeBusinessKey",targetService);
                if(innerKey is not null)
                {
                    DerivedSelfTreeTests.AssertBusinessKeyMaintenance(assembly,ns,"9","scoped_tree_tree",nameTable:null,
                        expectedProjectType:privateInnerProjectType);
                    var innerService=await File.ReadAllTextAsync(Path.Combine(generated,"Services/ScopedTreeTreeService.g.cs"));
                    Assert.Contains("[\"node_business_key\"] = entity.NodeBusinessKey",innerService);
                }
            }
            if((selfTreeCondition||projectScope)&&!cache)
            {
                const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
                var candidate=Assert.IsType<NonRedundantReadPlan>(service.GetField("DerivedCascadePlan901_94",flags)!.GetValue(null));
                var filter=Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan901",flags)!.GetValue(null));
                var actor=new RuntimeActor(29,"测试用户",false,catalog.YzProjectId,"5"){StoreId=37,MerchantId=38};
                foreach(var read in new[]{candidate,filter})
                {
                    read.BindAccount(actor);
                    if(!global)Assert.Throws<UnauthorizedAccessException>(()=>read.BindAccount(actor with{MerchantId=null}));
                    Assert.Throws<UnauthorizedAccessException>(()=>read.BindAccount(actor with{StoreId=null}));
                }
                var native=ReadMySql(filter);
                var sql=Assert.IsType<string>(native.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(native,["node_name"]));
                Assert.Contains("WITH RECURSIVE",sql);
                if(businessKey is not null)Assert.Contains("`node_business_key`",sql);
                Assert.Contains("`scoped_tree_source`",sql);
                Assert.Contains(selfTreeCondition?"`scoped_tree_tree`":"`scoped_tree_country`",sql);
                Assert.Contains(".`store_id`=@",sql);
                Assert.Contains(global?".`status`":".`merchant_id`=@",sql);
                if(privateInnerProjectType is not null)AssertPrivateTreeScope(sql,privateInnerProjectType);
                if(joinedCondition)
                {
                    Assert.True(sql.Split(".`availability`",StringSplitOptions.None).Length>=3);
                    Assert.Contains(".`availability`",ReadScope(candidate));
                    if(!global)
                    {
                        Assert.Contains(".`is_listed`",sql);
                        Assert.Contains(".`yz_project_id`",ReadScope(candidate));
                    }
                }
                Assert.DoesNotContain("限制节点",sql);
                if(global)
                {
                    var candidateScope=ReadScope(candidate);
                    if(projectScope)
                        Assert.True(sql.Split(".`yz_project_id`=@project_scope_number",StringSplitOptions.None).Length>=3);
                    else
                        Assert.DoesNotContain(".`yz_project_id`",candidateScope);
                    Assert.Contains(".`store_id`=@",candidateScope);
                }
                if(globalSelection)
                {
                    var targetService=assembly.GetType(ns+".Generated.Services.ScopedTreeSourceService",true)!;
                    var selection=Assert.IsType<NonRedundantReadPlan>(targetService.GetField("CandidateReadPlan201",flags)!.GetValue(null));
                    var ordinary=Assert.IsType<NonRedundantReadPlan>(targetService.GetField("ReadPlan201",flags)!.GetValue(null));
                    Assert.Contains("SelectionSelected201",File.ReadAllText(Path.Combine(generated,"Services/ScopedTreeSourceService.g.cs")));
                    Assert.Contains(".`yz_project_id`",ReadScope(ordinary));
                    Assert.DoesNotContain(".`yz_project_id`",ReadScope(selection));
                    Assert.Throws<UnauthorizedAccessException>(()=>selection.BindAccount(actor with{StoreId=null}));
                }
            }
            if(cache&&(joinedCondition||privateInnerProjectType is not null))
            {
                // 独立包编译再次使用冻结的候选、传播和回填目录。
                var packaged=Path.Combine(directory,"package");
                new ApplicationPackager().Create(catalog,packaged,ns,NonRedundantApplicationFixture.Root());
                foreach(var operation in new[]{"restore","build"})
                    await NonRedundantApplicationFixture.BuildAsync(packaged,operation);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }

        static string ReadScope(NonRedundantReadPlan plan)
        {
            var mysql=ReadMySql(plan);
            return Assert.IsType<string>(mysql.GetType().GetProperty("Scope",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(mysql));
        }

        static object ReadMySql(NonRedundantReadPlan plan)=>
            typeof(NonRedundantReadPlan).GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(plan)!;

        static void AssertPrivateTreeScope(string sql,string projectType)
        {
            var parameter=projectType=="string"?"@project_scope_text":"@project_scope_number";
            Assert.Contains("leaf.`yz_project_id`="+parameter,sql);
            Assert.Contains("ancestor.`yz_project_id`="+parameter,sql);
            Assert.Contains("display.`yz_project_id`="+parameter,sql);
        }
    }

    /// <summary>增加独立联表条件，区分原树叶名和实际附加筛选来源。</summary>
    private static void PublishTreeJoinedCondition(MetadataCatalog catalog,PageMetadata page,bool global)
    {
        var dictionary=new TableMetadata{Id="8",TableName="scoped_tree_company",IsRongyu=1};
        var dictionaryPage=new PageMetadata{Id="801",ConfigTableId="8",Name="附加字典"};
        if(global)dictionary.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        else
        {
            dictionaryPage.WhereSql="yz_project_id=@current_yz_project_id AND is_listed=1";
            catalog.ConfigColumns.AddRange([
                new(){Id="8014",ConfigTableId="8",ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id="8015",ConfigTableId="8",ColumnName="is_listed",LogicalType="int32"}
            ]);
        }
        catalog.ConfigTables.Add(dictionary);
        catalog.ConfigPages.Add(dictionaryPage);
        catalog.ConfigColumns.AddRange([
            new(){Id="8011",ConfigTableId="8",ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="8012",ConfigTableId="8",ColumnName="name",LogicalType="string"},
            new(){Id="8013",ConfigTableId="8",ColumnName="availability",LogicalType="int32"},
            new(){Id="8021",ConfigTableId=page.ConfigTableId,ColumnName="organization_id",LogicalType="int64",
                ControlKind="List",LinkConfigTableId="8",
                ControlDetail="""{"tableId":"8","pageId":"801","nameField":"name"}"""},
            new(){Id="8022",ConfigTableId=page.ConfigTableId,ColumnName="organization_available",LogicalType="int32",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("organization.availability")}}
        ]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="8018012",ConfigPageId="801",ConfigColumnId="8012",IsShow=1},
            new(){Id="8018013",ConfigPageId="801",ConfigColumnId="8013",IsShow=1}
        ]);
        page.WhereSql+=" AND organization_available=1";
    }

    /// <summary>在生成夹具中开启唯一业务键，保留来源项目与目标物理主键。</summary>
    internal static void AddBusinessTreeKey(MetadataCatalog catalog,string targetId,string controlId,string keyType,string suffix="")
    {
        var control=catalog.ConfigColumns.Single(column=>column.Id==controlId);
        var settings=System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
        settings["selfTree"]!["idField"]="node_business_key";
        control.ControlDetail=settings.ToJsonString();
        catalog.ConfigColumns.Add(new(){Id="alternate_tree_key"+suffix,ConfigTableId=targetId,YzProjectId=catalog.YzProjectId,
            ColumnName="node_business_key",LogicalType=keyType,ColumnLength="48",IsDbNotNull=1});
        catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id="alternate_tree_index"+suffix,configTableId=targetId,
            indexName="uq_node_business_key",isUnique=1,isEnabled=1,yzProjectId=catalog.YzProjectId}));
        catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="alternate_tree_index_column"+suffix,
            configIndexId="alternate_tree_index"+suffix,configColumnId="alternate_tree_key"+suffix,sortNo=10,yzProjectId=catalog.YzProjectId}));
    }

    /// <summary>全局候选可能读取其它行项目，内层树必须显式全局才能用于该范围。</summary>
    [Fact]
    public void Global_self_tree_candidate_cannot_resolve_conditions_in_the_callers_private_tree()
    {
        var catalog=RedundantMultiNameCacheTests.Published(Catalog("private_tree",automatic:true));
        var target=catalog.ConfigTables.Single(table=>table.Id=="2");
        target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.WhereSql="tree_name IS NOT NULL";

        var error=Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileCrossPageCandidate(catalog,target.Id,page.Id,["id"],[]));
        Assert.Contains("显式全局的内部目标树",error.Message);
        error=Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileSelfTreePageCandidate(catalog,target.Id,page.Id,["id"],[]));
        Assert.Contains("显式全局的内部目标树",error.Message);
    }

    /// <summary>固定目标页引用需要回读自己的同一树控件时，发布明确拒绝循环条件。</summary>
    [Fact]
    public void Self_tree_candidate_rejects_a_recursive_page_condition()
    {
        var catalog=Catalog("tree_scope_loop",automatic:true);
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.WhereSql+=" AND tree_name IS NOT NULL";
        var control=catalog.ConfigColumns.Single(item=>item.Id=="25");
        control.LinkConfigTableId="2";
        control.ControlDetail="""{"sourceMode":"selfTree","selfTree":{"table":"tree_scope_loop_source","parentField":"parent_id"}}""";
        catalog.ConfigColumns.Add(new(){Id="29",ConfigTableId="2",ColumnName="parent_id",LogicalType="int64",LinkConfigTableId="2"});
        catalog.ConfigPageColumns.Add(new(){Id="2009",ConfigPageId="201",ConfigColumnId="29"});

        var error=Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileCrossPageCandidate(catalog,"2","201",["id"],[]));
        Assert.Contains("循环依赖",error.Message);
    }

    /// <summary>真实生成页和原级联组件共同在Vue3挂载，网络受控；不替代浏览器或正式宿主验收。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public Task Original_self_tree_vue_keeps_paths_selection_clear_readonly_and_physical_write_contract(bool automatic)=>ExerciseOriginalVue(automatic,false);
    /// <summary>相同原组件探针用于物理和派生目标，不复制或简化UI。</summary>
    internal static async Task ExerciseOriginalVue(bool automatic,bool derived)
    {
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-nonred-self-vue");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(derived?DerivedSelfTreeTests.Catalog("nr_tree","string","int64",automatic):Catalog("nr_tree",automatic:automatic),output,"Example.TreeVue");
            var start=new System.Diagnostics.ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true,StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};start.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.Root(),"backend/tests/Metarill.Generation.Tests/NonRedundantSelfTreeVueProbe.mjs"));start.ArgumentList.Add(output);
            using var process=System.Diagnostics.Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));try{await process.WaitForExitAsync(timeout.Token);}catch(Exception error){await SharedSourceBuildGate.StopOwnProcessAsync(process,stdout,stderr,error);throw;}Assert.True(process.ExitCode==0,await stdout+await stderr);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }
    /// <summary>从包内基础源码独立构建原前端宿主，实际本地更新继续保护手写partial。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public Task Full_self_tree_package_builds_and_updates_without_replacing_original_component_or_handwritten_code(bool automatic)=>ExerciseFull(automatic,false);
    /// <summary>派生目标与原目标共用真实完整包构建／更新验收。</summary>
    internal static async Task ExerciseFull(bool automatic,bool derived)
    {
        var catalog=derived?DerivedSelfTreeTests.Catalog("nr_tree","string","int64",automatic):Catalog("nr_tree",automatic:automatic);
        foreach(var record in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns).Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))record.YzProjectId=catalog.YzProjectId;
        catalog.YzAdminTypes.Add(new(){Id="5",YzProjectId=catalog.YzProjectId,Name="自树后台"});foreach(var page in catalog.ConfigPages)page.YzAdminTypeId="5";
        catalog.ConfigMenus.Add(new(){Id="9001",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",Name="树关系",Kind="GENERATED_PAGE",ConfigPageId="201"});
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-nonred-self-package");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");
        try
        {
            Assert.Empty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,"Example.TreeApplication")));var package=new ApplicationPackager().Create(catalog,output,"Example.TreeApplication",NonRedundantApplicationFixture.Root());Assert.True(package.FrontendIncluded);
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            var component="frontend/components/yzp-cascade-tree/yzp-cascade-tree.vue";Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(NonRedundantApplicationFixture.Root(),"frontend/metarill_uni_admin/components/yzp-cascade-tree/yzp-cascade-tree.vue")),await File.ReadAllBytesAsync(Path.Combine(output,component)));Assert.DoesNotContain("$set",await File.ReadAllTextAsync(Path.Combine(output,component)));
            using var profile=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/generation-capabilities.json")));var subset=Assert.Single(profile.RootElement.GetProperty("supportedControlSubsets").EnumerateArray());Assert.Equal("CascadeTree",subset.GetProperty("controlKind").GetString());Assert.Equal("selfTree",subset.GetProperty("sourceMode").GetString());Assert.False(subset.GetProperty("sameTableSupported").GetBoolean());Assert.False(subset.GetProperty("renamePropagationSupported").GetBoolean());Assert.Equal(derived,subset.GetProperty("derivedNameSupported").GetBoolean());
            var handwritten=Path.Combine(output,"backend/generated/Services/NrTreeSourceService.cs");await File.AppendAllTextAsync(handwritten,"\n// 自树包手写保护标记。\n");var bytes=await File.ReadAllBytesAsync(handwritten);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(catalog,candidate,"Example.TreeApplication",NonRedundantApplicationFixture.Root());var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(bytes,await File.ReadAllBytesAsync(handwritten));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>完整包仍拒绝同表额外范围、来源父参数和缺失目标发布归属，独立后端已验不能提前解除所有组合。</summary>
    [Theory][InlineData("sameTableExtraScope")][InlineData("sourceParent")][InlineData("targetRealm")]
    public void Package_subset_keeps_unproven_combinations_and_unpublished_target_gated(string kind)
    {
        var catalog=kind=="sameTableExtraScope"?CascadeTreeSameRowTests.Catalog():Catalog("nr_tree");foreach(var table in catalog.ConfigTables.Where(table=>table.Id=="1"||table.Id=="2"))table.IsRongyu=0;
        foreach(var record in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns).Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))record.YzProjectId=catalog.YzProjectId;
        catalog.YzAdminTypes.Add(new(){Id="5",YzProjectId=catalog.YzProjectId});foreach(var page in catalog.ConfigPages)page.YzAdminTypeId="5";
        if(kind=="sameTableExtraScope"){var control=catalog.ConfigColumns.Single(column=>column.Id=="6");control.ControlDetail=control.ControlDetail.Replace("\"selfTree\":{","\"selfTree\":{\"whereSql\":\"status=1\",",StringComparison.Ordinal);Assert.Contains("whereSql",control.ControlDetail);}
        if(kind=="targetRealm")catalog.ConfigPages.Single(page=>page.Id=="301").YzProjectId="";
        if(kind=="sourceParent")catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql+=" AND id=@parent_id";
        var model=GenerationModel.Create(catalog,"Example.GatedTree");Assert.NotEmpty(GenerationCapabilityAudit.Collect(model));
    }
    /// <summary>不能把尚未证明的名称用途和目标派生范围落成宽查询或无效物理SQL。</summary>
    [Theory]
    [InlineData("unpublishedNameOverlay")][InlineData("nameAccountCondition")][InlineData("virtualName")][InlineData("conflictingNamePath")][InlineData("derivedTargetCondition")][InlineData("nestedName")]
    public void Rejects_unproven_name_dependencies_and_derived_target_scope(string kind)
    {
        var catalog=Catalog("nr_tree");
        if(kind=="unpublishedNameOverlay")
        {
            var targetPage=catalog.ConfigPages.Single(page=>page.Id=="301");
            catalog.ConfigColumns.Add(new(){Id="84",ConfigTableId="3",ColumnName="alternate_name",LogicalType="string"});
            catalog.ConfigPageColumns.Add(new(){Id="30184",ConfigPageId=targetPage.Id,ConfigColumnId="84",IsShow=0,IsEdit=0});
            var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
            var overlay=System.Text.Json.Nodes.JsonNode.Parse(source.ControlDetail)!;
            overlay["selfTree"]!["nameField"]="alternate_name";
            catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25")
                .Extra["controlDetail"]=JsonSerializer.SerializeToElement(overlay.ToJsonString());
            catalog.ConfigPages.Single(page=>page.Id=="201").OrderBy="tree_name asc";
        }
        // 叶名可用于固定条件，账号等值仍须匹配来源的真实物理归属列。
        if(kind=="nameAccountCondition")catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql+=" AND tree_name=@current_store_id";
        if(kind=="virtualName")catalog.ConfigColumns.Single(column=>column.Id=="26").IsVirtualColumn=1;
        if(kind=="conflictingNamePath")catalog.ConfigColumns.Single(column=>column.Id=="26").Extra["columnFullName"]=JsonSerializer.SerializeToElement("other.name");
        if(kind=="derivedTargetCondition")
        {
            catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=0;
            catalog.ConfigColumns.Single(column=>column.Id=="37").Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("parent.name")};
        }
        if(kind=="nestedName")
        {
            catalog.ConfigTables.Add(new(){Id="4",TableName="nr_consumer",IsRongyu=0});
            catalog.ConfigColumns.AddRange([new(){Id="41",ConfigTableId="4",ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id="42",ConfigTableId="4",ColumnName="yz_project_id",LogicalType="int64"},new(){Id="43",ConfigTableId="4",ColumnName="ref_id",LogicalType="int64",LinkConfigTableId="2"},new(){Id="44",ConfigTableId="4",ColumnName="ref_label",LogicalType="string",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("ref.tree_name")}}]);
            // 联接读可以显示来源叶名，精确匹配仍不能消费该递归联接值。
            Assert.Equal("string",NonRedundantReads.Compile(catalog,"4",["ref_label"]).OutputTypes["ref_label"]);
            Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileMatch(catalog,"4","ref_label"));
            return;
        }
        Assert.Throws<InvalidOperationException>(()=>{var model=GenerationModel.Create(catalog,"Example.RejectedTree");var table=model.Tables.Single(table=>table.Source.Id=="2");NonRedundantReadCompilation.ForPage(model,table,Assert.Single(table.Pages));});
    }
    /// <summary>旧冗余目标的声明联接列仍是真实物理条件，不被新非冗余范围门禁误伤。</summary>
    [Theory][InlineData(0)][InlineData(1)]
    public async Task Redundant_target_materialized_scope_remains_a_physical_condition(int sourceStorage)
    {
        var catalog=Catalog("scope_tree");catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=sourceStorage;
        catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",ColumnName="enabled",LogicalType="int32"});catalog.ConfigColumns.Single(column=>column.Id=="37").Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("parent_scope_tree_tree.enabled")};
        var model=GenerationModel.Create(catalog,"Example.PhysicalTreeScope");var table=model.Tables.Single(table=>table.Source.Id=="2");Assert.NotNull(CascadeTreeReadCompilation.Resolve(model,table,Assert.Single(table.Pages),table.Columns.Single(column=>column.Source.Id=="25")).Definition);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-physical-tree-scope");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try{new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);}finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>普通投影仍显式延迟图名称；查询依赖取得固定叶名表达式，精确匹配仍独立拒绝。</summary>
    [Fact]
    public void Deferred_names_require_explicit_graph_projection_or_fixed_query_proof()
    {
        var catalog=Catalog("nr_tree");
        Assert.Throws<NotSupportedException>(()=>Metarill.Data.Queries.NonRedundantReads.Compile(catalog,"2",["tree_name"]));
        Assert.Equal("string",Metarill.Data.Queries.NonRedundantReads.Compile(catalog,"2",["tree_name"],deferCascadeNames:true).OutputTypes["tree_name"]);
        Assert.Equal("id",Assert.Single(NonRedundantReads.Compile(catalog,"2",["id"],["tree_name"],deferCascadeNames:true).OutputTypes).Key);
        Assert.Throws<NotSupportedException>(()=>NonRedundantReads.CompileMatch(catalog,"2","tree_name"));
    }
    /// <summary>生成项目真实编译，独立物理树和派生叶名共用原页面查询及账号范围。</summary>
    [Theory]
    [InlineData(false, "list")]
    [InlineData(true, "edit")]
    [InlineData(false, "list", true)]
    [InlineData(false, "edit", true)]
    public async Task Fixed_leaf_name_queries_use_the_original_tree_scope(bool derived, string exportMode, bool pageNameOverride = false)
    {
        const string application = "Example.FixedLeafSearch";
        var catalog = derived ? DerivedSelfTreeTests.Catalog("query_tree", "int64", "string", false)
            : RedundantMultiNameCacheTests.Published(Catalog("query_tree", "string", "int64"));
        if (derived) catalog.ConfigColumns.Single(column => column.Id == "42").LogicalType = "int64";
        if (derived) catalog.ConfigColumns.Single(column => column.Id == "32").LogicalType = "int64";
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        sourcePage.OrderBy = "tree_name asc";
        sourcePage.Extra["exportMethod"] = JsonSerializer.SerializeToElement(exportMode);
        var nameField = catalog.ConfigPageColumns.SingleOrDefault(field => field.ConfigPageId == sourcePage.Id && field.ConfigColumnId == "26");
        if (nameField is null)
        {
            nameField = new() { Id = "20126", ConfigPageId = "201", ConfigColumnId = "26", YzProjectId = catalog.YzProjectId };
            catalog.ConfigPageColumns.Add(nameField);
        }
        nameField.IsShow = 1;
        nameField.IsEdit = 1;
        nameField.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        nameField.Extra["isSort"] = JsonSerializer.SerializeToElement(1);
        var target = catalog.ConfigPages.Single(page => page.Id == "301");
        target.WhereSql += " AND store_id=@current_store_id";
        catalog.ConfigColumns.Add(new() { Id = "93", ConfigTableId = "3", YzProjectId = catalog.YzProjectId, ColumnName = "store_id", LogicalType = "int64" });

        if (pageNameOverride)
        {
            // 第二个字典页同样显示简称，但其账号范围和状态都不同。
            catalog.ConfigColumns.Add(new() { Id = "94", ConfigTableId = "3", YzProjectId = catalog.YzProjectId, ColumnName = "short_name", LogicalType = "string" });
            catalog.ConfigPages.Add(new() { Id = "302", ConfigTableId = "3", YzProjectId = catalog.YzProjectId,
                YzAdminTypeId = target.YzAdminTypeId, WhereSql = "yz_project_id=@current_yz_project_id AND status=2" });
            catalog.ConfigPageColumns.AddRange([
                new() { Id = "30194", ConfigPageId = target.Id, ConfigColumnId = "94", YzProjectId = catalog.YzProjectId },
                new() { Id = "30294", ConfigPageId = "302", ConfigColumnId = "94", YzProjectId = catalog.YzProjectId },
                new() { Id = "30235", ConfigPageId = "302", ConfigColumnId = "35", YzProjectId = catalog.YzProjectId }
            ]);
            var control = catalog.ConfigColumns.Single(column => column.Id == "25");
            var options = System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
            options["selfTree"]!["nameField"] = "short_name";
            catalog.ConfigPageColumns.Single(field => field.ConfigPageId == sourcePage.Id && field.ConfigColumnId == "25")
                .Extra["controlDetail"] = JsonSerializer.SerializeToElement(options.ToJsonString());
            catalog.ConfigColumns.Single(column => column.Id == "26").Extra["columnFullName"] = JsonSerializer.SerializeToElement("tree.name");
            sourcePage.WhereSql += " AND tree_name LIKE '甲%'";
        }

        var model = GenerationModel.Create(catalog, application);
        var table = model.Tables.Single(table => table.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var tree = Assert.Single(NonRedundantReadCompilation.SelfTreeNameQueries(model, table, page));
        Assert.Equal(target.Id, tree.TargetPage.Source.Id);
        Assert.Equal(pageNameOverride ? "short_name" : "name", tree.Name.Source.ColumnName);
        Assert.Equal(tree.Name.Source.Id, Assert.Single(CascadeTreeWriteCompilation.ForService(model, table, page)).Read.Name.Source.Id);
        Assert.Empty(ReadProjectionCompilation.ForPage(model, table, page).List.Gaps);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-fixed-tree-name");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var generated = Path.Combine(directory, "generated");
        try
        {
            new CSharpGenerator().Generate(catalog, generated, application);
            var code = File.ReadAllText(Path.Combine(generated, "Services/QueryTreeSourceService.g.cs"));
            Assert.Contains("StatisticsAsync(ReadPlan201.BindAccount(actor)", code);
            Assert.Contains("RowsAsync(ExportReadPlan201.BindAccount(actor)", code);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type = assembly.GetType(application + ".Generated.Services.QueryTreeSourceService", throwOnError: true)!;
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var actor = new RuntimeActor(8, "测试用户", false, catalog.YzProjectId, sourcePage.YzAdminTypeId) { StoreId = 29 };
            var request = new PageRequest { Filters = new() { ["treeName"] = JsonSerializer.SerializeToElement("甲%乙") } };
            var filters = Assert.IsAssignableFrom<IReadOnlyList<FixedReadFilter>>(type.GetMethod("ReadFilters201", flags)!.Invoke(null, [request, actor]));
            Assert.Equal(new FixedReadFilter("tree_name", FixedReadComparison.LikePattern, "甲%乙"),
                Assert.Single(filters, filter => filter.Field == "tree_name"));
            var order = type.GetMethod("ReadOrder201", flags)!;
            Assert.Equal(new[] { new FixedReadOrder("tree_name"), new FixedReadOrder("id", true) },
                Assert.IsAssignableFrom<IReadOnlyList<FixedReadOrder>>(order.Invoke(null, [request])));
            request.OrderBy = new() { Field = "treeName", Order = "descending" };
            Assert.Equal(new FixedReadOrder("tree_name", true),
                Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<FixedReadOrder>>(order.Invoke(null, [request]))));

            var plans = new List<string> { "ReadPlan201", "ExportReadPlan201" };
            if (pageNameOverride) plans.Add("CrossConditionPlan201");
            foreach (var planField in plans)
            {
                var plan = Assert.IsType<NonRedundantReadPlan>(type.GetField(planField, flags)!.GetValue(null));
                Assert.NotSame(plan, plan.BindAccount(actor));
                Assert.Throws<UnauthorizedAccessException>(() => plan.BindAccount(actor with { StoreId = null }));
                // 读取已生成的实际查询表达式，验证祖先递归、软删除与叶名计算均在分页前的 SQL 中。
                var mysql = typeof(NonRedundantReadPlan).GetProperty("MySql", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(plan);
                var expression = Assert.IsType<string>(typeof(MySqlNonRedundantReadPlan)
                    .GetMethod("Expression", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(mysql, ["tree_name"]));
                Assert.Contains("WITH RECURSIVE", expression);
                Assert.Contains("JSON_CONTAINS", expression);
                Assert.Contains(".`store_id`=@", expression);
                Assert.Contains(".`delete_no` IS NULL", expression);
                if (pageNameOverride) Assert.Contains(".`short_name`", expression);
                Assert.Equal(derived, expression.Contains(" AS CHAR)", StringComparison.Ordinal) && expression.Contains("`company_id`", StringComparison.Ordinal));
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>没有加入搜索目录的自动叶名也能约束页面，业务、覆盖导入和附件复用同一祖先条件。</summary>
    [Fact]
    public async Task Fixed_leaf_condition_compiles_for_original_page_and_membership()
    {
        const string application = "Example.FixedSelfTree";
        var catalog = RedundantMultiNameCacheTests.Published(Catalog("nr_tree", automatic: true));
        var sourceTable = catalog.ConfigTables.Single(table => table.Id == "2");
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        var targetPage = catalog.ConfigPages.Single(page => page.Id == "301");
        sourcePage.WhereSql += " AND tree_name LIKE '可见%' AND store_id=@current_store_id";
        targetPage.WhereSql += " AND store_id=@current_store_id";
        catalog.ConfigColumns.Add(new() { Id = "39", ConfigTableId = "3", ColumnName = "store_id", LogicalType = "int64" });
        catalog.ConfigColumns.Add(new() { Id = "29", ConfigTableId = "2", ColumnName = "store_id", LogicalType = "int64" });
        catalog.ConfigColumns.Single(column => column.Id == "22").SortNo = -10;
        sourcePage.IsDelete = 1;
        sourcePage.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        sourcePage.Extra["exportMethod"] = JsonSerializer.SerializeToElement("list");
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new { id = "412", configPageId = "201", actionType = 1, name = "核验" }));

        var model = GenerationModel.Create(catalog, application);
        var page = Assert.Single(model.Tables.Single(table => table.Source.Id == "2").Pages);
        Assert.Equal("tree_name", Assert.Single(page.Condition!.SelfTreeFields));
        Assert.Empty(page.Condition.CrossFields);
        Assert.DoesNotContain(page.Searchable, column => column.Source.ColumnName == "tree_name");

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-self-tree-page-condition");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, application);
            var code = File.ReadAllText(Path.Combine(generated, "Services/NrTreeSourceService.g.cs"));
            Assert.Contains("ApplyCondition(query,session,CrossConditionPlan201.BindAccount(actor),PageCondition201.BindAccount(actor)", code);
            Assert.Contains("var existing = await Scope201(actor, request.ParentId,locking:true).Where", code);
            Assert.Contains("RowsAsync(ExportReadPlan201.BindAccount(actor)", code);
            Assert.Contains("ButtonRecordQuery201", code);
            Assert.Contains("locking:true).Where", code);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(application + ".Generated.Services.NrTreeSourceService", true)!;
            var plan = Assert.IsType<NonRedundantReadPlan>(service.GetField("CrossConditionPlan201", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
            var membership = NonRedundantReads.CompilePageMembership(catalog, sourceTable, sourcePage,
                page.Condition.Syntax.Fields.ToArray(), page.Condition.CrossFields, page.Condition.SelfTreeFields);
            var actor = new RuntimeActor(29, "测试用户", false, catalog.YzProjectId, "5");
            Assert.Throws<UnauthorizedAccessException>(() => plan.BindAccount(actor));
            Assert.Throws<UnauthorizedAccessException>(() => membership.BindAccount(actor));

            using var session = new Metarill.Data.DatabaseSession(new() { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused" });
            var condition = FixedConditionSqlPlan.Compile(page.Condition.Syntax, page.Condition.Types).BindAccount(actor with { StoreId = 38 });
            var entity = assembly.GetTypes().Single(type => type.Name == "NrTreeSource");
            var method = typeof(NonRedundantSelfTreeTests).GetMethod(nameof(VerifyLeafScopeSql), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(entity);
            foreach (var scope in new[] { plan, membership })
            {
                Assert.Equal("id", Assert.Single(scope.OutputTypes.Keys));
                method.Invoke(null, [session, scope.BindAccount(actor with { StoreId = 38 }), condition, catalog.YzProjectId]);
            }
        }
        finally
        {
            await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>检查实体范围使用参数及真实祖先链，并在没有事务时拒绝当前锁。</summary>
    private static void VerifyLeafScopeSql<TEntity>(Metarill.Data.DatabaseSession session, NonRedundantReadPlan plan,
        FixedConditionSqlPlan condition, string projectId) where TEntity : class
    {
        var query = session.Select<TEntity>();
        Assert.Throws<InvalidOperationException>(() => NonRedundantCrossTableScopeSql.ApplyCondition(query, session, plan, condition, "scope_tree", projectId, locking: true));
        var sql = NonRedundantCrossTableScopeSql.ApplyCondition(query, session, plan, condition, "scope_tree", projectId).ToSql();
        Assert.Contains("WITH RECURSIVE", sql);
        Assert.Contains("`store_id`=@", sql);
        Assert.Contains("@scope_tree_condition_", sql);
        Assert.DoesNotContain("b.`tree_name`", sql);
        Assert.DoesNotContain("可见%", sql);
    }

    /// <summary>使用已发布来源页的隐藏物理字段，账号匹配值来自原授权接口。</summary>
    internal static SourceExactAuthorization PublishSourceExactScope(MetadataCatalog catalog)
    {
        catalog.ConfigColumns.Add(new()
        {
            Id="29991",ConfigTableId="2",ColumnName="scope_key",LogicalType="string",YzProjectId=catalog.YzProjectId,DefaultValue="许可范围"
        });
        catalog.ConfigPages.Single(page=>page.Id=="201").Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("scope_key");
        var admin=Assert.Single(catalog.YzAdminTypes);
        admin.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("realName");
        return new(new RuntimeActor(901,"全局自树精确范围",false,catalog.YzProjectId,admin.Id));
    }

    internal sealed class SourceExactAuthorization(RuntimeActor actor):IRuntimeAuthorization
    {
        internal string LastScopeOperation{get;private set;}="";
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string pageId,string operation)
        {
            Assert.True(pageId=="201"||pageId=="301"&&operation=="list");
        }
        public ExactDataManageValues ResolveExactDataManage(string pageId,string operation,string managerField)
        {
            Assert.Equal("201",pageId);
            Assert.Equal("real_name",managerField);
            LastScopeOperation=operation;
            return new(true,JsonSerializer.SerializeToElement(new[]{"许可范围"}));
        }
    }

    /// <summary>元数据仍是唯一来源，自动叶子名只在逻辑模型展开，不新建配置行。</summary>
    internal static MetadataCatalog Catalog(string prefix,string sourceType="string",string parentType="int64",bool automatic=false)
    {
        var catalog=CascadeTreeWriteTests.Catalog(prefix,sourceType,parentType);catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;
        if(automatic){catalog.ConfigColumns.RemoveAll(column=>column.Id=="26");catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="26");}
        var page=catalog.ConfigPages.Single(page=>page.Id=="201");page.IsImport=1;page.IsExport=1;catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="25").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);return catalog;
    }
}
