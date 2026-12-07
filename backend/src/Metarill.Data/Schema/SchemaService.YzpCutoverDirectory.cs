using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Metarill.Core.Metadata;
using static Metarill.Data.Schema.YzpCutoverSchema;

namespace Metarill.Data.Schema;

/// <summary>按主键排序的原值与预期值摘要只用于确认，回执不公开实际值。</summary>
public sealed record YzpCutoverDirectoryReview(long RowCount, long NullCount, long EmptyCount, long IdCount,
    string BeforeSha256, string ExpectedSha256)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChildOrderSha256 { get; init; }
}

/// <summary>旧设备绑定，只回传表名、列名、行数与摘要。</summary>
public sealed record YzpCutoverReferenceReview(string Table, string Column, YzpCutoverDirectoryReview Values);

public sealed partial class SchemaService
{
    private sealed record ReferenceReview(YzpCutoverDirectoryReview Values, SchemaChange? Normalization);

    /// <summary>先核对值和依赖，再为确有空串的库生成精确的清理语句。</summary>
    private async Task<ReferenceReview> ReadReferenceReviewAsync(DbConnection connection, LegacyReference reference, CancellationToken token)
    {
        var values = await ReadReferenceValuesAsync(connection, reference, token);
        if (reference == ChildSortOrder)
        {
            var original = await ReadChildOrderAsync(connection, afterConversion: false, token);
            var numeric = await ReadChildOrderAsync(connection, afterConversion: true, token);
            if (original != numeric)
                throw new InvalidOperationException("子页排序号转为 INT 会改变已有父页面下的子页顺序，请核对原配置。");
            values = values with { ChildOrderSha256 = original };
        }
        var foreignKeys = await ScalarAsync(connection, """
            SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE
            WHERE (TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND COLUMN_NAME=@column AND REFERENCED_TABLE_NAME IS NOT NULL)
               OR (REFERENCED_TABLE_SCHEMA=DATABASE() AND REFERENCED_TABLE_NAME=@table AND REFERENCED_COLUMN_NAME=@column)
            """, token, ("@table", reference.Table), ("@column", reference.Column));
        if (Convert.ToInt64(foreignKeys, CultureInfo.InvariantCulture) != 0)
            throw new InvalidOperationException($"旧列 {reference.Description} 存在外键依赖，需先核对。");
        if (values.EmptyCount == 0 || reference.NormalizationKind is not { } normalizationKind) return new(values, null);

        await RequireReferenceCleanupVisibleAsync(connection, reference, token);
        var dependencies = await ScalarAsync(connection, """
            SELECT (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE EVENT_OBJECT_SCHEMA=DATABASE() AND EVENT_OBJECT_TABLE=@table)
                 + (SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table AND GENERATION_EXPRESSION <> '')
            """, token, ("@table", reference.Table));
        if (Convert.ToInt64(dependencies, CultureInfo.InvariantCulture) != 0)
            throw new InvalidOperationException($"原表 {reference.Table} 存在触发器或生成列，需先核对空值更新的副作用。");

        var referenceColumn = MySqlSchemaPlanner.Quote(reference.Column);
        var set = new List<string> { referenceColumn + " = NULL" };
        await using var command = session.Provider.CreateCommand(connection);
        command.CommandText = "SELECT COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() " +
            "AND TABLE_NAME=@table AND LOWER(EXTRA) LIKE '%on update%' ORDER BY ORDINAL_POSITION";
        AddParameters(command, [("@table", reference.Table)]);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var column = reader.GetString(0);
            MetadataValidation.RequireIdentifier(column);
            var name = MySqlSchemaPlanner.Quote(column);
            // 老表若有自动更新时间，显式赋原值以保留审计时间。
            set.Add($"{name} = {name}");
        }
        var table = MySqlSchemaPlanner.Quote(reference.Table);
        var sql = $"UPDATE {table} SET {string.Join(", ", set)} WHERE OCTET_LENGTH({referenceColumn}) = 0";
        return new(values, new(normalizationKind, reference.Table, reference.Column, sql));
    }

    /// <summary>MySQL 会隐藏无权限查看的触发器。清理空串前确认账号对本表具有触发器可见性。</summary>
    private async Task RequireReferenceCleanupVisibleAsync(DbConnection connection, LegacyReference reference, CancellationToken token)
    {
        var user = Convert.ToString(await ScalarAsync(connection, "SELECT CURRENT_USER()", token), CultureInfo.InvariantCulture) ?? "";
        var separator = user.LastIndexOf('@');
        if (separator < 0) throw new InvalidOperationException("无法核对空串清理涉及的触发器可见性。");
        var grantee = MySqlTextDefault.Format(user[..separator]) + "@" + MySqlTextDefault.Format(user[(separator + 1)..]);
        var visible = await ScalarAsync(connection, """
            SELECT EXISTS(SELECT 1 FROM information_schema.USER_PRIVILEGES WHERE GRANTEE=@grantee AND PRIVILEGE_TYPE='TRIGGER')
                OR EXISTS(SELECT 1 FROM information_schema.SCHEMA_PRIVILEGES WHERE GRANTEE=@grantee AND PRIVILEGE_TYPE='TRIGGER' AND TABLE_SCHEMA=DATABASE())
                OR EXISTS(SELECT 1 FROM information_schema.TABLE_PRIVILEGES WHERE GRANTEE=@grantee AND PRIVILEGE_TYPE='TRIGGER'
                    AND TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@table)
            """, token, ("@grantee", grantee), ("@table", reference.Table));
        if (Convert.ToInt32(visible, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException($"清理 {reference.Description} 的空串前，接管账号须能查验该表触发器。");
    }

    /// <summary>只读取两列。按固定整数文本编码逐行汇总，避免集合内存增长或雪花 ID 被转成浮点数。</summary>
    private async Task<YzpCutoverDirectoryReview> ReadReferenceValuesAsync(DbConnection connection, LegacyReference reference, CancellationToken token)
    {
        using var before = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var command = session.Provider.CreateCommand(connection);
        command.CommandText = $"SELECT CAST(id AS CHAR),CAST({MySqlSchemaPlanner.Quote(reference.Column)} AS CHAR) " +
            $"FROM {MySqlSchemaPlanner.Quote(reference.Table)} ORDER BY id";
        await using var reader = await command.ExecuteReaderAsync(token);
        long rows = 0, nulls = 0, empty = 0, valid = 0;
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetString(0);
            if (!IsLegacyReferenceId(id)) throw new InvalidOperationException($"原表 {reference.Table} 含无法审查的主键。");
            var value = reader.IsDBNull(1) ? null : reader.GetString(1);
            if (!reference.Nullable && string.IsNullOrEmpty(value))
                throw new InvalidOperationException($"旧列 {reference.Description} 的主键 {id} 对应值为空，必填列需先核对。");
            rows++;
            switch (value)
            {
                case null: nulls++; break;
                case "" when reference.NormalizationKind is not null: empty++; break;
                default:
                    if (!reference.AcceptsValue(value))
                        throw new InvalidOperationException($"旧列 {reference.Description} 的主键 {id} 对应值不能无损转换为{reference.ExpectedValue}。");
                    valid++;
                    break;
            }
            before.AppendData(Encoding.ASCII.GetBytes($"{id}\t{value ?? "-"}\n"));
            expected.AppendData(Encoding.ASCII.GetBytes($"{id}\t{(string.IsNullOrEmpty(value) ? "-" : value)}\n"));
        }
        return new(rows, nulls, empty, valid, Convert.ToHexStringLower(before.GetHashAndReset()), Convert.ToHexStringLower(expected.GetHashAndReset()));
    }

    /// <summary>对照 V8 的空值优先、字典序与 C# 的数值顺序。用父级和记录标识绑定回读，无须公开历史内容。</summary>
    private async Task<string> ReadChildOrderAsync(DbConnection connection, bool afterConversion, CancellationToken token)
    {
        const string number = "CAST(NULLIF(CAST(`sort_no` AS BINARY), X'') AS SIGNED)";
        const string original = "CAST(`sort_no` AS BINARY), `id`";
        var ordering = afterConversion ? $"{number} IS NULL, {number}, CAST(CAST(`id` AS CHAR) AS BINARY)" : original;
        await using var command = session.Provider.CreateCommand(connection);
        command.CommandText = "SELECT CAST(`id` AS CHAR),CAST(`parent_config_page_id` AS CHAR) FROM `config_child` " +
            "WHERE `delete_no` IS NULL ORDER BY `parent_config_page_id`, " + ordering;
        await using var reader = await command.ExecuteReaderAsync(token);
        using var order = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (await reader.ReadAsync(token))
        {
            var id = reader.GetString(0);
            var parent = reader.IsDBNull(1) ? null : reader.GetString(1);
            if (!IsLegacyReferenceId(id) || parent is not null && !IsLegacyReferenceId(parent))
                throw new InvalidOperationException("原子页表含无法审查的主键或父页面标识。");
            order.AppendData(Encoding.ASCII.GetBytes($"{parent ?? "-"}\t{id}\n"));
        }
        return Convert.ToHexStringLower(order.GetHashAndReset());
    }

    /// <summary>按表加锁、复核每个引用，记录已确认提交的清理或改型，支持按现场状态续跑。</summary>
    private async Task ApplyCutoverReferencesAsync(DbConnection connection, PendingPlan pending, Action applied, CancellationToken token)
    {
        var originalMode = Convert.ToString(await ScalarAsync(connection, "SELECT @@SESSION.sql_mode", token), CultureInfo.InvariantCulture) ?? "";
        var autoCommit = Convert.ToInt32(await ScalarAsync(connection, "SELECT @@SESSION.autocommit", token), CultureInfo.InvariantCulture);
        var modes = originalMode.Split(',', StringSplitOptions.RemoveEmptyEntries).Append("STRICT_ALL_TABLES").Distinct(StringComparer.Ordinal);
        var strictMode = string.Join(',', modes);
        var conversions = pending.Plan.Changes.Where(IsReferenceConversion).GroupBy(change => change.Table, StringComparer.Ordinal);
        try
        {
            await ExecuteAsync("SET SESSION sql_mode=@mode", token, ("@mode", strictMode));
            await ExecuteAsync("SET SESSION autocommit=0", token);
            foreach (var table in conversions)
            {
                var lockSql = $"LOCK TABLES {MySqlSchemaPlanner.Quote(table.Key)} WRITE";
                await ExecuteAsync(lockSql, token);

                var current = await ReadSchemaAsync(connection, [table.Key], token, requireExactNames: true);
                var oldTable = pending.Before.Tables.Single(row => row.Name == table.Key);
                if (current.Tables.SingleOrDefault()?.SnapshotDefinition != oldTable.SnapshotDefinition)
                    throw new InvalidOperationException($"原表 {table.Key} 的结构在加锁前发生变化，必须重新预览。");

                var completed = new List<SchemaChange>();
                foreach (var ddl in table)
                {
                    var reference = ReferenceFor(ddl);
                    var expected = pending.CutoverReferences!.Single(review => review.Table == reference.Table && review.Column == reference.Column).Values;
                    var normalization = pending.Plan.Changes.SingleOrDefault(change => change.Table == reference.Table &&
                        change.Column == reference.Column && change.Kind == reference.NormalizationKind);
                    var live = await ReadReferenceReviewAsync(connection, reference, token);
                    if (live.Values != expected || live.Normalization?.Sql != normalization?.Sql)
                        throw new InvalidOperationException($"旧列 {reference.Description} 的数据或清理范围在预览后发生变化，必须重新预览。");

                    if (normalization is not null)
                    {
                        if (await ExecuteAsync(normalization.Sql, token) != expected.EmptyCount)
                            throw new InvalidOperationException($"旧列 {reference.Description} 的空串更新数量与预览不符。");
                        await RequirePreservedIdsAsync(reference, expected);
                        await ExecuteAsync("COMMIT", token);
                        applied();
                    }
                    await ExecuteAsync(ddl.Sql, token);
                    applied();
                    // MySQL 改列可能释放表锁。重新锁定后核对全部原引用值。
                    await ExecuteAsync(lockSql, token);
                    await RequirePreservedIdsAsync(reference, expected);
                    completed.Add(ddl);
                    current = await ReadSchemaAsync(connection, [table.Key], token, requireExactNames: true);
                    VerifyExistingTables(pending.Before with { Tables = [oldTable] }, current, completed);
                }

                // 末次改列重新取锁后也核对同表先完成的列，覆盖中途锁释放窗口。
                foreach (var ddl in completed.Take(completed.Count - 1))
                {
                    var reference = ReferenceFor(ddl);
                    var expected = pending.CutoverReferences!.Single(review => review.Table == reference.Table &&
                        review.Column == reference.Column).Values;
                    await RequirePreservedIdsAsync(reference, expected);
                }
            }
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

        async Task RequirePreservedIdsAsync(LegacyReference reference, YzpCutoverDirectoryReview expected)
        {
            var after = await ReadReferenceValuesAsync(connection, reference, token);
            if (after.BeforeSha256 != expected.ExpectedSha256 || after.EmptyCount != 0 ||
                expected.ChildOrderSha256 is { } order && await ReadChildOrderAsync(connection, afterConversion: true, token) != order)
                throw new InvalidOperationException($"旧列 {reference.Description} 回读与审核数据不符。");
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
