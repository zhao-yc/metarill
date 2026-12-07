using System.Security.Cryptography;
using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Data.Schema;

public sealed record YzpCutoverSchemaReview(SchemaChangePlan Plan, string ServerIdentity,
    string PlatformSchemaFingerprint, string Confirmation, YzpCutoverDirectoryReview? DirectoryIds = null);

public sealed partial class SchemaService
{
    /// <summary>现场反查后编译固定接管 DDL，确认值绑定数据库身份、原结构、发布定义和物理布局。</summary>
    public async Task<YzpCutoverSchemaReview> PreviewYzpCutoverAsync(MetadataCatalog published, CancellationToken token = default)
    {
        EnsureMySql();
        if (string.IsNullOrWhiteSpace(expectedServerUuid))
            throw new InvalidOperationException("接管结构操作必须绑定 MySQL 服务器 UUID。");
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync(token);
        var identity = await ValidateTargetAsync(connection, token);
        var source = await ReadSchemaAsync(connection, YzpCutoverSchema.TableNames, token, requireExactNames: true);
        var plan = YzpCutoverSchema.Build(source, published);
        RequireIndexDirectionSupport(connection, plan.Desired);
        var directory = plan.Sql.Any(change => change.Kind == YzpCutoverSchema.DirectoryConversion)
            ? await ReadDirectoryReviewAsync(connection, token) : null;
        var statements = directory?.Normalization is { } normalization ? [normalization, .. plan.Sql] : plan.Sql;
        var pending = RegisterPlan(source, plan.Desired, statements, identity, cutoverPlatformFingerprint: plan.PlatformSchemaFingerprint,
            cutoverDirectory: directory?.Values);
        return new(pending.Plan, identity, plan.PlatformSchemaFingerprint, ConfirmCutover(pending), directory?.Values);
    }

    /// <summary>专用计划只接受同一现场重编译后的审查摘要，执行沿用既有结构锁、漂移检查与回执。</summary>
    public Task<SchemaApplyResult> ApplyYzpCutoverAsync(SchemaChangePlan plan, string confirmation, CancellationToken token = default)
    {
        EnsureMySql();
        if (!_pending.TryGetValue(plan.Id, out var pending) || !pending.LegacyCutover)
            throw new InvalidOperationException("接管结构计划不存在或已使用，请重新预览。");
        if (!string.Equals(ConfirmCutover(pending), confirmation, StringComparison.Ordinal))
            throw new InvalidOperationException("接管结构或目标已变化，请重新预览并审查摘要。");
        return ApplyPendingAsync(pending, token, Sign(plan));
    }

    /// <summary>预览 ID 可随进程改变，审批摘要仅绑定需要在执行前重新证明的结构证据。</summary>
    private static string ConfirmCutover(PendingPlan pending) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1,
            pending.Identity,
            pending.Plan.Provider,
            pending.Plan.Database,
            pending.Plan.BeforeFingerprint,
            pending.Plan.DesiredFingerprint,
            pending.CutoverPlatformFingerprint,
            pending.Plan.Changes,
            pending.CutoverDirectory,
            pending.Before.NoBackslashEscapes,
            pending.Before.NewTableIndexLayout,
            Existing = pending.Before.Tables.Select(table => new
            {
                table.Name, table.MySqlIndexLayout,
                CharacterWidths = table.Columns.Select(column => column.MySqlCharacterWidth),
            }),
        })));
}
