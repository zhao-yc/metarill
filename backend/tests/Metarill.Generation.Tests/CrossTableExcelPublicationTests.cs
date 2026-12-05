using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Core.Persistence;
using Metarill.Testing;
using ClosedXML.Excel;
using Metarill.Runtime.Exports;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>B121真实六模型的公开打包接线；实际Full构建与原资源核对不替代同包实库验收。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class CrossTableExcelPublicationTests
{
    /// <summary>独立配置编号和表名前缀也必须可发布，不能靠测试模型名称白名单放行。</summary>
    [Fact]
    public void Proven_R0_six_model_catalog_has_no_cross_excel_publication_gap()
    {
        var catalog = GlobalCachedCrossExcelNativePreparation.Catalog();
        var before = JsonSerializer.Serialize(catalog);
        var model = GenerationModel.Create(catalog, "Example.PublishedR0Excel");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        VerifyPathCapabilities(UniappRenderer.Render(model).Single(file => file.Path == "generation-capabilities.json").Content, true, true);
        Assert.Equal(before, JsonSerializer.Serialize(catalog));
    }

    /// <summary>页级分隔符贯通原Vue、路径接口和Excel，级联名称传播仍使用表级结构。</summary>
    [Theory]
    [InlineData("shared-r0", " > ", " > ")]
    [InlineData("shared-r1", " > ", " > ")]
    [InlineData("global-r1", " > ", " > ")]
    [InlineData("shared-r0", "", "/")]
    [InlineData("shared-r1", null, "/")]
    [InlineData("shared-r0", " > ", " > ", true)]
    public void Page_display_joiner_preserves_the_cross_table_storage_and_excel_contract(
        string profile, string? configured, string expected, bool legacyWhitespace = false)
    {
        const string columnId = "25";
        var catalog = CrossTableExcelSharedGenerationTests.Catalog(profile);
        var control = catalog.ConfigColumns.Single(column => column.Id == columnId);
        var field = catalog.ConfigPageColumns.Single(column => column.ConfigPageId == "201" && column.ConfigColumnId == columnId);
        var tableDefinition = control.ControlDetail;
        var overlay = JsonNode.Parse(tableDefinition)!.AsObject();
        overlay["displayJoiner"] = configured;
        if (legacyWhitespace)
        {
            overlay["levels"]![0]!["key"] = "\u00a0";
            overlay["levels"]![1]!["key"] = "\u001c";
        }
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay.ToJsonString());
        var before = JsonSerializer.Serialize(catalog);

        var model = GenerationModel.Create(catalog, "Example.PageCrossDisplay");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = table.Pages.Single(item => item.Source.Id == "201");
        var group = Assert.Single(SharedCrossTableCompilation.ForPage(model, table, page).Groups);
        Assert.Equal(2, group.Plans.Count);
        var primary = group.Plans.Single(plan => plan.Read.Source.Source.Id == columnId);
        Assert.Equal(expected, primary.Read.Joiner);
        if (legacyWhitespace)
        {
            Assert.Equal("\u00a0", primary.Read.Levels[0].Key);
            Assert.Equal(overlay["levels"]![1]!["table"]!.GetValue<string>(), primary.Read.Levels[1].Key);
        }
        Assert.Equal("/", group.Plans.Single(plan => plan.Read.Source.Source.Id != columnId).Read.Joiner);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var frontend = UniappRenderer.Render(model);
        var detail = Assert.Single(frontend, file => file.Path.EndsWith("-detail-201.vue", StringComparison.Ordinal)).Content;
        Assert.Contains("displayJoiner", detail);
        var detailJoiner = System.Security.SecurityElement.Escape(JsonSerializer.Serialize(expected));
        Assert.Contains($"readonlyDisplayText([entity.countryName,entity.areaName,entity.placeName], {detailJoiner})", detail);
        var excel = CrossTableExcelRenderer.Helpers(model, table, page);
        Assert.Contains("CrossExcelResolve201_" + columnId, excel);
        Assert.Contains("ResolveAsync(text,3," + JsonSerializer.Serialize(expected), excel);
        Assert.Equal(tableDefinition, control.ControlDetail);
        Assert.Equal(before, JsonSerializer.Serialize(catalog));
    }

    /// <summary>三级逻辑父范围均可发布，末级固定父键继续从原导入列排除。</summary>
    [Theory]
    [InlineData("country_id", "OnlyNew", "list", true)]
    [InlineData("country_id", "", "", true)]
    [InlineData("area_id", "OnlyNew", "list", true)]
    [InlineData("place_id", "OnlyNew", "list", false)]
    [InlineData("country_id", "OverWriteByFirstColumn", "list", true)]
    [InlineData("area_id", "OverWriteByFirstColumn", "list", true)]
    [InlineData("place_id", "OverWriteByFirstColumn", "list", false)]
    public void Proven_R0_logical_parents_publish_import_and_list_export(string parentColumn, string importMode, string exportMode, bool pathImport)
    {
        var catalog = ParentScopedCatalog(parentColumn, importMode, exportMode);
        var model = GenerationModel.Create(catalog, "Example.ParentCrossExcel");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        using var capabilities = JsonDocument.Parse(UniappRenderer.Render(model).Single(file => file.Path == "generation-capabilities.json").Content);
        var path = Assert.Single(capabilities.RootElement.GetProperty("supportedControlSubsets").EnumerateArray(),
            item => item.GetProperty("pageId").GetString() == "201" && item.GetProperty("columnId").GetString() == "25");
        Assert.True(path.GetProperty("sourceParentSupported").GetBoolean());
        Assert.Equal(pathImport, path.GetProperty("pathCellImportSupported").GetBoolean());
        Assert.True(path.GetProperty("pathCellExportSupported").GetBoolean());
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        if (!pathImport)
            Assert.Equal(new[] { "name", "amount" }, ImportRenderer.Columns(page).Select(column => column.Source.ColumnName));
        if (importMode == "OverWriteByFirstColumn")
            Assert.Contains("PageImportError.AmbiguousOverwrite", ImportRenderer.Service(model, table, page));
    }

    /// <summary>派生名称只参与路径转换，固定父范围仍由真实物理层级键绑定。</summary>
    [Theory]
    [InlineData("country_id", "OverWriteByFirstColumn", "edit", "mixed")]
    [InlineData("area_id", "OnlyNew", "list", "derived")]
    public async Task Derived_targets_publish_excel_in_fixed_logical_parent_scope(string parent, string importMode, string exportMode, string targets)
    {
        var catalog = ParentScopedCatalog(parent, importMode, exportMode);
        NonRedundantCrossTargetsTests.Apply(catalog, "cx_parent_excel", targets);
        const string ns = "Example.DerivedParentExcel";
        var model = GenerationModel.Create(catalog, ns);
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = Assert.Single(source.Pages);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        Assert.True(NonRedundantCrossParentCompilation.Enabled(model, source, page));
        Assert.Contains("CrossTargetRows201_25_1Async(actor,filters,2,currentRead,ct)", CrossTableExcelRenderer.Helpers(model, source, page));
        Assert.Contains("ValidateParents201Async(request.ParentId, actor, cancellationToken,includeManaged:false)", ImportRenderer.Service(model, source, page));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-derived-parent-excel");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(ns + ".Generated.Services.CxParentExcelSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>详情导出复用原页父范围和权限，投影包含详情专用列而排除列表专用列。</summary>
    [Theory]
    [InlineData("country_id", "OverWriteByFirstColumn")]
    [InlineData("area_id", "OverWriteByFirstColumn")]
    [InlineData("place_id", "OverWriteByFirstColumn")]
    [InlineData("country_id", "OnlyNew")]
    [InlineData("area_id", "OnlyNew")]
    [InlineData("place_id", "OnlyNew")]
    public void Proven_R0_logical_parents_publish_detail_export(string parentColumn, string importMode)
    {
        var catalog = ParentScopedCatalog(parentColumn, importMode, "edit");
        var model = GenerationModel.Create(catalog, "Example.ParentCrossExcel");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);

        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        Assert.True(ExportRenderer.IncludesColumn(page, table.Columns.Single(column => column.Source.Id == "25")));
        if (parentColumn != "place_id")
        {
            var detailOnly = table.Columns.Single(column => column.Source.Id == "28");
            Assert.Contains(detailOnly, page.DetailColumns);
            Assert.DoesNotContain(detailOnly, page.ListColumns);
            Assert.True(ExportRenderer.IncludesColumn(page, detailOnly));
        }
    }

    /// <summary>共享两条路径使用同一发布证明；被固定为父键的控件保持原导入列规则。</summary>
    [Theory]
    [InlineData("shared-r0", "area_id", "OnlyNew", "edit", true)]
    [InlineData("shared-r0", "area_id", "OverWriteByFirstColumn", "list", true)]
    [InlineData("short-r0", "country_id", "OnlyNew", "list", true)]
    [InlineData("shared-r0", "place_id", "OverWriteByFirstColumn", "edit", false)]
    public void Shared_R0_parent_paths_publish_original_excel(string profile,string parent,string import,string export,bool primaryImport)
    {
        var catalog=CrossTableExcelSharedGenerationTests.Catalog(profile);
        var source=catalog.ConfigPages.Single(page=>page.Id=="201");
        source.WhereSql+=$" AND {parent}=@parent_id";
        source.Extra["importMethod"]=JsonSerializer.SerializeToElement(import);
        source.Extra["exportMethod"]=JsonSerializer.SerializeToElement(export);
        var model=GenerationModel.Create(catalog,"Example.SharedParentExcel");
        var table=model.Tables.Single(candidate=>candidate.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        using var capabilities=JsonDocument.Parse(UniappRenderer.Render(model).Single(file=>file.Path=="generation-capabilities.json").Content);
        var controls=capabilities.RootElement.GetProperty("supportedControlSubsets").EnumerateArray()
            .Where(item=>item.GetProperty("pageId").GetString()=="201").ToArray();
        Assert.Equal(2,controls.Length);
        Assert.All(controls,control=>
        {
            Assert.True(control.GetProperty("sourceParentSupported").GetBoolean());
            Assert.True(control.GetProperty("pathCellExportSupported").GetBoolean());
            Assert.Equal(control.GetProperty("columnId").GetString()=="25"?primaryImport:true,
                control.GetProperty("pathCellImportSupported").GetBoolean());
        });
        var generatedImport=ImportRenderer.Service(model,table,page);
        if(import=="OverWriteByFirstColumn")
            Assert.Contains("PageImportError.AmbiguousOverwrite",generatedImport);
        if(primaryImport)
            Assert.DoesNotContain("ReadFixedCrossParent",generatedImport);
        else
        {
            Assert.Contains("fixedCrossParent ??= LoadFixedCrossParentAsync()",generatedImport);
            Assert.Contains("CrossReader201_25(actor,true,false)",generatedImport);
            Assert.Contains("path,clear,await readFixedCrossParent()",generatedImport);
            Assert.DoesNotContain("case \"主路径\"",generatedImport);
        }
    }

    /// <summary>未支持的覆盖键及未知导出模式保留门槛。</summary>
    [Theory]
    [InlineData("area_id", "OverWriteByFirstColumn", "list", CrossTableExcelRenderer.ImportAcceptancePending)]
    [InlineData("place_id", "OverWriteByFirstColumn", "list", CrossTableExcelRenderer.ImportAcceptancePending)]
    [InlineData("country_id", "OnlyNew", "unknown", CrossTableExcelRenderer.ExportAcceptancePending)]
    public void Unverified_R0_parent_paths_keep_publication_gaps(string parentColumn, string importMode, string exportMode, string expected)
    {
        var catalog = ParentScopedCatalog(parentColumn, importMode, exportMode);
        if (importMode == "OverWriteByFirstColumn")
            catalog.ConfigColumns.Single(column => column.Id == "22").LogicalType = "binary";
        var model = GenerationModel.Create(catalog, "Example.ParentCrossExcel");
        Assert.Contains(GenerationCapabilityAudit.Collect(model), gap => gap.PageId == "201" && gap.Reason == expected);
        Assert.Throws<InvalidOperationException>(() => new FrontendPackager().Validate(catalog));
    }

    /// <summary>复用原跨表模型及页字段，形成固定逻辑父范围；验收准备与公开打包使用同一目录。</summary>
    internal static MetadataCatalog ParentScopedCatalog(string parentColumn, string importMode, string exportMode)
    {
        var catalog = CrossTableExcelImportColumnsTests.Catalog("cx_parent_excel", "string");
        catalog.YzProjectName = "跨表级联来源父范围验收";
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 0;
        var page = catalog.ConfigPages.Single(page => page.Id == "201");
        page.Name = "来源明细";
        page.WhereSql += $" AND {parentColumn}=@parent_id";
        page.IsNew = page.IsSave = page.IsImport = page.IsExport = 1;
        page.Extra.Remove("type");
        page.Extra.Remove("importMethod");
        if (importMode.Length > 0) page.Extra["importMethod"] = JsonSerializer.SerializeToElement(importMode);
        if (exportMode.Length > 0) page.Extra["exportMethod"] = JsonSerializer.SerializeToElement(exportMode);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "25").IsShow = 1;
        // 末级使用已声明的级联列，根和中层在测试目录中显式登记逻辑父字段。
        if (parentColumn != "place_id")
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = "28", ConfigTableId = "2", ColumnName = parentColumn, Name = parentColumn == "country_id" ? "国家ID" : "地区ID", LogicalType = "string",
                LinkConfigTableId = parentColumn == "country_id" ? "3" : "4", SortNo = 30
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "20128", ConfigPageId = "201", ConfigColumnId = "28", IsShow = 0, IsEdit = 1, SortNo = 30
            });
        }
        RedundantMultiNameCacheTests.Published(catalog);
        catalog.YzAdminTypes.Single().Name = "验收后台";
        catalog.ConfigMenus.Add(new()
        {
            Id = "2200", YzProjectId = catalog.YzProjectId, YzAdminTypeId = "5", Name = "国家",
            Kind = "GENERATED_PAGE", ConfigPageId = "301"
        });
        return catalog;
    }

    /// <summary>纯 bigint 三级父范围延续字符串 ID 协议、原导出列与固定父键的导入排除。</summary>
    [Theory]
    [InlineData("country_id", "OnlyNew", "list", true)]
    [InlineData("area_id", "OnlyNew", "list", true)]
    [InlineData("place_id", "OnlyNew", "list", false)]
    [InlineData("country_id", "OverWriteByFirstColumn", "edit", true)]
    [InlineData("area_id", "OverWriteByFirstColumn", "edit", true)]
    [InlineData("place_id", "OverWriteByFirstColumn", "edit", false)]
    public void Int64_R0_logical_parents_keep_the_original_excel_contract(string parentColumn, string importMode, string exportMode, bool pathImport)
    {
        var catalog = Int64ParentScopedCatalog(parentColumn, importMode, exportMode);
        var model = GenerationModel.Create(catalog, "Example.ParentCrossExcel");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var source = table.Columns.Single(column => column.Source.Id == "25");
        var path = CrossTableWriteCompilation.Resolve(model, table, page, source).Definition!;
        Assert.All(path.Levels, level => Assert.Equal("long?", level.Id.Type));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        Assert.Equal(pathImport, ImportRenderer.Columns(page).Contains(source));
        Assert.True(ExportRenderer.IncludesColumn(page, source));
    }

    /// <summary>同一正式夹具使用纯 bigint 逻辑关系，候选表物理主键沿用原目录。</summary>
    internal static MetadataCatalog Int64ParentScopedCatalog(string parentColumn, string importMode, string exportMode)
    {
        var catalog = ParentScopedCatalog(parentColumn, importMode, exportMode);
        foreach (var column in catalog.ConfigColumns.Where(column => column.ConfigTableId == "2" &&
                     column.ColumnName is "country_id" or "area_id" or "place_id"))
            column.LogicalType = "int64";
        return catalog;
    }

    /// <summary>六种混合存储排列分别验证三级父范围的原追加、覆盖和两种导出。</summary>
    public static IEnumerable<object[]> MixedParentCases()
    {
        for (var mask = 1; mask < 7; mask++)
            foreach (var parent in new[] { "country_id", "area_id", "place_id" })
                foreach (var (import, export) in new[] { ("OnlyNew", "list"), ("OverWriteByFirstColumn", "edit") })
                    yield return [mask, parent, import, export];
    }

    /// <summary>路径保留每层逻辑类型；末级作为固定父键时沿用原导入表头。</summary>
    [Theory]
    [MemberData(nameof(MixedParentCases))]
    public void Mixed_R0_logical_parents_keep_the_original_excel_contract(int mask, string parentColumn, string importMode, string exportMode)
    {
        var catalog = MixedParentScopedCatalog(mask, parentColumn, importMode, exportMode);
        var model = GenerationModel.Create(catalog, "Example.ParentCrossExcel");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var source = table.Columns.Single(column => column.Source.Id == "25");
        var path = CrossTableWriteCompilation.Resolve(model, table, page, source).Definition!;
        Assert.Equal(Enumerable.Range(0, 3).Select(index => (mask & (1 << index)) == 0 ? "string?" : "long?"),
            path.Levels.Select(level => level.Id.Type));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        Assert.Equal(parentColumn != "place_id", ImportRenderer.Columns(page).Contains(source));
        Assert.True(ExportRenderer.IncludesColumn(page, source));
    }

    /// <summary>显式登记三个逻辑槽以固定每层类型；候选的物理主键与父外键仍由原目录定义。</summary>
    internal static MetadataCatalog MixedParentScopedCatalog(int mask, string parentColumn, string importMode, string exportMode)
    {
        var catalog = ParentScopedCatalog(parentColumn, importMode, exportMode);
        var fields = new[] { ("country_id", "3", "国家ID"), ("area_id", "4", "地区ID"), ("place_id", "5", "城市ID") };
        for (var index = 0; index < fields.Length; index++)
        {
            var (columnName, target, label) = fields[index];
            var column = catalog.ConfigColumns.SingleOrDefault(item => item.ConfigTableId == "2" && item.ColumnName == columnName);
            if (column is null)
            {
                column = new()
                {
                    Id = (281 + index).ToString(System.Globalization.CultureInfo.InvariantCulture), ConfigTableId = "2",
                    ColumnName = columnName, Name = label, LinkConfigTableId = target, YzProjectId = catalog.YzProjectId
                };
                catalog.ConfigColumns.Add(column);
            }
            column.LogicalType = (mask & (1 << index)) == 0 ? "string" : "int64";
        }
        return catalog;
    }

    /// <summary>三种含字符串的目标父外键组合均验证三级父范围及原追加、覆盖、列表和详情导出。</summary>
    public static IEnumerable<object[]> TargetForeignKeyParentCases()
    {
        foreach (var (middle, leaf) in new[] { ("string", "int64"), ("int64", "string"), ("string", "string") })
            foreach (var parent in new[] { "country_id", "area_id", "place_id" })
                foreach (var (import, export) in new[] { ("OnlyNew", "list"), ("OverWriteByFirstColumn", "edit") })
                    yield return [middle, leaf, parent, import, export];
    }

    /// <summary>候选表父外键独立保留字符串或 bigint，来源槽、固定父范围和原表头各自生效。</summary>
    [Theory]
    [MemberData(nameof(TargetForeignKeyParentCases))]
    public void R0_logical_parents_allow_independent_text_target_foreign_keys(
        string middle, string leaf, string parentColumn, string importMode, string exportMode)
    {
        var catalog = TargetForeignKeyParentScopedCatalog(middle, leaf, parentColumn, importMode, exportMode);
        var model = GenerationModel.Create(catalog, "Example.ParentCrossExcel");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        var source = table.Columns.Single(column => column.Source.Id == "25");
        var path = CrossTableWriteCompilation.Resolve(model, table, page, source).Definition!;
        Assert.Equal(middle == "string" ? "string?" : "long?", path.Levels[1].Read.Parent!.Type);
        Assert.Equal(leaf == "string" ? "string?" : "long?", path.Levels[2].Read.Parent!.Type);
        Assert.Equal(new[] { "long?", "string?", "long?" }, path.Levels.Select(level => level.Id.Type));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        Assert.Equal(parentColumn != "place_id", ImportRenderer.Columns(page).Contains(source));
        Assert.True(ExportRenderer.IncludesColumn(page, source));
        var excel = CrossTableExcelRenderer.Helpers(model, table, page);
        Assert.Equal((middle == "string" ? 1 : 0) + (leaf == "string" ? 1 : 0),
            excel.AsSpan().Count("var parentKey=parent?.ToString(CultureInfo.InvariantCulture)"));
    }

    /// <summary>复用原三级父范围夹具，仅分别变更两张目标表的物理父外键。</summary>
    internal static MetadataCatalog TargetForeignKeyParentScopedCatalog(
        string middle, string leaf, string parentColumn, string importMode, string exportMode)
    {
        var catalog = MixedParentScopedCatalog(5, parentColumn, importMode, exportMode);
        catalog.ConfigColumns.Single(column => column.Id == "45").LogicalType = middle;
        catalog.ConfigColumns.Single(column => column.Id == "55").LogicalType = leaf;
        return catalog;
    }

    /// <summary>双字符串目标父外键的公开完整包须实际编译，并复用原组件及 Web 认证入口。</summary>
    [Fact]
    public async Task Public_R0_Full_with_text_target_foreign_keys_builds_and_keeps_web_authentication()
    {
        var source = NonRedundantApplicationFixture.Root();
        var catalog = TargetForeignKeyParentScopedCatalog("string", "string", "country_id", "OverWriteByFirstColumn", "edit");
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-r0-excel-text-target-parent");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new ApplicationPackager().Create(catalog, directory, "Example.ParentCrossExcel", source);
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".metarill-package.json")));
            Assert.Equal("FullApplication", manifest.RootElement.GetProperty("packageMode").GetString());
            Assert.Equal("web-database-v1", manifest.RootElement.GetProperty("authenticationProfile").GetString());
            Assert.False(File.Exists(Path.Combine(directory, CrossTableExcelApplicationPreparer.Marker)));
            const string component = "components/yzp-cascade-tree/yzp-cascade-tree.vue";
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(source, "frontend/metarill_uni_admin", component)),
                await File.ReadAllBytesAsync(Path.Combine(directory, "frontend", component)));
            var build = NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", directory);
            foreach (var argument in new[] { "build", "backend/Application.Host/Application.Host.csproj", "-c", "Release", "-warnaserror", "--disable-build-servers", "--verbosity", "quiet" })
                build.ArgumentList.Add(argument);
            await NonRedundantApplicationFixture.RunAsync(build);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>公开 R1 保留全部六页、八个跨表控件及原导入导出开关。</summary>
    [Fact]
    public void Proven_R1_six_models_publish_all_eight_original_paths()
    {
        var catalog=GlobalCachedCrossExcelNativePreparation.Catalog(redundant:true);
        var model=GenerationModel.Create(catalog,"Example.PublishedR1Excel");
        var sources=model.Tables.Where(table=>table.Source.TableName.EndsWith("_cross_consumer",StringComparison.Ordinal)).ToArray();
        Assert.Equal(6,sources.Length);
        Assert.All(sources,table=>{var page=Assert.Single(table.Pages);Assert.Equal(1,page.Source.IsImport);Assert.Equal(1,page.Source.IsExport);});
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        using var capabilities=JsonDocument.Parse(UniappRenderer.Render(model).Single(file=>file.Path=="generation-capabilities.json").Content);
        var paths=capabilities.RootElement.GetProperty("supportedControlSubsets").EnumerateArray()
            .Where(row=>row.TryGetProperty("sourceMode",out var mode)&&mode.GetString()=="crossTable"&&row.GetProperty("storageMode").GetString()=="redundant").ToArray();
        Assert.Equal(8,paths.Length);
        Assert.All(paths,row=>Assert.True(row.GetProperty("fullApplicationAccepted").GetBoolean()));
    }

    /// <summary>上级 ID 列输出原名称，显式名称列原样输出，两者均不增加隐藏表头。</summary>
    [Theory]
    [InlineData("list", false, 1, true)]
    [InlineData("edit", true, 1, true)]
    [InlineData("list", false, 0, true)]
    [InlineData("edit", true, 0, true)]
    [InlineData("list", false, 0, false)]
    [InlineData("edit", true, 0, false)]
    public async Task Auxiliary_cross_columns_keep_original_export_labels(string mode, bool shared, int redundant, bool linked)
    {
        const string ns = "Example.CrossExcelLabels";
        const string prefix = "aux_cross";
        var catalog = shared ? SharedCrossTableGenerationTests.Catalog(prefix, "int64", "int64") :
            RedundantMultiNameCacheTests.Published(CrossTableExcelImportColumnsTests.Catalog(prefix, "int64"));
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = redundant;
        var metadata = catalog.ConfigPages.Single(page => page.Id == "201");
        metadata.IsExport = 1;
        metadata.IsImport = 0;
        metadata.WhereSql = "yz_project_id=@current_yz_project_id";
        metadata.Extra.Remove("type");
        metadata.Extra.Remove("importMethod");
        metadata.Extra["exportMethod"] = JsonSerializer.SerializeToElement(mode);
        foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == "201"))
        {
            field.IsShow = 0;
            field.IsEdit = 0;
        }
        catalog.ConfigColumns.Add(new() { Id = "281", ConfigTableId = "2", ColumnName = "country_id", Name = "国家关联",
            LogicalType = "int64", LinkConfigTableId = linked ? "3" : "", YzProjectId = catalog.YzProjectId });
        if (redundant == 1 || shared)
            catalog.ConfigColumns.Add(new() { Id = "282", ConfigTableId = "2", ColumnName = "country_name", Name = "国家名称",
                LogicalType = "string", YzProjectId = catalog.YzProjectId,
                Extra = redundant == 0 ? new() : new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement("country.name") } });
        catalog.ConfigPageColumns.Add(new() { Id = "201281", ConfigPageId = "201", ConfigColumnId = "281", SortNo = 1,
            IsShow = mode == "list" ? 1 : 0, IsEdit = mode == "edit" ? 1 : 0, Extra = new() { ["isReadOnly"] = JsonSerializer.SerializeToElement(1) } });
        if (shared)
            catalog.ConfigPageColumns.Add(new() { Id = "201282", ConfigPageId = "201", ConfigColumnId = "282",
                SortNo = 2, IsShow = 0, IsEdit = 1, Extra = new() { ["isReadOnly"] = JsonSerializer.SerializeToElement(1) } });
        var model = GenerationModel.Create(catalog, ns);
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = Assert.Single(source.Pages);
        Assert.Equal(shared ? 2 : 1, CrossTableWriteCompilation.ForService(model, source, page).Count);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-cross-excel-labels");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if (redundant == 0)
            {
                var service = assembly.GetType(ns + ".Generated.Services.AuxCrossSourceService", true)!;
                var mapper = assembly.GetType(ns + ".Generated.Mappers.AuxCrossSourceMapper", true)!;
                var logicalWorkbook = await AccountParentCandidateProbe.VerifyCrossAuxiliaryExportAsync(service, mapper,
                    catalog.YzProjectId, projectName: linked || shared);
                Assert.Equal(shared ? new[] { "国家关联", "国家名称" } : ["国家关联"], logicalWorkbook.Headers);
                var value = linked ? "国甲" : "9007199254740995";
                Assert.Equal(shared ? new[] { value, "国甲" } : [value], Assert.Single(logicalWorkbook.Rows));
                return;
            }
            using var runtime = new SharedExcelReadTransport(assembly, ns, "AuxCrossSource");
            runtime.Add("AuxCrossSource", new Dictionary<string, object?> { ["Id"] = 51L, ["YzProjectId"] = catalog.YzProjectId,
                ["CountryId"] = 9007199254740995L, ["CountryName"] = "国甲" });
            runtime.Add("AuxCrossSource", new Dictionary<string, object?> { ["Id"] = 52L, ["YzProjectId"] = "9007199254740994",
                ["CountryId"] = 9007199254740995L, ["CountryName"] = "其它项目" });
            var workbook = await runtime.Export();
            Assert.Equal(shared ? new[] { "国家关联", "国家名称" } : ["国家关联"], workbook.Headers);
            Assert.Equal(shared ? new[] { "国甲", "国甲" } : ["国甲"], Assert.Single(workbook.Rows));
            Assert.All(runtime.ReadCalls, call => Assert.Equal("AuxCrossSource", call.Entity));
            Assert.Equal(0, runtime.ExportLockCount);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>原显式上级列单独或配合完整路径导入，实际目标范围及首列语义均保留。</summary>
    [Theory]
    [InlineData(1, "OnlyNew", false, true)]
    [InlineData(1, "OverWriteByFirstColumn", true, true)]
    [InlineData(0, "OnlyNew", true, false)]
    [InlineData(0, "OverWriteByFirstColumn", false, true)]
    [InlineData(1, "OverWriteByFirstColumn", false, true, true)]
    [InlineData(1, "OverWriteByFirstColumn", false, true, true, "TextArea")]
    [InlineData(1, "OnlyNew", false, true, false, "List")]
    [InlineData(1, "OverWriteByFirstColumn", false, true, false, "List")]
    [InlineData(0, "OnlyNew", true, true, false, "List")]
    [InlineData(0, "OnlyNew", true, true, false, "MiddleList")]
    [InlineData(1, "OverWriteByFirstColumn", false, true, false, "MiddleList")]
    [InlineData(1, "OverWriteByFirstColumn", false, true, true, "Text", true, "list")]
    [InlineData(1, "OverWriteByFirstColumn", false, true, true, "Text", true, "edit")]
    [InlineData(0, "OverWriteByFirstColumn", false, false, true, "TextArea", true)]
    [InlineData(0, "OverWriteByFirstColumn", false, true, true, "TextArea", true)]
    public async Task Explicit_cross_ancestors_import_with_original_headers(int redundant,string mode,bool shared,bool rootLinked,bool textRoot=false,string auxiliaryKind="",bool legacyWhitespace=false,string exportMode="")
    {
        const string ns = "Example.CrossAuxiliaryImport", prefix = "aux_import";
        const long root = 9007199254740995L;
        var catalog = shared ? SharedCrossTableGenerationTests.Catalog(prefix,"int64","int64") :
            RedundantMultiNameCacheTests.Published(CrossTableExcelImportColumnsTests.Catalog(prefix,"int64"));
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        var settings=catalog.ConfigPages.Single(page=>page.Id=="201");
        settings.IsImport=settings.IsNew=settings.IsSave=1;
        settings.WhereSql="yz_project_id=@current_yz_project_id";
        settings.Extra.Remove("type");
        settings.Extra["importMethod"]=JsonSerializer.SerializeToElement(mode);
        var fullConfigured=redundant!=0||mode!="OnlyNew";
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201"))
            field.IsEdit=fullConfigured&&field.ConfigColumnId=="25"?1:0;
        var main=catalog.ConfigColumns.Single(column=>column.Id=="25");
        main.Name="城市路径";main.SortNo=3;
        catalog.ConfigColumns.AddRange([
            new(){Id="281",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="country_id",LogicalType=textRoot?"string":"int64",
                Name="国家",LinkConfigTableId=rootLinked?"3":"",SortNo=1,ControlKind=auxiliaryKind=="MiddleList"?"":auxiliaryKind},
            new(){Id="282",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="area_id",LogicalType="int64",
                Name="地区",LinkConfigTableId="4",SortNo=2}
        ]);
        if(auxiliaryKind=="List")
        {
            var upper=catalog.ConfigColumns.Single(column=>column.Id=="281");
            upper.ControlDetail=JsonSerializer.Serialize(new { tableId="3",table=prefix+"_country",nameField="name",whereSql="",orderBy="" });
            upper.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("301");
        }
        if(auxiliaryKind=="MiddleList")
            ConfigureMiddleList(catalog.ConfigColumns.Single(column=>column.Id=="282"),prefix);
        catalog.ConfigPageColumns.AddRange([
            new(){Id="201281",ConfigPageId="201",ConfigColumnId="281",IsEdit=1,SortNo=1},
            new(){Id="201282",ConfigPageId="201",ConfigColumnId="282",IsEdit=1,SortNo=2}
        ]);
        if(exportMode.Length>0)
        {
            settings.IsExport=1;
            settings.Extra["exportMethod"]=JsonSerializer.SerializeToElement(exportMode);
            foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201"))
                field.IsShow=field.IsEdit;
        }

        if(textRoot)
        {
            var details=JsonNode.Parse(main.ControlDetail)!;
            details["levels"]![0]!["idField"]="node_key";
            main.ControlDetail=details.ToJsonString();
            catalog.ConfigColumns.Single(column=>column.Id=="45").LogicalType="string";
            catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",YzProjectId=catalog.YzProjectId,
                ColumnName="node_key",LogicalType="string",ColumnLength="48",IsDbNotNull=1});
            catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id="71",configTableId="3",indexName="uq_aux_root",
                isUnique=1,isEnabled=1,yzProjectId=catalog.YzProjectId}));
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{id="711",configIndexId="71",configColumnId="38",
                sortNo=1,yzProjectId=catalog.YzProjectId}));
        }
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        var headers=ImportRenderer.Columns(page).Select(ImportRenderer.Header).ToArray();
        Assert.Equal(fullConfigured?new[]{"国家","地区","城市路径"}:new[]{"国家","地区"},headers.Order(StringComparer.Ordinal));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);
        var matchPlan=NonRedundantImportMatchRenderer.Resolve(model,table,page,ImportDependencyCompilation.ForPage(model,table,page));
        if(mode=="OverWriteByFirstColumn"&&redundant==0)
            Assert.Equal("country_id",matchPlan?.Key.Source.ColumnName);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-aux-import");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var guard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
            var actor=new RuntimeActor(901,"级联Excel验收",false,catalog.YzProjectId,"5");
            using var runtime=new SharedExcelReadTransport(assembly,ns,"AuxImportSource",actor:actor,guard:guard,mysqlDialect:true);
            object rootKey=textRoot?(legacyWhitespace?"\u00a0":"001"):root;
            object otherKey=textRoot?"1":root+1;
            Seed("Country",root,"国甲");
            Seed("Country",root+1,"国乙");
            Seed("Area",21,"同名区","AuxImportCountryId",rootKey);
            Seed("Area",22,"同名区","AuxImportCountryId",otherKey);
            Seed("Place",31,"城甲","AuxImportAreaId",21);
            Seed("Place",32,"城乙","AuxImportAreaId",22);

            var upper=rootLinked?"国甲":Convert.ToString(rootKey,System.Globalization.CultureInfo.InvariantCulture)!;
            var other=rootLinked?"国乙":Convert.ToString(otherKey,System.Globalization.CultureInfo.InvariantCulture)!;
            var middle=await runtime.Parse(new(){["地区"]="同名区",["国家"]=upper});
            Assert.Equal(Convert.ToString(rootKey,System.Globalization.CultureInfo.InvariantCulture),middle["countryId"].GetString());
            Assert.Equal("21",middle["areaId"].GetString());
            Assert.Equal(JsonValueKind.Null,middle["placeId"].ValueKind);
            if(shared)Assert.Equal(JsonValueKind.Null,middle["warehouseId"].ValueKind);
            await Assert.ThrowsAsync<PageImportException>(()=>runtime.Parse(new(){["地区"]="同名区"}));
            if(fullConfigured)
            {
                var full=await runtime.Parse(new(){["地区"]="同名区",["城市路径"]="国甲/同名区/城甲",["国家"]=upper});
                Assert.Equal("31",full["placeId"].GetString());
                var conflict=await Assert.ThrowsAsync<PageImportException>(()=>
                    runtime.Parse(new(){["国家"]=other,["城市路径"]="国甲/同名区/城甲"}));
                Assert.NotNull(conflict.ColumnName);
            }

            if(mode=="OverWriteByFirstColumn")
            {
                var blank=await Assert.ThrowsAsync<PageImportException>(()=>
                    runtime.Import([new(){["国家"]=null,["城市路径"]="国甲/同名区/城甲"}]));
                Assert.Equal(PageImportError.MissingOverwriteKey,blank.Code);
            }
            if(shared)
                Assert.Null(assembly.GetType(ns+".Generated.DTOs.AuxImportSourcePage201UpdateRequest",true)!.GetProperty("WarehouseId"));
            if(legacyWhitespace&&redundant==0)
            {
                // 使用真实 R0 读取计划，夹具只提供锁定查询返回的业务行。
                runtime.Transport.QueryRows=(sql,parameters)=>
                {
                    var query=sql.Replace(((char)96).ToString(),"",StringComparison.Ordinal);
                    if(!query.Contains("FROM aux_import_source",StringComparison.Ordinal))return null;
                    Assert.Contains("FOR UPDATE",query,StringComparison.OrdinalIgnoreCase);
                    var keyParameter=Assert.Single(parameters.Cast<System.Data.Common.DbParameter>(),parameter=>Equals(parameter.Value,rootKey));
                    Assert.Contains("BINARY @"+keyParameter.ParameterName.TrimStart('@'),query,StringComparison.Ordinal);
                    var projection=query[..query.IndexOf(" FROM ",StringComparison.Ordinal)];
                    var rows=new DataTable();
                    var values=new List<object?>();
                    foreach(var field in matchPlan!.Outputs)
                        Column(field,field switch
                        {
                            "id"=>51L,
                            "country_id"=>rootKey,
                            "area_id"=>null,
                            _=>throw new InvalidOperationException("首列覆盖夹具缺少字段："+field)
                        });
                    foreach(Match input in Regex.Matches(projection,@"b\.(\w+) AS (metarill_cross_input_\d+)"))
                        Column(input.Groups[2].Value,input.Groups[1].Value=="country_id"?rootKey:null);
                    foreach(Match valid in Regex.Matches(projection,@" AS (metarill_cross_valid_\d+)"))
                        Column(valid.Groups[1].Value,1);
                    rows.Rows.Add(values.ToArray());
                    return rows;

                    void Column(string key,object? value){rows.Columns.Add(key,typeof(object));values.Add(value??DBNull.Value);}
                };
            }
            if(legacyWhitespace&&!rootLinked)
            {
                var blank=await Assert.ThrowsAsync<PageImportException>(()=>runtime.Import([new(){["国家"]="\u001c"}]));
                Assert.Equal(PageImportError.MissingOverwriteKey,blank.Code);
            }
            if(redundant==1||mode=="OnlyNew"||legacyWhitespace)
            {
                if(mode=="OverWriteByFirstColumn")
                {
                    var stored=new Dictionary<string,object?>
                    {
                        ["Id"]=51L,["YzProjectId"]=catalog.YzProjectId,["CountryId"]=rootKey,
                        ["AreaId"]=redundant==0?null:21L,["PlaceId"]=redundant==0?null:31L,["Name"]="旧记录"
                    };
                    if(exportMode.Length>0)
                    {
                        stored["CountryName"]="国甲";
                        stored["AreaName"]="同名区";
                        stored["PlaceName"]="城甲";
                    }
                    runtime.Add("AuxImportSource",stored);
                }
                var reached=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([new(){["国家"]=upper}]));
                Assert.Same(guard.Stop,reached);
                Assert.Equal(mode=="OnlyNew"?RecordMutationOperation.Create:RecordMutationOperation.Update,guard.Validation!.Operation);
                if(legacyWhitespace)Assert.Equal(51L,guard.Validation.RecordId);
                if(legacyWhitespace&&redundant==1)Assert.Contains("binary:CountryId",runtime.Reads);
                if(exportMode.Length>0)
                {
                    // 旧记录的真实空白节点仍应导出空格，另一个有效文本键必须能从导出的工作簿还原。
                    runtime.Add("AuxImportSource",new Dictionary<string,object?>
                    {
                        ["Id"]=52L,["YzProjectId"]=catalog.YzProjectId,["CountryId"]="\u001c",["Name"]="未选择"
                    });
                    var export=await runtime.Export();
                    Assert.Equal(new[]{"国家","地区","城市路径"},export.Headers);
                    Assert.Equal(2,export.Rows.Count);
                    Assert.Contains(export.Rows,row=>row.All(cell=>cell is null or ""));
                    Assert.Contains(export.Rows,row=>row.SequenceEqual(new[]{"国甲","同名区","国甲/同名区/城甲"}));
                    var exports=new ExcelPageExportService(new(){RootDirectory=Path.Combine(directory,"exports")});
                    var ticket=await exports.CreateAsync(export,actor);
                    var content=await exports.OpenAsync(ticket,actor);
                    await using var stream=content.Stream;
                    using var workbook=new XLWorkbook(stream);
                    var sheet=workbook.Worksheet(1);
                    var data=Assert.Single(sheet.RowsUsed().Skip(1).Where(row=>row.Cell(1).GetString().Length!=0));
                    var imported=export.Headers.Select((title,index)=>(title,value:(object?)data.Cell(index+1).GetString()))
                        .ToDictionary(cell=>cell.title,cell=>cell.value,StringComparer.Ordinal);
                    var reimport=await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Import([imported]));
                    Assert.Same(guard.Stop,reimport);
                    Assert.Equal(51L,guard.Validation.RecordId);
                }
                if(mode=="OnlyNew")
                {
                    Assert.Contains("place_id",guard.Validation.SubmittedFields);
                    if(shared)Assert.Contains("warehouse_id",guard.Validation.SubmittedFields);
                }
            }

            void Seed(string target,long id,string label,string? parent=null,object? parentId=null)
            {
                var fields=new Dictionary<string,object?>{["Id"]=id,["YzProjectId"]=catalog.YzProjectId,["Name"]=label,["Status"]=1};
                if(parent is not null)fields[parent]=parentId;
                if(textRoot&&target=="Country")fields["NodeKey"]=id==root?rootKey:otherKey;
                runtime.Add("AuxImport"+target,fields);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>覆盖匹配原记录后，上级未变则保留未提交下级，上级变化或明确清空则清掉受影响分支。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(0,true)]
    [InlineData(1,false)]
    [InlineData(1,true)]
    [InlineData(0,false,"TextArea")]
    [InlineData(0,true,"Text")]
    [InlineData(1,false,"Text")]
    [InlineData(1,true,"TextArea")]
    [InlineData(0,false,"List")]
    [InlineData(0,true,"List")]
    [InlineData(1,false,"List")]
    [InlineData(1,true,"List")]
    [InlineData(0,true,"MiddleList")]
    [InlineData(1,true,"MiddleList")]
    public async Task Cross_ancestor_overwrite_preserves_only_unchanged_descendants(int redundant,bool shared,string auxiliaryKind="")
    {
        const string prefix="aux_keep",ns="Example.CrossAuxiliaryOverwrite";
        var catalog=shared?SharedCrossTableGenerationTests.Catalog(prefix,"int64","int64"):
            RedundantMultiNameCacheTests.Published(CrossTableExcelImportColumnsTests.Catalog(prefix,"int64"));
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        var source=catalog.ConfigPages.Single(page=>page.Id=="201");
        source.IsImport=source.IsNew=source.IsSave=1;
        source.WhereSql="yz_project_id=@current_yz_project_id";
        source.Extra.Remove("type");
        source.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201"))
        {
            field.IsEdit=field.ConfigColumnId=="22"?1:0;
            field.IsShow=0;
        }
        var nameColumn=catalog.ConfigColumns.Single(column=>column.Id=="22");
        nameColumn.Name="记录";nameColumn.SortNo=-10;
        var middleList=auxiliaryKind=="MiddleList";
        var fieldName=middleList?"area_id":"country_id";
        var fieldLabel=middleList?"地区":"国家";
        var fieldProperty=middleList?"areaId":"countryId";
        var upper=new ColumnMetadata{Id="281",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
            ColumnName=fieldName,LogicalType="int64",Name=fieldLabel,LinkConfigTableId=middleList?"4":"3",SortNo=1,ControlKind=auxiliaryKind};
        if(middleList)ConfigureMiddleList(upper,prefix);
        if(auxiliaryKind=="List")
        {
            upper.ControlDetail=JsonSerializer.Serialize(new { tableId="3",table=prefix+"_country",nameField="name",whereSql="",orderBy="id asc" });
            upper.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("301");
            upper.Extra["joinTable"]=JsonSerializer.SerializeToElement(prefix+"_country");
        }
        catalog.ConfigColumns.Add(upper);
        catalog.ConfigPageColumns.Add(new(){Id="201281",ConfigPageId="201",ConfigColumnId="281",IsEdit=1,SortNo=1});
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        if(auxiliaryKind.Length>0)
        {
            new FrontendPackager().Validate(catalog);
            var detail=OriginalUniappDetailRenderer.Render(model,table,page,[]);
            var field=Regex.Match(detail,@"<uni-easyinput[^>]*v-model='entity\.countryId'[^>]*>");
            if(redundant==0)
            {
                // 原非冗余详情把级联祖先当作派生展示，保留只读文字而非新增输入。
                Assert.False(field.Success);
                Assert.Contains($"<text>{{{{readonlyDisplayText(entity.{fieldProperty})}}}}</text>",detail);
            }
            else if(upper.ControlKind=="List")
                Assert.Contains($"<zxz-uni-data-select v-model='entity.{fieldProperty}'",detail);
            else
            {
                Assert.True(field.Success);
                Assert.Equal(auxiliaryKind=="TextArea",field.Value.Contains("type='textarea'",StringComparison.Ordinal));
            }
        }
        if(redundant==0)
        {
            var match=NonRedundantImportMatchRenderer.Resolve(model,table,page,ImportDependencyCompilation.ForPage(model,table,page));
            Assert.Equal("name",match?.Key.Source.ColumnName);
            Assert.Equal(middleList?new[]{"country_id","area_id"}:new[]{"country_id"},
                match!.Context.Select(column=>column.Source.ColumnName));
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-aux-preserve");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            await File.WriteAllTextAsync(Path.Combine(directory,"ObserveOverwrite.cs"),"""
                using System.Collections.Generic;
                using Metarill.Core.Security;
                namespace Example.CrossAuxiliaryOverwrite.Generated.Services;
                public sealed partial class AuxKeepSourceService
                {
                    public static object? Observed { get; private set; }
                    // 在手写钩子保留实体引用，写前守卫中断后可核对同一对象的最终存储值。
                    partial void BeforeSave(Entities.AuxKeepSource entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
                        => Observed=entity;
                }
                """);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.AuxKeepSourceService",true)!;
            if(upper.ControlKind=="List")
            {
                var options=service.GetMethod("Options201_281Async");
                Assert.NotNull(options);
                Assert.NotNull(service.GetMethod("OptionsPage201_281Async"));
                Assert.NotNull(service.GetMethod("OptionsSelected201_281Async"));
            }
            await Check(middleList?"区甲":"国甲",expectedPlace:31L,expectedWarehouse:shared?41L:null,expectedRoot:redundant==0?null:11L);
            await Check(null,expectedPlace:31L,expectedWarehouse:shared?41L:null,expectedRoot:redundant==0?null:11L,includeCountry:false);
            await Check(middleList?"区乙":"国乙",expectedPlace:null,expectedWarehouse:null,
                expectedRoot:middleList&&redundant==0?null:12L,expectedArea:middleList?22L:null);
            await Check(null,expectedPlace:null,expectedWarehouse:null,expectedRoot:middleList?11L:null);
            if(middleList)
                await Check("区乙",expectedPlace:null,expectedWarehouse:null,
                    expectedRoot:redundant==0?null:12L,expectedArea:22L,ordinaryUpdate:true);

            async Task Check(string? selection,long? expectedPlace,long? expectedWarehouse,long? expectedRoot,
                bool includeCountry=true,long? expectedArea=null,bool ordinaryUpdate=false)
            {
                var guard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
                var actor=new RuntimeActor(901,"上级下拉保存",false,catalog.YzProjectId,"5");
                using var runtime=new SharedExcelReadTransport(assembly,ns,"AuxKeepSource",actor:actor,guard:guard,mysqlDialect:true,
                    authorization:ordinaryUpdate?new AncestorListEditAuthorization(actor,shared):null);
                Seed("Country",11,"国甲");Seed("Country",12,"国乙");
                Seed("Area",21,"区甲","AuxKeepCountryId",11);
                if(middleList)Seed("Area",22,"区乙","AuxKeepCountryId",12);
                Seed("Place",31,"城甲","AuxKeepAreaId",21);
                if(shared)Seed("Warehouse",41,"库甲","AuxKeepAreaId",21);
                var stored=new Dictionary<string,object?>{["Id"]=51L,["Name"]="旧行",["YzProjectId"]=catalog.YzProjectId,
                    ["CountryId"]=redundant==0?null:11L,["AreaId"]=redundant==0?null:21L,["PlaceId"]=31L};
                if(shared)stored["WarehouseId"]=41L;
                runtime.Add("AuxKeepSource",stored);
                var matchReads=0;
                if(redundant==0&&!ordinaryUpdate)
                    runtime.Transport.QueryRows=(sql,parameters)=>
                    {
                        var query=sql.Replace(((char)96).ToString(),"",StringComparison.Ordinal);
                        if(!query.Contains("FROM aux_keep_source",StringComparison.Ordinal))return null;
                        matchReads++;
                        Assert.Contains("FOR UPDATE",query,StringComparison.OrdinalIgnoreCase);
                        Assert.Contains(" AS "+fieldName,query,StringComparison.Ordinal);
                        Assert.Contains("place_id",query,StringComparison.Ordinal);
                        Assert.Contains(parameters.Cast<System.Data.Common.DbParameter>(),parameter=>parameter.Value?.ToString()=="旧行");
                        var projection=query[..query.IndexOf(" FROM ",StringComparison.Ordinal)];
                        var rows=new DataTable();
                        var values=new List<object?>();
                        Column("id",51L);Column("name","旧行");Column("country_id",11L);
                        if(middleList)Column("area_id",21L);
                        foreach(Match input in Regex.Matches(projection,@"b\.(\w+) AS (metarill_cross_input_\d+)"))
                            Column(input.Groups[2].Value,input.Groups[1].Value switch{"place_id"=>31L,"warehouse_id"=>41L,_=>null});
                        foreach(Match valid in Regex.Matches(projection,@" AS (metarill_cross_valid_\d+)"))
                            Column(valid.Groups[1].Value,1);
                        rows.Rows.Add(values.ToArray());
                        return rows;

                        void Column(string key,object? value){rows.Columns.Add(key,typeof(object));values.Add(value??DBNull.Value);}
                    };

                var row=new Dictionary<string,object?>{["记录"]="旧行"};
                if(includeCountry)row[fieldLabel]=selection;
                var stopped=await Assert.ThrowsAsync<BusinessRuleException>(()=>ordinaryUpdate
                    ? runtime.Update("""{"id":"51","areaId":"22"}""") : runtime.Import([row]));
                Assert.Same(guard.Stop,stopped);
                Assert.Equal(51L,guard.Validation!.RecordId);
                if(redundant==0&&!ordinaryUpdate)Assert.Equal(1,matchReads);
                var observed=service.GetProperty("Observed")!.GetValue(null)!;
                Assert.Equal(expectedRoot,ReadId("CountryId"));
                if(middleList)
                    Assert.Equal(expectedArea??(redundant==1&&expectedPlace is not null?21L:(long?)null),ReadId("AreaId"));
                Assert.Equal(expectedPlace,ReadId("PlaceId"));
                if(shared)Assert.Equal(expectedWarehouse,ReadId("WarehouseId"));

                long? ReadId(string property)=>(long?)observed.GetType().GetProperty(property)!.GetValue(observed);
                void Seed(string target,long id,string label,string? parent=null,long parentId=0)
                {
                    var row=new Dictionary<string,object?>{["Id"]=id,["Name"]=label,["YzProjectId"]=catalog.YzProjectId,["Status"]=1};
                    if(parent is not null)row[parent]=parentId;
                    runtime.Add("AuxKeep"+target,row);
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原 DTO 整页或局部保存时，显式上级输入不能被未改动的旧下级覆盖。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(0,"Text")]
    [InlineData(0,"TextArea",true)]
    [InlineData(1,"TextArea")]
    [InlineData(1,"")]
    [InlineData(1,"TextArea",true)]
    [InlineData(0,"List")]
    [InlineData(1,"List")]
    public async Task Cross_independent_ancestor_edits_keep_only_current_selections(int redundant,string? middleKind=null,bool textSlots=false)
    {
        const string prefix="aux_edit",ns="Example.CrossRootListEdit";
        var idType=textSlots?"string":"int64";
        var catalog=RedundantMultiNameCacheTests.Published(CrossTableExcelImportColumnsTests.Catalog(prefix,idType));
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        var page=catalog.ConfigPages.Single(candidate=>candidate.Id=="201");
        page.IsImport=page.IsExport=0;
        page.IsSave=1;
        page.WhereSql="yz_project_id=@current_yz_project_id";
        page.Extra.Remove("type");
        page.Extra.Remove("importMethod");
        page.Extra.Remove("isSum");
        var root=new ColumnMetadata{Id="281",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="country_id",
            LogicalType=idType,Name="国家",ControlKind=textSlots?"Text":"List",LinkConfigTableId="3",
            ControlDetail=textSlots?"":JsonSerializer.Serialize(new { tableId="3",table=prefix+"_country",nameField="name" })};
        root.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("301");
        catalog.ConfigColumns.Add(root);
        catalog.ConfigPageColumns.Add(new(){Id="201281",ConfigPageId="201",ConfigColumnId="281",IsEdit=1});
        if(middleKind is not null)
        {
            var middle=new ColumnMetadata{Id="282",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="area_id",LogicalType=idType,Name="地区",ControlKind=middleKind,LinkConfigTableId="4"};
            if(middleKind=="List")ConfigureMiddleList(middle,prefix);
            catalog.ConfigColumns.Add(middle);
            var field=new PageColumnMetadata{Id="201282",ConfigPageId="201",ConfigColumnId="282",IsEdit=1};
            if(middleKind=="List")field.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
            catalog.ConfigPageColumns.Add(field);
        }
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if(middleKind=="List")
        {
            var source=model.Tables.Single(table=>table.Source.Id=="2");
            var sourcePage=Assert.Single(source.Pages);
            var detail=OriginalUniappDetailRenderer.Render(model,source,sourcePage,[]);
            if(redundant==1)Assert.Contains("/findNameIdArea282",detail,StringComparison.OrdinalIgnoreCase);
            else Assert.Contains("readonlyDisplayText(entity.areaId)",detail);
            Assert.Contains("/cascadeTreeOptions25",detail);
            Assert.Contains("/findNameIdArea282",OriginalUniappListRenderer.Render(model,source,sourcePage),StringComparison.OrdinalIgnoreCase);
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-root-list-edit");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            await File.WriteAllTextAsync(Path.Combine(directory,"ObserveRootList.cs"),"""
                using System.Collections.Generic;
                using Metarill.Core.Security;
                namespace Example.CrossRootListEdit.Generated.Services;
                public sealed partial class AuxEditSourceService
                {
                    public static object? Observed { get; private set; }
                    public static bool CancelReplacement { get; set; }
                    partial void BeforeSave(Entities.AuxEditSource entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
                    {
                        Observed=entity;
                        if(CancelReplacement)entity.PlaceId=default;
                    }
                }
                """);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            await Check("""{"id":"51","countryId":"12"}""",12,null,null);
            await Check("""{"id":"51","countryId":"12","areaId":"21","placeId":"31"}""",12,null,null);
            await Check("""{"id":"51","countryId":null,"areaId":"21","placeId":"31"}""",null,null,null);
            await Check("""{"id":"51","countryId":"11","areaId":"21","placeId":"31"}""",11,21,31);
            await Check("""{"id":"51","countryId":"12","areaId":"22","placeId":"31"}""",12,22,null);
            await Check("""{"id":"51","countryId":"12","areaId":"22","placeId":"32"}""",12,22,32);
            await Check("""{"id":"51","countryId":null,"areaId":null,"placeId":null}""",null,null,null);
            await Check("""{"id":"51","name":"只改标题"}""",11,21,31,touchesCascade:false);
            if(redundant==0)
            {
                await Check("""{"id":"51","countryId":"12","areaId":"21","placeId":"32"}""",12,22,32,storedAreaOnly:true);
                await Check("""{"id":"51","placeId":"32"}""",12,22,32,omitStoredLeaf:true);
                await Check("""{"id":"51","placeId":"32"}""",12,22,32,storedAreaOnly:true);
                if(middleKind is not null)
                    await Check("""{"id":"51","areaId":"22"}""",12,22,null,storedAreaOnly:true);
                await Check("""{"id":"51","placeId":"31"}""",null,null,null,omitStoredLeaf:true,expectMissing:true);
                await Check("""{"id":"51","placeId":null}""",null,null,null,omitStoredLeaf:true,expectMissing:true);
                await Check("""{"id":"51","countryId":"12"}""",null,null,null,omitStoredLeaf:true,expectMissing:true);
                await Check("""{"id":"51","placeId":"999"}""",null,null,null,expectMissing:true);
                await Check("""{"id":"51","placeId":"32"}""",11,21,null,cancelReplacement:true);
                await Check("""{"id":"51","placeId":"32"}""",null,null,null,omitStoredLeaf:true,expectMissing:true,cancelReplacement:true);
            }
            if(middleKind is not null)
            {
                await Check("""{"id":"51","areaId":"23"}""",11,23,null);
                await Check("""{"id":"51","countryId":"11","areaId":"23","placeId":"31"}""",11,23,null);
                await Check("""{"id":"51","countryId":"11","areaId":null,"placeId":"31"}""",11,null,null);
                await Check("""{"id":"51","areaId":"21","placeId":"31"}""",11,21,31);
                await Check("""{"id":"51","areaId":"22","placeId":"32"}""",12,22,32);
            }
            else
                await Check("""{"id":"51","areaId":"23","placeId":"31"}""",11,21,31);

            async Task Check(string request,long? country,long? area,long? place,bool touchesCascade=true,bool storedAreaOnly=false,
                bool omitStoredLeaf=false,bool expectMissing=false,bool cancelReplacement=false)
            {
                var actor=new RuntimeActor(901,"根下拉保存",false,catalog.YzProjectId,"5");
                var guard=new CrossTableExcelSharedGenerationTests.StopBeforeExcelWrite();
                using var runtime=new SharedExcelReadTransport(assembly,ns,"AuxEditSource",actor:actor,guard:guard,
                    authorization:new AncestorListEditAuthorization(actor),mysqlDialect:true);
                Seed("Country",11,"国甲");Seed("Country",12,"国乙");
                if(!storedAreaOnly)Seed("Area",21,"区甲","AuxEditCountryId",11);
                Seed("Area",22,"区乙","AuxEditCountryId",12);
                Seed("Area",23,"区丙","AuxEditCountryId",11);
                if(!omitStoredLeaf)Seed("Place",31,"城甲","AuxEditAreaId",21);
                Seed("Place",32,"城乙","AuxEditAreaId",22);
                runtime.Add("AuxEditSource",new Dictionary<string,object?>{["Id"]=51L,["Name"]="旧行",
                    ["YzProjectId"]=catalog.YzProjectId,["CountryId"]=redundant==0?null:11L,
                    ["AreaId"]=storedAreaOnly||redundant==1?21L:null,["PlaceId"]=storedAreaOnly?null:31L});
                var service=assembly.GetType(ns+".Generated.Services.AuxEditSourceService",true)!;
                service.GetProperty("CancelReplacement")!.SetValue(null,cancelReplacement);
                if(expectMissing)
                {
                    var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Update(request));
                    Assert.Contains(cancelReplacement?"原级联路径已失效":"节点不存在",error.Message);
                    Assert.Null(guard.Validation);
                    return;
                }
                Assert.Same(guard.Stop,await Assert.ThrowsAsync<BusinessRuleException>(()=>runtime.Update(request)));
                Assert.Equal(RecordMutationOperation.Update,guard.Validation!.Operation);
                Assert.Equal(touchesCascade,guard.Validation.SubmittedFields.Contains("place_id"));
                var entity=service.GetProperty("Observed")!.GetValue(null)!;
                Assert.Equal(redundant==0&&(area is not null||place is not null)?null:country,Id("CountryId"));
                Assert.Equal(redundant==0&&place is not null?null:area,Id("AreaId"));
                Assert.Equal(place,Id("PlaceId"));
                if(redundant==1&&touchesCascade)
                    Assert.Equal(country==11?"国甲":country==12?"国乙":null,entity.GetType().GetProperty("CountryName")!.GetValue(entity));

                long? Id(string property)
                {
                    var value=entity.GetType().GetProperty(property)!.GetValue(entity);
                    return value is null or ""?null:Convert.ToInt64(value,System.Globalization.CultureInfo.InvariantCulture);
                }
                void Seed(string target,long id,string name,string? parent=null,long parentId=0)
                {
                    var row=new Dictionary<string,object?>{["Id"]=id,["Name"]=name,["YzProjectId"]=catalog.YzProjectId,["Status"]=1};
                    if(parent is not null)row[parent]=parentId;
                    runtime.Add("AuxEdit"+target,row);
                }
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>测试运行真实路径校验并保留各字典页面的 list 权限。</summary>
    private sealed class AncestorListEditAuthorization(RuntimeActor actor,bool shared=false) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string pageId,string operation)=>
            Assert.True((pageId,operation) is ("201","update") or ("301","list") or ("401","list") or ("501","list")||
                shared&&(pageId,operation)==("801","list"),
                $"未发布的测试权限 {pageId}/{operation}");
    }

    /// <summary>导出上级列只能使用工作簿和固定范围中的上下文，还原同一已授权节点。</summary>
    [Theory]
    [InlineData("list",1,false,false,false,true)]
    [InlineData("edit",1,true,true,false,true)]
    [InlineData("list",1,true,false,true,true)]
    [InlineData("edit",0,true,true,false,true)]
    [InlineData("list",0,false,false,false,false)]
    [InlineData("list",1,true,false,false,true,true)]
    [InlineData("edit",1,false,true,false,true,false,"Text")]
    [InlineData("list",0,true,false,false,false,false,"TextArea")]
    [InlineData("edit",0,true,true,false,true,false,"TextArea")]
    [InlineData("list",1,true,true,false,true,false,"List")]
    [InlineData("edit",0,false,true,false,true,false,"List")]
    [InlineData("list",1,true,true,false,true,false,"MiddleList")]
    [InlineData("edit",0,false,true,false,true,false,"MiddleList")]
    [InlineData("list",1,true,true,false,true,false,"List",true)]
    [InlineData("list",1,true,true,false,true,false,"MiddleList",true)]
    [InlineData("edit",0,false,true,false,true,false,"MiddleList",true)]
    [InlineData("list",1,true,true,false,true,false,"MiddleList",true,true)]
    [InlineData("edit",1,false,true,false,true,false,"MiddleList",false,true)]
    public async Task Cross_ancestor_export_validates_the_same_workbook_context(
        string mode,int redundant,bool shared,bool includeRoot,bool includePath,bool linked,bool fixedRoot=false,
        string auxiliaryKind="",bool repeatsPage=false,bool legacyParentCase=false)
    {
        const string prefix="aux_round",ns="Example.CrossAuxiliaryRoundTrip";
        var catalog=shared?SharedCrossTableGenerationTests.Catalog(prefix,"int64","int64"):
            RedundantMultiNameCacheTests.Published(CrossTableExcelImportColumnsTests.Catalog(prefix,"int64"));
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        var page=catalog.ConfigPages.Single(candidate=>candidate.Id=="201");
        page.IsExport=page.IsImport=page.IsNew=page.IsSave=1;
        page.WhereSql="yz_project_id=@current_yz_project_id";
        page.Extra.Remove("type");
        page.Extra["importMethod"]=JsonSerializer.SerializeToElement("OnlyNew");
        page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(mode);
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201"))
        {
            field.IsShow=mode=="list"&&includePath&&field.ConfigColumnId=="25"?1:0;
            field.IsEdit=includePath&&field.ConfigColumnId=="25"?1:0;
        }
        var leaf=catalog.ConfigColumns.Single(column=>column.Id=="25");
        leaf.Name="城市路径";
        if(includeRoot) AddColumn("281","country_id","国家","3",1);
        var scopedList=repeatsPage||redundant==1&&auxiliaryKind is "List" or "MiddleList";
        var scopedRoot=scopedList&&auxiliaryKind=="List";
        var cacheName=scopedRoot?"country_name":"area_name";
        if(scopedList)catalog.ConfigPages.Single(candidate=>candidate.Id==(scopedRoot?"301":"401")).WhereSql="yz_project_id=@current_yz_project_id AND status=1";
        if(fixedRoot)
        {
            catalog.ConfigColumns.Add(new(){Id="281",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="country_id",
                Name="国家",LinkConfigTableId="3",LogicalType="int64"});
            page.WhereSql+=" AND country_id=@parent_id";
        }
        AddColumn("282","area_id","地区",linked?"4":"",2);
        if (legacyParentCase)
        {
            var actualParent = catalog.ConfigColumns.Single(column => column.ConfigTableId == "4" &&
                column.ColumnName == prefix + "_country_id");
            foreach (var column in catalog.ConfigColumns.Where(column => column.ConfigTableId == "2" && column.ControlKind == "CascadeTree"))
            {
                var detail = JsonNode.Parse(column.ControlDetail)!.AsObject();
                var level = detail["levels"]!.AsArray().Single(item => item!["table"]!.GetValue<string>() == prefix + "_area")!;
                level["parentField"] = actualParent.ColumnName.ToUpperInvariant();
                column.ControlDetail = detail.ToJsonString();
            }
        }
        var model=GenerationModel.Create(catalog,ns);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-aux-roundtrip");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor=new RuntimeActor(901,"跨表上级导出",false,catalog.YzProjectId,"5");
            using var runtime=new SharedExcelReadTransport(assembly,ns,"AuxRoundSource",actor:actor,
                authorization:auxiliaryKind is "List" or "MiddleList"?new AncestorListExportAuthorization(actor,auxiliaryKind=="List"?"301":"401"):null,mysqlDialect:true);
            foreach(var (id,name) in new[]{(11L,"国甲"),(12L,"国乙")})
                Add(runtime,"Country",id,name);
            if(scopedList)
            {
                // 不在实际字典发布范围内的同名项不参与 Excel 或回填。
                var hiddenOption=new Dictionary<string,object?>
                    {["Id"]=13L,["YzProjectId"]=catalog.YzProjectId,["Name"]=scopedRoot?"国甲":"同名区",["Status"]=0};
                if(!scopedRoot)hiddenOption["AuxRoundCountryId"]=11L;
                runtime.Add(scopedRoot?"AuxRoundCountry":"AuxRoundArea",hiddenOption);
            }
            if(scopedList&&redundant==1)
            {
                var bindingFlags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
                var mutationType=assembly.GetType(ns+".Generated.GeneratedRelationMutation",true)!;
                var mutation=Assert.IsType<Metarill.Data.Relations.RelationMutationPlan>(mutationType.GetField("Plan",bindingFlags)!.GetValue(null));
                var hidden=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var bindings=Assert.IsAssignableFrom<System.Collections.IEnumerable>(mutation.GetType().GetProperty("Bindings",hidden)!.GetValue(mutation));
                var root=Assert.Single(bindings.Cast<object>(),binding=>Equals(cacheName,binding.GetType().GetProperty("Cache")!.GetValue(binding)));
                var condition=root.GetType().GetProperty("PublishedCondition")!.GetValue(root)!;
                Assert.Equal("status=1",condition.GetType().GetProperty("Definition")!.GetValue(condition));
                var maintenanceType=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!;
                var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(maintenanceType.GetProperty("Catalog")!.GetValue(null));
                var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
                var source=Assert.IsAssignableFrom<object>(plans["2"]);
                Assert.Null(source.GetType().GetProperty("Error")!.GetValue(source));
                var read=Assert.IsType<Metarill.Data.Queries.MySqlNonRedundantReadPlan>(source.GetType().GetProperty("Read")!.GetValue(source));
                var sql=Assert.IsType<string>(read.GetType().GetMethod("FromForFields",hidden)!.Invoke(read,[new[]{cacheName}]));
                Assert.Contains("`status`",sql,StringComparison.Ordinal);
            }
            Add(runtime,"Area",21L,"同名区","AuxRoundCountryId",11L);
            Add(runtime,"Area",23L,"别名区","AuxRoundCountryId",11L);
            Add(runtime,"Place",31L,"城甲","AuxRoundAreaId",21L);
            var cells=new Dictionary<string,object?>{["id"]=51L,["country_id"]=11L,["country_name"]="国甲",
                ["area_id"]=21L,["area_name"]="同名区",["place_id"]=31L};
            if(redundant==1)runtime.Add("AuxRoundSource",new Dictionary<string,object?>
            {
                ["Id"]=51L,["YzProjectId"]=catalog.YzProjectId,["CountryId"]=11L,["CountryName"]=scopedRoot?"旧国家名":"国甲",
                ["AreaId"]=21L,["AreaName"]="同名区",["PlaceId"]=31L
            });
            else runtime.Transport.QueryRows=(sql,parameters)=>
            {
                const char tick=(char)96;
                if(!sql.Contains($"FROM {tick}{prefix}_source{tick}",StringComparison.Ordinal))return null;
                Assert.Contains(parameters.Cast<System.Data.Common.DbParameter>(),parameter=>parameter.Value?.ToString()==catalog.YzProjectId);
                Assert.DoesNotContain("FOR UPDATE",sql,StringComparison.OrdinalIgnoreCase);
                var projection=sql.Replace(tick.ToString(),"",StringComparison.Ordinal);
                projection=projection[..projection.IndexOf(" FROM ",StringComparison.Ordinal)];
                Assert.Contains(" AS area_id",projection);
                var rows=new DataTable();
                var values=new List<object?>();
                foreach(var (key,value) in cells)
                    if(Regex.IsMatch(projection,$@"\bAS {key}\b"))Column(key,value);
                foreach(Match input in Regex.Matches(projection,@"b\.(\w+) AS (metarill_cross_input_\d+)"))
                    Column(input.Groups[2].Value,input.Groups[1].Value=="place_id"?31L:null);
                foreach(Match valid in Regex.Matches(projection,@" AS (metarill_cross_valid_\d+)"))
                    Column(valid.Groups[1].Value,1);
                rows.Rows.Add(values.ToArray());
                return rows;
                void Column(string key,object? value){rows.Columns.Add(key,typeof(object));values.Add(value??DBNull.Value);}
            };

            var request=new PageRequest{ParentId=fixedRoot?"11":null};
            var initial=await runtime.Export(request);
            Assert.Contains("地区",initial.Headers);
            if(auxiliaryKind=="List")Assert.Equal("国甲",Assert.Single(initial.Rows)[initial.Headers.ToList().IndexOf("国家")]);
            Assert.Equal(linked?"同名区":"21",Assert.Single(initial.Rows)[initial.Headers.ToList().IndexOf("地区")]);
            Assert.Equal(1,runtime.Snapshots);
            Assert.Equal(0,runtime.ExportLockCount);
            var importLocks=0;
            if(repeatsPage)
            {
                var exportedRow=Assert.Single(initial.Rows);
                var imported=await runtime.Parse(initial.Headers.Zip(exportedRow).ToDictionary(pair=>pair.First,pair=>pair.Second));
                Assert.Equal("11",imported["countryId"].GetString());
                Assert.Equal("21",imported["areaId"].GetString());
                importLocks=runtime.Reads.Count(value=>value.StartsWith("lock:",StringComparison.Ordinal));
                Assert.True(importLocks>0);
            }
            if(redundant==0&&linked)
            {
                cells["area_name"]="别名区";
                if(auxiliaryKind=="MiddleList")
                {
                    // 普通下拉沿原选项接口读实际名称，不用其它列上的派生显示值。
                    var fresh=await runtime.Export(request);
                    Assert.Equal("同名区",Assert.Single(fresh.Rows)[fresh.Headers.ToList().IndexOf("地区")]);
                }
                else
                {
                    var wrongId=await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Export(request));
                    Assert.Contains("不能唯一还原原节点",wrongId.Message);
                }
                cells["area_name"]="同名区";
            }

            Add(runtime,"Area",22L,"同名区","AuxRoundCountryId",12L);
            if(!linked)
            {
                var valid=await runtime.Export(request);
                Assert.Equal("21",Assert.Single(Assert.Single(valid.Rows)));
                return;
            }
            if(includeRoot||includePath||fixedRoot)
            {
                var valid=await runtime.Export(request);
                Assert.Equal("同名区",Assert.Single(valid.Rows)[valid.Headers.ToList().IndexOf("地区")]);
                Add(runtime,"Area",24L,"同名区","AuxRoundCountryId",11L);
            }
            var ambiguous=await Assert.ThrowsAsync<InvalidOperationException>(()=>runtime.Export(request));
            Assert.Contains("不能唯一还原",ambiguous.Message);
            Assert.Equal(importLocks,runtime.ExportLockCount);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}

        void AddColumn(string id,string field,string name,string link,int sort)
        {
            var column=new ColumnMetadata{Id=id,ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName=field,Name=name,LinkConfigTableId=link,LogicalType="int64",SortNo=sort,
                ControlKind=auxiliaryKind switch{"List" when field!="country_id"=>"","MiddleList"=>"",_=>auxiliaryKind}};
            if(column.ControlKind=="List")
            {
                column.ControlDetail=JsonSerializer.Serialize(new { tableId="3",table=prefix+"_country",nameField="name",whereSql="",orderBy="" });
                column.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("301");
            }
            if(auxiliaryKind=="MiddleList"&&field=="area_id")ConfigureMiddleList(column,prefix);
            if(repeatsPage&&column.ControlKind=="List")
            {
                var definition=JsonNode.Parse(column.ControlDetail)!.AsObject();
                definition["whereSql"]="(STATUS = 1)";
                column.ControlDetail=definition.ToJsonString();
            }
            catalog.ConfigColumns.Add(column);
            catalog.ConfigPageColumns.Add(new(){Id="201"+id,ConfigPageId="201",ConfigColumnId=id,
                IsShow=mode=="list"?1:0,IsEdit=1,SortNo=sort});
        }
        void Add(SharedExcelReadTransport runtime,string target,long id,string name,string? parentField=null,long parentId=0)
        {
            var row=new Dictionary<string,object?>{["Id"]=id,["YzProjectId"]=catalog.YzProjectId,["Name"]=name,["Status"]=1};
            if(parentField is not null)row[parentField]=parentId;
            runtime.Add("AuxRound"+target,row);
        }
    }

    /// <summary>原中间层下拉直接引用与级联相同的公开地区字典。</summary>
    private static void ConfigureMiddleList(ColumnMetadata column,string prefix)
    {
        column.ControlKind="List";
        column.ControlDetail=JsonSerializer.Serialize(new{tableId="4",table=prefix+"_area",nameField="name"});
        column.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement("401");
    }

    /// <summary>独立候选条件或目标页冲突不能借根层的下拉共用绕过。</summary>
    [Theory]
    [InlineData(false,"status=2","301")]
    [InlineData(true,"status=2","301")]
    [InlineData(false,"","401")]
    [InlineData(false,"status=2","401",true)]
    [InlineData(true,"","301",true)]
    public void Cross_ancestor_list_requires_same_published_membership(bool shared,string whereSql,string pageId,bool middle=false)
    {
        const string prefix="aux_list_conflict";
        var catalog=shared?SharedCrossTableGenerationTests.Catalog(prefix,"int64","int64"):
            RedundantMultiNameCacheTests.Published(CrossTableExcelImportColumnsTests.Catalog(prefix,"int64"));
        var targetId=middle?"4":"3";
        var upper=new ColumnMetadata{Id="281",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName=middle?"area_id":"country_id",
            LogicalType="int64",Name="上级",ControlKind="List",LinkConfigTableId=targetId,
            ControlDetail=JsonSerializer.Serialize(new { tableId=targetId,nameField="name",whereSql })};
        upper.Extra["linkConfigPageId"]=JsonSerializer.SerializeToElement(pageId);
        catalog.ConfigColumns.Add(upper);
        catalog.ConfigPageColumns.Add(new(){Id="201281",ConfigPageId="201",ConfigColumnId="281",IsEdit=1});
        var model=GenerationModel.Create(catalog,"Example.CrossListConflict");
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var rejected=CrossTableWriteCompilation.Resolve(model,table,Assert.Single(table.Pages),table.Columns.Single(column=>column.Source.Id=="25"));
        Assert.Null(rejected.Definition);
    }

    /// <summary>带独立选项约束的辅助列不能当作没有额外规则的文本输入。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cross_ancestor_keeps_incompatible_auxiliary_controls_blocked(bool shared)
    {
        const string prefix="aux_conflict";
        var catalog=shared?SharedCrossTableGenerationTests.Catalog(prefix,"int64","int64"):
            RedundantMultiNameCacheTests.Published(CrossTableExcelImportColumnsTests.Catalog(prefix,"int64"));
        catalog.ConfigColumns.Add(new(){Id="281",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
            ColumnName="country_id",LogicalType="int64",Name="国家",LinkConfigTableId="3",ControlKind="ConstDownList",ControlDetail="国甲|11"});
        catalog.ConfigPageColumns.Add(new(){Id="201281",ConfigPageId="201",ConfigColumnId="281",IsEdit=1});
        var model=GenerationModel.Create(catalog,"Example.IncompatibleCrossAuxiliary");
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        var resolved=CrossTableWriteCompilation.Resolve(model,table,page,table.Columns.Single(column=>column.Source.Id=="25"));
        Assert.Null(resolved.Definition);
        Assert.Contains("辅助ID",resolved.Reason);
    }

    /// <summary>原追加、覆盖、列表和详情仍拒绝未声明的导入或导出模式。</summary>
    [Theory]
    [InlineData("importMethod","unknown",CrossTableExcelRenderer.ImportAcceptancePending)]
    [InlineData("exportMethod","unknown",CrossTableExcelRenderer.ExportAcceptancePending)]
    public void R1_cross_excel_keeps_unverified_publication_gaps(string method,string mode,string expected)
    {
        var catalog = GlobalCrossCachedTargetFixture.Create(1, 1, "string", "int64", false);
        var page=catalog.ConfigPages.Single(page=>page.Id=="30");
        page.Extra[method]=JsonSerializer.SerializeToElement(mode);
        if(method=="exportMethod")page.IsExport=1;
        var gaps = GenerationCapabilityAudit.Collect(GenerationModel.Create(catalog, "Example.UnprovenR1Excel"));
        Assert.Contains(gaps, gap => gap.Reason == expected);
        Assert.Throws<InvalidOperationException>(() => new FrontendPackager().Validate(catalog));
    }

    /// <summary>普通和混合级联保留实体首列、实际父范围和两种原导出模式。</summary>
    [Theory]
    [InlineData("mixed-scoped","string","OnlyNew","list")]
    [InlineData("mixed-scoped","int64","OverWriteByFirstColumn","edit")]
    [InlineData("mixed-overwrite","string","OverWriteByFirstColumn","edit")]
    [InlineData("overwrite","int32","OverWriteByFirstColumn","list")]
    public async Task R0_scalar_overwrite_and_mixed_parent_publish_original_excel(string kind,string keyType,string mode,string exportMode)
    {
        var catalog = kind switch
        {
            "mixed-scoped" or "mixed-overwrite" => NonRedundantMixedCascadeTests.Catalog("unproven_mix", "string", "int64"),
            _ => NonRedundantCrossTableGenerationTests.Catalog("unproven_overwrite", "string", "int64")
        };
        if (kind == "overwrite") RedundantMultiNameCacheTests.Published(catalog);
        var importPage = catalog.ConfigPages.Single(page => page.Id == "201"); importPage.IsImport = importPage.IsExport = 1;
        importPage.Extra["importMethod"]=JsonSerializer.SerializeToElement(mode);
        importPage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(exportMode);
        var key=catalog.ConfigColumns.Single(column=>column.Id=="22");key.SortNo=-1;key.LogicalType=keyType;
        var path=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25");
        path.IsShow=1;path.IsEdit=1;path.Extra["isDetailShow"]=JsonSerializer.SerializeToElement(1);
        if (kind == "mixed-scoped")
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = "86", ConfigTableId = "2", ColumnName = "tree_owner_id", LogicalType = "int64",
                LinkConfigTableId = "6", YzProjectId = catalog.YzProjectId
            });
            importPage.WhereSql += " AND tree_owner_id=@parent_id";
        }
        const string rootNamespace="Example.ScalarCrossExcel";
        var model=GenerationModel.Create(catalog,rootNamespace);
        var table=model.Tables.Single(table=>table.Source.Id=="2");
        var page=table.Pages.Single(page=>page.Source.Id=="201");
        Assert.NotEmpty(CrossTableWriteCompilation.ForService(model,table,page));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);
        var import=ImportRenderer.Service(model,table,page);
        if(mode=="OverWriteByFirstColumn")
        {
            Assert.Contains("PageImportError.MissingOverwriteKey",import);
            Assert.Contains("entity.Name == key",import);
        }
        if(kind=="mixed-scoped")
            Assert.Contains("ValidateSelectionParents201Async(request.ParentId, actor, cancellationToken)",ExportRenderer.Service(model,table,page));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-scalar-cross-excel");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),rootNamespace);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            if (kind == "mixed-scoped")
            {
                var actor = new RuntimeActor(1, "导出回归", false, catalog.YzProjectId, page.Source.YzAdminTypeId);
                using var runtime = new SharedExcelReadTransport(assembly, rootNamespace, table.Name,
                    actor: actor, authorization: new ScopedExportAuthorization(actor));
                var error = await Assert.ThrowsAsync<RecordParentScopeException>(() => runtime.Export(new PageRequest { ParentId = "31" }));
                Assert.Contains("多选页父记录不存在、已删除或不属于当前项目", error.Message);
                Assert.Equal(model.Tables.Single(target => target.Source.Id == "6").Name, Assert.Single(runtime.ReadCalls).Entity);
                Assert.Equal(0, runtime.ExportLockCount);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原显式下拉导出仍要求来源导出及实际字典查询权限。</summary>
    private sealed class AncestorListExportAuthorization(RuntimeActor actor,string dictionaryPage) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string pageId,string operation)=>
            Assert.True((pageId,operation)==("201","export")||(pageId,operation)==(dictionaryPage,"list"),$"未发布的测试权限 {pageId}/{operation}");
    }

    /// <summary>模拟已获导出权限的真实身份，只允许夹具发布的页面用途。</summary>
    private sealed class ScopedExportAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation) =>
            Assert.True((pageId, operation) is ("201", "export") or ("601", "list"), $"未发布的测试权限 {pageId}/{operation}");
    }

    /// <summary>首列沿用单值字段原解析器，随后在来源页范围内按强类型当前值匹配。</summary>
    [Theory]
    [InlineData(0,"datetime","date_time")]
    [InlineData(1,"time","time")]
    [InlineData(0,"decimal","Text")]
    [InlineData(1,"bool","CheckBox")]
    [InlineData(0,"self-tree","CascadeTree")]
    [InlineData(1,"self-tree","CascadeTree")]
    public async Task Cross_excel_accepts_proven_scalar_first_keys(int redundant,string type,string control)
    {
        const string prefix="scalar_excel",ns="Example.MoreScalarCrossExcel";
        var catalog=redundant==0?NonRedundantMixedCascadeTests.Catalog(prefix,"string","int64"):
            RedundantMultiNameCacheTests.Published(CascadeMixedRequiredTests.Catalog(prefix));
        var source=catalog.ConfigPages.Single(page=>page.Id=="201");source.IsImport=source.IsExport=1;
        source.Extra["importMethod"]=JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        source.Extra["exportMethod"]=JsonSerializer.SerializeToElement("edit");
        var key=catalog.ConfigColumns.Single(column=>column.Id==(type=="self-tree"?"81":"22"));key.SortNo=-1;
        if(type!="self-tree"){key.LogicalType=type;key.ControlKind=control;}
        if(type=="time")key.ColumnType="time(6)";
        catalog.ConfigColumns.Single(column=>column.Id=="25").Name="地区路径";
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="2");var page=table.Pages.Single(item=>item.Source.Id=="201");
        Assert.NotEmpty(CrossTableWriteCompilation.ForService(model,table,page));
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);
        var import=ImportRenderer.Service(model,table,page);
        Assert.Contains("PageImportError.MissingOverwriteKey",import);
        Assert.Contains(type=="self-tree"?"entity.TreeId == key":"entity.Name == key",import);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-more-scalar-cross-excel");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>逐链验证独立控件、较长路径和共享组。精确或父范围只约束当前来源页。</summary>
    [Theory]
    [InlineData("independent",0,"list","OverWriteByFirstColumn")]
    [InlineData("dual-parent",0,"list","OverWriteByFirstColumn")]
    [InlineData("dual-parent",0,"edit","OnlyNew")]
    [InlineData("independent",1,"edit","OverWriteByFirstColumn")]
    [InlineData("mixed-parent",1,"edit","OverWriteByFirstColumn")]
    [InlineData("three-branch",0,"edit","OnlyNew")]
    [InlineData("three-branch",1,"list","OverWriteByFirstColumn")]
    [InlineData("long-path",0,"list","OverWriteByFirstColumn")]
    [InlineData("long-path",1,"edit","OnlyNew")]
    public async Task Remaining_fixed_cross_excel_topologies_have_no_publication_gap(string shape,int redundant,string export,string import)
    {
        const string prefix="matrix_excel", ns="Example.MatrixExcel";
        var catalog=shape=="mixed-parent"?RedundantMultiNameCacheTests.Published(CascadeMixedRequiredTests.Catalog(prefix)):
            SharedCrossTableGenerationTests.Catalog(prefix,"string","int64");
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=redundant;
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        var primary=catalog.ConfigColumns.Single(column=>column.Id=="25");
        if(shape is "independent" or "dual-parent")
        {
            var peer=catalog.ConfigColumns.Single(column=>column.Id=="80");
            var path=JsonNode.Parse(peer.ControlDetail)!;
            path["levels"]![0]!["columnPrefix"]="second_country";path["levels"]![1]!["columnPrefix"]="second_area";
            peer.ControlDetail=path.ToJsonString();
            page.WhereSql+=" AND country_id=@parent_id";
            if(shape=="dual-parent")page.WhereSql+=" AND second_country_id=@parent_id";
            page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(redundant==0?"country_name":"name");
        }
        if(shape=="mixed-parent")
        {
            catalog.ConfigColumns.Add(new(){Id="9898",ConfigTableId="2",YzProjectId=catalog.YzProjectId,
                ColumnName="tree_owner_id",LogicalType="int64",LinkConfigTableId="6"});
            page.WhereSql+=" AND tree_owner_id=@parent_id";
            page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("name");
        }
        if(shape=="three-branch")
        {
            // 第三条短路径的终点也是其它控件的中间层；共享定义仍由同一协调器核验。
            catalog.ConfigColumns.Single(column=>column.Id=="45").LinkConfigTableId="2";
            foreach(var control in catalog.ConfigColumns.Where(column=>column.Id is "25" or "80"))
            {
                var path=JsonNode.Parse(control.ControlDetail)!;path["levels"]![0]!["table"]=prefix+"_source";
                control.ControlDetail=path.ToJsonString();
            }
            var shorter=JsonNode.Parse(primary.ControlDetail)!;shorter["levels"]!.AsArray().RemoveAt(2);
            catalog.ConfigColumns.Add(new(){Id="9899",ConfigTableId="2",ColumnName="area_id",Name="短路径",
                LogicalType="string",ControlKind="CascadeTree",ControlDetail=shorter.ToJsonString(),
                LinkConfigTableId="4",YzProjectId=catalog.YzProjectId});
            catalog.ConfigPageColumns.Add(new(){Id="2019899",ConfigPageId="201",ConfigColumnId="9899",YzProjectId=catalog.YzProjectId});
        }
        if(shape=="long-path")
        {
            // 第三个和第四个角色使用同一张表，最后一层仍有独立物理父键。
            catalog.ConfigColumns.Add(new(){Id="9897",ConfigTableId="5",ColumnName="parent_place_id",
                LogicalType="int64",LinkConfigTableId="5",YzProjectId=catalog.YzProjectId});
            catalog.ConfigPageColumns.Add(new(){Id="5019897",ConfigPageId="501",ConfigColumnId="9897",YzProjectId=catalog.YzProjectId});
            var path=JsonNode.Parse(primary.ControlDetail)!;
            path["levels"]![2]!["columnPrefix"]="upper_place";
            path["levels"]!.AsArray().Add(JsonSerializer.SerializeToNode(new{key="lowerPlace",columnPrefix="place",
                table=prefix+"_place",parentField="parent_place_id"}));
            primary.ControlDetail=path.ToJsonString();
            page.WhereSql+=" AND upper_place_id=@parent_id";
        }
        page.IsImport=page.IsExport=1;
        page.Extra["importMethod"]=JsonSerializer.SerializeToElement(import);
        page.Extra["exportMethod"]=JsonSerializer.SerializeToElement(export);
        catalog.ConfigColumns.Single(column=>column.Id=="22").SortNo=-1;
        foreach(var column in catalog.ConfigColumns.Where(column=>column.ConfigTableId=="2"&&column.ControlKind=="CascadeTree"))
        {
            column.Name="路径"+column.Id;
            var field=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==page.Id&&item.ConfigColumnId==column.Id);
            field.IsShow=field.IsEdit=1;
        }

        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="2");
        var source=table.Pages.Single(item=>item.Source.Id==page.Id);
        var plans=CrossTableWriteCompilation.ForService(model,table,source);
        Assert.Equal(shape=="three-branch"?3:shape=="mixed-parent"?1:2,plans.Count);
        if(shape is "independent" or "dual-parent")Assert.Empty(SharedCrossTableCompilation.ForPage(model,table,source).Groups);
        if(shape=="dual-parent")Assert.Equal(2,source.Scopes.Count(scope=>scope.Source=="parent"));
        if(shape=="long-path")Assert.Contains(plans,plan=>plan.Levels.Count==4);
        if(page.Extra.ContainsKey("exactDataManageMatchField"))
            Assert.Equal(redundant==0,ExactDataManageCompilation.Resolve(model,table,source)!.Derived);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));new FrontendPackager().Validate(catalog);

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-fixed-cross-excel-matrix");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.MatrixExcelSourceService",true)!;
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>未知导入模式即使同页开启可用导出也不能通过发布。</summary>
    [Fact]
    public void R0_cross_excel_rejects_unknown_import_with_or_without_export()
    {
        var catalog=RepeatedCrossSourceTests.Catalog("unproven_repeat",3,"string","int64",false);
        var source=catalog.ConfigPages.Single(page=>page.Id=="201");
        source.IsImport=1;source.Extra["importMethod"]=JsonSerializer.SerializeToElement("unknown");
        foreach(var export in new[]{0,1})
        {
            source.IsExport=export;
            var model=GenerationModel.Create(catalog,"Example.UnprovenR0Excel");
            var table=model.Tables.Single(item=>item.Source.Id=="2");
            var page=table.Pages.Single(item=>item.Source.Id=="201");
            Assert.Equal(CrossTableExcelRenderer.ImportAcceptancePending,NonRedundantCrossTableSubset.Reason(model,table,page));
        }
    }

    /// <summary>公开R0可用不应扩大内部准备通道；没有Excel用途仍必须拒绝。</summary>
    [Fact]
    public void Internal_preparation_still_rejects_catalog_without_excel_usage()
    {
        var catalog = GlobalCachedCrossExcelNativePreparation.Catalog();
        foreach (var page in catalog.ConfigPages) { page.IsImport = 0; page.IsExport = 0; page.Extra.Remove("importMethod"); page.Extra.Remove("exportMethod"); }
        var model = GenerationModel.Create(catalog, "Example.NoExcel");
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        VerifyPathCapabilities(UniappRenderer.Render(model).Single(file => file.Path == "generation-capabilities.json").Content, false, false);
        Assert.Throws<InvalidOperationException>(() => CrossTableExcelApplicationPreparer.RequireCurrent(catalog, "Example.NoExcel"));
    }

    /// <summary>原导入／导出是独立开关；只开放一种用途不能把另一种也声明为支持。</summary>
    [Theory]
    [InlineData(1, 0, "")]
    [InlineData(0, 1, "")]
    [InlineData(1, 1, "OnlyNew")]
    public void Original_import_export_switches_are_reported_independently(int imports, int exports, string mode)
    {
        var catalog = GlobalCachedCrossExcelNativePreparation.Catalog();
        foreach (var page in catalog.ConfigPages)
        {
            page.IsImport = imports; page.IsExport = exports;
            if (imports == 1 && mode.Length > 0) page.Extra["importMethod"] = JsonSerializer.SerializeToElement(mode);
            if (imports == 0) page.Extra.Remove("importMethod");
            if (exports == 0) page.Extra.Remove("exportMethod");
        }
        var model = GenerationModel.Create(catalog, "Example.IndependentExcelFlags");
        new FrontendPackager().Validate(catalog);
        VerifyPathCapabilities(UniappRenderer.Render(model).Single(file => file.Path == "generation-capabilities.json").Content, imports == 1, exports == 1);
    }

    /// <summary>六模型包含八个实际跨表控件，能力清单必须与公开包／关闭用途的页面分别一致。</summary>
    private static void VerifyPathCapabilities(string text, bool imports, bool exports)
    {
        using var profile = JsonDocument.Parse(text);
        Assert.Empty(profile.RootElement.GetProperty("unsupportedControls").EnumerateArray());
        var paths = profile.RootElement.GetProperty("supportedControlSubsets").EnumerateArray()
            .Where(row => row.TryGetProperty("sourceMode", out var mode) && mode.GetString() == "crossTable" && row.GetProperty("storageMode").GetString() == "nonRedundant").ToArray();
        Assert.Equal(8, paths.Length);
        Assert.All(paths, row => { Assert.Equal(imports, row.GetProperty("pathCellImportSupported").GetBoolean()); Assert.Equal(exports, row.GetProperty("pathCellExportSupported").GetBoolean()); });
    }

    /// <summary>正规公开打包必须保留Web身份、完整元数据及原组件；包使用自身源码严格构建。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Public_six_model_Full_builds_with_original_pages_and_web_identity(bool overwrite)
    {
        var source = NonRedundantApplicationFixture.Root();
        var catalog = overwrite ? NonRedundantCrossOverwriteApplicationTests.Catalog() : GlobalCachedCrossExcelNativePreparation.Catalog();
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-r0-excel-publication");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new ApplicationPackager().Create(catalog, directory, "Example.PublishedR0Excel", source);
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".metarill-package.json")));
            Assert.Equal("FullApplication", manifest.RootElement.GetProperty("packageMode").GetString());
            Assert.Equal("web-database-v1", manifest.RootElement.GetProperty("authenticationProfile").GetString());
            Assert.False(File.Exists(Path.Combine(directory, CrossTableExcelApplicationPreparer.Marker)));
            VerifyPathCapabilities(await File.ReadAllTextAsync(Path.Combine(directory, "backend/generated/generation-capabilities.json")), true, true);
            var actual = JsonSerializer.Deserialize<MetadataCatalog>(await File.ReadAllTextAsync(Path.Combine(directory, "backend/metadata/project.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Equal(JsonSerializer.Serialize(catalog), JsonSerializer.Serialize(actual));
            foreach (var asset in new[] { "components/yzp-cascade-tree/yzp-cascade-tree.vue", "common/yzp_runtime/detailLayoutRuntime.js" })
                Assert.Equal(File.ReadAllBytes(Path.Combine(source, "frontend/metarill_uni_admin", asset)), File.ReadAllBytes(Path.Combine(directory, "frontend", asset)));
            foreach (var table in catalog.ConfigTables)
            {
                var hand = Path.Combine(directory, "backend/generated/Services", GenerationModel.Pascal(table.TableName) + "Service.cs");
                await File.AppendAllTextAsync(hand, "\n// 公开R0跨表Excel重复生成必须保留手写业务。\n");
            }
            var partials = Directory.GetFiles(Path.Combine(directory, "backend/generated/Services"), "*.cs")
                .Where(path => !path.EndsWith(".g.cs", StringComparison.Ordinal)).ToDictionary(path => path, File.ReadAllBytes);
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "backend/generated"), "Example.PublishedR0Excel");
            Assert.Equal(32, partials.Count);
            foreach (var partial in partials) Assert.Equal(partial.Value, await File.ReadAllBytesAsync(partial.Key));
            var build = NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", directory);
            foreach (var argument in new[] { "build", "backend/Application.Host/Application.Host.csproj", "-c", "Release", "-warnaserror", "--disable-build-servers", "--verbosity", "quiet" }) build.ArgumentList.Add(argument);
            await NonRedundantApplicationFixture.RunAsync(build);
            var hostDirectory = Path.Combine(directory, "backend/Application.Host");
            var host = NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", hostDirectory);
            host.ArgumentList.Add(Path.Combine(hostDirectory, "bin/Release/net10.0/Application.Host.dll"));
            host.Environment["ASPNETCORE_ENVIRONMENT"] = "Production"; host.Environment["DOTNET_ENVIRONMENT"] = "Production";
            host.Environment["Authentication__Mode"] = "Web"; host.Environment["Authentication__DevelopmentBootstrap__Enabled"] = "false";
            host.Environment["Database__Provider"] = "mysql"; host.Environment["Database__ExpectedDatabase"] = "offline";
            host.Environment["Database__ConnectionString"] = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1";
            host.Environment["Files__RootDirectory"] = Path.Combine(directory, "files"); host.Environment["Exports__RootDirectory"] = Path.Combine(directory, "exports");
            await using var running = await FreshHost.StartProbeAsync(host, "/health");
            foreach (var table in catalog.ConfigTables.Where(table => table.TableName.EndsWith("_cross_consumer", StringComparison.Ordinal)))
            {
                var page = catalog.ConfigPages.Single(page => page.ConfigTableId == table.Id);
                var route = "/api/admin/auto/" + table.TableName + "/" + page.Id + "/";
                foreach (var action in new[] { "page", "importDatas" + page.Id, "initExport" })
                    await FreshWebHttp.SendAsync(running.Client, System.Net.Http.HttpMethod.Post, route + action, new { }, System.Net.HttpStatusCode.Unauthorized);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }
}
