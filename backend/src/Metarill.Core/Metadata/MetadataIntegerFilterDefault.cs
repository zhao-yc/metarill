using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;

namespace Metarill.Core.Metadata;

/// <summary>原整数输入、常量和复选筛选使用与列表请求一致的 Int32 默认值。</summary>
public static class MetadataIntegerFilterDefault
{
    /// <summary>保留原千位分隔、符号及整值小数格式，实际请求只使用精确的整数。</summary>
    public static int? Read(ColumnMetadata column, PageColumnMetadata field) =>
        !UsesCheckboxArray(column) && ConfiguredValue(column, field) is { } text
            ? ParseInteger(text, column, field, checkboxArray: false)
            : null;

    /// <summary>原复选允许一个默认整数或 JSON 整数数组。选择顺序和空数组都原样保留。</summary>
    public static int[]? ReadCheckbox(ColumnMetadata column, PageColumnMetadata field)
    {
        if (!UsesCheckboxArray(column) || ConfiguredValue(column, field) is not { } text)
            return null;
        if (!text.TrimStart().StartsWith('[')) return [ParseInteger(text, column, field, checkboxArray: true)];

        try
        {
            using var document = JsonDocument.Parse(text);
            var values = new int[document.RootElement.GetArrayLength()];
            var index = 0;
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))
                    throw InvalidDefault(column, field, checkboxArray: true);
                values[index++] = ParseInteger(entry.ToString(), column, field, checkboxArray: true);
            }
            return values;
        }
        catch (JsonException)
        {
            throw InvalidDefault(column, field, checkboxArray: true);
        }
    }

    /// <summary>配置写入和生成使用同一份类型规则，数组中的任何无效项都使整个配置失效。</summary>
    public static void Validate(ColumnMetadata column, PageColumnMetadata field)
    {
        if (UsesCheckboxArray(column)) _ = ReadCheckbox(column, field);
        else _ = Read(column, field);
    }

    private static bool UsesCheckboxArray(ColumnMetadata column) =>
        column.Extra.TryGetValue("filterControlKind", out var filter) && filter.ToString() == "CheckBox";

    /// <summary>只处理此处实际提交整数值的输入和常量控件，关系 ID、日期和级联保留各自的合同。</summary>
    private static string? ConfiguredValue(ColumnMetadata column, PageColumnMetadata field)
    {
        if (!field.IsListFilterEnabled() || column.IsVirtualColumn != 0 ||
            column.LogicalType.ToLowerInvariant() is not ("int" or "integer" or "int32") || column.ControlKind == "CascadeTree")
            return null;

        var control = field.Extra.TryGetValue("controlKind", out var value) && value.ToString().Length > 0
            ? value.ToString()
            : column.ControlKind;
        if (control is not ("" or "Text" or "TextArea" or "Number" or "RTF" or "ConstList" or "ConstDownList" or "CheckBox") ||
            !field.Extra.TryGetValue("queryDefaultValue", out var configured))
            return null;
        var text = configured.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static int ParseInteger(string text, ColumnMetadata column, PageColumnMetadata field, bool checkboxArray) =>
        int.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var integer)
            ? integer : throw InvalidDefault(column, field, checkboxArray);

    private static BusinessRuleException InvalidDefault(ColumnMetadata column, PageColumnMetadata field, bool checkboxArray)
    {
        var requirement = checkboxArray ? "有效的 32 位整数或由这些整数构成的数组" : "有效的 32 位整数";
        return new BusinessRuleException($"页面 {field.ConfigPageId} 的字段 {column.ColumnName} 的筛选默认值须为{requirement}。");
    }
}
