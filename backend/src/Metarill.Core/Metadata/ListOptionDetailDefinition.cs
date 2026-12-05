using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Security;

namespace Metarill.Core.Metadata;

/// <summary>原下拉候选辅助字段沿表字段定义、页面覆盖及当前字典确定。</summary>
public static class ListOptionDetailDefinition
{
    public const string Key = "optionDetailField";
    public const string FilterKey = "optionDetailInFilter";

    /// <summary>沿原下拉规则，页面可明确留空；换字典时不继承旧字典的字段及筛选开关。</summary>
    public static (string? Field, bool InFilter) Resolve(string? columnDetail, string? pageDetail, bool sameDictionary = true)
    {
        using var baseline = JsonDocument.Parse(ObjectOrEmpty(columnDetail));
        using var overlay = JsonDocument.Parse(ObjectOrEmpty(pageDetail));
        return Resolve(baseline.RootElement, overlay.RootElement, sameDictionary);
    }

    public static (string? Field, bool InFilter) Resolve(JsonElement baseline, JsonElement overlay, bool sameDictionary = true)
    {
        var changed = !sameDictionary || ChangesTarget(baseline, overlay, "tableId") || ChangesTarget(baseline, overlay, "table");
        var field = overlay.TryGetProperty(Key, out _) ? Read(overlay) : changed ? null : Read(baseline);
        return (field, field is not null && !changed &&
            baseline.TryGetProperty(FilterKey, out var flag) && flag.ValueKind == JsonValueKind.True);
    }

    public static string? Read(string? detail)
    {
        using var document = JsonDocument.Parse(ObjectOrEmpty(detail));
        return Read(document.RootElement);
    }

    private static string ObjectOrEmpty(string? detail) => detail?.TrimStart().StartsWith('{') == true ? detail : "{}";

    // 按原数字词元比较标识，旧数字型长 ID 和等值字符串指向同一目标。
    private static bool ChangesTarget(JsonElement baseline, JsonElement overlay, string key) =>
        baseline.TryGetProperty(key, out var previous) && overlay.TryGetProperty(key, out var next) &&
        !JavaWhitespace.IsBlank(previous.ToString()) && !JavaWhitespace.IsBlank(next.ToString()) &&
        previous.ToString() != next.ToString();

    private static string? Read(JsonElement detail)
    {
        if (!detail.TryGetProperty(Key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw new InvalidOperationException("下拉辅助字段必须为字段名文本。");
        var field = value.GetString()!.Trim();
        if (field.Length == 0) return null;
        MetadataValidation.RequireIdentifier(field);
        return field;
    }

    /// <summary>同一类型沿用平台的标量文本格式，空值留给原选择器的纯名称行。</summary>
    public static string? Text(string label, string logicalType, object? value)
    {
        var text = MultiValueLabel.Text(logicalType, value);
        return JavaWhitespace.IsBlank(text) ? null : label + "：" + text;
    }

    /// <summary>候选行只能额外显示真实单值字段，不接受虚拟、联接、布局、数组或敏感配置。</summary>
    public static ColumnMetadata Require(TableMetadata target, IReadOnlyList<ColumnMetadata> columns, string field)
    {
        var column = columns.SingleOrDefault(column => column.ColumnName == field);
        if (column is null || !IsSelectable(target, column, MetadataStoragePolicy.Compile(target, columns)))
            throw new InvalidOperationException("下拉辅助字段不存在或不可用：" + field);
        return column;
    }

    /// <summary>字段候选与保存、生成共用物理存储和凭据检查。</summary>
    public static bool IsSelectable(TableMetadata target, ColumnMetadata column, MetadataStoragePlan storage) =>
        target.IsFunctionTable == 0 && MetadataValidation.IsIdentifier(column.ColumnName) && column.IsVirtualColumn == 0 &&
        !column.ColumnName.EndsWith("_ids", StringComparison.Ordinal) &&
        !ExactDataManageValues.IsSensitiveField(column.ColumnName) &&
        !(target.TableName == "yz_manager" && column.ColumnName is ("salt" or "old_password")) &&
        !string.Equals(column.ControlKind, "Password", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(column.ControlKind, "Title", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(column.ControlKind, "Tab", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(column.ControlKind, "CascadeTree", StringComparison.OrdinalIgnoreCase) &&
        column.LogicalType is not ("" or "json" or "binary") && !ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind) &&
        column.Extra.GetValueOrDefault("isJoinColumn").ToString() is not ("1" or "True" or "true") &&
        storage.IsPhysical(column);

    /// <summary>原辅助文字和配置选择使用同一字段标题。</summary>
    public static string Label(ColumnMetadata column) => JavaWhitespace.IsBlank(column.Name) ? column.ColumnName : column.Name;
}
