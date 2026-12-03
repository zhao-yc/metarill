using System.Text.Json;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class OriginalListButtonContextTests
{
    /// <summary>生成的行内和批量按钮只能提交在原列表确认的操作。</summary>
    [Fact]
    public async Task Original_business_buttons_keep_the_opening_list_and_selection()
    {
        var catalog = NonRedundantGeneratedFixture.Catalog("button_scope");
        catalog.ConfigButtons.AddRange(new[]
        {
            JsonSerializer.SerializeToElement(new { id = "batch", configPageId = "101", name = "批量确认", place = "List",
                isBatchSelectButton = 1, isNeedConfirm = 1, confirmMsg = "确认这批记录？", actionType = 1, sql = "/admin/custom/confirm" }),
            JsonSerializer.SerializeToElement(new { id = "row", configPageId = "101", name = "行内确认", place = "EditAndGrid",
                isNeedConfirm = 1, confirmMsg = "确认这条记录？", actionType = 1 }),
            JsonSerializer.SerializeToElement(new { id = "page", configPageId = "101", name = "站内页面", place = "List",
                isNeedConfirm = 1, actionType = 2, sql = "pages/custom/sample" }),
            JsonSerializer.SerializeToElement(new { id = "link", configPageId = "101", name = "外部地址", place = "List",
                isNeedConfirm = 1, actionType = 3, sql = "https://example.test/action" })
        });
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-button-context");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.ButtonContext");
            var probe = NonRedundantApplicationFixture.Start("node", output);
            probe.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(), "OriginalListButtonContextProbe.mjs"));
            probe.ArgumentList.Add(Path.Combine(output, "frontend/pages/yzp/button_scope_order-list-101.vue"));
            await NonRedundantApplicationFixture.RunAsync(probe);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }
    }
}
