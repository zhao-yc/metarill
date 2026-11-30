using Metarill.Core.Contracts;

namespace Metarill.Core.Metadata;

/// <summary>固定时间值必须能由声明的物理类型无损保存，配置保存、默认值与页面生成复用判定。</summary>
public static class MetadataTemporalLiteral
{
    /// <summary>日期只允许日历日期，日期时间保留声明精度以内的秒小数。</summary>
    public static DateTime Calendar(ColumnMetadata column, string value)
    {
        var dateOnly = column.LogicalType.Equals("date", StringComparison.OrdinalIgnoreCase);
        if (!CalendarColumnDefault.TryParse(value, dateOnly, out var parsed))
            throw new InvalidOperationException("页面初始值与日期类型不一致：" + column.ColumnName);
        var precision = MetadataColumnTypePolicy.TemporalPrecision(column);
        var quantum = 10L;
        for (var digit = precision; digit < 6; digit++) quantum *= 10;
        if (parsed.Ticks % quantum != 0)
            throw new InvalidOperationException("页面初始值超过日期时间字段的小数秒精度：" + column.ColumnName);
        return parsed;
    }

    /// <summary>原 time 控件填写日内时刻，普通 TIME 字段仍可填写有符号的持续时间。</summary>
    public static string Time(ColumnMetadata column, string value)
    {
        var precision = MetadataColumnTypePolicy.TemporalPrecision(column);
        return column.ControlKind == "time" ? ClockTimeValue.DefaultText(value, precision) : SqlTimeValue.DefaultText(value, precision);
    }
}
