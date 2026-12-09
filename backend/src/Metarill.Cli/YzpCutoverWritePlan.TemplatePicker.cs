using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverWritePlan
{
    internal const string ProjectVersionPageId = "6186303424888832";
    internal const string ProjectVersionFieldId = "1669606903854936066";
    private const string LegacyProjectVersionDefault = "2104907095303213057";
    private const string JavaProjectVersionPicker = """
        {"table":"yz_yzp_version","orderBy":"","tableId":"6186338421112832","whereSql":"","nameField":"name"}
        """;
    private static readonly string CSharpProjectVersionPicker = JsonSerializer.Serialize(new
        { catalog = TemplateVersionCatalog.CatalogId, nameField = "name" });

    /// <summary>核对原项目页和固定目录，再迁移已知的四个版本下拉配置值。</summary>
    private static PickerBinding[] ResolveTemplatePicker(JsonElement source, MetadataCatalog catalog)
    {
        var tableId = TemplateVersionCatalog.ProjectTableId;
        var columnId = TemplateVersionCatalog.VersionColumnId;
        if (!Index(source, "configTables").TryGetValue(tableId, out var oldTable) || Text(oldTable, "tableName") != "yz_project" ||
            !Index(source, "configPages").TryGetValue(ProjectVersionPageId, out var oldPage) || Text(oldPage, "configTableId") != tableId ||
            !catalog.ConfigTables.Any(table => table.Id == tableId && table.TableName == "yz_project" && table.YzProjectId == PlatformProjectId) ||
            !catalog.ConfigPages.Any(page => page.Id == ProjectVersionPageId && page.ConfigTableId == tableId && page.YzProjectId == PlatformProjectId) ||
            catalog.ConfigColumns.SingleOrDefault(item => item.Id == columnId) is not
                { ColumnName: "yz_yzp_version_id", ControlKind: "List", LogicalType: "int64", IsVirtualColumn: 0 } column ||
            column.ConfigTableId != tableId || column.YzProjectId != PlatformProjectId || !SamePickerJson(column.ControlDetail, CSharpProjectVersionPicker) ||
            !string.IsNullOrEmpty(column.LinkConfigTableId) || column.Extra.GetValueOrDefault("linkConfigPageId").ToString().Length != 0 ||
            column.Extra.GetValueOrDefault("isJoinColumn").ToString() is "1" or "True" ||
            catalog.ConfigPageColumns.SingleOrDefault(item => item.Id == ProjectVersionFieldId) is not { } field ||
            field.ConfigPageId != ProjectVersionPageId || field.ConfigColumnId != columnId || field.YzProjectId != PlatformProjectId ||
            !field.IsVisibleInEdit() || field.Extra.GetValueOrDefault("controlDetail").ToString().Length != 0 ||
            field.Extra.GetValueOrDefault("defaultValue").ValueKind != JsonValueKind.String ||
            field.Extra.GetValueOrDefault("defaultValue").GetString() != TemplateVersionCatalog.CurrentId ||
            catalog.ConfigPageColumns.Count(item => item.ConfigPageId == ProjectVersionPageId && item.ConfigColumnId == columnId) != 1)
            throw new InvalidOperationException("项目模板版本下拉的原页面、字段或发布目录不一致，未切换模板版本。");

        var description = column.Extra.GetValueOrDefault("description").ToString();
        var hint = field.Extra.GetValueOrDefault("hint").ToString();
        if (string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(hint))
            throw new InvalidOperationException("项目模板版本下拉的发布说明缺失，未切换模板版本。");

        return
        [
            new(new("config_column", Id(columnId), new()
            {
                ["config_table_id"] = tableId, ["column_name"] = column.ColumnName, ["control_kind"] = column.ControlKind,
                ["link_config_table_id"] = null, ["link_config_page_id"] = null,
                ["control_detail"] = CSharpProjectVersionPicker, ["description"] = description,
            }), new()
            {
                ["control_detail"] = JavaProjectVersionPicker,
                ["description"] = "新项目默认 v8；旧项目保留原版本。已有生成目录不能直接切换版本。",
            }, ["description"]),
            new(new("config_page_column", Id(ProjectVersionFieldId), new()
            {
                ["config_page_id"] = ProjectVersionPageId, ["config_column_id"] = columnId, ["control_detail"] = "",
                ["link_config_table_id"] = null, ["link_config_page_id"] = null,
                ["default_value"] = TemplateVersionCatalog.CurrentId, ["hint"] = hint,
            }), new()
            {
                ["default_value"] = LegacyProjectVersionDefault,
                ["hint"] = "新项目默认使用 v8；旧项目保留原版本。已有生成目录不能直接切换版本。",
            }, ["default_value", "hint"]),
        ];
    }
}
