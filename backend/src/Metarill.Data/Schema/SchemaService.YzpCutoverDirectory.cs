using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Metarill.Core.Metadata;
using static Metarill.Data.Schema.YzpCutoverSchema;

namespace Metarill.Data.Schema;

/// <summary>按主键排序的原值与预期值摘要只用于确认，回执不公开目录值。</summary>
public sealed record YzpCutoverDirectoryReview(long RowCount, long NullCount, long EmptyCount, long IdCount,
    string BeforeSha256, string ExpectedSha256);

public sealed partial class SchemaService
{
    private sealed record DirectoryReview(YzpCutoverDirectoryReview Values, SchemaChange? Normalization);

    /// <summary>先核对值和依赖，再为确有空串的库生成精确的清理语句。</summary>
    private async Task<DirectoryReview> ReadDirectoryReviewAsync(DbConnection connection, CancellationToken token)
    {
        var values = await ReadDirectoryValuesAsync(connection, token);
        var foreignKeys = await ScalarAsync(connection, """
            SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE
            WHERE (TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND COLUMN_NAME=@column AND REFERENCED_TABLE_NAME IS NOT NULL)
               OR (REFERENCED_TABLE_SCHEMA=DATABASE() AND REFERENCED_TABLE_NAME=@table AND REFERENCED_COLUMN_NAME=@column)
            """, token, ("@table", DirectoryTable), ("@column", DirectoryColumn));
        if (Convert.ToInt64(foreignKeys, CultureInfo.InvariantCulture) != 0)
            throw new InvalidOperationException("旧一级菜单列存在外键依赖，需先核对。");
        if (values.EmptyCount == 0) return new(values, null);

        await RequireDirectoryCleanupVisibleAsync(connection, token);
        var dependencies = await ScalarAsync(connection, """
            SELECT (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE EVENT_OBJECT_SCHEMA=DATABASE() AND EVENT_OBJECT_TABLE=@table)
                 + (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND GENERATION_EXPRESSION <> '')
            """, token, ("@table", DirectoryTable));
        if (Convert.ToInt64(dependencies, CultureInfo.InvariantCulture) != 0)
            throw new InvalidOperationException("原自定义页面表存在触发器或生成列，需先核对空值更新的副作用。");

        var set = new List<string> { MySqlSchemaPlanner.Quote(DirectoryColumn) + " = NULL" };
        await using var command = session.Provider.CreateCommand(connection);
        command.CommandText = "SELECT COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() " +
            "AND TABLE_NAME=@table AND LOWER(EXTRA) LIKE '%on update%' ORDER BY ORDINAL_POSITION";
        AddParameters(command, [("@table", DirectoryTable)]);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var column = reader.GetString(0);
            MetadataValidation.RequireIdentifier(column);
            var name = MySqlSchemaPlanner.Quote(column);
            // 老表若有自动更新时间，显式赋原值以保留审计时间。
            set.Add($"{name} = {name}");
        }
        var sql = $"UPDATE `{DirectoryTable}` SET {string.Join(", ", set)} WHERE OCTET_LENGTH(`{DirectoryColumn}`) = 0";
        return new(values, new(DirectoryNormalization, DirectoryTable, DirectoryColumn, sql));
    }

    /// <summary>MySQL 会隐藏无权限查看的触发器。清理空串前确认账号对本表具有触发器可见性。</summary>
    private async Task RequireDirectoryCleanupVisibleAsync(DbConnection connection, CancellationToken token)
    {
        var user = Convert.ToString(await ScalarAsync(connection, "SELECT CURRENT_USER()", token), CultureInfo.InvariantCulture) ?? "";
        var separator = user.LastIndexOf('@');
        if (separator < 0) throw new InvalidOperationException("无法核对旧目录列的触发器可见性。");
        var grantee = MySqlTextDefault.Format(user[..separator]) + "@" + MySqlTextDefault.Format(user[(separator + 1)..]);
        var visible = await ScalarAsync(connection, """
            SELECT EXISTS(SELECT 1 FROM information_schema.USER_PRIVILEGES WHERE GRANTEE=@grantee AND PRIVILEGE_TYPE='TRIGGER')
                OR EXISTS(SELECT 1 FROM information_schema.SCHEMA_PRIVILEGES WHERE GRANTEE=@grantee AND PRIVILEGE_TYPE='TRIGGER' AND TABLE_SCHEMA=DATABASE())
                OR EXISTS(SELECT 1 FROM information_schema.TABLE_PRIVILEGES WHERE GRANTEE=@grantee AND PRIVILEGE_TYPE='TRIGGER'
                    AND TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table)
            """, token, ("@grantee", grantee), ("@table", DirectoryTable));
        if (Convert.ToInt32(visible, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException("清理原一级菜单空值前，接管账号须能查验该表触发器。");
    }

    /// <summary>只读取两列。按固定整数文本编码逐行汇总，避免集合内存增长或雪花 ID 被转成浮点数。</summary>
    private async Task<YzpCutoverDirectoryReview> ReadDirectoryValuesAsync(DbConnection connection, CancellationToken token)
    {
        using var before = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var command = session.Provider.CreateCommand(connection);
        command.CommandText = $"SELECT CAST(id AS CHAR),CAST(`{DirectoryColumn}` AS CHAR) FROM `{DirectoryTable}` ORDER BY id";
        await using var reader = await command.ExecuteReaderAsync(token);
        long rows = 0, nulls = 0, empty = 0, valid = 0;
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetString(0);
            if (!IsDirectoryId(id)) throw new InvalidOperationException("旧目录数据含无效的页面主键。");
            var value = reader.IsDBNull(1) ? null : reader.GetString(1);
            rows++;
            switch (value)
            {
                case null: nulls++; break;
                case "": empty++; break;
                default:
                    if (!IsDirectoryId(value))
                        throw new InvalidOperationException($"自定义页面 {id} 的旧一级菜单值不能无损转换为正有符号 BIGINT。");
                    valid++;
                    break;
            }
            before.AppendData(Encoding.ASCII.GetBytes($"{id}\t{value ?? "-"}\n"));
            expected.AppendData(Encoding.ASCII.GetBytes($"{id}\t{(string.IsNullOrEmpty(value) ? "-" : value)}\n"));
        }
        return new(rows, nulls, empty, valid, Convert.ToHexStringLower(before.GetHashAndReset()), Convert.ToHexStringLower(expected.GetHashAndReset()));
    }

    /// <summary>在同一表锁内重核原值、提交可恢复的空串清理，再执行唯一一条不可回滚的改型 DDL。</summary>
    private async Task ApplyCutoverDirectoryAsync(DbConnection connection, PendingPlan pending, Action applied, CancellationToken token)
    {
        var ddl = pending.Plan.Changes.Single(change => change.Kind == DirectoryConversion);
        var normalization = pending.Plan.Changes.SingleOrDefault(change => change.Kind == DirectoryNormalization);
        var originalMode = Convert.ToString(await ScalarAsync(connection, "SELECT @@SESSION.sql_mode", token), CultureInfo.InvariantCulture) ?? "";
        var autoCommit = Convert.ToInt32(await ScalarAsync(connection, "SELECT @@SESSION.autocommit", token), CultureInfo.InvariantCulture);
        var modes = originalMode.Split(',', StringSplitOptions.RemoveEmptyEntries).Append("STRICT_ALL_TABLES").Distinct(StringComparer.Ordinal);
        var strictMode = string.Join(',', modes);
        var lockSql = $"LOCK TABLES `{DirectoryTable}` WRITE";
        var expected = pending.CutoverDirectory!;
        try
        {
            await ExecuteAsync("SET SESSION sql_mode=@mode", token, ("@mode", strictMode));
            await ExecuteAsync("SET SESSION autocommit=0", token);
            await ExecuteAsync(lockSql, token);

            var current = await ReadSchemaAsync(connection, [DirectoryTable], token, requireExactNames: true);
            var oldTable = pending.Before.Tables.Single(table => table.Name == DirectoryTable);
            if (current.Tables.SingleOrDefault()?.SnapshotDefinition != oldTable.SnapshotDefinition)
                throw new InvalidOperationException("旧一级菜单列结构在加锁前发生变化，必须重新预览。");
            var live = await ReadDirectoryReviewAsync(connection, token);
            if (live.Values != expected || live.Normalization?.Sql != normalization?.Sql)
                throw new InvalidOperationException("旧一级菜单列的数据或清理范围在预览后发生变化，必须重新预览。");

            if (normalization is not null)
            {
                if (await ExecuteAsync(normalization.Sql, token) != expected.EmptyCount)
                    throw new InvalidOperationException("旧一级菜单空值更新数量与预览不符。");
                await RequirePreservedIdsAsync();
                await ExecuteAsync("COMMIT", token);
                applied();
            }
            await ExecuteAsync(ddl.Sql, token);
            applied();
            // MySQL 的改列可能释放显式表锁。再次锁定后核对全部原目录值。
            await ExecuteAsync(lockSql, token);
            await RequirePreservedIdsAsync();
        }
        finally
        {
            if (connection.State == System.Data.ConnectionState.Open)
            {
                await ExecuteAsync("ROLLBACK", CancellationToken.None);
                await ExecuteAsync("UNLOCK TABLES", CancellationToken.None);
                await ExecuteAsync("SET SESSION autocommit=@value", CancellationToken.None, ("@value", autoCommit));
                await ExecuteAsync("SET SESSION sql_mode=@mode", CancellationToken.None, ("@mode", originalMode));
            }
        }

        async Task RequirePreservedIdsAsync()
        {
            var after = await ReadDirectoryValuesAsync(connection, token);
            if (after.BeforeSha256 != expected.ExpectedSha256 || after.EmptyCount != 0)
                throw new InvalidOperationException("一级菜单目录 ID 回读与审核数据不符。");
        }

        async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string, object)[] parameters)
        {
            await using var command = session.Provider.CreateCommand(connection);
            command.CommandText = sql;
            AddParameters(command, parameters);
            return await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
