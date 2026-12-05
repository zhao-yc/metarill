using System.Net;
using System.Security.Cryptography;
using System.Text;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Metarill.Core.Contracts;
using Metarill.Runtime.Files;
using Xunit;

namespace Metarill.Files.Tests;

/// <summary>实际对象层与SDK请求合同；只替换云端传输，不连接桶或数据库。</summary>
public sealed class FileObjectStorageTests
{
    private static readonly DateTime ObjectModified = new(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>使用真实 SDK 签名，验证浏览器表单只写暂存键并绑定精确大小。</summary>
    [Theory]
    [InlineData("notes.txt", "text/plain")]
    [InlineData("回放.mkv", "video/matroska")]
    public async Task Direct_form_is_opt_in_and_signs_only_the_staging_object(string fileName, string expectedType)
    {
        using var disabled = new FileObjectStorage(Options(Profile()));
        var deadline = DateTimeOffset.UtcNow.AddMinutes(30);
        var contentType = FileValidation.ContentType(fileName);
        Assert.Null(await disabled.TryPlanDirectAsync(disabled.CreateKey(allowDirect: true), contentType, 12, deadline));

        using var storage = new FileObjectStorage(Options(Profile() with
        {
            DirectUploadEndpoint = "https://uploads.invalid/"
        }));
        Assert.Null(await storage.TryPlanDirectAsync(storage.CreateKey(), contentType, 12, deadline));
        var key = storage.CreateKey(allowDirect: true);
        Assert.InRange(key.Length, 1, 100);
        Assert.True(FileObjectStorage.IsDirectUpload(key));
        var plan = Assert.IsType<LocalUploadPlan>(await storage.TryPlanDirectAsync(key, contentType, 12, deadline));
        Assert.Equal("DIRECT_FORM", plan.UploadMode);
        Assert.Equal("https://uploads.invalid/metarill-test", plan.UploadUrl);
        Assert.Empty(plan.Headers);
        Assert.Equal(expectedType, plan.FormData["Content-Type"]);
        Assert.StartsWith("objects/upload-staging/", plan.FormData["key"]);
        Assert.Equal(deadline, plan.ExpireAt);
        using var policy = System.Text.Json.JsonDocument.Parse(Convert.FromBase64String(plan.FormData.Single(field => field.Key.Equals("policy", StringComparison.OrdinalIgnoreCase)).Value));
        var conditions = policy.RootElement.GetProperty("conditions").EnumerateArray().ToArray();
        Assert.Contains(conditions, condition => condition.ValueKind == System.Text.Json.JsonValueKind.Object &&
            condition.TryGetProperty("key", out var value) && value.GetString() == plan.FormData["key"]);
        Assert.Contains(conditions, condition => condition.ValueKind == System.Text.Json.JsonValueKind.Array &&
            condition.GetArrayLength() == 3 && condition[0].GetString() == "content-length-range" &&
            condition[1].GetInt64() == 12 && condition[2].GetInt64() == 12);
        Assert.Contains(conditions, condition => condition.ValueKind == System.Text.Json.JsonValueKind.Object &&
            condition.TryGetProperty("Content-Type", out var value) && value.GetString() == expectedType ||
            condition.ValueKind == System.Text.Json.JsonValueKind.Array && condition.GetArrayLength() == 3 &&
            condition[0].GetString() == "eq" && condition[1].GetString() == "$Content-Type" && condition[2].GetString() == expectedType);
    }

    /// <summary>供应商返回的暂存对象类型须与上传计划一致，失败时不创建正式对象。</summary>
    [Theory]
    [InlineData("application/octet-stream")]
    [InlineData(null)]
    public async Task Direct_completion_rejects_a_different_staged_content_type(string? actualType)
    {
        await InRoot(async root =>
        {
            var transport = new DirectTransport();
            using var storage = new FileObjectStorage(Options(Profile() with
                { DirectUploadEndpoint = "https://uploads.invalid" }), _ => transport);
            var locator = storage.CreateKey(allowDirect: true);
            var plan = Assert.IsType<LocalUploadPlan>(await storage.TryPlanDirectAsync(locator, "text/plain", 3, DateTimeOffset.UtcNow.AddMinutes(30)));
            var stage = plan.FormData["key"];
            transport.Objects[stage] = ([1, 2, 3], null, actualType);

            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => storage.CompleteDirectAsync(locator, root, 3, "text/plain", null, default));

            Assert.Equal("S3文件类型与上传计划不一致", error.Message);
            Assert.Null(transport.Put);
            Assert.Contains(stage, transport.Objects.Keys);
            Assert.Empty(Directory.EnumerateFiles(root));

            transport.Objects[stage] = ([1, 2, 3], null, "text/plain");
            Assert.Equal(Hash([1, 2, 3]), await storage.CompleteDirectAsync(locator, root, 3, "text/plain", null, default));
            Assert.False(transport.Objects.ContainsKey(stage));
        });
    }

    /// <summary>验证真实字节、条件封存和不明回执重试，原签名只能再写暂存对象。</summary>
    [Fact]
    public async Task Direct_completion_verifies_staged_bytes_and_retries_immutable_sealed_content()
    {
        await InRoot(async root =>
        {
            var transport = new DirectTransport();
            using var storage = new FileObjectStorage(Options(Profile() with
                { DirectUploadEndpoint = "https://uploads.invalid" }), _ => transport);
            var locator = storage.CreateKey(allowDirect: true);
            var plan = Assert.IsType<LocalUploadPlan>(await storage.TryPlanDirectAsync(locator, "text/plain", 3, DateTimeOffset.UtcNow.AddMinutes(30)));
            var stage = plan.FormData["key"];
            transport.MissingErrorCode = "NoSuchBucket";
            var unavailable = await Assert.ThrowsAsync<InvalidOperationException>(() => storage.CompleteDirectAsync(locator, root, 3, "text/plain", null, default));
            Assert.Equal("NoSuchBucket", Assert.IsType<AmazonS3Exception>(unavailable.InnerException).ErrorCode);
            transport.MissingErrorCode = "NoSuchKey";
            var missing = await Assert.ThrowsAsync<BusinessRuleException>(() => storage.CompleteDirectAsync(locator, root, 3, "text/plain", null, default));
            Assert.Equal("文件尚未上传完成", missing.Message);
            transport.Objects[stage] = ([1, 2, 3, 4], null, "text/plain");
            var sizeError = await Assert.ThrowsAsync<BusinessRuleException>(() => storage.CompleteDirectAsync(locator, root, 3, "text/plain", null, default));
            Assert.Equal("S3文件大小与上传计划不一致", sizeError.Message);
            transport.Objects[stage] = ([1, 2, 3], null, "text/plain");
            var digestError = await Assert.ThrowsAsync<BusinessRuleException>(() => storage.CompleteDirectAsync(locator, root, 3, "text/plain", Hash([1, 2, 4]), default));
            Assert.Equal("上传内容摘要与计划不一致。", digestError.Message);
            Assert.Null(transport.Put);

            transport.LosePutResponse = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => storage.CompleteDirectAsync(locator, root, 3, "text/plain", null, default));
            Assert.NotNull(transport.Put);
            var finalKey = transport.Put.Key;
            Assert.NotEqual(stage, finalKey);
            Assert.Equal("*", transport.Put.IfNoneMatch);
            Assert.Equal(stage, transport.Objects[finalKey].Origin);

            transport.Objects[stage] = ([7, 8, 9], null, "text/plain");
            Assert.Equal(Hash([1, 2, 3]), await storage.CompleteDirectAsync(locator, root, 3, "text/plain", null, default));
            Assert.False(transport.Objects.ContainsKey(stage));
            await using var content = await storage.OpenAsync(locator, root, 3, Hash([1, 2, 3]));
            Assert.Equal(new byte[] { 1, 2, 3 }, await Read(content));
            transport.Objects[stage] = ([7, 8, 9], null, "text/plain");
            Assert.True(await storage.DeleteAsync(locator, root));
            Assert.Empty(transport.Objects);
        });
    }

    /// <summary>保持原本地裸键、目录隔离和旧行空摘要读取；切到云端后也不能误读本地对象。</summary>
    [Fact]
    public async Task Existing_local_keys_remain_local_and_keep_original_read_contract()
    {
        await InRoot(async root =>
        {
            var fake = new S3Transport(); using var storage = Create(fake);
            var bytes = Encoding.UTF8.GetBytes("原本地文件"); var key = Guid.NewGuid().ToString("N") + ".blob";
            var path = Path.Combine(root, key);
            await File.WriteAllBytesAsync(path, bytes);
            File.SetLastWriteTimeUtc(path, ObjectModified);
            var (content, modified) = await storage.OpenWithMetadataAsync(key, root, bytes.Length, "");
            await using (var read = content)
            {
                Assert.Equal(new DateTimeOffset(ObjectModified), modified);
                Assert.False(read.CanWrite);
                Assert.Equal(bytes, await Read(read));
            }
            Assert.Equal(0, fake.Gets);
            Assert.True(await storage.DeleteAsync(key, root)); Assert.False(File.Exists(Path.Combine(root, key)));
            var missing = await Assert.ThrowsAsync<FileObjectReadException>(() => storage.OpenWithMetadataAsync(key, root, bytes.Length, ""));
            Assert.True(missing.IsMissing);
            await Assert.ThrowsAsync<FileNotFoundException>(() => storage.OpenAsync(key, root, bytes.Length, ""));
            await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenAsync("../outside", root, 0, ""));
        });
    }

    /// <summary>同次 S3 内容请求的 404 表示对象缺失，其余存储故障交给原下载返回 503。</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task S3_content_read_translates_object_failure_without_changing_completion(HttpStatusCode upstreamStatus, bool missing)
    {
        await InRoot(async root =>
        {
            var transport = new S3Transport { GetError = upstreamStatus };
            using var storage = Create(transport);
            var key = storage.CreateKey();
            var sha256 = Hash([1, 2, 3]);
            var failure = await Assert.ThrowsAsync<FileObjectReadException>(() => storage.OpenWithMetadataAsync(key, root, 3, sha256));
            Assert.Equal(missing, failure.IsMissing);
            Assert.Equal(upstreamStatus, Assert.IsType<AmazonS3Exception>(failure.InnerException).StatusCode);
            var ordinary = await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenAsync(key, root, 3, sha256));
            Assert.Equal("S3对象读取失败。", ordinary.Message);
            Assert.Empty(Directory.GetFiles(root, "*.blob"));
        });
    }

    /// <summary>云端实际字节校验后返回原可寻址只读流；流关闭仅清理本次缓存，不触碰上传暂存。</summary>
    [Fact]
    public async Task S3_upload_and_download_are_bounded_immutable_seekable_readonly_and_owned()
    {
        await InRoot(async root =>
        {
            var fake = new S3Transport { LastModified = ObjectModified }; using var storage = Create(fake);
            var bytes = Encoding.UTF8.GetBytes("S3字节%_"); var temporary = Path.Combine(root, "input.part"); await File.WriteAllBytesAsync(temporary, bytes);
            var key = storage.CreateKey(); Assert.InRange(key.Length, 1, 100); Assert.Equal("s3", FileObjectStorage.ProviderCode(key));
            Assert.True(await storage.CommitWithOwnershipAsync(key, temporary, root, bytes.Length, Hash(bytes), CancellationToken.None));
            Assert.NotNull(fake.Put); Assert.Equal("*", fake.Put.IfNoneMatch); Assert.Equal("metarill-test", fake.Put.BucketName);
            Assert.StartsWith("objects/", fake.Put.Key); Assert.Equal(Convert.ToBase64String(SHA256.HashData(bytes)), fake.Put.ChecksumSHA256);
            Assert.True(File.Exists(temporary));
            var (content, modified) = await storage.OpenWithMetadataAsync(key, root, bytes.Length, Hash(bytes));
            await using (var read = content)
            {
                Assert.Equal(new DateTimeOffset(ObjectModified), modified);
                Assert.Equal(1, fake.Gets);
                Assert.Equal(0, fake.MetadataReads);
                Assert.True(read.CanSeek); Assert.False(read.CanWrite); Assert.Equal(bytes.Length, read.Length);
                Assert.Equal(bytes, await Read(read)); read.Seek(1, SeekOrigin.Begin); Assert.Equal(bytes[1], read.ReadByte());
                Assert.Throws<NotSupportedException>(() => read.WriteByte(0));
            }
            Assert.Empty(Directory.GetFiles(root, "*.blob")); Assert.True(File.Exists(temporary));
            Assert.True(await storage.DeleteAsync(key, root)); Assert.Equal(fake.Put.Key, fake.DeletedKey);
        });
    }

    /// <summary>未知提交结果之后只读确认同一实际对象，重试不得覆盖不同内容。</summary>
    [Fact]
    public async Task Ambiguous_put_can_retry_only_identical_bytes_and_never_replace_an_existing_object()
    {
        await InRoot(async root =>
        {
            var fake = new S3Transport { FailAfterCommit = true }; using var storage = Create(fake);
            var bytes = Encoding.UTF8.GetBytes("same"); var path = Path.Combine(root, "input.part"); await File.WriteAllBytesAsync(path, bytes);
            var key = storage.CreateKey();
            await Assert.ThrowsAsync<InvalidOperationException>(() => storage.CommitAsync(key, path, root, bytes.Length, Hash(bytes)));
            fake.FailAfterCommit = false;
            Assert.False(await storage.CommitWithOwnershipAsync(key, path, root, bytes.Length, Hash(bytes), CancellationToken.None));
            Assert.Equal(1, fake.Gets);
            var other = Encoding.UTF8.GetBytes("evil"); await File.WriteAllBytesAsync(path, other);
            await Assert.ThrowsAsync<InvalidOperationException>(() => storage.CommitAsync(key, path, root, other.Length, Hash(other)));
            Assert.Equal(bytes, fake.Bytes); Assert.Null(fake.DeletedKey); Assert.Empty(Directory.GetFiles(root, "*.blob"));
        });
    }

    /// <summary>单步上传在收到云端回执前已登记回滚。不同标记的旧对象即使字节相同也不能被清理。</summary>
    [Theory]
    [InlineData("lost")][InlineData("canceled")][InlineData("existing")][InlineData("changed")][InlineData("missing")]
    public async Task Legacy_rollback_cleans_only_an_object_owned_by_the_exact_upload_attempt(string scenario)
    {
        await InRoot(async root =>
        {
            var bytes = Encoding.UTF8.GetBytes("合成回滚对象");
            var fake = new S3Transport
            {
                Bytes = scenario == "existing" ? bytes : null,
                FailAfterCommit = scenario is "lost" or "changed",
                CancelAfterCommit = scenario == "canceled",
                FailBeforeCommit = scenario == "missing"
            };
            using var storage = Create(fake);
            var path = Path.Combine(root, "input.part");
            await File.WriteAllBytesAsync(path, bytes);
            var callbacks = new List<Func<Task>>();
            Task<bool> Write() => storage.CommitWithOwnershipAsync(storage.CreateKey(), path, root, bytes.Length, Hash(bytes), CancellationToken.None, callbacks.Add);
            if (scenario == "existing") Assert.False(await Write());
            else if (scenario == "canceled") await Assert.ThrowsAnyAsync<OperationCanceledException>(Write);
            else await Assert.ThrowsAsync<InvalidOperationException>(Write);
            Assert.Null(fake.DeletedKey);
            var cleanup = Assert.Single(callbacks);
            if (scenario == "changed")
            {
                fake.ConflictOnDelete = true;
                await Assert.ThrowsAsync<AmazonS3Exception>(cleanup);
                Assert.Equal(bytes, fake.Bytes);
            }
            else await cleanup();

            if (scenario is "lost" or "canceled")
            {
                Assert.Equal(fake.Put!.Key, fake.DeletedKey);
                Assert.Equal("synthetic-etag", fake.Delete!.IfMatch);
                Assert.Null(fake.Bytes);
            }
            else Assert.Null(fake.DeletedKey);
            if (scenario == "existing") Assert.Equal(bytes, fake.Bytes);
            Assert.Equal(1, fake.MetadataReads);
        });
    }

    /// <summary>远端头、短流、超长流和摘要均独立验证，任何失败都不能留下可读缓存。</summary>
    [Theory]
    [InlineData("header")][InlineData("short")][InlineData("long")][InlineData("digest")]
    public async Task Invalid_remote_object_fails_before_publication_and_cleans_temporary_copy(string failure)
    {
        await InRoot(async root =>
        {
            var expected = new byte[] { 1, 2, 3 }; var fake = new S3Transport { Bytes = expected, DeclaredLength = 3 };
            if (failure == "header") fake.DeclaredLength = 4;
            if (failure == "short") fake.Bytes = [1, 2];
            if (failure == "long") fake.Bytes = [1, 2, 3, 4];
            if (failure == "digest") fake.Bytes = [3, 2, 1];
            using var storage = Create(fake);
            await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenAsync(storage.CreateKey(), root, 3, Hash(expected)));
            Assert.Empty(Directory.GetFiles(root));
        });
    }

    /// <summary>零字节仍是有效文件，不能与缺少对象或空摘要混为一谈。</summary>
    [Fact]
    public async Task Zero_bytes_keep_valid_digest_and_missing_digest_never_reaches_s3()
    {
        await InRoot(async root =>
        {
            var fake = new S3Transport(); using var storage = Create(fake);
            var path = Path.Combine(root, "input.part"); await File.WriteAllBytesAsync(path, []);
            var key = storage.CreateKey(); await storage.CommitAsync(key, path, root, 0, Hash([]));
            await using (var read = await storage.OpenAsync(key, root, 0, Hash([]))) Assert.Equal(0, read.Length);
            var count = fake.Gets; await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenAsync(key, root, 0, ""));
            Assert.Equal(count, fake.Gets);
        });
    }

    /// <summary>位置摘要与凭据分离，允许同位置轮换密钥，禁止静默切桶/前缀/寻址或解析任意URL。</summary>
    [Fact]
    public void Locator_pins_published_location_and_cannot_choose_endpoint_bucket_or_path()
    {
        var fake = new S3Transport(); using var initial = Create(fake); var key = initial.CreateKey();
        using var rotated = new FileObjectStorage(Options(Profile() with { SecretKey = "synthetic-rotated" }), _ => fake);
        rotated.ValidateKey(key, Path.GetTempPath());
        foreach (var profile in new[] { Profile() with { Bucket = "different-bucket" }, Profile() with { Prefix = "different" },
            Profile() with { Endpoint = "https://elsewhere.invalid" }, Profile() with { ForcePathStyle = false } })
        {
            using var changed = new FileObjectStorage(Options(profile), _ => throw new InvalidOperationException("不应连接"));
            Assert.Throws<InvalidOperationException>(() => changed.ValidateKey(key, Path.GetTempPath()));
        }
        foreach (var invalid in new[] { "s3:https://client.invalid/object", key + "/../other", key.Replace("s3:sample:", "s3:missing:", StringComparison.Ordinal), key.ToUpperInvariant() })
            Assert.Throws<InvalidOperationException>(() => initial.ValidateKey(invalid, Path.GetTempPath()));
        Assert.DoesNotContain("synthetic-secret", Profile().ToString());
    }

    /// <summary>配置无效在网络前拒绝，固定开发HTTP仅由部署方显式开启。</summary>
    [Theory]
    [InlineData("http://s3.invalid")][InlineData("https://user:pass@s3.invalid")][InlineData("https://s3.invalid/path")]
    [InlineData("https://s3.invalid/?x=1")][InlineData("https://s3.invalid/#x")][InlineData("file:///tmp")]
    public void Invalid_endpoint_never_creates_a_client(string endpoint)
        => Assert.Throws<InvalidOperationException>(() => new FileObjectStorage(Options(Profile() with { Endpoint = endpoint }), _ => throw new Exception("不应连接")));

    /// <summary>删除失败不能伪报成功；没有打开的备用供应商也不因Dispose而连接。</summary>
    [Fact]
    public async Task Delete_failure_is_explicit_and_dispose_does_not_start_unused_clients()
    {
        var calls = 0; var fake = new S3Transport { FailDelete = true };
        using var storage = new FileObjectStorage(Options(Profile()), _ => { calls++; return fake; });
        Assert.Equal(0, calls); Assert.False(await storage.DeleteAsync(storage.CreateKey(), Path.GetTempPath())); Assert.Equal(1, calls);
        using var unopened = new FileObjectStorage(Options(Profile()), _ => throw new Exception("未使用配置不应连接"));
        unopened.Dispose(); Assert.Throws<ObjectDisposedException>(() => unopened.CreateKey());
    }

    /// <summary>仅合成SDK账号，不读取开发环境凭据。</summary>
    private static S3FileStorageProfile Profile() => new()
    { Endpoint = "https://s3.invalid", Bucket = "metarill-test", Prefix = "objects", AccessKey = "synthetic-key", SecretKey = "synthetic-secret" };
    private static FileLibraryOptions Options(S3FileStorageProfile profile) => new()
    { Storage = new() { DefaultProfile = "sample", S3Profiles = new() { ["sample"] = profile } } };
    private static FileObjectStorage Create(S3Transport fake) => new(Options(Profile()), _ => fake);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static async Task<byte[]> Read(Stream stream) { using var output = new MemoryStream(); await stream.CopyToAsync(output); return output.ToArray(); }

    /// <summary>每项用例独占系统临时子目录；递归清理前再次确认直接父目录和随机名称。</summary>
    internal static async Task InRoot(Func<string, Task> action)
    {
        var boundary = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "metarill-object-storage-tests"));
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try { await action(root); }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(root)) != boundary || !Guid.TryParseExact(Path.GetFileName(root), "N", out _))
                throw new InvalidOperationException("测试目录越界，拒绝清理。");
            Directory.Delete(root, true);
        }
    }

    /// <summary>暂存和正式键分开存储，模拟云端已写入而应用未收到回执。</summary>
    internal sealed class DirectTransport() : AmazonS3Client(new BasicAWSCredentials("synthetic-key", "synthetic-secret"),
        new AmazonS3Config { ServiceURL = "https://s3.invalid", AuthenticationRegion = "us-east-1" })
    {
        private const string OriginKey = "metarill-direct-origin";
        public Dictionary<string, (byte[] Bytes, string? Origin, string? ContentType)> Objects { get; } = new(StringComparer.Ordinal);
        public bool LosePutResponse { get; set; }
        public string? MissingErrorCode { get; set; }
        public PutObjectRequest? Put { get; private set; }

        public override Task<GetObjectResponse> GetObjectAsync(GetObjectRequest request, CancellationToken token = default)
        {
            if (!Objects.TryGetValue(request.Key, out var saved))
                throw new AmazonS3Exception("合成对象不存在") { StatusCode = HttpStatusCode.NotFound, ErrorCode = MissingErrorCode };
            var response = new GetObjectResponse { ContentLength = saved.Bytes.Length, ResponseStream = new MemoryStream(saved.Bytes) };
            if (saved.ContentType is not null) response.Headers.ContentType = saved.ContentType;
            if (saved.Origin is not null) response.Metadata[OriginKey] = saved.Origin;
            return Task.FromResult(response);
        }

        public override async Task<PutObjectResponse> PutObjectAsync(PutObjectRequest request, CancellationToken token = default)
        {
            Put = request;
            if (request.IfNoneMatch == "*" && Objects.ContainsKey(request.Key))
                throw new AmazonS3Exception("合成同键冲突") { StatusCode = HttpStatusCode.PreconditionFailed };
            Objects.Add(request.Key, (await Read(request.InputStream), request.Metadata[OriginKey], request.ContentType));
            if (LosePutResponse) throw new AmazonS3Exception("合成回执丢失") { StatusCode = HttpStatusCode.ServiceUnavailable };
            return new() { HttpStatusCode = HttpStatusCode.OK };
        }

        public override Task<DeleteObjectResponse> DeleteObjectAsync(DeleteObjectRequest request, CancellationToken token = default)
        {
            Objects.Remove(request.Key);
            return Task.FromResult(new DeleteObjectResponse { HttpStatusCode = HttpStatusCode.NoContent });
        }
    }

    /// <summary>只替换AWS调用的网络边界，保存真实请求，模拟条件写与不明回执；不伪装正式桶验收。</summary>
    private sealed class S3Transport() : AmazonS3Client(new BasicAWSCredentials("synthetic-key", "synthetic-secret"),
        new AmazonS3Config { ServiceURL = "https://s3.invalid", AuthenticationRegion = "us-east-1" })
    {
        public PutObjectRequest? Put { get; private set; }
        public byte[]? Bytes { get; set; }
        public long? DeclaredLength { get; set; }
        public DateTime? LastModified { get; set; }
        public HttpStatusCode? GetError { get; set; }
        public bool FailAfterCommit { get; set; }
        public bool CancelAfterCommit { get; set; }
        public bool FailBeforeCommit { get; set; }
        public bool ConflictOnDelete { get; set; }
        public int MetadataReads { get; private set; }
        public DeleteObjectRequest? Delete { get; private set; }
        private string? attempt;
        public bool FailDelete { get; set; }
        public int Gets { get; private set; }
        public string? DeletedKey { get; private set; }
        public override async Task<PutObjectResponse> PutObjectAsync(PutObjectRequest request, CancellationToken token = default)
        {
            Put = request;
            if (Bytes is not null) throw new AmazonS3Exception("合成已存在") { StatusCode = HttpStatusCode.PreconditionFailed };
            if (FailBeforeCommit) throw new AmazonS3Exception("合成请求未写入") { StatusCode = HttpStatusCode.InternalServerError };
            Bytes = await Read(request.InputStream);
            attempt = request.Metadata["metarill-upload-attempt"];
            if (CancelAfterCommit) throw new OperationCanceledException("合成回执期间取消");
            if (FailAfterCommit) throw new AmazonS3Exception("合成回执丢失") { StatusCode = HttpStatusCode.InternalServerError };
            return new() { HttpStatusCode = HttpStatusCode.OK };
        }
        public override Task<GetObjectResponse> GetObjectAsync(GetObjectRequest request, CancellationToken token = default)
        {
            Gets++;
            if (GetError is { } error) throw new AmazonS3Exception("合成存储故障") { StatusCode = error };
            return Task.FromResult(new GetObjectResponse
            { HttpStatusCode = HttpStatusCode.OK, ContentLength = DeclaredLength ?? Bytes!.Length, LastModified = LastModified, ResponseStream = new MemoryStream(Bytes!, false) });
        }
        public override Task<GetObjectMetadataResponse> GetObjectMetadataAsync(GetObjectMetadataRequest request, CancellationToken token = default)
        {
            MetadataReads++;
            if (Bytes is null) throw new AmazonS3Exception("合成对象缺失") { StatusCode = HttpStatusCode.NotFound };
            var result = new GetObjectMetadataResponse { HttpStatusCode = HttpStatusCode.OK, ETag = "synthetic-etag" };
            if (attempt is not null) result.Metadata["metarill-upload-attempt"] = attempt;
            return Task.FromResult(result);
        }
        public override Task<DeleteObjectResponse> DeleteObjectAsync(DeleteObjectRequest request, CancellationToken token = default)
        {
            Delete = request;
            if (ConflictOnDelete) throw new AmazonS3Exception("合成条件冲突") { StatusCode = HttpStatusCode.PreconditionFailed };
            if (FailDelete) throw new AmazonS3Exception("合成删除失败") { StatusCode = HttpStatusCode.InternalServerError };
            DeletedKey = request.Key; Bytes = null; return Task.FromResult(new DeleteObjectResponse { HttpStatusCode = HttpStatusCode.NoContent });
        }
    }
}
