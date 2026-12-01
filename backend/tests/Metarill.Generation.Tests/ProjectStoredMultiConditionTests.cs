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
    /// <summary>主键显示仍要由联接字典验证每个选择值，不需要名称副本。</summary>
    [Theory]
    [InlineData(0, false, "")]
    [InlineData(1, true, "")]
    [InlineData(0, true, "route")]
    [InlineData(0, true, "form")]
    [InlineData(1, true, "form")]
    public Task Project_checkbox_id_display_keeps_published_join_scope(int mode, bool account, string parentScope) =>
        VerifyCheckboxIdDisplay(mode, account, parentScope, globalDictionary: false);

    /// <summary>全局字典按主键显示时，候选和保存须沿路由或详情父外键限制。</summary>
    [Theory]
    [InlineData(0, false, "route")]
    [InlineData(1, true, "route")]
    [InlineData(0, true, "form")]
    [InlineData(1, false, "form")]
    public Task Global_checkbox_id_display_uses_physical_parent_and_join(int mode, bool account, string parentScope) =>
        VerifyCheckboxIdDisplay(mode, account, parentScope, globalDictionary: true);

    /// <summary>同一原复选项目承载项目内及全局字典的实际生成合同。</summary>
    private static async Task VerifyCheckboxIdDisplay(int mode, bool account, string parentScope, bool globalDictionary)
    {
        const string application = "Example.ProjectCheckboxId";
        var catalog = Catalog(mode, checkbox: true, account, storedFilter: true, parentScope, controlForm: true,
            targetStorage: 0);
        if (globalDictionary)
        {
            // 终点单选使用实际发布的全局公司字典，父表仍须按原业务项目查证。
            foreach (var globalTable in catalog.ConfigTables.Where(table => table.Id is "3" or "4"))
                globalTable.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Single(page => page.Id == "401").WhereSql = "";
            catalog.ConfigColumns.Single(column => column.Id == "37").ControlDetail =
                JsonSerializer.Serialize(new { tableId = "4", pageId = "401", nameField = "name" });
        }
        var source = catalog.ConfigColumns.Single(column => column.Id == "25");
        source.ControlDetail = JsonSerializer.Serialize(new { tableId = "3", pageId = "301", nameField = "id",
            whereSql = "segment=@formParameters.segment AND company_name LIKE '可见%'" });
        catalog.ConfigColumns.RemoveAll(column => column.Id == "27");
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigColumnId == "27");

        var model = GenerationModel.Create(catalog, application);
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = table.Pages.Single(item => item.Source.Id == "201");
        var column = table.Columns.Single(item => item.Source.Id == "25");
        var choice = DatabaseCheckboxCompilation.Resolve(model, table, page, column);
        Assert.True(choice.Definition is not null, choice.Reason);
        Assert.True(choice.Definition!.Name.IsId);
        Assert.Null(choice.Definition.Names);
        if (parentScope.Length > 0)
        {
            Assert.Equal("26", choice.Definition.SourceParent?.Source.Id);
            Assert.Equal(parentScope == "form", choice.Definition.FormParentField is not null);
        }
        Assert.Empty(GenerationCapabilityAudit.Collect(model));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-project-checkbox-id");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, application);
            var code = await File.ReadAllTextAsync(Path.Combine(generated, "Services/ProjectStoredMultiSourceService.g.cs"));
            Assert.Contains("DerivedCheckboxPlan201_25.BindAccount(actor)", code);
            Assert.Contains("CheckboxOptions201_25Async", code);
            Assert.Contains("ValidateCheckbox201_25Async", code);
            Assert.Contains("if(matchName)filters.Add(new(\"id\",FixedReadComparison.Equal,name))", code);
            Assert.Contains("[\"formParameters.segment\"]=entity.Segment", code);
            Assert.Contains("row.Name.ToString(CultureInfo.InvariantCulture)", code);
            Assert.Contains("ImportCheckbox201_25Async", code);
            Assert.Contains("Export201Async", code);
            if (mode == 0)
            {
                Assert.Contains("name=DatabaseCheckboxValue.ReadId(item)", code);
                Assert.Contains("ExportCheckbox201_25Async", code);
                Assert.Contains("names[id].ToString(CultureInfo.InvariantCulture)", code);
            }
            else
                Assert.Contains("DatabaseCheckboxValue.ProjectIds(DatabaseCheckboxValue.ReadWrite(cell))", code);
            Assert.DoesNotContain("entity.TargetNames=", code);

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(application + ".Generated.Services.ProjectStoredMultiSourceService", true)!;
            var plan = Assert.IsType<NonRedundantReadPlan>(service.GetField("DerivedCheckboxPlan201_25",
                BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
            Assert.Equal(account, plan.RequiresAccount);
            Assert.Equal("int64", plan.OutputTypes["id"]);
            var actor = new RuntimeActor(7, "测试账号", false, catalog.YzProjectId, "5");
            if (account)
                Assert.Throws<UnauthorizedAccessException>(() => plan.BindAccount(actor));
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var mysql = plan.GetType().GetProperty("MySql", hidden)!.GetValue(plan.BindAccount(actor with { StoreId = 13 }))!;
            var scope = Assert.IsType<string>(mysql.GetType().GetProperty("Scope", hidden)!.GetValue(mysql));
            Assert.Contains("LIKE @", scope);
            Assert.DoesNotContain("`company_name`", scope);
            Assert.Equal(account, scope.Contains(".`store_id`", StringComparison.Ordinal));
            if (parentScope.Length > 0)
                Assert.Equal("parent_id", mysql.GetType().GetProperty("RequiredMultiParent", hidden)!.GetValue(mysql));
            if (mode == 0 && parentScope == "form")
            {
                var packaged = Path.Combine(directory, "full");
                new ApplicationPackager().Create(catalog, packaged, application, NonRedundantApplicationFixture.Root());
                foreach (var operation in new[] { "restore", "build" })
                    await NonRedundantApplicationFixture.BuildAsync(packaged, operation);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>实际联接字段同时限定原候选、Excel、回显和名称回填。</summary>
    [Theory]
    [InlineData(0, false, "")]
    [InlineData(1, false, "")]
    [InlineData(0, true, "route")]
    [InlineData(1, true, "route")]
    [InlineData(0, true, "form")]
    [InlineData(1, true, "form")]
    public Task Project_nonredundant_checkbox_uses_published_join_scope(int mode, bool account, string parentScope) =>
        Project_array_uses_the_published_stored_name_filter(mode, checkbox: true, account,
            storedFilter: true, parentScope, controlForm: true, targetStorage: 0);

    /// <summary>联接条件限定固定候选范围，标量显示仍按原类型读取、导出和回填。</summary>
    [Theory]
    [InlineData(0, "int64", true, "route")]
    [InlineData(0, "bool", false, "")]
    [InlineData(1, "int32", false, "")]
    [InlineData(1, "int64", true, "form")]
    [InlineData(1, "decimal", false, "route")]
    [InlineData(1, "double", true, "")]
    [InlineData(1, "bool", false, "")]
    [InlineData(1, "date", true, "")]
    [InlineData(1, "datetime", false, "")]
    [InlineData(1, "time", true, "route")]
    public Task Project_checkbox_typed_label_keeps_published_join_scope(int mode, string labelType, bool joinedLabel,
        string parentScope) => Project_array_uses_the_published_stored_name_filter(mode, checkbox: true,
            account: parentScope.Length > 0, storedFilter: true, parentScope, controlForm: true,
            targetStorage: 0, labelType, joinedLabel);

    /// <summary>两页可显示同一项目内字典的联接标量和文本简称，并保持共同的候选条件。</summary>
    [Theory]
    [InlineData(0, "int64", "")]
    [InlineData(1, "date", "")]
    [InlineData(1, "time", "form")]
    public Task Project_checkbox_mixed_labels_keep_published_join_scope(int mode, string labelType, string parentScope) =>
        Project_array_uses_the_published_stored_name_filter(mode, checkbox: true, account: true,
            parentScope: parentScope, controlForm: true, targetStorage: 0, labelType: labelType,
            joinedLabel: true, mixedNames: true);

    /// <summary>已发布物理字典在不同页面可用标量和文本简称显示，实际账号和表单范围相同。</summary>
    [Theory]
    [InlineData(0, "int64", "")]
    [InlineData(1, "date", "")]
    [InlineData(1, "time", "form")]
    public Task Project_checkbox_mixed_physical_labels_use_the_same_account_dictionary(int mode, string labelType, string parentScope) =>
        Project_array_uses_the_published_stored_name_filter(mode, checkbox: true, account: true,
            storedFilter: false, parentScope: parentScope, controlForm: true, targetStorage: 1,
            labelType: labelType, mixedNames: true);

    /// <summary>运行维护目录重新校验各页条件，禁止同一标量副本持有两个候选范围。</summary>
    [Fact]
    public void Project_checkbox_typed_cache_rejects_another_page_range()
    {
        var catalog = Catalog(1, checkbox: true, account: false, controlForm: true, targetStorage: 0);
        catalog.ConfigColumns.Single(column => column.Id == "32").LogicalType = "int32";
        var cache = new RelationCacheDefinition("2", "25", "3", "32", "27", true) { CheckboxTargetPageId = "301" };
        DerivedCrossTableCaches.Validate(catalog, [cache], []);

        var field = catalog.ConfigPageColumns.Single(item => item.ConfigPageId == "201" && item.ConfigColumnId == "25");
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(new { whereSql = "segment=5" });
        var error = Assert.Throws<InvalidOperationException>(() => DerivedCrossTableCaches.Validate(catalog, [cache], []));
        Assert.Contains("各来源页须使用同一附加条件", error.Message);
    }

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
    [InlineData(0, true, false, true, "", true)]
    [InlineData(1, true, false, true, "", true)]
    [InlineData(0, true, false, true, "form", true)]
    [InlineData(1, true, false, true, "form", true)]
    [InlineData(0, true, true, true, "", true)]
    [InlineData(1, true, true, true, "", true)]
    [InlineData(0, true, true, true, "form", true)]
    [InlineData(1, true, true, true, "form", true)]
    [InlineData(0, true, false, false, "", true, 0)]
    [InlineData(1, true, false, false, "", true, 0)]
    [InlineData(0, true, true, false, "", true, 0)]
    [InlineData(1, true, true, false, "", true, 0)]
    [InlineData(0, true, true, false, "route", true, 0)]
    [InlineData(1, true, true, false, "route", true, 0)]
    [InlineData(0, true, true, false, "form", true, 0)]
    [InlineData(1, true, true, false, "form", true, 0)]
    public async Task Project_array_uses_the_published_stored_name_filter(int mode, bool checkbox, bool account,
        bool storedFilter = true, string parentScope = "", bool controlForm = false, int targetStorage = 1,
        string labelType = "string", bool joinedLabel = false, bool mixedNames = false)
    {
        const string application = "Example.ProjectStoredMultiCondition";
        const string output = "target_names";
        var catalog = Catalog(mode, checkbox, account, storedFilter, parentScope, controlForm, targetStorage);
        var label = catalog.ConfigColumns.Single(column => column.Id == "32");
        label.LogicalType = labelType;
        if (joinedLabel)
        {
            label.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
            label.Extra["columnFullName"] = JsonSerializer.SerializeToElement("company.label_value");
            catalog.ConfigColumns.Add(new() { Id = "4002", ConfigTableId = "4", YzProjectId = catalog.YzProjectId,
                ColumnName = "label_value", LogicalType = labelType });
        }
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "301");
        if (mixedNames)
        {
            const string extraPage = "204";
            catalog.ConfigColumns.Add(new()
            {
                Id = "3995", ConfigTableId = "3", YzProjectId = catalog.YzProjectId,
                ColumnName = "short_name", LogicalType = "string"
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "3013995", ConfigPageId = "301", ConfigColumnId = "3995",
                YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1
            });
            var pageCopy = JsonSerializer.Deserialize<PageMetadata>(
                JsonSerializer.Serialize(catalog.ConfigPages.Single(item => item.Id == "201")))!;
            pageCopy.Id = extraPage;
            pageCopy.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
            pageCopy.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
            catalog.ConfigPages.Add(pageCopy);
            foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigPageId == "201").ToArray())
            {
                var copy = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(field))!;
                copy.Id = extraPage + copy.ConfigColumnId;
                copy.ConfigPageId = extraPage;
                if (copy.ConfigColumnId == "25")
                    copy.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"nameField":"short_name"}""");
                catalog.ConfigPageColumns.Add(copy);
            }
            if (mode == 1)
            {
                catalog.ConfigColumns.Add(new()
                {
                    Id = "2995", ConfigTableId = "2", YzProjectId = catalog.YzProjectId,
                    ColumnName = "target_short_names", LogicalType = "string", ColumnLength = "max",
                    Extra = new()
                    {
                        ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                        ["columnFullName"] = JsonSerializer.SerializeToElement("target.short_name")
                    }
                });
                catalog.ConfigPageColumns.Add(new()
                {
                    Id = "2042995", ConfigPageId = extraPage, ConfigColumnId = "2995",
                    YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1
                });
            }
        }
        var joinedFilter = targetStorage == 0 && storedFilter;
        if (joinedFilter)
            Assert.Contains("company_name", ProjectScopedSingleRelationTarget.JoinedPageFields(catalog, target, dictionary));
        else if (storedFilter)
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
            if (controlForm && mode == 1 && !account && targetStorage == 1)
                Assert.True(choice.Definition?.ProjectFormScope, choice.Reason);
            if (parentScope == "form")
                Assert.Equal("26", choice.Definition?.FormParentField?.Source.Id);
            Assert.True(choice.Definition is not null, choice.Reason);
            if (mixedNames)
            {
                var alternate = DatabaseCheckboxCompilation.Resolve(model, table, table.Pages.Single(item => item.Source.Id == "204"), column);
                Assert.True(alternate.Definition is not null, alternate.Reason);
                Assert.Equal("short_name", alternate.Definition.Name.Source.ColumnName);
            }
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
            if (mixedNames)
            {
                Assert.Contains("CheckboxOptions204_25Async", code);
                Assert.Contains("ValidateCheckbox204_25Async", code);
                Assert.Contains("ImportCheckbox204_25Async", code);
                Assert.Contains("Export204Async", code);
            }
            if (checkbox)
            {
                Assert.Contains(joinedFilter ? "DerivedCheckboxPlan201_25.BindAccount(actor)" :
                    account ? "CheckboxTargetCondition201_25.BindAccount(actor)" :
                    "CheckboxTargetCondition201_25.ApplyConstants", code);
                Assert.Contains("CheckboxOptions201_25Async", code);
                Assert.Contains("ValidateCheckbox201_25Async", code);
                if (controlForm)
                {
                    Assert.Contains("[\"formParameters.segment\"]=entity.Segment", code);
                    if (mode == 0)
                        Assert.Contains("relationContext[\"segment\"]", code);
                }
            }

            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(application + ".Generated.Services.ProjectStoredMultiSourceService", true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            if (labelType != "string" && targetStorage == 0)
            {
                var labelPlan = Assert.IsType<NonRedundantReadPlan>(service.GetField("DerivedCheckboxPlan201_25",
                    BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                Assert.Equal(labelType, labelPlan.OutputTypes["name"]);
                Assert.Contains(labelType is "int32" or "int64" ? "row.Name?.ToString(CultureInfo.InvariantCulture)" :
                    $"MultiValueLabel.Text(\"{labelType}\",row.Name)", code);
            }
            object mysql;
            if (mode == 0)
            {
                var read = Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan201", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                Assert.Equal(account, read.RequiresAccount);
                var actor = new RuntimeActor(7, "测试账号", false, catalog.YzProjectId, "5");
                if (account)
                    Assert.Throws<UnauthorizedAccessException>(() => read.BindAccount(actor));
                mysql = read.GetType().GetProperty("MySql", hidden)!.GetValue(read.BindAccount(actor with { StoreId = 13 }))!;
                if (mixedNames)
                {
                    var alternate = Assert.IsType<NonRedundantReadPlan>(service.GetField("ReadPlan204",
                        BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
                    Assert.Throws<UnauthorizedAccessException>(() => alternate.BindAccount(actor));
                    var scoped = alternate.GetType().GetProperty("MySql", hidden)!.GetValue(alternate.BindAccount(actor with { StoreId = 13 }))!;
                    var alternateSql = Assert.IsType<string>(scoped.GetType().GetMethod("Expression", hidden)!.Invoke(scoped, [output]));
                    Assert.Contains("multi_value.`short_name`", alternateSql);
                    Assert.Contains("multi_value.`store_id`", alternateSql);
                    Assert.Contains(joinedFilter ? "`project_stored_multi_company`" : "multi_value.`status`", alternateSql);
                }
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
                if (mixedNames)
                {
                    Assert.Contains("target_short_names", maintenance.MixedSourceColumns["project_stored_multi_source"]);
                    var alternateSql = Assert.IsType<string>(mysql.GetType().GetMethod("Expression", hidden)!
                        .Invoke(mysql, ["target_short_names"]));
                    Assert.Contains("multi_value.`short_name`", alternateSql);
                    Assert.Contains("b.`store_id`", alternateSql);
                    Assert.Contains(joinedFilter ? "`project_stored_multi_company`" : "multi_value.`status`", alternateSql);
                }
                var reverse = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                    mysql.GetType().GetProperty("Reverse", hidden)!.GetValue(mysql));
                Assert.Contains(reverse.Cast<object>(), item =>
                    item.GetType().GetProperty("TargetTable")!.GetValue(item) as string == target.TableName &&
                    Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlySet<string>>>(
                        item.GetType().GetProperty("Outputs")!.GetValue(item)).TryGetValue(output, out var fields) &&
                    fields.Contains(joinedFilter ? "company_id" : conditionField) &&
                    (parentScope.Length == 0 || fields.Contains("parent_id")) &&
                    (parentScope != "compound" || fields.Contains("review_parent_id")) &&
                    (!controlForm || fields.Contains("segment")));
                if (joinedFilter)
                {
                    Assert.Contains("project_stored_multi_company", maintenance.MixedTargets);
                    Assert.Contains(reverse.Cast<object>(), item =>
                        item.GetType().GetProperty("TargetTable")!.GetValue(item) as string == "project_stored_multi_company" &&
                        Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlySet<string>>>(
                            item.GetType().GetProperty("Outputs")!.GetValue(item)).TryGetValue(output, out var fields) &&
                        fields.Contains("name"));
                    if (joinedLabel)
                        Assert.Contains(reverse.Cast<object>(), item =>
                            item.GetType().GetProperty("TargetTable")!.GetValue(item) as string == "project_stored_multi_company" &&
                            Assert.IsAssignableFrom<IReadOnlyDictionary<string, IReadOnlySet<string>>>(
                                item.GetType().GetProperty("Outputs")!.GetValue(item)).TryGetValue(output, out var fields) &&
                            fields.Contains("label_value"));
                }
                if (controlForm)
                    Assert.Contains("segment", Assert.IsAssignableFrom<IReadOnlyList<string>>(
                        mysql.GetType().GetProperty("SourceDependencies", hidden)!.GetValue(mysql)));
            }
            var sql = Assert.IsType<string>(mysql.GetType().GetMethod("Expression", hidden)!.Invoke(mysql, [output]));
            Assert.Contains("multi_value.`yz_project_id`=@project_scope_number", sql);
            if (joinedFilter)
            {
                Assert.Contains("`project_stored_multi_company`", sql);
                Assert.Contains("LIKE @", sql);
                Assert.DoesNotContain("multi_value.`company_name`", sql);
            }
            else
                Assert.Contains(storedFilter ? "multi_value.`company_name` LIKE" : "multi_value.`status`=@", sql);
            Assert.DoesNotContain("可见%", sql);
            if (controlForm)
            {
                Assert.Contains("multi_value.`segment`", sql);
                Assert.Contains("b.`segment`", sql);
            }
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
                        Assert.Contains((joinedFilter ? "DerivedCheckboxRows" : "CheckboxScope") +
                            "201_25Async(entity.ParentId?.ToString(CultureInfo.InvariantCulture),actor", code);
                        Assert.Contains("RecordMutationOperation.Import", code);
                    }
                }
            }
            if (mode == 1 && controlForm && parentScope == "form")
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

    /// <summary>已发布的名称副本只用于定值筛选，表单附加条件及筛选输入须有各自的物理证明。</summary>
    [Fact]
    public void Project_checkbox_form_scope_keeps_physical_form_proof()
    {
        var catalog = Catalog(1, checkbox: true, account: false, controlForm: true);
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        var dictionary = catalog.ConfigPages.Single(page => page.Id == "301");
        var relation = catalog.ConfigColumns.Single(column => column.Id == "25");
        var configured = DatabaseCheckboxDefinition.Parse(relation.ControlDetail);
        Assert.Equal("segment=@formParameters.segment", configured.AdditionalPhysicalFormConditions(catalog, target, dictionary));

        // 即使字段在字典固定条件中出现，也不能把它作为每次请求的表单条件。
        var badControl = configured with { WhereSql = "company_name=@formParameters.companyName" };
        Assert.Throws<ArgumentException>(() => badControl.AdditionalPhysicalFormConditions(catalog, target, dictionary));

        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "28")
            .Extra.Remove("isSearch");
        var model = GenerationModel.Create(catalog, "Example.ProjectStoredCheckboxForm");
        var source = model.Tables.Single(table => table.Source.Id == "2");
        var page = source.Pages.Single(item => item.Source.Id == "201");
        var control = source.Columns.Single(item => item.Source.Id == "25");
        var rejected = DatabaseCheckboxCompilation.Resolve(model, source, page, control);
        Assert.Null(rejected.Definition);
        Assert.Contains("表单依赖字段的标量筛选", rejected.Reason);
    }

    /// <summary>账号限定的字典仍需要从来源列表取得实际表单筛选值，详情可以独立开放。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Project_account_checkbox_requires_list_form_input_only_when_searchable(int mode)
    {
        var catalog = Catalog(mode, checkbox: true, account: true, controlForm: true);
        catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "28")
            .Extra.Remove("isSearch");
        var controlField = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "25");
        var rejected = Resolve();
        Assert.Null(rejected.Definition);
        Assert.Contains("表单依赖字段的标量筛选", rejected.Reason);

        controlField.Extra.Remove("isSearch");
        Assert.NotNull(Resolve().Definition);

        DatabaseCheckboxResult Resolve()
        {
            var model = GenerationModel.Create(catalog, "Example.ProjectAccountCheckboxForm");
            var source = model.Tables.Single(table => table.Source.Id == "2");
            return DatabaseCheckboxCompilation.Resolve(model, source, source.Pages.Single(page => page.Source.Id == "201"),
                source.Columns.Single(column => column.Source.Id == "25"));
        }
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
    private static MetadataCatalog Catalog(int mode, bool checkbox, bool account, bool storedFilter = true,
        string parentScope = "", bool controlForm = false, int targetStorage = 1)
    {
        var catalog = checkbox
            ? DerivedCheckboxNamesTests.Catalog("project_stored_multi", false)
            : DerivedMultiNamesTests.Catalog("project_stored_multi", false);
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = mode;
        catalog.ConfigTables.Single(table => table.Id == "3").IsRongyu = targetStorage;
        var targetName = catalog.ConfigColumns.Single(item => item.Id == "32");
        targetName.Extra.Remove("isJoinColumn");
        targetName.Extra.Remove("columnFullName");
        var relation = catalog.ConfigColumns.Single(item => item.Id == "25");
        relation.ControlDetail =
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
        if (controlForm)
        {
            relation.ControlDetail = JsonSerializer.Serialize(new { tableId = "3", pageId = "301", nameField = "name",
                whereSql = "segment=@formParameters.segment AND " + (storedFilter ? "company_name LIKE '可见%'" : "status=41") });
            foreach (var field in catalog.ConfigPageColumns.Where(field => field.ConfigColumnId == "28"))
                field.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        }
        return catalog;
    }
}
