using System.Text;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Xunit;
namespace Metarill.Data.Tests;

/// <summary>TEXT默认值只允许原安全字符串常量；服务器表达式标记不能误判成生成列或接受原SQL。</summary>
public sealed class MySqlTextDefaultTests
{
    /// <summary>默认文字经过生成计划和反查草案后保留反斜杠、引号、Unicode 及控制字符。</summary>
    [Theory]
    [InlineData("90")]
    [InlineData("text")]
    [InlineData("max")]
    public void Escaped_defaults_are_compiled_and_imported_as_the_same_value(string length)
    {
        const string value = "C:\\路径\\new\\tab\\'尾\\\n\t\0";
        var hex = Convert.ToHexString(Encoding.UTF8.GetBytes(value));
        var column = new ColumnMetadata { Id = "2", ConfigTableId = "1", ColumnName = "file_path",
            LogicalType = "string", ColumnLength = length, DefaultValue = value };
        var planned = MySqlSchemaPlanner.CompileColumn(column);
        var expected = length == "90" ? $"_utf8mb4 X'{hex}'" : $"(CONVERT(X'{hex}' USING utf8mb4))";
        Assert.Equal(expected, planned.DefaultSql);
        var snapshot = new ColumnSchema(planned.Name, planned.StoreType, true,
            DefaultSql: length == "90" ? expected : $"convert(0x{hex.ToLowerInvariant()} using utf8mb4)");
        var input = new SchemaImportInspection(new("mysql", new("text_test",
            [new("path_config", [new("id", "bigint", false, true), snapshot])]), "fingerprint"), []);

        var draft = SchemaImportDraftCompiler.Compile(input, "1");
        Assert.True(draft.ColumnsAndIndexesRepresentable, string.Join(", ", draft.Issues.Select(issue => issue.Message)));
        var mapped = Assert.Single(draft.LogicalMetadata.ConfigColumns, field => field.ColumnName == column.ColumnName);
        Assert.Equal(value, mapped.DefaultValue);
        Assert.Equal(planned, MySqlSchemaPlanner.CompileColumn(mapped));
        var expectedSchema = new DatabaseSchema("text_test", [new("path_config", [new("id", "bigint", false, true), planned])]);
        Assert.Equal(MySqlSchemaPlanner.Fingerprint(expectedSchema), MySqlSchemaPlanner.Fingerprint(input.Snapshot.Schema));
    }

    /// <summary>长文本常量带括号，普通VARCHAR合同不变，SQL形态输入也只成为字面值。</summary>
    [Theory][InlineData("text")][InlineData("max")]
    public void Text_constant_is_expression_wrapped_without_executing_input(string length)
    {
        var column=new ColumnMetadata{Id="1",ConfigTableId="1",ColumnName="values_text",LogicalType="string",ColumnLength=length,DefaultValue="['甲'); DROP TABLE users;--']"};
        Assert.Equal("('[甲]')",Normalize("_utf8mb4'[甲]'"));
        var result=MySqlSchemaPlanner.CompileColumn(column);Assert.Equal("('[''甲''); DROP TABLE users;--'']')",result.DefaultSql);
        column.ColumnLength="255";Assert.Equal("'[''甲''); DROP TABLE users;--'']'",MySqlSchemaPlanner.CompileColumn(column).DefaultSql);
    }
    /// <summary>只归一MySQL实际返回的固定字符串字面量、字符集和单层括号。</summary>
    [Theory][InlineData("'[\"9007199254740993\"]'","('[\"9007199254740993\"]')")][InlineData("_utf8mb4'中文'","('中文')")][InlineData("(_utf8mb4'a''b')","('a''b')")][InlineData("'a\\'b'","('a''b')")]
    [InlineData("_utf8mb4\\'[\"9007199254750003\"]\\'","('[\"9007199254750003\"]')")]
    [InlineData("_utf8mb4\\'a\\\\nb\\'","(CONVERT(X'610A62' USING utf8mb4))")]
    [InlineData("_utf8mb4\\'a\\\\rb\\'","(CONVERT(X'610D62' USING utf8mb4))")]
    [InlineData("_utf8mb4\\'a\\\\tb\\'","(CONVERT(X'610962' USING utf8mb4))")]
    [InlineData("""_utf8mb4\'C:\\\\bin\\\\name\'""","(CONVERT(X'433A5C62696E5C6E616D65' USING utf8mb4))")]
    [InlineData("""'a\\nb'""","(CONVERT(X'615C6E62' USING utf8mb4))")]
    public void Inspection_accepts_only_known_literal_shapes(string raw,string expected)=>Assert.Equal(expected,Normalize(raw));
    /// <summary>函数、运算、未知字符集和转义仍受原生成表达式保护。</summary>
    [Theory][InlineData("(uuid())")][InlineData("('a'+'b')")][InlineData("_latin1'a'")][InlineData("'a' OR 1=1")][InlineData("'\\x'")]
    [InlineData("_utf8mb4\\'a\\\\xb\\'")]
    [InlineData("convert(0xFF using utf8mb4)")][InlineData("convert(0x1 using utf8mb4)")]
    [InlineData("convert(0x4142 using latin1)")][InlineData("convert(concat('A','B') using utf8mb4)")]
    public void Inspection_rejects_unproved_expressions(string raw)=>Assert.Null(Normalize(raw));
    /// <summary>真实列的默认值不能被别列注释里的伪定义覆盖，括号及多字节正文保留。</summary>
    [Fact]
    public void Show_create_reads_actual_text_literal_and_rejects_arbitrary_expression()
    {
        const string ddl = """
            CREATE TABLE `source` (
              `id` bigint NOT NULL COMMENT '相似内容
              `value-text` mediumtext DEFAULT (_utf8mb4''别列''),
              ',
              `value-text` mediumtext CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL DEFAULT (_utf8mb4'中)文'),
              `other_value` tinytext DEFAULT (lower(_utf8mb4'X'))
            ) ENGINE=InnoDB
            """;
        Assert.True(MySqlTextDefault.TryReadCreateDefault(ddl, "value-text", "mediumtext", "", out var value));
        Assert.Equal("('中)文')", value);
        Assert.False(MySqlTextDefault.TryReadCreateDefault(ddl, "other_value", "tinytext", "", out _));
    }

    /// <summary>现有草案仍能读取已识别的快照默认值拼写。</summary>
    private static string? Normalize(string raw) =>
        MySqlTextDefault.TryRead(raw, out var value) ? MySqlTextDefault.Format(value, longText: true) : null;
}
