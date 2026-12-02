using System.Text.Json;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>普通文本按原LIKE模式生成，精确匹配与已确认的名称控件分支保持。</summary>
public sealed class PlainTextLikeGenerationTests
{
    /// <summary>两种存储共用普通筛选合同；元数据searchType=equal不能误走模式分支。</summary>
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(0, true, false)]
    [InlineData(1, true, false)]
    [InlineData(0, false, true)]
    [InlineData(1, false, true)]
    [InlineData(0, true, true)]
    [InlineData(1, true, true)]
    public void Physical_and_sparse_text_filters_use_pattern_only_when_declared(int redundant, bool exact, bool json)
    {
        var catalog=redundant==0?NonRedundantGeneratedFixture.Catalog("mt_plain_pattern"):GeneratorTests.Catalog();catalog.ConfigTables.Single(t=>t.Id=="1").IsRongyu=redundant;
        var name=catalog.ConfigColumns.Single(c=>c.ConfigTableId=="1"&&c.ColumnName=="name");var page=catalog.ConfigPages.Single(p=>p.ConfigTableId=="1");
        if (json)
        {
            name.LogicalType = "json";
            name.ColumnType = "json";
        }
        if(exact)catalog.ConfigPageColumns.Single(f=>f.ConfigPageId==page.Id&&f.ConfigColumnId==name.Id).Extra["searchType"]=JsonSerializer.SerializeToElement("equal");
        var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.TextPattern");var table=model.Tables.Single(t=>t.Source.Id=="1");var source=BackendRenderer.Render(model).Single(f=>f.Path=="Services/"+table.Name+"Service.g.cs").Content;
        Assert.DoesNotContain("entity.Name.Contains(value)",source);
        var marker=redundant==1?"StringNameQuery.ApplyPattern(session,query,entity => entity.Name,value!)":"new(\"name\",FixedReadComparison.LikePattern,";
        Assert.Equal(!exact,source.Contains(marker,StringComparison.Ordinal));
        Assert.Contains((exact?"string.IsNullOrWhiteSpace":"StringNameQuery.IsPatternBlank")+"(filter.Value.GetString())",source);Assert.Equal(before,JsonSerializer.Serialize(catalog));
    }

    /// <summary>联接 JSON 可按原文本或精确模式筛选，纯筛选字段不进入公开投影。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Joined_json_text_filter_uses_the_published_dictionary(bool exact, bool visible)
    {
        var catalog = JoinedJsonCatalog();
        var field = catalog.ConfigPageColumns.Single(item => item.ConfigPageId == "101" && item.ConfigColumnId == "16");
        field.IsShow = visible ? 1 : 0;
        field.IsEdit = 0;
        if (exact) field.Extra["searchType"] = JsonSerializer.SerializeToElement("equal");
        var before = JsonSerializer.Serialize(catalog);

        var model = GenerationModel.Create(catalog, "Example.JoinedJson");
        var table = model.Tables.Single(item => item.Source.Id == "1");
        var page = table.Pages.Single(item => item.Source.Id == "101");
        var read = NonRedundantReadCompilation.ForPage(model, table, page);
        Assert.Contains("customer_notes", read.Dependencies);
        Assert.Equal(visible, read.ReadOutputs.Contains("customer_notes", StringComparer.Ordinal));
        Assert.DoesNotContain(GenerationCapabilityAudit.Collect(model), gap => gap.Column == "customer_notes");
        var source = BackendRenderer.Render(model).Single(item => item.Path == "Services/" + table.Name + "Service.g.cs").Content;
        Assert.Contains($"new(\"customer_notes\",FixedReadComparison.{(exact ? "Equal" : "LikePattern")},", source);
        Assert.Equal(before, JsonSerializer.Serialize(catalog));
    }

    /// <summary>声明类型和实际终点须相符，文件描述仍不能通过联接变成普通文本筛选。</summary>
    [Theory]
    [InlineData("string", "", "联接 JSON 筛选必须解析到真实 JSON 字段")]
    [InlineData("json", "Upload", "联接 JSON 文本筛选不能使用受管数组")]
    public void Joined_json_text_filter_checks_the_terminal_contract(string type, string control, string expected)
    {
        var catalog = JoinedJsonCatalog();
        var target = catalog.ConfigColumns.Single(column => column.Id == "25");
        target.LogicalType = type;
        target.ColumnType = type == "json" ? "json" : "nvarchar";
        target.ControlKind = control;
        var model = GenerationModel.Create(catalog, "Example.JoinedJson");
        var table = model.Tables.Single(item => item.Source.Id == "1");
        var page = table.Pages.Single(item => item.Source.Id == "101");
        var error = Assert.Throws<InvalidOperationException>(() => NonRedundantReadCompilation.ForPage(model, table, page));
        Assert.Contains(expected, error.Message);
    }

    /// <summary>使用非冗余业务页的原单值联接，只把别名和实际终点改为 JSON。</summary>
    private static Metarill.Core.Metadata.MetadataCatalog JoinedJsonCatalog()
    {
        var catalog = NonRedundantGeneratedFixture.Catalog("mt_joined_json");
        foreach (var column in catalog.ConfigColumns.Where(column => column.Id is "16" or "25"))
        {
            column.LogicalType = "json";
            column.ColumnType = "json";
        }
        return catalog;
    }
}
