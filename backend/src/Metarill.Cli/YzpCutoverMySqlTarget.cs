using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Metarill.Core.Security;
using Metarill.Data;
using static Metarill.Cli.YzpCutoverWriteCommand;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

/// <summary>目标事务只读取固定平台表，仅写入计划编译的菜单、归属和角色授权字段。</summary>
internal sealed class YzpCutoverMySqlTarget(YzpCutoverWritePlan plan, DbConnection connection,
    DbTransaction transaction, MySqlDatabaseProvider provider, bool lockRows) : ITargetTransaction
{
    private static readonly string[] TargetTables = ["config_custom_page", "config_menu", "config_page", "config_table", "yz_role_permission"];
    private static readonly string[] PermissionTargets = ["config_menu_id", "config_page_id", "config_button_id"];
    private readonly SnowflakeIdGenerator ids = new();
    private bool verifiedTables;
    private string LockClause => lockRows ? " FOR UPDATE" : "";

    public async Task<State> ReadAsync(CancellationToken token)
    {
        if (!verifiedTables)
        {
            foreach (var table in TargetTables)
            {
                await YzpCutoverDataCommand.RequireSnapshotTableAsync(table, connection, transaction, provider, token);
                await using var primary = Command("SELECT COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE " +
                    "WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = @p0 AND CONSTRAINT_NAME = 'PRIMARY'", table);
                await using var reader = await primary.ExecuteReaderAsync(token);
                if (!await reader.ReadAsync(token) || reader.GetString(0) != "id" || await reader.ReadAsync(token))
                    throw new InvalidOperationException($"目标表 {table} 需要单列 id 主键。");
            }
            verifiedTables = true;
        }

        var liveSource = await YzpCutoverDataCommand.ReadSnapshotAsync(connection, transaction, provider, plan.Policy, upgraded: true, lockRows, token);
        if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(liveSource, YzpCutoverDataCommand.Json), plan.Source))
            throw new InvalidOperationException("原菜单、配置或授权快照与目标库当前数据不一致，请重新采集并转换。");
        var found = new Dictionary<(string, long), Dictionary<string, object?>>();
        foreach (var row in plan.Menus.Concat(plan.Owners))
        {
            var fields = row.Values.Keys.Append("delete_no").ToArray();
            await using var command = Command($"SELECT {Columns(fields)} FROM {Q(row.Table)} WHERE `id` = @p0" + LockClause, Text(row.Id));
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) continue;
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var index = 0; index < fields.Length; index++)
                values.Add(fields[index], reader.IsDBNull(index) ? null : Normalize(reader.GetValue(index), row.Values.GetValueOrDefault(fields[index])));
            if (await reader.ReadAsync(token)) throw new InvalidOperationException("目标配置标识重复。");
            found.Add((row.Table, row.Id), values);
        }
        return new(found, await ReadGrantsAsync(token));
    }

    private async Task<IReadOnlyList<FoundGrant>> ReadGrantsAsync(CancellationToken token)
    {
        var found = new List<FoundGrant>();
        var filters = string.Join(" OR ", PermissionTargets.Select(field => Q(field) + " IS NOT NULL"));
        var fields = Columns([.. PermissionTargets, "permission_values", "config_second_menu_id", "yz_project_id", "delete_no"]);
        foreach (var role in plan.Roles)
        {
            await using var command = Command($"SELECT {fields} FROM `yz_role_permission` WHERE `yz_role_id` = @p0 AND ({filters})" + LockClause, Text(role));
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var references = Enumerable.Range(0, PermissionTargets.Length).Where(index => !reader.IsDBNull(index)).ToArray();
                if (references.Length != 1) throw new InvalidOperationException($"角色 {role} 的已有授权引用多个资源。");
                var index = references[0];
                string Value(int ordinal) => reader.IsDBNull(ordinal) ? "" :
                    Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture) ?? "";
                found.Add(new(new(role, PermissionTargets[index], Id(Value(index)), Value(3)), Value(4), Value(5), !reader.IsDBNull(6)));
            }
        }
        return found;
    }

    public async Task WriteAsync(Pending changes, CancellationToken token)
    {
        foreach (var row in changes.Menus)
            await InsertAsync(row.Table, row.Id, row.Values, token);
        foreach (var assignment in changes.Owners)
        {
            var row = assignment.Row;
            var fields = assignment.From.Keys.ToArray();
            var set = string.Join(", ", fields.Select((field, index) => Q(field) + " = @p" + index));
            await using var command = Command($"UPDATE {Q(row.Table)} SET {set} WHERE `id` = @p{fields.Length} AND `delete_no` IS NULL",
                [.. fields.Select(field => row.Values[field]), Text(row.Id)]);
            await RequireOneAsync(command, token);
        }
        foreach (var grant in changes.Grants)
        {
            // 旧 Java 仅把空菜单键的权限行认作独立授权文档。0 不指向旧菜单，旧授权保持可读。
            var row = new Dictionary<string, object?>
            {
                ["yz_role_id"] = grant.Role, ["yz_project_id"] = Id(plan.Project), [grant.Column] = grant.Resource,
                ["permission_values"] = grant.Document, ["config_second_menu_id"] = "0",
            };
            await InsertAsync("yz_role_permission", ids.NextId(), row, token);
        }
    }

    public Task CommitAsync(CancellationToken token) => transaction.CommitAsync(token);

    private async Task InsertAsync(string table, long id, IReadOnlyDictionary<string, object?> values, CancellationToken token)
    {
        string[] fields = ["id", .. values.Keys];
        var arguments = string.Join(", ", fields.Select((_, index) => "@p" + index));
        await using var command = Command($"INSERT INTO {Q(table)} ({Columns(fields)}) VALUES ({arguments})", [id, .. values.Values]);
        await RequireOneAsync(command, token);
    }

    private static async Task RequireOneAsync(DbCommand command, CancellationToken token)
    {
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidOperationException("单条接管数据写入未确认影响一行。");
    }

    private DbCommand Command(string sql, params object?[] arguments)
    {
        var command = provider.CreateCommand(connection);
        command.Transaction = transaction;
        command.CommandText = sql;
        for (var index = 0; index < arguments.Length; index++)
        {
            var param = command.CreateParameter();
            param.ParameterName = "@p" + index;
            param.Value = arguments[index] ?? DBNull.Value;
            command.Parameters.Add(param);
        }
        return command;
    }

    private string Columns(IEnumerable<string> columns) => string.Join(", ", columns.Select(Q));
    private string Q(string column) => provider.QuoteIdentifier(column);
    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static object? Normalize(object value, object? expected) => expected switch
    {
        long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        int => Convert.ToInt32(value, CultureInfo.InvariantCulture),
        string => Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => value,
    };
}
