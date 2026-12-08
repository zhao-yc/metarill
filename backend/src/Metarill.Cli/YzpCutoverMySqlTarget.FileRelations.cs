using System.Globalization;
using static Metarill.Cli.YzpCutoverFileObjects;
using static Metarill.Cli.YzpCutoverFileRelations;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverMySqlTarget
{
    /// <summary>切换前及提交前都从实际目标根核对活动旧文件，纯 C# 文件不进入旧附件清单。</summary>
    private async Task<ReadyInventory?> RequireLegacyFileObjectsReadyAsync(CancellationToken token)
    {
        await YzpCutoverDataCommand.RequireSnapshotTableAsync("yz_file_library", connection, transaction, provider, token);
        var project = Id(plan.Project);
        const string scope = "FROM yz_file_library WHERE yz_project_id=@p0 " +
            "AND CAST(yz_project_id AS BINARY)=CAST(@p0 AS BINARY) AND delete_no IS NULL AND ";
        await using (var pending = Command("SELECT id " + scope + YzpCutoverFileCommand.LegacyReady + " LIMIT 1" + LockClause, project))
            if (await pending.ExecuteScalarAsync(token) is not null)
                throw new InvalidOperationException("原项目仍有已完成的旧附件，请先通过 files-preview 和 files-apply 接管对象。");

        await using (var shape = Command("SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() " +
            "AND BINARY TABLE_NAME='yz_file_library' AND COLUMN_NAME IN ('provider_code','original_name')"))
        {
            var legacyColumnCount = Convert.ToInt32(await shape.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);
            if (legacyColumnCount == 0) return null;
            if (legacyColumnCount != 2) throw new InvalidOperationException("原文件库列不完整，请先核对接管结构。");
        }

        var rows = new List<ReadyObject>();
        await using (var command = Command("SELECT id,storage_key,size,sha256 " + scope +
            "BINARY status='ready' AND (provider_code IS NOT NULL OR original_name IS NOT NULL) ORDER BY id" + LockClause, project))
        await using (var files = await command.ExecuteReaderAsync(token))
            while (await files.ReadAsync(token))
                rows.Add(new(Text(ReadId(files, 0)), ReadText(files, 1), files.IsDBNull(2) ? null : files.GetInt64(2), ReadText(files, 3)));

        return rows.Count == 0 ? null : await VerifyReadyObjectsAsync(
            YzpCutoverFileCommand.ReadTargetRoot(settingsPath, plan.Project), rows, token);
    }

    /// <summary>字段存在性先核对。全新 C# 库没有旧字段，保留其自身目录和引用。</summary>
    private async Task<IReadOnlyList<FileRow>> ReadLegacyFileRelationsAsync(CancellationToken token)
    {
        var rows = new List<FileRow>();
        foreach (var shape in Tables)
        {
            var columns = new HashSet<string>(StringComparer.Ordinal);
            await using (var definition = Command("SELECT COLUMN_NAME FROM information_schema.COLUMNS " +
                "WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = @p0", shape.Table))
            await using (var reader = await definition.ExecuteReaderAsync(token))
                while (await reader.ReadAsync(token)) columns.Add(reader.GetString(0));

            var legacy = shape.Fields.Count(field => columns.Contains(field.Legacy));
            if (shape.Fields.Any(field => !columns.Contains(field.Current)) || legacy != 0 && legacy != shape.Fields.Count)
                throw new InvalidOperationException($"文件库表 {shape.Table} 的接管字段不完整，请先核对结构计划。");
            if (legacy == 0) continue;

            var fields = shape.Fields.SelectMany(field => new[] { field.Legacy, field.Current }).Append("yz_project_id");
            var projection = (shape.Table == "yz_file_ref" ? fields.Append("file_id") : fields).ToArray();
            await using var command = Command($"SELECT id, {Columns(projection)} FROM {Q(shape.Table)} " +
                "WHERE yz_project_id = @p0 AND CAST(yz_project_id AS BINARY) = CAST(@p0 AS BINARY) " +
                "AND delete_no IS NULL ORDER BY id" + LockClause, Id(plan.Project));
            await using var records = await command.ExecuteReaderAsync(token);
            while (await records.ReadAsync(token))
            {
                var values = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var index = 0; index < projection.Length; index++)
                    values.Add(projection[index], ReadText(records, index + 1));
                rows.Add(new(shape.Table, Text(ReadId(records, 0)), values));
            }
        }
        return rows;
    }
}
