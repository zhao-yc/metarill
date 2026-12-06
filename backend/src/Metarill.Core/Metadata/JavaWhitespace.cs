using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Metarill.Core.Metadata;

/// <summary>复用原 Java 的空白判断、String.strip 和 String.trim 规则。</summary>
public static class JavaWhitespace
{
    /// <summary>保留不换行空格、数字空格和窄不换行空格等有意义的字符。</summary>
    public static bool IsWhitespace(char value) =>
        value is >= '\t' and <= '\r' or >= '\u001c' and <= '\u001f' ||
        char.GetUnicodeCategory(value) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ||
        char.GetUnicodeCategory(value) == UnicodeCategory.SpaceSeparator && value is not ('\u00a0' or '\u2007' or '\u202f');

    /// <summary>空字符串或完全由原 Java 空白字符构成的文本视为空。</summary>
    public static bool IsBlank([NotNullWhen(false)] string? value) => value is null || value.All(IsWhitespace);

    /// <summary>按原规则去掉文本首尾空白，保留正文与不换行字符。</summary>
    public static string Strip(string value)
    {
        var stripped = Strip(value.AsSpan());
        return stripped.Length == value.Length ? value : stripped.ToString();
    }

    /// <summary>按原 Java 规则修剪路径片段，避免在检查分隔歧义时复制子串。</summary>
    public static ReadOnlySpan<char> Strip(ReadOnlySpan<char> value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && IsWhitespace(value[start])) start++;
        while (end > start && IsWhitespace(value[end - 1])) end--;
        return value[start..end];
    }

    /// <summary>沿用原 StringUtils.trimToEmpty，只去掉两端不大于 U+0020 的字符。</summary>
    public static string TrimToEmpty(string? value)
    {
        value ??= "";
        var start = 0;
        var end = value.Length;
        while (start < end && value[start] <= ' ') start++;
        while (end > start && value[end - 1] <= ' ') end--;
        return value[start..end];
    }
}
