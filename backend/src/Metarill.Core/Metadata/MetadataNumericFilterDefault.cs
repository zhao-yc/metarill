using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;

namespace Metarill.Core.Metadata;

/// <summary>数值筛选默认值使用与原控件和列表请求一致的数值类型。</summary>
public static class MetadataNumericFilterDefault
{
    /// <summary>整数、小数和双精度默认值按实际控件的值类型提交，复选使用对应数组。</summary>
    public static object? Read(ColumnMetadata column, PageColumnMetadata field)
    {
        var logicalType = column.LogicalType.ToLowerInvariant();
        var usesDecimal = logicalType is "decimal" or "money" or "number";
        var usesDouble = logicalType == "double";
        if ((!usesDecimal && !usesDouble && logicalType is not ("int" or "integer" or "int32")) ||
            ConfiguredValue(column, field, out var control) is not { } text)
            return null;

        var checkboxArray = column.Extra.TryGetValue("filterControlKind", out var filter) && filter.ToString() == "CheckBox";
        var canonical = checkboxArray || control is "ConstList" or "ConstDownList";
        var valueType = logicalType switch
        {
            "double" => "可表示的有限双精度数",
            _ when usesDecimal => "可精确表示的十进制数",
            _ => "有效的 32 位整数"
        };
        var requirement = checkboxArray ? $"{valueType}或由这些值构成的数组" : valueType;
        BusinessRuleException InvalidDefault() =>
            new($"页面 {field.ConfigPageId} 的字段 {column.ColumnName} 的筛选默认值须为{requirement}。");

        if (usesDecimal)
        {
            // 普通输入保留配置文本，常量选项和复选统一成与候选值相同的规范十进制文本。
            string ReadDecimal(string item)
            {
                if (!ExactNumericValue.TryDecimal(item, out var value)) throw InvalidDefault();
                return canonical ? value.ToString("G29", CultureInfo.InvariantCulture) : item;
            }
            return checkboxArray ? ReadArray(text, ReadDecimal, InvalidDefault) : ReadDecimal(text);
        }

        if (usesDouble)
        {
            // 原普通输入保留科学计数法文本，选项使用和候选一致的有限数字。
            double ReadDouble(string item)
            {
                if (!ExactNumericValue.TryDouble(item, out var value)) throw InvalidDefault();
                return value == 0 ? 0 : value;
            }
            if (checkboxArray) return ReadArray(text, ReadDouble, InvalidDefault);
            var value = ReadDouble(text);
            return canonical ? value : text;
        }

        // 整数仍兼容千位分隔、符号和整值小数。
        int ReadInteger(string item) => int.TryParse(item, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value : throw InvalidDefault();
        return checkboxArray ? ReadArray(text, ReadInteger, InvalidDefault) : ReadInteger(text);
    }

    /// <summary>配置写入与生成共用校验，复选数组的任何无效项都会拒绝整项配置。</summary>
    public static void Validate(ColumnMetadata column, PageColumnMetadata field) => _ = Read(column, field);

    /// <summary>单个默认值归一为一项，直接读取 JSON 数字原文以免经过浮点转换。</summary>
    private static T[] ReadArray<T>(string text, Func<string, T> read, Func<BusinessRuleException> invalidDefault)
    {
        if (!text.TrimStart().StartsWith('[')) return [read(text)];
        try
        {
            using var document = JsonDocument.Parse(text);
            var values = new T[document.RootElement.GetArrayLength()];
            var index = 0;
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                values[index++] = entry.ValueKind switch
                {
                    JsonValueKind.Number => read(entry.GetRawText()),
                    JsonValueKind.String => read(entry.GetString()!),
                    _ => throw invalidDefault()
                };
            }
            return values;
        }
        catch (JsonException)
        {
            throw invalidDefault();
        }
    }

    /// <summary>按实际页面覆盖识别数值输入和常量控件，保留关系 ID、日期及级联的专用处理。</summary>
    private static string? ConfiguredValue(ColumnMetadata column, PageColumnMetadata field, out string control)
    {
        control = column.ControlKind;
        if (!field.IsListFilterEnabled() || column.IsVirtualColumn != 0 || column.ControlKind == "CascadeTree")
            return null;

        if (field.Extra.TryGetValue("controlKind", out var value) && value.ToString().Length > 0)
            control = value.ToString();
        if (control is not ("" or "Text" or "TextArea" or "Number" or "RTF" or "ConstList" or "ConstDownList" or "CheckBox") ||
            !field.Extra.TryGetValue("queryDefaultValue", out var configured))
            return null;
        var text = configured.ToString();
        // 配置保存和生成沿用原筛选的空白规则，避免把空白配置交给数值解析。
        return JavaWhitespace.IsBlank(text) ? null : text;
    }
}
