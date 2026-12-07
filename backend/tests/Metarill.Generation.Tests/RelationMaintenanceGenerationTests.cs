using System.Text.Json;
using Metarill.Data;
using Metarill.Data.Relations;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>维护计划与主生成链、Foundation和完整宿主同步交付；不靠平台运行时解释私有配置。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class RelationMaintenanceGenerationTests
{
    /// <summary>发布后的独立维护目录仍按目标列配置读取简称，并将回填接到生成的 Service。</summary>
    [Theory]
    [InlineData(true, "customer.group_id")]
    [InlineData(false, "customer.group_id")]
    [InlineData(true, "\t CuStOmEr.GrOuP_ID \r\n")]
    [InlineData(false, "\t CuStOmEr.GrOuP_ID \r\n")]
    [InlineData(false, "\t MT_JOINED_COMPANION_PARTY_ID.GrOuP_ID \r\n", true)]
    public async Task Generated_maintenance_compiles_companion_from_target_display(bool explicitCompanion, string path,
        bool legacyStoredForeign = false)
    {
        const string prefix = "mt_joined_companion";
        const string projectNamespace = "Example.JoinedCompanion";
        var metadata = NonRedundantGeneratedFixture.Catalog(prefix);
        foreach (var table in metadata.ConfigTables)
            table.IsRongyu = 1;
        if (legacyStoredForeign)
        {
            var key = metadata.ConfigColumns.Single(column => column.Id == "15");
            key.ColumnName = prefix + "_party_id";
            key.LinkConfigTableId = "";
            key.ControlKind = "Text";
            key.ControlDetail = "";
            metadata.ConfigColumns.Single(column => column.Id == "16").Extra["columnFullName"] =
                JsonSerializer.SerializeToElement(prefix + "_party.notes");
            metadata.ConfigColumns.Single(column => column.Id == "17").Extra["columnFullName"] =
                JsonSerializer.SerializeToElement(prefix + "_party.amount");
        }
        metadata.ConfigColumns.AddRange([
            new() { Id = "112", ConfigTableId = "1", ColumnName = "customer_group_id", LogicalType = "int64",
                ControlKind = "List", LinkConfigTableId = "3", ControlDetail = """{"nameField":"name"}""",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement(path) } },
            new() { Id = "113", ConfigTableId = "1", ColumnName = "customer_group_name", LogicalType = "string", ColumnLength = "100" },
            new() { Id = "27", ConfigTableId = "2", ColumnName = "group_id", LogicalType = "int64",
                ControlKind = "List", LinkConfigTableId = "3", ControlDetail = """{"nameField":"caption"}""" },
            new() { Id = "28", ConfigTableId = "2", ColumnName = "group_caption", LogicalType = "string", ColumnLength = "100" },
            new() { Id = "35", ConfigTableId = "3", ColumnName = "caption", LogicalType = "string", ColumnLength = "100" }
        ]);
        if (!explicitCompanion) metadata.ConfigColumns.RemoveAll(column => column.Id == "113");
        var visible = metadata.ConfigPages.First(page => page.ConfigTableId == "1");
        metadata.ConfigPageColumns.Add(new() { Id = "90112", ConfigPageId = visible.Id, ConfigColumnId = "112", Name = "客户分组", IsShow = 1, IsEdit = 1 });
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-maintenance-joined-companion");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var generated = Path.Combine(directory, "generated");
        try
        {
            new CSharpGenerator().Generate(metadata, generated, projectNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var catalog = (RelationMaintenanceCatalog)assembly
                .GetType(projectNamespace + ".Generated.GeneratedRelationMaintenance", true)!
                .GetProperty("Catalog")!.GetValue(null)!;
            Assert.Contains("customer_group_name", catalog.MixedSourceColumns[prefix + "_order"]);
            var entity = assembly.GetType(projectNamespace + ".Generated.Entities.MtJoinedCompanionOrder", true)!;
            Assert.Equal(typeof(string), entity.GetProperty("CustomerGroupName")!.PropertyType);
            var vo = assembly.GetType(projectNamespace + ".Generated.VOs.MtJoinedCompanionOrderPage" + visible.Id + "Vo", true)!;
            var create = assembly.GetType(projectNamespace + ".Generated.DTOs.MtJoinedCompanionOrderPage" + visible.Id + "CreateRequest", true)!;
            Assert.Equal(!explicitCompanion, vo.GetProperty("CustomerGroupName") is not null);
            Assert.Null(create.GetProperty("CustomerGroupName"));
            var source = await File.ReadAllTextAsync(Path.Combine(generated, "Services/MtJoinedCompanionOrderService.g.cs"));
            var target = await File.ReadAllTextAsync(Path.Combine(generated, "Services/MtJoinedCompanionPartyService.g.cs"));
            Assert.Contains("relationPatch.ContainsKey(\"customer_group_name\")", source);
            Assert.Contains("ProjectRelationMutationPropagator(session).AfterMutationAsync", target);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>普通生成入口和发布目录均能回填目标主键，独立的同名前缀字段不进入更新。</summary>
    [Fact]
    public async Task Generated_maintenance_backfills_the_joined_primary_id()
    {
        const string projectNamespace = "Example.JoinedPrimaryId";
        const string prefix = "mt_joined_primary";
        var metadata = NonRedundantGeneratedFixture.Catalog(prefix);
        metadata.ConfigTables.Single(table => table.Id == "1").IsRongyu = 1;
        metadata.ConfigColumns.AddRange([
            new() { Id = "112", ConfigTableId = "1", ColumnName = "customer_copy_id", LogicalType = "int64",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("customer.id") } },
            new() { Id = "113", ConfigTableId = "1", ColumnName = "customer_copy_name", LogicalType = "string", ColumnLength = "100" }
        ]);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-maintenance-joined-primary");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var generated = Path.Combine(directory, "generated");
        try
        {
            new CSharpGenerator().Generate(metadata, generated, projectNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var catalog = (RelationMaintenanceCatalog)assembly.GetType(projectNamespace + ".Generated.GeneratedRelationMaintenance", true)!
                .GetProperty("Catalog")!.GetValue(null)!;
            var cachedFields = catalog.MixedSourceColumns[prefix + "_order"];
            Assert.Contains("customer_copy_id", cachedFields);
            Assert.DoesNotContain("customer_copy_name", cachedFields);
            var code = await File.ReadAllTextAsync(Path.Combine(generated, "Services/MtJoinedPrimaryOrderService.g.cs"));
            Assert.Contains("relationPatch.ContainsKey(\"customer_copy_id\")", code);
            Assert.DoesNotContain("relationPatch.ContainsKey(\"customer_copy_name\")", code);
        }
        finally
        {
            if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>从实际生成程序集核对普通 JSON 和二进制副本的来源写入及目标变更接线。</summary>
    [Theory]
    [InlineData(false, "json", "")]
    [InlineData(true, "json", "")]
    [InlineData(false, "binary", "16")]
    [InlineData(true, "binary", "")]
    public async Task Generated_maintenance_publishes_native_value_cache(bool intermediate, string logicalType, string length)
    {
        const string prefix = "mt_value_cache";
        const string projectNamespace = "Example.ValueCache";
        var columnType = logicalType == "binary" ? "blob" : "json";
        var metadata = NonRedundantGeneratedFixture.Catalog(prefix);
        metadata.ConfigTables.Single(table => table.Id == "1").IsRongyu = 1;
        metadata.ConfigTables.Single(table => table.Id == "2").IsRongyu = intermediate ? 0 : 1;
        foreach (var column in metadata.ConfigColumns.Where(column => column.Id is "16" or "25"))
        {
            column.LogicalType = logicalType;
            column.ColumnType = columnType;
            column.ColumnLength = length;
        }
        if (intermediate)
        {
            var notes = metadata.ConfigColumns.Single(column => column.Id == "25");
            notes.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
            notes.Extra["columnFullName"] = JsonSerializer.SerializeToElement("group.payload");
            metadata.ConfigColumns.Add(new() { Id = "27", ConfigTableId = "2", ColumnName = "group_id", Name = "分组", LogicalType = "int64", ColumnType = "bigint", LinkConfigTableId = "3" });
            metadata.ConfigColumns.Add(new() { Id = "35", ConfigTableId = "3", ColumnName = "payload", Name = "内容", LogicalType = logicalType, ColumnType = columnType, ColumnLength = length });
            metadata.ConfigPageColumns.Add(new() { Id = "30135", ConfigPageId = "301", ConfigColumnId = "35", IsEdit = 1, IsShow = 1 });
        }
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-maintenance-native-value");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var generated = Path.Combine(directory, "generated");
        try
        {
            new CSharpGenerator().Generate(metadata, generated, projectNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var catalog = (RelationMaintenanceCatalog)assembly
                .GetType(projectNamespace + ".Generated.GeneratedRelationMaintenance", true)!
                .GetProperty("Catalog")!.GetValue(null)!;
            Assert.Contains("customer_notes", catalog.MixedSourceColumns[prefix + "_order"]);
            Assert.Contains(prefix + "_party", catalog.MixedTargets);
            Assert.Equal(intermediate, catalog.MixedTargets.Contains(prefix + "_group"));
            var terminalService = intermediate ? "MtValueCacheGroupService.g.cs" : "MtValueCachePartyService.g.cs";
            var terminal = await File.ReadAllTextAsync(Path.Combine(generated, "Services", terminalService));
            var source = await File.ReadAllTextAsync(Path.Combine(generated, "Services/MtValueCacheOrderService.g.cs"));
            Assert.Contains("ProjectRelationMutationPropagator(session).AfterMutationAsync", terminal);
            Assert.Contains("relationPatch.ContainsKey(\"customer_notes\")", source);
            if (logicalType == "binary")
                Assert.Equal(typeof(byte[]), assembly.GetType(projectNamespace + ".Generated.Entities.MtValueCacheOrder", true)!
                    .GetProperty("CustomerNotes")!.PropertyType);
        }
        finally
        {
            await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>两种多值控件、显式／自动和页级多个名称缓存均实际编译为可执行维护计划。</summary>
    [Theory][InlineData(false,false)][InlineData(false,true)][InlineData(true,false)][InlineData(true,true)]
    public async Task Generated_maintenance_plan_compiles_all_declared_and_automatic_names(bool checkbox,bool automatic)
    {
        var metadata=checkbox?DatabaseCheckboxGenerationTests.Catalog(false,automatic):MultiPageNameCacheTests.Catalog(automatic,false);var boundary=Path.Combine(Path.GetTempPath(),"metarill-maintenance-generation");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(metadata,Path.Combine(directory,"generated"),"Example.MaintenancePlan");var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);var plan=(RelationMaintenanceCatalog)assembly.GetType("Example.MaintenancePlan.Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null)!;Assert.Contains(plan.Tables,item=>item.Id=="2");using var database=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused"});using var cancel=new CancellationTokenSource();cancel.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new RelationMaintenanceExecutor(database).BackfillAsync(plan,"2",cancel.Token));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>直接生成的三个关系目录同样走发布脱敏，私有扩展键不能随C#源码外泄，原模型保持不变。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Embedded_relation_catalogs_redact_private_extension_configuration(bool nonRedundant)
    {
        const string marker="metarill-private-test-marker";var metadata=DatabaseCheckboxGenerationTests.Catalog(nonRedundant,true);metadata.ConfigTables[0].Extra["apiKey"]=System.Text.Json.JsonSerializer.SerializeToElement(marker);metadata.ConfigTables[0].Extra["publicNote"]=System.Text.Json.JsonSerializer.SerializeToElement("keep-public-setting");metadata.ConfigColumns[0].Extra["dataConfig"]=System.Text.Json.JsonSerializer.SerializeToElement("{\"connectionString\":\""+marker+"\"}");var before=System.Text.Json.JsonSerializer.Serialize(metadata);var boundary=Path.Combine(Path.GetTempPath(),"metarill-maintenance-redaction");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try{new CSharpGenerator().Generate(metadata,directory,"Example.RedactedRelations");var registration=await File.ReadAllTextAsync(Path.Combine(directory,"GeneratedRegistration.g.cs"));Assert.DoesNotContain(marker,registration);Assert.Contains("keep-public-setting",registration);Assert.Contains("GeneratedRelationMaintenance",registration);Assert.Contains(nonRedundant?"GeneratedNonRedundantReadCatalog":"GeneratedRelationMutation",registration);Assert.Equal(before,System.Text.Json.JsonSerializer.Serialize(metadata));}
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>项目品牌和导航变化不属于关系计划，不给原配置按钮引入额外的代码生成依赖。</summary>
    [Fact]
    public async Task Branding_and_navigation_changes_do_not_modify_relation_registration()
    {
        var metadata=MultiPageNameCacheTests.Catalog(true,false);var boundary=Path.Combine(Path.GetTempPath(),"metarill-relation-config-only");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(metadata,Path.Combine(directory,"before"),"Example.RelationConfiguration");metadata.YzProjectName="配置更新项目名";metadata.PrimaryColor="#aabbcc";metadata.ConfigMenus.Add(new(){Id="9001",YzProjectId=metadata.YzProjectId,YzAdminTypeId="5",Name="仅更新导航",Kind="DIRECTORY"});new CSharpGenerator().Generate(metadata,Path.Combine(directory,"after"),"Example.RelationConfiguration");Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(directory,"before/GeneratedRegistration.g.cs")),await File.ReadAllBytesAsync(Path.Combine(directory,"after/GeneratedRegistration.g.cs")));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>完整包编译原维护控制器与同版业务／适配器，再生成更新仍保护手写partial。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Full_application_builds_original_maintenance_routes_and_preserves_handwritten_code(bool checkbox)
    {
        var metadata=RedundantMultiNameCacheTests.Published(checkbox?DatabaseCheckboxGenerationTests.Catalog(false,true):MultiPageNameCacheTests.Catalog(true,false));metadata.ConfigMenus.Add(new(){Id="9001",YzProjectId=metadata.YzProjectId,YzAdminTypeId="5",Name="业务页",Kind="GENERATED_PAGE",ConfigPageId="201"});var root=NonRedundantApplicationFixture.Root();var boundary=Path.Combine(Path.GetTempPath(),"metarill-maintenance-package");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");
        try
        {
            new ApplicationPackager().Create(metadata,output,"Example.MaintenanceApplication",root);foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);Assert.Equal(File.ReadAllBytes(Path.Combine(root,"backend/src/Metarill.Api/Controllers/SystemMaintenanceController.cs")),File.ReadAllBytes(Path.Combine(output,"backend/Application.Host/SystemMaintenanceController.cs")));foreach(var file in new[]{"RelationMaintenanceCatalog.cs","RelationMaintenanceExecutor.cs"})Assert.Equal(File.ReadAllBytes(Path.Combine(root,"backend/src/Metarill.Data/Relations",file)),File.ReadAllBytes(Path.Combine(output,"src/Metarill.Data/Relations",file)));Assert.Equal(File.ReadAllBytes(Path.Combine(root,"backend/src/Metarill.Security/SystemMaintenanceBusiness.cs")),File.ReadAllBytes(Path.Combine(output,"src/Metarill.Security/SystemMaintenanceBusiness.cs")));var hand=Path.Combine(output,"backend/generated/Services/RelationSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 维护能力下发仍保留手写业务。\n");var bytes=await File.ReadAllBytesAsync(hand);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(metadata,candidate,"Example.MaintenanceApplication",root);var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(bytes,await File.ReadAllBytesAsync(hand));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>已登记的原维护页面应随完整包发布，本机更新首次创建后保留项目自有页面。</summary>
    [Theory]
    [InlineData("pages/custom/system_maintenance")]
    [InlineData("pages/main/system_maintenance")]
    public async Task Maintenance_page_is_seeded_for_the_published_route_and_preserved_on_update(string route)
    {
        var relative = "frontend/" + route + ".vue";
        const string projectNamespace = "Example.MaintenanceFrontend";
        var metadata = RedundantMultiNameCacheTests.Published(MultiPageNameCacheTests.Catalog(true, false));
        var root = NonRedundantApplicationFixture.Root();
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-maintenance-frontend");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var target = Path.Combine(directory, "target");
        var candidate = Path.Combine(directory, "candidate");
        var customizedCandidate = Path.Combine(directory, "customized");
        var packager = new ApplicationPackager();
        try
        {
            packager.Create(metadata, target, projectNamespace, root);
            Assert.False(File.Exists(Path.Combine(target, relative)));
            metadata.ConfigCustomPages.Add(new()
            {
                Id = "9002", Name = "系统维护", PagePath = route,
                YzProjectId = metadata.YzProjectId, YzAdminTypeId = "5",
                Extra = new() { ["isShowLeft"] = System.Text.Json.JsonSerializer.SerializeToElement(0) }
            });
            metadata.ConfigMenus.Add(new()
            {
                Id = "9003", Name = "系统维护", Kind = "CUSTOM_PAGE", ConfigCustomPageId = "9002",
                YzProjectId = metadata.YzProjectId, YzAdminTypeId = "5"
            });
            packager.Create(metadata, candidate, projectNamespace, root);
            var defaultPage = await File.ReadAllBytesAsync(Path.Combine(candidate, relative));
            var pageText = System.Text.Encoding.UTF8.GetString(defaultPage);
            Assert.Contains("回填联接字段值", pageText);
            Assert.Contains("<zxz-uni-data-select", pageText);
            Assert.Contains("@/common/yzp_runtime/systemMaintenance", pageText);
            Assert.Contains("<yzp-project-config-reload />", pageText);
            Assert.Contains("当前账号没有联接字段回填权限", pageText);
            var component = FrontendPackager.ProjectConfigurationReloadComponent;
            var releasedComponent = await File.ReadAllBytesAsync(Path.Combine(candidate, "frontend", component));
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(root, "frontend/metarill_uni_admin", component)), releasedComponent);
            Assert.Contains("/admin/sys/system_maintenance/project_config/reload", System.Text.Encoding.UTF8.GetString(releasedComponent));
            const string runtimePath = "frontend/common/yzp_runtime/systemMaintenance.js";
            var runtime = await File.ReadAllTextAsync(Path.Combine(candidate, runtimePath));
            Assert.Contains("/admin/sys/system_maintenance/tables", runtime);
            Assert.Contains("/admin/sys/system_maintenance/backfill_join_columns", runtime);
            using var pages = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(candidate, "frontend/pages.json")));
            var page = Assert.Single(pages.RootElement.GetProperty("pages").EnumerateArray(), item => item.GetProperty("path").GetString() == route);
            Assert.False(page.GetProperty("style").GetProperty("leftWindow").GetBoolean());

            var updater = new LocalGenerationUpdater();
            var actions = new[] { "generate-project-config", "sync-runtime", "generate-all-page" };
            var configOnly = updater.Preview(target, candidate, ["generate-project-config", "generate-all-page"]);
            Assert.Contains("sync-runtime", configOnly.RequiredActions);
            var plan = updater.Preview(target, candidate, actions);
            Assert.True(plan.CanApply);
            Assert.Contains(plan.Files, file => file.Path == relative && file.Action == "create" && file.Scope == "sync-runtime");
            updater.Apply(plan, plan.PlanSha256);
            Assert.Equal(runtime, await File.ReadAllTextAsync(Path.Combine(target, runtimePath)));
            var installed = Path.Combine(target, relative);
            Assert.Equal(defaultPage, await File.ReadAllBytesAsync(installed));

            await File.AppendAllTextAsync(installed, "\n<!-- 项目自定义维护说明 -->\n");
            var modified = await File.ReadAllBytesAsync(installed);
            packager.Create(metadata, customizedCandidate, projectNamespace, root, customFrontendRoot: Path.Combine(target, "frontend"));
            Assert.Equal(modified, await File.ReadAllBytesAsync(Path.Combine(customizedCandidate, relative)));
            var repeat = updater.Preview(target, customizedCandidate, ["sync-runtime"]);
            Assert.True(repeat.CanApply);
            Assert.Contains(repeat.Files, file => file.Path == relative && file.Action == "preserve");
            updater.Apply(repeat, repeat.PlanSha256);
            Assert.Equal(modified, await File.ReadAllBytesAsync(installed));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }
}
