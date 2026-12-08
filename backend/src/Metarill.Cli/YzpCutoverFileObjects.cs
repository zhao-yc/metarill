using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Metarill.Data;
using Metarill.Runtime.Files;

namespace Metarill.Cli;

/// <summary>将原对象校验后复制为现有文件服务可直接读取的本地对象键。</summary>
internal static partial class YzpCutoverFileObjects
{
    internal const int LegacyDisplayNameCapacity = 500;
    internal sealed record Roots(string Target, string? LegacyLocal = null, string? Export = null);
    internal sealed record Fields(string? Name, string? ContentType, long? Size, long? OwnerId, string? StorageKey, string? Sha256);
    internal sealed record LegacyFile(string Id, string Project, string Status, string Provider, string AccessMode,
        string ObjectKey, string Locator, string Name, long Size, long? OwnerId, string? Hash, Fields Current);
    internal sealed record Change(string Id, string Provider, string AccessMode, long Size, string StorageKey, string Sha256, string RowSha256);
    internal sealed record Prepared(LegacyFile Original, Fields Target, Change Evidence, string SourcePath);
    internal sealed record ReadyObject(string Id, string? Key, long? Size, string? Sha256);
    internal sealed record ReadyInventory(int Count, string RootSha256, string ObjectsSha256);
    private sealed record ExportProof([property: JsonRequired] string Provider, [property: JsonRequired] string ObjectKey,
        [property: JsonRequired] string LocatorSha256, [property: JsonRequired] string Sha256);

    [GeneratedRegex(@"\A[1-9][0-9]*/[0-9]{4}/[0-9]{2}/[0-9]{2}/[a-f0-9]{32}(?:\.[^/\\:\x00-\x1f<>""|?*]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex LocalKey();

    /// <summary>切换模板前流式核对实际应用根目录中的字节，防止同长度的其他内容通过审核。</summary>
    internal static async Task<ReadyInventory> VerifyReadyObjectsAsync(string root, IReadOnlyList<ReadyObject> rows, CancellationToken token)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            _ = YzpCutoverWritePlan.Id(row.Id);
            if (!ids.Add(row.Id) || row.Size is not long size || size < 0 || row.Key is not { } key || row.Sha256 is not { } expected)
                throw new InvalidOperationException($"接管文件 {row.Id} 的已完成对象记录无效。");
            string? actual = null;
            try
            {
                if (FileValidation.Digest(expected) != expected)
                    throw new InvalidOperationException("已接管对象缺少规范摘要。");
                await using var file = OpenSource(FileValidation.StoragePath(root, key));
                if (file.Length == size) actual = await MeasureAsync(file, null, size, token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new InvalidOperationException($"接管文件 {row.Id} 的目标对象或摘要无效，请核对目标文件根目录和正文接管结果。");
            }
            if (actual is null)
                throw new InvalidOperationException($"接管文件 {row.Id} 的目标对象大小与接管记录不一致。");
            if (actual != expected)
                throw new InvalidOperationException($"接管文件 {row.Id} 的目标对象正文与接管摘要不一致。");
        }
        return new(rows.Count, YzpCutoverWritePlan.Digest(Encoding.UTF8.GetBytes(root)),
            YzpCutoverWritePlan.Digest(JsonSerializer.SerializeToUtf8Bytes(rows)));
    }

    /// <summary>审核阶段只读源对象。确认值同时绑定源字节、旧物理行及目标存储键。</summary>
    internal static async Task<Prepared> PrepareAsync(PhysicalDatabaseIdentity identity, LegacyFile row, Roots roots, CancellationToken token)
    {
        _ = YzpCutoverWritePlan.Id(row.Id);
        _ = YzpCutoverWritePlan.Id(row.Project);
        if (row.Status != "READY" || row.AccessMode is not ("PUBLIC" or "PROTECTED") || row.Size < 0 || row.OwnerId < 0)
            throw Invalid(row, "旧文件状态、访问模式、大小或拥有者不兼容");
        RequireLocator(row);
        var name = RequireLegacyDisplayName(row);
        var (source, proofHash) = Source(row, roots);
        await using var input = OpenSource(source);
        var digest = await MeasureAsync(input, null, row.Size, token);
        var oldHash = row.Hash is { Length: 64 } && row.Hash.All(Uri.IsHexDigit) ? FileValidation.Digest(row.Hash) : null;
        if (oldHash is not null && oldHash != digest || proofHash is not null && proofHash != digest)
            throw Invalid(row, "实际对象与原摘要或导出凭据不一致");

        var keyMaterial = JsonSerializer.SerializeToUtf8Bytes(new { identity, row.Project, row.Id, Purpose = "yzp-file-cutover" });
        var storageKey = YzpCutoverWritePlan.Digest(keyMaterial)[..32] + ".blob";
        var target = new Fields(name, FileValidation.ContentType(row.ObjectKey), row.Size,
            row.OwnerId is > 0 ? row.OwnerId : null, storageKey, digest);
        if (!Compatible(row.Current, target)) throw Invalid(row, "C# 文件列已有不同值");
        var destination = FileValidation.StoragePath(roots.Target, storageKey);
        if (File.Exists(destination))
            await RequireMatchingDestinationAsync(row, destination, digest, token);
        var evidence = new Change(row.Id, row.Provider, row.AccessMode, row.Size, storageKey, digest,
            YzpCutoverWritePlan.Digest(JsonSerializer.SerializeToUtf8Bytes(row)));
        return new(row, target, evidence, source);
    }

    /// <summary>确认后从同一受限路径重新读取。原文件不改动，已存在的目标对象必须与审核字节相同。</summary>
    internal static async Task CopyAsync(Prepared item, string targetRoot, CancellationToken token)
    {
        await using var input = OpenSource(item.SourcePath);
        var root = FileValidation.RequireStorageRoot(targetRoot);
        Directory.CreateDirectory(root);
        var destination = FileValidation.StoragePath(root, item.Evidence.StorageKey);
        var temporary = FileValidation.StoragePath(root, Guid.NewGuid().ToString("N") + ".blob");
        var created = false;
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                var hash = await MeasureAsync(input, output, item.Evidence.Size, token);
                if (hash != item.Evidence.Sha256) throw Invalid(item.Original, "审核后源对象内容已改变");
            }
            // 旧直传文件按锁定行及审核字节核验，同一根目录内只发布已核对的本地暂存对象。
            token.ThrowIfCancellationRequested();
            try { File.Move(temporary, destination, overwrite: false); }
            catch (IOException) when (File.Exists(destination))
            {
                await RequireMatchingDestinationAsync(item.Original, destination, item.Evidence.Sha256, token);
            }
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    /// <summary>审查及落盘发生同键冲突时均回读实际对象，只有相同字节可以复用。</summary>
    private static async Task RequireMatchingDestinationAsync(LegacyFile row, string destination, string digest, CancellationToken token)
    {
        await using var existing = OpenSource(destination);
        if (existing.Length != row.Size || await MeasureAsync(existing, null, row.Size, token) != digest)
            throw Invalid(row, "目标存储键已有不同内容");
    }

    /// <summary>兼容原 V8 允许的显示标点。源路径和目标键均由独立字段决定，显示名只保存到元数据。</summary>
    private static string RequireLegacyDisplayName(LegacyFile row)
    {
        var name = row.Name;
        if (string.IsNullOrWhiteSpace(name) || name.EnumerateRunes().Count() > LegacyDisplayNameCapacity || name is "." or ".." ||
            name.IndexOfAny(['/', '\\']) >= 0 || name.Any(char.IsControl))
            throw Invalid(row, "旧文件显示名称无效");
        return name;
    }

    private static (string Path, string? Sha256) Source(LegacyFile row, Roots roots)
    {
        if (row.Provider == "local")
        {
            if (roots.LegacyLocal is null) throw Invalid(row, "缺少原本地文件根目录");
            if (!LocalKey().IsMatch(row.ObjectKey) || !row.ObjectKey.StartsWith(row.Project + "/", StringComparison.Ordinal) ||
                row.ObjectKey.EndsWith('.') || row.ObjectKey.EndsWith(' '))
                throw Invalid(row, "原本地对象键不属于当前项目或包含不支持的路径");
            var partition = Path.Combine(roots.LegacyLocal, row.AccessMode == "PUBLIC" ? "public" : "protected");
            return (Path.Combine(partition, row.ObjectKey.Replace('/', Path.DirectorySeparatorChar)), null);
        }

        if (row.Provider is not ("s3" or "aliyun-oss") || roots.Export is null)
            throw Invalid(row, "需要受支持的原存储供应商及私有导出副本");
        using var manifest = OpenSource(Path.Combine(roots.Export, row.Id + ".json"));
        if (manifest.Length > 16384) throw Invalid(row, "导出凭据超过大小上限");
        ExportProof? proof;
        try { proof = JsonSerializer.Deserialize<ExportProof>(manifest, YzpCutoverDataCommand.Json); }
        catch (JsonException) { throw Invalid(row, "导出凭据格式无效"); }
        if (proof is null || proof.Provider != row.Provider || proof.ObjectKey != row.ObjectKey ||
            proof.LocatorSha256 != YzpCutoverWritePlan.Digest(Encoding.UTF8.GetBytes(row.Locator)) ||
            FileValidation.Digest(proof.Sha256) is not { } digest)
            throw Invalid(row, "导出副本与原对象定位不一致");
        return (Path.Combine(roots.Export, row.Id + ".blob"), digest);
    }

    /// <summary>旧 Java 记录使用同一供应商和对象键，访问模式有文本及枚举序号两种编码。</summary>
    private static void RequireLocator(LegacyFile row)
    {
        if (!FileValidation.TryReadLegacyLocator(row.Locator, row.Provider, row.AccessMode, row.ObjectKey, out _))
            throw Invalid(row, "旧定位与对象字段不一致");
    }

    private static FileStream OpenSource(string path)
    {
        FileValidation.RequireStorageRoot(Path.GetDirectoryName(path)!);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidOperationException("旧附件源文件不能是目录或链接。");
        return new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
    }

    private static async Task<string> MeasureAsync(FileStream input, FileStream? output, long expected, CancellationToken token)
    {
        if (input.Length != expected) throw new InvalidOperationException("旧附件源对象大小与记录不一致。");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long length = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            length += count;
            if (length > expected) throw new InvalidOperationException("读取期间旧附件大小发生变化。");
            hash.AppendData(buffer, 0, count);
            if (output is not null) await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
        if (length != expected) throw new InvalidOperationException("读取期间旧附件大小发生变化。");
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static bool Compatible(Fields actual, Fields expected) =>
        (actual.Name is null || actual.Name == expected.Name) &&
        (actual.ContentType is null || actual.ContentType == expected.ContentType) &&
        (actual.Size is null || actual.Size == expected.Size) &&
        (actual.OwnerId is null || actual.OwnerId == expected.OwnerId) &&
        (actual.StorageKey is null || actual.StorageKey == expected.StorageKey) &&
        (actual.Sha256 is null || actual.Sha256 == expected.Sha256);

    private static InvalidOperationException Invalid(LegacyFile row, string reason) =>
        new($"接管文件 {row.Id}：{reason}。");
}
