using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>完整包执行真实原页面／组件、包内Foundation构建及原在线更新动作，不用替代页面。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class RedundantCrossFullTests
{
    /// <summary>独立链、来源单层／重复角色、独立名称、双控件及隐藏用途分别构建和更新。</summary>
    [Theory]
    [InlineData("independent",false)][InlineData("independent",true)]
    [InlineData("source0",false)][InlineData("source1",false)][InlineData("source2",false)]
    [InlineData("repeat3",false)][InlineData("repeat5",false)][InlineData("repeat6",false)][InlineData("repeat7",false)]
    [InlineData("repeat3",true)][InlineData("repeat5",true)][InlineData("repeat6",true)][InlineData("repeat7",true)]
    [InlineData("double",false)][InlineData("hidden",false)]
    public async Task Full_package_builds_updates_and_keeps_original_vue(string kind,bool custom)
    {
        var c=Catalog(kind,custom);var before=JsonSerializer.Serialize(c);var root=NonRedundantApplicationFixture.Root();var model=GenerationModel.Create(c,"Example.RedundantCrossFull");Assert.Empty(GenerationCapabilityAudit.Collect(model));var boundary=Path.Combine(Path.GetTempPath(),"metarill-redundant-cross-full");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");
        try
        {
            var package=new ApplicationPackager().Create(c,output,model.Namespace,root);Assert.True(package.FrontendIncluded);Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);foreach(var path in new[]{"components/yzp-cascade-tree/yzp-cascade-tree.vue","common/yzp_runtime/detailLayoutRuntime.js","common/yzp_runtime/originalListOptionsMixin.js"})Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(root,"frontend/metarill_uni_admin",path)),await File.ReadAllBytesAsync(Path.Combine(output,"frontend",path)));
            using(var caps=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/generation-capabilities.json")))){var controls=caps.RootElement.GetProperty("supportedControlSubsets").EnumerateArray().Where(x=>x.TryGetProperty("sourceMode",out var mode)&&mode.GetString()=="crossTable").ToArray();Assert.Equal(kind=="double"?2:1,controls.Length);Assert.All(controls,x=>{Assert.True(x.GetProperty("fullApplicationAccepted").GetBoolean());Assert.True(x.GetProperty("renamePropagationSupported").GetBoolean());});}
            var hand=Path.Combine(output,"backend/generated/Services/RrFullSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 完整包更新必须保护的手写扩展。\n");var bytes=await File.ReadAllBytesAsync(hand);var next=JsonSerializer.Deserialize<MetadataCatalog>(before)!;next.ConfigColumns.Single(x=>x.Id=="22").Name="来源业务标识";var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(next,candidate,model.Namespace,root);var updater=new LocalGenerationUpdater();var update=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(update.CanApply);updater.Apply(update,update.PlanSha256);Assert.Equal(bytes,await File.ReadAllBytesAsync(hand));foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
            if(kind=="hidden"){var page=await File.ReadAllTextAsync(Path.Combine(output,"frontend/pages/yzp/rr_full_source-detail-201.vue"));Assert.DoesNotContain("<yzp-cascade-tree",page);var vo=await File.ReadAllTextAsync(Path.Combine(output,"backend/generated/VOs/RrFullSourcePage201Vo.g.cs"));Assert.DoesNotContain(" PlaceId ",vo);}else{var probe=NonRedundantApplicationFixture.Start("node",output);probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"RedundantCrossFullVueProbe.mjs"));probe.ArgumentList.Add(Path.Combine(output,"frontend"));probe.ArgumentList.Add(kind);probe.ArgumentList.Add(custom.ToString());await NonRedundantApplicationFixture.RunAsync(probe);}
            Assert.Equal(before,JsonSerializer.Serialize(c));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>原页面可使用各自的级联层标识，实体字段、共享槽和传播仍按表级角色编译。</summary>
    [Theory]
    [InlineData("independent")]
    [InlineData("repeat3")]
    [InlineData("shared")]
    [InlineData("shared", true)]
    public async Task Page_role_aliases_publish_with_the_same_storage_and_maintenance(string kind, bool legacyWhitespace = false)
    {
        const string app = "Example.CrossRoleAliases";
        var catalog = kind == "shared"
            ? SharedCrossTableGenerationTests.Catalog("rr_full", "string", "int64")
            : Catalog(kind, false);
        var original = catalog.ConfigPages.Single(page => page.Id == "201");
        var alternate = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(original))!;
        alternate.Id = "290";
        catalog.ConfigPages.Add(alternate);
        var control = catalog.ConfigColumns.Single(column => column.Id == "25");
        if (legacyWhitespace)
        {
            // 表级末层也采用原 Java 支持的角色，实际名称缓存必须以此角色登记。
            var stored = JsonNode.Parse(control.ControlDetail)!;
            stored["levels"]![2]!["key"] = "\u2007";
            control.ControlDetail = stored.ToJsonString();
        }
        var overlay = JsonNode.Parse(control.ControlDetail)!.AsObject();
        var levels = overlay["levels"]!.AsArray();
        var aliases = levels.Select((level, index) => "页面层" + (index + 1)).ToArray();
        if (legacyWhitespace)
        {
            aliases[0] = "\u00a0";
            aliases[1] = levels[1]!["table"]!.GetValue<string>();
        }
        for (var index = 0; index < levels.Count; index++)
            levels[index]!["key"] = legacyWhitespace && index == 1 ? "\u001c" : aliases[index];
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == "201").ToArray())
        {
            // 来源兼任字典时，原字典页仍是唯一开放实际名称和父键的候选页。
            if (kind == "repeat3" && field.ConfigColumnId != control.Id) continue;
            var cloned = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            cloned.Id = "290_" + field.Id;
            cloned.ConfigPageId = alternate.Id;
            if (field.ConfigColumnId == control.Id)
                cloned.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay.ToJsonString());
            catalog.ConfigPageColumns.Add(cloned);
        }
        if (kind != "repeat3")
        {
            alternate.IsImport = alternate.IsExport = 1;
            alternate.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
            control.Name = "级联路径";
        }
        var before = JsonSerializer.Serialize(catalog);
        var model = GenerationModel.Create(catalog, app);
        var source = model.Tables.Single(item => item.Source.Id == "2");
        var basePage = source.Pages.Single(page => page.Source.Id == "201");
        var aliasPage = source.Pages.Single(page => page.Source.Id == "290");
        var basePath = CrossTableWriteCompilation.ForService(model, source, basePage).Single(plan => plan.Read.Source.Source.Id == "25");
        var aliasPath = CrossTableWriteCompilation.ForService(model, source, aliasPage).Single(plan => plan.Read.Source.Source.Id == "25");
        Assert.Equal(aliases, aliasPath.Read.Levels.Select(level => level.Key));
        Assert.Equal(basePath.Levels.Select(level => level.Id.Source.Id), aliasPath.Levels.Select(level => level.Id.Source.Id));

        new FrontendPackager().Validate(catalog);
        var bindings = RelationPropagationCompilation.Bindings(model).Where(binding => binding.Source.Source.Id == "2").ToArray();
        Assert.Equal(kind == "shared" ? 4 : 3, bindings.Length);
        Assert.All(basePath.Levels, level => Assert.Equal(level.Read.Key,
            bindings.Single(binding => binding.Cache.Source.Id == level.Name.Source.Id).CrossTableLevelKey));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-cross-role-aliases");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), app);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            Assert.NotNull(assembly.GetType(app + ".Generated.GeneratedRelationMaintenance", true)!.GetProperty("Catalog")!.GetValue(null));
            if (kind != "repeat3")
            {
                var actor = new RuntimeActor(901, "级联角色测试", false, catalog.YzProjectId, "5");
                using var runtime = new SharedExcelReadTransport(assembly, app, source.Name,
                    pageId: "290", actor: actor, authorization: new RoleAliasAuthorization(actor));
                runtime.Add("RrFullCountry", new Dictionary<string, object?> { ["Id"] = 11L, ["Name"] = "国家甲",
                    ["YzProjectId"] = catalog.YzProjectId, ["Status"] = 1 });
                var option = Assert.Single(await runtime.CrossOptions("25", new CascadeTreeOptionsRequest { LevelKey = aliases[0] }));
                Assert.Equal(("11", "国家甲"), (option.Value, option.Name));
                await Assert.ThrowsAsync<ArgumentException>(() => runtime.CrossOptions("25",
                    new CascadeTreeOptionsRequest { LevelKey = basePath.Read.Levels[0].Key }));
                var parsed = await runtime.Parse(new() { ["级联路径"] = "国家甲//" });
                Assert.Equal("11", parsed["countryId"].ToString());
                runtime.Add(source.Name, new Dictionary<string, object?> { ["Id"] = 101L, ["YzProjectId"] = catalog.YzProjectId,
                    ["CountryId"] = 11L, ["CountryName"] = "国家甲" });
                var exported = await runtime.Export();
                var pathIndex = Array.IndexOf(exported.Headers.ToArray(), "级联路径");
                Assert.InRange(pathIndex, 0, exported.Headers.Count - 1);
                Assert.Equal("国家甲//", Assert.Single(exported.Rows)[pathIndex]);
            }
            if (kind == "shared")
            {
                var root = NonRedundantApplicationFixture.Root();
                var output = Path.Combine(directory, "full");
                var package = new ApplicationPackager().Create(catalog, output, app, root);
                Assert.True(package.FrontendIncluded);
                const string relativeComponent = "components/yzp-cascade-tree/yzp-cascade-tree.vue";
                Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(root, "frontend/metarill_uni_admin", relativeComponent)),
                    await File.ReadAllBytesAsync(Path.Combine(output, "frontend", relativeComponent)));
                var detail = await File.ReadAllTextAsync(Path.Combine(output, "frontend/pages/yzp/rr_full_source-detail-290.vue"));
                Assert.All(aliases, alias => Assert.True(detail.Contains(alias, StringComparison.Ordinal) ||
                    detail.Contains(JsonSerializer.Serialize(alias)[1..^1], StringComparison.Ordinal)));
            }
            Assert.Equal(before, JsonSerializer.Serialize(catalog));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>验证固定来源与真实字典页权限，不把层标识当作可选的授权对象。</summary>
    private sealed class RoleAliasAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation)
        {
            if (pageId == "290") Assert.Contains(operation, new[] { "list", "import", "export" });
            else { Assert.Equal("list", operation); Assert.Contains(pageId, new[] { "301", "401", "501", "801" }); }
        }
    }

    /// <summary>已发布的全局层、原默认前缀和显式辅助列应进入完整包及实际生成服务。</summary>
    [Theory]
    [InlineData("global")]
    [InlineData("emptyPrefix")]
    [InlineData("auxiliaryExport")]
    public async Task Full_publishes_confirmed_legacy_cross_table_configurations(string kind)
    {
        var catalog=Catalog("independent",false);
        var field=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if(kind=="global")
            catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(kind=="emptyPrefix")
        {
            var detail=JsonNode.Parse(field.ControlDetail)!;
            detail["levels"]![1]!["columnPrefix"]="";
            field.ControlDetail=detail.ToJsonString();
        }
        if(kind=="auxiliaryExport")
        {
            catalog.ConfigPages.Single(page=>page.Id=="201").IsExport=1;
            catalog.ConfigColumns.Add(new(){Id="990001",ConfigTableId="2",ColumnName="country_id",Name="原始国家ID",
                LogicalType="string",ColumnLength="100",LinkConfigTableId="3",YzProjectId=catalog.YzProjectId});
            catalog.ConfigPageColumns.Add(new(){Id="990002",ConfigPageId="201",ConfigColumnId="990001",IsShow=1,
                YzProjectId=catalog.YzProjectId});
        }

        var model=GenerationModel.Create(catalog,"Example.ConfirmedLegacyCross");
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        var page=source.Pages.Single(item=>item.Source.Id=="201");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var path=Assert.Single(CrossTableWriteCompilation.ForService(model,source,page)).Read;
        if(kind=="global")
        {
            Assert.True(path.Levels[0].Target.IsGlobal);
            Assert.Equal("301",path.Levels[0].Page.Source.Id);
            Assert.Contains(path.Levels[0].Page.Scopes,scope=>scope.Source=="project");
        }
        if(kind=="emptyPrefix")
            Assert.Equal(path.Levels[1].Target.Source.TableName,path.Levels[1].Prefix);
        if(kind=="auxiliaryExport")
            Assert.Contains(ExportRenderer.Columns(page),column=>column.Source.Id=="990001");

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-confirmed-legacy-cross");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var package=new ApplicationPackager().Create(catalog,output,model.Namespace,NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>坏定义与未证明用途在任何stage创建前整体拒绝，隐藏字段也不能绕过。</summary>
    [Theory][InlineData("unpublished")][InlineData("foreignRealm")][InlineData("invalidR0")][InlineData("badParent")][InlineData("pageOverride")][InlineData("idAlias")][InlineData("nameAlias")][InlineData("legacyImport")][InlineData("legacyExport")][InlineData("hiddenBad")][InlineData("virtual")][InlineData("hiddenVirtual")][InlineData("hiddenVirtualR0")][InlineData("badCompanion")][InlineData("sourceParent")]
    public async Task Unproven_use_rejects_full_atomically(string kind)
    {
        var c=Catalog(kind=="badCompanion"?"double":"independent",false);var control=c.ConfigColumns.Single(x=>x.Id=="25");var json=JsonNode.Parse(control.ControlDetail)!;
        if(kind=="unpublished")foreach(var page in c.ConfigPages)page.YzAdminTypeId="";
        if(kind=="foreignRealm")c.ConfigPages.Single(x=>x.Id=="301").YzProjectId="other";
        if(kind=="invalidR0"){c.ConfigTables.Single(x=>x.Id=="3").IsRongyu=0;c.ConfigColumns.Single(x=>x.ConfigTableId=="3"&&x.ColumnName=="name").IsVirtualColumn=1;}
        if(kind=="badParent")json["levels"]![1]!["parentField"]="id";
        if(kind=="idAlias")json["levels"]![0]!["idPropertyName"]="differentId";
        if(kind=="nameAlias")json["levels"]![0]!["namePropertyName"]="differentName";
        if(kind=="legacyImport")c.ConfigPages.Single(x=>x.Id=="201").Extra["importMethod"]=JsonSerializer.SerializeToElement("unknown");
        if(kind=="legacyExport"){var page=c.ConfigPages.Single(x=>x.Id=="201");page.IsExport=1;page.Extra["exportMethod"]=JsonSerializer.SerializeToElement("unknown");c.ConfigPageColumns.Single(x=>x.ConfigColumnId=="25").IsShow=1;}
        if(kind=="hiddenBad"){c.ConfigPageColumns.RemoveAll(x=>x.ConfigColumnId=="25");json["levels"]![1]!["whereSql"]="status=1";}
        if(kind is "virtual" or "hiddenVirtual" or "hiddenVirtualR0")control.IsVirtualColumn=1;if(kind is "hiddenVirtual" or "hiddenVirtualR0")c.ConfigPageColumns.RemoveAll(x=>x.ConfigColumnId=="25");if(kind=="hiddenVirtualR0")c.ConfigTables.Single(x=>x.Id=="2").IsRongyu=0;
        if(kind=="badCompanion"){var other=c.ConfigColumns.Single(x=>x.Id=="80");var second=JsonNode.Parse(other.ControlDetail)!;second["levels"]![1]!["whereSql"]="status=1";other.ControlDetail=second.ToJsonString();c.ConfigPageColumns.RemoveAll(x=>x.ConfigColumnId=="80");}
        if(kind=="sourceParent")c.ConfigPages.Single(x=>x.Id=="201").WhereSql+=" AND id=@parent_id";
        control.ControlDetail=json.ToJsonString();if(kind=="pageOverride"){json["levels"]![0]!["columnPrefix"]="changed_country";c.ConfigPageColumns.Single(x=>x.ConfigColumnId=="25").Extra["controlDetail"]=JsonSerializer.SerializeToElement(json.ToJsonString());}
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-redundant-full-reject");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));try{Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(c,output,"Example.RedundantFullReject",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output));if(Directory.Exists(boundary))Assert.Empty(Directory.EnumerateDirectories(boundary,Path.GetFileName(output)+".staging-*"));}finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }
    /// <summary>只组合现有真实目录，页面／控制器／菜单明确归属包内项目，不改原组件的属性或交互。</summary>
    internal static MetadataCatalog Catalog(string kind,bool custom)
    {
        const string prefix="rr_full";MetadataCatalog c=kind.StartsWith("repeat",StringComparison.Ordinal)?RedundantRepeatedCrossSourceTests.Catalog(prefix,int.Parse(kind[6..],System.Globalization.CultureInfo.InvariantCulture),"string","int64",custom):kind.StartsWith("source",StringComparison.Ordinal)?CrossTableSourceGraphTests.Catalog(prefix,int.Parse(kind[6..],System.Globalization.CultureInfo.InvariantCulture),"string","int64"):CrossTableNameCacheGenerationTests.Catalog(prefix,"string","int64",custom);
        if(kind=="double"){var source=c.ConfigColumns.Single(x=>x.Id=="25");var second=JsonSerializer.Deserialize<ColumnMetadata>(JsonSerializer.Serialize(source))!;second.Id="80";second.ColumnName="secondary_place_id";var json=JsonNode.Parse(source.ControlDetail)!;foreach(var level in json["levels"]!.AsArray())level!["columnPrefix"]="secondary_"+level!["columnPrefix"]!.GetValue<string>();second.ControlDetail=json.ToJsonString();c.ConfigColumns.Add(second);c.ConfigPageColumns.Add(new(){Id="20180",ConfigPageId="201",ConfigColumnId="80",IsShow=0,Extra=new(){["isDetailShow"]=JsonSerializer.SerializeToElement(1)}});}
        if(kind=="hidden")c.ConfigPageColumns.RemoveAll(x=>x.ConfigColumnId=="25");
        foreach(var record in c.ConfigTables.Cast<MetadataRecord>().Concat(c.ConfigColumns).Concat(c.ConfigPages).Concat(c.ConfigPageColumns))record.YzProjectId=c.YzProjectId;if(!c.YzAdminTypes.Any(x=>x.Id=="5"))c.YzAdminTypes.Add(new(){Id="5",YzProjectId=c.YzProjectId});foreach(var page in c.ConfigPages)page.YzAdminTypeId="5";c.ConfigMenus.Add(new(){Id="9001",YzProjectId=c.YzProjectId,YzAdminTypeId="5",Name="原跨表页面",Kind="GENERATED_PAGE",ConfigPageId="201"});return c;
    }
}
