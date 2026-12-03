using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class CheckboxFilterDefaultsGenerationTests
{
    /// <summary>实际完整包的 Vue 首次请求、原复选绑定和重置共享同一个源字段和数组合同。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Checkbox_defaults_keep_typed_options_and_the_source_key_in_first_request(bool nonRedundant)
    {
        var catalog = RedundantMultiNameCacheTests.Published(nonRedundant
            ? NonRedundantMultiSelectionTests.Catalog() : GeneratedMultiSelectContractTests.Catalog());
        var relation = catalog.ConfigColumns.Single(column => column.Id == "25");
        var relationField = catalog.ConfigPageColumns.Single(field => field.ConfigPageId == "201" && field.ConfigColumnId == "25");
        relation.Extra["filterControlKind"] = JsonSerializer.SerializeToElement("CheckBox");
        relationField.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        relationField.Extra["queryDefaultValue"] = JsonSerializer.SerializeToElement("""["1","9007199254740993"]""");
        Add("51", "billing_month", "string", "month", "本月|2026-10,下月|2026-11", "today");
        Add("52", "event_time", "datetime", "date_time", "上午|2026-10-20 09:30:00,下午|2026-10-20 17:15:00,昨天|2026-10-19", "today");
        Add("53", "priority", "int32", "ConstList", "高|2,低|1", "2.0");
        Add("54", "reference_no", "int64", "ConstList", "甲|9007199254740993,乙|9007199254740994", "9007199254740993");
        Add("55", "is_active", "bool", "CheckBox", "", nonRedundant ? "true" : "0");
        Add("56", "is_archived", "bool", "Text", "已归档|true,未归档|false", "false", multiple: false, pageControl: "ConstList");
        Add("57", "enabled_flag", "bool", "Text", "停用|0,启用|1", "0", multiple: false, pageControl: "ConstDownList");
        Add("58", "verified_flag", "bool", "CheckBox", "", nonRedundant ? "true" : "0", multiple: false);
        Add("59", "approved_flag", "bool", "Text", "", "1", multiple: false, pageControl: "CheckBox");
        Add("60", "constant_priority", "int32", "ConstDownList", "高|02,低|1", "02", multiple: false);
        Add("61", "constant_reference", "int64", "ConstList", "甲|9007199254740993,乙|9007199254740994", "9007199254740993", multiple: false);
        Add("62", "exact_amount", "decimal", "Text", "", "12345678901234567890.12345678", multiple: false);
        Add("63", "amount_option", "decimal", "ConstList", "甲|9007199254740993.50,乙|9007199254740993.51", "9007199254740993.5", multiple: false);
        Add("64", "amount_dropdown", "decimal", "ConstDownList", "甲|-9007199254740993.50,乙|-9007199254740993.51", "-9007199254740993.51", multiple: false);
        Add("65", "amount_checkbox", "decimal", "ConstList", "甲|9007199254740993.50,乙|9007199254740993.51",
            """[9007199254740993.50,"9007199254740993.51"]""");
        Add("66", "rank_filter", "int32", "ConstDownList", "低|-1200,高|2147483647", """[-1200.0,"2147483647"]""");
        Add("67", "amount_single_checkbox", "decimal", "ConstDownList", "甲|9007199254740993.50,乙|9007199254740993.51", "9007199254740993.5100");
        Add("68", "blank_ratio", "double", "ConstList", "甲|1.5,乙|2.75", " \t\u3000");
        Add("69", "blank_boolean", "bool", "ConstList", "否|false,是|true", "\t ");
        Add("70", "blank_priority", "int32", "ConstDownList", "甲|1,乙|2", " \u001f ");
        Add("71", "blank_code", "string", "ConstList", "甲|001,乙|010", "\u3000");
        Add("72", "literal_code", "string", "ConstList", "保留| 001 ,乙|010", " 001 ");
        Add("73", "hard_space_code", "string", "ConstList", "保留|\u00a0,乙|010", "\u00a0");
        Add("74", "blank_plain", "string", "Text", "", "\u001d", multiple: false);
        Add("75", "double_options", "double", "ConstList", "负值|-1.25e-12,最大值|1.7976931348623157e308",
            """["-1.250e-12",1.7976931348623157e308]""");
        Add("76", "double_dropdown", "double", "ConstDownList", "负值|-1.25e-12,最大值|1.7976931348623157e308",
            "-1.250e-12", multiple: false);
        Add("77", "double_input", "double", "Text", "", "+1.250e-12", multiple: false);
        Add("78", "standard_flags", "bool", "CheckBox", "", """[true,"0"]""");
        Add("79", "constant_flags", "bool", "ConstList", "停用|false,启用|true", """["1",false]""");
        Add("80", "override_flags", "bool", "Text", "停用|false,启用|1", """["0",true]""", pageControl: "ConstList");
        Add("81", "plain_string_flags", "bool", "Text", "停用|0,启用|1", "[false,true]", pageControl: "ConstDownList");
        Add("82", "wide_references", "int64", "ConstList",
            "奇数|9007199254740993,偶数|9007199254740994,最小值|-9223372036854775808,最大值|9223372036854775807",
            """[9007199254740993,"+09007199254740994",-9223372036854775808,"9223372036854775807"]""");
        Add("83", "wide_input", "int64", "Text", "", "+09007199254740993", multiple: false);
        Add("84", "text_choices", "string", "ConstList", "状态|处理中,编码| 甲|乙 ", """["处理中"," 甲|乙 "]""");
        Add("85", "literal_brackets", "string", "Text", "原样|[\"A\"],普通|A", """["A"]""", pageControl: "ConstList");
        Add("86", "override_text_choices", "string", "Text", "甲|A%,乙| 复核 ", """["A%"," 复核 "]""", pageControl: "ConstDownList");
        Add("87", "empty_text_choices", "string", "ConstList", "有限|A,停用|B", "[]");
        Add("88", "bracket_code", "string", "ConstList", "编码|[7],默认|7", "[7]");
        Add("89", "legacy_bracket_text", "string", "ConstList", "普通|A", "[暂存");
        Add("90", "legacy_unlisted_array", "string", "ConstList", "普通|A", """["旧值","A"]""");
        Add("91", "event_days", "date", "date", "周一|2026-10-19,周二|2026-10-20", """["2026-10-20","2026-10-19"]""");
        Add("92", "event_moments", "datetime", "date_time", "开始|2026-10-20 09:30:00.123456,完成|2026-10-21 10:15:00",
            """["2026-10-20 09:30:00.123456","2026-10-21 10:15:00"]""");
        Add("93", "billing_month_choices", "string", "month", "本月|2026-10,下月|2026-11", """["2026-10","2026-11"]""");
        Add("94", "clock_choices", "time", "time", "开始|08:05:00.000001,完成|17:30", """["08:05:00.000001","17:30"]""");
        Add("95", "duration_choices", "time", "Text", "欠时|-02:30:00,结转|26:01:00.123456",
            """["-02:30:00","26:01:00.123456"]""");

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-checkbox-filter-defaults");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            Assert.True(new ApplicationPackager().Create(catalog, output, "Example.FilterDefaults",
                NonRedundantApplicationFixture.Root()).FrontendIncluded);
            await RunVue(output, nonRedundant);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(output, boundary); }

        void Add(string id, string name, string type, string kind, string detail, string value,
            bool multiple = true, string? pageControl = null)
        {
            var column = new Metarill.Core.Metadata.ColumnMetadata
            {
                Id = id, ConfigTableId = "2", YzProjectId = catalog.YzProjectId,
                ColumnName = name, Name = name, LogicalType = type, ControlKind = kind, ControlDetail = pageControl is null ? detail : ""
            };
            if (multiple) column.Extra["filterControlKind"] = JsonSerializer.SerializeToElement("CheckBox");
            catalog.ConfigColumns.Add(column);
            var field = new Metarill.Core.Metadata.PageColumnMetadata
            {
                Id = "10" + id, ConfigPageId = "201", ConfigColumnId = id, YzProjectId = catalog.YzProjectId, IsShow = 1,
                Extra = new()
                {
                    ["isSearch"] = JsonSerializer.SerializeToElement(1),
                    ["queryDefaultValue"] = JsonSerializer.SerializeToElement(value)
                }
            };
            if (pageControl is not null)
            {
                field.Extra["controlKind"] = JsonSerializer.SerializeToElement(pageControl);
                field.Extra["controlDetail"] = JsonSerializer.SerializeToElement(detail);
            }
            catalog.ConfigPageColumns.Add(field);
        }
    }

    /// <summary>挂载原模板生成的实际 Vue，网络调用由本地测试夹具记录。</summary>
    private static async Task RunVue(string output, bool nonRedundant, [CallerFilePath] string source = "")
    {
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(source)!, "CheckboxFilterDefaultsProbe.mjs"));
        start.ArgumentList.Add(output);
        start.ArgumentList.Add(nonRedundant ? "nonredundant" : "redundant");
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (Exception error) { await SharedSourceBuildGate.StopOwnProcessAsync(process, stdout, stderr, error); throw; }
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }
}
