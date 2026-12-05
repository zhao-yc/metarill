using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>字段、分组及行按钮共用同一套原可见规则。</summary>
public sealed class OriginalVisibilityGenerationTests
{
    /// <summary>实际生成的原详情和分组随附件增删重新计算，同一字段可用物理名或前端名引用。</summary>
    [Fact]
    public Task Original_field_and_group_follow_the_current_array_length() =>
        Probe(ArrayLengthCatalog(), "array-length");

    /// <summary>列表行与详情按钮读取同一个已发布的数组，并兼容旧字段名。</summary>
    [Fact]
    public Task Original_row_and_detail_buttons_follow_published_array_length()
    {
        var catalog = ArrayLengthCatalog();
        var condition = """{"conditions":[{"field":"attachment_items.length","operator":"gte","value":2}]}""";
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "900", name = "复核附件", configPageId = catalog.ConfigPages.Single().Id, place = "EditAndGrid",
            visibleScheme = "Normal", visibleRuleJson = condition, actionType = 1, saveOption = "NotSave"
        }));
        return Probe(catalog, "button-array-length");
    }

    /// <summary>修改省略附件时读取旧记录，替换附件后统一按实际数量判断必填。</summary>
    [Fact]
    public async Task Array_length_controls_real_generated_required_writes()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-required-array-length");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        const string one = """[{"name":"甲","url":"https://example.test/a.txt"}]""";
        const string two = """[{"name":"甲","url":"https://example.test/a.txt"},{"name":"乙","url":"https://example.test/b.txt"}]""";
        try
        {
            new CSharpGenerator().Generate(ArrayLengthCatalog(), Path.Combine(directory, "generated"), "Example.GuardContract");
            await File.WriteAllTextAsync(Path.Combine(directory, "Directory.Build.props"),
                "<Project><PropertyGroup><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            run.SeedRow = row => row.GetType().GetProperty("AttachmentItems")!.SetValue(row, two);
            var create = RecordMutationOperation.Create;
            var update = RecordMutationOperation.Update;
            var import = RecordMutationOperation.Import;

            await Require(create, $$"""{"name":"新表单","attachmentItems":{{two}}}""");
            await Require(update, """{"id":"1"}""");
            await Require(RecordMutationOperation.Copy, "");
            var excel = await Assert.ThrowsAsync<PageImportException>(() => Run(import,
                $$"""{"requestJson":[{"名称":"工作簿","附件":{{two}}}]}"""));
            Assert.Equal(PageImportError.Required, excel.Code);
            Assert.DoesNotContain(run.Trace, item => item.StartsWith("write:", StringComparison.Ordinal));

            await Run(create, $$"""{"name":"单附件","attachmentItems":{{one}}}""");
            await Run(create, """{"name":"无附件","attachmentItems":null}""");
            await Run(update, """{"id":"1","attachmentItems":[]}""");
            await Run(update, """{"id":"1","remark":"已补说明"}""");
            await Run(import, $$"""{"requestJson":[{"名称":"工作簿","附件":{{one}}}]}""");
            Assert.Equal(5, run.Trace.Count(item => item is "write:Insert" or "write:Update"));

            Task Run(RecordMutationOperation operation, string body) => run.Invoke(service, operation, run.Request(operation, body));
            async Task Require(RecordMutationOperation operation, string body)
            {
                var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => Run(operation, body));
                Assert.Equal("备注", rejected.RequiredFieldName);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>已发布 JSON 对象内的数组计数同时驱动详情显隐及生成服务的实际必填校验。</summary>
    [Fact]
    public async Task Nested_json_array_length_controls_visibility_and_required_writes()
    {
        var catalog = ArrayLengthCatalog();
        var table = catalog.ConfigTables.Single();
        var page = catalog.ConfigPages.Single();
        catalog.ConfigColumns.RemoveAll(column => column.Id == "16");
        catalog.ConfigColumns.Add(new() { Id = "16", ConfigTableId = table.Id, ColumnName = "review_payload", Name = "审核数据", LogicalType = "json" });
        var condition = """{"conditions":[{"field":"review_payload.items.length","operator":"gte","value":2},{"field":"reviewPayload.items.length","operator":"in","valueList":[2,3,4]}]}""";
        catalog.ConfigColumns.Single(column => column.Id == "13").Extra["visibleCondition"] = JsonSerializer.SerializeToElement(condition);

        await Probe(catalog, "nested-array-length");

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-required-nested-array-length");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        const string two = """{"items":[true,null]}""";
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            run.SeedRow = row => row.GetType().GetProperty("ReviewPayload")!.SetValue(row, two);
            var create = RecordMutationOperation.Create;
            var update = RecordMutationOperation.Update;

            var created = await Assert.ThrowsAsync<BusinessRuleException>(() => Run(create, new { name = "需备注", reviewPayload = two }));
            Assert.Equal("备注", created.RequiredFieldName);
            var updated = await Assert.ThrowsAsync<BusinessRuleException>(() => Run(update, new { id = "1" }));
            Assert.Equal("备注", updated.RequiredFieldName);
            Assert.DoesNotContain(run.Trace, item => item.StartsWith("write:", StringComparison.Ordinal));

            await Run(update, new { id = "1", reviewPayload = """{"items":[]}""" });
            await Run(create, new { name = "有备注", reviewPayload = two, remark = "已核对" });
            await Run(create, new { name = "文本没有数组长度", reviewPayload = """{"items":"文字说明"}""" });
            Assert.Equal(3, run.Trace.Count(item => item is "write:Insert" or "write:Update"));

            Task Run(RecordMutationOperation operation, object body) =>
                run.Invoke(service, operation, run.Request(operation, JsonSerializer.Serialize(body)));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>同一配置覆盖详情显隐、分组和保存时的必填判断。</summary>
    private static MetadataCatalog ArrayLengthCatalog()
    {
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        page.IsNew = page.IsCopy = page.IsImport = 1;
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "attachment_items", Name = "附件",
            LogicalType = "string", ColumnLength = "max", ControlKind = "Upload", ControlDetail = "4"
        });
        catalog.ConfigPageColumns.Add(new() { Id = "116", ConfigPageId = page.Id, ConfigColumnId = "16", IsShow = 1, IsEdit = 1 });
        var remark = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13");
        remark.IsRequired = 1;
        remark.Extra["detailGroupKey"] = JsonSerializer.SerializeToElement("review");
        page.Extra["detailLayout"] = JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"review","name":"附件说明"}]}""");
        catalog.ConfigColumns.Single(column => column.Id == "13").Extra["visibleCondition"] = JsonSerializer.SerializeToElement(
            """{"conditions":[{"field":"attachment_items.length","operator":"gte","value":2},{"field":"attachmentItems.length","operator":"in","valueList":["2","3","4"]}]}""");
        return catalog;
    }

    /// <summary>字段和分组按当前下拉值读取显示名，同时保留响应中的只读回显。</summary>
    [Fact]
    public Task Original_field_and_group_follow_the_current_constant_display()
    {
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "status", LogicalType = "int64", ControlKind = "ConstDownList",
            Name = "状态", ControlDetail = "启用|9007199254740993,停用|9007199254740992"
        });
        var status = new PageColumnMetadata { Id = "116", ConfigPageId = page.Id, ConfigColumnId = "16", IsShow = 1, IsEdit = 1 };
        status.Extra["controlDetail"] = JsonSerializer.SerializeToElement("启用选项|9007199254740993,停用选项|9007199254740992");
        catalog.ConfigPageColumns.Add(status);
        catalog.ConfigColumns.Single(column => column.Id == "13").Extra["visibleCondition"] =
            JsonSerializer.SerializeToElement("""{"conditions":[{"field":"statusShow","operator":"in","valueList":["启用","7"]}]}""");
        page.Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("statusShow === '启用'");
        var remark = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13");
        remark.IsRequired = 1;
        remark.Extra["detailGroupKey"] = JsonSerializer.SerializeToElement("review");
        page.Extra["detailLayout"] = JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"review","name":"审批备注"}]}""");
        return Probe(catalog, "constant-display");
    }

    /// <summary>同一日期条件在平台和独立应用的日期响应及表单编辑值上保持一致。</summary>
    [Fact]
    public async Task Original_field_and_group_compare_calendar_values_across_host_formats()
    {
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        foreach (var (id, column, logical, control) in new[]
        {
            ("16", "opens_day", "date", "date"),
            ("17", "opens_at", "datetime", "date_time"),
            ("18", "report_month", "date", "month")
        })
        {
            catalog.ConfigColumns.Add(new() { Id = id, ConfigTableId = "1", ColumnName = column, LogicalType = logical,
                ColumnType = logical, ControlKind = control });
            catalog.ConfigPageColumns.Add(new() { Id = "1" + id, ConfigPageId = page.Id, ConfigColumnId = id, IsEdit = 1 });
        }
        const string condition = """
                {"conditions":[{"field":"opens_day","operator":"in","valueList":["2026-11-24"]},
                {"field":"opensAt","operator":"eq","value":"2026-11-24 09:12:13.123456"},
                {"field":"reportMonth","operator":"eq","value":"2026-11-01"}]}
                """;
        catalog.ConfigColumns.Single(column => column.ColumnName == "remark").Extra["visibleCondition"] =
            JsonSerializer.SerializeToElement(condition);
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "900", name = "审批日期", configPageId = page.Id, place = "EditAndGrid",
            visibleScheme = "Normal", visibleRuleJson = condition, actionType = 1, saveOption = "NotSave"
        }));
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13").Extra["detailGroupKey"] = JsonSerializer.SerializeToElement("review");
        page.Extra["detailLayout"] = JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"review","name":"审批备注"}]}""");
        await Probe(catalog, "calendar");
    }

    /// <summary>原时刻和可跨日的 TIME 在详情规则与两个按钮显示入口上使用相同的类型。</summary>
    [Fact]
    public Task Original_field_group_and_buttons_compare_clock_and_duration()
    {
        var catalog=GeneratorTests.Catalog();
        var page=catalog.ConfigPages.Single();
        catalog.ConfigColumns.Add(new(){Id="16",ConfigTableId="1",ColumnName="opens_at",LogicalType="time",ControlKind="time"});
        catalog.ConfigColumns.Add(new(){Id="17",ConfigTableId="1",ColumnName="elapsed",LogicalType="time"});
        foreach(var id in new[]{"16","17"})
            catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId=page.Id,ConfigColumnId=id,IsEdit=1,IsShow=1});
        const string condition="""
            {"conditions":[{"field":"opens_at","operator":"in","valueList":["12:34"]},
            {"field":"elapsed","operator":"lt","value":"-30:01:02.123455"}]}
            """;
        catalog.ConfigColumns.Single(column=>column.ColumnName=="remark").Extra["visibleCondition"]=JsonSerializer.SerializeToElement(condition);
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="13").Extra["detailGroupKey"]=JsonSerializer.SerializeToElement("review");
        page.Extra["detailLayout"]=JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"review","name":"审批备注"}]}""");
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id="900",name="核对时间",configPageId=page.Id,place="EditAndGrid",visibleScheme="Normal",
            visibleRuleJson=condition,actionType=1,saveOption="NotSave"
        }));
        return Probe(catalog,"typed-time");
    }

    [Theory]
    [InlineData("CheckBox")]
    [InlineData("ConstList")]
    [InlineData("ConstDownList")]
    public async Task Actual_original_fields_tabs_and_buttons_use_declared_boolean_types(string control)
    {
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "approval_flag", Name = "审批标志",
            LogicalType = "bool", ControlKind = control,
            ControlDetail = control == "CheckBox" ? "" : "同意|1,否决|0"
        });
        catalog.ConfigPageColumns.Add(new() { Id = "116", ConfigPageId = page.Id, ConfigColumnId = "16", IsShow = 1, IsEdit = 1 });
        var remark = catalog.ConfigColumns.Single(column => column.ColumnName == "remark");
        const string columnRule = """{"conditions":[{"field":"approval_flag","operator":"eq","value":true}]}""";
        const string buttonRule = """{"conditions":[{"field":"approvalFlag","operator":"in","valueList":[true]}]}""";
        remark.Extra["visibleCondition"] = JsonSerializer.SerializeToElement(columnRule);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == remark.Id).Extra["detailGroupKey"] = JsonSerializer.SerializeToElement("review");
        page.Extra["detailLayout"] = JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"review","name":"审批备注"}]}""");
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "900", name = "审批动作", configPageId = page.Id, place = "EditAndGrid",
            visibleScheme = "Normal", visibleRuleJson = buttonRule, actionType = 1, saveOption = "NotSave"
        }));

        // 服务端记录值为 bool。对照两个原规则的真实执行结果。
        var column = ButtonVisibilityRule.Compile(columnRule);
        var button = ButtonVisibilityRule.Compile(buttonRule);
        Assert.True(column.Matches(new Dictionary<string, object?> { ["approval_flag"] = true }));
        Assert.False(button.Matches(new Dictionary<string, object?> { ["approvalFlag"] = false }));

        await Probe(catalog, "boolean");
    }

    /// <summary>核对字符串 ID、JSON 子字段及规则数值常量的精度。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task Original_visibility_distinguishes_adjacent_ids_and_exact_numeric_rules(bool jsonMember, bool physicalName, bool javaName=false)
    {
        const long lower = 9007199254740992;
        const long expected = 9007199254740993;
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        catalog.ConfigColumns.Add(new() { Id = "16", ConfigTableId = "1", ColumnName = javaName ? "owner_ID" : "owner_id", LogicalType = "int64", Name = "归属 ID" });
        catalog.ConfigPageColumns.Add(new() { Id = "116", ConfigPageId = page.Id, ConfigColumnId = "16", IsShow = 1, IsEdit = 1 });
        var owner = physicalName ? "owner_id" : "ownerId";
        var payload = physicalName ? "approval_payload" : "approvalPayload";
        var columnRule = """{"conditions":[{"field":"ownerId","operator":"eq","value":9007199254740993}]}"""
            .Replace("ownerId", owner, StringComparison.Ordinal);
        if (jsonMember)
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = "17", ConfigTableId = "1", ColumnName = javaName ? "approval_PAYLOAD" : "approval_payload", LogicalType = "json", Name = "审批参数", ControlKind = "TextArea",
                ColumnLength = "max"
            });
            catalog.ConfigPageColumns.Add(new() { Id = "117", ConfigPageId = page.Id, ConfigColumnId = "17", IsShow = 0, IsEdit = 1 });
            columnRule = columnRule.Replace(owner, payload + ".review.owner", StringComparison.Ordinal);
        }
        var buttonRule = """{"groups":[{"logic":"AND","conditions":[{"field":"ownerId","operator":"in","valueList":[9007199254740993,9007199254740996]}]}]}"""
            .Replace("ownerId", jsonMember ? payload + ".review.owner" : owner, StringComparison.Ordinal);
        catalog.ConfigColumns.Single(column => column.ColumnName == "remark").Extra["visibleCondition"] =
            JsonSerializer.SerializeToElement(columnRule);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13").Extra["detailGroupKey"] = JsonSerializer.SerializeToElement("review");
        page.Extra["detailLayout"] = JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"review","name":"审批备注"}]}""");
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "900", name = "审批动作", configPageId = page.Id, place = "EditAndGrid",
            visibleScheme = javaName ? "AlwaysVisible" : "Normal", visibleRuleJson = buttonRule, actionType = 1, saveOption = "NotSave"
        }));
        foreach (var text in new[] { columnRule, buttonRule })
        {
            var rule = ButtonVisibilityRule.Compile(text);
            Assert.False(rule.Matches(Record(lower)));
            Assert.True(rule.Matches(Record(expected)));
        }
        if (javaName)
            page.Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("ownerId == 9007199254740993");
        var model = GenerationModel.Create(catalog, "Example.RuleFieldNames");
        var table = model.Tables.Single();
        var plan = ReadProjectionCompilation.ForPage(model, table, table.Pages.Single());
        Assert.True(plan.List.CanCompile, string.Join("；", plan.List.Gaps.Select(gap => gap.Reason)));
        Assert.True(plan.Detail.CanCompile, string.Join("；", plan.Detail.Gaps.Select(gap => gap.Reason)));
        Assert.Contains(plan.List.Dependencies, dependency => dependency.ColumnId == (jsonMember ? "17" : "16"));
        if (jsonMember)
        {
            Assert.Contains(plan.List.OutputFields, field => field.JsonName == (javaName ? "approvalPAYLOAD" : "approvalPayload"));
            Assert.Contains(plan.Detail.Dependencies, dependency => dependency.ColumnId == "17");
        }
        await Probe(catalog, (javaName ? "java-" : "") + (jsonMember ? "json-numeric" : "numeric"));

        Dictionary<string, object?> Record(long id) => new()
        {
            [owner] = id, [payload] = JsonSerializer.SerializeToElement(new { review = new { owner = id } })
        };
    }

    /// <summary>原文字与空白条件须在服务端和生成页面得到一致结果。</summary>
    [Fact]
    public async Task Original_visibility_compares_text_and_blank_values_as_the_server()
    {
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        const string columnRule = """{"conditions":[{"field":"name","operator":"lt","value":"a"}]}""";
        const string buttonRule = """{"conditions":[{"field":"name","operator":"in","valueList":["A","é","\u00a0",null]}]}""";
        catalog.ConfigColumns.Single(column => column.ColumnName == "remark").Extra["visibleCondition"] =
            JsonSerializer.SerializeToElement(columnRule);
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13").Extra["detailGroupKey"] = JsonSerializer.SerializeToElement("review");
        page.Extra["detailLayout"] = JsonSerializer.SerializeToElement(
            """{"version":1,"mode":"tabs","groups":[{"key":"review","name":"审批备注"}]}""");
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new
        {
            id = "900", name = "审批动作", configPageId = page.Id, place = "EditAndGrid",
            visibleScheme = "Normal", visibleRuleJson = buttonRule, actionType = 1, saveOption = "NotSave"
        }));

        var column = ButtonVisibilityRule.Compile(columnRule);
        var button = ButtonVisibilityRule.Compile(buttonRule);
        foreach (var (name, showColumn, showButton) in new (string, bool, bool)[]
        {
            ("A", true, true), ("a", false, false), ("e\u0301", false, false), ("\u00e9", false, true),
            ("\u00a0", false, true), ("\u001c", true, true), ("", true, true), ("\u202f", false, false)
        })
        {
            var record = new Dictionary<string, object?> { ["name"] = name };
            Assert.Equal(showColumn, column.Matches(record));
            Assert.Equal(showButton, button.Matches(record));
        }
        await Probe(catalog, "text");
    }

    /// <summary>修改原编辑器的一行不得覆盖其它操作数、嵌套分组或数字字面量。</summary>
    [Theory]
    [InlineData("button")]
    [InlineData("column")]
    public Task Original_editor_preserves_unedited_rule_values(string editor) =>
        Probe(GeneratorTests.Catalog(), "editor-" + editor);

    /// <summary>实际挂载生成的列表及详情，以独立原运行时执行规则。</summary>
    private static async Task Probe(MetadataCatalog catalog, string scenario)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-visibility");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, directory, "Example.OriginalVisibility");
            var start = NonRedundantApplicationFixture.Start("node", directory);
            start.ArgumentList.Add(Path.Combine(NonRedundantApplicationFixture.TestDirectory(), "OriginalVisibilityProbe.mjs"));
            start.ArgumentList.Add(directory);
            start.ArgumentList.Add(scenario);
            using var process = System.Diagnostics.Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (Exception error) { await SharedSourceBuildGate.StopOwnProcessAsync(process, stdout, stderr, error); throw; }
            Assert.True(process.ExitCode == 0, await stdout + await stderr);
        }
        finally
        {
            if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }
}
