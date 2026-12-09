using Metarill.Core.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Files;

/// <summary>文件库使用部署侧对象存储及服务端随机键，公开与受保护读取共用真实状态检查。</summary>
public sealed partial class FileLibraryService(SqlRowStore store, FileMetadataContext registry, IIdGenerator ids, IRuntimeAuthorization authorization, FileLibraryOptions options, FileObjectStorage? objectStorage = null)
{
    /// <summary>保留原五参公开签名，旧手写宿主和反射工厂继续使用本地合同。</summary>
    public FileLibraryService(SqlRowStore store, FileMetadataContext registry, IIdGenerator ids, IRuntimeAuthorization authorization, FileLibraryOptions options)
        : this(store, registry, ids, authorization, options, null) { }

    private const string Files = "yz_file_library";
    private const string Folders = "yz_file_library_folder";
    private const string References = "yz_file_ref";
    private string Root => Path.GetFullPath(options.RootDirectory);
    internal const string UploadFailureMessage = "文件上传失败，请稍后重试";
    internal const string OperationFailureMessage = "文件操作失败，请稍后重试";

    private readonly FileObjectStorage localStorage = new(new FileLibraryOptions());
    // 旧手写构造仅兼容原本地配置；云端必须使用宿主注册的共享连接，不能静默回退本地。
    private FileObjectStorage Storage => objectStorage ?? (options.Storage.DefaultProfile == "local" && options.Storage.S3Profiles.Count == 0 ? localStorage : throw new InvalidOperationException("宿主尚未注册云文件存储。"));

    /// <summary>创建待上传记录，供应商、对象键和访问级别均由服务端决定。</summary>
    public Task<FileUploadPlan> PlanUploadAsync(FileUploadRequest request, CancellationToken cancellationToken = default) => PlanUploadCoreAsync(request, false, cancellationToken);

    /// <summary>仅服务端旧上传兼容入口可指定公开导入，普通计划仍由元数据决定访问模式。</summary>
    private Task<FileUploadPlan> PlanUploadCoreAsync(FileUploadRequest request, bool legacyPublic, CancellationToken cancellationToken) => store.Session.InTransactionAsync(async () =>
    {
        var actor = authorization.RequireActor();
        var originalName = FileValidation.RequireName(request.OriginalName);
        var column = ResolveUploadColumn(request.ConfigColumnId, actor);
        var policy = FileValidation.Policy(column, options, applyDefaultFieldLimit: true);
        if (legacyPublic) policy = policy with { AccessMode = "PUBLIC" };
        if (request.SizeBytes < 0 || request.SizeBytes > policy.MaximumBytes) throw new BusinessRuleException("文件大小超过字段限制");
        if (!policy.Extensions.Contains(Path.GetExtension(originalName))) throw new BusinessRuleException("文件后缀不在字段允许范围内");
        var sha256 = FileValidation.RequestDigest(request.Sha256);
        if (request.FolderId is { } folder) RequireProject(await RequiredAsync(Folders, folder, true, cancellationToken), actor);
        var key = Storage.CreateKey(allowDirect: !legacyPublic);
        var contentType = FileValidation.ContentType(originalName);
        var id = ids.NextId();
        var now = BusinessCalendar.Now;
        var expires = FileUploadLifetime.NewDeadline(DateTimeOffset.UtcNow);
        var directPlan = await Storage.TryPlanDirectAsync(key, contentType, request.SizeBytes, new DateTimeOffset(expires));
        await InsertFileLibraryRowAsync(store, Files, new Dictionary<string, object?>
        {
            ["id"] = id, ["name"] = originalName, ["content_type"] = contentType,
            ["size"] = request.SizeBytes, ["storage_key"] = key, ["access_mode"] = policy.AccessMode,
            ["status"] = "planned", ["owner_id"] = actor.AccountId, ["folder_id"] = request.FolderId, ["yz_project_id"] = Project(actor),
            [FileUploadLifetime.DeadlineColumn] = expires,
            ["sha256"] = sha256, ["insert_time"] = now, ["insert_manager_id"] = actor.AccountId
        }, cancellationToken);
        return new FileUploadPlan(id, directPlan ?? new LocalUploadPlan(FileObjectStorage.ProviderCode(key), "SERVER_MULTIPART", $"/admin/sys/file-library/local-upload/{id}",
            new Dictionary<string, string>(), new Dictionary<string, string>(), new DateTimeOffset(expires)));
    }, cancellationToken);

    /// <summary>持有文件记录锁完成有界流写入和摘要核验，上传后为私有草稿，显式完成后才可绑定或公开。</summary>
    public Task<FileDescriptor> UploadAsync(long id, Stream body, CancellationToken cancellationToken = default)
        => UploadCoreAsync(id, body, cleanOnRollback: false, cancellationToken);

    /// <summary>仅单步上传会回滚计划本身。普通分步上传保留对象供同一计划重试。</summary>
    private async Task<FileDescriptor> UploadCoreAsync(long id, Stream body, bool cleanOnRollback, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? temporary = null;
        try
        {
            return await store.Session.InTransactionAsync(async () =>
            {
                var actor = authorization.RequireActor();
                var row = await RequiredAsync(Files, id, true, cancellationToken); RequireOwner(row, actor);
                if (SqlRowStore.Text(row, "status") != "planned") throw new BusinessRuleException("文件状态不允许重新上传。");
                FileUploadLifetime.RequireActive(row, DateTimeOffset.UtcNow);
                EnsureRoot();
                var key = SqlRowStore.Text(row, "storage_key");
                if (FileObjectStorage.IsDirectUpload(key)) throw new BusinessRuleException("当前文件须通过已签发的直传表单上传。");
                Storage.ValidateKey(key, Root);
                var destination = FileValidation.StoragePath(Root, FileObjectStorage.ProviderCode(key) == "local" ? key : Guid.NewGuid().ToString("N") + ".blob");
                temporary = destination + ".part." + Guid.NewGuid().ToString("N");
                var expected = SqlRowStore.Id(row, "size");
                RequireFileWrite(await store.UpdateAsync(Files, id,
                    new Dictionary<string, object?> { ["status"] = "uploading" }, cancellationToken), UploadFailureMessage);
                long actual = 0;
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var buffer = new byte[65536];
                    while (true)
                    {
                        var read = await body.ReadAsync(buffer, cancellationToken);
                        if (read == 0) break;
                        actual += read;
                        if (actual > expected || actual > options.MaxFileBytes) throw new BusinessRuleException("实际文件大小与上传计划不一致");
                        digest.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                    await output.FlushAsync(cancellationToken);
                }
                if (actual != expected) throw new BusinessRuleException("实际文件大小与上传计划不一致");
                var hash = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
                var requestedHash = SqlRowStore.Text(row, "sha256");
                if (requestedHash.Length > 0 && !string.Equals(requestedHash, hash, StringComparison.OrdinalIgnoreCase)) throw new BusinessRuleException("上传内容摘要与计划不一致。");
                // 数据库提交结果不明时保留随机对象供完成或重试核验，不能删除可能已提交的文件。
                await Storage.CommitWithOwnershipAsync(key, temporary, Root, actual, hash, cancellationToken,
                    cleanOnRollback ? store.Session.AfterConfirmedRollback : null);
                RequireFileWrite(await store.UpdateAsync(Files, id,
                    new Dictionary<string, object?> { ["status"] = "uploaded", ["sha256"] = hash, ["update_time"] = BusinessCalendar.Now },
                    cancellationToken), UploadFailureMessage);
                row["status"] = "uploaded"; row["sha256"] = hash;
                return Describe(row);
            }, cancellationToken);
        }
        finally { if (temporary is not null) TryDelete(temporary); }
    }

    /// <summary>再次核对真实对象大小及摘要后发布 ready；重复完成是安全幂等操作。</summary>
    public Task<FileDescriptor> CompleteAsync(long id, CancellationToken cancellationToken = default) => store.Session.InTransactionAsync(async () =>
    {
        var actor = authorization.RequireActor();
        var row = await RequiredAsync(Files, id, true, cancellationToken); RequireOwner(row, actor);
        var status = SqlRowStore.Text(row, "status");
        var key = SqlRowStore.Text(row, "storage_key");
        if (status == "planned" && FileObjectStorage.IsDirectUpload(key))
        {
            // 数据库回执未知时保留不可覆盖的正式对象，同一计划重试先核验实际封存结果。
            FileUploadLifetime.RequireActive(row, DateTimeOffset.UtcNow);
            var digest = await Storage.CompleteDirectAsync(key, Root, SqlRowStore.Id(row, "size"),
                SqlRowStore.Text(row, "content_type"), SqlRowStore.Text(row, "sha256"), cancellationToken);
            RequireFileWrite(await store.UpdateAsync(Files, id, new Dictionary<string, object?>
                { ["status"] = "ready", ["sha256"] = digest, ["update_time"] = BusinessCalendar.Now }, cancellationToken), OperationFailureMessage);
            row["status"] = "ready"; row["sha256"] = digest;
            return Describe(row);
        }
        if (status is not ("uploaded" or "ready")) throw new BusinessRuleException("文件尚未上传完成");
        await using var content = await Storage.OpenAsync(SqlRowStore.Text(row, "storage_key"), Root, SqlRowStore.Id(row, "size"), SqlRowStore.Text(row, "sha256"), cancellationToken);
        if (content.Length != SqlRowStore.Id(row, "size")) throw new InvalidOperationException("已上传对象大小异常。");
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(content, cancellationToken)).ToLowerInvariant();
        if (!string.Equals(hash, SqlRowStore.Text(row, "sha256"), StringComparison.Ordinal)) throw new InvalidOperationException("已上传对象摘要异常。");
        var affected = await store.UpdateAsync(Files, id,
            new Dictionary<string, object?> { ["status"] = "ready", ["update_time"] = BusinessCalendar.Now }, cancellationToken);
        // 同一时间精度内重复确认可能没有任何变更。首次发布必须实际写入 ready。
        RequireFileWrite(affected, OperationFailureMessage, unchanged: status == "ready");
        row["status"] = "ready";
        return Describe(row);
    }, cancellationToken);

    /// <summary>受保护文件按草稿/就绪状态核对当前身份及真实引用；客户端标识不授予权限。</summary>
    public async Task<FileDescriptor> ResolveAsync(long id, string? pageId = null, long? recordId = null, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireActor(); var row = await RequiredAsync(Files, id, false, cancellationToken);
        await RequireReadableAsync(row, actor, cancellationToken); return Describe(row, allowProtectedDraft: true);
    }

    /// <summary>返回可寻址流供 ASP.NET Core 启用 Range；云端只从固定私有配置读取，不接受客户端远端地址。</summary>
    public async Task<FileContentHandle> OpenContentAsync(long id, bool publicOnly = false, string? pageId = null, long? recordId = null, CancellationToken cancellationToken = default, string? expectedProjectId = null)
    {
        var row = await RequiredAsync(Files, id, false, cancellationToken);
        if (publicOnly)
        {
            if (SqlRowStore.Text(row, "status") != "ready" || SqlRowStore.Text(row, "access_mode") != "PUBLIC"
                || expectedProjectId is not null && SqlRowStore.Text(row, "yz_project_id") != expectedProjectId) throw new UnauthorizedAccessException("文件不存在或不可公开访问。");
        }
        else await RequireReadableAsync(row, authorization.RequireActor(), cancellationToken);
        return await OpenStoredContentAsync(row, cancellationToken);
    }

    /// <summary>原公开键读取迁移后的文件，仅使用当前位置且同键私有或失效记录会否决公开读取。</summary>
    public async Task<FileContentHandle> OpenLegacyPublicContentAsync(string objectKey, string project, CancellationToken token)
    {
        if (FileValidation.LegacyObjectProject(objectKey) != project) throw new UnauthorizedAccessException("公开文件不存在。");
        var rows = await store.ReadLegacyPublicFileCandidatesAsync(objectKey, token);
        return await OpenStoredContentAsync(SelectLegacyPublicRow(rows, objectKey, project), token);
    }

    /// <summary>按原同键否决规则选择文件。多个已迁移副本必须具有相同旧定位和实际正文摘要。</summary>
    internal static IReadOnlyDictionary<string, object?> SelectLegacyPublicRow(
        IReadOnlyList<Dictionary<string, object?>> rows, string objectKey, string project)
    {
        Dictionary<string, object?>? selected = null;
        JsonElement selectedAttributes = default;
        string? selectedHash = null;
        foreach (var row in rows)
        {
            var provider = SqlRowStore.Text(row, "provider_code");
            if (SqlRowStore.Text(row, "yz_project_id") != project || row.GetValueOrDefault("delete_no") is not null ||
                SqlRowStore.Text(row, "status") != "ready" || SqlRowStore.Text(row, "access_mode") != "PUBLIC" ||
                SqlRowStore.Text(row, "object_key") != objectKey || string.IsNullOrEmpty(SqlRowStore.Text(row, "storage_key")) ||
                provider is not ("local" or "s3" or "aliyun-oss") ||
                !FileValidation.TryReadLegacyLocator(SqlRowStore.Text(row, "storage_locator_json"), provider, "PUBLIC", objectKey, out var attributes) ||
                !FileValidation.TryNormalizeDigest(SqlRowStore.Text(row, "sha256"), out var digest) || digest is null)
                throw new UnauthorizedAccessException("公开文件不存在。");
            if (selected is not null)
            {
                var sameAttributes = selectedAttributes.ValueKind != JsonValueKind.Object && attributes.ValueKind != JsonValueKind.Object ||
                    selectedAttributes.ValueKind == attributes.ValueKind && JsonElement.DeepEquals(selectedAttributes, attributes);
                if (SqlRowStore.Text(selected, "provider_code") != provider || !sameAttributes || selectedHash != digest ||
                    SqlRowStore.Id(selected, "size") != SqlRowStore.Id(row, "size"))
                    throw new UnauthorizedAccessException("公开文件不存在。");
            }
            else
            {
                selected = row;
                selectedHash = digest;
                selectedAttributes = attributes;
            }
        }
        return selected ?? throw new UnauthorizedAccessException("公开文件不存在。");
    }

    private async Task<FileContentHandle> OpenStoredContentAsync(IReadOnlyDictionary<string, object?> row, CancellationToken cancellationToken)
    {
        var (stream, lastModified) = await Storage.OpenWithMetadataAsync(SqlRowStore.Text(row, "storage_key"), Root,
            SqlRowStore.Id(row, "size"), SqlRowStore.Text(row, "sha256"), cancellationToken);
        if (stream.Length != SqlRowStore.Id(row, "size")) { await stream.DisposeAsync(); throw new InvalidOperationException("文件对象大小异常。"); }
        var contentType = SqlRowStore.Text(row, "content_type");
        return new FileContentHandle(stream, string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
            SqlRowStore.Text(row, "name"), stream.Length, SqlRowStore.Text(row, "sha256")) { LastModified = lastModified };
    }

    /// <summary>删除前锁定文件并确认无有效引用；数据库先失效，磁盘清理失败明确返回。</summary>
    public async Task<FileDeleteResult> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        // 对象无法随外层业务事务回滚。只有本入口能确认数据库提交后，才可删除对象。
        if (store.Session.CurrentTransaction is not null)
            throw new InvalidOperationException("文件对象删除必须在业务事务提交后单独执行。");

        var key = await store.Session.InTransactionAsync(async () =>
        {
            var actor = authorization.RequireActor();
            var row = await store.ReadFileForDeletionAsync(id, cancellationToken)
                ?? throw new UnauthorizedAccessException("文件或目录不存在或不可访问。");
            RequireDeleteOwner(row, actor);
            var isDeleted = row["delete_no"] is not null;
            if (isDeleted && SqlRowStore.Text(row, "status") != "deleted")
                throw new UnauthorizedAccessException("文件或目录不存在或不可访问。");
            if ((await store.ReadForUpdateAsync(References, new Dictionary<string, object?> { ["file_id"] = id }, cancellationToken)).Count > 0)
                throw new BusinessRuleException("文件仍被业务记录引用，不能删除。");
            var storageKey = SqlRowStore.Text(row, "storage_key");
            Storage.ValidateKey(storageKey, Root);
            // 先确认墓碑实际写入，再在事务提交后清理对象。已提交的墓碑可继续重试清理。
            if (!isDeleted)
                RequireFileWrite(await store.UpdateAsync(Files, id,
                    new Dictionary<string, object?> { ["status"] = "deleted", ["delete_no"] = BusinessCalendar.Now }, cancellationToken),
                    OperationFailureMessage);
            return storageKey;
        }, cancellationToken);
        return new FileDeleteResult(id, await Storage.DeleteAsync(key, Root, cancellationToken));
    }

    /// <summary>实际变更必须命中唯一记录，只有锁读已确认原值相同才允许零行。</summary>
    private static void RequireFileWrite(int affected, string failureMessage, bool unchanged = false)
    {
        if (affected == 1 || affected == 0 && unchanged) return;
        if (affected == 0) throw new BusinessRuleException(failureMessage);
        throw new InvalidOperationException($"文件或目录变更预期写入一行，实际影响 {affected} 行。");
    }

    /// <summary>文件库新增被明确拒绝时沿用原重试提示。异常继续退出事务，让业务记录和引用一并回滚。</summary>
    internal static async Task InsertFileLibraryRowAsync(SqlRowStore store, string table,
        IReadOnlyDictionary<string, object?> values, CancellationToken token)
    {
        try
        {
            await store.InsertAsync(table, values, token);
        }
        catch (RecordWriteRejectedException error) when (error.Operation == RecordMutationOperation.Create)
        {
            throw new BusinessRuleException(OperationFailureMessage);
        }
    }

    /// <summary>Service兼容入口也按真实读取过滤；原HTTP入口另复核控件访问级别。</summary>
    public Task<IReadOnlyList<FileDescriptor>> ListAsync(long? folderId = null, CancellationToken cancellationToken = default)
        => ListVisibleCoreAsync(null,null,folderId,false,cancellationToken);

    /// <summary>创建目录时锁定父目录，防止与父目录删除发生竞态。</summary>
    public Task<FileFolder> CreateFolderAsync(string? name, long? parentId = null, CancellationToken cancellationToken = default) => store.Session.InTransactionAsync(async () =>
    {
        var actor = authorization.RequireActor(); name=DisplayName(name,"文件夹",100);
        await LockFolderScopeAsync(actor,cancellationToken);
        if (parentId is { } parent) RequireProject(await RequiredAsync(Folders, parent, true, cancellationToken), actor);
        await RequireSiblingNameAsync(actor,parentId,name,null,cancellationToken);
        var id = ids.NextId();
        await InsertFileLibraryRowAsync(store, Folders, new Dictionary<string, object?> { ["id"] = id, ["name"] = name, ["parent_folder_id"] = parentId, ["owner_id"] = actor.AccountId, ["yz_project_id"] = Project(actor), ["insert_time"] = BusinessCalendar.Now }, cancellationToken);
        return new FileFolder(id, name, parentId);
    }, cancellationToken);

    /// <summary>缺省返回完整项目共享树；显式父ID仅作为Service调用的展示筛选，不授予权限。</summary>
    public async Task<IReadOnlyList<FileFolder>> ListFoldersAsync(long? parentId = null, CancellationToken cancellationToken = default)
    {
        var tree=await ListFolderTreeAsync(null,cancellationToken);
        return parentId is null?tree:tree.Where(folder=>folder.ParentFolderId==parentId).ToArray();
    }

    /// <summary>首期只删除空目录，不提供隐式递归删除。</summary>
    public async Task DeleteFolderAsync(long id, CancellationToken cancellationToken = default) => await store.Session.InTransactionAsync(async () =>
    {
        var actor = authorization.RequireActor();await LockFolderScopeAsync(actor,cancellationToken);RequireProject(await RequiredAsync(Folders, id, true, cancellationToken), actor);
        if ((await store.ReadForUpdateAsync(Folders, new Dictionary<string, object?> { ["parent_folder_id"] = id,["yz_project_id"]=Project(actor) }, cancellationToken)).Count > 0)
            throw new BusinessRuleException("文件夹下存在子文件夹，不能删除");
        if ((await store.ReadForUpdateAsync(Files, new Dictionary<string, object?> { ["folder_id"] = id,["yz_project_id"]=Project(actor) }, cancellationToken)).Any(row=>SqlRowStore.Text(row,"status")!="deleted"))
            throw new BusinessRuleException("文件夹下存在文件，不能删除");
        RequireFileWrite(await store.UpdateAsync(Folders, id,
            new Dictionary<string, object?> { ["delete_no"] = BusinessCalendar.Now }, cancellationToken), OperationFailureMessage);
        return true;
    }, cancellationToken);

    /// <summary>按原读取权修改展示名，存储键、已验证MIME、内容及历史引用均不改变。</summary>
    public Task RenameAsync(long id,string? name,CancellationToken token=default)=>store.Session.InTransactionAsync(async()=>
    {
        name = DisplayName(name, "文件", 255);
        var actor = authorization.RequireActor();
        var row = await RequiredAsync(Files, id, true, token);
        await RequireReadableAsync(row, actor, token);
        var affected = await store.UpdateAsync(Files, id,
            new Dictionary<string, object?> { ["name"] = name, ["update_time"] = BusinessCalendar.Now }, token);
        RequireFileWrite(affected, OperationFailureMessage, unchanged: SqlRowStore.Text(row, "name") == name);
        return true;
    },token);

    /// <summary>移动文件先锁定目标目录，和空目录删除共用同一行锁。</summary>
    public Task MoveAsync(long id,long? targetFolderId,CancellationToken token=default)=>store.Session.InTransactionAsync(async()=>
    {
        var actor = authorization.RequireActor();
        if (targetFolderId is { } folder) RequireProject(await RequiredAsync(Folders, folder, true, token), actor);
        var row = await RequiredAsync(Files, id, true, token);
        await RequireReadableAsync(row, actor, token);
        var affected = await store.UpdateAsync(Files, id,
            new Dictionary<string, object?> { ["folder_id"] = targetFolderId, ["update_time"] = BusinessCalendar.Now }, token);
        RequireFileWrite(affected, OperationFailureMessage, unchanged: NullableId(row, "folder_id") == targetFolderId);
        return true;
    },token);

    /// <summary>目录更名只修改显示字段，保留原有项目及所有者。</summary>
    public Task RenameFolderAsync(long id,string? name,CancellationToken token=default)=>store.Session.InTransactionAsync(async()=>
    {
        name = DisplayName(name, "文件夹", 100);
        var actor = authorization.RequireActor();
        await LockFolderScopeAsync(actor, token);
        var row = await RequiredAsync(Folders, id, true, token);
        RequireProject(row, actor);
        await RequireSiblingNameAsync(actor, NullableId(row, "parent_folder_id"), name, id, token);
        var affected = await store.UpdateAsync(Folders, id, new Dictionary<string, object?> { ["name"] = name }, token);
        RequireFileWrite(affected, OperationFailureMessage, unchanged: SqlRowStore.Text(row, "name") == name);
        return true;
    },token);

    /// <summary>项目共享目录移动按固定范围锁检查父链及同级重名；跨项目或循环始终拒绝。</summary>
    public Task MoveFolderAsync(long id,long? parentId,CancellationToken token=default)=>store.Session.InTransactionAsync(async()=>
    {
        var actor=authorization.RequireActor();
        await LockFolderScopeAsync(actor,token);
        var source=await RequiredAsync(Folders,id,true,token);RequireProject(source,actor);
        if(parentId==id)throw new BusinessRuleException("不能移动到自身下");
        if(parentId==NullableId(source,"parent_folder_id"))return true;
        var seen=new HashSet<long>();var current=parentId;
        while(current is{} parent)
        {
            if(parent==id)throw new BusinessRuleException("不能移动到自己的子文件夹下");
            if(!seen.Add(parent))throw new BusinessRuleException("目标文件夹层级异常");
            var ancestor=await RequiredAsync(Folders,parent,true,token);RequireProject(ancestor,actor);current=NullableId(ancestor,"parent_folder_id");
        }
        await RequireSiblingNameAsync(actor,parentId,SqlRowStore.Text(source,"name"),id,token);
        RequireFileWrite(await store.UpdateAsync(Folders, id,
            new Dictionary<string, object?> { ["parent_folder_id"] = parentId }, token), OperationFailureMessage);
        return true;
    },token);

    /// <summary>按固定顺序锁定当前项目目录；仅依赖文件基础表，跨连接移动仍不能产生环。</summary>
    private async Task LockFolderScopeAsync(RuntimeActor actor, CancellationToken token)
    {
        var transaction=store.Session.CurrentTransaction ?? throw new InvalidOperationException("目录范围锁必须加入当前事务。");
        var provider=store.Session.Provider;
        await using var command=provider.CreateCommand(transaction.Connection!); command.Transaction=transaction;
        var parameter=command.CreateParameter(); parameter.ParameterName="folder_project"; parameter.Value=Project(actor); command.Parameters.Add(parameter);
        var query="SELECT "+provider.QuoteIdentifier("id")+" FROM "+provider.QuoteIdentifier(Folders)
            +" WHERE "+provider.QuoteIdentifier("yz_project_id")+"="+provider.ParameterPlaceholder(parameter.ParameterName)
            +" AND "+provider.QuoteIdentifier("delete_no")+" IS NULL ORDER BY "+provider.QuoteIdentifier("id");
        command.CommandText=provider.BuildSelectForUpdate(query);
        await using var reader=await command.ExecuteReaderAsync(token);
        while(await reader.ReadAsync(token)) { /* 读取完整结果，所有目录行锁持有至事务结束。 */ }
    }

    /// <summary>上传控件必须来自当前项目可编辑页面，不能用其他项目列配置改变访问级别。</summary>
    private ColumnMetadata? ResolveUploadColumn(string? id, RuntimeActor actor)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        foreach (var catalog in registry.Catalogs.Where(c => c.YzProjectId == actor.ProjectId))
        {
            var column = catalog.ConfigColumns.SingleOrDefault(c => c.Id == id && c.ControlKind.Equals("FileLibrary", StringComparison.OrdinalIgnoreCase));
            if (column is null) continue;
            var table=catalog.ConfigTables.Single(candidate=>candidate.Id==column.ConfigTableId);
            if (table.IsView == 1) continue;
            if(table.IsFunctionTable==1)
            {
                if(registry.FunctionFileField(catalog,table,id) is {} form&&
                    form.Pages.Any(binding=>binding.Writable&&CanUseFilePage(binding.Page,"update")))return form.Column;
                continue;
            }
            foreach (var field in catalog.ConfigPageColumns.Where(f => f.ConfigColumnId == id && f.IsWritableInEdit()))
            {
                var page = catalog.ConfigPages.Single(p => p.Id == field.ConfigPageId);
                if (page.ConfigTableId != column.ConfigTableId) throw new UnauthorizedAccessException("文件字段与页面所属表不一致。");
                foreach (var operation in new[] { "create", "update" }.Where(op => op == "create" ? page.IsNew == 1 : Metarill.Core.Metadata.PageUpdatePolicy.CanUpdate(page)))
                {
                    if(CanUseFilePage(page,operation))return column;
                }
            }
        }
        throw new UnauthorizedAccessException("没有该文件控件的编辑权限。");
    }

    /// <summary>只捕获明确拒权，认证存储故障保持原错误。</summary>
    private bool CanUseFilePage(PageMetadata page,string operation)
    {
        try{authorization.RequirePagePermission(page.Id,operation);return true;}
        catch(Exception denied)when(denied is UnauthorizedAccessException or System.Security.SecurityException){return false;}
    }

    /// <summary>白名单基础设施查询可显式加入当前事务锁。</summary>
    private async Task<Dictionary<string, object?>> RequiredAsync(string table, long id, bool locked, CancellationToken token)
    {
        if (id <= 0) throw new InvalidOperationException("文件或目录标识无效。");
        var filter = new Dictionary<string, object?> { ["id"] = id };
        var rows = locked ? await store.ReadForUpdateAsync(table, filter, token) : await store.ReadAsync(table, filter, token);
        return rows.SingleOrDefault() ?? throw new UnauthorizedAccessException("文件或目录不存在或不可访问。");
    }

    /// <summary>上传/完成只认实际上传者及当前项目，超级读取身份不能代替别人的上传所有权。</summary>
    private static void RequireOwner(IReadOnlyDictionary<string, object?> row, RuntimeActor actor)
    {
        if (SqlRowStore.Text(row, "yz_project_id") != actor.ProjectId || SqlRowStore.Id(row, "owner_id") != actor.AccountId)
            throw new UnauthorizedAccessException("文件或目录不存在或不可访问。");
    }
    /// <summary>已上传草稿仅上传者或当前超级身份可读；就绪保护文件按真实业务引用读取，所有权不作为永久授权。</summary>
    private async Task RequireReadableAsync(IReadOnlyDictionary<string, object?> row, RuntimeActor actor, CancellationToken token)
    {
        var status=SqlRowStore.Text(row,"status");var mode=SqlRowStore.Text(row,"access_mode");
        if(SqlRowStore.Text(row,"yz_project_id")!=actor.ProjectId||status is not ("uploaded" or "ready")||mode is not ("PUBLIC" or "PROTECTED"))throw new AuthenticatedFileReadDeniedException("文件不存在或不可访问。");
        if(mode=="PUBLIC")
        {
            if(status=="ready")return;
            throw new AuthenticatedFileReadDeniedException("公开文件尚未完成上传。");
        }
        if(actor.IsAdministrator||authorization.IsCurrentRealmSuper())return;
        if(status=="uploaded")
        {
            if(SqlRowStore.Id(row,"owner_id")==actor.AccountId)return;
            throw new AuthenticatedFileReadDeniedException("没有该文件草稿的读取权限。");
        }
        if(await FileReferenceReadAuthorization.CanReadAsync(store,registry,authorization,SqlRowStore.Id(row),actor,token))return;
        throw new AuthenticatedFileReadDeniedException("没有当前文件的业务记录读取权限。");
    }
    /// <summary>返回固定本地路由，不把存储键、物理路径或客户端 URL 暴露给前端。</summary>
    private FileDescriptor Describe(IReadOnlyDictionary<string, object?> row, bool allowProtectedDraft = false)
    {
        var id = SqlRowStore.Id(row); var ready = SqlRowStore.Text(row, "status") == "ready"; var isPublic = SqlRowStore.Text(row, "access_mode") == "PUBLIC";
        var url = ready || allowProtectedDraft && !isPublic && SqlRowStore.Text(row,"status")=="uploaded" ? $"/admin/sys/file-library/{(isPublic ? "public-content" : "protected-content")}/{id}" : null;
        if (ready && isPublic && options.PublicContentProjectId is { } project)
        {
            // 提示只标识宿主已发布的项目；公开读取仍按真实行重新检查归属与状态。
            if (!long.TryParse(project, NumberStyles.None, CultureInfo.InvariantCulture, out var projectId) || projectId <= 0
                || projectId.ToString(CultureInfo.InvariantCulture) != project) throw new InvalidOperationException("公开文件项目路由配置无效。");
            url += "?projectId=" + project;
        }
        return new(id, SqlRowStore.Text(row, "name"), SqlRowStore.Text(row, "content_type"), SqlRowStore.Id(row, "size"), SqlRowStore.Text(row, "access_mode"), SqlRowStore.Text(row, "status"), url, isPublic ? "REDIRECT_URL" : "LOCAL_STREAM", NullableId(row, "folder_id"), SqlRowStore.Text(row, "sha256"));
    }
    /// <summary>只创建可信根目录，拒绝根目录自身为符号链接。</summary>
    private void EnsureRoot()
    {
        FileValidation.RequireStorageRoot(Root);
        Directory.CreateDirectory(Root);
        FileValidation.RequireStorageRoot(Root);
    }
    /// <summary>物理删除失败不恢复已经失效的数据库记录，留待维护清理。</summary>
    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    /// <summary>数据库项目字段采用 bigint，HTTP 层仍使用字符串。</summary>
    private static long Project(RuntimeActor actor) => long.Parse(actor.ProjectId, CultureInfo.InvariantCulture);
    /// <summary>读取可空关联键，不把空值转换成零标识。</summary>
    private static long? NullableId(IReadOnlyDictionary<string, object?> row, string field) => row.GetValueOrDefault(field) is null ? null : SqlRowStore.Id(row, field);
}
