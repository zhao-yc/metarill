using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Runtime.Files;

public sealed record FileLibraryOptions
{
    /// <summary>默认本地；云端配置只来自宿主私有设置，不由页面或请求选择。</summary>
    public FileStorageOptions Storage { get; init; } = new();
    public string RootDirectory { get; init; } = ".local/files";
    /// <summary>多项目宿主为公开URL附带的可信定位提示，不作为访问授权。</summary>
    public string? PublicContentProjectId { get; init; }
    /// <summary>旧上传返回地址的可信公开origin及可选路径前缀；空值保留同源路径。</summary>
    public string? LegacyPublicBaseUrl { get; init; }
    public long MaxFileBytes { get; init; } = 100L * 1024 * 1024;
    public IReadOnlySet<string> AllowedExtensions { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp",
        ".pdf", ".txt", ".csv", ".xlsx", ".xls", ".docx", ".doc", ".pptx", ".ppt", ".zip",
        ".mp3", ".mp4", ".mov", ".avi", ".mkv"
    };
}
/// <summary>已建立真实文件访问身份后的读取拒绝；保留UnauthorizedAccessException继承以兼容现有拒权处理，宿主须映射403。</summary>
public sealed class AuthenticatedFileReadDeniedException(string message) : UnauthorizedAccessException(message) { }

/// <summary>已通过访问校验的内容流无法打开。对外只传递缺失或暂时不可用，底层错误保留在异常链。</summary>
public sealed class FileObjectReadException(bool isMissing, Exception innerException)
    : IOException(isMissing ? "文件对象不存在。" : "文件存储暂时不可用。", innerException)
{
    public bool IsMissing { get; } = isMissing;
}

public sealed record FileUploadRequest(string? OriginalName, string? MimeType, long SizeBytes, string? ConfigColumnId = null, long? FolderId = null, string? Sha256 = null);
public sealed record LocalUploadPlan(string ProviderCode, string UploadMode, string UploadUrl, IReadOnlyDictionary<string, string> Headers, IReadOnlyDictionary<string, string> FormData, DateTimeOffset ExpireAt);
public sealed record FileUploadPlan(long FileId, LocalUploadPlan Plan);
/// <summary>原引用同步协议，项目和操作人始终由已认证上下文决定。</summary>
public sealed record FileReferenceSyncRequest(string SourceConfigPageId, string SourceConfigTableId,
    string SourceConfigColumnId, string SourceTableName, string SourceRecordId, string? SourceParentId,
    string SourceColumnName, IReadOnlyList<string>? FileIds);

public sealed record FileDescriptor(long FileId, string OriginalName, string MimeType, long SizeBytes, string AccessMode, string Status, string? Url, string Mode, long? FolderId, string? Sha256)
{
    /// <summary>原列表/完成对象使用id，解析对象使用fileId；保留既有构造函数并兼容两种原读取位置。</summary>
    public long Id => FileId;
}
public sealed record FileContentHandle(Stream Stream, string ContentType, string Name, long Length, string Sha256)
{
    /// <summary>实际存储对象的最后修改时间，独立于文件库记录的改名和移动。</summary>
    public DateTimeOffset? LastModified { get; init; }
}
public sealed record FileDeleteResult(long FileId, bool StorageRemoved);
public sealed record FileFolder(long Id, string Name, [property:System.Text.Json.Serialization.JsonPropertyName("parentId")] long? ParentFolderId)
{
    /// <summary>目录展示数量由当前文件浏览规则派生，不写入目录表。</summary>
    public long FileCount { get; init; }
}

/// <summary>文件安全规则不接受客户端对象键、磁盘路径或远端 URL。</summary>
public static partial class FileValidation
{
    [GeneratedRegex("^[a-f0-9]{32}\\.blob$", RegexOptions.CultureInvariant)] private static partial Regex StorageKeyPattern();
    [GeneratedRegex("^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)] private static partial Regex DigestPattern();

    private static readonly IReadOnlyDictionary<string, string> ContentTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".png"] = "image/png",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp",
            [".bmp"] = "image/bmp",
            [".pdf"] = "application/pdf",
            [".txt"] = "text/plain",
            [".csv"] = "text/csv",
            [".mp3"] = "audio/mpeg",
            [".mp4"] = "video/mp4",
            [".mov"] = "video/quicktime",
            [".avi"] = "video/x-msvideo",
            [".mkv"] = "video/matroska",
            [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            [".xls"] = "application/vnd.ms-excel",
            [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            [".doc"] = "application/msword",
            [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            [".ppt"] = "application/vnd.ms-powerpoint",
            [".zip"] = "application/zip"
        };

    /// <summary>文件名仅用于显示；拒绝路径、控制字符和平台保留符号。</summary>
    public static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new BusinessRuleException("文件信息不能为空");
        if (name.Length > 255 || name != name.Trim() || name is "." or ".." ||
            name.IndexOfAny(['/', '\\', ':', '<', '>', '|', '?', '*']) >= 0 || name.Any(char.IsControl))
            throw new BusinessRuleException("文件名无效，不允许路径或控制字符。");
        return name;
    }

    /// <summary>原对象键首段选择已发布项目，余下路径只参与数据库匹配。</summary>
    public static string? LegacyObjectProject(string key)
    {
        if (key.Length > 500 || key.Contains('\\') || key.Any(char.IsControl)) return null;
        var parts = key.Split('/');
        if (parts.Length < 2 || parts.Any(part => part.Length == 0 || part is "." or "..") ||
            !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            id <= 0 || parts[0] != id.ToString(CultureInfo.InvariantCulture))
            return null;
        return parts[0];
    }

    /// <summary>原定位的供应商、模式和键必须与该记录吻合，旧枚举序号与文本采用同一语义。</summary>
    public static bool TryReadLegacyLocator(string locator, string provider, string mode, string key, out JsonElement attributes)
    {
        attributes = default;
        try
        {
            using var document = JsonDocument.Parse(locator);
            var value = document.RootElement;
            var source = value.GetProperty("accessMode");
            var access = source.ValueKind == JsonValueKind.Number
                ? (source.GetInt32() switch { 0 => "PUBLIC", 1 => "PROTECTED", _ => "" }) : source.GetString();
            if (value.GetProperty("providerCode").GetString() != provider ||
                value.GetProperty("objectKey").GetString() != key || access != mode)
                return false;
            if (value.TryGetProperty("attributes", out var properties)) attributes = properties.Clone();
            return attributes.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    /// <summary>只把服务端随机键映射到固定根目录，不信任数据库中的任意路径。</summary>
    public static string StoragePath(string rootDirectory, string storageKey)
    {
        if (!StorageKeyPattern().IsMatch(storageKey)) throw new InvalidOperationException("存储键无效。");
        var root = RequireStorageRoot(rootDirectory);
        var path = Path.GetFullPath(Path.Combine(root, storageKey));
        if (Path.GetDirectoryName(path) != root) throw new InvalidOperationException("存储路径超出文件根目录。");
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidOperationException("文件对象不能是符号链接。");
        return path;
    }

    /// <summary>逐级检查现存父目录，避免项目子目录经父级链接绕到文件根之外。</summary>
    public static string RequireStorageRoot(string rootDirectory)
    {
        var root = Path.GetFullPath(rootDirectory);
        for (var current = new DirectoryInfo(root); current is not null; current = current.Parent)
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("文件根目录及父目录不能是符号链接。");
        return root;
    }

    /// <summary>摘要只允许完整 SHA-256 十六进制，不接受客户端摘要作为已核验结果。</summary>
    public static string? Digest(string? digest)
    {
        return TryNormalizeDigest(digest, out var normalized) ? normalized : throw new InvalidOperationException("SHA-256 摘要格式无效。");
    }

    /// <summary>计划表单可提示摘要输入错误，存储中的无效摘要继续按内部错误处理。</summary>
    internal static string? RequestDigest(string? digest) =>
        TryNormalizeDigest(digest, out var normalized) ? normalized : throw new BusinessRuleException("SHA-256 摘要格式无效。");

    /// <summary>上传摘要与 HTTP 内容标识共用 SHA-256 格式，空值表示没有已登记的摘要。</summary>
    internal static bool TryNormalizeDigest(string? digest, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(digest)) return true;
        if (!DigestPattern().IsMatch(digest)) return false;
        normalized = digest.ToLowerInvariant();
        return true;
    }

    /// <summary>响应 MIME 来自服务端扩展名映射，上传者不能把普通文件声明成 HTML。</summary>
    public static string ContentType(string name) =>
        ContentTypes.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream");

    /// <summary>用上传时登记的内容类型校验改名文件。缺少已知类型的旧记录仍按展示后缀校验。</summary>
    internal static bool AllowsReferenceExtension(string displayName, string storedType, IReadOnlySet<string> allowedExtensions)
    {
        var extension = Path.GetExtension(displayName);
        var comparer = StringComparer.OrdinalIgnoreCase;
        if ((ContentTypes.TryGetValue(extension, out var displayType) && comparer.Equals(displayType, storedType)) ||
            !ContentTypes.Values.Contains(storedType, comparer))
            return allowedExtensions.Contains(extension);

        return ContentTypes.Any(format => comparer.Equals(format.Value, storedType) && allowedExtensions.Contains(format.Key));
    }

    /// <summary>解析原控件的 ID 数组或对象数组，保留首次出现顺序。附件数量由各发布字段校验。</summary>
    public static IReadOnlyList<long> ParseFileIds(object? value)
    {
        if (value is null || value is string empty && string.IsNullOrWhiteSpace(empty)) return [];
        JsonElement json;
        try { json = value is JsonElement element ? element : value is string text ? JsonSerializer.Deserialize<JsonElement>(text) : JsonSerializer.SerializeToElement(value); }
        catch (JsonException exception) { throw new InvalidOperationException("文件字段必须是合法 JSON 数组。", exception); }
        if (json.ValueKind == JsonValueKind.Null) return [];
        if (json.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("文件字段必须是合法 JSON 数组。");
        var result = new List<long>();
        var seen = new HashSet<long>();
        foreach (var item in json.EnumerateArray())
        {
            var idValue = item;
            if (item.ValueKind == JsonValueKind.Object)
            {
                if (!item.TryGetProperty("fileId", out idValue) || idValue.ValueKind == JsonValueKind.Null || string.IsNullOrWhiteSpace(idValue.ToString()))
                    if (!item.TryGetProperty("id", out idValue)) throw new InvalidOperationException("文件对象缺少 fileId。");
            }
            if (idValue.ValueKind is not (JsonValueKind.String or JsonValueKind.Number) || !long.TryParse(idValue.ToString(), out var id) || id <= 0)
                throw new InvalidOperationException("文件标识必须是正整数，不能使用 URL。");
            if (seen.Add(id)) result.Add(id);
        }
        return result;
    }

    /// <summary>控件只允许已知访问模式、大小和扩展名规则，未知配置明确失败。</summary>
    internal static FileControlPolicy Policy(ColumnMetadata? column, FileLibraryOptions options, bool applyDefaultFieldLimit = false)
    {
        if (options.MaxFileBytes is <= 0 or > 100L * 1024 * 1024) throw new InvalidOperationException("服务端文件大小上限必须在100MiB以内。");
        var access = "PROTECTED"; var count = 9;
        // 已发布字段的新上传沿用原控件默认值，已就绪文件的引用仍兼容原先的服务端上限。
        var maximum = applyDefaultFieldLimit && column is not null
            ? Math.Min(options.MaxFileBytes, 50L * 1024 * 1024)
            : options.MaxFileBytes;
        IReadOnlySet<string> extensions = options.AllowedExtensions;
        if (column is not null && !string.IsNullOrWhiteSpace(column.ControlDetail))
        {
            using var detail = JsonDocument.Parse(column.ControlDetail);
            if (detail.RootElement.TryGetProperty("accessMode", out var mode)) access = mode.GetString() ?? "PROTECTED";
            if (detail.RootElement.TryGetProperty("maxSizeMb", out var size) && size.ValueKind != JsonValueKind.Null)
            {
                var mb = size.GetInt32();
                if (mb is <= 0 or > 10240) throw new InvalidOperationException("控件大小上限无效。");
                maximum = Math.Min(options.MaxFileBytes, mb * 1024L * 1024L);
            }
            if (detail.RootElement.TryGetProperty("maxCount", out var limit) && limit.ValueKind != JsonValueKind.Null) count = limit.GetInt32();
            if (detail.RootElement.TryGetProperty("extensions", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
            {
                // 与原控件一样先去掉后缀两端的空白，再按服务端允许范围取交集。
                extensions = list.EnumerateArray()
                    .Select(item => "." + (item.GetString() ?? "").Trim().TrimStart('.').ToLowerInvariant())
                    .Where(options.AllowedExtensions.Contains)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }
        if (access is not ("PUBLIC" or "PROTECTED") || count < 1) throw new InvalidOperationException("文件控件访问模式或数量上限无效。");
        return new FileControlPolicy(access, maximum, count, extensions);
    }
}
internal sealed record FileControlPolicy(string AccessMode, long MaximumBytes, int MaxCount, IReadOnlySet<string> Extensions);
