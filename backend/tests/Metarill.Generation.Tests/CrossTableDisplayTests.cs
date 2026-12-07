using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>跨表原展示使用已存名称，严格DTO与用途依赖不扩大到无关隐藏字段。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class CrossTableDisplayTests
{
    /// <summary>原选择页从已开放级联读取自动名称，生成的业务代码可独立编译。</summary>
    [Theory]
    [InlineData("SelectPage", 0, 0)]
    [InlineData("SelectPage", 0, 1)]
    [InlineData("MultiSelectPage", 0, 0)]
    [InlineData("MultiSelectPage", 0, 1)]
    [InlineData("SelectPage", 1, 0)]
    [InlineData("SelectPage", 1, 1)]
    [InlineData("MultiSelectPage", 1, 0)]
    [InlineData("MultiSelectPage", 1, 1)]
    [InlineData("MultiCheckBoxDatabase", 0, 0)]
    [InlineData("MultiCheckBoxDatabase", 0, 1)]
    [InlineData("MultiCheckBoxDatabase", 1, 0)]
    [InlineData("MultiCheckBoxDatabase", 1, 1)]
    public Task Original_selection_reads_published_implicit_cross_name(string kind, int sourceStorage, int targetStorage) =>
        CheckOriginalSelection(kind, sourceStorage, targetStorage, overrideName: false);

    /// <summary>下拉使用实际字典页发布的隐式级联名称，并保留冗余来源的维护登记。</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    public Task List_reads_published_implicit_cross_name(int sourceStorage, int targetStorage) =>
        CheckOriginalSelection("List", sourceStorage, targetStorage, overrideName: false);

    /// <summary>候选与原查询键使用实际业务页的名称，冗余副本仍保存表级原名称。</summary>
    [Theory]
    [InlineData(0, 0, "name", "country_name")]
    [InlineData(0, 1, "name", "country_name")]
    [InlineData(1, 0, "name", "country_name")]
    [InlineData(1, 1, "name", "country_name")]
    [InlineData(0, 0, "country_name", "area_name")]
    [InlineData(0, 1, "country_name", "area_name")]
    [InlineData(1, 0, "country_name", "area_name")]
    [InlineData(1, 1, "country_name", "area_name")]
    [InlineData(0, 0, "country_name", "name")]
    [InlineData(0, 1, "country_name", "name")]
    [InlineData(1, 0, "country_name", "name")]
    [InlineData(1, 1, "country_name", "name")]
    [InlineData(0, 0, "country_name", "area_name", false)]
    public Task List_page_override_reads_published_implicit_cross_name(int sourceStorage, int targetStorage,
        string baselineName, string pageName, bool baselinePublished = true) =>
        CheckListPageOverride(sourceStorage, targetStorage, baselineName, pageName, baselinePublished, false);

    /// <summary>全局字典开放的级联名称须沿实际发布页实时读取或维护原副本。</summary>
    [Theory]
    [InlineData(0, 0, "name", "country_name")]
    [InlineData(1, 0, "name", "country_name")]
    [InlineData(0, 0, "country_name", "area_name")]
    [InlineData(1, 0, "country_name", "area_name")]
    [InlineData(0, 0, "name", "country_name", false)]
    [InlineData(1, 0, "name", "country_name", false)]
    [InlineData(0, 0, "country_name", "area_name", false)]
    [InlineData(1, 0, "country_name", "area_name", false)]
    public Task Global_list_uses_published_implicit_cross_names(int sourceStorage, int targetStorage,
        string baselineName, string pageName, bool dictionaryProject = true) =>
        CheckListPageOverride(sourceStorage, targetStorage, baselineName, pageName, true, true, dictionaryProject);

    /// <summary>原单选使用实际 type=1 页的自动级联名称，仍维护表级副本。</summary>
    [Theory]
    [InlineData(0, "country_name", "country_name", true)]
    [InlineData(1, "country_name", "country_name", true)]
    [InlineData(0, "name", "country_name", true)]
    [InlineData(1, "name", "country_name", true)]
    [InlineData(0, "country_name", "area_name", false)]
    [InlineData(1, "country_name", "area_name", false)]
    [InlineData(0, "name", "country_name", false)]
    [InlineData(1, "name", "country_name", false)]
    public Task Global_selection_uses_published_implicit_cross_names(int sourceStorage, string baselineName,
        string pageName, bool dictionaryProject) =>
        CheckListPageOverride(sourceStorage, 0, baselineName, pageName, true, true, dictionaryProject,
            singleSelection: true);

    /// <summary>单选显示名使用级联投影时，字典仍按实际目标页的精确匹配字段授权。</summary>
    [Theory]
    [InlineData(0, "country_name", "country_name", true)]
    [InlineData(1, "country_name", "country_name", true)]
    [InlineData(0, "name", "country_name", true)]
    [InlineData(1, "name", "country_name", true)]
    [InlineData(0, "country_name", "area_name", false)]
    [InlineData(1, "country_name", "area_name", false)]
    [InlineData(0, "name", "country_name", false)]
    [InlineData(1, "name", "country_name", false)]
    [InlineData(0, "country_name", "country_name", true, "area_id")]
    [InlineData(1, "country_name", "country_name", true, "area_id")]
    [InlineData(0, "name", "country_name", false, "area_id")]
    [InlineData(1, "name", "country_name", false, "area_id")]
    public Task Global_exact_single_publishes_cross_name_and_role_scope(int sourceStorage, string baselineName,
        string pageName, bool dictionaryProject, string exactMatch = "level_access") =>
        CheckListPageOverride(sourceStorage, 0, baselineName, pageName, true, true, dictionaryProject,
            singleSelection: true, exactMatch: exactMatch);

    /// <summary>没有任何业务页覆盖时，原单选也使用字典表级的自动层名。</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public Task Global_selection_uses_default_cross_name_without_page_override(int sourceStorage,
        bool dictionaryProject) =>
        CheckOriginalSelection("SelectPage", sourceStorage, 0, overrideName: false, globalDictionary: true,
            dictionaryProject);

    /// <summary>业务覆盖页和原字典分别证明自己的可见层名。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Global_single_rejects_a_cross_name_hidden_in_its_own_dictionary(bool hideOriginal, bool singleSelection = false)
    {
        var catalog = ListOverlayCatalog(0, 0, "country_name", "area_name", baselinePublished: !hideOriginal,
            singleSelection: singleSelection);
        PublishGlobalCrossDictionary(catalog, dictionaryProject: true);
        if (!hideOriginal) catalog.ConfigPageColumns.RemoveAll(field => field.Id == "202name");
        var source = catalog.ConfigTables.Single(table => table.Id == "9");
        var target = catalog.ConfigTables.Single(table => table.Id == "2");
        var foreign = catalog.ConfigColumns.Single(column => column.Id == "93");
        var page = catalog.ConfigPages.Single(item => item.Id == "901");
        var error = Record.Exception(() => GlobalSingleRelationTarget.RequireRealtimeForPage(catalog, source, foreign, target, page));
        Assert.NotNull(error);
        Assert.Contains("全局单值", error.Message);
    }

    /// <summary>发布全局字典和各级节点，字典可另有真实行项目范围。</summary>
    private static void PublishGlobalCrossDictionary(MetadataCatalog catalog, bool dictionaryProject)
    {
        RedundantMultiNameCacheTests.Published(catalog);
        foreach (var table in catalog.ConfigTables.Where(table => table.Id != "9"))
            table.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        foreach (var levelPage in catalog.ConfigPages.Where(page => page.ConfigTableId is "3" or "4" or "5"))
            levelPage.WhereSql = "status=1";
        if (dictionaryProject) return;
        catalog.ConfigColumns.RemoveAll(column => column.ConfigTableId == "2" && column.ColumnName == "yz_project_id");
        foreach (var page in catalog.ConfigPages.Where(page => page.ConfigTableId == "2"))
            page.WhereSql = page.WhereSql == "yz_project_id=@current_yz_project_id" ? "" :
                page.WhereSql.Replace("yz_project_id=@current_yz_project_id AND ", "", StringComparison.Ordinal);
    }

    /// <summary>使用实际生成的服务核对读取、原 Excel 以及冗余名称传播的发布范围。</summary>
    private static async Task CheckListPageOverride(int sourceStorage, int targetStorage, string baselineName,
        string pageName, bool baselinePublished, bool globalDictionary, bool dictionaryProject = true,
        bool singleSelection = false, string? exactMatch = null)
    {
        var catalog = ListOverlayCatalog(sourceStorage, targetStorage, baselineName, pageName, baselinePublished,
            singleSelection);
        if (globalDictionary) PublishGlobalCrossDictionary(catalog, dictionaryProject);
        if (exactMatch is not null)
        {
            if (exactMatch == "level_access")
                catalog.ConfigColumns.Add(new() { Id = "26", ConfigTableId = "2", YzProjectId = catalog.YzProjectId,
                    ColumnName = exactMatch, LogicalType = "int64" });
            catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement("realName");
            foreach (var dictionary in catalog.ConfigPages.Where(page => page.ConfigTableId == "2"))
                dictionary.Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement(exactMatch);
            if (sourceStorage == 1)
            {
                var business = catalog.ConfigPages.Single(page => page.Id == "901");
                business.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
                business.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
            }
        }
        var dictionaryId = sourceStorage == 0 ? "202" : "201";
        var displayField = "target_" + baselineName;

        const string ns = "Example.CrossOverlay";
        var model = GenerationModel.Create(catalog, ns);
        var owner = model.Tables.Single(item => item.Source.Id == "9");
        var page = Assert.Single(owner.Pages);
        var relation = Assert.Single(RelationCompilation.ForPage(model, page), item => item.SourceColumn.Source.Id == "93");
        Assert.Equal(dictionaryId, relation.TargetPage.Source.Id);
        Assert.Equal(pageName, relation.NameColumn.Source.ColumnName);
        if (sourceStorage == 1)
        {
            var binding = Assert.Single(RelationPropagationCompilation.DerivedBindings(model), item => item.Source.Source.Id == "9");
            Assert.Equal(baselineName, binding.Value.Source.ColumnName);
            Assert.Equal(displayField, binding.Cache.Source.ColumnName);
            Assert.Equal("201", binding.ScopedSinglePageId);
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-cross-overlay-compile");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generator = new CSharpGenerator();
            var output = Path.Combine(directory, "generated");
            if (!baselinePublished)
            {
                // 即使覆盖页同时开放两个级联名称，也不能替原字典证明默认名称。
                var error = Assert.Throws<InvalidOperationException>(() => generator.Generate(catalog, output, ns));
                Assert.Contains("项目内关系名称与实际发布页的可读列不一致", error.ToString());
                return;
            }
            generator.Generate(catalog, output, ns);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var dictionaryService = assembly.GetType(ns + ".Generated.Services." + relation.Target.Name + "Service", throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(dictionaryService.TypeHandle);
            var service = assembly.GetType(ns + ".Generated.Services." + owner.Name + "Service", throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            if (singleSelection)
            {
                var vo = assembly.GetType(ns + ".Generated.VOs." + relation.TargetPage.Name + "Vo", throwOnError: true)!;
                Assert.NotNull(vo.GetProperty(GenerationModel.Pascal(pageName)));
                if (exactMatch is not null)
                {
                    var generatedService = await File.ReadAllTextAsync(Path.Combine(output, "Services", owner.Name + "Service.g.cs"));
                    Assert.Contains($"ResolveExactDataManage(\"{dictionaryId}\", \"list\", \"real_name\")", generatedService);
                    Assert.Contains("currentRead:true", generatedService);
                    Assert.Contains(exactMatch == "area_id" ? "ExactDataManageSql.ApplyDerived" : "ExactDataManageSql.Apply(", generatedService);
                    if (exactMatch == "level_access") Assert.Null(vo.GetProperty("LevelAccess"));
                }
            }
            else
            {
                Assert.NotNull(service.GetMethod("OptionsPage901_93Async"));
                Assert.NotNull(service.GetMethod("OptionsSelected901_93Async"));
            }
            Assert.NotNull(service.GetMethod("ImportRelation901_93Async", BindingFlags.Instance | BindingFlags.NonPublic));
            Assert.NotNull(service.GetMethod("Export901Async"));
            if (sourceStorage == 0)
            {
                var planField = service.GetField("ReadPlan901", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.NotNull(planField);
                var plan = Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(planField.GetValue(null));
                Assert.Equal("string", plan.OutputTypes[displayField]);
                var scope = Assert.Single(NonRedundantReadCompilation.ForPage(model, owner, page).SingleTargets,
                    item => item.ColumnId == "93");
                Assert.Equal(dictionaryId, scope.PageId);
                // 未覆盖名称时，冻结目标页后仍直接使用表级显示字段。
                Assert.Equal(singleSelection && baselineName == pageName ? null : relation.NameColumn.Source.Id,
                    scope.DisplayNameColumnId);
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                var mysql = plan.GetType().GetProperty("MySql", hidden)!.GetValue(plan)!;
                if (targetStorage == 0 && pageName != "name")
                {
                    var from = Assert.IsType<string>(mysql.GetType().GetProperty("From", hidden)!.GetValue(mysql));
                    Assert.Contains("cross_overlay_" + pageName[..^5], from);
                }
                else
                {
                    var expressions = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(
                        mysql.GetType().GetProperty("Expressions", hidden)!.GetValue(mysql));
                    Assert.Contains($".`{pageName}`", expressions[displayField]);
                }
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>隐藏的原下拉只供名称筛选，列表、计数和导出须使用同一实际字典页。</summary>
    [Theory]
    [InlineData(0, "area_name")]
    [InlineData(1, "area_name")]
    [InlineData(0, "country_name")]
    [InlineData(1, "country_name")]
    [InlineData(0, "area_name", true)]
    [InlineData(1, "country_name", true)]
    public async Task List_text_filter_uses_published_implicit_cross_name(int targetStorage, string pageName,
        bool automaticDisplay = false)
    {
        var catalog = ListOverlayCatalog(0, targetStorage, "country_name", pageName);
        if (automaticDisplay)
            catalog.ConfigColumns.RemoveAll(column => column.Id == "94");
        catalog.ConfigPages.Single(page => page.Id == "901").IsImport = 0;
        catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == "901" && field.ConfigColumnId == "94");
        var field = catalog.ConfigPageColumns.Single(item => item.ConfigPageId == "901" && item.ConfigColumnId == "93");
        field.IsShow = field.IsEdit = 0;
        field.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        field.Extra["controlKind"] = JsonSerializer.SerializeToElement("SelectPage");
        catalog.ConfigPageColumns.Add(new() { Id = "90191", ConfigPageId = "901", ConfigColumnId = "91",
            YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 0 });

        const string ns = "Example.CrossFilter";
        const string displayField = "target_country_name";
        var model = GenerationModel.Create(catalog, ns);
        var owner = model.Tables.Single(item => item.Source.Id == "9");
        var page = Assert.Single(owner.Pages);
        var filterPlan = SelectionNameFilterCompilation.ForPage(model, owner, page);
        Assert.Empty(filterPlan.Gaps);
        var filter = Assert.Single(filterPlan.Bindings);
        Assert.Equal("targetCountryName", filter.FilterKey);
        Assert.Equal(SelectionNameFilterKind.JoinedScalarLike, filter.Kind);
        var read = NonRedundantReadCompilation.ForPage(model, owner, page);
        Assert.Contains(displayField, read.Dependencies);
        Assert.DoesNotContain(displayField, read.ReadOutputs);
        var scope = Assert.Single(read.SingleTargets, scope => scope.ColumnId == "93");
        Assert.Equal("202", scope.PageId);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-cross-filter-compile");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, output, ns);
            var list = await File.ReadAllTextAsync(Path.Combine(output, "frontend/pages/yzp", owner.Source.TableName + "-list-901.vue"));
            Assert.Contains("v-model='filters.targetCountryName'", list);
            Assert.DoesNotContain("v-model='filters.targetId'", list);
            var code = await File.ReadAllTextAsync(Path.Combine(output, "Services", owner.Name + "Service.g.cs"));
            Assert.Contains("new(\"target_country_name\",FixedReadComparison.Contains,filter.Value.GetString()!)", code);
            Assert.Contains("StatisticsAsync(ReadPlan901.BindAccount(actor),ReadFilters901(request,actor)", code);
            Assert.Contains("ReadFilters901(request,actor)", code.Split("Export901Async")[^1]);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(ns + ".Generated.Services." + owner.Name + "Service", throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            foreach (var planName in new[] { "ReadPlan901", "ExportReadPlan901" })
            {
                var member = service.GetField(planName, BindingFlags.Static | BindingFlags.NonPublic);
                Assert.NotNull(member);
                var plan = Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(member.GetValue(null));
                var mysql = plan.GetType().GetProperty("MySql", hidden)!.GetValue(plan)!;
                var sql = targetStorage == 0
                    ? Assert.IsType<string>(mysql.GetType().GetProperty("From", hidden)!.GetValue(mysql))
                    : Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(
                        mysql.GetType().GetProperty("Expressions", hidden)!.GetValue(mysql))[displayField];
                Assert.Contains(targetStorage == 0 ? "cross_overlay_" + pageName[..^5] : $".`{pageName}`", sql);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>复用真实候选页、原辅助字段与两种存储定义。</summary>
    private static MetadataCatalog ListOverlayCatalog(int sourceStorage, int targetStorage, string baselineName,
        string pageName, bool baselinePublished = true, bool singleSelection = false)
    {
        var catalog = CrossTableReadTests.Catalog("cross_overlay", "int64", "int64");
        // 双冗余关系仍发布在混合项目中，纯冗余项目走原有下拉合同。
        if (sourceStorage == 1 && targetStorage == 1)
            catalog.ConfigTables.Single(table => table.Id == "3").IsRongyu = 0;
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = targetStorage;
        var defaultDictionary = catalog.ConfigPages.Single(page => page.Id == "201");
        defaultDictionary.WhereSql += " AND name <> '停用'";
        var pageType = JsonSerializer.SerializeToElement(singleSelection ? 1 : 0);
        defaultDictionary.Extra["type"] = pageType;
        var dictionaryId = sourceStorage == 0 ? "202" : "201";
        if (sourceStorage == 0)
        {
            // 实际覆盖页独立开放简称，原页仍须提供自己表级名称的发布证明。
            if (baselineName == "name" || !baselinePublished)
                catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == "201" && field.ConfigColumnId == "25");
            catalog.ConfigPages.Add(new() { Id = dictionaryId, ConfigTableId = "2", WhereSql = "yz_project_id=@current_yz_project_id AND name <> '旧范围'",
                Extra = new() { ["type"] = pageType } });
            catalog.ConfigPageColumns.Add(new() { Id = "202name", ConfigPageId = dictionaryId,
                ConfigColumnId = pageName == "name" ? "22" : "25", IsShow = 1 });
        }
        var displayField = "target_" + baselineName;
        catalog.ConfigTables.Add(new() { Id = "9", TableName = "cross_overlay_consumer", IsRongyu = sourceStorage });
        catalog.ConfigPages.Add(new() { Id = "901", ConfigTableId = "9", WhereSql = "yz_project_id=@current_yz_project_id",
            IsImport = 1, IsExport = 1 });
        catalog.ConfigColumns.AddRange([
            new() { Id = "91", ConfigTableId = "9", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "92", ConfigTableId = "9", ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "93", ConfigTableId = "9", ColumnName = "target_id", LogicalType = "int64",
                ControlKind = singleSelection ? "SelectPage" : "List", LinkConfigTableId = "2",
                ControlDetail = JsonSerializer.Serialize(new { pageId = "201", nameField = baselineName }) },
            new() { Id = "94", ConfigTableId = "9", ColumnName = displayField, LogicalType = "string", Extra = new() {
                ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("target." + baselineName)
            } }
        ]);
        catalog.ConfigPageColumns.AddRange([
            new() { Id = "90193", ConfigPageId = "901", ConfigColumnId = "93", IsShow = 1, IsEdit = 1,
                Extra = new() { ["controlDetail"] = JsonSerializer.SerializeToElement(new { pageId = dictionaryId, nameField = pageName }) } },
            new() { Id = "90194", ConfigPageId = "901", ConfigColumnId = "94", IsShow = 1, IsEdit = 0 }
        ]);
        foreach (var entry in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns)
                     .Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))
            entry.YzProjectId = catalog.YzProjectId;
        return catalog;
    }

    /// <summary>页级数据库复选可维护原字典页实际通过级联控件开放的简称。</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    public Task Database_checkbox_page_override_reads_published_implicit_cross_name(int sourceStorage, int targetStorage) =>
        CheckOriginalSelection("MultiCheckBoxDatabase", sourceStorage, targetStorage, overrideName: true);

    /// <summary>原多选和数据库复选只能从实际全局字典页取得自动级联名称。</summary>
    [Theory]
    [InlineData("MultiSelectPage", 0)]
    [InlineData("MultiSelectPage", 1)]
    [InlineData("MultiCheckBoxDatabase", 0)]
    [InlineData("MultiCheckBoxDatabase", 1)]
    [InlineData("MultiSelectPage", 0, false)]
    [InlineData("MultiSelectPage", 1, false)]
    [InlineData("MultiCheckBoxDatabase", 0, false)]
    [InlineData("MultiCheckBoxDatabase", 1, false)]
    [InlineData("MultiSelectPage", 0, true, true)]
    [InlineData("MultiSelectPage", 1, true, true)]
    [InlineData("MultiCheckBoxDatabase", 0, true, true)]
    [InlineData("MultiCheckBoxDatabase", 1, true, true)]
    [InlineData("MultiSelectPage", 0, false, true)]
    [InlineData("MultiSelectPage", 1, false, true)]
    [InlineData("MultiCheckBoxDatabase", 0, false, true)]
    [InlineData("MultiCheckBoxDatabase", 1, false, true)]
    public Task Global_multiple_reads_published_implicit_cross_name(string kind, int sourceStorage,
        bool dictionaryProject = true, bool overrideName = false) =>
        CheckOriginalSelection(kind, sourceStorage, 0, overrideName, globalDictionary: true, dictionaryProject);

    /// <summary>原多选与复选使用实际字典页上级联层的页面名称，保存副本按同一发布页计算。</summary>
    [Theory]
    [InlineData("MultiSelectPage", 0)]
    [InlineData("MultiSelectPage", 1)]
    [InlineData("MultiCheckBoxDatabase", 0)]
    [InlineData("MultiCheckBoxDatabase", 1)]
    public Task Global_multivalue_names_use_dictionary_cascade_display(string kind, int sourceStorage) =>
        CheckOriginalSelection(kind, sourceStorage, 0, overrideName: true, globalDictionary: true, nestedPageName: true);

    /// <summary>只限定当前项目的普通字典也按实际发布页读取级联简称。</summary>
    [Theory]
    [InlineData("MultiSelectPage", 0)]
    [InlineData("MultiSelectPage", 1)]
    [InlineData("MultiCheckBoxDatabase", 0)]
    [InlineData("MultiCheckBoxDatabase", 1)]
    public Task Project_multivalue_names_use_dictionary_cascade_display(string kind, int sourceStorage) =>
        CheckOriginalSelection(kind, sourceStorage, 0, overrideName: true, nestedPageName: true);

    /// <summary>同项目的备用字典按自身发布的级联名称读取，支持沿用或切换显示字段。</summary>
    [Theory]
    [InlineData("MultiSelectPage", false)]
    [InlineData("MultiSelectPage", true)]
    [InlineData("MultiCheckBoxDatabase", false)]
    [InlineData("MultiCheckBoxDatabase", true)]
    public Task Project_multivalue_alternate_dictionary_uses_its_own_cascade_display(string kind, bool changeName) =>
        CheckOriginalSelection(kind, 0, 0, overrideName: changeName, nestedPageName: true, alternateProjectDictionary: true);

    /// <summary>备用字典可以共用冗余名称缓存，前提是实际级联显示字段相同。</summary>
    [Theory]
    [InlineData("MultiSelectPage")]
    [InlineData("MultiCheckBoxDatabase")]
    public Task Project_stored_multivalue_alternate_dictionary_requires_equivalent_cascade_display(string kind) =>
        CheckOriginalSelection(kind, 1, 0, overrideName: false, nestedPageName: true, alternateProjectDictionary: true);

    /// <summary>原多值控件的级联名称和精确数据范围均来自实际发布页。</summary>
    [Theory]
    [InlineData("MultiSelectPage", 0, true, false)]
    [InlineData("MultiSelectPage", 1, true, false)]
    [InlineData("MultiCheckBoxDatabase", 0, true, false)]
    [InlineData("MultiCheckBoxDatabase", 1, true, false)]
    [InlineData("MultiSelectPage", 0, false, true)]
    [InlineData("MultiSelectPage", 1, false, true)]
    [InlineData("MultiCheckBoxDatabase", 0, false, true)]
    [InlineData("MultiCheckBoxDatabase", 1, false, true)]
    [InlineData("MultiCheckBoxDatabase", 0, true, false, true)]
    [InlineData("MultiCheckBoxDatabase", 1, true, false, true)]
    [InlineData("MultiCheckBoxDatabase", 0, false, true, true)]
    [InlineData("MultiCheckBoxDatabase", 1, false, true, true)]
    public Task Global_exact_multiple_reads_published_cross_name(string kind, int sourceStorage,
        bool dictionaryProject, bool overrideName, bool checkboxSelectionPage = false) => CheckOriginalSelection(kind, sourceStorage, 0,
            overrideName, globalDictionary: true, dictionaryProject,
            exactMatch: overrideName ? "area_id" : "level_access", checkboxSelectionPage: checkboxSelectionPage);

    /// <summary>精确业务范围内的来源行保留原多值列及实际字典页对应的名称。</summary>
    [Theory]
    [InlineData("MultiSelectPage", false)]
    [InlineData("MultiSelectPage", true)]
    [InlineData("MultiCheckBoxDatabase", false)]
    [InlineData("MultiCheckBoxDatabase", true)]
    public Task Global_exact_business_keeps_original_multivalue_fields(string kind, bool overrideName) =>
        CheckOriginalSelection(kind, 0, 0, overrideName, globalDictionary: true, exactBusiness: true);

    /// <summary>页面可以只公开已选名称，原多值 ID 仍限于内部查询。</summary>
    [Theory]
    [InlineData("MultiSelectPage")]
    [InlineData("MultiCheckBoxDatabase")]
    public Task Global_exact_business_shows_only_published_multivalue_names(string kind) =>
        CheckOriginalSelection(kind, 0, 0, false, globalDictionary: true, exactBusiness: true, displayOnly: true);

    /// <summary>独立名称列用于原筛选框时使用实际字典的简称，且筛选依赖不对外投影。</summary>
    [Theory]
    [InlineData("MultiSelectPage")]
    [InlineData("MultiCheckBoxDatabase")]
    public Task Global_exact_business_searches_hidden_multivalue_names(string kind) =>
        CheckOriginalSelection(kind, 0, 0, true, globalDictionary: true, exactBusiness: true,
            displayOnly: true, filterOnly: true);

    /// <summary>另一字典页开放同名字段时，当前多值字典页仍须独立证明可见性。</summary>
    [Theory]
    [InlineData("MultiSelectPage")]
    [InlineData("MultiCheckBoxDatabase")]
    public void Global_multiple_rejects_a_cross_name_hidden_in_its_dictionary(string kind)
    {
        var catalog = ListOverlayCatalog(0, 0, "country_name", "country_name");
        PublishGlobalCrossDictionary(catalog, dictionaryProject: true);
        var source = catalog.ConfigTables.Single(table => table.Id == "9");
        var target = catalog.ConfigTables.Single(table => table.Id == "2");
        var field = catalog.ConfigColumns.Single(column => column.Id == "93");
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "901");
        var current = catalog.ConfigPages.Single(page => page.Id == "202");
        var original = catalog.ConfigPages.Single(page => page.Id == "201");
        field.ControlKind = kind;
        field.ColumnName = "target_ids";
        field.LogicalType = "string";
        current.Extra["type"] = original.Extra["type"] = JsonSerializer.SerializeToElement(kind == "MultiSelectPage" ? 2 : 0);
        Assert.Equal(current.Id, GlobalMultipleRelationTarget.RequirePage(catalog, source, field, target, sourcePage).Page.Id);

        catalog.ConfigPageColumns.RemoveAll(mapping => mapping.Id == "202name");
        Assert.NotNull(GlobalCrossTableTarget.PublishedLogicalCrossName(catalog, target, original, "country_name"));
        var error = Assert.Throws<NotSupportedException>(() => GlobalMultipleRelationTarget.RequirePage(catalog, source, field, target, sourcePage));
        Assert.Contains("全局多值名称", error.Message);
    }

    private static async Task CheckOriginalSelection(string kind, int sourceStorage, int targetStorage, bool overrideName,
        bool globalDictionary = false, bool dictionaryProject = true, string? exactMatch = null,
        bool checkboxSelectionPage = false, bool exactBusiness = false, bool displayOnly = false, bool filterOnly = false,
        bool nestedPageName = false, bool alternateProjectDictionary = false)
    {
        var catalog = CrossTableReadTests.Catalog("cross_pick", "int64", "int64");
        var checkbox = kind == "MultiCheckBoxDatabase";
        var list = kind == "List";
        var multiple = kind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        var dictionaryId = alternateProjectDictionary ? "202" : "201";
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = targetStorage;
        catalog.ConfigPages.Single(page => page.Id == "201").Extra["type"] =
            JsonSerializer.SerializeToElement(checkboxSelectionPage ? 2 : checkbox || list ? 0 : multiple ? 2 : 1);
        catalog.ConfigTables.Add(new() { Id = "9", TableName = "cross_pick_consumer", IsRongyu = sourceStorage });
        catalog.ConfigPages.Add(new() { Id = "901", ConfigTableId = "9", WhereSql = "yz_project_id=@current_yz_project_id",
            IsImport = list || globalDictionary ? 1 : 0, IsExport = list || globalDictionary ? 1 : 0 });
        catalog.ConfigColumns.AddRange([
            new() { Id = "91", ConfigTableId = "9", ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
            new() { Id = "92", ConfigTableId = "9", ColumnName = "yz_project_id", LogicalType = "int64" },
            new() { Id = "93", ConfigTableId = "9", ColumnName = multiple ? "target_ids" : "target_id",
                LogicalType = multiple ? "string" : "int64", ControlKind = kind, LinkConfigTableId = "2",
                ControlDetail = """{"pageId":"201","nameField":"country_name"}""" }
        ]);
        catalog.ConfigPageColumns.Add(new() { Id = "90193", ConfigPageId = "901", ConfigColumnId = "93", IsShow = 1, IsEdit = 1 });
        if (overrideName)
        {
            // 表级用默认全称，业务页用字典级联控件开放的简称，两份副本沿用真实同一页。
            catalog.ConfigColumns.Single(column => column.Id == "93").ControlDetail = """{"pageId":"201","nameField":"name"}""";
            catalog.ConfigPageColumns.Single(field => field.Id == "90193").Extra["controlDetail"] =
                JsonSerializer.SerializeToElement(new { nameField = "country_name" });
            if (globalDictionary || !nestedPageName)
                catalog.ConfigPages.Single(item => item.Id == "201").WhereSql += " AND name <> '未发布'";
            catalog.ConfigPages.Add(new() { Id = "902", ConfigTableId = "9", WhereSql = "yz_project_id=@current_yz_project_id" });
            catalog.ConfigPageColumns.Add(new() { Id = "90293", ConfigPageId = "902", ConfigColumnId = "93", IsShow = 1, IsEdit = 1 });
            if (sourceStorage == 0)
            {
                var businessPage = catalog.ConfigPages.Single(item => item.Id == "901");
                businessPage.IsExport = businessPage.IsImport = 1;
            }
            if (sourceStorage == 1)
            {
                catalog.ConfigColumns.Add(new() { Id = "95", ConfigTableId = "9", ColumnName = "target_country_names",
                    LogicalType = "string", ColumnLength = "max", Extra = new() {
                        ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                        ["columnFullName"] = JsonSerializer.SerializeToElement("target.country_name")
                    } });
                catalog.ConfigPageColumns.Add(new() { Id = "90195", ConfigPageId = "901", ConfigColumnId = "95", IsShow = 1, IsEdit = 0 });
            }
        }
        if (sourceStorage == 1 && !multiple)
        {
            catalog.ConfigColumns.Add(new() { Id = "94", ConfigTableId = "9", ColumnName = "target_country_name",
                LogicalType = "string", Extra = new() {
                    ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement("target.country_name")
                } });
            catalog.ConfigPageColumns.Add(new() { Id = "90194", ConfigPageId = "901", ConfigColumnId = "94", IsShow = 1, IsEdit = 0 });
        }
        foreach (var entry in catalog.ConfigTables.Cast<MetadataRecord>().Concat(catalog.ConfigColumns)
                     .Concat(catalog.ConfigPages).Concat(catalog.ConfigPageColumns))
            entry.YzProjectId = catalog.YzProjectId;
        if (globalDictionary) PublishGlobalCrossDictionary(catalog, dictionaryProject);
        if (nestedPageName)
        {
            var business = catalog.ConfigPages.Single(item => item.Id == "901");
            business.IsImport = business.IsExport = 1;
            catalog.ConfigColumns.Add(new() { Id = "39", ConfigTableId = "3", YzProjectId = catalog.YzProjectId,
                ColumnName = "page_label", LogicalType = "string", ColumnLength = "64" });
            catalog.ConfigPageColumns.Add(new() { Id = "30139", ConfigPageId = "301", ConfigColumnId = "39",
                YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1 });
            var definition = JsonNode.Parse(catalog.ConfigColumns.Single(item => item.Id == "25").ControlDetail)!;
            definition["levels"]![0]!["nameField"] = "page_label";
            if (alternateProjectDictionary)
            {
                var primary = catalog.ConfigPages.Single(item => item.Id == "201");
                var alternate = JsonSerializer.Deserialize<PageMetadata>(JsonSerializer.Serialize(primary))!;
                alternate.Id = dictionaryId;
                catalog.ConfigPages.Add(alternate);
                foreach (var item in catalog.ConfigPageColumns.Where(item => item.ConfigPageId == primary.Id).ToArray())
                {
                    var clone = JsonSerializer.Deserialize<PageColumnMetadata>(JsonSerializer.Serialize(item))!;
                    clone.ConfigPageId = dictionaryId;
                    clone.Id = dictionaryId + item.ConfigColumnId;
                    catalog.ConfigPageColumns.Add(clone);
                }
                catalog.ConfigColumns.Add(new() { Id = "390", ConfigTableId = "3", YzProjectId = catalog.YzProjectId,
                    ColumnName = "default_label", LogicalType = "string", ColumnLength = "64" });
                catalog.ConfigPageColumns.Add(new() { Id = "301390", ConfigPageId = "301", ConfigColumnId = "390",
                    YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1 });
                var primaryDefinition = definition.DeepClone();
                if (sourceStorage == 0) primaryDefinition["levels"]![0]!["nameField"] = "default_label";
                else
                {
                    // 共用国家名称缓存时，备用页可独立选择未被缓存读取的地区名称。
                    catalog.ConfigColumns.Add(new() { Id = "490", ConfigTableId = "4", YzProjectId = catalog.YzProjectId,
                        ColumnName = "area_label", LogicalType = "string", ColumnLength = "64" });
                    catalog.ConfigPageColumns.Add(new() { Id = "401490", ConfigPageId = "401", ConfigColumnId = "490",
                        YzProjectId = catalog.YzProjectId, IsShow = 1, IsEdit = 1 });
                    definition["levels"]![1]!["nameField"] = "area_label";
                }
                catalog.ConfigPageColumns.Single(item => item.Id == "20125").Extra["controlDetail"] =
                    JsonSerializer.SerializeToElement(primaryDefinition.ToJsonString());
                catalog.ConfigPageColumns.Single(item => item.Id == "90193").Extra["controlDetail"] =
                    JsonSerializer.SerializeToElement(new { pageId = dictionaryId, nameField = "country_name" });
            }
            catalog.ConfigPageColumns.Single(item => item.ConfigPageId == dictionaryId && item.ConfigColumnId == "25").Extra["controlDetail"] =
                JsonSerializer.SerializeToElement(definition.ToJsonString());
        }
        if (exactBusiness)
        {
            catalog.ConfigTables.Single(item => item.Id == "9").Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            catalog.ConfigColumns.Add(new() { Id = "97", ConfigTableId = "9", YzProjectId = catalog.YzProjectId,
                ColumnName = "business_access", LogicalType = "int64" });
            var business = catalog.ConfigPages.Single(item => item.Id == "901");
            business.Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement("business_access");
            catalog.ConfigPageColumns.Single(item => item.Id == "90193").Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
            catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement("realName");
        }
        if (displayOnly)
        {
            var sourceField = catalog.ConfigPageColumns.Single(item => item.Id == "90193");
            sourceField.IsShow = sourceField.IsEdit = 0;
            sourceField.Extra.Remove("isSearch");
            catalog.ConfigColumns.Add(new() { Id = "94", ConfigTableId = "9", YzProjectId = catalog.YzProjectId,
                ColumnName = overrideName ? "target_names" : "target_country_names", Name = "已选国家", LogicalType = "string",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement(overrideName ? "target.name" : "target.country_name") } });
            catalog.ConfigPageColumns.Add(new() { Id = "90194", ConfigPageId = "901", ConfigColumnId = "94",
                YzProjectId = catalog.YzProjectId, IsShow = filterOnly ? 0 : 1, IsEdit = filterOnly ? 0 : 1,
                Extra = filterOnly ? new() { ["isInFilter"] = JsonSerializer.SerializeToElement(1) } : new() });
        }
        if (exactMatch is not null)
        {
            if (exactMatch == "level_access")
                catalog.ConfigColumns.Add(new() { Id = "26", ConfigTableId = "2", YzProjectId = catalog.YzProjectId,
                    ColumnName = exactMatch, LogicalType = "int64" });
            catalog.ConfigPages.Single(item => item.Id == "201").Extra["exactDataManageMatchField"] =
                JsonSerializer.SerializeToElement(exactMatch);
            catalog.YzAdminTypes.Single().Extra["exactDataManageMatchField"] = JsonSerializer.SerializeToElement("realName");
            if (sourceStorage == 1)
            {
                var business = catalog.ConfigPages.Single(item => item.Id == "901");
                catalog.ConfigColumns.Add(new() { Id = "96", ConfigTableId = "9", YzProjectId = catalog.YzProjectId,
                    ColumnName = "record_code", LogicalType = "string", SortNo = -1 });
                catalog.ConfigPageColumns.Add(new() { Id = "90196", ConfigPageId = "901", ConfigColumnId = "96",
                    YzProjectId = catalog.YzProjectId, SortNo = -1 });
                business.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
                business.Extra["exportMethod"] = JsonSerializer.SerializeToElement("edit");
            }
        }
        const string projectNamespace = "Example.CrossPick";
        var model = GenerationModel.Create(catalog, projectNamespace);
        var owner = model.Tables.Single(table => table.Source.Id == "9");
        var page = owner.Pages.Single(item => item.Source.Id == "901");
        var source = owner.Columns.Single(column => column.Source.Id == "93");
        var published = model.Tables.Single(table => table.Source.Id == "2").Pages.Single(item => item.Source.Id == dictionaryId);
        Assert.Contains(published.Readable, field => field.Source.ColumnName == "country_name");
        Assert.DoesNotContain(catalog.ConfigColumns, field => field.ColumnName == "country_name");
        if (alternateProjectDictionary)
        {
            var hidden = JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
            hidden.ConfigPageColumns.RemoveAll(item => item.ConfigPageId == dictionaryId && item.ConfigColumnId == "25");
            if (sourceStorage == 1)
            {
                var conflict = JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
                var mapping = conflict.ConfigPageColumns.Single(item => item.ConfigPageId == dictionaryId && item.ConfigColumnId == "25");
                var detail = JsonNode.Parse(mapping.Extra["controlDetail"].GetString()!)!;
                detail["levels"]![0]!["nameField"] = "default_label";
                mapping.Extra["controlDetail"] = JsonSerializer.SerializeToElement(detail.ToJsonString());
                RequireRejected(conflict);
                var scoped = JsonSerializer.Deserialize<MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
                scoped.ConfigPages.Single(item => item.Id == dictionaryId).WhereSql += " AND name <> '停用'";
                RequireRejected(scoped);
            }
            RequireRejected(hidden);

            void RequireRejected(MetadataCatalog invalid)
            {
                var invalidModel = GenerationModel.Create(invalid, projectNamespace);
                var invalidOwner = invalidModel.Tables.Single(table => table.Source.Id == "9");
                var invalidPage = invalidOwner.Pages.Single(item => item.Source.Id == "901");
                var invalidSource = invalidOwner.Columns.Single(item => item.Source.Id == "93");
                if (checkbox) Assert.Null(DatabaseCheckboxCompilation.Resolve(invalidModel, invalidOwner, invalidPage, invalidSource).Definition);
                else Assert.Null(MultiSelectCompilation.Resolve(invalidModel, invalidOwner, invalidPage, invalidSource).Definition);
            }
        }
        if (list)
        {
            var selection = Assert.Single(RelationCompilation.ForPage(model, page), item => item.SourceColumn.Source.Id == "93");
            Assert.Equal("201", selection.TargetPage.Source.Id);
            Assert.Equal("country_name", selection.NameColumn.Source.ColumnName);
        }
        else if (checkbox)
        {
            var selection = DatabaseCheckboxCompilation.Resolve(model, owner, page, source, forService: displayOnly);
            Assert.True(selection.Definition is not null, selection.Reason);
            Assert.Equal("country_name", selection.Definition!.Name.Source.ColumnName);
        }
        else if (multiple)
        {
            var selection = MultiSelectCompilation.Resolve(model, owner, page, source, forService: displayOnly);
            Assert.True(selection.Definition is not null, selection.Reason);
            Assert.Equal("country_name", selection.Definition!.Name.Source.ColumnName);
        }
        else
            Assert.Equal("country_name", NonRedundantSelectionCompilation.Resolve(model, owner, page, source).Name.Source.ColumnName);
        if (sourceStorage == 1)
        {
            var expected = multiple ? "target_country_names" : "target_country_name";
            Assert.Contains(MetadataStoragePolicy.ForTable(catalog, owner.Source).PhysicalColumns, column => column.ColumnName == expected);
            Assert.DoesNotContain(page.Writable, column => column.Source.ColumnName == expected);
            if (list)
            {
                var maintenance = MixedRelationPropagationCompilation.ForModel(model);
                Assert.Contains(expected, maintenance.MixedSourceColumns.GetValueOrDefault(owner.Source.TableName, []));
                Assert.Contains("cross_pick_source", maintenance.MixedTargets);
                if (targetStorage == 0)
                    Assert.Contains("cross_pick_country", maintenance.MixedTargets);
            }
            else
            {
                var binding = Assert.Single(RelationPropagationCompilation.Bindings(model)
                    .Concat(RelationPropagationCompilation.DerivedBindings(model)),
                    item => item.Source.Source.Id == "9" && item.Cache.Source.ColumnName == expected);
                Assert.Equal("country_name", binding.Value.Source.ColumnName);
                Assert.Equal("93", binding.Foreign.Source.Id);
                if (multiple)
                    Assert.True(owner.Columns.Single(column => column.Source.Id == binding.Cache.Source.Id).IsManagedMultiNames);
            }
            if (overrideName)
            {
                var defaultPage = owner.Pages.Single(item => item.Source.Id == "902");
                if (checkbox)
                {
                    var original = DatabaseCheckboxCompilation.Resolve(model, owner, defaultPage, source);
                    Assert.True(original.Definition is not null, original.Reason);
                    Assert.Equal("name", original.Definition!.Name.Source.ColumnName);
                    Assert.Equal("target_names", original.Definition.Names!.Source.ColumnName);
                }
                else
                {
                    var original = MultiSelectCompilation.Resolve(model, owner, defaultPage, source);
                    Assert.True(original.Definition is not null, original.Reason);
                    Assert.Equal("name", original.Definition!.Name.Source.ColumnName);
                    Assert.Equal("target_names", original.Definition.Names!.Source.ColumnName);
                }
                var bindings = RelationPropagationCompilation.Bindings(model).Concat(RelationPropagationCompilation.DerivedBindings(model)).ToArray();
                Assert.Contains(bindings, item => item.Source.Source.Id == "9" && item.Cache.Source.ColumnName == "target_names" &&
                    item.Value.Source.ColumnName == "name");
                var maintenance = RelationPropagationCompilation.PublishedMaintenanceMetadata(model, RelationPropagationCompilation.Definitions(bindings));
                Assert.Equal(published.Source.WhereSql, maintenance.ConfigPages.Single(item => item.Id == "201").WhereSql);
            }
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-cross-pick-compile");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var output = Path.Combine(directory, "generated");
            if (exactMatch is not null || exactBusiness) new FrontendPackager().Validate(catalog);
            new CSharpGenerator().Generate(catalog, output, projectNamespace);
            if (filterOnly)
            {
                var vue = await File.ReadAllTextAsync(Path.Combine(output, "frontend/pages/yzp", owner.Source.TableName + "-list-901.vue"));
                Assert.Contains("v-model='filters.targetNames'", vue);
                Assert.DoesNotContain("v-model='filters.targetIds'", vue);
            }
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var dictionaryVo = assembly.GetType(projectNamespace + ".Generated.VOs." + published.Name + "Vo", throwOnError: true)!;
            Assert.NotNull(dictionaryVo.GetProperty("CountryName"));
            if (exactMatch is not null)
            {
                var code = await File.ReadAllTextAsync(Path.Combine(output, "Services", owner.Name + "Service.g.cs"));
                Assert.Contains("ResolveExactDataManage(\"201\", \"list\", \"real_name\")", code);
                Assert.Contains(exactMatch == "area_id" ? "FixedReadFilter.ForCrossExact(\"area_id\"" :
                    "new(\"level_access\", FixedReadComparison.In", code);
                if (exactMatch == "level_access") Assert.Null(dictionaryVo.GetProperty("LevelAccess"));
            }
            var service = assembly.GetType(projectNamespace + ".Generated.Services." + owner.Name + "Service", throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            if (exactBusiness)
                await CheckExactBusinessRead(catalog, assembly, service, projectNamespace, page, output, owner.Name, displayOnly, filterOnly);
            if ((globalDictionary || nestedPageName) && !displayOnly)
            {
                var importMethod = checkbox ? "ImportCheckbox901_93Async" :
                    multiple ? "ImportMulti901_93Async" : "ImportRelation901_93Async";
                Assert.NotNull(service.GetMethod(importMethod, BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.NotNull(service.GetMethod("Export901Async"));
            }
            if (list)
            {
                Assert.NotNull(service.GetMethod("OptionsPage901_93Async"));
                Assert.NotNull(service.GetMethod("OptionsSelected901_93Async"));
                Assert.NotNull(service.GetMethod("ImportRelation901_93Async", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.NotNull(service.GetMethod("Export901Async"));
                if (targetStorage == 0)
                {
                    var field = service.GetField("DerivedOptionsPlan901_93", BindingFlags.Static | BindingFlags.NonPublic);
                    Assert.NotNull(field);
                    var plan = Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(field.GetValue(null));
                    Assert.Equal("string", plan.OutputTypes["country_name"]);
                }
            }
            if (checkbox && overrideName && sourceStorage == 0 && !displayOnly)
            {
                Assert.NotNull(service.GetMethod("ImportCheckbox901_93Async", BindingFlags.Instance | BindingFlags.NonPublic));
                Assert.NotNull(service.GetMethod("Export901Async"));
                if (targetStorage == 0)
                {
                    var selected = NonRedundantReadCompilation.ForPage(model, owner, page);
                    var names = DatabaseCheckboxCompilation.Resolve(model, owner, page, source).Definition!.Names!.Source.ColumnName;
                    Assert.DoesNotContain(MetadataStoragePolicy.ForTable(catalog, owner.Source).PhysicalColumns,
                        column => column.ColumnName == names);
                    var plan = NonRedundantReadCompilation.CompilePage(model, owner, ["id", names], [names], [],
                        selected.SingleTargets, selected.MultiTargets);
                    const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                    var sql = plan.GetType().GetProperty("MySql", hidden)!.GetValue(plan)!;
                    var expressions = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(
                        sql.GetType().GetProperty("Expressions", hidden)!.GetValue(sql));
                    var predicates = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(
                        sql.GetType().GetProperty("ArrayNamePredicates", hidden)!.GetValue(sql));
                    Assert.Contains("`cross_pick_country`", expressions[names]);
                    Assert.Contains("`cross_pick_country`", predicates[names]);
                    if (globalDictionary && !dictionaryProject)
                        Assert.DoesNotContain("multi_value.`yz_project_id`", predicates[names]);
                    else
                        Assert.Contains("multi_value.`yz_project_id`", predicates[names]);
                }
            }
            var maintenance = assembly.GetType(projectNamespace + ".Generated.GeneratedRelationMaintenance", throwOnError: true)!;
            RuntimeHelpers.RunClassConstructor(maintenance.TypeHandle);
            if (nestedPageName)
            {
                var field = checkbox ? "DerivedCheckboxPlan901_93" : "MultiDerivedPlan901_93";
                var nameCache = checkbox ? DatabaseCheckboxCompilation.Resolve(model, owner, page, source).Definition!.Names :
                    MultiSelectCompilation.Resolve(model, owner, page, source).Definition!.Names;
                Assert.NotNull(nameCache);
                var cache = nameCache.Source.ColumnName;
                var candidate = service.GetField(field, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                var candidateSql = Property(candidate, "MySql");
                Assert.Contains(".`page_label`", Expressions(candidateSql)["country_name"]);
                if (alternateProjectDictionary)
                    Assert.Contains(dictionaryId, Assert.IsAssignableFrom<IReadOnlySet<string>>(Property(candidateSql, "CascadeLabelPages")));
                if (sourceStorage == 0)
                {
                    var read = service.GetField("ReadPlan901", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                    var plan = Property(read, "MySql");
                    Assert.Contains(".`page_label`", Expressions(plan)[cache]);
                    var predicates = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(Property(plan, "ArrayNamePredicates"));
                    Assert.Contains(".`page_label`", predicates[cache]);
                    if (alternateProjectDictionary)
                        Assert.DoesNotContain(".`default_label`", Expressions(plan)[cache]);
                }
                else
                {
                    var generatedCatalog = maintenance.GetProperty("Catalog")!.GetValue(null)!;
                    var plans = Assert.IsAssignableFrom<System.Collections.IDictionary>(Property(generatedCatalog, "Plans"));
                    Assert.Contains(".`page_label`", Expressions(Property(plans["9"]!, "Read"))[cache]);
                    var consumers = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                        Property(Property(generatedCatalog, "Mixed"), "Consumers")).Cast<object>();
                    var consumer = Assert.Single(consumers, item =>
                        (string)Property(Property(Property(item, "Table"), "Option"), "TableName") == owner.Source.TableName);
                    var reverse = Assert.IsAssignableFrom<System.Collections.IEnumerable>(
                        Property(Property(consumer, "Read"), "Reverse")).Cast<object>();
                    Assert.Contains(reverse, entry => (string)Property(entry, "TargetTable") == "cross_pick_country" &&
                        Property(entry, "Outputs") is IReadOnlyDictionary<string, IReadOnlySet<string>> outputs &&
                        outputs.TryGetValue(cache, out var fields) && fields.Contains("page_label"));
                }
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }

        static object Property(object item, string key) =>
            item.GetType().GetProperty(key, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(item)!;

        static IReadOnlyDictionary<string, string> Expressions(object read) =>
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(Property(read, "Expressions"));
    }

    /// <summary>实际生成的列表、详情和导出计划共享来源行范围，并沿本页发布的字典读取名称。</summary>
    private static async Task CheckExactBusinessRead(MetadataCatalog catalog, Assembly assembly, Type service,
        string projectNamespace, PageModel page, string output, string ownerName, bool displayOnly, bool filterOnly)
    {
        var businessVo = assembly.GetType(projectNamespace + ".Generated.VOs." + page.Name + "Vo", throwOnError: true)!;
        Assert.Equal(!displayOnly, businessVo.GetProperty("TargetIds") is not null);
        Assert.Equal(!filterOnly, (businessVo.GetProperty("TargetCountryNames") ?? businessVo.GetProperty("TargetNames")) is not null);
        Assert.Null(businessVo.GetProperty("BusinessAccess"));
        var code = await File.ReadAllTextAsync(Path.Combine(output, "Services", ownerName + "Service.g.cs"));
        Assert.Contains("ResolveExactDataManage(\"901\", authorizationOperation, \"real_name\")", code);
        Assert.Contains("new(\"business_access\", FixedReadComparison.In", code);
        if (filterOnly)
            Assert.Contains("new(\"target_names\",FixedReadComparison.JsonArrayAnyContains,", code);

        var checkbox = catalog.ConfigColumns.Single(item => item.Id == "93").ControlKind == "MultiCheckBoxDatabase";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        object MySqlPlan(string field)
        {
            var plan = Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(
                service.GetField(field, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
            Assert.Contains("id", plan.OutputTypes.Keys);
            if (displayOnly)
            {
                if (filterOnly) Assert.DoesNotContain("target_names", plan.OutputTypes.Keys);
                else Assert.Contains("target_country_names", plan.OutputTypes.Keys);
                Assert.DoesNotContain("target_ids", plan.OutputTypes.Keys);
            }
            return plan.GetType().GetProperty("MySql", hidden)!.GetValue(plan)!;
        }

        // 详情跟随业务读取计划。复选导出在截取来源行后，再走固定字典读取计划。
        foreach (var field in new[] { "CandidateReadPlan901", "ExportReadPlan901" })
        {
            var mysql = MySqlPlan(field);
            var scope = Assert.IsType<string>(mysql.GetType().GetProperty("Scope", hidden)!.GetValue(mysql));
            Assert.Contains("b.`yz_project_id`=@project_scope_number", scope);
            if (checkbox && !displayOnly && field == "ExportReadPlan901")
            {
                Assert.Contains("await ExportCheckbox901_93Async(entities,actor,", code);
                var dictionary = MySqlPlan("DerivedCheckboxPlan901_93");
                var from = Assert.IsType<string>(dictionary.GetType().GetProperty("From", hidden)!.GetValue(dictionary));
                Assert.Contains("`cross_pick_country`", from);
                continue;
            }
            var predicates = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(
                mysql.GetType().GetProperty("ArrayNamePredicates", hidden)!.GetValue(mysql));
            Assert.True(predicates.Any(entry => entry.Key.StartsWith("target_", StringComparison.Ordinal) &&
                entry.Value.Contains("`cross_pick_country`", StringComparison.Ordinal)), field + " 缺少已发布级联名称。");
        }

        Assert.Throws<NotSupportedException>(() => Metarill.Data.Queries.NonRedundantReads.CompileGlobalExactSingleCandidate(
            catalog, "9", "901", ["id", "target_ids"], []));
        if (displayOnly)
        {
            Assert.Throws<NotSupportedException>(() => Metarill.Data.Queries.NonRedundantReads.CompileGlobalExactSingleCandidate(
                catalog, "9", "901", ["id", "target_ids"], [], null, null, null, projectBusinessRows: true));
            Assert.Throws<NotSupportedException>(() => Metarill.Data.Queries.NonRedundantReads.CompileGlobalExactSingleCandidate(
                catalog, "9", "901", ["id", catalog.ConfigColumns.Single(item => item.Id == "94").ColumnName], []));
        }
        if (filterOnly)
            Assert.Throws<NotSupportedException>(() => Metarill.Data.Queries.NonRedundantReads.CompileGlobalExactSingleCandidate(
                catalog, "9", "901", ["id", "target_names"], [], null, null, null, projectBusinessRows: true));
        Assert.Throws<NotSupportedException>(() => Metarill.Data.Queries.NonRedundantReads.CompileGlobalExactSingleCandidate(
            catalog, "9", "901", ["id", "target_ids"], [], null, null, null, projectBusinessRows: true,
            multiTargets: [new("93", "902", "201", true)]));
    }

    /// <summary>四种来源/父键真实生成编译，存储名称跳空白而不需要当前目标记录。</summary>
    [Theory]
    [InlineData("string","string")]
    [InlineData("string","int64")]
    [InlineData("int64","string")]
    [InlineData("int64","int64")]
    public async Task Stored_names_decorate_original_alias_without_changing_DTO_or_handwritten_files(string sourceType,string parentType)
    {
        var catalog=CrossTableReadTests.Catalog("crossdisplay",parentType,parentType);catalog.ConfigColumns.Single(column=>column.Id=="25").LogicalType=sourceType;catalog.ConfigPages.Single(page=>page.Id=="201").Extra["type"]=JsonSerializer.SerializeToElement(2);var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.CrossDisplay");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);Assert.Single(CrossTableDisplayRenderer.ForPage(model,table,page));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-display-compile");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.CrossDisplay");var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);var entityType=assembly.GetType("Example.CrossDisplay.Generated.Entities."+table.Name,true)!;var voType=assembly.GetType("Example.CrossDisplay.Generated.VOs."+page.Name+"Vo",true)!;var serviceType=assembly.GetType("Example.CrossDisplay.Generated.Services."+table.Name+"Service",true)!;var request=assembly.GetType("Example.CrossDisplay.Generated.DTOs."+page.Name+"CreateRequest",true)!;Assert.Null(request.GetProperty("PlaceIdDisplayText"));
            var entities = Array.CreateInstance(entityType, 2);
            var values = Array.CreateInstance(voType, 2);
            for (var index = 0; index < 2; index++)
            {
                entities.SetValue(Activator.CreateInstance(entityType), index);
                values.SetValue(Activator.CreateInstance(voType), index);
            }
            entityType.GetProperty("CountryName")!.SetValue(entities.GetValue(0), "旧国");
            entityType.GetProperty("AreaName")!.SetValue(entities.GetValue(0), " \u001c");
            entityType.GetProperty("PlaceName")!.SetValue(entities.GetValue(0), "旧城");
            entityType.GetProperty("CountryName")!.SetValue(entities.GetValue(1), " 旧根 ");
            entityType.GetProperty("AreaName")!.SetValue(entities.GetValue(1), "\u00a0");
            entityType.GetProperty("PlaceName")!.SetValue(entities.GetValue(1), "\u202f");

            var method = serviceType.GetMethod("DecorateCross201", BindingFlags.Static | BindingFlags.NonPublic)!;
            Assert.Same(values, method.Invoke(null, [values, entities]));
            var display = voType.GetProperty("PlaceIdDisplayText")!;
            Assert.Equal("旧国/旧城", display.GetValue(values.GetValue(0)));
            Assert.Equal(" 旧根 /\u00a0/\u202f", display.GetValue(values.GetValue(1)));
            var error = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [Array.CreateInstance(voType, 0), entities]));
            Assert.IsType<InvalidOperationException>(error.InnerException);
            var hand=Path.Combine(directory,"generated/Services/"+table.Name+"Service.cs");var bytes=File.ReadAllBytes(hand);new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.CrossDisplay");Assert.Equal(bytes,File.ReadAllBytes(hand));Assert.Equal(before,JsonSerializer.Serialize(catalog));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>列表只依赖已存名称，详情/确认再补原控件级ID，不读取无关隐藏业务列。</summary>
    [Fact]
    public void Purpose_IR_registers_stored_labels_and_original_level_ids()
    {
        var catalog=CrossTableReadTests.Catalog();catalog.ConfigColumns.Add(new(){Id="26",ConfigTableId="2",ColumnName="private_note",LogicalType="string"});var model=GenerationModel.Create(catalog,"Example.CrossDisplay");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);var plans=ReadProjectionCompilation.ForPage(model,table,page);
        foreach(var plan in new[]{plans.List,plans.Detail,plans.Selection}){Assert.True(plan.CanCompile,string.Join(";",plan.Gaps.Select(gap=>gap.Reason)));Assert.Contains(plan.OutputFields,field=>field.JsonName=="placeIdDisplayText"&&field.Kind==ReadProjectionOutputKind.CascadeDisplayText);Assert.DoesNotContain(plan.PhysicalColumns,column=>column.Source.ColumnName=="private_note");foreach(var name in new[]{"country_name","area_name","place_name"})Assert.Contains(plan.PhysicalColumns,column=>column.Source.ColumnName==name);}
        foreach(var plan in new[]{plans.Detail,plans.Selection})foreach(var id in new[]{"country_id","area_id","place_id"})Assert.Contains(plan.PhysicalColumns,column=>column.Source.ColumnName==id);Assert.DoesNotContain(plans.List.PhysicalColumns,column=>column.Source.ColumnName=="country_id");
    }
    /// <summary>显示别名不能覆盖已有物理字段，正式生成在输出之前原子拒绝。</summary>
    [Fact]
    public void Display_alias_collision_preserves_existing_output()
    {
        var catalog=CrossTableReadTests.Catalog();catalog.ConfigColumns.Add(new(){Id="26",ConfigTableId="2",ColumnName="place_id_display_text",LogicalType="string"});var boundary=Path.Combine(Path.GetTempPath(),"metarill-cross-display-collision");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);var marker=Path.Combine(directory,"handwritten.txt");File.WriteAllText(marker,"保持手写内容");try{Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,directory,"Example.CrossDisplay"));Assert.Equal("保持手写内容",File.ReadAllText(marker));Assert.Single(Directory.GetFiles(directory,"*",SearchOption.AllDirectories));}finally{Directory.Delete(directory,true);}
    }
}
