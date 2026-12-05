using System.Text.Json;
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

    /// <summary>候选行只能额外显示真实单值字段，不接受虚拟、联接、布局、数组或敏感配置。</summary>
    public static ColumnMetadata Require(TableMetadata target, IReadOnlyList<ColumnMetadata> columns, string field)
    {
        var column = columns.SingleOrDefault(column => column.ColumnName == field);
        if (column is null || target.IsFunctionTable != 0 || column.IsVirtualColumn != 0 ||
            column.ColumnName.EndsWith("_ids", StringComparison.Ordinal) ||
            ExactDataManageValues.IsSensitiveField(column.ColumnName) || string.Equals(column.ControlKind, "Password", StringComparison.OrdinalIgnoreCase) ||
            column.ControlKind is "Title" or "Tab" or "CascadeTree" ||
            column.LogicalType is "json" or "binary" || ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind) ||
            column.Extra.GetValueOrDefault("isJoinColumn").ToString() is "1" or "True" or "true" ||
            !MetadataStoragePolicy.Compile(target, columns).IsPhysical(column))
            throw new InvalidOperationException("下拉辅助字段不存在或不可用：" + field);
        return column;
    }
}
