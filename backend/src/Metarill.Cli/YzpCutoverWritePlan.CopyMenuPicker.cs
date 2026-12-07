using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverWritePlan
{
    private const string CopyFormMenuFieldId = "1762697713650044929";
    private const string CopyMenuControl = """
        {"pageId":"2092484830187962370","buttonText":"","nameField":"name","whereSql":"","orderBy":""}
        """;
    private const string LegacyMenuOverride = """
        {"table":"config_first_menu","orderBy":"id desc","tableId":"1670722093885591553","whereSql":"yz_project_id=@formParameters.copyTable.toYzProjectId","nameField":"name"}
        """;
    private static readonly (string Field, string Legacy, string Target, string Name)[] CopyPickerFields =
    [
        ("2092484831475613698", "1670722131416223746", "2200000000000000294", "yz_project_id"),
        ("2092484837548965889", "1764267320265498625", "2200000000000000295", "yz_admin_type_id"),
        ("2092484832490635266", "1670722375038177282", "2200000000000000292", "name"),
        ("2092484833325301761", "1670722375289835521", "2200000000000000301", "sort_no"),
        ("2092484834445180929", "1670722375809929217", "2200000000000000300", "icon_name"),
        ("2092484836190011393", "1670722376132890626", "2200000000000000302", "is_hidden"),
    ];

    internal sealed record PickerBinding(Row Target, Dictionary<string, object?> Legacy, string[]? OptionalLegacy = null);

    /// <summary>只接替既有复制表选择页。已发布目录须保留原表单身份、同后台和完整只读字段映射。</summary>
    private static IReadOnlyList<PickerBinding>? ResolveCopyPicker(JsonElement source, MetadataCatalog catalog, MenuWorkbenchReplacement workbench)
    {
        var oldPages = Index(source, "configPages");
        if (!oldPages.TryGetValue(PlatformTableCopy.MenuPageId, out var legacyPage)) return [];
        if (Text(legacyPage, "configTableId") is not (FirstMenuTableId or WorkbenchTableId) ||
            !oldPages.TryGetValue(PlatformTableCopy.PageId, out var oldForm) ||
            Text(oldForm, "configTableId") != PlatformTableCopy.TableId ||
            !Index(source, "configTables").TryGetValue(PlatformTableCopy.TableId, out var oldTable) ||
            Text(oldTable, "tableName") != "copy_table" ||
            catalog.ConfigTables.SingleOrDefault(table => table.Id == PlatformTableCopy.TableId) is not { } formTable ||
            catalog.ConfigPages.SingleOrDefault(page => page.Id == PlatformTableCopy.PageId) is not { } formPage ||
            !PlatformTableCopy.IsForm(formTable, formPage) || formPage.ConfigTableId != formTable.Id ||
            formPage.YzAdminTypeId != workbench.Menu.YzAdminTypeId ||
            catalog.ConfigPages.SingleOrDefault(page => page.Id == PlatformTableCopy.MenuPageId) is not
                { ConfigTableId: WorkbenchTableId, YzProjectId: PlatformProjectId, IsNew: 0, IsSave: 0, IsDelete: 0 } picker ||
            picker.YzAdminTypeId != workbench.Menu.YzAdminTypeId || PageUpdatePolicy.CanUpdate(picker) ||
            MetadataFormDefault.EmitsDetail(picker) || picker.OrderBy != "sort_no asc" || picker.WhereSql != "" ||
            picker.Extra.GetValueOrDefault("type").ToString() != "1")
            return null;

        var column = catalog.ConfigColumns.SingleOrDefault(row => row.Id == PlatformTableCopy.MenuFieldId);
        var formField = catalog.ConfigPageColumns.SingleOrDefault(row => row.Id == CopyFormMenuFieldId);
        if (column is not { ConfigTableId: PlatformTableCopy.TableId, YzProjectId: PlatformProjectId,
                ColumnName: "to_config_first_menu_id", ControlKind: "SelectPage", LinkConfigTableId: WorkbenchTableId } ||
            column.Extra.GetValueOrDefault("linkConfigPageId").ToString() != PlatformTableCopy.MenuPageId ||
            column.Extra.GetValueOrDefault("joinTable").ToString() != "config_menu" || !SamePickerJson(column.ControlDetail, CopyMenuControl) ||
            formField is not { ConfigPageId: PlatformTableCopy.PageId, ConfigColumnId: PlatformTableCopy.MenuFieldId,
                YzProjectId: PlatformProjectId } || !formField.IsVisibleInEdit() || !formField.HasRequiredFlag() ||
            formField.Extra.GetValueOrDefault("controlDetail").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            return null;

        var pageFields = catalog.ConfigPageColumns.Where(row => row.ConfigPageId == picker.Id).ToDictionary(row => row.Id, StringComparer.Ordinal);
        if (pageFields.Count != CopyPickerFields.Length)
            return null;

        var bindings = new List<PickerBinding>
        {
            new(new("config_page", Id(picker.Id), new()
            {
                ["config_table_id"] = workbench.TableId, ["yz_project_id"] = PlatformProjectId, ["type"] = 1,
                ["where_sql"] = "", ["order_by"] = picker.OrderBy, ["is_edit"] = 1,
                ["is_new"] = 0, ["is_save"] = 0, ["is_update"] = 0, ["is_delete"] = 0, ["is_not_generate_detail_page"] = 1,
            }), new() { ["config_table_id"] = FirstMenuTableId, ["is_new"] = 1, ["is_save"] = 1,
                ["is_update"] = 1, ["is_delete"] = 1, ["is_not_generate_detail_page"] = 0 }),
            new(new("config_column", Id(column.Id), new()
            {
                ["config_table_id"] = formTable.Id, ["column_name"] = column.ColumnName, ["control_kind"] = column.ControlKind,
                ["yz_project_id"] = PlatformProjectId,
                ["control_detail"] = CopyMenuControl, ["join_table"] = "config_menu",
                ["link_config_table_id"] = workbench.TableId, ["link_config_page_id"] = picker.Id,
            }), new() { ["join_table"] = "config_first_menu", ["link_config_table_id"] = FirstMenuTableId },
                ["link_config_table_id", "link_config_page_id", "yz_project_id"]),
            new(new("config_page_column", Id(formField.Id), new()
            {
                ["config_page_id"] = formPage.Id, ["config_column_id"] = column.Id, ["control_detail"] = "",
                ["is_in_edit"] = 1, ["is_must"] = 1,
            }), new() { ["control_detail"] = LegacyMenuOverride }),
        };
        foreach (var (fieldId, oldId, targetId, name) in CopyPickerFields)
        {
            if (!pageFields.TryGetValue(fieldId, out var field) || field.ConfigColumnId != targetId ||
                field.YzProjectId != PlatformProjectId || field.ColumnName != name || field.IsVisibleInEdit() ||
                !catalog.ConfigColumns.Any(item => item.Id == targetId && item.ConfigTableId == workbench.TableId && item.ColumnName == name))
                return null;
            bindings.Add(new(new("config_page_column", Id(fieldId), new()
            {
                ["config_page_id"] = picker.Id, ["config_column_id"] = targetId, ["is_in_edit"] = 0,
            }), new() { ["config_column_id"] = oldId, ["is_in_edit"] = 1 }));
        }
        return bindings;
    }

    /// <summary>只忽略 JSON 属性顺序与空白，实际条件、标识和字段受到完整校验。</summary>
    internal static bool SamePickerJson(string actual, string expected)
    {
        try
        {
            using var left = JsonDocument.Parse(actual);
            using var right = JsonDocument.Parse(expected);
            return JsonElement.DeepEquals(left.RootElement, right.RootElement);
        }
        catch (JsonException) { return false; }
    }
}
