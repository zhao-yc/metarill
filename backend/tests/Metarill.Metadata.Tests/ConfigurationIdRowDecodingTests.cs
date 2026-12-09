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
}
