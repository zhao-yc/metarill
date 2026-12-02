using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed partial class FrontendPackagerTests
{
    private const string ControlTag = "yzp-stock-label";
    private const string ControlFile = "components/yzp-stock-label/yzp-stock-label.vue";
    private const string ControlHelper = "common/format-stock.mjs";
    private const string ControlText = "common/stock-caption.mjs";
    private const string ControlUnrelated = "common/unrelated.mjs";
    private const string SharedButton = "components/yz-button/yz-button.vue";
    private static readonly byte[] ControlSource = Encoding.UTF8.GetBytes("""
        <template><YzButton :disabled="readonly" @click="$emit('receive', { ...entity, name: stockLabel })">{{ stockLabel }}</YzButton></template>
        <script setup>
        import YzButton from '@/components/yz-button/yz-button.vue'
        import { stockLabel } from '@/common/format-stock.mjs'
        defineProps({ entity: Object, readonly: Boolean, recordId: String })
        defineEmits(['receive'])
        </script>
        """);

    /// <summary>普通包、完整管理包都使用页级覆盖的原标签和开发者源码。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Custom_detail_control_publishes_from_explicit_frontend(bool management)
    {
        var app = Demo();
        var pageId = UseStockControl(app);
        var frontend = Path.Combine(root, "controls");
        WriteStockControl(frontend);
        var output = Path.Combine(root, "complete");
        var packager = new ApplicationPackager();
        if (management) packager.CreateManagement(app, output, "Example.StockControl", SourceRoot(), app.YzAdminTypes[0].Id, frontend);
        else packager.Create(app, output, "Example.StockControl", SourceRoot(), customFrontendRoot: frontend);

        var published = Path.Combine(output, "frontend");
        Assert.Equal(ControlSource, File.ReadAllBytes(Path.Combine(published, ControlFile)));
        var runtimeButton = File.ReadAllText(Path.Combine(SourceRoot(), "frontend/metarill_uni_admin", SharedButton)).Replace("\r\n", "\n");
        Assert.Equal(runtimeButton, File.ReadAllText(Path.Combine(published, SharedButton)));
        Assert.False(File.Exists(Path.Combine(published, ControlUnrelated)));
        var detail = File.ReadAllText(Directory.GetFiles(Path.Combine(published, "pages/yzp"), "*-detail-" + pageId + ".vue").Single());
        Assert.Contains("<" + ControlTag + " v-if='!nameReadOnly'", detail);
        Assert.Contains(":entity=\"entity\" :record-id=\"id\" :readonly=\"nameReadOnly\" @receive=\"receive", detail);
        Assert.DoesNotContain("yzp-unused-table-default", detail);
        var list = File.ReadAllText(Directory.GetFiles(Path.Combine(published, "pages/yzp"), "*-list-" + pageId + ".vue").Single());
        Assert.Contains("v-model='filters.name'", list);
        using var ownership = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(published, ".metarill-frontend.json")));
        var files = ownership.RootElement.GetProperty("customFiles").EnumerateArray().Select(item => item.GetString());
        Assert.Equal(new[] { ControlHelper, ControlText, ControlFile }, files);
        var verification = await VerifyFrontendAsync(published);
        Assert.True(verification.Code == 0, verification.Error);
    }

    /// <summary>按页或项目更新都登记本机组件并保留源码；单页另核对实际依赖范围。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Local_update_adopts_control_and_transitive_imports_without_writing_sources(bool singlePage)
    {
        var app = Demo();
        var target = Path.Combine(root, "target");
        new ApplicationPackager().Create(app, target, "Example.LocalStockControl", SourceRoot());
        var local = Path.Combine(target, "frontend");
        WriteStockControl(local, includeUnrelated: singlePage);
        var pageId = UseStockControl(app);
        var request = Path.Combine(root, "request.json");
        var requestedPage = singlePage ? pageId : null;
        var requestBody = LocalGenerationUpdater.CreateRequest(app, singlePage ? "generate-single-page" : "generate-project-config", configPageId: requestedPage);
        File.WriteAllText(request, JsonSerializer.Serialize(requestBody, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var updater = new LocalGenerationUpdater();
        if (singlePage)
        {
            var unrelated = Assert.Throws<InvalidOperationException>(() => updater.PrepareRequest(request, target,
                Path.Combine(root, "extra-candidate"), SourceRoot(), Path.Combine(root, "extra-plan.json")));
            Assert.Contains("与本页定制控件无关", unrelated.Message);
            WriteStockControl(local);
        }

        var prepared = updater.PrepareRequest(request, target, Path.Combine(root, "candidate"), SourceRoot(), Path.Combine(root, "plan.json"));
        if (singlePage) Assert.True(prepared.Plan.CanApply);
        string[] actions = singlePage ? ["generate-single-page"] : ["generate-project-config", "generate-all-page", "sync-runtime"];
        var plan = prepared.Plan.CanApply ? prepared.Plan : updater.Preview(target, prepared.CandidateDirectory, actions, configPageId: requestedPage);
        Assert.True(plan.CanApply);
        foreach (var path in new[] { ControlFile, ControlHelper, ControlText })
            Assert.Contains(plan.Files, item => item.Path == "frontend/" + path && item.Action == "preserve");
        Assert.DoesNotContain(plan.Files, item => item.Path == "frontend/" + ControlUnrelated);
        File.AppendAllText(Path.Combine(local, ControlText), "\n// 修改发生在预览之后");
        Assert.Throws<InvalidOperationException>(() => updater.Apply(plan, plan.PlanSha256));
        WriteStockControl(local);
        updater.Apply(plan, plan.PlanSha256);
        Assert.Equal(ControlSource, File.ReadAllBytes(Path.Combine(local, ControlFile)));
        Assert.Equal(app.YzProjectId, updater.InspectTarget(target).ProjectId);
        Assert.All(updater.Preview(target, prepared.CandidateDirectory, actions, configPageId: requestedPage).Files,
            item => Assert.Equal("preserve", item.Action));
    }

    /// <summary>文件存在仍须通过组件命名、保留标签和静态导入边界。</summary>
    [Theory]
    [InlineData("path", "组件名称无效")]
    [InlineData("fixed", "不能覆盖固定前端组件")]
    [InlineData("missing", "自定义控件源码缺失")]
    [InlineData("import", "缺少前端依赖")]
    public void Custom_control_with_invalid_source_contract_is_rejected(string scenario, string reason)
    {
        var app = Demo();
        var source = Path.Combine(root, "sources");
        var output = Path.Combine(root, "blocked-control");
        UseStockControl(app, scenario switch { "path" => "yzp-../../a", "fixed" => "yzp-popup", "missing" => "yzp-not-present", _ => ControlTag });
        WriteStockControl(source);
        if (scenario == "import") File.WriteAllText(Path.Combine(source, "metarill-custom-frontend.json"), "[]");
        var denied = Assert.Throws<InvalidOperationException>(() => new ApplicationPackager().Create(app, output, "Example.BadControl", SourceRoot(), customFrontendRoot: source));
        Assert.Contains(reason, denied.Message);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateDirectories(root, "blocked-control.staging-*"));
    }

    private static string UseStockControl(MetadataCatalog catalog, string tag = ControlTag)
    {
        var column = catalog.ConfigColumns.Single(column => column.ColumnName == "name");
        column.ControlKind = "CustomControl";
        column.ControlDetail = "yzp-unused-table-default";
        var field = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == column.Id);
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(tag);
        return field.ConfigPageId;
    }

    private static void WriteStockControl(string source, bool includeUnrelated = false)
    {
        Directory.CreateDirectory(Path.Combine(source, "components", ControlTag));
        Directory.CreateDirectory(Path.Combine(source, "common"));
        File.WriteAllBytes(Path.Combine(source, ControlFile), ControlSource);
        File.WriteAllText(Path.Combine(source, ControlHelper), "export { stockLabel } from './stock-caption.mjs'\n");
        File.WriteAllText(Path.Combine(source, ControlText), "export const stockLabel = '库存'\n");
        File.WriteAllText(Path.Combine(source, ControlUnrelated), "export const extra = true\n");
        var entries = includeUnrelated ? new[] { ControlHelper, ControlText, ControlUnrelated } : [ControlHelper, ControlText];
        File.WriteAllText(Path.Combine(source, "metarill-custom-frontend.json"), JsonSerializer.Serialize(entries));
    }
}
