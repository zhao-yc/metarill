using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>原多选页与嵌入复选共享全局物理字典，元数据仍是实体和页面的唯一来源。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GlobalMultipleFreshCatalogTests
{
    /// <summary>显式／自动名称、可选项目列和真实来源父在实际Full包中编译。</summary>
    [Theory][InlineData("cross3")][InlineData("cross5")][InlineData("cross6")][InlineData("cross7")]
    public async Task Global_multiple_controls_compile_in_original_full_package(string profile)
    {
        var c=Catalog(profile);var before=JsonSerializer.Serialize(c);var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-multiple-catalog");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));try{var output=Path.Combine(directory,"application");var model=GenerationModel.Create(c,"Example.GlobalMultipleFresh");Assert.Empty(GenerationCapabilityAudit.Collect(model));Assert.True(new ApplicationPackager().Create(c,output,model.Namespace,NonRedundantApplicationFixture.Root()).FrontendIncluded);foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);var probe=NonRedundantApplicationFixture.Start("node",output);foreach(var argument in new[]{Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"GlobalMultipleVueProbe.mjs"),output})probe.ArgumentList.Add(argument);await NonRedundantApplicationFixture.RunAsync(probe);Assert.Equal(before,JsonSerializer.Serialize(c));foreach(var path in new[]{"uni_modules/uni-data-checkbox/components/uni-data-checkbox/uni-data-checkbox.vue","common/yzp_runtime/originalSelectionPageMixin.js"})Assert.Equal(File.ReadAllBytes(Path.Combine(NonRedundantApplicationFixture.Root(),"frontend/metarill_uni_admin",path)),File.ReadAllBytes(Path.Combine(output,"frontend",path)));}finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>两种原多值控件绑定已发布整数标签，保持目标页、业务范围和原导入导出。</summary>
    [Theory]
    [InlineData("cross3",0,"int32",0)]
    [InlineData("cross5",0,"int64",1)]
    [InlineData("cross6",1,"int64",0)]
    [InlineData("cross7",1,"int32",1)]
    [InlineData("cross3",0,"bool",1)]
    [InlineData("cross5",0,"decimal",1)]
    [InlineData("cross6",1,"date",0)]
    [InlineData("cross7",1,"datetime",1)]
    [InlineData("cross5",1,"time",1)]
    [InlineData("cross3",0,"double",0)]
    [InlineData("cross7",1,"double",1)]
    public async Task Global_scalar_labels_publish_both_array_controls(string profile,int sourceMode,string type,int targetMode)
    {
        var catalog=Catalog(profile);
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=sourceMode;
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=targetMode;
        var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="name");label.LogicalType=type;
        const string ns="Example.GlobalIntegerLabels";
        var model=GenerationModel.Create(catalog,ns);
        var source=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(source.Pages);
        var multi=Assert.Single(MultiSelectCompilation.ForPage(model,source,page),item=>item.Source.Source.Id=="2202");
        var checkbox=Assert.Single(DatabaseCheckboxCompilation.ForPage(model,source,page),item=>item.Source.Source.Id=="2204");
        Assert.True(multi.TypedLabel);Assert.True(checkbox.TypedLabel);
        Assert.Equal("302",multi.TargetPage.Source.Id);Assert.Equal(label.Id,checkbox.Name.Source.Id);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);
        if(sourceMode==1)
        {
            // 同行分组的复选和固定范围多选可能经派生执行器回填，三份依赖都必须登记。
            var bindings = RelationPropagationCompilation.Bindings(model).Concat(RelationPropagationCompilation.DerivedBindings(model))
                .Where(item => item.Target.Source.Id == "3").ToArray();
            Assert.Equal(new[] { "2202", "2204", "2208" }, bindings.Select(item => item.Foreign.Source.Id).Order(StringComparer.Ordinal));
            Assert.All(bindings, item => Assert.Equal(label.Id, item.Value.Source.Id));
        }
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-integer-labels");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetTypes().Single(type=>type.Name=="GsSingleSourceService");
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));Assert.NotNull(service.GetMethod("Export201Async"));
            if(!multi.IntegerLabel)
            {
                var controller=assembly.GetTypes().Single(type=>type.Name=="GsSingleSharedPage302Controller");
                Assert.Contains("JsonObject",controller.GetMethod("SelectionSelected")!.ReturnType.ToString());
            }
            if(sourceMode==1)
            {
                var maintenance=assembly.GetTypes().Single(type=>type.Name=="GeneratedRelationMaintenance").GetProperty("Catalog")!.GetValue(null)!;
                var plans=(System.Collections.IDictionary)maintenance.GetType().GetProperty("Plans",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(maintenance)!;
                var plan=plans["2"]!;
                Assert.Null(plan.GetType().GetProperty("Error")!.GetValue(plan));
                var read = Assert.IsType<Metarill.Data.Queries.MySqlNonRedundantReadPlan>(plan.GetType().GetProperty("Read")!.GetValue(plan));
                if (targetMode == 0)
                {
                    var expression = read.GetType().GetMethod("Expression", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    var sql = Assert.IsType<string>(expression.Invoke(read, ["checked_names"]));
                    Assert.Contains("multi_value.`status`", sql, StringComparison.Ordinal);
                    Assert.Contains("multi_value.`segment`", sql, StringComparison.Ordinal);
                    Assert.Contains("b.`segment`", sql, StringComparison.Ordinal);
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>按原自动回传标志，复选首次读取实际表单值，字段变更隔离旧响应。</summary>
    [Theory]
    [InlineData("segment")]
    [InlineData("gsSingleSource.segment")]
    public async Task Linked_checkbox_loads_initial_form_values_and_ignores_stale_candidates(string slot)
    {
        var catalog=Catalog("cross3");
        var segment=catalog.ConfigColumns.Single(column=>column.Id=="2106");
        segment.Extra["isAutoPostBack"]=JsonSerializer.SerializeToElement(1);
        var checkbox=catalog.ConfigColumns.Single(column=>column.Id=="2204");
        checkbox.Extra["isAutoPostBackQuery"]=JsonSerializer.SerializeToElement(1);
        checkbox.ControlDetail=checkbox.ControlDetail.Replace("@formParameters.segment","@formParameters."+slot,StringComparison.Ordinal);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-linked-checkbox-vue");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var packager = new ApplicationPackager();
            Assert.True(packager.Create(catalog, output, "Example.LinkedCheckbox", NonRedundantApplicationFixture.Root()).FrontendIncluded);
            var probe=NonRedundantApplicationFixture.Start("node",output);
            probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(),"GeneratedLinkedCheckboxProbe.mjs"));
            probe.ArgumentList.Add(output);
            await NonRedundantApplicationFixture.RunAsync(probe);
        }
        finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }


    /// <summary>原列表未开放必要筛选时，直接生成与正式包均定位到页面、复选和缺少的分组。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Linked_checkbox_explains_missing_source_filter_before_writing(bool fullPackage)
    {
        var catalog = Catalog("cross3");
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "2106")
            .Extra["isSearch"] = JsonSerializer.SerializeToElement(0);
        var output = Path.Combine(Path.GetTempPath(), "metarill-checkbox-filter-error", Guid.NewGuid().ToString("N"));
        var error = Record.Exception(() =>
        {
            if (fullPackage)
                new ApplicationPackager().Create(catalog, output, "Example.LinkedCheckbox", NonRedundantApplicationFixture.Root());
            else
                new CSharpGenerator().Generate(catalog, output, "Example.LinkedCheckbox");
        });

        Assert.NotNull(error);
        Assert.Contains("201", error.Message);
        Assert.Contains("checked_ids", error.Message);
        Assert.Contains("segment", error.Message);
        Assert.Contains("标量筛选", error.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>原日期区间不能提供单个绑定值，显式文本和字符串月份仍可作为复选依赖。</summary>
    [Theory]
    [InlineData("date", "date", null, "'2026-12-06'", false)]
    [InlineData("datetime", "date_time", null, "'2026-12-06 10:20:30'", false)]
    [InlineData("date", "date", "Month", "'2026-12-06'", false)]
    [InlineData("datetime", "Text", "DateTime", "'2026-12-06 10:20:30'", false)]
    [InlineData("date", "date", "Text", "'2026-12-06'", true)]
    [InlineData("string", "Month", null, "'2026-12'", true)]
    public void Linked_checkbox_filter_uses_the_published_control_value_shape(
        string logicalType, string control, string? overrideControl, string literal, bool scalar)
    {
        var catalog = Catalog("cross3");
        var dependency = catalog.ConfigColumns.Single(column => column.Id == "2106");
        dependency.LogicalType = logicalType;
        dependency.ControlKind = control;
        if (overrideControl is not null)
            catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == dependency.Id)
                .Extra["controlKind"] = JsonSerializer.SerializeToElement(overrideControl);

        // 类型变化后更新其它候选页的固定值，隔离当前复选的表单依赖。
        catalog.ConfigColumns.Single(column => column.ConfigTableId == "3" && column.ColumnName == "segment").LogicalType = logicalType;
        catalog.ConfigPages.Single(page => page.Id == "302").WhereSql = $"status=1 AND segment={literal}";
        var hiddenCheckbox = catalog.ConfigColumns.Single(column => column.Id == "2208");
        hiddenCheckbox.ControlDetail = hiddenCheckbox.ControlDetail.Replace("segment=1", "segment=" + literal, StringComparison.Ordinal);

        var model = GenerationModel.Create(catalog, "Example.CalendarCheckbox");
        var table = model.Tables.Single(table => table.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var checkbox = table.Columns.Single(column => column.Source.Id == "2204");
        var result = DatabaseCheckboxCompilation.Resolve(model, table, page, checkbox);

        if (scalar)
        {
            Assert.NotNull(result.Definition);
            Assert.Equal(dependency.Id, Assert.Single(result.Definition.Conditions!.Forms).Column.Source.Id);
            new FrontendPackager().Validate(catalog);
            var list = OriginalUniappListRenderer.Render(model, table, page);
            Assert.Contains("\"name\":\"segment\"", list, StringComparison.Ordinal);
            Assert.Contains(logicalType == "string"
                ? "this.filters.segment=value;"
                : "v-model='filters.segment' confirm-type='search'", list, StringComparison.Ordinal);
            return;
        }

        Assert.Null(result.Definition);
        Assert.Contains(dependency.ColumnName, result.Reason);
        var diagnostic = Assert.Throws<GenerationConfigurationException>(() => new FrontendPackager().Validate(catalog));
        Assert.Contains(dependency.Id, diagnostic.CheckboxFilterIssue!.MissingColumnIds);
    }

    /// <summary>隐藏全局复选也不能绕过发布证明；全局消费者、缓存目标和矛盾覆盖仍拒绝。</summary>
    [Theory][InlineData("ownerGlobal")][InlineData("targetR0WithoutSelectionPage")][InlineData("cachedName")][InlineData("unpublished")][InlineData("variable")][InlineData("multiPage")][InlineData("checkboxPage")][InlineData("hiddenBad")]
    public async Task Unproven_global_multiple_rejects_before_package_staging(string kind)
    {
        var c=Catalog("cross3");
        // R0 已支持；拒绝的是缺少原 type=2 多选候选页的全局 R0 关系。
        if(kind=="targetR0WithoutSelectionPage")
        {
            var target=c.ConfigTables.Single(table=>table.Id=="3");
            target.IsRongyu=0;
            c.ConfigPages.Single(page=>page.Id=="302").Extra["type"]=JsonSerializer.SerializeToElement(1);
            var owner=c.ConfigTables.Single(table=>table.Id=="2");
            var foreign=c.ConfigColumns.Single(column=>column.Id=="2202");
            var error=Assert.Throws<NotSupportedException>(()=>GlobalMultipleRelationTarget.Require(c,owner,foreign,target));
            Assert.Equal("全局R0多选要求原type=2页面；复选继续使用独立候选入口。",error.Message);
        }
        if (kind == "ownerGlobal")
            c.ConfigTables.Single(table => table.Id == "2").Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        if (kind == "cachedName")
            c.ConfigColumns.Single(column => column.ConfigTableId == "3" && column.ColumnName == "name")
                .Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
        if (kind == "unpublished")
            c.ConfigPages.Single(page => page.Id == "302").YzProjectId = "";
        if (kind == "variable")
            c.ConfigPages.Single(page => page.Id == "302").WhereSql = "status=1 AND yz_project_id=@missing_context";
        if (kind == "multiPage")
            c.ConfigPageColumns.Single(field => field.ConfigColumnId == "2202").Extra["controlDetail"] =
                JsonSerializer.SerializeToElement("""{"pageId":"301"}""");
        if (kind == "checkboxPage")
            c.ConfigPageColumns.Single(field => field.ConfigColumnId == "2204").Extra["controlDetail"] =
                JsonSerializer.SerializeToElement("""{"tableId":"3","pageId":"402"}""");
        if (kind == "hiddenBad")
            c.ConfigColumns.Single(column => column.Id == "2208").Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("missing");

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-global-multiple-reject");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            Assert.ThrowsAny<Exception>(() => new ApplicationPackager().Create(c, output, "Example.InvalidGlobalMultiple", NonRedundantApplicationFixture.Root()));
            Assert.False(Directory.Exists(output));
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }
    /// <summary>四个发布模型覆盖显式／自动名称及目标项目列／来源父，不把租约槽位当成键类型。</summary>
    internal static (bool Automatic,bool NoProject,bool Parent) Definition(string profile)=>profile switch{"cross3"=>(false,false,false),"cross5"=>(true,true,true),"cross6"=>(true,false,false),"cross7"=>(false,true,true),_=>throw new ArgumentOutOfRangeException(nameof(profile))};
    /// <summary>源、普通候选与父继续项目隔离，全局只声明在共享目标。</summary>
    internal static MetadataCatalog Catalog(string profile)
    {
        var d=Definition(profile);var c=GlobalSingleFreshCatalogTests.Catalog(profile);c.YzProjectName="全局多值正式验收";var remove=new[]{"2190","2191","2192","2194","2195","2197","2198","2200","2201"};c.ConfigColumns.RemoveAll(x=>remove.Contains(x.Id)||x.ConfigTableId=="6");c.ConfigPageColumns.RemoveAll(x=>remove.Contains(x.ConfigColumnId)||x.ConfigPageId is "601" or "303");c.ConfigTables.RemoveAll(x=>x.Id=="6");c.ConfigPages.RemoveAll(x=>x.Id is "601" or "303");c.ConfigMenus.RemoveAll(x=>x.ConfigPageId is "601" or "303");var shared=c.ConfigColumns.Single(x=>x.ConfigTableId=="3"&&x.ColumnName==GlobalSingleFreshCatalogTests.Definition(profile).NameField);shared.ColumnName="name";
        foreach(var(id,page,target)in new[]{("302","301","3"),("402","401","4")}){var copy=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(c.ConfigPages.Single(x=>x.Id==page)))!;copy.Id=id;copy.Extra["type"]=JsonSerializer.SerializeToElement(2);if(target=="3")copy.WhereSql="status=1 AND segment=1";c.ConfigPages.Add(copy);foreach(var f in c.ConfigPageColumns.Where(x=>x.ConfigPageId==page).ToArray()){var clone=JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(f))!;clone.Id=id+f.Id;clone.ConfigPageId=id;c.ConfigPageColumns.Add(clone);}c.ConfigMenus.Add(new(){Id="700"+id,YzProjectId=c.YzProjectId,YzAdminTypeId="5",Name="全局多值"+id,Kind="GENERATED_PAGE",ConfigPageId=id});}
        foreach(var field in c.ConfigPageColumns.Where(field=>field.ConfigPageId is "301" or "302"&&field.ConfigColumnId==shared.Id))field.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        // 原列表发布数据库复选时，同行分组必须先作为标量筛选提供给候选请求。
        c.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "2106")
            .Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        Relation("2202","shared_ids","共享多选","MultiSelectPage","3","302","");Relation("2204","checked_ids","共享复选","MultiCheckBoxDatabase","3","301","status=1 AND segment=@formParameters.segment");Relation("2206","tenant_ids","项目多选","MultiSelectPage","4","402","");Relation("2208","hidden_ids","隐藏复选","MultiCheckBoxDatabase","3","301","status=1 AND segment=1");c.ConfigColumns.Single(x=>x.Id=="2208").DefaultValue="[\"9007199254745001\"]";c.ConfigPageColumns.RemoveAll(x=>x.ConfigColumnId=="2208");if(!d.Automatic)foreach(var(id,prefix,label)in new[]{("2203","shared","多选名称"),("2205","checked","复选名称"),("2207","tenant","项目名称")}){var name=Column(id,prefix+"_names",label);name.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);name.Extra["columnFullName"]=JsonSerializer.SerializeToElement(prefix+".name");c.ConfigPageColumns.Add(new(){Id="201"+id,YzProjectId=c.YzProjectId,ConfigPageId="201",ConfigColumnId=id,IsEdit=0,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(id=="2205"?1:0)}});}return c;
        /// <summary>原控件配置按实际目标表页保存，复选自己的where完整保留。</summary>
        void Relation(string id,string field,string label,string kind,string table,string page,string where){var col=Column(id,field,label);col.ControlKind=kind;col.LinkConfigTableId=table;col.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(page);col.ControlDetail=JsonSerializer.Serialize(new{tableId=table,table=c.ConfigTables.Single(x=>x.Id==table).TableName,pageId=page,nameField="name",whereSql=where,orderBy=kind=="MultiCheckBoxDatabase"?"name asc":"",buttonText="选择记录"});c.ConfigPageColumns.Add(new(){Id="201"+id,YzProjectId=c.YzProjectId,ConfigPageId="201",ConfigColumnId=id,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});}
        /// <summary>只定义合成验收元数据，不手写实体或CRUD。</summary>
        ColumnMetadata Column(string id,string field,string label){var col=new ColumnMetadata{Id=id,YzProjectId=c.YzProjectId,ConfigTableId="2",ColumnName=field,Name=label,LogicalType="string",ColumnLength="max"};c.ConfigColumns.Add(col);return col;}
    }
}
