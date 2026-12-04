using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>页级只覆盖nameField仍继承稳定目标，不修改合法历史配置来掩盖生成缺口。</summary>
public sealed class SelectionControlOverlayTests
{
    private const string BlankFields = """{"pageId":"\u001c","nameField":"\u001c","buttonText":"\u001c","whereSql":"\u001c","orderBy":"\u001c"}""";

    /// <summary>页级整段或单个值留空时，生成的原弹层和非冗余回显沿用表级实际选择页。</summary>
    [Theory]
    [InlineData(false, "\u001c\u3000")]
    [InlineData(true, "\u001c\u3000")]
    [InlineData(false, BlankFields)]
    [InlineData(true, BlankFields)]
    public void Blank_selection_page_override_preserves_original_generation(bool multi, string overlay)
    {
        const string rootNamespace = "Example.InheritSelection";
        var catalog = multi ? NonRedundantMultiSelectionTests.Catalog("inherit_choice") :
            DerivedSingleSelectionTests.Catalog("inherit_choice", parent: true);
        var id = multi ? "25" : "15";
        var pageId = multi ? "201" : "101";
        var field = catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == id && item.ConfigPageId == pageId);
        var original = GenerationModel.Create(catalog, rootNamespace);
        var existing = UniappRenderer.Render(original).Where(file => file.Path.EndsWith("-detail-" + pageId + ".vue", StringComparison.Ordinal)).Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay);
        var model = GenerationModel.Create(catalog, rootNamespace);
        var table = model.Tables.Single(item => item.Pages.Any(page => page.Source.Id == pageId));
        var current = UniappRenderer.Render(model).Single(file => file.Path == existing.Path);
        Assert.Equal(existing.Content, current.Content);
        if (multi)
        {
            NonRedundantReadPlan ReadNames() => NonRedundantReads.CompileProjectPage(catalog, table.Source.Id, ["target_names"], [], [], [],
                [new(id, pageId, "301", true)]);
            Assert.Contains("target_names", ReadNames().OutputTypes.Keys);
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"tableId":"1"}""");
            Assert.Throws<InvalidOperationException>(() => ReadNames());
        }
    }

    /// <summary>项目内冗余名称的反查和回填也从实际单选页继承原名称及父范围。</summary>
    [Theory]
    [InlineData(false, """{"pageId":"\u001c"}""")]
    [InlineData(false, """{"nameField":"\u001c"}""")]
    [InlineData(true, BlankFields)]
    public void Stored_selection_name_cache_keeps_inherited_page_and_label(bool parent, string overlay)
    {
        const string rootNamespace = "Example.InheritedCache";
        var catalog = DerivedSingleSelectionTests.Catalog("inherit_cache", parent);
        var source = catalog.ConfigTables.Single(table => table.Id == "1");
        source.IsRongyu = 1;
        var target = catalog.ConfigTables.Single(table => table.Id == "2");
        var foreign = catalog.ConfigColumns.Single(column => column.Id == "15");
        var field = catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == foreign.Id && item.ConfigPageId == "101");

        var baseline = CacheDefinition();
        Assert.Equal("201", baseline.ScopedSinglePageId);
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay);

        var scoped = ProjectScopedSingleRelationTarget.Resolve(catalog, source, foreign, target);
        Assert.NotNull(scoped);
        Assert.Equal("201", scoped.Value.Page.Id);
        Assert.Equal("company_name", scoped.Value.Name.ColumnName);
        Assert.Equal(baseline, CacheDefinition());

        Metarill.Data.Relations.RelationCacheDefinition CacheDefinition()
        {
            var model = GenerationModel.Create(catalog, rootNamespace);
            var binding = Assert.Single(RelationPropagationCompilation.DerivedBindings(model),
                entry => entry.Source.Source.Id == source.Id && entry.Foreign.Source.Id == foreign.Id);
            return Assert.Single(RelationPropagationCompilation.Definitions([binding]));
        }
    }

    /// <summary>原Java将不换行空格保留为非空按钮文字，字段名只在原空白时采用默认 name。</summary>
    [Fact]
    public void Selection_labels_preserve_original_java_whitespace_distinction()
    {
        const string source = """{"pageId":"301","nameField":"\u001c","buttonText":"选择客户"}""";
        var definition = SelectionControlDetail.Resolve(source, """{"buttonText":"\u00a0"}""");
        Assert.Equal("name", definition.NameField);
        Assert.Equal("name", SelectionControlDetail.DeclaredNameField(source));
        Assert.Equal("\u00a0", definition.ButtonText);
    }

    /// <summary>复现真实203页的最小覆盖，实际生成全批Vue并编译挂载已选ID/回执。</summary>
    [Fact]
    public async Task Name_only_overlay_inherits_source_page_id_and_generates_original_selection()
    {
        var catalog=GeneratedMultiSelectContractTests.Catalog("overlay");var original=catalog.ConfigPages.Single(page=>page.Id=="201");var page=JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(original))!;page.Id="203";catalog.ConfigPages.Add(page);
        foreach(var id in new[]{"22","25","26"})catalog.ConfigPageColumns.Add(new(){Id="overlay_"+id,ConfigPageId=page.Id,ConfigColumnId=id,IsShow=1,IsEdit=1});
        var field=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==page.Id&&item.ConfigColumnId=="25");field.Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"nameField\":\"id\"}");
        var model=GenerationModel.Create(catalog,"Example.Overlay");var table=model.Tables.Single(table=>table.Source.Id=="2");var source=table.Columns.Single(column=>column.Source.Id=="25");var effective=SelectionControlDefinition.Resolve(source,field);
        Assert.Equal("301",effective.PageId);Assert.Equal("id",effective.NameField);Assert.Equal("{\"nameField\":\"id\"}",field.Extra["controlDetail"].GetString());Assert.NotNull(MultiSelectCompilation.Resolve(model,table,table.Pages.Single(page=>page.Source.Id=="203"),source).Definition);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-selection-overlay");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.Overlay");var detail=File.ReadAllText(Path.Combine(output,"frontend/pages/yzp/overlay_source-detail-203.vue"));Assert.Contains("overlay_target-list-301.vue",detail);Assert.Contains("selected-name-field=\"id\"",detail);Assert.Contains(":selectedNames=\"entity.targetIds\"",detail);
            var start=new ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};start.ArgumentList.Add(Path.Combine(TestDirectory(),"SelectionControlOverlayProbe.mjs"));start.ArgumentList.Add(output);using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await process.WaitForExitAsync(timeout.Token);Assert.True(process.ExitCode==0,await stdout+await stderr);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }
    /// <summary>多选发布按原关联页限制目标表，并拒绝缓存配置中冲突的表标识。</summary>
    [Theory]
    [InlineData("""{"tableId":"3","table":"relation_target"}""", true)]
    [InlineData("""{"tableId":"2"}""", false)]
    [InlineData("""{"pageId":"101"}""", false)]
    public void Multi_selection_release_uses_the_same_target_table(string overlay, bool valid)
    {
        var catalog = RedundantMultiNameCacheTests.Published(GeneratedMultiSelectContractTests.Catalog());
        var column = catalog.ConfigColumns.Single(item => item.Id == "25");
        column.LinkConfigTableId = "";
        column.ControlDetail = """{"nameField":"name"}""";
        column.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("301");
        // 提供另一张有效多选页，确保拒绝来自表归属校验。
        catalog.ConfigPages.Single(page => page.Id == "101").Extra["type"] = JsonSerializer.SerializeToElement(2);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "25").Extra["controlDetail"] =
            JsonSerializer.SerializeToElement(overlay);
        var model = GenerationModel.Create(catalog, "Example.MultiTarget");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = table.Pages.Single(item => item.Source.Id == "201");
        var result = MultiSelectCompilation.Resolve(model, table, page, table.Columns.Single(item => item.Source.Id == "25"));
        if (valid)
            Assert.Equal("301", Assert.IsType<MultiSelectModel>(result.Definition).TargetPage.Source.Id);
        else
        {
            Assert.Null(result.Definition);
            Assert.Contains("目标页与声明关联表不一致", result.Reason);
        }
    }

    /// <summary>重复键和已知复杂键不能在前后端得到不同解释；未知合法嵌套字段仍留存。</summary>
    [Theory]
    [InlineData("{\"nameField\":\"id\",\"nameField\":\"name\"}")]
    [InlineData("{\"pageId\":{\"id\":\"301\"}}")]
    public void Invalid_known_overlay_is_rejected(string text)
    {
        var model=GenerationModel.Create(GeneratedMultiSelectContractTests.Catalog(),"Example.RejectOverlay");var column=model.Tables.Single(table=>table.Source.Id=="2").Columns.Single(column=>column.Source.Id=="25");var field=new PageColumnMetadata();field.Extra["controlDetail"]=JsonSerializer.SerializeToElement(text);Assert.Throws<InvalidOperationException>(()=>SelectionControlDefinition.Resolve(column,field));
    }
    /// <summary>测试脚本相对本源码固定定位，不依赖旧工程绝对路径。</summary>
    private static string TestDirectory([CallerFilePath]string path="")=>Path.GetDirectoryName(path)!;
}
