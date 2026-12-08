using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Metarill.Cli;
using Metarill.Core.Contracts;
using Metarill.Data;
using Metarill.Runtime.Files;
using Xunit;
using static Metarill.Cli.YzpCutoverFileObjects;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Metadata.Tests;

public sealed class YzpCutoverFileObjectTests
{
    private static readonly PhysicalDatabaseIdentity Identity = new("mysql", "11111111-1111-1111-1111-111111111111", "cutover");
    private const string Project = "9007199254740993";
    private const string FileId = "9007199254740995";
    private const string Key = Project + "/2026/11/05/0123456789abcdef0123456789abcdef.png";
    private static readonly byte[] Body = [11, 22, 33, 44];

    /// <summary>原公开和受保护分区各自选择正确字节，C# 常规对象读取复用同一结果。</summary>
    [Theory]
    [InlineData("PUBLIC", 0)]
    [InlineData("PROTECTED", 1)]
    public async Task Local_cutover_reuses_current_storage_with_verified_bytes_and_original_identity(string access, int ordinal)
    {
        using var fixture = new Files();
        var row = Row("local", access, ordinal);
        fixture.WriteLocal("PUBLIC", access == "PUBLIC" ? Body : [0, 0, 0, 0]);
        fixture.WriteLocal("PROTECTED", access == "PROTECTED" ? Body : [0, 0, 0, 0]);
        var original = await PrepareAsync(Identity, row, fixture.Roots, default);
        Assert.False(Directory.Exists(fixture.Roots.Target));
        Assert.Equal(FileId, original.Evidence.Id);
        Assert.Equal(access, original.Evidence.AccessMode);
        Assert.Equal("image/png", original.Target.ContentType);
        Assert.Equal("已改名.dat", original.Target.Name);
        Assert.Equal(Digest(Body), original.Evidence.Sha256);
        await CopyAsync(original, fixture.Roots.Target, default);
        await CopyAsync(original, fixture.Roots.Target, default);
        var retry = await PrepareAsync(Identity, row, fixture.Roots, default);
        Assert.Equal(original.Evidence, retry.Evidence);
        Assert.Single(Directory.EnumerateFiles(fixture.Roots.Target));
        using var storage = new FileObjectStorage(new FileLibraryOptions());
        await using var stream = await storage.OpenAsync(original.Evidence.StorageKey, fixture.Roots.Target, Body.Length,
            original.Evidence.Sha256);
        using var output = new MemoryStream();
        await stream.CopyToAsync(output);
        Assert.Equal(Body, output.ToArray());
        Assert.Equal(Body, File.ReadAllBytes(original.SourcePath));
    }

    /// <summary>旧分步上传可产生超过新上传上限的已完成对象，接管后仍能从实际存储读取。</summary>
    [Fact]
    public async Task Legacy_body_larger_than_the_upload_limit_can_be_cut_over()
    {
        const long size = 100L * 1024 * 1024 + 1;
        using var fixture = new Files();
        var source = fixture.WriteLocal("PUBLIC", Body);
        await using (var file = File.OpenWrite(source)) file.SetLength(size);
        var row = Row("local", "PUBLIC", "PUBLIC") with { Size = size };

        var prepared = await PrepareAsync(Identity, row, fixture.Roots, default);
        await CopyAsync(prepared, fixture.Roots.Target, default);

        using var storage = new FileObjectStorage(new FileLibraryOptions());
        await using var content = await storage.OpenAsync(prepared.Evidence.StorageKey, fixture.Roots.Target, size, prepared.Evidence.Sha256);
        Assert.Equal(size, content.Length);
        Assert.Equal(prepared.Evidence.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(content)));
        var ready = new ReadyObject(FileId, prepared.Evidence.StorageKey, size, prepared.Evidence.Sha256);
        Assert.Equal(1, (await VerifyReadyObjectsAsync(fixture.Roots.Target, [ready], default)).Count);
        Assert.Equal(size, new FileInfo(source).Length);
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.CommitAsync(Guid.NewGuid().ToString("N") + ".blob",
            source, fixture.Roots.Target, size, prepared.Evidence.Sha256));
    }

    /// <summary>已接管的数据库行必须与应用根里的文件长度及正文摘要一致。</summary>
    [Fact]
    public async Task Template_switch_checks_the_cut_over_object_in_the_current_application_root()
    {
        using var fixture = new Files();
        var old = Row("local", "PUBLIC", "PUBLIC");
        fixture.WriteLocal("PUBLIC", Body);
        var prepared = await PrepareAsync(Identity, old, fixture.Roots, default);
        var ready = new ReadyObject(FileId, prepared.Target.StorageKey, prepared.Target.Size, prepared.Target.Sha256);
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyReadyObjectsAsync(fixture.Roots.Target, [ready], default));
        Assert.Contains(FileId, missing.Message, StringComparison.Ordinal);

        await CopyAsync(prepared, fixture.Roots.Target, default);
        var proof = await VerifyReadyObjectsAsync(fixture.Roots.Target, [ready], default);
        Assert.Equal(1, proof.Count);
        Assert.Equal(proof, await VerifyReadyObjectsAsync(fixture.Roots.Target, [ready], default));
        var wrongDigest = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyReadyObjectsAsync(fixture.Roots.Target, [ready with { Sha256 = new string('f', 64) }], default));
        Assert.Contains(FileId, wrongDigest.Message, StringComparison.Ordinal);
        Assert.Contains("正文", wrongDigest.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyReadyObjectsAsync(fixture.Roots.LegacyLocal!, [ready], default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyReadyObjectsAsync(fixture.Roots.Target, [ready with { Sha256 = "bad" }], default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyReadyObjectsAsync(fixture.Roots.Target, [ready, ready], default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VerifyReadyObjectsAsync(fixture.Roots.Target, [ready], cancellation.Token));

        var path = FileValidation.StoragePath(fixture.Roots.Target, ready.Key!);
        await File.WriteAllBytesAsync(path, [1]);
        var truncated = await Assert.ThrowsAsync<InvalidOperationException>(() => VerifyReadyObjectsAsync(fixture.Roots.Target, [ready], default));
        Assert.Contains("大小", truncated.Message, StringComparison.Ordinal);
        Assert.Contains(FileId, truncated.Message, StringComparison.Ordinal);
    }

    /// <summary>原 V8 允许的显示标点保留在元数据中，接管对象仍通过独立键定位。</summary>
    [Theory]
    [InlineData("账单:续签?.png")]
    [InlineData("合同<附件>*|.png")]
    public async Task Legacy_display_punctuation_is_preserved_without_changing_the_object_key(string name)
    {
        using var fixture = new Files();
        var row = Row("local", "PUBLIC", "PUBLIC");
        fixture.WriteLocal("PUBLIC", Body);
        var original = await PrepareAsync(Identity, row, fixture.Roots, default);
        var renamed = await PrepareAsync(Identity, row with { Name = name }, fixture.Roots, default);

        Assert.Equal(name, renamed.Target.Name);
        Assert.Equal(original.SourcePath, renamed.SourcePath);
        Assert.Equal(original.Evidence.StorageKey, renamed.Evidence.StorageKey);
        Assert.NotEqual(original.Evidence.RowSha256, renamed.Evidence.RowSha256);
        await CopyAsync(renamed, fixture.Roots.Target, default);
        Assert.Equal(Body, File.ReadAllBytes(FileValidation.StoragePath(fixture.Roots.Target, renamed.Evidence.StorageKey)));
        Assert.Throws<BusinessRuleException>(() => FileValidation.RequireName(name));
    }

    /// <summary>原分步上传按旧物理列容量保存展示名，包括 MySQL 按单字符计算的 Unicode 补充字符。</summary>
    [Fact]
    public async Task Legacy_display_name_accepts_the_full_500_character_storage_capacity()
    {
        using var fixture = new Files();
        var name = new string('单', 495) + "📄.png";
        var row = Row("local", "PUBLIC", "PUBLIC") with { Name = name };
        fixture.WriteLocal("PUBLIC", Body);

        var prepared = await PrepareAsync(Identity, row, fixture.Roots, default);

        Assert.Equal(name, prepared.Target.Name);
        Assert.Throws<BusinessRuleException>(() => FileValidation.RequireName(name));
        var oversized = row with { Name = "单" + name };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(Identity, oversized, fixture.Roots, default));
        Assert.Contains(FileId, error.Message, StringComparison.Ordinal);
    }

    /// <summary>路径分隔符及控制字符不得作为旧文件显示名，错误定位到安全的文件 ID。</summary>
    [Theory]
    [InlineData("目录/文件.png")]
    [InlineData("目录\\文件.png")]
    [InlineData("文件\r\n.png")]
    public async Task Invalid_legacy_display_names_are_rejected_with_the_file_identity(string name)
    {
        using var fixture = new Files();
        var row = Row("local", "PUBLIC", "PUBLIC") with { Name = name };
        fixture.WriteLocal("PUBLIC", Body);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(Identity, row, fixture.Roots, default));

        Assert.Contains(FileId, error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(fixture.Roots.Target));
    }

    /// <summary>旧 S3 和 OSS 走同一份已导出字节，凭据必须绑定原供应商、完整位置及实际摘要。</summary>
    [Theory]
    [InlineData("s3")]
    [InlineData("aliyun-oss")]
    public async Task Cloud_exports_require_exact_provenance_before_they_can_be_copied(string provider)
    {
        using var fixture = new Files();
        var row = Row(provider, "PROTECTED", "PROTECTED");
        fixture.WriteExport(row);
        var prepared = await PrepareAsync(Identity, row, fixture.Roots, default);
        await CopyAsync(prepared, fixture.Roots.Target, default);
        Assert.Equal(Body, File.ReadAllBytes(FileValidation.StoragePath(fixture.Roots.Target, prepared.Evidence.StorageKey)));
        var otherBucket = row with { Locator = row.Locator.Replace("old-bucket", "other-bucket", StringComparison.Ordinal) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(Identity, otherBucket, fixture.Roots, default));
        fixture.WriteExport(row, digest: new string('f', 64));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(Identity, row, fixture.Roots, default));
    }

    /// <summary>审核后换字节、已有不同内容、以及非本项目原路径均停止导入。</summary>
    [Fact]
    public async Task Object_changes_or_an_existing_destination_do_not_replace_legacy_or_target_bytes()
    {
        using var fixture = new Files();
        var row = Row("local", "PROTECTED", "PROTECTED");
        fixture.WriteLocal("PROTECTED", Body);
        var original = await PrepareAsync(Identity, row, fixture.Roots, default);
        fixture.WriteLocal("PROTECTED", [1, 2, 3, 4]);
        var modified = await PrepareAsync(Identity, row, fixture.Roots, default);
        var review = new YzpCutoverFileCommand.Review(Identity, Project, "test-root", [original.Evidence]);
        var digest = YzpCutoverFileCommand.ReviewDigest(review);
        Assert.Throws<InvalidOperationException>(() => YzpCutoverFileCommand.RequireConfirmation(review with { Files = [modified.Evidence] }, digest));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CopyAsync(original, fixture.Roots.Target, default));
        Assert.Empty(Directory.EnumerateFiles(fixture.Roots.Target));

        fixture.WriteLocal("PROTECTED", Body);
        var destination = FileValidation.StoragePath(fixture.Roots.Target, original.Evidence.StorageKey);
        File.WriteAllBytes(destination, [3, 4, 5, 6]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(Identity, row, fixture.Roots, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CopyAsync(original, fixture.Roots.Target, default));
        Assert.Equal(new byte[] { 3, 4, 5, 6 }, File.ReadAllBytes(destination));
        Assert.Single(Directory.EnumerateFiles(fixture.Roots.Target));
        var otherProject = "9007199254740994";
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareAsync(Identity, row with { Project = otherProject }, fixture.Roots, default));
    }

    /// <summary>写入命令缺少确认时，在访问设置文件和数据库之前退出。</summary>
    [Fact]
    public async Task Files_apply_requires_a_review_digest_before_accessing_settings()
    {
        using var output = new StringWriter();
        string[] args = ["cutover", "files-apply", "--settings", "unused-settings", "--server-uuid", Identity.ServerId, "--project-id", Project];
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync(args, output));
        await Assert.ThrowsAsync<ArgumentException>(() => YzpCutoverSchemaCommand.RunAsync([.. args, "--confirm-sha", "bad"], output));
        Assert.Empty(output.ToString());
    }

    /// <summary>平台与业务项目命中各自的对象根，独立宿主可声明实际根，源目录不可重叠。</summary>
    [Fact]
    public void File_cutover_settings_resolve_the_same_project_bound_file_root()
    {
        using var fixture = new Files();
        fixture.WriteLocal("PUBLIC", Body);
        var settings = Path.Combine(fixture.Roots.LegacyLocal!, "settings.json");
        var root = fixture.Roots.Target;
        File.WriteAllText(settings, JsonSerializer.Serialize(new
        {
            Metarill = new { Files = new { RootDirectory = root }, CutoverFiles = new { LegacyLocalRoot = fixture.Roots.LegacyLocal } }
        }));
        Assert.Equal(root, YzpCutoverFileCommand.ReadRoots(settings, PlatformProjectId).Target);
        Assert.Equal(Path.Combine(root, "projects", Project), YzpCutoverFileCommand.ReadRoots(settings, Project).Target);
        File.WriteAllText(settings, JsonSerializer.Serialize(new { Metarill = new { CutoverFiles = new { TargetRoot = root } } }));
        Assert.Equal(root, YzpCutoverFileCommand.ReadRoots(settings, Project).Target);
        File.WriteAllText(settings, JsonSerializer.Serialize(new
        {
            Metarill = new { CutoverFiles = new { TargetRoot = root, LegacyLocalRoot = Path.Combine(root, "source") } }
        }));
        Assert.Throws<InvalidOperationException>(() => YzpCutoverFileCommand.ReadRoots(settings, Project));
    }

    private static LegacyFile Row(string provider, string access, object encodedMode) => new(FileId, Project, "READY", provider, access, Key,
        JsonSerializer.Serialize(new { providerCode = provider, accessMode = encodedMode, objectKey = Key, attributes = new { bucket = "old-bucket" } }),
        "已改名.dat", Body.Length, 7, null, new(null, null, null, null, null, null));

    internal sealed class Files : IDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "metarill-yzp-file-" + Guid.NewGuid().ToString("N"));
        internal Roots Roots => new(Path.Combine(directory, "target"), Path.Combine(directory, "legacy"), Path.Combine(directory, "export"));

        internal string WriteLocal(string mode, byte[] content)
        {
            var path = Path.Combine(Roots.LegacyLocal!, mode.ToLowerInvariant(), Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
            return path;
        }

        internal void WriteExport(LegacyFile row, string? digest = null)
        {
            Directory.CreateDirectory(Roots.Export!);
            File.WriteAllBytes(Path.Combine(Roots.Export!, row.Id + ".blob"), Body);
            File.WriteAllText(Path.Combine(Roots.Export!, row.Id + ".json"), JsonSerializer.Serialize(new
            {
                provider = row.Provider, objectKey = row.ObjectKey, locatorSha256 = Digest(Encoding.UTF8.GetBytes(row.Locator)),
                sha256 = digest ?? Digest(Body)
            }));
        }

        public void Dispose()
        {
            var root = Path.GetFullPath(Path.GetTempPath());
            var target = Path.GetFullPath(directory);
            if (Path.GetDirectoryName(target) == Path.TrimEndingDirectorySeparator(root) &&
                Path.GetFileName(target).StartsWith("metarill-yzp-file-", StringComparison.Ordinal) && Directory.Exists(target))
                Directory.Delete(target, recursive: true);
        }
    }
}
