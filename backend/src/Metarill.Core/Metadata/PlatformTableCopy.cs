namespace Metarill.Core.Metadata;

/// <summary>原平台复制表的固定功能页、按钮和选择页身份。</summary>
public static class PlatformTableCopy
{
    public const string TableId = "1762697476550234114";
    public const string PageId = "1762697476680257537";
    public const string ButtonId = "1762710292862619650";
    public const string MenuPageId = "2092484830187962370";
    public const string MenuFieldId = "1762697713180282881";
    public const string FromProjectFieldId = "1762697710948913154";
    public const string FromTableFieldId = "1762697711867465729";
    public const string ToProjectFieldId = "1762697712580497410";
    public const string LegacyRoute = "/admin/custom/copy_table/copy";
    public const string PlatformProjectId = "1608097412978577409";

    public static bool IsForm(TableMetadata table, PageMetadata page) =>
        table.Id == TableId && table.TableName == "copy_table" && table.IsFunctionTable == 1
        && table.YzProjectId == PlatformProjectId && page.Id == PageId && page.YzProjectId == PlatformProjectId;

    public static bool IsFormOption(string columnId) => columnId is FromProjectFieldId or FromTableFieldId or ToProjectFieldId;

    public static bool IsMenuPicker(TableMetadata table, PageMetadata page) => table.TableName == "config_menu"
        && table.YzProjectId == PlatformProjectId && page.Id == MenuPageId && page.YzProjectId == PlatformProjectId;
}
