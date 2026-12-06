using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime.Metadata;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>原详情字段和 MCP 保存不能留下生成时无法解析的表单默认值。</summary>
    [Theory]
    [InlineData(false, "int32", "int", "2147483648", "3.2e1")]
    [InlineData(true, "int32", "int", "1.5", "+0032")]
    [InlineData(false, "int64", "bigint", "9223372036854775808", "9007199254740993")]
    [InlineData(true, "int64", "bigint", "3e1", "-9223372036854775808")]
    [InlineData(false, "decimal", "decimal", "1e-40", "9007199254740993.50")]
    [InlineData(true, "double", "double", "1.8e308", "1.7976931348623157e308")]
    [InlineData(false, "bool", "bool", "2", "null")]
    [InlineData(true, "bool", "bool", "yes", "False")]
    public async Task Detail_form_default_validates_and_preserves_the_configured_value(bool mcp, string logicalType,
        string physicalType, string invalid, string valid)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = logicalType;
        column["column_type"] = physicalType;
        f.Get("config_page_column", 40)["is_in_edit"] = 1;

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(invalid));
        Assert.Contains("详情默认值", error.Message);
        Assert.Contains("source_column", error.Message);
        Assert.Equal(before, f.Snapshot());
        await Save(valid);
        Assert.Equal(valid, f.Get("config_page_column", 40)["default_value"]);
        await Save("");
        Assert.Equal("", f.Get("config_page_column", 40)["default_value"]);

        async Task Save(string value)
        {
            if (mcp)
            {
                await McpPageColumnWriter(f).UpdateAsync("40", JsonSerializer.SerializeToElement(new { defaultValue = value }), default);
                return;
            }
            await ChangeFormDefaultConfiguration(f, "config_page_column", 40, Row(("default_value", value)));
        }
    }

    /// <summary>打开详情、启用原字段或改型时，已有默认值仍须能用于即将生成的表单。</summary>
    [Theory]
    [InlineData("field")]
    [InlineData("bulk")]
    [InlineData("page")]
    [InlineData("type")]
    public async Task Detail_form_default_is_checked_when_an_existing_configuration_becomes_active(string entry)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = entry == "type" ? "string" : "int32";
        column["column_type"] = entry == "type" ? "varchar" : "int";
        var field = f.Get("config_page_column", 40);
        field["is_in_edit"] = entry is "field" or "bulk" ? 0 : 1;
        field["default_value"] = "2147483648";
        f.Get("config_page", 30)["is_not_generate_detail_page"] = entry == "page" ? 1 : 0;
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var snapshot = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();

        var error = await Assert.ThrowsAsync<BusinessRuleException>(async () =>
        {
            switch (entry)
            {
                case "field": await ChangeFormDefaultConfiguration(f, "config_page_column", 40, Row(("is_in_edit", 1))); break;
                case "bulk": await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[] { new { id = "40", isInEdit = 1 } }), snapshot.Revision); break;
                case "page": await ChangeFormDefaultConfiguration(f, "config_page", 30, Row(("is_not_generate_detail_page", 0))); break;
                case "type": await ChangeFormDefaultConfiguration(f, "config_column", 20, Row(("logical_type", "int32"), ("column_type", "int"))); break;
            }
        });

        Assert.Contains("详情默认值", error.Message);
        Assert.Contains("source_column", error.Message);
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>仅实际继承的页面受表列默认值影响，显式空文本仍是有效覆盖。</summary>
    [Fact]
    public async Task Detail_form_default_inheritance_respects_empty_and_null()
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = "int32";
        column["column_type"] = "int";
        column["default_value"] = "2147483648";
        var mapping = f.Get("config_page_column", 40);
        mapping["is_in_edit"] = 1;
        mapping["default_value"] = "";

        await ChangeFormDefaultConfiguration(f, "config_column", 20, Row(("default_value", "2147483649")));
        var before = f.Snapshot();
        Assert.Contains("详情默认值",
            (await Assert.ThrowsAsync<BusinessRuleException>(() =>
                ChangeFormDefaultConfiguration(f, "config_page_column", 40, Row(("default_value", null))))).Message);
        Assert.Equal(before, f.Snapshot());

        await ChangeFormDefaultConfiguration(f, "config_column", 20, Row(("default_value", "42")));
        await ChangeFormDefaultConfiguration(f, "config_page_column", 40, Row(("default_value", null)));
        var inherited = f.Snapshot();
        Assert.Contains("详情默认值",
            (await Assert.ThrowsAsync<BusinessRuleException>(() =>
                ChangeFormDefaultConfiguration(f, "config_column", 20, Row(("default_value", "2147483648"))))).Message);
        Assert.Equal(inherited, f.Snapshot());
    }

    /// <summary>未发布详情和初始空数组都保留原配置，避免影响生成并不读取的值。</summary>
    [Theory]
    [InlineData("mapping")]
    [InlineData("page")]
    [InlineData("array")]
    [InlineData("display")]
    public async Task Detail_form_default_is_preserved_when_it_is_not_consumed(string entry)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = "int32";
        column["column_type"] = "int";
        if (entry == "array") column["control_kind"] = "Upload";
        if (entry == "display")
        {
            f.Get("config_table", 10)["is_rongyu"] = 0;
            column["is_join_column"] = 1;
        }
        f.Get("config_page_column", 40)["is_in_edit"] = entry == "mapping" ? 0 : 1;
        f.Get("config_page", 30)["is_not_generate_detail_page"] = entry == "page" ? 1 : 0;

        await ChangeFormDefaultConfiguration(f, "config_page_column", 40, Row(("default_value", "2147483648")));
        Assert.Equal("2147483648", f.Get("config_page_column", 40)["default_value"]);
    }

    /// <summary>事务替身执行原保存及观察器，便于核对完整回滚。</summary>
    private static Task<bool> ChangeFormDefaultConfiguration(Fixture f, string table, long id, Dictionary<string, object?> patch) =>
        f.Session.InTransactionAsync(async () =>
        {
            await f.Store.UpdateAsync(table, id, patch);
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });
}
