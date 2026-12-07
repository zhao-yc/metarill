using Metarill.Core.Contracts;
using Metarill.Data;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Metarill.Runtime.Monitoring;

/// <summary>平台和正式生成宿主共用原监控接口，令牌验证完成后才读取组件。</summary>
public static class RuntimeHealthEndpoints
{
    public const string Route = "/api/runtime/health/check";
    public const string TokenHeader = "X-YZP-Monitor-Token";

    /// <summary>数据库实例延迟到组件检查时解析，宿主未配置时仍能返回各项状态。</summary>
    public static IServiceCollection AddRuntimeHealth(this IServiceCollection services) => services.AddSingleton(provider =>
        new RuntimeHealthCheck(() => provider.GetRequiredService<DatabaseSession>(), provider.GetService<ILoginAttemptStore>()));

    public static IEndpointConventionBuilder MapRuntimeHealth(this IEndpointRouteBuilder endpoints, RuntimeHealthOptions options,
        string defaultDiskPath, bool retainPublicCapabilities = false) => endpoints.MapGet(Route, async (HttpContext context) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        var tokens = context.Request.Headers[TokenHeader];
        if (string.IsNullOrWhiteSpace(options.HealthToken))
        {
            if (retainPublicCapabilities && tokens.Count == 0)
                return Results.Ok(R<object>.Success(new { application = "Metarill", backend = "csharp", databaseProviders = DatabaseProviders.Capabilities }));
            return Results.Json(R<object>.Error("监控健康接口未启用"), statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        if (tokens.Count != 1 || !options.Authorizes(tokens[0] ?? ""))
            return Results.Json(R<object>.Error("监控令牌无效"), statusCode: StatusCodes.Status401Unauthorized);
        var probe = context.RequestServices.GetRequiredService<RuntimeHealthCheck>();
        return Results.Ok(R<RuntimeHealthReport>.Success(await probe.ReadAsync(options, defaultDiskPath, context.RequestAborted)));
    });
}
