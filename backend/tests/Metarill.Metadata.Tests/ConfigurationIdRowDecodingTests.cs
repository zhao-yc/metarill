using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Xunit;
namespace Metarill.Metadata.Tests;

/// <summary>实际仓储加载继续输出字符串配置ID；物理long不改变Core元数据合同。</summary>
public sealed class ConfigurationIdRowDecodingTests
{
    /// <summary>已存的空页大小沿用原列表默认值，显式零和自定义大小原样读取。</summary>
    [Theory]
    [InlineData(null, 15)]
    [InlineData(0, 0)]
    [InlineData(14, 14)]
    public void Database_page_size_keeps_the_effective_legacy_value(int? stored, int expected)
    {
        var page = MetadataRepository.DecodeRow<PageMetadata>(new() { ["page_size"] = stored });
        Assert.Equal(expected, page.PageSize);
    }

    /// <summary>字段、页字段和子页三种真实解码类型均保留大整数精度。</summary>
    [Theory][InlineData(9007199254740993L)][InlineData(long.MaxValue)]
    public void Database_integer_references_decode_to_the_original_string_metadata(long id)
    {
        var column=MetadataRepository.DecodeRow<ColumnMetadata>(new(){["id"]=id,["link_config_table_id"]=id,["link_config_page_id"]=id});
        var field=MetadataRepository.DecodeRow<PageColumnMetadata>(new(){["id"]=id,["link_config_table_id"]=id,["link_config_page_id"]=id,["combine_super_column_id"]=id});
        var child=MetadataRepository.DecodeRow<JsonElement>(new(){["id"]=id,["child_config_page_id"]=id});
        foreach(var(record,keys)in new (object Record,string[] Keys)[]{(column,["linkConfigTableId","linkConfigPageId"]),(field,["linkConfigTableId","linkConfigPageId","combineSuperColumnId"]),(child,["childConfigPageId"])})
        {
            var json=JsonSerializer.SerializeToElement(record,JsonDefaults.Options);
            foreach(var key in keys)Assert.Equal(id.ToString(),json.GetProperty(key).GetString());
            Assert.Equal(id.ToString(),json.GetProperty("id").GetString());
        }
    }

    /// <summary>实际数据库 NULL 不开启原新增和删除动作，现行保存别名继续用于普通 Metarill 页面。</summary>
    [Fact]
    public void Database_null_page_actions_do_not_use_new_page_defaults()
    {
        var page = MetadataRepository.DecodeRow<PageMetadata>(new()
        {
            ["id"] = 300L, ["config_table_id"] = 200L, ["yz_project_id"] = 100L, ["yz_admin_type_id"] = 50L,
            ["is_new"] = null, ["is_delete"] = null, ["is_update"] = null, ["is_save"] = 1,
        });
        var catalog = new MetadataCatalog { YzProjectId = "100", ConfigPages = [page] };
        var resource = Assert.Single(PlatformSecurityResourceProjection.Create(catalog, inheritance: []).Pages);
        Assert.False(resource.CanCreate);
        Assert.False(resource.CanDelete);
        Assert.True(resource.CanUpdate);
    }

    /// <summary>数据库空开关表示关闭，省略列的独立元数据仍保留原缺省。</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Database_list_entries_keep_the_persisted_switches(int? stored, bool enabled)
    {
        var page = MetadataRepository.DecodeRow<PageMetadata>(new() { ["is_edit"] = stored, ["is_search"] = stored });
        Assert.Equal(enabled, page.AllowsListDetail());
        Assert.Equal(enabled, page.AllowsListSearch(hasFilterFields: true));
    }

    /// <summary>种子使用业务目录的筛选字段补足独立元数据的缺省，明确关闭值仍保留。</summary>
    [Theory]
    [InlineData(true, "omitted", true)]
    [InlineData(false, "omitted", false)]
    [InlineData(true, "null", false)]
    [InlineData(false, "1", true)]
    public void Page_seed_stores_the_same_search_switch_as_generation(bool hasFields, string switchValue, bool enabled)
    {
        var page = new PageMetadata { Id = "105" };
        if (switchValue != "omitted") page.Extra["isSearch"] = JsonSerializer.Deserialize<JsonElement>(switchValue);
        var schema = new MetadataCatalog { ConfigTables = [new TableMetadata { TableName = "config_page" }] };
        var catalog = new MetadataCatalog();
        if (hasFields)
            catalog.ConfigPageColumns.Add(new PageColumnMetadata { ConfigPageId = page.Id, Extra = new() { ["isInFilter"] = JsonSerializer.SerializeToElement(1) } });

        var seed = MetadataRepository.BuildSeedValues("config_page", page, JsonSerializer.SerializeToElement(page, JsonDefaults.Options), schema, catalog);
        Assert.Equal(enabled ? 1 : 0, seed["is_search"]);
        Assert.Equal(enabled, MetadataRepository.DecodeRow<PageMetadata>(seed).AllowsListSearch(hasFilterFields: !hasFields));
    }
}
