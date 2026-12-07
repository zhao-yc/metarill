using System.Threading.Channels;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Metarill.Runtime.Agent;

public sealed record ProjectConfigurationReloadOptions
{
    public string Mode { get; init; } = "disable";
    public bool ReloadSyncDatabase { get; init; } = true;
    public string? ReloadPageId { get; init; }
    public string? ReloadButtonId { get; init; }
}

/// <summary>平台和独立宿主共用原按钮的授权、异步排队和任务日志。读取目标只由宿主提供。</summary>
public sealed class ProjectConfigurationReload(ProjectConfigurationReloadOptions options, MetadataCatalog catalog,
    Func<bool, CancellationToken, Task<ProjectConfigurationReloadResult>> validate,
    ILogger<ProjectConfigurationReload> logger) : BackgroundService
{
    private readonly Channel<Guid> pending = Channel.CreateBounded<Guid>(1);
    private int busy;

    /// <summary>只接受真实的同项目 Web 身份。普通角色须对本后台的原维护页和绑定按钮同时有权。</summary>
    public string Submit(AuthenticatedIdentity identity, CustomPageAccess? access)
    {
        var actor = identity.Actor;
        if (identity.SessionId <= 0 || identity.GrantId is not null || actor.AccountId <= 0 ||
            identity.PrincipalProjectId != catalog.YzProjectId || actor.AdminTypeId != identity.PrincipalAdminTypeId ||
            !catalog.YzAdminTypes.Any(admin => admin.Id == identity.PrincipalAdminTypeId) ||
            !actor.IsAdministrator && !identity.IsRealmSuper && !HasDedicatedGrant(identity.PrincipalAdminTypeId, access))
            throw new UnauthorizedAccessException("缺少重新加载项目配置的权限");

        var mode = options.Mode?.Trim().ToLowerInvariant();
        if (mode == "disable") throw new BusinessRuleException("当前实例已停用项目配置加载（disable）");
        if (mode != "validate") throw new BusinessRuleException("当前实例的项目配置加载模式无效");
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            throw new BusinessRuleException("当前实例正在加载项目配置");
        var task = Guid.NewGuid();
        if (pending.Writer.TryWrite(task)) return task.ToString("D");
        Volatile.Write(ref busy, 0);
        throw new BusinessRuleException("重新加载项目配置任务提交失败，请稍后重试");
    }

    private bool HasDedicatedGrant(string admin, CustomPageAccess? access)
    {
        if (access is null || string.IsNullOrWhiteSpace(options.ReloadPageId) || string.IsNullOrWhiteSpace(options.ReloadButtonId))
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
                var result = await validate(options.ReloadSyncDatabase, limit.Token);
                if (!result.PublishedCatalogMatches)
                    logger.LogWarning("项目配置加载待部署，任务 {TaskId}，发布文件与当前运行版本不一致。", task);
                else if (result.DifferenceCount > 0)
                    logger.LogWarning("项目配置加载发现 {DifferenceCount} 项结构差异，任务 {TaskId}。", result.DifferenceCount, task);
                else if (result.DifferenceCount is null)
                    logger.LogInformation("项目配置文件校验通过，任务 {TaskId}。", task);
                else
                    logger.LogInformation("项目配置加载校验通过，任务 {TaskId}，当前配置表 {TableCount} 张。", task, result.TableCount);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                // 日志只记录可核对的任务 ID 和异常类型。连接参数和配置正文不进入日志。
                logger.LogWarning("项目配置加载失败，任务 {TaskId}，原因 {ErrorType}。", task, error.GetType().Name);
            }
            finally
            {
                Volatile.Write(ref busy, 0);
            }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        pending.Writer.TryComplete();
        return base.StopAsync(cancellationToken);
    }

    /// <summary>只反查当前宿主提供的物理目录，复用原预览差异判定。</summary>
    public static async Task<int> CountSchemaDifferencesAsync(SchemaService schema, MetadataCatalog physical, CancellationToken token)
    {
        var inspected = await schema.InspectAsync(physical, token);
        return MySqlSchemaPlanner.Compare(inspected, MySqlSchemaPlanner.Compile(physical, inspected.Database)).Count;
    }
}

public sealed record ProjectConfigurationReloadResult(bool PublishedCatalogMatches, int TableCount = 0, int? DifferenceCount = null);

/// <summary>生成宿主的原 POST 使用真实 Web 登录，不接收项目、文件或数据库覆盖。</summary>
public static class ProjectConfigurationReloadHttp
{
    public static void MapProjectConfigurationReload(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/api/admin/sys/system_maintenance/project_config/reload", (HttpContext context, ProjectConfigurationReload tasks) =>
            R<string>.Success(tasks.Submit(AgentRequestAuthentication.RequireWeb(context).Identity, context.RequestServices.GetService<CustomPageAccess>())));
}
