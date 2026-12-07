using System.Data.Common;
using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Platform.Generated.Entities;
using Metarill.Runtime.Monitoring;

namespace Metarill.Api.Monitoring;

/// <summary>探测在事务外运行。归档记录和更新看板在同一短事务内完成。</summary>
public sealed class ProjectMonitorChecks(DatabaseSession platform, ProjectMonitorProbe probe, IIdGenerator ids,
    ProjectMonitorNotifications notifications, ILogger<ProjectMonitorChecks> logger)
{
    /// <summary>以已保存的目标探测。等待网络时若管理员改了配置，旧结果不得覆盖新状态。</summary>
    public async Task<ProjectMonitorRecord> CheckAsync(long id, Func<DbTransaction, CancellationToken, Task> authorize,
        CancellationToken cancellationToken) => await RunAsync(id, authorize, null, cancellationToken)
        ?? throw new BusinessRuleException("监控目标已修改或已有更新的检测结果，请刷新后重试。");

    /// <summary>定时任务只读取明确启用的到期目标，每轮与原版一致最多处理 50 条。</summary>
    public async Task CheckDueAsync(CancellationToken token)
    {
        var cutoff = BusinessCalendar.Now;
        var due = await platform.Select<ProjectMonitorTarget>()
            .Where(row => row.DeleteNo == null && row.IsEnabled == 1 && (row.NextCheckTime == null || row.NextCheckTime <= cutoff))
            .OrderBy(row => row.NextCheckTime).OrderBy(row => row.Id).Limit(50).ToListAsync(row => row.Id, token);
        foreach (var id in due)
        {
            token.ThrowIfCancellationRequested();
            try { await RunAsync(id, null, cutoff, token); }
            catch (BusinessRuleException) { /* 已并发编辑或删除，下一轮按照当前配置扫描。 */ }
            catch (Exception) when (!token.IsCancellationRequested)
            { logger.LogWarning("项目监控目标 {TargetId} 的定时归档失败。", id); }
        }
    }

    private async Task<ProjectMonitorRecord?> RunAsync(long id, Func<DbTransaction, CancellationToken, Task>? authorize,
        DateTime? dueAt, CancellationToken cancellationToken)
    {
        if (platform.CurrentTransaction is not null)
            throw new InvalidOperationException("项目监控必须在平台事务之外发起。");
        var target = await platform.InTransactionAsync(async () =>
        {
            if (authorize is not null) await authorize(CurrentTransaction(), cancellationToken);
            return await ReadTargetAsync(id, false, cancellationToken);
        }, cancellationToken);
        if (dueAt is { } cutoff && (target.IsEnabled != 1 || target.NextCheckTime > cutoff)) return null;
        var checkedAt = BusinessCalendar.Now;
        var projectType = ProjectMonitorEvaluation.NormalizeType(target.ProjectType);
        var result = await probe.CheckAsync(target.BaseUrl, target.HealthPath, target.MonitorToken, projectType, target.TimeoutMillis, cancellationToken);
        var record = new ProjectMonitorRecord
        {
            Id = ids.NextId(), ProjectMonitorTargetId = id.ToString(CultureInfo.InvariantCulture), ProjectMonitorTargetName = target.Name,
            CheckTime = checkedAt, InsertTime = checkedAt, ProjectType = projectType,
            OverallStatus = result.Overall, HttpStatus = result.Http, DatabaseStatus = result.Database,
            RedisStatus = result.Redis, DiskStatus = result.Disk, HttpStatusCode = result.HttpCode,
            DiskTotalGb = result.DiskTotalGb, DiskFreeGb = result.DiskFreeGb, DiskUsedPercent = result.DiskUsedPercent,
            ResponseTimeMillis = result.ResponseMillis, ErrorMessage = result.Error, RawResultSummary = result.Summary
        };

        var archived = await platform.InTransactionAsync(async () =>
        {
            if (authorize is not null) await authorize(CurrentTransaction(), cancellationToken);
            var current = await ReadTargetAsync(id, true, cancellationToken);
            if (!SameProbe(target, current)) return (Record: (ProjectMonitorRecord?)null, Failures: 0);
            var written = await platform.Insert<ProjectMonitorRecord>().AppendData(record).ExecuteAffrowsAsync(cancellationToken);
            if (written != 1) throw new InvalidOperationException("监控记录未完整归档。");

            var failures = result.Overall == ProjectMonitorEvaluation.Ok ? 0 : Math.Min(int.MaxValue - 1, current.ConsecutiveFailCount ?? 0) + 1;
            var updated = await platform.Update<ProjectMonitorTarget>()
                .Where(row => row.Id == id && row.DeleteNo == null)
                .Set(row => row.LastOverallStatus, record.OverallStatus).Set(row => row.LastHttpStatus, record.HttpStatus)
                .Set(row => row.LastDatabaseStatus, record.DatabaseStatus).Set(row => row.LastRedisStatus, record.RedisStatus)
                .Set(row => row.LastDiskStatus, record.DiskStatus).Set(row => row.LastHttpStatusCode, record.HttpStatusCode)
                .Set(row => row.LastDiskTotalGb, record.DiskTotalGb).Set(row => row.LastDiskFreeGb, record.DiskFreeGb)
                .Set(row => row.LastDiskUsedPercent, record.DiskUsedPercent).Set(row => row.LastResponseTimeMillis, record.ResponseTimeMillis)
                .Set(row => row.LastCheckedTime, record.CheckTime)
                .Set(row => row.NextCheckTime, checkedAt.AddMinutes(current.IntervalMinutes is > 0 ? current.IntervalMinutes.Value : 30))
                .Set(row => row.ConsecutiveFailCount, failures).Set(row => row.LastError, result.Error)
                .Set(row => row.UpdateTime, BusinessCalendar.Now).ExecuteAffrowsAsync(cancellationToken);
            if (updated != 1) throw new BusinessRuleException("监控目标已变化，检测结果未提交。");
            return (Record: (ProjectMonitorRecord?)record, Failures: failures);
        }, cancellationToken);
        // 必须等记录及看板状态提交后，再向原配置接收人发送工作通知。
        if (archived.Record is { } saved) await notifications.NotifyAsync(target, saved, archived.Failures, cancellationToken);
        return archived.Record;
    }

    private async Task<ProjectMonitorTarget> ReadTargetAsync(long id, bool locked, CancellationToken token)
    {
        var select = platform.Select<ProjectMonitorTarget>().Where(row => row.Id == id && row.DeleteNo == null);
        if (locked) select = select.ForUpdate();
        return (await select.Limit(1).ToListAsync(token)).SingleOrDefault() ?? throw new BusinessRuleException("监控目标不存在。");
    }

    private DbTransaction CurrentTransaction() => platform.CurrentTransaction ?? throw new InvalidOperationException("监控归档需要平台事务。");

    /// <summary>只比较决定探测和下次计划的已保存状态，写回仅更新看板派生列。</summary>
    private static bool SameProbe(ProjectMonitorTarget before, ProjectMonitorTarget current) =>
        before.BaseUrl == current.BaseUrl && before.HealthPath == current.HealthPath && before.MonitorToken == current.MonitorToken &&
        before.ProjectType == current.ProjectType && before.IntervalMinutes == current.IntervalMinutes &&
        before.TimeoutMillis == current.TimeoutMillis && before.IsEnabled == current.IsEnabled && before.Name == current.Name &&
        before.LastCheckedTime == current.LastCheckedTime && before.NextCheckTime == current.NextCheckTime &&
        before.ConsecutiveFailCount == current.ConsecutiveFailCount;
}
