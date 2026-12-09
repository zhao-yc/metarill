using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverWritePlan
{
    internal const string CustomEditorTableId = "2062361618091741184", CustomEditorPageId = "2062361618137833473";
    internal const string CustomDirectoryColumnId = "2122976771870691328", CustomAdminColumnId = "2200000000000101010";
    internal const string CustomDirectoryFieldId = "2122976772110958593", CustomAdminFieldId = "2200000000000101011";
    private const string CreateCustomMenuButtonId = "2122980145554919424";
    private const string CreateCustomMenuRoute = "/admin/custom/config_custom_page/create_menu";
    private const string OldCustomDirectoryControl = """
        {"tableId":"1670722093885591553","table":"config_first_menu","nameField":"name","whereSql":"yz_project_id=@current_yz_project_id","orderBy":"sort_no asc,id asc","optionDetailField":"yz_admin_type_id","optionDetailInFilter":true}
        """;
    internal const string PreviousCustomDirectoryControl = """
        {"table":"config_menu","tableId":"2200000000000000281","nameField":"name","whereSql":"yz_project_id=@current_yz_project_id AND kind='DIRECTORY' AND parent_menu_id IS NULL AND yz_admin_type_id=@formParameters.yzAdminTypeId","orderBy":"sort_no asc,id asc"}
        """;
    private const string CustomDirectoryControl = """
        {"table":"config_menu","tableId":"2200000000000000281","nameField":"name","whereSql":"yz_project_id=@current_yz_project_id AND kind='DIRECTORY' AND parent_menu_id IS NULL AND yz_admin_type_id=@formParameters.yzAdminTypeId","orderBy":"sort_no asc,id asc","optionDetailInFilter":true}
        """;
    private const string CustomDirectoryFieldControl = """{"optionDetailField":"yz_admin_type_id"}""";
    private const string AdminOptionsControl = """{"table":"yz_admin_type","tableId":"1696799308939239425","nameField":"name"}""";

    // 保留 YZP 已有三条页字段的原 ID，只恢复各自的筛选开关。
    internal static readonly (string Field, string Column, string Name, int Visible)[] CustomTextFilters =
    [
        ("2062361842159804417", "2062361842071769088", "id", 0),
        ("2062361842319187970", "2062361842289872896", "name", 1),
        ("2062361842424045569", "2062361842394730496", "page_path", 1),
    ];

    internal sealed record CustomPickerPlan(ColumnMetadata AdminColumn, PageColumnMetadata AdminField, PickerBinding[] Bindings);

    /// <summary>接管原自定义页详情选择器时，核验已有的按钮入口和同后台目录条件，并补齐 C# 新增的后台字段。</summary>
    private static CustomPickerPlan? ResolveCustomPicker(JsonElement source, MetadataCatalog catalog, MenuWorkbenchReplacement workbench)
    {
        if (!Index(source, "configPages").TryGetValue(CustomEditorPageId, out var oldEditor) ||
            Text(oldEditor, "configTableId") != CustomEditorTableId ||
            !Index(source, "configTables").TryGetValue(CustomEditorTableId, out var oldTable) ||
            Text(oldTable, "tableName") != "config_custom_page" ||
            !Index(source, "configButtons").TryGetValue(CreateCustomMenuButtonId, out var oldButton) ||
            Text(oldButton, "configPageId") != CustomEditorPageId || Text(oldButton, "configCustomPageId") is not null ||
            catalog.ConfigTables.SingleOrDefault(table => table.Id == CustomEditorTableId) is not
                { TableName: "config_custom_page", YzProjectId: PlatformProjectId, IsFunctionTable: 0 } ||
            catalog.ConfigPages.SingleOrDefault(page => page.Id == CustomEditorPageId) is not
                { ConfigTableId: CustomEditorTableId, YzProjectId: PlatformProjectId } editor ||
            editor.YzAdminTypeId != workbench.Menu.YzAdminTypeId ||
            !catalog.ConfigButtons.Any(button => Text(button, "id") == CreateCustomMenuButtonId &&
                Text(button, "configPageId") == CustomEditorPageId && Text(button, "configTableId") == CustomEditorTableId &&
                Text(button, "yzProjectId") == PlatformProjectId && Text(button, "sql") == CreateCustomMenuRoute &&
                Text(button, "saveOption") == "NotSave" && Text(button, "place") == "Edit" &&
                button.TryGetProperty("actionType", out var action) && action.ToString() == "1" &&
                button.TryGetProperty("type", out var type) && type.ToString() == "0"))
            return null;

        var directory = catalog.ConfigColumns.SingleOrDefault(row => row.Id == CustomDirectoryColumnId);
        var directoryField = catalog.ConfigPageColumns.SingleOrDefault(row => row.Id == CustomDirectoryFieldId);
        if (directory is not { ConfigTableId: CustomEditorTableId, YzProjectId: PlatformProjectId,
                ColumnName: "config_first_menu_id", ColumnType: "bigint", LogicalType: "int64", ColumnLength: "",
                ControlKind: "List", LinkConfigTableId: WorkbenchTableId } ||
            directory.Extra.GetValueOrDefault("linkConfigPageId").ToString() != workbench.PageId ||
            directory.Extra.GetValueOrDefault("joinTable").ToString() != "config_menu" ||
            directory.Extra.GetValueOrDefault("isAutoPostBackQuery").ToString() != "1" ||
            !SamePickerJson(directory.ControlDetail, CustomDirectoryControl) ||
            !IsEditorField(directoryField, CustomDirectoryColumnId, "config_first_menu_id") ||
            directoryField!.HasRequiredFlag() || directoryField.Extra.GetValueOrDefault("isInFilter").ToString() != "1" ||
            !SamePickerJson(directoryField!.Extra.GetValueOrDefault("controlDetail").ToString(), CustomDirectoryFieldControl))
            return null;

        var admin = catalog.ConfigColumns.SingleOrDefault(row => row.Id == CustomAdminColumnId);
        var adminField = catalog.ConfigPageColumns.SingleOrDefault(row => row.Id == CustomAdminFieldId);
        if (admin is not { ConfigTableId: CustomEditorTableId, YzProjectId: PlatformProjectId,
                ColumnName: "yz_admin_type_id", LogicalType: "int64", ControlKind: "List", LinkConfigTableId: "1696799308939239425" } ||
            admin.Extra.GetValueOrDefault("linkConfigPageId").ToString() != "1696799309006348290" ||
            admin.Extra.GetValueOrDefault("isAutoPostBack").ToString() != "1" ||
            !SamePickerJson(admin.ControlDetail, AdminOptionsControl) ||
            !IsEditorField(adminField, CustomAdminColumnId, "yz_admin_type_id"))
            return null;

        foreach (var (fieldId, columnId, name, visible) in CustomTextFilters)
        {
            var field = catalog.ConfigPageColumns.SingleOrDefault(row => row.Id == fieldId);
            if (field is not { ConfigPageId: CustomEditorPageId, YzProjectId: PlatformProjectId } ||
                field.ConfigColumnId != columnId || field.ColumnName != name || !field.IsListFilterEnabled() ||
                field.IsVisibleInEdit() != (visible == 1) || field.IsVisibleInGrid() != (visible == 1))
                return null;
        }

        return new(admin, adminField!,
        [
            new(new("config_column", Id(directory.Id), new()
            {
                ["config_table_id"] = CustomEditorTableId, ["column_name"] = directory.ColumnName,
                ["yz_project_id"] = PlatformProjectId, ["column_type"] = directory.ColumnType, ["column_length"] = "",
                ["control_kind"] = directory.ControlKind, ["control_detail"] = CustomDirectoryControl, ["join_table"] = "config_menu",
                ["link_config_table_id"] = WorkbenchTableId, ["link_config_page_id"] = workbench.PageId,
                ["is_auto_post_back_query"] = 1,
            }), new()
            {
                ["column_type"] = "nvarchar", ["column_length"] = "50", ["control_detail"] = OldCustomDirectoryControl,
                ["join_table"] = "config_first_menu", ["link_config_table_id"] = FirstMenuTableId,
                ["is_auto_post_back_query"] = 0,
            }, ["yz_project_id", "link_config_page_id"]),
            new(new("config_page_column", Id(CustomDirectoryFieldId), new()
            {
                ["config_page_id"] = CustomEditorPageId, ["config_column_id"] = CustomDirectoryColumnId,
                ["control_detail"] = CustomDirectoryFieldControl, ["is_in_edit"] = 1, ["is_in_grid"] = 1, ["is_in_filter"] = 1, ["is_must"] = 0,
            }), new() { ["control_detail"] = "", ["is_in_filter"] = 0, ["is_must"] = 1 }, ["is_in_filter", "is_must"]),
            new(new("config_button", Id(CreateCustomMenuButtonId), new()
            {
                ["config_table_id"] = CustomEditorTableId, ["config_page_id"] = CustomEditorPageId, ["yz_project_id"] = PlatformProjectId,
                ["sql"] = CreateCustomMenuRoute, ["save_option"] = "NotSave", ["place"] = "Edit", ["action_type"] = 1, ["type"] = 0,
            }), new()),
            .. CustomTextFilters.Select(filter => new PickerBinding(new("config_page_column", Id(filter.Field), new()
            {
                ["config_page_id"] = CustomEditorPageId, ["config_column_id"] = filter.Column,
                ["is_in_filter"] = 1,
            }), new() { ["is_in_filter"] = 0 }, ["is_in_filter"])),
        ]);

        static bool IsEditorField(PageColumnMetadata? field, string columnId, string name) =>
            field is { ConfigPageId: CustomEditorPageId, YzProjectId: PlatformProjectId } && field.ConfigColumnId == columnId &&
            field.ColumnName == name && field.IsVisibleInEdit() && field.IsVisibleInGrid();
    }
}
