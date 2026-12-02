using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

/// <summary>按原 MCP 参数写入页面字段覆盖，复用平台的当前项目锁、候选保护和布局规则。</summary>
public sealed class McpPageColumnConfigurationBusiness(SqlRowStore store, HttpRuntimeAuthorization authorization, IIdGenerator ids,
    IEnumerable<IRecordMutationGuard> guards, IEnumerable<IRecordMutationObserver> observers)
{
    private const string Page = "6218036784398336";
    private const string Table = "config_page_column";
    private static readonly string[] ScopeKeys = ["yz_project_id", "config_page_id", "config_column_id", "is_in_grid", "is_in_edit", "control_detail"];
    private static readonly HashSet<string> TextOptions = ["width", "defaultValue", "matchType", "controlDetail", "initValue",
        "queryDefaultValue", "defaultSaveValue", "combineCell", "hint", "developerRemarks", "description", "detailGroupKey"];
    private static readonly HashSet<string> Flags = ["isImportant", "isInGrid", "isInFilter", "isInEdit", "isReadOnly", "isMust",
        "isPrint", "isAutoFocus", "isAutoSaveAfterChange"];

    /// <summary>父页面、字段和实际配置表必须同项目同表。允许恢复已删映射，但同一页只能有一份活动映射。</summary>
    public Task<Dictionary<string, object?>> CreateAsync(string pageId, string columnId, string name, JsonElement options, CancellationToken token)
    {
        var targetPage = MetadataWorkbenchRules.ParseId(pageId);
        var targetColumn = MetadataWorkbenchRules.ParseId(columnId);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 50)
            throw new BusinessRuleException("页面字段名称需要1到50个字符。");
        var patch = ParseOptions(options);
        return InWriteAsync(RecordMutationOperation.Create, null, async (actor, project) =>
        {
            var (page, column) = await ReadBindingAsync(targetPage, targetColumn, project, token);
            if ((await store.ReadForUpdateAsync(Table, new Dictionary<string, object?>
                { ["config_page_id"] = targetPage, ["config_column_id"] = targetColumn, ["yz_project_id"] = project }, token)).Count != 0)
                throw new BusinessRuleException("页面已配置该字段。");
            var tenant = (await store.ReadForUpdateAsync("yz_project", new Dictionary<string, object?> { ["id"] = project }, token)).Single();

            // 这里使用原手工映射的默认值。自动挂列的排序值和派生字段只读由原初始化入口处理。
            var values = TextOptions.ToDictionary(MetadataRegistry.Snake, _ => (object?)"");
            foreach (var key in Flags) values[MetadataRegistry.Snake(key)] = key is "isInGrid" or "isInEdit" ? 1 : 0;
            values["sum_kind"] = 0;
            values["name"] = name;
            foreach (var (key, value) in patch) values[key] = value;
            var id = ids.NextId();
            values["id"] = id;
            values["yz_project_id"] = project;
            values["config_page_id"] = targetPage;
            values["config_page_name"] = SqlRowStore.Text(page, "name");
            values["config_column_id"] = targetColumn;
            values["config_column_name"] = SqlRowStore.Text(column, "name");
            ConfigurationMaterializedValues.PageColumn(values, column);
            var validation = new RecordMutationValidation(Page, Table, RecordMutationOperation.Create, id, actor,
                new Dictionary<string, object?>(), Scope(values), values.Keys.ToHashSet(StringComparer.Ordinal), store.Session.CurrentTransaction!);
            foreach (var guard in guards) await guard.BeforeWriteAsync(validation, token);
            Audit(values, actor, creating: true);
            await store.InsertAsync(Table, values, token);
            await NotifyAsync(id, actor, values, RecordMutationOperation.Create, token);
            return await ConfigurationMetadataReader.ReadCreatedPageColumnAsync(store, id, project, tenant, page, column, token);
        }, token);
    }

    /// <summary>普通 null 继续表示省略。detailGroupKey 的显式空串恢复顶部常显。</summary>
    public Task<long> UpdateAsync(string pageColumnId, JsonElement options, CancellationToken token) =>
        MutateAsync(pageColumnId, ParseOptions(options), RecordMutationOperation.Update, token);

    /// <summary>只软删页面字段映射。候选显示字段及其它实际引用仍受原配置守卫保护。</summary>
    public Task<long> DeleteAsync(string pageColumnId, CancellationToken token) =>
        MutateAsync(pageColumnId, new Dictionary<string, object?>(), RecordMutationOperation.Delete, token);

    private Task<long> MutateAsync(string pageColumnId, Dictionary<string, object?> patch, RecordMutationOperation operation,
        CancellationToken token)
    {
        var id = MetadataWorkbenchRules.ParseId(pageColumnId);
        return InWriteAsync(operation, id, async (actor, project) =>
        {
            var original = await ReadOwnedAsync(Table, id, project, token);
            await ReadBindingAsync(SqlRowStore.Id(original, "config_page_id"), SqlRowStore.Id(original, "config_column_id"), project, token);
            var deleting = operation == RecordMutationOperation.Delete;
            if (!deleting && patch.Count == 0) return id;
            var merged = new Dictionary<string, object?>(original, StringComparer.Ordinal);
            foreach (var (key, value) in patch) merged[key] = value;
            var validation = new RecordMutationValidation(Page, Table, operation, id, actor, Scope(original), Scope(merged),
                patch.Keys.ToHashSet(StringComparer.Ordinal), store.Session.CurrentTransaction!);
            foreach (var guard in guards) await guard.BeforeWriteAsync(validation, token);
            if (deleting) patch["delete_no"] = BusinessCalendar.Now;
            else Audit(patch, actor, creating: false);
            RecordWriteRejectedException.RequireOne(await store.UpdateAsync(Table, id, patch, token), operation);
            await NotifyAsync(id, actor, patch, operation, token);
            return id;
        }, token);
    }

    private Task<T> InWriteAsync<T>(RecordMutationOperation operation, long? targetId, Func<RuntimeActor, long, Task<T>> write,
        CancellationToken token)
    {
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        return store.Session.InTransactionAsync(async () =>
        {
            var preparation = new RecordMutationPreparation(Page, Table, operation, actor, store.Session.CurrentTransaction!) { TargetId = targetId };
            foreach (var guard in guards) await guard.BeforeMutationAsync(preparation, token);
            return await write(actor, project);
        }, token);
    }

    private async Task<(Dictionary<string, object?> Page, Dictionary<string, object?> Column)>
        ReadBindingAsync(long pageId, long columnId, long project, CancellationToken token)
    {
        var page = await ReadOwnedAsync("config_page", pageId, project, token);
        var column = await ReadOwnedAsync("config_column", columnId, project, token);
        var tableId = SqlRowStore.Id(page, "config_table_id");
        await ReadOwnedAsync("config_table", tableId, project, token);
        if (SqlRowStore.Id(column, "config_table_id") != tableId)
            throw new BusinessRuleException("页面字段必须引用页面所属表的字段。");
        return (page, column);
    }

    /// <summary>工具只可保存旧命名参数，字段身份、归属和审计由服务端确定。</summary>
    private static Dictionary<string, object?> ParseOptions(JsonElement options)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in options.EnumerateObject())
        {
            var (name, value) = (property.Name, property.Value);
            if (value.ValueKind == JsonValueKind.Null) continue;
            if (TextOptions.Contains(name) && value.ValueKind == JsonValueKind.String)
                result.Add(MetadataRegistry.Snake(name), value.GetString());
            else if ((Flags.Contains(name) || name == "sumKind") && value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var number) && number >= 0 && number <= (name == "sumKind" ? 3 : 1))
                result.Add(MetadataRegistry.Snake(name), number);
            else throw new ArgumentException("页面字段配置参数无效。");
        }
        return result;
    }

    private async Task<Dictionary<string, object?>> ReadOwnedAsync(string table, long id, long project, CancellationToken token) =>
        (await store.ReadForUpdateAsync(table, new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault()
            ?? throw new UnauthorizedAccessException("配置对象不存在或不属于当前项目。");

    private static IReadOnlyDictionary<string, object?> Scope(IReadOnlyDictionary<string, object?> row) =>
        ScopeKeys.ToDictionary(key => key, key => row.GetValueOrDefault(key), StringComparer.Ordinal);

    private static void Audit(Dictionary<string, object?> values, RuntimeActor actor, bool creating)
    {
        var now = BusinessCalendar.Now;
        values["update_time"] = now;
        values["update_manager_id"] = actor.AccountId;
        values["update_manager_real_name"] = actor.AccountRealName;
        if (!creating) return;
        values["insert_time"] = now;
        values["insert_manager_id"] = actor.AccountId;
        values["insert_manager_real_name"] = actor.AccountRealName;
    }

    private async Task NotifyAsync(long id, RuntimeActor actor, Dictionary<string, object?> patch, RecordMutationOperation operation,
        CancellationToken token)
    {
        var context = new RecordMutationContext(Page, Table, id, actor.ProjectId, patch, operation == RecordMutationOperation.Delete,
            store.Session.CurrentTransaction!, operation == RecordMutationOperation.Create) { AuthorizationOperation = operation };
        foreach (var observer in observers) await observer.BeforeCommitAsync(context, token);
    }
}
