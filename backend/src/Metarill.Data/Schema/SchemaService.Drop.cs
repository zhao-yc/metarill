using System.Data.Common;
using System.Globalization;

namespace Metarill.Data.Schema;

public sealed partial class SchemaService
{
    private static readonly HashSet<string> ProtectedDropColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "delete_no", "import_no", "yz_project_id", "insert_time", "update_time",
        "insert_manager_id", "update_manager_id", "insert_manager_real_name", "update_manager_real_name",
        "insert_user_id", "update_user_id", "insert_user_name", "update_user_name"
    };

    /// <summary>删列预览拒绝会同时改变其他物理定义的列，已不存在的列返回零语句。</summary>
    private static IReadOnlyList<SchemaChange> PlanDropColumn(TableSchema table, string name)
    {
        var column = table.Columns.SingleOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (column is null) return [];
        if (column.PrimaryKey || column.Generated || table.Columns.Count <= 1)
            throw new SchemaOperationRejectedException("主键、由数据库维护的列或最后一列需要独立迁移。");
        if ((table.Indexes ?? []).Any(index => index.Columns.Contains(column.Name, StringComparer.OrdinalIgnoreCase)))
            throw new SchemaOperationRejectedException("该列属于已有索引，请先处理索引依赖。");
        _ = ProjectDropColumnDefinition(table, column.Name);
        return [new("dropColumn", table.Name, column.Name,
            $"ALTER TABLE {MySqlSchemaPlanner.Quote(table.Name)} DROP COLUMN {MySqlSchemaPlanner.Quote(column.Name)}")];
    }

    /// <summary>检查当前连接可见的依赖，确认时在同一目标连接取得结构锁后复查，外键检查始终保持启用。</summary>
    private async Task ValidateDropAsync(DbConnection connection, string identity, SchemaOperationKind kind, TableSchema target,
        SchemaChange? change, CancellationToken token)
    {
        if (kind == SchemaOperationKind.DropTable && protectedDropTableTarget is not null)
        {
            var mode = Convert.ToInt32(await ScalarAsync(connection, "SELECT @@lower_case_table_names", token), CultureInfo.InvariantCulture);
            var platform = await protectedDropTableTarget(token);
            if (platform.Fingerprint == TargetIdentity(identity, mode).Fingerprint)
                throw new SchemaOperationRejectedException("平台数据库不允许通过定向工具物理删表。");
        }

        if (change is null) return;
        if (Convert.ToInt32(await ScalarAsync(connection, "SELECT @@SESSION.foreign_key_checks", token), CultureInfo.InvariantCulture) != 1)
            throw new SchemaOperationRejectedException("删除结构时必须保持当前连接的外键检查开启。");

        const string outsideForeignKey = """
            SELECT EXISTS(SELECT 1 FROM information_schema.KEY_COLUMN_USAGE
            WHERE REFERENCED_TABLE_SCHEMA=DATABASE() AND REFERENCED_TABLE_NAME=@table
              AND (TABLE_SCHEMA<>DATABASE() OR TABLE_NAME<>@table))
            """;
        const string columnForeignKey = """
            SELECT EXISTS(SELECT 1 FROM information_schema.KEY_COLUMN_USAGE
            WHERE (REFERENCED_TABLE_SCHEMA=DATABASE() AND REFERENCED_TABLE_NAME=@table AND REFERENCED_COLUMN_NAME=@column)
               OR (TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND COLUMN_NAME=@column AND REFERENCED_TABLE_NAME IS NOT NULL))
            """;
        var foreignKey = change.Column is { } column
            ? await ScalarAsync(connection, columnForeignKey, token, ("@table", target.Name), ("@column", column))
            : await ScalarAsync(connection, outsideForeignKey, token, ("@table", target.Name));
        if (Convert.ToInt32(foreignKey, CultureInfo.InvariantCulture) != 0)
            throw new SchemaOperationRejectedException("目标存在外键依赖，请先处理依赖。");

        // MySQL只提供表级视图依赖。无法确认视图使用了哪一列时，保留该表的结构供确认后迁移。
        const string view = """
            SELECT EXISTS(SELECT 1 FROM information_schema.VIEW_TABLE_USAGE
            WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table)
            """;
        if (Convert.ToInt32(await ScalarAsync(connection, view, token, ("@table", target.Name)), CultureInfo.InvariantCulture) != 0)
            throw new SchemaOperationRejectedException("目标表存在可见视图依赖，请先处理依赖。");
    }

    /// <summary>按 MySQL 实际 DDL 投影只移除列定义。引用该列的约束或生成表达式需要独立审阅。</summary>
    private static string ProjectDropColumnDefinition(TableSchema table, string name)
    {
        if (table.SnapshotDefinition is null) throw new SchemaOperationRejectedException("无法核对当前表的完整定义。");
        var lines = table.SnapshotDefinition.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        var quoted = MySqlSchemaPlanner.Quote(name);
        var index = lines.FindIndex(1, line => line.TrimStart().StartsWith(quoted + " ", StringComparison.OrdinalIgnoreCase));
        if (index < 1 || index >= lines.Count - 1)
            throw new SchemaOperationRejectedException("无法从实际表定义中分离目标列。");
        lines.RemoveAt(index);
        // 首行是表名，列可能与表同名。其余行若引用列名，不能让 MySQL 连带修改约束或索引。
        if (lines.Skip(1).Any(line => line.Contains(quoted, StringComparison.OrdinalIgnoreCase)))
            throw new SchemaOperationRejectedException("目标列涉及其他结构定义，请先处理依赖。");
        if (lines[index].StartsWith(')') && lines[index - 1].EndsWith(','))
            lines[index - 1] = lines[index - 1][..^1];
        return string.Join('\n', lines);
    }

    /// <summary>实际结构须证明目标已消失；单列操作还需证明其余表定义未变。</summary>
    private static void VerifyDrop(PendingPlan pending, DatabaseSchema actual)
    {
        if (pending.Operation!.Kind == SchemaOperationKind.DropTable)
        {
            if (actual.Tables.Count != 0) throw new InvalidOperationException("删表后仍检测到目标表。");
            return;
        }
        var name = pending.Desired.Tables.Single().Columns.Single().Name;
        var after = actual.Tables.Single();
        if (after.Columns.Any(column => column.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("删列后仍检测到目标列。");
        VerifyOutsideColumn(pending.Before, actual, name);
        var change = pending.Plan.Changes.SingleOrDefault();
        var before = pending.Before.Tables.Single();
        var expected = change?.Column is { } removed ? ProjectDropColumnDefinition(before, removed) :
            before.SnapshotDefinition?.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (expected != after.SnapshotDefinition?.Replace("\r\n", "\n", StringComparison.Ordinal))
            throw new InvalidOperationException("删列后的表定义包含其他变化。");
    }
}
