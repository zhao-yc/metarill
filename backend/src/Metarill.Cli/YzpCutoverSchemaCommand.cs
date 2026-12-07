using System.Data.Common;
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

    internal static Task<int> RunAsync(string[] args, TextWriter output) => args.ElementAtOrDefault(1) switch
    {
        "schema-capture" => CaptureAsync(args, output),
        "schema-prepare" or "schema-apply" => ExecuteAsync(args, output),
        "data-capture" => YzpCutoverDataCommand.RunAsync(args, output),
        "files-preview" or "files-apply" => YzpCutoverFileCommand.RunAsync(args, output),
        "publication-check" => Task.FromResult(YzpCutoverWriteCommand.CheckPublication(args, output)),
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
        SchemaInspectionSnapshot snapshot;
        try { snapshot = await service.InspectNamedTablesSnapshotAsync(YzpCutoverSchema.TableNames, deadline.Token); }
        catch (Exception error) when (error is DbException or OperationCanceledException)
        { throw new InvalidOperationException("旧库结构读取失败，请核对 MySQL 连接和只读权限。"); }
        output.WriteLine(JsonSerializer.Serialize(snapshot, Json));
        return 0;
    }

    /// <summary>接管命令共用私有连接配置及库名约束。</summary>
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
        var preview = Build(snapshot, ReadPhysicalModel(args[5]));
        output.WriteLine(JsonSerializer.Serialize(preview, Json));
        return 0;
    }

    /// <summary>在绑定实例上重新编译已限定的 DDL。调用方只能确认摘要，不能提交 SQL。</summary>
    private static async Task<int> ExecuteAsync(string[] args, TextWriter output)
    {
        var apply = args[1] == "schema-apply";
        if (args.Length != (apply ? 10 : 8) || args[2] != "--settings" || args[4] != "--server-uuid" ||
            args[6] != "--source-root" || !Guid.TryParseExact(args[5], "D", out var uuid) || uuid == Guid.Empty ||
            (apply && (args[8] != "--confirm-sha" || args[9].Length != 64 ||
                args[9].Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')))))
            throw new ArgumentException("用法：metarill cutover schema-prepare 或 schema-apply --settings 私有配置.json --server-uuid MySQL服务器UUID --source-root Metarill源码根目录；schema-apply 另需 --confirm-sha 审查摘要。");

        var published = ReadPhysicalModel(args[7]);
        using var session = new DatabaseSession(ReadDatabaseSettings(args[3]));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(apply ? 15 : 2));
        var service = new SchemaService(session, expectedServerUuid: uuid.ToString("D"));
        try
        {
            var review = await service.PreviewYzpCutoverAsync(published, deadline.Token);
            if (!apply)
            {
                output.WriteLine(JsonSerializer.Serialize(review, Json));
                return 0;
            }
            var result = await service.ApplyYzpCutoverAsync(review.Plan, args[9], deadline.Token);
            output.WriteLine(JsonSerializer.Serialize(result, Json));
            return 0;
        }
        catch (SchemaApplyException error)
        {
            output.WriteLine(JsonSerializer.Serialize(error.Result, Json));
            return 1;
        }
        catch (Exception error) when (error is DbException or OperationCanceledException)
        {
            throw new InvalidOperationException("接管结构预览失败，请核对目标库、权限以及当前结构。");
        }
    }

    private static MetadataCatalog ReadPhysicalModel(string sourceRoot)
    {
        var directory = Path.Combine(Path.GetFullPath(sourceRoot), "backend", "metadata");
        var registry = new MetadataRegistry(Path.Combine(directory, "platform.json"), Path.Combine(directory, "demo.json"));
        var models = new ProjectPhysicalModels(MetadataRegistry.Load(Path.Combine(directory, "files.json")),
            MetadataRegistry.Load(Path.Combine(directory, "security.json")), registry);
        return models.Compose(registry.Platform);
    }

    internal sealed record Change(string Kind, string Table, string? Column, string? From, string? To);
    internal sealed record Preview(bool ReadyForApply, string Database, string SnapshotFingerprint,
        string PlatformSchemaFingerprint, IReadOnlyList<Change> Changes);

    /// <summary>已存在的新基础表须与预期形状兼容，旧表只核对本批的列。保留现有字段和索引。</summary>
    internal static Preview Build(SchemaInspectionSnapshot snapshot, MetadataCatalog physicalModel)
    {
        var inspection = YzpCutoverSchema.Inspect(snapshot, physicalModel);
        return new(false, inspection.Database, inspection.SnapshotFingerprint, inspection.PlatformSchemaFingerprint,
            inspection.Changes.Select(change => new Change(change.Kind, change.Table, change.Column, change.From, change.To)).ToArray());
    }
}
