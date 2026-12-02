using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

public sealed record McpButtonOptions(string? Name, string? Place, int? ActionType, int? SortNo, int? Type, int? IsNeedConfirm,
    string? ConfirmMsg, string? Sql, string? VisibleScheme, string? VisibleRuleJson, string? SaveOption, int? IsAutoCloseAfterAction);

/// <summary>按钮登记、更新及注销共用配置锁与引用校验。MCP 写入的是定义，由原业务入口执行。</summary>
public sealed class McpButtonConfigurationBusiness(SqlRowStore store, ConfigurationMetadataReader reader,
    HttpRuntimeAuthorization authorization, IIdGenerator ids, IEnumerable<IRecordMutationGuard> guards,
    IEnumerable<IRecordMutationObserver> observers)
{
    private const string Page = "1870796062470516738";
    private const string Table = "config_button";

    /// <summary>自定义页登记沿用手写按钮默认配置，只绑定当前项目已归属的页面。</summary>
    public Task<Dictionary<string, object?>> CreateCustomAsync(string customPageId, string name, int? sortNo, CancellationToken token) =>
        CreateAsync(new(name, "Edit", 4, sortNo, null, null, null, null, null, null, null, null), null,
            MetadataWorkbenchRules.ParseId(customPageId), null, null, null, token);

    /// <summary>标准按钮校验页面、可选表和显式项目，参数中的标识不能改变认证项目。</summary>
    public Task<Dictionary<string, object?>> CreateStandardAsync(string pageId, McpButtonOptions options, string? tableId,
        string? projectId, int? isBatchSelectButton, CancellationToken token) =>
        CreateAsync(options, MetadataWorkbenchRules.ParseId(pageId), null,
            tableId is null ? null : MetadataWorkbenchRules.ParseId(tableId),
            projectId is null ? null : MetadataWorkbenchRules.ParseId(projectId), isBatchSelectButton, token);

    private Task<Dictionary<string, object?>> CreateAsync(McpButtonOptions options, long? pageId, long? customPageId, long? tableId,
        long? requestedProject, int? isBatchSelectButton, CancellationToken token)
    {
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        if (requestedProject is not null && requestedProject != project) throw Unavailable();
        if (isBatchSelectButton is not (null or 0 or 1)) throw new ArgumentException("多选按钮开关必须为0或1。");
        var patch = BuildPatch(options, creating: true);
        return store.Session.InTransactionAsync(async () =>
        {
            await PrepareAsync(RecordMutationOperation.Create, null, actor, token);
            if (pageId is long page) await RequireStandardPageAsync(page, project, token);
            if (tableId is long table) await ReadOwnedAsync("config_table", table, project, token);
            var id = ids.NextId();
            patch["id"] = id;
            patch["yz_project_id"] = project;
            patch["config_page_id"] = pageId;
            patch["config_custom_page_id"] = customPageId;
            patch["config_table_id"] = tableId;
            patch["is_batch_select_button"] = isBatchSelectButton ?? 0;
            NormalizeInputDefinition(new(), patch);
            await ValidateAsync(RecordMutationOperation.Create, id, actor, new(), patch, patch.Keys, token);
            Audit(patch, actor, creating: true);
            await store.InsertAsync(Table, patch, token);
            await NotifyAsync(RecordMutationOperation.Create, id, actor, patch, token);
            return await reader.ReadButtonWriteReceiptAsync(id, project, token);
        }, token);
    }

    /// <summary>保持原局部更新语义，省略参数不写入。页面归属和已有授权均使用原按钮 ID。</summary>
    public Task<long> UpdateAsync(string buttonId, McpButtonOptions options, CancellationToken token)
    {
        var patch = BuildPatch(options, creating: false);
        return ChangeAsync(buttonId, RecordMutationOperation.Update, patch, token);
    }

    /// <summary>注销是逻辑删除，有活动自定义按钮授权时须先明确撤销。</summary>
    public Task<long> DeleteAsync(string buttonId, CancellationToken token) =>
        ChangeAsync(buttonId, RecordMutationOperation.Delete, new() { ["delete_no"] = BusinessCalendar.Now }, token);

    private Task<long> ChangeAsync(string buttonId, RecordMutationOperation operation, Dictionary<string, object?> patch, CancellationToken token)
    {
        var id = MetadataWorkbenchRules.ParseId(buttonId);
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        return store.Session.InTransactionAsync(async () =>
        {
            await PrepareAsync(operation, id, actor, token);
            var row = await ReadOwnedAsync(Table, id, project, token);
            if (SqlRowStore.Id(row, "config_custom_page_id") == 0)
            {
                var pageId = SqlRowStore.Id(row, "config_page_id");
                if (pageId > 0) await RequireStandardPageAsync(pageId, project, token);
                else await ReadOwnedAsync("config_table", SqlRowStore.Id(row, "config_table_id"), project, token);
            }
            // 归属字段无修改入口，活动授权检查由配置守卫与原 Web 写入共用。
            await ValidateAsync(operation, id, actor, row, row, patch.Keys, token);
            if (patch.Count == 0) return id;
            if (operation == RecordMutationOperation.Update)
            {
                NormalizeInputDefinition(row, patch);
                Audit(patch, actor, creating: false);
            }
            RecordWriteRejectedException.RequireOne(await store.UpdateAsync(Table, id, patch, token), operation);
            await NotifyAsync(operation, id, actor, patch, token);
            return id;
        }, token);
    }

    private static Dictionary<string, object?> BuildPatch(McpButtonOptions value, bool creating)
    {
        if ((creating || value.Name is not null) && (string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 50))
            throw new BusinessRuleException("按钮名称需要1到50个字符。");
        if ((creating || value.Place is not null) && value.Place is not ("Edit" or "List" or "EditAndGrid" or "Grid") ||
            (creating || value.ActionType is not null) && value.ActionType is not (1 or 2 or 3 or 4) ||
            value.IsNeedConfirm is not (null or 0 or 1) || value.IsAutoCloseAfterAction is not (null or 0 or 1) ||
            value.Type is not (null or 0 or 1 or 2) || value.ConfirmMsg?.Length > 50 || (value.Sql?.Length > 500 && !ButtonInputAction.IsDefinition(value.Sql)) ||
            value.VisibleScheme?.Length > 50 || value.SaveOption?.Length > 50 || value.VisibleRuleJson?.Length > 2000)
            throw new ArgumentException("按钮参数格式无效。");
        return new Dictionary<string, object?>
        {
            ["name"] = value.Name, ["place"] = value.Place, ["action_type"] = value.ActionType,
            ["sort_no"] = value.SortNo ?? (creating ? 0 : null), ["type"] = value.Type ?? (creating ? 0 : null),
            ["is_need_confirm"] = value.IsNeedConfirm ?? (creating ? 0 : null), ["confirm_msg"] = value.ConfirmMsg ?? (creating ? "" : null),
            ["sql"] = value.Sql ?? (creating ? "" : null),
            ["visible_scheme"] = creating && string.IsNullOrWhiteSpace(value.VisibleScheme) ? "Normal" : value.VisibleScheme,
            ["visible_rule_json"] = value.VisibleRuleJson ?? (creating ? "" : null),
            ["save_option"] = creating && string.IsNullOrWhiteSpace(value.SaveOption) ? "NotSave" : value.SaveOption,
            ["is_auto_close_after_action"] = value.IsAutoCloseAfterAction ?? (creating ? 0 : null), ["after_action"] = creating ? "" : null
        }.Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }

    /// <summary>按原局部更新合并按钮选项，再检查并压缩本次提交的弹窗配置。</summary>
    private static void NormalizeInputDefinition(Dictionary<string, object?> before, Dictionary<string, object?> patch)
    {
        object? Value(string field) => patch.TryGetValue(field, out var incoming) ? incoming : before.GetValueOrDefault(field);
        string? Get(string field) => Convert.ToString(Value(field), System.Globalization.CultureInfo.InvariantCulture);
        var sql = Get("sql");
        if (!ButtonInputAction.IsDefinition(sql)) return;
        if (!long.TryParse(Get("config_page_id"), out var pageId) || pageId <= 0 ||
            long.TryParse(Get("config_custom_page_id"), out var customId) && customId > 0)
            throw new BusinessRuleException("输入弹窗须绑定标准详情页面");
        try
        {
            var normalized = ButtonInputAction.Normalize(sql, Get("name"), Get("place"), Get("action_type") == "1",
                Get("save_option"), Get("is_batch_select_button") == "1");
            if (patch.ContainsKey("sql")) patch["sql"] = normalized;
        }
        catch (ArgumentException error) { throw new BusinessRuleException(error.Message); }
    }

    private static void Audit(Dictionary<string, object?> patch, RuntimeActor actor, bool creating)
    {
        var now = BusinessCalendar.Now;
        patch["update_time"] = now;
        patch["update_manager_id"] = actor.AccountId;
        patch["update_manager_real_name"] = actor.AccountRealName;
        if (!creating) return;
        patch["insert_time"] = now;
        patch["insert_manager_id"] = actor.AccountId;
        patch["insert_manager_real_name"] = actor.AccountRealName;
    }

    private async Task RequireStandardPageAsync(long id, long project, CancellationToken token)
    {
        var page = await ReadOwnedAsync("config_page", id, project, token);
        await ReadOwnedAsync("config_table", SqlRowStore.Id(page, "config_table_id"), project, token);
    }

    private async Task<Dictionary<string, object?>> ReadOwnedAsync(string table, long id, long project, CancellationToken token) =>
        (await store.ReadForUpdateAsync(table, new Dictionary<string, object?>
            { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault() ?? throw Unavailable();

    private async Task PrepareAsync(RecordMutationOperation operation, long? id, RuntimeActor actor, CancellationToken token)
    {
        var preparation = new RecordMutationPreparation(Page, Table, operation, actor, store.Session.CurrentTransaction!) { TargetId = id };
        foreach (var guard in guards) await guard.BeforeMutationAsync(preparation, token);
    }

    private async Task ValidateAsync(RecordMutationOperation operation, long id, RuntimeActor actor, Dictionary<string, object?> previous,
        Dictionary<string, object?> next, IEnumerable<string> submitted, CancellationToken token)
    {
        static IReadOnlyDictionary<string, object?> Scope(Dictionary<string, object?> row) =>
            new Dictionary<string, object?>
            {
                ["yz_project_id"] = row.GetValueOrDefault("yz_project_id"),
                ["config_custom_page_id"] = row.GetValueOrDefault("config_custom_page_id"),
                ["config_page_id"] = row.GetValueOrDefault("config_page_id"),
                ["config_table_id"] = row.GetValueOrDefault("config_table_id")
            };
        var validation = new RecordMutationValidation(Page, Table, operation, id, actor, Scope(previous), Scope(next),
            submitted.ToHashSet(StringComparer.Ordinal), store.Session.CurrentTransaction!);
        foreach (var guard in guards) await guard.BeforeWriteAsync(validation, token);
    }

    private async Task NotifyAsync(RecordMutationOperation operation, long id, RuntimeActor actor, Dictionary<string, object?> patch, CancellationToken token)
    {
        var context = new RecordMutationContext(Page, Table, id, actor.ProjectId, patch, operation == RecordMutationOperation.Delete,
            store.Session.CurrentTransaction!, operation == RecordMutationOperation.Create) { AuthorizationOperation = operation };
        foreach (var observer in observers) await observer.BeforeCommitAsync(context, token);
    }

    private static UnauthorizedAccessException Unavailable() => new("配置对象不存在或不属于当前项目。");
}
