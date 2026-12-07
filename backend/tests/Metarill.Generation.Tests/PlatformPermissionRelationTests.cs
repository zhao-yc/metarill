using System.Runtime.CompilerServices;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class PlatformPermissionRelationTests
{
    /// <summary>旧权限明细退役后，工作台仍使用原权限表和角色、菜单关联。</summary>
    [Fact]
    public void Catalog_retires_the_raw_permission_page_and_preserves_workbench_storage()
    {
        const string retiredPageId = "2063264600601714690";
        const string retiredMenuId = "2063269723411374082";
        var catalog = Catalog();
        MetadataValidation.Validate(catalog);

        Assert.DoesNotContain(catalog.ConfigPages, page => page.Id == retiredPageId);
        Assert.DoesNotContain(catalog.ConfigPageColumns, field => field.ConfigPageId == retiredPageId);
        Assert.DoesNotContain(catalog.ConfigMenus, menu => menu.Id == retiredMenuId || menu.ConfigPageId == retiredPageId);
        Assert.Contains(catalog.ConfigCustomPages, page => page.PagePath == "pages/main/set_role_permission");

        var model = GenerationModel.Create(catalog, "Example.PlatformPermissions");
        var permission = Assert.Single(model.Tables, table => table.Source.TableName == "yz_role_permission");
        Assert.Empty(permission.Pages);
        Assert.Contains(permission.Columns, column => column.Source.ColumnName == "config_menu_id");
        Assert.Contains(permission.Columns, column => column.Source.ColumnName == "yz_role_id");
    }

    private static MetadataCatalog Catalog([CallerFilePath] string file = "") =>
        JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(Path.GetFullPath(
            Path.Combine(Path.GetDirectoryName(file)!, "../../metadata/platform.json"))),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}
