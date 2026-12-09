using System.Data.Common;
using Metarill.Core.Contracts;
using Metarill.Data;
using Metarill.Runtime.Files;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Metarill.Api.Controllers;

public sealed record FilePlanRequest(string? OriginalName,string? MimeType,long? SizeBytes,string? ConfigColumnId=null,string? FolderId=null,string? Sha256=null);
public sealed record FileListRequest(string? ConfigColumnId,string? Keyword,string? FolderId);
public sealed record ResolveFilesRequest(IReadOnlyList<string>? FileIds=null,string? PageId=null,string? RecordId=null);
public sealed record CompleteFileRequest(long FileId);
public sealed record FolderListRequest(string? ConfigColumnId,string? ParentId=null);
public sealed record CreateFolderRequest(string? Name,string? ParentId=null,string? ConfigColumnId=null);
public sealed record RenameFileRequest(string? Name);
public sealed record MoveFileRequest(long FileId,string? TargetFolderId);
public sealed record MoveFolderRequest(string? TargetParentId);

/// <summary>沿用既有文件库协议；身份、状态与存储键均由文件运行时核验。</summary>
[ApiController,Route("api/admin/sys/file-library")]
public sealed class FileLibraryController(IFileLibraryResolver resolver, ILogger<FileLibraryController>? logger = null):ControllerBase
{
    private const string LegacyPublicPrefix = "/api/files/public/";
    // 只有需要认证的动作才解析当前项目，公开内容允许在无登录身份时定位。
    private FileLibraryService Files => resolver.RequireCurrent();
    /// <summary>沿原字段访问级别及真实读取权浏览，搜索按原规则跨目录。</summary>
    [HttpPost("list")]
    public Task<R<object>> List(FileListRequest request,CancellationToken token) => ReadReceiptAsync(async () =>
        R<object>.Success(await Files.ListAccessibleAsync(request.ConfigColumnId,request.Keyword,Id(request.FolderId),token)), token);
    [HttpPost("upload-plan")]
    public Task<R<FileUploadPlan>> Plan(FilePlanRequest request,CancellationToken token) => WriteReceiptAsync(async () =>
        R<FileUploadPlan>.Success(await Files.PlanUploadAsync(new FileUploadRequest(request.OriginalName,request.MimeType,
            request.SizeBytes??0,request.ConfigColumnId,Id(request.FolderId),request.Sha256),token)), token);
    /// <summary>接收单个 multipart 文件并返回原成功回执，文件详情由完成接口返回。</summary>
    [HttpPost("local-upload/{id:long}"),RequestSizeLimit(105_906_176)]
    public Task<R<string>> Upload(long id,CancellationToken token) => WriteReceiptAsync(async () =>
    {
        if(!Request.HasFormContentType)throw new ArgumentException("请使用 multipart 文件上传。");
        var form=await Request.ReadFormAsync(token);
        if(form.Files.Count!=1||form.Files[0].Name!="file")throw new ArgumentException("仅接受一个名为 file 的上传文件。");
        await using var stream=form.Files[0].OpenReadStream();
        await Files.UploadAsync(id,stream,token);
        return R<string>.Success("上传成功");
    }, token, FileLibraryService.UploadFailureMessage);

    [HttpPost("complete")]
    public Task<R<FileDescriptor>> Complete(CompleteFileRequest request,CancellationToken token) => WriteReceiptAsync(async () =>
        R<FileDescriptor>.Success(await Files.CompleteAsync(request.FileId,token)), token);
    /// <summary>原文件库整批解析，先确定登录项目，再按请求顺序逐个核对文件读取权。</summary>
    [HttpPost("resolve")]
    public Task<R<object>> Resolve(ResolveFilesRequest request,CancellationToken token) => ReadReceiptAsync(async () =>
    {
        var files = Files;
        var fileIds = request.FileIds ?? [];
        var result = new List<FileDescriptor>(fileIds.Count);
        foreach (var value in fileIds)
        {
            var id = Id(value) ?? throw new ArgumentException("文件标识为空。");
            result.Add(await files.ResolveAsync(id, request.PageId, Id(request.RecordId), token));
        }
        return R<object>.Success(result);
    }, token);
    /// <summary>恢复原引用同步地址。只同步已保存记录的文件字段和当前项目引用。</summary>
    [HttpPost("sync-refs")]
    public Task<R<string>> SyncReferences(FileReferenceSyncRequest request, CancellationToken token) => WriteReceiptAsync(async () =>
    {
        await Files.SynchronizeReferencesAsync(request, token);
        return R<string>.Success("引用同步成功");
    }, token);
    /// <summary>公开和私有流分开核验，范围和条件请求交给框架，响应禁止 MIME 嗅探与共享缓存。</summary>
    [HttpGet("protected-content/{id:long}"),HttpHead("protected-content/{id:long}")]
    public Task<IActionResult> ProtectedContent(long id,CancellationToken token) =>
        Content(false, () => Files.OpenContentAsync(id, cancellationToken: token));
    [HttpGet("public-content/{id:long}"),HttpHead("public-content/{id:long}")]
    public Task<IActionResult> PublicContent(long id,CancellationToken token) => id <= 0
        ? Task.FromResult(EmptyContentError(StatusCodes.Status404NotFound))
        : Content(true, () => resolver.OpenPublicAsync(id, Request.Query.TryGetValue("projectId", out var project) ? project.ToString() : null, token));

    /// <summary>旧公开链接使用对象键而非 ID，读取原始地址并只解码一次。</summary>
    [HttpGet(LegacyPublicPrefix + "{**objectKey}"), HttpHead(LegacyPublicPrefix + "{**objectKey}")]
    public Task<IActionResult> LegacyPublicContent(CancellationToken token)
    {
        var rawTarget = HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        var key = LegacyObjectKey(rawTarget, Request.PathBase.ToUriComponent());
        return key is null ? Task.FromResult(EmptyContentError(StatusCodes.Status404NotFound))
            : Content(true, () => resolver.OpenLegacyPublicAsync(key, token));
    }

    /// <summary>宿主只为匹配到原公开读取动作的 GET/HEAD 略过身份中间件。</summary>
    public static bool IsLegacyPublicRequest(HttpContext context) =>
        (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) &&
        context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action &&
        action.ControllerTypeInfo.AsType() == typeof(FileLibraryController) && action.MethodInfo.Name == nameof(LegacyPublicContent);

    internal static string? LegacyObjectKey(string? rawTarget, string pathBase)
    {
        var prefix = pathBase + LegacyPublicPrefix;
        if (rawTarget is null || !rawTarget.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var encoded = rawTarget[prefix.Length..].Split('?', 2)[0];
        if (encoded.Contains("%2f", StringComparison.OrdinalIgnoreCase) || encoded.Contains("%5c", StringComparison.OrdinalIgnoreCase))
            return null;
        for (var index = encoded.IndexOf('%'); index >= 0; index = encoded.IndexOf('%', index + 3))
            if (!Uri.IsHexEncoding(encoded, index)) return null;
        var key = Uri.UnescapeDataString(encoded);
        return FileValidation.LegacyObjectProject(key) is null ? null : key;
    }

    private async Task<IActionResult> Content(bool isPublic, Func<Task<FileContentHandle>> open)
    {
        FileContentHandle handle;
        try
        {
            handle = await open();
        }
        catch (FileObjectReadException error)
        {
            return EmptyContentError(error.IsMissing ? StatusCodes.Status404NotFound : StatusCodes.Status503ServiceUnavailable);
        }
        catch (UnauthorizedAccessException) when (isPublic)
        {
            // 公开路径对缺失和不可公开的记录使用同一回应，避免从状态码探测私有文件。
            return EmptyContentError(StatusCodes.Status404NotFound);
        }
        if (IsInvalidRange(Request.Headers.Range.ToString(), handle.Length))
        {
            // 长度来自已通过权限及对象校验的文件，拒绝后不再交给 MVC 输出文件。
            await handle.Stream.DisposeAsync();
            Response.GetTypedHeaders().ContentRange = new ContentRangeHeaderValue(handle.Length);
            return EmptyContentError(StatusCodes.Status416RangeNotSatisfiable);
        }
        Response.Headers["X-Content-Type-Options"]="nosniff";
        Response.Headers.CacheControl="private, no-store";
        var inline = isPublic && CanPreviewInline(handle.ContentType);
        if (inline)
        {
            // 原文件控件直接打开公开媒体地址，保留文件名并允许浏览器预览。
            var disposition = new ContentDispositionHeaderValue("inline");
            disposition.SetHttpFileName(handle.Name);
            Response.Headers.ContentDisposition = disposition.ToString();
        }
        var response = File(handle.Stream, handle.ContentType, inline ? null : handle.Name, enableRangeProcessing: true);
        response.LastModified = handle.LastModified;
        // 同一个不可变对象改名或移动后仍可续传。历史记录缺少有效摘要时不生成内容标识。
        if (FileValidation.TryNormalizeDigest(handle.Sha256, out var digest) && digest is not null)
            response.EntityTag = new EntityTagHeaderValue($"\"{digest}\"");
        return response;
    }

    /// <summary>内容动作沿用原空正文状态，避免 MVC 为读取故障生成 JSON。</summary>
    private IActionResult EmptyContentError(int status)
    {
        Response.Headers.CacheControl = "private, no-store";
        Response.StatusCode = status;
        return new EmptyResult();
    }

    /// <summary>沿用原 V8 的 bytes 单段范围，合法区间仍交给框架截断及输出。</summary>
    private static bool IsInvalidRange(string range, long length)
    {
        if (string.IsNullOrWhiteSpace(range)) return false;
        if (length <= 0 || !range.StartsWith("bytes=", StringComparison.Ordinal) ||
            range.AsSpan("bytes=".Length).IndexOfAnyExcept("0123456789-") >= 0 ||
            !RangeHeaderValue.TryParse(range, out var parsed) || parsed.Ranges.Count != 1)
            return true;

        var item = parsed.Ranges.Single();
        return item.From is { } start ? start >= length : item.To is null or <= 0;
    }

    /// <summary>仅允许已知的浏览器预览类型内联，HTML、SVG 和其余对象继续下载。</summary>
    private static bool CanPreviewInline(string contentType) => contentType is
        "application/pdf" or "text/plain" or
        "image/jpeg" or "image/png" or "image/gif" or "image/webp" or "image/bmp" or
        "audio/mpeg" or "video/mp4" or "video/quicktime" or "video/x-msvideo" or "video/matroska";

    [HttpDelete("{id:long}")]
    public Task<R<string>> Delete(long id,CancellationToken token) => WriteReceiptAsync(async () =>
    {
        var result=await Files.DeleteAsync(id,token);
        return result.StorageRemoved?R<string>.Success("删除成功"):R<string>.Error("文件记录已失效，物理对象清理失败。");
    }, token);

    [HttpPut("{id:long}/name")]
    public Task<R<FileDescriptor>> Rename(long id,RenameFileRequest request,CancellationToken token) => WriteReceiptAsync(async () =>
        R<FileDescriptor>.Success(await Files.RenameWithResultAsync(id,request.Name,token)), token);

    [HttpPost("move")]
    public Task<R<object>> Move(MoveFileRequest request,CancellationToken token) => WriteReceiptAsync(async () =>
    {
        await Files.MoveAsync(request.FileId,Id(request.TargetFolderId),token);
        return R<object>.Success("移动成功");
    }, token);

    /// <summary>读取完整目录和计数后一次返回，保留可省略的原请求体。</summary>
    [HttpPost("folders/list")]
    public Task<R<object>> Folders([FromBody(EmptyBodyBehavior=Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)]
        FolderListRequest? request,CancellationToken token) => ReadReceiptAsync(async () =>
        R<object>.Success(await Files.ListFolderTreeAsync(request?.ConfigColumnId,token)), token);

    [HttpPost("folders")]
    public Task<R<FileFolder>> CreateFolder(CreateFolderRequest request,CancellationToken token) => WriteReceiptAsync(async () =>
        R<FileFolder>.Success(await Files.CreateLibraryFolderAsync(request.Name,Id(request.ParentId),request.ConfigColumnId,token)), token);

    [HttpPut("folders/{id:long}")]
    public Task<R<FileFolder>> RenameFolder(long id,RenameFileRequest request,CancellationToken token) => WriteReceiptAsync(async () =>
        R<FileFolder>.Success(await Files.RenameFolderWithResultAsync(id,request.Name,token)), token);

    [HttpPut("folders/{id:long}/move")]
    public Task<R<FileFolder>> MoveFolder(long id,MoveFolderRequest request,CancellationToken token) => WriteReceiptAsync(async () =>
        R<FileFolder>.Success(await Files.MoveFolderWithResultAsync(id,Id(request.TargetParentId),token)), token);

    [HttpDelete("folders/{id:long}")]
    public Task<R<string>> DeleteFolder(long id,CancellationToken token) => WriteReceiptAsync(async () =>
    {
        await Files.DeleteFolderAsync(id,token);
        return R<string>.Success("删除成功");
    }, token);

    /// <summary>原文件库读取失败时返回整批重试提示，取消及业务错误沿宿主处理。</summary>
    private async Task<R<object>> ReadReceiptAsync(Func<Task<R<object>>> read, CancellationToken token)
    {
        try { return await read(); }
        catch (DbException error) when (!token.IsCancellationRequested)
        {
            logger?.LogError(error, "文件库读取失败，追踪标识 {TraceId}", ControllerContext.HttpContext?.TraceIdentifier);
            return R<object>.Error(FileLibraryService.OperationFailureMessage);
        }
    }

    /// <summary>已确认在提交前回滚的数据库失败沿用原重试回执，异常详情只写宿主日志。</summary>
    private async Task<R<T>> WriteReceiptAsync<T>(Func<Task<R<T>>> write, CancellationToken token,
        string failureMessage = FileLibraryService.OperationFailureMessage)
    {
        try { return await write(); }
        catch (DbException error) when (!token.IsCancellationRequested && DatabaseSession.WasRolledBackBeforeCommit(error))
        {
            logger?.LogError(error, "文件库写入已回滚，追踪标识 {TraceId}", ControllerContext.HttpContext?.TraceIdentifier);
            return R<T>.Error(failureMessage);
        }
    }

    private static long? Id(string? value)=>string.IsNullOrWhiteSpace(value)?null:long.TryParse(value,out var id)&&id>0?id:throw new ArgumentException("文件或目录标识格式不正确。");
}
