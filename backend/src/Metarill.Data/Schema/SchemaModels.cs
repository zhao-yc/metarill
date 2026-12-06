using System.Text.Json.Serialization;

namespace Metarill.Data.Schema;

public sealed record ColumnSchema(string Name, string StoreType, bool Nullable, bool PrimaryKey = false, string? DefaultSql = null, bool Generated = false)
{
    // MySQL 的无约束列为 null。显式 SRID 0 仍是约束，必须进入快照与指纹。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint? SpatialReferenceId { get; init; }
    // 受管改列继续使用原物理属性，公开快照仍由 SHOW CREATE 展示这些属性。
    internal MySqlColumnAttributes? MySqlAttributes { get; init; }
    // 仅供规划。字符集名和排序规则继续由公开物理快照记录。
    internal int? MySqlCharacterWidth { get; init; }
}
internal sealed record MySqlColumnAttributes(string? CharacterSet, string? Collation, string Comment);
/// <summary>索引方向逐列绑定；null沿用全ASC，旧快照JSON及摘要不因新增能力改变。</summary>
public sealed record IndexSchema(string Name, bool Unique, IReadOnlyList<string> Columns)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Directions { get; init; }
    // 仅用于物理比较，旧反查 JSON 保持原形状。完整物理定义仍由表的 SHOW CREATE 记录。
    internal bool HasUnsupportedPhysicalFeatures { get; init; }

    /// <summary>比较普通索引定义。索引名称单独处理，字段顺序和方向共同决定定义。</summary>
    public bool HasSameDefinition(IndexSchema other) =>
        Unique == other.Unique && Columns.SequenceEqual(other.Columns, StringComparer.OrdinalIgnoreCase) &&
        IndexDirectionRules.Read(this).SequenceEqual(IndexDirectionRules.Read(other), StringComparer.Ordinal);
}
public sealed record TableSchema(string Name, IReadOnlyList<ColumnSchema> Columns, string? SnapshotDefinition = null, IReadOnlyList<IndexSchema>? Indexes = null)
{
    internal MySqlIndexLayout? MySqlIndexLayout { get; init; }
}

/// <summary>页大小限定整个索引键；旧行格式还对单个索引字段施加长度上限。</summary>
internal sealed record MySqlIndexLayout(int? DefaultCharacterWidth, int PageSize, string RowFormat)
{
    internal const int MaximumKeyBytes = 3072;
    internal int KeyLimit => PageSize switch { 4096 => 768, 8192 => 1536, _ => MaximumKeyBytes };
    internal int KeyPartLimit => RowFormat.Equals("Compact", StringComparison.OrdinalIgnoreCase) ||
        RowFormat.Equals("Redundant", StringComparison.OrdinalIgnoreCase) ? 767 : KeyLimit;
}
public sealed record DatabaseSchema(string Database, IReadOnlyList<TableSchema> Tables)
{
    internal bool NoBackslashEscapes { get; init; }
    // 尚未创建的表没有物理行格式，建表预检以目标实例的默认值为准。
    internal MySqlIndexLayout? NewTableIndexLayout { get; init; }
}
/// <summary>适配器只读反查结果及其结构指纹，不包含可执行变更计划。</summary>
public sealed record SchemaInspectionSnapshot(string Provider, DatabaseSchema Schema, string Fingerprint);
public sealed record SchemaChange(string Kind, string Table, string? Column, string Sql)
{
    // 多列必须作为同一条 ALTER TABLE，预览和审计明确显示实际涉及的列。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? AffectedColumns { get; init; }
}
public sealed record SchemaChangePlan(string Id, string Provider, string Database, string BeforeFingerprint, string DesiredFingerprint, IReadOnlyList<SchemaChange> Changes);
public sealed record SchemaApplyResult(string PlanId, string Database, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, bool Succeeded, int AppliedStatements, string? Error);

/// <summary>MySQL DDL 会隐式提交；异常必须保留已应用语句数量，不能声称整体回滚。</summary>
public sealed class SchemaApplyException(SchemaApplyResult result, Exception inner) : Exception("结构执行失败；请检查记录并重新预览，已执行 DDL 可能已经生效。", inner)
{
    public SchemaApplyResult Result { get; } = result;
}
