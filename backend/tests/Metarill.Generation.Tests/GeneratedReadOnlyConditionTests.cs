using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>实际生成/挂载原Vue详情，复合只读条件只增加必要读取依赖，不改变页面结构与权限门禁。</summary>
public sealed class GeneratedReadOnlyConditionTests
{
    /// <summary>字段物理名及entity前缀均绑定真实JSON属性，仅详情可读条件列不能顺便进入列表。</summary>
    [Fact]
    public async Task Composite_condition_mounts_original_page_and_tracks_only_its_detail_dependencies()
    {
        var catalog=Catalog();catalog.ConfigPages[0].Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement("locked || (this.entity.approval_state === '已审' && entity.name != '允许')");
        var model=GenerationModel.Create(catalog,"Example.Readonly");var table=model.Tables.Single();var page=table.Pages.Single();var compiled=PageReadOnlyCompilation.Compile(page)!;
        Assert.Contains("this.entity.approvalState",compiled.JavaScript);Assert.DoesNotContain("approval_state",compiled.JavaScript);Assert.Equal(new[]{"locked","approvalState","name"},compiled.Dependencies.Select(column=>column.JsonName));
        var projection=ReadProjectionCompilation.ForPage(model,table,page);Assert.True(projection.Detail.CanCompile);Assert.True(projection.List.CanCompile);
        Assert.Equal(new[]{"12","16","17"},projection.Detail.Dependencies.Where(dependency=>dependency.Reasons.Any(reason=>reason.Contains("主子只读",StringComparison.Ordinal))).Select(dependency=>dependency.ColumnId).Order());
        Assert.DoesNotContain(projection.List.OutputFields,field=>field.JsonName is "locked" or "approvalState");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-generated-readonly");var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,model.Namespace);var path=Path.Combine(output,"frontend/pages/yzp/customer-detail-101.vue");var first=await File.ReadAllTextAsync(path);
            new CSharpGenerator().Generate(catalog,output,model.Namespace);Assert.Equal(first,await File.ReadAllTextAsync(path));
            await Probe(output);
        }
        finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }
    /// <summary>坏表达式或未知字段仍在生成阶段拒绝，不能把脚本直接插入computed。</summary>
    [Theory][InlineData("locked || sideEffect()")][InlineData("locked = true")][InlineData("missing")][InlineData("this.entity.constructor")][InlineData("name.value")][InlineData("name.length")][InlineData("locked; globalThis.injected=true")]
    public void Unsafe_or_unbound_expression_remains_a_generation_error(string condition)
    {
        var catalog=Catalog();catalog.ConfigPages[0].Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement(condition);
        var model=GenerationModel.Create(catalog,"Example.Readonly");Assert.Throws<InvalidOperationException>(()=>PageReadOnlyCompilation.Compile(model.Tables.Single().Pages.Single()));
        Assert.False(ReadProjectionCompilation.ForPage(model,model.Tables.Single(),model.Tables.Single().Pages.Single()).Detail.CanCompile);
    }
    /// <summary>附件数组长度在原详情中参加只读筛选，同页大整数阈值沿既有精确比较。</summary>
    [Fact]
    public async Task Attachment_array_length_controls_generated_detail_readonly()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="gallery_images",LogicalType="text",ControlKind="MultiImage"});
        catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",ColumnName="limit_count",LogicalType="int64"});
        foreach (var id in new[]{"18","19"})
            catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsEdit=1});
        catalog.ConfigPages.Single().Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("gallery_images.length > limitCount || locked");
        var boundary = Path.Combine(Path.GetTempPath(),"metarill-array-length-readonly");
        var output = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.ArrayLengthReadonly");
            await Probe(output,"array-length");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output,boundary);
        }
    }

    /// <summary>原详情按时刻及有符号时长比较，同时保留逻辑选择和精确整数。</summary>
    [Fact]
    public async Task Original_detail_time_conditions_preserve_typed_operands_and_null()
    {
        var catalog=Catalog();
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="opens_at",LogicalType="time",ControlKind="time"});
        catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",ColumnName="elapsed",LogicalType="time"});
        catalog.ConfigColumns.Add(new(){Id="20",ConfigTableId="1",ColumnName="owner_id",LogicalType="int64"});
        foreach(var id in new[]{"18","19","20"})catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsEdit=1});
        catalog.ConfigPages.Single().Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement(
            "(opensAt || '00:00') === '12:34' && elapsed < '-30:01:02.123455' && owner_id === 9007199254740993");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-time-readonly");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.TimeReadonly");
            await Probe(output,"typed-time");
        }
        finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>普通日期与月份沿原详情实际回显参加同一个只读表达式。</summary>
    [Fact]
    public async Task Original_detail_date_conditions_match_both_host_formats()
    {
        var catalog=Catalog();
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="business_day",LogicalType="date",ControlKind="date"});
        catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",ColumnName="billing_month",LogicalType="datetime",ControlKind="Month"});
        foreach(var id in new[]{"18","19"})
            catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsEdit=1});
        catalog.ConfigPages.Single().Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement(
            "(business_day || '2027-02-01') === '2027-02-03' && billingMonth === '2027-02-01T08:09:10.123456'");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-date-readonly");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.DateReadonly");
            await Probe(output,"typed-date");
        }
        finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>原详情日期时间跨两种响应格式比较，保留实际回显的精度和操作数类型。</summary>
    [Fact]
    public async Task Original_detail_datetime_conditions_compare_the_available_precision()
    {
        var catalog=Catalog();
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="opens_at",LogicalType="datetime",ControlKind="date_time"});
        catalog.ConfigColumns.Add(new(){Id="19",ConfigTableId="1",ColumnName="closes_at",LogicalType="timestamp"});
        foreach(var id in new[]{"18","19"})
            catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsEdit=1});
        catalog.ConfigPages.Single().Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement(
            "(closes_at || '2027-02-03T04:05:06') === opensAt");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-datetime-readonly");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.DateTimeReadonly");
            await Probe(output,"typed-datetime");
        }
        finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>单字段只读取实际回显，空条件不插入表达式；JSON 路径只投影其根列。</summary>
    [Fact]
    public void Simple_field_and_declared_json_path_have_fixed_narrow_bindings()
    {
        var catalog=Catalog();var page=catalog.ConfigPages[0];Assert.Null(Compile());
        page.Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement("locked");
        var scalar=Compile()!;
        Assert.Contains("""Boolean(this.id) && (["locked"].some(""",scalar.JavaScript);
        Assert.EndsWith("|| (this.entity.locked))",scalar.JavaScript);
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="payload",LogicalType="json"});catalog.ConfigPageColumns.Add(new(){Id="118",ConfigPageId="101",ConfigColumnId="18"});
        page.Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement("payload.locked && payload.flags.active");var condition=Compile()!;Assert.Single(condition.Dependencies);Assert.Equal("payload",condition.Dependencies[0].JsonName);Assert.True(condition.UsesObjectPaths);Assert.Contains("this.originalReadOnlyPath(\"payload\",[\"flags\",\"active\"])",condition.JavaScript);
        PageReadOnlyCompilation? Compile()=>PageReadOnlyCompilation.Compile(GenerationModel.Create(catalog,"Example.Readonly").Tables.Single().Pages.Single());
    }
    /// <summary>原详情读取对象及历史JSON文本，坏对象不会让页面崩溃或开放写入；回显不会触发第二次自动保存。</summary>
    [Fact]
    public async Task Json_readonly_and_form_autosave_respect_actual_edits()
    {
        var catalog=Catalog();
        catalog.ConfigColumns.Add(new(){Id="18",ConfigTableId="1",ColumnName="payload",LogicalType="json"});
        catalog.ConfigPageColumns.Add(new(){Id="118",ConfigPageId="101",ConfigColumnId="18"});
        catalog.ConfigPages[0].Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement("payload.flags.locked === true");
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="12").Extra["isAutoSaveAfterChange"]=JsonSerializer.SerializeToElement(1);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-json-readonly-form");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.ReadonlyForm");
            await Probe(output,"json-form");
        }
        finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>实际生成的详情与服务端用同一语义比较 JSON 内部数值，并区分数字、文本和空值。</summary>
    [Fact]
    public async Task Json_readonly_keeps_exact_numeric_leaves_and_original_value_types()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Add(new() { Id = "18", ConfigTableId = "1", ColumnName = "payload", LogicalType = "json" });
        catalog.ConfigPageColumns.Add(new() { Id = "118", ConfigPageId = "101", ConfigColumnId = "18", IsEdit = 1 });
        const string expression = "(payload.account.id === 9007199254740993 && payload.amount >= 0.10000000000000000001) || payload.locked === true";
        catalog.ConfigPages.Single().Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(expression);
        var cases = new (string Json, bool ReadOnly)[]
        {
            ("""{"account":{"id":9007199254740992},"amount":0.10000000000000000002,"locked":false}""", false),
            ("""{"account":{"id":9007199254740993},"amount":0.10000000000000000000,"locked":false}""", false),
            ("""{"account":{"id":9007199254740993},"amount":0.10000000000000000001,"locked":false}""", true),
            ("""{"account":{"id":9007199254740993},"amount":1.0000000000000000001e-1,"locked":false}""", true),
            ("""{"account":{"id":"9007199254740993"},"amount":0.10000000000000000001,"locked":false}""", false),
            ("""{"account":{"id":null},"amount":null,"locked":"true"}""", false),
            ("""{"account":{"id":null},"amount":null,"locked":true}""", true)
        };
        var server = Metarill.Core.Metadata.ReadOnlyConditionRule.Compile(expression);
        foreach (var (json, expected) in cases)
        {
            using var document = JsonDocument.Parse(json);
            Assert.Equal(expected, server.IsReadOnly(new Dictionary<string, object?> { ["payload"] = document.RootElement }));
        }

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-json-precision-readonly");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.JsonPrecisionReadonly");
            var browserCases = cases.Select(item => new { json = item.Json, readOnly = item.ReadOnly });
            await File.WriteAllTextAsync(Path.Combine(output, "json-readonly-probe.json"), JsonSerializer.Serialize(browserCases));
            await Probe(output, "json-precision");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    /// <summary>当前详情及持久记录都把 JSON 对象内的数组长度与普通 length 属性按实际类型比较。</summary>
    [Fact]
    public async Task Nested_json_array_length_controls_generated_detail_readonly()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Add(new() { Id = "18", ConfigTableId = "1", ColumnName = "payload", LogicalType = "json" });
        catalog.ConfigPageColumns.Add(new() { Id = "118", ConfigPageId = "101", ConfigColumnId = "18", IsEdit = 1 });
        const string expression = "payload.items.length === 2";
        catalog.ConfigPages.Single().Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(expression);
        var cases = new (string Json, bool ReadOnly)[]
        {
            ("""{"items":[]}""", false),
            ("""{"items":[true,null]}""", true),
            ("""{"items":{"length":2}}""", true),
            ("""{"items":{"length":"2"}}""", false),
            ("""{"items":[2,3,4]}""", false),
            ("""{"items":[9,8]}""", true)
        };
        var server = ReadOnlyConditionRule.Compile(expression);
        foreach (var (json, expected) in cases)
        {
            using var document = JsonDocument.Parse(json);
            Assert.Equal(expected, server.IsReadOnly(new Dictionary<string, object?> { ["payload"] = document.RootElement }));
        }
        using var invalid = JsonDocument.Parse("""{"items":"文字说明"}""");
        Assert.Throws<ArgumentException>(() => server.IsReadOnly(new Dictionary<string, object?> { ["payload"] = invalid.RootElement }));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-json-length-readonly");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.JsonLengthReadonly");
            await File.WriteAllTextAsync(Path.Combine(output, "json-readonly-probe.json"),
                JsonSerializer.Serialize(cases.Select(item => new { json = item.Json, readOnly = item.ReadOnly })));
            await Probe(output, "nested-array-length");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    /// <summary>真实生成详情在原自动保存的两笔请求之间保留本地编辑，回显与撤权仍走原规则。</summary>
    [Fact]
    public async Task Autosave_keeps_edits_made_while_the_previous_save_is_in_flight()
    {
        var catalog = Catalog();
        catalog.ConfigPages.Single().Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("locked");
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="12").Extra["isAutoSaveAfterChange"] = JsonSerializer.SerializeToElement(1);
        var boundary = Path.Combine(Path.GetTempPath(),"metarill-detail-autosave");
        var output = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.DetailAutosave");
            await Probe(output,"pending-autosave");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output,boundary);
        }
    }

    /// <summary>实际列表行内失焦保存支持连续编辑，未再次失焦时只保留表单草稿。</summary>
    [Fact]
    public async Task Inline_blur_preserves_pending_edits_and_saves_only_after_another_blur()
    {
        var catalog = Catalog();
        catalog.ConfigPages.Single().Extra["isListEdit"] = JsonSerializer.SerializeToElement(1);
        var boundary = Path.Combine(Path.GetTempPath(),"metarill-detail-inline-blur");
        var output = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.DetailInlineBlur");
            await Probe(output,"inline-blur");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output,boundary);
        }
    }

    /// <summary>浏览器需区别相邻的雪花ID，并让整数比较与同一 AST 的服务端结果一致。</summary>
    [Fact]
    public async Task Integer_readonly_conditions_preserve_adjacent_ids_and_decimal_thresholds()
    {
        var catalog=Catalog();
        foreach(var (id,name) in new[]{("18","owner_id"),("19","other_id")})
        {
            catalog.ConfigColumns.Add(new(){Id=id,ConfigTableId="1",ColumnName=name,LogicalType="int64"});
            catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsEdit=1});
        }
        const string rule="ownerId === 9007199254740993 || (ownerId > otherId && ownerId < 0.5)";
        catalog.ConfigPages[0].Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement(rule);
        var parsed=Metarill.Core.Metadata.ReadOnlyConditionRule.Compile(rule);
        Assert.True(parsed.IsReadOnly(new Dictionary<string,object?>{{"ownerId",9007199254740993L},{"otherId",9L}}));
        Assert.False(parsed.IsReadOnly(new Dictionary<string,object?>{{"ownerId",9007199254740992L},{"otherId",9L}}));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-readonly-int64");
        var output=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,output,"Example.ReadonlyInteger");
            await Probe(output,"int64");
        }
        finally{if(Directory.Exists(output))await TestDirectoryCleanup.DeleteAsync(output,boundary);}
    }

    /// <summary>原详情拿到高精度的 JSON 小数后，与服务端按同一个数值比较。</summary>
    [Fact]
    public async Task Decimal_readonly_conditions_use_exact_values_in_original_detail()
    {
        var catalog = Catalog();
        foreach (var (id, name, type) in new[] { ("18", "amount", "decimal"), ("19", "limit_amount", "decimal"),
                     ("20", "owner_id", "int64"), ("21", "round_limit", "int32"), ("22", "float_limit", "double") })
        {
            catalog.ConfigColumns.Add(new() { Id = id, ConfigTableId = "1", ColumnName = name, LogicalType = type });
            catalog.ConfigPageColumns.Add(new() { Id = "1" + id, ConfigPageId = "101", ConfigColumnId = id, IsEdit = 1 });
        }
        const string expression = "amount === 9007199254740992.123456789 || amount > limitAmount && amount < ownerId && limitAmount < roundLimit && amount < floatLimit";
        catalog.ConfigPages[0].Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(expression);
        var rule = Metarill.Core.Metadata.ReadOnlyConditionRule.Compile(expression);
        var values = new Dictionary<string, object?> { ["amount"] = 9007199254740992.123456789m, ["limitAmount"] = 9007199254740992.123456789m,
            ["ownerId"] = 9007199254740993L, ["roundLimit"] = 1, ["floatLimit"] = 1e22 };
        Assert.True(rule.IsReadOnly(values));
        values["amount"] = 9007199254740992.123456788m;
        Assert.False(rule.IsReadOnly(values));
        values["limitAmount"] = -0.5000000000000000000000000001m;
        Assert.True(rule.IsReadOnly(values));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-decimal-readonly");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.DecimalReadonly");
            await Probe(output, "decimal");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    /// <summary>复用同一批记录验证 C# 和实际生成详情对数值类型及逻辑运算的解释。</summary>
    [Theory]
    [InlineData("!amount && !ownerId", """{"amount":0,"ownerId":"0"}""", true)]
    [InlineData("amount === name", """{"amount":9007199254740992.123456789,"name":"9007199254740992.123456789"}""", false)]
    [InlineData("amount == name", """{"amount":9007199254740992.123456789,"name":" 9007199254740992.123456789 "}""", true)]
    [InlineData("amount == locked", """{"amount":1,"locked":true}""", true)]
    [InlineData("amount >= null && amount !== null", """{"amount":0}""", true)]
    [InlineData("amount <= 0 && amount === null", """{"amount":null}""", true)]
    [InlineData("(amount || ownerId) === 9007199254740993", """{"amount":0,"ownerId":"9007199254740993"}""", true)]
    [InlineData("(amount && name) === '甲'", """{"amount":0,"name":"甲"}""", false)]
    [InlineData("amount > name", """{"amount":9007199254740992.123456789,"name":"9007199254740992.123456788"}""", true)]
    public async Task Exact_number_rules_keep_scalar_types_and_selected_operands(string expression, string recordJson, bool expected)
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Add(new() { Id = "18", ConfigTableId = "1", ColumnName = "amount", LogicalType = "decimal",
            ControlKind = "ConstList", ControlDetail = "无|0,有|1" });
        catalog.ConfigColumns.Add(new() { Id = "19", ConfigTableId = "1", ColumnName = "owner_id", LogicalType = "int64" });
        foreach (var id in new[] { "18", "19" })
            catalog.ConfigPageColumns.Add(new() { Id = "1" + id, ConfigPageId = "101", ConfigColumnId = id, IsEdit = 1 });
        catalog.ConfigPages[0].Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(expression);

        using var record = JsonDocument.Parse(recordJson);
        var stored = record.RootElement.EnumerateObject().ToDictionary(item => item.Name,
            item => item.Name == "ownerId" ? (object?)long.Parse(item.Value.GetString()!, System.Globalization.CultureInfo.InvariantCulture) : item.Value);
        Assert.Equal(expected, Metarill.Core.Metadata.ReadOnlyConditionRule.Compile(expression).IsReadOnly(stored));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-exact-number-rules");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.ExactNumberRules");
            await File.WriteAllTextAsync(Path.Combine(output, "numeric-rule-probe.json"),
                JsonSerializer.Serialize(new { recordJson, expected }));
            await Probe(output, "numeric-value");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    /// <summary>原详情与服务端共用精确数值语义，包含普通数值字段、文本阈值和纯常量。</summary>
    [Theory]
    [InlineData("floatValue < 0.10000000000000001", """{"floatValue":0.1}""", true)]
    [InlineData("floatValue >= 0.10000000000000001", """{"floatValue":0.1}""", false)]
    [InlineData("smallCount === 1.00000000000000001", """{"smallCount":1}""", false)]
    [InlineData("9007199254740992 !== 9007199254740993", """{"name":"常量比较"}""", true)]
    [InlineData("(smallCount || 9007199254740993) > 9007199254740992", """{"smallCount":0}""", true)]
    [InlineData("(smallCount || 9007199254740993) > 9007199254740992", """{"smallCount":null}""", true)]
    [InlineData("(smallCount || 9007199254740993) > 9007199254740992", """{"smallCount":1}""", false)]
    [InlineData("smallCount < '1.00000000000000001'", """{"smallCount":1}""", true)]
    [InlineData("floatValue == name", """{"floatValue":0.1,"name":"0.10000000000000001"}""", false)]
    [InlineData("smallCount === name", """{"smallCount":1,"name":"1"}""", false)]
    [InlineData("smallCount == name", """{"smallCount":1,"name":"1"}""", true)]
    [InlineData("smallCount <= null && smallCount !== null", """{"smallCount":0}""", true)]
    [InlineData("name < 1", """{"name":"0.99999999999999999999999"}""", true)]
    [InlineData("name == 1", """{"name":"1.00000000000000001"}""", false)]
    [InlineData("(locked && smallCount) < name", """{"locked":true,"smallCount":1,"name":"1.00000000000000001"}""", true)]
    [InlineData("smallCount > name", """{"smallCount":1,"name":"未知"}""", true, true)]
    [InlineData("locked && smallCount > name", """{"locked":false,"smallCount":1,"name":"未知"}""", true, true, false)]
    [InlineData("!(locked || smallCount > name)", """{"locked":true,"smallCount":1,"name":"未知"}""", true, true, false)]
    [InlineData("locked && smallCount > name", """{"locked":false,"smallCount":1,"name":"0"}""", false, false, false)]
    [InlineData("!(locked || smallCount > name)", """{"locked":true,"smallCount":1,"name":"0"}""", false, false, false)]
    public async Task Native_number_rules_match_server_for_decimal_thresholds(
        string expression, string recordJson, bool expected, bool invalid = false, bool? expectedDraft = null)
    {
        var catalog = Catalog();
        foreach (var (id, name, type) in new[] { ("18", "float_value", "double"), ("19", "small_count", "int32") })
        {
            catalog.ConfigColumns.Add(new() { Id = id, ConfigTableId = "1", ColumnName = name, LogicalType = type });
            catalog.ConfigPageColumns.Add(new() { Id = "1" + id, ConfigPageId = "101", ConfigColumnId = id, IsEdit = 1 });
        }
        catalog.ConfigPages.Single().Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(expression);
        using var record = JsonDocument.Parse(recordJson);
        var stored = record.RootElement.EnumerateObject().ToDictionary(item => item.Name, item => item.Name switch
        {
            "floatValue" => (object?)item.Value.GetDouble(),
            "smallCount" => item.Value.ValueKind == JsonValueKind.Null ? null : item.Value.GetInt32(),
            _ => item.Value
        });
        var serverRule = Metarill.Core.Metadata.ReadOnlyConditionRule.Compile(expression);
        if (invalid) Assert.Throws<ArgumentException>(() => serverRule.IsReadOnly(stored));
        else Assert.Equal(expected, serverRule.IsReadOnly(stored));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-readonly-precise-literals");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.ReadonlyPreciseLiterals");
            await File.WriteAllTextAsync(Path.Combine(output, "numeric-rule-probe.json"),
                JsonSerializer.Serialize(new { recordJson, expected, expectedDraft }));
            await Probe(output, "numeric-value");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    /// <summary>没有显式数值的文本、布尔和空值规则也须与服务端判定一致。</summary>
    [Theory]
    [InlineData("name == locked", """{"name":" １ ","locked":true}""", true, false, false)]
    [InlineData("name == locked", """{"name":"待审","locked":true}""", true, true, false)]
    [InlineData("name <= null", """{"name":"0x10"}""", true, true, false)]
    [InlineData("name >= null", """{"name":"待审"}""", true, true, false)]
    [InlineData("name >= null", """{"name":""}""", true, false, true)]
    [InlineData("name < approvalState", """{"name":"2","approvalState":"10"}""", false, false, false)]
    [InlineData("(locked && name) == approvalState", """{"locked":false,"name":"其他","approvalState":"０"}""", true, false, false)]
    [InlineData("name === locked", """{"name":"1","locked":true}""", false, false, false)]
    public async Task Scalar_rules_without_numeric_fields_match_server_for_saved_details(
        string expression, string recordJson, bool expected, bool invalid, bool expectedDraft)
    {
        var catalog = Catalog();
        catalog.ConfigPages.Single().Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(expression);
        using var record = JsonDocument.Parse(recordJson);
        var stored = record.RootElement.EnumerateObject().ToDictionary(item => item.Name, item => (object?)item.Value);
        var serverRule = Metarill.Core.Metadata.ReadOnlyConditionRule.Compile(expression);
        if (invalid) Assert.Throws<ArgumentException>(() => serverRule.IsReadOnly(stored));
        else Assert.Equal(expected, serverRule.IsReadOnly(stored));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-readonly-scalar-rules");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.ReadonlyScalarRules");
            await File.WriteAllTextAsync(Path.Combine(output, "numeric-rule-probe.json"),
                JsonSerializer.Serialize(new { recordJson, expected, expectedDraft }));
            await Probe(output, "numeric-value");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    /// <summary>原布尔控件回显 0／1，详情只读规则仍按其声明的布尔类型求值。</summary>
    [Theory]
    [InlineData("CheckBox")]
    [InlineData("ConstList")]
    [InlineData("ConstDownList")]
    public async Task Boolean_option_conditions_use_the_declared_type_in_original_detail(string control)
    {
        var catalog = Catalog();
        var field = catalog.ConfigColumns.Single(column => column.ColumnName == "locked");
        field.ControlKind = control;
        if (control != "CheckBox") field.ControlDetail = "已锁定|1,未锁定|0";
        const string expression = "locked === true || (approvalState === '停用' && locked === null)";
        catalog.ConfigPages.Single().Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement(expression);
        var serverRule = Metarill.Core.Metadata.ReadOnlyConditionRule.Compile(expression);
        var values = new Dictionary<string, object?> { ["locked"] = true, ["approvalState"] = "待审" };
        Assert.True(serverRule.IsReadOnly(values));
        values["locked"] = false;
        Assert.False(serverRule.IsReadOnly(values));
        values["locked"] = null;
        values["approvalState"] = "停用";
        Assert.True(serverRule.IsReadOnly(values));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-boolean-readonly");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, output, "Example.BooleanReadonly");
            await Probe(output, "boolean-choice");
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    /// <summary>两个条件字段只在详情可读，列表没有该两列；不扩大现有页面读取上限。</summary>
    private static Metarill.Core.Metadata.MetadataCatalog Catalog()
    {
        var catalog=GeneratorTests.Catalog();
        foreach(var(id,name,type)in new[]{("16","locked","bool"),("17","approval_state","string")})
        {catalog.ConfigColumns.Add(new(){Id=id,ConfigTableId="1",ColumnName=name,LogicalType=type});catalog.ConfigPageColumns.Add(new(){Id="1"+id,ConfigPageId="101",ConfigColumnId=id,IsShow=0,IsEdit=1,Extra=new(){["isInGrid"]=JsonSerializer.SerializeToElement(0),["isInEdit"]=JsonSerializer.SerializeToElement(1)}});}
        return catalog;
    }
    /// <summary>执行实际Vue编译器和原详情方法；网络/权限仅为明确夹具，不宣称浏览器或Production身份验收。</summary>
    internal static async Task Probe(string output,string scenario="standard",[CallerFilePath]string source="")
    {
        var start=new ProcessStartInfo(Environment.GetEnvironmentVariable("NODE_HOST_PATH")??"node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(source)!,"GeneratedReadOnlyConditionProbe.mjs"));start.ArgumentList.Add(output);start.ArgumentList.Add(scenario);
        using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try{await process.WaitForExitAsync(timeout.Token);}catch{process.Kill(true);throw;}Assert.True(process.ExitCode==0,await stdout+await stderr);
    }
}
