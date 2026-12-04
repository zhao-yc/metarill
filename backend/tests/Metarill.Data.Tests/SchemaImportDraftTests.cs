using Metarill.Data.Schema;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Data.Tests;

public sealed class SchemaImportDraftTests
{
    /// <summary>构建只读结构输入，包含标准主键且不依赖数据库或配置ID分配器。</summary>
    private static SchemaImportInspection Source(ColumnSchema column, IReadOnlyList<IndexSchema>? indexes = null, IReadOnlyList<SchemaImportIssue>? issues = null) =>
        new(new("mysql", new("schema_import_test", [new("source_record", [new("id", "bigint", false, true), column], Indexes: indexes)]), "fingerprint"), issues ?? []);

    /// <summary>引用内的闭括号和伪自增选项都是定义正文，只忽略真正的表级计数。</summary>
    [Theory]
    [InlineData("", "note\\' ) ENGINE=InnoDB AUTO_INCREMENT=87")]
    [InlineData("STRICT_TRANS_TABLES,NO_BACKSLASH_ESCAPES", "note\\'' ) ENGINE=InnoDB AUTO_INCREMENT=87")]
    [InlineData("ANSI_QUOTES,NO_BACKSLASH_ESCAPES", "note'' ) ENGINE=InnoDB AUTO_INCREMENT=87")]
    public void MySql_snapshot_normalizes_only_the_table_counter(string sqlMode, string defaultText)
    {
        var create = "CREATE TABLE \u0060source_record\u0060 (\n" +
            "  \u0060id\u0060 bigint NOT NULL AUTO_INCREMENT,\n" +
            "  \u0060AUTO_INCREMENT=99\u0060 varchar(100) DEFAULT '" + defaultText + "',\n" +
            "  PRIMARY KEY (\u0060id\u0060)\n) ENGINE=InnoDB";
        const string options = " DEFAULT CHARSET=utf8mb4 COMMENT='表注释 AUTO_INCREMENT=34'";
        Assert.Equal(create + options, MySqlTableDefinition.WithoutAutoIncrementCounter(create + " AUTO_INCREMENT=18446744073709551615" + options, sqlMode));
        Assert.Equal(create + options, MySqlTableDefinition.WithoutAutoIncrementCounter(create + options, sqlMode));
    }

    /// <summary>每种已支持物理类型经过原正向编译器核验，不能只测试字符串类型映射表。</summary>
    [Theory]
    [InlineData("varchar(64)", "string", null)]
    [InlineData("varchar(64)", "string", "'O''Brien'")]
    [InlineData("text", "string", "('多行常量')")]
    [InlineData("tinytext", "string", "('短文本')")]
    [InlineData("tinytext", "string", "('')")]
    [InlineData("mediumtext", "string", "(CONVERT(X'E4B8ADE69687' USING utf8mb4))")]
    [InlineData("mediumtext", "string", null)]
    [InlineData("longtext", "string", null)]
    [InlineData("int", "int32", "5")]
    [InlineData("bigint", "int64", "9223372036854775807")]
    [InlineData("decimal(18,2)", "decimal", "12.50")]
    [InlineData("tinyint(1)", "bool", "1")]
    [InlineData("date", "date", null)]
    [InlineData("datetime", "datetime", null)]
    [InlineData("datetime(0)", "datetime", null)]
    [InlineData("datetime(3)", "datetime", null)]
    [InlineData("datetime(6)", "datetime", null)]
    [InlineData("time", "time", null)]
    [InlineData("time(0)", "time", null)]
    [InlineData("time(2)", "time", null)]
    [InlineData("time(6)", "time", null)]
    [InlineData("json", "json", null)]
    [InlineData("point", "point", null)]
    [InlineData("varbinary(16)", "binary", null)]
    [InlineData("tinyblob", "binary", "(X'00FF')")]
    [InlineData("blob", "binary", "(X'')")]
    [InlineData("mediumblob", "binary", null)]
    [InlineData("longblob", "binary", null)]
    public void Supported_columns_roundtrip_without_allocating_real_ids(string type, string logical, string? value)
    {
        var input = Source(new("value", type, true, DefaultSql: value)); var before = System.Text.Json.JsonSerializer.Serialize(input);
        var draft = SchemaImportDraftCompiler.Compile(input, "123");
        Assert.True(draft.ColumnsAndIndexesRepresentable, string.Join(";", draft.Issues.Select(issue => issue.Message)));
        var column = Assert.Single(draft.LogicalMetadata.ConfigColumns, column => column.ColumnName == "value");
        Assert.Equal(logical, column.LogicalType); Assert.StartsWith("draft_table_", column.ConfigTableId); Assert.StartsWith("draft_", column.Id);
        if (logical == "decimal")
            Assert.Equal(type["decimal(".Length..^1], column.ColumnLength);
        if (type is "tinytext" or "mediumtext")
        {
            Assert.Equal("nvarchar", column.ColumnType);
            Assert.Equal(type, column.ColumnLength);
            Assert.Equal(type, MySqlSchemaPlanner.CompileColumn(column).StoreType);
        }
        if (type is "tinyblob" or "blob" or "mediumblob")
        {
            Assert.Equal("blob", column.ColumnType);
            Assert.Equal(type, column.ColumnLength);
            Assert.Equal(type, MySqlSchemaPlanner.CompileColumn(column).StoreType);
        }
        Assert.Empty(draft.LogicalMetadata.ConfigPages); Assert.Empty(draft.LogicalMetadata.ConfigMenus); Assert.True(draft.UsesDraftIdentifiers);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(input));
    }

    /// <summary>反查不能丢掉固定 SRID 或旧有空间默认表达式。</summary>
    [Theory]
    [InlineData(0, null)]
    [InlineData(4326, null)]
    [InlineData(null, "(POINT(1, 2))")]
    public void Point_constraints_are_reported_as_not_representable(int? srid, string? defaultSql)
    {
        var physical = new ColumnSchema("location", "point", true, DefaultSql: defaultSql)
            { SpatialReferenceId = (uint?)srid };
        var draft = SchemaImportDraftCompiler.Compile(Source(physical), "123");
        Assert.False(draft.ColumnsAndIndexesRepresentable);
        Assert.Contains(draft.Issues, issue => issue.Member == "location" && issue.Code == "COLUMN_UNREPRESENTABLE");
        Assert.DoesNotContain(draft.LogicalMetadata.ConfigColumns, column => column.ColumnName == "location");
    }

    /// <summary>VARCHAR 和 TEXT 的空白字面量进入元数据草案时保留全部空格。</summary>
    [Theory]
    [InlineData("varchar(64)", "'  '")]
    [InlineData("text", "('  ')")]
    public void Whitespace_column_defaults_roundtrip_as_text(string type, string value)
    {
        var draft = SchemaImportDraftCompiler.Compile(Source(new("value", type, true, DefaultSql: value)), "123");
        Assert.True(draft.ColumnsAndIndexesRepresentable, string.Join(";", draft.Issues.Select(issue => issue.Message)));
        Assert.Equal("  ", Assert.Single(draft.LogicalMetadata.ConfigColumns, column => column.ColumnName == "value").DefaultValue);
    }

    /// <summary>显式空串和省略默认值必须生成不同的 DDL，并保留各自的结构指纹。</summary>
    [Theory]
    [InlineData("varchar(64)", "''")]
    [InlineData("varchar(64)", "('')")]
    [InlineData("text", "('')")]
    [InlineData("longtext", "('')")]
    public void Explicit_empty_string_default_roundtrips_distinct_from_absent_default(string type, string literal)
    {
        var empty = Source(new("value", type, true, DefaultSql: literal));
        var absent = Source(new("value", type, true));
        var emptyDraft = SchemaImportDraftCompiler.Compile(empty, "123");
        var absentDraft = SchemaImportDraftCompiler.Compile(absent, "123");
        Assert.True(emptyDraft.ColumnsAndIndexesRepresentable, string.Join(", ", emptyDraft.Issues.Select(issue => issue.Message)));
        Assert.True(absentDraft.ColumnsAndIndexesRepresentable);
        var catalog = System.Text.Json.JsonSerializer.Deserialize<MetadataCatalog>(
            System.Text.Json.JsonSerializer.Serialize(emptyDraft.LogicalMetadata))!;
        var restored = Assert.Single(catalog.ConfigColumns, column => column.ColumnName == "value");
        Assert.Equal(1, restored.IsEmptyStringDefault);
        Assert.Equal(type.StartsWith("varchar", StringComparison.Ordinal) ? "''" : "('')",
            MySqlSchemaPlanner.CompileColumn(restored).DefaultSql);
        Assert.Null(MySqlSchemaPlanner.CompileColumn(Assert.Single(absentDraft.LogicalMetadata.ConfigColumns,
            column => column.ColumnName == "value")).DefaultSql);
        Assert.NotEqual(MySqlSchemaPlanner.Fingerprint(empty.Snapshot.Schema), MySqlSchemaPlanner.Fingerprint(absent.Snapshot.Schema));
    }

    /// <summary>MySQL 物理名称保留原样，平台系统字段及索引引用使用同一逻辑名称。</summary>
    [Theory]
    [InlineData("id")]
    [InlineData("ID")]
    public void Mixed_case_source_columns_roundtrip_to_canonical_system_fields(string idName)
    {
        var physical = new TableSchema("source_record",
            [
                new(idName, "bigint", false, true),
                new("YZ_Project_ID", "bigint", true),
                new("DELETE_NO", "datetime(6)", true),
                new("Insert_Time", "datetime(6)", true),
                new("StatusCode", "varchar(12)", true)
            ],
            Indexes: [new("Idx_Source", true, ["yz_project_id", "Delete_No", "STATUSCODE"])
                { Directions = ["ASC", "DESC", "ASC"] }]);
        var input = new SchemaImportInspection(new("mysql", new("schema_import_test", [physical]), "fingerprint"), []);
        var original = System.Text.Json.JsonSerializer.Serialize(input);

        var draft = SchemaImportDraftCompiler.Compile(input, "123");

        Assert.True(draft.ColumnsAndIndexesRepresentable, string.Join("，", draft.Issues.Select(issue => issue.Code + " " + issue.Member)));
        Assert.Equal(original, System.Text.Json.JsonSerializer.Serialize(draft.Source));
        var columns = draft.LogicalMetadata.ConfigColumns;
        Assert.Equal(new[] { "id", "yz_project_id", "delete_no", "insert_time", "StatusCode" }, columns.Select(column => column.ColumnName));
        Assert.Equal(physical.Columns.Select(column => column.Name), columns.Select(column => column.Name));
        Assert.Equal("Idx_Source", Assert.Single(draft.LogicalMetadata.ConfigIndexes).GetProperty("indexName").GetString());
        var indexColumns = draft.LogicalMetadata.ConfigIndexColumns;
        Assert.Equal(new[] { "yz_project_id", "delete_no", "StatusCode" }, indexColumns.Select(column => column.GetProperty("columnName").GetString()));
        Assert.Equal(new[] { columns[1].Id, columns[2].Id, columns[4].Id }, indexColumns.Select(column => column.GetProperty("configColumnId").GetString()));
        Assert.Equal(new[] { "ASC", "DESC", "ASC" }, indexColumns.Select(column => column.GetProperty("sortDirection").GetString()));
        var compiled = MySqlSchemaPlanner.Compile(draft.LogicalMetadata, input.Snapshot.Schema.Database);
        Assert.Empty(MySqlSchemaPlanner.Compare(input.Snapshot.Schema, compiled));
        Assert.Empty(MySqlSchemaPlanner.Compare(compiled, input.Snapshot.Schema));
    }

    /// <summary>只读视图草案保留逻辑显示字段和实际物理列，也明确报告无法由结构证明的 ID 约束。</summary>
    [Theory]
    [InlineData("id", false)]
    [InlineData("id", true)]
    [InlineData("ID", false)]
    [InlineData("ID", true)]
    public void View_drafts_keep_physical_columns_and_require_separate_registration(string idName, bool nullableId)
    {
        var input = new SchemaImportInspection(
            new("mysql", new("schema_import_test",
            [
                new("customer_summary", [new(idName, "bigint", nullableId), new("name", "varchar(64)", true)]),
                new("source_record", [new("id", "bigint", false, true)])
            ]), "fingerprint"), [])
        {
            Views = new HashSet<string>(StringComparer.Ordinal) { "customer_summary" }
        };

        var draft = SchemaImportDraftCompiler.Compile(input, "123");

        Assert.False(draft.ColumnsAndIndexesRepresentable);
        var view = Assert.Single(draft.LogicalMetadata.ConfigTables, table => table.IsView == 1);
        Assert.Equal("customer_summary", view.TableName);
        Assert.Single(draft.LogicalMetadata.ConfigTables, table => table.IsView == 0 && table.TableName == "source_record");
        Assert.Contains(draft.LogicalMetadata.ConfigColumns, column =>
            column.ConfigTableId == view.Id && column.ColumnName == "name" && column.LogicalType == "string");
        var id = Assert.Single(draft.LogicalMetadata.ConfigColumns, column =>
            column.ConfigTableId == view.Id && column.ColumnName == "id" && column.LogicalType == "int64");
        Assert.Equal(idName, id.Name);
        Assert.Equal(nullableId ? 0 : 1, id.IsDbNotNull);
        Assert.False(draft.Source.Snapshot.Schema.Tables[0].Columns[0].PrimaryKey);
        Assert.Contains(draft.Issues, issue =>
            issue.Table == view.TableName && issue.Code == (nullableId ? "VIEW_ID_UNSUPPORTED" : "VIEW_ID_UNVERIFIED"));
        Assert.Empty(draft.LogicalMetadata.ConfigIndexes);
        Assert.Empty(draft.LogicalMetadata.ConfigPages);
    }

    /// <summary>未知类型、表达式和自动列均报告缺口，不能静默改变源结构。</summary>
    [Theory]
    [InlineData("float", null, false)]
    [InlineData("char(20)", null, false)]
    [InlineData("bigint unsigned", null, false)]
    [InlineData("datetime(6)", "CURRENT_TIMESTAMP(6)", true)]
    [InlineData("bigint", null, true)]
    [InlineData("decimal(65,2)", null, false)]
    [InlineData("varchar(16001)", null, false)]
    [InlineData("varbinary(0)", null, false)]
    [InlineData("int", "1 + 2", false)]
    public void Lossy_columns_are_not_coerced_to_an_existing_logical_type(string type, string? value, bool generated)
    {
        var draft = SchemaImportDraftCompiler.Compile(Source(new("value", type, true, DefaultSql: value, Generated: generated)), "123");
        Assert.False(draft.ColumnsAndIndexesRepresentable); Assert.Contains(draft.Issues, issue => issue.Code == "COLUMN_UNREPRESENTABLE" && issue.Member == "value");
        Assert.DoesNotContain(draft.LogicalMetadata.ConfigColumns, column => column.ColumnName == "value");
    }

    /// <summary>复合主键不能被现有编译器按字段名推断成单一主键id。</summary>
    [Fact]
    public void Composite_primary_key_is_explicitly_rejected()
    {
        var draft = SchemaImportDraftCompiler.Compile(Source(new("other", "bigint", false, true)), "123");
        Assert.Contains(draft.Issues, issue => issue.Code == "PRIMARY_KEY_UNSUPPORTED");
    }

    /// <summary>普通/唯一复合索引保持名称与顺序，功能、前缀等特征缺口不能生成普通ASC索引。</summary>
    [Fact]
    public void Indexes_roundtrip_and_unmodeled_features_remain_blockers()
    {
        var indexes = new[] { new IndexSchema("yzp_uk_value", true, ["value", "id"]) };
        var supported = SchemaImportDraftCompiler.Compile(Source(new("value", "varchar(64)", true), indexes), "123");
        Assert.True(supported.ColumnsAndIndexesRepresentable); Assert.Single(supported.LogicalMetadata.ConfigIndexes);
        Assert.Equal(new[] { "value", "id" }, supported.LogicalMetadata.ConfigIndexColumns.Select(column => column.GetProperty("columnName").GetString()));
        var blocked = SchemaImportDraftCompiler.Compile(Source(new("value", "varchar(64)", true), indexes, [new("source_record", "yzp_uk_value", "INDEX_FEATURE_UNSUPPORTED", "前缀")]), "123");
        Assert.False(blocked.ColumnsAndIndexesRepresentable); Assert.Empty(blocked.LogicalMetadata.ConfigIndexes);
    }

    /// <summary>连接不可用时，危险名称/重复/空/超预算输入也必须先在本地拒绝。</summary>
    [Fact]
    public async Task Invalid_source_selections_never_open_a_database_connection()
    {
        using var session = new DatabaseSession(new() { Provider = "mysql", ConnectionString = "Server=127.0.0.1;Port=1;Database=schema_import_test;User ID=unused;Password=unused", ExpectedDatabase = "schema_import_test" });
        var service = new SchemaService(session);
        foreach (var names in new[] { Array.Empty<string>(), new[] { "x", "X" }, Enumerable.Range(0, 17).Select(index => "table_" + index).ToArray() })
            await Assert.ThrowsAnyAsync<ArgumentException>(() => service.InspectForImportAsync(names));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InspectForImportAsync(["x;DROP TABLE users"]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InspectForImportAsync(["record\n"]));
    }
    /// <summary>草案还须满足既有元数据ID/排序词表，不得在保存时才强制扩大源字段类型。</summary>
    [Theory]
    [InlineData("parent_id", "int")]
    [InlineData("sort_no", "bigint")]
    public void Configuration_type_rules_are_checked_without_widening_source(string name, string type)
    {
        var draft = SchemaImportDraftCompiler.Compile(Source(new(name, type, true)), "123");
        Assert.False(draft.ColumnsAndIndexesRepresentable); Assert.Contains(draft.Issues, issue => issue.Member == name && issue.Code == "COLUMN_UNREPRESENTABLE");
    }
}
