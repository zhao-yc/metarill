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

    /// <summary>删列逐项核验实际列与依赖，同一关系的多个列合并成一条 ALTER。</summary>
    private static IReadOnlyList<SchemaChange> PlanDropColumns(TableSchema table, IReadOnlyList<ColumnSchema> selected)
    {
        var byName = table.Columns.ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
        var columns = selected.Where(column => byName.ContainsKey(column.Name)).Select(column => byName[column.Name]).ToArray();
        if (columns.Length == 0) return [];
        if (columns.Length == table.Columns.Count || columns.Any(column => column.PrimaryKey || column.Generated))
            throw new SchemaOperationRejectedException("主键、由数据库维护的列或最后一列需要独立迁移。");
        var names = columns.Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if ((table.Indexes ?? []).Any(index => index.Columns.Any(names.Contains)))
            throw new SchemaOperationRejectedException("目标列属于已有索引，请先处理索引依赖。");
        _ = ProjectDropColumnDefinition(table, names);
        var changes = columns.Select(column => new SchemaChange("dropColumn", table.Name, column.Name,
            $"ALTER TABLE {MySqlSchemaPlanner.Quote(table.Name)} DROP COLUMN {MySqlSchemaPlanner.Quote(column.Name)}")).ToArray();
        return MySqlSchemaPlanner.GroupColumnChanges(table, changes, "dropColumns");
    }

    /// <summary>多列使用预览中确认的结构名单；旧单列与删表继续沿用原字段。</summary>
    private static IReadOnlyList<string> DroppedColumnNames(SchemaChange? change) =>
        change?.AffectedColumns ?? (change?.Column is { } column ? [column] : []);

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
        if (kind == SchemaOperationKind.DropTable)
        {
            var foreignKey = await ScalarAsync(connection, outsideForeignKey, token, ("@table", target.Name));
            if (Convert.ToInt32(foreignKey, CultureInfo.InvariantCulture) != 0)
                throw new SchemaOperationRejectedException("目标存在外键依赖，请先处理依赖。");
        }
        foreach (var column in DroppedColumnNames(change))
        {
            var foreignKey = await ScalarAsync(connection, columnForeignKey, token, ("@table", target.Name), ("@column", column));
            if (Convert.ToInt32(foreignKey, CultureInfo.InvariantCulture) != 0)
                throw new SchemaOperationRejectedException("目标存在外键依赖，请先处理依赖。");
        }

        // MySQL只提供表级视图依赖。无法确认视图使用了哪一列时，保留该表的结构供确认后迁移。
        const string view = """
            SELECT EXISTS(SELECT 1 FROM information_schema.VIEW_TABLE_USAGE
            WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table)
            """;
        if (Convert.ToInt32(await ScalarAsync(connection, view, token, ("@table", target.Name)), CultureInfo.InvariantCulture) != 0)
            throw new SchemaOperationRejectedException("目标表存在可见视图依赖，请先处理依赖。");
    }

    /// <summary>按 MySQL 实际 DDL 投影只移除选定列定义；检查其余定义是否引用待删列。</summary>
    private static string ProjectDropColumnDefinition(TableSchema table, IEnumerable<string> names)
    {
        if (table.SnapshotDefinition is null) throw new SchemaOperationRejectedException("无法核对当前表的完整定义。");
        var lines = table.SnapshotDefinition.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        var quoted = names.Select(MySqlSchemaPlanner.Quote).ToArray();
        var indexes = quoted.Select(name => lines.FindIndex(1, line =>
            line.TrimStart().StartsWith(name + " ", StringComparison.OrdinalIgnoreCase))).ToHashSet();
        if (indexes.Count != quoted.Length || indexes.Contains(-1) || indexes.Contains(lines.Count - 1))
            throw new SchemaOperationRejectedException("无法从实际表定义中分离目标列。");

        var close = lines.FindIndex(1, line => line.StartsWith(')'));
        if (close < 2 || indexes.Any(index => index >= close))
            throw new SchemaOperationRejectedException("无法核对目标列所在的表定义。");
        var removeLast = indexes.Contains(close - 1);
        var kept = lines.Where((_, index) => !indexes.Contains(index)).ToList();
        // 首行是表名，列可能与表同名。其余行若引用目标列名，需要先处理其他结构。
        if (kept.Skip(1).Any(line => quoted.Any(name => line.Contains(name, StringComparison.OrdinalIgnoreCase))))
            throw new SchemaOperationRejectedException("目标列涉及其他结构定义，请先处理依赖。");
        var last = close - indexes.Count - 1;
        if (removeLast && kept[last].EndsWith(',')) kept[last] = kept[last][..^1];
        return string.Join('\n', kept);
    }

    /// <summary>实际结构须证明目标已消失；单列操作还需证明其余表定义未变。</summary>
    private static void VerifyDrop(PendingPlan pending, DatabaseSchema actual)
    {
        if (pending.Operation!.Kind == SchemaOperationKind.DropTable)
        {
            if (actual.Tables.Count != 0) throw new InvalidOperationException("删表后仍检测到目标表。");
            return;
        }
        var names = pending.Desired.Tables.Single().Columns.Select(column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var after = actual.Tables.Single();
        if (after.Columns.Any(column => names.Contains(column.Name)))
            throw new InvalidOperationException("删列后仍检测到目标列。");
        VerifyOutsideColumns(pending.Before, actual, names);
        var removed = DroppedColumnNames(pending.Plan.Changes.SingleOrDefault());
        var before = pending.Before.Tables.Single();
        var expected = removed.Count > 0 ? ProjectDropColumnDefinition(before, removed) :
            before.SnapshotDefinition?.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (expected != after.SnapshotDefinition?.Replace("\r\n", "\n", StringComparison.Ordinal))
            throw new InvalidOperationException("删列后的表定义包含其他变化。");
    }
}
