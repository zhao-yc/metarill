using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Metarill.Data;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using MySqlConnector;
using Xunit;
using Xunit.Abstractions;

namespace Metarill.Api.Tests;

public sealed class PlatformBootstrapSchemaTests(ITestOutputHelper output)
{
    /// <summary>运行显式初始化到结构预览，核对受管实体表、登录日志表及非物理功能表。</summary>
    [Fact]
    public async Task Explicit_platform_bootstrap_previews_the_login_audit_table()
    {
        var (registry, models) = LoadPublishedModels();
        var provider = new PreviewProvider();
        var options = new DatabaseOptions { Provider = "mysql", ExpectedDatabase = "offline_platform" };
        using var session = new DatabaseSession(options, DispatchProxy.Create<IFreeSql, UnusedOrm>(), provider);
        var store = new SqlRowStore(session, models.Compose(registry.Platform));
        var bootstrap = new BootstrapService(session, new SchemaService(session), store, new MetadataRepository(store, registry), registry, models);

        await Assert.ThrowsAsync<StopBeforeApply>(() => bootstrap.InitializeAsync("synthetic-owner", "synthetic-password", options));

        Assert.DoesNotContain(registry.Platform.ConfigTables, table => table.TableName == "yz_manager_log");
        Assert.Contains(registry.Platform.ConfigTables, table => table.TableName == "copy_table" && table.IsFunctionTable == 1);
        Assert.DoesNotContain("copy_table", provider.PreviewTables);
        var expectedTables = registry.Platform.ConfigTables.Where(table => table.IsFunctionTable == 0 && table.IsView == 0)
            .Select(table => table.TableName).Append("yz_manager_log").Order(StringComparer.Ordinal);
        Assert.Equal(expectedTables, provider.PreviewTables);
    }

    /// <summary>从空库的生产建表计划核对关系 ID、排序列及同形索引，包含合成的基础设施表。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shipped_mysql_catalog_keeps_key_types_and_distinct_indexes(bool platform)
    {
        var (registry, models) = LoadPublishedModels();
        var catalog = models.Compose(platform ? registry.Platform : registry.Demo);
        const string database = "offline_structure_audit";
        var schema = MySqlSchemaPlanner.Compile(catalog, database);
        var plan = MySqlSchemaPlanner.Compare(new DatabaseSchema(database, []), schema);

        Assert.Equal(schema.Tables.Count, plan.Count);
        Assert.All(plan, change => Assert.Equal("createTable", change.Kind));
        Assert.DoesNotContain(schema.Tables, table => table.Name == "copy_table");
        if (platform)
        {
            var contract = Assert.Single(schema.Tables, table => table.Name == "project_contract");
            var ratio = Assert.Single(contract.Columns, column => column.Name == "maintenance_fee_ratio");
            Assert.Equal("decimal(5,2)", ratio.StoreType);
            var accounts = Assert.Single(schema.Tables, table => table.Name == "bank_account");
            var identity = Assert.Single(accounts.Indexes!, index => index.Name == "yzp_uk_bank_account_identity");
            Assert.True(identity.Unique);
            Assert.Equal(new[] { "bank_name", "account_no", "currency" }, identity.Columns);
            var ledger = Assert.Single(schema.Tables, table => table.Name == "bank_transaction");
            Assert.Contains(ledger.Indexes!, index => index.Name == "yzp_uk_bank_transaction_fingerprint" && index.Unique);
            var chronological = Assert.Single(ledger.Indexes!, index => index.Name == "yzp_idx_bank_transaction_account_time");
            Assert.Equal(new[] { "bank_account_id", "transaction_time", "transaction_order" }, chronological.Columns);
            var versions = Assert.Single(schema.Tables, table => table.Name == "yz_yzp_version");
            Assert.Equal("varchar(500)", Assert.Single(versions.Columns, column => column.Name == "name").StoreType);
            Assert.Equal("varchar(50)", Assert.Single(versions.Columns, column => column.Name == "notes").StoreType);
            Assert.DoesNotContain(versions.Columns, column => column.Name == "yz_project_id");
        }
        foreach (var table in schema.Tables)
        {
            var primary = Assert.Single(table.Columns, column => column.PrimaryKey);
            Assert.Equal("id", primary.Name);
            Assert.Equal("bigint", primary.StoreType);
            Assert.False(primary.Nullable);
            foreach (var column in table.Columns)
            {
                var type = (table.Name, column.Name) switch
                {
                    // OAuth 客户端与幂等请求标识属于字符串协议，即使名称以 _id 结尾。
                    ("sys_agent_grant", "client_id") or ("sys_agent_task", "request_id") => "varchar",
                    // 原付款子页直接读取 YZP 旧表，这三个引用保持发布时的物理长度。
                    ("project_payment_record", "project_contract_id" or "project_customer_id") => "varchar(50)",
                    ("project_payment_record", "bank_transaction_id") => "varchar(100)",
                    ("project_contract", "yz_project_id" or "project_customer_id") or
                    ("project_payment_plan" or "project_invoice_record", "project_contract_id") or
                    ("bank_transaction", "bank_account_id") or ("project_monitor_target", "target_yz_project_id") or
                    ("project_monitor_record", "project_monitor_target_id") => "varchar(50)",
                    (_, "sort_no") => "int",
                    (_, var name) when name.EndsWith("_id", StringComparison.Ordinal) => "bigint",
                    _ => null
                };
                if (type == "varchar")
                    Assert.StartsWith("varchar(", column.StoreType);
                else if (type is not null)
                    Assert.Equal(type, column.StoreType);
            }

            var indexes = new[] { new IndexSchema("PRIMARY", true, ["id"]) }.Concat(table.Indexes ?? []);
            var duplicates = indexes.GroupBy(index => (index.Unique, OrderedColumns: string.Join(",",
                    index.Columns.Select((column, position) =>
                        column.ToLowerInvariant() + ":" + (index.Directions?[position] ?? "ASC")))))
                .Where(group => group.Skip(1).Any())
                .Select(group => string.Join("、", group.Select(index => index.Name)));
            Assert.True(!duplicates.Any(), $"{table.Name} 存在同形索引：{string.Join("；", duplicates)}");
        }

        output.WriteLine($"{(platform ? "平台" : "示例")}：{schema.Tables.Count} 表，"
            + $"{schema.Tables.Sum(table => table.Columns.Count)} 列，"
            + $"{schema.Tables.Sum(table => table.Indexes?.Count ?? 0)} 个配置索引，"
            + $"{plan.Count} 条建表计划。");
    }

    /// <summary>测试与显式自举共用同一套发布目录和基础设施合成器。</summary>
    private static (MetadataRegistry Registry, ProjectPhysicalModels Models) LoadPublishedModels()
    {
        var directory = MetadataDirectory();
        var registry = new MetadataRegistry(Path.Combine(directory, "platform.json"), Path.Combine(directory, "demo.json"));
        var models = new ProjectPhysicalModels(MetadataRegistry.Load(Path.Combine(directory, "files.json")),
            MetadataRegistry.Load(Path.Combine(directory, "security.json")), registry);
        return (registry, models);
    }

    /// <summary>查找当前编译来源，固定测试使用同一份发布元数据。</summary>
    private static string MetadataDirectory([CallerFilePath] string file = "")
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(file)!);
        while (!File.Exists(Path.Combine(directory.FullName, "global.json")))
            directory = directory.Parent ?? throw new InvalidOperationException("找不到测试源码。");
        return Path.Combine(directory.FullName, "backend", "metadata");
    }

    public class UnusedOrm : DispatchProxy
    {
        /// <summary>预览只读取结构，不能使用ORM读写数据。</summary>
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new NotSupportedException("不允许ORM调用。");
    }

    private sealed class StopBeforeApply : Exception;

    private sealed class PreviewProvider : IDatabaseProvider
    {
        internal List<string> PreviewTables { get; } = [];
        private bool opened;
        public string Name => "mysql";
        public DatabaseCapabilities Capabilities => new("mysql", true, false);
        public void Validate(DatabaseOptions options) { }
        public string QuoteIdentifier(string identifier) => throw new NotSupportedException();
        public string ParameterPlaceholder(string name) => throw new NotSupportedException();
        public IFreeSql CreateOrm(DatabaseOptions options) => throw new NotSupportedException();

        /// <summary>第一条连接只供真实结构预览；执行另开连接前立即停止。</summary>
        public DbConnection CreateConnection(DatabaseOptions options)
        {
            if (opened) throw new StopBeforeApply();
            opened = true;
            return new PreviewConnection(options.ExpectedDatabase, PreviewTables);
        }
    }

    private sealed class PreviewConnection(string database, List<string> tables) : DbConnection
    {
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => database;
        public override string DataSource => "offline";
        public override string ServerVersion => "8.4.11";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Open() { }
        public override void Close() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new PreviewCommand(this, tables);
    }

    private sealed class PreviewCommand(DbConnection connection, List<string> tables) : DbCommand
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
        public override void Cancel() { }
        public override void Prepare() { }
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        /// <summary>记录自举预览实际读取的表，空库没有 InnoDB 布局记录。</summary>
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            if (CommandText == "SELECT @@GLOBAL.innodb_page_size,@@GLOBAL.innodb_default_row_format")
            {
                var limits = new DataTable();
                limits.Columns.Add("page_size", typeof(int));
                limits.Columns.Add("row_format", typeof(string));
                limits.Rows.Add(16384, "DYNAMIC");
                return limits.CreateDataReader();
            }
            Assert.StartsWith("SELECT t.TABLE_TYPE,t.ENGINE,t.ROW_FORMAT", CommandText);
            tables.Add(Assert.IsType<string>(parameters.Parameters["@table"].Value));
            return new DataTable().CreateDataReader();
        }

        /// <summary>只允许固定预览对实际连接核对数据库和实例。</summary>
        public override object? ExecuteScalar() => CommandText switch
        {
            "SELECT DATABASE()" => DbConnection!.Database,
            "SELECT @@server_uuid" => "offline-schema-test",
            _ => throw new NotSupportedException()
        };
    }
}
