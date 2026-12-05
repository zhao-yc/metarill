using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>字段只保存生成器能读取的原规则，失败回滚且旧条件可以明确清空。</summary>
    [Fact]
    public async Task Field_visibility_save_uses_the_generated_parser_and_rolls_back_invalid_text()
    {
        using var f = new Fixture();
        const string valid = """{"conditions":[{"field":"sourceColumn","operator":"isNotBlank"}]}""";
        await Save(valid);
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("""{"conditions":[{"field":"sourceColumn","operator":"bad"}]}"""));
        Assert.Contains("字段 source_column 的显示条件格式无效", failure.Message);
        Assert.Equal(before, f.Snapshot());
        await Save(null);
        Assert.Null(f.Get("config_column", 20)["visible_condition"]);

        Task<bool> Save(string? value) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["visible_condition"] = value };
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });
    }

    /// <summary>原 MCP 预检定位错误行，提交整批时也拒绝有效同行落库。</summary>
    [Fact]
    public async Task Field_visibility_mcp_preview_reports_the_bad_row_and_rejects_the_batch()
    {
        using var f = new Fixture();
        var input = JsonSerializer.Serialize(new[]
        {
            new { name = "可用字段", columnName = "valid_rule", columnType = "nvarchar",
                visibleCondition = """{"conditions":[{"field":"sourceColumn","operator":"isNotBlank"}]}""" },
            new { name = "无效字段", columnName = "invalid_rule", columnType = "nvarchar",
                visibleCondition = """{"conditions":["错误结构"]}""" }
        });
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var before = f.Snapshot();
        var preview = await workbench.PreviewMcpColumnsAsync("10", input, default);
        Assert.False(preview.Valid);
        var invalid = Assert.Single(preview.Rows, row => row.Errors.Count > 0);
        Assert.Equal(2, invalid.RowNumber);
        Assert.Contains(invalid.Errors, error => error is { Field: "visibleCondition", Code: "INVALID_RULE" });
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveMcpColumnsAsync("10", input, default));
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>普通映射和批量工作台按最终详情范围判断，保留同批撤掉条件的原操作。</summary>
    [Fact]
    public async Task Field_visibility_blocks_hiding_the_dependency_until_the_consumer_leaves_detail()
    {
        using var f = new Fixture();
        AddVisibilityConsumer(f, "sourceColumn");
        var before = f.Snapshot();
        var hide = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 0 };
        var direct = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update, hide));
        Assert.Contains("页面 30 的字段 dependent_field 的显示条件正在使用字段 source_column", direct.Message);
        Assert.Equal(before, f.Snapshot());

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var rejected = JsonSerializer.SerializeToElement(new[] { new { id = "40", isInGrid = 0, isInEdit = 0 } });
        await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(rejected, fields.Revision));
        Assert.Equal(before, f.Snapshot());

        // 条件字段仍出现在列表，只移出详情。本批结束后已没有条件消费该值。
        var allowed = JsonSerializer.SerializeToElement(new[]
        {
            new { id = "40", isInGrid = 0, isInEdit = 0 },
            new { id = "41", isInGrid = 1, isInEdit = 0 }
        });
        await workbench.SavePageFieldsAsync(allowed, fields.Revision);
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 40), "is_in_grid"));
        Assert.Equal(1L, SqlRowStore.Id(f.Get("config_page_column", 41), "is_in_grid"));
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 41), "is_in_edit"));
    }

    /// <summary>原多值名称随来源字段发布，隐藏来源时仍须保留本页使用该名称的规则。</summary>
    [Theory]
    [InlineData(0, "MultiSelectPage", false)]
    [InlineData(1, "MultiSelectPage", true)]
    [InlineData(0, "MultiCheckBoxDatabase", true)]
    [InlineData(1, "MultiCheckBoxDatabase", false)]
    public async Task Implicit_multivalue_name_stays_published_for_active_page_rules(int storage, string control, bool readOnlyRule)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = storage;
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = control == "MultiSelectPage" ? 2 : 0;
        var source = f.Get("config_column", 20);
        source["column_name"] = "target_ids";
        source["logical_type"] = "string";
        source["control_kind"] = control;
        source["control_detail"] = """{"pageId":"32","tableId":"11","nameField":"name"}""";
        AddVisibilityConsumer(f, readOnlyRule ? "id" : "targetNames.length");
        if (readOnlyRule)
            f.Get("config_page", 30)["read_only_condition"] = "target_names.length > 0";

        var before = f.Snapshot();
        var hide = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 0 };
        var direct = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update, hide));
        Assert.Contains("target_names", direct.Message, StringComparison.Ordinal);
        Assert.Equal(before, f.Snapshot());

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var rejected = JsonSerializer.SerializeToElement(new[] { new { id = "40", isInGrid = 0, isInEdit = 0 } });
        await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(rejected, fields.Revision));
        Assert.Equal(before, f.Snapshot());

        var keepInDetail = JsonSerializer.SerializeToElement(new[] { new { id = "40", isInGrid = 0, isInEdit = 1 } });
        await workbench.SavePageFieldsAsync(keepInDetail, fields.Revision);
        Assert.Equal(1L, SqlRowStore.Id(f.Get("config_page_column", 40), "is_in_edit"));

        if (readOnlyRule)
            f.Get("config_page", 30)["read_only_condition"] = "";
        fields = await workbench.PageFieldsAsync("30");
        var allowed = JsonSerializer.SerializeToElement(new[]
        {
            new { id = "40", isInGrid = 0, isInEdit = 0 },
            new { id = "41", isInGrid = 1, isInEdit = 0 }
        });
        await workbench.SavePageFieldsAsync(allowed, fields.Revision);
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 40), "is_in_grid"));
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 41), "is_in_edit"));
    }

    /// <summary>表字段变更会收回自动名称，仍在使用的原页面规则须先调整。</summary>
    [Theory]
    [InlineData(0, "MultiSelectPage", "column_name", true)]
    [InlineData(1, "MultiCheckBoxDatabase", "control_detail", false)]
    [InlineData(0, "MultiCheckBoxDatabase", "control_kind", false)]
    [InlineData(1, "MultiSelectPage", "delete_no", true)]
    public async Task Implicit_multivalue_name_survives_incompatible_source_changes(int storage, string control,
        string changedField, bool readOnlyRule)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = storage;
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = control == "MultiSelectPage" ? 2 : 0;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "caption"), ("logical_type", "string")));
        AddSelectionProjection(f, 71, 32, 63);
        var source = f.Get("config_column", 20);
        source["column_name"] = "target_ids";
        source["logical_type"] = "string";
        source["control_kind"] = control;
        source["control_detail"] = """{"pageId":"32","tableId":"11","nameField":"name"}""";
        source["is_virtual_column"] = 0;
        source["is_join_column"] = 0;
        AddVisibilityConsumer(f, readOnlyRule ? "id" : "targetNames.length");
        if (readOnlyRule)
            f.Get("config_page", 30)["read_only_condition"] = "target_names.length > 0";

        var patch = new Dictionary<string, object?>
        {
            [changedField] = changedField switch
            {
                "column_name" => "replacement_ids",
                "control_detail" => """{"pageId":"32","tableId":"11","nameField":"caption"}""",
                "control_kind" => "Input",
                _ => DateTime.UtcNow
            }
        };
        var operation = changedField == "delete_no" ? RecordMutationOperation.Delete : RecordMutationOperation.Update;
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => SaveAsync());
        Assert.Contains("target_names", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, f.Snapshot());

        if (readOnlyRule)
            f.Get("config_page", 30)["read_only_condition"] = "";
        else
            f.Get("config_page_column", 41)["is_in_edit"] = 0;
        await SaveAsync();

        Task<bool> SaveAsync() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 20,
            operation, patch);
    }

    /// <summary>原自树叶名随级联字段发布，原规则依赖仍在时，页面和表字段入口都须保留该值。</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task Implicit_self_tree_leaf_name_is_retained_for_active_page_rules(int storage, bool readOnlyRule)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = storage;
        AddSelectionTargets(f);
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "parent_id"), ("logical_type", "int64")));
        var source = f.Get("config_column", 20);
        source["column_name"] = "department_id";
        source["logical_type"] = "int64";
        source["column_type"] = "bigint";
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = """{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_id"}}""";
        source["is_virtual_column"] = 0;
        source["is_join_column"] = 0;
        AddVisibilityConsumer(f, readOnlyRule ? "id" : "departmentName");
        if (readOnlyRule)
            f.Get("config_page", 30)["read_only_condition"] = "department_name == '直属部门'";

        var before = f.Snapshot();
        var hide = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 0 };
        await RequireRejectedAsync(() => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update, hide));

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var patch = JsonSerializer.SerializeToElement(new[] { new { id = "40", isInGrid = 0, isInEdit = 0 } });
        await RequireRejectedAsync(() => workbench.SavePageFieldsAsync(patch, fields.Revision));

        var changeControl = new Dictionary<string, object?> { ["control_kind"] = "Input" };
        await RequireRejectedAsync(SaveColumnAsync);

        if (readOnlyRule)
            f.Get("config_page", 30)["read_only_condition"] = "";
        else
            f.Get("config_page_column", 41)["is_in_edit"] = 0;
        await SaveColumnAsync();
        Assert.Equal("Input", SqlRowStore.Text(f.Get("config_column", 20), "control_kind"));

        Task<bool> SaveColumnAsync() => WriteRuleConfigurationFixtureAsync(f,
            "config_column", "6217714881724416", 20, RecordMutationOperation.Update, changeControl);

        async Task RequireRejectedAsync(Func<Task> action)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(action);
            Assert.Contains("department_name", error.Message, StringComparison.Ordinal);
            Assert.Equal(before, f.Snapshot());
        }
    }

    /// <summary>非冗余下拉及单选的原名称依赖与实际配置保存一起校验。</summary>
    [Theory]
    [InlineData("List", false)]
    [InlineData("List", true)]
    [InlineData("SelectPage", false)]
    [InlineData("SelectPage", true)]
    public async Task Implicit_single_selection_name_is_retained_for_active_page_rules(string control, bool readOnlyRule)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = 0;
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = control == "SelectPage" ? 1 : 0;
        var source = f.Get("config_column", 20);
        source["column_name"] = "department_id";
        source["logical_type"] = "int64";
        source["column_type"] = "bigint";
        source["control_kind"] = control;
        source["control_detail"] = """{"pageId":"32","tableId":"11","nameField":"name"}""";
        source["is_virtual_column"] = 0;
        source["is_join_column"] = 0;
        AddVisibilityConsumer(f, readOnlyRule ? "id" : "departmentName");
        if (readOnlyRule)
            f.Get("config_page", 30)["read_only_condition"] = "department_name == '直属部门'";

        var before = f.Snapshot();
        var hide = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 0 };
        await RequireRejectedAsync(() => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update, hide));

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var patch = JsonSerializer.SerializeToElement(new[] { new { id = "40", isInGrid = 0, isInEdit = 0 } });
        await RequireRejectedAsync(() => workbench.SavePageFieldsAsync(patch, fields.Revision));

        var displayId = new Dictionary<string, object?>
        {
            ["control_detail"] = """{"pageId":"32","tableId":"11","nameField":"id"}"""
        };
        await RequireRejectedAsync(SaveColumnAsync);
        if (readOnlyRule)
            f.Get("config_page", 30)["read_only_condition"] = "";
        else
            f.Get("config_page_column", 41)["is_in_edit"] = 0;
        await SaveColumnAsync();
        Assert.Equal(displayId["control_detail"], f.Get("config_column", 20)["control_detail"]);

        Task<bool> SaveColumnAsync() => WriteRuleConfigurationFixtureAsync(f,
            "config_column", "6217714881724416", 20, RecordMutationOperation.Update, displayId);

        async Task RequireRejectedAsync(Func<Task> action)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(action);
            Assert.Contains("department_name", error.Message, StringComparison.Ordinal);
            Assert.Equal(before, f.Snapshot());
        }
    }

    /// <summary>跨表控件同时发布逻辑层位和名称，原页面与批量保存都核对剩余规则。</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1, false)]
    public async Task Implicit_cross_table_fields_are_retained_for_active_page_rules(int storage, bool readOnlyRule)
    {
        using var f = new Fixture();
        AddCrossTableFormRule(f, storage, readOnlyRule);
        var ruleField = readOnlyRule ? "country_id" : "country_name";

        var before = f.Snapshot();
        var hide = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 0 };
        var direct = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 75, RecordMutationOperation.Update, hide));
        Assert.Contains(ruleField, direct.Message, StringComparison.Ordinal);
        Assert.Equal(before, f.Snapshot());

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("32");
        var source = new { id = "75", isInGrid = 0, isInEdit = 0 };
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[] { source }), fields.Revision));
        Assert.Contains(ruleField, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, f.Snapshot());

        if (readOnlyRule)
            f.Get("config_page", 32)["read_only_condition"] = "";
        var changes = readOnlyRule ? new[] { source } : new[] { source, new { id = "78", isInGrid = 0, isInEdit = 0 } };
        fields = await workbench.PageFieldsAsync("32");
        await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(changes), fields.Revision);
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 75), "is_in_grid"));
    }

    /// <summary>编辑或软删原级联定义时，按各页实际可读层位保护仍有效的表单规则。</summary>
    [Theory]
    [InlineData(0, "control_detail", true)]
    [InlineData(0, "control_kind", false)]
    [InlineData(1, "delete_no", true)]
    [InlineData(1, "control_detail", false)]
    public async Task Implicit_cross_table_rule_fields_survive_owner_definition_change(int storage, string field, bool readOnlyRule)
    {
        using var f = new Fixture();
        AddCrossTableFormRule(f, storage, readOnlyRule);
        var patch = new Dictionary<string, object?>
        {
            [field] = field switch
            {
                "control_detail" => """{"sourceMode":"crossTable","levels":[{"table":"country","columnPrefix":"territory"},{"table":"office","parentField":"parent_id"}]}""",
                "control_kind" => "Input",
                _ => DateTime.UtcNow
            }
        };
        var operation = field == "delete_no" ? RecordMutationOperation.Delete : RecordMutationOperation.Update;
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(SaveAsync);
        Assert.Contains(readOnlyRule ? "country_id" : "country_name", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, f.Snapshot());

        if (readOnlyRule)
            f.Get("config_page", 32)["read_only_condition"] = "";
        else
            f.Get("config_page_column", 78)["is_in_edit"] = 0;
        await SaveAsync();
        Assert.Equal(patch[field], f.Get("config_column", 63)[field]);

        Task<bool> SaveAsync() => WriteRuleConfigurationFixtureAsync(f,
            "config_column", "6217714881724416", 63, operation, patch);
    }

    /// <summary>共享根层仍由另一个本页级联发布时，允许更换原控件。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Cross_table_rule_fields_survive_another_visible_branch(int storage)
    {
        using var f = new Fixture();
        AddCrossTableFormRule(f, storage, readOnlyRule: true);
        f.Add("config_column", Row(("id", 79L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "backup_id"), ("logical_type", "int64"), ("column_type", "bigint"),
            ("control_kind", "CascadeTree"), ("control_detail",
                """{"sourceMode":"crossTable","levels":[{"table":"country"},{"table":"office","columnPrefix":"backup","parentField":"parent_id"}]}""")));
        AddSelectionProjection(f, 80, 32, 79);
        await WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 63,
            RecordMutationOperation.Update, new() { ["control_kind"] = "Input" });
        Assert.Equal("Input", f.Get("config_column", 63)["control_kind"]);
        Assert.Equal("country_id > 0", f.Get("config_page", 32)["read_only_condition"]);
    }

    /// <summary>构造仅由原级联投影的层位，并按真实页面字段引用它。</summary>
    private static void AddCrossTableFormRule(Fixture f, int storage, bool readOnlyRule)
    {
        AddCandidateCascadeDictionary(f, pageType: 0, redundant: storage, crossTable: true);
        if (readOnlyRule)
        {
            f.Get("config_page", 32)["read_only_condition"] = "country_id > 0";
            return;
        }
        f.Add("config_column", Row(("id", 77L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "approval_note"), ("logical_type", "string"),
            ("visible_condition", """{"conditions":[{"field":"countryName","operator":"isNotBlank"}]}""")));
        f.Add("config_page_column", Row(("id", 78L), ("yz_project_id", 1L), ("config_page_id", 32L),
            ("config_column_id", 77L), ("is_in_edit", 1), ("is_must", 1)));
    }

    /// <summary>级联仍在发布原名称时，允许撤掉同一名称的独立页面映射。</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task Cross_table_rule_fields_keep_their_other_published_mapping(int storage, bool batch)
    {
        using var f = new Fixture();
        AddCandidateCascadeDictionary(f, pageType: 0, redundant: storage, crossTable: true);
        f.Add("config_column", Row(("id", 77L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "country_name"), ("logical_type", "string"), ("column_type", "nvarchar")));
        AddSelectionProjection(f, 78, 32, 77);
        f.Get("config_page", 32)["read_only_condition"] = "countryName == '直属国家'";

        if (batch)
        {
            var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
            var fields = await workbench.PageFieldsAsync("32");
            var patch = JsonSerializer.SerializeToElement(new[] { new { id = "78", isInGrid = 0, isInEdit = 0 } });
            await workbench.SavePageFieldsAsync(patch, fields.Revision);
        }
        else
            await WriteRuleConfigurationFixtureAsync(f, "config_page_column", "6218035521716224", 78,
                RecordMutationOperation.Update, new() { ["is_in_grid"] = 0, ["is_in_edit"] = 0 });

        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 78), "is_in_grid"));
        Assert.Equal(1L, SqlRowStore.Id(f.Get("config_page_column", 75), "is_in_grid"));
    }

    /// <summary>原行按钮依赖已发布字段，普通配置及工作台都保护直接或隐式投影。</summary>
    [Theory]
    [InlineData("direct", "Edit")]
    [InlineData("array-length", "EditAndGrid")]
    [InlineData("multiple", "EditAndGrid")]
    [InlineData("cross", "EditAndGrid")]
    [InlineData("single", "Edit")]
    public async Task Active_record_button_fields_are_retained_across_configuration_changes(string kind, string place)
    {
        using var f = new Fixture();
        var pageId = 30L;
        var mappingId = 40L;
        var sourceId = 20L;
        var ruleField = "sourceColumn";
        var physicalName = "source_column";
        if (kind == "cross")
        {
            AddCandidateCascadeDictionary(f, pageType: 0, redundant: 0, crossTable: true);
            pageId = 32;
            mappingId = 75;
            sourceId = 63;
            ruleField = "countryName";
            physicalName = "country_name";
        }
        else if (kind is "multiple" or "single")
        {
            AddSelectionTargets(f);
            f.Get("config_table", 10)["is_rongyu"] = 0;
            f.Get("config_page", 32)["type"] = kind == "multiple" ? 2 : 1;
            var source = f.Get("config_column", 20);
            physicalName = kind == "multiple" ? "department_names" : "department_name";
            ruleField = kind == "multiple" ? "departmentNames" : "departmentName";
            source["column_name"] = kind == "multiple" ? "department_ids" : "department_id";
            source["logical_type"] = kind == "multiple" ? "string" : "int64";
            source["column_type"] = kind == "multiple" ? "nvarchar" : "bigint";
            source["control_kind"] = kind == "multiple" ? "MultiSelectPage" : "SelectPage";
            source["control_detail"] = """{"pageId":"32","tableId":"11","nameField":"name"}""";
        }
        var definition = f.Get("config_column", sourceId);
        if (kind == "array-length")
        {
            definition["control_kind"] = "MultiImage";
            definition["logical_type"] = "string";
            ruleField += ".length";
        }
        definition.TryAdd("control_kind", "Input");
        definition["is_virtual_column"] = 0;
        definition["is_join_column"] = 0;
        f.Get("config_page_column", mappingId)["is_in_grid"] = 1;
        f.Get("config_page_column", mappingId)["is_in_edit"] = 0;
        var rule = JsonSerializer.Serialize(new { conditions = new[] { new { field = ruleField, @operator = "isNotBlank" } } });
        f.Add("config_button", Row(("id", 81L), ("yz_project_id", 1L), ("config_page_id", pageId),
            ("name", "原审批按钮"), ("place", place), ("visible_scheme", "Normal"), ("visible_rule_json", rule)));

        var before = f.Snapshot();
        var hide = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 0 };
        await RejectAsync(() => WriteRuleConfigurationFixtureAsync(f, "config_page_column", "6218035521716224",
            mappingId, RecordMutationOperation.Update, hide));

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var page = pageId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var metadata = await workbench.PageFieldsAsync(page);
        var patch = JsonSerializer.SerializeToElement(new[] { new { id = mappingId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            isInGrid = 0, isInEdit = 0 } });
        await RejectAsync(() => workbench.SavePageFieldsAsync(patch, metadata.Revision));

        var newColumn = kind == "direct" ? new Dictionary<string, object?> { ["column_name"] = "replacement_column" }
            : new Dictionary<string, object?> { ["control_kind"] = "Input" };
        await RejectAsync(SaveColumnAsync);

        f.Get("config_button", 81)["visible_scheme"] = "Hidden";
        await SaveColumnAsync();

        Task<bool> SaveColumnAsync() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416",
            sourceId, RecordMutationOperation.Update, newColumn);

        async Task RejectAsync(Func<Task> action)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(action);
            Assert.Contains("原审批按钮", error.Message, StringComparison.Ordinal);
            Assert.Contains(physicalName, error.Message, StringComparison.Ordinal);
            Assert.Equal(before, f.Snapshot());
        }
    }

    /// <summary>只保护实际发布的同页消费方，包括条件中的 JSON 对象属性和常量回显名。</summary>
    [Theory]
    [InlineData("source_column", "", "string", "column_name", "renamed", false)]
    [InlineData("sourceColumnShow", "ConstList", "string", "control_kind", "Input", false)]
    [InlineData("sourceColumn.flag", "", "json", "logical_type", "string", false)]
    [InlineData("sourceColumn.length", "Upload", "string", "control_kind", "Input", false)]
    [InlineData("sourceColumn", "", "string", "delete_no", "", true)]
    public async Task Field_visibility_blocks_incompatible_dependency_changes_in_the_same_form(string path, string control,
        string logical, string key, string replacement, bool delete)
    {
        using var f = new Fixture();
        AddVisibilityConsumer(f, path);
        var dependency = f.Get("config_column", 20);
        dependency["control_kind"] = control;
        dependency["logical_type"] = logical;
        dependency["is_virtual_column"] = 0;
        dependency["is_join_column"] = 0;
        var patch = new Dictionary<string, object?> { [key] = delete ? DateTime.UtcNow : replacement };
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Change());
        Assert.Contains("页面 30 的字段 dependent_field 的显示条件正在使用字段 source_column", failure.Message);
        Assert.Equal(before, f.Snapshot());
        f.Get("config_page_column", 41)["is_in_edit"] = 0;
        await Change();

        Task<bool> Change() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 20,
            delete ? RecordMutationOperation.Delete : RecordMutationOperation.Update, patch);
    }

    /// <summary>功能表的虚拟字段仍是已发布表单值，失去名称或对象路径时保护原条件。</summary>
    [Theory]
    [InlineData("readonly", "column_name")]
    [InlineData("readonly", "delete_no")]
    [InlineData("visibility", "column_name")]
    [InlineData("visibility", "logical_type")]
    [InlineData("button", "column_name")]
    [InlineData("button", "delete_no")]
    [InlineData("candidate", "column_name")]
    [InlineData("candidate", "delete_no")]
    public async Task Virtual_function_form_field_cannot_lose_active_dependencies(string use, string key)
    {
        using var f = new Fixture();
        var table = f.Get("config_table", 10);
        table["is_function_table"] = 1;
        var source = f.Get("config_column", 20);
        source["is_virtual_column"] = 1;
        source["is_join_column"] = 0;
        source["control_kind"] = "";
        source["logical_type"] = key == "logical_type" ? "json" : "string";
        var dependency = key == "logical_type" ? "sourceColumn.flag" : "sourceColumn";
        AddVisibilityConsumer(f, dependency);
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        var consumer = f.Get("config_column", 21);
        consumer["is_virtual_column"] = 1;
        var visibility = consumer["visible_condition"];
        if (use != "visibility") consumer["visible_condition"] = "";
        if (use == "readonly") f.Get("config_page", 30)["read_only_condition"] = "sourceColumn === '锁定'";
        if (use == "button")
            f.Add("config_button", Row(("id", 81L), ("yz_project_id", 1L), ("config_page_id", 30L),
                ("name", "原功能按钮"), ("place", "Edit"), ("visible_scheme", "Normal"), ("visible_rule_json", visibility)));
        if (use == "candidate")
        {
            AddSelectionTargets(f);
            f.Get("config_page", 32)["type"] = 0;
            consumer["column_name"] = "selected_users_ids";
            consumer["control_kind"] = "MultiCheckBoxDatabase";
            consumer["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name","whereSql":"name=@formParameters.sourceColumn"}""";
        }

        var deleting = key == "delete_no";
        var operation = deleting ? RecordMutationOperation.Delete : RecordMutationOperation.Update;
        var patch = new Dictionary<string, object?>
        {
            [key] = key switch { "delete_no" => DateTime.UtcNow, "logical_type" => "string", _ => "new_source" }
        };
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Change);
        Assert.Contains("source_column", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, f.Snapshot());

        if (use == "readonly") f.Get("config_page", 30)["read_only_condition"] = "";
        if (use == "visibility") f.Get("config_column", 21)["visible_condition"] = "";
        if (use == "button") f.Get("config_button", 81)["visible_scheme"] = "Hidden";
        if (use == "candidate")
            f.Get("config_column", 21)["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name"}""";
        await Change();
        Assert.Equal(patch[key], f.Get("config_column", 20)[key]);

        Task<bool> Change() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 20, operation, patch);
    }

    /// <summary>功能表字段在原页面仍可用时，改变虚拟标志不会失去已有条件的依赖。</summary>
    [Fact]
    public async Task Function_form_can_convert_a_rule_field_to_virtual_without_losing_its_binding()
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_function_table"] = 1;
        var field = f.Get("config_column", 20);
        field["control_kind"] = "";
        field["is_virtual_column"] = 0;
        field["is_join_column"] = 0;
        AddVisibilityConsumer(f, "sourceColumn");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;

        await WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 20,
            RecordMutationOperation.Update, new() { ["is_virtual_column"] = 1 });
        Assert.Equal(1L, SqlRowStore.Id(f.Get("config_column", 20), "is_virtual_column"));
        Assert.Contains("sourceColumn", SqlRowStore.Text(f.Get("config_column", 21), "visible_condition"));
    }

    /// <summary>原功能表没有列表，列表开关不能代替详情输入；按保存后的有效条件判断。</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public async Task Function_form_candidate_requires_the_final_detail_input(int keepGrid, bool pageOverride)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_function_table"] = 1;
        var source = f.Get("config_column", 20);
        source["control_kind"] = "";
        source["is_virtual_column"] = 1;
        source["is_join_column"] = 0;
        AddVisibilityConsumer(f, "sourceColumn");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = 0;
        var consumer = f.Get("config_column", 21);
        consumer["column_name"] = "selected_users_ids";
        consumer["control_kind"] = "MultiCheckBoxDatabase";
        consumer["visible_condition"] = "";
        const string baseDetail = """{"tableId":"11","pageId":"32","nameField":"name"}""";
        const string guardedDetail = """{"tableId":"11","pageId":"32","nameField":"name","whereSql":"name=@formParameters.sourceColumn"}""";
        consumer["control_detail"] = pageOverride ? baseDetail : guardedDetail;
        if (pageOverride) f.Get("config_page_column", 41)["control_detail"] = guardedDetail;

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();
        var direct = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update,
            new() { ["is_in_grid"] = keepGrid, ["is_in_edit"] = 0 }));
        Assert.Contains("正在使用表单字段 source_column", direct.Message);
        Assert.Equal(before, f.Snapshot());

        var input = new { id = "40", isInGrid = keepGrid, isInEdit = 0 };
        var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(
            JsonSerializer.SerializeToElement(new[] { input }), fields.Revision));
        Assert.Contains("正在使用表单字段 source_column", rejected.Message);
        Assert.Equal(before, f.Snapshot());

        await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[]
        {
            input, new { id = "41", isInGrid = 1, isInEdit = 0 }
        }), fields.Revision);
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 40), "is_in_edit"));
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 41), "is_in_edit"));
    }

    /// <summary>功能表不以列表显示代替详情依赖，规则清理后按原流程继续保存。</summary>
    [Theory]
    [InlineData("只读")]
    [InlineData("字段")]
    [InlineData("按钮")]
    public async Task Function_form_rules_protect_the_final_detail_mapping(string use)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_function_table"] = 1;
        var source = f.Get("config_column", 20);
        source["control_kind"] = "";
        source["is_virtual_column"] = 1;
        source["is_join_column"] = 0;
        AddVisibilityConsumer(f, "sourceColumn");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        var consumer = f.Get("config_column", 21);
        if (use == "按钮")
            f.Add("config_button", Row(("id", 81L), ("yz_project_id", 1L), ("config_page_id", 30L),
                ("name", "原功能按钮"), ("place", "Edit"), ("visible_scheme", "AlwaysVisible"), ("visible_rule_json", consumer["visible_condition"])));
        if (use != "字段") consumer["visible_condition"] = "";
        if (use == "只读") f.Get("config_page", 30)["read_only_condition"] = "sourceColumn === '锁定'";

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();
        var direct = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update, new() { ["is_in_edit"] = 0 }));
        Assert.Contains("正在使用字段 source_column", direct.Message);
        Assert.Equal(before, f.Snapshot());

        var input = new { id = "40", isInGrid = 1, isInEdit = 0 };
        var batch = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(
            JsonSerializer.SerializeToElement(new[] { input }), fields.Revision));
        Assert.Contains("正在使用字段 source_column", batch.Message);
        Assert.Equal(before, f.Snapshot());

        if (use == "只读") f.Get("config_page", 30)["read_only_condition"] = "";
        if (use == "按钮") f.Get("config_button", 81)["visible_scheme"] = "Hidden";
        fields = await workbench.PageFieldsAsync("30");
        var changes = use == "字段" ? new[] { input, new { id = "41", isInGrid = 1, isInEdit = 0 } } : [input];
        await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(changes), fields.Revision);
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 40), "is_in_edit"));
    }

    /// <summary>功能表选择名称的规则依赖跟随源控件的原表级和页级配置。</summary>
    [Theory]
    [InlineData("MultiSelectPage", "只读")]
    [InlineData("MultiSelectPage", "按钮")]
    [InlineData("MultiCheckBoxDatabase", "字段")]
    [InlineData("MultiCheckBoxDatabase", "按钮")]
    public async Task Function_form_selection_names_remain_bound_after_configuration_changes(string control, string use)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = control == "MultiSelectPage" ? 2 : 1;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "short_label"), ("logical_type", "string"), ("column_type", "nvarchar")));
        AddSelectionProjection(f, 79, 32, 63);

        f.Get("config_table", 10)["is_function_table"] = 1;
        var source = f.Get("config_column", 20);
        source["column_name"] = "department_ids";
        source["logical_type"] = "string";
        source["column_type"] = "nvarchar";
        source["control_kind"] = control;
        source["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name"}""";
        source["link_config_table_id"] = 11L;
        source["is_virtual_column"] = 1;
        source["is_join_column"] = 0;
        AddVisibilityConsumer(f, "departmentNames.length");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        f.Get("config_page_column", 40)["control_detail"] = null;
        var consumer = f.Get("config_column", 21);
        if (use == "按钮")
            f.Add("config_button", Row(("id", 81L), ("yz_project_id", 1L), ("config_page_id", 30L),
                ("name", "原功能按钮"), ("place", "Edit"), ("visible_scheme", "AlwaysVisible"),
                ("visible_rule_json", consumer["visible_condition"])));
        if (use != "字段") consumer["visible_condition"] = "";
        if (use == "只读") f.Get("config_page", 30)["read_only_condition"] = "departmentNames.length > 0";

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();
        await Reject(() => SaveMapping(new() { ["is_in_edit"] = 0 }));
        await Reject(() => workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[]
            { new { id = "40", isInGrid = 1, isInEdit = 0 } }), fields.Revision));
        await Reject(() => SaveMapping(new() { ["control_detail"] = """{"nameField":"short_label"}""" }));
        await Reject(() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 20,
            RecordMutationOperation.Update, new() { ["column_name"] = "team_ids" }));

        if (use == "只读") f.Get("config_page", 30)["read_only_condition"] = "";
        if (use == "字段") f.Get("config_column", 21)["visible_condition"] = "";
        if (use == "按钮") f.Get("config_button", 81)["visible_scheme"] = "Hidden";
        await SaveMapping(new() { ["control_detail"] = """{"nameField":"short_label"}""" });
        Assert.Contains("short_label", SqlRowStore.Text(f.Get("config_page_column", 40), "control_detail"));

        Task<bool> SaveMapping(Dictionary<string, object?> change) => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update, change);
        async Task Reject(Func<Task> operation)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(operation);
            Assert.Contains("department_names", error.Message);
            Assert.Equal(before, f.Snapshot());
        }
    }

    /// <summary>原下拉和单选的显示值仍被规则引用时保护源控件和实际名称列。</summary>
    [Theory]
    [InlineData("List", "字段")]
    [InlineData("List", "只读")]
    [InlineData("SelectPage", "按钮")]
    [InlineData("List", "候选")]
    [InlineData("SelectPage", "候选")]
    public async Task Function_single_relation_names_protect_active_configuration(string control, string use)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 10)["is_function_table"] = 1;
        var relation = f.Get("config_column", 20);
        relation["column_name"] = "department_id";
        relation["logical_type"] = "int64";
        relation["column_type"] = "bigint";
        relation["is_virtual_column"] = 1;
        relation["is_join_column"] = 0;
        relation["link_config_table_id"] = 11L;
        relation["control_kind"] = control;
        relation["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name"}""";
        f.Add("config_column", Row(("id", 22L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "department_name"), ("logical_type", "string"), ("column_type", "nvarchar"),
            ("is_virtual_column", 1), ("is_join_column", 0), ("control_kind", "")));
        AddVisibilityConsumer(f, "departmentName");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        f.Get("config_page_column", 40)["control_detail"] = null;
        var consumer = f.Get("config_column", 21);
        if (use == "按钮")
            f.Add("config_button", Row(("id", 81L), ("yz_project_id", 1L), ("config_page_id", 30L),
                ("name", "原功能按钮"), ("place", "Edit"), ("visible_scheme", "AlwaysVisible"),
                ("visible_rule_json", consumer["visible_condition"])));
        if (use != "字段") consumer["visible_condition"] = "";
        if (use == "只读") f.Get("config_page", 30)["read_only_condition"] = "department_name === '锁定'";
        if (use == "候选")
        {
            consumer["column_name"] = control == "List" ? "member_ids" : "member_id";
            consumer["control_kind"] = control == "List" ? "MultiCheckBoxDatabase" : "List";
            consumer["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name","whereSql":"name=@formParameters.departmentName"}""";
        }

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();
        await Reject(() => SaveMapping(new() { ["is_in_edit"] = 0 }));
        await Reject(() => workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[]
            { new { id = "40", isInGrid = 1, isInEdit = 0 } }), fields.Revision));
        await Reject(() => SaveMapping(new() { ["control_detail"] = """{"pageId":"32","nameField":"id"}""" }));
        await Reject(() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 22,
            RecordMutationOperation.Update, new() { ["column_name"] = "department_label" }));

        if (use == "只读") f.Get("config_page", 30)["read_only_condition"] = "";
        if (use == "字段") f.Get("config_column", 21)["visible_condition"] = "";
        if (use == "按钮") f.Get("config_button", 81)["visible_scheme"] = "Hidden";
        if (use == "候选") f.Get("config_column", 21)["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name"}""";
        await SaveMapping(new() { ["is_in_edit"] = 0 });

        Task<bool> SaveMapping(Dictionary<string, object?> change) => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update, change);
        async Task Reject(Func<Task> operation)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(operation);
            Assert.Contains("department_name", error.Message);
            Assert.Equal(before, f.Snapshot());
        }
    }

    /// <summary>功能表同页只允许移除仍由共享分支回写的级联层位。</summary>
    [Theory]
    [InlineData("self", "只读")]
    [InlineData("cross", "按钮")]
    [InlineData("cross", "字段")]
    [InlineData("shared", "字段")]
    public async Task Function_cascade_outputs_remain_bound_after_configuration_changes(string model, string use)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 10)["is_function_table"] = 1;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "parent_id"), ("logical_type", "int64"), ("link_config_table_id", 11L)));
        const string self = """{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_id"}}""";
        const string cross = """
            {"sourceMode":"crossTable","levels":[{"table":"department","key":"root","columnPrefix":"country"},
            {"table":"department","key":"leaf","columnPrefix":"branch","parentField":"parent_id"}]}
            """;
        var source = f.Get("config_column", 20);
        source["column_name"] = "branch_id";
        source["logical_type"] = "int64";
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = model == "self" ? self : cross;
        source["link_config_table_id"] = 11L;
        source["is_virtual_column"] = 1;
        source["is_join_column"] = 0;

        var name = model == "self" ? "branch_name" : use == "字段" && model == "cross" ? "country_id" : "country_name";
        AddVisibilityConsumer(f, MetadataNames.Camel(name));
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        f.Get("config_page_column", 40)["control_detail"] = null;
        var consumer = f.Get("config_column", 21);
        if (use == "按钮")
            f.Add("config_button", Row(("id", 81L), ("yz_project_id", 1L), ("config_page_id", 30L),
                ("name", "原功能按钮"), ("place", "Edit"), ("visible_scheme", "AlwaysVisible"),
                ("visible_rule_json", consumer["visible_condition"])));
        if (use != "字段") consumer["visible_condition"] = "";
        if (use == "只读") f.Get("config_page", 30)["read_only_condition"] = "branch_name === '锁定'";

        var activeMapping = 40L;
        if (model == "shared")
        {
            f.Add("config_column", Row(("id", 22L), ("yz_project_id", 1L), ("config_table_id", 10L),
                ("column_name", "peer_id"), ("logical_type", "int64"), ("is_virtual_column", 1),
                ("is_join_column", 0), ("control_kind", "CascadeTree"),
                ("control_detail", cross.Replace("branch", "peer", StringComparison.Ordinal)), ("link_config_table_id", 11L)));
            f.Add("config_page_column", Row(("id", 42L), ("yz_project_id", 1L), ("config_page_id", 30L),
                ("config_column_id", 22L), ("is_in_grid", 1), ("is_in_edit", 1), ("control_detail", null)));
            await SaveMapping(new() { ["is_in_edit"] = 0 });
            activeMapping = 42L;
        }

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();
        var edit = new { id = activeMapping.ToString(System.Globalization.CultureInfo.InvariantCulture), isInGrid = 1, isInEdit = 0 };
        await Reject(() => SaveMapping(new() { ["is_in_edit"] = 0 }));
        await Reject(() => workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[] { edit }), fields.Revision));
        if (model != "self")
            await Reject(() => SaveMapping(new() { ["control_detail"] = self }));
        else
            await Reject(() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 20,
                RecordMutationOperation.Update, new() { ["column_name"] = "replacement_id" }));

        if (use == "只读") f.Get("config_page", 30)["read_only_condition"] = "";
        if (use == "字段") f.Get("config_column", 21)["visible_condition"] = "";
        if (use == "按钮") f.Get("config_button", 81)["visible_scheme"] = "Hidden";
        await SaveMapping(new() { ["is_in_edit"] = 0 });

        Task<bool> SaveMapping(Dictionary<string, object?> change) => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", activeMapping, RecordMutationOperation.Update, change);
        async Task Reject(Func<Task> operation)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(operation);
            Assert.Contains(name, error.Message);
            Assert.Equal(before, f.Snapshot());
        }
    }

    /// <summary>撤下级联后，剩余原候选仍可取到当前页的条件值才允许保存。</summary>
    [Theory]
    [InlineData("List", false)]
    [InlineData("MultiCheckBoxDatabase", true)]
    public async Task Function_candidates_require_the_last_cascade_projection(string control, bool overrideSource)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 10)["is_function_table"] = 1;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "parent_id"), ("logical_type", "int64"), ("link_config_table_id", 11L)));

        const string cross = """
            {"sourceMode":"crossTable","levels":[{"table":"department","key":"root","columnPrefix":"country"},
            {"table":"department","key":"leaf","columnPrefix":"branch","parentField":"parent_id"}]}
            """;
        const string self = """{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_id"}}""";
        var source = f.Get("config_column", 20);
        source["column_name"] = "branch_id";
        source["logical_type"] = "int64";
        source["is_virtual_column"] = 1;
        source["is_join_column"] = 0;
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = overrideSource ? self : cross;
        source["link_config_table_id"] = 11L;
        AddVisibilityConsumer(f, "id");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        f.Get("config_page_column", 40)["control_detail"] = overrideSource ? cross : null;
        var candidate = f.Get("config_column", 21);
        candidate["column_name"] = control == "List" ? "member_id" : "member_ids";
        candidate["control_kind"] = control;
        candidate["visible_condition"] = "";
        candidate["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name","whereSql":"name=@formParameters.countryName"}""";

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();
        var hidden = new { id = "40", isInGrid = 1, isInEdit = 0 };
        await Reject(() => SaveMapping(new() { ["is_in_edit"] = 0 }));
        await Reject(() => workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[] { hidden }), fields.Revision));
        await Reject(() => SaveMapping(new() { ["control_detail"] = self }));
        if (!overrideSource)
            await Reject(() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 20,
                RecordMutationOperation.Update, new() { ["control_detail"] = self }));

        await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[]
            { hidden, new { id = "41", isInGrid = 1, isInEdit = 0 } }), fields.Revision);
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 40), "is_in_edit"));

        Task<bool> SaveMapping(Dictionary<string, object?> change) => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 40, RecordMutationOperation.Update, change);
        async Task Reject(Func<Task> operation)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(operation);
            Assert.Contains("正在使用表单字段 country_name", error.Message);
            Assert.Equal(before, f.Snapshot());
        }
    }

    /// <summary>实际发布的独立字段可接手同名回填，撤销最后一个来源时仍保护原表单规则。</summary>
    [Theory]
    [InlineData("List", "批量")]
    [InlineData("SelectPage", "单条")]
    [InlineData("CascadeTree", "表级")]
    public async Task Function_form_retains_equivalent_detail_input_when_selection_output_is_removed(string control, string route)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 10)["is_function_table"] = 1;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "parent_id"), ("logical_type", "int64"), ("link_config_table_id", 11L)));
        var selection = f.Get("config_column", 20);
        selection["column_name"] = "department_id";
        selection["logical_type"] = "int64";
        selection["column_type"] = "bigint";
        selection["is_virtual_column"] = 1;
        selection["is_join_column"] = 0;
        selection["link_config_table_id"] = 11L;
        selection["control_kind"] = control;
        selection["control_detail"] = control == "CascadeTree"
            ? """{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_id"}}"""
            : """{"tableId":"11","pageId":"32","nameField":"name"}""";
        AddVisibilityConsumer(f, "departmentName");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        f.Get("config_page_column", 40)["control_detail"] = null;
        f.Add("config_column", Row(("id", 22L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "department_name"), ("logical_type", "string"), ("column_type", "nvarchar"),
            ("is_virtual_column", 1), ("is_join_column", 0), ("control_kind", "")));
        f.Get("config_column", 22)["is_auto_post_back"] = 1;
        f.Add("config_page_column", Row(("id", 42L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 22L), ("is_in_grid", 1), ("is_in_edit", 1)));
        var candidate = f.Get("config_column", 21);
        candidate["column_name"] = "member_ids";
        candidate["control_kind"] = "MultiCheckBoxDatabase";
        candidate["is_auto_post_back_query"] = 1;
        candidate["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name","whereSql":"name=@formParameters.departmentName"}""";
        f.Get("config_page", 30)["read_only_condition"] = "department_name === '锁定'";
        f.Add("config_button", Row(("id", 81L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("name", "原功能按钮"), ("place", "Edit"), ("visible_scheme", "AlwaysVisible"),
            ("visible_rule_json", candidate["visible_condition"])));

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        if (route == "批量")
        {
            var fields = await workbench.PageFieldsAsync("30");
            await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[]
                { new { id = "40", isInGrid = 1, isInEdit = 0 } }), fields.Revision);
        }
        else if (route == "单条")
            await WriteRuleConfigurationFixtureAsync(f, "config_page_column", "6218035521716224", 40,
                RecordMutationOperation.Update, new() { ["control_detail"] = """{"pageId":"32","nameField":"id"}""" });
        else
            await WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 20,
                RecordMutationOperation.Update, new() { ["control_kind"] = "", ["control_detail"] = "" });

        // 独立输入仍在详情，随后撤掉最后一条输入必须失败且保留原配置。
        Assert.Equal(1L, SqlRowStore.Id(f.Get("config_page_column", 42), "is_in_edit"));
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteRuleConfigurationFixtureAsync(f,
            "config_page_column", "6218035521716224", 42, RecordMutationOperation.Update, new() { ["is_in_edit"] = 0 }));
        Assert.Contains("department_name", error.Message);
        Assert.Equal(before, f.Snapshot());

        // 回滚恢复存储快照。单独保留候选条件时，最后一条来源也不能变成仅列表显示。
        f.Get("config_page", 30)["read_only_condition"] = "";
        f.Get("config_column", 21)["visible_condition"] = "";
        f.Get("config_button", 81)["visible_scheme"] = "Hidden";
        before = f.Snapshot();
        var current = await workbench.PageFieldsAsync("30");
        error = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(
            JsonSerializer.SerializeToElement(new[] { new { id = "42", isInGrid = 1, isInEdit = 0 } }), current.Revision));
        Assert.Contains("正在使用表单字段 department_name", error.Message);
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>构造真实配置存储的字段和页面挂载，引用列只设为列表可读。</summary>
    private static void AddVisibilityConsumer(Fixture f, string path)
    {
        f.Get("config_page_column", 40)["is_in_grid"] = 1;
        f.Get("config_page_column", 40)["is_in_edit"] = 0;
        var rule = JsonSerializer.Serialize(new { conditions = new[] { new { field = path, @operator = "isNotBlank" } } });
        f.Add("config_column", Row(("id", 21L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "dependent_field"), ("name", "条件字段"), ("column_type", "nvarchar"),
            ("logical_type", "string"), ("visible_condition", rule)));
        f.Add("config_page_column", Row(("id", 41L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 21L), ("is_in_grid", 1), ("is_in_edit", 1), ("is_must", 1)));
    }
}
