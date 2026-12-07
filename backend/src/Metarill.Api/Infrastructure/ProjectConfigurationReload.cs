using System.Text.Json;
using System.Threading.Channels;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;

namespace Metarill.Api.Infrastructure;

public sealed record ProjectConfigurationReloadOptions
{
    public string Mode { get; init; } = "disable";
    public string? ReloadPageId { get; init; }
    public string? ReloadButtonId { get; init; }
}

/// <summary>后台读取当前发布配置及平台库，只接受来自真实 Web 会话的任务。</summary>
public sealed class ProjectConfigurationReload(ProjectConfigurationReloadOptions options, MetadataRegistry registry,
    MetadataRepository repository, SchemaService schema, ProjectPhysicalModels models,
    ILogger<ProjectConfigurationReload> logger) : BackgroundService
{
    private readonly Channel<Guid> pending = Channel.CreateBounded<Guid>(1);
    private int busy;

    /// <summary>只返回任务已被接收，以原权限规则和宿主自己的发布目录确定范围。</summary>
    public string Submit(AuthenticatedIdentity identity, CustomPageAccess access)
    {
        var actor = identity.Actor;
        var platform = registry.Platform;
        if (identity.SessionId <= 0 || identity.GrantId is not null || actor.AccountId <= 0 ||
            identity.PrincipalProjectId != platform.YzProjectId || actor.AdminTypeId != identity.PrincipalAdminTypeId ||
            !platform.YzAdminTypes.Any(admin => admin.Id == identity.PrincipalAdminTypeId))
            throw new UnauthorizedAccessException("缺少重新加载项目配置的权限");
        if (!actor.IsAdministrator && !identity.IsRealmSuper && !HasDedicatedGrant(platform, identity.PrincipalAdminTypeId, access))
            throw new UnauthorizedAccessException("缺少重新加载项目配置的权限");

        var mode = options.Mode?.Trim().ToLowerInvariant();
        if (mode == "disable") throw new InvalidOperationException("当前实例已停用项目配置加载（disable）");
        if (mode != "validate") throw new InvalidOperationException("当前实例的项目配置加载模式无效");
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            throw new InvalidOperationException("当前实例正在加载项目配置");
        var task = Guid.NewGuid();
        if (pending.Writer.TryWrite(task)) return task.ToString("D");
        Volatile.Write(ref busy, 0);
        throw new InvalidOperationException("重新加载项目配置任务提交失败，请稍后重试");
    }

    /// <summary>普通角色使用部署端明确绑定的维护页与同角色独立按钮，不能借用其它自定义页。</summary>
    private bool HasDedicatedGrant(MetadataCatalog catalog, string admin, CustomPageAccess access)
    {
        if (string.IsNullOrWhiteSpace(options.ReloadPageId) || string.IsNullOrWhiteSpace(options.ReloadButtonId))
            return false;
        return catalog.ConfigCustomPages.Any(page => page.Id == options.ReloadPageId && page.YzProjectId == catalog.YzProjectId &&
            page.YzAdminTypeId == admin && page.PagePath?.TrimStart('/') is "pages/main/system_maintenance" or "pages/custom/system_maintenance") &&
            access.Check(options.ReloadPageId, "is_query", options.ReloadButtonId).Allowed;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var task in pending.Reader.ReadAllAsync(stoppingToken))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            limit.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                await ValidateAsync(task, limit.Token);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                // 任务编号可核对。连接参数、配置正文及原异常消息不进入日志。
                logger.LogWarning("项目配置加载失败，任务 {TaskId}，原因 {ErrorType}。", task, error.GetType().Name);
            }
            finally
            {
                Volatile.Write(ref busy, 0);
            }
        }
    }

    /// <summary>重读发布文件与实际配置，反查平台库并计算结构差异，编译绑定仍由当前部署决定。</summary>
    private async Task ValidateAsync(Guid task, CancellationToken token)
    {
        var released = MetadataRegistry.Load(registry.PlatformPath);
        if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(released), JsonSerializer.SerializeToElement(registry.Platform)))
        {
            logger.LogWarning("项目配置加载待部署，任务 {TaskId}，发布文件与当前运行版本不一致。", task);
            return;
        }
        var current = await repository.LoadProjectAsync(released.YzProjectId, token);
        var physical = models.Compose(released);
        var inspected = await schema.InspectAsync(physical, token);
        var changes = MySqlSchemaPlanner.Compare(inspected, MySqlSchemaPlanner.Compile(physical, inspected.Database));
        if (changes.Count != 0)
            logger.LogWarning("项目配置加载发现 {DifferenceCount} 项结构差异，任务 {TaskId}。", changes.Count, task);
        else
            logger.LogInformation("项目配置加载校验通过，任务 {TaskId}，当前配置表 {TableCount} 张。", task, current.ConfigTables.Count);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        pending.Writer.TryComplete();
        return base.StopAsync(cancellationToken);
    }
}
