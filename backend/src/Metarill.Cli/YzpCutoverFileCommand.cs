using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Metarill.Data;
using Metarill.Runtime.Files;
using MySqlConnector;
using static Metarill.Cli.YzpCutoverFileObjects;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

/// <summary>按实例、项目和实际对象字节审核原文件接管，只有确认后的单个事务才能切换文件行。</summary>
internal static class YzpCutoverFileCommand
{
    internal const string LegacyReady = "BINARY status = 'READY'";
    internal static readonly TimeSpan FileOperationTimeout = TimeSpan.FromMinutes(15);
    private const string Projection = "id,yz_project_id,status,provider_code,access_mode,object_key,storage_locator_json,original_name," +
        "size_bytes,owner_yz_manager_id,hash_value,name,content_type,size,owner_id,storage_key,sha256";
    private static readonly string[] LegacyColumns = ["provider_code", "object_key", "storage_locator_json", "original_name",
        "size_bytes", "owner_yz_manager_id", "hash_value"];

    internal sealed record Review(PhysicalDatabaseIdentity Target, string Project, string TargetRootSha256, IReadOnlyList<Change> Files);

    internal static async Task<int> RunAsync(string[] args, TextWriter output)
    {
        var apply = args[1] == "files-apply";
        if (args.Length != (apply ? 10 : 8) || args[2] != "--settings" || args[4] != "--server-uuid" || args[6] != "--project-id" ||
            !Guid.TryParseExact(args[5], "D", out var uuid) || uuid == Guid.Empty ||
            apply && (args[8] != "--confirm-sha" || args[9].Length != 64 || args[9].Any(value => !Uri.IsHexDigit(value))))
            throw new ArgumentException("用法：metarill cutover files-preview 或 files-apply --settings 私有配置.json --server-uuid MySQL服务器UUID --project-id 项目ID；files-apply 追加 --confirm-sha 审核摘要。");
        var project = Id(args[7]);
        var options = YzpCutoverSchemaCommand.ReadDatabaseSettings(args[3]);
        var roots = ReadRoots(args[3], args[7]);
        using var deadline = new CancellationTokenSource(FileOperationTimeout);
        var token = deadline.Token;
        var provider = new MySqlDatabaseProvider();
        try
        {
            await using var connection = (MySqlConnection)provider.CreateConnection(options);
            await connection.OpenAsync(token);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: !apply, cancellationToken: token);
            var identity = await provider.ReadPhysicalDatabaseIdentityAsync(options, transaction, token);
            if (identity.ServerId != uuid.ToString("D"))
                throw new InvalidOperationException("MySQL 服务器身份与调用方审查范围不符。");

            var target = new Target(connection, transaction, provider, apply);
            var pending = new List<Prepared>();
            foreach (var row in await target.ReadAsync(project, token))
                pending.Add(await PrepareAsync(identity, row, roots, token));
            var review = new Review(identity, args[7], Digest(Encoding.UTF8.GetBytes(roots.Target)),
                pending.Select(item => item.Evidence).ToArray());
            var confirmation = ReviewDigest(review);
            if (apply)
            {
                RequireConfirmation(review, args[9]);
                // 全部对象先校验并放置在私有根目录。数据库失败后保留已核对副本供同键重试。
                foreach (var item in pending) await CopyAsync(item, roots.Target, token);
                foreach (var item in pending) await target.WriteAsync(project, item, token);
                await transaction.CommitAsync(token);
            }
            output.WriteLine(JsonSerializer.Serialize(new { reviewSha256 = confirmation, applied = apply, review }, YzpCutoverDataCommand.Json));
            return 0;
        }
        catch (Exception error) when (error is DbException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("旧文件接管未确认完成。请核对私有源副本、目标存储及数据库后重新预览；若提交时断开，结果以重新读取为准。");
        }
    }

    internal static string ReviewDigest(Review review) => Digest(JsonSerializer.SerializeToUtf8Bytes(review, YzpCutoverDataCommand.Json));

    internal static void RequireConfirmation(Review review, string supplied)
    {
        if (ReviewDigest(review) != supplied)
            throw new InvalidOperationException("旧文件或目标已变化，请按当前对象和数据库重新预览。");
    }

    /// <summary>源目录和应用的正式对象根必须是不同的独立路径，避免混用文件。</summary>
    internal static Roots ReadRoots(string path, string project)
    {
        _ = Id(project);
        using var settings = JsonDocument.Parse(File.ReadAllBytes(path));
        var metarill = settings.RootElement.GetProperty("Metarill");
        _ = metarill.TryGetProperty("CutoverFiles", out var source);
        var target = ReadTargetRoot(metarill, source, project);
        var local = source.ValueKind == JsonValueKind.Object && source.TryGetProperty("LegacyLocalRoot", out var localPath) &&
            localPath.GetString() is { } localValue ? Normalize(localValue) : null;
        var export = source.ValueKind == JsonValueKind.Object && source.TryGetProperty("ExportRoot", out var exportPath) &&
            exportPath.GetString() is { } exportValue ? Normalize(exportValue) : null;
        foreach (var input in new[] { local, export }.OfType<string>())
            if (Within(input, target) || Within(target, input))
                throw new InvalidOperationException("旧文件源目录和目标文件根目录不能重叠。");
        return new(target, local, export);

        static bool Within(string parent, string candidate)
        {
            var relative = Path.GetRelativePath(parent, candidate);
            return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !Path.IsPathRooted(relative);
        }
    }

    /// <summary>数据切换只解析应用实际目标根，旧文件源目录可以在正文接管后离线。</summary>
    internal static string ReadTargetRoot(string path, string project)
    {
        using var settings = JsonDocument.Parse(File.ReadAllBytes(path));
        var metarill = settings.RootElement.GetProperty("Metarill");
        _ = metarill.TryGetProperty("CutoverFiles", out var source);
        return ReadTargetRoot(metarill, source, project);
    }

    private static string ReadTargetRoot(JsonElement metarill, JsonElement source, string project)
    {
        _ = Id(project);
        if (source.ValueKind == JsonValueKind.Object && source.TryGetProperty("TargetRoot", out var target))
            return Normalize(target.GetString());
        var root = Normalize(metarill.TryGetProperty("Files", out var files) && files.ValueKind == JsonValueKind.Object &&
            files.TryGetProperty("RootDirectory", out var fileRoot) ? fileRoot.GetString() : null);
        // 与平台宿主的文件项目隔离相同；独立宿主通过 TargetRoot 声明自己的实际根。
        return project == PlatformProjectId ? root : Normalize(Path.Combine(root, "projects", project));
    }

    private static string Normalize(string? root) => string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)
        ? throw new InvalidOperationException("旧文件接管的存储根目录须配置为绝对路径。")
        : FileValidation.RequireStorageRoot(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));

    private sealed class Target(DbConnection connection, DbTransaction transaction, MySqlDatabaseProvider provider, bool apply)
    {
        private string LockClause => apply ? " FOR UPDATE" : "";

        internal async Task<IReadOnlyList<LegacyFile>> ReadAsync(long project, CancellationToken token)
        {
            await YzpCutoverDataCommand.RequireSnapshotTableAsync("yz_project", connection, transaction, provider, token);
            await using (var scope = Command("SELECT id FROM yz_project WHERE id=@p0 AND delete_no IS NULL" + LockClause, project))
                if (await scope.ExecuteScalarAsync(token) is null)
                    throw new InvalidOperationException("指定项目不存在或已删除。");
            await YzpCutoverDataCommand.RequireSnapshotTableAsync("yz_file_library", connection, transaction, provider, token);
            var columns = new HashSet<string>(StringComparer.Ordinal);
            long nameCapacity = 0;
            await using (var shape = Command("SELECT COLUMN_NAME, CHARACTER_MAXIMUM_LENGTH FROM information_schema.COLUMNS " +
                "WHERE TABLE_SCHEMA=DATABASE() AND BINARY TABLE_NAME='yz_file_library'"))
            await using (var reader = await shape.ExecuteReaderAsync(token))
            {
                while (await reader.ReadAsync(token))
                {
                    var column = reader.GetString(0);
                    columns.Add(column);
                    if (column == "name" && !reader.IsDBNull(1)) nameCapacity = reader.GetInt64(1);
                }
            }
            if (LegacyColumns.All(column => !columns.Contains(column))) return [];
            if (Projection.Split(',').Any(column => !columns.Contains(column)))
                throw new InvalidOperationException("文件库接管字段不完整，请先完成结构预览与补列。");

            var rows = new List<LegacyFile>();
            await using var command = Command($"SELECT {Projection} FROM yz_file_library WHERE yz_project_id=@p0 " +
                "AND CAST(yz_project_id AS BINARY)=CAST(@p0 AS BINARY) AND delete_no IS NULL AND " + LegacyReady + " ORDER BY id" + LockClause, project);
            await using var files = await command.ExecuteReaderAsync(token);
            while (await files.ReadAsync(token)) rows.Add(Read(files));
            // 目标列先具备完整容量，再审核或复制正文，避免长显示名在末段导致整批失败。
            if (rows.Count != 0 && nameCapacity < LegacyDisplayNameCapacity)
                throw new InvalidOperationException("文件库显示名称列 yz_file_library.name 容量不足，请先完成结构预览与扩宽。");
            if (rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != rows.Count)
                throw new InvalidOperationException("旧文件库含重复的文件 ID。");
            return rows;
        }

        internal async Task WriteAsync(long project, Prepared item, CancellationToken token)
        {
            var fields = item.Target;
            var id = Id(item.Original.Id);
            // 原保留列由同一事务锁定。只写 C# 文件字段和当前状态，不删除旧定位或改变原权限。
            await using (var command = Command("UPDATE yz_file_library SET name=@p0,content_type=@p1,size=@p2,owner_id=@p3," +
                "storage_key=@p4,sha256=@p5,status='ready',update_time=update_time WHERE id=@p6 AND yz_project_id=@p7 " +
                "AND delete_no IS NULL AND " + LegacyReady, fields.Name, fields.ContentType, fields.Size, fields.OwnerId,
                fields.StorageKey, fields.Sha256, id, project))
                if (await command.ExecuteNonQueryAsync(token) != 1)
                    throw new InvalidOperationException($"接管文件 {item.Original.Id} 的原行已变化。");
            await using var read = Command($"SELECT {Projection} FROM yz_file_library WHERE id=@p0 AND delete_no IS NULL FOR UPDATE", id);
            await using var reader = await read.ExecuteReaderAsync(token);
            var expected = item.Original with { Status = "ready", Current = fields };
            if (!await reader.ReadAsync(token) || Read(reader) != expected || await reader.ReadAsync(token))
                throw new InvalidOperationException($"接管文件 {item.Original.Id} 的提交前回读不一致。");
        }

        private static LegacyFile Read(DbDataReader row)
        {
            string? Text(int index) => row.IsDBNull(index) ? null : Convert.ToString(row.GetValue(index), CultureInfo.InvariantCulture);
            long? Number(int index) => row.IsDBNull(index) ? null : Convert.ToInt64(row.GetValue(index), CultureInfo.InvariantCulture);
            return new(Text(0) ?? "", Text(1) ?? "", Text(2) ?? "", Text(3) ?? "", Text(4) ?? "", Text(5) ?? "", Text(6) ?? "",
                Text(7) ?? "", Number(8) ?? -1, Number(9), Text(10), new(Text(11), Text(12), Number(13), Number(14), Text(15), Text(16)));
        }

        private DbCommand Command(string sql, params object?[] args)
        {
            var command = provider.CreateCommand(connection);
            command.Transaction = transaction;
            command.CommandText = sql;
            for (var index = 0; index < args.Length; index++)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@p" + index;
                parameter.Value = args[index] ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
            return command;
        }
    }
}
