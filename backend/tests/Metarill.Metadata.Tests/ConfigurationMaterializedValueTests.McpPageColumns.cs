using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>保存独立映射、保留长 ID、恢复常显并允许显式重新挂载已删除字段。</summary>
    [Fact]
    public async Task Mcp_page_columns_persist_options_and_original_layout_presence()
    {
        using var f = new Fixture();
        const long pageId = 9007199254740997L;
        const long columnId = 9007199254740999L;
        f.Add("config_page", Row(("id", pageId), ("yz_project_id", 1L), ("config_table_id", 10L), ("name", "配置页"),
            ("detail_layout", McpDetailTabs)));
        f.Add("config_column", Row(("id", columnId), ("yz_project_id", 1L), ("config_table_id", 10L), ("name", "源名称"),
            ("column_name", "source_title"), ("sort_no", 71), ("logical_type", "string"), ("column_type", "nvarchar")));
        var writer = McpPageColumnWriter(f);
        var saved = await writer.CreateAsync("9007199254740997", "9007199254740999", "展示名称",
            Patch("""{"detailGroupKey":"more","sumKind":3,"hint":"填一下","defaultSaveValue":"提交","isAutoSaveAfterChange":1}"""), default);
        var id = SqlRowStore.Id(saved);
        Assert.Equal("配置页", saved["configPageName"]);
        Assert.Equal("源名称", saved["configColumnName"]);
        Assert.Equal("source_title", saved["configColumnColumnName"]);
        Assert.Equal(71, saved["configColumnSortNo"]);
        Assert.Equal(1, saved["isInGrid"]);
        Assert.Equal(1, saved["isInEdit"]);
        Assert.Equal(0, saved["isReadOnly"]);
        Assert.Equal(3, saved["sumKind"]);
        Assert.Equal("提交", saved["defaultSaveValue"]);
        Assert.Equal(1, saved["isAutoSaveAfterChange"]);
        var json = JsonSerializer.SerializeToElement(saved, JsonDefaults.Options);
        Assert.Equal("9007199254740997", json.GetProperty("configPageId").GetString());
        Assert.Equal("9007199254740999", json.GetProperty("configColumnId").GetString());
        var fieldId = id.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(id, await writer.UpdateAsync(fieldId, Patch("""{"hint":"新提示","detailGroupKey":null}"""), default));
        Assert.Equal("more", f.Get("config_page_column", id)["detail_group_key"]);
        var snapshot = f.Snapshot();
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.UpdateAsync(fieldId,
            Patch("""{"hint":"应回滚","detailGroupKey":"missing"}"""), default));
        Assert.Equal(snapshot, f.Snapshot());
        await writer.UpdateAsync(fieldId, Patch("""{"detailGroupKey":""}"""), default);
        Assert.Equal("", f.Get("config_page_column", id)["detail_group_key"]);
        Assert.Equal("新提示", f.Get("config_page_column", id)["hint"]);
        Assert.Equal(id, await writer.DeleteAsync(fieldId, default));
        Assert.IsType<DateTime>(f.Get("config_page_column", id)["delete_no"]);
        Assert.Null(f.Get("config_column", columnId).GetValueOrDefault("delete_no"));
        Assert.NotEqual(id, SqlRowStore.Id(await writer.CreateAsync("9007199254740997", "9007199254740999",
            "重新展示", Patch("{}"), default)));
    }

    /// <summary>页面和源字段同项目同表，重复映射或布局归属错误不会留下新增记录。</summary>
    [Fact]
    public async Task Mcp_page_columns_reject_foreign_bindings_duplicates_and_invalid_groups()
    {
        using var f = new Fixture();
        f.Add("config_column", Row(("id", 21L), ("yz_project_id", 2L), ("config_table_id", 10L)));
        f.Add("config_column", Row(("id", 22L), ("yz_project_id", 1L), ("config_table_id", 11L)));
        f.Add("config_column", Row(("id", 23L), ("yz_project_id", 1L), ("config_table_id", 10L), ("column_name", "other_name")));
        var writer = McpPageColumnWriter(f);
        var before = f.Snapshot();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.CreateAsync("30", "21", "跨项目", Patch("{}"), default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.CreateAsync("30", "22", "跨表", Patch("{}"), default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.CreateAsync("30", "20", "重复", Patch("{}"), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CreateAsync("30", "23", "无效分组",
            Patch("""{"detailGroupKey":"missing"}"""), default));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.UpdateAsync("40", Patch("""{"configColumnId":"22"}"""), default));
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>普通隐藏、候选覆盖与删除走实际投影校验，保护仍被消费的显示字段。</summary>
    [Fact]
    public async Task Mcp_page_columns_protect_referenced_display_and_reject_invalid_overrides()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var source = f.Get("config_column", 20);
        source["control_kind"] = "SelectPage";
        source["control_detail"] = """{"pageId":"32","nameField":"name"}""";
        var writer = McpPageColumnWriter(f);
        const string overlay = """{"orderBy":"name desc"}""";
        await writer.UpdateAsync("40", JsonSerializer.SerializeToElement(new { controlDetail = overlay }), default);
        Assert.Equal(overlay, f.Get("config_page_column", 40)["control_detail"]);
        var before = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.UpdateAsync("70", Patch("""{"isInGrid":0,"isInEdit":0}"""), default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.DeleteAsync("70", default));
        await Assert.ThrowsAsync<BusinessRuleException>(() => writer.UpdateAsync("40",
            JsonSerializer.SerializeToElement(new { controlDetail = """{"pageId":"999","nameField":"name"}""" }), default));
        Assert.Equal(before, f.Snapshot());
        await writer.UpdateAsync("70", Patch("""{"isInGrid":0,"isInEdit":1}"""), default);
        Assert.Equal(0, f.Get("config_page_column", 70)["is_in_grid"]);
        Assert.Equal(1, f.Get("config_page_column", 70)["is_in_edit"]);
    }

    private static McpPageColumnConfigurationBusiness McpPageColumnWriter(Fixture f)
    {
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        return new(f.Store, f.Authorization, f.Ids, [security, new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security)], [f.Observer]);
    }
}
