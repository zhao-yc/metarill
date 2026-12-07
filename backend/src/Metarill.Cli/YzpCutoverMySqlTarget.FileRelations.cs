using static Metarill.Cli.YzpCutoverFileRelations;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverMySqlTarget
{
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
