using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>候选请求没有 SQL/动态目标入口，编译期固定关系目标和范围。</summary>
public sealed class RelationOptionsContractTests
{
    [Fact]
    public void Dedicated_requests_reject_dynamic_query_fields_and_bound_every_input()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach (var text in new[] { "{\"sql\":\"1=1\"}", "{\"table\":\"secret\"}", "{\"projectId\":\"2\"}", "{\"orderBy\":\"rand()\"}", "{\"optionDetailField\":\"secret\"}" })
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RelationOptionsLegacyRequest>(text, options));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RelationOptionsPageRequest>(text, options));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RelationOptionsSelectedRequest>(text, options));
        }
        foreach (var request in new[] { new RelationOptionsPageRequest { PageSize = 101 }, new() { PageNo = 0 }, new() { PageNo = 1000001 }, new() { Keyword = new string('字', 101) } })
            Assert.Throws<ArgumentException>(request.Validate);
        new RelationOptionsPageRequest { Keyword = "%'_ OR 1=1 --" }.Validate();
        JsonSerializer.Deserialize<RelationOptionsLegacyRequest>("{\"formParameters\":{\"id\":\"7\"},\"parentId\":\"8\"}", options)!.Validate();
        Assert.Equal(new[] { 9007199254740993L }, new RelationOptionsSelectedRequest { SelectedIds = ["9007199254740993", "9007199254740993"] }.ParseIds());
        foreach (var ids in new[] { new List<string> { "1 OR 1=1" }, ["-1"], ["0"], ["9223372036854775808"], Enumerable.Repeat("1", 201).ToList() })
            Assert.Throws<ArgumentException>(() => new RelationOptionsSelectedRequest { SelectedIds = ids }.ParseIds());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detail_options_use_explicit_projection_without_changing_selected_or_filter_contract(bool joined)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        const string request = """{"includeOptionDetail":true}""";
        Assert.True(JsonSerializer.Deserialize<RelationOptionsLegacyRequest>(request, options)!.IncludeOptionDetail);
        Assert.True(JsonSerializer.Deserialize<RelationOptionsPageRequest>(request, options)!.IncludeOptionDetail);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RelationOptionsSelectedRequest>(request, options));
        Assert.Null(ListOptionDetailDefinition.Text("编号", "string", "　"));
        Assert.Equal("编号：9007199254740993", ListOptionDetailDefinition.Text("编号", "int64", 9007199254740993L));

        var catalog = Catalog();
        var field = catalog.ConfigPageColumns.Single(item => item.Id == "2002");
        field.IsEdit = 1;
        field.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        var optionField = joined ? "dictionary_id" : "alias";
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement($$"""{"optionDetailField":"{{optionField}}"}""");
        if (joined)
        {
            foreach (var table in catalog.ConfigTables)
            {
                table.IsRongyu = 0;
                table.YzProjectId = catalog.YzProjectId;
            }
            catalog.ConfigColumns.Add(new()
            {
                Id = "37", ConfigTableId = "3", ColumnName = optionField, Name = "字典", LogicalType = "int64",
                ControlKind = "List", LinkConfigTableId = "1", ControlDetail = """{"tableId":"1","nameField":"name"}""",
                Extra = new() { ["linkConfigPageId"] = JsonSerializer.SerializeToElement("101") }
            });
            catalog.ConfigPageColumns.Add(new() { Id = "3003", ConfigPageId = "301", ConfigColumnId = "37" });
        }

        var model = GenerationModel.Create(catalog, "Example.OptionDetail");
        var tableModel = model.Tables.Single(table => table.Source.Id == "2");
        var page = tableModel.Pages.Single();
        var detail = OriginalUniappDetailRenderer.Render(model, tableModel, page, []);
        var list = OriginalUniappListRenderer.Render(model, tableModel, page);
        Assert.Contains("show-option-detail", detail);
        Assert.Contains("\"includeOptionDetail\":true", detail);
        Assert.DoesNotContain("show-option-detail", list);
        Assert.DoesNotContain("\"includeOptionDetail\":true", list);

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-list-option-detail");
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(root, "generated");
            new CSharpGenerator().Generate(catalog, generated, model.Namespace);
            var service = await File.ReadAllTextAsync(Path.Combine(generated, "Services/RelationSourceService.g.cs"));
            Assert.Contains("request.IncludeOptionDetail", service);
            Assert.Contains(joined ? "DerivedOptionsDetailPlan201_25" : "Detail = entity.Alias", service);
            Assert.Contains(joined ? "dictionary_name" : "entity.Name.Contains(keyword)", service);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            if (joined)
            {
                var serviceType = assembly.GetType("Example.OptionDetail.Generated.Services.RelationSourceService", true)!;
                const BindingFlags fields = BindingFlags.Static | BindingFlags.NonPublic;
                var normalPlan = Assert.IsType<NonRedundantReadPlan>(serviceType.GetField("DerivedOptionsPlan201_25", fields)!.GetValue(null));
                var detailPlan = Assert.IsType<NonRedundantReadPlan>(serviceType.GetField("DerivedOptionsDetailPlan201_25", fields)!.GetValue(null));
                Assert.False(normalPlan.OutputTypes.ContainsKey("dictionary_name"));
                Assert.Equal("string", detailPlan.OutputTypes["dictionary_name"]);
            }
            var option = assembly.GetType("Example.OptionDetail.Generated.VOs.GeneratedOption", true)!;
            var row = Activator.CreateInstance(option, 1L, "原名称", 1L, "原名称")!;
            using var normal = JsonDocument.Parse(JsonSerializer.Serialize(row, options));
            Assert.Equal(new[] { "id", "name", "value", "text" }, normal.RootElement.EnumerateObject().Select(item => item.Name));
            option.GetProperty("OptionDetail")!.SetValue(row, "编号：2");
            using var expanded = JsonDocument.Parse(JsonSerializer.Serialize(row, options));
            Assert.Equal("原名称", expanded.RootElement.GetProperty("name").GetString());
            Assert.Equal("编号：2", expanded.RootElement.GetProperty("optionDetail").GetString());
        }
        finally { await TestDirectoryCleanup.DeleteAsync(root, boundary); }
    }

    /// <summary>表字段辅助展示、页面覆盖和清空通过实际原详情与筛选模板发布。</summary>
    [Theory]
    [InlineData("{}", true, "alias", true)]
    [InlineData("""{"optionDetailField":"name"}""", true, "name", true)]
    [InlineData("""{"optionDetailField":""}""", true, null, false)]
    [InlineData("""{"optionDetailField":null}""", true, null, false)]
    [InlineData("{}", false, "alias", false)]
    public void List_option_detail_publishes_the_inherited_field_and_the_filter_switch(string overlay, bool includeInFilter,
        string? field, bool filterVisible)
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(item => item.Id == "25");
        var detail = System.Text.Json.Nodes.JsonNode.Parse(source.ControlDetail)!.AsObject();
        detail[ListOptionDetailDefinition.Key] = "alias";
        detail[ListOptionDetailDefinition.FilterKey] = includeInFilter;
        source.ControlDetail = detail.ToJsonString();
        var setting = catalog.ConfigPageColumns.Single(item => item.Id == "2002");
        setting.IsEdit = 1;
        setting.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        setting.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay);

        var model = GenerationModel.Create(catalog, "Example.ListOptionDefaults");
        var table = model.Tables.Single(item => item.Source.Id == "2");
        var page = table.Pages.Single();
        var published = Assert.Single(RelationCompilation.ForPage(model, page), relation => relation.SourceColumn.Source.Id == "25");
        Assert.Equal(field, published.OptionDetail?.Column.Source.ColumnName);
        Assert.Equal(field is not null, OriginalUniappDetailRenderer.Render(model, table, page, []).Contains("show-option-detail"));
        var list = OriginalUniappListRenderer.Render(model, table, page);
        Assert.Equal(filterVisible, list.Contains("show-option-detail"));
        Assert.Equal(filterVisible, list.Contains("\"includeOptionDetail\":true"));
    }

    [Fact]
    public void List_option_detail_disables_inheritance_when_the_page_changes_dictionary()
    {
        const string baseline = """{"tableId":9007199254740993,"table":"origin","optionDetailField":"alias","optionDetailInFilter":true}""";
        Assert.Equal(("alias", true), ListOptionDetailDefinition.Resolve(baseline, """{"tableId":"9007199254740993"}"""));
        Assert.Equal(((string?)null, false), ListOptionDetailDefinition.Resolve(baseline, """{"tableId":"9007199254740994","table":"alternate"}"""));
        Assert.Equal(("reference", false), ListOptionDetailDefinition.Resolve(baseline,
            """{"tableId":"9007199254740994","table":"alternate","optionDetailField":"reference"}"""));
    }

    [Fact]
    public void Page_overlay_and_explicit_target_page_compile_without_mutating_the_original_definition()
    {
        var catalog = Catalog(); var column = catalog.ConfigColumns.Single(column => column.Id == "25");
        var saved = column.ControlDetail;
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "25").Extra["controlDetail"] = JsonSerializer.SerializeToElement("{\"nameField\":\"alias\",\"futureOption\":{\"keep\":true}}");
        var generated = Compile(catalog);
        Assert.Contains("entity.Alias.Contains(keyword)", generated); Assert.Contains("session.Select<global::Example.Relation.Generated.Entities.RelationParent>()", generated);
        Assert.Contains("OptionsPage201_25Async", generated);
        Assert.Equal(saved, column.ControlDetail);
        column.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("101");
        Assert.Throws<InvalidOperationException>(() => Compile(catalog));
        column.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("301");
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "25").Extra["controlDetail"] = JsonSerializer.SerializeToElement("{\"whereSql\":\"name like '%foo%'\"}");
        Assert.Contains("OptionsCondition201_25.Apply", Compile(catalog));
    }

    [Fact]
    public void Independent_parent_definitions_compile_while_hidden_name_columns_and_unowned_targets_are_rejected()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.ConfigTableId == "3" && column.ColumnName == "parent_id").LinkConfigTableId = "2";
        var independent = Compile(catalog); Assert.Contains("session.Select<global::Example.Relation.Generated.Entities.RelationSource>()", independent); Assert.Contains("out var targetParentKey", independent);
        catalog = Catalog(); catalog.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == "301" && field.ConfigColumnId == "32");
        Assert.Throws<InvalidOperationException>(() => Compile(catalog));
        catalog = Catalog(); catalog.ConfigColumns.Single(column => column.ConfigTableId == "3" && column.ColumnName == "yz_project_id").ColumnName = "project_unknown";
        Assert.Throws<InvalidOperationException>(() => Compile(catalog));
        catalog = Catalog(); catalog.ConfigColumns.Single(column => column.Id == "25").ControlDetail = "{\"tableId\":\"3\",\"tableId\":\"1\"}";
        Assert.Throws<InvalidOperationException>(() => Compile(catalog));
    }

    /// <summary>页面排序覆盖表级排序，三个实际候选入口使用同一顺序。</summary>
    [Theory]
    [InlineData(0, false, ".OrderByDescending(entity => entity.Id)")]
    [InlineData(0, true, ".OrderByDescending(entity => entity.Alias).OrderBy(entity => entity.Id)")]
    [InlineData(1, false, ".OrderByDescending(entity => entity.Id)")]
    [InlineData(1, true, ".OrderByDescending(entity => entity.Alias).OrderBy(entity => entity.Id)")]
    public void Ordinary_list_preserves_configured_option_order(int storageMode, bool pageOverride, string expectedOrder)
    {
        var catalog = Catalog();
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = storageMode;
        var column = catalog.ConfigColumns.Single(column => column.Id == "25");
        column.ControlDetail = """{"tableId":"3","whereSql":"parent_id=@parentId","nameField":"name","orderBy":"id desc"}""";
        if (pageOverride)
            catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "25").Extra["controlDetail"] =
                JsonSerializer.SerializeToElement("""{"orderBy":"alias desc"}""");

        var service = Compile(catalog);
        Assert.Contains($"query{expectedOrder}.Limit(5001)", service);
        Assert.Contains($"query{expectedOrder}.Page(request.PageNo", service);
        Assert.Contains($"selected.Contains(entity.Id)){expectedOrder}.Limit(200)", service);
    }

    /// <summary>V8 固定读取继承实际绑定的目标排序，字段与页级声明各自保持优先级。</summary>
    [Theory]
    [InlineData("redundant", "missing", false, "name asc,id asc")]
    [InlineData("redundant", "blank", false, "id desc")]
    [InlineData("source", "missing", false, "alias desc,id asc")]
    [InlineData("mixed", "missing", false, "alias desc,id asc")]
    [InlineData("mixed", "blank", false, "alias desc,id asc")]
    [InlineData("mixed", "null", false, "alias desc,id asc")]
    [InlineData("mixed", "missing", true, "name asc,id asc")]
    [InlineData("mixed", "override", false, "name desc,id asc")]
    [InlineData("mixed", "explicit", false, "id desc")]
    [InlineData("mixed", "noTargetOrder", false, "name asc,id asc")]
    [InlineData("source", "blankUnordered", false, "name asc,id asc")]
    [InlineData("mixed", "jsonBound", false, "alias desc,id asc")]
    [InlineData("mixed", "legacyUpper", false, "alias desc,id asc")]
    [InlineData("redundant", "legacyOverrideUpper", false, "name desc,id asc")]
    public void List_uses_the_bound_target_default_order(string mode, string option, bool automaticTarget, string expected)
    {
        var catalog = Catalog();
        if (mode != "redundant")
            catalog.ConfigTables.Single(table => table.Id == (mode == "source" ? "2" : "1")).IsRongyu = 0;
        var column = catalog.ConfigColumns.Single(column => column.Id == "25");
        var target = catalog.ConfigPages.Single(page => page.Id == "301");
        target.OrderBy = option is "noTargetOrder" or "blankUnordered" ? "" : "alias desc";
        column.ControlDetail = option is "blank" or "null" or "explicit" or "override" or "blankUnordered"
            ? """{"tableId":"3","whereSql":"parent_id=@parentId","nameField":"name","orderBy":"id desc"}"""
            : """{"tableId":"3","whereSql":"parent_id=@parentId","nameField":"name"}""";
        if (option == "legacyUpper")
            column.ControlDetail = """{"tableId":"3","whereSql":"parent_id=@parentId","nameField":"name","orderBy":"ALIAS DESC, ID ASC"}""";
        if (automaticTarget)
        {
            column.Extra.Remove("linkConfigPageId");
            target.WhereSql = "yz_project_id=@current_yz_project_id";
        }
        if (option == "jsonBound")
        {
            column.Extra.Remove("linkConfigPageId");
            target.WhereSql = "yz_project_id=@current_yz_project_id";
            column.ControlDetail = """{"tableId":"3","pageId":"301","whereSql":"parent_id=@parentId","nameField":"name"}""";
        }
        if (option is "blank" or "null" or "override" or "blankUnordered" or "legacyOverrideUpper")
        {
            catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == column.Id).Extra["controlDetail"] =
                JsonSerializer.SerializeToElement(option switch
                {
                    "blank" or "blankUnordered" => """{"orderBy":"  "}""",
                    "null" => """{"orderBy":null}""",
                    "legacyOverrideUpper" => """{"orderBy":"NAME DESC"}""",
                    _ => """{"orderBy":"name desc"}"""
                });
        }
        var model = GenerationModel.Create(catalog, "Example.InheritedOrder");
        var page = model.Tables.Single(table => table.Source.Id == "2").Pages.Single();
        var actual = Assert.Single(RelationCompilation.ForPage(model, page));
        var fields = actual.OptionsOrder ?? new[] { (actual.NameColumn, false), (actual.Target.Columns.Single(item => item.IsId), false) };
        Assert.Equal(expected, string.Join(",", fields.Select(item =>
            item.Column.Source.ColumnName + (item.Descending ? " desc" : " asc"))));
        var code = Compile(catalog);
        var order = string.Concat(fields.Select(item =>
            $".{(item.Descending ? "OrderByDescending" : "OrderBy")}(entity => entity.{item.Column.Property})"));
        Assert.Contains($"query{order}.Limit(5001)", code);
        Assert.Contains($"query{order}.Page(request.PageNo", code);
        Assert.Contains($"selected.Contains(entity.Id)){order}.Limit(200)", code);
    }

    /// <summary>配置只可引用目标表中实际存在的列，不能在生成候选 SQL 时解释任意表达式。</summary>
    [Theory]
    [InlineData("RAND()")]
    [InlineData("missing_column desc")]
    public void Ordinary_list_rejects_unsupported_option_order(string orderBy)
    {
        var catalog = Catalog();
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "25").Extra["controlDetail"] =
            JsonSerializer.SerializeToElement(JsonSerializer.Serialize(new { orderBy }));

        Assert.Throws<InvalidOperationException>(() => Compile(catalog));
    }

    /// <summary>从真实元数据模型编译源页关系，不通过测试替身拼接范围。</summary>
    private static string Compile(MetadataCatalog catalog)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-relation-contract"); var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try { new CSharpGenerator().Generate(catalog, output, "Example.Relation"); return File.ReadAllText(Path.Combine(output, "Services/RelationSourceService.g.cs")); }
        finally { if (Directory.Exists(output)) Directory.Delete(output, true); }
    }

    /// <summary>三表共用同一真实父定义，目标页与控件各自声明父范围。</summary>
    internal static MetadataCatalog Catalog(string prefix = "relation")
    {
        var catalog = new MetadataCatalog { YzProjectId = "9007199254740993" };
        foreach (var (id, suffix) in new[] { ("1", "parent"), ("2", "source"), ("3", "target") })
        {
            catalog.ConfigTables.Add(new() { Id = id, TableName = prefix + "_" + suffix });
            var start = int.Parse(id) * 10;
            catalog.ConfigColumns.AddRange([new() { Id = (start + 1).ToString(), ConfigTableId = id, ColumnName = "id", LogicalType = "int64", IsDbNotNull = 1 },
                new() { Id = (start + 2).ToString(), ConfigTableId = id, ColumnName = "name", LogicalType = "string" },
                new() { Id = (start + 3).ToString(), ConfigTableId = id, ColumnName = "yz_project_id", LogicalType = "int64" },
                new() { Id = (start + 4).ToString(), ConfigTableId = id, ColumnName = "delete_no", LogicalType = "datetime" }]);
            if (id != "1") catalog.ConfigColumns.Add(new() { Id = id + "6", ConfigTableId = id, ColumnName = "parent_id", LogicalType = "int64", LinkConfigTableId = "1" });
            var page = new PageMetadata { Id = id + "01", ConfigTableId = id, WhereSql = "yz_project_id=@current_yz_project_id" + (id == "1" ? "" : " AND parent_id=@parentId") };
            catalog.ConfigPages.Add(page);
            catalog.ConfigPageColumns.Add(new() { Id = id + "001", ConfigPageId = page.Id, ConfigColumnId = (start + 2).ToString() });
        }
        catalog.ConfigColumns.Add(new() { Id = "35", ConfigTableId = "3", ColumnName = "alias", LogicalType = "string" });
        catalog.ConfigPageColumns.Add(new() { Id = "3002", ConfigPageId = "301", ConfigColumnId = "35" });
        catalog.ConfigColumns.Add(new() { Id = "25", ConfigTableId = "2", ColumnName = "target_id", LogicalType = "int64", LinkConfigTableId = "3", ControlKind = "List",
            ControlDetail = "{\"tableId\":\"3\",\"whereSql\":\"parent_id=@parentId\",\"nameField\":\"name\",\"futureOption\":{\"keep\":true}}", Extra = new() { ["linkConfigPageId"] = JsonSerializer.SerializeToElement("301") } });
        catalog.ConfigPageColumns.Add(new() { Id = "2002", ConfigPageId = "201", ConfigColumnId = "25" });
        return catalog;
    }
}
