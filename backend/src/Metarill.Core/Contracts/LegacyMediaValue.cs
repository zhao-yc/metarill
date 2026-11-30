using System.Text.Json;

namespace Metarill.Core.Contracts;

/// <summary>旧上传在数据库中保存 JSON 文本，原接口读取时返回文件描述数组。</summary>
public static class LegacyMediaValue
{
    /// <summary>保持原 Java 回显约定。空值或旧非数组内容返回 null，避免影响同一记录的其它字段。</summary>
    public static JsonElement? Project(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        try
        {
            using var document = JsonDocument.Parse(stored);
            return document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>原图片和上传列的 Excel 单元格取首项地址，缺失或历史坏值输出空单元格。</summary>
    public static string? FirstExcelUrl(string? stored)
    {
        var files = Project(stored);
        if (files is not { } array || array.GetArrayLength() == 0) return null;
        var first = array[0];
        return first.ValueKind == JsonValueKind.Object && first.TryGetProperty("url", out var url)
            && url.ValueKind == JsonValueKind.String ? url.GetString() : null;
    }

    /// <summary>回导原工作簿的首项地址，组装原文件选择器所需的单项数组。旧数组文本继续兼容。</summary>
    public static JsonElement ReadExcelCell(JsonElement cell)
    {
        if (cell.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(cell.GetString()))
            return cell.Clone();
        var value = cell.GetString()!.Trim();
        if (value.StartsWith('[') || value == "null")
            return JsonSerializer.Deserialize<JsonElement>(value);
        if (!IsFileUrl(value))
            throw new FormatException("图片或上传列的单元格地址无效。");

        // 仅恢复描述字段，保留地址中的查询参数，服务端无需请求远端文件。
        var path = value.Split(['?', '#'], 2)[0];
        var name = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
        var extension = name.LastIndexOf('.');
        return JsonSerializer.SerializeToElement(new[]
        {
            new { url = value, name = name.Length == 0 ? "文件" : name, extname = extension > 0 ? name[(extension + 1)..] : "" }
        });
    }

    private static bool IsFileUrl(string value)
    {
        if (value.Contains('\\') || value.Any(char.IsControl)) return false;
        if (value.StartsWith('/')) return !value.StartsWith("//", StringComparison.Ordinal);
        return (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            && Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Host.Length > 0 && url.UserInfo.Length == 0;
    }
}
