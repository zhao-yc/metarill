using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed partial class LocalGenerationUpdateTests
{
    /// <summary>原整项目动作保留零页表的旧源码，同时生成有页表和新零页表，撤下的页面不再参与宿主编译。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Whole_project_generation_retains_retired_pages_and_keeps_published_scope(bool management)
    {
        Directory.CreateDirectory(root);
        var baseline = Catalog();
        var oldPage = baseline.ConfigPages.Single();
        var activePage = AddActiveTable(baseline);
        var next = JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(baseline, Json), Json)!;
        next.ConfigPages.RemoveAll(page => page.Id == oldPage.Id);
        next.ConfigPageColumns.RemoveAll(column => column.ConfigPageId == oldPage.Id);
        next.ConfigMenus.RemoveAll(menu => menu.ConfigPageId == oldPage.Id);
        next.ConfigPages.Single(page => page.Id == activePage.Id).Name = "仍在发布的页面";
        next.ConfigColumns.Add(new() { Id = "2200000000090000160", ConfigTableId = oldPage.ConfigTableId,
            ColumnName = "new_note", Name = "说明", LogicalType = "varchar", YzProjectId = next.YzProjectId });
        const string newTableId = "2200000000090000161";
        next.ConfigTables.Add(new() { Id = newTableId, TableName = "model_only", Name = "模型表", YzProjectId = next.YzProjectId });
        next.ConfigColumns.Add(new() { Id = "2200000000090000162", ConfigTableId = newTableId, ColumnName = "id",
            Name = "ID", LogicalType = "bigint", YzProjectId = next.YzProjectId });
        var target = Path.Combine(root, "target");
        var candidate = Path.Combine(root, "candidate");
        if (management) new ApplicationPackager().CreateManagement(baseline, target, "Example.LocalUpdate", SourceRoot(), oldPage.YzAdminTypeId);
        else new ApplicationPackager().Create(baseline, target, "Example.LocalUpdate", SourceRoot());
        if (!management)
        {
            const string hostProject = "backend/Application.Host/Application.Host.csproj";
            var path = Path.Combine(target, hostProject);
            var legacy = File.ReadAllLines(path).Where(line => !line.Contains(".metarill-retired-pages.targets", StringComparison.Ordinal));
            File.WriteAllText(path, string.Join('\n', legacy) + "\n");
            Rehash(target, hostProject);
        }
        var oldController = $"backend/generated/Controllers/DemoCustomerPage{oldPage.Id}Controller.g.cs";
        var oldVue = $"frontend/pages/yzp/demo_customer-list-{oldPage.Id}.vue";
        var sourceFiles = new[] { oldController, oldVue, "backend/generated/" + oldVue, "backend/generated/Services/DemoCustomerService.cs" };
        File.AppendAllText(Path.Combine(target, sourceFiles[^1]), "\n// 本机保留的手写扩展。\n");
        var preserved = sourceFiles.ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(target, path)));
        var before = SourceSnapshot(target);
        var request = LocalGenerationUpdater.CreateRequest(next, "generate-all-page");
        var input = Path.Combine(root, "request.json");
        File.WriteAllText(input, JsonSerializer.Serialize(request, Json));
        var updater = new LocalGenerationUpdater();
        var prepared = updater.PrepareRequest(input, target, candidate, SourceRoot(), Path.Combine(root, "plan.json"));
        Assert.Contains("generate-project-config", prepared.Plan.RequiredActions);
        if (!management) Assert.Contains("sync-runtime", prepared.Plan.RequiredActions);
        Assert.DoesNotContain(prepared.Plan.Files, file => file.Path == oldController && file.Action != "preserve");
        Assert.Equal(before, SourceSnapshot(target));
        var configOnly = updater.Preview(target, candidate, ["generate-project-config"]);
        Assert.Contains("generate-all-page", configOnly.RequiredActions);
        var plan = updater.Preview(target, candidate, All);
        const string buildFilter = "backend/generated/.metarill-retired-pages.targets";
        Assert.Contains(plan.Files, file => file.Path == buildFilter && file.Action == "create");
        if (!management)
        {
            var interrupted = new LocalGenerationUpdater { AfterWrite = path =>
            {
                if (path == buildFilter) throw new IOException("测试编译清单与普通源码同事务回滚。");
            } };
            Assert.Throws<InvalidOperationException>(() => interrupted.Apply(plan, plan.PlanSha256));
            Assert.Equal(before, SourceSnapshot(target));
            Assert.Equal("rolled-back", updater.InspectApplicationStatus(target, plan, plan.PlanSha256).Status);
            File.AppendAllText(Path.Combine(target, sourceFiles[^1]), "\n// 回滚后继续开发。\n");
            preserved[sourceFiles[^1]] = File.ReadAllBytes(Path.Combine(target, sourceFiles[^1]));
            plan = updater.Preview(target, candidate, All);
        }
        Assert.Equal("committed", updater.Apply(plan, plan.PlanSha256).Status);
        Assert.Equal("committed", updater.InspectApplicationStatus(target, plan, plan.PlanSha256).Status);
        foreach (var (path, bytes) in preserved) Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(target, path)));
        Assert.Contains("NewNote", File.ReadAllText(Path.Combine(target, "backend/generated/Entities/DemoCustomer.g.cs")));
        Assert.True(File.Exists(Path.Combine(target, "backend/generated/Entities/ModelOnly.g.cs")));
        var routes = File.ReadAllText(Path.Combine(target, "frontend/pages.json"));
        using var routeDocument = JsonDocument.Parse(routes);
        Assert.Contains(routeDocument.RootElement.GetProperty("pages").EnumerateArray(), route =>
            route.GetProperty("path").GetString() == "pages/yzp/active_customer-list-" + activePage.Id &&
            route.GetProperty("style").GetProperty("navigationBarTitleText").GetString() == "仍在发布的页面");
        Assert.DoesNotContain(oldPage.Id, routes);
        var effectiveCatalog = File.ReadAllText(Path.Combine(target, "backend/metadata/project.json"));
        Assert.DoesNotContain(oldPage.Id, effectiveCatalog);
        Assert.Equal(baseline.YzProjectId, updater.InspectTarget(target).ProjectId);
        Assert.All(updater.Preview(target, candidate, All).Files, file => Assert.Equal("preserve", file.Action));

        var compilation = await CompileItems(target);
        Assert.DoesNotContain(Path.GetFileName(oldController), compilation);
        Assert.Contains($"ActiveCustomerPage{activePage.Id}Controller.g.cs", compilation);
        if (management) return;

        // 回到有效页配置时，同一个原目录恢复受管生成和编译。
        next.ConfigPages.Add(oldPage);
        next.ConfigPageColumns.AddRange(baseline.ConfigPageColumns.Where(column => column.ConfigPageId == oldPage.Id));
        var reactivation = LocalGenerationUpdater.CreateRequest(next, "generate-single-page", configPageId: oldPage.Id);
        var reactivationPath = Path.Combine(root, "reactivate.json");
        File.WriteAllText(reactivationPath, JsonSerializer.Serialize(reactivation, Json));
        var reactivationPlan = updater.PrepareRequest(reactivationPath, target, Path.Combine(root, "active-candidate"),
            SourceRoot(), Path.Combine(root, "reactivate-plan.json")).Plan;
        Assert.Contains(reactivationPlan.Files, file => file.Path == buildFilter && file.Action == "delete");
        Assert.Equal("committed", updater.Apply(reactivationPlan, reactivationPlan.PlanSha256).Status);
        Assert.Contains(Path.GetFileName(oldController), await CompileItems(target));
        Assert.Contains(oldPage.Id, File.ReadAllText(Path.Combine(target, "frontend/pages.json")));
    }

    /// <summary>真实包准备两个独立业务表，第二表继续走标准生成。</summary>
    private static PageMetadata AddActiveTable(MetadataCatalog catalog)
    {
        var copy = Catalog();
        var table = copy.ConfigTables.Single();
        table.Id = "2200000000090000170";
        table.TableName = "active_customer";
        var page = copy.ConfigPages.Single();
        page.Id = "2200000000090000171";
        page.ConfigTableId = table.Id;
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in copy.ConfigColumns)
        {
            var id = (long.Parse(column.Id, CultureInfo.InvariantCulture) + 9_000_000_000).ToString(CultureInfo.InvariantCulture);
            ids.Add(column.Id, id);
            column.Id = id;
            column.ConfigTableId = table.Id;
        }
        foreach (var column in copy.ConfigPageColumns)
        {
            column.Id = (long.Parse(column.Id, CultureInfo.InvariantCulture) + 9_000_000_000).ToString(CultureInfo.InvariantCulture);
            column.ConfigPageId = page.Id;
            if (ids.TryGetValue(column.ConfigColumnId ?? "", out var columnId)) column.ConfigColumnId = columnId;
        }
        catalog.ConfigTables.Add(table);
        catalog.ConfigColumns.AddRange(copy.ConfigColumns);
        catalog.ConfigPages.Add(page);
        catalog.ConfigPageColumns.AddRange(copy.ConfigPageColumns);
        return page;
    }

    private static async Task<string[]> CompileItems(string target)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        { WorkingDirectory = target, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "msbuild", "backend/Application.Host/Application.Host.csproj", "-nologo", "-getItem:Compile" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(true); throw; }
        var json = await output;
        Assert.True(process.ExitCode == 0, json + await errors);
        using var items = JsonDocument.Parse(json);
        return items.RootElement.GetProperty("Items").GetProperty("Compile").EnumerateArray()
            .Select(item => Path.GetFileName(item.GetProperty("FullPath").GetString())!).ToArray();
    }
}
