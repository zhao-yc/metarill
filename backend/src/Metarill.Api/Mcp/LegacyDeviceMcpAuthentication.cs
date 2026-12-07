using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Metarill.Api.Controllers;
using Metarill.Core.Contracts;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.Extensions.Caching.Memory;

namespace Metarill.Api.Mcp;

/// <summary>只缓存已验证凭据的摘要。每次请求仍从主库检查当前设备哈希及归属。</summary>
public sealed class LegacyDeviceCredentialCache : IDisposable
{
    internal sealed record Binding(long DeviceId, long AccountId, string Hash);
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 1024 });
    private readonly SemaphoreSlim scans = new(2);

    internal bool TryGet(string key, [NotNullWhen(true)] out Binding? binding) =>
        cache.TryGetValue(key, out binding) && binding is not null;

    internal void Remember(string key, Binding binding) =>
        cache.Set(key, binding, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10) });

    internal bool TryStartScan() => scans.Wait(0);
    internal void EndScan() => scans.Release();

    public void Dispose()
    {
        cache.Dispose();
        scans.Dispose();
    }
}

public sealed class LegacyDeviceMcpAuthenticator(SqlRowStore store, AuthenticationService security, LegacyDeviceCredentialCache cache)
{
    /// <summary>兼容原 Java 生成的 bcrypt，不要求重新签发，也不以局部匹配或客户端选择确定项目。</summary>
    internal async Task<AuthenticatedIdentity> AuthenticateAsync(string rawToken, long? selectedProject, CancellationToken token)
    {
        const string prefix = LegacyDeviceTokenService.Prefix;
        if (!rawToken.StartsWith(prefix, StringComparison.Ordinal) || rawToken.Length != prefix.Length + 32 ||
            rawToken.Skip(prefix.Length).Any(value => !char.IsAsciiLetterOrDigit(value) && value is not '-' and not '_'))
            throw Expired();

        var fingerprint = PasswordHasher.Digest(rawToken);
        if (!cache.TryGet(fingerprint, out var binding))
            binding = await BindAsync(rawToken, fingerprint, token);

        var device = (await store.ReadProjectedAsync("yz_manager_devices", ["yz_manager_id", "token"],
            new Dictionary<string, object?> { ["id"] = binding.DeviceId }, token)).SingleOrDefault();
        if (device is null || SqlRowStore.Id(device, "yz_manager_id") != binding.AccountId ||
            SqlRowStore.Text(device, "token") != binding.Hash)
            throw Expired();

        var assignments = await store.ReadProjectedAsync("yz_manager_devices_project", ["id", "yz_project_id", "yz_manager_id", "update_time"],
            new Dictionary<string, object?> { ["yz_manager_devices_id"] = binding.DeviceId }, token);
        var available = assignments.Where(row => SqlRowStore.Text(row, "yz_manager_id") == binding.AccountId.ToString(CultureInfo.InvariantCulture)
                && long.TryParse(SqlRowStore.Text(row, "yz_project_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var project) && project > 0)
            .OrderByDescending(row => row.GetValueOrDefault("update_time") as DateTime?).ThenByDescending(row => SqlRowStore.Id(row))
            .Select(row => SqlRowStore.Id(row, "yz_project_id")).Distinct().ToArray();
        var projectId = selectedProject ?? available.FirstOrDefault();
        return await security.AuthenticateLegacyDeviceMcpAsync(binding.AccountId, projectId, available.ToHashSet(), token) ?? throw Expired();
    }

    /// <summary>旧盐值没有倒排标识，首次只读取最小字段并限制并发匹配。续用请求直接按设备 ID 核验。</summary>
    private async Task<LegacyDeviceCredentialCache.Binding> BindAsync(string raw, string fingerprint, CancellationToken token)
    {
        if (!cache.TryStartScan()) throw new LegacyDeviceMcpBusyException();
        try
        {
            var devices = await store.ReadProjectedAsync("yz_manager_devices", ["id", "yz_manager_id", "token"], cancellationToken: token);
            foreach (var device in devices)
            {
                token.ThrowIfCancellationRequested();
                var hash = SqlRowStore.Text(device, "token");
                // Java 默认 BCrypt 版本和工作因子。新生成值采用同一种格式。
                if (hash.Length != 60 || !hash.StartsWith("$2a$10$", StringComparison.Ordinal) ||
                    hash.Skip(7).Any(value => !char.IsAsciiLetterOrDigit(value) && value is not '.' and not '/')) continue;
                try
                {
                    if (!BCrypt.Net.BCrypt.Verify(raw, hash)) continue;
                }
                catch (BCrypt.Net.SaltParseException) { continue; }
                var bind = new LegacyDeviceCredentialCache.Binding(SqlRowStore.Id(device), SqlRowStore.Id(device, "yz_manager_id"), hash);
                cache.Remember(fingerprint, bind);
                return bind;
            }
            throw Expired();
        }
        finally
        {
            cache.EndScan();
        }
    }

    private static UnauthorizedAccessException Expired() => new("登录超时");
}

internal sealed class LegacyDeviceMcpBusyException : Exception;

/// <summary>原设备 Token 只进入当前平台的 MCP。旧凭据不转换为 Web 或 OAuth 会话。</summary>
public sealed class LegacyDeviceMcpMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path != "/api/mcp")
        {
            await next(context);
            return;
        }
        var authorization = context.Request.Headers.Authorization;
        var web = context.Request.Headers["loginStateId"];
        var query = context.Request.Query["token"];
        var bearer = authorization.ToString();
        var legacyBearer = bearer.StartsWith("Bearer " + LegacyDeviceTokenService.Prefix, StringComparison.OrdinalIgnoreCase);
        if (!legacyBearer && query.Count == 0)
        {
            await next(context);
            return;
        }
        if (authorization.Count > 1 || query.Count > 1 || web.Count != 0 || query.Count != 0 && authorization.Count != 0)
            throw new UnauthorizedAccessException("登录超时");
        var raw = legacyBearer ? bearer["Bearer ".Length..].Trim() : query.ToString();
        var selection = context.Request.Headers["sysParams"];
        long? project = null;
        if (selection.Count > 1 || selection.ToString().Length > 8192) throw new UnauthorizedAccessException("登录超时");
        if (selection.Count != 0 && !string.IsNullOrWhiteSpace(selection))
        {
            using var data = JsonDocument.Parse(Uri.UnescapeDataString(selection.ToString()));
            if (data.RootElement.ValueKind != JsonValueKind.Object) throw new UnauthorizedAccessException("登录超时");
            if (data.RootElement.TryGetProperty("yzProjectId", out var id))
            {
                if (!long.TryParse(id.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
                    throw new UnauthorizedAccessException("登录超时");
                project = parsed;
            }
        }
        context.Response.Headers.CacheControl = "private, no-store";
        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        // 旧 query 凭据和 Bearer 凭据遵循同一个运行时开关。
        if (!configuration.GetValue("Metarill:Agent:Enabled", true))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(R<object>.Error("当前应用未启用 Agent。"), context.RequestAborted);
            return;
        }
        try
        {
            var auth = context.RequestServices.GetRequiredService<LegacyDeviceMcpAuthenticator>();
            var identity = await auth.AuthenticateAsync(raw, project, context.RequestAborted);
            context.Items[typeof(AuthenticatedIdentity)] = identity;
            context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(identity, "legacy-device", null);
            await next(context);
        }
        catch (LegacyDeviceMcpBusyException)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "1";
            await context.Response.WriteAsJsonAsync(R<object>.Error("设备认证繁忙，请稍后重试。"), context.RequestAborted);
        }
    }
}
