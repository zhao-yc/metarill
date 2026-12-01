using System.Globalization;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed partial class LocalGenerationUpdateTests
{
    /// <summary>真实候选和应用保留其他页面草稿、项目设置及本机手写扩展。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Single_page_request_applies_existing_or_new_page_without_other_drafts(bool creating, bool management)
    {
        Directory.CreateDirectory(root);
        var baseline = Catalog();
        var first = baseline.ConfigPages.Single();
        const string secondId = "2200000000090000001";
        if (creating) AddScopedFixturePage(baseline, "2200000000090000002", "旧同表页面");
        else AddScopedFixturePage(baseline, secondId, "旧同表页面");
        var target = Path.Combine(root, "target");
        var candidate = Path.Combine(root, "candidate");
        var packager = new ApplicationPackager();
        if (management) packager.CreateManagement(baseline, target, "Example.LocalUpdate", SourceRoot(), first.YzAdminTypeId);
        else packager.Create(baseline, target, "Example.LocalUpdate", SourceRoot());

        var source = JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(baseline, Json), Json)!;
        var selectedId = creating ? secondId : first.Id;
        var unrelated = source.ConfigPages.Last();
        unrelated.Name = "同表其他页尚未发布的名字";
        unrelated.PageSize = 188;
        source.YzProjectName = "项目草稿名称";
        const string display = "本次单页生成";
        if (creating) AddScopedFixturePage(source, secondId, display);
        var selected = source.ConfigPages.Single(page => page.Id == selectedId);
        selected.Name = display;
        selected.PageSize = 77;
        var request = LocalGenerationUpdater.CreateRequest(source, "generate-single-page", configPageId: selectedId);
        Assert.Equal(3, request.SchemaVersion);
        Assert.Equal(selectedId, request.ConfigPageId);
        var requestPath = Path.Combine(root, "request.json");
        File.WriteAllText(requestPath, JsonSerializer.Serialize(request, Json));
        var planPath = Path.Combine(root, "plan.json");
        var partial = Path.Combine(target, "backend/generated/Services/DemoCustomerService.cs");
        File.AppendAllText(partial, "\n// 手写扩展\n");
        var partialBefore = File.ReadAllBytes(partial);
        var siblingFile = Path.Combine(target, "frontend/pages/yzp/demo_customer-list-" + unrelated.Id + ".vue");
        var siblingBefore = File.ReadAllBytes(siblingFile);
        var before = SourceSnapshot(target);
        var updater = new LocalGenerationUpdater();
        var prepared = updater.PrepareRequest(requestPath, target, candidate, SourceRoot(), planPath);
        Assert.Equal("preview-ready", prepared.Status);
        Assert.Equal(before, SourceSnapshot(target));
        Assert.Equal(["generate-single-page"], prepared.Plan.Actions);
        Assert.Equal(selectedId, prepared.Plan.ConfigPageId);
        Assert.DoesNotContain(prepared.Plan.Files, file => file.Action != "preserve" && file.Path.Contains(unrelated.Id, StringComparison.Ordinal));
        var read = LocalGenerationUpdater.ReadPlan(planPath);
        Assert.Equal("committed", updater.Apply(read, read.PlanSha256).Status);
        Assert.Equal(partialBefore, File.ReadAllBytes(partial));
        Assert.Equal(siblingBefore, File.ReadAllBytes(siblingFile));

        var catalogPath = management ? "backend/metadata/application-source.json" : "backend/metadata/project.json";
        var released = JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(Path.Combine(target, catalogPath)), Json)!;
        Assert.Equal(display, released.ConfigPages.Single(page => page.Id == selectedId).Name);
        Assert.Equal(77, released.ConfigPages.Single(page => page.Id == selectedId).PageSize);
        Assert.Equal("旧同表页面", released.ConfigPages.Single(page => page.Id == unrelated.Id).Name);
        Assert.Equal(baseline.YzProjectName, released.YzProjectName);
        Assert.Contains(selectedId, File.ReadAllText(Path.Combine(target, "frontend/pages.json")));
        Assert.Equal("committed", updater.InspectApplicationStatus(target, read, read.PlanSha256).Status);
    }

    /// <summary>来自完整打包器的合法候选也不能把同表其他页面或运行时范围混入单页动作。</summary>
    [Fact]
    public void Single_page_preview_rejects_a_valid_full_candidate_with_unrelated_changes()
    {
        var baseline = Catalog();
        const string sibling = "2200000000090000001";
        AddScopedFixturePage(baseline, sibling, "未修改页面");
        var current = JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(baseline, Json), Json)!;
        current.ConfigPages.Single(page => page.Id == sibling).Name = "另一个页面的编辑";
        var (target, candidate) = Packages(baseline, current);
        var pageId = baseline.ConfigPages[0].Id;
        var updater = new LocalGenerationUpdater();
        var before = SourceSnapshot(target);
        var refused = Assert.Throws<InvalidOperationException>(() =>
            updater.Preview(target, candidate, ["generate-single-page"], configPageId: pageId));
        Assert.Contains("范围外", refused.Message);
        Assert.Throws<InvalidOperationException>(() =>
            updater.Preview(target, candidate, ["generate-single-page", "sync-runtime"], configPageId: pageId));
        Assert.Throws<InvalidOperationException>(() => LocalGenerationUpdater.CreateRequest(current, "generate-single-page"));
        Assert.Throws<InvalidOperationException>(() => LocalGenerationUpdater.CreateRequest(current, "generate-all-page", configPageId: pageId));
        Assert.Equal(before, SourceSnapshot(target));
    }

    private static void AddScopedFixturePage(MetadataCatalog catalog, string id, string name)
    {
        var origin = catalog.ConfigPages[0];
        var page = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(origin, Json), Json)!;
        page.Id = id;
        page.Name = name;
        catalog.ConfigPages.Add(page);
        var fields = catalog.ConfigPageColumns.Where(field => field.ConfigPageId == origin.Id).ToArray();
        for (var index = 0; index < fields.Length; index++)
        {
            var field = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(fields[index], Json), Json)!;
            var range = long.Parse(id, CultureInfo.InvariantCulture) % 1_000_000;
            field.Id = (6400000000000000000L + range * 1000 + index + 1).ToString(CultureInfo.InvariantCulture);
            field.ConfigPageId = id;
            catalog.ConfigPageColumns.Add(field);
        }
    }
}
