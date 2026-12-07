using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Runtime.Metadata;
using Xunit;

namespace Metarill.Metadata.Tests;

/// <summary>精确结构扫描不推断 SQL，覆盖和越界目标不能制造虚假引用。</summary>
public sealed class ConfigurationReferenceRulesTests
{
    [Fact]
    public void List_and_select_page_merge_mapping_overrides_without_returning_raw_configuration()
    {
        var catalog = Catalog(); var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "List"; source.ControlDetail = "{\"tableId\":\"1\",\"nameField\":\"title\",\"whereSql\":\"SQL_PRIVATE_SENTINEL\"}";
        var field = catalog.ConfigPageColumns.Single(); field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("{\"whereSql\":\"PAGE_PRIVATE_SENTINEL\"}");
        var result = ConfigurationReferenceRules.Build(catalog, "11");
        Assert.Contains(result.Controls, reference => reference.ColumnId == "21" && reference.SourceType == "column" && reference.ReferencePath == "nameField");
        Assert.Contains(result.Controls, reference => reference.PageColumnId == "31" && reference.SourceType == "pageColumn" && reference.ReferencePath == "nameField");
        var serialized = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("SQL_PRIVATE_SENTINEL", serialized); Assert.DoesNotContain("PAGE_PRIVATE_SENTINEL", serialized);
        source.ControlKind = "MultiSelectPage"; source.ControlDetail = "{\"pageId\":\"100\",\"nameField\":\"title\"}";
        Assert.Equal(2, ConfigurationReferenceRules.Build(catalog, "11").Controls.Count);
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("{\"nameField\":\"other\"}");
        Assert.Single(ConfigurationReferenceRules.Build(catalog, "11").Controls);
    }

    [Fact]
    public void Explicit_foreign_targets_never_fall_back_to_a_same_named_current_project_table()
    {
        var catalog = Catalog(); var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "List"; source.ControlDetail = "{\"tableId\":\"999\",\"table\":\"target_table\",\"nameField\":\"title\"}";
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);
        source.ControlKind = "SelectPage"; source.ControlDetail = "{\"pageId\":\"999\",\"nameField\":\"title\"}";
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);
        Assert.True(Assert.Throws<FieldWorkbenchAccessException>(() => ConfigurationReferenceRules.Build(catalog, "999")).FieldMissing);
    }

    /// <summary>明确的下拉表名、表标识和页面都应指向同一活动表。</summary>
    [Theory]
    [InlineData("""{"tableId":"1","pageId":"200","nameField":"title"}""")]
    [InlineData("""{"tableId":"1","pageId":"999","nameField":"title"}""")]
    [InlineData("""{"tableId":"1","table":"source_table","nameField":"title"}""")]
    public void List_references_require_consistent_table_and_page_declarations(string detail)
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "List";
        source.ControlDetail = detail;

        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);

        source.ControlDetail = """{"tableId":"1","table":"target_table","pageId":"100","nameField":"title"}""";
        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"pageId":"200"}""");
        Assert.Equal("column", Assert.Single(ConfigurationReferenceRules.Build(catalog, "11").Controls).SourceType);
    }

    /// <summary>页面显式清空与缺省覆盖不同，清空后按实际保留的原绑定定位。</summary>
    [Theory]
    [InlineData("""{"pageId":null}""")]
    [InlineData("""{"pageId":""}""")]
    public void List_references_apply_explicit_page_clear_before_legacy_target(string overlay)
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "List";
        source.ControlDetail = """{"pageId":"999","nameField":"title"}""";
        source.Extra["joinTable"] = JsonSerializer.SerializeToElement("target_table");
        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("{}");
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);

        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(overlay);
        Assert.Equal("31", Assert.Single(ConfigurationReferenceRules.Build(catalog, "11").Controls).PageColumnId);

        source.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("200");
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);
    }

    /// <summary>选择候选使用旧关联页时，同一有效名称也必须出现在引用查询中。</summary>
    [Theory]
    [InlineData("SelectPage")]
    [InlineData("MultiSelectPage")]
    public void Selection_references_use_legacy_linked_page_and_validate_explicit_targets(string kind)
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = kind;
        source.ControlDetail = """{"nameField":"title"}""";
        source.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("100");
        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"nameField":" "}""");

        Assert.Equal(new[] { "column", "pageColumn" }, ConfigurationReferenceRules.Build(catalog, "11").Controls.Select(item => item.SourceType));
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"pageId":"999"}""");
        Assert.Equal("column", Assert.Single(ConfigurationReferenceRules.Build(catalog, "11").Controls).SourceType);
        source.LinkConfigTableId = "2";
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);
    }

    /// <summary>原复选名称和主键使用实际有效候选映射，页面可用同一目标的简称。</summary>
    [Fact]
    public void Database_checkbox_references_follow_the_effective_name_without_retargeting()
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ColumnName = "target_table_ids";
        source.ControlKind = "MultiCheckBoxDatabase";
        source.ControlDetail = """{"pageId":"100","nameField":"title","whereSql":"PRIVATE_FILTER_SENTINEL"}""";
        catalog.ConfigColumns.Add(new() { Id = "12", ConfigTableId = "1", ColumnName = "short_name", YzProjectId = "1" });
        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"nameField":"short_name"}""");

        var original = ConfigurationReferenceRules.Build(catalog, "11");
        Assert.Equal("column", Assert.Single(original.Controls).SourceType);
        Assert.DoesNotContain("PRIVATE_FILTER_SENTINEL", JsonSerializer.Serialize(original));
        Assert.Equal("31", Assert.Single(ConfigurationReferenceRules.Build(catalog, "12").Controls).PageColumnId);
        Assert.All(ConfigurationReferenceRules.Build(catalog, "10").Controls, item => Assert.Equal("idField", item.ReferencePath));
        Assert.Equal(2, ConfigurationReferenceRules.Build(catalog, "10").Controls.Count);

        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"pageId":"200","nameField":"short_name"}""");
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "12").Controls);
        Assert.Equal("column", Assert.Single(ConfigurationReferenceRules.Build(catalog, "10").Controls).SourceType);
    }

    /// <summary>复选旧字面值和四段配置沿生成器的同一目标绑定及默认名称。</summary>
    [Theory]
    [InlineData("target_table", "name")]
    [InlineData("原标题;原值;active=1;id DESC", "name")]
    [InlineData("target_table", "Name")]
    public void Database_checkbox_legacy_target_references_keep_default_name(string detail, string actualName)
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.Id == "11").ColumnName = actualName;
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "MultiCheckBoxDatabase";
        source.ColumnName = "target_table_ids";
        source.ControlDetail = detail;
        var references = ConfigurationReferenceRules.Build(catalog, "11").Controls;
        Assert.Equal(new[] { "column", "pageColumn" }, references.Select(item => item.SourceType));
        Assert.All(references, item => Assert.Equal("nameField", item.ReferencePath));
    }

    /// <summary>名称可正常编译时，引用查询还须报告实际使用该名称的联接字段。</summary>
    [Theory]
    [InlineData("", "target_table")]
    [InlineData("target_table", "selected")]
    [InlineData("旧标题;旧值;;id DESC", "target_table")]
    [InlineData("""{"orderBy":"id DESC"}""", "target_table")]
    [InlineData("""{"tableId":"1","table":"target_table"}""", "selected")]
    [InlineData("""{"pageId":"100"}""", "selected")]
    public void Database_checkbox_join_references_follow_the_configured_dictionary(string detail, string stem)
    {
        var catalog = Catalog();
        foreach (var key in catalog.ConfigColumns.Where(column => column.ColumnName == "id"))
            key.IsDbNotNull = 1;
        foreach (var table in catalog.ConfigTables)
        {
            table.IsRongyu = 0;
            catalog.ConfigColumns.AddRange([
                new() { Id = table.Id + "98", ConfigTableId = table.Id, ColumnName = "yz_project_id", LogicalType = "int64", YzProjectId = "1" },
                new() { Id = table.Id + "99", ConfigTableId = table.Id, ColumnName = "delete_no", LogicalType = "datetime", YzProjectId = "1" }
            ]);
        }

        var label = catalog.ConfigColumns.Single(column => column.Id == "11");
        label.ColumnName = "name";
        label.LogicalType = "string";
        var relation = catalog.ConfigColumns.Single(column => column.Id == "21");
        relation.ColumnName = stem + "_ids";
        relation.LogicalType = "string";
        relation.ControlKind = "MultiCheckBoxDatabase";
        relation.ControlDetail = detail;
        var joined = new ColumnMetadata
        {
            Id = "22", ConfigTableId = "2", ColumnName = stem + "_names", LogicalType = "string", YzProjectId = "1",
            Extra = new()
            {
                ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                ["columnFullName"] = JsonSerializer.SerializeToElement(stem + ".name")
            }
        };
        catalog.ConfigColumns.Add(joined);
        NonRedundantReads.RequireJoinProjection(catalog, catalog.ConfigTables.Single(table => table.Id == "2"), joined);

        var reference = Assert.Single(ConfigurationReferenceRules.Build(catalog, "11").Controls, item => item.ColumnId == joined.Id);
        Assert.Equal("columnFullName", reference.ReferencePath);
        Assert.Equal("name", reference.ReferencedField);

        var tables = catalog.ConfigTables.ToDictionary(table => table.Id);
        var pages = catalog.ConfigPages.ToDictionary(page => page.Id);
        Assert.Contains(joined.Id, Consumers(ConfigurationRelationReferenceKind.Column, relation.Id));
        Assert.Contains(joined.Id, Consumers(ConfigurationRelationReferenceKind.Table, label.ConfigTableId));
        if (detail.Contains("pageId", StringComparison.Ordinal))
            Assert.Contains(joined.Id, Consumers(ConfigurationRelationReferenceKind.Page, "100"));

        // 显式坏标识不可回退到同名表，损坏的其它配置也不能中断引用查询。
        relation.ControlDetail = """{"tableId":"999","table":"target_table"}""";
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);
        relation.ControlDetail = """{"table":"target_table","nameField":"password"}""";
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);

        IReadOnlySet<string> Consumers(ConfigurationRelationReferenceKind kind, string id) =>
            ConfigurationReferenceRules.FindRelationConsumers(catalog.ConfigColumns, tables, pages, new(kind, id));
    }

    /// <summary>同一前缀下原单值名称与数组名称仍应引用各自的字典及物理关系字段。</summary>
    [Theory]
    [InlineData("MultiCheckBoxDatabase", "selected.name")]
    [InlineData("MultiCheckBoxDatabase", "selected_ids.name")]
    [InlineData("MultiSelectPage", "selected.name")]
    [InlineData("MultiSelectPage", "selected_ids.name")]
    [InlineData("MultiCheckBoxDatabase", "selected.name", "selected.name")]
    [InlineData("MultiSelectPage", "selected.name", "selected.name")]
    public void Single_and_array_joins_with_the_same_prefix_keep_distinct_dependencies(string kind, string arrayPath,
        string scalarPath = "selected_id.name")
    {
        var catalog = Catalog();
        catalog.ConfigTables.Add(new() { Id = "3", TableName = "single_dictionary", YzProjectId = "1" });
        catalog.ConfigColumns.Add(new() { Id = "30", ConfigTableId = "3", ColumnName = "id", LogicalType = "int64", YzProjectId = "1" });
        catalog.ConfigColumns.Add(new() { Id = "31", ConfigTableId = "3", ColumnName = "name", LogicalType = "int64", YzProjectId = "1" });
        foreach (var key in catalog.ConfigColumns.Where(column => column.ColumnName == "id"))
            key.IsDbNotNull = 1;
        foreach (var table in catalog.ConfigTables)
        {
            table.IsRongyu = 0;
            catalog.ConfigColumns.AddRange([
                new() { Id = table.Id + "98", ConfigTableId = table.Id, ColumnName = "yz_project_id", LogicalType = "int64", YzProjectId = "1" },
                new() { Id = table.Id + "99", ConfigTableId = table.Id, ColumnName = "delete_no", LogicalType = "datetime", YzProjectId = "1" }
            ]);
        }

        var arrayLabel = catalog.ConfigColumns.Single(column => column.Id == "11");
        arrayLabel.ColumnName = "name";
        var multiple = catalog.ConfigColumns.Single(column => column.Id == "21");
        multiple.ColumnName = "selected_ids";
        multiple.ControlKind = kind;
        multiple.ControlDetail = kind == "MultiCheckBoxDatabase"
            ? "target_table" : """{"pageId":"100","tableId":"1"}""";
        if (kind == "MultiSelectPage")
            catalog.ConfigPages.Single(page => page.Id == "100").Extra["type"] = JsonSerializer.SerializeToElement(2);
        catalog.ConfigColumns.Add(new()
        {
            Id = "23", ConfigTableId = "2", ColumnName = "selected_id", LogicalType = "int64", YzProjectId = "1",
            ControlKind = "List", LinkConfigTableId = "3"
        });
        catalog.ConfigColumns.Add(Joined("24", "selected_name", scalarPath, "int64"));
        catalog.ConfigColumns.Add(Joined("25", "selected_names", arrayPath, "string"));

        var read = NonRedundantReads.Compile(catalog, "2", ["selected_name", "selected_names"]);
        read.RequireScalarLabelOrigin("selected_name");
        Assert.Equal("int64", read.OutputTypes["selected_name"]);
        Assert.Equal("string", read.OutputTypes["selected_names"]);
        Assert.Equal(new[] { "25" }, JoinReferences("11"));
        Assert.Equal(new[] { "25" }, JoinReferences("21"));
        Assert.Equal(new[] { "24" }, JoinReferences("31"));
        Assert.Equal(new[] { "24" }, JoinReferences("23"));

        string[] JoinReferences(string id) => ConfigurationReferenceRules.Build(catalog, id).Controls
            .Where(reference => reference.ReferencePath == "columnFullName").Select(reference => reference.ColumnId).ToArray();

        static ColumnMetadata Joined(string id, string column, string path, string type) => new()
        {
            Id = id, ConfigTableId = "2", ColumnName = column, LogicalType = type, YzProjectId = "1",
            Extra = new()
            {
                ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                ["columnFullName"] = JsonSerializer.SerializeToElement(path)
            }
        };
    }

    /// <summary>跨表级联每层省略的 ID 和名称字段沿生成器默认值定位。</summary>
    [Fact]
    public void Cross_table_references_include_default_id_and_name_mappings()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.Id == "11").ColumnName = "name";
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "CascadeTree";
        source.ControlDetail = """{"levels":[{"table":"target_table"},{"table":"source_table","columnPrefix":"relation","parentField":"target_id"}]}""";
        var id = ConfigurationReferenceRules.Build(catalog, "10").Controls;
        var name = ConfigurationReferenceRules.Build(catalog, "11").Controls;
        Assert.Equal(2, id.Count);
        Assert.Equal(2, name.Count);
        Assert.All(id, item => Assert.Equal("levels[0].idField", item.ReferencePath));
        Assert.All(name, item => Assert.Equal("levels[0].nameField", item.ReferencePath));
    }

    /// <summary>原候选引用表单值时，定位表级条件和有效页面覆盖，忽略字面文本及其它表名槽。</summary>
    [Theory]
    [InlineData("List")]
    [InlineData("SelectPage")]
    [InlineData("MultiSelectPage")]
    [InlineData("MultiCheckBoxDatabase")]
    public void Candidate_form_inputs_report_the_actual_column_and_page_condition(string kind)
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = kind;
        if (kind == "MultiCheckBoxDatabase") source.ColumnName = "target_table_ids";
        source.ControlDetail = """{"pageId":"100","nameField":"title","whereSql":"title=@formParameters.sourceTable.formChoice AND title<>'PRIVATE_SENTINEL @formParameters.literalKey'"}""";
        catalog.ConfigColumns.AddRange([
            new() { Id = "22", ConfigTableId = "2", ColumnName = "form_choice", YzProjectId = "1" },
            new() { Id = "23", ConfigTableId = "2", ColumnName = "alternate_key", YzProjectId = "1" },
            new() { Id = "24", ConfigTableId = "2", ColumnName = "literal_key", YzProjectId = "1" }
        ]);

        var original = ConfigurationReferenceRules.Build(catalog, "22");
        Assert.Equal(new[] { "column", "pageColumn" }, original.Controls.Select(item => item.SourceType));
        Assert.All(original.Controls, item => Assert.Equal("whereSql.formParameters", item.ReferencePath));
        Assert.DoesNotContain("PRIVATE_SENTINEL", JsonSerializer.Serialize(original));
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "24").Controls);

        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"whereSql":"title=@formParameters.alternateKey"}""");
        Assert.Equal("column", Assert.Single(ConfigurationReferenceRules.Build(catalog, "22").Controls).SourceType);
        Assert.Equal("31", Assert.Single(ConfigurationReferenceRules.Build(catalog, "23").Controls).PageColumnId);
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"whereSql":"title=@formParameters.otherTable.alternateKey"}""");
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "23").Controls);
    }

    /// <summary>固定下拉页显式留空清除本页条件，原普通下拉继续继承表级条件。</summary>
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void List_form_references_follow_explicit_empty_candidate_conditions(bool fixedQuery, int expectedReferences)
    {
        var catalog = Catalog();
        if (fixedQuery) catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 0;
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "List";
        source.ControlDetail = """{"pageId":"100","nameField":"title","whereSql":"title=@formParameters.formChoice"}""";
        catalog.ConfigColumns.Add(new() { Id = "22", ConfigTableId = "2", ColumnName = "form_choice", YzProjectId = "1" });
        catalog.ConfigPageColumns.Single().Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"whereSql":null}""");

        Assert.Equal(expectedReferences, ConfigurationReferenceRules.Build(catalog, "22").Controls.Count);
    }

    /// <summary>候选筛选和排序可使用未显示的字典列，定位结果沿实际表级与页级条件。</summary>
    [Theory]
    [InlineData("List", 0)]
    [InlineData("SelectPage", 1)]
    [InlineData("MultiSelectPage", 2)]
    [InlineData("MultiCheckBoxDatabase", 0)]
    [InlineData("List", 0, true)]
    public void Candidate_conditions_and_order_report_effective_dictionary_references(string kind, int pageType, bool legacyOrderCase = false)
    {
        var catalog = Catalog();
        catalog.ConfigPages.Single(page => page.Id == "100").Extra["type"] = JsonSerializer.SerializeToElement(pageType);
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = kind;
        if (kind == "MultiCheckBoxDatabase") source.ColumnName = "target_table_ids";
        source.ControlDetail = """{"pageId":"100","nameField":"title","whereSql":"status_flag=1 AND title<>'PRIVATE_SENTINEL alternate_status'","orderBy":"displayRank DESC"}""";
        catalog.ConfigColumns.AddRange([
            new() { Id = "12", ConfigTableId = "1", ColumnName = "status_flag", LogicalType = "int32", YzProjectId = "1" },
            new() { Id = "13", ConfigTableId = "1", ColumnName = "display_rank", LogicalType = "int32", YzProjectId = "1" },
            new() { Id = "14", ConfigTableId = "1", ColumnName = "alternate_status", LogicalType = "int32", YzProjectId = "1" },
            new() { Id = "15", ConfigTableId = "1", ColumnName = "alternate_rank", LogicalType = "int32", YzProjectId = "1" }
        ]);

        if (legacyOrderCase)
            source.ControlDetail = source.ControlDetail.Replace("displayRank", "DISPLAY_RANK", StringComparison.Ordinal);

        var condition = ConfigurationReferenceRules.Build(catalog, "12");
        var order = ConfigurationReferenceRules.Build(catalog, "13");
        Assert.Equal(new[] { "column", "pageColumn" }, condition.Controls.Select(item => item.SourceType));
        Assert.Equal(new[] { "column", "pageColumn" }, order.Controls.Select(item => item.SourceType));
        Assert.All(condition.Controls, item => Assert.Equal("whereSql", item.ReferencePath));
        Assert.All(order.Controls, item => Assert.Equal("orderBy", item.ReferencePath));
        Assert.DoesNotContain("PRIVATE_SENTINEL", JsonSerializer.Serialize(condition));
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "14").Controls);

        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(legacyOrderCase
            ? """{"whereSql":"alternate_status=1","orderBy":"ALTERNATE_RANK ASC"}"""
            : """{"whereSql":"alternate_status=1","orderBy":"alternateRank ASC"}""");
        Assert.Equal("column", Assert.Single(ConfigurationReferenceRules.Build(catalog, "12").Controls).SourceType);
        Assert.Equal("column", Assert.Single(ConfigurationReferenceRules.Build(catalog, "13").Controls).SourceType);
        Assert.Equal("31", Assert.Single(ConfigurationReferenceRules.Build(catalog, "14").Controls).PageColumnId);
        Assert.Equal("31", Assert.Single(ConfigurationReferenceRules.Build(catalog, "15").Controls).PageColumnId);

        if (pageType == 0) return;
        catalog.ConfigPages.Single(page => page.Id == "100").Extra["type"] = JsonSerializer.SerializeToElement(0);
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "14").Controls);
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "15").Controls);
    }

    /// <summary>固定下拉清空页面条件和排序，普通下拉只继承原表级条件。</summary>
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public void List_dictionary_references_follow_page_condition_and_sort_clearing(bool fixedQuery, int conditionCount)
    {
        var catalog = Catalog();
        if (fixedQuery) catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 0;
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "List";
        source.ControlDetail = """{"pageId":"100","nameField":"title","whereSql":"status_flag=1","orderBy":"statusFlag DESC"}""";
        catalog.ConfigColumns.Add(new() { Id = "12", ConfigTableId = "1", ColumnName = "status_flag", LogicalType = "int32", YzProjectId = "1" });
        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("""{"whereSql":null,"orderBy":null}""");

        var references = ConfigurationReferenceRules.Build(catalog, "12").Controls;
        Assert.Equal(conditionCount, references.Count(item => item.ReferencePath == "whereSql"));
        Assert.Equal("column", Assert.Single(references, item => item.ReferencePath == "orderBy").SourceType);
    }

    /// <summary>旧声明同时参与List名称和单层联接引用。显式失效页继续保持不可推断。</summary>
    [Theory]
    [InlineData("joinTable")]
    [InlineData("stem")]
    [InlineData("linkedPage")]
    public void Legacy_list_targets_appear_in_field_and_join_references(string mode)
    {
        var catalog = Catalog();
        var foreign = catalog.ConfigColumns.Single(column => column.Id == "21");
        foreign.ControlKind = "List";
        foreign.ControlDetail = """{"tableId":"","table":"","nameField":"title"}""";
        if (mode == "joinTable")
            foreign.Extra["joinTable"] = JsonSerializer.SerializeToElement("target_table");
        else if (mode == "stem")
            foreign.ColumnName = "target_table_id";
        else
            foreign.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("100");
        var joined = new ColumnMetadata { Id = "22", ConfigTableId = "2", ColumnName = "copied_title", YzProjectId = "1" };
        joined.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
        joined.Extra["columnFullName"] = JsonSerializer.SerializeToElement(foreign.ColumnName[..^3] + ".title");
        catalog.ConfigColumns.Add(joined);

        var result = ConfigurationReferenceRules.Build(catalog, "11");
        Assert.Contains(result.Controls, item => item.SourceType == "column" && item.ReferencePath == "nameField");
        Assert.Contains(result.Controls, item => item.SourceType == "pageColumn" && item.ReferencePath == "nameField");
        Assert.Contains(result.Controls, item => item.ColumnId == "22" && item.ReferencePath == "columnFullName");

        foreign.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("999");
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);
    }

    [Fact]
    public void Cascade_page_override_replaces_the_entire_base_definition_and_masks_parse_errors()
    {
        var catalog = Catalog(); var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "CascadeTree"; source.ControlDetail = "MALFORMED_PRIVATE_SENTINEL";
        var field = catalog.ConfigPageColumns.Single(); field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("{\"sourceMode\":\"selfTree\",\"selfTree\":{\"table\":\"target_table\",\"nameField\":\"title\",\"parentField\":\"parent_id\"}}");
        var result = ConfigurationReferenceRules.Build(catalog, "11");
        var reference = Assert.Single(result.Controls); Assert.Equal("pageColumn", reference.SourceType); Assert.Equal("selfTree.nameField", reference.ReferencePath);
        Assert.Contains(result.Coverage, message => message.Contains("字段 21", StringComparison.Ordinal));
        Assert.DoesNotContain("MALFORMED_PRIVATE_SENTINEL", JsonSerializer.Serialize(result));
        source.ControlDetail = "{\"sourceMode\":\"crossTable\",\"levels\":[{\"table\":\"target_table\",\"idField\":\"id\",\"nameField\":\"title\"}]}";
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("{\"sourceMode\":\"crossTable\",\"levels\":[{\"table\":\"source_table\",\"nameField\":\"relation_id\"}]}");
        Assert.Equal("column", Assert.Single(ConfigurationReferenceRules.Build(catalog, "11").Controls).SourceType);
    }

    /// <summary>自树排序跟随有效覆盖，排序字段与显示列分开定位。</summary>
    [Fact]
    public void Self_tree_sort_references_follow_the_effective_page_definition()
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "CascadeTree";
        source.LogicalType = "int64";
        source.ControlDetail = """{"sourceMode":"selfTree","selfTree":{"table":"target_table","nameField":"title","parentField":"parent_id","orderBy":"display_rank DESC"}}""";
        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(
            """{"sourceMode":"selfTree","selfTree":{"table":"target_table","nameField":"title","parentField":"parent_id","orderBy":"alternateRank ASC"}}""");
        catalog.ConfigColumns.AddRange([
            new() { Id = "12", ConfigTableId = "1", ColumnName = "display_rank", LogicalType = "int32", YzProjectId = "1" },
            new() { Id = "13", ConfigTableId = "1", ColumnName = "alternate_rank", LogicalType = "int32", YzProjectId = "1" },
            new() { Id = "14", ConfigTableId = "1", ColumnName = "parent_id", LogicalType = "int64", YzProjectId = "1" }
        ]);

        var baseline = Assert.Single(ConfigurationReferenceRules.Build(catalog, "12").Controls);
        Assert.Equal("selfTree.orderBy", baseline.ReferencePath);
        Assert.Equal("column", baseline.SourceType);
        var overridden = Assert.Single(ConfigurationReferenceRules.Build(catalog, "13").Controls);
        Assert.Equal("selfTree.orderBy", overridden.ReferencePath);
        Assert.Equal("31", overridden.PageColumnId);
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement("");
        Assert.Equal(new[] { "column", "pageColumn" },
            ConfigurationReferenceRules.Build(catalog, "12").Controls.Select(item => item.SourceType));
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "13").Controls);
    }

    /// <summary>同一字典参与多个层位时保留层号，拒绝异表同名列及无效排序表达式。</summary>
    [Fact]
    public void Cross_table_sort_references_keep_the_dictionary_scope_and_level()
    {
        var catalog = Catalog();
        var source = catalog.ConfigColumns.Single(column => column.Id == "21");
        source.ControlKind = "CascadeTree";
        source.LogicalType = "int64";
        source.ControlDetail = """
            {"sourceMode":"crossTable","levels":[
              {"key":"first","columnPrefix":"root","table":"target_table","nameField":"title","orderBy":"display_rank DESC"},
              {"key":"second","columnPrefix":"relation","table":"target_table","nameField":"title","parentField":"parent_id","orderBy":"displayRank ASC"}]}
            """;
        var field = catalog.ConfigPageColumns.Single();
        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(
            """
            {"sourceMode":"crossTable","levels":[
              {"columnPrefix":"root","table":"source_table","nameField":"relation_id","orderBy":"display_rank ASC"},
              {"columnPrefix":"relation","table":"target_table","nameField":"title","parentField":"parent_id"}]}
            """);
        catalog.ConfigColumns.AddRange([
            new() { Id = "12", ConfigTableId = "1", ColumnName = "display_rank", LogicalType = "int32", YzProjectId = "1" },
            new() { Id = "13", ConfigTableId = "1", ColumnName = "parent_id", LogicalType = "int64", YzProjectId = "1" },
            new() { Id = "22", ConfigTableId = "2", ColumnName = "display_rank", LogicalType = "int32", YzProjectId = "1" }
        ]);

        var result = ConfigurationReferenceRules.Build(catalog, "12");
        Assert.Equal(new[] { "levels[0].orderBy", "levels[1].orderBy" }, result.Controls.Select(item => item.ReferencePath));
        Assert.All(result.Controls, item => Assert.Equal("column", item.SourceType));
        var overridden = Assert.Single(ConfigurationReferenceRules.Build(catalog, "22").Controls);
        Assert.Equal("levels[0].orderBy", overridden.ReferencePath);
        Assert.Equal("31", overridden.PageColumnId);

        field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(
            """{"sourceMode":"selfTree","selfTree":{"table":"source_table","parentField":"relation_id","orderBy":"display_rank,PRIVATE_INVALID(1)"}}""");
        var invalid = ConfigurationReferenceRules.Build(catalog, "22");
        Assert.Empty(invalid.Controls);
        Assert.DoesNotContain("PRIVATE_INVALID", JsonSerializer.Serialize(invalid));
    }

    [Fact]
    public void Direct_pages_indexes_and_single_join_mappings_preserve_precise_identifiers()
    {
        var catalog = Catalog();
        catalog.ConfigPageColumns.Add(new() { Id = "32", ConfigPageId = "100", ConfigColumnId = "11", Name = "目标字段", YzProjectId = "1" });
        catalog.ConfigIndexes = [JsonSerializer.SerializeToElement(new { id = "41", configTableId = "1", indexName = "yzp_idx_title", isEnabled = 1, yzProjectId = "1" })];
        catalog.ConfigIndexColumns = [JsonSerializer.SerializeToElement(new { id = "42", configIndexId = "41", configColumnId = "11", columnName = "title", sortNo = 10, sortDirection = "ASC", yzProjectId = "1" }),
            JsonSerializer.SerializeToElement(new { id = "43", configIndexId = "41", configColumnId = "999", columnName = "title", sortNo = 20, yzProjectId = "1" })];
        var relation = catalog.ConfigColumns.Single(column => column.Id == "21"); relation.LinkConfigTableId = "1";
        var joined = new ColumnMetadata { Id = "22", ConfigTableId = "2", ColumnName = "relation_title", YzProjectId = "1" };
        joined.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1); joined.Extra["columnFullName"] = JsonSerializer.SerializeToElement("relation.title"); catalog.ConfigColumns.Add(joined);
        var result = ConfigurationReferenceRules.Build(catalog, "11");
        Assert.Equal("32", Assert.Single(result.Pages).PageColumnId); Assert.Equal("42", Assert.Single(result.Indexes).IndexColumnId);
        Assert.Equal("columnFullName", Assert.Single(result.Controls).ReferencePath);
        joined.Extra["columnFullName"] = JsonSerializer.SerializeToElement("relation.deep.title");
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);
        catalog.ConfigTables.Single(table => table.Id == "1").YzProjectId = "2";
        Assert.False(Assert.Throws<FieldWorkbenchAccessException>(() => ConfigurationReferenceRules.Build(catalog, "11")).FieldMissing);
    }

    /// <summary>多级联接报告实际中间外键和末端字段，也能经过已经保存的联接别名。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Multi_level_join_references_follow_persisted_keys_and_target_pages(bool throughAlias)
    {
        var catalog = Catalog();
        catalog.ConfigTables.Add(new() { Id = "3", TableName = "middle_table", YzProjectId = "1" });
        catalog.ConfigColumns.Single(column => column.Id == "21").LinkConfigTableId = "3";
        var middle = new ColumnMetadata { Id = "32", ConfigTableId = "3", ColumnName = "location_id", YzProjectId = "1" };
        middle.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("100");
        var joined = new ColumnMetadata { Id = "22", ConfigTableId = "2", ColumnName = "copied_title", YzProjectId = "1" };
        joined.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
        joined.Extra["columnFullName"] = JsonSerializer.SerializeToElement(throughAlias ? "relation.location_title" : "relation.location.title");
        catalog.ConfigColumns.AddRange([middle, joined]);
        if (throughAlias)
        {
            var alias = new ColumnMetadata { Id = "33", ConfigTableId = "3", ColumnName = "location_title", YzProjectId = "1" };
            alias.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
            alias.Extra["columnFullName"] = JsonSerializer.SerializeToElement("location.title");
            catalog.ConfigColumns.Add(alias);
        }
        foreach (var id in new[] { "21", "32", "11" })
        {
            var result = ConfigurationReferenceRules.Build(catalog, id);
            var reference = Assert.Single(result.Controls, item => item.ColumnId == "22");
            Assert.Equal("columnFullName", reference.ReferencePath);
            Assert.Equal(result.ColumnName, reference.ReferencedField);
        }

        // 同名前缀存在也不能替代明确登记但已失效的关联页。
        catalog.ConfigTables.Single(table => table.Id == "1").TableName = "location";
        middle.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("999");
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "11").Controls);
    }

    /// <summary>只包含明确结构定义，名字相似的字段或原文 SQL 都不能成为命中。</summary>
    private static MetadataCatalog Catalog() => new()
    {
        YzProjectId = "1",
        ConfigTables = [new() { Id = "1", TableName = "target_table", YzProjectId = "1" }, new() { Id = "2", TableName = "source_table", YzProjectId = "1" }],
        ConfigColumns = [new() { Id = "10", ConfigTableId = "1", ColumnName = "id", LogicalType = "int64", YzProjectId = "1" }, new() { Id = "11", ConfigTableId = "1", ColumnName = "title", Name = "标题", YzProjectId = "1" },
            new() { Id = "20", ConfigTableId = "2", ColumnName = "id", LogicalType = "int64", YzProjectId = "1" }, new() { Id = "21", ConfigTableId = "2", ColumnName = "relation_id", YzProjectId = "1" }],
        ConfigPages = [new() { Id = "100", ConfigTableId = "1", YzProjectId = "1" }, new() { Id = "200", ConfigTableId = "2", YzProjectId = "1" }],
        ConfigPageColumns = [new() { Id = "31", ConfigPageId = "200", ConfigColumnId = "21", YzProjectId = "1" }]
    };
}
