using System.Text.Json;

namespace Metarill.Generation;

internal static class CascadeDisplayJoiner
{
    /// <summary>沿用原 Java 对空白分隔符的判断，保留包含不换行空格的有效分隔符。</summary>
    internal static string Read(JsonElement definition)
    {
        if (!definition.TryGetProperty("displayJoiner", out var field) || field.ValueKind == JsonValueKind.Null)
            return "/";
        if (field.ValueKind != JsonValueKind.String)
            throw new ArgumentException("级联分隔符必须为文本。");

        var joiner = field.GetString()!;
        return joiner.All(IsJavaWhitespace) ? "/" : joiner;
    }

    private static bool IsJavaWhitespace(char value) =>
        value is >= '\u001c' and <= '\u001f' ||
        char.IsWhiteSpace(value) && value is not ('\u0085' or '\u00a0' or '\u2007' or '\u202f');
}
