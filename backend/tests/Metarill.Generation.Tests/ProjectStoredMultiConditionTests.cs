using System.Reflection;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Xunit;

namespace Metarill.Generation.Tests;

[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class ProjectStoredMultiConditionTests
{
    /// <summary>发布页的已存名称副本同时限定候选、Excel 路径校验和回显，冗余回填取实际来源行。</summary>
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, false)]
    [InlineData(0, false, true)]
    [InlineData(1, false, true)]
    [InlineData(0, true, true)]
    [InlineData(1, true, true)]
    [InlineData(0, true, false)]
    [InlineData(1, true, false)]
    [InlineData(0, true, false, false)]
    [InlineData(1, true, false, false)]
    [InlineData(0, true, false, true, "route")]
    [InlineData(1, true, false, true, "route")]
    [InlineData(0, true, false, false, "compound")]
    [InlineData(1, true, false, true, "compound")]
    [InlineData(0, true, false, true, "form")]
    [InlineData(1, true, false, true, "form")]
    public async Task Project_array_uses_the_published_stored_name_filter(int mode, bool checkbox, bool account,
        bool storedFilter = true, string parentScope = "")
    {
        const string application = "Example.ProjectStoredMultiCondition";
        const string output = "target_names";
        var catalog = Catalog(mode, checkbox, account, storedFilter, parentScope);
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "301");
        if (storedFilter)
            Assert.Contains("company_name", GlobalPhysicalRelationValue.StoredPageConditionFields(catalog, target, dictionary));
        var conditionField = storedFilter ? "company_name" : "status";
        Assert.True(checkbox
            ? NonRedundantReads.IsProjectStoredCheckboxPage(catalog, target, dictionary)
            : NonRedundantReads.IsProjectFixedMultiSelectTarget(catalog, target, dictionary));
        if (checkbox)
            Assert.Equal(account, NonRedundantReads.IsProjectStoredCheckboxAccountPage(catalog, target, dictionary));
        var model = GenerationModel.Create(catalog, application);
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = table.Pages.Single(item => item.Source.Id == "201");
        var column = table.Columns.Single(item => item.Source.Id == "25");
        if (checkbox)
        {
            var choice = DatabaseCheckboxCompilation.Resolve(model, table, page, column);
            if (parentScope == "form")
                Assert.Equal("26", choice.Definition?.FormParentField?.Source.Id);
            Assert.True(choice.Definition is not null, choice.Reason);
        }
        else
        {
            var choice = MultiSelectCompilation.Resolve(model, table, page, column);
            Assert.True(choice.Definition is not null, choice.Reason);
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-project-stored-multi-condition");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, application);
            var code = await File.ReadAllTextAsync(Path.Combine(generated, "Services/ProjectStoredMultiSourceService.g.cs"));
            Assert.Contains(checkbox ? "ImportCheckbox201_25Async" : "ImportMulti201_25Async", code);
            Assert.Contains("Export201Async", code);
            if (checkbox)
            {
                Assert.Contains(account ? "CheckboxTargetCondition201_25.BindAccount(actor)" :
                    "CheckboxTargetCondition201_25.ApplyConstants", code);
                Assert.Contains("CheckboxOptions201_25Async", code);
                Assert.Contains("ValidateCheckbox201_25Async", code);
            }

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(application + ".Generated.Services.ProjectStoredMultiSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            object mysql;
            if (mode == 0)
            {
                var read = Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan201", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                Assert.Equal(account, read.RequiresAccount);
                var actor = new RuntimeActor(7, "测试账号", false, catalog.YzProjectId, "5");
                if (account)
                    Assert.Throws<UnauthorizedAccessException>(() => read.BindAccount(actor));
                mysql = read.GetType().GetProperty("MySql", hidden)!.GetValue(read.BindAccount(actor with { StoreId = 13 }))!;
            }
            else
            {
                var type = assembly.GetType(application + ".Generated.GeneratedRelationMaintenance", true)!;
                var maintenance = Assert.IsType<RelationMaintenanceCatalog>(type.GetProperty("Catalog")!.GetValue(null));
                var plans = Assert.IsAssignableFrom<System.Collections.IDictionary>(
                    maintenance.GetType().GetProperty("Plans", hidden)!.GetValue(maintenance));
                var owner = plans["2"]!;
                Assert.Null(owner.GetType().GetProperty("Error")!.GetValue(owner));
                mysql = owner.GetType().GetProperty("Read")!.GetValue(owner)!;
                Assert.Contains(output, maintenance.MixedSourceColumns["project_stored_multi_source"]);
                var reverse = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                    mysql.GetType().GetProperty("Reverse", hidden)!.GetValue(mysql));
                Assert.Contains(reverse.Cast<object>(), item =>
                    item.GetType().GetProperty("TargetTable")!.GetValue(item) as string == target.TableName &&
                    Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlySet<string>>>(
                        item.GetType().GetProperty("Outputs")!.GetValue(item)).TryGetValue(output, out var fields) &&
                    fields.Contains(conditionField) && (parentScope.Length == 0 || fields.Contains("parent_id")) &&
                    (parentScope != "compound" || fields.Contains("review_parent_id")));
            }
            var sql = Assert.IsType<string>(mysql.GetType().GetMethod("Expression", hidden)!.Invoke(mysql, [output]));
            Assert.Contains("multi_value.`yz_project_id`=@project_scope_number", sql);
            Assert.Contains(storedFilter ? "multi_value.`company_name` LIKE" : "multi_value.`status`=@", sql);
            Assert.DoesNotContain("可见%", sql);
            if (mode == 0)
                Assert.Equal(account, sql.Contains("multi_value.`store_id`=@", StringComparison.Ordinal));

            if (parentScope.Length > 0)
            {
                Assert.Contains("b.`parent_id`", sql);
                Assert.Contains("multi_value.`parent_id`", sql);
                Assert.Equal(parentScope == "compound", sql.Contains("multi_value.`review_parent_id`", StringComparison.Ordinal));
                if (parentScope == "form")
                {
                    if (mode == 0)
                        Assert.Contains("var targetParentId=relationContext[\"parentId\"]", code);
                    else
                    {
                        // 冗余 Excel 继续使用 ID。整行合并后以实际实体父字段做当前读校验。
                        Assert.Contains("DatabaseCheckboxValue.ProjectIds(DatabaseCheckboxValue.ReadWrite(cell))", code);
                        Assert.Contains("CheckboxScope201_25Async(entity.ParentId?.ToString(CultureInfo.InvariantCulture),actor", code);
                        Assert.Contains("RecordMutationOperation.Import", code);
                    }
                }
            }
            if (mode == 1 && parentScope == "compound")
            {
                var packaged = Path.Combine(directory, "full");
                new ApplicationPackager().Create(catalog, packaged, application, NonRedundantApplicationFixture.Root());
                foreach (var operation in new[] { "restore", "build" })
                    await NonRedundantApplicationFixture.BuildAsync(packaged, operation);
            }
            if (mode == 1)
                Assert.Equal(account, sql.Contains("b.`store_id`", StringComparison.Ordinal));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>一个父参数只能校验同一真实父表，来源表单还须开放实际物理父字段。</summary>
    [Fact]
    public void Project_checkbox_fixed_parent_requires_matching_published_keys()
    {
        var compound = Catalog(1, checkbox: true, account: false, parentScope: "compound");
        compound.ConfigColumns.Single(column => column.Id == "3993").LinkConfigTableId = "4";
        var target = compound.ConfigTables.Single(table => table.Id == "3");
        var dictionary = compound.ConfigPages.Single(page => page.Id == "301");
        var error = Assert.Throws<InvalidOperationException>(() => NonRedundantReads.IsProjectStoredCheckboxPage(compound, target, dictionary));
        Assert.Contains("同一真实父表", error.Message);

        var form = Catalog(0, checkbox: true, account: false, parentScope: "form");
        form.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "26");
        var model = GenerationModel.Create(form, "Example.ProjectStoredCheckboxParent");
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = source.Pages.Single(item => item.Source.Id == "201");
        var control = source.Columns.Single(item => item.Source.Id == "25");
        Assert.Null(DatabaseCheckboxCompilation.Resolve(model, source, page, control).Definition);
    }

    /// <summary>错误终点不能借独立显示字段取得项目内字典的筛选资格。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Project_array_rejects_an_unproven_filter_terminal(bool checkbox)
    {
        var catalog = Catalog(1, checkbox, account: true);
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "301");
        catalog.ConfigColumns.Single(item => item.Id == "3990").Extra["columnFullName"] =
            JsonSerializer.SerializeToElement("company.id");
        Assert.Empty(GlobalPhysicalRelationValue.StoredPageConditionFields(catalog, target, dictionary));
        Assert.False(checkbox
            ? NonRedundantReads.IsProjectStoredCheckboxPage(catalog, target, dictionary)
            : NonRedundantReads.IsProjectFixedMultiSelectTarget(catalog, target, dictionary));
    }

    /// <summary>沿原控件目录增加真实项目内名称副本，所有保存来源页共用账号证据。</summary>
    private static MetadataCatalog Catalog(int mode, bool checkbox, bool account, bool storedFilter = true, string parentScope = "")
    {
        var catalog = checkbox
            ? DerivedCheckboxNamesTests.Catalog("project_stored_multi", false)
            : DerivedMultiNamesTests.Catalog("project_stored_multi", false);
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = mode;
        catalog.ConfigTables.Single(table => table.Id == "3").IsRongyu = 1;
        var targetName = catalog.ConfigColumns.Single(item => item.Id == "32");
        targetName.Extra.Remove("isJoinColumn");
        targetName.Extra.Remove("columnFullName");
        catalog.ConfigColumns.Single(item => item.Id == "25").ControlDetail =
            JsonSerializer.Serialize(new { tableId = "3", pageId = "301", nameField = "name" });

        var dictionary = catalog.ConfigPages.Single(page => page.Id == "301");
        dictionary.WhereSql = "yz_project_id=@current_yz_project_id AND " +
            (storedFilter ? "company_name LIKE '可见%'" : "status=41");
        if (checkbox)
            dictionary.Extra.Remove("type");
        catalog.ConfigColumns.Add(new() { Id = "3990", ConfigTableId = "3", YzProjectId = catalog.YzProjectId,
            ColumnName = "company_name", LogicalType = "string", Extra = new() {
                ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                ["columnFullName"] = JsonSerializer.SerializeToElement("company.name")
            } });
        if (account)
        {
            catalog.ConfigColumns.AddRange([
                new() { Id = "2991", ConfigTableId = "2", YzProjectId = catalog.YzProjectId, ColumnName = "store_id", LogicalType = "int64" },
                new() { Id = "3991", ConfigTableId = "3", YzProjectId = catalog.YzProjectId, ColumnName = "store_id", LogicalType = "int64" }
            ]);
            dictionary.WhereSql += " AND store_id=@current_store_id";
        }
        foreach(var page in catalog.ConfigPages.Where(page => page.ConfigTableId == "2"))
            page.WhereSql = "yz_project_id=@current_yz_project_id" + (account ? " AND store_id=@current_store_id" : "");
        if (parentScope.Length > 0)
        {
            dictionary.WhereSql += " AND parent_id=@parentId";
            if (parentScope == "compound")
            {
                catalog.ConfigColumns.Add(new() { Id = "3993", ConfigTableId = "3", YzProjectId = catalog.YzProjectId,
                    ColumnName = "review_parent_id", LogicalType = "string", LinkConfigTableId = "1" });
                dictionary.WhereSql += " AND review_parent_id=@parentId";
            }
            foreach (var sourcePage in catalog.ConfigPages.Where(page => page.ConfigTableId == "2"))
            {
                if (parentScope == "form")
                    catalog.ConfigPageColumns.Add(new() { Id = sourcePage.Id + "26", ConfigPageId = sourcePage.Id,
                        ConfigColumnId = "26", YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1,
                        Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1) } });
                else
                    sourcePage.WhereSql += " AND parent_id=@parentId";
            }
        }
        return catalog;
    }
}
