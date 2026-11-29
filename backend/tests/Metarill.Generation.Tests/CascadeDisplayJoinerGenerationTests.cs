using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class CascadeDisplayJoinerGenerationTests
{
    /// <summary>旧字段和页面配置应生成可发布的原级联，并共用路径与 Excel 分隔符。</summary>
    [Theory]
    [InlineData(0, false, " \t", "/", false)]
    [InlineData(1, false, "\n\r", "/", true)]
    [InlineData(0, true, "\u001f", "/", true)]
    [InlineData(1, true, null, "/", true)]
    [InlineData(1, true, "\u00a0", "\u00a0", true)]
    [InlineData(0, false, " > ", " > ", true)]
    public void Original_cross_table_generates_the_same_joiner_for_web_and_excel(
        int redundant, bool shared, string? configured, string expected, bool pageOverride)
    {
        var catalog = SharedCrossTableSparseGenerationTests.Catalog("int64", "int64", prefix: "joiner_cross");
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = redundant;
        if (!shared)
        {
            catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "80");
            catalog.ConfigColumns.RemoveAll(column => column.Id == "80");
        }

        var model = Configure(catalog, configured, pageOverride);
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var plan = CrossTableWriteCompilation.ForService(model, table, page)
            .Single(item => item.Read.Source.Source.Id == "25");
        Assert.Null(CrossTableFrontendProof.Reason(model, page, plan));
        Assert.Equal(expected, plan.Read.Joiner);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var separator = JsonSerializer.Serialize(expected);
        Assert.Contains($"CrossTableExcelPath.ResolveAsync(text,{plan.Levels.Count},{separator},",
            CrossTableExcelRenderer.Helpers(model, table, page));
        Assert.Contains($"CrossTableExcelPath.Format(path,{plan.Levels.Count},{separator})",
            CrossTableExcelRenderer.Export(table, page, plan));

        var detail = OriginalUniappDetailRenderer.Render(model, table, page, []);
        Assert.Contains($"], {WebUtility.HtmlEncode(separator)})", detail);
        AssertComponentJoiner(detail, expected);
        AssertComponentJoiner(OriginalUniappListRenderer.Render(model, table, page), expected);
    }

    /// <summary>自树的候选、回显、筛选及 Excel 沿用原空值和非空值规则。</summary>
    [Theory]
    [InlineData("single", " \t", "/", false)]
    [InlineData("r0", "\u001c", "/", true)]
    [InlineData("r0", "\u202f", "\u202f", true)]
    [InlineData("single", "", "/", true)]
    [InlineData("single", " > ", " > ", false)]
    public void Original_self_tree_generates_the_same_joiner_for_web_and_excel(
        string mode, string configured, string expected, bool pageOverride)
    {
        var catalog = RedundantPhysicalSelfTreeTests.Catalog("joiner_self", "string", "int64", mode);
        var model = Configure(catalog, configured, pageOverride);
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var plan = CascadeTreeWriteCompilation.ForService(model, table, page)
            .Single(item => item.Read.Source.Source.Id == "25");
        Assert.Equal(expected, plan.Read.Joiner);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var separator = JsonSerializer.Serialize(expected);
        Assert.Contains($"CascadeTreeExcelPath.ResolveAsync(cell.ToString(),{separator},",
            CascadeTreeExcelRenderer.Readers(model, table, page));
        Assert.Contains($",{separator},async(text,ct)",
            CascadeTreeExcelRenderer.Export(model, table, page, [plan.Read.Source]));
        AssertComponentJoiner(OriginalUniappDetailRenderer.Render(model, table, page, []), expected);
        AssertComponentJoiner(OriginalUniappListRenderer.Render(model, table, page), expected);
    }

    /// <summary>表级值和页面覆盖分别验证，生成过程保留元数据原文。</summary>
    private static GenerationModel Configure(MetadataCatalog catalog, string? joiner, bool pageOverride)
    {
        var control = catalog.ConfigColumns.Single(column => column.Id == "25");
        var page = catalog.ConfigPages.Single(item => item.Id == "201");
        page.IsImport = page.IsExport = 1;
        page.Extra["importMethod"] = JsonSerializer.SerializeToElement("OnlyNew");
        page.Extra["exportMethod"] = JsonSerializer.SerializeToElement("list");
        var field = catalog.ConfigPageColumns.Single(item => item.ConfigPageId == "201" && item.ConfigColumnId == "25");
        field.IsShow = field.IsEdit = 1;
        field.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        var definition = JsonNode.Parse(control.ControlDetail)!.AsObject();
        definition["displayJoiner"] = joiner;
        if (pageOverride)
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(definition.ToJsonString());
        else
            control.ControlDetail = definition.ToJsonString();
        var original = JsonSerializer.Serialize(catalog);
        var model = GenerationModel.Create(catalog, "Example.CascadeJoiner");
        Assert.Equal(original, JsonSerializer.Serialize(catalog));
        return model;
    }

    /// <summary>读取原 Vue 的实际属性，避免仅凭后端生成计划判断页面已接通。</summary>
    private static void AssertComponentJoiner(string vue, string expected)
    {
        var control = Regex.Match(vue, @"<yzp-cascade-tree\b[^>]*:definition='([^']+)' request-url='[^']+/cascadeTreeOptions25'");
        Assert.True(control.Success);
        using var definition = JsonDocument.Parse(WebUtility.HtmlDecode(control.Groups[1].Value));
        Assert.Equal(expected, definition.RootElement.GetProperty("displayJoiner").GetString());
    }
}
