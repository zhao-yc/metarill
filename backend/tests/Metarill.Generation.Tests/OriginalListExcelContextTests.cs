using System.Text.Json;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class OriginalListExcelContextTests
{
    /// <summary>平台的原字段子页与生成业务页使用相同的列表和导出上下文。</summary>
    [Fact]
    public async Task Original_platform_column_list_keeps_its_current_parent_and_session()
    {
        var probe = NonRedundantApplicationFixture.Start("node", NonRedundantApplicationFixture.Root());
        probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(), "OriginalPlatformColumnListProbe.mjs"));
        await NonRedundantApplicationFixture.RunAsync(probe);
    }

    /// <summary>实际生成的子页必须在原父级和身份下完成 Excel 选择及回执。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Original_excel_actions_keep_the_opening_list_context(bool custom)
    {
        var catalog = NonRedundantGeneratedFixture.Catalog("excel_scope");
        var page = catalog.ConfigPages.Single(item => item.Id == "101");
        page.IsImport = 1;
        page.IsExport = 1;
        if (custom) page.Extra["importMethod"] = JsonSerializer.SerializeToElement("custom");
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-excel-context");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.ExcelContext");
            var probe = NonRedundantApplicationFixture.Start("node", output);
            probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(), "OriginalListExcelContextProbe.mjs"));
            probe.ArgumentList.Add(Path.Combine(output, "frontend/pages/yzp/excel_scope_order-list-101.vue"));
            probe.ArgumentList.Add(NonRedundantApplicationFixture.Root());
            probe.ArgumentList.Add(custom ? "custom" : "standard");
            await NonRedundantApplicationFixture.RunAsync(probe);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }
}
