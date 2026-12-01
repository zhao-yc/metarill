using System.Linq.Expressions;
using FreeSql;
using FreeSql.DataAnnotations;
using MySqlConnector;

namespace Metarill.Data;

/// <summary>在 MySQL 适配层转换原生空间值，使用同一轴序保存和回显。</summary>
public static class MySqlPointSql
{
    // {0} 由 FreeSql 替换为已绑定的值参数。SRID 和 WKT 都从同一参数取出。
    public const string WriteTemplate =
        "ST_PointFromText(SUBSTRING_INDEX({0}, CHAR(59 USING utf8mb4), -1), " +
        "CAST(IF(LEFT({0}, 5) = 'SRID=', SUBSTRING_INDEX(SUBSTRING({0}, 6), CHAR(59 USING utf8mb4), 1), '0') AS UNSIGNED), 'axis-order=long-lat')";

    // CONCAT 保留 NULL，非零 SRID 不能在页面查询或复制时降为笛卡尔坐标。
    public const string ReadTemplate =
        "CONVERT(CONCAT(IF(ST_SRID({0}) = 0, '', CONCAT('SRID=', ST_SRID({0}), CHAR(59 USING utf8mb4))), " +
        "ST_AsText({0}, 'axis-order=long-lat')) USING utf8mb4)";

    /// <summary>共享查询计划传入已转义的物理列表达式。</summary>
    internal static string Read(string columnSql) => ReadTemplate.Replace("{0}", columnSql, StringComparison.Ordinal);

    /// <summary>读写表达式只接收固定列或参数占位符。</summary>
    internal static string Write(string parameter) => WriteTemplate.Replace("{0}", parameter, StringComparison.Ordinal);

    /// <summary>精确搜索与首列覆盖比较原生点值，保留坐标和 SRID。</summary>
    public static ISelect<T> WhereEqual<T>(ISelect<T> query, Expression<Func<T, string?>> column, params string?[] values) where T : class
    {
        Expression? body = null;
        var method = typeof(Functions).GetMethod(nameof(Functions.Equal))!;
        foreach (var value in values)
        {
            var equal = Expression.Call(method, column.Body, Expression.Constant(value, typeof(string)));
            body = body is null ? equal : Expression.OrElse(body, equal);
        }
        return query.Where(Expression.Lambda<Func<T, bool>>(body ?? Expression.Constant(false), column.Parameters));
    }

    /// <summary>原文本搜索以 WKT 展示作为匹配内容，保留既有 LIKE 模式。</summary>
    public static ISelect<T> WhereLike<T>(ISelect<T> query, Expression<Func<T, string?>> column, string keyword) where T : class
    {
        var method = typeof(Functions).GetMethod(nameof(Functions.Like))!;
        var call = Expression.Call(method, column.Body, Expression.Constant("%" + keyword + "%"));
        return query.Where(Expression.Lambda<Func<T, bool>>(call, column.Parameters));
    }

    [ExpressionCall]
    private static class Functions
    {
        private static readonly ThreadLocal<ExpressionCallContext> context = new();

        public static bool Equal(string? column, [RawValue] string? value)
        {
            var call = GetContext();
            var storage = call.ParsedContent[nameof(column)];
            call.Result = value is null ? $"({storage} IS NULL)" : $"({storage}={Write(Bind(call, value))})";
            return false;
        }

        public static bool Like(string? column, [RawValue] string value)
        {
            var call = GetContext();
            call.Result = $"({Read(call.ParsedContent[nameof(column)])} LIKE {Bind(call, value)})";
            return false;
        }

        private static ExpressionCallContext GetContext() => context.Value is { DataType: DataType.MySql } call
            ? call : throw new NotSupportedException("POINT 查询需要 MySQL 表达式。");

        private static string Bind(ExpressionCallContext call, string value)
        {
            var name = "mt_point_" + Guid.NewGuid().ToString("N");
            call.UserParameters.Add(new MySqlParameter(name, MySqlDbType.VarChar) { Value = value });
            return "@" + name;
        }
    }
}
