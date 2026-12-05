using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Security;

namespace Metarill.Core.Metadata;

/// <summary>详情下拉的候选辅助字段由页面级配置发布，表级定义和筛选仍使用原候选字段。</summary>
public static class ListOptionDetailDefinition
{
    public const string Key = "optionDetailField";

    public static string? Read(string? pageDetail)
    {
        if (pageDetail?.TrimStart().StartsWith('{') != true) return null;
        using var document = JsonDocument.Parse(pageDetail);
        if (!document.RootElement.TryGetProperty(Key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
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
