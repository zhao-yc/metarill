using System.Globalization;
using Metarill.Core.Contracts;

namespace Metarill.Core.Metadata;

/// <summary>普通整数输入和单值常量筛选的默认值须与列表请求的 Int32 类型一致。</summary>
public static class MetadataIntegerFilterDefault
{
    /// <summary>保留原千位分隔、符号及整值小数格式，实际请求只使用精确的整数。</summary>
    public static int? Read(ColumnMetadata column, PageColumnMetadata field)
    {
        if (!field.IsListFilterEnabled() || column.IsVirtualColumn != 0 ||
            column.LogicalType.ToLowerInvariant() is not ("int" or "integer" or "int32") ||
            (column.Extra.TryGetValue("filterControlKind", out var filter) && filter.ToString() == "CheckBox") ||
            column.ControlKind == "CascadeTree")
            return null;

        var control = field.Extra.TryGetValue("controlKind", out var value) && value.ToString().Length > 0
            ? value.ToString()
            : column.ControlKind;
        // 两种单值常量控件的整数选项按数字回显，默认值也必须使用数字。
        if (control is not ("" or "Text" or "TextArea" or "Number" or "RTF" or "ConstList" or "ConstDownList") ||
            !field.Extra.TryGetValue("queryDefaultValue", out var configured) ||
            string.IsNullOrWhiteSpace(configured.ToString()))
            return null;

        if (int.TryParse(configured.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var integer))
            return integer;

        throw new BusinessRuleException($"页面 {field.ConfigPageId} 的字段 {column.ColumnName} 的筛选默认值须为有效的 32 位整数。");
    }
}
