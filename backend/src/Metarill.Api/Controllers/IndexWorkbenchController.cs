using System.Data.Common;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Data;
using Metarill.Runtime.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;

namespace Metarill.Api.Controllers;

public sealed record IndexDeleteRequest(JsonElement IndexId);

/// <summary>索引聚合接口保留原UI形状；保存配置不代表物理数据库已经同步。</summary>
[ApiController]
[Route("api/admin/custom/config_table")]
public sealed class IndexWorkbenchController(IndexWorkbenchBusiness business, ILogger<IndexWorkbenchController> logger) : ControllerBase
{
    /// <summary>快照同时在detail和map携带版本，不改变原有索引编辑交互。</summary>
    [HttpPost("index_config")]
    public async Task<R<IndexWorkbenchSnapshot>> Snapshot(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? request,
        CancellationToken cancellationToken)
    {
        try
        {
            return Envelope(await business.SnapshotAsync(request.GetValueOrDefault(), cancellationToken, reportMissingRecords: true));
        }
        catch (DbException error) when (!cancellationToken.IsCancellationRequested)
        {
            return StorageFailure<IndexWorkbenchSnapshot>(error, "读取");
        }
    }
    /// <summary>请求头或payload必须携带读取版本，冲突保留旧草稿并要求刷新。</summary>
    [HttpPost("save_indexes")]
    public async Task<R<IndexWorkbenchSnapshot>> Save(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? request,
        [FromHeader(Name = "X-Metarill-Metadata-Revision")] string? revision,
        CancellationToken cancellationToken)
    {
        try
        {
            return Envelope(await business.SaveAsync(request.GetValueOrDefault(), revision, cancellationToken, reportMissingRecords: true));
        }
        catch (MetadataRevisionConflictException exception)
        {
            return R<IndexWorkbenchSnapshot>.Error(exception.Message, 409);
        }
        catch (RecordWriteRejectedException exception) when (exception.Operation == RecordMutationOperation.Update)
        {
            return R<IndexWorkbenchSnapshot>.Error("索引配置未完整写入，请重新读取后重试。", 409);
        }
        catch (DbException error) when (!cancellationToken.IsCancellationRequested && DatabaseSession.WasRolledBackBeforeCommit(error))
        {
            return StorageFailure<IndexWorkbenchSnapshot>(error, "保存");
        }
    }

    /// <summary>沿用原单项索引删除地址，聚合业务只注销指定索引的配置和从属字段。</summary>
    [HttpPost("delete_index")]
    public async Task<R<object?>> Delete([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] IndexDeleteRequest? request,
        CancellationToken cancellationToken)
    {
        var indexId = request?.IndexId.ToString();
        try
        {
            await business.DeleteIndexAsync(indexId, cancellationToken, reportMissingRecords: true);
            return R<object?>.Success();
        }
        catch (RecordWriteRejectedException exception) when (exception.Operation == RecordMutationOperation.Delete)
        {
            // 聚合事务已回滚，原网页按已校验的目标索引展示删除失败。
            return R<object?>.Error($"索引配置删除失败：{indexId}");
        }
        catch (DbException error) when (!cancellationToken.IsCancellationRequested && DatabaseSession.WasRolledBackBeforeCommit(error))
        {
            return StorageFailure<object?>(error, "删除");
        }
    }

    /// <summary>业务事务退出后，只向页面返回固定重试提示，驱动诊断留在宿主日志。</summary>
    private R<T> StorageFailure<T>(DbException error, string action)
    {
        logger.LogError(error, "索引配置{Action}失败，追踪标识 {TraceId}", action, HttpContext.TraceIdentifier);
        return R<T>.Error($"索引配置{action}失败，请稍后重试");
    }

    /// <summary>map兼容既有工作台的版本读取方式。</summary>
    private static R<IndexWorkbenchSnapshot> Envelope(IndexWorkbenchSnapshot snapshot)
    { var response = R<IndexWorkbenchSnapshot>.Success(snapshot); response.Map["revision"] = snapshot.Revision; return response; }
}
