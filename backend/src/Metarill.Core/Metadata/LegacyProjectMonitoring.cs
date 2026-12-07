namespace Metarill.Core.Metadata;

/// <summary>平台固定的原监控目录、记录范围与手动检测按钮。</summary>
public static class LegacyProjectMonitoring
{
    public const string ProjectId = "1608097412978577409";
    public const string TargetTableId = "2060627324461780992";
    public const string RecordTableId = "2060627352249044992";
    public const string TargetPageId = "2060627326382751746";
    public const string RecordPageId = "2060627352286773250";
    public const string ChildPageId = "2060723920222425088";
    public const string CheckButtonId = "2060627695812874240";
    public const string CheckPath = "/admin/custom/project_monitor/check";

    public static bool IsTable(TableMetadata table) => table.YzProjectId == ProjectId &&
        (table.Id, table.TableName) is (TargetTableId, "project_monitor_target") or (RecordTableId, "project_monitor_record");

    public static bool IsPage(TableMetadata table, PageMetadata page) => IsTable(table) &&
        page.YzProjectId == ProjectId && page.ConfigTableId == table.Id && (table.Id, page.Id) is
        (TargetTableId, TargetPageId) or (RecordTableId, RecordPageId or ChildPageId);
}
