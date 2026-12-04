using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Data.Schema;

/// <summary>只读逻辑草案。符号ID不是配置ID，不能用于保存、DDL执行或代码生成授权。</summary>
public sealed record SchemaImportDraft(SchemaImportInspection Source, MetadataCatalog LogicalMetadata, IReadOnlyList<SchemaImportIssue> Issues)
{
    public bool ColumnsAndIndexesRepresentable => Issues.Count == 0;
    public bool UsesDraftIdentifiers => true;
}

/// <summary>物理类型必须能经既有逻辑编译器无损往返，未知类型/默认值不能回退成字符串。</summary>
public static class SchemaImportDraftCompiler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>编译元数据草案而不分配真实ID、补系统字段、创建页面或修改输入。</summary>
    public static SchemaImportDraft Compile(SchemaImportInspection source, string projectId)
    {
        if (source.Snapshot.Provider != "mysql") throw new NotSupportedException("当前反向逻辑映射仅实现MySQL。");
        var catalog = new MetadataCatalog { YzProjectId = projectId, DatabaseProvider = "mysql" };
        var issues = source.Issues.ToList();
        foreach (var (table, position) in source.Snapshot.Schema.Tables.OrderBy(table => table.Name, StringComparer.Ordinal).Select((table, position) => (table, position)))
        {
            var tableId = "draft_table_" + position.ToString(CultureInfo.InvariantCulture);
            try { MetadataValidation.RequireIdentifier(table.Name); }
            catch (InvalidOperationException) { issues.Add(new(table.Name, null, "IDENTIFIER_UNSUPPORTED", "源表名不符合平台标识符规则。")); continue; }
            var view = source.Views.Contains(table.Name);
            catalog.ConfigTables.Add(new() { Id = tableId, YzProjectId = projectId, TableName = table.Name, Name = table.Name, IsView = view ? 1 : 0 });
            if (view)
            {
                if (table.Columns.Any(column => IsId(column) && column.StoreType == "bigint" && !column.Nullable))
                    issues.Add(new(table.Name, "id", "VIEW_ID_UNVERIFIED", "列投影不能证明视图 id 唯一或稳定。视图草案不可提交审核保存。"));
                else
                    issues.Add(new(table.Name, "id", "VIEW_ID_UNSUPPORTED", "只读页面要求视图提供稳定、非空的有符号 bigint id。"));
            }
            else if (table.Columns.Count(column => column.PrimaryKey) != 1 || !table.Columns.Any(column => IsId(column) && column.PrimaryKey && column.StoreType == "bigint" && !column.Nullable))
                issues.Add(new(table.Name, "id", "PRIMARY_KEY_UNSUPPORTED", "实体必须有唯一的非空有符号bigint主键id；不推断或改造源主键。"));
            // MySQL 在同表内按不区分大小写的物理列名解析索引字段，草案引用统一指向该列的逻辑名称。
            var columns = new Dictionary<string, ColumnMetadata>(StringComparer.OrdinalIgnoreCase);
            foreach (var (physical, index) in table.Columns.Select((column, index) => (column, index)))
            {
                try
                {
                    // 用生成器要求的逻辑 ID 核对映射，不把视图投影标记为实体主键。
                    var column = Column(view && IsId(physical) ? physical with { PrimaryKey = true } : physical);
                    column.Id = tableId + "_column_" + index.ToString(CultureInfo.InvariantCulture); column.ConfigTableId = tableId; column.YzProjectId = projectId; column.SortNo = (index + 1) * 10;
                    columns.Add(physical.Name, column);
                    catalog.ConfigColumns.Add(column);
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
                { issues.Add(new(table.Name, physical.Name, "COLUMN_UNREPRESENTABLE", error.Message)); }
            }
            if (view) continue;
            foreach (var (index, number) in (table.Indexes ?? []).Select((index, number) => (index, number)))
            {
                try
                {
                    MetadataValidation.RequireIdentifier(index.Name);
                    if (index.Columns.Count is < 1 or > 16 || index.Columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != index.Columns.Count || index.Columns.Any(name => !columns.ContainsKey(name))) throw new InvalidOperationException("索引包含未映射字段、表达式或不支持的重复字段。 ");
                    if (source.Issues.Any(issue => issue.Table == table.Name && issue.Member == index.Name)) continue;
                    var directions=IndexDirectionRules.Read(index);
                    var id = tableId + "_index_" + number.ToString(CultureInfo.InvariantCulture);
                    catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new { id, configTableId = tableId, yzProjectId = projectId, indexName = index.Name, indexType = index.Unique ? "UNIQUE" : "NORMAL", isUnique = index.Unique ? 1 : 0, isEnabled = 1 }, Json));
                    foreach (var (name, order) in index.Columns.Select((name, order) => (name, order)))
                    {
                        var column = columns[name];
                        catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new { id = id + "_" + order, configIndexId = id, configColumnId = column.Id, yzProjectId = projectId, columnName = column.ColumnName, sortNo = (order + 1) * 10, sortDirection = directions[order] }, Json));
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException)
                { issues.Add(new(table.Name, index.Name, "INDEX_UNREPRESENTABLE", error.Message)); }
            }
        }
        // 两向比较防止漏列/漏索引；DDL原文、约束及触发器不在此声明可重建或已授权。
        if (issues.Count == 0)
        {
            try
            {
                var compiled = MySqlSchemaPlanner.Compile(catalog, source.Snapshot.Schema.Database);
                if (MySqlSchemaPlanner.Compare(source.Snapshot.Schema, compiled).Count != 0 || MySqlSchemaPlanner.Compare(compiled, source.Snapshot.Schema).Count != 0)
                    issues.Add(new("", null, "ROUNDTRIP_MISMATCH", "物理列或索引无法经现有逻辑模型无损往返。"));
            }
            catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
            { issues.Add(new("", null, "ROUNDTRIP_UNSUPPORTED", error.Message)); }
        }
        return new(source, catalog, issues.Distinct().ToArray());
    }

    /// <summary>按 MySQL 列名规则识别物理 ID，主键约束另由草案检查。</summary>
    private static bool IsId(ColumnSchema column) => column.Name.Equals("id", StringComparison.OrdinalIgnoreCase);

    /// <summary>只解析平台已支持的物理类型与安全常量，再交回正向编译器核验；不执行SQL表达式。</summary>
    private static ColumnMetadata Column(ColumnSchema source)
    {
        MetadataValidation.RequireIdentifier(source.Name);
        if (source.Generated) throw new NotSupportedException("自动递增、生成列或未证明的EXTRA属性不能无损映射。");
        // 系统字段使用生成器的约定名称，字段显示名和物理快照保留源列拼写。
        var normalized = source.Name.ToLowerInvariant();
        var logicalName = MetadataNames.IsSystemColumn(normalized) ? normalized : source.Name;
        var column = new ColumnMetadata { Name = source.Name, ColumnName = logicalName, IsDbNotNull = source.Nullable ? 0 : 1 };
        var type = source.StoreType;
        if (type == "point" && (source.SpatialReferenceId is not null || source.DefaultSql is not null))
            throw new NotSupportedException("带 SRID 约束或数据库默认值的 POINT 暂不能反查为普通点字段。");
        var sized = Regex.Match(type, "^(varchar|varbinary)\\(([0-9]+)\\)$", RegexOptions.CultureInvariant);
        var decimalType = Regex.Match(type, "^decimal\\(([0-9]+),([0-9]+)\\)$", RegexOptions.CultureInvariant);
        if (sized.Success) { column.LogicalType = sized.Groups[1].Value == "varchar" ? "string" : "binary"; column.ColumnType = sized.Groups[1].Value; column.ColumnLength = sized.Groups[2].Value; }
        else if (decimalType.Success)
        {
            column.LogicalType = "decimal";
            column.ColumnType = "decimal";
            column.Precision = int.Parse(decimalType.Groups[1].Value, CultureInfo.InvariantCulture);
            column.Scale = int.Parse(decimalType.Groups[2].Value, CultureInfo.InvariantCulture);
            column.ColumnLength = DecimalColumnShape.Format(column.Precision, column.Scale);
        }
        else if(type is "datetime" or "time" || MetadataColumnTypePolicy.TryTemporalPhysicalType(type,out _,out _))
        {
            var bare=type.Split('(')[0];var precision=type==bare?0:type[^2]-'0';
            column.LogicalType=bare;column.ColumnType=precision==6?bare:bare+"("+precision.ToString(CultureInfo.InvariantCulture)+")";
        }
        else if (StringColumnShape.TextCapacity(type).HasValue)
        {
            // 新识别的文本宽度沿用原字段页的“字符”选项，长度记录实际物理类型。
            column.LogicalType = "string";
            column.ColumnType = type is "tinytext" or "mediumtext" ? "nvarchar" : type;
            column.ColumnLength = type;
        }
        else if (BinaryFieldValue.BlobCapacity(type).HasValue)
        {
            column.LogicalType = "binary";
            // 旧工程空长度仍对应 LONGBLOB，有限字节容量必须写入长度配置。
            column.ColumnLength = type == "longblob" ? "" : type;
        }
        else
        {
            column.LogicalType = type switch { "int" => "int32", "bigint" => "int64", "double" => "double", "tinyint(1)" => "bool", "date" => "date", "datetime(6)" => "datetime", "time(6)" => "time", "point" => "point", "json" => "json", _ => throw new NotSupportedException("当前逻辑类型不能无损表达物理类型：" + type) };
            column.ColumnType = type switch { "tinyint(1)" => "tinyint", "datetime(6)" => "datetime", "time(6)" => "time", _ => type };
        }
        // 配置物理类型沿用原词表，VARBINARY 和 BLOB 家族由长度声明明确区分。
        if (column.LogicalType == "binary") column.ColumnType = "blob";
        MetadataColumnTypePolicy.Resolve(column.ColumnName, column.LogicalType, column.ColumnType, true, true, true);
        if (column.LogicalType == "decimal" && column.Precision > 28) throw new NotSupportedException("当前C# decimal不能无损覆盖超过28位精度的全部数值范围。");
        if (source.DefaultSql is { } value)
        {
            if (column.LogicalType == "string")
            {
                if (!MySqlTextDefault.TryRead(value, out var textDefault)) throw new NotSupportedException("默认值不是已证明的字符串常量。");
                column.DefaultValue = textDefault;
                if (textDefault.Length == 0) column.IsEmptyStringDefault = 1;
            }
            else if(column.LogicalType=="binary")
            {
                column.DefaultValue = BinaryFieldValue.EncodeDefault(MySqlBinaryDefault.Read(value));
            }
            else if (MySqlSchemaPlanner.TryCalendarDefault(type, value, out var calendar, fromSnapshot: true))
                column.DefaultValue = calendar;
            else if(column.LogicalType=="time")column.DefaultValue=value.Length>=2&&value[0]=='\''&&value[^1]=='\''?value[1..^1]:value;
            else column.DefaultValue = value;
        }
        if (!MySqlSchemaPlanner.Equivalent(source, MySqlSchemaPlanner.CompileColumn(column))) throw new NotSupportedException("字段类型、可空性或默认值不能无损往返。");
        return column;
    }
}
