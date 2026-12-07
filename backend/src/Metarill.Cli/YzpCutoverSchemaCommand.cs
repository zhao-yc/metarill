using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;

namespace Metarill.Cli;

/// <summary>在旧库的离线结构快照上核对接管所需的已知基础变更。</summary>
internal static class YzpCutoverSchemaCommand
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly string[] FoundationTables = ["config_menu", "sys_session", "sys_agent_grant", "sys_agent_task"];
    private static readonly (string Table, string[] Columns)[] OwnershipColumns =
    [
        ("config_table", ["yz_admin_type_id"]),
        ("config_page", ["yz_admin_type_id"]),
        ("config_custom_page", ["yz_admin_type_id"]),
        ("yz_role_permission", ["config_menu_id", "config_page_id", "config_button_id"]),
    ];

    internal static Task<int> RunAsync(string[] args, TextWriter output) => args.ElementAtOrDefault(1) switch
    {
        "schema-capture" => CaptureAsync(args, output),
        "data-capture" => YzpCutoverDataCommand.RunAsync(args, output),
        "data-preview" or "data-apply" => YzpCutoverWriteCommand.RunAsync(args, output),
        _ => Task.FromResult(Run(args, output)),
    };

    /// <summary>不用启动 Metarill 宿主。用已固定库名和服务器 UUID 的只读连接采集旧表及待升级表。</summary>
    private static async Task<int> CaptureAsync(string[] args, TextWriter output)
    {
        if (args.Length != 6 || args[2] != "--settings" || args[4] != "--server-uuid" || !Guid.TryParseExact(args[5], "D", out var uuid))
            throw new ArgumentException("用法：metarill cutover schema-capture --settings 私有数据库配置.json --server-uuid MySQL服务器UUID");
        var options = ReadDatabaseSettings(args[3]);
        using var session = new DatabaseSession(options);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var service = new SchemaService(session, expectedServerUuid: uuid.ToString("D"));
        string[] names = ["config_first_menu", "config_second_menu", "yz_manager", .. OwnershipColumns.Select(item => item.Table), .. FoundationTables];
        SchemaInspectionSnapshot snapshot;
        try { snapshot = await service.InspectNamedTablesSnapshotAsync(names, deadline.Token); }
        catch (Exception error) when (error is DbException or OperationCanceledException)
        { throw new InvalidOperationException("旧库结构读取失败，请核对 MySQL 连接和只读权限。"); }
        output.WriteLine(JsonSerializer.Serialize(snapshot, Json));
        return 0;
    }

    /// <summary>两个只读采集入口使用同一私有连接配置及库名约束。</summary>
    internal static DatabaseOptions ReadDatabaseSettings(string path)
    {
        try
        {
            using var settings = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!settings.RootElement.TryGetProperty("Metarill", out var metarill) ||
                !metarill.TryGetProperty("Database", out var database)) throw new JsonException();
            var options = database.Deserialize<DatabaseOptions>(Json) ?? throw new JsonException();
            new MySqlDatabaseProvider().Validate(options);
            return options;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidOperationException("私有配置应提供有效的 Metarill.Database，并明确绑定非系统 MySQL 库名。");
        }
    }

    /// <summary>只读快照和当前发布模型，输出待审核的结构对象及摘要。</summary>
    internal static int Run(string[] args, TextWriter output)
    {
        if (args.Length != 6 || args[1] != "schema-preview" || args[2] != "--snapshot" || args[4] != "--source-root")
            throw new ArgumentException("用法：metarill cutover schema-preview --snapshot 物理快照.json --source-root Metarill源码根目录");
        SchemaInspectionSnapshot snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<SchemaInspectionSnapshot>(File.ReadAllText(args[3]), Json)
                ?? throw new InvalidOperationException("接管结构快照为空。");
        }
        catch (JsonException) { throw new InvalidOperationException("接管结构快照 JSON 格式无效。"); }
        var directory = Path.Combine(Path.GetFullPath(args[5]), "backend", "metadata");
        var registry = new MetadataRegistry(Path.Combine(directory, "platform.json"), Path.Combine(directory, "demo.json"));
        var models = new ProjectPhysicalModels(MetadataRegistry.Load(Path.Combine(directory, "files.json")),
            MetadataRegistry.Load(Path.Combine(directory, "security.json")), registry);
        var preview = Build(snapshot, models.Compose(registry.Platform));
        output.WriteLine(JsonSerializer.Serialize(preview, Json));
        return 0;
    }

    internal sealed record Change(string Kind, string Table, string? Column, string? From, string? To);
    internal sealed record Preview(bool ReadyForApply, string Database, string SnapshotFingerprint,
        string PlatformSchemaFingerprint, IReadOnlyList<Change> Changes);

    /// <summary>已存在的新基础表须与预期形状兼容，旧表只核对本批的列。保留现有字段和索引。</summary>
    internal static Preview Build(SchemaInspectionSnapshot snapshot, MetadataCatalog physicalModel)
    {
        if (snapshot.Provider != "mysql" || snapshot.Schema is null || snapshot.Schema.Tables is null ||
            snapshot.Fingerprint != MySqlSchemaPlanner.Fingerprint(snapshot.Schema))
            throw new InvalidOperationException("需要带有效摘要的 MySQL 物理快照。");
        var current = snapshot.Schema;
        var desired = MySqlSchemaPlanner.Compile(physicalModel, current.Database);
        var actualTables = current.Tables.ToDictionary(table => table.Name, StringComparer.OrdinalIgnoreCase);
        var models = desired.Tables.ToDictionary(table => table.Name, StringComparer.Ordinal);
        TableSchema Required(string table) => actualTables.TryGetValue(table, out var actual) && actual.Name == table
            ? actual : throw new InvalidOperationException($"物理快照缺少精确的旧库表 {table}。");

        // 旧菜单表及引用列证明这一份是仍保留双表模型的接管快照。
        _ = Required("config_first_menu");
        _ = RequiredColumn(Required("config_second_menu"), "config_first_menu_id");
        _ = RequiredColumn(Required("config_page"), "config_first_menu_id");
        _ = RequiredColumn(Required("yz_role_permission"), "config_second_menu_id");

        var changes = new List<Change>();
        foreach (var table in FoundationTables)
        {
            var expected = models[table];
            if (actualTables.TryGetValue(table, out var actual) && actual.Name != table)
                throw new InvalidOperationException($"物理表 {actual.Name} 与目标表 {table} 存在大小写冲突。");
            if (actual?.Columns.Any(column => !column.Nullable && !column.Generated && column.DefaultSql is null &&
                !expected.Columns.Any(known => known.Name.Equals(column.Name, StringComparison.OrdinalIgnoreCase))) == true)
                throw new InvalidOperationException($"已有基础表 {table} 含发布模型之外的必填列，需先核对该表的结构。");
            var difference = Compare(expected);
            if (difference.Count == 0) continue;
            if (actual is not null || difference.Count != 1 || difference[0].Kind != "createTable")
                throw new InvalidOperationException($"已有基础表 {table} 与发布模型有差异，需先核对该表的结构。");
            changes.Add(new("createTable", table, null, null, null));
        }
        foreach (var (table, columns) in OwnershipColumns)
        {
            _ = Required(table);
            var model = models[table];
            var selected = columns.Select(column => RequiredColumn(model, column)).ToArray();
            foreach (var change in Compare(model with { Columns = selected, Indexes = [] }))
            {
                if (change.Kind != "addColumn" || change.Column is null)
                    throw new InvalidOperationException($"现有归属列 {table}.{change.Column} 与发布模型有差异，需单独核对。");
                var target = selected.Single(column => column.Name == change.Column);
                changes.Add(new("addColumn", table, target.Name, null, target.StoreType));
            }
        }

        var manager = Required("yz_manager");
        var password = RequiredColumn(manager, "password");
        var targetPassword = RequiredColumn(models[manager.Name], password.Name);
        if (password.Generated || password.PrimaryKey || !TryVarcharLength(password.StoreType, out var currentLength) ||
            !TryVarcharLength(targetPassword.StoreType, out var targetLength))
            throw new InvalidOperationException("旧账号密码列不是可安全扩宽的 VARCHAR。");
        // 保持现有列属性。执行阶段重新用实际物理列、字符集及索引生成对应 DDL。
        if (currentLength < targetLength)
            changes.Add(new("widenColumn", manager.Name, password.Name, password.StoreType, targetPassword.StoreType));

        return new(false, current.Database, snapshot.Fingerprint, MySqlSchemaPlanner.Fingerprint(desired), changes.AsReadOnly());

        IReadOnlyList<SchemaChange> Compare(TableSchema expected) =>
            MySqlSchemaPlanner.Compare(current, new DatabaseSchema(current.Database, [expected]));
    }

    private static ColumnSchema RequiredColumn(TableSchema table, string column) =>
        table.Columns.SingleOrDefault(candidate => candidate.Name == column)
        ?? throw new InvalidOperationException($"结构快照缺少字段 {table.Name}.{column}。");

    private static bool TryVarcharLength(string value, out int length)
    {
        length = 0;
        return value.StartsWith("varchar(", StringComparison.Ordinal) && value.EndsWith(')') &&
            int.TryParse(value.AsSpan(8, value.Length - 9), NumberStyles.None, CultureInfo.InvariantCulture, out length) && length > 0;
    }
}
