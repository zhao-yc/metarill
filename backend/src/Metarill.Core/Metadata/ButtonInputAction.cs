using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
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
        if (!dialog.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() != 1)
            throw Invalid("输入弹窗须配置一个字段。");
        var field = fields[0];
        RequireObject(field);
        var key = Text(field, "key", required: true)!;
        if (!FieldKey.IsMatch(key) || Text(field, "type", required: true) != "textarea")
            throw Invalid("字段 key 须为英文标识，字段类型须为 textarea。");
        var required = !field.TryGetProperty("required", out var requiredValue) ? true : requiredValue.ValueKind switch
        {
            JsonValueKind.False => false,
            JsonValueKind.True or JsonValueKind.Null => true,
            _ => throw Invalid("required 须为布尔值。")
        };
        var maximum = 500;
        if (field.TryGetProperty("maxLength", out var length) && length.ValueKind != JsonValueKind.Null &&
            (length.ValueKind != JsonValueKind.Number || !length.TryGetInt32(out maximum) || maximum < 1))
            throw Invalid("maxLength 须为正整数。");
        var input = new ButtonInputField(key, "textarea", Text(field, "label", required: true)!, Text(field, "placeholder"), required, maximum);
        var preview = Text(dialog, "previewPath") is { } previewPath ? ApplicationPath(previewPath) : null;
        return new(path, new(Text(dialog, "title") ?? name ?? "", preview, Array.AsReadOnly(new[] { input })));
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

public sealed record ButtonInputField(string Key, string Type, string Label, string? Placeholder, bool Required, int MaxLength);

public sealed record ButtonInputDialog(string Title, string? PreviewPath, IReadOnlyList<ButtonInputField> Fields)
{
    /// <summary>仅接受发布字段的文本，长度按 Unicode 码点计，与原弹窗一致。</summary>
    public JsonElement ValidateValues(JsonElement? values)
    {
        var field = Fields[0];
        if (values is not { ValueKind: JsonValueKind.Object } body)
            throw new BusinessRuleException("请通过输入弹窗提交已配置的字段");
        var entries = body.EnumerateObject().Take(2).ToArray();
        if (entries.Length > 1 || entries.Length == 1 && !entries[0].NameEquals(field.Key))
            throw new BusinessRuleException("请通过输入弹窗提交已配置的字段");
        if (entries.Length == 1 && entries[0].Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new BusinessRuleException(field.Label + "须为文本");
        var text = entries.Length == 0 ? "" : entries[0].Value.GetString() ?? "";
        var input = JavaWhitespace.Strip(text);
        if (field.Required && input.Length == 0) throw new BusinessRuleException("请填写" + field.Label);
        if (input.EnumerateRunes().Count() > field.MaxLength)
            throw new BusinessRuleException(field.Label + "最多 " + field.MaxLength + " 字");
        return JsonSerializer.SerializeToElement(new Dictionary<string, string> { [field.Key] = input });
    }
}
