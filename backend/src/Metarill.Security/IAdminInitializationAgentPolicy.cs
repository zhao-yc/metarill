using Metarill.Runtime.Persistence;
namespace Metarill.Runtime.Security;

/// <summary>Agent 模块在账号已锁定的目标事务撤销授权，先于会话锁执行。</summary>
public interface IAdminInitializationAgentPolicy
{
    /// <summary>按账号读取并处理当前授权；不能自行提交事务，也不能读取其他账号的授权。</summary>
    Task PrepareAsync(SqlRowStore target,long accountId,CancellationToken token);

    /// <summary>识别应保留的防重放账本。默认不豁免任何非Web记录。</summary>
    bool IsRetainedReplayRecord(IReadOnlyDictionary<string,object?> row)=>false;

    /// <summary>识别可随密码重置撤销的 Agent 访问会话。</summary>
    bool IsAgentAccessSession(IReadOnlyDictionary<string,object?> row)=>false;
}
