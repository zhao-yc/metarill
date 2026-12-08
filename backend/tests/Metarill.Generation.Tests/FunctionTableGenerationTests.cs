using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Generation.Tests;

[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class FunctionTableGenerationTests : IDisposable
{
    private readonly string output = Path.Combine(Path.GetTempPath(), "metarill-function-form", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Whole_project_generation_retires_the_last_function_form_and_its_option_service()
    {
        Directory.CreateDirectory(output);
        var baseline = Catalog();
        var next = Catalog();
        next.ConfigPages.RemoveAll(page => page.Id == "102");
        next.ConfigPageColumns.RemoveAll(column => column.ConfigPageId == "102");
        next.ConfigMenus.RemoveAll(menu => menu.ConfigPageId == "102");
        next.ConfigButtons.RemoveAll(button => button.GetProperty("id").GetString() == "63");
        var target = Path.Combine(output, "target");
        var candidate = Path.Combine(output, "candidate");
        var packager = new ApplicationPackager();
        packager.Create(baseline, target, "Example.FunctionForm", SourceRoot());
        packager.Create(next, candidate, "Example.FunctionForm", SourceRoot());
        const string service = "backend/generated/Services/SummaryFormService.g.cs";
        const string controller = "backend/generated/Controllers/SummaryFormPage102Controller.g.cs";
        const string form = "frontend/pages/yzp/summary_form-detail-102.vue";
        var oldFiles = new[] { service, controller, form }.ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(target, path)));
        var updater = new LocalGenerationUpdater();
        var plan = updater.Preview(target, candidate, ["generate-all-page", "generate-project-config", "sync-runtime"]);
        Assert.True(plan.CanApply);
        Assert.Equal("committed", updater.Apply(plan, plan.PlanSha256).Status);
        foreach (var (path, bytes) in oldFiles) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(target, path)));
        var exclusions = File.ReadAllText(Path.Combine(target, "backend/generated/.metarill-retired-pages.targets"));
        Assert.Contains("../generated/Services/SummaryFormService.g.cs", exclusions);
        Assert.DoesNotContain("summary_form-detail-102", File.ReadAllText(Path.Combine(target, "frontend/pages.json")));
        Assert.Equal("committed", updater.InspectApplicationStatus(target, plan, plan.PlanSha256).Status);
    }

    /// <summary>从真实 Full 包验证原表单、候选权限、功能菜单与无持久化边界。</summary>
    [Theory]
    [InlineData(1, "physical")]
    [InlineData(0, "physical")]
    [InlineData(0, "derived")]
    [InlineData(0, "logical")]
    [InlineData(0, "ordinary")]
    [InlineData(0, "multi")]
    [InlineData(0, "shared")]
    public async Task Function_form_packages_its_original_detail_and_authorized_options_without_a_mapper(int scopedTargetStorage,string scope)
    {
        var catalog = WithScopedCheckbox(WithCascades(Catalog()), scopedTargetStorage);
        if(scope!="physical")ConfigureDerivedCheckboxScope(catalog,scope);
        var logical=scope is "logical" or "ordinary" or "multi" or "shared";
        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());

        var frontend = Path.Combine(output, "frontend");
        var detailPath = Path.Combine(frontend, "pages/yzp/summary_form-detail-102.vue");
        var detail = File.ReadAllText(detailPath);
        Assert.Contains("page_is_function_table:true", detail);
        Assert.Contains("page_is_delete:false", detail);
        Assert.Contains("page_is_update:true", detail);
        Assert.Contains("title", detail);
        Assert.Contains("findNameIdCustomer24", detail);
        Assert.Contains("createMultiSelectFieldMixin", detail);
        Assert.Contains("customer-list-101.vue", detail);
        Assert.Contains(":selectedIds=\"entity.customerIds\"", detail);
        Assert.Contains(":selectedNames=\"entity.customerNames\"", detail);
        Assert.Contains("receiveMultiSelection", detail);
        Assert.Contains("findNameIdApproved26", detail);
        Assert.Contains("v-model='entity.approvedIds'", detail);
        Assert.Contains("readonlyDisplayText(entity.approvedNames)", detail);
        Assert.Contains("cascadeTreePath27", detail);
        Assert.Contains("cascadeTreeOptions28", detail);
        Assert.Contains("cascadeTreeOptions29", detail);
        Assert.Contains("leaf-id-property='treeNodeId'", detail);
        Assert.Contains("leaf-id-property='placeId'", detail);
        Assert.Contains("<yzp-file-library v-model='entity.attachments' config-column-id='37' page-id='102' table-id='2'",detail);
        Assert.Contains(":record-id='id'",detail);
        Assert.Contains("/admin/sys/config_button/execute", detail);
        Assert.Contains("saveEntity", detail);
        Assert.False(File.Exists(Path.Combine(frontend, "pages/yzp/summary_form-list-102.vue")));
        var pages = File.ReadAllText(Path.Combine(frontend, "pages.json"));
        Assert.Contains("summary_form-detail-102", pages);
        Assert.DoesNotContain("summary_form-list-102", pages);
        Assert.DoesNotContain("\"102\"", File.ReadAllText(Path.Combine(frontend,"common/yzp_runtime/page-write-schema.generated.json")));

        var backend = Path.Combine(output, "backend/generated");
        Assert.False(File.Exists(Path.Combine(backend, "Entities/SummaryForm.g.cs")));
        Assert.False(File.Exists(Path.Combine(backend, "Mappers/SummaryFormMapper.g.cs")));
        var controller = File.ReadAllText(Path.Combine(backend, "Controllers/SummaryFormPage102Controller.g.cs"));
        Assert.Contains("findNameIdCustomer24/page", controller);
        Assert.Contains("authorization.RequirePagePermission(\"102\", operation)", controller);
        Assert.Contains("authorization.RequirePagePermission(\"101\", \"list\")", controller);
        Assert.DoesNotContain("[HttpPost(\"page\")]", controller);
        Assert.DoesNotContain("[HttpGet(\"detail/{id}\")]", controller);
        Assert.DoesNotContain("[HttpDelete]", controller);
        Assert.Contains("RelationOptionAuthorization.Require(authorization,\"102\",false,true)",controller);
        Assert.Contains("CheckboxOptions102_26Async(request,actor,cancellationToken)",controller);
        Assert.Contains("CascadePath102_27Async(request,Actor(\"list\")",controller);
        Assert.Contains("CrossPath102_28Async(request,Actor(\"list\")",controller);
        Assert.Contains("CrossOptions102_29Async(request,Actor(\"list\")",controller);
        var targetController = File.ReadAllText(Path.Combine(backend,"Controllers/CustomerPage101Controller.g.cs"));
        Assert.Contains("[HttpPost(\"selection/selected\")]",targetController);
        Assert.Contains("SelectionSelected101Async(request, Actor(\"list\"), cancellationToken)",targetController);
        var service = File.ReadAllText(Path.Combine(backend, "Services/SummaryFormService.g.cs"));
        Assert.Contains("Select<global::Example.FunctionForm.Generated.Entities.Customer>", service);
        Assert.Contains("entity.YzProjectId == long.Parse(actor.ProjectId", service);
        Assert.DoesNotContain("InsertAsync", service);
        Assert.DoesNotContain("MultiName",service);
        Assert.Contains("ReadCheckboxForm102_26",service);
        Assert.Contains("CheckboxTargetCondition102_26",service);
        Assert.Contains("findNameIdScoped38",detail);
        var label=logical?"scopedCountryNames":scopedTargetStorage==0?"scopedCountryLabels":"scopedNames";
        Assert.Contains($"readonlyDisplayText(entity.{label})",detail);
        Assert.Contains("Select<global::Example.FunctionForm.Generated.Entities.FunctionCountry>",service);
        Assert.Contains("parentQuery.Where(row=>row.DeleteNo==null)",service);
        if(logical)
        {
            Assert.DoesNotContain("row.CountryId==long.Parse(parentId!",service);
            Assert.Contains("filters.Add(new(\"country_id\",FixedReadComparison.Equal,",service);
        }
        else Assert.Contains("row.CountryId==long.Parse(parentId!",service);
        Assert.Contains("ResolveExactDataManage(\"103\", \"list\", \"real_name\")",service);
        Assert.Contains("CheckboxOptions102_38Async(request,actor,cancellationToken)",controller);
        if(scopedTargetStorage==0)
        {
            if(logical)
            {
                Assert.Contains("CompileExactCheckboxParentCandidate(\"1\",\"103\"",service);
                Assert.Contains(scope=="shared"?"FixedReadFilter.ForSharedExact(\"assigned_area_name\",":
                    "FixedReadFilter.ForCrossExact(\"assigned_area_name\",",service);
            }
            else
            {
                if(scope=="physical")Assert.Contains("CompileMultiLabel(\"1\",\"country_label\"",service);
                Assert.Contains("CheckboxTargetCondition102_38.BindAccount(actor)",service);
                Assert.Contains(scope=="derived"?"filters.Add(new(\"country_label\", FixedReadComparison.In,":
                    "filters.Add(new(\"owner_code\", FixedReadComparison.In,",service);
            }
            Assert.Contains("DerivedCheckboxPlan102_38.BindAccount(actor)",service);
        }
        else
        {
            Assert.Contains("ExactDataManageSql.Apply(query, session, \"owner_code\"",service);
            Assert.Contains("CheckboxTargetCondition102_38",service);
        }
        Assert.DoesNotContain("ValidateCheckbox",service);
        Assert.Contains("CrossTargetPlan102_29_1",service);
        Assert.Contains("CascadeScope102_27(RuntimeActor",service);
        Assert.Contains("relationAuthorization.RequirePagePermission(\"201\",\"list\")",service);
        Assert.Contains("relationAuthorization.RequirePagePermission(\"401\",\"list\")",service);
        Assert.DoesNotContain("ValidateCascade",service);
        var nav = File.ReadAllText(Path.Combine(output, "backend/Application.Host/DevelopmentNavigation.cs"));
        Assert.Contains("table.IsFunctionTable == 1 ? \"-detail-\" : \"-list-\"", nav);
        Assert.Contains("countEndpoint=table.IsFunctionTable==1?null", nav);
        var physical=MySqlSchemaPlanner.Compile(catalog,"form_test").Tables.Select(table=>table.Name).Order(StringComparer.Ordinal);
        Assert.Equal(new[]{"customer","function_area","function_country","function_place","function_tree_node"},physical);

        await VerifyVueAsync(output,"GeneratedFunctionFormProbe.mjs");
        await VerifyVueAsync(output,"GeneratedFunctionFormCascadeProbe.mjs");
        await VerifyVueAsync(output,"GeneratedFunctionFormFileProbe.mjs");
        await BuildFullAsync(output);

        // 严格构建后再装载类型，确认下发的精简目录可以初始化固定读取计划。
        CheckCheckboxPlan(output, scopedTargetStorage, logical);
    }

    /// <summary>原数据库复选按发布的业务键取数，父记录校验和候选谓词共用该键。</summary>
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, true, true)]
    public async Task Function_checkbox_uses_the_published_business_parent(bool exact, bool textParent, bool globalParent,
        bool int32Parent = false)
    {
        var catalog = WithScopedCheckbox(WithCascades(Catalog()), 0);
        ConfigureDerivedCheckboxScope(catalog, "multi");
        ConfigureBusinessSelectionParent(catalog, textParent, int32Parent);
        if (globalParent) PublishGlobalBusinessSelectionParent(catalog);
        if (!exact)
            catalog.ConfigPages.Single(page => page.Id == "103").Extra.Remove("exactDataManageMatchField");

        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        var parentType = int32Parent ? "int32-parent" : textParent ? "text-parent" : "business-parent";
        await VerifyVueAsync(output, "GeneratedFunctionFormProbe.mjs", parentType);
        var code = await File.ReadAllTextAsync(Path.Combine(output, "backend/generated/Services/SummaryFormService.g.cs"));
        var start = code.IndexOf(" CheckboxScope102_38Async(string? parentId", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = code.IndexOf(" CheckboxOptions102_38Async(", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var scope = code[start..end];
        Assert.Contains("actor.ProjectId", scope);
        Assert.DoesNotContain("row.Id==parentKey", scope);
        if (globalParent)
        {
            Assert.Contains("""CompileMultiGlobalParent("1","103")""",code);
            Assert.DoesNotContain(".KeyRowsAsync(CheckboxGlobalParent102_38",scope);
            Assert.Contains(".BusinessKeyRowsAsync(CheckboxGlobalParent102_38.BindAccount(actor)",scope);
        }
        else
            Assert.Contains("parentQuery.Where(row=>row.DeleteNo==null)", scope);
        if (textParent)
        {
            Assert.Contains(globalParent
                ?"""FixedReadFilter.ForTextParent("business_key",parentId!,businessKey:true)"""
                :"""ApplyTextParent(parentQuery,session,"business_key",parentId!,businessKey:true)""", scope);
            Assert.DoesNotContain("long.TryParse(parentId", scope);
            Assert.Contains("""FixedReadFilter.ForTextParent("country_id",parentId!,businessKey:true)""", code);
        }
        else
        {
            Assert.Contains(globalParent?"""new FixedReadFilter("business_key",FixedReadComparison.Equal,parentKey)""":
                "row.BusinessKey==parentKey", scope);
            var parser = int32Parent ? "int" : "long";
            Assert.Contains(parser + ".TryParse(parentId", scope);
            Assert.Contains($"""new("country_id",FixedReadComparison.Equal,{parser}.Parse(parentId!,CultureInfo.InvariantCulture))""", code);
        }
        Assert.Equal(exact, code.Contains("""ResolveExactDataManage("103", "list", "real_name")""", StringComparison.Ordinal));

        await BuildFullAsync(output);
        CheckCheckboxPlan(output, scopedTargetStorage: 0, logical: true, exact: exact,
            businessParentType: int32Parent ? "int32" : textParent ? "string" : "int64", globalBusinessParent: globalParent);
    }

    /// <summary>功能表下拉和复选共用同一个冗余字典实际发布的 INT 父键。</summary>
    [Theory]
    [InlineData("list", true)]
    [InlineData("list", false)]
    [InlineData("checkbox", true)]
    [InlineData("checkbox", false)]
    [InlineData("list", true, true)]
    [InlineData("list", false, true)]
    [InlineData("checkbox", true, true)]
    [InlineData("checkbox", false, true)]
    [InlineData("list", true, false, true)]
    [InlineData("checkbox", false, true, true)]
    [InlineData("list", true, true, true, true)]
    [InlineData("checkbox", false, true, true, true)]
    [InlineData("list", true, true, true, true, "country_name")]
    public async Task Function_options_use_published_stored_int32_parent(string control, bool exact, bool globalAncestor = false,
        bool originalAssociation = false, bool globalDictionary = false, string? storedDisplay = null)
    {
        var list = control == "list";
        var catalog = list ? WithFunctionList(Catalog(), "logical") : WithScopedCheckbox(WithCascades(Catalog()), 0);
        if (!list) ConfigureDerivedCheckboxScope(catalog, "multi");
        ConfigureBusinessSelectionParent(catalog, textParent: false, int32Parent: true);
        if (originalAssociation) SetOriginalParentAssociation(catalog);
        catalog.ConfigTables.Single(table => table.Id == "1").IsRongyu = 1;
        var targetPage = catalog.ConfigPages.Single(page => page.Id == "103");
        if (!exact) targetPage.Extra.Remove("exactDataManageMatchField");
        // 普通场景验证仅有常量的祖先发布页，精确场景再叠加当前经销商约束。
        var accountScope = exact || globalAncestor;
        if (globalAncestor)
            PublishGlobalBusinessSelectionParent(catalog);
        else
        {
            var parentPage = catalog.ConfigPages.Single(page => page.Id == "301");
            catalog.ConfigColumns.Add(new(){Id="409",ConfigTableId="4",ColumnName="status",LogicalType="int32"});
            parentPage.WhereSql = string.IsNullOrWhiteSpace(parentPage.WhereSql) ? "status=1" : parentPage.WhereSql + " AND status=1";
            if (accountScope)
            {
                catalog.ConfigColumns.Add(new(){Id="407",ConfigTableId="4",ColumnName="dealer_id",LogicalType="int64"});
                parentPage.WhereSql += " AND dealer_id=@current_dealer_id";
            }
        }
        if (accountScope) ConfigureStoredInt32DealerOwnership(catalog, globalAncestor);
        if (globalDictionary)
        {
            PublishGlobalStoredBusinessDictionary(catalog);
            AssertGlobalStoredBusinessDictionaryScope(catalog);
        }
        if (globalAncestor && !globalDictionary)
        {
            var target = catalog.ConfigTables.Single(table => table.Id == "1");
            Assert.Throws<InvalidOperationException>(() => NonRedundantReads.CompileProjectStoredInt32Parent(catalog, target, targetPage));
        }
        if (list)
        {
            catalog.ConfigColumns.RemoveAll(field => field.Id == "38");
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "38");
        }

        if (storedDisplay is not null) UseStoredDisplayName(catalog, storedDisplay, multi: false);
        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        var code = await File.ReadAllTextAsync(Path.Combine(output, "backend/generated/Services/SummaryFormService.g.cs"));
        var planField = list ? "OptionsAccountParentScope102_39" : "CheckboxStoredParentScope102_38";
        Assert.Contains($"RequireParentAsync(session,{planField},", code);
        Assert.Equal(exact, code.Contains("""ResolveExactDataManage("103", "list", "real_name")""", StringComparison.Ordinal));
        await VerifyVueAsync(output, list ? "GeneratedFunctionListProbe.mjs" : "GeneratedFunctionFormProbe.mjs",
            list ? storedDisplay is null ? "int32-form-parent" : "int32-form-parent-layer-name" : "int32-parent");
        await BuildFullAsync(output);

        // 从整包装载实际候选父计划，确认项目、状态和当前经销商都进入同一个已发布祖先谓词。
        var context = new AssemblyLoadContext("FunctionStoredOptions." + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var binary = File.OpenRead(Path.Combine(output,"backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var runtime = context.LoadFromStream(binary).GetType("Example.FunctionForm.Generated.Services.SummaryFormService", true)!;
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var paths = Assert.IsType<RedundantSharedParentPlan[]>(runtime.GetField(planField, hidden)!.GetValue(null));
            var level = Assert.Single(Assert.Single(paths).Levels);
            Assert.Equal("business_key", level.KeyColumn);
            Assert.Equal("301", level.PageId);
            Assert.Equal(globalAncestor, level.ProjectType is null);
            Assert.True(level.SoftDelete);
            Assert.True(level.Int32Key);
            Assert.Contains("status=1", level.ConditionDefinition);
            Assert.Equal(accountScope, level.ConditionDefinition.Contains("dealer_id=@current_dealer_id", StringComparison.Ordinal));
            if (accountScope)
            {
                var actor = new RuntimeActor(7, "测试账号", false, "100", "70") { DealerId = 7 };
                Assert.NotNull(level.Condition!.BindAccount(actor));
                Assert.Throws<UnauthorizedAccessException>(() => level.Condition.BindAccount(actor with { DealerId = null }));
            }
        }
        finally { context.Unload(); }
    }

    /// <summary>表单 INT 字段不能作为实际发布的 BIGINT 父业务键使用。</summary>
    [Fact]
    public void Function_checkbox_rejects_int32_field_for_bigint_business_parent()
    {
        var catalog = WithScopedCheckbox(WithCascades(Catalog()), 0);
        ConfigureDerivedCheckboxScope(catalog, "multi");
        ConfigureBusinessSelectionParent(catalog, textParent: false);
        catalog.ConfigColumns.Single(column => column.Id == "94").LogicalType = "int32";
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot()));
        Assert.Contains("功能表页面须开启唯一的目标父表单字段", error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>功能表的业务键沿用原控件和远端只读权限，整个包不生成来源持久化。</summary>
    [Theory]
    [InlineData("int64","physical","9007199254740995")]
    [InlineData("string","physical","001")]
    [InlineData("string","derived","A-01")]
    [InlineData("string","global","Ab-01")]
    public async Task Function_self_tree_preserves_the_published_business_key(string keyType,string targetKind,string selected)
    {
        const string ns="Example.FunctionForm";
        var catalog=WithCascades(Catalog());
        var source=catalog.ConfigColumns.Single(column=>column.Id=="27");
        source.LogicalType=keyType;
        source.DefaultValue=selected;
        catalog.ConfigColumns.Single(column=>column.Id=="306").LogicalType=keyType;
        var target=catalog.ConfigTables.Single(table=>table.Id=="3");
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="201");
        if(targetKind=="global")
        {
            target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            targetPage.WhereSql="";
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="303");
        }
        if(targetKind=="derived")
        {
            target.IsRongyu=0;
            var label=catalog.ConfigColumns.Single(column=>column.Id=="302");
            label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("dictionary.name");
            catalog.ConfigColumns.Add(new(){Id="309",ConfigTableId="3",YzProjectId=catalog.YzProjectId,ColumnName="dictionary_id",
                LogicalType="int64",ControlKind="List",LinkConfigTableId="4",ControlDetail="""{"tableId":"4","pageId":"301","nameField":"name"}"""});
        }
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog,"3","27",keyType);
        Assert.Contains("alternate_tree_index",CascadeTreeStorageColumns.RequiredNodeIndexes(catalog));
        Assert.Contains(GenerationMetadataPublisher.ForRelations(catalog).ConfigIndexes,index=>
            index.GetProperty("id").GetString()=="alternate_tree_index");

        var project=GenerationModel.Create(catalog,ns);
        var owner=project.Tables.Single(table=>table.Source.Id=="2");
        var page=owner.Pages.Single(instance=>instance.Source.Id=="102");
        var plan=CascadeTreeReadCompilation.Resolve(project,owner,page,owner.Columns.Single(column=>column.Source.Id=="27"));
        Assert.True(plan.Definition is not null,plan.Reason);
        Assert.Equal(keyType,plan.Definition.Key.Source.LogicalType);
        new ApplicationPackager().Create(catalog,output,ns,SourceRoot());
        var generated=Path.Combine(output,"backend/generated");
        var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/SummaryFormService.g.cs"));
        Assert.Contains("relationAuthorization.RequirePagePermission(\"201\",\"list\")",service);
        Assert.Contains(keyType=="string"?"request.ParseTextLeaf()":"row.NodeBusinessKey==id",service);
        if(targetKind=="derived")Assert.Contains("DerivedCascadePlan102_27",service);
        Assert.DoesNotContain("ValidateCascade",service);
        Assert.DoesNotContain("InsertAsync",service);
        Assert.False(File.Exists(Path.Combine(generated,"Entities/SummaryForm.g.cs")));
        Assert.False(File.Exists(Path.Combine(generated,"Mappers/SummaryFormMapper.g.cs")));
        Assert.DoesNotContain(MySqlSchemaPlanner.Compile(catalog,"form_test").Tables,table=>table.Name=="summary_form");
        await VerifyVueAsync(output,"GeneratedFunctionFormCascadeProbe.mjs",selected);
        await BuildFullAsync(output);

        var context=new AssemblyLoadContext("FunctionSelfTree."+Guid.NewGuid().ToString("N"),isCollectible:true);
        try
        {
            using var binary=File.OpenRead(Path.Combine(output,"backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var runtime=context.LoadFromStream(binary).GetType(ns+".Generated.Services.SummaryFormService",true)!;
            RuntimeHelpers.RunClassConstructor(runtime.TypeHandle);
            Assert.NotNull(runtime.GetMethod("CascadeOptions102_27Async"));
            Assert.NotNull(runtime.GetMethod("CascadePath102_27Async"));
        }
        finally { context.Unload(); }

        var overlay=catalog.ConfigPageColumns.Single(column=>column.ConfigPageId=="102"&&column.ConfigColumnId=="27");
        var altered=System.Text.Json.Nodes.JsonNode.Parse(source.ControlDetail)!;
        altered["selfTree"]!["idField"]="id";
        overlay.Extra["controlDetail"]=JsonSerializer.SerializeToElement(altered);
        Assert.Contains("页级配置不能替换表级业务节点键",Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog)).Message);
        overlay.Extra.Remove("controlDetail");
        catalog.ConfigIndexes.Clear();
        Assert.Contains(targetKind=="global"?"全局自树业务键需要单列唯一索引":"联合唯一索引",
            Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog)).Message);
    }

    /// <summary>功能表共享根和末级可使用文本业务键，原按钮以表单参数提交完整路径。</summary>
    [Theory]
    [InlineData("physical")]
    [InlineData("derived")]
    [InlineData("global-account")]
    public async Task Function_cross_table_keeps_text_keys_in_candidates_and_button_payload(string scenario)
    {
        const string ns="Example.FunctionForm";
        var catalog=WithCascades(Catalog());
        var shortPath=catalog.ConfigColumns.Single(column=>column.Id=="28");
        var longPath=catalog.ConfigColumns.Single(column=>column.Id=="29");
        CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,longPath,primaryLevel:1);
        var shortDefinition=System.Text.Json.Nodes.JsonNode.Parse(shortPath.ControlDetail)!;
        shortDefinition["levels"]![0]!["idField"]="business_key";
        shortPath.ControlDetail=shortDefinition.ToJsonString();
        longPath.DefaultValue="Ab-A";
        foreach(var key in catalog.ConfigColumns.Where(column=>column.ColumnName=="business_key"||column.Id=="506"))
        {
            key.LogicalType="string";
            key.ColumnLength="50";
        }
        if(scenario=="derived")
        {
            var area=catalog.ConfigColumns.Single(column=>column.Id=="502");
            area.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            area.Extra["columnFullName"]=JsonSerializer.SerializeToElement("dictionary.name");
            catalog.ConfigColumns.Add(new(){Id="509",ConfigTableId="5",ColumnName="dictionary_id",LogicalType="int64",
                LinkConfigTableId="4",ControlKind="List",ControlDetail="""{"tableId":"4","pageId":"301","nameField":"name"}"""});
        }
        if(scenario=="global-account")
        {
            catalog.ConfigTables.Single(table=>table.Id=="4").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="403");
            catalog.ConfigIndexColumns.RemoveAll(column=>column.GetProperty("configColumnId").GetString()=="403");
            catalog.ConfigColumns.Single(column=>column.Id=="506").LinkConfigTableId="";
            catalog.ConfigColumns.Add(new(){Id="407",ConfigTableId="4",ColumnName="dealer_id",LogicalType="string"});
            catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql="dealer_id=@current_dealer_id";
        }
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="2");
        var page=table.Pages.Single(item=>item.Source.Id=="102");
        var cross=CrossTableReadCompilation.ForPage(model,table,page);
        Assert.Equal(2,cross.Count);
        Assert.All(cross,plan=>Assert.True(plan.Levels[0].TextKey));
        Assert.True(cross.Single(plan=>plan.Source.Source.Id=="29").Levels[^1].TextKey);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        Assert.Contains(GenerationMetadataPublisher.ForRelations(catalog).ConfigIndexes,index=>
            index.GetProperty("id").GetString()=="business_index_4");
        new ApplicationPackager().Create(catalog,output,ns,SourceRoot());
        var generated=Path.Combine(output,"backend/generated");
        var service=await File.ReadAllTextAsync(Path.Combine(generated,"Services/SummaryFormService.g.cs"));
        Assert.Contains("relationAuthorization.RequirePagePermission(\"301\",\"list\")",service);
        Assert.Contains("PathByKeyAsync(2,request.ParseTextLeaf()",service);
        Assert.DoesNotContain("NormalizeCross",service);
        Assert.False(File.Exists(Path.Combine(generated,"Entities/SummaryForm.g.cs")));
        Assert.False(File.Exists(Path.Combine(generated,"Mappers/SummaryFormMapper.g.cs")));
        Assert.DoesNotContain(MySqlSchemaPlanner.Compile(catalog,"form_test").Tables,item=>item.Name=="summary_form");
        if(scenario=="global-account")Assert.Contains("CrossCondition102_29_0.BindAccount(actor)",service);
        await VerifyVueAsync(output,"GeneratedFunctionFormCascadeProbe.mjs","crossText");
        await BuildFullAsync(output);

        var overlay=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId=="102"&&item.ConfigColumnId=="28");
        shortDefinition["levels"]![0]!["idField"]="id";
        overlay.Extra["controlDetail"]=JsonSerializer.SerializeToElement(shortDefinition);
        Assert.Contains("页级配置不能替换表级业务节点键",Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog)).Message);
        overlay.Extra.Remove("controlDetail");
        catalog.ConfigColumns.Add(new(){Id="function_invalid_root",ConfigTableId="2",ColumnName="country_id",LogicalType="int64",IsVirtualColumn=1});
        Assert.Contains("功能表级联字段 country_id",Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog)).Message);
    }

    /// <summary>原功能表接收 INT 自树与共享跨表业务键，不创建来源物理表。</summary>
    [Fact]
    public async Task Function_form_preserves_int32_cascade_keys_in_options_and_button_payload()
    {
        const string ns = "Example.FunctionForm";
        var catalog = WithCascades(Catalog());
        var self = catalog.ConfigColumns.Single(column => column.Id == "27");
        var shortPath = catalog.ConfigColumns.Single(column => column.Id == "28");
        var longPath = catalog.ConfigColumns.Single(column => column.Id == "29");
        self.LogicalType = shortPath.LogicalType = longPath.LogicalType = "int32";
        self.DefaultValue = "101";
        NonRedundantSelfTreeTests.AddBusinessTreeKey(catalog, "3", "27", "int32");
        CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog, longPath);

        // 短链与长链共享同一国家和地区键，表单还显式配置国家参数。
        var shortDefinition = System.Text.Json.Nodes.JsonNode.Parse(shortPath.ControlDetail)!;
        foreach (var level in shortDefinition["levels"]!.AsArray())
            level!["idField"] = "business_key";
        shortPath.ControlDetail = shortDefinition.ToJsonString();
        catalog.ConfigColumns.Add(new()
        {
            Id = "form_country_parameter", ConfigTableId = "2", ColumnName = "country_id",
            LogicalType = "int32", IsVirtualColumn = 1, LinkConfigTableId = "4"
        });
        foreach (var column in catalog.ConfigColumns.Where(column =>
            column.ColumnName == "business_key" || column.Id is "306" or "506" or "606"))
            column.LogicalType = "int32";

        var model = GenerationModel.Create(catalog, ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        Assert.Contains("alternate_tree_index", CascadeTreeStorageColumns.RequiredNodeIndexes(catalog));
        Assert.Equal(3, CrossTableStorageColumns.RequiredNodeIndexes(catalog).Count);
        new ApplicationPackager().Create(catalog, output, ns, SourceRoot());
        var generated = Path.Combine(output, "backend/generated");
        var service = await File.ReadAllTextAsync(Path.Combine(generated, "Services/SummaryFormService.g.cs"));
        Assert.Contains("row.NodeBusinessKey==(int)id", service);
        Assert.Contains("row.BusinessKey==key", service);
        Assert.Contains("relationAuthorization.RequirePagePermission(\"201\",\"list\")", service);
        Assert.Contains("relationAuthorization.RequirePagePermission(\"301\",\"list\")", service);
        Assert.False(File.Exists(Path.Combine(generated, "Entities/SummaryForm.g.cs")));
        Assert.DoesNotContain(MySqlSchemaPlanner.Compile(catalog, "form_test").Tables, item => item.Name == "summary_form");
        await VerifyVueAsync(output, "GeneratedFunctionFormCascadeProbe.mjs", "int32Path");
        await BuildFullAsync(output);

        // 不能把 BIGINT 候选装入 INT 表单参数，或借页级覆盖退回实体主键。
        var originalKey = catalog.ConfigColumns.Single(column => column.Id == "alternate_tree_key");
        originalKey.LogicalType = "int64";
        catalog.ConfigColumns.Single(column => column.Id == "306").LogicalType = "int64";
        Assert.Contains("INT", Assert.Throws<InvalidOperationException>(() => new FrontendPackager().Validate(catalog)).Message);
        originalKey.LogicalType = "int32";
        catalog.ConfigColumns.Single(column => column.Id == "306").LogicalType = "int32";
        var overrideField = catalog.ConfigPageColumns.Single(column => column.ConfigPageId == "102" && column.ConfigColumnId == "27");
        var primaryKeyOverlay = System.Text.Json.Nodes.JsonNode.Parse(self.ControlDetail)!;
        primaryKeyOverlay["selfTree"]!["idField"] = "id";
        overrideField.Extra["controlDetail"] = JsonSerializer.SerializeToElement(primaryKeyOverlay);
        Assert.Contains("页级配置不能替换表级业务节点键",
            Assert.Throws<InvalidOperationException>(() => new FrontendPackager().Validate(catalog)).Message);
        overrideField.Extra.Remove("controlDetail");

        // 共享虚拟上级是 INT，也必须匹配该层键的完整值域。
        catalog.ConfigColumns.Single(column => column.Id == "business_4").LogicalType = "int64";
        catalog.ConfigColumns.Single(column => column.Id == "506").LogicalType = "int64";
        Assert.Contains("功能表级联字段 country_id",
            Assert.Throws<InvalidOperationException>(() => new FrontendPackager().Validate(catalog)).Message);
    }

    /// <summary>实际生成的 type=2 目标在列表和已选回读中使用同一精确权限和父范围。</summary>
    [Theory]
    [InlineData("physical")]
    [InlineData("nested")]
    [InlineData("logical")]
    [InlineData("logicalText")]
    [InlineData("logicalTextOrdinary")]
    [InlineData("logicalInt32")]
    [InlineData("logicalInt32Ordinary")]
    [InlineData("logicalInt32Global")]
    [InlineData("logicalInt32GlobalOrdinary")]
    public async Task Function_multiselect_uses_the_published_parent_and_exact_scope(string scenario)
    {
        var textParent = scenario.StartsWith("logicalText", StringComparison.Ordinal);
        var int32Parent = scenario.StartsWith("logicalInt32", StringComparison.Ordinal);
        var globalParent = scenario.StartsWith("logicalInt32Global", StringComparison.Ordinal);
        var exact = !scenario.EndsWith("Ordinary", StringComparison.Ordinal);
        var catalog=WithScopedCheckbox(WithCascades(Catalog()),scenario=="physical"?1:0);
        var target=catalog.ConfigPages.Single(page=>page.Id=="103");
        var name="name";
        if (scenario == "logical" || textParent || int32Parent) ConfigureDerivedCheckboxScope(catalog, "multi");
        else if(scenario=="nested")
        {
            ConfigureDerivedCheckboxScope(catalog,"derived");
            name="country_label";
            // 中间页使用已发布的 R0 读取合同，确保账号变量确实进入联接计划。
            catalog.ConfigTables.Single(table=>table.Id=="4").IsRongyu=0;
            catalog.ConfigColumns.Add(new(){Id="407",ConfigTableId="4",ColumnName="store_id",LogicalType="int64"});
            catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql+=" AND store_id=@current_store_id";
            catalog.ConfigPageColumns.Add(new(){Id="10319",ConfigPageId="103",ConfigColumnId="19",IsShow=1});
        }
        if (textParent || int32Parent) ConfigureBusinessSelectionParent(catalog, textParent, int32Parent);
        if (globalParent) PublishGlobalBusinessSelectionParent(catalog);
        if (!exact) target.Extra.Remove("exactDataManageMatchField");
        target.Extra["type"]=JsonSerializer.SerializeToElement(2);
        catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="2",ColumnName="review_ids",LogicalType="string",
            ControlKind="MultiSelectPage",LinkConfigTableId="1",IsVirtualColumn=1,
            ControlDetail=JsonSerializer.Serialize(new{pageId="103",nameField=name})});
        catalog.ConfigPageColumns.Add(new(){Id="10239",ConfigPageId="102",ConfigColumnId="39",IsEdit=1});
        new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot());

        var generated=Path.Combine(output,"backend/generated");
        var form=await File.ReadAllTextAsync(Path.Combine(output,"frontend/pages/yzp/summary_form-detail-102.vue"));
        Assert.Contains("customer-list-103.vue",form);
        Assert.Contains("reviewCountryId",form);
        var controller=await File.ReadAllTextAsync(Path.Combine(generated,"Controllers/CustomerPage103Controller.g.cs"));
        Assert.Contains("SelectionSelected103Async(request, Actor(\"list\")",controller);
        var code=await File.ReadAllTextAsync(Path.Combine(generated,"Services/CustomerService.g.cs"));
        Assert.Equal(exact, code.Contains("""ResolveExactDataManage("103", authorizationOperation, "real_name")""", StringComparison.Ordinal));
        var index=code.IndexOf(" SelectionSelected103Async(",StringComparison.Ordinal);
        Assert.True(index>=0);
        var selected=code[index..];
        Assert.Contains("await ValidateSelectionParents103Async(request.ParentId",selected);
        Assert.Contains(scenario=="physical"?"entities.Count != selected.Length":"selectedRows.Count!=selected.Length",selected);
        if(scenario!="physical")
        {
            Assert.Contains("PageAsync(ReadPlan103.BindAccount(actor)",code);
            Assert.Contains("KeyRowsAsync(ReadPlan103.BindAccount(actor)",selected);
            Assert.Contains("ReadFilters103(new PageRequest{ParentId=request.ParentId}",selected);
        }

        if (textParent)
        {
            Assert.Contains("PathByKeyAsync(0,LogicalParentId103(parentId),cancellationToken)", code);
            Assert.Contains("""FixedReadFilter.ForTextTree("country_id",[request.ParentId!])""", code);
        }
        if (int32Parent)
        {
            Assert.Contains("!int.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture", code);
            if (!globalParent) Assert.Contains("_=LogicalParentId103(parentId);await CrossReader103_", code);
        }
        await VerifyVueAsync(output, "GeneratedFunctionScopedMultiProbe.mjs", int32Parent ? "int32-parent" : textParent ? "text-parent" : null);
        await BuildFullAsync(output);
        if (scenario != "nested" && !globalParent) return;
        var context=new AssemblyLoadContext("ScopedFunctionMulti."+Guid.NewGuid().ToString("N"),isCollectible:true);
        try
        {
            using var binary=File.OpenRead(Path.Combine(output,"backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var service=context.LoadFromStream(binary).GetType("Example.FunctionForm.Generated.Services.CustomerService",true)!;
            RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var binding=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField("ReadPlan103",binding)!.GetValue(null));
            Assert.True(plan.RequiresAccount);
        }
        finally {context.Unload();}
    }

    /// <summary>独立表单父键验证已发布全局父页。候选与确认共用同一页和同一读快照。</summary>
    [Theory]
    [InlineData("global")]
    [InlineData("globalRowProject")]
    [InlineData("project")]
    [InlineData("redundant")]
    [InlineData("globalStored")]
    [InlineData("globalStoredCompound")]
    [InlineData("globalExactCompound")]
    [InlineData("globalRowProjectExactCompound")]
    [InlineData("globalStoredExactCompound")]
    [InlineData("projectExactCompound")]
    [InlineData("projectStoredExactCompound")]
    public async Task Function_multiselect_uses_the_published_global_parent(string scenario)
    {
        var catalog=WithGlobalParent(Catalog(),scenario);
        var exactCompound=scenario.EndsWith("ExactCompound",StringComparison.Ordinal);
        Assert.Equal("802",Metarill.Data.Queries.NonRedundantReads.MultiGlobalParentPageId(catalog,"7","103"));
        var stored=catalog.ConfigTables.Single(table=>table.Id=="7").IsRongyu==1;
        var global=scenario.StartsWith("global",StringComparison.Ordinal);
        if(exactCompound)
        {
            // 同一实体的其他父页可能使用不同账号范围，每个父字段都须明确绑定实际发布页。
            var peer=catalog.ConfigColumns.Single(column=>column.Id=="708");
            var original=peer.Extra["linkConfigPageId"];
            try
            {
                peer.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("801");
                var rejected=Assert.Throws<InvalidOperationException>(()=>
                    Metarill.Data.Queries.NonRedundantReads.MultiGlobalParentPageId(catalog,"7","103"));
                Assert.Contains("同一个实际发布父页",rejected.Message);
            }
            finally{peer.Extra["linkConfigPageId"]=original;}
        }
        new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot());

        var generated=Path.Combine(output,"backend/generated");
        var controller=await File.ReadAllTextAsync(Path.Combine(generated,"Controllers/FunctionOptionPage103Controller.g.cs"));
        Assert.Contains("SelectionSelected103Async(request, Actor(\"list\")",controller);
        var code=await File.ReadAllTextAsync(Path.Combine(generated,"Services/FunctionOptionService.g.cs"));
        Assert.Contains("CompileMultiGlobalParent(\"7\",\"103\")",code);
        Assert.Contains("PageMultiGlobalParent103.BindAccount(actor)",code);
        Assert.Contains("await ValidateParents103Async(parentId,actor,cancellationToken,locking:false)",code);
        var start=code.IndexOf(" SelectionSelected103Async(",StringComparison.Ordinal);
        Assert.True(start>=0);
        var selected=code[start..];
        Assert.Contains("InReadSnapshotAsync",selected[..selected.IndexOf("ArgumentNullException",StringComparison.Ordinal)]);
        if(stored&&scenario!="redundant")
        {
            // 冗余实体的分页、数量和已选使用同一普通实体查询，显式项目及固定账号条件始终生效。
            Assert.Contains("query = query.Where(entity => entity.YzProjectId == long.Parse(actor.ProjectId",code);
            Assert.DoesNotContain("if (!candidateRows) query = query.Where(entity => entity.YzProjectId",code);
            Assert.Contains("PageCondition103.BindAccount(actor).ApplyConstants",code);
            Assert.Contains("var query = Query103(new PageRequest { ParentId = request.ParentId",selected);
            if(scenario.EndsWith("Compound",StringComparison.Ordinal))Assert.Contains("query = query.Where(entity => entity.OtherScopeId",code);
        }
        else if(global)
        {
            Assert.Contains("PageAsync(CandidateReadPlan103.BindAccount(actor)",code);
            Assert.Contains("KeyRowsAsync(CandidateReadPlan103.BindAccount(actor)",selected);
        }
        else
        {
            Assert.Contains("ResolveExactDataManage(\"103\", authorizationOperation, \"real_name\")",code);
        }

        if(exactCompound)
        {
            Assert.Contains("""ResolveExactDataManage("103", authorizationOperation, "real_name")""",code);
            if(global&&!stored)
                Assert.Contains("ReadFilters103(new PageRequest{ParentId=request.ParentId},actor,globalCandidate:true)",selected);
            Assert.Contains("Count103Async",code);
        }
        await VerifyVueAsync(output,"GeneratedFunctionScopedMultiProbe.mjs");
        await BuildFullAsync(output);
        var context=new AssemblyLoadContext("GlobalParentFunctionMulti."+Guid.NewGuid().ToString("N"),isCollectible:true);
        try
        {
            using var binary=File.OpenRead(Path.Combine(output,"backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var service=context.LoadFromStream(binary).GetType("Example.FunctionForm.Generated.Services.FunctionOptionService",true)!;
            RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var binding=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                service.GetField("PageMultiGlobalParent103",binding)!.GetValue(null));
            Assert.True(plan.RequiresAccount);
            if(exactCompound&&global&&!stored)
            {
                // 实际包内 SQL 保留两列物理父比较、字典门店及显式项目条件。
                var candidate=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    service.GetField("CandidateReadPlan103",binding)!.GetValue(null));
                const System.Reflection.BindingFlags instance=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var mysql=candidate.GetType().GetProperty("MySql",instance)!.GetValue(candidate)!;
                var scope=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",instance)!.GetValue(mysql));
                Assert.Contains("b.`scope_id`",scope);
                Assert.Contains("b.`other_scope_id`",scope);
                Assert.Contains("b.`store_id`",scope);
                Assert.Equal(scenario=="globalRowProjectExactCompound",scope.Contains("b.`yz_project_id`=@project_scope_number",StringComparison.Ordinal));
                Assert.Throws<UnauthorizedAccessException>(()=>candidate.BindAccount(
                    new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,"100","70")));
            }
        }
        finally {context.Unload();}
    }

    /// <summary>复选独立父级使用实际指定父页，同步读取固定条件和当前账号范围。</summary>
    [Theory]
    [InlineData("global")]
    [InlineData("globalRowProject")]
    [InlineData("project")]
    [InlineData("redundant")]
    [InlineData("ordinary")]
    [InlineData("globalStored")]
    [InlineData("globalStoredCompound")]
    [InlineData("globalExactCompound")]
    [InlineData("globalRowProjectExactCompound")]
    [InlineData("globalStoredExactCompound")]
    [InlineData("projectExactCompound")]
    [InlineData("projectExactCompoundOrdinary")]
    [InlineData("projectStoredExactCompound")]
    [InlineData("projectStoredExactCompoundOrdinary")]
    [InlineData("projectExactCompoundOverride")]
    [InlineData("projectStoredExactCompoundOverride")]
    public async Task Function_checkbox_uses_the_published_global_parent(string scenario)
    {
        var ordinary=scenario.EndsWith("Ordinary",StringComparison.Ordinal);
        var overridden=scenario.EndsWith("Override",StringComparison.Ordinal);
        var variant=ordinary||overridden?scenario[..^8]:scenario;
        var catalog=WithGlobalParent(Catalog(),variant=="ordinary"?"redundant":variant);
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="103");
        if(scenario is "ordinary" or "globalExactCompound"||ordinary)targetPage.Extra.Remove("type");
        var compound=scenario.Contains("Compound",StringComparison.Ordinal);
        var exactGlobal=scenario.EndsWith("ExactCompound",StringComparison.Ordinal);
        var field=catalog.ConfigColumns.Single(column=>column.Id=="39");
        field.ControlKind="MultiCheckBoxDatabase";
        if(overridden)
        {
            // 只由实际功能表页发布候选，完整包重启后仍应识别同一个复选父范围。
            catalog.ConfigPageColumns.Single(setting=>setting.ConfigPageId=="102"&&setting.ConfigColumnId=="39")
                .Extra["controlDetail"]=JsonSerializer.SerializeToElement(field.ControlDetail);
            field.ControlDetail="{}";
        }
        Assert.Equal("802",Metarill.Data.Queries.NonRedundantReads.MultiGlobalParentPageId(catalog,"7","103"));
        if(compound)
        {
            // 同一父表的另一发布页不代表相同账号范围。
            var other=catalog.ConfigColumns.Single(column=>column.Id=="708");
            var original=other.Extra["linkConfigPageId"];
            try
            {
                other.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("801");
                var error=Assert.Throws<InvalidOperationException>(()=>
                    Metarill.Data.Queries.NonRedundantReads.MultiGlobalParentPageId(catalog,"7","103"));
                Assert.Contains("同一个实际发布父页",error.Message);
            }
            finally{other.Extra["linkConfigPageId"]=original;}
        }
        new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot());

        var generated=Path.Combine(output,"backend/generated");
        var controller=await File.ReadAllTextAsync(Path.Combine(generated,"Controllers/SummaryFormPage102Controller.g.cs"));
        Assert.Contains("CheckboxOptions102_39Async(request,actor,cancellationToken)",controller);
        var code=await File.ReadAllTextAsync(Path.Combine(generated,"Services/SummaryFormService.g.cs"));
        Assert.Contains("CheckboxGlobalParent102_39=global::Example.FunctionForm.Generated.GeneratedNonRedundantReadCatalog.CompileMultiGlobalParent(\"7\",\"103\")",code);
        Assert.Contains("CheckboxGlobalParent102_39.BindAccount(actor)",code);
        Assert.Contains("row.ScopeId==long.Parse(parentId!",code);
        if(compound)Assert.Contains("row.OtherScopeId==long.Parse(parentId!",code);
        var global=scenario.StartsWith("global",StringComparison.Ordinal);
        if(global)
        {
            Assert.Contains("PageAsync(DerivedCheckboxPlan102_39.BindAccount(actor)",code);
            if(scenario is "globalRowProject" or "globalRowProjectExactCompound")
                Assert.Contains("""new("yz_project_id",FixedReadComparison.Equal,long.Parse(actor.ProjectId""",code);
            if(exactGlobal)
                Assert.Contains("""ResolveExactDataManage("103", "list", "real_name")""",code);
        }
        else
        {
            Assert.Contains("CheckboxTargetCondition102_39.BindAccount(actor)",code);
            Assert.Contains("ResolveExactDataManage(\"103\", \"list\", \"real_name\")",code);
            Assert.Contains("ExactDataManageSql.Apply(query, session, \"name\"",code);
        }
        var reader=code[code.IndexOf(" CheckboxOptions102_39Async(",StringComparison.Ordinal)..];
        var snapshot=reader.IndexOf("InReadSnapshotAsync",StringComparison.Ordinal);
        var read=reader.IndexOf(global?"DerivedCheckboxRows102_39Async(request.ParentId":"CheckboxScope102_39Async(request.ParentId",StringComparison.Ordinal);
        Assert.True(snapshot>=0&&read>snapshot);

        await VerifyVueAsync(output,"GeneratedFunctionGlobalCheckboxProbe.mjs");
        await BuildFullAsync(output);
        var context=new AssemblyLoadContext("GlobalParentFunctionCheckbox."+Guid.NewGuid().ToString("N"),isCollectible:true);
        try
        {
            using var binary=File.OpenRead(Path.Combine(output,"backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var service=context.LoadFromStream(binary).GetType("Example.FunctionForm.Generated.Services.SummaryFormService",true)!;
            RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var binding=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                service.GetField("CheckboxGlobalParent102_39",binding)!.GetValue(null));
            // 另一个父页没有账号条件。冻结计划必须读取显式指定的父页。
            Assert.True(plan.RequiresAccount);
            if(global)
            {
                var options=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    service.GetField("DerivedCheckboxPlan102_39",binding)!.GetValue(null));
                Assert.True(options.RequiresAccount);
                if(exactGlobal)
                {
                    // 完整包的实际候选 SQL 必须同时比较两个父字段，并保留门店及显式项目范围。
                    const System.Reflection.BindingFlags instance=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                    var mysql=options.GetType().GetProperty("MySql",instance)!.GetValue(options)!;
                    var scope=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",instance)!.GetValue(mysql));
                    Assert.Contains("b.`scope_id`",scope);
                    Assert.Contains("b.`other_scope_id`",scope);
                    Assert.Contains("b.`store_id`",scope);
                    Assert.Equal(scenario!="globalExactCompound",scope.Contains("b.`yz_project_id`=@project_scope_number",StringComparison.Ordinal));
                    Assert.Throws<UnauthorizedAccessException>(()=>options.BindAccount(
                        new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,"100","70")));
                }
            }
        }
        finally {context.Unload();}
    }

    /// <summary>使用两个全局父页面，显式绑定第二页的物理键和账号范围。</summary>
    private static MetadataCatalog WithGlobalParent(MetadataCatalog catalog,string scenario)
    {
        var global=scenario.StartsWith("global",StringComparison.Ordinal);
        var parent=new TableMetadata {Id="8",TableName="function_scope",Name="全局范围",YzProjectId="100",IsRongyu=1,
            Extra=new(){["scopeKind"]=JsonSerializer.SerializeToElement("global")}};
        var target=new TableMetadata {Id="7",TableName="function_option",Name="范围候选",YzProjectId="100",
            IsRongyu=scenario=="redundant"||scenario.Contains("Stored",StringComparison.Ordinal)?1:0};
        if(global)target.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigTables.AddRange([parent,target]);
        foreach(var table in new[]{parent,target})
            catalog.ConfigColumns.AddRange([
                new(){Id=table.Id+"01",ConfigTableId=table.Id,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id=table.Id+"02",ConfigTableId=table.Id,ColumnName="name"},
                new(){Id=table.Id+"03",ConfigTableId=table.Id,ColumnName="status",LogicalType="int32"},
                new(){Id=table.Id+"04",ConfigTableId=table.Id,ColumnName="delete_no",LogicalType="datetime"},
                new(){Id=table.Id+"05",ConfigTableId=table.Id,ColumnName="store_id",LogicalType="int64"}
            ]);
        if(scenario is not ("global" or "globalExactCompound"))
            catalog.ConfigColumns.Add(new(){Id="706",ConfigTableId="7",ColumnName="yz_project_id",LogicalType="int64"});
        var published=new PageMetadata {Id="103",ConfigTableId="7",YzProjectId="100",YzAdminTypeId="70",Name="范围候选",
            WhereSql=(global&&target.IsRongyu==0&&scenario!="globalRowProjectExactCompound"?"":"yz_project_id=@current_yz_project_id AND ")+"scope_id=@parent_id AND status=1 AND store_id=@current_store_id",
            Extra=new(){["type"]=JsonSerializer.SerializeToElement(2)}};
        if(scenario.EndsWith("Compound",StringComparison.Ordinal))
        {
            catalog.ConfigColumns.Add(new(){Id="708",ConfigTableId="7",ColumnName="other_scope_id",LogicalType="int64",
                LinkConfigTableId="8",Extra=new(){["linkConfigPageId"]=JsonSerializer.SerializeToElement("802")}});
            published.WhereSql+=" AND other_scope_id=@parentId";
        }
        if(!global||scenario.EndsWith("ExactCompound",StringComparison.Ordinal))
        {
            published.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("name");
            catalog.YzAdminTypes.Single(item=>item.Id=="70").Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
        }
        catalog.ConfigPages.AddRange([
            new(){Id="801",ConfigTableId="8",YzProjectId="100",YzAdminTypeId="70",WhereSql="status=0"},
            new(){Id="802",ConfigTableId="8",YzProjectId="100",YzAdminTypeId="70",WhereSql="status=1 AND store_id=@current_store_id"},
            published
        ]);
        catalog.ConfigColumns.AddRange([
            new(){Id="707",ConfigTableId="7",ColumnName="scope_id",LogicalType="int64",LinkConfigTableId="8",
                Extra=new(){["linkConfigPageId"]=JsonSerializer.SerializeToElement("802")}},
            new(){Id="39",ConfigTableId="2",ColumnName="review_ids",LogicalType="string",IsVirtualColumn=1,
                ControlKind="MultiSelectPage",LinkConfigTableId="7",ControlDetail="""{"pageId":"103","nameField":"name"}"""},
            new(){Id="94",ConfigTableId="2",ColumnName="review_country_id",Name="全局父级",LogicalType="int64",
                IsVirtualColumn=1,LinkConfigTableId="8"}
        ]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="801802",ConfigPageId="801",ConfigColumnId="802",IsShow=1},
            new(){Id="802802",ConfigPageId="802",ConfigColumnId="802",IsShow=1},
            new(){Id="103702",ConfigPageId="103",ConfigColumnId="702",IsShow=1},
            new(){Id="10239",ConfigPageId="102",ConfigColumnId="39",IsEdit=1},
            new(){Id="10294",ConfigPageId="102",ConfigColumnId="94",IsEdit=1}
        ]);
        return catalog;
    }

    /// <summary>真实单选目标页承接父范围、派生名称和精确列表权限。</summary>
    [Theory]
    [InlineData("physical")]
    [InlineData("derived")]
    [InlineData("logical")]
    [InlineData("logicalText")]
    [InlineData("logicalTextOrdinary")]
    [InlineData("logicalInt32")]
    [InlineData("logicalInt32Ordinary")]
    [InlineData("logicalInt32Global")]
    [InlineData("logicalInt32GlobalOrdinary")]
    [InlineData("global")]
    [InlineData("projectExactCompound")]
    [InlineData("projectStoredExactCompound")]
    [InlineData("globalExactCompound")]
    [InlineData("globalRowProjectExactCompound")]
    [InlineData("globalStoredExactCompound")]
    [InlineData("globalStoredTextExactCompound")]
    [InlineData("globalStoredNoProjectExactCompound")]
    [InlineData("globalExactCompoundOrdinary")]
    [InlineData("globalRowProjectExactCompoundOrdinary")]
    [InlineData("globalStoredExactCompoundOrdinary")]
    [InlineData("globalStoredTextExactCompoundOrdinary")]
    [InlineData("globalStoredNoProjectExactCompoundOrdinary")]
    [InlineData("local_projectExactCompound")]
    [InlineData("local_projectStoredExactCompound")]
    [InlineData("local_projectExactCompoundOrdinary")]
    [InlineData("local_projectStoredExactCompoundOrdinary")]
    public async Task Function_single_selection_uses_the_actual_target_page(string scenario)
    {
        var localParent=scenario.StartsWith("local_",StringComparison.Ordinal);
        if(localParent)scenario=scenario[6..];
        var ordinary=scenario.EndsWith("Ordinary",StringComparison.Ordinal);
        if(ordinary)scenario=scenario[..^8];
        var textParent = scenario == "logicalText";
        var globalParent = scenario == "logicalInt32Global";
        var int32Parent = scenario is "logicalInt32" or "logicalInt32Global";
        if (textParent || int32Parent) scenario = "logical";
        var catalog=WithSingleSelection(Catalog(),scenario);
        if (textParent || int32Parent) ConfigureBusinessSelectionParent(catalog, textParent, int32Parent);
        if (globalParent) PublishGlobalBusinessSelectionParent(catalog);
        if(localParent)
        {
            // 让两个物理字段共享项目内主键，并开启实际用到同一数据范围的统计和导出。
            catalog.ConfigTables.Single(table=>table.Id=="8").Extra.Remove("scopeKind");
            catalog.ConfigColumns.Add(new(){Id="806",ConfigTableId="8",ColumnName="yz_project_id",LogicalType="int64"});
            catalog.ConfigColumns.Single(column=>column.Id=="708").LogicalType="string";
            var targetPage=catalog.ConfigPages.Single(page=>page.Id=="103");
            targetPage.IsExport=1;
            targetPage.Extra["isSum"]=JsonSerializer.SerializeToElement(1);
            catalog.ConfigPageColumns.Add(new(){Id="103703",ConfigPageId="103",ConfigColumnId="703",
                Extra=new(){["sumKind"]=JsonSerializer.SerializeToElement(1)}});
        }
        if(ordinary)catalog.ConfigPages.Single(page=>page.Id=="103").Extra.Remove("exactDataManageMatchField");
        if(scenario=="globalStoredTextExactCompound")
            catalog.ConfigColumns.Single(column=>column.Id=="708").LogicalType="string";
        if(scenario=="globalStoredNoProjectExactCompound")
        {
            catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="7"&&column.ColumnName=="yz_project_id");
            var page=catalog.ConfigPages.Single(item=>item.Id=="103");
            page.WhereSql=page.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
        }
        if(scenario.StartsWith("globalStored",StringComparison.Ordinal))
        {
            // 同一父表的另一个发布页不能替换实际父页。
            var secondParent=catalog.ConfigColumns.Single(column=>column.Id=="708");
            secondParent.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("801");
            var error=Assert.Throws<InvalidOperationException>(()=>
                Metarill.Data.Queries.NonRedundantReads.MultiGlobalParentPageId(catalog,"7","103"));
            Assert.Contains("同一个实际发布父页",error.Message);
            secondParent.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("802");
        }
        new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot());

        var generated=Path.Combine(output,"backend/generated");
        var compound=scenario.EndsWith("ExactCompound",StringComparison.Ordinal);
        var table=scenario=="global"||compound?"FunctionOption":"Customer";
        var controller=await File.ReadAllTextAsync(Path.Combine(generated,$"Controllers/{table}Page103Controller.g.cs"));
        Assert.Contains("Actor(\"list\")",controller);
        var service=await File.ReadAllTextAsync(Path.Combine(generated,$"Services/{table}Service.g.cs"));
        if(!ordinary&&scenario!="global")
        {
            Assert.Contains("ResolveExactDataManage(\"103\", authorizationOperation, \"real_name\")",service);
            if(scenario=="logical")Assert.Contains("FixedReadFilter.ForCrossExact(\"assigned_area_name\"",service);
        }
        else if(scenario=="global")Assert.Contains("CandidateReadPlan103.BindAccount(actor)",service);
        if(compound&&!localParent)
        {
            Assert.Contains("CompileMultiGlobalParent",service);
            Assert.Contains("PageMultiGlobalParent103.BindAccount(actor)",service);
        }

        if(localParent)
        {
            Assert.Contains("service.InPageReadSnapshot103Async(actor",controller);
            Assert.DoesNotContain("DatabaseSession readSession",controller);
            Assert.True(System.Text.RegularExpressions.Regex.Matches(service,"ValidateParents103Async\\(request.ParentId,").Count>=3);
            Assert.Contains("await ValidateParents103Async(parentId,",service);
            Assert.Contains("entity.YzProjectId ==",service);
            Assert.Contains("Where(entity => entity.DeleteNo == null)",service);
            Assert.Contains("parentId!=selectionParentKey.ToString(CultureInfo.InvariantCulture)",service);
            Assert.Contains(scenario.Contains("Stored",StringComparison.Ordinal)
                ?"""ApplyTextParent(query,session,"other_scope_id",parentId!)"""
                :"""FixedReadFilter.ForTextParent("other_scope_id",request.ParentId!)""",service);
        }
        var sourceService=await File.ReadAllTextAsync(Path.Combine(generated,"Services/SummaryFormService.g.cs"));
        Assert.DoesNotContain("findNameIdReview39",sourceService);
        Assert.False(File.Exists(Path.Combine(generated,"Entities/SummaryForm.g.cs")));
        if (textParent)
        {
            Assert.Contains("private static string LogicalParentId103", service);
            Assert.Contains("""FixedReadFilter.ForTextTree("country_id",[request.ParentId!])""", service);
        }
        if (int32Parent)
            Assert.Contains("!int.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture", service);
        await VerifyVueAsync(output,"GeneratedFunctionSingleProbe.mjs",int32Parent ? "int32-parent" : textParent ? "text-parent" : null);
        await BuildFullAsync(output);
        var context=new AssemblyLoadContext("FunctionSingleSelection."+Guid.NewGuid().ToString("N"),isCollectible:true);
        try
        {
            using var binary=File.OpenRead(Path.Combine(output,"backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var runtime=context.LoadFromStream(binary).GetType($"Example.FunctionForm.Generated.Services.{table}Service",true)!;
            RuntimeHelpers.RunClassConstructor(runtime.TypeHandle);
        }
        finally {context.Unload();}
    }

    /// <summary>原功能表单选与多选直接使用冗余字典页实际发布的 INT 祖先键。</summary>
    [Theory]
    [InlineData("single", true)]
    [InlineData("single", false)]
    [InlineData("multi", true)]
    [InlineData("multi", false)]
    [InlineData("single", true, true)]
    [InlineData("single", false, true)]
    [InlineData("multi", true, true)]
    [InlineData("multi", false, true)]
    [InlineData("single", true, true, "function_country")]
    [InlineData("multi", false, false, "function_country")]
    [InlineData("single", true, true, "function_country_renamed")]
    [InlineData("single", true, true, "function_country", true)]
    [InlineData("multi", false, true, "function_country", true)]
    [InlineData("single", true, true, "function_country", true, "country_name")]
    [InlineData("multi", false, true, "function_country", true, "country_name")]
    public async Task Function_popup_uses_published_stored_int32_parent(string mode, bool exact, bool globalAncestor = false,
        string? originalAssociation = null, bool globalDictionary = false, string? storedDisplay = null)
    {
        var catalog = WithSingleSelection(Catalog(), "logical");
        ConfigureBusinessSelectionParent(catalog, textParent: false, int32Parent: true);
        if (originalAssociation is { } originalParentTable)
            SetOriginalParentAssociation(catalog, originalParentTable);
        catalog.ConfigTables.Single(table => table.Id == "1").IsRongyu = 1;
        if (globalAncestor)
        {
            PublishGlobalBusinessSelectionParent(catalog);
            ConfigureStoredInt32DealerOwnership(catalog, globalAncestor);
        }
        if (globalDictionary) PublishGlobalStoredBusinessDictionary(catalog);
        // 本用例只验证原弹层，功能表上的另一个数据库复选字段独立覆盖。
        catalog.ConfigColumns.RemoveAll(field => field.Id == "38");
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "38");
        var targetPage = catalog.ConfigPages.Single(page => page.Id == "103");
        if (!exact)
            targetPage.Extra.Remove("exactDataManageMatchField");
        var multi = mode == "multi";
        if (multi)
        {
            var field = catalog.ConfigColumns.Single(column => column.Id == "39");
            field.ColumnName = "review_ids";
            field.ControlKind = "MultiSelectPage";
            field.LogicalType = "string";
            field.ControlDetail = """{"pageId":"103","nameField":"name"}""";
            catalog.ConfigColumns.RemoveAll(column => column.Id == "397");
            targetPage.Extra["type"] = JsonSerializer.SerializeToElement(2);
        }

        if (globalDictionary) AssertGlobalStoredBusinessDictionaryScope(catalog);
        if (storedDisplay is not null) UseStoredDisplayName(catalog, storedDisplay, multi);
        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        var code = await File.ReadAllTextAsync(Path.Combine(output, "backend/generated/Services/CustomerService.g.cs"));
        Assert.Contains("!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture", code);
        Assert.Equal(exact, code.Contains("""ResolveExactDataManage("103", authorizationOperation, "real_name")""", StringComparison.Ordinal));
        if (multi)
        {
            var validation = code.IndexOf("private async Task ValidateSelectionParents103Async(", StringComparison.Ordinal);
            var selected = code.IndexOf(" SelectionSelected103Async(", StringComparison.Ordinal);
            Assert.True(validation >= 0 && selected > validation);
            Assert.Contains("await CrossReader103_120(actor,false,false).PathAsync(0,SharedR1ParentKey103(parentId)", code[validation..selected]);
            Assert.Contains("await ValidateSelectionParents103Async(request.ParentId", code[selected..]);
        }
        await VerifyVueAsync(output, multi ? "GeneratedFunctionScopedMultiProbe.mjs" : "GeneratedFunctionSingleProbe.mjs", "int32-parent");
        await BuildFullAsync(output);

        // 发布目录须能在新宿主重新装载，避免功能表误用名称维护计划。
        var context = new AssemblyLoadContext("FunctionStoredPopup." + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var binary = File.OpenRead(Path.Combine(output, "backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var assembly = context.LoadFromStream(binary);
            var service = assembly.GetType("Example.FunctionForm.Generated.Services.CustomerService", true)!;
            RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            if (globalAncestor)
            {
                const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                var paths = Assert.IsType<RedundantSharedParentPlan[]>(service.GetField("AccountParentScope103", hidden)!.GetValue(null));
                var ancestor = Assert.Single(Assert.Single(paths).Levels);
                Assert.Equal("business_key", ancestor.KeyColumn);
                Assert.Equal("301", ancestor.PageId);
                Assert.Equal(originalAssociation ?? "function_country", ancestor.TableName);
                Assert.Null(ancestor.ProjectType);
                Assert.Contains("dealer_id=@current_dealer_id", ancestor.ConditionDefinition);
                Assert.Throws<UnauthorizedAccessException>(() =>
                    ancestor.Condition!.BindAccount(new RuntimeActor(7, "测试账号", false, "100", "70")));
            }
        }
        finally { context.Unload(); }
    }

    /// <summary>下拉和弹窗按原字段明细读取已经开放的物理层名。</summary>
    private static void UseStoredDisplayName(MetadataCatalog catalog, string display, bool multi)
    {
        var control = catalog.ConfigColumns.Single(column => column.Id == "39");
        var detail = System.Text.Json.Nodes.JsonNode.Parse(control.ControlDetail)!;
        detail["nameField"] = display;
        control.ControlDetail = detail.ToJsonString();
        if (!multi)
            catalog.ConfigColumns.Single(column => column.Id == "397").ColumnName = "review_" + display;
    }

    /// <summary>模拟原字段页及级联定义快照，改名时保留原表单字段和级联角色。</summary>
    private static void SetOriginalParentAssociation(MetadataCatalog catalog, string tableName = "function_country")
    {
        var field = catalog.ConfigColumns.Single(column => column.Id == "94");
        field.LinkConfigTableId = "";
        field.ColumnType = "int";
        field.Extra["joinTable"] = JsonSerializer.SerializeToElement(tableName);
        const string previousName = "function_country";
        if (tableName == previousName) return;

        catalog.ConfigTables.Single(table => table.Id == "4").TableName = tableName;
        foreach (var cascade in catalog.ConfigColumns.Where(column => column.ControlKind == "CascadeTree"))
        {
            // 改名事务只替换表名，业务键和落盘前缀继续沿用原定义。
            cascade.ControlDetail = cascade.ControlDetail.Replace(JsonSerializer.Serialize(previousName),
                JsonSerializer.Serialize(tableName), StringComparison.Ordinal);
        }
    }

    /// <summary>原关联表名未填才按字段名推导，明确的错误绑定与同角色歧义均须拒绝。</summary>
    [Theory]
    [InlineData("convention", true)]
    [InlineData("other-table", false)]
    [InlineData("other-id", false)]
    [InlineData("ambiguous", false)]
    public void Function_popup_resolves_only_one_form_field_for_the_published_parent(string binding, bool valid)
    {
        var catalog = WithSingleSelection(Catalog(), "logical");
        ConfigureBusinessSelectionParent(catalog, textParent: false, int32Parent: true);
        catalog.ConfigColumns.RemoveAll(field => field.Id == "38");
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "38");
        SetOriginalParentAssociation(catalog);
        var field = catalog.ConfigColumns.Single(column => column.Id == "94");
        if (binding is "convention" or "other-table") field.ColumnName = "function_country_id";
        if (binding == "convention") field.Extra.Remove("joinTable");
        if (binding == "other-table") field.Extra["joinTable"] = JsonSerializer.SerializeToElement("customer");
        if (binding == "other-id") field.LinkConfigTableId = "1";
        if (binding == "ambiguous")
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = "95", ConfigTableId = "2", ColumnName = "function_country_id", LogicalType = "int32", IsVirtualColumn = 1
            });
            catalog.ConfigPageColumns.Add(new() { Id = "10295", ConfigPageId = "102", ConfigColumnId = "95", IsEdit = 1 });
        }

        void Generate() => new CSharpGenerator().Generate(catalog, output, "Example.FunctionForm");
        if (valid)
        {
            Generate();
            Assert.True(Directory.Exists(output));
        }
        else
        {
            var error = Assert.Throws<InvalidOperationException>(Generate);
            Assert.Contains("功能表选择控件须开启唯一可读的目标父字段", error.Message);
            Assert.False(Directory.Exists(output));
        }
    }

    /// <summary>原选择控件共用已发布的同一个唯一业务键，保留各自的目标页权限。</summary>
    private static void ConfigureBusinessSelectionParent(MetadataCatalog catalog, bool textParent, bool int32Parent = false)
    {
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "country_id", LogicalType = textParent ? "string" : "int64",
            ColumnLength = textParent ? "50" : "", LinkConfigTableId = "4"
        });
        var targetPath = catalog.ConfigColumns.Single(column => column.Id == "120");
        CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog, targetPath, primaryLevel: 1);
        foreach (var id in new[] { "28", "29" })
        {
            var relation = catalog.ConfigColumns.Single(column => column.Id == id);
            var definition = System.Text.Json.Nodes.JsonNode.Parse(relation.ControlDetail)!;
            definition["levels"]![0]!["idField"] = "business_key";
            relation.ControlDetail = definition.ToJsonString();
        }
        if (textParent)
            foreach (var id in new[] { "business_4", "506", "94" })
            {
                var column = catalog.ConfigColumns.Single(field => field.Id == id);
                column.LogicalType = "string";
                column.ColumnLength = "50";
            }
        if (int32Parent)
            foreach (var column in catalog.ConfigColumns.Where(column => column.Id is "16" or "94" or "506" or "business_4"))
                column.LogicalType = "int32";
    }

    /// <summary>冗余名称回填要求业务行和所有发布入口使用同一个物理经销商归属。</summary>
    private static void ConfigureStoredInt32DealerOwnership(MetadataCatalog catalog, bool globalAncestor)
    {
        const string dealerScope = "dealer_id=@current_dealer_id";
        catalog.ConfigColumns.Add(new(){Id="119",ConfigTableId="1",ColumnName="dealer_id",LogicalType=globalAncestor?"string":"int64"});
        foreach (var customerPage in catalog.ConfigPages.Where(page => page.ConfigTableId == "1"))
            customerPage.WhereSql = string.IsNullOrWhiteSpace(customerPage.WhereSql) ? dealerScope : customerPage.WhereSql + " AND " + dealerScope;
    }

    /// <summary>实际候选字典显式声明全局，发布页仍按真实项目及当前经销商筛选记录。</summary>
    private static void PublishGlobalStoredBusinessDictionary(MetadataCatalog catalog)
    {
        catalog.ConfigTables.Single(table => table.Id == "1").Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        // 原默认下拉没有独立业务字典页，本夹具只验证明确发布的父范围。
        catalog.ConfigColumns.RemoveAll(column => column.Id == "24");
        catalog.ConfigPageColumns.RemoveAll(column => column.ConfigColumnId == "24");
    }

    /// <summary>读取计划绑定真实项目和经销商，并要求候选按父参数提供实际范围。</summary>
    private static void AssertGlobalStoredBusinessDictionaryScope(MetadataCatalog catalog)
    {
        var page = catalog.ConfigPages.Single(candidate => candidate.Id == "103");
        NonRedundantReadPlan Compile() => page.Extra.ContainsKey("exactDataManageMatchField")
            ? NonRedundantReads.CompileGlobalExactSingleCandidate(catalog, "1", "103", ["id", "name"], [], null)
            : NonRedundantReads.CompileGlobalCandidate(catalog, "1", "103", ["id", "name"], [], null);
        var read = Compile();
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var mysql = read.GetType().GetProperty("MySql", hidden)!.GetValue(read)!;
        var scope = Assert.IsType<string>(mysql.GetType().GetProperty("Scope", hidden)!.GetValue(mysql));
        Assert.Contains("b.`yz_project_id`=@project_scope_number", scope);
        Assert.Contains("b.`dealer_id`", scope);
        Assert.Contains("b.`delete_no` IS NULL", scope);
        Assert.Equal("country_id", mysql.GetType().GetProperty("RequiredMultiParent", hidden)!.GetValue(mysql));
        var paths = Assert.IsAssignableFrom<IReadOnlyList<RedundantSharedParentPlan>>(
            mysql.GetType().GetProperty("CandidateParents", hidden)!.GetValue(mysql));
        var ancestor = Assert.Single(Assert.Single(paths).Levels);
        Assert.Equal("business_key", ancestor.KeyColumn);
        Assert.Contains("dealer_id=@current_dealer_id", ancestor.ConditionDefinition);
        Assert.DoesNotContain("global_parent.`id`", scope);
        var actor = new RuntimeActor(7, "验收账号", false, "100", "70") { DealerId = 3, StoreId = 8 };
        Assert.Throws<UnauthorizedAccessException>(() => read.BindAccount(actor with { DealerId = null }));
        Assert.NotNull(read.BindAccount(actor));

        var published = page.WhereSql;
        try
        {
            page.WhereSql = published.Replace("yz_project_id=@current_yz_project_id AND ", "", StringComparison.Ordinal);
            Assert.NotEqual(published, page.WhereSql);
            var error = Assert.Throws<NotSupportedException>(() =>
                Compile());
            Assert.Contains("真实项目范围", error.Message);
        }
        finally { page.WhereSql = published; }
    }

    /// <summary>用原级联第一层发布全局字典，业务键使用实际单列唯一约束。</summary>
    private static void PublishGlobalBusinessSelectionParent(MetadataCatalog catalog)
    {
        catalog.ConfigTables.Single(table=>table.Id=="4").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigPages.Single(page=>page.Id=="301").WhereSql="status=1 AND dealer_id=@current_dealer_id";
        catalog.ConfigColumns.RemoveAll(column=>column.Id=="403");
        catalog.ConfigColumns.Single(column=>column.Id=="506").LinkConfigTableId="";
        catalog.ConfigColumns.Add(new(){Id="409",ConfigTableId="4",ColumnName="status",LogicalType="int32"});
        catalog.ConfigColumns.Add(new(){Id="407",ConfigTableId="4",ColumnName="dealer_id",LogicalType="string"});
        catalog.ConfigIndexColumns.RemoveAll(column=>column.GetProperty("configIndexId").GetString()=="business_index_4"&&
            column.GetProperty("configColumnId").GetString()=="403");
    }

    /// <summary>控件独有的条件不能在直达目标页时丢失，无法覆盖时拒绝打包。</summary>
    [Fact]
    public void Function_single_selection_rejects_an_unbound_control_condition()
    {
        var catalog=WithSingleSelection(Catalog(),"physical");
        catalog.ConfigColumns.Single(field=>field.Id=="39").ControlDetail=
            """{"pageId":"103","nameField":"name","whereSql":"name='额外限定'"}""";
        var error=Assert.Throws<InvalidOperationException>(()=>new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot()));
        Assert.Contains("附加范围未被目标固定查询约束",error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>功能表从旧快照打包时，与管理端一样核对声明表和备用页归属。</summary>
    [Theory]
    [InlineData("table-id")]
    [InlineData("overlay-table")]
    [InlineData("different-default-page")]
    public void Function_single_selection_rejects_conflicting_published_target(string mismatch)
    {
        var catalog=WithSingleSelection(Catalog(),"physical");
        var column=catalog.ConfigColumns.Single(field=>field.Id=="39");
        var settings=catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId==column.Id);
        var other=catalog.ConfigPages.First(page=>page.ConfigTableId is not ("1" or "2"));
        switch(mismatch)
        {
            case "table-id":
                column.ControlDetail=$$"""{"pageId":"103","nameField":"name","tableId":"{{other.ConfigTableId}}"}""";
                break;
            case "overlay-table":
                settings.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"table":"summary_form"}""");
                break;
            case "different-default-page":
                column.ControlDetail=$$"""{"pageId":"{{other.Id}}","nameField":"name"}""";
                settings.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"pageId":"103"}""");
                break;
        }

        var error=Assert.Throws<InvalidOperationException>(()=>new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot()));
        Assert.Contains("选择页目标与声明关联表不一致",error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>同一业务表的有效备用单选页仍可发布，原弹层使用实际覆盖页。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("current_store_id")]
    [InlineData("CURRENT_STORE_ID")]
    [InlineData(null,true)]
    public void Function_single_selection_keeps_valid_same_table_override(string? storeVariable, bool typedCondition=false)
    {
        var catalog=WithSingleSelection(Catalog(),"physical");
        var defaultPage=new PageMetadata {Id="104",ConfigTableId="1",YzProjectId="100",YzAdminTypeId="70",Name="默认单选"};
        defaultPage.Extra["type"]=JsonSerializer.SerializeToElement(1);
        catalog.ConfigPages.Add(defaultPage);
        catalog.ConfigPageColumns.Add(new(){Id="10412",ConfigPageId="104",ConfigColumnId="12",IsEdit=0,IsShow=1});
        var column=catalog.ConfigColumns.Single(field=>field.Id=="39");
        column.ControlDetail="""{"pageId":"104","tableId":"1","table":"customer","nameField":"name"}""";
        var overlay = new Dictionary<string,string> { ["pageId"]="103", ["buttonText"]="选择审核客户" };
        if (storeVariable is not null)
        {
            catalog.ConfigPages.Single(page=>page.Id=="103").WhereSql += " AND store_id=@current_store_id";
            overlay["whereSql"]="store_id=@"+storeVariable;
        }
        if(typedCondition)
        {
            catalog.ConfigColumns.Add(new(){Id="198",ConfigTableId="1",ColumnName="release_enabled",LogicalType="bool"});
            catalog.ConfigPages.Single(page=>page.Id=="103").WhereSql+=" AND release_enabled=1";
            overlay["whereSql"]="release_enabled=true";
        }
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId==column.Id).Extra["controlDetail"]=
            JsonSerializer.SerializeToElement(JsonSerializer.Serialize(overlay));

        new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot());
        var detail=File.ReadAllText(Path.Combine(output,"frontend/pages/yzp/summary_form-detail-102.vue"));
        Assert.Contains("customer-list-103.vue",detail);
        Assert.DoesNotContain("customer-list-104.vue",detail);
        Assert.Contains("选择审核客户",detail);
        if (storeVariable is not null)
        {
            var service = File.ReadAllText(Path.Combine(output,"backend/generated/Services/CustomerService.g.cs"));
            Assert.Contains("store_id=@current_store_id",service);
            Assert.Contains(".BindAccount(actor)",service);
        }
        if(typedCondition)
        {
            var service=File.ReadAllText(Path.Combine(output,"backend/generated/Services/CustomerService.g.cs"));
            Assert.Contains("release_enabled=1",service);
        }
    }

    /// <summary>覆盖原单选的物理／逻辑独立父、页面覆盖、派生名称及全局候选。</summary>
    private static MetadataCatalog WithSingleSelection(MetadataCatalog catalog,string scenario)
    {
        var useGlobalParent=scenario=="global"||scenario.EndsWith("ExactCompound",StringComparison.Ordinal);
        if(useGlobalParent)
        {
            WithGlobalParent(catalog,scenario);
            catalog.ConfigColumns.RemoveAll(field=>field.Id=="39");
            catalog.ConfigPageColumns.RemoveAll(field=>field.Id=="10239");
        }
        else
        {
            WithScopedCheckbox(WithCascades(catalog),scenario=="physical"?1:0);
            if(scenario=="derived")
            {
                ConfigureDerivedCheckboxScope(catalog,"derived");
                catalog.ConfigPageColumns.Add(new(){Id="10319",ConfigPageId="103",ConfigColumnId="19",IsShow=1});
            }
            else if(scenario=="logical")ConfigureDerivedCheckboxScope(catalog,"logical");
        }

        var target=catalog.ConfigPages.Single(page=>page.Id=="103");
        target.Extra["type"]=JsonSerializer.SerializeToElement(1);
        var name=scenario=="derived"?"country_label":"name";
        var field=new ColumnMetadata {Id="39",ConfigTableId="2",ColumnName="review_id",LogicalType="int64",
            IsVirtualColumn=1,ControlKind="SelectPage",LinkConfigTableId=useGlobalParent?"":"1"};
        var setting=new PageColumnMetadata {Id="10239",ConfigPageId="102",ConfigColumnId="39",IsEdit=1};
        if(scenario=="derived")
        {
            field.ControlDetail=JsonSerializer.Serialize(new{nameField=name});
            setting.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"pageId":"103"}""");
        }
        else
        {
            field.ControlDetail=JsonSerializer.Serialize(new{pageId="103",nameField=name,
                whereSql=useGlobalParent?"status=1":"name <> '停用'"});
        }
        catalog.ConfigColumns.Add(field);
        catalog.ConfigColumns.Add(new(){Id="397",ConfigTableId="2",ColumnName="review_"+name,LogicalType="string",IsVirtualColumn=1});
        catalog.ConfigPageColumns.Add(setting);
        return catalog;
    }

    /// <summary>无来源记录的原下拉使用真实目标页的父范围、名称和精确权限。</summary>
    [Theory]
    [InlineData("physical")]
    [InlineData("derived")]
    [InlineData("logical")]
    [InlineData("global")]
    [InlineData("treeExact")]
    [InlineData("projectExactCompound")]
    [InlineData("projectStoredExactCompound")]
    [InlineData("projectExactCompoundOrdinary")]
    [InlineData("projectStoredExactCompoundOrdinary")]
    [InlineData("projectExactCompoundSplit")]
    [InlineData("projectStoredExactCompoundSplit")]
    [InlineData("projectExactCompoundSplitText")]
    [InlineData("projectStoredExactCompoundSplitText")]
    [InlineData("projectExactCompoundControl")]
    [InlineData("projectStoredExactCompoundControl")]
    [InlineData("projectExactCompoundControlSingle")]
    [InlineData("projectStoredExactCompoundControlSingle")]
    [InlineData("globalExactCompoundControlSingle")]
    [InlineData("globalRowProjectExactCompoundControl")]
    [InlineData("globalStoredExactCompoundControl")]
    [InlineData("globalStoredExactCompoundControlWithoutProject")]
    [InlineData("globalExactCompoundSplit")]
    [InlineData("globalRowProjectExactCompoundSplit")]
    [InlineData("globalStoredExactCompoundSplit")]
    [InlineData("globalStoredExactCompoundSplitText")]
    [InlineData("globalStoredExactCompoundSplitWithoutProject")]
    [InlineData("globalExactCompoundSplitPlain")]
    [InlineData("globalRowProjectExactCompoundSplitPlain")]
    [InlineData("globalStoredExactCompoundSplitPlain")]
    [InlineData("globalStoredExactCompoundSplitTextPlain")]
    [InlineData("globalStoredExactCompoundSplitWithoutProjectPlain")]
    [InlineData("globalStoredExactCompoundPlain")]
    [InlineData("globalStoredExactCompoundSplitTextPlainBusiness")]
    [InlineData("globalStoredExactCompoundSplitPlainParentAccount")]
    [InlineData("local_projectExactCompound")]
    [InlineData("local_projectStoredExactCompound")]
    [InlineData("local_projectExactCompoundSplitText")]
    [InlineData("local_projectStoredExactCompoundSplitText")]
    [InlineData("local_projectExactCompoundControlPlain")]
    [InlineData("local_projectStoredExactCompoundControlPlain")]
    [InlineData("logicalText")]
    [InlineData("logicalTextPlain")]
    [InlineData("logicalIntegerBusiness")]
    [InlineData("logicalIntegerBusinessPlain")]
    [InlineData("logicalGlobalText")]
    [InlineData("logicalGlobalTextPlain")]
    [InlineData("logicalGlobalIntegerBusiness")]
    [InlineData("logicalGlobalIntegerBusiness", true)]
    [InlineData("logicalGlobalIntegerBusinessPlain")]
    [InlineData("logicalIntegerBusiness", true, true)]
    [InlineData("logicalIntegerBusinessPlain", true, true)]
    [InlineData("logicalGlobalIntegerBusiness", true, true)]
    [InlineData("logicalGlobalIntegerBusinessPlain", true, true)]
    public async Task Function_original_list_uses_one_candidate_scope(string scenario, bool int32Parent = false, bool int32FormParent = false)
    {
        var localParent=scenario.StartsWith("local_",StringComparison.Ordinal);
        if(localParent)scenario=scenario[6..];
        var plainBusiness=scenario.EndsWith("PlainBusiness",StringComparison.Ordinal);
        var plainParentAccount=scenario.EndsWith("PlainParentAccount",StringComparison.Ordinal);
        var plain=plainBusiness||plainParentAccount||scenario.EndsWith("Plain",StringComparison.Ordinal);
        if(plain)scenario=plainBusiness?scenario[..^13]:plainParentAccount?scenario[..^18]:scenario[..^5];
        var ordinary=scenario.EndsWith("Ordinary",StringComparison.Ordinal);
        var textParent=scenario.EndsWith("SplitText",StringComparison.Ordinal);
        var splitWithoutProject=scenario.EndsWith("SplitWithoutProject",StringComparison.Ordinal);
        var split=textParent||splitWithoutProject||scenario.EndsWith("Split",StringComparison.Ordinal);
        var singleControl=scenario.EndsWith("ControlSingle",StringComparison.Ordinal);
        var withoutProject=scenario.EndsWith("ControlWithoutProject",StringComparison.Ordinal);
        var controlOnly=singleControl||withoutProject||scenario.EndsWith("Control",StringComparison.Ordinal);
        var variant=ordinary?scenario[..^8]:textParent?scenario[..^9]:splitWithoutProject?scenario[..^19]:split?scenario[..^5]:
            singleControl?scenario[..^13]:withoutProject?scenario[..^21]:controlOnly?scenario[..^7]:scenario;
        var globalBusinessParent=variant is "logicalGlobalText" or "logicalGlobalIntegerBusiness";
        var businessParent=globalBusinessParent||variant is "logicalText" or "logicalIntegerBusiness";
        var businessText=variant is "logicalText" or "logicalGlobalText";
        var catalog = WithFunctionList(Catalog(), businessParent||variant=="treeExact"?"logical":variant);
        if (businessParent) ConfigureBusinessSelectionParent(catalog, businessText, int32FormParent);
        if (int32Parent && !int32FormParent)
            catalog.ConfigColumns.Single(column=>column.Id=="business_4").LogicalType="int32";
        if(globalBusinessParent)PublishGlobalBusinessSelectionParent(catalog);
        if(localParent)
        {
            // 与全局父版本共用字段配置，仅将父表切换为带行项目列的本项目实体。
            catalog.ConfigTables.Single(table=>table.Id=="8").Extra.Remove("scopeKind");
            catalog.ConfigColumns.Add(new(){Id="806",ConfigTableId="8",ColumnName="yz_project_id",LogicalType="int64"});
        }
        var compound=variant.EndsWith("ExactCompound",StringComparison.Ordinal);
        var globalControl=controlOnly&&variant.StartsWith("global",StringComparison.Ordinal);
        if(ordinary)
        {
            // 普通业务页只从当前功能表字段配置选用，表级关系不写入选择页。
            catalog.ConfigPages.Single(page=>page.Id=="103").Extra["type"]=JsonSerializer.SerializeToElement(0);
            var field=catalog.ConfigColumns.Single(column=>column.Id=="39");
            catalog.ConfigPageColumns.Single(setting=>setting.Id=="10239").Extra["controlDetail"]=
                JsonSerializer.SerializeToElement(field.ControlDetail);
            field.ControlDetail="{}";
        }
        if(split)
        {
            // 两个父键都来自发布配置，其中一个属于控件而非页面。
            var targetPage=catalog.ConfigPages.Single(page=>page.Id=="103");
            targetPage.WhereSql=targetPage.WhereSql.Replace(" AND other_scope_id=@parentId","",StringComparison.Ordinal);
            if(textParent)catalog.ConfigColumns.Single(column=>column.Id=="708").LogicalType="string";
            var field=catalog.ConfigColumns.Single(column=>column.Id=="39");
            field.ControlDetail="""{"pageId":"103","nameField":"name","whereSql":"status=1 AND other_scope_id=@parentId"}""";
        }
        if(splitWithoutProject)
        {
            catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="7"&&column.ColumnName=="yz_project_id");
            var targetPage=catalog.ConfigPages.Single(page=>page.Id=="103");
            targetPage.WhereSql=targetPage.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
        }
        if(controlOnly)
        {
            // 字典可独立按账号和角色浏览，父参数只由这个下拉控件传入。
            var targetPage=catalog.ConfigPages.Single(page=>page.Id=="103");
            targetPage.WhereSql=targetPage.WhereSql.Replace("scope_id=@parent_id AND ","",StringComparison.Ordinal)
                .Replace(" AND other_scope_id=@parentId","",StringComparison.Ordinal);
            if(withoutProject)
            {
                catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="7"&&column.ColumnName=="yz_project_id");
                targetPage.WhereSql=targetPage.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ","",StringComparison.Ordinal);
            }
            var targetField=catalog.ConfigColumns.Single(column=>column.Id=="39");
            if(singleControl)catalog.ConfigColumns.RemoveAll(column=>column.Id=="708");
            else catalog.ConfigColumns.Single(column=>column.Id=="708").LogicalType="string";
            targetField.ControlDetail=JsonSerializer.Serialize(new {pageId="103",nameField="name",whereSql=singleControl
                ?"status=1 AND scope_id=@parent_id":"status=1 AND scope_id=@parent_id AND other_scope_id=@parentId"});
        }
        if(plain)
        {
            var targetPage=catalog.ConfigPages.Single(page=>page.Id=="103");
            targetPage.Extra.Remove("exactDataManageMatchField");
            if(plainParentAccount)targetPage.WhereSql=targetPage.WhereSql.Replace(" AND store_id=@current_store_id","",StringComparison.Ordinal);
            if(plainBusiness)
            {
                // 普通字典页由功能表的页面字段显式引用。
                targetPage.Extra["type"]=JsonSerializer.SerializeToElement(0);
                var field=catalog.ConfigColumns.Single(column=>column.Id=="39");
                catalog.ConfigPageColumns.Single(setting=>setting.Id=="10239").Extra["controlDetail"]=
                    JsonSerializer.SerializeToElement(field.ControlDetail);
                field.ControlDetail="{}";
            }
        }
        if(localParent)
        {
            // 第二个字段不能用一个表单父值借用另一张真实父表。
            var secondParent=catalog.ConfigColumns.Single(column=>column.Id=="708");
            secondParent.LinkConfigTableId="1";
            var error=Assert.Throws<InvalidOperationException>(()=>
                new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot()));
            Assert.Contains("同一",error.Message);
            secondParent.LinkConfigTableId="8";
        }
        if(compound&&!singleControl&&!localParent)
        {
            var secondParent=catalog.ConfigColumns.Single(column=>column.Id=="708");
            var original=secondParent.Extra["linkConfigPageId"];
            try
            {
                secondParent.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("801");
                var error=split||controlOnly
                    ?Assert.Throws<InvalidOperationException>(()=>
                        new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot()))
                    :Assert.Throws<InvalidOperationException>(()=>
                        Metarill.Data.Queries.NonRedundantReads.MultiGlobalParentPageId(catalog,"7","103"));
                Assert.Contains("同一个实际发布父页",error.Message);
            }
            finally { secondParent.Extra["linkConfigPageId"]=original; }
        }
        if(scenario=="treeExact")PublishFunctionListTreeExact(catalog);
        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());

        var generated = Path.Combine(output, "backend/generated");
        var controller = await File.ReadAllTextAsync(Path.Combine(generated, "Controllers/SummaryFormPage102Controller.g.cs"));
        Assert.Contains("""[HttpPost("findNameIdReview39/page")]""", controller);
        Assert.Contains("""authorization.RequirePagePermission("103", "list");""", controller);
        var service = await File.ReadAllTextAsync(Path.Combine(generated, "Services/SummaryFormService.g.cs"));
        Assert.Contains("DerivedOptionsPlan102_39", service);
        Assert.Contains("InReadSnapshotAsync", service);
        if (scenario == "global")
        {
            Assert.Contains("CompileMultiGlobalParent(\"7\",\"103\")", service);
            Assert.Contains("DerivedOptionsPlan102_39.BindAccount(actor)", service);
        }
        else if(!plain)
        {
            Assert.Contains("""ResolveExactDataManage("103", "list", "real_name")""", service);
            if(!compound)Assert.Contains("ReadOptionsForm102_39", service);
            if (scenario == "logical") Assert.Contains("""FixedReadFilter.ForCrossExact("assigned_area_name",""", service);
            if (scenario == "treeExact") Assert.Contains("""new("approval_tree_name", FixedReadComparison.In,""", service);
        }
        Assert.False(File.Exists(Path.Combine(generated, "Entities/SummaryForm.g.cs")));
        if(compound)
        {
            if(!localParent)Assert.Contains(controlOnly?"CompileControlGlobalParent":"CompileMultiGlobalParent",service);
            Assert.Contains("""new("scope_id",FixedReadComparison.Equal,""",service);
            if(!singleControl)Assert.Contains(textParent||controlOnly?"""FixedReadFilter.ForTextParent("other_scope_id",targetParentId!)""":
                """new("other_scope_id",FixedReadComparison.Equal,""",service);
        }
        if(controlOnly&&!localParent)
        {
            Assert.Contains(globalControl?"CompileGlobalExactSingleCandidate":"OptionsPageCondition102_39.BindAccount(actor)",service);
            var dictionary=await File.ReadAllTextAsync(Path.Combine(generated,"Services/FunctionOptionService.g.cs"));
            Assert.DoesNotContain("PageMultiGlobalParent103",dictionary);
        }
        if(localParent)
        {
            Assert.Contains("entity.Id == targetParentKey && entity.YzProjectId ==",service);
            Assert.Contains("targetParent0 = targetParent0.Where(entity => entity.DeleteNo == null);",service);
            Assert.Contains("targetParentId!=targetParentKey.ToString(CultureInfo.InvariantCulture)",service);
            Assert.Contains("OptionsPageCondition102_39.BindAccount(actor)",service);
        }
        if(plain&&!localParent&&variant.Contains("Stored",StringComparison.Ordinal))
        {
            Assert.Contains("CompileGlobalCandidate",service);
            Assert.Contains("DerivedOptionsPlan102_39.BindAccount(actor)",service);
        }
        var probe = int32FormParent ? "int32-form-parent" : int32Parent ? "logicalGlobalInt32Business" : compound ? "global" : scenario;
        await VerifyVueAsync(output, "GeneratedFunctionListProbe.mjs", probe);
        if (int32Parent)
        {
            Assert.Contains("!int.TryParse(targetParentId, NumberStyles.None, CultureInfo.InvariantCulture", service);
            Assert.Contains("targetParentId!=targetParentKey.ToString(CultureInfo.InvariantCulture)", service);
        }
        if(globalBusinessParent)
        {
            Assert.Contains("""CompileMultiGlobalParent("1","103")""",service);
            Assert.DoesNotContain(".KeyRowsAsync(OptionsGlobalParent102_39",service);
            Assert.Contains(".BusinessKeyRowsAsync(OptionsGlobalParent102_39.BindAccount(actor)",service);
            Assert.Contains(businessText
                ?"""FixedReadFilter.ForTextParent("business_key",targetParentId!,businessKey:true)"""
                :"""new FixedReadFilter("business_key",FixedReadComparison.Equal,targetParentKey)""",service);
        }
        else if(businessParent)
        {
            Assert.DoesNotContain("entity.Id == targetParentKey",service);
            Assert.Contains("targetParent0 = targetParent0.Where(entity => entity.DeleteNo == null);",service);
            if(businessText)
            {
                Assert.Contains("""ApplyTextParent(targetParent0,session,"business_key",targetParentId!,businessKey:true)""",service);
                Assert.Contains("""ForTextParent("country_id",targetParentId!,businessKey:true)""",service);
            }
            else
            {
                Assert.Contains("entity.BusinessKey == targetParentKey && entity.YzProjectId ==",service);
                Assert.Contains("targetParentId!=targetParentKey.ToString(CultureInfo.InvariantCulture)",service);
            }
        }
        await BuildFullAsync(output);
        var context = new AssemblyLoadContext("FunctionList." + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var binary = File.OpenRead(Path.Combine(output, "backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var runtime = context.LoadFromStream(binary).GetType("Example.FunctionForm.Generated.Services.SummaryFormService", true)!;
            RuntimeHelpers.RunClassConstructor(runtime.TypeHandle);
            if (businessParent)
            {
                // 从完整应用取实际候选计划，核对逻辑层及文本／整数谓词。
                var plan = Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(runtime.GetField("DerivedOptionsPlan102_39",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null));
                const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var mysql = plan.GetType().GetProperty("MySql", hidden)!.GetValue(plan)!;
                Assert.Equal("country_id", mysql.GetType().GetProperty("RequiredMultiParent", hidden)!.GetValue(mysql));
                var parentFilter = businessText
                    ? Metarill.Data.Queries.FixedReadFilter.ForTextParent("country_id", "0007-Ab", businessKey: true)
                    : new Metarill.Data.Queries.FixedReadFilter("country_id", Metarill.Data.Queries.FixedReadComparison.Equal,
                        int32Parent ? (object)int.MaxValue : 9007199254742000L);
                var render = typeof(Metarill.Data.Queries.MySqlNonRedundantReader)
                    .GetMethod("Filter", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                var sql = Assert.IsType<string>(render.Invoke(null, [mysql, parentFilter, 0]));
                Assert.Contains(businessText ? "=BINARY @filter_0" : "@filter_0", sql);
                Assert.DoesNotContain(parentFilter.Value!.ToString()!, sql);
                if(globalBusinessParent)
                    CheckGlobalBusinessParentPlan(runtime,"OptionsGlobalParent102_39",parentFilter);
            }
            if(localParent||plain&&!businessParent||globalControl||split&&variant.StartsWith("global",StringComparison.Ordinal))
            {
                // 冻结候选同时保留字典账号约束和实际声明的行项目范围。
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(runtime.GetField("DerivedOptionsPlan102_39",
                    System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.GetValue(null));
                const System.Reflection.BindingFlags instance=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                var mysql=plan.GetType().GetProperty("MySql",instance)!.GetValue(plan)!;
                var scope=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",instance)!.GetValue(mysql));
                if(localParent)
                    Assert.Contains("b.`yz_project_id`=@project_scope_number",scope);
                else
                {
                    // 字典条件和父记录条件各从实际发布页获取认证账号。
                    Assert.Equal(!plainParentAccount,scope.Contains("b.`store_id`",StringComparison.Ordinal));
                    if(plainParentAccount)Assert.Contains("global_parent.`store_id`",scope);
                    Assert.Equal(variant!="globalExactCompound"&&!withoutProject&&!splitWithoutProject,scope.Contains("b.`yz_project_id`=@project_scope_number",StringComparison.Ordinal));
                    if(split)
                    {
                        // 字典页自身只要求已发布主父键，控件再叠加自己的同父等值。
                        Assert.Equal("scope_id",mysql.GetType().GetProperty("RequiredMultiParent",instance)!.GetValue(mysql));
                        Assert.Contains("EXISTS (SELECT 1",scope);
                        Assert.Contains("function_scope",scope);
                    }
                    Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,"100","70")));
                }
                RuntimeHelpers.RunClassConstructor(runtime.Assembly.GetType("Example.FunctionForm.Generated.Services.FunctionOptionService",true)!.TypeHandle);
            }
        }
        finally { context.Unload(); }
    }

    /// <summary>独立验证功能表的 List 叠加逻辑父和自树精确匹配，仍复用原表单及路由。</summary>
    private static void PublishFunctionListTreeExact(MetadataCatalog catalog)
    {
        var project=catalog.YzProjectId;
        var target=catalog.ConfigPages.Single(page=>page.Id=="103");
        target.Extra["type"]=JsonSerializer.SerializeToElement(0);
        target.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("approval_tree_name");
        catalog.ConfigPageColumns.RemoveAll(column=>column.ConfigColumnId=="38");
        catalog.ConfigColumns.RemoveAll(column=>column.Id=="38");
        catalog.ConfigTables.Add(new(){Id="90",TableName="function_approval_nodes",YzProjectId=project,IsRongyu=1});
        catalog.ConfigColumns.AddRange([
            new(){Id="9001",ConfigTableId="90",YzProjectId=project,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
            new(){Id="9002",ConfigTableId="90",YzProjectId=project,ColumnName="name",LogicalType="string"},
            new(){Id="9003",ConfigTableId="90",YzProjectId=project,ColumnName="yz_project_id",LogicalType="int64"},
            new(){Id="9004",ConfigTableId="90",YzProjectId=project,ColumnName="parent_function_approval_nodes_id",
                LogicalType="int64",LinkConfigTableId="90"},
            new(){Id="9005",ConfigTableId="1",YzProjectId=project,ColumnName="approval_tree_id",LogicalType="int64",
                ControlKind="CascadeTree",LinkConfigTableId="90",ControlDetail=JsonSerializer.Serialize(new
                {
                    sourceMode="selfTree",selfTree=new{table="function_approval_nodes",idField="id",nameField="name",
                        parentField="parent_function_approval_nodes_id",rootMode="blank",filterMatchMode="selfAndDescendants"}
                })}
        ]);
        catalog.ConfigPages.Add(new(){Id="901",ConfigTableId="90",YzProjectId=project,YzAdminTypeId=target.YzAdminTypeId,
            WhereSql="yz_project_id=@current_yz_project_id"});
        catalog.ConfigPageColumns.AddRange([
            new(){Id="90102",ConfigPageId="901",ConfigColumnId="9002",YzProjectId=project,IsShow=1},
            new(){Id="90104",ConfigPageId="901",ConfigColumnId="9004",YzProjectId=project,IsShow=1}
        ]);
    }

    /// <summary>目标页有父参数时拒绝没有已开放父字段的发布配置。</summary>
    [Fact]
    public void Function_original_list_rejects_missing_form_parent()
    {
        var catalog = WithFunctionList(Catalog(), "physical");
        catalog.ConfigPageColumns.RemoveAll(column => column.Id == "10294");
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot()));
        Assert.Contains("唯一可读的目标父字段", error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>沿原 List 绑定实际发布页，配置两类项目父级和显式全局父页。</summary>
    private static MetadataCatalog WithFunctionList(MetadataCatalog catalog, string scenario)
    {
        WithSingleSelection(catalog, scenario);
        var field = catalog.ConfigColumns.Single(column => column.Id == "39");
        field.ControlKind = "List";
        var name = scenario == "derived" ? "country_label" : "name";
        if (scenario == "global"||scenario.EndsWith("ExactCompound",StringComparison.Ordinal))
            field.ControlDetail = """{"pageId":"103","nameField":"name","whereSql":"status=1"}""";
        else
        {
            field.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("103");
            field.Extra["isAutoPostBackQuery"] = JsonSerializer.SerializeToElement(1);
            field.ControlDetail = JsonSerializer.Serialize(new {tableId="1",nameField=name,whereSql="remark = @formParameters.summaryForm.title"});
            catalog.ConfigPageColumns.Single(column => column.Id == "10239").Extra.Remove("controlDetail");
        }
        return catalog;
    }

    /// <summary>使用包内实际项目和依赖构建 ASP.NET Core 宿主，警告按错误处理。</summary>
    internal static async Task BuildFullAsync(string output)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = output, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var arg in new[] { "build", "backend/Application.Host/Application.Host.csproj", "--nologo",
            "--disable-build-servers", "--verbosity", "quiet", "-warnaserror", "-p:NuGetAudit=false" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
    }

    /// <summary>装载包内复选计划，避免生成核验通过而宿主静态初始化失败。</summary>
    private static void CheckCheckboxPlan(string output,int scopedTargetStorage,bool logical,bool exact = true,
        string? businessParentType = null,bool globalBusinessParent = false)
    {
        if(scopedTargetStorage==0)
        {
            var context = new AssemblyLoadContext("FunctionForm."+Guid.NewGuid().ToString("N"), isCollectible:true);
            try
            {
                using var binary=File.OpenRead(Path.Combine(output,"backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
                var assembly=context.LoadFromStream(binary);
                var generatedService=assembly.GetType("Example.FunctionForm.Generated.Services.SummaryFormService",throwOnError:true)!;
                RuntimeHelpers.RunClassConstructor(generatedService.TypeHandle);
                var binding=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    generatedService.GetField("DerivedCheckboxPlan102_38",binding)!.GetValue(null));
                if(logical)
                {
                    Assert.True(plan.RequiresAccount);
                    const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
                    var sql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                    Assert.Equal("country_id",sql.GetType().GetProperty("RequiredMultiParent",hidden)!.GetValue(sql));
                    var scopeSql=Assert.IsType<string>(sql.GetType().GetProperty("Scope",hidden)!.GetValue(sql));
                    Assert.Contains("store_id",scopeSql);
                    if (businessParentType is not null)
                    {
                        var parent = businessParentType == "string"
                            ? Metarill.Data.Queries.FixedReadFilter.ForTextParent("country_id", "0007-Ab", businessKey: true)
                            : new Metarill.Data.Queries.FixedReadFilter("country_id", Metarill.Data.Queries.FixedReadComparison.Equal,
                                businessParentType == "int32" ? (object)int.MaxValue : 9007199254742000L);
                        var parentFilter = typeof(Metarill.Data.Queries.MySqlNonRedundantReader)
                            .GetMethod("Filter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                        var parentSql = Assert.IsType<string>(parentFilter.Invoke(null, [sql, parent, 0]));
                        Assert.Contains(businessParentType == "string" ? "=BINARY @filter_0" : "@filter_0", parentSql);
                        Assert.DoesNotContain(Convert.ToString(parent.Value, System.Globalization.CultureInfo.InvariantCulture)!, parentSql);
                        if(globalBusinessParent)CheckGlobalBusinessParentPlan(generatedService,"CheckboxGlobalParent102_38",parent);
                    }
                    if (!exact) return;
                    var exactExpression=sql.GetType().GetMethod("Expression",hidden)!.Invoke(sql,["assigned_area_name"]);
                    Assert.Contains("CASE WHEN",Assert.IsType<string>(exactExpression));

                    // 运行实际读取器的谓词生成，核对精确范围使用路径校验和参数绑定。
                    var filter=typeof(Metarill.Data.Queries.MySqlNonRedundantReader)
                        .GetMethod("Filter",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
                    var allowed=Metarill.Data.Queries.FixedReadFilter.ForCrossExact("assigned_area_name",["允许范围"]);
                    var predicate=Assert.IsType<string>(filter.Invoke(null,[sql,allowed,1]));
                    Assert.Contains("CASE WHEN",predicate);
                    Assert.Contains("IN (@filter_1_0)",predicate);
                    Assert.DoesNotContain("允许范围",predicate);
                    var empty=Metarill.Data.Queries.FixedReadFilter.ForCrossExact("assigned_area_name",[]);
                    Assert.Equal("1=0",filter.Invoke(null,[sql,empty,1]));
                }
            }
            finally { context.Unload(); }
        }
    }

    /// <summary>独立父记录查询也必须按实际发布页验证账号、业务键及状态。</summary>
    private static void CheckGlobalBusinessParentPlan(Type service,string field,Metarill.Data.Queries.FixedReadFilter targetFilter)
    {
        const System.Reflection.BindingFlags hidden=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        const System.Reflection.BindingFlags staticBinding=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
        var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField(field,staticBinding)!.GetValue(null));
        Assert.True(plan.RequiresAccount);
        Assert.Equal("id",Assert.Single(plan.OutputTypes.Keys));
        Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(
            new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,"100","70")));
        var sql=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
        var scope=Assert.IsType<string>(sql.GetType().GetProperty("Scope",hidden)!.GetValue(sql));
        Assert.Contains("b.`status`",scope);
        Assert.Contains("b.`dealer_id`",scope);
        Assert.Contains("b.`delete_no` IS NULL",scope);
        var render=typeof(Metarill.Data.Queries.MySqlNonRedundantReader).GetMethod("Filter",staticBinding)!;
        var predicate=Assert.IsType<string>(render.Invoke(null,[sql,targetFilter with {Field="business_key"},0]));
        Assert.Contains(targetFilter.Value is string?"=BINARY @filter_0":"@filter_0",predicate);
        Assert.Contains("b.`business_key`",predicate);
    }

    /// <summary>装载完整包内的原表单，验证原确认事件到业务按钮的实际请求参数。</summary>
    private static async Task VerifyVueAsync(string directory, string probe, string? scenario = null, [CallerFilePath] string file = "")
    {
        var start = new ProcessStartInfo("node")
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(file)!, probe));
        start.ArgumentList.Add(directory);
        if (scenario is not null) start.ArgumentList.Add(scenario);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
    }

    /// <summary>功能表不能使用超出目标页已证明合同的附加条件。</summary>
    [Fact]
    public void Function_form_rejects_an_unbound_multiselect_filter()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.Id == "25").ControlDetail =
            """{"pageId":"101","nameField":"name","whereSql":"name = '限定客户'"}""";
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot()));
        Assert.Contains("额外控件范围", error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>旧复选可直接声明真实候选表，沿用来源页授权。</summary>
    [Fact]
    public void Function_form_checkbox_accepts_legacy_table_only_options()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.Id == "26").ControlDetail = "customer";
        new CSharpGenerator().Generate(catalog, output, "Example.FunctionForm");
        var service = File.ReadAllText(Path.Combine(output, "Services/SummaryFormService.g.cs"));
        Assert.Contains("CheckboxOptions102_26Async", service);
        Assert.Contains("RelationOptionAuthorization.Require(relationAuthorization,\"102\",false,true)", service);
        Assert.DoesNotContain("CheckboxTargetCondition102_26", service);
    }

    /// <summary>功能表按主键展示时，候选仍使用实际发布的联接、账号及表单条件。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    public Task Function_form_checkbox_id_display_uses_joined_dictionary(bool parent, bool account, bool global) =>
        VerifyFunctionCheckboxJoinedDictionary(parent,account,global);

    /// <summary>功能表标量显示与主键显示沿用实际字典、表单父键和账号范围。</summary>
    [Theory]
    [InlineData(false, false, false, "int64", false, false)]
    [InlineData(true, true, false, "bool", true, false)]
    [InlineData(false, true, true, "decimal", false, false)]
    [InlineData(false, false, true, "date", true, false)]
    [InlineData(true, true, true, "time", true, false)]
    [InlineData(false, false, false, "string", true, false)]
    [InlineData(true, true, false, "int32", false, true)]
    public Task Function_form_checkbox_scalar_display_uses_joined_dictionary(bool parent, bool account, bool global,
        string labelType, bool joinedLabel, bool exact) =>
        VerifyFunctionCheckboxJoinedDictionary(parent,account,global,labelType,joinedLabel,exact);

    /// <summary>使用原功能表和实际发布字典生成候选，并从编译后的服务核对读取计划。</summary>
    private async Task VerifyFunctionCheckboxJoinedDictionary(bool parent, bool account, bool global,
        string? labelType=null, bool joinedLabel=false, bool exact=false)
    {
        const string application = "Example.FunctionForm";
        var catalog = WithScopedCheckbox(WithCascades(Catalog()), 0);
        // 本用例只保留国家字典和实际复选字段，避免同时改变其它控件的来源归属。
        catalog.ConfigTables.RemoveAll(table => table.Id is "3" or "5" or "6");
        catalog.ConfigPages.RemoveAll(page => page.ConfigTableId is "3" or "5" or "6");
        var removedColumns = catalog.ConfigColumns.Where(column => column.ConfigTableId is "3" or "5" or "6" ||
            column.Id is "24" or "25" or "26" or "27" or "28" or "29").Select(column => column.Id).ToHashSet(StringComparer.Ordinal);
        catalog.ConfigColumns.RemoveAll(column => removedColumns.Contains(column.Id));
        catalog.ConfigPageColumns.RemoveAll(field => removedColumns.Contains(field.ConfigColumnId));
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "103");
        if(!exact)
        {
            dictionary.Extra.Remove("exactDataManageMatchField");
            catalog.YzAdminTypes.Single(admin => admin.Id == "70").Extra.Remove("exactDataManageMatchField");
        }
        dictionary.WhereSql = "yz_project_id=@current_yz_project_id AND country_label LIKE '业务%'" +
            (parent ? " AND country_id=@parent_id" : "") + (account ? " AND store_id=@current_store_id" : "");
        if (global)
        {
            foreach (var table in catalog.ConfigTables.Where(table => table.Id is "1" or "4"))
                table.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page => page.Id == "301").WhereSql = "";
        }
        var labelField=labelType is null?"id":"display_value";
        if(labelType is not null)
        {
            var label = new ColumnMetadata { Id="181", ConfigTableId="1", YzProjectId="100",
                ColumnName=labelField, LogicalType=labelType };
            if(joinedLabel)
            {
                label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
                label.Extra["columnFullName"]=JsonSerializer.SerializeToElement("country.display_value");
                catalog.ConfigColumns.Add(new(){Id="182",ConfigTableId="4",YzProjectId="100",
                    ColumnName=labelField,LogicalType=labelType});
            }
            catalog.ConfigColumns.Add(label);
            catalog.ConfigPageColumns.Add(new(){Id="103181",ConfigPageId="103",ConfigColumnId="181",IsShow=1});
        }
        var source=catalog.ConfigColumns.Single(column => column.Id == "38");
        string ControlDetail(string prefix) => JsonSerializer.Serialize(new
        {
            pageId="103",nameField=labelField,
            whereSql=$"remark=@formParameters.summaryForm.title AND country_label LIKE '{prefix}%'"
        });

        source.ControlDetail=ControlDetail("业务");
        if(labelType=="int64")
        {
            // 不同的联接比较不能声称与发布页等价，从而绕过固定候选范围。
            source.ControlDetail=ControlDetail("其它");
            Assert.Contains(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,application)),gap=>
                gap.PageId=="102"&&gap.Reason.Contains("关系固定条件",StringComparison.Ordinal));
            source.ControlDetail=ControlDetail("业务");
        }
        var model = GenerationModel.Create(catalog, application);
        var form = model.Tables.Single(table => table.Source.Id == "2");
        var page = form.Pages.Single(item => item.Source.Id == "102");
        var choice = DatabaseCheckboxCompilation.Resolve(model, form, page, form.Columns.Single(column => column.Source.Id == "38"));
        Assert.True(choice.Definition is not null, choice.Reason);
        Assert.Equal(labelType is null,choice.Definition!.Name.IsId);
        Assert.Equal(labelType is null?null:"scoped_display_values",choice.Definition.Names?.Source.ColumnName);
        Assert.Equal(parent ? "94" : null, choice.Definition.FunctionParentField?.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var generated = Path.Combine(output, "generated");
        new CSharpGenerator().Generate(catalog, generated, application);
        var code = await File.ReadAllTextAsync(Path.Combine(generated, "Services/SummaryFormService.g.cs"));
        var controller = await File.ReadAllTextAsync(Path.Combine(generated, "Controllers/SummaryFormPage102Controller.g.cs"));
        Assert.Contains("RelationOptionAuthorization.Require(authorization,\"102\",false,true)", controller);
        Assert.Contains("DerivedCheckboxPlan102_38.BindAccount(actor)", code);
        Assert.Contains(labelType switch
        {
            null => "row.Name.ToString(CultureInfo.InvariantCulture)",
            "int32" or "int64" => "row.Name?.ToString(CultureInfo.InvariantCulture)",
            "string" => "var label=row.Name;",
            _ => "MultiValueLabel.Text("+JsonSerializer.Serialize(labelType)+",row.Name)"
        }, code);
        if(exact)Assert.Contains("ResolveExactDataManage(\"103\", \"list\", \"real_name\")",code);
        Assert.Contains("formParameters.summaryForm.title", code);
        Assert.False(File.Exists(Path.Combine(generated, "Mappers/SummaryFormMapper.g.cs")));

        var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(output);
        var service = assembly.GetType(application + ".Generated.Services.SummaryFormService", true)!;
        const BindingFlags hidden = BindingFlags.NonPublic;
        var plan = Assert.IsType<NonRedundantReadPlan>(
            service.GetField("DerivedCheckboxPlan102_38", BindingFlags.Static | hidden)!.GetValue(null));
        Assert.Equal("int64",plan.OutputTypes["id"]);
        Assert.Equal(labelType??"int64",plan.OutputTypes[labelField]);
        Assert.Equal(labelType is null?1:2,plan.OutputTypes.Count);
        var actor = new RuntimeActor(7, "表单账号", false, catalog.YzProjectId, "70");
        var accountActor=actor with { StoreId=13 };
        var bound=plan.BindAccount(accountActor);
        var mysql=bound.GetType().GetProperty("MySql",BindingFlags.Instance|hidden)!.GetValue(bound)!;
        if(exact)
        {
            // 精确字典把角色筛选和账号页条件在读取时绑定，联接表达式由已发布读取计划解析。
            var condition=Assert.IsType<FixedConditionSqlPlan>(
                service.GetField("CheckboxTargetCondition102_38",BindingFlags.Static|hidden)!.GetValue(null));
            Assert.Contains("current_store_id",condition.Variables);
            Assert.Throws<UnauthorizedAccessException>(()=>condition.BindAccount(actor));
            Assert.Empty(condition.BindAccount(accountActor).Variables);
            Assert.Contains("var publishedCondition=CheckboxTargetCondition102_38.BindAccount(actor)",code);
            var expression=Assert.IsType<string>(mysql.GetType().GetMethod("Expression",BindingFlags.Instance|hidden)!
                .Invoke(mysql,["country_label"]));
            Assert.Contains(".`name`",expression);
        }
        else
        {
            Assert.Equal(account,plan.RequiresAccount);
            if(account)Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor));
            var scope=Assert.IsType<string>(mysql.GetType().GetProperty("Scope",BindingFlags.Instance|hidden)!.GetValue(mysql));
            Assert.Contains("LIKE @",scope);
            Assert.DoesNotContain("`country_label`",scope);
            Assert.Equal(account,scope.Contains(".`store_id`",StringComparison.Ordinal));
        }
        if (parent)
        {
            if(!exact)Assert.Equal("country_id", mysql.GetType().GetProperty("RequiredMultiParent",
                BindingFlags.Instance | hidden)!.GetValue(mysql));
            var packaged = Path.Combine(output, "full");
            Assert.True(new ApplicationPackager().Create(catalog, packaged, application, SourceRoot()).FrontendIncluded);
            foreach (var operation in new[] { "restore", "build" })
                await NonRedundantApplicationFixture.BuildAsync(packaged, operation);
        }
    }

    /// <summary>虚拟表单值只能绑定当前来源页开放的确切字段。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Function_form_checkbox_rejects_an_unpublished_form_slot(bool gridOnly)
    {
        var catalog = Catalog();
        if (gridOnly)
        {
            var mapping = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "23");
            mapping.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
            mapping.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        }
        else
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "23");
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot()));
        Assert.Contains("当前页开放的非凭据标量", error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>功能表的原按钮可以按实际附件、选择和 JSON 输入决定显示。</summary>
    [Fact]
    public async Task Function_form_buttons_use_virtual_detail_array_lengths()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.Id == "26").ControlDetail = """{"pageId":"101","nameField":"name"}""";
        catalog.ConfigColumns.Add(new()
        {
            Id = "93", ConfigTableId = "2", YzProjectId = "100", ColumnName = "rule_payload",
            Name = "规则数据", LogicalType = "json", IsVirtualColumn = 1
        });
        catalog.ConfigPageColumns.Add(new() { Id = "193", ConfigPageId = "102", ConfigColumnId = "93", IsEdit = 1 });
        catalog.ConfigButtons.Clear();
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "63", configPageId = "102", configTableId = "2", yzProjectId = "100",
            name = "汇总", place = "Edit", actionType = 1, sql = "/admin/custom/report/preview",
            visibleScheme = "AlwaysVisible", saveOption = "Save", isNeedConfirm = 1,
            visibleRuleJson = """
                {"conditions":[{"field":"attachments.length","operator":"gte","value":2},
                {"field":"customer_ids.length","operator":"eq","value":2},{"field":"approvedIds.length","operator":"eq","value":1},
                {"field":"rulePayload.items.length","operator":"eq","value":1}]}
                """
        }));

        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        Assert.NotNull(Metarill.Runtime.Agent.AgentHostCatalog.ForApplication(catalog).FindButton("63"));
        await VerifyVueAsync(output, "GeneratedFunctionFormFileProbe.mjs", "array-rule");
        await BuildFullAsync(output);

        // 功能表无列表回显，保留配置页的列表勾选并不能让已撤下的输入继续参加按钮规则。
        var mapping = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "37");
        mapping.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
        mapping.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        Assert.Null(Metarill.Runtime.Agent.AgentHostCatalog.ForApplication(catalog).FindButton("63"));
        var error = Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog,
            Path.Combine(output, "hidden"), "Example.FunctionForm"));
        Assert.Contains("attachments.length", error.Message);
    }

    /// <summary>原多选和复选写入的当前名称数组可供按钮、显隐和只读条件共同使用。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Function_form_rules_use_names_from_actual_selection_controls(bool declaredDisplay)
    {
        var catalog = WithScopedCheckbox(WithCascades(Catalog()), 1);
        var page = catalog.ConfigPages.Single(item => item.Id == "102");
        if (declaredDisplay)
        {
            catalog.ConfigColumns.Add(new() { Id = "96", ConfigTableId = "2", YzProjectId = "100",
                ColumnName = "customer_names", LogicalType = "string", IsVirtualColumn = 1 });
            catalog.ConfigPageColumns.Add(new() { Id = "196", ConfigPageId = "102", ConfigColumnId = "96", IsEdit = 1 });
        }
        page.Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("customer_names.length > 2");
        catalog.ConfigColumns.Add(new()
        {
            Id = "97", ConfigTableId = "2", YzProjectId = "100", ColumnName = "derived_notes", Name = "选择说明",
            LogicalType = "string", IsVirtualColumn = 1,
            Extra = new() { ["visibleCondition"] = JsonSerializer.SerializeToElement(
                """{"conditions":[{"field":"customerNames.length","operator":"eq","value":2}]}""") }
        });
        catalog.ConfigPageColumns.Add(new() { Id = "197", ConfigPageId = "102", ConfigColumnId = "97", IsEdit = 1 });
        catalog.ConfigButtons.Clear();
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "63", configPageId = "102", configTableId = "2", yzProjectId = "100",
            name = "汇总", place = "Edit", actionType = 1, sql = "/admin/custom/report/preview",
            visibleScheme = "AlwaysVisible", saveOption = "Save", isNeedConfirm = 1,
            visibleRuleJson = """
                {"conditions":[{"field":"customer_names.length","operator":"eq","value":2},
                {"field":"approvedNames.length","operator":"eq","value":1}]}
                """
        }));

        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        await VerifyVueAsync(output, "GeneratedFunctionFormProbe.mjs", "name-rule");

        var generated = Path.Combine(output, "rule-proof");
        new CSharpGenerator().Generate(catalog, Path.Combine(generated, "generated"), "Example.FormRuleProof");
        var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(generated);
        var catalogForHost = Metarill.Runtime.Agent.AgentHostCatalog.ForApplication(catalog, assembly);
        Assert.NotNull(catalogForHost.FindButton("63"));

        // 页面撤下源控件后，表级列和保留的显示字段不构成原选择回显的发布证明。
        var source = catalog.ConfigPageColumns.Single(item => item.ConfigPageId == page.Id && item.ConfigColumnId == "25");
        source.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
        source.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        var error = Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog,
            Path.Combine(output, "hidden-source"), "Example.FunctionForm"));
        Assert.Contains("customer", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>详情按原选择写回的名称控制分组、只读和按钮，无需单独显示名称输入框。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Function_single_relation_names_drive_detail_rules(bool list, bool inheritsName)
    {
        var catalog = list ? WithFunctionList(Catalog(), inheritsName ? "derived" : "physical") :
            WithSingleSelection(Catalog(), "physical");
        var source = catalog.ConfigPageColumns.Single(item => item.Id == "10239");
        if (inheritsName) source.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"pageId":"103"}""");
        var display = inheritsName ? "review_country_label" : "review_name";
        string NameRule(string field) => JsonSerializer.Serialize(new
        {
            conditions = new[] { new { field, @operator = "eq", value = "当前候选" } }
        });
        var page = catalog.ConfigPages.Single(item => item.Id == "102");
        page.Extra["detailLayout"] = JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"selection","name":"选择说明"}]}""");
        page.Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(display + " === '只读候选'");
        catalog.ConfigColumns.Add(new()
        {
            Id = "97", ConfigTableId = "2", YzProjectId = "100", ColumnName = "review_notes", Name = "备注",
            LogicalType = "string", IsVirtualColumn = 1,
            Extra = new() { ["visibleCondition"] = JsonSerializer.SerializeToElement(NameRule(MetadataNames.Camel(display))) }
        });
        catalog.ConfigPageColumns.Add(new() { Id = "197", ConfigPageId = "102", ConfigColumnId = "97",
            IsEdit = 1, IsRequired = 1, Extra = new() { ["detailGroupKey"] = JsonSerializer.SerializeToElement("selection") } });
        catalog.ConfigButtons.Clear();
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "63", configPageId = "102", configTableId = "2", yzProjectId = "100", name = "汇总",
            place = "Edit", actionType = 1, sql = "/admin/custom/report/preview", visibleScheme = "AlwaysVisible",
            saveOption = "Save", isNeedConfirm = 1,
            visibleRuleJson = NameRule(display)
        }));

        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        await VerifyVueAsync(output, list ? "GeneratedFunctionListProbe.mjs" : "GeneratedFunctionSingleProbe.mjs",
            inheritsName ? "name-rule-derived" : "name-rule");
        if (inheritsName) await BuildFullAsync(output);

        // 只保留名称表级定义并不会发布原回显。撤下唯一来源时，生成必须指出正在使用的名称。
        source.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
        source.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        var error = Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog,
            Path.Combine(output, "hidden-source"), "Example.FunctionForm"));
        Assert.Contains("review", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>功能表的自树与共享跨表按当前实际级联回执控制原表单规则。</summary>
    [Fact]
    public async Task Function_cascade_outputs_drive_detail_rules_and_shared_cleanup()
    {
        var catalog = WithCascades(Catalog());
        var page = catalog.ConfigPages.Single(item => item.Id == "102");
        page.Extra["detailLayout"] = JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"place","name":"城市说明"}]}""");
        page.Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(
            "treeNodeName === '只读树叶' && country_id === '9007199254740997'");
        catalog.ConfigColumns.Add(new()
        {
            Id = "97", ConfigTableId = "2", YzProjectId = "100", ColumnName = "place_notes", Name = "城市说明",
            LogicalType = "string", IsVirtualColumn = 1,
            Extra = new() { ["visibleCondition"] = JsonSerializer.SerializeToElement(
                """{"conditions":[{"field":"place_name","operator":"eq","value":"甲城"}]}""") }
        });
        catalog.ConfigPageColumns.Add(new() { Id = "197", ConfigPageId = "102", ConfigColumnId = "97",
            IsEdit = 1, IsRequired = 1, Extra = new() { ["detailGroupKey"] = JsonSerializer.SerializeToElement("place") } });
        catalog.ConfigButtons.Clear();
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "63", configPageId = "102", configTableId = "2", yzProjectId = "100", name = "汇总",
            place = "Edit", actionType = 1, sql = "/admin/custom/report/preview", visibleScheme = "VisibleWhenWritable",
            saveOption = "Save", isNeedConfirm = 1,
            visibleRuleJson = """
                {"conditions":[{"field":"tree_node_name","operator":"eq","value":"原树叶"},
                {"field":"areaName","operator":"isNotBlank"}]}
                """
        }));

        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        await VerifyVueAsync(output, "GeneratedFunctionFormCascadeProbe.mjs", "name-rule");
        await BuildFullAsync(output);

        // 列表标志不会发布功能表级联。撤下城市路径后，短分支仍有地区但没有城市名称。
        var source = catalog.ConfigPageColumns.Single(item => item.Id == "10229");
        source.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
        source.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        var error = Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog,
            Path.Combine(output, "hidden-source"), "Example.FunctionForm"));
        Assert.Contains("place_name", error.Message);
    }

    /// <summary>原下拉和复选按同一份当前级联回执读取候选，节点键保持实际数据库类型。</summary>
    [Fact]
    public async Task Function_candidates_use_published_cascade_values()
    {
        var catalog = WithCascades(Catalog());
        catalog.ConfigColumns.Add(new() { Id = "95", ConfigTableId = "1", ColumnName = "region_id", LogicalType = "int64" });
        catalog.ConfigColumns.Add(new() { Id = "96", ConfigTableId = "1", ColumnName = "tree_leaf", LogicalType = "string" });
        const string condition = "remark = @formParameters.summaryForm.areaName AND region_id = @formParameters.countryId" +
            " AND tree_leaf = @formParameters.summaryForm.treeNodeName";
        var list = catalog.ConfigColumns.Single(item => item.Id == "24");
        list.ControlDetail = JsonSerializer.Serialize(new { tableId = "1", nameField = "name", whereSql = condition });
        var checkbox = catalog.ConfigColumns.Single(item => item.Id == "26");
        checkbox.ControlDetail = JsonSerializer.Serialize(new { pageId = "101", nameField = "name", whereSql = condition });

        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        await VerifyVueAsync(output, "GeneratedFunctionFormCascadeProbe.mjs", "candidate-rule");
        await BuildFullAsync(output);

        var context = new AssemblyLoadContext("FunctionCascadeCandidates." + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var file = File.OpenRead(Path.Combine(output, "backend/Application.Host/bin/Debug/net10.0/Application.Host.dll"));
            var assembly = context.LoadFromStream(file);
            var service = assembly.GetType("Example.FunctionForm.Generated.Services.SummaryFormService", throwOnError: true)!;
            const BindingFlags hiddenStatic = BindingFlags.NonPublic | BindingFlags.Static;
            using var payload = JsonDocument.Parse("""
                {"summaryForm":{"countryId":"9007199254740994","areaName":"甲区","treeNodeName":"原树叶"}}
                """);
            foreach (var name in new[] { "ReadOptionsForm102_24", "ReadCheckboxForm102_26" })
            {
                var method = service.GetMethod(name, hiddenStatic)!;
                var values = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(method.Invoke(null, [payload.RootElement]));
                Assert.Equal(9007199254740994L, values["formParameters.countryId"]);
                Assert.Equal("甲区", values["formParameters.summaryForm.areaName"]);
                Assert.Equal("原树叶", values["formParameters.summaryForm.treeNodeName"]);
            }
        }
        finally { context.Unload(); }

        // 只有仍发布的自树和共享跨表路径能给固定筛选提供原值。
        var pageField = catalog.ConfigPageColumns.Single(item => item.Id == "10227");
        pageField.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
        pageField.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        var error = Assert.Throws<InvalidOperationException>(() => new ApplicationPackager().Create(
            catalog, Path.Combine(output, "invalid"), "Example.FunctionForm", SourceRoot()));
        Assert.Contains("当前页开放的非凭据标量", error.Message);
    }

    /// <summary>功能表候选可读取原单选和下拉回填的名称，无需另发一个名称字段。</summary>
    [Theory]
    [InlineData(false, "physical", "reviewName")]
    [InlineData(true, "derived", "reviewCountryLabel")]
    public async Task Function_candidates_use_single_selection_display_values(bool list, string variant, string label)
    {
        var catalog = list ? WithFunctionList(Catalog(), variant) : WithSingleSelection(Catalog(), variant);
        if (list)
        {
            // 原 List 也允许不带 _id 后缀的字段，仍沿用其已声明的名称属性。
            catalog.ConfigColumns.Single(item => item.Id == "39").ColumnName = "review";
            catalog.ConfigPageColumns.Single(item => item.Id == "10239").Extra["controlDetail"] =
                JsonSerializer.SerializeToElement("""{"pageId":"103"}""");
        }
        var condition = "remark = @formParameters.summaryForm." + label;
        catalog.ConfigColumns.Single(item => item.Id == "24").ControlDetail = JsonSerializer.Serialize(
            new { tableId = "1", nameField = "name", whereSql = condition });
        catalog.ConfigColumns.Single(item => item.Id == "26").ControlDetail = JsonSerializer.Serialize(
            new { pageId = "101", nameField = "name", whereSql = condition });

        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        await VerifyVueAsync(output, "GeneratedFunctionSelectionCandidatesProbe.mjs", list ? "list" : "single");
        if (list) await BuildFullAsync(output);

        // 表级名称列仍存在，也不能将只勾选列表的原选择控件当成当前表单回填来源。
        var source = catalog.ConfigPageColumns.Single(item => item.Id == "10239");
        source.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
        source.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        var error = Assert.Throws<InvalidOperationException>(() => new ApplicationPackager().Create(
            catalog, Path.Combine(output, "invalid"), "Example.FunctionForm", SourceRoot()));
        Assert.Contains("当前页开放的非凭据标量", error.Message);

        // 独立输入沿用原自动回传及候选查询设置，现有条件可继续使用同一个属性。
        catalog.ConfigColumns.Single(item => item.Id == "397").Extra["isAutoPostBack"] = JsonSerializer.SerializeToElement(1);
        foreach (var candidate in catalog.ConfigColumns.Where(item => item.Id is "24" or "26"))
            candidate.Extra["isAutoPostBackQuery"] = JsonSerializer.SerializeToElement(1);
        catalog.ConfigPageColumns.Add(new() { Id = "102397", ConfigPageId = "102", ConfigColumnId = "397", IsEdit = 1 });
        catalog.ConfigPages.Single(page => page.Id == "102").Extra["readOnlyCondition"] =
            JsonSerializer.SerializeToElement(label + " === '锁定输入'");
        var direct = Path.Combine(output, "direct");
        new ApplicationPackager().Create(catalog, direct, "Example.FunctionForm", SourceRoot());
        await VerifyVueAsync(direct, "GeneratedFunctionSelectionCandidatesProbe.mjs", list ? "list-direct" : "single-direct");
    }

    /// <summary>只读、显隐、条件必填及原按钮使用真正发布在详情的表单值。</summary>
    [Theory]
    [InlineData("只读")]
    [InlineData("字段")]
    [InlineData("按钮")]
    public void Function_form_rules_reject_a_grid_only_dependency(string use)
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.Id == "26").ControlDetail = """{"pageId":"101","nameField":"name"}""";
        var mapping = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "23");
        mapping.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
        mapping.Extra["isInGrid"] = JsonSerializer.SerializeToElement(1);
        const string rule = """{"conditions":[{"field":"title","operator":"isNotBlank"}]}""";
        if (use == "只读")
            catalog.ConfigPages.Single(page => page.Id == "102").Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("title === '锁定'");
        if (use == "字段")
        {
            catalog.ConfigColumns.Single(column => column.Id == "25").Extra["visibleCondition"] = JsonSerializer.SerializeToElement(rule);
            catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "25").IsRequired = 1;
        }
        if (use == "按钮")
        {
            catalog.ConfigButtons.Clear();
            catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new { id="63", configPageId="102", configTableId="2", yzProjectId="100",
                name="汇总", place="Edit", actionType=1, sql="/admin/custom/report/preview", visibleScheme="AlwaysVisible", visibleRuleJson=rule, saveOption="Save" }));
        }

        var error = Assert.Throws<InvalidOperationException>(Generate);
        Assert.Contains("title", error.Message);
        Assert.False(Directory.Exists(output));

        mapping.Extra["isInEdit"] = JsonSerializer.SerializeToElement(1);
        Assert.NotEmpty(Generate().GeneratedFiles);

        GenerationResult Generate() => new CSharpGenerator().Generate(catalog, output, "Example.FunctionForm");
    }

    /// <summary>功能表不能作为实体候选或选择列表，拒绝生成悬空导航。</summary>
    [Fact]
    public void Function_form_cannot_be_used_as_its_own_database_options_target()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column=>column.Id=="24").ControlDetail =
            """{"tableId":"2","table":"summary_form","nameField":"title"}""";
        var error = Assert.Throws<InvalidOperationException>(() =>
            new CSharpGenerator().Generate(catalog,output,"Example.FunctionForm"));
        Assert.Contains("功能表没有可读取的候选记录",error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>原复选可从自身明细绑定物理父键，指定独立字典页时同时执行该页附加范围。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Function_checkbox_reads_a_control_only_parent(bool usePage)
    {
        var catalog = WithScopedCheckbox(WithCascades(Catalog()), 1);
        var page = catalog.ConfigPages.Single(item => item.Id == "103");
        page.WhereSql = "yz_project_id=@current_yz_project_id AND name <> '停用'";
        catalog.ConfigColumns.Single(column => column.Id == "38").ControlDetail = JsonSerializer.Serialize(new
        {
            tableId = "1", pageId = usePage ? "103" : "", nameField = "name",
            whereSql = "country_id=@parentId AND remark=@formParameters.summaryForm.title"
        });
        new ApplicationPackager().Create(catalog, output, "Example.FunctionForm", SourceRoot());
        await VerifyVueAsync(output, "GeneratedFunctionFormProbe.mjs");
        var code = await File.ReadAllTextAsync(Path.Combine(output, "backend/generated/Services/SummaryFormService.g.cs"));
        Assert.Contains("row.CountryId==long.Parse(parentId!", code);
        Assert.Contains("parentQuery.Where(row=>row.DeleteNo==null)", code);
        Assert.Equal(usePage, code.Contains("""ResolveExactDataManage("103", "list", "real_name")""", StringComparison.Ordinal));
        await BuildFullAsync(output);
    }

    /// <summary>复选仍使用原 parentId，无法唯一确定独立表单父字段时拒绝发布。</summary>
    [Fact]
    public void Function_form_checkbox_requires_a_published_independent_parent()
    {
        var catalog=WithScopedCheckbox(WithCascades(Catalog()), 1);
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="102"&&field.ConfigColumnId=="94");
        var error=Assert.Throws<InvalidOperationException>(()=>new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot()));
        Assert.Contains("功能表页面须开启唯一的目标父表单字段",error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>同一功能表叠加独立父键、联动条件及目标页面的精确管理范围。</summary>
    private static MetadataCatalog WithScopedCheckbox(MetadataCatalog catalog,int storage)
    {
        catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=storage;
        var scopedPage=new PageMetadata
        {
            Id="103", ConfigTableId="1", Name="按国家复选客户", YzProjectId="100", YzAdminTypeId="70",
            WhereSql="yz_project_id=@current_yz_project_id AND country_id=@parent_id AND name <> '停用'"
        };
        if(storage==0)scopedPage.WhereSql+=" AND store_id=@current_store_id";
        scopedPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("owner_code");
        catalog.ConfigPages.Add(scopedPage);
        catalog.YzAdminTypes.Single(admin=>admin.Id=="70").Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
        catalog.ConfigColumns.AddRange([
            new(){Id="16",ConfigTableId="1",ColumnName="country_id",LogicalType="int64",LinkConfigTableId="4"},
            new(){Id="17",ConfigTableId="1",ColumnName="owner_code"},
            new(){Id="18",ConfigTableId="1",ColumnName="store_id",LogicalType="int64"},
            new(){Id="38",ConfigTableId="2",ColumnName="scoped_ids",Name="按国家复选客户",
                LogicalType="string",ColumnLength="max",ControlKind="MultiCheckBoxDatabase",LinkConfigTableId="1",IsVirtualColumn=1,
                ControlDetail="""{"pageId":"103","nameField":"name","whereSql":"remark = @formParameters.summaryForm.title"}""",
                Extra=new(){["isAutoPostBackQuery"]=JsonSerializer.SerializeToElement(1)}},
            new(){Id="94",ConfigTableId="2",ColumnName="review_country_id",Name="候选所属国家",
                LogicalType="int64",LinkConfigTableId="4",IsVirtualColumn=1}
        ]);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="10312",ConfigPageId="103",ConfigColumnId="12",IsShow=1},
            new(){Id="10238",ConfigPageId="102",ConfigColumnId="38",IsEdit=1},
            new(){Id="10294",ConfigPageId="102",ConfigColumnId="94",IsEdit=1}
        ]);
        if(storage==0)
        {
            catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",ColumnName="country_label",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=JsonSerializer.SerializeToElement("country.name")}});
            var key=catalog.ConfigColumns.Single(column=>column.Id=="16");
            key.ControlKind="List";
            key.ControlDetail="""{"tableId":"4","pageId":"301","nameField":"name"}""";
            catalog.ConfigColumns.Single(column=>column.Id=="38").ControlDetail=
                """{"pageId":"103","nameField":"country_label","whereSql":"remark = @formParameters.summaryForm.title"}""";
        }
        return catalog;
    }

    /// <summary>复选候选的父级和精确字段可分别取自真实稀疏路径，不要求有同名数据库列。</summary>
    private static void ConfigureDerivedCheckboxScope(MetadataCatalog catalog,string scope)
    {
        var page=catalog.ConfigPages.Single(item=>item.Id=="103");
        if(scope=="derived")
        {
            page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("country_label");
            return;
        }
        if(scope!="shared")
            page.Extra["type"]=JsonSerializer.SerializeToElement(scope switch{"ordinary"=>0,"logical"=>1,_=>2});
        page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("assigned_area_name");
        page.WhereSql+=" AND country_name <> '排除范围'";
        catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="1"&&column.Id is "16" or "19");
        var control=new ColumnMetadata {Id="120",ConfigTableId="1",ColumnName="assigned_area_id",
            LogicalType="int64",ControlKind="CascadeTree",LinkConfigTableId="5",
            ControlDetail=JsonSerializer.Serialize(new{sourceMode="crossTable",levels=new object[]{
                new{key="country",table="function_country",columnPrefix="country"},
                new{key="area",table="function_area",columnPrefix="assigned_area",parentField="country_id"}}})};
        catalog.ConfigColumns.Add(control);
        catalog.ConfigPageColumns.Add(new(){ Id="103120",ConfigPageId="103",ConfigColumnId="120",IsShow=1,IsEdit=1 });
        if(scope=="shared")
        {
            var backup=new ColumnMetadata {Id="121",ConfigTableId="1",ColumnName="assigned_place_id",
                LogicalType="int64",ControlKind="CascadeTree",LinkConfigTableId="6",
                ControlDetail=JsonSerializer.Serialize(new{sourceMode="crossTable",levels=new object[]{
                    new{key="country",table="function_country",columnPrefix="country"},
                    new{key="area",table="function_area",columnPrefix="assigned_area",parentField="country_id"},
                    new{key="place",table="function_place",columnPrefix="assigned_place",parentField="area_id"}}})};
            catalog.ConfigColumns.Add(backup);
            catalog.ConfigPageColumns.Add(new(){Id="103121",ConfigPageId="103",ConfigColumnId="121",IsShow=1,IsEdit=1});
        }
        catalog.ConfigColumns.Single(column=>column.Id=="38").ControlDetail=
            """{"pageId":"103","nameField":"country_name","whereSql":"remark = @formParameters.summaryForm.title"}""";
    }

    /// <summary>功能表页可以切换实际字典，辅助展示仅在同一字典表内继承。</summary>
    [Theory]
    [InlineData("104", "", "remark")]
    [InlineData("103", "", null)]
    [InlineData("103", "reference_code", "reference_code")]
    public void Function_list_option_detail_resolves_page_only_dictionary_inheritance(string pageId, string explicitField, string? field)
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "24");
        source.ControlDetail = """{"pageId":"101","optionDetailField":"remark","optionDetailInFilter":true}""";
        catalog.ConfigTables.Add(new() { Id = "3", TableName = "another_dictionary", YzProjectId = "100" });
        catalog.ConfigColumns.AddRange([
            new() { Id = "301", ConfigTableId = "3", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "302", ConfigTableId = "3", ColumnName = "name", LogicalType = "string" },
            new() { Id = "303", ConfigTableId = "3", ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "304", ConfigTableId = "3", ColumnName = "reference_code", LogicalType = "string" }
        ]);
        catalog.ConfigPages.Add(new() { Id = "103", ConfigTableId = "3", YzProjectId = "100", YzAdminTypeId = "70", WhereSql = "yz_project_id=@current_yz_project_id" });
        catalog.ConfigPageColumns.Add(new() { Id = "10302", ConfigPageId = "103", ConfigColumnId = "302", IsShow = 1 });
        catalog.ConfigPages.Add(new() { Id = "104", ConfigTableId = "1", YzProjectId = "100", YzAdminTypeId = "70", WhereSql = "yz_project_id=@current_yz_project_id" });
        var originalName = catalog.ConfigColumns.Single(column => column.ConfigTableId == "1" && column.ColumnName == "name");
        catalog.ConfigPageColumns.Add(new() { Id = "10402", ConfigPageId = "104", ConfigColumnId = originalName.Id, IsShow = 1 });
        var overlay = new Dictionary<string, string> { ["pageId"] = pageId };
        if (explicitField.Length > 0) overlay["optionDetailField"] = explicitField;
        catalog.ConfigPageColumns.Single(setting => setting.Id == "114").Extra["controlDetail"] =
            JsonSerializer.SerializeToElement(JsonSerializer.Serialize(overlay));

        var model = GenerationModel.Create(catalog, "Example.ListPageDictionary");
        var owner = model.Tables.Single(table => table.Source.Id == "2");
        var page = owner.Pages.Single();
        var published = Assert.Single(RelationCompilation.ForPage(model, page), relation => relation.SourceColumn.Source.Id == "24");
        Assert.Equal(pageId, published.TargetPage.Source.Id);
        Assert.Equal(field, published.OptionDetail?.Column.Source.ColumnName);
        Assert.Equal(pageId == "104", published.OptionDetail?.InFilter == true);
        var detail = OriginalUniappDetailRenderer.Render(model, owner, page, []);
        Assert.Equal(field is not null, detail.Contains("show-option-detail"));
    }

    /// <summary>原无主键功能表可把虚拟表单字段交给业务按钮，外表负责提供真实候选。</summary>
    private static MetadataCatalog Catalog()
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigColumns.Where(column=>column.LogicalType=="id").ToList().ForEach(column=>column.LogicalType="int64");
        catalog.ConfigTables[0].YzProjectId = catalog.YzProjectId;
        catalog.ConfigTables.Add(new() { Id="2", Name="汇总表单", TableName="summary_form", YzProjectId="100", IsFunctionTable=1 });
        catalog.YzAdminTypes.Add(new() { Id="70", Name="业务后台", YzProjectId="100" });
        catalog.ConfigPages[0].YzProjectId="100";
        catalog.ConfigPages[0].YzAdminTypeId="70";
        catalog.ConfigPages[0].Extra["type"]=JsonSerializer.SerializeToElement(2);
        catalog.ConfigPages[0].WhereSql+=" AND name <> '停用'";
        catalog.ConfigPages.Add(new() { Id="102", Name="汇总表单", ConfigTableId="2", YzProjectId="100", YzAdminTypeId="70", IsCopy=1, WhereSql="yz_project_id=@current_yz_project_id" });
        catalog.ConfigColumns.Add(new() { Id="23", ConfigTableId="2", ColumnName="title", Name="标题", DefaultValue="业务汇总", IsVirtualColumn=1,
            Extra=new() { ["isAutoPostBack"]=JsonSerializer.SerializeToElement(1) } });
        catalog.ConfigColumns.Add(new() { Id="24", ConfigTableId="2", ColumnName="customer_id", Name="客户", LogicalType="int64",
            ControlKind="List", ControlDetail="""{"tableId":"1","table":"customer","nameField":"name"}""" });
        catalog.ConfigColumns.Add(new() { Id="25", ConfigTableId="2", ColumnName="customer_ids", Name="多选客户",
            LogicalType="string", ColumnLength="max", ControlKind="MultiSelectPage", LinkConfigTableId="1", IsVirtualColumn=1,
            ControlDetail="""{"pageId":"101","nameField":"name","buttonText":"选择"}""" });
        catalog.ConfigColumns.Add(new() { Id="26", ConfigTableId="2", ColumnName="approved_ids", Name="复选客户",
            LogicalType="string", ColumnLength="max", ControlKind="MultiCheckBoxDatabase", LinkConfigTableId="1", IsVirtualColumn=1,
            ControlDetail="""{"pageId":"101","nameField":"name","whereSql":"remark = @formParameters.summaryForm.title"}""",
            Extra=new() { ["isAutoPostBackQuery"]=JsonSerializer.SerializeToElement(1) } });
        catalog.ConfigColumns.Add(new() { Id="37", ConfigTableId="2", ColumnName="attachments", Name="附件",
            LogicalType="string", ColumnLength="max", ControlKind="FileLibrary", IsVirtualColumn=1,
            ControlDetail="""{"accessMode":"PROTECTED","maxCount":3,"maxSizeMb":5,"extensions":["txt"]}""" });
        catalog.ConfigPageColumns.Add(new() { Id="117", ConfigPageId="102", ConfigColumnId="37", IsEdit=1 });
        catalog.ConfigPageColumns.Add(new() { Id="116", ConfigPageId="102", ConfigColumnId="26", IsEdit=1 });
        catalog.ConfigPageColumns.Add(new() { Id="115", ConfigPageId="102", ConfigColumnId="25", IsEdit=1 });
        catalog.ConfigPageColumns.Add(new() { Id="113", ConfigPageId="102", ConfigColumnId="23", IsEdit=1, IsRequired=1 });
        catalog.ConfigPageColumns.Add(new() { Id="114", ConfigPageId="102", ConfigColumnId="24", IsEdit=1 });
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new { id="63", configPageId="102", configTableId="2", yzProjectId="100",
            name="汇总", place="Edit", actionType=1, sql="/admin/custom/report/preview", visibleScheme="Normal", saveOption="Save", isNeedConfirm=1 }));
        catalog.ConfigMenus.Add(new() { Id="82", Name="汇总表单", YzProjectId="100", YzAdminTypeId="70", Kind="GENERATED_PAGE", ConfigPageId="102", IsShowCount=1 });
        return catalog;
    }

    /// <summary>共享范围冲突和错误字段映射在打包前报告。</summary>
    [Theory]
    [InlineData("shared")]
    [InlineData("alias")]
    public void Function_form_cascade_rejects_conflicting_scopes_or_aliases(string kind)
    {
        var catalog=WithCascades(Catalog());
        var branch=catalog.ConfigColumns.Single(column=>column.Id=="28");
        branch.ControlDetail=kind=="shared"
            ?branch.ControlDetail.Replace("\"parentField\":\"country_id\"","\"parentField\":\"country_id\",\"nameField\":\"alt_name\"",StringComparison.Ordinal)
            :branch.ControlDetail.Replace("\"parentField\":\"country_id\"","\"parentField\":\"country_id\",\"idPropertyName\":\"title\"",StringComparison.Ordinal);
        var error=Assert.Throws<InvalidOperationException>(()=>new ApplicationPackager().Create(catalog,output,"Example.FunctionForm",SourceRoot()));
        Assert.Contains(kind=="shared"?"共享级联的上级路径":"属性映射",error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>同一原功能表包含固定自树和共享国家地区的长短跨表路径，所有槽位留在表单。</summary>
    private static MetadataCatalog WithCascades(MetadataCatalog catalog)
    {
        foreach(var (id,name,page,parent,parentTable,mode) in new (string,string,string,string?,string,int)[]
        {
            ("3","function_tree_node","201","parent_node_id","3",1),
            ("4","function_country","301",null,"",1),
            ("5","function_area","401","country_id","4",0),
            ("6","function_place","501","area_id","5",1)
        })
        {
            catalog.ConfigTables.Add(new(){Id=id,TableName=name,Name=name,YzProjectId="100",IsRongyu=mode});
            catalog.ConfigPages.Add(new(){Id=page,ConfigTableId=id,Name=name,YzProjectId="100",YzAdminTypeId="70",WhereSql="yz_project_id=@current_yz_project_id"});
            catalog.ConfigColumns.AddRange([
                new(){Id=id+"01",ConfigTableId=id,ColumnName="id",LogicalType="int64",IsDbNotNull=1},
                new(){Id=id+"02",ConfigTableId=id,ColumnName="name",YzProjectId="100"},
                new(){Id=id+"03",ConfigTableId=id,ColumnName="yz_project_id",LogicalType="int64"},
                new(){Id=id+"04",ConfigTableId=id,ColumnName="delete_no",LogicalType="datetime"},
                new(){Id=id+"05",ConfigTableId=id,ColumnName="alt_name",YzProjectId="100"}]);
            catalog.ConfigPageColumns.AddRange([
                new(){Id=page+"02",ConfigPageId=page,ConfigColumnId=id+"02",IsShow=1},
                new(){Id=page+"05",ConfigPageId=page,ConfigColumnId=id+"05",IsShow=1}]);
            if(parent is null)continue;
            catalog.ConfigColumns.Add(new(){Id=id+"06",ConfigTableId=id,ColumnName=parent,LogicalType="int64",LinkConfigTableId=parentTable});
            catalog.ConfigPageColumns.Add(new(){Id=page+"06",ConfigPageId=page,ConfigColumnId=id+"06",IsShow=1});
        }
        var country=new{key="country",table="function_country",columnPrefix="country"};
        var area=new{key="area",table="function_area",columnPrefix="area",parentField="country_id"};
        var place=new{key="place",table="function_place",columnPrefix="place",parentField="area_id"};
        catalog.ConfigColumns.AddRange([
            new(){Id="27",ConfigTableId="2",ColumnName="tree_node_id",LogicalType="int64",LinkConfigTableId="3",IsVirtualColumn=1,
                ControlKind="CascadeTree",DefaultValue="9007199254740993",ControlDetail=
                """{"sourceMode":"selfTree","selfTree":{"table":"function_tree_node","parentField":"parent_node_id","nameField":"name"}}"""},
            new(){Id="28",ConfigTableId="2",ColumnName="area_id",LogicalType="int64",LinkConfigTableId="5",IsVirtualColumn=1,
                ControlKind="CascadeTree",ControlDetail=JsonSerializer.Serialize(new{sourceMode="crossTable",levels=new object[]{country,area}})},
            new(){Id="29",ConfigTableId="2",ColumnName="place_id",LogicalType="string",LinkConfigTableId="6",IsVirtualColumn=1,
                ControlKind="CascadeTree",ControlDetail=JsonSerializer.Serialize(new{sourceMode="crossTable",levels=new object[]{country,area,place}})}]);
        foreach(var id in new[]{"27","28","29"})
            catalog.ConfigPageColumns.Add(new(){Id="102"+id,ConfigPageId="102",ConfigColumnId=id,IsEdit=1});
        return catalog;
    }

    private static string SourceRoot([CallerFilePath] string file = "") =>
        Environment.GetEnvironmentVariable("METARILL_PACKAGE_SOURCE_ROOT") ??
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../.."));

    /// <summary>只回收本测试创建的独占工作目录。</summary>
    public void Dispose() { if (Directory.Exists(output)) Directory.Delete(output,true); }
}
