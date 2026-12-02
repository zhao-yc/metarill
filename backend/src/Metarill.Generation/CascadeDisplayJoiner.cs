using System.Text.Json;
using Metarill.Core.Metadata;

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
        return JavaWhitespace.IsBlank(joiner) ? "/" : joiner;
    }
}
