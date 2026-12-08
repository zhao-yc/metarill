using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Metadata;

namespace Metarill.Data.Schema;

public sealed record YzpCutoverSchemaReview(SchemaChangePlan Plan, string ServerIdentity,
    string PlatformSchemaFingerprint, string Confirmation, YzpCutoverDirectoryReview? DirectoryIds = null,
    IReadOnlyList<YzpCutoverReferenceReview>? DeviceReferenceIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] YzpCutoverChildSortReview? ChildSortOrder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] YzpCutoverButtonTypeReview? ButtonType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<YzpCutoverReferenceReview>? PlatformReferenceIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<YzpCutoverColumnOptionReview>? ColumnOptionText = null);

/// <summary>原排序号的无损改型证据。顺序摘要覆盖活动子页及其父页面。</summary>
public sealed record YzpCutoverChildSortReview(long RowCount, long NullCount, long EmptyCount, long NumberCount,
    string BeforeSha256, string ExpectedSha256, string OrderSha256);

/// <summary>仅记录旧按钮类型改型的行数及主键原值和预期值摘要。</summary>
public sealed record YzpCutoverButtonTypeReview(long RowCount, long NullCount, long EmptyCount, long NumberCount,
    string BeforeSha256, string ExpectedSha256);

/// <summary>配置选项转文本的行数及按主键核对的数值摘要。</summary>
public sealed record YzpCutoverColumnOptionReview(string Column, long RowCount, long NullCount, long NumberCount,
    string BeforeSha256, string ExpectedSha256);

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
        var references = new List<YzpCutoverReferenceReview>();
        var statements = new List<SchemaChange>();
        foreach (var change in plan.Sql)
        {
            if (YzpCutoverSchema.IsReferenceConversion(change))
            {
                var reference = YzpCutoverSchema.ReferenceFor(change);
                var review = await ReadReferenceReviewAsync(connection, reference, token);
                references.Add(new(reference.Table, reference.Column, review.Values));
                if (review.Normalization is { } normalization) statements.Add(normalization);
            }
            statements.Add(change);
        }
        var pending = RegisterPlan(source, plan.Desired, statements, identity, cutoverPlatformFingerprint: plan.PlatformSchemaFingerprint,
            cutoverReferences: references.AsReadOnly());
        var directory = references.SingleOrDefault(review => review.Table == YzpCutoverSchema.DirectoryTable &&
            review.Column == YzpCutoverSchema.DirectoryColumn)?.Values;
        var devices = references.Where(review => review.Table is "yz_manager_devices" or "yz_manager_devices_project").ToArray();
        // 子页顺序及类型各自按具体列找回。排序号和子页 ID 可在同一预览中改型。
        var sort = ValuesFor(YzpCutoverSchema.ChildSortOrder);
        var button = ValuesFor(YzpCutoverSchema.ButtonType);
        var platform = references.Where(review => YzpCutoverSchema.PlatformReferences.Any(reference =>
            reference.Table == review.Table && reference.Column == review.Column)).ToArray();
        var options = references.Where(review => YzpCutoverSchema.IsColumnOption(review.Table, review.Column))
            .Select(review => new YzpCutoverColumnOptionReview(review.Column, review.Values.RowCount, review.Values.NullCount,
                review.Values.IdCount, review.Values.BeforeSha256, review.Values.ExpectedSha256)).ToArray();
        return new(pending.Plan, identity, plan.PlatformSchemaFingerprint, ConfirmCutover(pending), directory,
            devices.Length == 0 ? null : devices,
            sort is null ? null : new(sort.RowCount, sort.NullCount, sort.EmptyCount, sort.IdCount,
                sort.BeforeSha256, sort.ExpectedSha256, sort.ChildOrderSha256!),
            button is null ? null : new(button.RowCount, button.NullCount, button.EmptyCount, button.IdCount,
                button.BeforeSha256, button.ExpectedSha256),
            platform.Length == 0 ? null : platform,
            options.Length == 0 ? null : options);

        YzpCutoverDirectoryReview? ValuesFor(YzpCutoverSchema.LegacyReference column) =>
            references.SingleOrDefault(review => review.Table == column.Table && review.Column == column.Column)?.Values;
    }

    /// <summary>借用已持有元数据锁的目标事务，只读核对基础表。显式切换还重算完整结构计划。</summary>
    internal async Task VerifyYzpCutoverFoundationsAsync(DbTransaction transaction, DatabaseSchema expected, CancellationToken token,
        MetadataCatalog? publishedPhysicalModel = null)
    {
        EnsureMySql();
        var connection = transaction.Connection ?? throw new InvalidOperationException("缺少模板切换的目标事务连接。");
        var expectedNames = expected.Tables.Select(table => table.Name);
        var tableNames = publishedPhysicalModel is null ? expectedNames : expectedNames.Union(YzpCutoverSchema.TableNames, StringComparer.Ordinal);
        var current = await ReadSchemaAsync(connection, tableNames.ToArray(), token,
            transaction, requireExactNames: true);
        foreach (var table in expected.Tables)
        {
            var actual = current.Tables.SingleOrDefault(found => found.Name == table.Name) ??
                throw new InvalidOperationException($"缺少基础表 {table.Name}，请先完成结构接管。");
            if (table.Name == YzpCutoverSchema.LoginAuditTable)
                YzpCutoverSchema.VerifyLoginAuditReady(table, actual);
            else if (table.Name == YzpCutoverSchema.AccountTable)
                YzpCutoverSchema.VerifyAccountReady(table, actual);
            else if (table.Name is YzpCutoverSchema.RoleTable or YzpCutoverSchema.RolePermissionTable)
                YzpCutoverSchema.VerifyRoleStorageReady(table, actual);
            else
                _ = YzpCutoverSchema.CompareFoundation(current, table, actual);
        }
        if (publishedPhysicalModel is null) return;

        var plan = YzpCutoverSchema.Build(current, publishedPhysicalModel);
        if (plan.Changes.FirstOrDefault() is { } pending)
        {
            var name = pending.Column is null ? pending.Table : $"{pending.Table}.{pending.Column}";
            throw new InvalidOperationException($"仍有 {plan.Changes.Count} 项接管结构变更未执行，首项为 {name}。请先完成结构接管再切换模板。");
        }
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
            Version = 9,
            pending.Identity,
            pending.Plan.Provider,
            pending.Plan.Database,
            pending.Plan.BeforeFingerprint,
            pending.Plan.DesiredFingerprint,
            pending.CutoverPlatformFingerprint,
            pending.Plan.Changes,
            pending.CutoverReferences,
            pending.Before.NoBackslashEscapes,
            pending.Before.NewTableIndexLayout,
            Existing = pending.Before.Tables.Select(table => new
            {
                table.Name, table.MySqlIndexLayout,
                CharacterWidths = table.Columns.Select(column => column.MySqlCharacterWidth),
            }),
        })));
}
