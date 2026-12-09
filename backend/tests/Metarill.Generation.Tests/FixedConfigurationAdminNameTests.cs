using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>原配置页已有后台ID，名称只属于固定读取投影，不新增冗余物理字段。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed partial class FixedConfigurationAdminNameTests
{
    internal const string TableId="6191080026669056",TablePage="6191083005411328",PageTable="6191173858623488";
    internal const string RootPage="6191175925956608",ChildPage="1868973685063311361",SelectionPage="1869016706289577986";
    private const string CustomTable="2062361618091741184", CustomPage="2062361618137833473";
    /// <summary>直接读取当前发布元数据，不用手造另一份关系图替代原页面。</summary>
    internal static Metarill.Core.Metadata.MetadataCatalog Catalog([CallerFilePath]string source="")=>JsonSerializer.Deserialize<Metarill.Core.Metadata.MetadataCatalog>(File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!,"../../metadata/platform.json"))),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    /// <summary>原配置页面都必须有只读名称，子页仍保留自己的父范围。</summary>
    [Theory]
    [InlineData(TablePage)] [InlineData(RootPage)] [InlineData(ChildPage)] [InlineData(SelectionPage)] [InlineData(CustomPage)]
    public void Original_configuration_admin_alias_is_generated_without_new_storage(string id)
    {
        var catalog=Catalog();var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.ConfigurationAdmin");var table=model.Tables.Single(t=>t.Pages.Any(p=>p.Source.Id==id));var page=table.Pages.Single(p=>p.Source.Id==id);
        var definition=FixedRoleAdminNameCompilation.ForPage(model,table,page);Assert.NotNull(definition);
        var output=BackendRenderer.Render(model).ToDictionary(f=>f.Path,f=>f.Content);var vo=output["VOs/"+page.Name+"Vo.g.cs"];
        Assert.Contains("YzAdminTypeName",vo);Assert.DoesNotContain("YzAdminTypeName",output["Entities/"+table.Name+".g.cs"]);Assert.DoesNotContain("YzAdminTypeName",output["DTOs/"+page.Name+"Requests.g.cs"]);
        Assert.Contains("yzAdminTypeName",output["Controllers/"+page.Name+"Controller.g.cs"]);
        if(id==ChildPage)Assert.Contains(page.Scopes,s=>s.Source=="parent"&&s.Column.Source.ColumnName=="config_table_id");
        if(id==TablePage)Assert.Contains("""case "yzAdminTypeName":""",output["Services/"+table.Name+"Service.g.cs"]);
        if (id == CustomPage)
        {
            var service = output["Services/" + table.Name + "Service.g.cs"];
            Assert.Contains("StringNameQuery.ApplyIdPattern(session, query, entity => entity.Id", service);
            Assert.Contains("StringNameQuery.ApplyPattern(session,query,entity => entity.Name", service);
            Assert.Contains("StringNameQuery.ApplyPattern(session,query,entity => entity.PagePath", service);
            Assert.Contains("entity.ConfigFirstMenuId == value", service);
            Assert.Equal(new[] { "id", "configFirstMenuId", "name", "pagePath" },
                CustomPageMenuDisplayRenderer.FilterOrder(table, page).Select(column => column.JsonName));
        }
        if(id==RootPage)Assert.Contains("""case "yzAdminTypeId":""",output["Services/"+table.Name+"Service.g.cs"]);
        Assert.Equal(before,JsonSerializer.Serialize(catalog));
    }

    /// <summary>从正式元数据生成原表头；原编号保持可读、只读和文本筛选。</summary>
    [Theory]
    [InlineData("7097193256583168")]
    [InlineData("1870796062470516738")]
    [InlineData("1696799309006348290")]
    [InlineData("6220589291798528")]
    [InlineData(TablePage)]
    [InlineData(RootPage)]
    [InlineData(ChildPage)]
    [InlineData(SelectionPage)]
    public void Regenerated_management_list_preserves_original_id_and_admin_headers(string id)
    {
        var model = GenerationModel.Create(Catalog(), "Example.LegacyListProjection");
        var table = model.Tables.Single(item => item.Pages.Any(page => page.Source.Id == id));
        var page = table.Pages.Single(item => item.Source.Id == id);
        var relative = $"pages/yzp/{table.Source.TableName}-list-{id}.vue";
        var original = File.ReadAllText(Path.Combine(NonRedundantApplicationFixture.Root(), "frontend/metarill_uni_admin", relative));
        var generated = UniappRenderer.Render(model).Single(file => file.Path == "frontend/" + relative).Content;
        static string[] Headers(string text) => Regex.Matches(text, "<uni-th[^>]*>([^<]+)</uni-th>")
            .Select(match => match.Groups[1].Value.Trim()).ToArray();

        Assert.Contains("id", Headers(original));
        Assert.Equal(Headers(original), Headers(generated));
        Assert.Contains(page.ListColumns, column => column.IsId);
        Assert.DoesNotContain(page.Writable, column => column.IsId);
        if (id is RootPage or ChildPage or SelectionPage)
        {
            Assert.Contains("v-model='filters.id'", generated);
            var service = BackendRenderer.Render(model).Single(file => file.Path == "Services/ConfigPageService.g.cs").Content;
            var query = service.IndexOf($" Query{id}(PageRequest", StringComparison.Ordinal);
            Assert.True(query >= 0);
            var idCase = service.IndexOf("case \"id\":", query, StringComparison.Ordinal);
            Assert.True(idCase >= query);
            var queryEnd = service.IndexOf("\n    }", query, StringComparison.Ordinal);
            Assert.InRange(idCase, query, queryEnd);
            Assert.Contains("StringNameQuery.ApplyIdPattern(session, query, entity => entity.Id", service[idCase..queryEnd]);
        }
    }

    /// <summary>生成的表和页面列表复用管理端原筛选位置、控件和值类型。</summary>
    [Theory]
    [InlineData(TablePage, "<uni-easyinput", "yzAdminTypeName")]
    [InlineData(RootPage, "<zxz-uni-data-select", "yzAdminTypeId")]
    public void Regenerated_configuration_list_preserves_admin_filter(string id, string component, string key)
    {
        var model = GenerationModel.Create(Catalog(), "Example.ConfigurationAdminFilter");
        var table = model.Tables.Single(item => item.Pages.Any(page => page.Source.Id == id));
        var page = table.Pages.Single(item => item.Source.Id == id);
        var relative = $"pages/yzp/{table.Source.TableName}-list-{id}.vue";
        var original = File.ReadAllText(Path.Combine(NonRedundantApplicationFixture.Root(), "frontend/metarill_uni_admin", relative));
        var generated = OriginalUniappListRenderer.Render(model, table, page);
        static IEnumerable<string> FilterLabels(string text) => Regex.Matches(text, "<uni-forms-item label='([^']+)'")
            .Select(match => match.Groups[1].Value);

        Assert.Equal(FilterLabels(original), FilterLabels(generated));
        Assert.Equal(2, Regex.Matches(generated, $@"{component}[^>]*v-model='filters\.{key}'").Count);
        if (id == TablePage)
            Assert.DoesNotContain("filters.yzAdminTypeId", generated);
        else
        {
            const string endpoint = "findNameIdYzAdminType2200000000000000105";
            var controller = BackendRenderer.Render(model).Single(file => file.Path == $"Controllers/{page.Name}Controller.g.cs");
            Assert.Contains($"/admin/auto/config_page/{id}/{endpoint}", generated);
            Assert.Contains($"""[HttpPost("{endpoint}")]""", controller.Content);
        }
    }

    /// <summary>用当前平台元数据重新生成原详情，执行与平台保留页面相同的后台切换场景。</summary>
    [Fact]
    public async Task Generated_custom_page_preserves_admin_name_and_directory_scope_on_change()
    {
        var model = GenerationModel.Create(Catalog(), "Example.CustomPageAdmin");
        var table = model.Tables.Single(table => table.Source.TableName == "config_custom_page");
        var page = Assert.Single(table.Pages, page => CustomPageMenuDisplayRenderer.Applies(table, page));
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-custom-page-admin-options");
        var output = Directory.CreateDirectory(Path.Combine(boundary, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var detail = Path.Combine(output, "config_custom_page.vue");
            await File.WriteAllTextAsync(detail, OriginalUniappDetailRenderer.Render(model, table, page, []));
            var root = NonRedundantApplicationFixture.Root();
            var node = NonRedundantApplicationFixture.Start("node", root);
            node.Environment["METARILL_CUSTOM_PAGE_DETAIL"] = detail;
            node.ArgumentList.Add("--test");
            node.ArgumentList.Add("--test-name-pattern=切换所属后台同时更新名称和一级菜单候选范围");
            node.ArgumentList.Add(Path.Combine(root, "frontend", "metarill_uni_admin", "tests", "customPageAdminType.test.mjs"));
            await NonRedundantApplicationFixture.RunAsync(node);
        }
        finally
        {
            await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }
}
