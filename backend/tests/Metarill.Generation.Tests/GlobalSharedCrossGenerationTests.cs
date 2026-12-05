using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Data.Relations;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>全局共享生成从每个控制列固定完整页证明，原组件和生成协议保持。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GlobalSharedCrossGenerationTests
{
    /// <summary>四键与全部有效全局位置共176目录，R0和R1均经过同一生成证明。</summary>
    [Theory][InlineData("string","string",false)][InlineData("string","int64",false)][InlineData("int64","string",false)][InlineData("int64","int64",false)]
    [InlineData("string","string",true)][InlineData("string","int64",true)][InlineData("int64","string",true)][InlineData("int64","int64",true)]
    public void Global_shared_generation_has_complete_deduplicated_cache_scope(string type,string parent,bool shorter)
    {
        for(var mask=1;mask<=15;mask++)
        {
            if(shorter&&(mask&4)!=0)continue;foreach(var noProject in new[]{false,true})
            {
                var c=Catalog(type,parent,shorter,mask,noProject);var before=JsonSerializer.Serialize(c);var m=GenerationModel.Create(c,"Example.GlobalShared");
                foreach(var table in m.Tables.Where(t=>t.Source.Id is "2" or "12")){var page=Assert.Single(table.Pages);Assert.Empty(SharedCrossTableCompilation.ForPage(m,table,page).Gaps);Assert.Equal(2,Assert.Single(SharedCrossTableCompilation.ForPage(m,table,page).Groups).Plans.Count);}
                var bindings=RelationPropagationCompilation.Bindings(m).Where(b=>b.Source.Source.Id=="12").ToArray();Assert.Equal(shorter?3:4,bindings.Length);var definitions=RelationPropagationCompilation.Definitions(bindings);_=RelationMutationPlan.Compile(c,definitions);_=RelationMaintenanceCatalog.Compile(c,definitions);Assert.All(bindings,b=>Assert.Equal(b.Target.IsGlobal?b.Target.Pages.Single().Source.Id:null,b.CrossTablePageId));
                // 独立仓库只保留一个缓存定义，却仍携带当前控制列共同全局祖先页。
                var warehouse=bindings.Single(b=>b.Cache.Source.ColumnName=="warehouse_name");using var control=JsonDocument.Parse(c.ConfigColumns.Single(column=>column.Id==warehouse.CrossTableColumnId).ControlDetail);var expected=control.RootElement.GetProperty("levels").EnumerateArray().Where(level=>c.ConfigTables.Any(target=>target.TableName==level.GetProperty("table").GetString()&&target.Extra.GetValueOrDefault("scopeKind").ToString()=="global")).Select(level=>level.GetProperty("key").GetString()!).Order(StringComparer.Ordinal).ToArray();Assert.Equal(expected,warehouse.CrossTableGlobalPages?.Keys.Order(StringComparer.Ordinal).ToArray()??[]);Assert.Empty(GenerationCapabilityAudit.Collect(m));Assert.Equal(before,JsonSerializer.Serialize(c));
            }
        }
    }

    /// <summary>生成的维护目录必须保留共享层的实际候选页，重载后仍检查状态和派生终点。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false, true)]
    public async Task Shared_primary_key_publishes_its_fixed_maintenance_scope(bool global, bool derived,
        bool legacyGlobalRole = false, bool legacySharedPrefix = false)
    {
        const string ns = "Example.SharedFixedScope";
        var catalog = derived ? CrossTableExcelSharedGenerationTests.Catalog("derived-r1") :
            Catalog("int64", "int64", shorter: false, mask: global ? 2 : 0, noProject: global);
        if (legacyGlobalRole || legacySharedPrefix)
        {
            if (legacySharedPrefix) catalog.ConfigTables.Single(table => table.Id == "3").TableName = "country";
            foreach (var control in catalog.ConfigColumns.Where(column => column.ControlKind == "CascadeTree"))
            {
                var detail = JsonNode.Parse(control.ControlDetail)!;
                if (legacyGlobalRole) detail["levels"]![1]!["key"] = "\u2007";
                if (legacySharedPrefix)
                {
                    // 原 Java 空前缀沿用目标表名，两条共享路径仍引用同一个 country_id。
                    detail["levels"]![0]!["table"] = "country";
                    detail["levels"]![0]!["columnPrefix"] = "\u001c";
                }
                control.ControlDetail = detail.ToJsonString();
            }
        }
        var area = catalog.ConfigTables.Single(table => table.Id == "4");
        var page = catalog.ConfigPages.Single(row => row.ConfigTableId == area.Id);
        page.WhereSql = "status=1";
        var model = GenerationModel.Create(catalog, ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var source = model.Tables.Single(table => table.Source.Id == (derived ? "2" : "12"));
        var group = Assert.Single(SharedCrossTableCompilation.ForPage(model, source, Assert.Single(source.Pages)).Groups);
        Assert.All(group.Plans, branch => Assert.Contains(branch.Read.Levels, level => level.Page.Source.Id == page.Id));
        var bindings = derived ? RelationPropagationCompilation.DerivedBindings(model) : RelationPropagationCompilation.Bindings(model);
        var cache = Assert.Single(bindings, binding =>
            binding.Source.Source.Id == source.Source.Id && binding.Target.Source.Id == area.Id);
        var definition = Assert.Single(RelationPropagationCompilation.Definitions([cache]));
        Assert.Equal(page.Id, RelationMutationPlan.PublishedStoredCrossPageId(catalog, definition));
        if (legacyGlobalRole)
        {
            Assert.Equal("\u2007", definition.CrossTableLevelKey);
            Assert.Equal(page.Id, Assert.Single(definition.CrossTableGlobalPages!).Value);
            Assert.Equal(page.Id, definition.CrossTableGlobalPages!.GetValueOrDefault("\u2007"));
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-shared-physical-scope");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type = assembly.GetType(ns + ".Generated.GeneratedRelationMaintenance", throwOnError: true)!;
            var maintenance = Assert.IsType<RelationMaintenanceCatalog>(type.GetProperty("Catalog")!.GetValue(null));
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var plans = Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType().GetProperty("Plans", hidden)!.GetValue(maintenance));
            var plan = Assert.IsAssignableFrom<object>(plans[source.Source.Id]);
            Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
            var read = Assert.IsAssignableFrom<object>(plan.GetType().GetProperty("Read")!.GetValue(plan));
            var from = Assert.IsType<string>(read.GetType().GetProperty("From", hidden)!.GetValue(read));
            var join = Assert.Single(from.Split(" LEFT JOIN "), part => part.StartsWith("`" + area.TableName + "` ", StringComparison.Ordinal));
            Assert.Matches(@"\.\x60status\x60=@[A-Za-z0-9_]+", join);
            if (global) Assert.DoesNotContain("yz_project_id", join);
            else Assert.Contains("`yz_project_id`=@project_scope_number", join);
            if (derived) Assert.Contains("LEFT JOIN `shared_excel_company`", from);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>实际Full构建及两轮更新保留原页面、共享清理交互和手写扩展。</summary>
    [Theory][InlineData("string","string",false,1,false)][InlineData("string","int64",true,2,true)][InlineData("int64","string",false,8,true)][InlineData("int64","int64",false,15,true)]
    public async Task Full_global_shared_builds_with_original_frontend(string type,string parent,bool shorter,int mask,bool noProject)
    {
        var c=Catalog(type,parent,shorter,mask,noProject);var root=NonRedundantApplicationFixture.Root();var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-shared-full");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"app");try
        {
            new ApplicationPackager().Create(c,output,"Example.GlobalSharedFull",root);foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(c,candidate,"Example.GlobalSharedFull",root);var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);Assert.Equal("unchanged",updater.Apply(plan,plan.PlanSha256).Status);
            Assert.Equal(File.ReadAllBytes(Path.Combine(root,"frontend/metarill_uni_admin/components/yzp-cascade-tree/yzp-cascade-tree.vue")),File.ReadAllBytes(Path.Combine(output,"frontend/components/yzp-cascade-tree/yzp-cascade-tree.vue")));var probe=NonRedundantApplicationFixture.Start("node",output);probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"SharedCrossTableVueProbe.mjs"));probe.ArgumentList.Add(Path.Combine(output,"frontend"));probe.ArgumentList.Add(shorter.ToString().ToLowerInvariant());probe.ArgumentList.Add(SharedCrossFreshCatalogTests.Prefix);probe.Environment["METARILL_TEST_PROCESS_EVIDENCE_DIRECTORY"]=Path.Combine(root,".local/global-shared-aggregate/process-vue",type+"-"+parent+"-"+shorter);Directory.CreateDirectory(probe.Environment["METARILL_TEST_PROCESS_EVIDENCE_DIRECTORY"]!);await NonRedundantApplicationFixture.RunAsync(probe);
        }finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>无效页覆盖、项目变量、发布归属、精确范围候选和全局来源按整组拒绝。</summary>
    [Theory][InlineData("overlay")][InlineData("variable")][InlineData("unpublished")][InlineData("foreignPage")][InlineData("globalR0TargetExact")][InlineData("sourceGlobal")]
    public void Invalid_global_peer_cannot_publish_partial_group(string kind)
    {
        var c=Catalog("string","int64",false,1,false);var target=c.ConfigTables.Single(t=>t.Id=="3");var page=c.ConfigPages.Single(p=>p.Id=="301");if(kind=="overlay"){var overlay=System.Text.Json.Nodes.JsonNode.Parse(c.ConfigColumns.Single(column=>column.Id=="10080").ControlDetail)!;overlay["levels"]![0]!["nameField"]="missing";c.ConfigPageColumns.Single(p=>p.ConfigPageId=="1201"&&p.ConfigColumnId=="10080").Extra["controlDetail"]=JsonSerializer.SerializeToElement(overlay.ToJsonString());}if(kind=="variable")page.WhereSql="yz_project_id<>@current_yz_project_id";if(kind=="unpublished")target.YzProjectId="";if(kind=="foreignPage")page.YzProjectId="999";if(kind=="globalR0TargetExact"){target.IsRongyu=0;page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("name");}if(kind=="sourceGlobal"){var owner=c.ConfigTables.Single(t=>t.Id=="12");owner.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");owner.YzProjectId="";}
        // 非等值项目条件和不属于当前发布目录的来源，在页模型阶段就会拒绝。
        if(kind=="variable")
        {
            Assert.Throws<InvalidOperationException>(()=>GenerationModel.Create(c,"Example.GlobalSharedReject"));
            return;
        }
        if(kind=="sourceGlobal")
        {
            Assert.Throws<NotSupportedException>(()=>GenerationModel.Create(c,"Example.GlobalSharedReject"));
            return;
        }
        var model=GenerationModel.Create(c,"Example.GlobalSharedReject");var table=model.Tables.Single(t=>t.Source.Id=="12");var group=SharedCrossTableCompilation.ForPage(model,table,Assert.Single(table.Pages));Assert.Empty(group.Groups);Assert.NotEmpty(group.Gaps);
    }
    /// <summary>普通共享正式元数据只改显式全局目标；不允许派生全局名称或改变原页面。</summary>
    internal static MetadataCatalog Catalog(string type,string parent,bool shorter,int mask,bool noProject)
    {
        var c=SharedCrossFreshCatalogTests.Catalog(shorter?"short":"plain");foreach(var column in c.ConfigColumns.Where(column=>column.ConfigTableId is "2" or "12"&&column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&column.ColumnName!="id"&&column.ColumnName!="yz_project_id"&&column.ColumnName!="a_item_id"))column.LogicalType=type;
        c.ConfigColumns.Single(column=>column.Id=="106").LogicalType=type;
        foreach(var column in c.ConfigColumns.Where(column=>column.ConfigTableId is "4" or "5" or "8"&&column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&column.ColumnName!="id"&&column.ColumnName!="yz_project_id"))column.LogicalType=parent;
        ApplyGlobals(c,mask,noProject);return c;
    }
    /// <summary>所有共享生成实库模型复用相同显式目标标记与页面字段一致性规则。</summary>
    internal static void ApplyGlobals(MetadataCatalog c,int mask,bool noProject)
    {
        var ids=new[]{"3","4","5","8"};for(var role=0;role<4;role++)if((mask&(1<<role))!=0){var id=ids[role];c.ConfigTables.Single(t=>t.Id==id).Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");c.ConfigPages.Single(p=>p.ConfigTableId==id).WhereSql="status=1";if(noProject){var removed=c.ConfigColumns.Where(column=>column.ConfigTableId==id&&column.ColumnName=="yz_project_id").Select(column=>column.Id).ToHashSet(StringComparer.Ordinal);c.ConfigColumns.RemoveAll(column=>removed.Contains(column.Id));c.ConfigPageColumns.RemoveAll(field=>removed.Contains(field.ConfigColumnId));}}
    }

}
