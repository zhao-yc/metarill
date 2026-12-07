using Metarill.Core.Metadata;

namespace Metarill.Data.Schema;

public enum SchemaOperationKind { CreateTable, AddColumn, ModifyColumn, DropTable, DropColumn }

/// <summary>定向计划绑定认证会话和稳定配置ID，物理名称及SQL由服务端解析。</summary>
public sealed record SchemaOperationScope(string ProjectId, long AccountId, long SessionId, SchemaOperationKind Kind, string ObjectId);
public sealed record SchemaOperationPreview(SchemaChangePlan Plan, string Confirmation);
public sealed class SchemaOperationRejectedException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

public sealed partial class SchemaService
{
    /// <summary>只反查被选中的实体表，按指定操作产生零条或一条 SQL。</summary>
    public async Task<SchemaOperationPreview> PreviewOperationAsync(SchemaOperationScope scope, MetadataCatalog catalog,
        CancellationToken token = default)
    {
        EnsureMySql();
        var desired = CompileOperation(scope, catalog, session.Options.ExpectedDatabase);
        await using var connection = session.Provider.CreateConnection(session.Options);
        await connection.OpenAsync(token);
        var identity = await ValidateTargetAsync(connection, token);
        RequireIndexDirectionSupport(connection, desired);
        var current = await ReadSchemaAsync(connection, [desired.Tables.Single().Name], token);
        var changes = CompareOperation(scope.Kind, current, desired);
        if (scope.Kind is SchemaOperationKind.DropTable or SchemaOperationKind.DropColumn)
            await ValidateDropAsync(connection, identity, scope.Kind, desired.Tables.Single(), changes.SingleOrDefault(), token);
        var pending = RegisterPlan(current, desired, changes, identity, scope);
        return new(pending.Plan, pending.Signature);
    }

    /// <summary>执行前重新编译当前元数据。会话、目标、动作、确认或定义变化都不能领取原计划。</summary>
    public async Task<SchemaApplyResult> ApplyOperationAsync(SchemaOperationScope scope, MetadataCatalog catalog, string planId,
        string confirmation, CancellationToken token = default)
    {
        EnsureMySql();
        if (!_pending.TryGetValue(planId, out var pending) || pending.LegacyCutover || pending.Operation != scope)
            throw new SchemaOperationRejectedException("操作计划不属于当前会话或指定配置，请重新预览。");
        if (!string.Equals(confirmation, pending.Signature, StringComparison.Ordinal))
            throw new SchemaOperationRejectedException("确认摘要与原结构计划不符。");
        if (pending.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new SchemaOperationRejectedException("操作计划已过期，请重新预览。");
        var fresh = CompileOperation(scope, catalog, session.Options.ExpectedDatabase);
        if (pending.Plan.DesiredFingerprint != MySqlSchemaPlanner.Fingerprint(fresh))
            throw new SchemaOperationRejectedException("配置结构在预览后发生变化，请重新预览。");
        return await ApplyPendingAsync(pending, token);
    }

    /// <summary>常规建表保留完整结构，字段操作只编译该配置和其受管物理附属列。</summary>
    internal static DatabaseSchema CompileOperation(SchemaOperationScope scope, MetadataCatalog catalog, string database)
    {
        if (scope.ProjectId != catalog.YzProjectId || scope.AccountId <= 0 || scope.SessionId <= 0)
            throw new SchemaOperationRejectedException("当前结构操作的项目或会话无效。");
        try
        {
            MySqlSchemaPlanner.ValidateTarget(catalog, database);
            var column = scope.Kind switch
            {
                SchemaOperationKind.CreateTable or SchemaOperationKind.DropTable => null,
                SchemaOperationKind.AddColumn or SchemaOperationKind.ModifyColumn or SchemaOperationKind.DropColumn =>
                    catalog.ConfigColumns.SingleOrDefault(item => item.Id == scope.ObjectId)
                        ?? throw new SchemaOperationRejectedException("指定字段不属于当前项目。"),
                _ => throw new SchemaOperationRejectedException("结构操作无效。")
            };
            var tableId = column?.ConfigTableId ?? scope.ObjectId;
            var table = catalog.ConfigTables.SingleOrDefault(item => item.Id == tableId);
            if (table is null || table.IsView != 0 || table.IsFunctionTable != 0)
                throw new SchemaOperationRejectedException("指定配置必须属于当前项目的实体表。");
            if (catalog.ConfigTables.Any(item => item.Id != table.Id && item.IsView == 0 && item.IsFunctionTable == 0 &&
                string.Equals(item.TableName, table.TableName, StringComparison.OrdinalIgnoreCase)))
                throw new SchemaOperationRejectedException("目标物理表对应多条配置，请先核对表配置。");
            if (scope.Kind == SchemaOperationKind.DropTable) return new(database, [new(table.TableName, [])]);
            if (column is null) return new(database, [MySqlSchemaPlanner.CompileTable(catalog, table)]);
            var deleting = scope.Kind == SchemaOperationKind.DropColumn;
            var columns = RelationStorageColumns.SelectPhysicalOperationColumns(catalog, table, column, deleting);
            if (columns.Any(item => item.ColumnName.Equals("id", StringComparison.OrdinalIgnoreCase)))
                throw new SchemaOperationRejectedException("主键变更需要独立迁移方案。");
            if (deleting && columns.Any(item => ProtectedDropColumns.Contains(item.ColumnName)))
                throw new SchemaOperationRejectedException("系统字段不能通过定向工具删除。");
            return new(database, [new(table.TableName, columns.Select(MySqlSchemaPlanner.CompileColumn).ToArray())]);
        }
        catch (InvalidOperationException error) when (error is not SchemaOperationRejectedException)
        {
            throw new SchemaOperationRejectedException(error.Message, error);
        }
    }

    /// <summary>现有实体表只核对建表结果，改列允许补齐该关系缺失的附属列。</summary>
    internal static IReadOnlyList<SchemaChange> CompareOperation(SchemaOperationKind kind, DatabaseSchema current, DatabaseSchema desired)
    {
        var expected = desired.Tables.Single();
        var actual = current.Tables.SingleOrDefault();
        if (kind == SchemaOperationKind.DropTable)
            return actual is null ? [] : [new("dropTable", expected.Name, null, $"DROP TABLE {MySqlSchemaPlanner.Quote(expected.Name)}")];
        if (kind != SchemaOperationKind.CreateTable && actual is null)
            throw new SchemaOperationRejectedException("目标实体表不存在，请先按表配置建表。");
        if (kind == SchemaOperationKind.DropColumn) return PlanDropColumns(actual!, expected.Columns);
        if (kind == SchemaOperationKind.ModifyColumn && !actual!.Columns.Any(column =>
                column.Name.Equals(expected.Columns[0].Name, StringComparison.OrdinalIgnoreCase)))
            throw new SchemaOperationRejectedException("目标字段尚未创建，请先使用增列入口。");
        IReadOnlyList<SchemaChange> changes;
        try { changes = MySqlSchemaPlanner.Compare(current, desired); }
        catch (InvalidOperationException error) { throw new SchemaOperationRejectedException(error.Message, error); }
        var expectedChange = kind switch
        {
            SchemaOperationKind.CreateTable => "createTable",
            SchemaOperationKind.AddColumn => "addColumn",
            SchemaOperationKind.ModifyColumn => "widenColumn",
            _ => throw new SchemaOperationRejectedException("结构操作无效。")
        };
        if (changes.Any(change => change.Kind != expectedChange &&
            !(kind == SchemaOperationKind.ModifyColumn && change.Kind == "addColumn" &&
                !string.Equals(change.Column, expected.Columns[0].Name, StringComparison.OrdinalIgnoreCase))))
            throw new SchemaOperationRejectedException("实际差异与指定结构操作不一致，请按正确范围重新预览。");
        return MySqlSchemaPlanner.GroupColumnChanges(expected, changes,
            kind == SchemaOperationKind.AddColumn ? "addColumns" : "modifyColumns");
    }

    /// <summary>增列和改列核验其余列及索引，避免把意外结构变化记为成功。</summary>
    private static void VerifyOutsideColumns(DatabaseSchema before, DatabaseSchema after, IEnumerable<string> names)
    {
        var targets = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        DatabaseSchema Outside(DatabaseSchema value) => value with
        {
            Tables = value.Tables.Select(table => table with
            {
                SnapshotDefinition = null, Columns = table.Columns.Where(column => !targets.Contains(column.Name)).ToArray()
            }).ToArray()
        };
        // 物理索引特征不进入旧公开 JSON，核验时额外比较，避免遗漏前缀或不可见等变化。
        static IEnumerable<string> UnsupportedIndexes(DatabaseSchema value) =>
            (value.Tables.Single().Indexes ?? []).Where(index => index.HasUnsupportedPhysicalFeatures)
                .Select(index => index.Name).Order(StringComparer.Ordinal);
        if (MySqlSchemaPlanner.Fingerprint(Outside(before)) != MySqlSchemaPlanner.Fingerprint(Outside(after)) ||
            !UnsupportedIndexes(before).SequenceEqual(UnsupportedIndexes(after), StringComparer.Ordinal))
            throw new InvalidOperationException("核验发现指定字段以外的结构变化。");
    }
}
