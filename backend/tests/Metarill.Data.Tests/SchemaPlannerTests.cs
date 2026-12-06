using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;

namespace Metarill.Data.Tests;

public sealed class SchemaPlannerTests
{
    private static ColumnMetadata Column(string name = "id", string type = "int64", int required = 1) => new()
    { Id = name, ConfigTableId = "table1", ColumnName = name, LogicalType = type, IsDbNotNull = required };
    private static MetadataCatalog Catalog(params ColumnMetadata[] extra) => new()
    {
        ConfigTables = [new() { Id = "table1", TableName = "test_record" }],
        ConfigColumns = [Column(), .. extra]
    };

    [Theory]
    [InlineData("string", "varchar(255)")]
    [InlineData("int32", "int")]
    [InlineData("int64", "bigint")]
    [InlineData("decimal", "decimal(18,2)")]
    [InlineData("bool", "tinyint(1)")]
    [InlineData("date", "date")]
    [InlineData("datetime", "datetime(6)")]
    [InlineData("time", "time(6)")]
    [InlineData("json", "json")]
    [InlineData("binary", "longblob")]
    public void Logical_types_have_explicit_physical_mapping(string logical, string sql)
    {
        Assert.Equal(sql, MySqlSchemaPlanner.CompileColumn(Column("value", logical, 0)).StoreType);
    }

    /// <summary>仅受支持的标量生成普通索引，禁用配置可保留供修复。</summary>
    [Theory]
    [InlineData("string", "tinytext", false)]
    [InlineData("string", "text", false)]
    [InlineData("string", "mediumtext", false)]
    [InlineData("string", "longtext", false)]
    [InlineData("string", "max", false)]
    [InlineData("binary", "", false)]
    [InlineData("binary", "tinyblob", false)]
    [InlineData("binary", "blob", false)]
    [InlineData("binary", "mediumblob", false)]
    [InlineData("json", "", false)]
    [InlineData("point", "", false)]
    [InlineData("string", "32", true)]
    [InlineData("binary", "32", true)]
    public void Ordinary_index_requires_a_type_that_accepts_full_column_keys(string type, string length, bool allowed)
    {
        var field = Column("value", type, 0);
        field.ColumnLength = length;
        var catalog = Catalog(field);
        catalog.ConfigIndexes = [JsonSerializer.SerializeToElement(new
            { id = "idx", indexName = "yzp_idx_value", configTableId = "table1", isEnabled = 1 })];
        catalog.ConfigIndexColumns = [JsonSerializer.SerializeToElement(new
            { configIndexId = "idx", configColumnId = field.Id, sortNo = 10 })];
        if (allowed)
            Assert.Single(Assert.Single(MySqlSchemaPlanner.Compile(catalog, "test_db").Tables).Indexes!);
        else
            Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compile(catalog, "test_db"));
        catalog.ConfigIndexes[0] = JsonSerializer.SerializeToElement(new
            { id = "idx", indexName = "yzp_idx_value", configTableId = "table1", isEnabled = 0 });
        Assert.Empty(Assert.Single(MySqlSchemaPlanner.Compile(catalog, "test_db").Tables).Indexes!);
    }

    /// <summary>页面初值认的是 UTF-8 字节，保留四字节字符的边界。</summary>
    [Fact]
    public void Tinytext_checks_actual_utf8_capacity()
    {
        var shape = StringColumnShape.FromLength("TINYTEXT");
        var emoji = string.Concat(Enumerable.Repeat("😀", 63));
        Assert.True(shape.CanStore(emoji + "abc"));
        Assert.False(shape.CanStore(emoji + "abcd"));
        Assert.Equal(16_777_215, StringColumnShape.FromLength("mediumtext").ByteLimit);
    }

    [Theory]
    [InlineData("value; DROP TABLE users")]
    [InlineData("a`b")]
    [InlineData("other.table")]
    [InlineData("")]
    public void Unsafe_identifiers_are_rejected(string name) => Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.CompileColumn(Column(name)));

    [Fact]
    public void Unknown_type_and_invalid_precision_never_fall_back()
    {
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.CompileColumn(Column("value", "geography")));
        var column = Column("value", "decimal"); column.Precision = 2; column.Scale = 3;
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.CompileColumn(column));
        column = Column("value", "string"); column.ColumnLength = "1);DROP TABLE x;--";
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.CompileColumn(column));
    }

    [Fact]
    public void Schema_does_not_silently_add_columns_and_requires_explicit_bigint_id()
    {
        var expected = MySqlSchemaPlanner.Compile(Catalog(), "test_db");
        Assert.Single(expected.Tables.Single().Columns);
        Assert.True(expected.Tables.Single().Columns.Single().PrimaryKey);
        var metadata = Catalog(); metadata.ConfigColumns[0].IsDbNotNull = 0;
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compile(metadata, "test_db"));
    }

    [Fact]
    public void Delete_number_must_use_nullable_datetime()
    {
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compile(Catalog(Column("delete_no", "datetime", 1)), "test_db"));
        Assert.Equal("datetime(6)", MySqlSchemaPlanner.Compile(Catalog(Column("delete_no", "datetime", 0)), "test_db").Tables.Single().Columns.Single(c => c.Name == "delete_no").StoreType);
    }

    [Fact]
    public void Create_table_preview_is_explicit_and_does_not_include_unmanaged_tables()
    {
        var desired = MySqlSchemaPlanner.Compile(Catalog(Column("name", "string", 0)), "test_db");
        var actual = new DatabaseSchema("test_db", [new("unmanaged", [new("legacy", "int", true)])]);
        var change = Assert.Single(MySqlSchemaPlanner.Compare(actual, desired));
        Assert.Equal("createTable", change.Kind);
        Assert.Contains("`test_record`", change.Sql);
        Assert.DoesNotContain("unmanaged", change.Sql);
        Assert.DoesNotContain("DROP", change.Sql);
    }

    /// <summary>按唯一性、实际列顺序和排序方向识别完整重复索引，预览在生成 DDL 前拒绝。</summary>
    [Theory]
    [InlineData("fresh")]
    [InlineData("scoped")]
    [InlineData("add")]
    [InlineData("renamed")]
    public void Preview_rejects_an_exact_duplicate_secondary_index(string entry)
    {
        var columns = new[] { new ColumnSchema("id", "bigint", false, true),
            new ColumnSchema("title", "varchar(64)", true), new ColumnSchema("category_id", "bigint", true) };
        var original = new IndexSchema("unmanaged_title", false, ["Title", "category_id"]);
        var duplicate = new IndexSchema("yzp_idx_copy", false, ["title", "category_id"]) { Directions = ["asc", "ASC"] };
        var current = new DatabaseSchema("test_db", entry is "fresh" or "scoped" ? [] :
            [new("test_record", columns, Indexes: [original])]);
        var desired = new DatabaseSchema("test_db", [new("test_record", columns,
            Indexes: entry == "renamed" ? [duplicate] : [original, duplicate])]);

        var failure = Assert.ThrowsAny<InvalidOperationException>(() =>
            entry == "scoped" ? SchemaService.CompareOperation(SchemaOperationKind.CreateTable, current, desired) :
                MySqlSchemaPlanner.Compare(current, desired));
        Assert.Contains(original.Name, failure.Message);
        Assert.Contains(duplicate.Name, failure.Message);
    }

    /// <summary>支持已有重复结构的零差异核对，方向、顺序和唯一性变化仍可生成。</summary>
    [Fact]
    public void Preview_preserves_existing_same_shape_names_and_distinguishes_other_indexes()
    {
        var columns = new[] { new ColumnSchema("id", "bigint", false, true),
            new ColumnSchema("title", "varchar(64)", true), new ColumnSchema("category_id", "bigint", true) };
        var first = new IndexSchema("yzp_idx_existing", false, ["title", "category_id"]);
        var second = first with { Name = "legacy_same_shape" };
        var snapshot = new DatabaseSchema("test_db", [new("test_record", columns, Indexes: [first, second])]);
        Assert.Empty(MySqlSchemaPlanner.Compare(snapshot, snapshot));

        var additions = new[]
        {
            first with { Name = "yzp_uk_title", Unique = true },
            first with { Name = "yzp_idx_reverse_order", Columns = ["category_id", "title"] },
            first with { Name = "yzp_idx_title_desc", Directions = ["DESC", "ASC"] },
            first with { Name = "yzp_idx_prefix_columns", Columns = ["title"] }
        };
        var desired = snapshot with { Tables = [snapshot.Tables[0] with { Indexes = [first, second, .. additions] }] };
        Assert.Equal(additions.Length, MySqlSchemaPlanner.Compare(snapshot, desired).Count);

        // 反查出的前缀、表达式等与普通全列 BTREE 不是同一定义。
        var unsupported = snapshot with { Tables = [snapshot.Tables[0] with
            { Indexes = [second with { HasUnsupportedPhysicalFeatures = true }] }] };
        Assert.Equal("addIndex", Assert.Single(MySqlSchemaPlanner.Compare(unsupported,
            snapshot with { Tables = [snapshot.Tables[0] with { Indexes = [first] }] })).Kind);
    }

    /// <summary>同一份元数据的整库和定向建表预览遵守已知的 InnoDB 键长上限。</summary>
    [Theory]
    [InlineData(769, 0, false)]
    [InlineData(600, 673, false)]
    [InlineData(600, 672, true)]
    public void Fresh_table_preview_checks_the_combined_utf8mb4_index_key(int characters, int binaryBytes, bool allowed)
    {
        var name = Column("name", "string", 0);
        name.ColumnLength = characters.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var key = Column("binary_key", "binary", 0);
        key.ColumnLength = binaryBytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var catalog = binaryBytes == 0 ? Catalog(name) : Catalog(name, key);
        catalog.ConfigIndexes = [JsonSerializer.SerializeToElement(new
            { id = "idx", indexName = "yzp_idx_name", configTableId = "table1", isEnabled = 1 })];
        catalog.ConfigIndexColumns = [JsonSerializer.SerializeToElement(new
            { configIndexId = "idx", configColumnId = name.Id, sortNo = 10 })];
        if (binaryBytes > 0)
        {
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new
                { configIndexId = "idx", configColumnId = key.Id, sortNo = 20 }));
        }

        var desired = MySqlSchemaPlanner.Compile(catalog, "test_db");
        var empty = new DatabaseSchema("test_db", []);
        if (allowed)
        {
            Assert.Equal("createTable", Assert.Single(MySqlSchemaPlanner.Compare(empty, desired)).Kind);
            Assert.Equal("createTable",
                Assert.Single(SchemaService.CompareOperation(SchemaOperationKind.CreateTable, empty, desired)).Kind);
        }
        else
        {
            var full = Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(empty, desired));
            var scoped = Assert.Throws<SchemaOperationRejectedException>(() =>
                SchemaService.CompareOperation(SchemaOperationKind.CreateTable, empty, desired));
            Assert.Contains("test_record.yzp_idx_name", full.Message);
            Assert.Contains("3072", full.Message);
            Assert.Equal(full.Message, scoped.Message);
        }

        // 存量表可能使用其他字符集，不能把新表的字符宽度套用到原有结构。
        Assert.Empty(MySqlSchemaPlanner.Compare(desired, desired));
    }

    [Fact]
    public void Widening_is_allowed_but_shrinking_and_nullable_to_required_are_rejected()
    {
        var desired = new DatabaseSchema("test_db", [new("test_record", [new("value", "varchar(50)", true)])]);
        var actual = new DatabaseSchema("test_db", [new("test_record", [new("value", "varchar(20)", true)])]);
        Assert.Equal("widenColumn", Assert.Single(MySqlSchemaPlanner.Compare(actual, desired)).Kind);
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(desired, actual));
        var required = new DatabaseSchema("test_db", [new("test_record", [new("value", "varchar(50)", false)])]);
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(desired, required));
    }

    /// <summary>小数扩宽同时比较整数位和小数位，时间扩宽只提高同类型的小数秒精度。</summary>
    [Theory]
    [InlineData("decimal(8,2)", "decimal(10,4)", true)]
    [InlineData("decimal(8,2)", "decimal(10,2)", true)]
    [InlineData("decimal(8,2)", "decimal(9,4)", false)]
    [InlineData("decimal(8,2)", "decimal(10,1)", false)]
    [InlineData("decimal(8,2) unsigned", "decimal(10,4)", false)]
    [InlineData("time", "time(3)", true)]
    [InlineData("datetime(0)", "datetime(6)", true)]
    [InlineData("datetime(2)", "datetime(4)", true)]
    [InlineData("time(6)", "time(2)", false)]
    [InlineData("datetime(4)", "datetime", false)]
    [InlineData("time(2)", "datetime(4)", false)]
    [InlineData("timestamp(2)", "datetime(4)", false)]
    public void Precision_widening_preserves_the_full_existing_range(string oldType, string newType, bool allowed)
    {
        var actual = new DatabaseSchema("test_db", [new("test_record", [new("value", oldType, true)])]);
        var desired = new DatabaseSchema("test_db", [new("test_record", [new("value", newType, true)])]);
        if (allowed)
        {
            var change = Assert.Single(SchemaService.CompareOperation(SchemaOperationKind.ModifyColumn, actual, desired));
            Assert.Equal("widenColumn", change.Kind);
            Assert.Equal($"ALTER TABLE `test_record` MODIFY COLUMN `value` {newType} NULL", change.Sql);
        }
        else
            Assert.Throws<SchemaOperationRejectedException>(() => SchemaService.CompareOperation(SchemaOperationKind.ModifyColumn, actual, desired));
    }

    /// <summary>MySQL 用同一列和索引匹配不同大小写的名称；索引方向仍须相同。</summary>
    [Theory]
    [InlineData(false, "DESC", false)]
    [InlineData(true, "DESC", true)]
    [InlineData(false, "ASC", true)]
    public void Existing_column_and_index_names_follow_mysql_case_rules(bool unique, string direction, bool conflict)
    {
        var actual = new DatabaseSchema("test_db", [new("test_record",
            [new("ID", "bigint", false, true), new("State_Code", "int", true), new("Display_Name", "varchar(40)", true)],
            Indexes: [new("Ix_State", false, ["State_Code", "Display_Name"]) { Directions = ["DESC", "ASC"] }])]);
        var desired = new DatabaseSchema("test_db", [new("test_record",
            [new("id", "bigint", false, true), new("state_code", "int", true), new("display_name", "varchar(40)", true)],
            Indexes: [new("ix_state", unique, ["state_code", "display_name"]) { Directions = [direction, "ASC"] }])]);
        if (conflict)
            Assert.Contains("已存在但结构不同", Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(actual, desired)).Message);
        else
            Assert.Empty(MySqlSchemaPlanner.Compare(actual, desired));
    }

    /// <summary>定向扩宽使用实际列名，保留原物理拼写。</summary>
    [Fact]
    public void Scoped_modify_matches_case_insensitively_and_keeps_physical_spelling()
    {
        var actual = new DatabaseSchema("test_db", [new("test_record", [new("Display_Name", "varchar(20)", true)])]);
        var desired = new DatabaseSchema("test_db", [new("test_record", [new("display_name", "varchar(50)", true)])]);
        Assert.Empty(SchemaService.CompareOperation(SchemaOperationKind.AddColumn, actual,
            new("test_db", [new("test_record", [new("display_name", "varchar(20)", true)])])));
        var change = Assert.Single(SchemaService.CompareOperation(SchemaOperationKind.ModifyColumn, actual, desired));
        Assert.Equal("Display_Name", change.Column);
        Assert.Equal("ALTER TABLE `test_record` MODIFY COLUMN `Display_Name` varchar(50) NULL", change.Sql);
    }

    /// <summary>全表预览和关系字段定向改列均保留未由元数据管理的列属性。</summary>
    [Theory]
    [InlineData(false, "操作员的''路径\\\\文档")]
    [InlineData(true, "操作员的''路径\\文档")]
    public void Modify_column_keeps_live_character_set_collation_and_comment(bool noBackslashEscapes, string commentLiteral)
    {
        var name = new ColumnSchema("value", "varchar(20)", true)
        {
            MySqlAttributes = new("utf8mb4", "utf8mb4_bin", "操作员的'路径\\文档")
        };
        var note = new ColumnSchema("related_name", "varchar(20)", true)
        {
            MySqlAttributes = new("latin1", "latin1_bin", "现有注释")
        };
        var actual = new DatabaseSchema("test_db", [new("test_record", [name, note])])
        {
            NoBackslashEscapes = noBackslashEscapes
        };
        var desired = new DatabaseSchema("test_db",
            [new("test_record", [new("value", "varchar(50)", true), new("related_name", "varchar(50)", true)])]);
        var changes = MySqlSchemaPlanner.Compare(actual, desired);
        var first = $"MODIFY COLUMN `value` varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL COMMENT '{commentLiteral}'";
        const string second = "MODIFY COLUMN `related_name` varchar(50) CHARACTER SET latin1 COLLATE latin1_bin NULL COMMENT '现有注释'";
        Assert.Equal("ALTER TABLE `test_record` " + first, changes[0].Sql);
        Assert.Equal("ALTER TABLE `test_record` " + second, changes[1].Sql);
        var grouped = Assert.Single(SchemaService.CompareOperation(SchemaOperationKind.ModifyColumn, actual, desired));
        Assert.Equal($"ALTER TABLE `test_record` {first}, {second}", grouped.Sql);
        Assert.Equal(new[] { "value", "related_name" }, grouped.AffectedColumns);
    }

    [Fact]
    public void Required_new_column_without_backfill_is_rejected_and_extra_columns_are_preserved()
    {
        var actual = new DatabaseSchema("test_db", [new("test_record", [new("legacy", "int", true)])]);
        var desired = new DatabaseSchema("test_db", [new("test_record", [new("value", "int", false)])]);
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.Compare(actual, desired));
        Assert.Empty(MySqlSchemaPlanner.Compare(actual, new("test_db", [new("test_record", [])])));
    }

    [Fact]
    public void Fingerprint_is_order_independent_but_catches_columns_and_indexes()
    {
        var a = new ColumnSchema("a", "int", true); var b = new ColumnSchema("b", "int", true);
        var before = new DatabaseSchema("test_db", [new("test_record", [a,b], "index_a")]);
        var reordered = new DatabaseSchema("test_db", [new("test_record", [b,a], "index_a")]);
        Assert.Equal(MySqlSchemaPlanner.Fingerprint(before), MySqlSchemaPlanner.Fingerprint(reordered));
        Assert.NotEqual(MySqlSchemaPlanner.Fingerprint(before), MySqlSchemaPlanner.Fingerprint(new("test_db", [new("test_record", [a,b], "index_b")])));
        Assert.NotEqual(MySqlSchemaPlanner.Fingerprint(before), MySqlSchemaPlanner.Fingerprint(new("test_db", [new("test_record", [a], "index_a")])));
    }

    /// <summary>保留65位精度，DECIMAL补零只改变显示，不产生伪DDL或指纹差异。</summary>
    [Theory]
    [InlineData("1e-29")]
    [InlineData("12345678901234567890.123456789123456789")]
    public void Decimal_defaults_cannot_silently_change_value(string value)
    {
        var column = Column("amount", "decimal");
        column.DefaultValue = value;
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.CompileColumn(column));
    }


    [Theory]
    [InlineData("1","1.00")]
    [InlineData("-1.20","-001.2000")]
    [InlineData("0","-0.000")]
    [InlineData("+000123.4500","123.45")]
    [InlineData("123456789012345678901234567890123.010000","123456789012345678901234567890123.01")]
    public void Decimal_default_formatting_is_equivalent_without_precision_loss(string first,string second)
    {
        DatabaseSchema Schema(string value)=>new("test_db",[new("sample",[new("amount","decimal(65,30)",true,DefaultSql:value)])]);
        Assert.Empty(MySqlSchemaPlanner.Compare(Schema(first),Schema(second)));Assert.Equal(MySqlSchemaPlanner.Fingerprint(Schema(first)),MySqlSchemaPlanner.Fingerprint(Schema(second)));
    }
    /// <summary>真实金额变化、舍入差异、文本格式与缺省状态仍须保留差异。</summary>
    [Theory]
    [InlineData("decimal(8,2)","1","2")]
    [InlineData("decimal(8,2)","0.014","0.01")]
    [InlineData("varchar(50)","'1'","'1.00'")]
    [InlineData("decimal(8,2)",null,"0")]
    public void Canonical_defaults_keep_real_changes_visible(string type,string? first,string second)
    {
        DatabaseSchema Schema(string? value)=>new("test_db",[new("sample",[new("amount",type,true,DefaultSql:value)])]);
        Assert.Single(MySqlSchemaPlanner.Compare(Schema(first),Schema(second)));Assert.NotEqual(MySqlSchemaPlanner.Fingerprint(Schema(first)),MySqlSchemaPlanner.Fingerprint(Schema(second)));
    }

    [Fact]
    public void Defaults_are_literals_and_never_raw_sql()
    {
        var column = Column("name", "string", 0); column.DefaultValue = "x'); DROP TABLE users;--";
        Assert.Equal("'x''); DROP TABLE users;--'", MySqlSchemaPlanner.CompileColumn(column).DefaultSql);
        column = Column("number", "int32", 0); column.DefaultValue = "1);DROP TABLE users";
        Assert.Throws<InvalidOperationException>(() => MySqlSchemaPlanner.CompileColumn(column));
    }

    [Fact]
    public void Options_reject_wrong_or_system_database_before_connecting()
    {
        var provider = new MySqlDatabaseProvider();
        Assert.Throws<InvalidOperationException>(() => provider.Validate(new() { ConnectionString = "Server=localhost;Database=one", ExpectedDatabase = "two" }));
        Assert.Throws<InvalidOperationException>(() => provider.Validate(new() { ConnectionString = "Server=localhost;Database=mysql", ExpectedDatabase = "mysql" }));
        Assert.Throws<InvalidOperationException>(() => provider.Validate(new() { ConnectionString = "Server=localhost;Database=one" }));
        Assert.Throws<NotSupportedException>(() => DatabaseProviders.Resolve("postgresql"));
    }
}
