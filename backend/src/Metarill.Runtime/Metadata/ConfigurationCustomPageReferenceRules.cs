using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>保留真实角色授权引用，配置页和 MCP 共用同一项目锁后的检查。</summary>
internal static class ConfigurationCustomPageReferenceRules
{
    /// <summary>原一级菜单字段仅可引用同项目、同后台的活动根目录。</summary>
    internal static async Task RequireDirectoryAsync(SqlRowStore store, long project, long admin, long directory,
        CancellationToken token)
    {
        var root = (await store.ReadProjectedForUpdateAsync("config_menu", ["kind", "parent_menu_id"],
            new Dictionary<string, object?> { ["id"] = directory, ["yz_project_id"] = project,
                ["yz_admin_type_id"] = admin }, token)).SingleOrDefault();
        if (root is null || SqlRowStore.Text(root, "kind") != "DIRECTORY" || SqlRowStore.Id(root, "parent_menu_id") != 0)
            throw new BusinessRuleException("请选择当前后台的一级菜单。");
    }

    /// <summary>权限先由角色工作台明确撤销。损坏的授权记录不能被解释为空授权。</summary>
    internal static async Task RequireNoActionGrantAsync(SqlRowStore store, long id, IReadOnlySet<string>? disabled,
        CancellationToken token)
    {
        var rows = await store.ReadForUpdateAsync("yz_role_permission", new Dictionary<string, object?> { ["config_page_id"] = id }, token);
        foreach (var row in rows)
        {
            if (disabled is null || IncludesDisabledGrant(SqlRowStore.Text(row, "permission_values"), disabled))
                throw new BusinessRuleException("自定义页面仍有角色动作授权，请先在角色权限工作台撤销相关授权。");
        }
    }

    /// <summary>存在活动按钮时，页面必须留在原后台，先处理按钮和关联角色。</summary>
    internal static async Task RequireMovablePageAsync(SqlRowStore store, long pageId, CancellationToken token)
    {
        if ((await store.ReadForUpdateAsync("config_button", new Dictionary<string, object?> { ["config_custom_page_id"] = pageId }, token)).Count > 0)
            throw new BusinessRuleException("自定义页面仍有按钮引用，请先处理关联按钮。");
        await RequireNoActionGrantAsync(store, pageId, null, token);
    }

    /// <summary>注销按钮前必须从角色工作台撤销活动授权。</summary>
    internal static async Task RequireDeletableButtonAsync(SqlRowStore store, long buttonId, CancellationToken token)
    {
        if ((await store.ReadForUpdateAsync("yz_role_permission", new Dictionary<string, object?> { ["config_button_id"] = buttonId }, token)).Count > 0)
            throw new BusinessRuleException("自定义按钮仍有角色授权，请先在角色权限工作台撤销。");
    }

    private static bool IncludesDisabledGrant(string value, IReadOnlySet<string> disabled)
    {
        try
        {
            var actions = JsonSerializer.Deserialize<string[]>(value);
            return actions is null || actions.Any(action => action == "is_all" || disabled.Contains(action));
        }
        catch (JsonException) { return true; }
    }
}
