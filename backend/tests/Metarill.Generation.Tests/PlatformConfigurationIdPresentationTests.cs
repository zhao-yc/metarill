using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>存储改型不能偷偷改变原页面的控件、初值、校验、布局或样式。</summary>
public sealed class PlatformConfigurationIdPresentationTests
{
    /// <summary>同一当前模板分别消费真实存储类型和独立旧字段事实，两份详情落盘字节必须相同。</summary>
    [Fact]
    public async Task Original_detail_pages_are_byte_identical_while_backend_ids_are_int64()
    {
        var catalog=Catalog();var original=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Metarill.Platform");
        // 独立事实取自A15前提交bd800bfa969775d462dada3135950118432063be，不调用待测展示转换构造期望值。
        var legacy=JsonSerializer.Deserialize<MetadataCatalog>(original,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        (string Id,string Name,string Physical,bool HasDisplay)[] fields=[
            ("1679391146044956674","child_config_page_id","nvarchar",true),
            ("1670726646479638529","link_config_table_id","nvarchar",true),
            ("1670726646546747393","link_config_page_id","nvarchar",true),
            ("2200000000000000135","link_config_table_id","varchar",false),
            ("2200000000000000137","link_config_page_id","varchar",false),
            ("2200000000000000139","combine_super_column_id","varchar",false)];
        foreach(var field in fields)
        {
            var column=legacy.ConfigColumns.Single(column=>column.Id==field.Id);Assert.Equal(field.Name,column.ColumnName);
            Assert.Equal("int64",column.LogicalType);Assert.Equal(field.HasDisplay,column.Extra.ContainsKey("columnTypeShow"));
            column.LogicalType="string";column.ColumnType=field.Physical;column.ColumnLength="50";
            if(field.HasDisplay)column.Extra["columnTypeShow"]=JsonSerializer.SerializeToElement("字符");
        }
        var legacyBefore=JsonSerializer.Serialize(legacy);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-platform-id-presentation");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"current");var expected=Path.Combine(directory,"legacy");
            new CSharpGenerator().Generate(catalog,output,"Metarill.Platform");new CSharpGenerator().Generate(legacy,expected,"Metarill.Platform");
            foreach(var page in new[]{"config_child-detail-1679390851298631682.vue","config_page_column-detail-6218036784398336.vue"})
            {
                var relative=Path.Combine("frontend/pages/yzp",page);
                var current = File.ReadAllBytes(Path.Combine(output, relative));
                Assert.Equal(File.ReadAllBytes(Path.Combine(expected, relative)), current);
                Assert.Equal(File.ReadAllBytes(Path.Combine(NonRedundantApplicationFixture.Root(), "backend", "generated", "platform", relative)), current);
            }
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
        Assert.Equal(original,JsonSerializer.Serialize(catalog));Assert.Equal(legacyBefore,JsonSerializer.Serialize(legacy));
        Assert.Equal("long?",model.Tables.Single(table=>table.Source.TableName=="config_child").Columns.Single(column=>column.Source.ColumnName=="child_config_page_id").Type);
    }
    /// <summary>其他项目即便声明同名字段或固定ID，也不获得平台展示转换。</summary>
    [Fact]
    public void Other_projects_keep_their_own_declared_presentation()
    {
        // 只构造同名同 ID 的普通项目字段，避免移植整个平台目录后触发无关的全局关系归属校验。
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigTables.Single().TableName = "config_child";
        var column = catalog.ConfigColumns.Single(field => field.ColumnName == "remark");
        var pageField = catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == column.Id);
        column.Id = "1679391146044956674";
        column.ColumnName = "child_config_page_id";
        column.LogicalType = "int64";
        pageField.ConfigColumnId = column.Id;

        var model = GenerationModel.Create(catalog, "Example.Other");
        Assert.Same(model, PlatformConfigurationIdPresentation.ForFrontend(model));
        Assert.Equal("long?", model.Tables.Single().Columns.Single(field => field.Source.Id == column.Id).Type);
    }
    /// <summary>读取当前发布源，不依赖旧YZP路径、数据库或生成缓存。</summary>
    private static MetadataCatalog Catalog()=>JsonSerializer.Deserialize<MetadataCatalog>(
        File.ReadAllText(Path.Combine(NonRedundantApplicationFixture.Root(), "backend", "metadata", "platform.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}
