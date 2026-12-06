using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;

namespace Metarill.Core.Metadata;

/// <summary>原详情的配置保存与生成共用默认值来源及数值语义。</summary>
public static class MetadataFormDefault
{
    /// <summary>只有缺省或显式 null 才继承表列；空字符串继续覆盖表列默认值。</summary>
    public static bool HasOverride(PageColumnMetadata field) =>
        field.Extra.TryGetValue("defaultValue", out var value) && value.ValueKind != JsonValueKind.Null;

    public static string ConfiguredValue(ColumnMetadata column, PageColumnMetadata field) =>
        HasOverride(field) ? field.Extra["defaultValue"].ToString() : column.DefaultValue;

    /// <summary>原附件和多选控件从空数组开始，不消费标量默认值。</summary>
    public static bool StartsWithEmptyArray(ColumnMetadata column) => column.ControlKind is
        "Image" or "MultiImage" or "Upload" or "Video" or "FileLibrary" or "MultiCheckBoxDatabase" or "MultiSelectPage";

    /// <summary>原详情开关同时用于模板、路由和已发布默认值校验。</summary>
    public static bool EmitsDetail(PageMetadata page) => !Enabled(page.Extra, "isNotGenerateDetailPage");

    /// <summary>原非冗余详情中，联接和布局列只展示回读值。</summary>
    public static bool IsNonRedundantDisplay(ColumnMetadata column) =>
        Enabled(column.Extra, "isJoinColumn") ||
        column.ColumnName is "insert_manager_real_name" or "update_manager_real_name" or "insert_user_name" or "update_user_name" ||
        column.ControlKind is "Title" or "Tab";

    /// <summary>沿用原详情对元数据开关的布尔和整数兼容。</summary>
    private static bool Enabled(IReadOnlyDictionary<string, JsonElement> extra, string key)
    {
        if (!extra.TryGetValue(key, out var flag) || flag.ValueKind is JsonValueKind.Null or JsonValueKind.False ||
            flag.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(flag.GetString())) return false;
        if (flag.ValueKind == JsonValueKind.True) return true;
        return int.TryParse(flag.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value == 1 : throw new InvalidOperationException("原详情配置必须是明确整数。");
    }

    /// <summary>按原详情可接受的字面值读取数值及布尔；其他类型保留原文本渲染路径。</summary>
    public static object? ReadScalar(ColumnMetadata column, string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || StartsWithEmptyArray(column)) return null;
        var name = column.ColumnName;
        return column.LogicalType.ToLowerInvariant() switch
        {
            "integer" or "int" or "int32" => ReadInteger(name, raw, int32: true, allowExactNotation: true),
            "id" or "long" or "bigint" or "int64" => ReadInteger(name, raw, int32: false),
            "boolean" or "bool" => raw.Trim() == "null" ? null : ReadBoolean(name, raw),
            "decimal" or "money" or "number" => ExactNumericValue.TryDecimal(raw, out var amount) ? amount :
                throw new InvalidOperationException("原详情小数无法精确表示：" + name),
            "double" => ExactNumericValue.TryDouble(raw, out var number) ? number :
                throw new InvalidOperationException("原详情浮点默认值无效：" + name),
            _ => null
        };
    }

    /// <summary>原布尔选项支持明确的 true／false 与 0／1 字面值。</summary>
    public static bool ReadBoolean(string name, string value) => value switch
    {
        "0" => false,
        "1" => true,
        _ when bool.TryParse(value, out var boolean) => boolean,
        _ => throw new InvalidOperationException("布尔常量必须为 true、false、0 或 1：" + name)
    };

    /// <summary>按字段位宽解析整数；只有原 INT 表单允许能无损转整数的小数或指数写法。</summary>
    public static long ReadInteger(string name, string value, bool int32, bool allowExactNotation = false)
    {
        var valid = long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer) ||
            (allowExactNotation && ExactNumericValue.TryInt64(value, out integer));
        if (!valid || int32 && integer is (< int.MinValue or > int.MaxValue))
            throw new InvalidOperationException("整数默认值与字段位宽不一致：" + name);
        return integer;
    }
}
