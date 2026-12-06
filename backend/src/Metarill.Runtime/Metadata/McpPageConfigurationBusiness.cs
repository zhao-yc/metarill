using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

/// <summary>原页面工具处理完整元数据选项，写入、归属及联动沿用平台配置页守卫。</summary>
public sealed class McpPageConfigurationBusiness(SqlRowStore store, HttpRuntimeAuthorization authorization, IIdGenerator ids,
    IEnumerable<IRecordMutationGuard> guards, IEnumerable<IRecordMutationObserver> observers)
{
    private const string Page = "6191175925956608";
    private const string Table = "config_page";
    private static readonly string[] ScopeKeys =
        ["yz_project_id", "config_table_id", "yz_admin_type_id", "where_sql", "exact_data_manage_match_field", "type",
            .. ReadOnlyViewPagePolicy.WriteActionFields];
    private static readonly HashSet<string> TextOptions =
        ["name", "title", "exactDataManageMatchField", "orderBy", "whereSql", "childPlace", "detailLayout"];
    private static readonly HashSet<string> EnabledByDefault = ["isEdit", "isNew", "isSave", "isDelete", "isSearch", "isUpdate", "isUpdateEditColumnsOnly"];
    private static readonly HashSet<string> Switches =
        [..EnabledByDefault, "isLazyQuery", "isSum", "isPrintPreview", "isImport", "isExport", "isBatchDelete", "isMultiSelect",
         "isListEdit", "isExportEdit", "isCopy", "isAfterAdd", "isAfterDelete", "isAfterSave", "isBeforeSave", "isBeforeDelete",
         "isRepeatPwd", "isNoCheck", "isAutoHide", "isBeforeQuery", "isBeforeGet", "isNotGenerateDetailPage", "isAutoBackOnMobileSave"];

    /// <summary>原 MCP 普通建页只保存页面本身，保留手工配置字段的流程。</summary>
    public Task<Dictionary<string, object?>> CreateAsync(string tableId, string? projectId, string? firstMenuId, JsonElement options,
        CancellationToken token)
    {
        var sourceId = MetadataWorkbenchRules.ParseId(tableId);
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        if (!string.IsNullOrWhiteSpace(projectId) && MetadataWorkbenchRules.ParseId(projectId) != project)
            throw new UnauthorizedAccessException("项目必须与表配置的归属一致。");
        var rootId = string.IsNullOrWhiteSpace(firstMenuId) ? (long?)null : MetadataWorkbenchRules.ParseId(firstMenuId);
        var patch = ParseOptions(options);
        return store.Session.InTransactionAsync(async () =>
        {
            foreach (var guard in guards) await guard.BeforeMutationAsync(
                new(Page, Table, RecordMutationOperation.Create, actor, store.Session.CurrentTransaction!), token);
            var source = await ReadOwnedAsync("config_table", sourceId, project, token);
            var tenant = await ReadProjectAsync(project, token);
            var admin = await ResolveAdminAsync(source, project, rootId, token);
            var values = CreateValues(patch, source, tenant, admin, actor);
            var id = SqlRowStore.Id(values);
            await ValidateAsync(RecordMutationOperation.Create, id, actor, new Dictionary<string, object?>(), values, values.Keys, token);
            await store.InsertAsync(Table, values, token);
            await NotifyAsync(id, actor, values, RecordMutationOperation.Create, token);
            return await ConfigurationMetadataReader.ReadCreatedPageAsync(store, id, project, tenant, source, token);
        }, token);
    }

    /// <summary>普通 null 继续表示省略，布局文本由同一配置聚合校验。</summary>
    public Task<long> UpdateAsync(string pageId, JsonElement options, CancellationToken token) =>
        MutateAsync(pageId, ParseOptions(options), RecordMutationOperation.Update, token);

    /// <summary>实际配置页权限及目标引用通过后，软删页面及相关配置。</summary>
    public Task<long> DeleteAsync(string pageId, CancellationToken token) =>
        MutateAsync(pageId, new Dictionary<string, object?>(), RecordMutationOperation.Delete, token);

    private Task<long> MutateAsync(string pageId, Dictionary<string, object?> patch, RecordMutationOperation operation,
        CancellationToken token)
    {
        var id = MetadataWorkbenchRules.ParseId(pageId);
        var actor = authorization.RequireAdministrator();
        var project = MetadataWorkbenchRules.ParseId(actor.ProjectId);
        return store.Session.InTransactionAsync(async () =>
        {
            var transaction = store.Session.CurrentTransaction!;
            foreach (var guard in guards)
                await guard.BeforeMutationAsync(new(Page, Table, operation, actor, transaction) { TargetId = id }, token);
            var original = await ReadOwnedAsync(Table, id, project, token);
            await ReadOwnedAsync("config_table", SqlRowStore.Id(original, "config_table_id"), project, token);
            var deleting = operation == RecordMutationOperation.Delete;
            if (!deleting && patch.Count == 0) return id;
            var merged = new Dictionary<string, object?>(original, StringComparer.Ordinal);
            foreach (var (key, value) in patch) merged[key] = value;
            await ValidateAsync(operation, id, actor, original, merged, patch.Keys, token);
            if (deleting) patch["delete_no"] = BusinessCalendar.Now;
            else Audit(patch, actor, creating: false);
            RecordWriteRejectedException.RequireOne(await store.UpdateAsync(Table, id, patch, token), operation);
            await NotifyAsync(id, actor, patch, operation, token);
            return id;
        }, token);
    }

    /// <summary>旧一级目录只用于解析其实际后台归属。菜单节点继续通过菜单工作台维护。</summary>
    private async Task<Dictionary<string, object?>> ResolveAdminAsync(IReadOnlyDictionary<string, object?> source, long project,
        long? rootId, CancellationToken token)
    {
        var adminId = SqlRowStore.Id(source, "yz_admin_type_id");
        if (rootId is long root)
        {
            var directory = await ReadOwnedAsync("config_menu", root, project, token);
            if (SqlRowStore.Text(directory, "kind") != "DIRECTORY" || SqlRowStore.Id(directory, "parent_menu_id") != 0)
                throw new BusinessRuleException("旧一级菜单参数必须是当前项目的根目录。");
            adminId = SqlRowStore.Id(directory, "yz_admin_type_id");
        }
        if (adminId <= 0) throw new BusinessRuleException("请先为配置表选择后台类型，或指定同项目的根目录。");
        return await ReadOwnedAsync("yz_admin_type", adminId, project, token);
    }

    private Dictionary<string, object?> CreateValues(Dictionary<string, object?> patch, Dictionary<string, object?> source,
        Dictionary<string, object?> project, Dictionary<string, object?> admin, RuntimeActor actor)
    {
        var values = Switches.ToDictionary(MetadataRegistry.Snake, key => (object?)(EnabledByDefault.Contains(key) ? 1 : 0));
        ConfigurationPageDefaults.ApplyForTable(values, source);
        values["where_sql"] = "";
        values["order_by"] = "";
        values["exact_data_manage_match_field"] = "";
        values["child_place"] = "";
        values["type"] = 0;
        values["page_size"] = 20;
        values["cols"] = 2;
        values["mobile_list_page_style_type"] = 2;
        values["detail_page_buttons_position"] = 0;
        foreach (var (key, value) in patch) values[key] = value;
        var name = SqlRowStore.Text(values, "name");
        if (string.IsNullOrWhiteSpace(name)) throw BusinessRuleException.RequiredField("页面名称");
        if (string.IsNullOrWhiteSpace(SqlRowStore.Text(values, "title"))) values["title"] = name;
        values["id"] = ids.NextId();
        values["yz_project_id"] = SqlRowStore.Id(project);
        values["yz_project_name"] = SqlRowStore.Text(project, "name");
        values["yz_admin_type_id"] = SqlRowStore.Id(admin);
        values["config_table_id"] = SqlRowStore.Id(source);
        values["config_table_name"] = SqlRowStore.Text(source, "name");
        ConfigurationMaterializedValues.Page(values, source);
        Audit(values, actor, creating: true);
        return values;
    }

    /// <summary>选项沿用原驼峰字段白名单。已知类型、分页和布局错误在打开事务前返回。</summary>
    private static Dictionary<string, object?> ParseOptions(JsonElement options)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in options.EnumerateObject())
        {
            var (name, value) = (property.Name, property.Value);
            if (value.ValueKind == JsonValueKind.Null) continue;
            object parsed;
            if (TextOptions.Contains(name) || name == "pageSize")
            {
                if (value.ValueKind != JsonValueKind.String) throw new ArgumentException("页面配置参数须为文本。");
                var content = value.GetString()!;
                if (name == "name" && (string.IsNullOrWhiteSpace(content) || content.Length > 50))
                    throw new BusinessRuleException("页面名称需要1到50个字符。");
                if (name == "detailLayout")
                {
                    try { _ = DetailLayoutConfiguration.Parse(content); }
                    catch (InvalidOperationException error) { throw new BusinessRuleException(error.Message); }
                }
                parsed = name == "pageSize" ? ParsePageSize(content) : content;
            }
            else
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || !AllowsNumber(name, number))
                    throw new ArgumentException("页面配置参数超出允许范围。");
                if (name == "isNoCheck" && number == 1)
                    throw new BusinessRuleException("当前生成宿主要求页面鉴权，暂不支持启用 isNoCheck。");
                parsed = number;
            }
            result.Add(MetadataRegistry.Snake(name), parsed);
        }
        return result;
    }

    private static bool AllowsNumber(string name, int value) => name switch
    {
        "type" => value is >= 0 and <= 2,
        "cols" => value > 0,
        "mobileListPageStyleType" => value is >= 1 and <= 3,
        "detailPageButtonsPosition" => value is 0 or 1,
        _ => Switches.Contains(name) && value is 0 or 1
    };

    private static int ParsePageSize(string value) => string.IsNullOrWhiteSpace(value) ? 20 :
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) && size is >= 0 and <= PageRequest.MaximumPageSize
            ? size : throw new ArgumentException("每页条数无效。");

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

    private async Task<Dictionary<string, object?>> ReadOwnedAsync(string table, long id, long project, CancellationToken token) =>
        (await store.ReadForUpdateAsync(table, new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault()
            ?? throw new UnauthorizedAccessException("配置对象不存在或不属于当前项目。");

    private async Task<Dictionary<string, object?>> ReadProjectAsync(long id, CancellationToken token) =>
        (await store.ReadForUpdateAsync("yz_project", new Dictionary<string, object?> { ["id"] = id }, token)).SingleOrDefault()
            ?? throw new UnauthorizedAccessException("当前项目不存在。");

    private async Task ValidateAsync(RecordMutationOperation operation, long id, RuntimeActor actor, Dictionary<string, object?> original,
        Dictionary<string, object?> merged, IEnumerable<string> submitted, CancellationToken token)
    {
        IReadOnlyDictionary<string, object?> Scope(Dictionary<string, object?> row) =>
            ScopeKeys.ToDictionary(key => key, key => row.GetValueOrDefault(key), StringComparer.Ordinal);
        var validation = new RecordMutationValidation(Page, Table, operation, id, actor, Scope(original), Scope(merged),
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
}
