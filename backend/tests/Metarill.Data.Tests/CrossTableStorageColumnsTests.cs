using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Xunit;
namespace Metarill.Data.Tests;

/// <summary>跨表物理列共用计划，不回写元数据，也不静默覆盖已有业务列。</summary>
public sealed class CrossTableStorageColumnsTests
{
    /// <summary>五个缺失辅助列稳定派生，ID沿叶子逻辑类型，名称为空且无业务默认值。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int64")]
    public void All_levels_expand_once_with_stable_ids_and_original_catalog_untouched(string type)
    {
        var catalog=Catalog(type);var original=JsonSerializer.Serialize(catalog);var table=Assert.Single(catalog.ConfigTables);var first=MetadataStoragePolicy.ForTable(catalog,table);var again=MetadataStoragePolicy.ForTable(catalog,table);Assert.Equal(8,first.PhysicalColumns.Count);Assert.Equal(first.PhysicalColumns.Select(column=>column.Id),again.PhysicalColumns.Select(column=>column.Id));
        foreach(var field in first.PhysicalColumns.Where(column=>column.Id.StartsWith(CrossTableStorageColumns.ReservedIdPrefix))){Assert.Equal(0,field.IsDbNotNull);Assert.Equal("",field.DefaultValue);Assert.True(first.IsPhysical(field));Assert.Equal(field.ColumnName.EndsWith("_id")?type:"string",field.LogicalType);}
        Assert.Equal(original,JsonSerializer.Serialize(catalog));Assert.Equal(5,first.PhysicalColumns.Count(column=>column.Id.StartsWith(CrossTableStorageColumns.ReservedIdPrefix)));Assert.Equal(8,CascadeTreeStorageColumns.Expand(table,first.PhysicalColumns).Count);
    }
    /// <summary>错误类型或虚拟显式列优先保留，生成器负责拒绝，不擅自修复存量列。</summary>
    [Fact]
    public void Explicit_conflicts_and_reserved_ids_are_not_silently_rewritten()
    {
        var catalog=Catalog();catalog.ConfigColumns.Add(new(){Id="4",ConfigTableId="1",ColumnName="country_name",LogicalType="int64",IsVirtualColumn=1});var table=Assert.Single(catalog.ConfigTables);var plan=MetadataStoragePolicy.ForTable(catalog,table);var field=Assert.Single(CascadeTreeStorageColumns.Expand(table,catalog.ConfigColumns),column=>column.ColumnName=="country_name");Assert.Equal("4",field.Id);Assert.Equal("int64",field.LogicalType);Assert.False(plan.IsPhysical(field));
        table.IsRongyu=0;var sparse=MetadataStoragePolicy.ForTable(catalog,table);Assert.Equal(new[]{"country_id","area_id"},sparse.PhysicalColumns.Where(column=>column.Id.StartsWith(CrossTableStorageColumns.ReservedIdPrefix)).Select(column=>column.ColumnName));Assert.DoesNotContain(sparse.PhysicalColumns,column=>column.ColumnName.EndsWith("_name",StringComparison.Ordinal));
        var reserved=Catalog();reserved.ConfigColumns[1].Id=CrossTableStorageColumns.ReservedIdPrefix+"forged";Assert.Throws<InvalidOperationException>(()=>MetadataValidation.Validate(reserved));
    }
    /// <summary>系统字段、重复前缀与末级不匹配不能派生额外实体字段。</summary>
    [Fact]
    public void Invalid_shapes_never_guess_physical_columns()
    {
        foreach(var replace in new[]{("\"country\"","\"yz_project\""),("\"place\"","\"country\""),("\"crossTable\"","true")}){var catalog=Catalog();catalog.ConfigColumns[2].ControlDetail=catalog.ConfigColumns[2].ControlDetail.Replace(replace.Item1,replace.Item2);Assert.Equal(3,MetadataStoragePolicy.ForTable(catalog,catalog.ConfigTables[0]).PhysicalColumns.Count);}
    }

    /// <summary>原运行时识别的旧跨表配置使用同一层位和物理列。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("legacy")]
    public void Legacy_mode_with_levels_keeps_the_declared_cross_table_storage(string? mode)
    {
        var catalog = Catalog();
        var table = Assert.Single(catalog.ConfigTables);
        var baseline = MetadataStoragePolicy.ForTable(catalog, table);
        var control = catalog.ConfigColumns[2];
        var detail = JsonNode.Parse(control.ControlDetail)!.AsObject();
        detail["sourceMode"] = mode;
        control.ControlDetail = detail.ToJsonString();

        var actual = MetadataStoragePolicy.ForTable(catalog, table);
        Assert.Equal(baseline.PhysicalColumns.Select(column => column.Id), actual.PhysicalColumns.Select(column => column.Id));
        Assert.Equal(detail.ToJsonString(), control.ControlDetail);
    }
    /// <summary>显式默认字段和空值回退属于同一原页面属性，真实映射或层级变化仍需拒绝。</summary>
    [Theory]
    [InlineData("countryId","countryName",true)]
    [InlineData(null,null,true)]
    [InlineData("CountryId","countryName",false)]
    [InlineData("countryId","districtName",false)]
    [InlineData("","countryName",false)]
    public void Page_property_aliases_must_match_the_original_defaults(string? id,string? name,bool expected)
    {
        var baseline=Catalog().ConfigColumns[2].ControlDetail;
        var overlay=JsonNode.Parse(baseline)!;
        overlay["levels"]![0]!["idPropertyName"]=id;
        overlay["levels"]![0]!["namePropertyName"]=name;
        overlay["displayJoiner"]=" > ";
        Assert.Equal(expected,CrossTableStorageColumns.KeepsDefinition(baseline,overlay.ToJsonString()));
        Assert.Equal(expected,CrossTableStorageColumns.KeepsDefinition(overlay.ToJsonString(),baseline));

        overlay["levels"]![0]!["idPropertyName"]=1;
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline,overlay.ToJsonString()));
        overlay["levels"]![0]!["idPropertyName"]="countryId";
        overlay["levels"]![0]!["namePropertyName"]="countryName";
        overlay["levels"]![1]!["parentField"]="other_id";
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline,overlay.ToJsonString()));
    }

    /// <summary>原 Java 按表名补齐的空值与显式默认等效，实际层标识和前缀变化仍可检测。</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" \t")]
    [InlineData(null)]
    public void Empty_legacy_level_names_are_equivalent_to_the_declared_table(string? blank)
    {
        var baseline=JsonNode.Parse(Catalog().ConfigColumns[2].ControlDetail)!;
        baseline["levels"]![0]!["key"]="country";
        var legacy=baseline.DeepClone();
        legacy["levels"]![0]!["key"]=blank;
        legacy["levels"]![0]!["columnPrefix"]=blank;
        Assert.True(CrossTableStorageColumns.KeepsDefinition(baseline.ToJsonString(),legacy.ToJsonString()));
        Assert.True(CrossTableStorageColumns.KeepsDefinition(legacy.ToJsonString(),baseline.ToJsonString()));
        legacy["levels"]![0]!["columnPrefix"]="other_country";
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline.ToJsonString(),legacy.ToJsonString()));
        legacy["levels"]![0]!["columnPrefix"]="country";
        legacy["levels"]![0]!["key"]="other_country";
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline.ToJsonString(),legacy.ToJsonString()));
    }

    /// <summary>标题和排序不进入物理路径比较，但实际业务键和目标名称变更仍有差异。</summary>
    [Fact]
    public void Page_presentation_does_not_change_the_fixed_path()
    {
        var baseline=Catalog().ConfigColumns[2].ControlDetail;
        var overlay=JsonNode.Parse(baseline)!;
        var level=overlay["levels"]![0]!.AsObject();
        overlay["labels"]=new JsonObject{["country"]="页面国家"};
        level["orderBy"]="name desc";
        level["idField"]="id";
        level["nameField"]="name";
        level["parentField"]=null;
        Assert.True(CrossTableStorageColumns.KeepsDefinition(baseline,overlay.ToJsonString()));
        level["idField"]="business_key";
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline,overlay.ToJsonString()));
        level["idField"]="id";
        level["nameField"]="other_name";
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline,overlay.ToJsonString()));
        level["nameField"]="name";
        level["orderBy"]=25;
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline,overlay.ToJsonString()));
    }

    /// <summary>旧表级定义以目标表名补齐层标识，页级改名仍须逐层唯一。</summary>
    [Fact]
    public void Page_role_aliases_keep_implicit_table_roles_unique()
    {
        var baseline = Catalog().ConfigColumns[2].ControlDetail;
        var page = JsonNode.Parse(baseline)!;
        page["levels"]![0]!["key"] = "page-country";
        page["levels"]![1]!["key"] = " ";
        var roles = CrossTableStorageColumns.PageRoleStorageKeys(baseline, page.ToJsonString());
        Assert.NotNull(roles);
        Assert.Equal("country", roles["page-country"]);
        Assert.Equal("area", roles["area"]);
        Assert.Equal("place", roles["place"]);
        page["levels"]![0]!["nameField"] = "display_label";
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline, page.ToJsonString(), allowPageRoleAliases: true));
        Assert.True(CrossTableStorageColumns.KeepsDefinition(baseline, page.ToJsonString(),
            allowPageRoleAliases: true, allowPageNames: true));
        page["levels"]![2]!["key"] = "page-country";
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline, page.ToJsonString(),
            allowPageRoleAliases: true, allowPageNames: true));
        page["levels"]![2]!["key"] = 42;
        Assert.False(CrossTableStorageColumns.KeepsDefinition(baseline, page.ToJsonString(),
            allowPageRoleAliases: true, allowPageNames: true));
    }

    /// <summary>存储层只需要来源表及结构定义，目标访问权限留给固定生成计划。</summary>
    private static MetadataCatalog Catalog(string type="string")
    {
        var catalog=new MetadataCatalog{YzProjectId="1"};catalog.ConfigTables.Add(new(){Id="1",TableName="entry",IsRongyu=1});catalog.ConfigColumns.AddRange([new(){Id="1",ConfigTableId="1",ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id="2",ConfigTableId="1",ColumnName="name",LogicalType="string"},new(){Id="3",ConfigTableId="1",ColumnName="place_id",LogicalType=type,ColumnLength=type=="string"?"64":"",ControlKind="CascadeTree",ControlDetail=JsonSerializer.Serialize(new{sourceMode="crossTable",levels=new object[]{new{table="country",columnPrefix="country"},new{table="area",columnPrefix="area",parentField="country_id"},new{table="place",columnPrefix="place",parentField="area_id"}}})}]);return catalog;
    }
}
