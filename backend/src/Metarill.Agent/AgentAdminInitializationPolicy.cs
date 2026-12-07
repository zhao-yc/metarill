using System.Globalization;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
namespace Metarill.Runtime.Agent;

/// <summary>密码重置时撤销目标账号的有效 Agent 授权，保留已消费凭据的防重放记录。</summary>
public sealed class AgentAdminInitializationPolicy:IAdminInitializationAgentPolicy
{
    /// <summary>刷新消费凭据只用于检测重放，不是可认证的Agent访问会话。</summary>
    public bool IsRetainedReplayRecord(IReadOnlyDictionary<string,object?> row)=>
        SqlRowStore.Text(row,"kind")=="agent_refresh_used"&&SqlRowStore.Id(row,"grant_id")>0;

    /// <summary>识别由 Agent 管理的访问会话，允许与 Web 会话一并撤销。</summary>
    public bool IsAgentAccessSession(IReadOnlyDictionary<string,object?> row)=>
        SqlRowStore.Text(row,"kind")=="agent"&&SqlRowStore.Id(row,"grant_id")>0;

    /// <summary>目标账号已锁定，在原事务内先撤销授权，再由账号初始化统一撤销会话。</summary>
    public async Task PrepareAsync(SqlRowStore target,long accountId,CancellationToken token)
    {
        if(target.Session.CurrentTransaction is null)throw new InvalidOperationException("Agent初始化检查必须加入目标事务。");
        var grants=await target.ReadForUpdateAsync("sys_agent_grant",new Dictionary<string,object?>{{"account_id",accountId}},token);
        var now=DateTime.UtcNow;
        foreach(var grant in grants.Where(grant=>SqlRowStore.Text(grant,"status")=="approved"&&(grant.GetValueOrDefault("refresh_expires_at") is not{} expiry
            ||Convert.ToDateTime(expiry,CultureInfo.InvariantCulture)>now)))
        {
            if(await AgentOAuthService.MarkGrantRevokedAsync(target,SqlRowStore.Id(grant),token)!=1)
                throw new InvalidOperationException("初始化时撤销 Agent 授权失败，请重试。");
        }
    }
}
