using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Metarill.Runtime.Agent;

/// <summary>平台与完整生成宿主共用原 Web 外观设置协议。</summary>
public static class AccountAppearanceHttp
{
    public static void MapAccountAppearance(this IEndpointRouteBuilder routes, bool enabled)
    {
        const string path = "/api/admin/sys/runtime/appearance";
        routes.MapGet(path, async (HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var identity = AgentRequestAuthentication.RequireWeb(context).Identity;
            if (!enabled) return R<AccountAppearance>.Success(new(false, null));
            return await context.RequestServices.GetRequiredService<AccountAppearanceBusiness>().ReadAsync(identity, token);
        });
        routes.MapPut(path, async (HttpContext context, CancellationToken token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var identity = AgentRequestAuthentication.RequireWeb(context).Identity;
            if (!enabled) return R<AccountAppearance>.Error("当前项目尚未启用外观设置");

            using var body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: token);
            return await context.RequestServices.GetRequiredService<AccountAppearanceBusiness>().SaveAsync(identity, body.RootElement, token);
        });
    }
}
