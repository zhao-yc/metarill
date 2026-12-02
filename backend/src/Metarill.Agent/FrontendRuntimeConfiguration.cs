using Metarill.Core.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Metarill.Runtime.Agent;

/// <summary>网页运行时只读取明确公开的配置，Agent 入口与同一服务端开关联动。</summary>
public static class FrontendRuntimeConfiguration
{
    public static void UseFrontendRuntimeConfiguration(this WebApplication app, Func<bool> agentEnabled)
    {
        // 授权关闭时在认证、能力解析及数据写入前阻止 OAuth、授权管理和 Agent 请求。
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            var oauth = path.StartsWithSegments("/api/agent/oauth");
            var management = path.StartsWithSegments("/api/admin/sys/agent");
            var bearer = path.StartsWithSegments("/api") && context.Request.Headers.Authorization.ToString()
                .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
            if (!(oauth || management || bearer) || agentEnabled())
            {
                await next(context);
                return;
            }

            const string message = "当前应用未启用 Agent。";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            if (oauth)
                await context.Response.WriteAsJsonAsync(new { error = "access_denied", error_description = message }, context.RequestAborted);
            else
                await context.Response.WriteAsJsonAsync(R<object>.Error(message), context.RequestAborted);
        });

        app.MapGet("/api/admin/sys/runtime/config", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            AgentRequestAuthentication.RequireWeb(context);
            return R<object>.Success(new { agent = new { enabled = agentEnabled() } });
        });
    }
}
