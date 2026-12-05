using System.Text.Json;

namespace Metarill.Core.Metadata;

/// <summary>单选、多选的有效控件明细。页面非空标量覆盖同名表级设置，空值沿用原字段。</summary>
public sealed record SelectionControlDetail(string PageId, string NameField, string ButtonText, string WhereSql, string OrderBy)
{
    public string TableId { get; init; } = "";
    public string Table { get; init; } = "";

    /// <summary>原候选和生成按控件类型约定单条或多条选择回执。</summary>
    public static int? TargetPageType(string? kind) => kind switch
    {
        "SelectPage" => 1,
        "MultiSelectPage" => 2,
        _ => null
    };

    /// <summary>沿用原 Java 的仅主键显示判定，普通字段名仍按原值解析。</summary>
    public static string NormalizeNameField(string name) =>
        JavaWhitespace.TrimToEmpty(name).Equals("id", StringComparison.OrdinalIgnoreCase) ? "id" : name;

    /// <summary>原详情辅助名称沿用来源列及原单复数约定。</summary>
    public static string DisplayColumnName(string column, string label)
    {
        if (column.EndsWith("_ids", StringComparison.Ordinal)) return column[..^4] + "_" + label + "s";
        var stem = column.EndsWith("_id", StringComparison.Ordinal) ? column[..^3] : column;
        return stem + "_" + label;
    }

    /// <summary>原选择类控件按 Java 属性名读取物理列，列名匹配不区分字母大小写。</summary>
    public static StringComparison DisplayComparison(string kind) =>
        kind is "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase"
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>绑定目录中的实际名称。未声明名称留给调用方按原入口拒绝。</summary>
    public static string BindDisplayField(string kind, string requested, IEnumerable<string> declared) =>
        DisplayComparison(kind) == StringComparison.OrdinalIgnoreCase && requested.Length > 0
            ? declared.SingleOrDefault(field => field.Equals(requested, StringComparison.OrdinalIgnoreCase)) ?? requested
            : requested;

    /// <summary>自动显示属性沿用表级名称。页面简称覆盖取值，同一属性仍使用原名称。</summary>
    public static string DeclaredNameField(string detail)
    {
        if (JavaWhitespace.IsBlank(detail)) return "name";
        try
        {
            using var document = JsonDocument.Parse(detail);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("nameField", out var field) &&
                field.ValueKind == JsonValueKind.String && field.GetString() is { } name && !JavaWhitespace.IsBlank(name))
                return NormalizeNameField(name);
        }
        catch (JsonException) { /* 实际控件验证负责提示不合法的定义。 */ }
        return "name";
    }

    /// <summary>核对所有已声明的表标识，页面覆盖不能掩盖原表级声明。</summary>
    public bool MatchesTarget(ColumnMetadata source, SelectionControlDetail effective, TableMetadata target)
    {
        var ids = new[] { source.LinkConfigTableId, TableId, effective.TableId };
        var names = new[] { source.Extra.GetValueOrDefault("joinTable").ToString(), Table, effective.Table };
        return ids.All(value => value.Length == 0 || value == target.Id) &&
            names.All(value => value.Length == 0 || value == target.TableName);
    }

    /// <summary>在保存和生成时使用同一套标量继承和原关联页兜底规则。</summary>
    public static SelectionControlDetail Resolve(string sourceDetail, string? pageDetail, string linkedPageId = "")
    {
        using var source = Read(sourceDetail);
        using var overlay = Read(pageDetail);
        string Value(string key, string fallback = "")
        {
            var value = Scalar(overlay.RootElement, key);
            if (JavaWhitespace.IsBlank(value)) value = Scalar(source.RootElement, key);
            return JavaWhitespace.IsBlank(value) ? fallback : value;
        }

        return new(Value("pageId", linkedPageId), NormalizeNameField(Value("nameField", "name")), Value("buttonText", "选择"),
            Value("whereSql"), Value("orderBy")) { TableId = Value("tableId"), Table = Value("table") };
    }

    /// <summary>只接收无重复键的对象。未知键保留给原声明，解析时不改变其中的内容。</summary>
    private static JsonDocument Read(string? text)
    {
        var document = JsonDocument.Parse(JavaWhitespace.IsBlank(text) ? "{}" : text!);
        var value = document.RootElement;
        if (value.ValueKind == JsonValueKind.Object &&
            value.EnumerateObject().DistinctBy(property => property.Name, StringComparer.Ordinal).Count() == value.EnumerateObject().Count())
            return document;

        document.Dispose();
        throw new InvalidOperationException("选择页配置必须为无重复键的JSON对象。");
    }

    /// <summary>保留字符串和数字 ID 的已有输入语义，复杂对象不能转成字段或路由。</summary>
    private static string Scalar(JsonElement source, string key)
    {
        if (!source.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return "";
        if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
            throw new InvalidOperationException("选择页已知配置必须为标量：" + key);
        return value.ToString();
    }
}
