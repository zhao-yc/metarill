using System.Data.Common;
using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Core.Persistence;
using Metarill.Data;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Compatibility;

public sealed record CompatibilityButtonResult(string Type, string? Path = null, string? ProjectId = null, ConfigurationActionReceipt? Configuration = null)
{
    /// <summary>只在平台白名单及所选配置页归属核验后提供单页任务范围。</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? GenerationPageId { get; init; }
    /// <summary>只在平台白名单及实际配置表归属核验后提供按表任务范围。</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? GenerationTableId { get; init; }
}
public sealed record CompatibilityButtonAction(string Route, string EntityTable, string Operation);

/// <summary>标记原配置按钮的驱动故障，宿主展示操作重试提示并记录原异常链。</summary>
public sealed class ConfigurationButtonStorageException : Exception
{
    internal ConfigurationButtonStorageException(string message, DbException error) : base(message, error) { }
}

/// <summary>旧按钮仅解释已登记的路由白名单；sql 字段永远不作为 SQL、脚本或可执行地址使用。</summary>
public static class CompatibilityButtonPolicy
{
    private static readonly IReadOnlyDictionary<string, CompatibilityButtonAction> Actions = new Dictionary<string, CompatibilityButtonAction>(StringComparer.Ordinal)
    {
        ["/admin/custom/config_table/config_columns_sort"] = new("", "config_table", "sort"),
        ["/admin/custom/config_table/config_indexes"] = new("", "config_table", "indexes"),
        ["/admin/custom/config_table/add_join_columns"] = new("", "config_table", "joins"),
        ["/admin/custom/config_table/batch_create_columns"] = new("", "config_table", "batch"),
        ["/admin/custom/config_table/create_page"] = new("", "config_table", "createPage"),
        ["/admin/custom/config_page/copy_page"] = new("", "config_page", "copyPage"),
        ["/admin/custom/config_page/create_menu"] = new("", "config_page", "createMenu"),
        [CompatibilityButtonBusiness.CustomPageMenuRoute] = new("", "config_custom_page", "createCustomPageMenu"),
        [PlatformTableCopy.LegacyRoute] = new("", "copy_table", "copyTable"),
        ["/admin/custom/config_table/create_table"] = new("", "config_table", "createTable"),
        ["/admin/custom/config_table/delete_table"] = new("", "config_table", "dropTable"),
        ["/admin/custom/config_table/generate_all"] = new("", "config_table", "generateTable"),
        ["/admin/custom/config_page/config_page_columns"] = new("", "config_page", "fields"),
        ["/admin/custom/config_page/batch_create_columns"] = new("", "config_page", "batch"),
        ["/admin/custom/config_page/config_columns_sort"] = new("", "config_page", "sort"),
        ["/admin/custom/config_page/to_config_table"] = new("", "config_page", "table"),
        [CompatibilityButtonBusiness.DetailLayoutRoute] = new("", "config_page", "layout"),
        ["/admin/custom/config_page/generate_all"] = new("", "config_page", "generatePage"),
        ["/admin/custom/config_column/add_column_to_db"] = new("", "config_column", "addColumn"),
        ["/admin/custom/config_column/modify_column_to_db"] = new("", "config_column", "modifyColumn"),
        ["/admin/custom/config_column/drop_column_to_db"] = new("", "config_column", "dropColumn"),
        ["/admin/custom/config_column/clear_view_control_detail"] = new("", "config_column", "clearControlDetail"),
        ["/admin/custom/config_column/clear_page_control_detail"] = new("", "config_column", "clearControlDetail"),
        ["/admin/custom/index/init_database"] = new("", "yz_project", "schema"),
        ["/admin/custom/index/sync_runtime_project"] = new("", "yz_project", "syncProjectRuntime")
    };

    /// <summary>管理员、真实按钮、真实配置页面三者同时匹配后才解释路由；未知动作一律拒绝。</summary>
    public static CompatibilityButtonAction RequireAction(RuntimeActor actor, MetadataRegistry registry, IReadOnlyDictionary<string, object?> button)
    {
        if (!actor.IsAdministrator) throw new UnauthorizedAccessException("需要平台管理员权限。");
        if (!long.TryParse(actor.ProjectId, out var project) || project <= 0) throw new InvalidOperationException("缺少当前项目上下文。");
        if (SqlRowStore.Text(button, "yz_project_id") != registry.Platform.YzProjectId || SqlRowStore.Text(button, "action_type") != "1")
            throw new InvalidOperationException("按钮不属于已发布的平台接口按钮。");
        var page = registry.Platform.ConfigPages.SingleOrDefault(p => p.Id == SqlRowStore.Text(button, "config_page_id"))
            ?? throw new InvalidOperationException("按钮所属配置页面未登记。");
        var table = registry.Platform.ConfigTables.Single(t => t.Id == page.ConfigTableId);
        var route = SqlRowStore.Text(button, "sql");
        if (route == "/admin/custom/index/init_admin")
            throw new InvalidOperationException("账号初始化只允许通过原Web专用事务入口执行。");
        if (!Actions.TryGetValue(route, out var action)) throw new InvalidOperationException("该按钮动作尚未移植或未登记在安全白名单中，未执行任何操作。");
        if (action.EntityTable != table.TableName) throw new InvalidOperationException("按钮动作与所属配置页面不匹配。");
        return action with { Route = route };
    }

    /// <summary>只从数据库实体计算跳转参数，不使用客户端 entity 中的项目、主键、路由或表归属。</summary>
    public static CompatibilityButtonResult Resolve(RuntimeActor actor, CompatibilityButtonAction action, IReadOnlyDictionary<string, object?> entity, IReadOnlyDictionary<string, object?>? parentTable = null)
    {
        if (!actor.IsAdministrator) throw new UnauthorizedAccessException("需要平台管理员权限。");
        var entityId = RequireId(SqlRowStore.Text(entity, "id"));
        var owner = action.EntityTable == "yz_project" ? entityId : SqlRowStore.Text(entity, "yz_project_id");
        if (owner != actor.ProjectId) throw new UnauthorizedAccessException("配置对象不属于当前项目。");
        var tableId = action.EntityTable == "config_table" ? entityId : action.EntityTable == "yz_project" ? "" : RequireId(SqlRowStore.Text(entity, "config_table_id"));
        if (action.EntityTable is "config_page" or "config_column")
        {
            if (parentTable is null || SqlRowStore.Text(parentTable, "id") != tableId || SqlRowStore.Text(parentTable, "yz_project_id") != actor.ProjectId)
                throw new UnauthorizedAccessException("配置对象关联表不属于当前项目。");
        }
        string Query(string key, string value) => key + "=" + Uri.EscapeDataString(value);
        var tableQuery = Query("config_table_id", tableId);
        return action.Operation switch
        {
            "sort" => new("path", "/pages/custom/config_columns_sort?" + tableQuery),
            "indexes" => new("path", "/pages/custom/config_indexes?" + tableQuery),
            "joins" => new("path", "/pages/custom/add_join_columns?" + tableQuery),
            "batch" => new("path", "/pages/custom/batch_create_columns?" + tableQuery),
            "fields" => new("path", "/pages/custom/config_page_columns?" + Query("config_page_id", entityId)),
            "layout" => DetailLayoutNavigation(entityId),
            "table" => new("path", "/pages/yzp/config_table-detail-6191083005411328?" + Query("id", tableId)),
            "schema" => new("path", "/pages/custom/schema_sync?" + Query("projectId", actor.ProjectId) + (tableId.Length == 0 ? "" : "&" + Query("tableId", tableId))),
            "createTable" or "dropTable" or "addColumn" or "modifyColumn" or "dropColumn" => new("path",
                "/pages/custom/schema_sync?" + Query("projectId", actor.ProjectId) + "&" + Query("tableId", tableId)
                + "&" + Query("operation", action.Operation) + "&" + Query("objectId", entityId)),
            "generateTable" => new("metarillGenerateTable", ProjectId: actor.ProjectId) { GenerationTableId = entityId },
            "generatePage" => new("metarillGeneratePage", ProjectId: actor.ProjectId) { GenerationPageId = entityId },
            "copyPage" or "createPage" or "createMenu" => new("metarillRefresh", ProjectId: actor.ProjectId),
            _ => throw new InvalidOperationException("该按钮动作尚未移植，未执行任何操作。")
        };
    }

    internal static CompatibilityButtonResult DetailLayoutNavigation(string pageId) =>
        new("path", "/pages/custom/page_detail_layout?pageId=" + Uri.EscapeDataString(pageId));

    /// <summary>只接受正整数主键，不把路径、表达式或空主键传播到数据库查询。</summary>
    public static string RequireId(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id.ToString(CultureInfo.InvariantCulture) : throw new InvalidOperationException("请先保存对象，标识不能为空或无效。");
}

/// <summary>兼容旧按钮网关；数据库按钮和关联实体均在服务端重新读取，不执行客户端提交的实体。</summary>
public sealed class CompatibilityButtonBusiness(SqlRowStore store, HttpRuntimeAuthorization authorization, MetadataRegistry registry,
    ConfigurationActionsBusiness configurationActions, IBusinessButtonExecutionGuard execution, MetadataWorkbenchBusiness layouts)
{
    /// <summary>按钮 ID 是唯一动作入口，客户端只允许提供待核验的实体 ID。</summary>
    public async Task<CompatibilityButtonResult> ExecuteAsync(string buttonId, string? entityId, CancellationToken cancellationToken = default)
    {
        // 普通账号只从已发布目录选择固定拒绝提示，不查询请求指向的按钮或配置记录。
        if (!authorization.RequireActor().IsAdministrator && registry.Platform.ConfigButtons.Any(button =>
            button.TryGetProperty("id", out var id) && id.ToString() == buttonId &&
            button.TryGetProperty("sql", out var route) && route.ToString() == DetailLayoutRoute))
            layouts.RequireDetailLayoutAccess(writing: false);
        var actor = authorization.RequireAdministrator();
        var button = await RequireRowAsync("config_button", CompatibilityButtonPolicy.RequireId(buttonId), cancellationToken);
        return await ExecuteRegisteredAsync(actor, button, entityId, cancellationToken);
    }

    public const string ProjectRuntimeButtonId = "2069009428958547968";
    public const string ClearControlDetailButtonId = "2040725488384864258";
    public const string CustomPageMenuButtonId = "2122980145554919424";
    public const string CustomPageMenuRoute = "/admin/custom/config_custom_page/create_menu";
    internal const string DetailLayoutRoute = "/admin/custom/config_page/detail_layout";

    /// <summary>原详情按钮和兼容别名使用相同的登记、固定执行租约和菜单事务。</summary>
    public async Task<CompatibilityButtonResult> CreateCustomPageMenuAsync(string? pageId, string? directory,
        MenuWorkbenchBusiness menus, CancellationToken token)
    {
        await RequireRegisteredOperationAsync(CustomPageMenuButtonId, "createCustomPageMenu", token);
        if (string.IsNullOrWhiteSpace(pageId)) throw new BusinessRuleException(MenuWorkbenchBusiness.SaveFirstMenuPrompt);
        var id = CompatibilityButtonPolicy.RequireId(pageId);
        var actor = authorization.RequireAdministrator();
        return await execution.ExecuteAsync(registry.Platform.YzProjectId, CustomPageMenuButtonId, async () =>
            new CompatibilityButtonResult("metarillRefresh", ProjectId: actor.ProjectId,
                Configuration: await WriteWithOriginalReceiptAsync(() => menus.CreateCustomPageMenuAsync(id, directory, token),
                    "创建菜单", token, "菜单保存失败")), token);
    }

    /// <summary>复制表只有原功能表输入。当前按钮登记、网页身份及数据库项目都由服务端验证。</summary>
    public async Task CopyTableAsync(ConfigurationCopyTableRequest request, CancellationToken token)
    {
        await RequireRegisteredOperationAsync(PlatformTableCopy.ButtonId, "copyTable", token);
        await execution.ExecuteAsync(registry.Platform.YzProjectId, PlatformTableCopy.ButtonId, async () =>
        {
            await configurationActions.CopyTableAsync(request, token);
            return true;
        }, token);
    }

    /// <summary>原详情同步必须来自当前已登记的平台项目按钮，实际行权限由助手按目标项目重新认证。</summary>
    public Task RequireProjectRuntimeButtonAsync(CancellationToken cancellationToken) =>
        RequireRegisteredOperationAsync(ProjectRuntimeButtonId, "syncProjectRuntime", cancellationToken);

    /// <summary>原字段按钮按真实记录 ID 进入既有事务，保留按钮执行互斥，忽略客户端实体。</summary>
    public async Task<string> ClearControlDetailAsync(string? entityId, ConfigurationCandidatesBusiness candidates, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entityId)) throw new BusinessRuleException(ConfigurationCandidatesBusiness.MissingClearColumnId);
        var fieldId = long.Parse(CompatibilityButtonPolicy.RequireId(entityId), CultureInfo.InvariantCulture);
        await RequireRegisteredOperationAsync(ClearControlDetailButtonId, "clearControlDetail", cancellationToken);
        return await execution.ExecuteAsync(registry.Platform.YzProjectId, ClearControlDetailButtonId,
            () => candidates.ClearPageControlDetailAsync(fieldId, cancellationToken), cancellationToken);
    }

    /// <summary>原按钮须仍登记在对应平台页，并指向经过白名单检查的唯一动作。</summary>
    private async Task RequireRegisteredOperationAsync(string buttonId, string operation, CancellationToken token)
    {
        var actor = authorization.RequireAdministrator();
        var button = await RequireRowAsync("config_button", buttonId, token);
        var action = CompatibilityButtonPolicy.RequireAction(actor, registry, button);
        if (action.Operation != operation) throw new InvalidOperationException("原按钮配置已变化。");
    }

    /// <summary>首页旧接口别名同样必须对应数据库已登记按钮，不能借接口别名执行任意路由。</summary>
    public async Task<CompatibilityButtonResult> ExecuteLegacyAsync(string registeredRoute, string? entityId, CancellationToken cancellationToken = default)
    {
        var actor = registeredRoute == DetailLayoutRoute ? layouts.RequireDetailLayoutAccess(writing: false) : authorization.RequireAdministrator();
        var buttons = await store.ReadAsync("config_button", new Dictionary<string, object?> { ["yz_project_id"] = long.Parse(registry.Platform.YzProjectId), ["sql"] = registeredRoute }, cancellationToken);
        if (buttons.Count == 0) throw new InvalidOperationException("该按钮动作未登记或尚未移植，未执行任何操作。");
        var button = buttons.OrderBy(b => SqlRowStore.Id(b)).First();
        return await ExecuteRegisteredAsync(actor, button, entityId, cancellationToken);
    }

    /// <summary>重新核验白名单实体；导航返回指令，配置变更交由明确领域事务执行。</summary>
    private async Task<CompatibilityButtonResult> ExecuteRegisteredAsync(RuntimeActor actor, IReadOnlyDictionary<string, object?> button, string? entityId, CancellationToken cancellationToken)
    {
        var action = CompatibilityButtonPolicy.RequireAction(actor, registry, button);
        if (action.Operation is "copyPage" or "createPage" or "createMenu")
        {
            if (string.IsNullOrWhiteSpace(entityId)) throw new BusinessRuleException(action.Operation switch
            {
                "copyPage" => "页面ID不能为空",
                "createPage" => ConfigurationActionsBusiness.TableNotFound,
                _ => ConfigurationActionsBusiness.PageNotFound
            });
            var id = CompatibilityButtonPolicy.RequireId(entityId);
            // 写入事务只按当前项目查找并锁定源配置，沿用同一按钮租约及领域回执。
            return await execution.ExecuteAsync(registry.Platform.YzProjectId, SqlRowStore.Text(button, "id"), async () =>
            {
                var receipt = action.Operation switch
                {
                    "copyPage" => await WriteWithOriginalReceiptAsync(() => configurationActions.CopyPageAsync(id, cancellationToken),
                        "复制页面", cancellationToken),
                    "createPage" => await WriteWithOriginalReceiptAsync(() => configurationActions.CreatePageAsync(id, cancellationToken),
                        "创建页面", cancellationToken),
                    _ => await WriteWithOriginalReceiptAsync(() => configurationActions.CreateMenuAsync(id, cancellationToken),
                        "创建菜单", cancellationToken, "菜单保存失败")
                };
                return new CompatibilityButtonResult("metarillRefresh", ProjectId: actor.ProjectId, Configuration: receipt);
            }, cancellationToken);
        }
        if (action.Operation == "layout")
        {
            if (string.IsNullOrWhiteSpace(entityId)) throw new BusinessRuleException("请先保存页面再配置详情布局");
            var id = CompatibilityButtonPolicy.RequireId(entityId);
            // 布局导航与编辑器共用只读快照校验，成功后才返回原路径。
            return await execution.ExecuteAsync(registry.Platform.YzProjectId, SqlRowStore.Text(button, "id"), async () =>
            {
                await layouts.ValidateDetailLayoutOpenAsync(long.Parse(id, CultureInfo.InvariantCulture), cancellationToken);
                return CompatibilityButtonPolicy.DetailLayoutNavigation(id);
            }, cancellationToken);
        }
        // 按原工作台区分空标识；项目归属仍由统一导航守卫核验。
        var missingTableIdMessage = action.Operation switch
        {
            "indexes" => "配置表ID不能为空",
            "joins" => ConfigurationActionsBusiness.TableNotFound,
            _ => null
        };
        if (missingTableIdMessage is not null && string.IsNullOrWhiteSpace(entityId)) throw new BusinessRuleException(missingTableIdMessage);
        var entity = await RequireRowAsync(action.EntityTable, CompatibilityButtonPolicy.RequireId(entityId ?? ""), cancellationToken,
            originalMissingMessage: missingTableIdMessage is null ? null : ConfigurationActionsBusiness.TableNotFound);
        // 关联配置表也重新读库；实体自身项目正确不代表其关联主键可信。
        Dictionary<string, object?>? parent = null;
        if (action.EntityTable is "config_page" or "config_column") parent = await RequireRowAsync("config_table", CompatibilityButtonPolicy.RequireId(SqlRowStore.Text(entity, "config_table_id")), cancellationToken);
        // 原中央入口及旧直调别名使用同一真实按钮键，导航动作也保持原执行互斥边界。
        return await execution.ExecuteAsync(registry.Platform.YzProjectId, SqlRowStore.Text(button, "id"),
            () => Task.FromResult(CompatibilityButtonPolicy.Resolve(actor, action, entity, parent)), cancellationToken);
    }

    /// <summary>领域事务退出后按已登记动作返回可重试提示，菜单新增零行沿用原回执。</summary>
    private static async Task<ConfigurationActionReceipt> WriteWithOriginalReceiptAsync(
        Func<Task<ConfigurationActionReceipt>> write, string action, CancellationToken token, string? zeroWriteMessage = null)
    {
        try { return await write(); }
        catch (RecordWriteRejectedException error) when (error.Operation == RecordMutationOperation.Create &&
            DatabaseSession.WasRolledBackBeforeCommit(error) && !token.IsCancellationRequested)
        {
            throw new BusinessRuleException(zeroWriteMessage ?? $"{action}失败，请稍后重试");
        }
        catch (DbException error) when (DatabaseSession.WasRolledBackBeforeCommit(error) && !token.IsCancellationRequested)
        {
            throw new ConfigurationButtonStorageException($"{action}失败，请稍后重试", error);
        }
    }

    /// <summary>基础设施查询只使用明确主键，逻辑删除记录由仓储自动排除。</summary>
    private async Task<Dictionary<string, object?>> RequireRowAsync(string table, string id, CancellationToken cancellationToken,
        string? originalMissingMessage = null)
    {
        var row = (await store.ReadAsync(table, new Dictionary<string, object?> { ["id"] = long.Parse(id) }, cancellationToken)).SingleOrDefault();
        if (row is not null) return row;
        if (originalMissingMessage is not null) throw new BusinessRuleException(originalMissingMessage);
        throw new InvalidOperationException("按钮或配置对象不存在，可能已被删除。");
    }
}
