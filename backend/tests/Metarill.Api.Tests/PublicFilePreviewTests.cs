using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Metarill.Api.Controllers;
using Metarill.Runtime.Files;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class PublicFilePreviewTests
{
    private static readonly byte[] Content = "文件预览测试"u8.ToArray();
    private static readonly string Digest = Convert.ToHexStringLower(SHA256.HashData(Content));
    private static readonly DateTimeOffset Modified = new(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
    private const string Url = "/api/admin/sys/file-library/public-content/17?projectId=19";

    /// <summary>公开读取无法证明文件可见时，沿原入口返回空正文 404。</summary>
    [Fact]
    public async Task Public_file_lookup_denial_returns_empty_not_found()
    {
        await using var app = CreateApplication(new PublicObject("text/plain",
            new UnauthorizedAccessException("仅用于确认拒绝原因没有出现在公开响应")));
        await app.StartAsync();
        using var client = app.GetTestClient();

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var request = new HttpRequestMessage(method, Url);
            request.Headers.Range = new RangeHeaderValue(1, 3);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Null(response.Content.Headers.ContentDisposition);
            Assert.Null(response.Content.Headers.ContentRange);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }
    }

    /// <summary>无效的数字路径也沿原公开入口返回空正文 404，不发起文件查询。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Public_file_with_nonpositive_id_returns_empty_not_found(int id)
    {
        await using var app = CreateApplication(new PublicObject("text/plain"));
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync($"/api/admin/sys/file-library/public-content/{id}?projectId=19");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>原内容流的缺失和存储故障以空响应回传，不把内部错误当成文件正文。</summary>
    [Theory]
    [InlineData(true, HttpStatusCode.NotFound)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    public async Task Public_file_read_failure_returns_the_original_empty_status(bool missing, HttpStatusCode status)
    {
        await using var app = CreateApplication(new PublicObject("text/plain",
            new FileObjectReadException(missing, new IOException("仅存储端诊断信息"))));
        await app.StartAsync();
        using var client = app.GetTestClient();

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var request = new HttpRequestMessage(method, Url);
            request.Headers.Range = new RangeHeaderValue(1, 3);
            using var response = await client.SendAsync(request);
            Assert.Equal(status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Null(response.Content.Headers.ContentDisposition);
            Assert.Null(response.Content.Headers.ContentRange);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }
    }

    /// <summary>原 V8 对无效单段、多段和空文件范围返回空正文 416，并提供当前对象长度。</summary>
    [Theory]
    [InlineData("bytes=0-1,5-6", false)]
    [InlineData("bytes=999999999999999999999999-", false)]
    [InlineData("bytes=999-", false)]
    [InlineData("bytes=5-2", false)]
    [InlineData("bytes=-0", false)]
    [InlineData("bytes=-", false)]
    [InlineData("items=0-1", false)]
    [InlineData("bytes=0-1", true)]
    public async Task Public_file_rejects_an_invalid_range_without_serving_content(string range, bool empty)
    {
        var fixture = new PublicObject("text/plain", content: empty ? [] : Content);
        await using var app = CreateApplication(fixture);
        await app.StartAsync();
        using var client = app.GetTestClient();

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var request = new HttpRequestMessage(method, Url);
            Assert.True(request.Headers.TryAddWithoutValidation("Range", range));
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
            Assert.Equal(new ContentRangeHeaderValue(empty ? 0 : Content.Length), response.Content.Headers.ContentRange);
            Assert.Null(response.Content.Headers.ContentDisposition);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
            Assert.False(Assert.IsAssignableFrom<Stream>(fixture.LastOpenedStream).CanRead);
        }
    }

    /// <summary>合法的开放结尾、后缀以及超出文件结尾的单段保留原 GET 和 HEAD 语义。</summary>
    [Theory]
    [InlineData("bytes=3-", 3, false)]
    [InlineData("bytes=-3", 3, true)]
    [InlineData("bytes=4-9999999", 4, false)]
    public async Task Public_file_preserves_legal_single_ranges(string range, int number, bool suffix)
    {
        await using var app = CreateApplication(new PublicObject("text/plain"));
        await app.StartAsync();
        using var client = app.GetTestClient();
        var start = suffix ? Content.Length - number : number;
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var request = new HttpRequestMessage(method, Url);
            Assert.True(request.Headers.TryAddWithoutValidation("Range", range));
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
            Assert.Equal(new ContentRangeHeaderValue(start, Content.Length - 1, Content.Length), response.Content.Headers.ContentRange);
            Assert.Equal(Content.Length - start, response.Content.Headers.ContentLength);
            Assert.Equal(method == HttpMethod.Head ? [] : Content[start..], await response.Content.ReadAsByteArrayAsync());
        }
    }

    /// <summary>执行原公开内容动作和实际 MVC 文件结果，核对浏览器预览、原文件名及字节范围。</summary>
    [Theory]
    [InlineData("application/pdf", true)]
    [InlineData("image/bmp", true)]
    [InlineData("text/plain", true)]
    [InlineData("audio/mpeg", true)]
    [InlineData("video/mp4", true)]
    [InlineData("application/zip", false)]
    [InlineData("text/html", false)]
    [InlineData("image/svg+xml", false)]
    public async Task Public_file_preview_preserves_inline_media_and_the_download_boundary(string contentType, bool inline)
    {
        await using var app = CreateApplication(new PublicObject(contentType));
        await app.StartAsync();
        using var client = app.GetTestClient();
        var tag = new EntityTagHeaderValue($"\"{Digest}\"");

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var request = new HttpRequestMessage(method, Url);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(inline ? "inline" : "attachment", response.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal("原附件名称", response.Content.Headers.ContentDisposition?.FileNameStar);
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal(tag, response.Headers.ETag);
            Assert.Equal(Modified, response.Content.Headers.LastModified);
            Assert.Equal(Content.Length, response.Content.Headers.ContentLength);
            Assert.Equal(method == HttpMethod.Head ? [] : Content, await response.Content.ReadAsByteArrayAsync());
        }

        using var range = new HttpRequestMessage(HttpMethod.Get, Url);
        range.Headers.Range = new RangeHeaderValue(1, 3);
        range.Headers.IfRange = new RangeConditionHeaderValue(tag);
        using var partial = await client.SendAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(new ContentRangeHeaderValue(1, 3, Content.Length), partial.Content.Headers.ContentRange);
        Assert.Equal(inline ? "inline" : "attachment", partial.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(tag, partial.Headers.ETag);
        Assert.Equal(Modified, partial.Content.Headers.LastModified);
        Assert.Equal(Content[1..4], await partial.Content.ReadAsByteArrayAsync());

        using var stale = new HttpRequestMessage(HttpMethod.Get, Url);
        stale.Headers.Range = new RangeHeaderValue(1, 3);
        stale.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue("\"previous-file\""));
        using var whole = await client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Null(whole.Content.Headers.ContentRange);
        Assert.Equal(tag, whole.Headers.ETag);
        Assert.Equal(Content, await whole.Content.ReadAsByteArrayAsync());

        // 原浏览器也可用对象时间续传。比对象时间早时必须重新下载整个文件。
        foreach (var offset in new[] { 0, -1 })
        {
            using var dateRange = new HttpRequestMessage(HttpMethod.Get, Url);
            dateRange.Headers.Range = new RangeHeaderValue(1, 3);
            dateRange.Headers.IfRange = new RangeConditionHeaderValue(Modified.AddSeconds(offset));
            using var response = await client.SendAsync(dateRange);
            Assert.Equal(offset == 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(Modified, response.Content.Headers.LastModified);
            Assert.Equal(offset == 0 ? Content[1..4] : Content, await response.Content.ReadAsByteArrayAsync());
        }
    }

    /// <summary>原对象键地址实际通过 MVC 处理匿名 GET、HEAD 和 Range，并只解码一次。</summary>
    [Fact]
    public async Task Legacy_object_url_uses_the_original_key_and_public_response_contract()
    {
        var fixture = new PublicObject("image/png");
        await using var app = CreateApplication(fixture, checkLegacyEndpoint: true);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string path = "/api/files/public/19/2026/11/05/old+name%2520.png";

        using var range = new HttpRequestMessage(HttpMethod.Get, path + "?projectId=20");
        range.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(1, 3);
        using var request = await client.SendAsync(range);
        Assert.Equal(HttpStatusCode.PartialContent, request.StatusCode);
        Assert.Equal(Content[1..4], await request.Content.ReadAsByteArrayAsync());
        Assert.Equal("19/2026/11/05/old+name%20.png", fixture.LastLegacyKey);

        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, path));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(Content.Length, head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());

        fixture.LastLegacyKey = null;
        using var encodedSeparator = await client.GetAsync("/api/files/public/19/old%2fname.png");
        Assert.Equal(HttpStatusCode.NotFound, encodedSeparator.StatusCode);
        Assert.Null(fixture.LastLegacyKey);
        var previousCalls = fixture.LegacyCalls;
        using var post = await client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.Unauthorized, post.StatusCode);
        Assert.Equal(previousCalls, fixture.LegacyCalls);
    }

    /// <summary>旧公开入口对不存在或受保护内容保留同一个空正文应答。</summary>
    [Fact]
    public async Task Legacy_object_url_returns_empty_404_for_denied_rows()
    {
        var fixture = new PublicObject("image/png", new UnauthorizedAccessException());
        await using var app = CreateApplication(fixture, checkLegacyEndpoint: true);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync("/api/files/public/19/old.png");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(1, fixture.LegacyCalls);
    }

    /// <summary>使用实际 MVC 和控制器执行公开流的 HTTP 合同。</summary>
    private static WebApplication CreateApplication(PublicObject fixture, bool checkLegacyEndpoint = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        // 旧地址依赖实际 HTTP 请求行；回环 Kestrel 提供真实 RawTarget。
        if (checkLegacyEndpoint) builder.WebHost.UseUrls("http://127.0.0.1:0");
        else builder.WebHost.UseTestServer();
        builder.Services.AddControllers().AddApplicationPart(typeof(FileLibraryController).Assembly);
        builder.Services.AddSingleton<IFileLibraryResolver>(fixture);
        var app = builder.Build();
        if (checkLegacyEndpoint)
        {
            app.UseRouting();
            app.Use(async (context, next) =>
            {
                if (FileLibraryController.IsLegacyPublicRequest(context)) await next(context);
                else context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            });
        }
        app.MapControllers();
        return app;
    }

    /// <summary>仅替代存储读取，公开动作仍须把实际文件和项目交给解析器。</summary>
    private sealed class PublicObject(string contentType, Exception? readError = null, byte[]? content = null) : IFileLibraryResolver
    {
        public Stream? LastOpenedStream { get; private set; }
        public string? LastLegacyKey { get; set; }
        public int LegacyCalls { get; private set; }

        public FileLibraryService RequireCurrent() => throw new InvalidOperationException("公开预览不能依赖登录项目。");

        public Task<FileContentHandle> OpenPublicAsync(long id, string? projectId, CancellationToken token)
        {
            Assert.Equal(17, id);
            Assert.Equal("19", projectId);
            return Open();
        }

        public Task<FileContentHandle> OpenLegacyPublicAsync(string objectKey, CancellationToken token)
        {
            LastLegacyKey = objectKey;
            LegacyCalls++;
            return Open();
        }

        private Task<FileContentHandle> Open()
        {
            if (readError is not null) throw readError;
            var bytes = content ?? Content;
            var stream = new MemoryStream(bytes);
            LastOpenedStream = stream;
            return Task.FromResult(new FileContentHandle(stream, contentType, "原附件名称", bytes.Length, bytes.Length == 0 ? "" : Digest.ToUpperInvariant())
            {
                LastModified = Modified.AddMilliseconds(429)
            });
        }
    }
}
