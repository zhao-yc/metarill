using System.Data.Common;
using System.Globalization;
using static Metarill.Cli.YzpCutoverLegacyMetadata;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverMySqlTarget
{
    // 旧关联或项目列可能仍为 VARCHAR。二进制文本比较避免与 BIGINT 联接时丢失雪花 ID 的低位。
    private const string ColumnJoin = "FROM config_column c JOIN config_table t ON CAST(t.id AS BINARY) = CAST(c.config_table_id AS BINARY) ";
    private const string ColumnScope = "WHERE CAST(t.yz_project_id AS BINARY) = CAST(@p0 AS BINARY) AND t.delete_no IS NULL AND c.delete_no IS NULL ";
    private const string PageFieldScope = "FROM config_page_column f JOIN config_page p ON CAST(p.id AS BINARY) = CAST(f.config_page_id AS BINARY) " +
        "WHERE CAST(p.yz_project_id AS BINARY) = CAST(@p0 AS BINARY) AND p.delete_no IS NULL AND f.delete_no IS NULL ";
    private const string IndexScope = "FROM config_index i JOIN config_table t ON CAST(t.id AS BINARY) = CAST(i.config_table_id AS BINARY) " +
        "WHERE CAST(t.yz_project_id AS BINARY) = CAST(@p0 AS BINARY) AND t.delete_no IS NULL AND i.delete_no IS NULL ";
    private const string IndexFieldScope = "FROM config_index_column f JOIN config_index i " +
        "ON CAST(i.id AS BINARY) = CAST(f.config_index_id AS BINARY) " +
        "JOIN config_table t ON CAST(t.id AS BINARY) = CAST(i.config_table_id AS BINARY) " +
        "WHERE CAST(t.yz_project_id AS BINARY) = CAST(@p0 AS BINARY) AND t.delete_no IS NULL AND i.delete_no IS NULL AND f.delete_no IS NULL ";

    /// <summary>沿活动的表或父页限定项目，执行前及提交前在同一事务锁定复读。</summary>
    private async Task<Snapshot> ReadLegacyMetadataAsync(CancellationToken token)
    {
        var project = Id(plan.Project);
        var observed = plan.Project == PlatformProjectId ? await ReadLocalPlatformTypesAsync(project, token) : [];
        var columns = new List<Column>();
        await using (var command = Command(
            "SELECT c.id,c.config_table_id,c.column_name,c.column_type,c.column_length,c.logical_type,c.precision,c.scale,c.yz_project_id " +
            ColumnJoin + ColumnScope + LockClause, project))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
            {
                var id = ReadId(reader, 0);
                columns.Add(new(id, ReadId(reader, 1), ReadText(reader, 2) ?? "", ReadText(reader, 3),
                    ReadText(reader, 4), ReadText(reader, 5), ReadNumber(reader, 6), ReadNumber(reader, 7), observed.GetValueOrDefault(id),
                    ReadText(reader, 8)));
            }

        var pageFields = new List<PageField>();
        await using (var command = Command(
            "SELECT f.id,f.config_page_id,CAST(f.yz_project_id AS CHAR) " +
            PageFieldScope + LockClause, project))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                pageFields.Add(new(ReadId(reader, 0), ReadId(reader, 1), ReadText(reader, 2)));

        var indexes = new List<IndexDefinition>();
        await using (var command = Command(
            "SELECT i.id,i.config_table_id,i.index_type,CAST(i.is_unique AS SIGNED),i.yz_project_id " +
            IndexScope + LockClause, project))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                indexes.Add(new(ReadId(reader, 0), ReadId(reader, 1), ReadText(reader, 2), ReadNumber(reader, 3), ReadText(reader, 4)));

        var indexFields = new List<IndexField>();
        await using (var command = Command(
            "SELECT f.id,f.config_index_id,i.config_table_id,f.config_column_id,f.yz_project_id " + IndexFieldScope + LockClause, project))
        await using (var reader = await command.ExecuteReaderAsync(token))
            while (await reader.ReadAsync(token))
                indexFields.Add(new(ReadId(reader, 0), ReadId(reader, 1), ReadId(reader, 2), ReadId(reader, 3), ReadText(reader, 4)));

        return new(columns, pageFields, indexes, indexFields);
    }

    /// <summary>自举项目的业务表在当前目标库。按实际表列核对旧控件声明与真实类型之间的差异。</summary>
    private async Task<Dictionary<long, PhysicalColumn>> ReadLocalPlatformTypesAsync(long project, CancellationToken token)
    {
        var types = new Dictionary<long, PhysicalColumn>();
        await using var command = Command(
            "SELECT c.id,p.DATA_TYPE,p.COLUMN_TYPE " + ColumnJoin +
            "JOIN information_schema.COLUMNS p ON p.TABLE_SCHEMA = DATABASE() " +
            "AND BINARY p.TABLE_NAME = BINARY t.table_name AND BINARY p.COLUMN_NAME = BINARY c.column_name " +
            ColumnScope + "AND COALESCE(c.is_virtual_column, 0) = 0", project);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            if (!types.TryAdd(ReadId(reader, 0), new(reader.GetString(1), reader.GetString(2))))
                throw new InvalidOperationException("平台物理字段匹配不唯一。");
        return types;
    }

    /// <summary>更新审查中的缺失标记。旧值逐列按二进制及 NULL 精确比较，拒绝覆盖竞态改动。</summary>
    private async Task WriteBackfillAsync(Backfill change, CancellationToken token, bool preserveUpdateTime = false)
    {
        var fields = change.To.Keys.ToArray();
        var set = string.Join(", ", fields.Select((field, index) => Q(field) + " = @p" + index));
        if (preserveUpdateTime) set += ", update_time = update_time";
        var before = string.Join(" AND ", fields.Select((field, index) =>
            $"CAST({Q(field)} AS BINARY) <=> CAST(@p{fields.Length + index + 1} AS BINARY)"));
        await using var command = Command(
            $"UPDATE {Q(change.Table)} SET {set} WHERE CAST(id AS BINARY) = CAST(@p{fields.Length} AS BINARY) AND delete_no IS NULL AND {before}",
            [.. fields.Select(field => change.To[field]), Id(change.Id), .. fields.Select(field => change.From[field])]);
        await RequireOneAsync(command, token);
    }

    private static long ReadId(DbDataReader reader, int ordinal) => Id(ReadText(reader, ordinal) ?? "");

    private static string? ReadText(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null :
        Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static int? ReadNumber(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null :
        Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
}
