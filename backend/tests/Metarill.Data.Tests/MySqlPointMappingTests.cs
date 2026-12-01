using System.Reflection;
using FreeSql.DataAnnotations;
using Metarill.Core.Contracts;
using Metarill.Data.Queries;
using Xunit;

namespace Metarill.Data.Tests;

/// <summary>使用实际 FreeSql MySQL 方言检查点列的读写 SQL，无需连接服务器。</summary>
public sealed class MySqlPointMappingTests
{
    [Fact]
    public void Point_uses_the_same_native_conversion_in_mapped_crud_and_query()
    {
        const string value = "SRID=4326;POINT(123.125 -44.25)";
        using var orm = new MySqlDatabaseProvider().CreateOrm(new()
        {
            ExpectedDatabase = "offline",
            ConnectionString = "Server=127.0.0.1;Database=offline"
        });

        var row = new Row { Id = 10, Point = value };
        var insert = orm.Insert(row).ToSql();
        var update = orm.Update<Row>().Set(row => row.Point, value).Where(row => row.Id == 10).ToSql();
        Assert.Contains("ST_PointFromText(SUBSTRING_INDEX(@", insert);
        Assert.Contains("ST_PointFromText(SUBSTRING_INDEX(@", update);
        Assert.DoesNotContain(value, insert);
        Assert.DoesNotContain(value, update);

        var read = orm.Select<Row>().ToSql();
        var projection = orm.Select<Row>().ToSql(item => new Row { Point = item.Point });
        Assert.Contains("ST_AsText(a.`location`, 'axis-order=long-lat')", read);
        Assert.Contains("ST_AsText(a.`location`, 'axis-order=long-lat')", projection);

        var exact = MySqlPointSql.WhereEqual(orm.Select<Row>(), item => item.Point, value, null).ToSql();
        Assert.Contains("a.`location`=ST_PointFromText", exact);
        Assert.Contains("a.`location` IS NULL", exact);
        Assert.DoesNotContain(value, exact);
        var fuzzy = MySqlPointSql.WhereLike(orm.Select<Row>(), item => item.Point, "123.125").ToSql();
        Assert.Contains("ST_AsText(a.`location`, 'axis-order=long-lat')) USING utf8mb4) LIKE @mt_point_", fuzzy);
        Assert.DoesNotContain("123.125", fuzzy);
    }

    /// <summary>非冗余固定查询使用同一 MySQL 文本，并将精确坐标独立绑定。</summary>
    [Fact]
    public void Nonredundant_point_filters_keep_srid_and_parameter_binding()
    {
        var catalog = NonRedundantReadTests.Catalog("mt_point_root", "mt_point_party");
        catalog.ConfigColumns.Add(new()
        {
            Id = "9900", ConfigTableId = "1", ColumnName = "location", LogicalType = "point", ColumnType = "point"
        });
        var plan = MySqlNonRedundantReadCompiler.Compile(catalog, "1", ["id", "location"]);
        Assert.Contains("ST_AsText(", plan.Expression("location"));

        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var methods = typeof(MySqlNonRedundantReader);
        var filter = new FixedReadFilter("location", FixedReadComparison.Equal, "srid=4326;point (123.5 -1)");
        var prepared = Assert.IsType<FixedReadFilter>(methods.GetMethod("Prepare", flags)!.Invoke(null, [plan, filter]));
        var sql = Assert.IsType<string>(methods.GetMethod("Filter", flags)!.Invoke(null, [plan, prepared, 0]));
        Assert.Contains("ST_PointFromText(SUBSTRING_INDEX(@filter_0,", sql);
        Assert.DoesNotContain("123.5", sql);

        using var command = new MySqlConnector.MySqlCommand();
        methods.GetMethod("Bind", flags)!.Invoke(null, [command, "100", new[] { prepared }]);
        Assert.Equal("SRID=4326;POINT(123.5 -1)", command.Parameters["filter_0"].Value);
    }

    [Theory]
    [InlineData("point (.5 1e2)", "POINT(0.5 100)")]
    [InlineData("srid = 004326; point (123 -56)", "SRID=4326;POINT(123 -56)")]
    [InlineData("SRID=0;POINT(1 2)", "POINT(1 2)")]
    [InlineData(" ", null)]
    public void Valid_text_preserves_coordinates_and_reference_id(string text, string? expected) =>
        Assert.Equal(expected, PointFieldValue.ParseText(text));

    [Theory]
    [InlineData("POINT(1, 2)")]
    [InlineData("POINT(1 2 3)")]
    [InlineData("LINESTRING(0 0,1 1)")]
    [InlineData("POINT(NaN 1)")]
    [InlineData("POINT(1e999 1)")]
    [InlineData("POINT(1e-999 1)")]
    [InlineData("SRID=4294967296;POINT(1 2)")]
    public void Invalid_nonempty_text_never_becomes_a_null_point(string text) =>
        Assert.Throws<System.Text.Json.JsonException>(() => PointFieldValue.ParseText(text));

    [Table(Name = "point_test")]
    private sealed class Row
    {
        [Column(IsPrimary = true)]
        public long Id { get; set; }

        [Column(Name = "location", RewriteSql = MySqlPointSql.WriteTemplate, RereadSql = MySqlPointSql.ReadTemplate)]
        public string? Point { get; set; }
    }
}
