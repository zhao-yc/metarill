using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Metarill.Core.Contracts;

namespace Metarill.Core.Metadata;

/// <summary>原按钮 sql 既可存放已有动作字符串，也可存放经过发布验证的输入弹窗配置。</summary>
public sealed record ButtonInputAction(string Path, ButtonInputDialog Dialog)
{
    private static readonly Regex LocalPath = new(@"\A/admin/custom/[A-Za-z0-9_-]+(?:/[A-Za-z0-9_-]+)*\z", RegexOptions.CultureInvariant);
    private static readonly Regex FieldKey = new(@"\A[A-Za-z][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions CompactJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static bool IsDefinition(string? sql) => sql?.TrimStart() is { Length: > 0 } text && text[0] is '{' or '[';

    /// <summary>生成器和宿主使用同一份已发布配置，不能把请求字段当作按钮配置。</summary>
    public static ButtonInputAction? Parse(JsonElement button)
    {
        static string? Value(JsonElement row, string field) => row.ValueKind == JsonValueKind.Object &&
            row.TryGetProperty(field, out var value) ? value.ToString() : null;
        return Parse(Value(button, "sql"), Value(button, "name"), Value(button, "place"),
            Value(button, "actionType") == "1", Value(button, "saveOption"), Value(button, "isBatchSelectButton") is "1" or "true" or "True");
    }

    public static ButtonInputAction? Parse(string? sql, string? name, string? place, bool apiAction, string? saveOption, bool batch)
    {
        if (!IsDefinition(sql)) return null;
        using var document = Read(sql!);
        return ParseDefinition(document.RootElement, name, place, apiAction, saveOption, batch);
    }

    /// <summary>元数据入库前压缩 JSON，沿用原 sql 长度和普通动作字符串。</summary>
    public static string? Normalize(string? sql, string? name, string? place, bool apiAction, string? saveOption, bool batch)
    {
        if (!IsDefinition(sql)) return sql;
        using var document = Read(sql!);
        _ = ParseDefinition(document.RootElement, name, place, apiAction, saveOption, batch);
        var compact = JsonSerializer.Serialize(document.RootElement, CompactJson);
        if (compact.Length > 500) throw Invalid("弹窗配置最多500字符，请精简标题、标签或占位文字。");
        return compact;
    }

    private static ButtonInputAction ParseDefinition(JsonElement root, string? name, string? place, bool apiAction, string? saveOption, bool batch)
    {
        if (!apiAction || place != "Edit" || saveOption != "NotSave" || batch)
            throw Invalid("输入弹窗仅支持详情页的调接口按钮，保存选项须为不保存。");
        RequireObject(root);
        var path = ApplicationPath(Text(root, "path", required: true)!);
        if (!root.TryGetProperty("inputDialog", out var dialog)) throw Invalid("缺少 inputDialog。");
        RequireObject(dialog);
        if (!dialog.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() == 0)
            throw Invalid("输入弹窗须配置至少一个字段。");
        var inputs = new List<ButtonInputField>(fields.GetArrayLength());
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields.EnumerateArray())
        {
            RequireObject(field);
            var key = Text(field, "key", required: true)!;
            if (!FieldKey.IsMatch(key)) throw Invalid("字段 key 须为英文标识。");
            if (!keys.Add(key)) throw Invalid("字段 key 重复：" + key);
            inputs.Add(ParseField(field, key));
        }
        var preview = Text(dialog, "previewPath") is { } previewPath ? ApplicationPath(previewPath) : null;
        return new(path, new(Text(dialog, "title") ?? name ?? "", preview, inputs.AsReadOnly()));
    }

    /// <summary>按原发布配置保留字段顺序和各自的数据类型。</summary>
    private static ButtonInputField ParseField(JsonElement field, string key)
    {
        var type = Text(field, "type", required: true)!;
        var label = Text(field, "label", required: true)!;
        var required = !field.TryGetProperty("required", out var requiredValue) ? true : requiredValue.ValueKind switch
        {
            JsonValueKind.False => false,
            JsonValueKind.True or JsonValueKind.Null => true,
            _ => throw Invalid("required 须为布尔值。")
        };
        if (type == "checkbox")
            return new(key, type, label, null, required, null, ParseOptions(field));
        if (type != "textarea") throw Invalid("字段类型须为 textarea 或 checkbox。");

        var maximum = 500;
        if (field.TryGetProperty("maxLength", out var length) && length.ValueKind != JsonValueKind.Null &&
            (length.ValueKind != JsonValueKind.Number || !length.TryGetInt32(out maximum) || maximum < 1))
            throw Invalid("maxLength 须为正整数。");
        return new(key, type, label, Text(field, "placeholder"), required, maximum);
    }

    /// <summary>固定选项由发布配置提供，业务值按原字符串精确区分。</summary>
    private static IReadOnlyList<ButtonInputOption> ParseOptions(JsonElement field)
    {
        if (!field.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array || options.GetArrayLength() == 0)
            throw Invalid("多选字段须配置至少一个选项。");
        var result = new List<ButtonInputOption>(options.GetArrayLength());
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options.EnumerateArray())
        {
            RequireObject(option);
            var value = Text(option, "value", required: true)!;
            if (!values.Add(value)) throw Invalid("多选选项 value 重复：" + value);
            result.Add(new(Text(option, "label", required: true)!, value));
        }
        return result.AsReadOnly();
    }

    private static JsonDocument Read(string json)
    {
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { throw Invalid("无法解析 JSON。"); }
    }

    private static void RequireObject(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object ||
            node.EnumerateObject().Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != node.EnumerateObject().Count())
            throw Invalid("配置须为字段唯一的 JSON 对象。");
    }

    private static string ApplicationPath(string path) => LocalPath.IsMatch(path)
        ? path : throw Invalid("执行和预览地址须为本应用的自定义接口路径。");

    private static string? Text(JsonElement node, string key, bool required = false)
    {
        if (node.TryGetProperty(key, out var value))
        {
            if (value.ValueKind == JsonValueKind.String && JavaWhitespace.Strip(value.GetString()!) is { Length: > 0 } text)
                return text;
            if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) throw Invalid(key + " 须为有效文本。");
        }
        return required ? throw Invalid(key + " 须为有效文本。") : null;
    }

    private static ArgumentException Invalid(string message) => new("按钮配置错误：" + message);
}

public sealed record ButtonInputField(string Key, string Type, string Label, string? Placeholder, bool Required,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxLength,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ButtonInputOption>? Options = null);

public sealed record ButtonInputOption(string Label, string Value);

public sealed record ButtonInputDialog(string Title, string? PreviewPath, IReadOnlyList<ButtonInputField> Fields)
{
    /// <summary>只交付发布字段，文本和选项数组保留各自的原业务类型。</summary>
    public JsonElement ValidateValues(JsonElement? values)
    {
        if (values is not { ValueKind: JsonValueKind.Object } body)
            throw new BusinessRuleException("请通过输入弹窗提交已配置的字段");
        var submitted = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var entry in body.EnumerateObject())
        {
            if (!Fields.Any(field => entry.NameEquals(field.Key)) || !submitted.TryAdd(entry.Name, entry.Value))
                throw new BusinessRuleException("请通过输入弹窗提交已配置的字段");
        }

        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var field in Fields)
        {
            var value = submitted.GetValueOrDefault(field.Key);
            result[field.Key] = field.Type == "checkbox" ? ValidateChoices(field, value) : ValidateText(field, value);
        }
        return JsonSerializer.SerializeToElement(result);
    }

    /// <summary>文本沿用原空白和 Unicode 码点规则。</summary>
    private static string ValidateText(ButtonInputField field, JsonElement value)
    {
        if (value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String or JsonValueKind.Null))
            throw new BusinessRuleException(field.Label + "须为文本");
        var input = value.ValueKind == JsonValueKind.String ? JavaWhitespace.Strip(value.GetString()!) : "";
        if (field.Required && input.Length == 0) throw new BusinessRuleException("请填写" + field.Label);
        var maximum = field.MaxLength ?? 500;
        if (input.EnumerateRunes().Count() > maximum)
            throw new BusinessRuleException(field.Label + "最多 " + maximum + " 字");
        return input;
    }

    /// <summary>原多选只接受发布值，保留用户的选择次序。</summary>
    private static IReadOnlyList<string> ValidateChoices(ButtonInputField field, JsonElement value)
    {
        if (value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Undefined))
            throw new BusinessRuleException(field.Label + "须为选项数组");
        var count = value.ValueKind == JsonValueKind.Array ? value.GetArrayLength() : 0;
        if (count == 0)
        {
            if (field.Required) throw new BusinessRuleException("请选择" + field.Label);
            return [];
        }

        var selected = new List<string>(count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var choice in value.EnumerateArray())
        {
            if (choice.ValueKind != JsonValueKind.String || choice.GetString() is not { } item ||
                field.Options?.Any(option => option.Value == item) != true)
                throw new BusinessRuleException(field.Label + "包含未配置的选项值");
            if (!seen.Add(item)) throw new BusinessRuleException(field.Label + "包含重复的选项值");
            selected.Add(item);
        }
        return selected;
    }
}
