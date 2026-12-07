namespace Metarill.Api.Monitoring;

/// <summary>固定间隔串行扫描。同一目标的并发归档由监控事务再次核对。</summary>
public sealed class ProjectMonitorScheduler(ProjectMonitorChecks checks, ILogger<ProjectMonitorScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await checks.CheckDueAsync(stoppingToken); }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            { logger.LogWarning("项目监控扫描失败，将在下一轮重试。"); }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
