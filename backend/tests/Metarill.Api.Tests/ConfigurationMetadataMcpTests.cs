using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Api.Mcp;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using MySqlConnector;
using Xunit;

namespace Metarill.Api.Tests;

/// <summary>用实际平台物理元数据和只读驱动夹具执行配置工具，记录投影、项目参数与快照。</summary>
public sealed class ConfigurationMetadataMcpTests
{
    private const long Project = 9007199254740993L;
    private const long Table = 9007199254741001L;
    private const long Column = 9007199254741011L;
    private const long Page = 9007199254741021L;
    private const long Field = 9007199254741031L;

    [Fact]
    public async Task Original_configuration_tools_read_scoped_records_and_keep_legacy_json_shape()
    {
        var registry = Registry();
        var provider = new ReadProvider();
        using var session = new DatabaseSession(new() { ExpectedDatabase = "offline" }, null, provider);
        var context = new DefaultHttpContext();
        var identity = new AuthenticatedIdentity(new(1, "合成管理员", true, Id(Project), "9"), new HashSet<string>(), 2, null);
        context.Items[typeof(AuthenticatedIdentity)] = identity;
        var auth = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = context }, registry);
        var reader = new ConfigurationMetadataReader(new SqlRowStore(session, registry.Platform), auth);
        var logger = NullLogger<ConfigurationMetadataMcpTools>.Instance;
        var token = CancellationToken.None;

        var tables = Success(await ConfigurationMetadataMcpTools.ListTables(Id(Project), reader, auth, logger, token));
        Assert.Equal(1, tables.GetProperty("count").GetInt32());
        Assert.Equal(Id(Table), Assert.Single(tables.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        var table = Success(await ConfigurationMetadataMcpTools.GetTable(Id(Table), reader, auth, logger, token));
        Assert.Equal("合成项目", table.GetProperty("yzProjectName").GetString());
        Assert.False(table.TryGetProperty("connString", out _));

        var columns = Success(await ConfigurationMetadataMcpTools.ListColumns(Id(Table), reader, auth, logger, token));
        Assert.Equal(new[] { Id(Column + 1), Id(Column) }, columns.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        var column = Success(await ConfigurationMetadataMcpTools.GetColumn(Id(Column), reader, auth, logger, token));
        Assert.Equal("合成表", column.GetProperty("configTableName").GetString());
        Assert.Equal("List", column.GetProperty("controlKind").GetString());

        var pages = Success(await ConfigurationMetadataMcpTools.ListPages(Id(Table), reader, auth, logger, token));
        Assert.Equal(1, pages.GetProperty("count").GetInt32());
        var page = Success(await ConfigurationMetadataMcpTools.GetPage(Id(Page), reader, auth, logger, token));
        Assert.Equal("23", page.GetProperty("pageSize").GetString());
        Assert.Equal("enabled=1", page.GetProperty("whereSql").GetString());

        var fields = Success(await ConfigurationMetadataMcpTools.ListPageColumns(Id(Page), reader, auth, logger, token));
        Assert.Equal(Id(Field), Assert.Single(fields.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        var field = Success(await ConfigurationMetadataMcpTools.GetPageColumn(Id(Field), reader, auth, logger, token));
        Assert.Equal(Id(Column), field.GetProperty("configColumnId").GetString());
        Assert.Equal("合成页面", field.GetProperty("configPageName").GetString());
        Assert.Equal("合成字段", field.GetProperty("configColumnName").GetString());
        Assert.Equal("owner_id", field.GetProperty("configColumnColumnName").GetString());

        Forbidden(await ConfigurationMetadataMcpTools.GetTable(Id(Table + 1), reader, auth, logger, token));
        Forbidden(await ConfigurationMetadataMcpTools.GetTable(Id(Table + 2), reader, auth, logger, token));
        Forbidden(await ConfigurationMetadataMcpTools.GetPageColumn(Id(Field + 1), reader, auth, logger, token));
        var before = provider.Reads;
        Forbidden(await ConfigurationMetadataMcpTools.ListTables(Id(Project + 1), reader, auth, logger, token));
        Error("YZP_INVALID_ARGUMENT", await ConfigurationMetadataMcpTools.GetTable("1e3", reader, auth, logger, token));
        Error("YZP_INVALID_ARGUMENT", await ConfigurationMetadataMcpTools.GetColumnReferences("1e3", null!, auth, logger, token));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { GrantId = 5 };
        Forbidden(await ConfigurationMetadataMcpTools.ListTables(Id(Project), reader, auth, logger, token));
        context.Items[typeof(AuthenticatedIdentity)] = identity with { Actor = identity.Actor with { IsAdministrator = false } };
        Forbidden(await ConfigurationMetadataMcpTools.GetPage(Id(Page), reader, auth, logger, token));
        Assert.Equal(before, provider.Reads);
    }

    private static JsonElement Success(CallToolResult reply)
    {
        var text = Assert.Single(reply.Content.OfType<TextContentBlock>()).Text;
        Assert.False(reply.IsError == true, text);
        var body = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.True(body.GetProperty("ok").GetBoolean());
        return body.GetProperty("data");
    }

    private static void Forbidden(CallToolResult reply) => Error("YZP_FORBIDDEN", reply);

    private static void Error(string code, CallToolResult reply)
    {
        Assert.True(reply.IsError);
        var body = JsonSerializer.Deserialize<JsonElement>(Assert.Single(reply.Content.OfType<TextContentBlock>()).Text);
        Assert.Equal(code, body.GetProperty("error").GetProperty("code").GetString());
        Assert.False(body.TryGetProperty("data", out _));
    }

    private static string Id(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>沿测试当前仓库查找平台源目录，确保投影字段实际存在。</summary>
    private static MetadataRegistry Registry([CallerFilePath] string sourceFile = "")
    {
        foreach (var path in new[] { Path.GetDirectoryName(sourceFile)!, Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            {
                var metadata = Path.Combine(directory.FullName, "backend", "metadata");
                if (File.Exists(Path.Combine(metadata, "platform.json")))
                    return new(Path.Combine(metadata, "platform.json"), Path.Combine(metadata, "demo.json"));
            }
        throw new DirectoryNotFoundException("未找到 Metarill 平台元数据。");
    }

    private sealed class ReadProvider : IDatabaseProvider
    {
        private readonly Dictionary<string, Dictionary<string, object?>[]> rows = new()
        {
            ["yz_project"] = [Row(Project, Project, ("name", "合成项目"))],
            ["config_table"] = [Row(Table, Project, ("name", "合成表"), ("conn_string", "合成凭据")),
                Row(Table + 1, Project + 1, ("name", "异项目")), Row(Table + 2, Project, ("delete_no", "删除")),
                Row(Table + 3, Project + 1)],
            ["config_column"] = [Row(Column, Project, ("config_table_id", Table), ("name", "合成字段"), ("column_name", "owner_id"),
                ("control_kind", "List"), ("sort_no", 2)), Row(Column + 1, Project, ("config_table_id", Table), ("sort_no", -1)),
                Row(Column + 2, Project + 1, ("config_table_id", Table + 3))],
            ["config_page"] = [Row(Page, Project, ("config_table_id", Table), ("name", "合成页面"), ("page_size", 23), ("where_sql", "enabled=1"))],
            ["config_page_column"] = [Row(Field, Project, ("config_page_id", Page), ("config_column_id", Column)),
                Row(Field + 1, Project, ("config_page_id", Page), ("config_column_id", Column + 2))]
        };

        public int Reads { get; private set; }
        public string Name => "mysql";
        public DatabaseCapabilities Capabilities => new("mysql", true, false);
        public string QuoteIdentifier(string identifier) => "`" + identifier + "`";
        public string ParameterPlaceholder(string name) => "@" + name;
        public void Validate(DatabaseOptions options) { }
        public IFreeSql CreateOrm(DatabaseOptions options) => throw new NotSupportedException();
        public DbConnection CreateConnection(DatabaseOptions options) => new ReadConnection(this);
        public ValueTask<DbTransaction> BeginReadSnapshotAsync(DbConnection connection, CancellationToken token = default) =>
            connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);

        private static Dictionary<string, object?> Row(long id, long project, params (string Key, object? Value)[] values)
        {
            var row = new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project };
            foreach (var (key, value) in values) row.Add(key, value);
            return row;
        }

        /// <summary>只解释产品发出的固定且参数化的 SELECT，确保每次读取都在项目范围及快照内。</summary>
        public DbDataReader Execute(string sql, DbParameterCollection parameters, DbTransaction? transaction)
        {
            Reads++;
            Assert.Equal(IsolationLevel.RepeatableRead, transaction?.IsolationLevel);
            var shape = Regex.Match(sql, @"\ASELECT (.+) FROM `([a-z_]+)` WHERE (.+)\z");
            Assert.True(shape.Success, sql);
            var fields = shape.Groups[1].Value.Split(',').Select(value => value.Trim('`')).ToArray();
            Assert.DoesNotContain("conn_string", fields);
            var table = shape.Groups[2].Value;
            var filters = shape.Groups[3].Value.Split(" AND ");
            Assert.Contains("`delete_no` IS NULL", filters);
            var where = new Dictionary<string, object?>();
            foreach (var filter in filters.Where(value => value != "`delete_no` IS NULL"))
            {
                var equality = Regex.Match(filter, @"\A`([a-z_]+)`=(@p\d+)\z");
                Assert.True(equality.Success, filter);
                where.Add(equality.Groups[1].Value, parameters[equality.Groups[2].Value].Value);
            }
            Assert.Equal(Project, where[table == "yz_project" ? "id" : "yz_project_id"]);
            var data = new DataTable();
            foreach (var field in fields) data.Columns.Add(field, typeof(object));
            foreach (var row in rows[table].Where(row => row.GetValueOrDefault("delete_no") is null &&
                where.All(pair => Equals(row.GetValueOrDefault(pair.Key), pair.Value))))
                data.Rows.Add(fields.Select(field => row.GetValueOrDefault(field) ?? DBNull.Value).ToArray());
            return data.CreateDataReader();
        }
    }

    private sealed class ReadConnection(ReadProvider provider) : DbConnection
    {
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "offline";
        public override string DataSource => "offline";
        public override string ServerVersion => "8.4";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Open() { }
        public override void Close() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel level) => new ReadTransaction(this, level);
        protected override DbCommand CreateDbCommand() => new ReadCommand(this, provider);
    }

    private sealed class ReadTransaction(ReadConnection connection, IsolationLevel level) : DbTransaction
    {
        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => level;
        public override void Commit() { }
        public override void Rollback() { }
    }

    private sealed class ReadCommand(ReadConnection connection, ReadProvider provider) : DbCommand
    {
        private readonly MySqlCommand parameters = new();
        [AllowNull] public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection => parameters.Parameters;
        protected override DbParameter CreateDbParameter() => new MySqlParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => provider.Execute(CommandText, Parameters, Transaction);
        public override void Cancel() { }
        public override void Prepare() { }
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object ExecuteScalar() => throw new NotSupportedException();
    }
}
