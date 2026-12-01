using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Security;

namespace Metarill.Core.Metadata;

/// <summary>原页面新建初始值的类型转换规则，供配置保存、字段改型和发布生成共用。</summary>
public static class MetadataPageInitialValue
{
    public sealed record ContextValue(string Name);
    public sealed record TimeValue(string Text);

    /// <summary>返回类型化常量或待运行时绑定的上下文符号，解析阶段不读取身份和时钟。</summary>
    public static object Parse(ColumnMetadata column, string value)
    {
        var logical = column.LogicalType.ToLowerInvariant();
        var invalid = "页面初始值与物理字段类型不一致：" + column.ColumnName;
        if (value == "current_yz_project_id" || AccountConditionVariables.IsSupported(value))
        {
            if (logical is not ("id" or "long" or "bigint" or "int64" or "integer" or "int" or "int32" or "string" or "text" or "json" or "varchar"))
                throw new InvalidOperationException(invalid);
            if (logical is "string" or "text" or "varchar")
                _ = StringColumnShape.FromLength(column.ColumnLength);
            return new ContextValue(value);
        }
        if (value == "today")
        {
            if (logical is not ("date" or "datetime" or "timestamp")) throw new InvalidOperationException(invalid);
            return new ContextValue(value);
        }
        try
        {
            return logical switch
            {
                "boolean" or "bool" when value is "0" or "1" => value == "1",
                "boolean" or "bool" when bool.TryParse(value, out var flag) => flag,
                "integer" or "int" or "int32" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer) => integer,
                "id" or "long" or "bigint" or "int64" when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) => id,
                "decimal" or "money" or "number" when ExactNumericValue.TryDecimal(value, out var money) &&
                    DecimalColumnShape.CanStoreExactly(money, column.Precision, column.Scale) => money,
                "double" when ExactNumericValue.TryDouble(value, out var number) => number,
                "date" or "datetime" or "timestamp" => MetadataTemporalLiteral.Calendar(column, value),
                "time" => new TimeValue(MetadataTemporalLiteral.Time(column, value)),
                "point" when PointFieldValue.ParseText(value) is { } point => point,
                "string" or "text" or "varchar" when StringColumnShape.FromLength(column.ColumnLength).CanStore(value) => value,
                "json" => JsonText(value),
                _ => throw new InvalidOperationException(invalid)
            };
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException(invalid, error);
        }
    }

    /// <summary>新增及导入按真实认证值填写文本初始值，列宽不够时在持久化前报告字段。</summary>
    public static string BindTextIdentity(string value, string field, string? length)
    {
        if (!long.TryParse(value, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new BusinessRuleException($"字段 {field} 的初始值缺少有效的身份标识。");
        var text = id.ToString(CultureInfo.InvariantCulture);
        if (!StringColumnShape.FromLength(length).CanStore(text))
            throw new BusinessRuleException($"字段 {field} 的身份初始值超出文本长度。");
        return text;
    }

    /// <summary>认证值须在目标整数列范围内，错误提示定位对应字段。</summary>
    public static int BindInt32Identity(string value, string field)
    {
        if (!int.TryParse(value, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new BusinessRuleException($"字段 {field} 的身份初始值超出整数范围。");
        return id;
    }

    /// <summary>按首版 MySQL JSON 嵌套深度校验文档，保留原字面值和数字文本。</summary>
    private static string JsonText(string value)
    {
        using var document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 100 });
        ValidateJsonElement(document.RootElement);
        return value;
    }

    /// <summary>JsonDocument 延迟读取字符串和数字，生成前验证嵌套值可解码且数值有限。</summary>
    private static void ValidateJsonElement(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    _ = property.Name;
                    ValidateJsonElement(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                    ValidateJsonElement(item);
                break;
            case JsonValueKind.String:
                _ = value.GetString();
                break;
            case JsonValueKind.Number when !value.TryGetDouble(out var number) || !double.IsFinite(number):
                throw new JsonException("JSON 数值超出可保存范围。");
        }
    }
}
