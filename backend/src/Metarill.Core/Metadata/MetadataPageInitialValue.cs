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
                "string" or "text" or "varchar" when StringColumnShape.FromLength(column.ColumnLength).CanStore(value) => value,
                "json" => value,
                _ => throw new InvalidOperationException(invalid)
            };
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException(invalid, error);
        }
    }
}
