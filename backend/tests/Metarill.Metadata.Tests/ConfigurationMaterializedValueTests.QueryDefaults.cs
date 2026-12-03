using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime.Metadata;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>原页面字段与 MCP 一起回滚非法默认值，原输入可在当前事务内修正。</summary>
    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, false)]
    [InlineData(false, "ConstList", false)]
    [InlineData(true, "ConstDownList", false)]
    [InlineData(false, "ConstList", true)]
    [InlineData(true, "ConstDownList", true)]
    public Task Integer_query_default_rejects_invalid_page_field_save(bool mcp, string? pageControl, bool checkboxArray) =>
        VerifyFilterDefaultSave(mcp, pageControl, checkboxArray, "int32", "int",
            checkboxArray ? "[42,1.5]" : "1.5", checkboxArray ? """["1,200",42.0]""" : "1,200");

    /// <summary>同一配置入口拒绝无法精确表示的小数，合法小数文本保持原保存值。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task Decimal_query_default_rejects_inexact_page_field_save(bool mcp, bool checkboxArray) =>
        VerifyFilterDefaultSave(mcp, "ConstList", checkboxArray, "decimal", "decimal",
            checkboxArray ? "[42,1e-40]" : "12345678901234567890123456789.01",
            checkboxArray ? """[9007199254740993.50,"9007199254740993.51"]""" : "9007199254740993.50");

    /// <summary>双精度默认值按实际控件校验，拒绝非有限值、溢出及非零下溢。</summary>
    [Theory]
    [InlineData(false, null, false, "1.8e308")]
    [InlineData(true, "ConstDownList", false, "NaN")]
    [InlineData(false, "ConstList", true, "[42,-1e-400]")]
    [InlineData(true, "ConstList", true, "[42,\"Infinity\"]")]
    public Task Double_query_default_rejects_nonfinite_page_field_save(bool mcp, string? pageControl, bool checkboxArray,
        string invalidDefault) => VerifyFilterDefaultSave(mcp, pageControl, checkboxArray, "double", "double", invalidDefault,
            checkboxArray ? """["-1.250e-12",1.7976931348623157e308]""" : "+1.250e-12");

    /// <summary>布尔复选只接受原布尔选项的标量或数组，拒绝错误成员并回滚配置。</summary>
    [Theory]
    [InlineData(false, "[0,2]")]
    [InlineData(true, "[true,1.0]")]
    [InlineData(false, "[true,null]")]
    [InlineData(true, "[\"yes\"]")]
    public Task Boolean_query_default_rejects_invalid_page_field_save(bool mcp, string invalidDefault) =>
        VerifyFilterDefaultSave(mcp, "ConstList", true, "bool", "bool", invalidDefault, """[false,"1"]""");

    /// <summary>单值布尔选项拒绝非布尔值及数组，同时保留原字段的合法文本存储。</summary>
    [Theory]
    [InlineData(false, "CheckBox", "2", "true")]
    [InlineData(true, "CheckBox", "yes", "0")]
    [InlineData(false, "ConstList", "[true]", "false")]
    [InlineData(true, "ConstDownList", "1.0", "1")]
    public Task Single_boolean_query_default_rejects_invalid_page_field_save(bool mcp, string control, string invalid, string valid) =>
        VerifyFilterDefaultSave(mcp, null, false, "bool", "bool", invalid, valid, columnControl: control);

    /// <summary>普通输入和常量选项的默认值须落入有符号 64 位整数范围。</summary>
    [Theory]
    [InlineData(false, null, false, "9223372036854775808")]
    [InlineData(true, "ConstDownList", false, "3e1")]
    [InlineData(false, "ConstList", true, "[1,-9223372036854775809]")]
    [InlineData(true, "ConstList", true, "[1,2.5]")]
    public Task Long_query_default_rejects_invalid_page_field_save(bool mcp, string? pageControl, bool checkboxArray,
        string invalidDefault) => VerifyFilterDefaultSave(mcp, pageControl, checkboxArray, "int64", "bigint", invalidDefault,
            checkboxArray ? """[9007199254740993,"-9223372036854775808"]""" : "+09007199254740993");

    private static async Task VerifyFilterDefaultSave(bool mcp, string? pageControl, bool checkboxArray, string logicalType,
        string physicalType, string invalidDefault, string validDefault, string? columnControl = null)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = logicalType;
        column["column_type"] = physicalType;
        column["control_kind"] = columnControl ?? "Text";
        if (columnControl is "ConstList" or "ConstDownList") column["control_detail"] = "停用|0,启用|1";
        if (checkboxArray) column["filter_control_kind"] = "CheckBox";
        var field = f.Get("config_page_column", 40);
        field["is_in_filter"] = 1;
        if (pageControl is not null)
        {
            field["control_kind"] = pageControl;
            field["control_detail"] = logicalType == "bool" ? "停用|0,启用|1" : "常用|1200,其他|42";
        }
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(invalidDefault));
        Assert.Contains("source_column", failure.Message);
        Assert.Equal(before, f.Snapshot());
        await Save(validDefault);
        Assert.Equal(validDefault, f.Get("config_page_column", 40)["query_default_value"]);
        await Save("");
        Assert.Equal("", f.Get("config_page_column", 40)["query_default_value"]);
        const string originalBlank = " \t\u001f\u3000";
        await Save(originalBlank);
        Assert.Equal(originalBlank, f.Get("config_page_column", 40)["query_default_value"]);

        async Task Save(string value)
        {
            if (mcp)
            {
                await McpPageColumnWriter(f).UpdateAsync("40",
                    JsonSerializer.SerializeToElement(new { queryDefaultValue = value }), default);
                return;
            }
            var patch = Row(("query_default_value", value));
            await f.Session.InTransactionAsync(async () =>
            {
                await f.Store.UpdateAsync("config_page_column", 40, patch);
                await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
                return true;
            });
        }
    }

    /// <summary>批量启用历史筛选或改型，均不能留下首次查询无法解析的默认值。</summary>
    [Theory]
    [InlineData(false, false, "int32", "int")]
    [InlineData(true, false, "int32", "int")]
    [InlineData(false, true, "int32", "int")]
    [InlineData(true, true, "int32", "int")]
    [InlineData(false, true, "decimal", "decimal")]
    [InlineData(true, false, "decimal", "decimal")]
    [InlineData(false, true, "double", "double")]
    [InlineData(true, false, "double", "double")]
    [InlineData(false, true, "bool", "bool")]
    [InlineData(true, true, "bool", "bool")]
    [InlineData(false, false, "bool", "bool")]
    [InlineData(true, false, "bool", "bool")]
    [InlineData(false, true, "int64", "bigint")]
    [InlineData(true, false, "int64", "bigint")]
    public async Task Query_default_protects_filter_activation_and_type_change(bool changeType, bool checkboxArray,
        string logicalType, string physicalType)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = changeType ? "string" : logicalType;
        column["column_type"] = changeType ? "varchar" : physicalType;
        column["control_kind"] = checkboxArray ? "ConstList" : logicalType == "bool" ? "CheckBox" : "Text";
        if (checkboxArray)
        {
            column["filter_control_kind"] = "CheckBox";
            column["control_detail"] = logicalType == "bool" ? "停用|0,启用|1" : "常用|42,其他|1200";
        }
        var field = f.Get("config_page_column", 40);
        var invalidValue = logicalType switch
        {
            "bool" => "2", "double" => "1e-400", "decimal" => "1e-40", "int64" => "9223372036854775808", _ => "2147483648"
        };
        var firstChoice = logicalType == "bool" ? "1" : "42";
        field["query_default_value"] = checkboxArray ? $"[{firstChoice},{invalidValue}]" : invalidValue;
        field["is_in_filter"] = changeType ? 1 : 0;
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var snapshot = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(async () =>
        {
            if (!changeType)
            {
                await workbench.SavePageFieldsAsync(
                    JsonSerializer.SerializeToElement(new[] { new { id = "40", isInFilter = 1 } }), snapshot.Revision);
                return;
            }
            var patch = Row(("logical_type", logicalType), ("column_type", physicalType));
            await f.Session.InTransactionAsync(async () =>
            {
                await f.Store.UpdateAsync("config_column", 20, patch);
                await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
                return true;
            });
        });
        Assert.Contains("筛选默认值", failure.Message);
        Assert.Equal(before, f.Snapshot());
    }
}
