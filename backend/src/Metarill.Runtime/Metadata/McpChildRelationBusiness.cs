using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

/// <summary>主子关系配置加入平台项目锁，和页面逻辑删除使用同一事务边界。</summary>
public sealed class McpChildRelationBusiness(SqlRowStore store, ConfigurationMetadataReader reader,
    HttpRuntimeAuthorization authorization, IIdGenerator ids, IEnumerable<IRecordMutationGuard> guards,
    IEnumerable<IRecordMutationObserver> observers)
{
    private const string ConfigurationPage = "1679390851298631682";
    private const string Table = "config_child";

    /// <summary>从两个实际页面取得归属和显示名，保留原工具的默认排序及打开方式。</summary>
    public Task<Dictionary<string, object?>> CreateAsync(string parentPageId, string childPageId, string? sortNo,
        int? childPageOpenType, string? projectId, CancellationToken token)
    {
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        if (!string.IsNullOrWhiteSpace(projectId) && MetadataWorkbenchRules.ParseToolId(projectId) != project)
            throw Unavailable();
        var parentId = MetadataWorkbenchRules.ParseToolId(parentPageId);
        var childId = MetadataWorkbenchRules.ParseToolId(childPageId);
        var order = 0;
        if (!string.IsNullOrWhiteSpace(sortNo) &&
            !int.TryParse(sortNo.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out order))
            throw new ArgumentException("排序号必须为整数。", nameof(sortNo));
        if (childPageOpenType is not (null or 1 or 2))
            throw new ArgumentException("子页面打开方式必须为1或2。", nameof(childPageOpenType));

        return store.Session.InTransactionAsync(async () =>
        {
            const RecordMutationOperation operation = RecordMutationOperation.Create;
            await PrepareAsync(operation, null, actor, token);
            var parent = await ReadOwnedAsync("config_page", parentId, project, token);
            var child = await ReadOwnedAsync("config_page", childId, project, token);
            var id = ids.NextId();
            var now = BusinessCalendar.Now;
            var values = new Dictionary<string, object?>
            {
                ["id"] = id,
                ["yz_project_id"] = project,
                ["parent_config_page_id"] = parentId,
                ["child_config_page_id"] = childId,
                ["parent_config_page_name"] = SqlRowStore.Text(parent, "name"),
                ["child_config_page_name"] = SqlRowStore.Text(child, "name"),
                ["sort_no"] = order,
                ["child_page_open_type"] = childPageOpenType ?? 1,
                ["insert_time"] = now,
                ["update_time"] = now,
                ["insert_manager_id"] = actor.AccountId,
                ["update_manager_id"] = actor.AccountId,
                ["insert_manager_real_name"] = actor.AccountRealName,
                ["update_manager_real_name"] = actor.AccountRealName
            };
            await ValidateAsync(operation, id, actor, new(), values, values.Keys, token);
            await store.InsertAsync(Table, values, token);
            await NotifyAsync(operation, id, actor, values, token);
            return await reader.ReadStructureWriteReceiptAsync(ConfigurationMetadataKind.Child, id, project, token);
        }, token);
    }

    /// <summary>只逻辑删除当前项目中的关系，保留两端页面和业务记录。</summary>
    public Task<long> DeleteAsync(string relationId, CancellationToken token)
    {
        var id = MetadataWorkbenchRules.ParseToolId(relationId);
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        return store.Session.InTransactionAsync(async () =>
        {
            const RecordMutationOperation operation = RecordMutationOperation.Delete;
            await PrepareAsync(operation, id, actor, token);
            var relation = await ReadOwnedAsync(Table, id, project, token);
            var patch = new Dictionary<string, object?> { ["delete_no"] = BusinessCalendar.Now };
            await ValidateAsync(operation, id, actor, relation, relation, patch.Keys, token);
            RecordWriteRejectedException.RequireOne(await store.UpdateAsync(Table, id, patch, token), operation);
            await NotifyAsync(operation, id, actor, patch, token);
            return id;
        }, token);
    }

    private async Task<Dictionary<string, object?>> ReadOwnedAsync(string table, long id, long project, CancellationToken token) =>
        (await store.ReadForUpdateAsync(table, new Dictionary<string, object?>
            { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault() ?? throw Unavailable();

    private async Task PrepareAsync(RecordMutationOperation operation, long? id, RuntimeActor actor, CancellationToken token)
    {
        var preparation = new RecordMutationPreparation(ConfigurationPage, Table, operation, actor, store.Session.CurrentTransaction!) { TargetId = id };
        foreach (var guard in guards) await guard.BeforeMutationAsync(preparation, token);
    }

    private async Task ValidateAsync(RecordMutationOperation operation, long id, RuntimeActor actor, Dictionary<string, object?> original,
        Dictionary<string, object?> current, IEnumerable<string> submitted, CancellationToken token)
    {
        var validation = new RecordMutationValidation(ConfigurationPage, Table, operation, id, actor, original, current,
            submitted.ToHashSet(StringComparer.Ordinal), store.Session.CurrentTransaction!);
        foreach (var guard in guards) await guard.BeforeWriteAsync(validation, token);
    }

    private async Task NotifyAsync(RecordMutationOperation operation, long id, RuntimeActor actor, Dictionary<string, object?> values, CancellationToken token)
    {
        var context = new RecordMutationContext(ConfigurationPage, Table, id, actor.ProjectId, values, operation == RecordMutationOperation.Delete,
            store.Session.CurrentTransaction!, operation == RecordMutationOperation.Create) { AuthorizationOperation = operation };
        foreach (var observer in observers) await observer.BeforeCommitAsync(context, token);
    }

    private static UnauthorizedAccessException Unavailable() => new("页面或关系不存在，或不属于当前项目。");
}
