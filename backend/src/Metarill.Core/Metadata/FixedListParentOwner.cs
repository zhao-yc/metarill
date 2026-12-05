using System.Globalization;
using System.Text.Json;

namespace Metarill.Core.Metadata;

/// <summary>下拉固定归属声明和外键约束由配置保存与代码生成共用。</summary>
public static class FixedListParentOwner
{
    public const string PropertyName = "sourceParentOwnerColumnId";

    /// <summary>区分省略和无效值，避免页面用显式 null 清除继承的归属。</summary>
    public static string? Read(JsonElement detail) => detail.TryGetProperty(PropertyName, out var owner)
        ? owner.ValueKind == JsonValueKind.String ? owner.GetString() : ""
        : null;

    /// <summary>固定归属只接受规范的正整数字符串 ID，完整保留 bigint 精度。</summary>
    public static bool TryGetId(string? value, out long id) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == value;

    /// <summary>即使旧冗余表上保留同名列，联接配置也不能承担固定归属边。</summary>
    public static bool IsStoredInteger(ColumnMetadata column, MetadataStoragePlan storage)
    {
        var joined = column.Extra.GetValueOrDefault("isJoinColumn");
        return column.LogicalType == "int64" && joined.ValueKind != JsonValueKind.True && joined.ToString() != "1" &&
            column.ControlKind is not ("Title" or "Tab") && storage.IsPhysical(column);
    }
}
