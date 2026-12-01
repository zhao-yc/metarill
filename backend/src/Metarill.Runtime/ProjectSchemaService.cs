using System.Collections.Concurrent;
using Metarill.Data.Schema;
namespace Metarill.Runtime;

/// <summary>每个宿主维护自己的项目结构计划，避免跨宿主复用已释放连接或签名状态。</summary>
public sealed class ProjectSchemaService(TargetDatabaseSessions sessions,ISchemaChangeJournal journal)
{
    private readonly ConcurrentDictionary<string,SchemaService> schemas=new(StringComparer.Ordinal);
    public SchemaService Resolve(string projectId) => schemas.GetOrAdd(projectId, Create);

    /// <summary>同名连接可能使用不同主机别名，删表按数据库实际身份保护平台库。</summary>
    private SchemaService Create(string projectId)
    {
        var target = sessions.Resolve(projectId);
        var platform = sessions.Platform;
        var sameName = string.Equals(target.Options.ExpectedDatabase, platform.Options.ExpectedDatabase, StringComparison.OrdinalIgnoreCase);
        return new SchemaService(target, journal, protectedDropTableTarget: sameName ? new SchemaService(platform).InspectTargetIdentityAsync : null);
    }
}
