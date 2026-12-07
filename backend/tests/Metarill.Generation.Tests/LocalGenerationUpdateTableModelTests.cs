using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed partial class LocalGenerationUpdateTests
{
    /// <summary>真实完整包的按表请求补齐模型，老页面源码和工程手写文件按字节保留。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Table_model_request_updates_backend_without_replacing_installed_pages(bool newTable, bool management)
    {
        Directory.CreateDirectory(root);
        var baseline = Catalog();
        var originalPage = baseline.ConfigPages.Single();
        var source = JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(baseline, Json), Json)!;
        var selectedTable = originalPage.ConfigTableId;
        var name = "DemoCustomer";
        var table = source.ConfigTables.Single();
        if (newTable)
        {
            selectedTable = "2200000000090000131";
            var id = source.ConfigColumns.Single(column => column.ColumnName == "id");
            source.ConfigTables.Add(new() { Id = selectedTable, TableName = "table_model_sample", Name = "零配置页表", YzProjectId = source.YzProjectId });
            source.ConfigColumns.Add(new() { Id = "2200000000090000132", ConfigTableId = selectedTable, ColumnName = "id", LogicalType = id.LogicalType, YzProjectId = source.YzProjectId });
            name = "TableModelSample";
            source.ConfigPages.Single().PageSize = 115;
        }
        else
        {
            source.ConfigPages.Clear();
            source.ConfigPageColumns.Clear();
            source.ConfigMenus.Clear();
        }
        source.ConfigColumns.Add(new() { Id = "2200000000090000133", ConfigTableId = selectedTable, ColumnName = "new_note",
            Name = "说明", LogicalType = "varchar", YzProjectId = source.YzProjectId });
        source.YzProjectName = "尚未发布的项目名称";
        var target = Path.Combine(root, "target");
        var candidate = Path.Combine(root, "candidate");
        var packager = new ApplicationPackager();
        if (management) packager.CreateManagement(baseline, target, "Example.LocalUpdate", SourceRoot(), originalPage.YzAdminTypeId);
        else packager.Create(baseline, target, "Example.LocalUpdate", SourceRoot());
        var partial = Path.Combine(target, $"backend/generated/Services/{name}Service.cs");
        if (!newTable) File.AppendAllText(partial, "\n// 本机手写内容\n");
        var before = SourceSnapshot(target);
        var request = LocalGenerationUpdater.CreateRequest(source, "generate-single-page", configTableId: selectedTable);
        Assert.Equal(5, request.SchemaVersion);
        var requestPath = Path.Combine(root, "request.json");
        File.WriteAllText(requestPath, JsonSerializer.Serialize(request, Json));
        var planPath = Path.Combine(root, "plan.json");
        var updater = new LocalGenerationUpdater();
        var prepared = updater.PrepareRequest(requestPath, target, candidate, SourceRoot(), planPath);
        Assert.Equal("preview-ready", prepared.Status);
        Assert.Equal(before, SourceSnapshot(target));
        Assert.Equal(selectedTable, prepared.Plan.ConfigTableId);
        Assert.Null(prepared.Plan.ConfigPageId);
        Assert.DoesNotContain(prepared.Plan.Files, file => file.Action != "preserve" &&
            (file.Path.StartsWith("frontend/", StringComparison.Ordinal) ||
             file.Path.Contains("/Controllers/", StringComparison.Ordinal) || file.Action == "delete"));
        var plan = LocalGenerationUpdater.ReadPlan(planPath);
        Assert.Equal("committed", updater.Apply(plan, plan.PlanSha256).Status);
        Assert.Equal("committed", updater.InspectApplicationStatus(target, plan, plan.PlanSha256).Status);
        Assert.Equal(baseline.YzProjectId, updater.InspectTarget(target).ProjectId);
        var after = SourceSnapshot(target);
        Assert.Equal(before.Split('\n').Where(IsProtected), after.Split('\n').Where(IsProtected));
        Assert.Contains("NewNote", File.ReadAllText(Path.Combine(target, $"backend/generated/Entities/{name}.g.cs")));
        if (!newTable) Assert.Contains("本机手写内容", File.ReadAllText(partial));
        Assert.Equal(selectedTable, LocalGenerationUpdater.ReadRequest(requestPath).ConfigTableId);
        Assert.Throws<InvalidOperationException>(() => LocalGenerationUpdater.CreateRequest(baseline, "generate-single-page", configTableId: originalPage.ConfigTableId));
        Assert.Throws<InvalidOperationException>(() => LocalGenerationUpdater.CreateRequest(source, "generate-single-page",
            configPageId: originalPage.Id, configTableId: selectedTable));
        Assert.Throws<InvalidOperationException>(() => updater.Preview(target, candidate, ["generate-single-page"], configTableId: "999"));

        static bool IsProtected(string entry)
        {
            var path = entry.Replace('\\', '/');
            return path.StartsWith("frontend/", StringComparison.Ordinal) || path.Contains("/Controllers/", StringComparison.Ordinal);
        }
    }
}
