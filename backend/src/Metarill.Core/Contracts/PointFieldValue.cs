using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Metarill.Core.Contracts;

/// <summary>原文本输入与原生空间列之间采用二维 WKT，非零 SRID 随值保留。</summary>
public static partial class PointFieldValue
{
    private const string Coordinate = @"[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?";
    private const string FormatError = "坐标必须为 POINT(x y) 或 SRID=编号;POINT(x y)，且两个坐标必须是有效有限数值。";

    /// <summary>保留真正的空值和有限坐标，拒绝其他几何形状、额外维度和无效 SRID。</summary>
    public static bool TryNormalize(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value)) return true;

        var match = PointPattern().Match(value);
        if (!match.Success ||
            !ExactNumericValue.TryDouble(match.Groups["x"].Value, out var x) ||
            !ExactNumericValue.TryDouble(match.Groups["y"].Value, out var y))
            return false;

        var srid = match.Groups["srid"];
        uint referenceId = 0;
        if (srid.Success && !uint.TryParse(srid.Value, NumberStyles.None, CultureInfo.InvariantCulture, out referenceId))
            return false;

        var point = $"POINT({ExactNumericValue.FormatDouble(x)} {ExactNumericValue.FormatDouble(y)})";
        normalized = referenceId == 0 ? point : $"SRID={referenceId.ToString(CultureInfo.InvariantCulture)};{point}";
        return true;
    }

    /// <summary>请求和 Excel 共用同一坐标格式，格式错误保留各入口的定位能力。</summary>
    public static string? Parse(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => ParseText(value.GetString()),
        _ => throw new JsonException(FormatError)
    };

    /// <summary>规范化单个坐标文本，非法输入由边界按现有参数错误机制处理。</summary>
    public static string? ParseText(string? value) =>
        TryNormalize(value, out var normalized) ? normalized : throw new JsonException(FormatError);

    /// <summary>服务端手写钩子写入同样验证，错误包含配置中的字段名。</summary>
    public static string? ForSave(string? value, string fieldName) =>
        TryNormalize(value, out var normalized) ? normalized : throw new BusinessRuleException($"字段 {fieldName}：{FormatError}");

    [GeneratedRegex(@"\A\s*(?:SRID\s*=\s*(?<srid>[0-9]{1,10})\s*;\s*)?POINT\s*\(\s*(?<x>" +
        Coordinate + @")\s+(?<y>" + Coordinate + @")\s*\)\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PointPattern();
}
