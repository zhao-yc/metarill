using Metarill.Core.Contracts;

namespace Metarill.Data;

/// <summary>定制导入在同一个业务事务内执行，业务拒绝回滚后仍保留原响应。</summary>
public static class CustomPageImport
{
    /// <summary>只有业务成功且事务已提交时才返回成功，非成功响应触发本批回滚。</summary>
    public static async Task<R<object?>> RunAsync(DatabaseSession session, Func<Task<R<object?>>> import,
        CancellationToken cancellationToken)
    {
        try
        {
            return await session.InTransactionAsync(async () =>
            {
                var reply = await import();
                if (reply.Code != 200) throw new RejectedImport(reply);
                return reply;
            }, cancellationToken);
        }
        catch (RejectedImport rejected)
        {
            return rejected.Reply;
        }
    }

    private sealed class RejectedImport(R<object?> reply) : Exception
    {
        public R<object?> Reply { get; } = reply;
    }
}
