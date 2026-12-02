using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>原页面保存使用发布解析器，事务拦住无效表达式，省略字段仍保留旧配置。</summary>
    [Fact]
    public async Task Page_readonly_save_rejects_malformed_conditions_and_preserves_unrelated_edits()
    {
        using var f = new Fixture();
        const string condition = "this.entity.sourceColumn === '锁定'";
        await Save("read_only_condition", condition);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("read_only_condition", "this.entity.sourceColumn >"));
        Assert.Contains("只读条件格式无效", error.Message);
        Assert.Equal(before, f.Snapshot());

        // 历史表达式仍可清空或修改，无关页面保存不强制修理旧配置。
        f.Get("config_page", 30)["read_only_condition"] = "this.entity.sourceColumn >";
        await Save("name", "新标题");
        Assert.Equal("this.entity.sourceColumn >", f.Get("config_page", 30)["read_only_condition"]);
        await Save("read_only_condition", null);
        Assert.Null(f.Get("config_page", 30)["read_only_condition"]);

        Task<bool> Save(string key, object? value) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { [key] = value };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", 30, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", 30, patch));
            return true;
        });
    }

    /// <summary>普通字段页及批量工作台都保护最后一个公开入口，保留已有可读映射时可继续修改。</summary>
    [Theory]
    [InlineData("sourceColumn === '锁定'", "", "hide")]
    [InlineData("this.entity.source_column === '锁定'", "", "delete")]
    [InlineData("entity.sourceColumnShow === '锁定'", "ConstList", "workbench")]
    public async Task Readonly_rule_prevents_removing_its_published_page_mapping(string condition, string control, string operation)
    {
        using var f = new Fixture();
        f.Get("config_page", 30)["read_only_condition"] = condition;
        f.Get("config_column", 20)["control_kind"] = control;
        var mapping = f.Get("config_page_column", 40);
        mapping["is_in_grid"] = 1;
        mapping["is_in_edit"] = 1;

        await Update(true, false);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Apply);
        Assert.Contains("页面 30 的只读条件正在使用字段 source_column", error.Message);
        Assert.Equal(before, f.Snapshot());
        f.Get("config_page", 30)["read_only_condition"] = "";
        await Apply();

        async Task Apply()
        {
            if (operation != "workbench") { await Update(false, operation == "delete"); return; }
            var business = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
            var fields = await business.PageFieldsAsync("30");
            var patch = JsonSerializer.SerializeToElement(new[] { new { id = "40", isInGrid = 0, isInEdit = 0 } });
            await business.SavePageFieldsAsync(patch, fields.Revision);
        }

        Task<bool> Update(bool keepGrid, bool delete) => WriteRuleConfigurationFixtureAsync(f, "config_page_column",
            "6218035521716224", 40, delete ? RecordMutationOperation.Delete : RecordMutationOperation.Update,
            delete ? new() { ["delete_no"] = DateTime.UtcNow } : new() { ["is_in_grid"] = keepGrid ? 1 : 0, ["is_in_edit"] = 0 });
    }

    /// <summary>保留物理名和已发布条件形状，变更前报告准确页面与字段。</summary>
    [Theory]
    [InlineData("sourceColumn", "", "string", "column_name", "replacement", false)]
    [InlineData("sourceColumnShow === '锁定'", "ConstDownList", "string", "control_kind", "Input", false)]
    [InlineData("sourceColumn.flag === true", "", "json", "logical_type", "string", false)]
    [InlineData("sourceColumn.length > 0", "FileLibrary", "string", "control_kind", "Input", false)]
    [InlineData("sourceColumn", "", "string", "delete_no", "", true)]
    public async Task Readonly_rule_prevents_invalidating_its_published_column(string condition, string control, string logical,
        string key, string replacement, bool delete)
    {
        using var f = new Fixture();
        f.Get("config_page", 30)["read_only_condition"] = condition;
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        var column = f.Get("config_column", 20);
        column["logical_type"] = logical;
        column["control_kind"] = control;
        column["is_virtual_column"] = 0;
        column["is_join_column"] = 0;
        var before = f.Snapshot();
        var patch = new Dictionary<string, object?> { [key] = delete ? DateTime.UtcNow : replacement };
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteRuleConfigurationFixtureAsync(f, "config_column",
            "6217714881724416", 20, delete ? RecordMutationOperation.Delete : RecordMutationOperation.Update, patch));
        Assert.Contains("页面 30 的只读条件正在使用字段 source_column", error.Message);
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>通过平台真实配置守卫，写前使用原锁定值及等价合并后的快照。</summary>
    private static Task<bool> WriteRuleConfigurationFixtureAsync(Fixture f, string table, string tableId, long id,
        RecordMutationOperation operation, Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
    {
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var page = f.Registry.Platform.ConfigPages.First(value => value.ConfigTableId == tableId).Id;
        var previous = f.Get(table, id);
        var current = new Dictionary<string, object?>(previous);
        foreach (var (key, value) in patch) current[key] = value;
        await guard.BeforeWriteAsync(new(page, table, operation, id, f.Authorization.RequireAdministrator(),
            previous, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
        Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
        return true;
    });
}
