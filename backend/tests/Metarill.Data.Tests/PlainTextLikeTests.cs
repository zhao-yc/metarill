using System.Data.Common;
using System.Reflection;
using FreeSql.DataAnnotations;
using Metarill.Data.Queries;
using MySqlConnector;
using Xunit;

namespace Metarill.Data.Tests;

/// <summary>原普通文本与已确认的名称字面搜索分离；SQL编译不打开连接。</summary>
public sealed class PlainTextLikeTests
{
    /// <summary>模式关键词只在参数中，不采用LOCATE或ESCAPE重写旧%/_及反斜杠规则。</summary>
    [Fact]public void Physical_pattern_uses_column_like_with_parameter_and_keeps_scope()
    {
        using var session=Session();var scoped=session.Select<Row>().As("plain_text").Where(row=>row.ProjectId==17);
        var sql=StringNameQuery.ApplyPattern(session,scoped,row=>row.Name,"Café'_%!\\").ToSql();
        Assert.Contains("plain_text.`name` LIKE @mt_text_pattern_",sql);Assert.Contains("ProjectId",sql);
        Assert.DoesNotContain("Café",sql);Assert.DoesNotContain("LOCATE",sql,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("ESCAPE",sql);
        var literal=StringNameQuery.ApplyLike(session,session.Select<Row>(),row=>row.Name,"x_y").ToSql();Assert.Contains("ESCAPE '!'",literal);
    }
    /// <summary>编号只转换为比较文本，SQL 仍命中实际长整数列并单独绑定原 LIKE 词元。</summary>
    [Fact]
    public void Id_pattern_compiles_parameterized_like_on_actual_bigint()
    {
        using var session = Session();
        var scoped = session.Select<Row>().As("original_page").Where(row => row.ProjectId == 17);
        var sql = StringNameQuery.ApplyIdPattern(session, scoped, row => row.Id, "900719925474099_%").ToSql();
        Assert.Contains("original_page.`Id` LIKE @mt_text_pattern_", sql);
        Assert.Contains("ProjectId", sql);
        Assert.DoesNotContain("900719925474099", sql);
        Assert.DoesNotContain("ESCAPE", sql);
        Assert.Throws<ArgumentException>(() => StringNameQuery.ApplyIdPattern(session, scoped, row => row.Id + 1, "90"));
    }

    /// <summary>同一固定计划区分原模式与字面Contains，绑定结构保持参数化且不丢项目范围。</summary>
    [Theory][InlineData(true)][InlineData(false)]public void Nonredundant_pattern_and_literal_have_distinct_binding(bool pattern)
    {
        var plan=NonRedundantReadTests.Plan(NonRedundantReadTests.Catalog("mt_pattern_root","mt_pattern_party"));
        var comparison=pattern?FixedReadComparison.LikePattern:FixedReadComparison.Contains;var filter=new FixedReadFilter("name",comparison,"x_y%!\\");
        var method=typeof(MySqlNonRedundantReader).GetMethod("Filter",BindingFlags.Static|BindingFlags.NonPublic)!;
        var sql=(string)method.Invoke(null,[plan,filter,0])!;Assert.Contains(" LIKE @filter_0",sql);Assert.Equal(!pattern,sql.Contains("ESCAPE '!'",StringComparison.Ordinal));
        using var command=new MySqlCommand();typeof(MySqlNonRedundantReader).GetMethod("Bind",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[command,"17",new[]{filter}]);
        Assert.Equal(pattern?"%x_y%!\\%":"%x!_y!%!!\\%",command.Parameters.Cast<DbParameter>().Single(p=>p.ParameterName.TrimStart('@')=="filter_0").Value);
    }
    /// <summary>物理 JSON 和联接 JSON 的原文本筛选沿用参数化协议和实际读取范围。</summary>
    [Theory]
    [InlineData(FixedReadComparison.LikePattern, "x_y%", " LIKE @filter_0", "%x_y%%")]
    [InlineData(FixedReadComparison.Equal, "{\"key\":1}", "=@filter_0", "{\"key\":1}")]
    [InlineData(FixedReadComparison.LikePattern, "x_y%", " LIKE @filter_0", "%x_y%%", true)]
    [InlineData(FixedReadComparison.Equal, "{\"key\":1}", "=@filter_0", "{\"key\":1}", true)]
    public void Json_filter_keeps_the_original_operator_and_parameter(
        FixedReadComparison comparison, string input, string expectedSql, string expectedParameter, bool joined = false)
    {
        var catalog = NonRedundantReadTests.Catalog("mt_json_root", "mt_json_party");
        var fieldName = joined ? "bill_amount" : "name";
        foreach (var column in catalog.ConfigColumns.Where(column => joined ? column.Id is "110" or "26" : column.Id == "12"))
        {
            column.LogicalType = "json";
            column.ColumnType = "json";
        }
        var plan = NonRedundantReadTests.Plan(catalog);
        if (joined)
        {
            Assert.Contains("LEFT JOIN `mt_json_party`", plan.From, StringComparison.Ordinal);
            Assert.Equal(new("mt_json_party", "amount"), plan.Origins[fieldName]);
            Assert.Contains("`yz_project_id`", plan.Scope, StringComparison.Ordinal);
        }
        const BindingFlags methodFlags = BindingFlags.Static | BindingFlags.NonPublic;
        var prepare = typeof(MySqlNonRedundantReader).GetMethod("Prepare", methodFlags)!;
        var filter = Assert.IsType<FixedReadFilter>(prepare.Invoke(null, [plan, new FixedReadFilter(fieldName, comparison, input)]));
        var sql = Assert.IsType<string>(typeof(MySqlNonRedundantReader).GetMethod("Filter", methodFlags)!
            .Invoke(null, [plan, filter, 0]));
        Assert.StartsWith(plan.Expression(fieldName), sql, StringComparison.Ordinal);
        Assert.EndsWith(expectedSql, sql, StringComparison.Ordinal);
        Assert.DoesNotContain(input, sql, StringComparison.Ordinal);
        using var command = new MySqlCommand();
        typeof(MySqlNonRedundantReader).GetMethod("Bind", methodFlags)!.Invoke(null, [command, "17", new[] { filter }]);
        Assert.Equal(expectedParameter, command.Parameters.Cast<DbParameter>()
            .Single(parameter => parameter.ParameterName.TrimStart('@') == "filter_0").Value);
    }

    /// <summary>普通 JSON 字段的文本匹配不能被用作未注册的数组成员或范围筛选。</summary>
    [Theory]
    [InlineData(FixedReadComparison.Contains)]
    [InlineData(FixedReadComparison.In)]
    [InlineData(FixedReadComparison.Greater)]
    public async Task Physical_json_filter_rejects_other_operations_before_connecting(FixedReadComparison comparison)
    {
        using var session = Session();
        var catalog = NonRedundantReadTests.Catalog("mt_json_root", "mt_json_party");
        catalog.ConfigColumns.Single(column => column.ConfigTableId == "1" && column.ColumnName == "name").LogicalType = "json";
        var plan = NonRedundantReadTests.Plan(catalog);
        object input = comparison == FixedReadComparison.In ? new object[] { "1" } : "1";
        var reader = new MySqlNonRedundantReader(session);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadPageAsync(plan, [new("name", comparison, input)], [], 1, 10));
        Assert.Contains("JSON 筛选只支持", error.Message);
    }

    /// <summary>模式不能借任意表达式／忽略列扩大查询，空值和空白继续由生成过滤入口跳过。</summary>
    [Fact]public void Pattern_rejects_unmapped_expression_and_blank_before_query_mutation()
    {
        using var session=Session();var query=session.Select<Row>();var before=query.ToSql();
        Assert.Throws<ArgumentException>(()=>StringNameQuery.ApplyPattern(session,query,row=>row.Name!.Trim(),"x"));
        Assert.Throws<ArgumentException>(()=>StringNameQuery.ApplyPattern(session,query,row=>row.Ignored,"x"));
        Assert.Throws<ArgumentException>(()=>StringNameQuery.ApplyPattern(session,query,row=>row.Name," "));Assert.Equal(before,query.ToSql());
    }
    /// <summary>枚举新增项仅允许文本，不以类型转换掩盖数值字段或null错误。</summary>
    [Theory][InlineData("id",true)][InlineData("name",false)]public async Task Pattern_invalid_type_is_rejected_before_connecting(string field,bool numeric)
    {
        using var session=Session();var reader=new MySqlNonRedundantReader(session);var plan=NonRedundantReadTests.Plan(NonRedundantReadTests.Catalog("mt_pattern_root","mt_pattern_party"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>reader.ReadPageAsync(plan,[new(field,FixedReadComparison.LikePattern,numeric?"1":null)],[],1,10));
    }
    /// <summary>只编译SQL，端口1及假凭据不能用于真实连接。</summary>
    private static DatabaseSession Session()=>new(new(){ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"});
    private sealed class Row
    {
        [Column(IsPrimary=true)]public long Id{get;set;}
        public long ProjectId{get;set;}
        [Column(Name="name")]public string? Name{get;set;}
        [Column(IsIgnore=true)]public string? Ignored{get;set;}
    }
}
