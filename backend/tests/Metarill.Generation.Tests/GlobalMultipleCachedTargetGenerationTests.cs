using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>原多选和真实数据库复选共用全局缓存名称，生成、维护、自动名称和原Vue必须闭合。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GlobalMultipleCachedTargetGenerationTests
{
    /// <summary>R0/R1与显式/自动名称不能省略候选、原200/5000预算、维护节点或文件字段。</summary>
    [Theory][InlineData(0,false)][InlineData(0,true)][InlineData(1,false)][InlineData(1,true)]
    public void Both_array_controls_have_one_complete_model_and_maintenance(int mode,bool automatic)
    {
        var c=Catalog(mode,automatic);var before=JsonSerializer.Serialize(c);var model=GenerationModel.Create(c,"Example.GlobalMultipleCachedTarget");Assert.Empty(GenerationCapabilityAudit.Collect(model));var table=model.Tables.Single(x=>x.Source.Id=="3");var page=table.Pages.Single(x=>x.Source.Id=="30");
        var multi=Assert.Single(MultiSelectCompilation.ForPage(model,table,page));Assert.Equal("14",multi.Name.Source.Id);Assert.Equal("10",multi.TargetPage.Source.Id);Assert.Equal("global_source_global_target_names",multi.Names!.Source.ColumnName);
        var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,page));Assert.Equal("14",checkbox.Name.Source.Id);
        Assert.NotNull(checkbox.Names);
        Assert.Equal("selected_global_source_global_target_names",checkbox.Names.Source.ColumnName);Assert.DoesNotContain(checkbox.Names,page.Writable);Assert.Contains(page.Writable,x=>x.Source.Id=="39");
        var maintenance=MixedRelationPropagationCompilation.ForModel(model);Assert.Contains("global_target_name",maintenance.MixedSourceColumns["global_source"]);Assert.DoesNotContain("cached_consumer",maintenance.MixedSourceColumns.Keys);
        // 数组副本由原物理传播队列唯一处理；中间缓存改名事件再经同一协调器转发，不能把它误算成混合标量节点。
        var bindings=RelationPropagationCompilation.Bindings(model).Where(binding=>binding.Source.Source.Id=="3").ToArray();Assert.Equal(mode==1?2:0,bindings.Length);if(mode==1)Assert.Equal(new[]{"global_source_global_target_names","selected_global_source_global_target_names"},bindings.Select(binding=>binding.Cache.Source.ColumnName).Order(StringComparer.Ordinal));
        if(mode==1)
        {
            var plans=(System.Collections.IEnumerable)maintenance.GetType().GetProperty("Plans",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(maintenance)!;
            var entry=Assert.Single(plans.Cast<object>(),item=>item.GetType().GetProperty("Key")!.GetValue(item)!.ToString()=="3");var plan=entry.GetType().GetProperty("Value")!.GetValue(entry)!;Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));var multiples=(System.Collections.IEnumerable)plan.GetType().GetProperty("Multiples")!.GetValue(plan)!;Assert.Equal(2,multiples.Cast<object>().Count());
        }
        Assert.Equal(before,JsonSerializer.Serialize(c));
    }
    /// <summary>标量缓存沿原多选和复选编译服务，覆盖 R0 读取和 R1 显式／自动物理数组。</summary>
    [Theory]
    [InlineData(0, false, "int32")]
    [InlineData(0, true, "int64")]
    [InlineData(1, false, "int64")]
    [InlineData(1, true, "int32")]
    [InlineData(0, false, "bool")]
    [InlineData(0, true, "decimal")]
    [InlineData(1, false, "double")]
    [InlineData(1, true, "date")]
    [InlineData(0, false, "datetime")]
    [InlineData(1, true, "time")]
    public async Task Typed_cache_targets_drive_both_array_controls(int mode, bool automatic, string type)
    {
        var catalog = Catalog(mode,automatic);
        foreach (var column in catalog.ConfigColumns.Where(column => column.Id is "14" or "22"))
            column.LogicalType = type;
        catalog.ConfigPageColumns.Single(field => field.Id == "3034").Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigColumnId is "35" or "40"))
            field.Extra.Remove("isSearch");

        const string application = "Example.GlobalMultipleIntegerCache";
        var model = GenerationModel.Create(catalog,application);
        var owner = model.Tables.Single(table => table.Source.Id == "3");
        var page = Assert.Single(owner.Pages);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var multi = Assert.Single(MultiSelectCompilation.ForPage(model,owner,page));
        var checkbox = Assert.Single(DatabaseCheckboxCompilation.ForPage(model,owner,page));
        Assert.True(multi.TypedLabel);
        Assert.Equal("10",checkbox.GlobalPage!.Source.Id);
        Assert.Equal(type,checkbox.Name.Source.LogicalType);
        Assert.Equal(mode == 1 ? SelectionNameFilterKind.JsonArrayAnyLike : SelectionNameFilterKind.JoinedJsonArrayAnyLike,
            Assert.Single(SelectionNameFilterCompilation.ForPage(model,owner,page).Bindings).Kind);
        var maintenance = MixedRelationPropagationCompilation.ForModel(model);
        Assert.Equal(new[] { "global_target_name" }, maintenance.MixedSourceColumns["global_source"]);
        Assert.Equal(mode == 1 ? 2 : 0, RelationPropagationCompilation.Bindings(model).Count(binding => binding.Source.Source.Id == "3"));

        var boundary = Path.Combine(Path.GetTempPath(),"metarill-global-array-integer-cache");
        var directory = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,application);
            var service = await File.ReadAllTextAsync(Path.Combine(output,"Services/CachedConsumerService.g.cs"));
            Assert.Contains("ImportMulti30_34Async",service);
            Assert.Contains("ImportCheckbox30_38Async",service);
            Assert.Contains("CheckboxGlobalCondition30_38",service);
            Assert.Contains("row.GlobalTargetName==key",service);
            if(type is "int32" or "int64")Assert.Contains("?.ToString(CultureInfo.InvariantCulture)",service);
            else
            {
                Assert.Contains($"MultiValueLabel.Parse(\"{type}\"",service);
                Assert.Contains($"MultiValueLabel.Text(\"{type}\"",service);
                var controller=Assert.Single(Directory.GetFiles(Path.Combine(output,"Controllers"),"GlobalSourcePage10Controller.g.cs"));
                Assert.Contains($"item[\"globalTargetName\"] = MultiValueLabel.Text(\"{type}\"",await File.ReadAllTextAsync(controller));
            }
            Assert.Contains("Export30Async",service);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var generated = assembly.GetType(application + ".Generated.Services.CachedConsumerService",throwOnError:true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(generated.TypeHandle);
        }
        finally
        {
            if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }

    /// <summary>四个完整包独立严格构建，重复更新保护手写代码，并执行真实原复选与多选Vue。</summary>
    [Theory][InlineData(0,false)][InlineData(0,true)][InlineData(1,false)][InlineData(1,true)][InlineData(1,true,"bool")]
    public async Task Full_applications_build_preserve_partial_and_original_array_interactions(int mode,bool automatic,string type="string")
    {
        var root=NonRedundantApplicationFixture.Root();var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-multiple-cached-target");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");var c=Catalog(mode,automatic);
        foreach(var column in c.ConfigColumns.Where(column=>column.Id is "14" or "22"))column.LogicalType=type;
        try
        {
            new ApplicationPackager().Create(c,output,"Example.GlobalMultipleCachedTarget",root);var hand=Path.Combine(output,"backend/generated/Services/CachedConsumerService.cs");await File.WriteAllTextAsync(hand,"namespace Example.GlobalMultipleCachedTarget.Generated.Services;\npublic partial class CachedConsumerService { /// <summary>重复生成保护手写业务。</summary>\npublic string PreservedBusinessRule()=>\"原手写扩展\"; }\n");var saved=await File.ReadAllBytesAsync(hand);
            var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(c,candidate,"Example.GlobalMultipleCachedTarget",root);var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(saved,await File.ReadAllBytesAsync(hand));var repeat=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.Equal("unchanged",updater.Apply(repeat,repeat.PlanSha256).Status);
            var start=NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??"dotnet",output);foreach(var arg in new[]{"build","backend/Application.Host/Application.Host.csproj","-c","Release","-warnaserror","--verbosity","quiet","--disable-build-servers"})start.ArgumentList.Add(arg);await NonRedundantApplicationFixture.RunAsync(start);
            var node=NonRedundantApplicationFixture.Start("node",output);node.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"GlobalMultipleCachedTargetVueProbe.mjs"));node.ArgumentList.Add(output);node.ArgumentList.Add(type);await NonRedundantApplicationFixture.RunAsync(node);
            foreach(var component in new[]{"uni_modules/uni-data-checkbox/components/uni-data-checkbox/uni-data-checkbox.vue","common/yzp_runtime/originalSelectionPageMixin.js"})Assert.Equal(File.ReadAllBytes(Path.Combine(root,"frontend/metarill_uni_admin",component)),File.ReadAllBytes(Path.Combine(output,"frontend",component)));
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>任意名称/页面覆盖、缺缓存或未证明全局终点不能靠新nameField取得完整包。</summary>
    [Theory][InlineData("producerProject")][InlineData("privateTerminal")][InlineData("badPath")][InlineData("overrideName")][InlineData("overridePage")][InlineData("credential")][InlineData("nonGlobal")][InlineData("file")]
    public void Invalid_cached_array_model_rejects_before_staging(string kind)
    {
        var c=Catalog(1,false);var checkbox=c.ConfigColumns.Single(x=>x.Id=="38");var cache=c.ConfigColumns.Single(x=>x.Id=="14");
        if(kind=="producerProject")c.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",YzProjectId="100",ColumnName="yz_project_id",LogicalType="int64"});if(kind=="privateTerminal")c.ConfigTables.Single(x=>x.Id=="2").Extra.Clear();if(kind=="badPath")cache.Extra["columnFullName"]=JsonSerializer.SerializeToElement("unknown.name");if(kind=="overrideName")c.ConfigPageColumns.Single(x=>x.ConfigColumnId=="38").Extra["controlDetail"]=JsonSerializer.SerializeToElement(checkbox.ControlDetail.Replace("global_target_name","status",StringComparison.Ordinal));if(kind=="overridePage")c.ConfigPageColumns.Single(x=>x.ConfigColumnId=="34").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"pageId\":\"20\"}");if(kind=="credential")checkbox.ControlDetail=checkbox.ControlDetail.Replace("global_target_name","password",StringComparison.Ordinal);if(kind=="nonGlobal")c.ConfigTables.Single(x=>x.Id=="1").Extra.Clear();if(kind=="file")cache.ControlKind="FileLibrary";
        var output=Path.Combine(Path.GetTempPath(),"metarill-global-multiple-cached-invalid",Guid.NewGuid().ToString("N"));Assert.ThrowsAny<Exception>(()=>new ApplicationPackager().Create(c,output,"Example.InvalidGlobalMultipleCached",NonRedundantApplicationFixture.Root()));Assert.False(Directory.Exists(output));
    }
    /// <summary>新JSON名称可使用已发布全局物理字符串；不能因缓存能力而强迫普通字典带Join标记。</summary>
    [Theory][InlineData(0,false)][InlineData(0,true)][InlineData(1,false)][InlineData(1,true)]
    public void Explicit_global_physical_label_keeps_array_name_ownership(int mode,bool automatic)
    {
        var c=PhysicalLabelCatalog(mode,automatic);var model=GenerationModel.Create(c,"Example.GlobalPhysicalLabel");Assert.Empty(GenerationCapabilityAudit.Collect(model));var table=model.Tables.Single(x=>x.Source.Id=="3");var page=table.Pages.Single(x=>x.Source.Id=="30");var multi=Assert.Single(MultiSelectCompilation.ForPage(model,table,page));var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,table,page));
        Assert.NotNull(checkbox.Names);
        Assert.Equal("16",multi.Name.Source.Id);Assert.Equal("16",checkbox.Name.Source.Id);Assert.Equal("global_source_captions",multi.Names!.Source.ColumnName);Assert.Equal("selected_global_source_captions",checkbox.Names.Source.ColumnName);
    }
    /// <summary>原多选的普通文本名称在生成程序集重建后仍使用字典页的固定范围。</summary>
    [Theory]
    [InlineData(0,0)]
    [InlineData(0,1)]
    [InlineData(1,0)]
    [InlineData(1,1)]
    [InlineData(0,0,true)]
    [InlineData(1,0,true)]
    public Task Published_global_multiselect_text_keeps_fixed_dictionary_status(int mode,int targetStorage,bool derivedName=false)=>
        VerifyPublishedGlobalMultiselect(mode,targetStorage,derivedName,null);

    /// <summary>原多选的固定字典候选与字典自身业务分开查询，复用原 Excel 和名称维护合同。</summary>
    [Theory]
    [InlineData(0,"int64")]
    [InlineData(0,"string")]
    [InlineData(1,"int64")]
    [InlineData(1,"string")]
    public Task Stored_global_multiselect_fixed_dictionary_uses_published_candidate_range(int mode,string projectType)=>
        VerifyPublishedGlobalMultiselect(mode,1,false,projectType);

    /// <summary>原详情多选引用无条件字典时，候选面向已发布字典，业务页沿用实际项目。</summary>
    [Theory]
    [InlineData(0,"int64")]
    [InlineData(0,"string")]
    [InlineData(1,"int64")]
    [InlineData(1,"string")]
    public Task Stored_global_multiselect_without_conditions_uses_published_candidate_range(int mode,string projectType)=>
        VerifyPublishedGlobalMultiselect(mode,1,false,projectType,unfiltered:true);
    /// <summary>全局声明的业务表按行项目隔离，仍可使用只配置固定条件或无条件的全局字典。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(0,"string",false)]
    [InlineData(1,"int64",false)]
    [InlineData(1,"string",false)]
    [InlineData(0,"int64",true)]
    [InlineData(0,"string",true)]
    [InlineData(1,"int64",true)]
    [InlineData(1,"string",true)]
    public Task Global_business_multiselect_uses_published_global_dictionary(int mode,string projectType,bool unfiltered)=>
        VerifyPublishedGlobalMultiselect(mode,1,false,projectType,unfiltered:unfiltered,globalSource:true);

    /// <summary>原多选必须执行字典页明确声明的当前项目约束，即使该页没有账号条件。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(0,"string",true)]
    [InlineData(1,"int64",true)]
    [InlineData(1,"string",false)]
    public Task Global_business_multiselect_uses_explicit_project_dictionary(int mode,string projectType,bool constants)=>
        VerifyPublishedGlobalMultiselect(mode,1,false,projectType,unfiltered:!constants,globalSource:true,projectScoped:true);

    /// <summary>实际非冗余字典按当前项目返回原多选候选及名称。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(0,"string",true)]
    [InlineData(1,"int64",true)]
    [InlineData(1,"string",false)]
    public Task Global_business_multiselect_uses_nonredundant_project_dictionary(int mode,string projectType,bool constants)=>
        VerifyPublishedGlobalMultiselect(mode,0,false,projectType,unfiltered:!constants,globalSource:true,projectScoped:true);

    /// <summary>非冗余全局多选字典在同一页限定项目及账号归属。</summary>
    [Theory]
    [InlineData(0,"int64",false,"store_id")]
    [InlineData(0,"string",true,"merchant_id")]
    [InlineData(1,"int64",true,"merchant_id")]
    [InlineData(1,"string",false,"store_id")]
    public Task Global_business_multiselect_uses_project_and_account_dictionary(int mode,string projectType,bool constants,string accountField)=>
        VerifyPublishedGlobalMultiselect(mode,0,false,projectType,unfiltered:!constants,globalSource:true,projectScoped:true,accountField:accountField);

    /// <summary>验证冗余全局多选字典同时执行当前项目、认证归属和固定条件。</summary>
    [Theory]
    [InlineData(0,"int64",false,"store_id")]
    [InlineData(0,"string",true,"merchant_id")]
    [InlineData(1,"int64",true,"merchant_id")]
    [InlineData(1,"string",false,"store_id")]
    public Task Global_business_multiselect_uses_stored_project_and_account_dictionary(int mode,string projectType,bool constants,string accountField)=>
        VerifyPublishedGlobalMultiselect(mode,1,false,projectType,unfiltered:!constants,globalSource:true,projectScoped:true,accountField:accountField);

    /// <summary>全局业务记录仍按项目隔离，账号限定的全局字典不需要项目相同。</summary>
    [Theory]
    [InlineData(0,"int64",false,"store_id")]
    [InlineData(0,"string",true,"merchant_id")]
    [InlineData(1,"int64",true,"merchant_id")]
    [InlineData(1,"string",false,"store_id")]
    public Task Global_business_multiselect_uses_account_only_dictionary(int mode,string projectType,bool constants,string accountField)=>
        VerifyPublishedGlobalMultiselect(mode,0,false,projectType,unfiltered:!constants,globalSource:true,accountField:accountField);

    /// <summary>固定或无条件的实际非冗余字典可供全局业务表使用，业务记录仍按项目隔离。</summary>
    [Theory]
    [InlineData(0,"int64",true)]
    [InlineData(0,"string",false)]
    [InlineData(1,"int64",false)]
    [InlineData(1,"string",true)]
    public Task Global_business_multiselect_uses_nonredundant_static_dictionary(int mode,string projectType,bool unfiltered)=>
        VerifyPublishedGlobalMultiselect(mode,0,false,projectType,unfiltered:unfiltered,globalSource:true);

    /// <summary>同一非冗余固定字典也可发布原单值联接的文本名。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(1,"string",true)]
    public Task Global_business_multiselect_uses_derived_static_dictionary(int mode,string projectType,bool unfiltered)=>
        VerifyPublishedGlobalMultiselect(mode,0,true,projectType,unfiltered:unfiltered,globalSource:true);

    /// <summary>原多选的来源行项目隔离、字典精确范围和 Excel 沿各自实际发布页执行。</summary>
    [Theory]
    [InlineData("int64",false,null,false)]
    [InlineData("string",true,"store_id",false)]
    [InlineData("string",false,null,true)]
    [InlineData("int64",false,null,false,true)]
    public Task Global_business_multiselect_uses_exact_nonredundant_dictionary(
        string projectType,bool projectScoped,string? accountField,bool alternateDictionary,bool unfiltered=false)=>
        VerifyPublishedGlobalMultiselect(0,0,alternateDictionary,projectType,unfiltered:unfiltered,globalSource:true,
            projectScoped:projectScoped,accountField:accountField,exact:true,alternateDictionary:alternateDictionary);

    /// <summary>无父参数的冗余精确多选沿实际字典页查询，业务页仍按记录项目隔离。</summary>
    [Theory]
    [InlineData("int64",false,false,false)]
    [InlineData("string",true,false,false)]
    [InlineData("int64",false,true,false)]
    [InlineData("string",false,false,true)]
    [InlineData("int64",false,false,false,false)]
    public Task Global_business_multiselect_uses_exact_stored_dictionary(
        string projectType,bool projectScoped,bool unfiltered,bool alternateDictionary,bool dictionaryProjectColumn=true)=>
        VerifyPublishedGlobalMultiselect(0,1,false,projectType,unfiltered:unfiltered,globalSource:true,
            projectScoped:projectScoped,exact:true,alternateDictionary:alternateDictionary,
            shortName:alternateDictionary?"short_caption":null,dictionaryProjectColumn:dictionaryProjectColumn);

    /// <summary>精确角色筛选与门店或商户条件相交，所有原多选入口沿实际发布页绑定两种范围。</summary>
    [Theory]
    [InlineData("int64","store_id",false,true,false)]
    [InlineData("string","merchant_id",true,true,false)]
    [InlineData("int64","merchant_id",false,false,false)]
    [InlineData("string","store_id",false,true,true)]
    public Task Global_business_multiselect_uses_exact_stored_account_dictionary(string projectType,string accountField,
        bool projectScoped,bool dictionaryProjectColumn,bool alternateDictionary)=>
        VerifyPublishedGlobalMultiselect(0,1,false,projectType,globalSource:true,projectScoped:projectScoped,
            accountField:accountField,exact:true,alternateDictionary:alternateDictionary,
            shortName:alternateDictionary?"short_caption":null,dictionaryProjectColumn:dictionaryProjectColumn);

    /// <summary>实际来源页可独立选择已发布的简称，原名称数组及精确选择范围保持。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    [InlineData(true,true,true)]
    public Task Global_exact_multiselect_uses_each_source_page_display(bool globalSource,bool alternateDictionary,bool derivedShortName)=>
        VerifyPublishedGlobalMultiselect(0,0,false,"string",globalSource:globalSource,exact:true,
            alternateDictionary:alternateDictionary,shortName:derivedShortName?"global_target_name":"short_caption");

    /// <summary>持久化全称及简称共用原 ID 和字典范围，保存、改名传播与回填维护两列。</summary>
    [Theory]
    [InlineData(1,false,false)]
    [InlineData(1,true,false)]
    [InlineData(1,true,false,true)]
    [InlineData(0,true,true)]
    [InlineData(1,true,false,true,true)]
    public Task Stored_multiselect_keeps_each_published_name_cache(int targetStorage,bool globalSource,bool derivedShortName,
        bool projectScoped=false,bool legacyNameCase=false)=>
        VerifyPublishedGlobalMultiselect(1,targetStorage,false,"string",globalSource:globalSource,
            projectScoped:projectScoped,shortName:derivedShortName?"global_target_name":"short_caption",legacyNameCase:legacyNameCase);

    /// <summary>两个名称副本均使用该条业务行的账号归属，跨页换名后不能放宽。</summary>
    [Theory]
    [InlineData(1,true,"store_id")]
    [InlineData(0,false,"store_id")]
    [InlineData(0,true,"merchant_id")]
    public Task Stored_multiselect_name_caches_use_physical_account_scope(int targetStorage,bool projectScoped,string accountField)=>
        VerifyPublishedGlobalMultiselect(1,targetStorage,false,"string",globalSource:true,projectScoped:projectScoped,
            accountField:accountField,shortName:"short_caption");

    /// <summary>原多选与复选一样允许实际发布字典用物理标量或简称显示已选记录。</summary>
    [Theory]
    [InlineData(0,1,"int64","int64",null,false)]
    [InlineData(0,0,"string","date","store_id",true)]
    [InlineData(1,1,"string","time","merchant_id",false)]
    [InlineData(1,0,"int64","decimal",null,true)]
    public Task Published_global_multiselect_keeps_scalar_and_text_display(int mode,int targetStorage,string projectType,
        string labelType,string? accountField,bool exact)=>
        VerifyPublishedGlobalMultiselect(mode,targetStorage,false,projectType,globalSource:true,projectScoped:accountField is not null,
            accountField:accountField,exact:exact,shortName:"short_caption",labelType:labelType);

    /// <summary>无父级精确字典按请求授权选择，持久化的两份名称按业务行归属传播和回填。</summary>
    [Theory]
    [InlineData("int64",false,null,true)]
    [InlineData("string",true,null,true)]
    [InlineData("int64",false,"store_id",false)]
    [InlineData("string",true,"merchant_id",true)]
    public Task Stored_multiselect_name_caches_use_exact_stored_dictionary(string projectType,bool projectScoped,
        string? accountField,bool dictionaryProjectColumn)=>
        VerifyPublishedGlobalMultiselect(1,1,false,projectType,globalSource:true,projectScoped:projectScoped,
            accountField:accountField,exact:true,shortName:"short_caption",dictionaryProjectColumn:dictionaryProjectColumn);

    /// <summary>普通项目的原多选独立执行来源行项目和实际精确字典页的范围。</summary>
    [Theory]
    [InlineData(0,"int64",false,null,false,true)]
    [InlineData(0,"string",true,"store_id",true,true)]
    [InlineData(1,"int64",false,null,false,true)]
    [InlineData(1,"string",true,null,false,true)]
    [InlineData(1,"int64",false,"merchant_id",false,false)]
    public Task Project_multiselect_uses_exact_stored_dictionary(int mode,string projectType,bool projectScoped,
        string? accountField,bool alternateDictionary,bool dictionaryProjectColumn)=>
        VerifyPublishedGlobalMultiselect(mode,1,false,projectType,projectScoped:projectScoped,accountField:accountField,
            exact:true,alternateDictionary:alternateDictionary,shortName:"short_caption",dictionaryProjectColumn:dictionaryProjectColumn);

    /// <summary>非冗余精确字典在原多选锁读与持久名称重算中使用同一实际发布页。</summary>
    [Theory]
    [InlineData("int64",false,null,false,true,false,true)]
    [InlineData("int64",false,null,true,true,false,true)]
    [InlineData("string",true,null,false,true,false,true)]
    [InlineData("int64",false,"store_id",false,false,false,true)]
    [InlineData("string",true,"merchant_id",false,true,true,true)]
    [InlineData("int64",false,null,false,true,false,false)]
    public Task Stored_multiselect_name_caches_use_exact_nonredundant_dictionary(string projectType,bool projectScoped,
        string? accountField,bool unfiltered,bool dictionaryProjectColumn,bool derivedShortName,bool globalSource)=>
        VerifyPublishedGlobalMultiselect(1,0,false,projectType,unfiltered:unfiltered,globalSource:globalSource,
            projectScoped:projectScoped,accountField:accountField,exact:true,
            shortName:derivedShortName?"global_target_name":"short_caption",dictionaryProjectColumn:dictionaryProjectColumn);

    /// <summary>从实际生成程序集核对名称、关联选档、项目隔离和数据维护计划。</summary>
    private static async Task VerifyPublishedGlobalMultiselect(int mode,int targetStorage,bool derivedName,string? projectType,
        bool unfiltered=false,bool globalSource=false,bool projectScoped=false,string? accountField=null,
        bool exact=false,bool alternateDictionary=false,string? shortName=null,bool dictionaryProjectColumn=true,
        string? labelType=null,bool legacyNameCase=false)
    {
        const string application="Example.GlobalTextDictionary";
        var names=derivedName?"global_source_global_target_names":"global_source_captions";
        var catalog=derivedName?GlobalMultipleDerivedTargetGenerationTests.Catalog(mode,false,"string"):PhysicalLabelCatalog(mode,false);
        catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=targetStorage;
        if(labelType is not null)
            catalog.ConfigColumns.Single(column=>column.ConfigTableId=="1"&&column.ColumnName=="caption").LogicalType=labelType;
        // 同一固定字典由原多选使用。独立复选不参与此样本，以免其发布逻辑替多选保留页面。
        catalog.ConfigColumns.RemoveAll(column=>column.Id is "38" or "40");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "38" or "40");
        var dictionary=catalog.ConfigPages.Single(page=>page.Id=="10");
        dictionary.WhereSql=unfiltered?"":"status=17";
        if(projectScoped)dictionary.WhereSql=WithCurrentProject(dictionary.WhereSql);
        var hasDerivedLabel=derivedName||shortName=="global_target_name";
        if(projectType is not null)ConfigureStoredGlobalDictionary(catalog,projectType,hasDerivedLabel);
        if(targetStorage==0&&(globalSource||exact)&&!hasDerivedLabel)MakeProjectDictionaryNonRedundant(catalog);
        if(exact&&targetStorage==1)
        {
            // 精确字典的样本只保留物理标量，不借旧夹具的全局单值名称副本证明来源。
            catalog.ConfigColumns.RemoveAll(column=>column.Id is "13" or "14");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "13" or "14");
        }
        if(!dictionaryProjectColumn)
        {
            catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="1"&&column.ColumnName=="yz_project_id");
            catalog.ConfigPages.Single(page=>page.Id=="12").WhereSql="status=17";
        }
        if(exact)
        {
            dictionary.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("scope_code");
            catalog.ConfigColumns.Add(new(){Id="109",ConfigTableId="1",YzProjectId="100",ColumnName="scope_code",LogicalType="string"});
            foreach(var admin in catalog.YzAdminTypes)
                admin.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
            if(alternateDictionary)
            {
                // 首列覆盖来源页选用另一发布页，保留同一表级显示字段和数组存储。
                var alternate=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(dictionary))!;
                alternate.Id="14";
                alternate.WhereSql="status=18";
                if(targetStorage==1)
                {
                    alternate.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("alternate_scope_code");
                    catalog.ConfigColumns.Add(new(){Id="110",ConfigTableId="1",YzProjectId="100",
                        ColumnName="alternate_scope_code",LogicalType="string"});
                }
                catalog.ConfigPages.Add(alternate);
                foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="10").ToArray())
                {
                    var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                    copy.Id="14"+copy.ConfigColumnId;
                    copy.ConfigPageId="14";
                    catalog.ConfigPageColumns.Add(copy);
                }
                catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="31"&&field.ConfigColumnId=="34")
                    .Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"pageId":"14"}""");
            }
        }
        if(shortName is not null)
        {
            if(shortName=="short_caption")
                catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",YzProjectId="100",ColumnName=shortName,LogicalType="string"});
            var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="1"&&column.ColumnName==shortName);
            if(alternateDictionary)catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="10"&&field.ConfigColumnId==label.Id);
            var labelPage=alternateDictionary?"14":"10";
            if(!catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==labelPage&&field.ConfigColumnId==label.Id))
                catalog.ConfigPageColumns.Add(new(){Id="14019",ConfigPageId=labelPage,ConfigColumnId=label.Id,
                    YzProjectId="100",IsShow=1});
            var control=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="31"&&field.ConfigColumnId=="34");
            control.Extra["controlDetail"]=JsonSerializer.SerializeToElement(new{pageId=labelPage,
                nameField=legacyNameCase?shortName.ToUpperInvariant():shortName});
            if(legacyNameCase)
            {
                var field=catalog.ConfigColumns.Single(column=>column.Id=="34");
                var settings=JsonSerializer.Deserialize<Dictionary<string,string>>(field.ControlDetail)!;
                settings["nameField"]=settings["nameField"].ToUpperInvariant();
                field.ControlDetail=JsonSerializer.Serialize(settings);
            }
            // 原多选名称筛选与直接筛选同一联接列使用同一个请求键。
            catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="31"&&field.ConfigColumnId=="35")
                .Extra.Remove("isSearch");
            control.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
            if(mode==1)
            {
                var cacheName="global_source_"+shortName+"s";
                catalog.ConfigColumns.Add(new(){Id="41",ConfigTableId="3",YzProjectId="100",ColumnName=cacheName,
                    LogicalType="string",ColumnLength="max",Extra=new()
                    {
                        ["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                        ["columnFullName"]=JsonSerializer.SerializeToElement("global_source."+shortName)
                    }});
                catalog.ConfigPageColumns.Add(new(){Id="3141",ConfigPageId="31",ConfigColumnId="41",YzProjectId="100",IsShow=1});
            }
            var generatedModel=GenerationModel.Create(catalog,application);
            Assert.Empty(GenerationCapabilityAudit.Collect(generatedModel));
        }
        if(globalSource)
        {
            catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.Single(column=>column.Id=="32").LogicalType=projectType!;
            // 页面未配置项目条件时，行项目隔离仍须从业务表归属和有效多选关系自动生成。
            foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="3"))
                page.WhereSql="";
        }
        if(accountField is not null)
        {
            ConfigureDictionaryAccountScope(catalog,accountField);
            if(exact&&targetStorage==1&&alternateDictionary)
                catalog.ConfigPages.Single(page=>page.Id=="14").WhereSql+=" AND "+accountField+"=@current_"+accountField;
        }
        if(globalSource||accountField is not null)
            Assert.Empty(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,application)));
        if(derivedName&&!unfiltered)
        {
            var source=catalog.ConfigColumns.Single(column=>column.Id=="34");
            source.ControlDetail=source.ControlDetail.Insert(1,"\"whereSql\":\"status = 17\",");
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-text-dictionary");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,application);
            var serviceCode=await File.ReadAllTextAsync(Path.Combine(output,"Services/CachedConsumerService.g.cs"));
            var fixedLookup=projectScoped||accountField is not null||
                exact&&(mode==0&&(shortName is null||globalSource)||mode==1&&targetStorage==0);
            Assert.Contains("ImportMulti30_34Async",serviceCode);
            if(fixedLookup)
                Assert.Contains("MultiDerivedPlan30_34",serviceCode);
            else if(exact)
                Assert.Contains("""ResolveExactDataManage("10", "list", "real_name")""",serviceCode);
            else
                Assert.Equal(!unfiltered,serviceCode.Contains("MultiPageCondition30_34",StringComparison.Ordinal));
            Assert.Contains("Export30Async",serviceCode);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if(projectType is not null)
            {
                var model=GenerationModel.Create(catalog,application);
                var target=model.Tables.Single(table=>table.Source.Id=="1");
                if(targetStorage==1&&!exact)
                    Assert.NotNull(FixedPageQueryCompilation.ManagedGlobalProject(target));
                else if(targetStorage==0)
                    Assert.Equal(dictionaryProjectColumn,NonRedundantReadCompilation.HasGlobalRowProject(target));
                Assert.Empty(GenerationCapabilityAudit.Collect(model));
                Assert.Contains("ImportMulti31_34Async",serviceCode);
                if(fixedLookup||exact&&mode==0)
                    Assert.Contains("MultiDerivedPlan31_34",serviceCode);
                else
                    Assert.Equal(!unfiltered,serviceCode.Contains("MultiPageCondition31_34",StringComparison.Ordinal));
                Assert.Contains("Export31Async",serviceCode);
                if(globalSource&&mode==1)
                {
                    var consumer=model.Tables.Single(table=>table.Source.Id=="3");
                    Assert.NotNull(FixedPageQueryCompilation.ManagedGlobalProject(consumer));
                    Assert.Contains("不能修改来源记录项目归属",serviceCode);
                }
                var targetCode=await File.ReadAllTextAsync(Path.Combine(output,"Services/GlobalSourceService.g.cs"));
                using var session=new DatabaseSession(new()
                {
                    Provider="mysql",ExpectedDatabase="offline",
                    ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"
                });
                var actor=DictionaryActor(catalog,accountField);
                var auth=exact&&targetStorage==1?new StoredExactDictionaryAuthorization(actor):null;
                var sql=NonRedundantGeneratedReadTests.CreateDictionarySql(assembly,application,"GlobalSource",session,auth);
                if(mode==1&&(globalSource||exact))
                {
                    var business=NonRedundantGeneratedReadTests.CreateDictionarySql(assembly,application,"CachedConsumer",session);
                    Assert.Contains("yz_project_id",business("Scope30",[actor,null]));
                    Assert.Contains("yz_project_id",business("Scope31",[actor,null]));
                }
                if(targetStorage==0)
                {
                    // 实际原多选分页和已选回读共用独立候选，普通详情仍按业务行查询。
                    var targetService=assembly.GetType(application+".Generated.Services.GlobalSourceService",true)!;
                    var candidate=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(targetService.GetField(
                        "CandidateReadPlan10",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                    candidate=BindDictionaryAccount(candidate,catalog,accountField);
                    var query=candidate.GetType().GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(candidate)!;
                    var scope=Assert.IsType<string>(query.GetType().GetProperty("Scope",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(query));
                    Assert.Equal(projectScoped,scope.Contains("`yz_project_id`=@project_scope_"+(projectType=="string"?"text":"number"),StringComparison.Ordinal));
                    Assert.Equal(!unfiltered,scope.Contains("`status`",StringComparison.Ordinal));
                    if(accountField is not null)Assert.Contains("`"+accountField+"`",scope);
                    Assert.Contains(accountField is null?"CandidateReadPlan10":"CandidateReadPlan10.BindAccount(actor)",targetCode);
                    if(exact)
                    {
                        Assert.Contains("""ResolveExactDataManage("10", authorizationOperation, "real_name")""",targetCode);
                        Assert.Contains("scope_code",targetCode);
                    }
                }
                else
                {
                    var list=sql("Query10",[new PageRequest(),actor]);
                    Assert.Equal(projectScoped,list.Contains("yz_project_id",StringComparison.Ordinal));
                    Assert.Equal(!unfiltered,list.Contains("status",StringComparison.Ordinal));
                    Assert.Contains("delete_no",list);
                    var selected=sql("Query10",[new PageRequest{SelectedIds=["9007199254740993"]},actor]);
                    Assert.Contains("`id`",selected);
                    Assert.Equal(!unfiltered,selected.Contains("status",StringComparison.Ordinal));
                    Assert.Equal(projectScoped,selected.Contains("yz_project_id",StringComparison.Ordinal));
                    if(!exact)
                    {
                        Assert.Contains("yz_project_id",sql("Scope10",[actor,null]));
                        if(!projectScoped)
                        {
                            Assert.Contains("yz_project_id",sql("Query10",[new PageRequest(),actor,false]));
                            Assert.Contains("Query10(request, actor, candidateRows: false)",targetCode);
                        }
                        foreach(var page in new[]{"11","12","13"})
                            Assert.Contains("yz_project_id",sql("Query"+page,[new PageRequest(),actor]));
                    }
                    Assert.Contains("Query10(request, actor).CountAsync",targetCode);
                    Assert.Contains("Query10(new PageRequest { ParentId = request.ParentId, SelectedIds",targetCode);
                    if(exact)
                    {
                        Assert.Contains("scope_code",list);
                        Assert.Contains("scope_code",selected);
                        if(accountField is not null)
                        {
                            Assert.Contains("`"+accountField+"`",list);
                            Assert.Contains("`"+accountField+"`",selected);
                            var missing=DictionaryActor(catalog,null);
                            var restricted=NonRedundantGeneratedReadTests.CreateDictionarySql(assembly,application,"GlobalSource",
                                session,new StoredExactDictionaryAuthorization(missing));
                            var error=Assert.Throws<TargetInvocationException>(()=>restricted("Query10",[new PageRequest(),missing]));
                            Assert.IsType<UnauthorizedAccessException>(error.InnerException);
                        }
                        Assert.Equal(projectScoped,sql("Scope10",[actor,null]).Contains("yz_project_id",StringComparison.Ordinal));
                        Assert.NotNull(auth);
                        Assert.Contains(("10","list"),auth.Resolutions);
                        Assert.Contains(("10","detail"),auth.Resolutions);
                        if(alternateDictionary)
                        {
                            var alternate=sql("Query14",[new PageRequest{SelectedIds=["9007199254740993"]},actor]);
                            Assert.Contains("`alternate_scope_code`",alternate);
                            Assert.DoesNotContain("`scope_code`",alternate);
                            if(accountField is not null)Assert.Contains("`"+accountField+"`",alternate);
                            Assert.Contains("""new("alternate_scope_code", FixedReadComparison.In,""",serviceCode);
                            Assert.Contains(("14","list"),auth.Resolutions);
                        }
                    }
                }
                var plan=FixedPageQueryCompilation.For(target,target.Pages.Single(page=>page.Source.Id=="10"));
                Assert.True(FixedPageQueryCompilation.TryProveSelection(model.Catalog,plan,new("10","caption","选择",dictionary.WhereSql,""),out _));
                Assert.Equal(projectScoped,FixedPageQueryCompilation.TryProveSelection(model.Catalog,plan,new("10","caption","选择",
                    "yz_project_id=@current_yz_project_id",""),out _));
                if(exact&&targetStorage==1&&accountField is not null)
                {
                    // 已认证变量只允许该用途的物理列，不能转作任意字典字段的条件。
                    var original=dictionary.WhereSql;
                    try
                    {
                        dictionary.WhereSql=original+" AND status=@current_"+accountField;
                        Assert.Throws<NotSupportedException>(()=>GlobalCrossTableTarget.ExactPageParent(catalog,target.Source,dictionary));
                    }
                    finally{dictionary.WhereSql=original;}
                }
                var full=Path.Combine(directory,"application");
                var package=new ApplicationPackager().Create(catalog,full,application,NonRedundantApplicationFixture.Root());
                Assert.Equal(ApplicationPackageMode.FullApplication,package.Mode);
                if(exact||shortName is not null)
                    foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(full,operation);
            }
            const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
            object read;
            if(mode==0)
            {
                var service=assembly.GetType(application+".Generated.Services.CachedConsumerService",true)!;
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField("ReadPlan30",
                    BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                plan=BindDictionaryAccount(plan,catalog,accountField);
                read=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                var filters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                    read.GetType().GetProperty("ArrayNamePredicates",hidden)!.GetValue(read));
                Assert.Equal(!unfiltered,filters[names].Contains("multi_value.`status`",StringComparison.Ordinal));
            }
            else
            {
                var generated=assembly.GetType(application+".Generated.GeneratedRelationMaintenance",true)!;
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                    generated.GetProperty("Catalog")!.GetValue(null));
                var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                    maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
                var plan=plans["3"]!;
                Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
                if(derivedName||projectScoped||accountField is not null||exact&&targetStorage==0)
                {
                    Assert.Contains(names,maintenance.MixedSourceColumns["cached_consumer"]);
                    Assert.Contains("global_source",maintenance.MixedTargets);
                }
                else
                {
                    var propagation=maintenance.GetType().GetProperty("Propagation",hidden)!.GetValue(maintenance)!;
                    var bindings=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                        propagation.GetType().GetProperty("Bindings",hidden)!.GetValue(propagation)).Cast<object>();
                    var binding=Assert.Single(bindings,item=>Equals(names,item.GetType().GetProperty("Cache")!.GetValue(item)));
                    if(globalSource)
                    {
                        var consumer=binding.GetType().GetProperty("Source")!.GetValue(binding)!;
                        var target=binding.GetType().GetProperty("Target")!.GetValue(binding)!;
                        Assert.Equal(projectType,consumer.GetType().GetProperty("ProjectType")!.GetValue(consumer));
                        Assert.Equal("",target.GetType().GetProperty("ProjectType")!.GetValue(target));
                        var declaration=assembly.GetType(application+".Generated.GeneratedRelationMutation",true)!;
                        Assert.IsType<Metarill.Data.Relations.RelationMutationPlan>(
                            declaration.GetField("Plan",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                    }
                    var condition=binding.GetType().GetProperty("PublishedCondition")!.GetValue(binding);
                    if(unfiltered)Assert.Null(condition);
                    else Assert.Equal("status=17",condition?.GetType().GetProperty("Definition")!.GetValue(condition));
                }
            }
            if(globalSource||exact)
            {
                var scope=Assert.IsType<string>(read.GetType().GetProperty("Scope",hidden)!.GetValue(read));
                Assert.Contains("`yz_project_id`",scope);
                var projectPredicate="multi_value.`yz_project_id`=@project_scope_"+(projectType=="string"?"text":"number");
                Assert.Equal(projectScoped,CheckboxNameExpression(read,names).Contains(projectPredicate,StringComparison.Ordinal));
                if(globalSource)
                {
                    var service=assembly.GetType(application+".Generated.Services.CachedConsumerService",true)!;
                    var validate=service.GetMethod("ValidateActor",BindingFlags.Static|BindingFlags.NonPublic)!;
                    var otherProject=new RuntimeActor(7,"合成账号",false,"999999","9");
                    Assert.IsType<UnauthorizedAccessException>(
                        Assert.Throws<TargetInvocationException>(()=>validate.Invoke(null,[otherProject])).InnerException);
                }
            }
            if(fixedLookup)
            {
                var service=assembly.GetType(application+".Generated.Services.CachedConsumerService",true)!;
                var lookup=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField("MultiDerivedPlan30_34",
                    BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                lookup=BindDictionaryAccount(lookup,catalog,accountField);
                var compiled=lookup.GetType().GetProperty("MySql",hidden)!.GetValue(lookup)!;
                var scope=Assert.IsType<string>(compiled.GetType().GetProperty("Scope",hidden)!.GetValue(compiled));
                Assert.Equal(projectScoped,scope.Contains("`yz_project_id`=@project_scope_",StringComparison.Ordinal));
                if(exact)Assert.Contains("""ResolveExactDataManage("10", "list", "real_name")""",serviceCode);
                if(alternateDictionary)
                {
                    Assert.Contains("""ResolveExactDataManage("14", "list", "real_name")""",serviceCode);
                    foreach(var field in new[]{"ReadPlan31","MultiDerivedPlan31_34"})
                    {
                        var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                            service.GetField(field,BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                        plan=BindDictionaryAccount(plan,catalog,accountField);
                        var actual=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan)!;
                        var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                            actual.GetType().GetProperty("Constants",hidden)!.GetValue(actual));
                        Assert.Contains(18,parameters.Values);
                        Assert.DoesNotContain(17,parameters.Values);
                    }
                }
            }
            if(shortName is not null&&mode==0)
            {
                var service=assembly.GetType(application+".Generated.Services.CachedConsumerService",true)!;
                var defaultRead=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField("ReadPlan30",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var alternateRead=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField("ReadPlan31",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                var original=defaultRead.GetType().GetProperty("MySql",hidden)!.GetValue(defaultRead)!;
                var alternate=alternateRead.GetType().GetProperty("MySql",hidden)!.GetValue(alternateRead)!;
                Assert.Contains("multi_value.`caption`",CheckboxNameExpression(original,names));
                var labelSql=shortName=="short_caption"?"multi_value.`short_caption`":"`global_target`";
                Assert.Contains(labelSql,CheckboxNameExpression(alternate,names));
                Assert.DoesNotContain("multi_value.`caption`",CheckboxNameExpression(alternate,names));
                var predicates=Assert.IsAssignableFrom<IReadOnlyDictionary<string,string>>(
                    alternate.GetType().GetProperty("ArrayNamePredicates",hidden)!.GetValue(alternate));
                Assert.Contains(labelSql,predicates[names]);
                if(fixedLookup||exact)
                {
                    var lookup=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                        service.GetField("MultiDerivedPlan31_34",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                    Assert.Contains(shortName,lookup.OutputTypes.Keys);
                    if(accountField is not null)
                        _=BindDictionaryAccount(lookup,catalog,accountField);
                    Assert.Contains("new(\""+shortName+"\",FixedReadComparison.Equal",serviceCode);
                }
                else
                {
                    // Excel 优先按字节匹配当前页的物理显示列，再使用同一范围的旧排序规则。
                    Assert.Contains("TextCascadeTreeSql.Match(NameScope(),session,"+
                        JsonSerializer.Serialize(shortName)+",\"mt_excel_label_31_34\",[name]).OrderBy(row=>row.Id).ForUpdate().Limit(2)",serviceCode);
                    Assert.Contains("if(matches.Count==0)matches=await NameScope().Where(row=>row."+
                        GenerationModel.Pascal(shortName)+"==name).OrderBy(row=>row.Id).ForUpdate().Limit(2)",serviceCode);
                }
                var detail=await File.ReadAllTextAsync(Path.Combine(output,"frontend/pages/yzp/cached_consumer-detail-31.vue"));
                Assert.Contains(shortName=="short_caption"?"selected-name-field=\"shortCaption\"":"selected-name-field=\"globalTargetName\"",detail);
                Assert.Contains("selectedNames=\"entity.globalSourceCaptions\"",detail);
                // 移除实际页的投影，即使其它发布页可见也必须拒绝。
                var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="1"&&column.ColumnName==shortName);
                var dictionaryPage=alternateDictionary?"14":"10";
                catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId==dictionaryPage&&field.ConfigColumnId==label.Id);
                var owner=catalog.ConfigTables.Single(table=>table.Id=="3");
                var relation=catalog.ConfigColumns.Single(column=>column.Id=="34");
                var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="31");
                var rejected=Assert.Throws<NotSupportedException>(()=>
                    GlobalMultipleRelationTarget.RequirePage(catalog,owner,relation,
                        catalog.ConfigTables.Single(table=>table.Id=="1"),sourcePage));
                Assert.Contains("未在实际字典页发布",rejected.Message);
            }
            if(shortName is not null&&mode==1)
            {
                var cacheName="global_source_"+shortName+"s";
                var cacheProperty=GenerationModel.Pascal(cacheName);
                var labelSql=shortName=="short_caption"?"multi_value.`short_caption`":"`global_target`";
                var cacheSql=CheckboxNameExpression(read,cacheName);
                Assert.Contains(labelSql,cacheSql);
                AssertDictionaryNameAccountScope(cacheSql,mode,accountField);
                if(exact)Assert.DoesNotContain("`scope_code`",cacheSql);
                Assert.Contains("entity."+cacheProperty+" = JsonSerializer.Serialize",serviceCode);
                Assert.Contains("entity.GlobalSourceCaptions = JsonSerializer.Serialize",serviceCode);
                Assert.Contains("ImportMulti31_34Async",serviceCode);
                Assert.Contains("Export31Async",serviceCode);
                var declaration=assembly.GetType(application+".Generated.GeneratedRelationMaintenance",true)!;
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(declaration.GetProperty("Catalog")!.GetValue(null));
                if(shortName=="global_target_name"||projectScoped||accountField is not null||exact&&targetStorage==0)
                    Assert.Contains(cacheName,maintenance.MixedSourceColumns["cached_consumer"]);
                else
                {
                    var propagation=maintenance.GetType().GetProperty("Propagation",hidden)!.GetValue(maintenance)!;
                    var bindings=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                        propagation.GetType().GetProperty("Bindings",hidden)!.GetValue(propagation)).Cast<object>();
                    Assert.Contains(bindings,binding=>Equals(cacheName,binding.GetType().GetProperty("Cache")!.GetValue(binding)));
                }
                var detail=await File.ReadAllTextAsync(Path.Combine(output,"frontend/pages/yzp/cached_consumer-detail-31.vue"));
                Assert.Contains("selectedNames=\"entity."+GenerationModel.Camel(cacheName)+"\"",detail);
                var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="1"&&column.ColumnName==shortName);
                var owner=catalog.ConfigTables.Single(table=>table.Id=="3");
                var target=catalog.ConfigTables.Single(table=>table.Id=="1");
                var relation=catalog.ConfigColumns.Single(column=>column.Id=="34");
                var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="31");
                // 目标简称须在缓存实际字典页发布，不能借其它字典页的同名字段。
                var labelField=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="10"&&field.ConfigColumnId==label.Id);
                catalog.ConfigPageColumns.Remove(labelField);
                try
                {
                    Assert.Contains("未在实际字典页发布",Assert.Throws<NotSupportedException>(()=>
                        GlobalMultipleRelationTarget.RequireCachedName(catalog,owner,relation,target,label,sourcePage)).Message);
                }
                finally{catalog.ConfigPageColumns.Add(labelField);}
            }
            var expression=CheckboxNameExpression(read,names);
            Assert.Equal(!unfiltered,expression.Contains("multi_value.`status`",StringComparison.Ordinal));
            AssertDictionaryNameAccountScope(expression,mode,accountField);
            if(mode==1&&exact)Assert.DoesNotContain("`scope_code`",expression);
            if(mode==1&&accountField is not null)AssertDictionaryCacheWithoutOwnershipIsRejected(catalog,application,"34");
            var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                read.GetType().GetProperty("Constants",hidden)!.GetValue(read));
            Assert.Equal(!unfiltered,constants.Values.Contains(17));
            if(!globalSource&&unfiltered&&mode==0&&projectType=="int64")VerifyUnfilteredMultiselectPublication(catalog,application);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>字典本身也可维护按项目存储的行；额外页面检验独立项目条件和两种原 Excel 入口。</summary>
    private static void ConfigureStoredGlobalDictionary(MetadataCatalog catalog,string projectType,bool derivedName=false)
    {
        catalog.ConfigColumns.Add(new()
        {
            Id="17",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName="yz_project_id",LogicalType=projectType
        });
        if(!derivedName)catalog.ConfigColumns.Single(column=>column.Id=="13").ControlKind="SelectPage";
        foreach(var (id,type,where) in new[]
        {
            ("11",0,""),
            ("12",2,"status=17 AND yz_project_id=@current_yz_project_id"),
            ("13",2,"")
        })
        {
            catalog.ConfigPages.Add(new()
            {
                Id=id,ConfigTableId="1",YzAdminTypeId="9",YzProjectId=catalog.YzProjectId,WhereSql=where,IsSave=1,
                Extra=new(){{"type",JsonSerializer.SerializeToElement(type)}}
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id=id+"16",ConfigPageId=id,ConfigColumnId=derivedName?"14":"16",YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=derivedName?0:1
            });
        }
        catalog.ConfigColumns.Single(column=>column.Id=="36").SortNo=-10;
        catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="30"&&field.ConfigColumnId=="36").SortNo=-10;
        var overwrite=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(catalog.ConfigPages.Single(page=>page.Id=="30")))!;
        overwrite.Id="31";
        overwrite.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        overwrite.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        catalog.ConfigPages.Add(overwrite);
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="30").ToArray())
        {
            var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            copy.Id="31"+field.ConfigColumnId;
            copy.ConfigPageId="31";
            catalog.ConfigPageColumns.Add(copy);
        }
    }

    /// <summary>真实详情引用才能发布无条件候选，账号项目限制和错误目标均不得放宽范围。</summary>
    private static void VerifyUnfilteredMultiselectPublication(MetadataCatalog catalog,string application)
    {
        var reference=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="30"&&field.ConfigColumnId=="34");
        reference.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"whereSql":"yz_project_id=@current_yz_project_id"}""");
        Assert.False(Published());
        reference.Extra.Remove("controlDetail");
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId=="34"))field.IsEdit=0;
        Assert.False(Published());

        catalog.ConfigTables.Add(new()
        {
            Id="4",TableName="cached_consumer_form",YzProjectId=catalog.YzProjectId,IsFunctionTable=1
        });
        catalog.ConfigPages.Add(new(){Id="40",ConfigTableId="4",YzAdminTypeId="9",YzProjectId=catalog.YzProjectId});
        var selector=new ColumnMetadata
        {
            Id="41",ConfigTableId="4",YzProjectId=catalog.YzProjectId,ColumnName="review_ids",LogicalType="string",
            IsVirtualColumn=1,ControlKind="MultiSelectPage",ControlDetail="""{"pageId":"10","nameField":"caption"}"""
        };
        catalog.ConfigColumns.Add(selector);
        catalog.ConfigPageColumns.Add(new()
        {
            Id="4041",ConfigPageId="40",ConfigColumnId="41",YzProjectId=catalog.YzProjectId,IsEdit=1
        });
        Assert.True(Published());
        selector.LinkConfigTableId="2";
        Assert.False(Published());

        bool Published()
        {
            var model=GenerationModel.Create(catalog,application);
            var dictionary=model.Tables.Single(table=>table.Source.Id=="1");
            return FixedPageQueryCompilation.UsesStoredGlobalSelectionRows(model.Catalog,dictionary,
                dictionary.Pages.Single(page=>page.Source.Id=="10"));
        }
    }
    /// <summary>实际全局账号字典的全称和简称按同一类型化条件回填，真实范围差异仍拒绝。</summary>
    [Theory]
    [InlineData("true",false)]
    [InlineData("true",true)]
    [InlineData("false",false)]
    [InlineData("false",true)]
    public Task Stored_global_checkbox_name_caches_share_typed_conditions(string overlayValue,bool published)=>
        Checkbox_with_stored_global_account_dictionary(1,true,alternate:true,
            typedOverlay:overlayValue,publishedCondition:published);

    /// <summary>实际复选候选页可以是普通字典页，账号归属、搜索、Excel 和持久名称用同一发布条件。</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1, false)]
    [InlineData(0, true, true)]
    [InlineData(0, false, true)]
    [InlineData(1, true, true)]
    [InlineData(1, false, true)]
    [InlineData(0, true, false, true)]
    [InlineData(0, false, true, true)]
    [InlineData(1, false, false, true)]
    [InlineData(1, true, true, true)]
    [InlineData(1, false, false, true, true)]
    [InlineData(1, true, true, true, true)]
    [InlineData(0, true, false, true, false, true)]
    [InlineData(0, false, true, true, false, true)]
    [InlineData(1, false, false, true, false, true)]
    [InlineData(1, true, true, true, false, true)]
    public async Task Checkbox_with_stored_global_account_dictionary(int mode,bool explicitPage,bool globalSource=false,bool alternate=false,
        bool projectBound=false,bool pageProject=false,string? typedOverlay=null,bool publishedCondition=false)
    {
        var catalog = PhysicalLabelCatalog(mode,false);
        if(globalSource)
            catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigColumns.RemoveAll(column => column.Id is "34" or "35");
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId is "34" or "35");
        if(projectBound||pageProject)
        {
            // 项目过滤样本是物理字典，去掉基类夹具从另一字典派生的下拉缓存。
            catalog.ConfigColumns.RemoveAll(column=>column.Id is "13" or "14");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "13" or "14");
            var relation=catalog.ConfigColumns.Single(column=>column.Id=="38");
            if(projectBound)
                relation.ControlDetail=relation.ControlDetail.Insert(1,"\"whereSql\":\"yz_project_id=@current_yz_project_id\",");
            catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",YzProjectId="100",ColumnName="yz_project_id",
                LogicalType=globalSource?"string":"int64"});
        }
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "10");
        dictionary.Extra.Remove("type");
        dictionary.WhereSql = "status=1 AND store_id=@current_store_id";
        if(pageProject)dictionary.WhereSql+=" AND yz_project_id=@current_yz_project_id";
        if(typedOverlay is not null)
        {
            catalog.ConfigColumns.Add(new(){Id="119",ConfigTableId="1",YzProjectId="100",ColumnName="release_enabled",LogicalType="bool"});
            if(publishedCondition)dictionary.WhereSql+=" AND release_enabled=1";
            else
            {
                var relation=catalog.ConfigColumns.Single(column=>column.Id=="38");
                var detail=System.Text.Json.Nodes.JsonNode.Parse(relation.ControlDetail)!.AsObject();
                detail["whereSql"]="release_enabled=1";
                relation.ControlDetail=detail.ToJsonString();
            }
        }
        var business = catalog.ConfigPages.Single(page => page.Id == "30");
        business.WhereSql += " AND store_id=@current_store_id";
        if(!explicitPage)
        {
            var source=catalog.ConfigColumns.Single(column=>column.Id=="38");
            source.ControlDetail=source.ControlDetail.Replace("\"pageId\":\"10\",","",StringComparison.Ordinal);
            source.Extra.Remove("linkConfigPageId");
            Assert.Empty(DatabaseCheckboxDefinition.Parse(source.ControlDetail).PageId);
            // 覆盖模式按表级首列匹配。先放可比较的业务名称，再导入复选数组。
            catalog.ConfigColumns.Single(column=>column.Id=="36").SortNo=-10;
            catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="36").SortNo=-10;
            business.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            business.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        }
        catalog.ConfigColumns.AddRange([
            new() { Id="17", ConfigTableId="1", YzProjectId="100", ColumnName="store_id", LogicalType="int64" },
            new() { Id="37", ConfigTableId="3", YzProjectId="100", ColumnName="store_id", LogicalType="int64" }
        ]);
        if(alternate)
        {
            catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",YzProjectId="100",ColumnName="short_caption",
                Name="简称",LogicalType="string",ColumnLength="100"});
            catalog.ConfigPageColumns.Add(new(){Id="1018",ConfigColumnId="18",ConfigPageId="10",YzProjectId="100",IsShow=1,IsEdit=0});
            var pageWithShortName=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(business))!;
            pageWithShortName.Id="31";
            catalog.ConfigPages.Add(pageWithShortName);
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="30").ToArray())
            {
                var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                copy.Id="31"+field.ConfigColumnId;
                copy.ConfigPageId="31";
                if(copy.ConfigColumnId=="38")
                    copy.Extra["controlDetail"]=typedOverlay is null
                        ?JsonSerializer.SerializeToElement("""{"nameField":"short_caption"}""")
                        :JsonSerializer.SerializeToElement(new {nameField="short_caption",whereSql="release_enabled="+typedOverlay});
                if(mode==1&&copy.ConfigColumnId=="40")continue;
                catalog.ConfigPageColumns.Add(copy);
            }
            if(mode==1)
            {
                catalog.ConfigColumns.Add(new(){Id="41",ConfigTableId="3",YzProjectId="100",ColumnName="selected_global_source_short_captions",
                    LogicalType="string",ColumnLength="max",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                        ["columnFullName"]=JsonSerializer.SerializeToElement("selected_global_source.short_caption")}});
                catalog.ConfigPageColumns.Add(new(){Id="3141",ConfigPageId="31",ConfigColumnId="41",YzProjectId="100",IsShow=1});
            }
        }

        const string application = "Example.GlobalStoredCheckbox";
        var model = GenerationModel.Create(catalog,application);
        if(typedOverlay=="false")
        {
            Assert.Contains(GenerationCapabilityAudit.Collect(model),gap=>gap.PageId=="31"&&
                gap.Reason.Contains("页面必须沿用表级复选",StringComparison.Ordinal));
            return;
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var owner = model.Tables.Single(table => table.Source.Id == "3");
        var page = owner.Pages.Single(page=>page.Source.Id=="30");
        var checkbox = Assert.Single(DatabaseCheckboxCompilation.ForService(model,owner,page));
        Assert.Equal("10",checkbox.GlobalPage?.Source.Id);
        Assert.Equal("16",checkbox.Name.Source.Id);
        Assert.Contains(page.Searchable,column=>column.Source.Id=="40");
        Assert.False(checkbox.DerivedName);
        if(alternate)
        {
            var second=owner.Pages.Single(candidate=>candidate.Source.Id=="31");
            var label=Assert.Single(DatabaseCheckboxCompilation.ForService(model,owner,second));
            Assert.Equal("short_caption",label.Name.Source.ColumnName);
            Assert.Equal("10",label.GlobalPage?.Source.Id);

            // 简称必须在实际字典页发布，页面覆盖不能借用未公开的字段。
            var labelField=catalog.ConfigPageColumns.Single(field=>field.Id=="1018");
            labelField.IsShow=0;
            try
            {
                var rejected=Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog));
                Assert.Contains("实际目标页必须开放并证明显示字段",rejected.Message);
            }
            finally { labelField.IsShow=1; }
        }

        var boundary = Path.Combine(Path.GetTempPath(),"metarill-global-stored-checkbox");
        var directory = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,application);
            var service = await File.ReadAllTextAsync(Path.Combine(output,"Services/CachedConsumerService.g.cs"));
            Assert.Contains("CheckboxGlobalCondition30_38.BindAccount(actor)",service);
            Assert.Contains("CheckboxOptions30_38Async",service);
            Assert.Contains("ImportCheckbox30_38Async",service);
            Assert.Contains("Export30Async",service);
            if(projectBound||pageProject)
                Assert.Contains(globalSource?"query=query.Where(row=>row.YzProjectId==actor.ProjectId);":
                    "query=query.Where(row=>row.YzProjectId==long.Parse(actor.ProjectId,CultureInfo.InvariantCulture));",service);
            Assert.Contains(mode==0?"FixedReadComparison.JsonArrayAnyContains":"ApplyJsonArrayAnyLike",service);
            if(alternate)
            {
                Assert.Contains("CheckboxGlobalCondition31_38.BindAccount(actor)",service);
                Assert.Contains("CheckboxOptions31_38Async",service);
                Assert.Contains("ImportCheckbox31_38Async",service);
                Assert.Contains("Export31Async",service);
                if(mode==0)
                    Assert.Contains("row.ShortCaption==name",service);
                else
                {
                    Assert.Contains("entity.SelectedGlobalSourceCaptions=entity.SelectedGlobalSourceIds",service);
                    Assert.Contains("entity.SelectedGlobalSourceShortCaptions=entity.SelectedGlobalSourceIds",service);
                }
            }
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var generated = assembly.GetType(application+".Generated.Services.CachedConsumerService",throwOnError:true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(generated.TypeHandle);
            const BindingFlags hidden=BindingFlags.Static|BindingFlags.NonPublic;
            if(globalSource)
            {
                var wrongProject=new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,"999","9"){StoreId=9007199254740993L};
                var validate=generated.GetMethod("ValidateActor",hidden)!;
                Assert.IsType<UnauthorizedAccessException>(
                    Assert.Throws<TargetInvocationException>(()=>validate.Invoke(null,[wrongProject])).InnerException);
                if(mode==1)
                {
                    Assert.NotNull(FixedPageQueryCompilation.ManagedGlobalProject(owner));
                    Assert.Contains("entity.YzProjectId = ",service);
                    Assert.Contains("不能修改来源记录项目归属",service);
                }
            }
            if(mode==0)
            {
                var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(generated.GetField("ReadPlan30",hidden)!.GetValue(null));
                var actor=new Metarill.Core.Security.RuntimeActor(7,"合成账号",false,"100","9"){StoreId=9007199254740993L};
                Assert.True(read.RequiresAccount);
                var bound=read.BindAccount(actor);
                Assert.Equal("string",bound.OutputTypes["selected_global_source_captions"]);
                if(alternate)
                {
                    var second=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(generated.GetField("ReadPlan31",hidden)!.GetValue(null));
                    Assert.True(second.RequiresAccount);
                    var selected=second.BindAccount(actor);
                    var mysql=selected.GetType().GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(selected)!;
                    var expression=CheckboxNameExpression(mysql,"selected_global_source_captions");
                    Assert.Contains("`short_caption`",expression);
                    Assert.DoesNotContain("`caption`",expression);
                    if(pageProject)
                        Assert.Contains("multi_value.`yz_project_id`=@project_scope_"+(globalSource?"text":"number"),expression);
                }
                if(globalSource)
                {
                    Assert.Equal("string",bound.OutputTypes["attachments"]);
                    var mysql=bound.GetType().GetProperty("MySql",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(bound)!;
                    AssertOwnedScope(mysql);
                    var businessScope=business.WhereSql;
                    try
                    {
                        business.WhereSql="store_id=@current_store_id";
                        // 同页标量候选能够编译，只有业务数组和附件被候选用途拒绝。
                        Assert.Equal("string",Metarill.Data.Queries.NonRedundantReads.CompileGlobalCandidate(
                            catalog,owner.Source.Id,business.Id,["name"]).OutputTypes["name"]);
                        foreach(var column in new[]{"selected_global_source_ids","selected_global_source_captions","attachments"})
                            Assert.Throws<NotSupportedException>(()=>Metarill.Data.Queries.NonRedundantReads.CompileGlobalCandidate(
                                catalog,owner.Source.Id,business.Id,[column]));
                    }
                    finally { business.WhereSql=businessScope; }
                }
                Assert.Throws<UnauthorizedAccessException>(()=>read.BindAccount(actor with{StoreId=null}));
            }
            else
            {
                var maintenance=MixedRelationPropagationCompilation.ForModel(model);
                Assert.Contains("selected_global_source_captions",maintenance.MixedSourceColumns["cached_consumer"]);
                Assert.Contains("global_source",maintenance.MixedTargets);
                var scoped=RelationPropagationCompilation.DerivedBindings(model).Where(binding=>binding.Foreign.Source.Id=="38").ToArray();
                Assert.Equal(alternate?new[]{"caption","short_caption"}:new[]{"caption"},
                    scoped.Select(binding=>binding.Value.Source.ColumnName).Order(StringComparer.Ordinal));
                Assert.All(scoped,binding=>Assert.True(binding.Multiple));
                if(globalSource||alternate)
                {
                    var generatedMaintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                        assembly.GetType(application+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                    var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                        generatedMaintenance.GetType().GetProperty("Plans",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(generatedMaintenance));
                    var ownerPlan=plans[owner.Source.Id]!;
                    Assert.Null(ownerPlan.GetType().GetProperty("Error")!.GetValue(ownerPlan));
                    var read=ownerPlan.GetType().GetProperty("Read")!.GetValue(ownerPlan)!;
                    AssertOwnedScope(read);
                    if(alternate)
                    {
                        Assert.Contains("selected_global_source_short_captions",generatedMaintenance.MixedSourceColumns["cached_consumer"]);
                        var shortName=CheckboxNameExpression(read,"selected_global_source_short_captions");
                        var fullName=CheckboxNameExpression(read,"selected_global_source_captions");
                        Assert.Contains("`short_caption`",shortName);
                        Assert.Contains("`caption`",fullName);
                        if(typedOverlay is not null)
                        {
                            Assert.Contains("`release_enabled`",shortName);
                            Assert.Contains("`release_enabled`",fullName);
                        }
                        var projectPredicate="multi_value.`yz_project_id`=@project_scope_"+(globalSource?"text":"number");
                        Assert.Equal(projectBound||pageProject,shortName.Contains(projectPredicate,StringComparison.Ordinal));
                        Assert.Equal(projectBound||pageProject,fullName.Contains(projectPredicate,StringComparison.Ordinal));
                    }
                }

                business.WhereSql=business.WhereSql.Replace(" AND store_id=@current_store_id","",StringComparison.Ordinal);
                // 发布不得将账号的门店值当作所有持久来源行的门店。
                var missing=GenerationModel.Create(catalog,application);
                var error=Assert.Throws<InvalidOperationException>(()=>RelationPropagationCompilation.DerivedBindings(missing));
                Assert.Contains("物理账号归属",error.Message);
            }
        }
        finally
        {
            if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }

    /// <summary>全局业务复选的固定字典、实时名称及两份物理副本共用实际发布范围。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(0,"string",false)]
    [InlineData(1,"int64",false)]
    [InlineData(1,"string",false)]
    [InlineData(0,"int64",true)]
    [InlineData(0,"string",true)]
    [InlineData(1,"int64",true)]
    [InlineData(1,"string",true)]
    public Task Global_business_checkbox_uses_static_global_dictionary(int mode,string projectType,bool unfiltered)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,unfiltered);

    /// <summary>原数据库复选和两份名称副本使用字典页发布的当前项目范围。</summary>
    [Theory]
    [InlineData(0,"int64",true)]
    [InlineData(0,"string",false)]
    [InlineData(1,"int64",false)]
    [InlineData(1,"string",true)]
    public Task Global_business_checkbox_uses_explicit_project_dictionary(int mode,string projectType,bool constants)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,!constants,projectScoped:true);

    /// <summary>原数据库复选从非冗余字典发布页读取全称和简称，并保留当前项目约束。</summary>
    [Theory]
    [InlineData(0,"int64",true)]
    [InlineData(0,"string",false)]
    [InlineData(1,"int64",false)]
    [InlineData(1,"string",true)]
    public Task Global_business_checkbox_uses_nonredundant_project_dictionary(int mode,string projectType,bool constants)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,!constants,projectScoped:true,targetStorage:0);

    /// <summary>原数据库复选的项目和账号条件用于候选、实时名称及两份持久名称副本。</summary>
    [Theory]
    [InlineData(0,"int64",true,"merchant_id")]
    [InlineData(0,"string",false,"store_id")]
    [InlineData(1,"int64",false,"store_id")]
    [InlineData(1,"string",true,"merchant_id")]
    public Task Global_business_checkbox_uses_project_and_account_dictionary(int mode,string projectType,bool constants,string accountField)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,!constants,projectScoped:true,targetStorage:0,accountField:accountField);

    /// <summary>验证冗余全局复选字典的全称和简称使用同一项目及账号条件。</summary>
    [Theory]
    [InlineData(0,"int64",true,"merchant_id")]
    [InlineData(0,"string",false,"store_id")]
    [InlineData(1,"int64",false,"store_id")]
    [InlineData(1,"string",true,"merchant_id")]
    public Task Global_business_checkbox_uses_stored_project_and_account_dictionary(int mode,string projectType,bool constants,string accountField)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,!constants,projectScoped:true,targetStorage:1,accountField:accountField);

    /// <summary>复选从账号限定的全局字典读取全称和简称，不附加字典项目范围。</summary>
    [Theory]
    [InlineData(0,"int64",true,"merchant_id")]
    [InlineData(0,"string",false,"store_id")]
    [InlineData(1,"int64",false,"store_id")]
    [InlineData(1,"string",true,"merchant_id")]
    public Task Global_business_checkbox_uses_account_only_dictionary(int mode,string projectType,bool constants,string accountField)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,!constants,targetStorage:0,accountField:accountField);

    /// <summary>原复选可读取同一非冗余固定字典的全称和简称。</summary>
    [Theory]
    [InlineData(0,"int64",false)]
    [InlineData(0,"string",true)]
    [InlineData(1,"int64",true)]
    [InlineData(1,"string",false)]
    public Task Global_business_checkbox_uses_nonredundant_static_dictionary(int mode,string projectType,bool unfiltered)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,unfiltered,targetStorage:0);

    /// <summary>原复选将实际联接全称和同页物理简称用于回显及维护。</summary>
    [Theory]
    [InlineData(0,"string",true)]
    [InlineData(1,"int64",false)]
    public Task Global_business_checkbox_uses_derived_static_dictionary(int mode,string projectType,bool unfiltered)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,unfiltered,targetStorage:0,derivedName:true);

    /// <summary>带行项目的全局业务复选保留实际精确字典范围，字典项目和业务项目分别证明。</summary>
    [Theory]
    [InlineData("int64",0,false,null,false)]
    [InlineData("string",2,true,"store_id",false)]
    [InlineData("string",2,false,null,true)]
    [InlineData("int64",2,false,null,false,true)]
    public Task Global_business_checkbox_uses_exact_nonredundant_dictionary(string projectType,int exactType,
        bool projectScoped,string? accountField,bool derivedName,bool idLabel=false)=>
        VerifyGlobalBusinessCheckboxDictionary(0,projectType,false,projectScoped,targetStorage:0,accountField,derivedName,exactType,idLabel);

    /// <summary>无父级冗余精确字典用实际发布条件与角色校验复选，并沿原名称路径读写。</summary>
    [Theory]
    [InlineData(0,"int64",0,false,null)]
    [InlineData(0,"string",2,true,null)]
    [InlineData(0,"int64",0,false,"store_id")]
    [InlineData(1,"int64",2,false,null)]
    [InlineData(1,"string",0,true,null)]
    [InlineData(1,"string",2,true,"merchant_id")]
    public Task Global_business_checkbox_uses_exact_stored_dictionary(int mode,string projectType,int exactType,
        bool projectScoped,string? accountField)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,accountField:accountField,exactType:exactType);

    /// <summary>普通项目业务的来源行范围不能借用全局字典的候选范围。</summary>
    [Theory]
    [InlineData(0,"int64",0,false,null)]
    [InlineData(0,"string",2,true,null)]
    [InlineData(0,"int64",0,false,"store_id")]
    [InlineData(1,"int64",2,false,null)]
    [InlineData(1,"string",0,true,null)]
    [InlineData(1,"string",2,true,"merchant_id")]
    public Task Project_business_checkbox_uses_exact_stored_dictionary(int mode,string projectType,int exactType,
        bool projectScoped,string? accountField)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,accountField:accountField,exactType:exactType,globalSource:false);

    /// <summary>无父级精确字典叠加固定筛选和同行条件，回填按来源行的物理值执行。</summary>
    [Theory]
    [InlineData(0,"int64",0,false,null,true)]
    [InlineData(0,"string",2,true,"store_id",false)]
    [InlineData(1,"int64",0,false,null,true)]
    [InlineData(1,"string",2,true,null,false)]
    [InlineData(1,"int64",2,false,"store_id",false)]
    [InlineData(1,"string",0,true,"merchant_id",true)]
    public Task Stored_exact_checkbox_uses_additional_conditions(int mode,string projectType,int exactType,
        bool projectScoped,string? accountField,bool globalSource)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,accountField:accountField,
            exactType:exactType,globalSource:globalSource,additionalConditions:true);

    /// <summary>非冗余精确复选字典同时保留发布联接、角色、控件常量及同行比较。</summary>
    [Theory]
    [InlineData(0,"int64",0,false,null,true,false)]
    [InlineData(0,"string",2,true,"store_id",false,true)]
    [InlineData(1,"int64",0,false,null,true,true)]
    [InlineData(1,"string",2,true,"merchant_id",false,false)]
    public Task Nonredundant_exact_checkbox_uses_additional_conditions(int mode,string projectType,int exactType,
        bool projectScoped,string? accountField,bool globalSource,bool joinedCondition)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,targetStorage:0,accountField:accountField,
            derivedName:joinedCondition,exactType:exactType,globalSource:globalSource,joinedCondition:joinedCondition,additionalConditions:true);

    /// <summary>普通非冗余字典的固定、项目或账号条件与控件附加条件共用名称范围。</summary>
    [Theory]
    [InlineData(0,"int64",false,null,true,false)]
    [InlineData(0,"string",true,"store_id",false,false)]
    [InlineData(1,"int64",false,null,true,true)]
    [InlineData(1,"string",true,null,false,false)]
    [InlineData(1,"int64",false,"merchant_id",false,false)]
    [InlineData(1,"string",true,"store_id",true,false)]
    public Task Nonredundant_checkbox_uses_additional_conditions(int mode,string projectType,bool projectScoped,
        string? accountField,bool globalSource,bool joinedCondition)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,targetStorage:0,accountField:accountField,
            derivedName:joinedCondition,globalSource:globalSource,joinedCondition:joinedCondition,additionalConditions:true);

    /// <summary>全局复选按主键显示时，实际发布的联接、身份和同行条件仍限制候选及写入。</summary>
    [Theory]
    [InlineData(0,"int64",false,null,false)]
    [InlineData(0,"string",true,"store_id",true)]
    [InlineData(1,"int64",false,"merchant_id",false)]
    [InlineData(1,"string",true,null,true)]
    public Task Nonredundant_global_checkbox_id_display_keeps_join_scope(int mode,string projectType,bool projectScoped,
        string? accountField,bool globalSource)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,targetStorage:0,accountField:accountField,
            derivedName:true,idLabel:true,globalSource:globalSource,joinedCondition:true,additionalConditions:true);

    /// <summary>全局字典的数值和日期显示共用实际发布页的联接及持久来源范围。</summary>
    [Theory]
    [InlineData(0,"int64",false,null,false,"int64",false)]
    [InlineData(0,"string",true,"store_id",true,"date",true)]
    [InlineData(1,"int64",false,null,true,"decimal",false)]
    [InlineData(1,"string",true,"merchant_id",true,"time",true)]
    [InlineData(1,"int64",false,"store_id",false,"bool",true)]
    [InlineData(1,"string",true,null,false,"double",false)]
    public Task Nonredundant_global_checkbox_typed_display_keeps_join_scope(int mode,string projectType,bool projectScoped,
        string? accountField,bool globalSource,string labelType,bool joinedLabel)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,targetStorage:0,accountField:accountField,
            derivedName:true,globalSource:globalSource,joinedCondition:true,additionalConditions:true,labelType:labelType,joinedLabel:joinedLabel);

    /// <summary>无父级普通复选的两页显示共用同一实际字典和账号归属。</summary>
    [Theory]
    [InlineData(0,"int64",false,null,true,"int64")]
    [InlineData(1,"int64",false,null,true,"date")]
    [InlineData(1,"string",true,"merchant_id",false,"time")]
    public Task Nonredundant_global_checkbox_mixed_display_keeps_join_scope(int mode,string projectType,bool projectScoped,
        string? accountField,bool globalSource,string labelType)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,targetStorage:0,accountField:accountField,
            derivedName:true,globalSource:globalSource,joinedCondition:true,additionalConditions:true,
            labelType:labelType,joinedLabel:true,mixedNames:true);

    /// <summary>冗余全局字典的物理标量与简称沿同一发布页读取，缓存按行保留实际身份范围。</summary>
    [Theory]
    [InlineData(0,"int64",false,null,true,-1,"int64")]
    [InlineData(0,"string",true,"store_id",false,2,"date")]
    [InlineData(0,"int64",false,null,false,-1,"bool")]
    [InlineData(1,"int64",true,"merchant_id",true,-1,"time")]
    [InlineData(1,"string",true,"store_id",false,2,"decimal")]
    [InlineData(1,"string",false,null,false,-1,"datetime")]
    public Task Stored_global_checkbox_mixed_physical_display_keeps_published_scope(int mode,string projectType,
        bool projectScoped,string? accountField,bool globalSource,int exactType,string labelType)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,accountField:accountField,
            exactType:exactType,globalSource:globalSource,additionalConditions:true,labelType:labelType,mixedNames:true);

    /// <summary>无父级的非冗余全局字典以联接标量和文本简称显示时沿用实际精确角色。</summary>
    [Theory]
    [InlineData(0,"int64",0,false,null,true,"int64")]
    [InlineData(1,"string",2,true,"merchant_id",false,"time")]
    public Task Nonredundant_exact_checkbox_typed_display_keeps_join_scope(int mode,string projectType,int exactType,
        bool projectScoped,string? accountField,bool globalSource,string labelType)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,targetStorage:0,accountField:accountField,
            derivedName:true,exactType:exactType,globalSource:globalSource,joinedCondition:true,additionalConditions:true,
            labelType:labelType,joinedLabel:true);

    /// <summary>非冗余精确字典的复选权限与冗余业务的两份名称副本共用实际发布页。</summary>
    [Theory]
    [InlineData("int64",0,false,null,false,true)]
    [InlineData("string",0,true,null,false,true)]
    [InlineData("int64",2,false,"store_id",false,true)]
    [InlineData("string",2,true,"merchant_id",true,true)]
    [InlineData("int64",2,false,null,false,false)]
    [InlineData("string",0,true,"merchant_id",false,false)]
    public Task Stored_business_checkbox_uses_exact_nonredundant_dictionary(string projectType,int exactType,
        bool projectScoped,string? accountField,bool derivedName,bool globalSource)=>
        VerifyGlobalBusinessCheckboxDictionary(1,projectType,false,projectScoped,targetStorage:0,
            accountField:accountField,derivedName:derivedName,exactType:exactType,globalSource:globalSource);

    /// <summary>普通业务字典页和多选发布页的固定联接条件进入原复选及名称维护。</summary>
    [Theory]
    [InlineData(0,"int64",0,false,null,false)]
    [InlineData(0,"string",2,true,"store_id",true)]
    [InlineData(1,"int64",0,true,null,false)]
    [InlineData(1,"string",2,true,"merchant_id",true)]
    public Task Checkbox_uses_joined_global_exact_dictionary_condition(int mode,string projectType,int exactType,
        bool projectScoped,string? accountField,bool globalSource)=>
        VerifyGlobalBusinessCheckboxDictionary(mode,projectType,false,projectScoped,targetStorage:0,accountField:accountField,
            derivedName:true,exactType:exactType,globalSource:globalSource,joinedCondition:true);

    /// <summary>从同一实际生成代码验证字典候选、原筛选及非冗余和冗余名称。</summary>
    private static async Task VerifyGlobalBusinessCheckboxDictionary(int mode,string projectType,bool unfiltered,
        bool projectScoped=false,int targetStorage=1,string? accountField=null,bool derivedName=false,int exactType=-1,bool idLabel=false,
        bool globalSource=true,bool joinedCondition=false,bool additionalConditions=false,string? labelType=null,bool joinedLabel=false,
        bool mixedNames=false)
    {
        const string app="Example.StaticGlobalCheckbox";
        var catalog=derivedName?GlobalMultipleDerivedTargetGenerationTests.Catalog(mode,false,"string"):PhysicalLabelCatalog(mode,false);
        if(globalSource)
            catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        catalog.ConfigColumns.RemoveAll(column=>column.Id is "34" or "35");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "34" or "35");
        catalog.ConfigColumns.Single(column=>column.Id=="32").LogicalType=projectType;
        catalog.ConfigColumns.Add(new(){Id="17",ConfigTableId="1",YzProjectId="100",ColumnName="yz_project_id",LogicalType=projectType});
        if(!derivedName)
        {
            catalog.ConfigColumns.Single(column=>column.Id=="13").ControlKind="SelectPage";
            if(targetStorage==0)MakeProjectDictionaryNonRedundant(catalog);
        }
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",YzProjectId="100",ColumnName="short_caption",LogicalType="string"});
        catalog.ConfigPageColumns.Add(new(){Id="1018",ConfigPageId="10",ConfigColumnId="18",YzProjectId="100",IsShow=1});
        var dictionary=catalog.ConfigPages.Single(page=>page.Id=="10");
        dictionary.Extra.Remove("type");
        dictionary.WhereSql=unfiltered?"":"status=17";
        if(joinedCondition)dictionary.WhereSql+=" AND global_target_name='字典甲'";
        if(projectScoped)dictionary.WhereSql=WithCurrentProject(dictionary.WhereSql);
        if(exactType>=0)
        {
            if(targetStorage==1)
            {
                // 字典不同时兼任不相关的单值缓存来源。
                catalog.ConfigColumns.RemoveAll(column=>column.Id is "13" or "14");
                catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "13" or "14");
            }
            dictionary.Extra["type"]=JsonSerializer.SerializeToElement(exactType);
            dictionary.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("scope_code");
            catalog.ConfigColumns.Add(new(){Id="109",ConfigTableId="1",YzProjectId="100",ColumnName="scope_code",LogicalType="string"});
            foreach(var admin in catalog.YzAdminTypes)
                admin.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("real_name");
        }
        var source=catalog.ConfigColumns.Single(column=>column.Id=="38");
        if(labelType is not null)
        {
            const string labelPath="global_target.label_value";
            var label=new ColumnMetadata { Id="121",ConfigTableId="1",YzProjectId="100",
                ColumnName="label_value",LogicalType=labelType };
            if(joinedLabel)
            {
                label.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
                label.Extra["columnFullName"]=JsonSerializer.SerializeToElement(labelPath);
                catalog.ConfigColumns.Add(new(){Id="122",ConfigTableId="2",YzProjectId="100",ColumnName="label_value",LogicalType=labelType});
            }
            catalog.ConfigColumns.Add(label);
            catalog.ConfigPageColumns.Add(new(){Id="10121",ConfigPageId="10",ConfigColumnId="121",YzProjectId="100",IsShow=1});
            source.ControlDetail=source.ControlDetail.Replace(derivedName?"global_target_name":"caption","label_value",StringComparison.Ordinal);
            var names=catalog.ConfigColumns.Single(column=>column.Id=="40");
            names.ColumnName="selected_global_source_label_values";
            names.Extra["columnFullName"]=JsonSerializer.SerializeToElement("selected_global_source.label_value");
        }
        if(idLabel)
        {
            var definition=System.Text.Json.Nodes.JsonNode.Parse(source.ControlDetail)!.AsObject();
            definition["nameField"]="id";
            source.ControlDetail=definition.ToJsonString();
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="40");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="40");
        }
        catalog.ConfigPageColumns.Single(field=>field.Id=="3038").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        if(!unfiltered)
            source.Extra["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox");
        if(mode==1&&!unfiltered&&projectType=="int64")
            source.ControlDetail=source.ControlDetail.Insert(1,"\"whereSql\":\"status = 17\",");
        if(additionalConditions)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="119",ConfigTableId="1",YzProjectId="100",ColumnName="segment",LogicalType="int32"},
                new(){Id="120",ConfigTableId="1",YzProjectId="100",ColumnName="priority",LogicalType="int32"},
                new(){Id="3990",ConfigTableId="3",YzProjectId="100",ColumnName="segment",LogicalType="int32"}
            ]);
            catalog.ConfigPageColumns.Add(new(){Id="303990",ConfigPageId="30",ConfigColumnId="3990",YzProjectId="100",
                IsShow=1,IsEdit=1,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});
            var nameField=DatabaseCheckboxDefinition.Parse(source.ControlDetail).NameField;
            // 重复声明的发布联接条件沿用字典查询，附加条件仅对物理列求值。
            var whereSql="status=17 AND priority>=2 AND segment=@formParameters.segment";
            if(joinedCondition)whereSql+=" AND global_target_name='字典甲'";
            source.ControlDetail=JsonSerializer.Serialize(new {tableId="1",pageId="10",nameField,whereSql});
        }
        if(unfiltered)
        {
            // 省略页面时仍须绑定唯一发布页，不能从其他页面借用名称。
            source.ControlDetail=source.ControlDetail.Replace("\"pageId\":\"10\",","",StringComparison.Ordinal);
            source.Extra.Remove("linkConfigPageId");
            Assert.Empty(DatabaseCheckboxDefinition.Parse(source.ControlDetail).PageId);
        }
        var business=catalog.ConfigPages.Single(page=>page.Id=="30");
        business.WhereSql="";
        catalog.ConfigColumns.Single(column=>column.Id=="36").SortNo=-10;
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="36").SortNo=-10;
        var overwrite=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(business))!;
        overwrite.Id="31";
        overwrite.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        overwrite.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        catalog.ConfigPages.Add(overwrite);
        // 同一实际字典的第二个业务页可单独使用简称。
        var alternateName=labelType is null||exactType>=0||mixedNames;
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="30").ToArray())
        {
            if(mode==1&&alternateName&&field.ConfigColumnId=="40")continue;
            var copy=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
            copy.Id="31"+copy.ConfigColumnId;
            copy.ConfigPageId="31";
            if(copy.ConfigColumnId=="38"&&!idLabel&&alternateName)
                copy.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"nameField":"short_caption"}""");
            catalog.ConfigPageColumns.Add(copy);
        }
        if(mode==1&&!idLabel&&alternateName)
        {
            catalog.ConfigColumns.Add(new(){Id="41",ConfigTableId="3",YzProjectId="100",ColumnName="selected_global_source_short_captions",
                LogicalType="string",ColumnLength="max",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=JsonSerializer.SerializeToElement("selected_global_source.short_caption")}});
            catalog.ConfigPageColumns.Add(new(){Id="3141",ConfigPageId="31",ConfigColumnId="41",YzProjectId="100",IsShow=1});
        }

        if(accountField is not null)ConfigureDictionaryAccountScope(catalog,accountField);
        var model=GenerationModel.Create(catalog,app);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if(targetStorage==1&&labelType is not null)
        {
            var label=catalog.ConfigPageColumns.Single(field=>field.Id=="10121");
            // 物理存在不代表已发布，不能从其他字典页借用显示字段。
            label.IsShow=0;
            label.IsEdit=0;
            Assert.Contains(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,app)),gap=>
                gap.PageId=="31"&&gap.Column=="selected_global_source_ids");
            label.IsShow=1;
            label.IsEdit=1;
        }
        new FrontendPackager().Validate(catalog);
        var consumer=model.Tables.Single(item=>item.Source.Id=="3");
        var vue=OriginalUniappListRenderer.Render(model,consumer,consumer.Pages.Single(page=>page.Source.Id=="30"));
        Assert.Contains("/admin/auto/cached_consumer/30/findNameIdSelectedGlobalSource38",vue);
        if(mode==1&&!idLabel&&!unfiltered&&(projectType=="int64"||additionalConditions))
        {
            var pageField=catalog.ConfigPageColumns.Single(field=>field.Id=="3138");
            var original=pageField.Extra.GetValueOrDefault("controlDetail");
            // 各来源页共用同一物理副本条件，范围冲突时不能生成一份含义不明确的缓存。
            pageField.Extra["controlDetail"]=JsonSerializer.SerializeToElement(new {nameField=alternateName?"short_caption":"label_value",
                whereSql=additionalConditions?"status=17 AND priority>=3 AND segment=@formParameters.segment":"status=18"});
            Assert.Contains(GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog,app)),gap=>
                gap.PageId=="31"&&(gap.Reason.Contains("必须沿用表级复选",StringComparison.Ordinal)||
                    !additionalConditions&&gap.Reason.Contains("实际发布字典页覆盖",StringComparison.Ordinal)));
            if(original.ValueKind==JsonValueKind.Undefined)pageField.Extra.Remove("controlDetail");
            else pageField.Extra["controlDetail"]=original;
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-static-global-checkbox");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,app);
            var code=await File.ReadAllTextAsync(Path.Combine(output,"Services/CachedConsumerService.g.cs"));
            if(targetStorage==1&&labelType is not null)
            {
                Assert.Contains("Name=row.LabelValue",code);
                Assert.Contains("Name=row.ShortCaption",code);
            }
            foreach(var id in new[]{"30","31"})
            {
                Assert.Contains($"CheckboxOptions{id}_38Async",code);
                Assert.Contains($"ImportCheckbox{id}_38Async",code);
                Assert.Contains($"Export{id}Async",code);
            }
            if(additionalConditions)
            {
                Assert.Contains("FixedConditionPlan.Compile("+JsonSerializer.Serialize("priority>=2 AND segment=@formParameters.segment"),code);
                Assert.Contains("[\"formParameters.segment\"]=entity.Segment",code);
                if(mode==0)Assert.Contains("relationContext[\"segment\"]",code);
                if(targetStorage==0&&(exactType>=0||derivedName))
                {
                    Assert.Contains("CheckboxCondition30_38.BindVariables",code);
                    Assert.Contains("condition:condition,currentRead:locking",code);
                }
            }
            if(exactType<0)
            {
                if(!idLabel&&labelType is null)
                    Assert.Equal(accountField is not null,code.Contains("CheckboxGlobalCondition30_38.BindAccount(actor)",StringComparison.Ordinal));
            }
            else
            {
                Assert.Contains("""ResolveExactDataManage("10", "list", "real_name")""",code);
                Assert.Contains("scope_code",code);
                if(targetStorage==0)
                {
                    Assert.Contains("DerivedCheckboxRows30_38Async",code);
                    Assert.Contains("DerivedCheckboxRows31_38Async",code);
                    if(idLabel)Assert.Contains("name=DatabaseCheckboxValue.ReadId(item)",code);
                }
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(app+".Generated.Services.CachedConsumerService",true)!;
            const BindingFlags hidden=BindingFlags.NonPublic;
            object MySql(string field,bool dictionaryAccount=true)
            {
                var read=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField(field,BindingFlags.Static|hidden)!.GetValue(null));
                read=BindDictionaryAccount(read,catalog,dictionaryAccount?accountField:null);
                return read.GetType().GetProperty("MySql",BindingFlags.Instance|hidden)!.GetValue(read)!;
            }
            if(globalSource)
            {
                var wrong=new RuntimeActor(7,"合成账号",false,"999","9");
                var validate=service.GetMethod("ValidateActor",BindingFlags.Static|hidden)!;
                Assert.IsType<UnauthorizedAccessException>(Assert.Throws<TargetInvocationException>(()=>validate.Invoke(null,[wrong])).InnerException);
            }
            // 直接执行已生成的候选查询构造；离线测试只生成 SQL，禁止数据库连接。
            var actor=DictionaryActor(catalog,accountField);
            using var orm=new FreeSql.FreeSqlBuilder().UseConnectionFactory(FreeSql.DataType.MySql,
                ()=>throw new InvalidOperationException("离线验收不连接数据库。")).UseAutoSyncStructure(false).Build();
            using var session=new DatabaseSession(new()
            {
                Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Database=offline;User ID=unused"
            },orm);
            var mapper=Activator.CreateInstance(assembly.GetType(app+".Generated.Mappers.CachedConsumerMapper",true)!,session);
            IRuntimeAuthorization auth=targetStorage==1&&exactType>=0?new StoredExactDictionaryAuthorization(actor):
                new CascadeTreeReadTests.TreeListOnly(actor);
            var instance=Activator.CreateInstance(service,session,mapper,new SnowflakeIdGenerator(),
                Array.Empty<Metarill.Core.Persistence.IRecordMutationObserver>(),null,auth)!;
            var candidate=service.GetMethod("CheckboxScope30_38Async",BindingFlags.Instance|hidden)!;
            var formValues=new Dictionary<string,object?>();
            if(additionalConditions)formValues["formParameters.segment"]=23;
            var task=Assert.IsAssignableFrom<Task>(candidate.Invoke(instance,[null,actor,formValues,false,CancellationToken.None]));
            await task;
            var query=task.GetType().GetProperty("Result")!.GetValue(task);
            var sql=Assert.IsType<string>(typeof(GlobalMultipleCachedTargetGenerationTests).GetMethod(nameof(CheckboxSql),BindingFlags.Static|hidden)!
                .MakeGenericMethod(assembly.GetType(app+".Generated.Entities.GlobalSource",true)!).Invoke(null,[query]));
            Assert.Contains("`global_source`",sql);
            Assert.Contains("`delete_no`",sql);
            if(auth is StoredExactDictionaryAuthorization exact)
            {
                Assert.Contains("`scope_code`",sql);
                Assert.Contains(("10","list"),exact.Resolutions);
            }
            // 派生候选的实际查询由固定读取计划执行；前面的 FreeSql 入口负责认证和当前事务检查。
            var scope=sql;
            if(derivedName||exactType>=0&&targetStorage==0)
            {
                var plan=MySql("DerivedCheckboxPlan30_38");
                scope=Assert.IsType<string>(plan.GetType().GetProperty("Scope",BindingFlags.Instance|hidden)!.GetValue(plan));
                if(joinedCondition)
                {
                    Assert.Contains("`name`",scope);
                    var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                        plan.GetType().GetProperty("Constants",BindingFlags.Instance|hidden)!.GetValue(plan));
                    Assert.Contains("字典甲",parameters.Values);
                }
            }
            if(additionalConditions)
            {
                Assert.Contains("`priority`",sql);
                Assert.Contains("`segment`",sql);
            }
            if(idLabel&&joinedCondition)
            {
                Assert.Contains("DerivedCheckboxPlan30_38.BindAccount(actor)",code);
                Assert.Contains("if(matchName)filters.Add(new(\"id\",FixedReadComparison.Equal,name))",code);
                Assert.Contains("row.Name.ToString(CultureInfo.InvariantCulture)",code);
                if(mode==0)
                {
                    Assert.Contains("name=DatabaseCheckboxValue.ReadId(item)",code);
                    Assert.Contains("names[id].ToString(CultureInfo.InvariantCulture)",code);
                }
                else
                    Assert.Contains("DatabaseCheckboxValue.ProjectIds(DatabaseCheckboxValue.ReadWrite(cell))",code);
            }
            Assert.Equal(!unfiltered,scope.Contains("`status`",StringComparison.Ordinal));
            Assert.Equal(projectScoped,scope.Contains("`yz_project_id`",StringComparison.Ordinal));
            if(accountField is not null)Assert.Contains("`"+accountField+"`",scope);
            var fullNames=labelType is not null?"selected_global_source_label_values":
                derivedName?"selected_global_source_global_target_names":"selected_global_source_captions";
            var fullField=labelType is not null?"label_value":derivedName?"name":"caption";
            if(labelType is not null&&derivedName)
            {
                var candidateRead=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    service.GetField("DerivedCheckboxPlan30_38",BindingFlags.Static|hidden)!.GetValue(null));
                Assert.Equal(labelType,candidateRead.OutputTypes["label_value"]);
            }
            const string shortNames="selected_global_source_short_captions";
            void CheckName(object read,string outputName,string field)
            {
                AssertOwnedScope(read);
                var expression=CheckboxNameExpression(read,outputName);
                Assert.Contains("`"+field+"`",expression);
                Assert.Equal(!unfiltered,expression.Contains("multi_value.`status`",StringComparison.Ordinal));
                var projectPredicate="multi_value.`yz_project_id`=@project_scope_"+(projectType=="string"?"text":"number");
                Assert.Equal(projectScoped,expression.Contains(projectPredicate,StringComparison.Ordinal));
                AssertDictionaryNameAccountScope(expression,mode,accountField);
                if(exactType>=0)Assert.DoesNotContain("`scope_code`",expression);
                if(additionalConditions)
                {
                    Assert.Contains("multi_value.`priority`",expression);
                    Assert.Contains("multi_value.`segment`=b.`segment`",expression);
                }
                if(joinedCondition)
                {
                    Assert.Contains("`name`",expression);
                    var parameters=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                        read.GetType().GetProperty("Constants",BindingFlags.Instance|hidden)!.GetValue(read));
                    Assert.Contains("字典甲",parameters.Values);
                }
            }
            if(mode==0)
            {
                if(idLabel)
                {
                    AssertOwnedScope(MySql("ReadPlan30",dictionaryAccount:false));
                    AssertOwnedScope(MySql("ReadPlan31",dictionaryAccount:false));
                    if(accountField is not null)
                        Assert.Contains("PageCondition30.BindAccount(actor)",code);
                    var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                        service.GetField("DerivedCheckboxPlan30_38",BindingFlags.Static|hidden)!.GetValue(null));
                    Assert.Equal(new KeyValuePair<string,string>("id","int64"),Assert.Single(plan.OutputTypes));
                }
                else
                {
                    CheckName(MySql("ReadPlan30"),fullNames,fullField);
                    CheckName(MySql("ReadPlan31"),fullNames,alternateName?"short_caption":fullField);
                }
            }
            else
            {
                var exactNonRedundant=targetStorage==0&&exactType>=0;
                if(globalSource)
                    Assert.Contains("不能修改来源记录项目归属",code);
                else
                {
                    var businessScope=NonRedundantGeneratedReadTests.CreateDictionarySql(assembly,app,"CachedConsumer",session);
                    Assert.Contains("`yz_project_id`",businessScope("Scope30",[actor,null]));
                }
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                    assembly.GetType(app+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
                if(idLabel)
                {
                    Assert.False(maintenance.MixedSourceColumns.ContainsKey("cached_consumer"));
                    Assert.DoesNotContain("entity.SelectedGlobalSourceGlobalTargetNames=",code);
                }
                else
                {
                    // 附加条件需要来源行和目标行共同参与，必须注册到混合传播计划。
                    if(additionalConditions||derivedName||projectScoped||accountField is not null||exactNonRedundant)
                    {
                        Assert.Contains(fullNames,maintenance.MixedSourceColumns["cached_consumer"]);
                        Assert.Contains("global_source",maintenance.MixedTargets);
                        if(joinedCondition)Assert.Contains("global_target",maintenance.MixedTargets);
                        if(!derivedName||exactNonRedundant||mixedNames)Assert.Contains(shortNames,maintenance.MixedSourceColumns["cached_consumer"]);
                    }
                    if(!additionalConditions&&!exactNonRedundant&&(derivedName||!projectScoped&&accountField is null))
                    {
                        var propagation=maintenance.GetType().GetProperty("Propagation",BindingFlags.Instance|hidden)!.GetValue(maintenance)!;
                        var bindings=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                            propagation.GetType().GetProperty("Bindings",BindingFlags.Instance|hidden)!.GetValue(propagation));
                        var names=bindings.Cast<object>().Select(binding=>binding.GetType().GetProperty("Cache")!.GetValue(binding)).ToArray();
                        Assert.Contains(shortNames,names);
                        if(!derivedName)Assert.Contains(fullNames,names);
                    }
                    var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(
                        maintenance.GetType().GetProperty("Plans",BindingFlags.Instance|hidden)!.GetValue(maintenance));
                    var plan=plans["3"]!;
                    Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                    var read=plan.GetType().GetProperty("Read")!.GetValue(plan)!;
                    CheckName(read,fullNames,fullField);
                    if(alternateName)CheckName(read,shortNames,"short_caption");
                    if(additionalConditions)
                    {
                        var reverse=Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                            read.GetType().GetProperty("Reverse",BindingFlags.Instance|hidden)!.GetValue(read));
                        foreach(var cache in alternateName?new[]{fullNames,shortNames}:new[]{fullNames})
                            Assert.Contains(reverse.Cast<object>(),item=>
                                Equals("global_source",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                                item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> outputs&&
                                outputs.TryGetValue(cache,out var fields)&&fields.Contains("priority")&&fields.Contains("segment"));
                        if(labelType is not null)
                            Assert.Contains(reverse.Cast<object>(),item=>
                                Equals(joinedLabel?"global_target":"global_source",item.GetType().GetProperty("TargetTable")!.GetValue(item))&&
                                item.GetType().GetProperty("Outputs")!.GetValue(item) is IReadOnlyDictionary<string,IReadOnlySet<string>> outputs&&
                                outputs.TryGetValue(fullNames,out var fields)&&fields.Contains("label_value"));
                    }
                    if(accountField is not null)AssertDictionaryCacheWithoutOwnershipIsRejected(catalog,app,"38");
                }
            }
            if(exactType>=0||idLabel&&joinedCondition&&mode==1&&globalSource||labelType=="time")
            {
                var full=Path.Combine(directory,"app");
                Assert.True(new ApplicationPackager().Create(catalog,full,app,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(full,operation);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>可重算的来源页一致绑定物理归属。候选目标另行保留真实项目条件。</summary>
    private static void ConfigureDictionaryAccountScope(MetadataCatalog catalog,string field)
    {
        var condition=field+"=@current_"+field;
        catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",YzProjectId=catalog.YzProjectId,ColumnName=field,LogicalType="int64"});
        catalog.ConfigColumns.Add(new(){Id="42",ConfigTableId="3",YzProjectId=catalog.YzProjectId,ColumnName=field,LogicalType="int64"});
        var dictionary=catalog.ConfigPages.Single(page=>page.Id=="10");
        dictionary.WhereSql=dictionary.WhereSql.Length==0?condition:dictionary.WhereSql+" AND "+condition;
        foreach(var page in catalog.ConfigPages.Where(page=>page.ConfigTableId=="3"))
            page.WhereSql=condition;
    }

    /// <summary>使用高位账号归属 ID 同时证明绑定和精度。</summary>
    private static RuntimeActor DictionaryActor(MetadataCatalog catalog,string? accountField)=>
        new(7,"合成账号",false,catalog.YzProjectId,"9")
        {
            StoreId=accountField=="store_id"?9007199254740993L:null,
            MerchantId=accountField=="merchant_id"?9007199254740995L:null
        };

    /// <summary>只供生成 SQL 的本机测试绑定实际目标页和动作。</summary>
    private sealed class StoredExactDictionaryAuthorization(RuntimeActor actor):IRuntimeAuthorization
    {
        internal List<(string Page,string Operation)> Resolutions { get; }=[];
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string pageId,string operation)=>Assert.Contains(pageId,new[]{"10","14"});
        public ExactDataManageValues ResolveExactDataManage(string pageId,string operation,string managerField)
        {
            RequirePagePermission(pageId,operation);
            Assert.Equal("real_name",managerField);
            Resolutions.Add((pageId,operation));
            return new(true,JsonSerializer.SerializeToElement("[\"允许甲\"]"));
        }
    }

    /// <summary>读取时要求身份提供实际归属，缺少该归属的账号必须被拒绝。</summary>
    private static Metarill.Data.Queries.NonRedundantReadPlan BindDictionaryAccount(
        Metarill.Data.Queries.NonRedundantReadPlan read,MetadataCatalog catalog,string? accountField)
    {
        Assert.Equal(accountField is not null,read.RequiresAccount);
        if(accountField is null)return read;
        Assert.Throws<UnauthorizedAccessException>(()=>read.BindAccount(DictionaryActor(catalog,null)));
        var bound=read.BindAccount(DictionaryActor(catalog,accountField));
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var mysql=bound.GetType().GetProperty("MySql",hidden)!.GetValue(bound)!;
        var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
            mysql.GetType().GetProperty("Constants",hidden)!.GetValue(mysql));
        Assert.Contains(accountField=="store_id"?9007199254740993L:9007199254740995L,constants.Values);
        return bound;
    }

    /// <summary>任一实际来源页缺少同一物理归属时，缓存发布必须失败。</summary>
    private static void AssertDictionaryCacheWithoutOwnershipIsRejected(MetadataCatalog catalog,string app,string relation)
    {
        var bindings=RelationPropagationCompilation.DerivedBindings(GenerationModel.Create(catalog,app))
            .Where(binding=>binding.Foreign.Source.Id==relation).ToArray();
        Assert.NotEmpty(bindings);
        var definitions=RelationPropagationCompilation.Definitions(bindings);
        var page=catalog.ConfigPages.Single(item=>item.Id=="31");
        var published=page.WhereSql;
        try
        {
            page.WhereSql="";
            var error=Assert.Throws<InvalidOperationException>(()=>Metarill.Data.Relations.DerivedCrossTableCaches.Validate(catalog,definitions,[]));
            Assert.Contains("所有来源页一致的物理账号归属",error.Message);
        }
        finally { page.WhereSql=published; }
    }

    /// <summary>实时名称绑定认证参数，持久名称从实际来源记录重算。</summary>
    private static void AssertDictionaryNameAccountScope(string expression,int mode,string? field)
    {
        if(field is null)return;
        Assert.Contains("multi_value.`"+field+"`",expression);
        if(mode==1)Assert.Contains("CAST(b.`"+field+"` AS CHAR)",expression);
    }

    /// <summary>保留物理字典字段，移除基类样本与本次范围无关的冗余名称副本。</summary>
    private static void MakeProjectDictionaryNonRedundant(MetadataCatalog catalog)
    {
        catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=0;
        catalog.ConfigColumns.RemoveAll(column=>column.Id is "13" or "14");
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId is "13" or "14");
    }

    /// <summary>在测试字典页声明原项目变量；固定值继续独立验证。</summary>
    private static string WithCurrentProject(string conditions)=>
        "yz_project_id=@current_yz_project_id"+(conditions.Length==0?"":" AND "+conditions);

    /// <summary>检查已生成的 FreeSql 查询而不连接数据库。</summary>
    private static string CheckboxSql<T>(object query) where T:class=>((FreeSql.ISelect<T>)query).ToSql("1");

    /// <summary>核对实际生成的业务或维护计划仍以物理项目列作根范围。</summary>
    private static void AssertOwnedScope(object mysql) =>
        Assert.Contains("`yz_project_id`",Assert.IsType<string>(
            mysql.GetType().GetProperty("Scope",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(mysql)));

    /// <summary>从实际生成的名称表达式核对最终使用的物理字典列。</summary>
    private static string CheckboxNameExpression(object mysql,string name) =>
        Assert.IsType<string>(mysql.GetType().GetMethod("Expression",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(mysql,[name]));

    /// <summary>普通项目复选支持已声明名称，真实项目谓词不能被名称配置替代。</summary>
    [Theory][InlineData(0,false)][InlineData(0,true)][InlineData(1,false)][InlineData(1,true)]
    public void Custom_non_global_checkbox_label_requires_real_project_scope(int mode,bool automatic)
    {
        var catalog = PhysicalLabelCatalog(mode,automatic);
        catalog.ConfigTables.Single(table => table.Id == "1").Extra.Clear();
        var project = new ColumnMetadata { Id = "17", ConfigTableId = "1", YzProjectId = "100", ColumnName = "yz_project_id", LogicalType = "int64" };
        catalog.ConfigColumns.Add(project);
        const string application = "Example.PrivatePhysicalLabel";
        var model = GenerationModel.Create(catalog,application);
        var owner = model.Tables.Single(table => table.Source.Id == "3");
        var page = Assert.Single(owner.Pages);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        Assert.Contains("row.YzProjectId==long.Parse(actor.ProjectId",DatabaseCheckboxRenderer.Service(model,owner,page));

        catalog.ConfigColumns.Remove(project);
        var unscoped = GenerationModel.Create(catalog,application);
        var unscopedOwner = unscoped.Tables.Single(table => table.Source.Id == "3");
        var foreign = unscopedOwner.Columns.Single(column => column.Source.Id == "38");
        var rejected = DatabaseCheckboxCompilation.Resolve(unscoped,unscopedOwner,Assert.Single(unscopedOwner.Pages),foreign);
        Assert.Null(rejected.Definition);
        Assert.Contains("目标缺少真实项目归属",rejected.Reason);
    }
    /// <summary>显示用独立文本，筛选用另一已存名称，覆盖普通和账号字典的原多选及复选。</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(0, true, true)]
    [InlineData(1, true, true)]
    [InlineData(0, false, true, true)]
    [InlineData(1, false, true, true)]
    [InlineData(0, true, true, true)]
    [InlineData(1, true, true, true)]
    [InlineData(1, false, true, true, true)]
    [InlineData(0, false, true, true, false, false)]
    [InlineData(1, false, true, true, false, false)]
    [InlineData(0, true, true, true, false, false)]
    [InlineData(1, true, true, true, false, false)]
    [InlineData(0, false, true, true, false, false, true)]
    [InlineData(1, false, true, true, true, false, true)]
    [InlineData(0, true, true, true, false, false, true)]
    [InlineData(1, true, true, true, false, false, true)]
    public Task Global_array_filters_use_published_stored_names(int mode, bool account, bool checkboxOnly = false,
        bool form = false, bool shortName = false, bool dictionaryProject = true, bool globalOwner = false) =>
        VerifyGlobalStoredArray(mode, account, checkboxOnly, form, shortName, dictionaryProject, globalOwner);

    /// <summary>控件固定条件与字典范围同时执行，有无表单输入都要纳入名称回填。</summary>
    [Theory]
    [InlineData(0, false, true, true, false)]
    [InlineData(1, false, true, true, false)]
    [InlineData(0, true, true, false, true)]
    [InlineData(1, true, true, false, true)]
    [InlineData(0, false, false, false, true)]
    [InlineData(1, false, false, false, true)]
    [InlineData(0, true, false, false, false)]
    [InlineData(1, true, false, false, false)]
    public Task Global_checkbox_uses_additional_fixed_terms(int mode, bool account, bool form, bool dictionaryProject,
        bool globalOwner) => VerifyGlobalStoredArray(mode, account, checkboxOnly: true, form: form,
            shortName: mode == 1 && !account && !form, dictionaryProject: dictionaryProject, globalOwner: globalOwner,
            extraConstant: true);

    private static async Task VerifyGlobalStoredArray(int mode, bool account, bool checkboxOnly, bool form,
        bool shortName, bool dictionaryProject, bool globalOwner, bool extraConstant = false)
    {
        const string application = "Example.GlobalArrayStoredCondition";
        var catalog = PhysicalLabelCatalog(mode, automatic: false);
        var source = catalog.ConfigTables.Single(table => table.Id == "3");
        var target = catalog.ConfigTables.Single(table => table.Id == "1");
        var targetPage = catalog.ConfigPages.Single(page => page.Id == "10");
        if (globalOwner)
            source.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        targetPage.WhereSql += " AND global_target_name LIKE '可见%'";
        if (checkboxOnly)
        {
            // 复选也可引用普通字典页，不能强制其改为 type=2 多选页。
            catalog.ConfigColumns.RemoveAll(column => column.Id is "34" or "35");
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId is "34" or "35");
            targetPage.Extra.Remove("type");
        }
        if (account)
        {
            targetPage.WhereSql += " AND store_id=@current_store_id";
            catalog.ConfigPages.Single(page => page.Id == "30").WhereSql += " AND store_id=@current_store_id";
            catalog.ConfigColumns.AddRange([
                new() { Id = "17", ConfigTableId = "1", YzProjectId = "100", ColumnName = "store_id", LogicalType = "int64" },
                new() { Id = "37", ConfigTableId = "3", YzProjectId = "100", ColumnName = "store_id", LogicalType = "int64" }
            ]);
        }
        if (form || extraConstant)
            ConfigureGlobalCheckboxForm(catalog, targetPage, dictionaryProject, form, extraConstant);
        if (shortName)
        {
            // 表级全称和页面简称使用同一发布页与同行表单值。
            catalog.ConfigColumns.AddRange([
                new() { Id = "191", ConfigTableId = "1", YzProjectId = "100", ColumnName = "short_caption", LogicalType = "string" },
                new() { Id = "3991", ConfigTableId = "3", YzProjectId = "100", ColumnName = "selected_global_source_short_captions",
                    LogicalType = "string", ColumnLength = "max", Extra = new() {
                        ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                        ["columnFullName"] = JsonSerializer.SerializeToElement("selected_global_source.short_caption") } }
            ]);
            catalog.ConfigPageColumns.AddRange([
                new() { Id = "10191", ConfigPageId = "10", ConfigColumnId = "191", YzProjectId = "100", IsShow = 1 },
                new() { Id = "303991", ConfigPageId = "30", ConfigColumnId = "3991", YzProjectId = "100", IsShow = 1 }
            ]);
            catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == "38").Extra["controlDetail"] =
                JsonSerializer.SerializeToElement(new { nameField = "short_caption" });
        }

        foreach (var column in catalog.ConfigColumns.Where(column => column.Id is "34" or "38"))
        {
            var proof = mode == 1
                ? GlobalMultipleRelationTarget.RequireCached(catalog, source, column, target)
                : GlobalMultipleRelationTarget.Require(catalog, source, column, target);
            Assert.Equal(targetPage.Id, proof.Page.Id);
        }
        var model = GenerationModel.Create(catalog, application);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var table = model.Tables.Single(item => item.Source.Id == source.Id);
        var page = Assert.Single(table.Pages);
        Assert.Single(DatabaseCheckboxCompilation.ForService(model, table, page));
        Assert.Equal(checkboxOnly ? 0 : 1, MultiSelectCompilation.ForService(model, table, page).Count);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-global-array-stored-condition");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, application);
            var code = await File.ReadAllTextAsync(Path.Combine(generated, "Services/CachedConsumerService.g.cs"));
            Assert.Contains("ImportCheckbox30_38Async", code);
            Assert.Contains("global_target_name", code);
            Assert.Contains("Export30Async", code);
            if (extraConstant)
            {
                var expectedCondition = form ? "priority>=2 AND segment=@formParameters.segment" : "priority>=2";
                Assert.Contains("FixedConditionPlan.Compile(" + JsonSerializer.Serialize(expectedCondition), code);
            }
            if (form)
            {
                Assert.Contains("[\"formParameters.segment\"]=entity.Segment", code);
                if (mode == 0)
                    Assert.Contains("relationContext[\"segment\"]", code);
            }
            if (!checkboxOnly)
                Assert.Contains("ImportMulti30_34Async", code);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(application + ".Generated.Services.CachedConsumerService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            var caches = checkboxOnly ? new[] { "selected_global_source_captions" } :
                new[] { "selected_global_source_captions", "global_source_captions" };
            if (shortName)
                caches = [.. caches, "selected_global_source_short_captions"];
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            if (mode == 0)
            {
                var read = Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField("ReadPlan30",
                    BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                Assert.Equal(account, read.RequiresAccount);
                var actor = new RuntimeActor(7, "测试账号", false, catalog.YzProjectId, "9");
                if (account)
                    Assert.Throws<UnauthorizedAccessException>(() => read.BindAccount(actor));
                var mysql = read.GetType().GetProperty("MySql", hidden)!.GetValue(read.BindAccount(actor with { StoreId = 13 }))!;
                if (globalOwner)
                    AssertOwnedScope(mysql);
                Assert.All(caches, cache =>
                {
                    var sql = CheckboxNameExpression(mysql, cache);
                    Assert.Contains("multi_value.`global_target_name` LIKE", sql);
                    Assert.DoesNotContain("可见%", sql);
                    Assert.Equal(account, sql.Contains("multi_value.`store_id`=@", StringComparison.Ordinal));
                    if (form || extraConstant)
                        Assert.Equal(dictionaryProject, sql.Contains("multi_value.`yz_project_id`=@project_scope_number", StringComparison.Ordinal));
                    if (form)
                    {
                        Assert.Contains("multi_value.`segment`=b.`segment`", sql);
                    }
                    if (extraConstant)
                        Assert.Contains("multi_value.`priority`", sql);
                });
            }
            else
            {
                var generatedMaintenance = assembly.GetType(application + ".Generated.GeneratedRelationMaintenance", true)!;
                var maintenance = Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                    generatedMaintenance.GetProperty("Catalog")!.GetValue(null));
                var plans = Assert.IsAssignableFrom<System.Collections.IDictionary>(
                    maintenance.GetType().GetProperty("Plans", hidden)!.GetValue(maintenance));
                var owner = plans["3"]!;
                Assert.Null(owner.GetType().GetProperty("Error")!.GetValue(owner));
                var read = owner.GetType().GetProperty("Read")!.GetValue(owner)!;
                if (globalOwner)
                    AssertOwnedScope(read);
                Assert.All(caches, cache =>
                {
                    var sql = CheckboxNameExpression(read, cache);
                    Assert.Contains("multi_value.`global_target_name` LIKE", sql);
                    Assert.Equal(account, sql.Contains("b.`store_id`", StringComparison.Ordinal));
                    if (form || extraConstant)
                        Assert.Equal(dictionaryProject, sql.Contains("multi_value.`yz_project_id`=@project_scope_number", StringComparison.Ordinal));
                    if (form)
                    {
                        Assert.Contains("multi_value.`segment`=b.`segment`", sql);
                    }
                    if (extraConstant)
                        Assert.Contains("multi_value.`priority`", sql);
                });
                if (account || form || extraConstant)
                {
                    var reverse = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                        read.GetType().GetProperty("Reverse", hidden)!.GetValue(read));
                    var fields = reverse.Cast<object>().Where(item => item.GetType().GetProperty("TargetTable")!.GetValue(item)
                        as string == "global_source").SelectMany(item =>
                        Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlySet<string>>>(
                            item.GetType().GetProperty("Outputs")!.GetValue(item))).ToArray();
                    Assert.All(caches, cache => Assert.Contains(fields, field =>
                        field.Key == cache && field.Value.Contains("global_target_name") &&
                        (!form || field.Value.Contains("segment")) && (!extraConstant || field.Value.Contains("priority"))));
                }
                else
                {
                    var propagation = maintenance.GetType().GetProperty("Propagation", hidden)!.GetValue(maintenance)!;
                    var bindings = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                        propagation.GetType().GetProperty("Bindings", hidden)!.GetValue(propagation));
                    Assert.All(caches, cache =>
                    {
                        var binding = Assert.Single(bindings.Cast<object>(), item => item.GetType().GetProperty("Cache")!.GetValue(item) as string == cache);
                        var condition = binding.GetType().GetProperty("PublishedCondition")!.GetValue(binding);
                        Assert.NotNull(condition);
                        Assert.Contains("global_target_name", Assert.IsAssignableFrom<IReadOnlyList<string>>(
                            condition.GetType().GetProperty("Fields")!.GetValue(condition)));
                    });
                }
                if (!account && !form && !extraConstant || shortName)
                {
                    var packaged = Path.Combine(directory, "full");
                    new ApplicationPackager().Create(catalog, packaged, application, NonRedundantApplicationFixture.Root());
                    foreach (var operation in new[] { "restore", "build" })
                        await NonRedundantApplicationFixture.BuildAsync(packaged, operation);
                }
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>控件范围须与表级一致，已存名称字段只能使用发布页已证明的条件。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Global_checkbox_preserves_the_published_scope(bool form)
    {
        var catalog = PhysicalLabelCatalog(1, automatic: false);
        catalog.ConfigColumns.RemoveAll(column => column.Id is "34" or "35");
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId is "34" or "35");
        var target = catalog.ConfigTables.Single(table => table.Id == "1");
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "10");
        dictionary.Extra.Remove("type");
        dictionary.WhereSql += " AND global_target_name LIKE '可见%'";
        ConfigureGlobalCheckboxForm(catalog, dictionary, form: form, extraConstant: !form);

        var field = catalog.ConfigColumns.Single(column => column.Id == "38");
        var definition = DatabaseCheckboxDefinition.Parse(field.ControlDetail);
        Assert.Equal(form ? "segment=@formParameters.segment" : "priority>=2",
            definition.AdditionalStoredGlobalConditions(catalog, target, dictionary));
        Assert.Null((definition with { WhereSql = "global_target_name=@formParameters.caption" })
            .AdditionalStoredGlobalConditions(catalog, target, dictionary));
        Assert.Null((definition with { WhereSql = "global_target_name LIKE '其他%'" })
            .AdditionalStoredGlobalConditions(catalog, target, dictionary));

        var setting = catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == "38");
        setting.Extra["controlDetail"] = JsonSerializer.SerializeToElement(new
        {
            whereSql = form ? "segment>@formParameters.segment" : "priority>=3"
        });
        var model = GenerationModel.Create(catalog, "Example.GlobalCheckboxFormProof");
        var source = model.Tables.Single(table => table.Source.Id == "3");
        var resolved = DatabaseCheckboxCompilation.Resolve(model, source, Assert.Single(source.Pages),
            source.Columns.Single(column => column.Source.Id == "38"));
        Assert.Null(resolved.Definition);
        Assert.Contains("表级复选附加条件", resolved.Reason);
    }

    /// <summary>加入真实行项目列以及来源、字典各自的物理比较字段。</summary>
    private static void ConfigureGlobalCheckboxForm(MetadataCatalog catalog, PageMetadata dictionary,
        bool dictionaryProject = true, bool form = true, bool extraConstant = false)
    {
        if (dictionaryProject)
        {
            // 加入行项目列后，名称副本的上游沿已经支持的固定全局单选页证明。
            catalog.ConfigColumns.Single(column => column.Id == "13").ControlKind = "SelectPage";
            dictionary.WhereSql += " AND yz_project_id=@current_yz_project_id";
            catalog.ConfigColumns.Add(new() { Id = "18", ConfigTableId = "1", YzProjectId = "100",
                ColumnName = "yz_project_id", LogicalType = "int64" });
        }
        var condition = "global_target_name LIKE '可见%'";
        if (form)
        {
            catalog.ConfigColumns.AddRange([
                new() { Id = "19", ConfigTableId = "1", YzProjectId = "100", ColumnName = "segment", LogicalType = "int32" },
                new() { Id = "3990", ConfigTableId = "3", YzProjectId = "100", ColumnName = "segment", LogicalType = "int32" }
            ]);
            catalog.ConfigPageColumns.Add(new() { Id = "303990", ConfigPageId = "30", ConfigColumnId = "3990",
                YzProjectId = "100", IsShow = 1, IsEdit = 1, Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1) } });
            condition += " AND segment=@formParameters.segment";
        }
        if (extraConstant)
        {
            catalog.ConfigColumns.Add(new() { Id = "192", ConfigTableId = "1", YzProjectId = "100",
                ColumnName = "priority", LogicalType = "int32" });
            condition += " AND priority>=2";
        }
        var field = catalog.ConfigColumns.Single(column => column.Id == "38");
        field.ControlDetail = JsonSerializer.Serialize(new { tableId = "1", pageId = "10", nameField = "caption",
            whereSql = condition });
        catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == "38").Extra["isSearch"] =
            JsonSerializer.SerializeToElement(1);
    }

    /// <summary>独立显示字段不能替失真的筛选副本证明字典终点。</summary>
    [Fact]
    public void Global_array_filters_reject_unproven_stored_names()
    {
        var catalog = PhysicalLabelCatalog(1, automatic: false);
        var source = catalog.ConfigTables.Single(table => table.Id == "3");
        var target = catalog.ConfigTables.Single(table => table.Id == "1");
        catalog.ConfigPages.Single(page => page.Id == "10").WhereSql += " AND global_target_name LIKE '可见%'";
        catalog.ConfigColumns.Single(column => column.Id == "14").Extra["columnFullName"] =
            JsonSerializer.SerializeToElement("global_target.id");
        foreach (var column in catalog.ConfigColumns.Where(column => column.Id is "34" or "38"))
            Assert.Throws<NotSupportedException>(() => GlobalMultipleRelationTarget.RequireCached(catalog, source, column, target));
    }

    /// <summary>在既有全局生产链上加入独立显示字段，以便区分物理字段与受管副本。</summary>
    private static MetadataCatalog PhysicalLabelCatalog(int mode,bool automatic)
    {
        var c=Catalog(mode,automatic);c.ConfigColumns.Add(new(){Id="16",ConfigTableId="1",YzProjectId="100",ColumnName="caption",Name="原始标签",LogicalType="string",ColumnLength="100"});c.ConfigPageColumns.Add(new(){Id="1016",ConfigPageId="10",ConfigColumnId="16",YzProjectId="100",IsShow=1,IsEdit=1});foreach(var column in c.ConfigColumns.Where(x=>x.Id is "34" or "38"))column.ControlDetail=column.ControlDetail.Replace("global_target_name","caption",StringComparison.Ordinal);foreach(var column in c.ConfigColumns.Where(x=>x.Id is "35" or "40")){column.ColumnName=column.ColumnName.Replace("global_target_names","captions",StringComparison.Ordinal);column.Extra["columnFullName"]=JsonSerializer.SerializeToElement(column.Id=="35"?"global_source.caption":"selected_global_source.caption");}return c;
    }
    /// <summary>只定义合成目录，不改真实平台；在既有全局生产链上保留两个原数组控件及原文件/维护按钮。</summary>
    internal static MetadataCatalog Catalog(int mode,bool automatic)
    {
        var c=GlobalCachedTargetGenerationTests.Catalog(mode,"int64");c.ConfigPages.Single(x=>x.Id=="10").Extra["type"]=JsonSerializer.SerializeToElement(2);c.ConfigPageColumns.Add(new(){Id="1014",ConfigPageId="10",ConfigColumnId="14",YzProjectId="100",IsShow=1,IsEdit=0});
        foreach(var(id,field,kind)in new[]{("34","global_source_ids","MultiSelectPage"),("38","selected_global_source_ids","MultiCheckBoxDatabase")}){var column=c.ConfigColumns.Single(x=>x.Id==id);column.ColumnName=field;column.ControlKind=kind;column.LogicalType="string";column.ColumnLength="max";}
        foreach(var(id,field)in new[]{("35","global_source_global_target_names"),("40","selected_global_source_global_target_names")}){var column=c.ConfigColumns.Single(x=>x.Id==id);column.ColumnName=field;column.ColumnLength="max";}
        if(automatic){c.ConfigColumns.RemoveAll(x=>x.Id is "35" or "40");c.ConfigPageColumns.RemoveAll(x=>x.ConfigColumnId is "35" or "40");}return c;
    }
}
