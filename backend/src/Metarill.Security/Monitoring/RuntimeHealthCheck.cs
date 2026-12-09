using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Data;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Monitoring;

public sealed class RuntimeHealthOptions
{
    [JsonIgnore] public string HealthToken { get; init; } = "";
    public string? DiskPath { get; init; }
    public decimal DiskMinFreePercent { get; init; } = 10m;

    /// <summary>对比定长摘要，监控令牌及失败原因不进入回执。</summary>
    public bool Authorizes(string token) => !string.IsNullOrWhiteSpace(HealthToken) && token.Length is > 0 and <= 4096 &&
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(HealthToken)), SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public sealed record RuntimeHealthComponent(int Status, string Message);
public sealed record RuntimeDiskHealth(int Status, string Message, string? Path, decimal? TotalGb, decimal? FreeGb,
    decimal? UsedPercent, decimal MinFreePercent);
public sealed record RuntimeHealthComponents(RuntimeHealthComponent Database, RuntimeHealthComponent Redis, RuntimeDiskHealth Disk);
public sealed record RuntimeHealthReport(int Status, DateTime CheckedAt, RuntimeHealthComponents Components);

/// <summary>查询当前安装的数据库、Redis 和文件所在分区，沿用原监控状态码。</summary>
public sealed class RuntimeHealthCheck(Func<DatabaseSession> databaseSession, ILoginAttemptStore? loginAttempts = null)
{
    private const int Ok = 1, Failed = 2;

    public async Task<RuntimeHealthReport> ReadAsync(RuntimeHealthOptions options, string defaultDiskPath, CancellationToken token)
    {
        var databaseCheck = ReadComponentAsync(async cancellation =>
        {
            var database = databaseSession();
            await using var connection = database.Provider.CreateConnection(database.Options);
            await connection.OpenAsync(cancellation);
            if (!await database.Provider.PingAsync(connection, cancellation))
                throw new InvalidOperationException("数据库连接未通过健康检查。");
        }, "数据库连接正常", "数据库连接不可用", token);
        var redisCheck = ReadComponentAsync(cancellation => loginAttempts is RedisLoginAttemptStore redis
            ? redis.PingAsync(cancellation) : Task.FromException(new InvalidOperationException("Redis 未配置。")),
            "Redis连接正常", "Redis连接不可用", token);
        var disk = ReadDisk(string.IsNullOrWhiteSpace(options.DiskPath) ? defaultDiskPath : options.DiskPath, options.DiskMinFreePercent);

        var checkedDatabase = await databaseCheck;
        var checkedRedis = await redisCheck;
        var healthy = checkedDatabase.Status == Ok && checkedRedis.Status == Ok && disk.Status == Ok;
        return new(healthy ? Ok : Failed, BusinessCalendar.Now, new(checkedDatabase, checkedRedis, disk));
    }

    /// <summary>容量按实际挂载点读取，Linux bind mount 与 Windows 分区均优先取最具体的匹配路径。</summary>
    public static RuntimeDiskHealth ReadDisk(string path, decimal minimumPercent)
    {
        var minimum = Round(Math.Max(0, minimumPercent));
        string? absolute = null;
        try
        {
            absolute = Path.GetFullPath(path);
            if (!Directory.Exists(absolute) && !File.Exists(absolute)) return FailedDisk("磁盘路径不存在");
            var target = Directory.Exists(absolute) ? (FileSystemInfo)new DirectoryInfo(absolute) : new FileInfo(absolute);
            var volumePath = target.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? absolute;
            var drive = DriveInfo.GetDrives().Where(item => ContainsPath(item.Name, volumePath))
                .OrderByDescending(item => item.Name.Length).FirstOrDefault();
            if (drive is null || drive.TotalSize <= 0) return FailedDisk("磁盘总容量读取异常");

            const decimal gib = 1024m * 1024 * 1024;
            var total = drive.TotalSize;
            var free = Math.Clamp(drive.AvailableFreeSpace, 0, total);
            var freePercent = Round(100m * free / total);
            var status = freePercent >= minimum ? Ok : Failed;
            var message = status == Ok ? "磁盘容量正常" : FormattableString.Invariant($"磁盘剩余率低于阈值：{freePercent}%");
            return new(status, message, absolute, Round(total / gib), Round(free / gib), Round(100m * (total - free) / total), minimum);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        { return FailedDisk("磁盘路径或容量不可用"); }

        RuntimeDiskHealth FailedDisk(string message) => new(Failed, message, absolute, null, null, null, minimum);
    }

    private static async Task<RuntimeHealthComponent> ReadComponentAsync(Func<CancellationToken, Task> read,
        string healthy, string unavailable, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try { await read(timeout.Token); return new(Ok, healthy); }
        catch (Exception) when (!token.IsCancellationRequested) { return new(Failed, unavailable); }
    }

    private static bool ContainsPath(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
