using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Data.Schema;

/// <summary>结构计划仅由逻辑元数据编译；不接受客户端传入的 SQL 类型或默认表达式。</summary>
public static class MySqlSchemaPlanner
{
    /// <summary>首版受管 MySQL 表单个可变长度列的编译上限。</summary>
    public const int MaximumVariableColumnLength = StringColumnShape.MaximumVariableLength;

    public static DatabaseSchema Compile(MetadataCatalog catalog, string database)
    {
        ValidateTarget(catalog, database);
        var tables = new List<TableSchema>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in catalog.ConfigTables.Where(t => t.IsFunctionTable == 0 && t.IsView == 0))
        {
            if (!names.Add(table.TableName)) throw new InvalidOperationException("同一数据库不能重复定义表名。");
            tables.Add(CompileTable(catalog, table));
        }
        if (tables.Count == 0) throw new InvalidOperationException("结构同步至少需要一张受管辖的实体表。");
        return new DatabaseSchema(database, tables.OrderBy(t => t.Name, StringComparer.Ordinal).ToArray());
    }

    /// <summary>所有结构操作使用相同的项目元数据和目标库校验。</summary>
    internal static void ValidateTarget(MetadataCatalog catalog, string database)
    {
        MetadataValidation.Validate(catalog);
        if (!string.Equals(catalog.DatabaseProvider, "mysql", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("元数据数据库类型与 MySQL 适配器不一致。");
        MetadataValidation.RequireIdentifier(database);
    }

    /// <summary>单表和全库使用相同的物理字段、主键及索引编译。</summary>
    internal static TableSchema CompileTable(MetadataCatalog catalog, TableMetadata table)
    {
        var columns = MetadataStoragePolicy.ForTable(catalog, table).PhysicalColumns.Select(CompileColumn).ToArray();
        if (columns.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Length)
            throw new InvalidOperationException("同一表不能重复定义字段名。");
        var id = columns.SingleOrDefault(c => c.Name == "id");
        if (id is null || id.StoreType != "bigint" || id.Nullable) throw new InvalidOperationException("每张实体表必须显式定义非空 int64 主键 id。");
        return new TableSchema(table.TableName, columns.OrderBy(c => c.Name, StringComparer.Ordinal).ToArray(), null, MetadataIndexes.Compile(catalog, table, columns));
    }

    /// <summary>所有长度和精度先验证，再形成 SQL；未知逻辑类型不能退化成字符串。</summary>
    public static ColumnSchema CompileColumn(ColumnMetadata column)
    {
        MetadataValidation.RequireIdentifier(column.ColumnName);
        if (string.IsNullOrWhiteSpace(column.LogicalType)) throw new InvalidOperationException("必须明确指定字段逻辑类型。");
        var logical = column.LogicalType.ToLowerInvariant();
        MetadataColumnTypePolicy.RequirePointPhysicalType(logical, column.ColumnType);
        MetadataColumnTypePolicy.RequirePointDefault(logical, column.DefaultValue);
        MetadataColumnTypePolicy.RequireEmptyStringDefault(column, logical);
        var sqlType = StoreType(column, logical);
        var isId = column.ColumnName == "id";
        if (isId && logical != "int64") throw new InvalidOperationException("id 必须为 int64。");
        if (column.ColumnName == "delete_no" && (logical != "datetime" || column.IsDbNotNull != 0))
            throw new InvalidOperationException("delete_no 必须是可空 datetime，null 表示活动记录。");
        var defaultSql = TryAuditTimestampDefault(column.ColumnName, sqlType, column.DefaultValue, out var temporalDefault)
            ? temporalDefault
            : logical switch
            {
                "date" or "datetime" => CompileCalendarDefault(sqlType, column.DefaultValue),
                "time" => CompileTimeDefault(column),
                "binary" => MySqlBinaryDefault.Compile(column, sqlType),
                "string" => column.DefaultValue.Length==0&&column.IsEmptyStringDefault==0?null:
                    MySqlTextDefault.Format(column.DefaultValue, longText: StringColumnShape.TextCapacity(sqlType).HasValue),
                _ => CompileDefault(column.DefaultValue, logical)
            };
        return new ColumnSchema(column.ColumnName, sqlType, column.IsDbNotNull == 0, isId, defaultSql);
    }

    /// <summary>普通索引使用整列，不表达前缀、空间索引或 JSON 表达式。候选只按实际存储类型判定。</summary>
    public static bool SupportsFullColumnIndex(ColumnMetadata column)
    {
        if (string.IsNullOrWhiteSpace(column.LogicalType)) return false;
        try { return SupportsFullColumnIndex(StoreType(column, column.LogicalType.ToLowerInvariant())); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
    }

    internal static bool SupportsFullColumnIndex(string storeType) =>
        !StringColumnShape.TextCapacity(storeType).HasValue && !BinaryFieldValue.BlobCapacity(storeType).HasValue &&
        storeType is not ("json" or "point");

    private static string StoreType(ColumnMetadata column, string logical) => logical switch
    {
        "string" => StringType(column.ColumnLength),
        "int32" => "int",
        "int64" => "bigint",
        "decimal" => DecimalType(column.Precision, column.Scale),
        "double" => "double",
        "bool" => "tinyint(1)",
        "date" => "date",
        "datetime" or "time" => TemporalType(column),
        "json" => "json",
        "point" => "point",
        "binary" => BinaryType(column.ColumnLength),
        _ => throw new InvalidOperationException($"不支持的逻辑类型：{column.LogicalType}。")
    };

    /// <summary>只创建、增列和安全扩宽；未声明字段或索引不自动删除。</summary>
    public static IReadOnlyList<SchemaChange> Compare(DatabaseSchema current, DatabaseSchema desired)
    {
        if (current.Database != desired.Database) throw new InvalidOperationException("结构快照数据库不一致。");
        foreach(var index in current.Tables.Concat(desired.Tables).SelectMany(table=>table.Indexes??[]))_=IndexDirectionRules.Read(index);
        var changes = new List<SchemaChange>();
        foreach (var expectedTable in desired.Tables)
        {
            if (expectedTable.Columns.Any(column => column.SpatialReferenceId is not null))
                throw new NotSupportedException("当前逻辑模型不生成带 SRID 约束的空间列。");
            var actual = current.Tables.SingleOrDefault(t => t.Name == expectedTable.Name);
            if (actual is null)
            {
                // 新表的 DDL 显式声明 utf8mb4，空库快照中尚无实际表选项。
                var freshColumns = expectedTable.Columns.ToDictionary(column => column.Name,
                    column => column with { MySqlCharacterWidth = 4 }, StringComparer.OrdinalIgnoreCase);
                var freshIndexes = new List<IndexSchema>();
                foreach (var index in expectedTable.Indexes ?? [])
                {
                    RequireIndexKeyLengths(expectedTable.Name, index, freshColumns, current.NewTableIndexLayout);
                    RequireDistinctIndex(expectedTable.Name, index, freshIndexes);
                    freshIndexes.Add(index);
                }
                changes.Add(new SchemaChange("createTable", expectedTable.Name, null,
                    $"CREATE TABLE {Quote(expectedTable.Name)} ({string.Join(", ", expectedTable.Columns.Select(column => Definition(column)).Concat((expectedTable.Indexes ?? []).Select(IndexDefinition)))}) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci"));
                continue;
            }
            var columns = actual.Columns.ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
            var resizedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in expectedTable.Columns)
            {
                // MySQL 的列名不区分大小写。修改列时沿用数据库返回的实际拼写。
                var found = columns.GetValueOrDefault(column.Name);
                if (found is null)
                {
                    // 给已存在的行补必填值需要业务回填方案，首期不允许 MySQL 静默填零。
                    if (!column.Nullable && column.DefaultSql is null) throw new InvalidOperationException($"新增必填字段 {actual.Name}.{column.Name} 需要先制定回填方案。");
                    if (column.PrimaryKey) throw new InvalidOperationException("已有表缺少主键，必须单独处理。");
                    changes.Add(new SchemaChange("addColumn", actual.Name, column.Name, $"ALTER TABLE {Quote(actual.Name)} ADD COLUMN {Definition(column)}"));
                    columns.Add(column.Name, column with { MySqlCharacterWidth = actual.MySqlIndexLayout?.DefaultCharacterWidth });
                }
                else if (!Equivalent(found, column))
                {
                    if (found.SpatialReferenceId != column.SpatialReferenceId || column.StoreType == "point" && found.DefaultSql is not null)
                        throw new InvalidOperationException($"字段 {actual.Name}.{column.Name} 的空间约束或默认值需要独立迁移。");
                    if (found.Generated || found.PrimaryKey != column.PrimaryKey || (!column.Nullable && found.Nullable) ||
                        !(CanWiden(found.StoreType, column.StoreType) || CanWidenVarcharToText(actual, expectedTable, found, column)))
                        throw new InvalidOperationException($"字段 {actual.Name}.{column.Name} 涉及不支持或可能破坏数据的结构变化。");
                    var definition = Definition(column with { Name = found.Name }, found.MySqlAttributes, current.NoBackslashEscapes);
                    changes.Add(new SchemaChange("widenColumn", actual.Name, found.Name, $"ALTER TABLE {Quote(actual.Name)} MODIFY COLUMN {definition}"));
                    columns[found.Name] = found with { StoreType = column.StoreType };
                    if (found.StoreType != column.StoreType) resizedColumns.Add(found.Name);
                }
            }
            var indexes = (actual.Indexes ?? []).ToList();
            // 即使定向改列未提交索引元数据，也要核对物理表中受此次扩宽影响的完整索引。
            foreach (var index in indexes.Where(index => !index.HasUnsupportedPhysicalFeatures && index.Columns.Any(resizedColumns.Contains)))
                RequireIndexKeyLengths(actual.Name, index, columns, actual.MySqlIndexLayout);
            foreach (var index in expectedTable.Indexes ?? [])
            {
                var foundIndex = indexes.SingleOrDefault(item => item.Name.Equals(index.Name, StringComparison.OrdinalIgnoreCase));
                if (foundIndex is null)
                {
                    RequireDistinctIndex(actual.Name, index, indexes);
                    RequireIndexKeyLengths(actual.Name, index, columns, actual.MySqlIndexLayout);
                    changes.Add(new SchemaChange("addIndex", actual.Name, null, $"ALTER TABLE {Quote(actual.Name)} ADD {IndexDefinition(index)}"));
                    indexes.Add(index);
                }
                // 元数据声明的普通索引要求覆盖完整列，且能被查询优化器使用。
                else if (foundIndex.HasUnsupportedPhysicalFeatures || !foundIndex.HasSameDefinition(index))
                    throw new InvalidOperationException($"索引 {actual.Name}.{index.Name} 已存在但结构不同，请单独制定迁移方案。");
            }
            // 未声明列不自动删除：元数据可能仅管辖一部分列，显式删除需后续独立方案。
        }
        return changes.AsReadOnly();
    }

    /// <summary>只拦截新建的等价普通全列索引，已有定义和特殊物理索引可继续反查。</summary>
    private static void RequireDistinctIndex(string table, IndexSchema index, IEnumerable<IndexSchema> existing)
    {
        var duplicate = existing.FirstOrDefault(item => !item.HasUnsupportedPhysicalFeatures && index.HasSameDefinition(item));
        if (duplicate is not null)
            throw new InvalidOperationException($"表 {table} 的索引 {index.Name} 与 {duplicate.Name} 定义重复。");
    }

    /// <summary>按 DDL 完成后的实际字段估算普通全列索引，未知物理类型只计已证明的下界。</summary>
    internal static void RequireIndexKeyLengths(string table, IndexSchema index,
        IReadOnlyDictionary<string, ColumnSchema> columns, MySqlIndexLayout? layout)
    {
        var limit = layout?.KeyLimit ?? MySqlIndexLayout.MaximumKeyBytes;
        var partLimit = layout?.KeyPartLimit ?? limit;
        long total = 0;
        foreach (var name in index.Columns)
        {
            var column = columns[name];
            var bytes = IndexColumnBytes(column);
            if (bytes > partLimit)
                throw new InvalidOperationException($"索引 {table}.{index.Name} 的字段 {column.Name} 按声明需要 {bytes} 字节，超过 InnoDB 单字段键长上限 {partLimit} 字节。");
            total += bytes;
        }
        if (total > limit)
            throw new InvalidOperationException($"索引 {table}.{index.Name} 按声明合计 {total} 字节，超过 InnoDB 键长上限 {limit} 字节。");
    }

    /// <summary>字符列使用各自字符集的最大字节数，二进制列直接按长度，固定类型按对应的存储字节。</summary>
    private static long IndexColumnBytes(ColumnSchema column)
    {
        var type = column.StoreType;
        if (TrySize(type, "varchar", out var length) || TrySize(type, "char", out length))
            return (long)length * (column.MySqlCharacterWidth ?? 1);
        if (TrySize(type, "varbinary", out length) || TrySize(type, "binary", out length))
            return length;
        if (TryDecimalStoreType(type, out var decimalType))
            return PackedDecimalBytes(decimalType.Precision - decimalType.Scale) + PackedDecimalBytes(decimalType.Scale);
        if (TryTemporalStoreType(type, out var family, out var precision))
            return (family == "time" ? 3 : 5) + (precision + 1) / 2;
        return type switch
        {
            "tinyint" or "tinyint(1)" or "year" => 1,
            "smallint" => 2,
            "mediumint" or "date" => 3,
            "int" or "float" => 4,
            "bigint" or "double" => 8,
            _ => 0
        };

        // DECIMAL 整数位和小数位分别打包，每组九位使用四字节。
        static int PackedDecimalBytes(int digits) => digits / 9 * 4 + (digits % 9 + 1) / 2;
    }

    /// <summary>对完整受管辖快照排序和摘要，识别预览后其他任务造成的结构漂移。</summary>
    public static string Fingerprint(DatabaseSchema schema)
    {
        var normalized = new DatabaseSchema(schema.Database, schema.Tables.OrderBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => new TableSchema(t.Name, t.Columns.Select(column=>column with{StoreType=CanonicalTemporalType(column.StoreType),DefaultSql=CanonicalDefault(column)}).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray(), t.SnapshotDefinition, t.Indexes?.Select(IndexDirectionRules.Normalize).OrderBy(i => i.Name, StringComparer.Ordinal).ToArray())).ToArray());
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalized))).ToLowerInvariant();
    }

    /// <summary>只接受单段白名单标识符，禁止跨库、反引号及 SQL 表达式。</summary>
    public static string Quote(string identifier)
    {
        MetadataValidation.RequireIdentifier(identifier);
        return $"`{identifier}`";
    }

    internal static bool Equivalent(ColumnSchema actual, ColumnSchema expected) =>
        CanonicalTemporalType(actual.StoreType) == CanonicalTemporalType(expected.StoreType) && actual.Nullable == expected.Nullable && actual.PrimaryKey == expected.PrimaryKey
        && actual.SpatialReferenceId == expected.SpatialReferenceId && CanonicalDefault(actual) == CanonicalDefault(expected) && !actual.Generated;

    /// <summary>仅归一物理快照的零精度别名；不改变元数据裸时间类型沿用六位的兼容规则。</summary>
    private static string CanonicalTemporalType(string type)=>type switch{"datetime(0)"=>"datetime","time(0)"=>"time",_=>type};
    /// <summary>默认值按声明归一：DECIMAL保持精确文本，DOUBLE按binary64往返值比较，不修改类型声明。</summary>
    private static string? CanonicalDefault(ColumnSchema column)
    {
        var value=column.DefaultSql;
        // 物理列按 MySQL 规则识别审计字段，指纹继续记录源列实际拼写。
        if(TryAuditTimestampDefault(column.Name.ToLowerInvariant(),column.StoreType,value,out var temporal))return temporal;
        if (TryCalendarDefault(column.StoreType, value, out var calendar, fromSnapshot: true)) return calendar;
        // TIME字符串默认可能由MySQL补零，只归一相同TIME值，不放宽列精度或未知表达式。
        if(value is not null&&System.Text.RegularExpressions.Regex.IsMatch(column.StoreType,@"\Atime(?:\([0-6]\))?\z"))
        {
            var raw=value.Length>=2&&value[0]=='\''&&value[^1]=='\''?value[1..^1]:value;
            try{return "time:"+Metarill.Core.Contracts.SqlTimeValue.ParseNanoseconds(raw)?.ToString(CultureInfo.InvariantCulture);}catch(System.Text.Json.JsonException){return value;}
        }
        // 二进制只按明确字节归一大小写/字面量包装，不把字符默认或函数当作相同值。
        if(MySqlBinaryDefault.Supports(column.StoreType)&&MySqlBinaryDefault.TryNormalize(value,out var binary))return binary;
        if(MySqlTextDefault.Supports(column.StoreType)&&MySqlTextDefault.TryRead(value,out var text))
            return MySqlTextDefault.Format(text, longText: StringColumnShape.TextCapacity(column.StoreType).HasValue);
        // DOUBLE默认值按真实浮点往返格式归一，避免MySQL指数大小写与尾零导致重复差异；decimal仍走精确文本。
        if(value is not null&&column.StoreType=="double"&&Metarill.Core.Contracts.ExactNumericValue.TryDouble(value,out var floating))return (floating==0?"0":global::Metarill.Core.Contracts.ExactNumericValue.FormatDouble(floating));
        if(value is null||!System.Text.RegularExpressions.Regex.IsMatch(column.StoreType,@"^decimal[(][0-9]+,[0-9]+[)]$")||!System.Text.RegularExpressions.Regex.IsMatch(value,@"^[+-]?[0-9]+(?:[.][0-9]+)?$"))return value;
        var negative=value[0]=='-';var parts=value.TrimStart('+','-').Split('.',2);var integer=parts[0].TrimStart('0');if(integer.Length==0)integer="0";var fraction=parts.Length==2?parts[1].TrimEnd('0'):"";
        return (negative&&(integer!="0"||fraction.Length>0)?"-":"")+integer+(fraction.Length==0?"":"."+fraction);
    }

    /// <summary>定向多列变更由同一条 MySQL ALTER 生效，零或单列继续使用原计划形状。</summary>
    internal static IReadOnlyList<SchemaChange> GroupColumnChanges(TableSchema table, IReadOnlyList<SchemaChange> changes, string groupKind)
    {
        if (changes.Count <= 1) return changes;
        var names = changes.Select(change => change.Column!).ToArray();
        var prefix = $"ALTER TABLE {Quote(table.Name)} ";
        if (changes.Any(change => change.Table != table.Name || change.Column is null ||
                                  !change.Sql.StartsWith(prefix, StringComparison.Ordinal)))
            throw new InvalidOperationException("只能合并同一张表的已编译列变更。");
        // 使用已经读取物理属性的子句。重新编译目标元数据会丢失现有列的注释及排序规则。
        var clauses = changes.Select(change => change.Sql[prefix.Length..]);
        return [new(groupKind, table.Name, null, prefix + string.Join(", ", clauses))
            { AffectedColumns = names }];
    }

    /// <summary>修改已有列时保留 MySQL 不会自动继承的属性，字符集名称只接受合法标识符。</summary>
    private static string Definition(ColumnSchema column, MySqlColumnAttributes? attributes = null, bool noBackslashEscapes = false)
    {
        var characterOptions = "";
        if (attributes?.CharacterSet is { } characterSet)
        {
            MetadataValidation.RequireIdentifier(characterSet);
            characterOptions += $" CHARACTER SET {characterSet}";
        }
        if (attributes?.Collation is { } collation)
        {
            MetadataValidation.RequireIdentifier(collation);
            characterOptions += $" COLLATE {collation}";
        }
        var comment = attributes?.Comment ?? "";
        if (!noBackslashEscapes)
            comment = comment.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\0", "\\0", StringComparison.Ordinal).Replace("\u001a", "\\Z", StringComparison.Ordinal);
        var commentOption = comment.Length == 0 ? "" : $" COMMENT '{comment.Replace("'", "''", StringComparison.Ordinal)}'";
        return $"{Quote(column.Name)} {column.StoreType}{characterOptions} {(column.Nullable ? "NULL" : "NOT NULL")}" +
            (column.DefaultSql is null ? "" : $" DEFAULT {column.DefaultSql}") + commentOption +
            (column.PrimaryKey ? " PRIMARY KEY" : "");
    }

    /// <summary>只把已验证方向附在对应的白名单字段上；ASC省略以保持旧DDL逐字一致。</summary>
    private static string IndexDefinition(IndexSchema index)
    {
        var directions=IndexDirectionRules.Read(index);
        return $"{(index.Unique ? "UNIQUE " : "")}INDEX {Quote(index.Name)} ({string.Join(", ",index.Columns.Select((name,position)=>Quote(name)+(directions[position]=="DESC"?" DESC":"")))})";
    }

    private static bool CanWiden(string actual, string desired)
    {
        if (actual == desired) return true;
        if (actual == "int" && desired == "bigint") return true;
        if (TrySize(actual, "varchar", out var oldLength) && TrySize(desired, "varchar", out var newLength)) return newLength >= oldLength;
        if (TrySize(actual, "varbinary", out oldLength) && TrySize(desired, "varbinary", out newLength)) return newLength >= oldLength;
        if (StringColumnShape.TextCapacity(actual) is long oldBytes &&
            StringColumnShape.TextCapacity(desired) is long newBytes)
            return newBytes >= oldBytes;
        if (BinaryFieldValue.BlobCapacity(actual) is long oldBlobBytes &&
            BinaryFieldValue.BlobCapacity(desired) is long newBlobBytes)
            return newBlobBytes >= oldBlobBytes;
        // 总精度增加仍可能挤占整数位，必须保留原整数位和小数位的容量。
        if (TryDecimalStoreType(actual, out var oldDecimal) && TryDecimalStoreType(desired, out var newDecimal))
            return newDecimal.Scale >= oldDecimal.Scale &&
                   newDecimal.Precision - newDecimal.Scale >= oldDecimal.Precision - oldDecimal.Scale;
        return TryTemporalStoreType(actual, out var oldFamily, out var oldPrecision) &&
               TryTemporalStoreType(desired, out var newFamily, out var newPrecision) &&
               oldFamily == newFamily && newPrecision >= oldPrecision;
    }

    /// <summary>只扩容无默认、无索引的 VARCHAR，按原字符集的最大字节数证明 TEXT 容量。</summary>
    private static bool CanWidenVarcharToText(TableSchema currentTable, TableSchema desiredTable, ColumnSchema actual, ColumnSchema desired) =>
        TrySize(actual.StoreType, "varchar", out var characters) && StringColumnShape.TextCapacity(desired.StoreType) is long capacity &&
        (long)characters * (actual.MySqlCharacterWidth ?? 4) <= capacity &&
        !actual.PrimaryKey && actual.DefaultSql is null && desired.DefaultSql is null &&
        currentTable.Indexes?.Concat(desiredTable.Indexes ?? []).All(index => !index.Columns.Contains(actual.Name, StringComparer.OrdinalIgnoreCase) &&
            !index.Columns.Contains("<expression>", StringComparer.Ordinal)) == true;

    /// <summary>只读取受管有符号定点类型，不允许借精度扩宽改掉列的有符号性。</summary>
    private static bool TryDecimalStoreType(string type, out DecimalColumnShape shape)
    {
        const string prefix = "decimal(";
        shape = default;
        return type.StartsWith(prefix, StringComparison.Ordinal) && type.EndsWith(')') &&
               DecimalColumnShape.TryParseLength(type[prefix.Length..^1], out shape);
    }

    /// <summary>物理库的裸 DATETIME 与 TIME 均为零位小数秒，区别于遗留元数据的默认六位。</summary>
    private static bool TryTemporalStoreType(string type, out string family, out int precision)
    {
        if (type is "datetime" or "time")
        {
            family = type;
            precision = 0;
            return true;
        }
        return MetadataColumnTypePolicy.TryTemporalPhysicalType(type, out family, out precision);
    }

    private static bool TrySize(string type, string prefix, out int size)
    {
        size = 0;
        return type.StartsWith(prefix + "(", StringComparison.Ordinal) && type.EndsWith(')') && int.TryParse(type.AsSpan(prefix.Length + 1, type.Length - prefix.Length - 2), out size);
    }

    private static string StringType(string length)
    {
        var shape = StringColumnShape.FromLength(length);
        if (shape.CharacterLimit is int size) return $"varchar({size})";
        return StringColumnShape.TextCapacity(length).HasValue ? length.ToLowerInvariant() : "longtext";
    }
    /// <summary>区分明确的 BLOB 容量与既有 VARBINARY(n)，空长度继续声明 LONGBLOB。</summary>
    private static string BinaryType(string length)
    {
        if (string.IsNullOrEmpty(length)) return "longblob";
        if (BinaryFieldValue.BlobCapacity(length).HasValue) return length.ToLowerInvariant();
        return $"varbinary({Length(length, 255, MaximumVariableColumnLength)})";
    }
    private static int Length(string value, int fallback, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size < 1 || size > max)
            throw new InvalidOperationException("字段长度无效或超出首期支持范围。");
        return size;
    }
    private static string DecimalType(int precision, int scale)
    {
        if (!DecimalColumnShape.IsValid(precision, scale)) throw new InvalidOperationException("小数精度或小数位数无效。");
        return $"decimal({precision},{scale})";
    }
    /// <summary>原时间类型保留默认六位；只有已明确声明的类型精度才能改变新建物理结构。</summary>
    private static string TemporalType(ColumnMetadata column)
    {
        var precision=MetadataColumnTypePolicy.TemporalPrecision(column);
        return column.LogicalType.ToLowerInvariant()+(precision==0?"":"("+precision.ToString(CultureInfo.InvariantCulture)+")");
    }
    /// <summary>仅恢复原两个审计时间字段的固定当前时间默认；不接受通用函数或ON UPDATE表达式。</summary>
    internal static bool TryAuditTimestampDefault(string name,string type,string? value,out string? normalized)
    {
        normalized=null;if(name is not("insert_time" or "update_time")||value is null)return false;
        var temporal=System.Text.RegularExpressions.Regex.Match(type,@"\Adatetime(?:\(([0-6])\))?\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var expression=System.Text.RegularExpressions.Regex.Match(value,@"\A(?:CURRENT_TIMESTAMP(?:\(([0-6]?)\))?|NOW\(([0-6]?)\))\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if(!temporal.Success||!expression.Success)return false;
        var precision=temporal.Groups[1].Success?temporal.Groups[1].Value:"0";
        var requested=expression.Groups[1].Value+expression.Groups[2].Value;if(requested.Length==0)requested="0";
        if(requested!=precision)return false;
        normalized=precision=="0"?"CURRENT_TIMESTAMP":"CURRENT_TIMESTAMP("+precision+")";return true;
    }
    private static readonly DateTime MaximumCalendarDefault = new DateTime(9999, 12, 31, 23, 59, 59).AddTicks(4_999_990);

    /// <summary>反查仅允许已知的直接日期字面量，按物理列精度校验，避免服务器静默舍入。</summary>
    internal static bool TryCalendarDefault(string type, string? value, out string normalized, bool fromSnapshot)
    {
        normalized = "";
        if (string.IsNullOrEmpty(value)) return false;
        var dateOnly = type == "date";
        var precision = 0;
        if (type is not ("date" or "datetime") &&
            (!type.StartsWith("datetime(", StringComparison.Ordinal) ||
             !MetadataColumnTypePolicy.TryTemporalPhysicalType(type, out _, out precision)))
            return false;
        if (fromSnapshot && value.Length >= 2 && value[0] == (char)39 && value[^1] == (char)39)
            value = value[1..^1];
        if (!CalendarColumnDefault.TryParse(value, dateOnly, out var parsed) || parsed.Year < 1000 || parsed > MaximumCalendarDefault)
            return false;
        if (!dateOnly && parsed.ToString("ffffff", CultureInfo.InvariantCulture).AsSpan(precision).Trim('0').Length != 0)
            return false;
        normalized = CalendarColumnDefault.Format(parsed, dateOnly);
        return true;
    }

    /// <summary>只输出经过日期、范围和精度验证的固定字面量；函数和表达式仍走原拒绝路径。</summary>
    private static string? CompileCalendarDefault(string type, string value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (!TryCalendarDefault(type, value, out var calendar, fromSnapshot: false))
            throw new InvalidOperationException("日期默认值必须是范围、类型与小数秒精度匹配的固定日历值。");
        return "'" + calendar.Replace('T', ' ') + "'";
    }

    /// <summary>时间默认只编译受控的TIME常量；精度不匹配必须在DDL前拒绝。</summary>
    private static string? CompileTimeDefault(ColumnMetadata column)
    {
        if(string.IsNullOrEmpty(column.DefaultValue))return null;
        try
        {
            var text=Metarill.Core.Contracts.SqlTimeValue.DefaultText(column.DefaultValue,MetadataColumnTypePolicy.TemporalPrecision(column));
            new MySqlDatabaseProvider().ValidateTimeValue(Metarill.Core.Contracts.SqlTimeValue.ParseText(text)!.Value);
            return "'"+text+"'";
        }
        catch(Exception error)when(error is System.Text.Json.JsonException or ArgumentException){throw new InvalidOperationException("时间默认值必须是精度匹配且在数据库范围内的有效TIME。",error);}
    }
    private static string? CompileDefault(string value, string logical)
    {
        if (string.IsNullOrEmpty(value)) return null;
        return logical switch
        {
            "int32" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => i.ToString(CultureInfo.InvariantCulture),
            "int64" when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) => l.ToString(CultureInfo.InvariantCulture),
            "decimal" when ExactNumericValue.TryDecimal(value, out var d) => d.ToString(CultureInfo.InvariantCulture),
            "double" when Metarill.Core.Contracts.ExactNumericValue.TryDouble(value,out var floating)=>(floating==0?"0":global::Metarill.Core.Contracts.ExactNumericValue.FormatDouble(floating)),
            "bool" when value is "true" or "1" => "1",
            "bool" when value is "false" or "0" => "0",
            _ => throw new InvalidOperationException("该字段默认值不是受支持的安全常量。")
        };
    }
}
