using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

public sealed record McpCustomPageOptions(string? Name, string? PagePath, string? NavigationStyle, int? EnablePullDownRefresh,
    int? IsShowLeft, int? IsShowTop, int? SortNo);

/// <summary>原自定义页面登记只写固定元数据。沿用当前后台归属、配置守卫和菜单引用保护。</summary>
public sealed class McpCustomPageConfigurationBusiness(SqlRowStore store, HttpRuntimeAuthorization authorization, IIdGenerator ids,
    IEnumerable<IRecordMutationGuard> guards, IEnumerable<IRecordMutationObserver> observers)
{
    private const string Page = "2062361618137833473";
    private const string Table = "config_custom_page";

    /// <summary>创建时满足当前平台的直接后台归属。旧调用可以继续使用受认证的后台或项目唯一后台。</summary>
    public Task<Dictionary<string, object?>> CreateAsync(string projectId, string? adminTypeId, McpCustomPageOptions options, CancellationToken token)
    {
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        if (MetadataWorkbenchRules.ParseId(projectId) != project) throw new UnauthorizedAccessException("项目必须与当前配置项目一致。");
        var patch = BuildPatch(options, creating: true);
        var requestedAdmin = adminTypeId is null ? (long?)null : MetadataWorkbenchRules.ParseId(adminTypeId);
        return store.Session.InTransactionAsync(async () =>
        {
            await PrepareAsync(RecordMutationOperation.Create, null, actor, token);
            var tenant = await ReadProjectAsync(project, token);
            var id = ids.NextId();
            patch["id"] = id;
            patch["yz_project_id"] = project;
            patch["yz_admin_type_id"] = await ResolveAdminAsync(actor, project, requestedAdmin, token);
            Audit(patch, actor, creating: true);
            await ValidateAsync(RecordMutationOperation.Create, id, actor, new(), patch, patch.Keys, token);
            await store.InsertAsync(Table, patch, token);
            await NotifyAsync(id, actor, patch, RecordMutationOperation.Create, token);
            return await ConfigurationMetadataReader.ReadCustomPageWriteReceiptAsync(store, id, project, tenant, token);
        }, token);
    }

    /// <summary>局部更新保留普通 null 的旧省略语义，空补丁仅回读。</summary>
    public Task<Dictionary<string, object?>> UpdateAsync(string customPageId, McpCustomPageOptions options, CancellationToken token)
    {
        var patch = BuildPatch(options, creating: false);
        return UpdateOwnedAsync(customPageId, (_, _, _) => Task.FromResult(patch), token);
    }

    /// <summary>设置可授予动作及一级菜单。跨后台归属仍受同一事务的菜单和角色检查。</summary>
    public Task<Dictionary<string, object?>> SetAuthorizationAsync(string customPageId, string? firstMenuId, int? isQuery,
        int? isNew, int? isUpdate, int? isDelete, int? isExport, CancellationToken token)
    {
        var rootId = string.IsNullOrWhiteSpace(firstMenuId) ? (long?)null : MetadataWorkbenchRules.ParseId(firstMenuId.Trim());
        var patch = new Dictionary<string, object?>();
        foreach (var (key, flag) in new[] { (CustomPagePermissionPolicy.Query, isQuery), (CustomPagePermissionPolicy.Create, isNew),
            (CustomPagePermissionPolicy.Update, isUpdate), (CustomPagePermissionPolicy.Delete, isDelete), (CustomPagePermissionPolicy.Export, isExport) })
        {
            if (flag is null) continue;
            if (flag is not (0 or 1)) throw new ArgumentException("页面动作开关必须为0或1。");
            patch.Add(key, flag);
        }
        return UpdateOwnedAsync(customPageId, async (id, project, original) =>
        {
            var moving = false;
            if (rootId is long root)
            {
                var directory = await ReadOwnedAsync("config_menu", root, project, token);
                if (SqlRowStore.Text(directory, "kind") != "DIRECTORY" || SqlRowStore.Id(directory, "parent_menu_id") != 0)
                    throw new BusinessRuleException("请选择当前项目的一级目录。");
                var owner = await ReadOwnedAsync("yz_admin_type", SqlRowStore.Id(directory, "yz_admin_type_id"), project, token);
                var admin = SqlRowStore.Id(owner);
                moving = admin != SqlRowStore.Id(original, "yz_admin_type_id");
                if (moving) patch["yz_admin_type_id"] = admin;
                if (root != SqlRowStore.Id(original, "config_first_menu_id")) patch["config_first_menu_id"] = root;
            }
            else if (firstMenuId is not null && original.GetValueOrDefault("config_first_menu_id") is not null)
            {
                // 原工具用空字符串明确清空选择。后台直接归属页面，清空选择无需变更后台或导航。
                patch["config_first_menu_id"] = null;
            }
            if (moving) await RequireNoNavigationAsync(id, project, token);
            return patch;
        }, token);
    }

    private Task<Dictionary<string, object?>> UpdateOwnedAsync(string customPageId,
        Func<long, long, Dictionary<string, object?>, Task<Dictionary<string, object?>>> buildPatch, CancellationToken token)
    {
        var id = MetadataWorkbenchRules.ParseId(customPageId);
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        return store.Session.InTransactionAsync(async () =>
        {
            await PrepareAsync(RecordMutationOperation.Update, id, actor, token);
            var original = await ReadOwnedAsync(Table, id, project, token);
            var patch = await buildPatch(id, project, original);
            if (patch.Count > 0)
            {
                var merged = new Dictionary<string, object?>(original, StringComparer.Ordinal);
                foreach (var (key, value) in patch) merged[key] = value;
                await ValidateAsync(RecordMutationOperation.Update, id, actor, original, merged, patch.Keys, token);
                Audit(patch, actor, creating: false);
                RecordWriteRejectedException.RequireOne(await store.UpdateAsync(Table, id, patch, token), RecordMutationOperation.Update);
                await NotifyAsync(id, actor, patch, RecordMutationOperation.Update, token);
            }
            return await ConfigurationMetadataReader.ReadCustomPageWriteReceiptAsync(store, id, project, await ReadProjectAsync(project, token), token);
        }, token);
    }

    /// <summary>保留原 MCP 删除前的导航引用检查，软删除和配置生命周期在同一事务内完成。</summary>
    public Task<long> DeleteAsync(string customPageId, CancellationToken token)
    {
        var id = MetadataWorkbenchRules.ParseId(customPageId);
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        return store.Session.InTransactionAsync(async () =>
        {
            await PrepareAsync(RecordMutationOperation.Delete, id, actor, token);
            var row = await ReadOwnedAsync(Table, id, project, token);
            await RequireNoNavigationAsync(id, project, token);
            await ValidateAsync(RecordMutationOperation.Delete, id, actor, row, row, [], token);
            var patch = new Dictionary<string, object?> { ["delete_no"] = BusinessCalendar.Now };
            RecordWriteRejectedException.RequireOne(await store.UpdateAsync(Table, id, patch, token), RecordMutationOperation.Delete);
            await NotifyAsync(id, actor, patch, RecordMutationOperation.Delete, token);
            return id;
        }, token);
    }

    private async Task RequireNoNavigationAsync(long id, long project, CancellationToken token)
    {
        if ((await store.ReadForUpdateAsync("config_menu", new Dictionary<string, object?>
            { ["config_custom_page_id"] = id, ["yz_project_id"] = project }, token)).Count != 0)
            throw new BusinessRuleException("自定义页面仍有菜单引用，请先在菜单工作台处理。");
    }

    /// <summary>只用服务器实际后台记录确定归属，项目有多个候选且无真实默认时须明确选择。</summary>
    private async Task<long> ResolveAdminAsync(RuntimeActor actor, long project, long? requested, CancellationToken token)
    {
        if (requested is long admin) return SqlRowStore.Id(await ReadOwnedAsync("yz_admin_type", admin, project, token));
        var admins = await store.ReadForUpdateAsync("yz_admin_type", new Dictionary<string, object?> { ["yz_project_id"] = project }, token);
        if (long.TryParse(actor.AdminTypeId, NumberStyles.None, CultureInfo.InvariantCulture, out var current) &&
            admins.Any(item => SqlRowStore.Id(item) == current)) return current;
        if (admins.Count == 1) return SqlRowStore.Id(admins[0]);
        throw new BusinessRuleException("请指定当前项目的后台类型 yzAdminTypeId。");
    }

    private static Dictionary<string, object?> BuildPatch(McpCustomPageOptions options, bool creating)
    {
        if ((creating || options.Name is not null) && (string.IsNullOrWhiteSpace(options.Name) || options.Name.Length > 50))
            throw new BusinessRuleException("页面名称需要1到50个字符。");
        if ((creating || options.PagePath is not null) &&
            (!MetadataValidation.IsCustomPagePath(options.PagePath) || options.PagePath!.Length > 200))
            throw new BusinessRuleException("自定义页面必须使用合法的内部路由。");
        if (options.NavigationStyle?.Length > 20 || options.EnablePullDownRefresh is not (null or 0 or 1) ||
            options.IsShowLeft is not (null or 0 or 1) || options.IsShowTop is not (null or 0 or 1))
            throw new ArgumentException("自定义页面参数无效。");
        return new Dictionary<string, object?>
        {
            ["name"] = options.Name, ["page_path"] = options.PagePath,
            ["navigation_style"] = options.NavigationStyle ?? (creating ? "custom" : null),
            ["enable_pull_down_refresh"] = options.EnablePullDownRefresh ?? (creating ? 0 : (int?)null),
            ["is_show_left"] = options.IsShowLeft ?? (creating ? 1 : (int?)null),
            ["is_show_top"] = options.IsShowTop ?? (creating ? 1 : (int?)null),
            ["sort_no"] = options.SortNo ?? (creating ? 0 : (int?)null)
        }.Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }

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

    private async Task PrepareAsync(RecordMutationOperation operation, long? id, RuntimeActor actor, CancellationToken token)
    {
        var preparation = new RecordMutationPreparation(Page, Table, operation, actor, store.Session.CurrentTransaction!) { TargetId = id };
        foreach (var guard in guards) await guard.BeforeMutationAsync(preparation, token);
    }

    private async Task ValidateAsync(RecordMutationOperation operation, long id, RuntimeActor actor, Dictionary<string, object?> previous,
        Dictionary<string, object?> next, IEnumerable<string> submitted, CancellationToken token)
    {
        static IReadOnlyDictionary<string, object?> Scope(Dictionary<string, object?> row)
        {
            var values = new Dictionary<string, object?>
            {
                ["yz_project_id"] = row.GetValueOrDefault("yz_project_id"),
                ["yz_admin_type_id"] = row.GetValueOrDefault("yz_admin_type_id")
            };
            foreach (var field in CustomPagePermissionPolicy.Fields) values[field] = row.GetValueOrDefault(field);
            return values;
        }
        var validation = new RecordMutationValidation(Page, Table, operation, id, actor, Scope(previous), Scope(next),
            submitted.ToHashSet(StringComparer.Ordinal), store.Session.CurrentTransaction!);
        foreach (var guard in guards) await guard.BeforeWriteAsync(validation, token);
    }

    private async Task NotifyAsync(long id, RuntimeActor actor, Dictionary<string, object?> patch, RecordMutationOperation operation,
        CancellationToken token)
    {
        var context = new RecordMutationContext(Page, Table, id, actor.ProjectId, patch, operation == RecordMutationOperation.Delete,
            store.Session.CurrentTransaction!, operation == RecordMutationOperation.Create) { AuthorizationOperation = operation };
        foreach (var observer in observers) await observer.BeforeCommitAsync(context, token);
    }

    private async Task<Dictionary<string, object?>> ReadProjectAsync(long id, CancellationToken token) =>
        (await store.ReadForUpdateAsync("yz_project", new Dictionary<string, object?> { ["id"] = id }, token)).Single();

    private async Task<Dictionary<string, object?>> ReadOwnedAsync(string table, long id, long project, CancellationToken token) =>
        (await store.ReadForUpdateAsync(table, new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault()
            ?? throw new UnauthorizedAccessException("配置对象不存在或不属于当前项目。");
}
