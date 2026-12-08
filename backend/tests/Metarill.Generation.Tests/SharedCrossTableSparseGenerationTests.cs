using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Cascades;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>共享R0整组写入必须实际编译原生成Service，不能以成员打包冒充接线。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class SharedCrossTableSparseGenerationTests
{
    /// <summary>四种键、短主叶与固定派生目标实际生成编译，手写partial在重复生成后保持。</summary>
    [Theory][InlineData("string","string",false,false)][InlineData("string","int64",false,false)][InlineData("int64","string",false,false)][InlineData("int64","int64",false,false)][InlineData("string","int64",true,false)][InlineData("int64","string",true,false)][InlineData("string","int64",false,true)]
    public async Task Generated_shared_R0_services_compile_with_one_group_state(string type,string parent,bool shorter,bool derived)
    {
        var c=Catalog(type,parent,shorter,derived);var before=JsonSerializer.Serialize(c);var model=GenerationModel.Create(c,"Example.SharedSparse");var table=model.Tables.Single(t=>t.Source.Id=="2");var page=Assert.Single(table.Pages);Assert.Single(SharedCrossTableCompilation.ForPage(model,table,page).Groups);Assert.Equal(2,CrossTableWriteCompilation.ForService(model,table,page).Count);Assert.Empty(GenerationCapabilityAudit.Collect(model));var boundary=Path.Combine(Path.GetTempPath(),"metarill-shared-sparse-generation");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try{new CSharpGenerator().Generate(c,Path.Combine(directory,"generated"),model.Namespace);await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);var source=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/SharedCrossSourceService.g.cs"));Assert.Contains("PackSharedCross201_25(entity,submitted,sharedCrossMutations",source);Assert.Contains("VerifySharedCross201_25Async",source);Assert.Contains("state.VerifyStoredAsync",source);Assert.DoesNotContain("PackCross201_25(entity,submitted)",source);Assert.DoesNotContain("PackCross201_80(entity,submitted)",source);var hand=Path.Combine(directory,"generated/Services/SharedCrossSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 共享R0手写扩展不得覆盖。\n");var bytes=await File.ReadAllBytesAsync(hand);new CSharpGenerator().Generate(c,Path.Combine(directory,"generated"),model.Namespace);Assert.Equal(bytes,await File.ReadAllBytesAsync(hand));Assert.Equal(before,JsonSerializer.Serialize(c));}finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>新共享R0完整包及更新必须使用原组件和页面事件，实际Vue挂载不代替浏览器。</summary>
    [Theory][InlineData(false,false)][InlineData(true,false)][InlineData(false,true)]
    public async Task Full_shared_R0_builds_updates_and_mounts_original_vue(bool shorter,bool derived)
    {
        var c=Catalog("string","int64",shorter,derived);var root=NonRedundantApplicationFixture.Root();var boundary=Path.Combine(Path.GetTempPath(),"metarill-shared-sparse-full");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"app");
        try{new ApplicationPackager().Create(c,output,"Example.SharedSparseFull",root);var hand=Path.Combine(output,"backend/generated/Services/SharedCrossSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 共享R0完整包手写扩展。\n");var saved=await File.ReadAllBytesAsync(hand);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(c,candidate,"Example.SharedSparseFull",root);var updater=new LocalGenerationUpdater();var actions=new[]{"generate-project-config","sync-runtime","generate-all-page"};var plan=updater.Preview(output,candidate,actions);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(saved,await File.ReadAllBytesAsync(hand));Assert.Equal("unchanged",updater.Apply(updater.Preview(output,candidate,actions),updater.Preview(output,candidate,actions).PlanSha256).Status);foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);Assert.Equal(File.ReadAllBytes(Path.Combine(root,"frontend/metarill_uni_admin/components/yzp-cascade-tree/yzp-cascade-tree.vue")),File.ReadAllBytes(Path.Combine(output,"frontend/components/yzp-cascade-tree/yzp-cascade-tree.vue")));var probe=NonRedundantApplicationFixture.Start("node",output);probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"SharedCrossTableVueProbe.mjs"));probe.ArgumentList.Add(Path.Combine(output,"frontend"));probe.ArgumentList.Add(shorter.ToString().ToLowerInvariant());await NonRedundantApplicationFixture.RunAsync(probe);}finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>实际锁读已离开固定筛选的写入行，项目、账号、物理父级和软删除仍须匹配。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public async Task Shared_sparse_post_write_allows_leaving_a_literal_filter(bool selectionPage,bool exact)
    {
        const string ns = "Example.SharedSparseReceipt";
        var catalog = Catalog("int64", "int64", prefix: "shared_receipt");
        var page = catalog.ConfigPages.Single(item => item.Id == "201");
        if (selectionPage) page.Extra["type"] = JsonSerializer.SerializeToElement(2);
        page.WhereSql += " AND office_id=@parentId AND status=1 AND store_id=@current_store_id";
        catalog.ConfigColumns.AddRange([
            new(){Id="9001",ConfigTableId="2",ColumnName="office_id",LogicalType="int64",LinkConfigTableId="3",YzProjectId=catalog.YzProjectId},
            new(){Id="9002",ConfigTableId="2",ColumnName="status",LogicalType="int32",YzProjectId=catalog.YzProjectId},
            new(){Id="9003",ConfigTableId="2",ColumnName="store_id",LogicalType="int64",YzProjectId=catalog.YzProjectId}
        ]);
        catalog.ConfigPageColumns.Add(new(){Id="2019002",ConfigPageId=page.Id,ConfigColumnId="9002",
            YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=1});
        if(exact)
        {
            page.IsNew=1;
            page.IsImport=1;
            page.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("scope_key");
            catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("scope_key");
            catalog.ConfigColumns.Add(new(){Id="9004",ConfigTableId="2",ColumnName="scope_key",LogicalType="string",
                ColumnLength="32",YzProjectId=catalog.YzProjectId});
            catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new {
                id="86001",configPageId=page.Id,yzProjectId=catalog.YzProjectId,actionType=1,
                name="业务更新",sql="/admin/custom/business/update"
            }));
        }
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-shared-sparse-receipt");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor = new RuntimeActor(901, "共享级联保存", false, catalog.YzProjectId, "5") { StoreId = 27L };
            var row = new Dictionary<string,object?> {
                ["Id"]=51L,["YzProjectId"]=long.Parse(catalog.YzProjectId),["OfficeId"]=17L,["StoreId"]=27L,["Status"]=2
            };
            if(exact)
            {
                row["ScopeKey"]="准许范围";
                foreach(var operation in new[]{"create","update","import","copy","button"})
                {
                    var authorization = new ExactReceiptAuthorization(actor,operation);
                    await Verify(new(row), exactAuthorization:authorization);
                    Assert.Equal(operation,Assert.Single(authorization.ResolvedOperations));
                    var denied = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        Verify(new(row) { ["ScopeKey"]="越界范围" }, exactAuthorization:authorization));
                    Assert.Contains("共享R0存储后的真实作用域不一致",denied.Message);
                }
                var source=await File.ReadAllTextAsync(Path.Combine(generated,"Services/SharedReceiptSourceService.g.cs"));
                foreach(var operation in new[]{"create","update","copy"})
                {
                    var argument=operation=="copy"?"\"copy\"":
                        $"authorizationOperation == RecordMutationOperation.Import ? \"import\" : \"{operation}\"";
                    if(operation=="update")argument+=",businessButtonId";
                    Assert.Contains($"await VerifySharedCross201_25Async(entity,actor,parentId,sharedCrossMutations[\"25\"],cancellationToken,{argument});",source);
                }
                return;
            }
            await Verify(new(row),checkWriteEntry:true);

            foreach (var (field, wrongValue) in new (string,object)[] {
                ("Id", 52L), ("YzProjectId", 15L), ("OfficeId", 18L), ("StoreId", 28L),
                ("DeleteNo", new DateTime(2026,12,4))
            })
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Verify(new(row) { [field] = wrongValue }));
                Assert.Contains("共享R0存储后的真实作用域不一致", error.Message);
            }
            var storageError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Verify(new(row) { ["WarehouseId"] = 42L }));
            Assert.Contains("共享稀疏ID在存储后发生变化",storageError.Message);

            async Task Verify(Dictionary<string,object?> stored,bool checkWriteEntry=false,
                ExactReceiptAuthorization? exactAuthorization=null)
            {
                using var transport = new SharedExcelReadTransport(assembly, ns, "SharedReceiptSource",
                    sourceCondition:true,actor:actor,authorization:(IRuntimeAuthorization?)exactAuthorization??new ReplacementAuthorization(actor),
                    mysqlDialect:true);
                transport.Add("SharedReceiptSource", stored);
                if(checkWriteEntry)
                {
                    transport.Add("SharedReceiptCountry",new Dictionary<string,object?> {
                        ["Id"]=17L,["Name"]="父记录",["YzProjectId"]=row["YzProjectId"],["Status"]=1
                    });
                    var denied=await Assert.ThrowsAsync<BusinessRuleException>(() =>
                        transport.Update("""{"id":"51","status":3}""","17"));
                    Assert.Equal("数据不存在或无权限",denied.Message);
                }
                var type = assembly.GetType(ns + ".Generated.Entities.SharedReceiptSource", true)!;
                var entity = Activator.CreateInstance(type)!;
                foreach (var (field, value) in row) type.GetProperty(field)!.SetValue(entity, value);
                var service = transport.GeneratedService;
                var serviceType = service.GetType();
                const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
                var states = (IReadOnlyDictionary<string,SharedCrossTableSparseMutation>)serviceType
                    .GetMethod("CreateSharedCrossMutations201",BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null,[entity])!;
                var state = states["25"];
                await transport.Session.InTransactionAsync(async () =>
                {
                    await (Task)serviceType.GetMethod("NormalizeSharedCross201_25Async",privateInstance)!
                        .Invoke(service,[entity,actor,new HashSet<string>{"status"},false,state,CancellationToken.None,false])!;
                    var verify=serviceType.GetMethod("VerifySharedCross201_25Async",privateInstance)!;
                    object?[] args=[entity,actor,"17",state,CancellationToken.None];
                    if(exactAuthorization is not null&&verify.GetParameters().Length>args.Length)
                        args=[..args,exactAuthorization.Operation=="button"?"update":exactAuthorization.Operation,
                            exactAuthorization.Operation=="button"?"86001":null];
                    await (Task)verify.Invoke(service,args)!;
                    return true;
                });
                Assert.Contains("lock:SharedReceiptSource",transport.Reads);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>测试账号只获本次动作，匹配值来自真实生成查询使用的授权器。</summary>
    private sealed class ExactReceiptAuthorization(RuntimeActor actor,string operation):IRuntimeAuthorization
    {
        public string Operation=>operation;
        public List<string> ResolvedOperations { get; }=[];
        public RuntimeActor RequireActor()=>actor;

        public void RequirePagePermission(string pageId,string requested)
        {
            Assert.Equal("201",pageId);
            if(requested!=operation)throw new UnauthorizedAccessException("测试账号无此页面动作权限："+requested);
        }

        public ExactDataManageValues ResolveExactDataManage(string pageId,string requested,string managerField)
        {
            RequirePagePermission(pageId,requested);
            Assert.Equal("scope_key",managerField);
            ResolvedOperations.Add(requested);
            return new(true,JsonSerializer.SerializeToElement("准许范围"));
        }

        public ExactDataManageValues ResolveButtonExactDataManage(string pageId,string buttonId,string managerField)
        {
            Assert.Equal("201",pageId);
            Assert.Equal("86001",buttonId);
            Assert.Equal("scope_key",managerField);
            Assert.Equal("button",operation);
            ResolvedOperations.Add("button");
            return new(true,JsonSerializer.SerializeToElement("准许范围"));
        }
    }
    /// <summary>原更新入口整组换掉已失效的旧末端，仍核对本次新路径、权限和实际打包值。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generated_shared_R0_replaces_missing_frontiers_when_no_old_selection_is_kept(bool shorter)
    {
        const string prefix="shared_replace",ns="Example.SharedSparseReplace";
        var catalog=Catalog("int64","int64",shorter,prefix:prefix);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-shared-sparse-replace");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            await File.WriteAllTextAsync(Path.Combine(directory,"ObserveReplacement.cs"),"""
                using System.Collections.Generic;
                using Metarill.Core.Security;
                namespace Example.SharedSparseReplace.Generated.Services;
                public sealed partial class SharedReplaceSourceService
                {
                    public static object? Observed { get; private set; }
                    public static long? AreaBeforeSave { get; private set; }
                    public static bool CancelReplacement { get; set; }
                    partial void BeforeSave(Entities.SharedReplaceSource entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
                    {
                        Observed=entity;
                        AreaBeforeSave=entity.AreaId;
                        if(CancelReplacement)entity.WarehouseId=default;
                    }
                }
                """);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor=new RuntimeActor(901,"共享级联替换",false,catalog.YzProjectId,"5");
            var complete=new Dictionary<string,object?>{["id"]="51",["countryId"]="12",["areaId"]="22",["warehouseId"]="42"};
            if(!shorter)complete["placeId"]="32";

            var terminalOnly=new Dictionary<string,object?>(complete);
            terminalOnly.Remove("countryId");
            terminalOnly.Remove("areaId");
            var service=assembly.GetType(ns+".Generated.Services.SharedReplaceSourceService",true)!;
            object? ObservedArea()=>service.GetProperty("AreaBeforeSave")!.GetValue(null);
            object? Stored(string field)
            {
                var row=service.GetProperty("Observed")!.GetValue(null)!;
                return row.GetType().GetProperty(field)!.GetValue(row);
            }
            var healthyGuard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
            using(var runtime=Runtime(healthyGuard,oldWarehouse:true,oldPlace:true))
            {
                Assert.Same(healthyGuard.Stop,await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Update(JsonSerializer.Serialize(terminalOnly))));
                Assert.True(Equals(21L,ObservedArea()),$"钩子读取到 {ObservedArea()}，目标读取：{string.Join(", ",runtime.ReadCalls)}");
                Assert.Null(Stored("AreaId"));
                Assert.Equal(42L,Stored("WarehouseId"));
            }

            foreach(var submitted in new[]{complete,terminalOnly})
            {
                var guard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
                using var runtime=Runtime(guard);
                Assert.Same(guard.Stop,await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Update(JsonSerializer.Serialize(submitted))));
                Assert.Equal(RecordMutationOperation.Update,guard.Validation!.Operation);
                var entity=service.GetProperty("Observed")!.GetValue(null)!;
                Assert.Null(entity.GetType().GetProperty("CountryId")!.GetValue(entity));
                Assert.Null(entity.GetType().GetProperty("AreaId")!.GetValue(entity));
                Assert.Equal(42L,entity.GetType().GetProperty("WarehouseId")!.GetValue(entity));
                if(!shorter)Assert.Equal(32L,entity.GetType().GetProperty("PlaceId")!.GetValue(entity));
            }

            if(!shorter)
            {
                var mixedGuard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
                using var runtime=Runtime(mixedGuard,oldPlace:true);
                Assert.Same(mixedGuard.Stop,await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Update(JsonSerializer.Serialize(terminalOnly))));
                Assert.Null(ObservedArea());
                Assert.Equal(42L,Stored("WarehouseId"));
            }

            service.GetProperty("CancelReplacement")!.SetValue(null,true);
            try
            {
                var staleGuard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
                using var runtime=Runtime(staleGuard);
                var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Update(JsonSerializer.Serialize(terminalOnly)));
                Assert.Contains("节点不存在",error.Message);
                Assert.Null(staleGuard.Validation);
            }
            finally{service.GetProperty("CancelReplacement")!.SetValue(null,false);}

            using(var runtime=Runtime())
            {
                var retained=new Dictionary<string,object?>(complete){["warehouseId"]="41"};
                var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Update(JsonSerializer.Serialize(retained)));
                Assert.Contains("节点不存在",error.Message);
            }
            using(var runtime=Runtime())
            {
                var partial=new Dictionary<string,object?>(complete);
                partial.Remove("warehouseId");
                var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Update(JsonSerializer.Serialize(partial)));
                Assert.Contains("节点不存在",error.Message);
            }
            using(var runtime=Runtime())
            {
                var missing=new Dictionary<string,object?>(complete){["warehouseId"]="999"};
                var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Update(JsonSerializer.Serialize(missing)));
                Assert.Contains("节点不存在",error.Message);
            }

            SharedExcelReadTransport Runtime(CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite? writeGuard=null,
                bool oldWarehouse=false,bool oldPlace=false)
            {
                var runtime=new SharedExcelReadTransport(assembly,ns,"SharedReplaceSource",actor:actor,
                    authorization:new ReplacementAuthorization(actor),guard:writeGuard,mysqlDialect:true);
                Add("Country",12,"国乙");
                Add("Area",22,"区乙","SharedReplaceCountryId",12);
                Add("Warehouse",42,"仓乙","SharedReplaceAreaId",22);
                if(!shorter)Add("Place",32,"城乙","SharedReplaceAreaId",22);
                if(oldWarehouse||oldPlace)
                {
                    Add("Country",11,"国甲");
                    Add("Area",21,"区甲","SharedReplaceCountryId",11);
                }
                if(oldWarehouse)Add("Warehouse",41,"仓甲","SharedReplaceAreaId",21);
                if(!shorter&&oldPlace)Add("Place",31,"城甲","SharedReplaceAreaId",21);
                var original=new Dictionary<string,object?>{["Id"]=51L,["Name"]="原记录",["YzProjectId"]=catalog.YzProjectId,["WarehouseId"]=41L};
                if(!shorter)original["PlaceId"]=31L;
                runtime.Add("SharedReplaceSource",original);
                return runtime;

                void Add(string target,long id,string label,string? parent=null,long parentId=0)
                {
                    var row=new Dictionary<string,object?>{["Id"]=id,["Name"]=label,["YzProjectId"]=catalog.YzProjectId,["Status"]=1};
                    if(parent is not null)row[parent]=parentId;
                    runtime.Add("SharedReplace"+target,row);
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>整组替换只允许当前页更新及已发布的新目标字典查询。</summary>
    private sealed class ReplacementAuthorization(RuntimeActor actor):IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string pageId,string operation)=>
            Assert.True((pageId,operation) is ("201","update") or ("301","list") or ("401","list") or ("501","list") or ("801","list"),
                $"未发布的测试权限 {pageId}/{operation}");
    }

    /// <summary>实际生成原详情与筛选，并验证默认前缀未割裂共享组或修改原元数据。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,false)]
    [InlineData(0,true)]
    [InlineData(1,true)]
    public void Legacy_blank_cross_levels_keep_both_original_web_renderers_and_write_plans(int redundant,bool shared)
    {
        const string prefix="legacy_default";
        var catalog=Catalog("int64","int64",prefix:prefix);
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        if(!shared)
        {
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="80");
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="80");
        }

        foreach(var column in catalog.ConfigColumns.Where(column=>column.ConfigTableId=="2"&&column.ControlKind=="CascadeTree"))
        {
            var definition=JsonNode.Parse(column.ControlDetail)!;
            var levels=definition["levels"]!.AsArray();
            foreach(var level in levels.Take(2))
            {
                var target=level!["table"]!.GetValue<string>();
                level["key"]=column.Id=="25"?target:"";
                level["columnPrefix"]=column.Id=="25"?target:" ";
            }
            column.ControlDetail=definition.ToJsonString();
            var field=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId==column.Id);
            field.IsEdit=1;
            field.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
            if(column.Id=="25")
            {
                levels[0]!["columnPrefix"]="";
                levels[0]!["key"]=" ";
                levels[1]!["columnPrefix"]=" ";
                levels[1]!["key"]="";
                field.Extra["controlDetail"]=JsonSerializer.SerializeToElement(definition.ToJsonString());
            }
        }

        var before=JsonSerializer.Serialize(catalog);
        var model=GenerationModel.Create(catalog,"Example.LegacyDefaults");
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        var plans=CrossTableWriteCompilation.ForService(model,table,page);
        var groups=SharedCrossTableCompilation.ForPage(model,table,page);
        Assert.True(plans.Count==(shared?2:1),string.Join("；",groups.Gaps.Values));
        Assert.Equal(shared?1:0,groups.Groups.Count);
        Assert.All(plans,plan=>Assert.Null(CrossTableFrontendProof.Reason(model,page,plan)));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var detail=OriginalUniappDetailRenderer.Render(model,table,page,[]);
        var list=OriginalUniappListRenderer.Render(model,table,page);
        foreach(var vue in new[]{detail,list})
        {
            Assert.Contains("<yzp-cascade-tree",vue);
            Assert.Contains("&quot;columnPrefix&quot;:&quot;legacy_default_country&quot;",vue);
            Assert.Contains("&quot;key&quot;:&quot;legacy_default_area&quot;",vue);
            Assert.DoesNotContain("&quot;columnPrefix&quot;:&quot; &quot;",vue);
        }
        Assert.Contains("entity.legacyDefaultCountryName",detail);
        Assert.Equal(before,JsonSerializer.Serialize(catalog));
    }

    /// <summary>歧义存储、页覆盖、无效父身份／精确范围及隐藏坏同伴不能提前放开。</summary>
    [Theory][InlineData("default")][InlineData("overlay")][InlineData("parentName")][InlineData("exact")][InlineData("badPeer")]
    public void Invalid_shared_R0_keeps_all_members_closed(string kind)
    {
        var catalog = Catalog("string", "int64", false, false);
        var column = catalog.ConfigColumns.Single(field => field.Id == "80");
        var page = catalog.ConfigPages.Single(item => item.Id == "201");
        switch (kind)
        {
            case "default":
                column.DefaultValue = "1";
                break;
            case "overlay":
                var detail = JsonNode.Parse(column.ControlDetail)!;
                var root = detail["levels"]![0]!;
                var storedRole = (root["key"] ?? root["table"])!.GetValue<string>();
                var field = catalog.ConfigPageColumns.Single(item => item.ConfigPageId == page.Id && item.ConfigColumnId == column.Id);
                // 页面别名可以改，生成计划仍须解析到表级的同一个存储槽。
                root["key"] = "changed-root";
                field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(detail.ToJsonString());
                var valid = GenerationModel.Create(catalog, "Example.SharedSparseAlias");
                var source = valid.Tables.Single(table => table.Source.Id == "2");
                var plans = CrossTableWriteCompilation.ForService(valid, source, Assert.Single(source.Pages));
                Assert.Equal(2, plans.Count);
                var rootPlan = Assert.Single(plans, plan => plan.Read.Source.Source.Id == column.Id).Read.Levels[0];
                Assert.Equal("changed-root", rootPlan.Key);
                Assert.Equal(storedRole, rootPlan.StorageRoleKey);
                // 相同别名不能对应两个物理层位，任一分支冲突时整个共享组必须拒绝。
                detail["levels"]![1]!["key"] = "changed-root";
                field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(detail.ToJsonString());
                break;
            case "parentName":
                page.WhereSql += " AND country_name=@parentId";
                break;
            case "exact":
                page.Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement("unpublished_scope_field");
                break;
            case "badPeer":
                var peer = JsonNode.Parse(column.ControlDetail)!;
                peer["levels"]![2]!["nameField"] = "missing";
                column.ControlDetail = peer.ToJsonString();
                break;
        }
        var model = GenerationModel.Create(catalog, "Example.InvalidSharedSparse");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        Assert.Empty(CrossTableWriteCompilation.ForService(model, table, Assert.Single(table.Pages)));
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-invalid-shared-sparse");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        Assert.ThrowsAny<Exception>(() => new ApplicationPackager().Create(catalog, output, model.Namespace, NonRedundantApplicationFixture.Root()));
        Assert.False(Directory.Exists(output));
    }
    /// <summary>沿用同一个原共享控件模型，仅将来源改为非冗余，不重写原前端。</summary>
    internal static Metarill.Core.Metadata.MetadataCatalog Catalog(string type,string parent,bool shorter=false,bool derived=false,string prefix="shared_cross")
    {
        var c=SharedCrossTableGenerationTests.Catalog(prefix,type,parent,shorter,derived);c.ConfigTables.Single(t=>t.Id=="2").IsRongyu=0;return c;
    }
}
