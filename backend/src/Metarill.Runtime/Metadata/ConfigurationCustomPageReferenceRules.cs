using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>保留真实角色授权引用，配置页和 MCP 共用同一项目锁后的检查。</summary>
internal static class ConfigurationCustomPageReferenceRules
{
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
