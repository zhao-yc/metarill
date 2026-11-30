using System.Text.Json;

namespace Metarill.Core.Metadata;

/// <summary>原 Excel 配置和 C# 开关供页面生成及权限目录共用。</summary>
public static class PageExcelPolicy
{
    public static bool SupportsRecordTransfer(TableMetadata table) => table.IsFunctionTable == 0 && table.IsView == 0;
    public static bool CanImport(PageMetadata page) => page.IsImport == 1 || !string.IsNullOrWhiteSpace(ImportMethod(page));
    public static bool CanExport(PageMetadata page) => page.IsExport == 1 || ExportMethod(page) is "list" or "edit";
    public static string ImportMethod(PageMetadata page) => Method(page, "importMethod");
    public static string ExportMethod(PageMetadata page) => Method(page, "exportMethod");

    private static string Method(PageMetadata page, string key) =>
        page.Extra.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
