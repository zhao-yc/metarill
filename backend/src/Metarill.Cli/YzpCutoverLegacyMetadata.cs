using System.Globalization;
using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Cli;

/// <summary>用当前项目的旧声明推导接管标记，保留已有配置并拒绝无法证明的赋值。</summary>
internal static class YzpCutoverLegacyMetadata
{
    internal sealed record PhysicalColumn(string StoreType, string Declaration);
    internal sealed record Column(long Id, long Table, string Name, string? Physical, string? Length,
        string? Logical, int? Precision, int? Scale, PhysicalColumn? Observed = null, string? Project = null);
    internal sealed record PageField(long Id, long Page, string? Project);
    internal sealed record IndexDefinition(long Id, long Table, string? Type, int? Unique, string? Project = null);
    internal sealed record IndexField(long Id, long Index, long Table, long Column, string? Project);
    internal sealed record Snapshot(IReadOnlyList<Column> Columns, IReadOnlyList<PageField> PageFields, IReadOnlyList<IndexDefinition> Indexes,
        IReadOnlyList<IndexField>? IndexFields = null);
    internal sealed record Backfill(string Table, string Id, Dictionary<string, object?> From, Dictionary<string, object?> To, object Evidence);

    /// <summary>只采信发布文件明确声明的逻辑类型，避免 DTO 自动生成的 string 默认值成为回填依据。</summary>
    internal static IReadOnlyDictionary<(long Table, long Column, string Name), string> ReadPublishedTypes(byte[] published, string project)
    {
        using var document = JsonDocument.Parse(Encoding.UTF8.GetString(published).TrimStart('\uFEFF'));
        var types = new Dictionary<(long, long, string), string>();
        if (!document.RootElement.TryGetProperty("configColumns", out var columns)) return types;
        foreach (var column in columns.EnumerateArray())
        {
            if (TextProperty(column, "yzProjectId") != project ||
                column.TryGetProperty("deleteNo", out var deleted) && deleted.ValueKind != JsonValueKind.Null ||
                TextProperty(column, "logicalType") is not { } type) continue;
            if (!MetadataColumnTypePolicy.IsSupportedLogicalType(type))
                throw new InvalidOperationException("发布目录声明了未知的字段逻辑类型。");
            var table = YzpCutoverWritePlan.Id(TextProperty(column, "configTableId") ?? "");
            var id = YzpCutoverWritePlan.Id(TextProperty(column, "id") ?? "");
            var name = TextProperty(column, "columnName");
            if (string.IsNullOrWhiteSpace(name) || !types.TryAdd((table, id, name), type))
                throw new InvalidOperationException("发布目录的字段身份缺失或重复。");
        }
        return types;
    }

    /// <summary>仅为缺失标记生成赋值。审核摘要包含旧声明和决定归属的父记录身份。</summary>
    internal static IReadOnlyList<Backfill> Compare(string project,
        IReadOnlyDictionary<(long Table, long Column, string Name), string> published, Snapshot? source)
    {
        if (source is null) throw new InvalidOperationException("缺少旧元数据回填所需的当前读。");
        var changes = new List<Backfill>();
        foreach (var column in source.Columns.OrderBy(row => row.Id))
        {
            var from = new Dictionary<string, object?>();
            var to = new Dictionary<string, object?>();
            BindProject(project, "config_column", column.Id, column.Project, from, to);
            var logical = column.Logical;
            if (string.IsNullOrWhiteSpace(logical))
            {
                var publishedType = published.GetValueOrDefault((column.Table, column.Id, column.Name));
                logical = column.Observed is { } observed ? FromPhysical(observed.StoreType) :
                    string.IsNullOrWhiteSpace(column.Physical) ? publishedType : FromPhysical(column.Physical);
                if (logical is null || publishedType is not null && logical != publishedType)
                    throw Unresolved("config_column", column.Id, "原字段类型与发布声明不一致或缺少明确依据");
                from.Add("logical_type", column.Logical);
                to.Add("logical_type", logical);
            }
            if (!MetadataColumnTypePolicy.IsSupportedLogicalType(logical))
                throw Unresolved("config_column", column.Id, "已有逻辑类型无效");
            if (logical == "decimal")
            {
                if (column.Precision is int precision && column.Scale is int scale)
                {
                    if (!DecimalColumnShape.IsValid(precision, scale))
                        throw Unresolved("config_column", column.Id, "已有小数精度或位数无效");
                }
                else
                {
                    var shape = DecimalShape(column);
                    if (column.Precision is null) { from.Add("precision", null); to.Add("precision", shape.Precision); }
                    if (column.Scale is null) { from.Add("scale", null); to.Add("scale", shape.Scale); }
                }
            }
            if (to.Count > 0)
            {
                from.Add("config_table_id", Text(column.Table));
                changes.Add(new("config_column", Text(column.Id), from, to,
                    new { configTableId = Text(column.Table), column.Name, column.Physical, column.Length,
                        column.Logical, column.Precision, column.Scale, column.Observed }));
            }
        }
        foreach (var field in source.PageFields.OrderBy(row => row.Id))
        {
            if (field.Project == project) continue;
            if (field.Project is not null)
                throw Unresolved("config_page_column", field.Id, "页面字段项目与父页冲突");
            changes.Add(new("config_page_column", Text(field.Id), new() { ["yz_project_id"] = null, ["config_page_id"] = Text(field.Page) },
                new() { ["yz_project_id"] = project }, new { configPageId = Text(field.Page) }));
        }
        foreach (var index in source.Indexes.OrderBy(row => row.Id))
        {
            var from = new Dictionary<string, object?>();
            var to = new Dictionary<string, object?>();
            BindProject(project, "config_index", index.Id, index.Project, from, to);
            if (index.Unique is not (0 or 1))
            {
                var original = index.Type?.Trim().ToUpperInvariant();
                if (index.Unique is not null || original is not ("NORMAL" or "UNIQUE"))
                    throw Unresolved("config_index", index.Id, "索引唯一性标记无效或旧类型无法判定");
                from.Add("is_unique", null);
                to.Add("is_unique", original == "UNIQUE" ? 1 : 0);
            }
            if (to.Count > 0)
            {
                from.Add("config_table_id", Text(index.Table));
                changes.Add(new("config_index", Text(index.Id), from, to, new { configTableId = Text(index.Table), index.Type }));
            }
        }
        if (source.IndexFields is { Count: > 0 } indexFields)
        {
            var indexes = source.Indexes.ToDictionary(row => row.Id);
            var columns = source.Columns.ToDictionary(row => row.Id);
            foreach (var field in indexFields.OrderBy(row => row.Id))
            {
                if (!indexes.TryGetValue(field.Index, out var index) || index.Table != field.Table ||
                    !columns.TryGetValue(field.Column, out var column) || column.Table != field.Table)
                    throw Unresolved("config_index_column", field.Id, "索引和配置字段必须来自同一活动表");
                var from = new Dictionary<string, object?>();
                var to = new Dictionary<string, object?>();
                BindProject(project, "config_index_column", field.Id, field.Project, from, to);
                if (to.Count == 0) continue;
                from.Add("config_index_id", Text(field.Index));
                from.Add("config_column_id", Text(field.Column));
                changes.Add(new("config_index_column", Text(field.Id), from, to, new { configTableId = Text(field.Table) }));
            }
        }
        return changes;
    }

    /// <summary>只有缺失的项目列能按当前活动父级补齐，历史冲突值继续保留供核对。</summary>
    private static void BindProject(string project, string table, long id, string? existing,
        Dictionary<string, object?> from, Dictionary<string, object?> to)
    {
        if (existing == project) return;
        if (existing is not null) throw Unresolved(table, id, "项目归属与活动父记录冲突");
        from.Add("yz_project_id", null);
        to.Add("yz_project_id", project);
    }

    /// <summary>逐列核对写后的目标值，防止其它同样合法的类型或唯一性值被误判为已写入。</summary>
    internal static void Verify(IReadOnlyList<Backfill> changes, Snapshot? current)
    {
        if (changes.Count == 0) return;
        if (current is null) throw new InvalidOperationException("缺少旧元数据回填后的当前读。");

        var columns = current.Columns.ToDictionary(row => Text(row.Id));
        var pageFields = current.PageFields.ToDictionary(row => Text(row.Id));
        var indexes = current.Indexes.ToDictionary(row => Text(row.Id));
        var indexFields = (current.IndexFields ?? []).ToDictionary(row => Text(row.Id));
        foreach (var change in changes)
        {
            IReadOnlyDictionary<string, object?>? actual = change.Table switch
            {
                "config_column" when columns.TryGetValue(change.Id, out var column) => new Dictionary<string, object?>
                { ["logical_type"] = column.Logical, ["precision"] = column.Precision, ["scale"] = column.Scale,
                    ["yz_project_id"] = column.Project, ["config_table_id"] = Text(column.Table) },
                "config_page_column" when pageFields.TryGetValue(change.Id, out var pageField) => new Dictionary<string, object?>
                { ["yz_project_id"] = pageField.Project, ["config_page_id"] = Text(pageField.Page) },
                "config_index" when indexes.TryGetValue(change.Id, out var index) => new Dictionary<string, object?>
                { ["is_unique"] = index.Unique, ["yz_project_id"] = index.Project, ["config_table_id"] = Text(index.Table) },
                "config_index_column" when indexFields.TryGetValue(change.Id, out var field) => new Dictionary<string, object?>
                { ["yz_project_id"] = field.Project, ["config_index_id"] = Text(field.Index), ["config_column_id"] = Text(field.Column) },
                _ => null,
            };
            if (actual is null || change.To.Any(field => !Equals(actual[field.Key], field.Value)) ||
                change.From.Any(field => !change.To.ContainsKey(field.Key) && !Equals(actual[field.Key], field.Value)))
                throw Unresolved(change.Table, YzpCutoverWritePlan.Id(change.Id), "提交前回读与审核回填值不一致");
        }
    }

    /// <summary>小数位数依据旧长度，已有部分标记与旧声明不一致时停在预览阶段。</summary>
    private static DecimalColumnShape DecimalShape(Column column)
    {
        var physical = column.Physical?.Trim().ToLowerInvariant() ?? "";
        var hasInlineShape = physical.StartsWith("decimal(", StringComparison.Ordinal) ||
            physical.StartsWith("numeric(", StringComparison.Ordinal);
        var inline = hasInlineShape && physical.EndsWith(')') ? physical[(physical.IndexOf('(') + 1)..^1] : null;
        var physicalDeclaration = column.Observed?.Declaration;
        var observed = physicalDeclaration?.StartsWith("decimal(", StringComparison.Ordinal) == true &&
            physicalDeclaration.EndsWith(')') ? physicalDeclaration[8..^1] : null;
        var length = string.IsNullOrWhiteSpace(column.Length) ? inline ?? observed : column.Length;
        if (!DecimalColumnShape.TryParseLength(length, out var shape) ||
            hasInlineShape && (!DecimalColumnShape.TryParseLength(inline, out var declared) ||
                shape.Precision != declared.Precision || shape.Scale != declared.Scale) ||
            observed is not null && (!DecimalColumnShape.TryParseLength(observed, out var stored) ||
                shape.Precision != stored.Precision || shape.Scale != stored.Scale) ||
            column.Precision is int precision && precision != shape.Precision ||
            column.Scale is int scale && scale != shape.Scale)
            throw Unresolved("config_column", column.Id, "原小数长度缺失、无效或与已有精度冲突");
        return shape;
    }

    /// <summary>按明确的历史存储声明映射，独立保留普通整数、文本标识及双精度数值。</summary>
    private static string? FromPhysical(string physical)
    {
        var type = physical.Trim().ToLowerInvariant();
        return type switch
        {
            "bigint" or "int64" => "int64",
            "int" or "integer" or "tinyint" or "smallint" or "int32" => "int32",
            "decimal" or "numeric" => "decimal",
            "double" or "float" => "double",
            "nvarchar" or "varchar" or "char" or "nchar" or "text" or "tinytext" or "mediumtext" or "longtext" or "string" => "string",
            "date" => "date",
            "time" => "time",
            "datetime" or "timestamp" => "datetime",
            "bool" or "boolean" => "bool",
            "json" => "json",
            "binary" or "varbinary" or "blob" or "tinyblob" or "mediumblob" or "longblob" => "binary",
            "point" => "point",
            _ when MetadataColumnTypePolicy.TryTemporalPhysicalType(type, out var temporal, out _) => temporal,
            _ when InlineDecimal(type) => "decimal",
            _ => null,
        };
    }

    private static bool InlineDecimal(string type) =>
        (type.StartsWith("decimal(", StringComparison.Ordinal) || type.StartsWith("numeric(", StringComparison.Ordinal)) &&
        type.EndsWith(')') && DecimalColumnShape.TryParseLength(type[(type.IndexOf('(') + 1)..^1], out _);

    private static string? TextProperty(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static InvalidOperationException Unresolved(string table, long id, string reason) =>
        new($"接管元数据 {table}/{Text(id)} 需要核对。{reason}。");

    private static string Text(long id) => id.ToString(CultureInfo.InvariantCulture);
}
