using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>固定名称筛选只编译可证明的存储列与原Vue键，实际SQL另由生成接口隔离测试覆盖。</summary>
public sealed class SelectionNameFilterCompilationTests
{
    /// <summary>单值名称case真实加入临时C#项目编译，原Vue仍提交相同辅助键。</summary>
    [Fact]
    public async Task Scalar_name_binding_matches_original_vue_key_and_compiles_real_typed_case()
    {
        var catalog=ScalarCatalog();var model=GenerationModel.Create(catalog,"Example.NameFilters");var table=model.Tables.Single(table=>table.Source.Id=="1");var page=table.Pages.Single();var plan=SelectionNameFilterCompilation.ForPage(model,table,page);var binding=Assert.Single(plan.Bindings);Assert.Empty(plan.Gaps);Assert.Equal("groupName",binding.FilterKey);Assert.Equal("group_name",binding.StorageColumn.Source.ColumnName);Assert.Equal(SelectionNameFilterKind.ScalarLike,binding.Kind);Assert.True(plan.ConsumedKeys.SetEquals(["groupName"]));Assert.DoesNotContain("groupId",plan.ConsumedKeys);
        var cases=SelectionNameFilterCompilation.RenderCases(plan);Assert.Contains("StringNameQuery.ApplyLike(session, query, entity => entity.GroupName, value)",cases);Assert.Contains("JsonValueKind.String",cases);Assert.DoesNotContain("JsonSerializer.Deserialize<long",cases);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-name-filter-compiler");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"generated");
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.NameFilters");var detail=File.ReadAllText(Path.Combine(output,"frontend/pages/yzp/customer-list-101.vue"));Assert.Contains("v-model='filters.groupName'",detail);
            await File.WriteAllTextAsync(Path.Combine(output,"Services/SelectionNameFilterCaseProbe.cs"),"using FreeSql; using System; using System.Text.Json; using System.Collections.Generic; using Example.NameFilters.Generated.Entities; namespace Example.NameFilters.Generated; public static class SelectionNameFilterCaseProbe { public static ISelect<Customer> Apply(Metarill.Data.DatabaseSession session,ISelect<Customer> query,string key,JsonElement raw) { var filter=new KeyValuePair<string,JsonElement>(key,raw); switch(filter.Key){"+cases+"default:throw new ArgumentException();} return query; }}");
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);Assert.NotNull(assembly.GetType("Example.NameFilters.Generated.SelectionNameFilterCaseProbe"));await RunProbe(output,"scalar");
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>冗余名称键继续筛选本页记录，表级和页级 Excel 条件仅进入导入查询。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Physical_single_name_filter_accepts_excel_only_control_conditions(bool overlay)
    {
        var catalog = PublishedScalarCatalog();
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "101");
        sourcePage.IsImport = 1;
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.Name = "分组";
        source.ControlDetail = JsonSerializer.Serialize(new { pageId = "201", nameField = "name", whereSql = "name LIKE '表定义%'" });
        if (overlay)
            catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "101" && field.ConfigColumnId == source.Id).Extra["controlDetail"] =
                JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new { whereSql = "name LIKE '页覆盖%'" }));

        const string ns = "Example.PhysicalSingleExcelScope";
        var model = GenerationModel.Create(catalog, ns);
        var tableModel = model.Tables.Single(table => table.Source.Id == "1");
        var pageModel = tableModel.Pages.Single();
        var nameFilter = SelectionNameFilterCompilation.ForPage(model, tableModel, pageModel);
        Assert.Empty(nameFilter.Gaps);
        Assert.Equal("groupName", Assert.Single(nameFilter.Bindings).FilterKey);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-single-excel-filter");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var output = Path.Combine(directory, "generated");
        try
        {
            new CSharpGenerator().Generate(catalog, output, ns);
            var list = await File.ReadAllTextAsync(Path.Combine(output, "frontend/pages/yzp/customer-list-101.vue"));
            Assert.Contains("v-model='filters.groupName'", list);
            var service = await File.ReadAllTextAsync(Path.Combine(output, "Services/CustomerService.g.cs"));
            Assert.Contains("StringNameQuery.ApplyLike(session, query, entity => entity.GroupName, value)", service);
            var importMethod = service.IndexOf("private async Task<JsonElement> ImportRelation101_21Async", StringComparison.Ordinal);
            Assert.True(importMethod >= 0);
            Assert.DoesNotContain("SingleImportCondition101_21.BindVariables", service[..importMethod]);
            Assert.Contains("SingleImportCondition101_21.BindVariables", service[importMethod..]);
            Assert.Contains("query=importCondition.ApplyConstants(query,session,\"single_control_import_101_21\")", service[importMethod..]);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var serviceType = assembly.GetType(ns + ".Generated.Services.CustomerService", throwOnError: true)!;
            var field = serviceType.GetField("SingleImportCondition101_21", BindingFlags.NonPublic | BindingFlags.Static)!;
            var plan = Assert.IsType<FixedConditionSqlPlan>(field.GetValue(null));
            var bound = plan.BindVariables(new Dictionary<string, object?>());
            var clause = bound.GetType().GetMethod("RenderConstants", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(bound, [new MySqlDatabaseProvider(), "excel", new Func<string, string>(name => name)])!;
            var parameters = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(clause.GetType().GetProperty("Parameters")!.GetValue(clause));
            Assert.Equal(overlay ? "页覆盖%" : "表定义%", Assert.Single(parameters).Value);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>普通冗余单选切换页级简称后，回执与 Excel 用简称，原持久化名称键继续服务列表。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redundant_single_page_name_override_preserves_stored_list_and_matches_excel(bool overwrite,string labelType="string")
    {
        const string ns = "Example.StoredSinglePageName";
        var catalog = PublishedScalarCatalog();
        if(labelType!="string")
            catalog.ConfigColumns.Single(column=>column.ConfigTableId=="2"&&column.ColumnName=="id").IsDbNotNull=1;
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "101");
        sourcePage.IsImport = sourcePage.IsExport = 1;
        sourcePage.Extra["exportMethod"] = JsonSerializer.SerializeToElement(overwrite ? "edit" : "list");
        sourcePage.Extra["importMethod"] = JsonSerializer.SerializeToElement(overwrite ? "OverWriteByFirstColumn" : "OnlyNew");
        var targetPage = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(catalog.ConfigPages.Single(page => page.Id == "201")))!;
        targetPage.Id = "202";
        catalog.ConfigPages.Add(targetPage);
        catalog.ConfigColumns.Add(new() { Id = "205", ConfigTableId = "2", ColumnName = "short_name", LogicalType = labelType,
            YzProjectId = catalog.YzProjectId });
        catalog.ConfigPageColumns.Add(new() { Id = "2205", ConfigPageId = "202", ConfigColumnId = "205",
            YzProjectId = catalog.YzProjectId, IsShow = 1 });
        var settings = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "101" && field.ConfigColumnId == "21");
        settings.Extra["controlDetail"] = JsonSerializer.SerializeToElement(new { pageId="202", nameField="short_name",
            whereSql=labelType=="string"?"short_name <> '停用'":"short_name <> 0" });

        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(table => table.Source.Id == "1");
        var page = table.Pages.Single();
        var plan = SelectionNameFilterCompilation.ForPage(model, table, page);
        Assert.Empty(plan.Gaps);
        var binding = Assert.Single(plan.Bindings);
        Assert.Equal("groupName", binding.FilterKey);
        Assert.Equal(SelectionNameFilterKind.ScalarLike, binding.Kind);
        var relation = Assert.Single(RelationCompilation.ForPage(model, page, forExcel: true));
        Assert.Equal("202", relation.TargetPage.Source.Id);
        Assert.Equal("short_name", relation.NameColumn.Source.ColumnName);
        Assert.True(relation.StoredNameWrite);
        Assert.NotNull(relation.ImportCondition);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-stored-single-page-name");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var package = new ApplicationPackager().Create(catalog, directory, ns, NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            var frontend = Path.Combine(directory, "frontend/pages/yzp");
            var detail = await File.ReadAllTextAsync(Path.Combine(frontend, "customer-detail-101.vue"));
            Assert.Contains("group_item-list-202.vue", detail);
            Assert.Contains(labelType switch
            {
                "int32" => "this.entity.groupName=row.shortName==null?null:String(row.shortName);",
                "decimal" => """this.entity.groupName=row.$selectionLabels?.["shortName"]??null;""",
                _ => "this.entity.groupName=row.shortName;"
            }, detail);
            var service = await File.ReadAllTextAsync(Path.Combine(directory, "backend/generated/Services/CustomerService.g.cs"));
            Assert.Contains("StringNameQuery.ApplyLike(session, query, entity => entity.GroupName, value)", service);
            if(labelType=="string")
            {
                Assert.Contains("row.ShortName==label", service);
                Assert.Contains("Name = entity.ShortName", service);
                Assert.Contains("single_control_import_101_21", service);
            }
            else
            {
                Assert.Contains("DerivedOptionsRows101_21Async",service);
                Assert.Contains("query=query.Where(row=>row.ShortName==key);",service);
                Assert.Contains(labelType=="int32"?"int.TryParse(label,":"""MultiValueLabel.Parse("decimal",cell.ToString().Trim())""",service);
                Assert.Contains("SingleImportCondition101_21.BindVariables",service);
            }
            Assert.Matches(@"entity\.GroupName = derivedRows\d+\[0\]\.Name", service);
            Assert.Contains("entity.GroupName = null; submitted.Add(\"group_name\")", service);
            Assert.Matches(@"var relationQuery\d+ = await OptionsScope101_21Async", service);
            await RunProbe(directory, "scalar");
            if (!overwrite)
                foreach (var operation in new[] { "restore", "build" })
                    await NonRedundantApplicationFixture.BuildAsync(directory, operation);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>改用整数或精确小数选择，保存仍重读同一项目字典的表级名称。</summary>
    [Theory]
    [InlineData(false,"int32")]
    [InlineData(true,"decimal")]
    public Task Redundant_single_scalar_override_preserves_stored_list_and_matches_excel(bool overwrite,string labelType) =>
        Redundant_single_page_name_override_preserves_stored_list_and_matches_excel(overwrite,labelType);

    /// <summary>原单选仅在筛选区开放时，查询使用已有物理名称列且两列都不出现在页面响应。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Physical_single_filter_only_uses_stored_name_without_projecting_it(bool sameTableOverride, bool changeName)
    {
        var catalog = PublishedScalarCatalog();
        var source = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "101" && field.ConfigColumnId == "21");
        source.IsShow = source.IsEdit = 0;
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == "101" && field.ConfigColumnId == "22");
        if (sameTableOverride)
        {
            var alternate = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(catalog.ConfigPages.Single(page => page.Id == "201")))!;
            alternate.Id = "202";
            catalog.ConfigPages.Add(alternate);
            catalog.ConfigPageColumns.Add(new() { Id = "2202", ConfigPageId = "202", ConfigColumnId = "202",
                YzProjectId = catalog.YzProjectId, IsShow = 1 });
            if (changeName)
            {
                catalog.ConfigColumns.Add(new() { Id = "205", ConfigTableId = "2", ColumnName = "short_name",
                    LogicalType = "string", YzProjectId = catalog.YzProjectId });
                catalog.ConfigPageColumns.Add(new() { Id = "2205", ConfigPageId = "202", ConfigColumnId = "205",
                    YzProjectId = catalog.YzProjectId, IsShow = 1 });
            }
            source.Extra["controlDetail"] = JsonSerializer.SerializeToElement(changeName
                ? """{"pageId":"202","nameField":"short_name"}""" : """{"pageId":"202"}""");
        }
        const string ns = "Example.PhysicalSingleFilterOnly";
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(table => table.Source.Id == "1");
        var plan = SelectionNameFilterCompilation.ForPage(model, table, table.Pages.Single());
        Assert.Empty(plan.Gaps);
        var binding = Assert.Single(plan.Bindings);
        Assert.Equal(SelectionNameFilterKind.ScalarLike, binding.Kind);
        Assert.Equal("groupName", binding.FilterKey);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if (sameTableOverride)
        {
            var target = catalog.ConfigPages.Single(page => page.Id == "202");
            target.Extra["type"] = JsonSerializer.SerializeToElement(0);
            var invalid = GenerationModel.Create(catalog, ns);
            var invalidTable = invalid.Tables.Single(item => item.Source.Id == "1");
            Assert.Contains(changeName ? "目标必须是原type=1单选页" : "目标页面必须是单选页",
                Assert.Single(SelectionNameFilterCompilation.ForPage(invalid, invalidTable, invalidTable.Pages.Single()).Gaps).Reason);
            target.Extra["type"] = JsonSerializer.SerializeToElement(1);
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-single-filter-only");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var package = new ApplicationPackager().Create(catalog, directory, ns, NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            var list = await File.ReadAllTextAsync(Path.Combine(directory, "frontend/pages/yzp/customer-list-101.vue"));
            Assert.Contains("v-model='filters.groupName'", list);
            Assert.DoesNotContain("item.groupName", list);
            var generated = Path.Combine(directory, "backend/generated");
            var service = await File.ReadAllTextAsync(Path.Combine(generated, "Services/CustomerService.g.cs"));
            Assert.Contains("StringNameQuery.ApplyLike(session, query, entity => entity.GroupName, value)", service);
            var vo = await File.ReadAllTextAsync(Path.Combine(generated, "VOs/CustomerPage101Vo.g.cs"));
            Assert.DoesNotContain("GroupName", vo);
            Assert.DoesNotContain("GroupId", vo);
            await RunProbe(directory, "scalar");
            if (!sameTableOverride)
                foreach (var operation in new[] { "restore", "build" })
                    await NonRedundantApplicationFixture.BuildAsync(directory, operation);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>用真实完整包核对单选门禁和原弹窗采用同一个有效目标页。</summary>
    [Theory]
    [InlineData("legacy")]
    [InlineData("overlay")]
    [InlineData("sameTable")]
    [InlineData("missing")]
    [InlineData("crossTable")]
    [InlineData("wrongHint")]
    public async Task Full_single_selection_resolves_the_same_published_page_as_original_popup(string scenario)
    {
        var catalog = PublishedScalarCatalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        var settings = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "101" && field.ConfigColumnId == source.Id);
        var alternatePage = scenario is "sameTable" or "crossTable";
        if (alternatePage)
        {
            catalog.ConfigPages.Add(new()
            {
                Id = "301", ConfigTableId = scenario == "crossTable" ? "1" : "2", YzProjectId = catalog.YzProjectId,
                YzAdminTypeId = "5", WhereSql = "yz_project_id=@current_yz_project_id",
                Extra = new() { ["type"] = JsonSerializer.SerializeToElement("1") }
            });
            var name = catalog.ConfigColumns.Single(column => column.ConfigTableId == (scenario == "crossTable" ? "1" : "2") && column.ColumnName == "name");
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "1301", ConfigPageId = "301", ConfigColumnId = name.Id, IsShow = 1, YzProjectId = catalog.YzProjectId
            });
            // 普通弹窗仍要保证目标一致，即使本字段未配置列表名称筛选。
            settings.Extra.Remove("isSearch");
            if (scenario == "crossTable") source.LinkConfigTableId = "";
        }
        if (scenario == "legacy")
        {
            source.ControlDetail = "";
            source.LinkConfigTableId = "";
            source.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("201");
        }
        else
        {
            if (scenario == "overlay") source.ControlDetail = "";
            settings.Extra["controlDetail"] = JsonSerializer.SerializeToElement(scenario switch
            {
                "missing" => """{"pageId":"999"}""",
                "sameTable" or "crossTable" => """{"pageId":"301"}""",
                "wrongHint" => """{"tableId":"1"}""",
                _ => """{"pageId":"201"}"""
            });
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-popup-source");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var packager = new ApplicationPackager();
            var sourceRoot = NonRedundantApplicationFixture.Root();
            if (scenario is "missing" or "crossTable" or "wrongHint")
            {
                Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog, directory, "Example.PublishedSingle"));
                Assert.False(Directory.Exists(directory));
                var error = Assert.Throws<InvalidOperationException>(() => packager.Create(catalog, directory, "Example.PublishedSingle", sourceRoot));
                Assert.Contains("目标关系尚未完成移植", error.Message);
                Assert.False(Directory.Exists(directory));
                return;
            }

            var package = packager.Create(catalog, directory, "Example.PublishedSingle", sourceRoot);
            Assert.True(package.FrontendIncluded);
            var detail = await File.ReadAllTextAsync(Path.Combine(directory, "frontend/pages/yzp/customer-detail-101.vue"));
            Assert.Contains(scenario == "sameTable" ? "@/pages/yzp/group_item-list-301.vue" : "@/pages/yzp/group_item-list-201.vue", detail);
            Assert.Contains("@onPopSelect=\"onPopSelect21\"", detail);
            Assert.Contains("selected-name-field=\"name\"", detail);
            Assert.Contains(":selectedIds=\"entity.groupId\"", detail);
            Assert.Contains("this.entity.groupId=row.id", detail);
            foreach (var operation in new[] { "restore", "build" })
                await NonRedundantApplicationFixture.BuildAsync(directory, operation);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>从旧快照直接生成与打包都须拒绝无法回传单条记录的目标列表。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Ordinary_single_publish_rejects_a_target_without_the_single_selection_contract(int? mode)
    {
        var catalog = PublishedScalarCatalog();
        var field = catalog.ConfigPageColumns.Single(setting => setting.ConfigPageId == "101" && setting.ConfigColumnId == "21");
        field.Extra.Remove("isSearch");
        var target = catalog.ConfigPages.Single(page => page.Id == "201");
        if (mode is int kind) target.Extra["type"] = JsonSerializer.SerializeToElement(kind);
        else target.Extra.Remove("type");

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-single-mode");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var model = GenerationModel.Create(catalog, "Example.SingleMode");
            Assert.Contains(GenerationCapabilityAudit.Collect(model), gap => gap.PageId == "101" &&
                gap.Column == "group_id" && gap.Reason.Contains("目标页面必须是单选页", StringComparison.Ordinal));
            var direct = Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(
                catalog, directory, model.Namespace));
            Assert.Contains("目标页面必须是单选页", direct.Message);
            Assert.False(Directory.Exists(directory));
            var full = Assert.Throws<InvalidOperationException>(() => new ApplicationPackager().Create(
                catalog, directory, model.Namespace, NonRedundantApplicationFixture.Root()));
            Assert.Contains("目标页面必须是单选页", full.Message);
            Assert.False(Directory.Exists(directory));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>完整包预检与原弹窗都绑定实际目标页的返回列，隐藏名称不能发布。</summary>
    [Fact]
    public async Task Ordinary_single_publish_requires_the_name_in_the_actual_target_projection()
    {
        var catalog = PublishedScalarCatalog();
        var source = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "101" && field.ConfigColumnId == "21");
        source.Extra.Remove("isSearch");
        var target = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "202");
        target.Extra["isInGrid"] = JsonSerializer.SerializeToElement(0);
        target.Extra["isInEdit"] = JsonSerializer.SerializeToElement(false);
        const string expected = "目标页面未开放读取显示字段：name";
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-single-name-projection");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var model = GenerationModel.Create(catalog, "Example.SingleNameProjection");
            Assert.Contains(GenerationCapabilityAudit.Collect(model), gap => gap.PageId == "101" &&
                gap.Column == "group_id" && gap.Reason.Contains(expected, StringComparison.Ordinal));
            Assert.Contains(expected, Assert.Throws<InvalidOperationException>(() =>
                new CSharpGenerator().Generate(catalog, directory, model.Namespace)).Message);
            Assert.Contains(expected, Assert.Throws<InvalidOperationException>(() =>
                new ApplicationPackager().Create(catalog, directory, model.Namespace, NonRedundantApplicationFixture.Root())).Message);
            Assert.False(Directory.Exists(directory));
            target.Extra["isInEdit"] = JsonSerializer.SerializeToElement(true);
            new CSharpGenerator().Generate(catalog, directory, model.Namespace);
            var vue = await File.ReadAllTextAsync(Path.Combine(directory, "frontend/pages/yzp/customer-detail-101.vue"));
            Assert.Contains("selected-name-field=\"name\"", vue);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>原单选按实际物理父字典筛选已维护的名称副本，弹窗和 Excel 保留同一发布范围。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Stored_project_selection_searches_the_same_published_name_cache(bool independentParent) =>
        VerifyStoredProjectCache(independentParent,targetHasParent:true);

    /// <summary>无父字典的固定状态也参与物理名称副本筛选、保存和维护。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Stored_project_selection_uses_fixed_page_without_target_parent(bool unparentedSource) =>
        VerifyStoredProjectCache(unparentedSource,targetHasParent:false);

    /// <summary>无父字典实时按登录门店过滤，物理副本按来源行保存的门店重算。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Stored_project_selection_uses_account_page_without_target_parent(bool unparentedSource) =>
        VerifyStoredProjectCache(unparentedSource,targetHasParent:false,accountScope:true);

    /// <summary>具备真实物理精确权限的单选仍按来源行归属维护已保存的名称副本。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,true)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    public Task Stored_project_selection_uses_physical_exact_dictionary_cache(bool independentParent,bool targetHasParent,bool accountScope) =>
        VerifyStoredProjectCache(independentParent,targetHasParent,accountScope,exactTarget:true);

    /// <summary>页级简称与表级名称写回共用同一字典范围，维护继续按来源行归属计算全称。</summary>
    [Theory]
    [InlineData(false,false,false,false)]
    [InlineData(false,true,true,false)]
    [InlineData(true,true,true,true)]
    public Task Stored_project_selection_page_label_keeps_canonical_cache_in_all_paths(
        bool independentParent,bool targetHasParent,bool accountScope,bool exactTarget) =>
        VerifyStoredProjectCache(independentParent,targetHasParent,accountScope,exactTarget,alternateName:true);

    /// <summary>固定页及精确数据范围的标量回执仍使用同一物理全称副本。</summary>
    [Theory]
    [InlineData(false,false,false,false,"bool")]
    [InlineData(true,true,true,true,"int64")]
    public Task Stored_project_selection_scalar_label_keeps_canonical_cache(
        bool independentParent,bool targetHasParent,bool accountScope,bool exactTarget,string labelType) =>
        VerifyStoredProjectCache(independentParent,targetHasParent,accountScope,exactTarget,alternateName:true,labelType:labelType);

    private static async Task VerifyStoredProjectCache(bool independentParent,bool targetHasParent,bool accountScope=false,
        bool exactTarget=false,bool alternateName=false,string labelType="string")
    {
        const string ns = "Example.StoredSelectionFilter";
        var catalog = RedundantMultiNameCacheTests.Published(RelationOptionsContractTests.Catalog());
        var owner = catalog.ConfigTables.Single(table=>table.Id=="2");
        var target = catalog.ConfigTables.Single(table=>table.Id=="3");
        owner.IsRongyu=target.IsRongyu=1;
        var foreign = catalog.ConfigColumns.Single(column=>column.Id=="25");
        foreign.ControlKind="SelectPage";
        foreign.ControlDetail="""{"pageId":"301","tableId":"3","nameField":"name"}""";
        var sourcePage = catalog.ConfigPages.Single(page=>page.Id=="201");
        sourcePage.IsImport=sourcePage.IsExport=1;
        sourcePage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(independentParent?"edit":"list");
        sourcePage.Extra["importMethod"]=JsonSerializer.SerializeToElement(independentParent?"OverWriteByFirstColumn":"OnlyNew");
        if(independentParent)
        {
            sourcePage.WhereSql="yz_project_id=@current_yz_project_id";
            catalog.ConfigPageColumns.Add(new(){Id="20126",YzProjectId=catalog.YzProjectId,ConfigPageId="201",ConfigColumnId="26",IsShow=1,IsEdit=1});
        }
        var targetPage = catalog.ConfigPages.Single(page=>page.Id=="301");
        targetPage.Extra["type"]=JsonSerializer.SerializeToElement(1);
        if(!targetHasParent) targetPage.WhereSql="yz_project_id=@current_yz_project_id";
        targetPage.WhereSql+=" AND status=1";
        catalog.ConfigColumns.AddRange([
            new(){Id="27",ConfigTableId="2",ColumnName="target_name",LogicalType="string",YzProjectId=catalog.YzProjectId,
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("target.name")}},
            new(){Id="37",ConfigTableId="3",ColumnName="status",LogicalType="int32",YzProjectId=catalog.YzProjectId}]);
        if(exactTarget)
        {
            catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",ColumnName="grant_code",LogicalType="string",YzProjectId=catalog.YzProjectId});
            targetPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("grantCode");
        }
        if(accountScope)
        {
            catalog.ConfigColumns.AddRange([
                new(){Id="28",ConfigTableId="2",ColumnName="store_id",LogicalType="int64",YzProjectId=catalog.YzProjectId},
                new(){Id="38",ConfigTableId="3",ColumnName="store_id",LogicalType="int64",YzProjectId=catalog.YzProjectId}]);
            sourcePage.WhereSql+=" AND store_id=@current_store_id";
            targetPage.WhereSql+=" AND store_id=@current_store_id";
        }
        catalog.ConfigPageColumns.Add(new(){Id="20127",ConfigPageId="201",ConfigColumnId="27",YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=0});
        var sourceField=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25");
        sourceField.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        if(alternateName)
        {
            catalog.ConfigColumns.Add(new(){Id="40",ConfigTableId="3",ColumnName="short_name",LogicalType=labelType,YzProjectId=catalog.YzProjectId});
            catalog.ConfigPageColumns.Add(new(){Id="30140",ConfigPageId="301",ConfigColumnId="40",YzProjectId=catalog.YzProjectId,IsShow=1,IsEdit=0});
            const string overlay="""{"nameField":"short_name"}""";
            sourceField.Extra["controlDetail"]=JsonSerializer.SerializeToElement(overlay);
            var display=catalog.ConfigPageColumns.Single(field=>field.Id=="30140");
            display.IsShow=0;
            Assert.Throws<InvalidOperationException>(()=>ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target));
            display.IsShow=1;
            sourceField.Extra["controlDetail"]=JsonSerializer.SerializeToElement("""{"nameField":"short_name","tableId":"2"}""");
            Assert.Throws<InvalidOperationException>(()=>ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target));
            sourceField.Extra["controlDetail"]=JsonSerializer.SerializeToElement(overlay);
        }

        var published=ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target);
        Assert.NotNull(published);
        Assert.Equal("301",published.Value.Page.Id);
        Assert.Equal("32",published.Value.Name.Id);
        var model=GenerationModel.Create(catalog,ns);
        var source=model.Tables.Single(table=>table.Source.Id=="2");
        var page=source.Pages.Single();
        var filter=SelectionNameFilterCompilation.ForPage(model,source,page);
        Assert.Empty(filter.Gaps);
        var binding=Assert.Single(filter.Bindings);
        Assert.Equal("targetName",binding.FilterKey);
        Assert.Equal("27",binding.StorageColumn.Source.Id);
        Assert.Equal(SelectionNameFilterKind.ScalarLike,binding.Kind);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-stored-selection-filter");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var serviceCode=await File.ReadAllTextAsync(Path.Combine(output,"Services/RelationSourceService.g.cs"));
            Assert.Contains("""StringNameQuery.ApplyLike(session, query, entity => entity.TargetName, value)""",serviceCode);
            Assert.Contains("ImportRelation201_25Async",serviceCode);
            Assert.Contains("Export201Async",serviceCode);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var orm=new FreeSql.FreeSqlBuilder().UseConnectionFactory(FreeSql.DataType.MySql,
                ()=>throw new InvalidOperationException("离线原单选筛选不连接数据库。")).UseAutoSyncStructure(false).Build();
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Database=offline;User ID=unused;"},orm);
            var mapper=Activator.CreateInstance(assembly.GetType(ns+".Generated.Mappers.RelationSourceMapper",true)!,session)!;
            var serviceType=assembly.GetType(ns+".Generated.Services.RelationSourceService",true)!;
            var arguments=new object?[serviceType.GetConstructors().Single().GetParameters().Length];
            arguments[0]=session;arguments[1]=mapper;arguments[2]=new SnowflakeIdGenerator(845);arguments[3]=Array.Empty<IRecordMutationObserver>();
            var service=Activator.CreateInstance(serviceType,arguments)!;
            var actor=new RuntimeActor(8,"离线名称筛选",false,catalog.YzProjectId,"5"){StoreId=9007199254742011L};
            var request=new PageRequest{ParentId=independentParent?null:"71",Filters=new(){["targetName"]=JsonSerializer.SerializeToElement("引号_'%")}};
            var query=serviceType.GetMethod("Query201",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(service,[request,actor])!;
            var entityType=assembly.GetType(ns+".Generated.Entities.RelationSource",true)!;
            const BindingFlags hidden=BindingFlags.NonPublic|BindingFlags.Instance;
            var maintenance=Assert.IsType<Metarill.Data.Relations.RelationMaintenanceCatalog>(
                assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",true)!.GetProperty("Catalog")!.GetValue(null));
            var plans=Assert.IsAssignableFrom<System.Collections.IDictionary>(maintenance.GetType().GetProperty("Plans",hidden)!.GetValue(maintenance));
            var stored=plans["2"]!;
            var read=stored.GetType().GetProperty("Read")!.GetValue(stored)!;
            var nameSql=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,["target_name"]));
            var joins=Assert.IsType<string>(read.GetType().GetProperty("From",hidden)!.GetValue(read));
            Assert.Contains("`relation_target`",joins);
            if(alternateName)
            {
                Assert.DoesNotContain("`short_name`",joins+nameSql);
                Assert.Contains("`name`",nameSql);
                var excel=Assert.Single(RelationCompilation.ForPage(model,page,forExcel:true),
                    relation=>relation.SourceColumn.Source.Id=="25");
                Assert.Equal("short_name",excel.NameColumn.Source.ColumnName);
                Assert.Matches("ShortName|short_name",serviceCode);
                Assert.Contains("AfterMutationAsync",serviceCode);
                Assert.DoesNotContain("entity.TargetName = derivedRows",serviceCode);
                var proof=Assert.Single(RelationPropagationCompilation.DerivedBindings(model),item=>item.Foreign.Source.Id=="25");
                Assert.Equal("301",proof.ScopedSinglePageId);
                Assert.Equal("32",proof.Value.Source.Id);
            }
            if(targetHasParent) Assert.Contains("`parent_id`",joins+nameSql);
            else Assert.DoesNotContain("`parent_id`",nameSql);
            Assert.Contains("`status`",joins+nameSql);
            if(exactTarget)
            {
                Assert.DoesNotContain("`grant_code`",joins+nameSql);
                Assert.Contains("""targetExactAuthorization.ResolveExactDataManage("301", "list", "")""",serviceCode);
                Assert.Contains("""new("grant_code", FixedReadComparison.In, targetExactScope.ReadLogical("string"))""",serviceCode);
                Assert.Contains("await DerivedOptionsRows201_25Async(request.ParentId,",serviceCode);
            }
            var references=Assert.IsAssignableFrom<System.Collections.IEnumerable>(read.GetType().GetProperty("PhysicalReferences",hidden)!.GetValue(read));
            Assert.Contains(references.Cast<object>(),item =>
            {
                var type=item.GetType();
                var column=type.GetProperty("Column")!.GetValue(item)!;
                return Equals("relation_target",type.GetProperty("Table")!.GetValue(item)) &&
                    Equals("status",column.GetType().GetProperty("Name")!.GetValue(column));
            });
            var sql=(string)typeof(SelectionNameFilterCompilationTests).GetMethod(nameof(FilterSql),BindingFlags.Static|BindingFlags.NonPublic)!
                .MakeGenericMethod(entityType).Invoke(null,[query])!;
            Assert.Contains("`target_name`",sql);
            Assert.Contains("LIKE",sql,StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("引号_",sql);
            if(!independentParent) Assert.Contains("`parent_id`",sql);
            if(accountScope)
            {
                Assert.Contains("`store_id`",sql);
                Assert.Matches(@"BINARY CAST\((?!b\.)\w+\.\x60store_id\x60 AS CHAR\)=BINARY CAST\(b\.\x60store_id\x60 AS CHAR\)",nameSql);
                Assert.Contains("""OptionsPageCondition201_25.BindAccount(actor).ApplyConstants(query,session,"options_page_201_25")""",serviceCode);
                var importStart=serviceCode.IndexOf("private async Task<JsonElement> ImportRelation201_25Async",StringComparison.Ordinal);
                Assert.True(importStart>=0);
                Assert.Matches(@"await (?:Derived)?OptionsScope201_25Async\(parentId,\s*(?:null|targetParentId|targetParent\.ToString\(\)|parentId),\s*actor\b",
                    serviceCode[importStart..]);
                Assert.Contains(references.Cast<object>(),item =>
                {
                    var type=item.GetType();
                    var column=type.GetProperty("Column")!.GetValue(item)!;
                    return Equals("relation_target",type.GetProperty("Table")!.GetValue(item)) &&
                        Equals("store_id",column.GetType().GetProperty("Name")!.GetValue(column));
                });
            }

            var front=output;
            // 新的物理分支已独立编译生成代码；组合中最复杂的精确权限模型额外编译完整包。
            if(!alternateName||exactTarget)
            {
                front=Path.Combine(directory,"app");
                Assert.True(new ApplicationPackager().Create(catalog,front,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
                foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(front,operation);
            }
            var list=await File.ReadAllTextAsync(Path.Combine(front,"frontend/pages/yzp/relation_source-list-201.vue"));
            Assert.Contains("v-model='filters.targetName'",list);
            if(alternateName)
            {
                var detail=await File.ReadAllTextAsync(Path.Combine(front,"frontend/pages/yzp/relation_source-detail-201.vue"));
                Assert.Contains(labelType=="bool"
                    ?"""this.entity.targetName=row.$selectionLabels?.["shortName"]??null;"""
                    :"this.entity.targetName=row.shortName;",detail);
                Assert.Contains("selected-name-field=\"shortName\"",detail);
            }
            await RunProbe(output,independentParent?"stored-independent":"stored-same");
        }
        finally { if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary); }

        if(targetHasParent)return;
        targetPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("missingGrantField");
        Assert.Null(ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target));
        if(exactTarget)
        {
            var grant=catalog.ConfigColumns.Single(column=>column.Id=="39");
            targetPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("grantCode");
            grant.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
            Assert.Null(ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target));
            grant.Extra.Remove("isJoinColumn");
        }
        else targetPage.Extra.Remove("exactDataManageMatchField");

        var fixedScope=targetPage.WhereSql;
        targetPage.WhereSql="yz_project_id=@current_yz_project_id AND status=@current_store_id";
        Assert.Null(ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target));
        targetPage.WhereSql=fixedScope;

        if(accountScope)
        {
            sourcePage.WhereSql=sourcePage.WhereSql.Replace(" AND store_id=@current_store_id","",StringComparison.Ordinal);
            var error=Assert.Throws<InvalidOperationException>(()=>
                RelationPropagationCompilation.DerivedBindings(GenerationModel.Create(catalog,ns)));
            Assert.Contains("物理账号归属",error.Message);
        }

        catalog.ConfigColumns.Single(column=>column.Id=="27").Extra.Remove("isJoinColumn");
        Assert.Null(ProjectScopedSingleRelationTarget.Resolve(catalog,owner,foreign,target));
    }

    /// <summary>非冗余来源的名称投影必须继承冗余单选字典的固定条件和当前账号。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,true)]
    public Task Live_project_selection_keeps_unparented_dictionary_scope(bool accountScope,bool sourceHasParent) =>
        VerifyLiveProjectSelectionScope(accountScope,sourceHasParent,exactTarget:false);

    /// <summary>精确权限约束字典访问；已经保存的名称仍遵循来源和字典固定范围。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,true)]
    public Task Live_project_selection_keeps_physical_exact_dictionary_scope(bool accountScope,bool sourceHasParent) =>
        VerifyLiveProjectSelectionScope(accountScope,sourceHasParent,exactTarget:true);

    /// <summary>物理父级的发布页同时沿实际字典联接执行固定条件，保留原选档和 Excel。</summary>
    [Theory]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    [InlineData(true,true,true)]
    [InlineData(false,true,true)]
    public Task Live_project_single_with_physical_parent_keeps_joined_dictionary_scope(
        bool selection,bool textParent,bool exact) =>
        VerifyLiveProjectSelectionScope(accountScope:true,sourceHasParent:true,exact,joinedPhysical:true,selection,textParent);

    /// <summary>名称副本使用相同字典范围，终点变化进入统一回填计划。</summary>
    [Theory]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public Task Stored_project_single_with_physical_parent_keeps_joined_dictionary_scope(bool selection,bool textParent) =>
        VerifyLiveProjectSelectionScope(accountScope:true,sourceHasParent:true,exactTarget:false,
            joinedPhysical:true,selection,textParent,storedSource:true);

    /// <summary>无父单选页的字典范围与来源页面是否有父键无关，四种来源和控件组合均使用已发布联接。</summary>
    [Theory]
    [InlineData(true,false,false,false)]
    [InlineData(false,false,true,true)]
    [InlineData(true,true,true,false)]
    [InlineData(false,true,false,true)]
    public Task Project_single_without_target_parent_keeps_joined_dictionary_scope(
        bool selection,bool storedSource,bool sourceHasParent,bool exact) =>
        VerifyLiveProjectSelectionScope(accountScope:true,sourceHasParent,exact,joinedPhysical:true,selection,
            storedSource:storedSource,targetHasParent:false);

    /// <summary>原 List 可将现有普通业务页作为字典，并应用该页固定联接和已认证的账号范围。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task List_using_ordinary_dictionary_page_preserves_joined_scope(bool storedSource,bool targetHasParent)=>
        VerifyLiveProjectSelectionScope(accountScope:true,sourceHasParent:targetHasParent,exactTarget:false,
            joinedPhysical:true,selection:false,storedSource:storedSource,targetHasParent:targetHasParent,ordinaryTarget:true);

    /// <summary>原下拉自身的固定联接条件在有无物理父级时使用同一个发布字典。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public Task List_joined_control_condition_uses_ordinary_dictionary_page(bool storedSource,bool targetHasParent)=>
        VerifyLiveProjectSelectionScope(accountScope:true,sourceHasParent:targetHasParent,exactTarget:false,
            joinedPhysical:true,selection:false,storedSource:storedSource,targetHasParent:targetHasParent,
            ordinaryTarget:true,controlJoin:true);

    private static async Task VerifyLiveProjectSelectionScope(bool accountScope,bool sourceHasParent,bool exactTarget,
        bool joinedPhysical=false,bool selection=true,bool textParent=false,bool storedSource=false,bool targetHasParent=true,
        bool ordinaryTarget=false,bool controlJoin=false)
    {
        const string ns="Example.LiveStoredSelection";
        var catalog=RedundantMultiNameCacheTests.Published(RelationOptionsContractTests.Catalog());
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=storedSource?1:0;
        catalog.ConfigTables.Single(table=>table.Id=="3").IsRongyu=joinedPhysical?0:1;
        var foreign=catalog.ConfigColumns.Single(column=>column.Id=="25");
        foreign.ControlKind=selection?"SelectPage":"List";
        foreign.ControlDetail="""{"pageId":"301","tableId":"3","nameField":"name"}""";
        var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="201");
        sourcePage.IsImport=sourcePage.IsExport=1;
        sourcePage.Extra["importMethod"]=JsonSerializer.SerializeToElement(sourceHasParent?"OverWriteByFirstColumn":"OnlyNew");
        sourcePage.Extra["exportMethod"]=JsonSerializer.SerializeToElement(sourceHasParent?"edit":"list");
        if(!sourceHasParent)sourcePage.WhereSql="yz_project_id=@current_yz_project_id";
        var targetPage=catalog.ConfigPages.Single(page=>page.Id=="301");
        targetPage.Extra["type"]=JsonSerializer.SerializeToElement(ordinaryTarget?0:1);
        targetPage.WhereSql="yz_project_id=@current_yz_project_id AND status=1";
        catalog.ConfigColumns.Add(new(){Id="37",ConfigTableId="3",ColumnName="status",LogicalType="int32",YzProjectId=catalog.YzProjectId});
        if(joinedPhysical)
        {
            if(targetHasParent)targetPage.WhereSql+=" AND parent_id=@parentId";
            if(controlJoin)
                foreign.ControlDetail="""{"pageId":"301","tableId":"3","nameField":"name","whereSql":"region_name <> '隐藏地区'"}""";
            else targetPage.WhereSql+=" AND region_name <> '隐藏地区'";
            if(textParent)
                foreach(var column in catalog.ConfigColumns.Where(column=>column.Id is "26" or "36"))
                    column.LogicalType="string";
            var project=catalog.YzProjectId;
            catalog.ConfigTables.Add(new(){Id="4",TableName="relation_region",YzProjectId=project,IsRongyu=1});
            catalog.ConfigColumns.AddRange([
                new(){Id="41",ConfigTableId="4",ColumnName="id",LogicalType="int64",YzProjectId=project,IsDbNotNull=1},
                new(){Id="42",ConfigTableId="4",ColumnName="name",LogicalType="string",YzProjectId=project},
                new(){Id="43",ConfigTableId="4",ColumnName="yz_project_id",LogicalType="int64",YzProjectId=project},
                new(){Id="44",ConfigTableId="4",ColumnName="store_id",LogicalType="int64",YzProjectId=project},
                new(){Id="45",ConfigTableId="3",ColumnName="region_id",LogicalType="int64",YzProjectId=project,
                    ControlKind="List",LinkConfigTableId="4",ControlDetail="""{"pageId":"401","tableId":"4","nameField":"name"}""",
                    Extra={["linkConfigPageId"]=JsonSerializer.SerializeToElement("401")}},
                new(){Id="46",ConfigTableId="3",ColumnName="region_name",LogicalType="string",YzProjectId=project,Extra={
                    ["columnFullName"]=JsonSerializer.SerializeToElement("region.name"),["isJoinColumn"]=JsonSerializer.SerializeToElement(1)}}
            ]);
            catalog.ConfigPages.Add(new(){Id="401",ConfigTableId="4",YzProjectId=project,YzAdminTypeId="5",
                WhereSql="yz_project_id=@current_yz_project_id AND store_id=@current_store_id AND name <> '字典停用'"});
            catalog.ConfigPageColumns.Add(new(){Id="40142",ConfigPageId="401",ConfigColumnId="42",YzProjectId=project,IsShow=1});
            catalog.ConfigPageColumns.Add(new(){Id="30145",ConfigPageId="301",ConfigColumnId="45",YzProjectId=project,IsShow=1});
            catalog.ConfigMenus.Add(new(){Id="8401",ConfigPageId="401",YzProjectId=project,YzAdminTypeId="5",
                Kind="GENERATED_PAGE",Name="地区"});
        }
        if(exactTarget)
        {
            catalog.ConfigColumns.Add(new(){Id="39",ConfigTableId="3",ColumnName="grant_code",LogicalType="string",YzProjectId=catalog.YzProjectId});
            targetPage.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement("grantCode");
        }
        if(accountScope)
        {
            catalog.ConfigColumns.Add(new(){Id="38",ConfigTableId="3",ColumnName="store_id",LogicalType="int64",YzProjectId=catalog.YzProjectId});
            targetPage.WhereSql+=" AND store_id=@current_store_id";
        }
        if(storedSource)
        {
            var project=catalog.YzProjectId;
            catalog.ConfigColumns.AddRange([
                new(){Id="27",ConfigTableId="2",ColumnName="target_name",LogicalType="string",YzProjectId=project,
                    Extra={["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("target.name")}},
                new(){Id="28",ConfigTableId="2",ColumnName="store_id",LogicalType="int64",YzProjectId=project}
            ]);
            catalog.ConfigPageColumns.Add(new(){Id="20127",ConfigPageId="201",ConfigColumnId="27",YzProjectId=project,IsShow=1});
            sourcePage.WhereSql+=" AND store_id=@current_store_id";
        }
        catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25")
            .Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        if(storedSource)
        {
            var maintenance=MixedRelationPropagationCompilation.ForModel(model);
            Assert.Contains("target_name",maintenance.MixedSourceColumns["relation_source"]);
            Assert.Contains("relation_region",maintenance.MixedTargets);
            var definitions=RelationPropagationCompilation.Definitions(
                RelationPropagationCompilation.DerivedBindings(model).Where(binding=>binding.Source.Source.Id=="2").ToArray());
            var compiler=typeof(Metarill.Data.Queries.NonRedundantReads).Assembly.GetType(
                "Metarill.Data.Queries.MySqlNonRedundantReadCompiler",throwOnError:true)!;
            var published=RelationPropagationCompilation.PublishedMaintenanceMetadata(model,definitions);
            var compiled=compiler.GetMethod("CompileRefresh",BindingFlags.Static|BindingFlags.NonPublic)!
                .Invoke(null,[published,"2",new[]{"target_name"},definitions,null])!;
            const BindingFlags hiddenRead=BindingFlags.Instance|BindingFlags.NonPublic;
            var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                compiled.GetType().GetProperty("Constants",hiddenRead)!.GetValue(compiled));
            Assert.Contains("隐藏地区",constants.Values);
            Assert.Contains("字典停用",constants.Values);
        }
        else
        {
            var published=Assert.Single(NonRedundantReadCompilation.ProjectSingleTargets(model,table,page,["target_name"]));
            Assert.Equal("301",published.PageId);
            if(joinedPhysical)Assert.Equal(targetHasParent?"26":null,published.SourceParentId);
            else
            {
                Assert.Equal("201",published.SourcePageId);
                Assert.Equal("201",published.ControlSourcePageId);
            }
            Assert.True(published.ApplyPageCondition);
            if(controlJoin)
            {
                var plan=Metarill.Data.Queries.NonRedundantReads.CompileProjectPage(catalog,"2",["target_name"],[],[],[published]);
                var actor=new RuntimeActor(8,"下拉名称范围",false,catalog.YzProjectId,"5"){StoreId=9007199254742011L};
                Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor with{StoreId=null}));
                const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
                var read=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan.BindAccount(actor))!;
                var name=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,["target_name"]));
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    read.GetType().GetProperty("Constants",hidden)!.GetValue(read));
                var from=Assert.IsType<string>(read.GetType().GetProperty("From",hidden)!.GetValue(read));
                var query=from+name;
                Assert.Contains("`relation_region`",query);
                Assert.Contains(constants,pair=>Equals(pair.Value,"隐藏地区")&&query.Contains(pair.Key,StringComparison.Ordinal));
                Assert.Contains(constants,pair=>Equals(pair.Value,"字典停用")&&query.Contains(pair.Key,StringComparison.Ordinal));
            }
        }
        var filter=SelectionNameFilterCompilation.ForPage(model,table,page);
        Assert.Empty(filter.Gaps);
        if(selection)Assert.Equal("targetName",Assert.Single(filter.Bindings).FilterKey);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-live-stored-selection-scope");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service=assembly.GetType(ns+".Generated.Services.RelationSourceService",true)!;
            var actor=new RuntimeActor(8,"离线单选范围",false,catalog.YzProjectId,"5"){StoreId=9007199254742011L};
            const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
            foreach(var member in storedSource||!selection?Array.Empty<string>():new[]{"ReadPlan201","ExportReadPlan201"})
            {
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    service.GetField(member,BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                Assert.Equal(accountScope,plan.RequiresAccount);
                if(accountScope)
                    Assert.Throws<UnauthorizedAccessException>(()=>plan.BindAccount(actor with{StoreId=null}));
                var read=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan.BindAccount(actor))!;
                var name=Assert.IsType<string>(read.GetType().GetMethod("Expression",hidden)!.Invoke(read,["target_name"]));
                var from=Assert.IsType<string>(read.GetType().GetProperty("From",hidden)!.GetValue(read));
                Assert.Contains("`relation_target`",from);
                Assert.Contains("`status`",from+name);
                if(joinedPhysical)
                {
                    if(targetHasParent)Assert.Contains("`parent_id`",from+name);
                    else Assert.DoesNotContain("`parent_id`",from+name);
                    Assert.Contains("`relation_region`",from+name);
                    Assert.Contains("`store_id`",from+name);
                }
                else Assert.DoesNotContain("`parent_id`",from+name);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    read.GetType().GetProperty("Constants",hidden)!.GetValue(read));
                Assert.Contains(1,constants.Values);
                if(joinedPhysical)
                {
                    Assert.Contains("隐藏地区",constants.Values);
                    Assert.Contains("字典停用",constants.Values);
                }
                if(accountScope)
                {
                    Assert.Contains("`store_id`",from+name);
                    Assert.Contains(actor.StoreId,constants.Values);
                }
            }
            Assert.NotNull(service.GetMethod("Import201Async"));
            Assert.NotNull(service.GetMethod("Export201Async"));
            if(joinedPhysical)
            {
                var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/RelationSourceService.g.cs"));
                var singleImport=selection&&!exactTarget;
                var member=singleImport?"SingleImportReadPlan201_25":"DerivedOptionsPlan201_25";
                var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                    service.GetField(member,BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                Assert.True(plan.RequiresAccount);
                var read=plan.GetType().GetProperty("MySql",hidden)!.GetValue(plan.BindAccount(actor))!;
                var scope=Assert.IsType<string>(read.GetType().GetProperty("Scope",hidden)!.GetValue(read));
                var from=Assert.IsType<string>(read.GetType().GetProperty("From",hidden)!.GetValue(read));
                Assert.Contains("`relation_region`",from+scope);
                var constants=Assert.IsAssignableFrom<IReadOnlyDictionary<string,object?>>(
                    read.GetType().GetProperty("Constants",hidden)!.GetValue(read));
                Assert.Contains("字典停用",constants.Values);
                if(singleImport)Assert.Contains("隐藏地区",constants.Values);
                var pageCondition=table.Pages.Single().Source.Id+"_25";
                Assert.Contains("OptionsPageCondition"+pageCondition,code);
                Assert.Contains("ImportRelation"+pageCondition+"Async",code);
                if(controlJoin)Assert.Contains("OptionsCondition"+pageCondition+".BindVariables",code);
                Assert.Contains("currentRead:true",code);
                if(selection&&textParent)
                    Assert.Contains("""FixedReadFilter.ForTextParent("parent_id",targetParentId!)""",code);
            }
            if(exactTarget)
            {
                var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/RelationSourceService.g.cs"));
                Assert.Contains("""targetExactAuthorization.ResolveExactDataManage("301", "list", "")""",code);
                Assert.Contains("""new("grant_code", FixedReadComparison.In, targetExactScope.ReadLogical("string"))""",code);
                Assert.Matches(joinedPhysical&&targetHasParent
                    ?@"await DerivedOptionsScope201_25Async\(parentId,\s*parentId,\s*actor,cancellationToken,locking:true\)"
                    :@"await DerivedOptionsScope201_25Async\(parentId,\s*null,\s*actor,cancellationToken,locking:true\)",code);
                if(!joinedPhysical)Assert.Contains("await DerivedOptionsRows201_25Async(request.ParentId,",code);
            }
            var app=Path.Combine(directory,"app");
            Assert.True(new ApplicationPackager().Create(catalog,app,ns,NonRedundantApplicationFixture.Root()).FrontendIncluded);
            foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(app,operation);
        }
        finally { if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>只渲染生成查询，不执行命令。</summary>
    private static string FilterSql<T>(object query) where T:class => ((FreeSql.ISelect<T>)query).ToSql("1");

    /// <summary>仅作为原列表筛选发布的关系，使用真实名称路径，无需把关联ID或名称加入记录。</summary>
    [Theory]
    [InlineData(false,0)]
    [InlineData(false,1)]
    [InlineData(true,0)]
    [InlineData(true,1)]
    public async Task Filter_only_selection_uses_proven_name_without_record_projection(bool multiple,int storage)
    {
        const string ns="Example.SelectionOnlyFilter";
        var catalog=RedundantMultiNameCacheTests.Published(multiple?GeneratedMultiSelectContractTests.Catalog():RelationOptionsContractTests.Catalog());
        var source=catalog.ConfigColumns.Single(column=>column.Id=="25");
        var sourceTable=catalog.ConfigTables.Single(table=>table.Id=="2");
        sourceTable.IsRongyu=storage;
        if(!multiple)
        {
            source.ControlKind="SelectPage";
            source.ControlDetail="""{"pageId":"301","nameField":"name"}""";
            catalog.ConfigPages.Single(page=>page.Id=="301").Extra["type"]=JsonSerializer.SerializeToElement(1);
            if(storage==1)
                catalog.ConfigColumns.Add(new() {Id="27",ConfigTableId="2",YzProjectId=catalog.YzProjectId,ColumnName="target_name",LogicalType="string",
                    Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement("target.name")}});
        }
        if(multiple&&storage==0)
        {
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="27");
            catalog.ConfigColumns.RemoveAll(column=>column.Id=="27");
        }
        var sourceField=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25");
        sourceField.IsShow=sourceField.IsEdit=0;
        sourceField.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        foreach(var display in catalog.ConfigPageColumns.Where(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="27"))
            display.IsShow=display.IsEdit=0;
        var model=GenerationModel.Create(catalog,ns);
        var table=model.Tables.Single(item=>item.Source.Id=="2");
        var page=Assert.Single(table.Pages);
        var key=multiple?"targetNames":"targetName";
        var plan=SelectionNameFilterCompilation.ForPage(model,table,page);
        Assert.Empty(plan.Gaps);
        var binding=Assert.Single(plan.Bindings);
        Assert.Equal(key,binding.FilterKey);
        Assert.Equal((multiple,storage) switch
        {
            (false,0)=>SelectionNameFilterKind.JoinedScalarLike,
            (false,1)=>SelectionNameFilterKind.ScalarLike,
            (true,0)=>SelectionNameFilterKind.JoinedJsonArrayAnyLike,
            _=>SelectionNameFilterKind.JsonArrayAnyLike
        },binding.Kind);
        var list=OriginalUniappListRenderer.Render(model,table,page);
        Assert.Contains($"v-model='filters.{key}'",list);
        var files=BackendRenderer.Render(model).ToDictionary(file=>file.Path,file=>file.Content);
        var dto=files[$"DTOs/{page.Name}Requests.g.cs"];
        var vo=files[$"VOs/{page.Name}Vo.g.cs"];
        Assert.DoesNotContain($" {binding.Source.Property} {{",dto);
        Assert.DoesNotContain($" {binding.Source.Property} {{",vo);
        Assert.DoesNotContain($" {binding.StorageColumn.Property} {{",vo);
        Assert.Contains($"case \"{key}\":",files[$"Services/{table.Name}Service.g.cs"]);
        Assert.DoesNotContain(GenerationCapabilityAudit.Collect(model),gap=>gap.Usage=="filter"&&gap.Column==source.ColumnName);
        var columnName=binding.StorageColumn.Source.ColumnName;
        if(storage==0)
        {
            var read=NonRedundantReadCompilation.ForPage(model,table,page);
            Assert.Contains(columnName,read.Dependencies);
            Assert.DoesNotContain(columnName,read.ReadOutputs);
        }

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-filter-only-selection");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var serviceType=assembly.GetType($"{ns}.Generated.Services.{table.Name}Service",true)!;
            var actor=new RuntimeActor(8,"离线名称筛选",false,catalog.YzProjectId,"5");
            const string searchText="筛选_'%";
            var request=new PageRequest{ParentId="71",Filters=new(){[key]=JsonSerializer.SerializeToElement(searchText)}};
            if(storage==0)
            {
                var filters=Assert.IsType<List<FixedReadFilter>>(serviceType.GetMethod("ReadFilters201",BindingFlags.Static|BindingFlags.NonPublic)!
                    .Invoke(null,[request,actor]));
                var filter=Assert.Single(filters,item=>item.Field==columnName);
                Assert.Equal(multiple?FixedReadComparison.JsonArrayAnyContains:FixedReadComparison.Contains,filter.Comparison);
                Assert.Equal(searchText,filter.Value);
            }
            else
            {
                using var orm=new FreeSql.FreeSqlBuilder().UseConnectionFactory(FreeSql.DataType.MySql,
                    ()=>throw new InvalidOperationException("离线名称筛选不连接数据库。")).UseAutoSyncStructure(false).Build();
                using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Database=offline;User ID=unused;"},orm);
                var mapper=Activator.CreateInstance(assembly.GetType($"{ns}.Generated.Mappers.{table.Name}Mapper",true)!,session)!;
                var arguments=new object?[serviceType.GetConstructors().Single().GetParameters().Length];
                arguments[0]=session;arguments[1]=mapper;arguments[2]=new SnowflakeIdGenerator(845);arguments[3]=Array.Empty<IRecordMutationObserver>();
                var service=Activator.CreateInstance(serviceType,arguments)!;
                var query=serviceType.GetMethod("Query201",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(service,[request,actor])!;
                var entity=assembly.GetType($"{ns}.Generated.Entities.{table.Name}",true)!;
                var sql=(string)typeof(SelectionNameFilterCompilationTests).GetMethod(nameof(FilterSql),BindingFlags.Static|BindingFlags.NonPublic)!
                    .MakeGenericMethod(entity).Invoke(null,[query])!;
                Assert.Contains($"`{columnName}`",sql);
                Assert.Contains(multiple?"JSON_SEARCH":"LIKE",sql,StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("筛选_",sql);
            }
        }
        finally
        {
            if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }

        if(storage==1&&!multiple)
        {
            // B821 允许同项目普通物理名称列独立筛选，列本身仍按页面的可见性发布。
            catalog.ConfigColumns.Single(column=>column.Id=="27").Extra.Clear();
            var ordinaryModel=GenerationModel.Create(catalog,ns);
            var ordinaryTable=ordinaryModel.Tables.Single(item=>item.Source.Id=="2");
            var ordinaryPage=Assert.Single(ordinaryTable.Pages);
            var ordinary=SelectionNameFilterCompilation.ForPage(ordinaryModel,ordinaryTable,ordinaryPage);
            Assert.Equal("targetName",Assert.Single(ordinary.Bindings).FilterKey);
            Assert.Empty(ordinary.Gaps);
            Assert.DoesNotContain(ordinaryPage.Readable,column=>column.JsonName=="targetName");
        }

        // 去掉显式筛选授权后，辅助名称不能单独进入查询。
        sourceField.Extra.Remove("isSearch");
        model=GenerationModel.Create(catalog,ns);
        table=model.Tables.Single(item=>item.Source.Id=="2");
        Assert.Empty(SelectionNameFilterCompilation.ForPage(model,table,Assert.Single(table.Pages)).Bindings);
    }

    /// <summary>多选按已证明Names列给出JSON数组绑定，没有方言不得退成序列化文本LIKE。</summary>
    [Fact]
    public async Task Redundant_multi_names_use_shared_original_key_and_require_real_json_dialect()
    {
        var catalog=GeneratedMultiSelectContractTests.Catalog();catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId=="25").Extra["isSearch"]=JsonSerializer.SerializeToElement(1);var model=GenerationModel.Create(catalog,"Example.MultiNameFilters");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=table.Pages.Single();var plan=SelectionNameFilterCompilation.ForPage(model,table,page);var binding=Assert.Single(plan.Bindings);Assert.Empty(plan.Gaps);Assert.Equal("targetNames",binding.FilterKey);Assert.Equal("27",binding.StorageColumn.Source.Id);Assert.Equal(SelectionNameFilterKind.JsonArrayAnyLike,binding.Kind);Assert.Throws<InvalidOperationException>(()=>SelectionNameFilterCompilation.RenderCases(plan));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-name-filter-compiler");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try{new CSharpGenerator().Generate(catalog,output,"Example.MultiNameFilters");Assert.Contains("v-model='filters.targetNames'",File.ReadAllText(Path.Combine(output,"frontend/pages/yzp/relation_source-list-201.vue")));await RunProbe(output,"multi");}
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }
    /// <summary>同名物理列独立开放筛选时保留显式缺口，BackendOnly可编译但Full不承诺已交付。</summary>
    [Fact]
    public async Task Name_key_collision_generates_one_rejection_case_and_shared_full_package_gap()
    {
        var catalog=GeneratedMultiSelectContractTests.Catalog();
        foreach(var id in new[]{"25","27"})catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId==id).Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        var model=GenerationModel.Create(catalog,"Example.NameCollision");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=table.Pages.Single();var plan=SelectionNameFilterCompilation.ForPage(model,table,page);
        Assert.Empty(plan.Bindings);Assert.Contains("冲突",Assert.Single(plan.Gaps).Reason);
        Assert.Contains(GenerationCapabilityAudit.Collect(model),gap=>gap.PageId=="201"&&gap.Usage=="filter"&&gap.Reason.Contains("冲突",StringComparison.Ordinal));
        var error=Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog));Assert.Contains("BackendOnly",error.Message);Assert.Contains("冲突",error.Message);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-name-filter-collision");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var result=new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.NameCollision");Assert.Contains(result.Warnings,warning=>warning.Contains("冲突",StringComparison.Ordinal));
            var service=File.ReadAllText(Path.Combine(directory,"generated/Services/RelationSourceService.g.cs"));Assert.Single(System.Text.RegularExpressions.Regex.Matches(service,"case \"targetNames\":"));Assert.Contains(JsonSerializer.Serialize(plan.Gaps.Single().Reason),service);
            using var capabilities=JsonDocument.Parse(File.ReadAllText(Path.Combine(directory,"generated/generation-capabilities.json")));Assert.Contains(capabilities.RootElement.GetProperty("unsupportedControls").EnumerateArray(),gap=>gap.GetProperty("usage").GetString()=="filter"&&gap.GetProperty("reason").GetString()!.Contains("冲突",StringComparison.Ordinal));
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var controller=assembly.GetType("Example.NameCollision.Generated.Controllers.RelationSourcePage201Controller",true)!;
            using var description=JsonDocument.Parse(controller.GetCustomAttribute<GeneratedPageFiltersAttribute>()!.SchemaJson);
            Assert.False(description.RootElement.GetProperty("properties").TryGetProperty("targetNames",out _));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原下拉仅用于筛选时，原文本框和生成查询使用同一个已证明的名称键。</summary>
    [Theory]
    [InlineData("stored")]
    [InlineData("joined")]
    [InlineData("automatic")]
    [InlineData("joined", "string")]
    [InlineData("automatic", "int32")]
    [InlineData("automatic", "string", false)]
    [InlineData("stored-cache", "string")]
    public Task List_name_overlay_uses_existing_storage_or_a_fixed_read_dependency(string storage, string? alternateType = null, bool scoped = true) =>
        AssertListNameOverlayAsync(storage, alternateType, scoped, "string");

    /// <summary>非文本表级名称按真实副本类型筛选，页面简称仍沿用原表级键。</summary>
    [Theory]
    [InlineData("int32", null)]
    [InlineData("int64", "string")]
    [InlineData("decimal", null)]
    [InlineData("double", null)]
    [InlineData("date", "string")]
    [InlineData("datetime", null)]
    [InlineData("time", null)]
    [InlineData("bool", null)]
    public Task List_name_overlay_filters_typed_stored_labels(string nameType, string? alternateType) =>
        AssertListNameOverlayAsync("stored-cache", alternateType, true, nameType);

    /// <summary>全局字典简称用于当前候选，原标量副本仍用于列表和维护。</summary>
    [Theory]
    [InlineData("int64", false, 0)]
    [InlineData("date", false, 1)]
    [InlineData("decimal", true, 0)]
    [InlineData("time", true, 1)]
    public Task Global_List_name_overlay_filters_typed_stored_labels(string nameType, bool globalSource, int targetStorage) =>
        AssertListNameOverlayAsync("stored-cache", "string", true, nameType, catalog =>
            ConfigureListNameOverlayPages(catalog, globalSource, targetStorage));

    /// <summary>表级名称仅拼写不同，原筛选继续使用同一实际辅助字段。</summary>
    [Theory]
    [InlineData("stored")]
    [InlineData("automatic")]
    public Task List_table_name_uses_legacy_column_case(string storage) =>
        AssertListNameOverlayAsync(storage, null, true, "string", legacyBaseline: true);

    /// <summary>两种存储使用同一原名称键，实际编辑页可使用旧大小写声明的简称。</summary>
    [Theory]
    [InlineData("stored-cache", true)]
    [InlineData("joined", false)]
    public Task List_name_overlay_binds_legacy_column_case(string storage, bool global) =>
        AssertListNameOverlayAsync(storage, "string", true, "int64", catalog =>
        {
            ConfigureListNameOverlayPages(catalog, false, 0, globalTarget: global);
            var relation = catalog.ConfigColumns.Single(field => field.Id == "21");
            relation.ControlDetail = """{"tableId":"2","pageId":"201","nameField":"NAME"}""";
            var mapping = catalog.ConfigPageColumns.Single(field => field.Id == "10221");
            mapping.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"nameField":"SHORT_NAME"}""");
        });

    /// <summary>原名称本身为标量时，非冗余列表从实际发布页读取简称并使用原名称键。</summary>
    [Theory]
    [InlineData("joined", "int64", "string", false, 0)]
    [InlineData("automatic", "decimal", "bool", true, 0)]
    [InlineData("joined", "date", "string", false, 1)]
    [InlineData("automatic", "time", "int32", true, 1)]
    public Task Global_List_name_overlay_reads_typed_realtime_labels(string storage, string nameType, string alternateType,
        bool globalSource, int targetStorage) =>
        AssertListNameOverlayAsync(storage, alternateType, true, nameType, catalog =>
            ConfigureListNameOverlayPages(catalog, globalSource, targetStorage));

    /// <summary>项目内新简称使用实际来源页及已发布字典，显式和自动名称共用原字段键。</summary>
    [Theory]
    [InlineData("joined", "int64", "string", 0)]
    [InlineData("automatic", "decimal", "bool", 0)]
    [InlineData("joined", "date", "string", 1)]
    [InlineData("automatic", "time", "int32", 1)]
    public Task Project_List_name_overlay_reads_typed_realtime_labels(string storage, string nameType, string alternateType,
        int targetStorage) =>
        AssertListNameOverlayAsync(storage, alternateType, true, nameType, catalog =>
            ConfigureListNameOverlayPages(catalog, false, targetStorage, globalTarget: false));

    /// <summary>简称已按文本发布时，原按钮和只读条件都按原回显值判断，避免误用表级日历类型。</summary>
    [Theory]
    [InlineData("date", false)]
    [InlineData("time", false)]
    [InlineData("date", true)]
    [InlineData("time", true)]
    public async Task Published_text_label_controls_original_readonly_and_business_button(string nameType, bool host)
    {
        const string ns = "Example.TypedLabelRule";
        const string buttonId = "901002";
        var catalog = ListNameOverlayCatalog("joined");
        catalog.ConfigColumns.Single(field => field.Id == "22").LogicalType = nameType;
        catalog.ConfigColumns.Single(field => field.ConfigTableId == "2" && field.ColumnName == "name").LogicalType = nameType;
        ListNameOverlayAlternate(catalog, "string");
        ConfigureListNameOverlayPages(catalog, false, 1, globalTarget: false);
        var page = catalog.ConfigPages.Single(page => page.Id == "102");
        const string rule = """{"conditions":[{"field":"group_name","operator":"ne","value":"不显示"}]}""";
        page.Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("groupName == '只读简称'");
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new { id = buttonId, configPageId = page.Id,
            configTableId = page.ConfigTableId, yzProjectId = catalog.YzProjectId, name = "简称操作", actionType = 1,
            sql = "/admin/custom/typed-label/probe", visibleScheme = "VisibleWhenWritable", visibleRuleJson = rule }));
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-list-name-overlay");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var package = new ApplicationPackager().Create(catalog, directory, ns, NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            if (!host)
            {
                var model = GenerationModel.Create(catalog, ns);
                var table = model.Tables.Single(table => table.Source.Id == "1");
                var edit = table.Pages.Single(page => page.Source.Id == "102");
                var options = OriginalVisibilityCompilation.Button(model, table, edit, buttonId, "VisibleWhenWritable", rule);
                var detail = await File.ReadAllTextAsync(Path.Combine(directory, "frontend/pages/yzp/customer-detail-102.vue"));
                Assert.Contains("this.entity.groupName", detail);
                Assert.DoesNotContain("yzp.readOnlyValues.", detail);
                Assert.DoesNotContain("calendarFields", options.Keys);
                Assert.DoesNotContain("timeFields", options.Keys);
                Assert.Equal("groupName", Assert.IsType<Dictionary<string, string>>(options["fieldAliases"])["group_name"]);
                return;
            }

            foreach (var operation in new[] { "restore", "build" })
                await NonRedundantApplicationFixture.BuildAsync(directory, operation);
            var assembly = Assembly.Load(await File.ReadAllBytesAsync(Path.Combine(directory,
                "backend/Application.Host/bin/Debug/net10.0/Application.Host.dll")));
            var published = Assert.IsType<AgentPublishedButton>(AgentHostCatalog.ForApplication(catalog, assembly).FindButton(buttonId));
            var entityType = assembly.GetType(ns + ".Generated.Entities.Customer", true)!;
            var initialize = entityType.GetMethod("SetGeneratedRuleValues", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var require = typeof(AgentHostCatalog).Assembly.GetType("Metarill.Runtime.Agent.AgentButtonVisibility", true)!
                .GetMethod("Require", BindingFlags.NonPublic | BindingFlags.Static)!;
            void Require(string value)
            {
                var record = Activator.CreateInstance(entityType)!;
                initialize.Invoke(record, [new Dictionary<string, object?> { ["group_name"] = value }]);
                require.Invoke(null, [published, record, entityType, JsonDefaults.Options]);
            }
            Require("可写简称");
            var locked = Assert.Throws<TargetInvocationException>(() => Require("只读简称"));
            Assert.Contains("当前记录为只读", Assert.IsType<BusinessRuleException>(locked.InnerException).Message);
            var hidden = Assert.Throws<TargetInvocationException>(() => Require("不显示"));
            Assert.Contains("当前记录不允许执行该按钮", Assert.IsType<BusinessRuleException>(hidden.InnerException).Message);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>原弹窗单选的标量表级名称可以由实际发布页的简称替代。</summary>
    [Theory]
    [InlineData("joined", "int64", "string", false, 0)]
    [InlineData("automatic", "decimal", "bool", false, 1)]
    [InlineData("joined", "date", "string", true, 1)]
    [InlineData("automatic", "time", "decimal", true, 0)]
    public Task Selection_page_overlay_reads_typed_realtime_labels(string storage, string nameType, string alternateType,
        bool globalTarget, int targetStorage) =>
        AssertListNameOverlayAsync(storage, alternateType, true, nameType, catalog =>
            ConfigureSelectionOverlayPages(catalog, false, globalTarget, targetStorage));

    /// <summary>原单选显示列的大写声明使用实际发布的全称和简称。</summary>
    [Theory]
    [InlineData("joined", false, 0)]
    [InlineData("stored-cache", true, 1)]
    public Task Selection_page_overlay_binds_legacy_column_case(string storage, bool globalTarget, int targetStorage) =>
        AssertListNameOverlayAsync(storage, "string", true, "int64", catalog =>
        {
            ConfigureSelectionOverlayPages(catalog, false, globalTarget, targetStorage);
            var source = catalog.ConfigColumns.Single(field => field.Id == "21");
            source.ControlDetail = """{"tableId":"2","pageId":"201","nameField":"NAME"}""";
            var mapping = catalog.ConfigPageColumns.Single(field => field.Id == "10221");
            mapping.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"nameField":"SHORT_NAME"}""");
        });

    /// <summary>冗余单选用本页简称回执，已存标量名称仍是列表和维护的真实值。</summary>
    [Theory]
    [InlineData("int64", "string", false, false, 0)]
    [InlineData("date", "string", false, false, 1)]
    [InlineData("decimal", "bool", false, true, 0)]
    [InlineData("time", "decimal", true, true, 1)]
    public Task Selection_page_overlay_filters_typed_stored_labels(string nameType, string alternateType,
        bool globalSource, bool globalTarget, int targetStorage) =>
        AssertListNameOverlayAsync("stored-cache", alternateType, true, nameType, catalog =>
            ConfigureSelectionOverlayPages(catalog, globalSource, globalTarget, targetStorage));

    /// <summary>普通项目字典的默认项目范围足以维护真实副本及同页简称。</summary>
    [Theory]
    [InlineData("string", "int32", 0)]
    [InlineData("int64", "string", 1)]
    public Task Selection_page_overlay_keeps_managed_name_for_project_only_dictionary(
        string nameType, string alternateType, int targetStorage) =>
        AssertListNameOverlayAsync("stored-cache", alternateType, true, nameType, catalog =>
        {
            ConfigureSelectionOverlayPages(catalog, false, false, targetStorage);
            catalog.ConfigPages.Single(page => page.Id == "201").WhereSql = "yz_project_id=@current_yz_project_id";
        });

    /// <summary>项目内默认字典未配置简称时，仍保存同类型的名称副本并登记维护。</summary>
    [Theory]
    [InlineData("string", 0)]
    [InlineData("int64", 1)]
    public Task Selection_page_uses_managed_default_name_for_project_only_dictionary(string nameType, int targetStorage) =>
        AssertListNameOverlayAsync("stored-cache", null, true, nameType, catalog =>
        {
            ConfigureSelectionOverlayPages(catalog, false, false, targetStorage);
            catalog.ConfigPages.Single(page => page.Id == "201").WhereSql = "yz_project_id=@current_yz_project_id";
            catalog.ConfigPageColumns.Single(field => field.Id == "10221").Extra.Remove("controlDetail");
        });

    private static void ConfigureSelectionOverlayPages(MetadataCatalog catalog, bool globalSource, bool globalTarget, int targetStorage)
    {
        ConfigureListNameOverlayPages(catalog, globalSource, targetStorage, globalTarget);
        catalog.ConfigPages.Single(page => page.Id == "201").Extra["type"] = JsonSerializer.SerializeToElement(1);
        catalog.ConfigColumns.Single(field => field.Id == "21").ControlKind = "SelectPage";
    }

    /// <summary>发布后的读取计划必须重证简称，隐藏列或不同于原配置的字段 ID 均被拒绝。</summary>
    [Fact]
    public void Project_List_name_overlay_rejects_hidden_or_unbound_realtime_labels()
    {
        var catalog = ListNameOverlayCatalog("joined");
        foreach (var field in catalog.ConfigColumns.Where(field => field.Id is "22" or "202"))
            field.LogicalType = "int64";
        ListNameOverlayAlternate(catalog, "string");
        ConfigureListNameOverlayPages(catalog, false, 0, globalTarget: false);
        var model = GenerationModel.Create(catalog, "Example.ProjectListNameProof");
        var table = model.Tables.Single(item => item.Source.Id == "1");
        var page = table.Pages.Single(item => item.Source.Id == "101");
        var scope = Assert.Single(NonRedundantReadCompilation.ProjectSingleTargets(model, table, page, ["group_name"]));
        Assert.Equal("205", scope.DisplayNameColumnId);
        NonRedundantReadPlan Compile(NonRedundantSingleTargetScope binding) =>
            NonRedundantReadCompilation.CompilePage(model, table, ["group_name"], [], [], [binding], []);
        Assert.Equal("string", Compile(scope).OutputTypes["group_name"]);
        Assert.Throws<InvalidOperationException>(() => Compile(scope with { DisplayNameColumnId = "202" }));
        var label = catalog.ConfigPageColumns.Single(field => field.Id == "2205");
        label.IsShow = label.IsEdit = 0;
        Assert.Throws<InvalidOperationException>(() => Compile(scope));
    }

    /// <summary>同一 CLR 日期类型不代表同一逻辑副本，字典页隐藏的简称不能参与原候选。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Global_List_name_overlay_rejects_unpublished_or_mismatched_label(bool hiddenLabel)
    {
        var catalog = ListNameOverlayCatalog("stored-cache");
        var name = catalog.ConfigColumns.Single(field => field.Id == "202");
        var cache = catalog.ConfigColumns.Single(field => field.Id == "22");
        name.LogicalType = cache.LogicalType = "date";
        ListNameOverlayAlternate(catalog, "string");
        ConfigureListNameOverlayPages(catalog, false, 0);
        var owner = catalog.ConfigTables.Single(table => table.Id == "1");
        var target = catalog.ConfigTables.Single(table => table.Id == "2");
        var foreign = catalog.ConfigColumns.Single(field => field.Id == "21");
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "101");
        Assert.Equal("short_name", GlobalSingleRelationTarget.RequireCachedForPage(catalog, owner, foreign, target, sourcePage).Name.ColumnName);
        if (hiddenLabel)
        {
            var label = catalog.ConfigPageColumns.Single(field => field.Id == "2205");
            label.Extra["isInGrid"] = JsonSerializer.SerializeToElement(0);
            label.Extra["isInEdit"] = JsonSerializer.SerializeToElement(0);
        }
        else cache.LogicalType = "datetime";
        Assert.Throws<InvalidOperationException>(() => GlobalSingleRelationTarget.RequireCachedForPage(catalog, owner, foreign, target, sourcePage));
    }

    /// <summary>筛选页和编辑页共用一个实际发布的字典页。</summary>
    private static void ConfigureListNameOverlayPages(MetadataCatalog catalog, bool globalSource, int targetStorage, bool globalTarget = true)
    {
        var target = catalog.ConfigTables.Single(table => table.Id == "2");
        var source = catalog.ConfigTables.Single(table => table.Id == "1");
        if (globalTarget) target.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        target.IsRongyu = targetStorage;
        if (globalSource) source.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        var targetPage = catalog.ConfigPages.Single(page => page.Id == "201");
        targetPage.WhereSql += " AND status=1";
        var foreign = catalog.ConfigColumns.Single(field => field.Id == "21");
        foreign.ControlDetail = """{"tableId":"2","pageId":"201","nameField":"name"}""";
        // 同一个项目发布原筛选页和实际可编辑业务页，校对同一字典的显示及持久值。
        var original = catalog.ConfigPages.Single(page => page.Id == "101");
        catalog.ConfigPages.Add(new() { Id = "102", ConfigTableId = "1", Name = "客户编辑", YzProjectId = catalog.YzProjectId,
            YzAdminTypeId = original.YzAdminTypeId, WhereSql = original.WhereSql, IsNew = 1, IsSave = 1, IsImport = 1, IsExport = 1 });
        catalog.ConfigPageColumns.AddRange([
            new() { Id = "10212", ConfigPageId = "102", ConfigColumnId = "12", YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1 },
            new() { Id = "10221", ConfigPageId = "102", ConfigColumnId = "21", YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1,
                Extra = new() { ["controlDetail"] = JsonSerializer.SerializeToElement("""{"nameField":"short_name"}""") } }
        ]);
        if (catalog.ConfigColumns.Any(field => field.Id == "22"))
        {
            catalog.ConfigPageColumns.Add(new() { Id = "10222", ConfigPageId = "102", ConfigColumnId = "22",
                YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 0 });
            if (source.IsRongyu == 0)
            {
                var edit = catalog.ConfigPages.Single(page => page.Id == "102");
                // 实际业务页还会在详情钩子和原只读规则中读取该名称。
                edit.Extra["isBeforeGet"] = JsonSerializer.SerializeToElement(1);
                edit.Extra["isUpdate"] = JsonSerializer.SerializeToElement(1);
                edit.Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("groupName == '简称示例'");
            }
        }
    }

    private static async Task AssertListNameOverlayAsync(string storage, string? alternateType, bool scoped, string nameType,
        Action<MetadataCatalog>? configurePages = null, bool legacyBaseline = false)
    {
        var catalog = ListNameOverlayCatalog(storage);
        var stored = catalog.ConfigTables.Single(item => item.Id == "1").IsRongyu == 1;
        if (nameType != "string")
        {
            // 显式名称列使用字典表级的同一逻辑类型。
            if (catalog.ConfigColumns.SingleOrDefault(item => item.Id == "22") is { } nameColumn)
                nameColumn.LogicalType = nameType;
            catalog.ConfigColumns.Single(item => item.ConfigTableId == "2" && item.ColumnName == "name").LogicalType = nameType;
        }
        if (alternateType is not null) ListNameOverlayAlternate(catalog, alternateType);
        if (!scoped) catalog.ConfigColumns.Single(item => item.Id == "21").ControlDetail = """{"tableId":"2","nameField":"name"}""";
        configurePages?.Invoke(catalog);
        if (legacyBaseline)
        {
            var source = catalog.ConfigColumns.Single(field => field.Id == "21");
            var detail = JsonSerializer.Deserialize<Dictionary<string, string>>(source.ControlDetail)!;
            detail["nameField"] = "NAME";
            source.ControlDetail = JsonSerializer.Serialize(detail);
        }
        const string ns = "Example.ListNameOverlay";
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(item => item.Source.Id == "1");
        var page = table.Pages.Single(item => item.Source.Id == "101");
        var plan = SelectionNameFilterCompilation.ForPage(model, table, page);
        Assert.Empty(plan.Gaps);
        var binding = Assert.Single(plan.Bindings);
        Assert.Equal("groupName", binding.FilterKey);
        var kind = stored ? nameType switch
        {
            "string" => SelectionNameFilterKind.ScalarLike,
            "int32" or "int64" => SelectionNameFilterKind.IntegerLike,
            _ => SelectionNameFilterKind.TypedLike
        } : SelectionNameFilterKind.JoinedScalarLike;
        Assert.Equal(kind, binding.Kind);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));
        if (configurePages is not null)
        {
            var edit = table.Pages.Single(item => item.Source.Id == "102");
            var relation = Assert.Single(RelationCompilation.ForPage(model, edit, forExcel: stored), item => item.SourceColumn.Source.Id == "21");
            Assert.Equal(alternateType is null ? "name" : "short_name", relation.NameColumn.Source.ColumnName);
            Assert.Equal("201", relation.TargetPage.Source.Id);
            if (stored)
            {
                var maintenance = Assert.Single(RelationPropagationCompilation.DerivedBindings(model), item => item.Foreign.Source.Id == "21");
                Assert.Equal("name", maintenance.Value.Source.ColumnName);
                Assert.Equal("201", maintenance.ScopedSinglePageId);
            }
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-list-name-overlay");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var package = new ApplicationPackager().Create(catalog, directory, ns, NonRedundantApplicationFixture.Root());
            Assert.True(package.FrontendIncluded);
            var list = await File.ReadAllTextAsync(Path.Combine(directory, "frontend/pages/yzp/customer-list-101.vue"));
            Assert.Contains("v-model='filters.groupName'", list);
            Assert.DoesNotContain("v-model='filters.groupId'", list);
            var backend = Path.Combine(directory, "backend/generated");
            var service = await File.ReadAllTextAsync(Path.Combine(backend, "Services/CustomerService.g.cs"));
            if (configurePages is not null && catalog.ConfigColumns.Single(field => field.Id == "21").ControlKind == "SelectPage")
            {
                var detail = await File.ReadAllTextAsync(Path.Combine(directory, "frontend/pages/yzp/customer-detail-102.vue"));
                Assert.Contains(alternateType is null ? "selected-name-field=\"name\"" : "selected-name-field=\"shortName\"", detail);
                Assert.Contains(alternateType switch
                {
                    null => "this.entity.groupName=row.name;",
                    "string" => "this.entity.groupName=row.shortName;",
                    "int32" => "this.entity.groupName=row.shortName==null?null:String(row.shortName);",
                    _ => """this.entity.groupName=row.$selectionLabels?.["shortName"]??null;"""
                }, detail);
                Assert.Contains("ImportRelation102_21Async", service);
            }
            Assert.Contains("Count101Async", service);
            Assert.Contains("Export101Async", service);
            if (stored)
            {
                var predicate = kind switch
                {
                    SelectionNameFilterKind.IntegerLike => "ApplyIntegerLike(session, query, entity => entity.GroupName, value)",
                    SelectionNameFilterKind.TypedLike => $"ApplyTypedLike(session, query, entity => entity.GroupName, \"{nameType}\", value)",
                    _ => "ApplyLike(session, query, entity => entity.GroupName, value)"
                };
                Assert.Contains("StringNameQuery." + predicate, service);
                Assert.Contains("Query101(request, actor).CountAsync", service);
                Assert.Contains("Order101(Query101(request, actor), request)", service.Split("Export101Async")[^1]);
            }
            else
            {
                Assert.Contains("new(\"group_name\",FixedReadComparison.Contains,filter.Value.GetString()!)", service);
                Assert.Contains("StatisticsAsync(ReadPlan101.BindAccount(actor),ReadFilters101(request,actor)", service);
                Assert.Contains("ReadFilters101(request,actor)", service.Split("Export101Async")[^1]);
                var read = NonRedundantReadCompilation.ForPage(model, table, page);
                Assert.Contains("group_name", read.Dependencies);
                Assert.DoesNotContain("group_name", read.ReadOutputs);
                var scope = Assert.Single(read.SingleTargets);
                Assert.Equal("201", scope.PageId);
                if (configurePages is null)
                {
                    Assert.Equal(scoped ? "101" : null, scope.ControlSourcePageId);
                    Assert.Equal(scoped, scope.ApplyPageCondition);
                }
                else Assert.Equal("101", scope.SourcePageId);
                Assert.Equal(alternateType is null ? null : "205", scope.DisplayNameColumnId);
            }
            var vo = await File.ReadAllTextAsync(Path.Combine(backend, "VOs/CustomerPage101Vo.g.cs"));
            Assert.DoesNotContain("GroupName", vo);
            Assert.DoesNotContain("GroupId", vo);
            await RunProbe(directory, "scalar");
            foreach (var operation in new[] { "restore", "build" })
                await NonRedundantApplicationFixture.BuildAsync(directory, operation);
            if (stored && nameType != "string")
                await AssertStoredListNameQueryAsync(directory, ns, catalog.YzProjectId);
            if (!stored)
            {
                // 使用实际编译的完整包，确认精简发布快照能重建同一隐藏联接。
                var assembly = Assembly.Load(await File.ReadAllBytesAsync(Path.Combine(directory,
                    "backend/Application.Host/bin/Debug/net10.0/Application.Host.dll")));
                var type = assembly.GetType(ns + ".Generated.Services.CustomerService", throwOnError: true)!;
                foreach (var field in new[] { "ReadPlan101", "ExportReadPlan101" })
                {
                    var read = Assert.IsType<NonRedundantReadPlan>(type.GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
                    read.RequireScalarLabelOrigin("group_name");
                    Assert.DoesNotContain("group_name", read.OutputTypes.Keys);
                    if (alternateType is not null)
                    {
                        // 实际独立包的筛选表达式应读取本页简称，而非只通过同类型检查。
                        var mysql = typeof(NonRedundantReadPlan).GetProperty("MySql", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(read)!;
                        var expressions = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(mysql.GetType()
                            .GetProperty("Expressions", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(mysql));
                        Assert.Contains("`short_name`", expressions["group_name"]);
                    }
                }
                if (configurePages is not null)
                {
                    var read = Assert.IsType<NonRedundantReadPlan>(type.GetField("ReadPlan102", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null));
                    Assert.Equal("string", read.OutputTypes["group_name"]);
                    var display = assembly.GetType(ns + ".Generated.VOs.CustomerPage102Vo", true)!;
                    var row = read.OutputTypes.Keys.ToDictionary(key => key, _ => (object?)null);
                    row["group_name"] = "简称示例";
                    var detailVo = display.GetMethod("FromReadRow")!.Invoke(null, [row]);
                    Assert.Equal("简称示例", display.GetProperty("GroupName")!.GetValue(detailVo));
                    if (storage == "joined")
                    {
                        Assert.Contains("""NonRedundantReads.Value<string?>(rawRows[index],"group_name")""", service);
                        Assert.Contains("""NonRedundantReads.RuleValue<string?>(RuleRecordPlan102,row,"group_name")""", service);
                        Assert.Contains("PrepareDetailRow102", service);
                    }
                }
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>实际执行已编译查询，核对名称条件和高位数字关键词的参数，不需要连接数据库。</summary>
    private static async Task AssertStoredListNameQueryAsync(string directory, string ns, string projectId)
    {
        var assembly = Assembly.Load(await File.ReadAllBytesAsync(Path.Combine(directory,
            "backend/Application.Host/bin/Debug/net10.0/Application.Host.dll")));
        var type = assembly.GetType(ns + ".Generated.Services.CustomerService", true)!;
        using var session = new DatabaseSession(new() { Provider = "mysql", ExpectedDatabase = "metarill_business_test",
            ConnectionString = "Server=127.0.0.1;Database=metarill_business_test;User ID=unused;Password=unused;" });
        var mapper = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Mappers.CustomerMapper", true)!, [session])!;
        var args = new object?[type.GetConstructors().Single().GetParameters().Length];
        args[0] = session; args[1] = mapper; args[2] = new SnowflakeIdGenerator(863); args[3] = Array.Empty<IRecordMutationObserver>();
        const string keyword = "9007199254740993_%!";
        var input = new PageRequest { Filters = new() { ["groupName"] = JsonSerializer.SerializeToElement(keyword) } };
        var actor = new RuntimeActor(863, "离线名称筛选", false, projectId, "5");
        var query = type.GetMethod("Query101", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(Activator.CreateInstance(type, args), [input, actor])!;
        var sql = (string)query.GetType().GetMethod("ToSql", [typeof(string)])!.Invoke(query, ["1"])!;
        Assert.Contains("`group_name`", sql);
        Assert.Contains(" LIKE ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(keyword, sql);
        var parameters = Assert.IsAssignableFrom<IEnumerable<DbParameter>>(query.GetType().GetField("_params")!.GetValue(query));
        Assert.Contains(parameters, item => Equals(item.Value, "%9007199254740993!_!%!!%"));
    }

    /// <summary>原下拉显示 ID 时文本框使用物理源键，保留超过 JS 精确范围的主键。</summary>
    [Theory]
    [InlineData("stored", false, "id")]
    [InlineData("automatic", true, "id")]
    [InlineData("stored", false, "ID")]
    [InlineData("automatic", true, " Id ")]
    public async Task List_id_overlay_keeps_exact_source_filter_and_original_text_input(string storage, bool pageOverride, string display)
    {
        var catalog = ListNameOverlayCatalog(storage);
        if (pageOverride)
            catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == "21").Extra["controlDetail"] =
                JsonSerializer.SerializeToElement(new { nameField = display });
        else
            catalog.ConfigColumns.Single(item => item.Id == "21").ControlDetail = JsonSerializer.Serialize(new { tableId = "2", nameField = display });
        const string ns = "Example.ListIdOverlay";
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(item => item.Source.Id == "1");
        var plan = SelectionNameFilterCompilation.ForPage(model, table, Assert.Single(table.Pages));
        Assert.Empty(plan.Gaps);
        Assert.Empty(plan.Bindings);
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-list-id-overlay");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var output = Path.Combine(directory, "generated");
        try
        {
            new CSharpGenerator().Generate(catalog, output, ns);
            var list = await File.ReadAllTextAsync(Path.Combine(output, "frontend/pages/yzp/customer-list-101.vue"));
            Assert.Matches("<uni-easyinput[^>]*v-model='filters.groupId'", list);
            Assert.DoesNotContain("v-model='filters.groupName'", list);
            var generated = await File.ReadAllTextAsync(Path.Combine(output, "Services/CustomerService.g.cs"));
            Assert.Contains("case \"groupId\":", generated);
            Assert.DoesNotContain("case \"groupName\":", generated);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var type = assembly.GetType(ns + ".Generated.Services.CustomerService", true)!;
            var actor = new RuntimeActor(863, "离线主键筛选", false, catalog.YzProjectId, "5");
            const long largeId = 9007199254740993;
            var input = new PageRequest { Filters = new() { ["groupId"] = JsonSerializer.SerializeToElement(largeId.ToString()) } };
            if (storage == "stored")
            {
                using var session = new DatabaseSession(new() { Provider = "mysql", ExpectedDatabase = "metarill_business_test",
                    ConnectionString = "Server=127.0.0.1;Database=metarill_business_test;User ID=unused;Password=unused;" });
                var mapper = Activator.CreateInstance(assembly.GetType(ns + ".Generated.Mappers.CustomerMapper", true)!, [session])!;
                var args = new object?[type.GetConstructors().Single().GetParameters().Length];
                args[0] = session; args[1] = mapper; args[2] = new SnowflakeIdGenerator(863); args[3] = Array.Empty<IRecordMutationObserver>();
                var query = type.GetMethod("Query101", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(Activator.CreateInstance(type, args), [input, actor])!;
                var sql = (string)query.GetType().GetMethod("ToSql", [typeof(string)])!.Invoke(query, ["1"])!;
                var comparison = Regex.Match(sql, """`group_id`\s*=\s*(@\w+)""");
                Assert.True(comparison.Success, sql);
                // FreeSql 单独保存参数。核对主键比较实际参数的值与类型，避免仅检查 SQL 参数占位符。
                var parameters = Assert.IsAssignableFrom<IEnumerable<DbParameter>>(query.GetType().GetField("_params")!.GetValue(query));
                var parameter = Assert.Single(parameters, item => item.ParameterName.TrimStart('@') == comparison.Groups[1].Value[1..]);
                Assert.Equal(largeId, parameter.Value);
            }
            else
            {
                var filters = Assert.IsAssignableFrom<IEnumerable<FixedReadFilter>>(type.GetMethod("ReadFilters101", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, [input, actor]));
                var filter = Assert.Single(filters, item => item.Field == "group_id");
                Assert.Equal(FixedReadComparison.Equal, filter.Comparison);
                Assert.Equal(largeId, filter.Value);
            }
            await RunProbe(output, "numeric-scalar-id");
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>原下拉名称筛选必须沿同一外键、固定目标页和表级显示名。</summary>
    [Theory]
    [InlineData("renamed")]
    [InlineData("foreign-page")]
    [InlineData("unbound-storage")]
    public void List_name_overlay_rejects_unproved_paths(string scenario)
    {
        var catalog = ListNameOverlayCatalog("joined");
        var field = catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == "21");
        if (scenario == "renamed")
        {
            ListNameOverlayAlternate(catalog, "string");
            catalog.ConfigPageColumns.RemoveAll(item => item.ConfigColumnId == "205");
        }
        if (scenario == "foreign-page")
            field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"pageId":"101"}""");
        if (scenario == "unbound-storage")
            catalog.ConfigColumns.Single(item => item.Id == "22").Extra["columnFullName"] =
                JsonSerializer.SerializeToElement("group.id");
        var model = GenerationModel.Create(catalog, "Example.InvalidListNameOverlay");
        var table = model.Tables.Single(item => item.Source.Id == "1");
        var plan = SelectionNameFilterCompilation.ForPage(model, table, Assert.Single(table.Pages));
        Assert.Empty(plan.Bindings);
        Assert.Contains("名称筛选尚未支持", Assert.Single(plan.Gaps).Reason);
    }

    /// <summary>另一个物理标量在同一字典页发布，来源页继续使用表级辅助名。</summary>
    private static void ListNameOverlayAlternate(MetadataCatalog catalog, string type)
    {
        catalog.ConfigColumns.Add(new() { Id = "205", ConfigTableId = "2", ColumnName = "short_name",
            LogicalType = type, YzProjectId = catalog.YzProjectId });
        catalog.ConfigPageColumns.Add(new() { Id = "2205", ConfigPageId = "201", ConfigColumnId = "205",
            YzProjectId = catalog.YzProjectId, IsShow = 1 });
        catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == "21").Extra["controlDetail"] =
            JsonSerializer.SerializeToElement("""{"nameField":"short_name"}""");
    }

    /// <summary>原 List 的字典页可为普通列表。筛选配置不把隐藏的外键和名称加入返回值。</summary>
    private static MetadataCatalog ListNameOverlayCatalog(string storage)
    {
        var catalog = PublishedScalarCatalog();
        var foreign = catalog.ConfigColumns.Single(item => item.Id == "21");
        foreign.ControlKind = "List";
        foreign.ControlDetail = storage == "stored"
            ? """{"tableId":"2","nameField":"name"}"""
            : """{"tableId":"2","nameField":"name","whereSql":"status = 1"}""";
        foreign.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("201");
        var source = catalog.ConfigPageColumns.Single(item => item.ConfigColumnId == "21");
        source.IsShow = source.IsEdit = 0;
        source.Extra["controlKind"] = JsonSerializer.SerializeToElement("SelectPage");
        catalog.ConfigPages.Single(item => item.Id == "101").IsExport = 1;
        var target = catalog.ConfigPages.Single(item => item.Id == "201");
        target.Extra["type"] = JsonSerializer.SerializeToElement(0);
        catalog.ConfigColumns.Single(item => item.Id == "201").IsDbNotNull = 1;
        catalog.ConfigPageColumns.RemoveAll(item => item.ConfigColumnId == "22");
        if (storage != "stored")
        {
            foreach (var table in catalog.ConfigTables) table.IsRongyu = 0;
            catalog.ConfigColumns.Add(new() { Id = "204", ConfigTableId = "2", ColumnName = "status",
                LogicalType = "int32", YzProjectId = catalog.YzProjectId });
            if (storage == "automatic") catalog.ConfigColumns.RemoveAll(item => item.Id == "22");
            else
            {
                var name = catalog.ConfigColumns.Single(item => item.Id == "22");
                name.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
                name.Extra["columnFullName"] = JsonSerializer.SerializeToElement("group.name");
            }
            if (storage == "stored-cache") catalog.ConfigTables.Single(item => item.Id == "1").IsRongyu = 1;
        }
        return catalog;
    }

    /// <summary>原Vue的编辑控件覆盖不能借用另一种存储合同，反向文本覆盖保留源ID。</summary>
    [Theory]
    [InlineData("", "SelectPage")][InlineData("", "MultiSelectPage")]
    [InlineData("List", "SelectPage")][InlineData("List", "MultiSelectPage")]
    [InlineData("SelectPage", "Text")][InlineData("MultiSelectPage", "Text")]
    public async Task Effective_filter_kind_matrix_keeps_original_vue_keys_and_fixed_backend_boundaries(string sourceKind,string pageKind)
    {
        var multi=sourceKind=="MultiSelectPage";var catalog=multi?GeneratedMultiSelectContractTests.Catalog():ScalarCatalog();var tableId=multi?"2":"1";var pageId=multi?"201":"101";var columnId=multi?"25":"21";
        var source=catalog.ConfigColumns.Single(column=>column.Id==columnId);source.ControlKind=sourceKind;var settings=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==pageId&&field.ConfigColumnId==columnId);settings.Extra["isSearch"]=JsonSerializer.SerializeToElement(1);settings.Extra["controlKind"]=JsonSerializer.SerializeToElement(pageKind);
        var reverse=pageKind=="Text";var model=GenerationModel.Create(catalog,"Example.FilterKind");var table=model.Tables.Single(table=>table.Source.Id==tableId);var page=table.Pages.Single();var plan=SelectionNameFilterCompilation.ForPage(model,table,page);
        Assert.Empty(plan.Bindings);if(reverse)Assert.Empty(plan.Gaps);else Assert.Contains("页级controlKind",Assert.Single(plan.Gaps).Reason);
        var filterGaps=GenerationCapabilityAudit.Collect(model).Where(gap=>gap.PageId==pageId&&gap.Usage=="filter").ToArray();
        if(reverse){Assert.Empty(filterGaps);new FrontendPackager().Validate(catalog);}else{Assert.Contains(filterGaps,gap=>gap.Reason.Contains("页级controlKind",StringComparison.Ordinal));Assert.Contains("页级controlKind",Assert.Throws<InvalidOperationException>(()=>new FrontendPackager().Validate(catalog)).Message);}
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-filter-kind-matrix");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"generated");
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.FilterKind");var service=File.ReadAllText(Path.Combine(output,"Services",table.Name+"Service.g.cs"));var key=multi?"targetIds":"groupId";var name=multi?"targetNames":"groupName";
            Assert.Contains("case \""+key+"\":",service);if(reverse)Assert.DoesNotContain("case \""+name+"\":",service);else Assert.Contains("case \""+name+"\":",service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            // 构造真实生成Query但不执行SQL，连接串仅作离线ORM语法解析；不连接本机或共享数据库。
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="metarill_business_test",ConnectionString="Server=127.0.0.1;Database=metarill_business_test;User ID=unused;Password=unused;"});
            var mapper=Activator.CreateInstance(assembly.GetType("Example.FilterKind.Generated.Mappers."+table.Name+"Mapper",true)!,[session])!;var type=assembly.GetType("Example.FilterKind.Generated.Services."+table.Name+"Service",true)!;
            var args=new object?[type.GetConstructors().Single().GetParameters().Length];args[0]=session;args[1]=mapper;args[2]=new SnowflakeIdGenerator(863);args[3]=Array.Empty<IRecordMutationObserver>();var instance=Activator.CreateInstance(type,args)!;
            var query=type.GetMethod("Query"+pageId,BindingFlags.Instance|BindingFlags.NonPublic)!;var actor=new RuntimeActor(863,"离线有效控件合同",false,catalog.YzProjectId,"1");var request=new PageRequest{ParentId="9007199254742000",Filters=new(){[reverse?key:name]=JsonSerializer.SerializeToElement("9007199254740993")}};
            if(reverse)
            {
                Assert.NotNull(query.Invoke(instance,[request,actor]));
                if (!multi)
                {
                    request.Filters[key] = JsonSerializer.SerializeToElement("非法ID文本");
                    var failure = Assert.Throws<TargetInvocationException>(() => query.Invoke(instance, [request, actor]));
                    var invalidId = Assert.IsType<JsonException>(failure.InnerException);
                    Assert.Contains("记录标识必须为 int64 整数", invalidId.Message, StringComparison.Ordinal);
                }
            }
            else Assert.Contains("页级controlKind",Assert.IsType<ArgumentException>(Assert.Throws<TargetInvocationException>(()=>query.Invoke(instance,[request,actor])).InnerException).Message);
            await RunProbe(output,(multi?"multi":"scalar")+(reverse?"-id":""));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>原筛选复选分支优先使用源字段。单选和多选都保持源键。</summary>
    [Theory]
    [InlineData(false,false)][InlineData(true,false)][InlineData(false,true)][InlineData(true,true)]
    public async Task Checkbox_filter_priority_uses_the_source_field_without_enabling_name_search(bool multi,bool textOverride)
    {
        var catalog=multi?GeneratedMultiSelectContractTests.Catalog():ScalarCatalog();var tableId=multi?"2":"1";var pageId=multi?"201":"101";var columnId=multi?"25":"21";
        catalog.ConfigColumns.Single(column=>column.Id==columnId).Extra["filterControlKind"]=JsonSerializer.SerializeToElement("CheckBox");catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==pageId&&field.ConfigColumnId==columnId).Extra["isSearch"]=JsonSerializer.SerializeToElement(1);
        if(textOverride)catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==pageId&&field.ConfigColumnId==columnId).Extra["controlKind"]=JsonSerializer.SerializeToElement("Text");
        var model=GenerationModel.Create(catalog,"Example.CheckboxPriority");var table=model.Tables.Single(table=>table.Source.Id==tableId);var page=table.Pages.Single();var plan=SelectionNameFilterCompilation.ForPage(model,table,page);Assert.Empty(plan.Bindings);Assert.Empty(plan.Gaps);
        Assert.DoesNotContain(GenerationCapabilityAudit.Collect(model), gap => gap.PageId == pageId && gap.Usage == "filter");
        new FrontendPackager().Validate(catalog);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-filter-checkbox-priority");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.CheckboxPriority");var key=multi?"targetIds":"groupId";var name=multi?"targetNames":"groupName";var stem=multi?"relation_source":"customer";
            var vue=File.ReadAllText(Path.Combine(output,"frontend/pages/yzp/"+stem+"-list-"+pageId+".vue"));Assert.Contains("multiple v-model='filters."+key+"'",vue);Assert.DoesNotContain("v-model='filters."+name+"'",vue);
            Assert.DoesNotContain("case \""+name+"\":",File.ReadAllText(Path.Combine(output,"Services",table.Name+"Service.g.cs")));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>源字段显式允许筛选也不能替代存储/投影/目标或非冗余读计划的证明。</summary>
    [Theory]
    [InlineData("missing")][InlineData("hidden")][InlineData("join")][InlineData("type")][InlineData("nonredundant")][InlineData("targetHidden")][InlineData("override")][InlineData("scope")][InlineData("idFallback")][InlineData("targetOwnership")]
    public void Unsupported_metadata_produces_explicit_gap_without_guessing_name_columns(string scenario)
    {
        var catalog=ScalarCatalog();var storage=catalog.ConfigColumns.Single(column=>column.Id=="22");var field=catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="21");
        if(scenario=="missing"){catalog.ConfigColumns.Remove(storage);catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="22");}
        if(scenario=="hidden"){var settings=catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="22");settings.IsShow=0;settings.IsEdit=0;}
        if(scenario=="join")storage.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);
        if(scenario=="type")storage.LogicalType="int64";
        if(scenario=="nonredundant")catalog.ConfigTables.Single(table=>table.Id=="1").IsRongyu=0;
        if(scenario=="targetHidden")catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="201");
        if(scenario=="override")field.Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"nameField\":\"alias\"}");
        if(scenario=="scope")field.Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"whereSql\":\"name like @input\"}");
        if(scenario=="targetOwnership"){catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="2"&&column.ColumnName=="yz_project_id");catalog.ConfigPages.Single(page=>page.Id=="201").WhereSql="";}
        if(scenario=="idFallback")catalog.ConfigColumns.Single(column=>column.Id=="21").ControlDetail="{\"pageId\":\"201\",\"nameField\":\"id\"}";
        var model=GenerationModel.Create(catalog,"Example.NameGap");var table=model.Tables.Single(table=>table.Source.Id=="1");var plan=SelectionNameFilterCompilation.ForPage(model,table,table.Pages.Single());Assert.Empty(plan.Bindings);Assert.Single(plan.Gaps);Assert.Contains("名称筛选尚未支持",plan.Gaps[0].Reason);Assert.Empty(plan.ConsumedKeys);Assert.Throws<InvalidOperationException>(()=>SelectionNameFilterCompilation.RenderCases(plan));
    }
    /// <summary>两个来源控件争用同一辅助列时全部拒绝，不依顺序选中其中一个。</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void Ambiguous_alias_has_no_generated_case(bool invalidFirst)
    {
        var catalog=ScalarCatalog();catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="21").Extra.Remove("isSearch");
        catalog.ConfigColumns.Add(new(){Id="205",ConfigTableId="2",ColumnName="full_name",LogicalType="string"});catalog.ConfigPageColumns.Add(new(){Id="1205",ConfigPageId="201",ConfigColumnId="205",IsShow=1});
        foreach(var tuple in new[]{("31","a_id","full_name"),("32","a_full_id","name")}){catalog.ConfigColumns.Add(new(){Id=tuple.Item1,ConfigTableId="1",ColumnName=tuple.Item2,LogicalType="int64",ControlKind="SelectPage",ControlDetail=JsonSerializer.Serialize(new{pageId="201",nameField=tuple.Item3}),LinkConfigTableId="2"});catalog.ConfigPageColumns.Add(new(){Id="f"+tuple.Item1,ConfigPageId="101",ConfigColumnId=tuple.Item1,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}});}
        if(invalidFirst)catalog.ConfigColumns.Single(column=>column.Id=="31").ControlDetail="{\"pageId\":\"201\",\"nameField\":\"full_name\",\"whereSql\":\"name like @input\"}";
        catalog.ConfigColumns.Add(new(){Id="33",ConfigTableId="1",ColumnName="a_full_name",LogicalType="string"});catalog.ConfigPageColumns.Add(new(){Id="f33",ConfigPageId="101",ConfigColumnId="33",IsShow=1,IsEdit=0});var model=GenerationModel.Create(catalog,"Example.AliasGap");var table=model.Tables.Single(table=>table.Source.Id=="1");var plan=SelectionNameFilterCompilation.ForPage(model,table,table.Pages.Single());Assert.Empty(plan.Bindings);Assert.Equal(2,plan.Gaps.Count);Assert.All(plan.Gaps,gap=>Assert.Contains(invalidFirst?"名称筛选":"多个来源",gap.Reason));
    }
    /// <summary>辅助名来自原字段定义，合法页buttonText覆盖不改输入键或稳定名称。</summary>
    [Fact]
    public void Button_only_overlay_preserves_stable_name_binding()
    {
        var catalog=ScalarCatalog();catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="21").Extra["controlDetail"]=JsonSerializer.SerializeToElement("{\"buttonText\":\"选择分组\"}");var model=GenerationModel.Create(catalog,"Example.NameOverlay");var table=model.Tables.Single(table=>table.Source.Id=="1");var plan=SelectionNameFilterCompilation.ForPage(model,table,table.Pages.Single());Assert.Empty(plan.Gaps);Assert.Equal(SelectionDisplayFieldCompilation.Resolve(table,table.Columns.Single(column=>column.Source.Id=="21")).JsonName,Assert.Single(plan.Bindings).FilterKey);
    }
    /// <summary>使用真正元数据模型构造单选可读名称物理列，不手写业务实体。</summary>
    private static MetadataCatalog ScalarCatalog()
    {
        var catalog=GeneratorTests.Catalog();catalog.ConfigColumns.AddRange([new(){Id="21",ConfigTableId="1",ColumnName="group_id",LogicalType="int64",ControlKind="SelectPage",ControlDetail="{\"pageId\":\"201\",\"nameField\":\"name\"}",LinkConfigTableId="2"},new(){Id="22",ConfigTableId="1",ColumnName="group_name",LogicalType="string"}]);catalog.ConfigPageColumns.AddRange([new(){Id="121",ConfigPageId="101",ConfigColumnId="21",IsShow=1,IsEdit=1,Extra=new(){["isSearch"]=JsonSerializer.SerializeToElement(1)}},new(){Id="122",ConfigPageId="101",ConfigColumnId="22",IsShow=1,IsEdit=0}]);catalog.ConfigTables.Add(new(){Id="2",TableName="group_item"});catalog.ConfigColumns.AddRange([new(){Id="201",ConfigTableId="2",ColumnName="id",LogicalType="int64"},new(){Id="202",ConfigTableId="2",ColumnName="name",LogicalType="string"},new(){Id="203",ConfigTableId="2",ColumnName="yz_project_id",LogicalType="int64"}]);catalog.ConfigPages.Add(new(){Id="201",ConfigTableId="2",WhereSql="yz_project_id=@current_yz_project_id",Extra=new(){["type"]=JsonSerializer.SerializeToElement(1)}});catalog.ConfigPageColumns.Add(new(){Id="1202",ConfigPageId="201",ConfigColumnId="202",IsShow=1});return catalog;
    }

    /// <summary>按公开包的原始项目及后台归属构造普通物理单选记录。</summary>
    private static MetadataCatalog PublishedScalarCatalog()
    {
        var catalog = RedundantMultiNameCacheTests.Published(ScalarCatalog());
        foreach (var column in catalog.ConfigColumns.Where(column => column.LogicalType == "id"))
            column.LogicalType = "int64";
        return catalog;
    }
    /// <summary>运行实际生成原列表，HTTP只记录公开请求合同，不冒称后端过滤已经接线。</summary>
    private static async Task RunProbe(string output,string scenario,[CallerFilePath]string file="")
    {
        var start=new ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(file)!,"SelectionNameFilterProbe.mjs"));start.ArgumentList.Add(output);start.ArgumentList.Add(scenario);using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));await process.WaitForExitAsync(timeout.Token);Assert.True(process.ExitCode==0,await stdout+await stderr);
    }
}
