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
    public async Task Integer_query_default_rejects_invalid_page_field_save(bool mcp, string? pageControl, bool checkboxArray)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = "int32";
        column["column_type"] = "int";
        column["control_kind"] = "Text";
        if (checkboxArray) column["filter_control_kind"] = "CheckBox";
        var field = f.Get("config_page_column", 40);
        field["is_in_filter"] = 1;
        if (pageControl is not null)
        {
            field["control_kind"] = pageControl;
            field["control_detail"] = "常用|1200,其他|42";
        }
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(checkboxArray ? "[42,1.5]" : "1.5"));
        Assert.Contains("source_column", failure.Message);
        Assert.Equal(before, f.Snapshot());
        var validDefault = checkboxArray ? """["1,200",42.0]""" : "1,200";
        await Save(validDefault);
        Assert.Equal(validDefault, f.Get("config_page_column", 40)["query_default_value"]);
        await Save("");
        Assert.Equal("", f.Get("config_page_column", 40)["query_default_value"]);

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

    /// <summary>批量启用历史筛选和把文本列改成整数，均不能留下首次查询无法解析的默认值。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Integer_query_default_protects_filter_activation_and_type_change(bool changeType, bool checkboxArray)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = changeType ? "string" : "int32";
        column["column_type"] = changeType ? "varchar" : "int";
        column["control_kind"] = checkboxArray ? "ConstList" : "Text";
        if (checkboxArray)
        {
            column["filter_control_kind"] = "CheckBox";
            column["control_detail"] = "常用|42,其他|1200";
        }
        var field = f.Get("config_page_column", 40);
        field["query_default_value"] = checkboxArray ? "[42,2147483648]" : "2147483648";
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
            var patch = Row(("logical_type", "int32"), ("column_type", "int"));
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
