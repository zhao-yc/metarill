using System.Globalization;
using System.Security.Cryptography;
using Metarill.Core.Contracts;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace Metarill.Api.Controllers;

/// <summary>沿用 YZP 设备所有者及凭据存储，不通过通用实体写入口修改 Token。</summary>
public sealed class LegacyDeviceTokenService(SqlRowStore store)
{
    internal const string ResetButton = "2034487360028282880";
    internal const string RevokeButton = "2034487360028282881";
    internal const string PageId = "6220589291798528";
    internal const string Route = "api/admin/sys/yz_manager_devices";
    internal const string Prefix = "yzpmcp_";

    /// <summary>同一事务内锁定真实设备，仅更新 Token；重复停用仍返回原成功提示。</summary>
    internal Task<R<string>> ChangeAsync(long owner, string? id, bool reset, CancellationToken token)
    {
        if (owner <= 0) throw new UnauthorizedAccessException("登录超时");
        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var deviceId) || deviceId <= 0)
            return Task.FromResult(R<string>.Error("设备不存在"));
        return store.Session.InTransactionAsync(async () =>
        {
            var device = (await store.ReadProjectedForUpdateAsync("yz_manager_devices", ["yz_manager_id", "token"],
                new Dictionary<string, object?> { ["id"] = deviceId }, token)).SingleOrDefault();
            if (device is null) return R<string>.Error("设备不存在");
            if (SqlRowStore.Id(device, "yz_manager_id") != owner) return R<string>.Error("无权操作该设备");
            if (!reset && device["token"] is null) return R<string>.Success("停用成功");
            var issued = reset ? Prefix + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(24)) : null;
            var hash = issued is null ? null : BCrypt.Net.BCrypt.HashPassword(issued, BCrypt.Net.BCrypt.GenerateSalt(10, 'a'));
            var updated = await store.UpdateAsync("yz_manager_devices", deviceId,
                new Dictionary<string, object?> { ["token"] = hash }, token);
            return updated == 1 ? R<string>.Success(issued ?? "停用成功")
                : R<string>.Error(reset ? "Token 生成失败" : "Token 停用失败");
        }, token);
    }

    /// <summary>中央按钮按真实登记核对页面及动作，不能通过重配脚本或客户端实体替换接口。</summary>
    internal async Task RequireRegisteredButtonAsync(string platformId, string buttonId, bool reset, CancellationToken token)
    {
        var button = (await store.ReadProjectedAsync("config_button",
            ["id", "config_page_id", "action_type", "sql", "yz_project_id"],
            new Dictionary<string, object?> { ["id"] = long.Parse(buttonId, CultureInfo.InvariantCulture) }, token)).SingleOrDefault();
        var operation = reset ? "reset" : "revoke";
        if (button is null || SqlRowStore.Text(button, "yz_project_id") != platformId ||
            SqlRowStore.Text(button, "config_page_id") != PageId || SqlRowStore.Text(button, "action_type") != "1" ||
            SqlRowStore.Text(button, "sql") != "/admin/sys/yz_manager_devices/mcp-token/" + operation)
            throw new UnauthorizedAccessException("设备 Token 按钮未登记。");
    }
}

[ApiController]
[Route(LegacyDeviceTokenService.Route)]
public sealed class LegacyDeviceTokenController(LegacyDeviceTokenService tokens) : ControllerBase
{
    /// <summary>保留原直调的路径标识和查询标识两种形式。</summary>
    [HttpPost("{id}/token/reset"), HttpPost("{id}/mcp-token/reset")]
    public Task<R<string>> ResetRoute([FromRoute] string id, CancellationToken token) => Change(id, true, token);

    [HttpPost("token/reset"), HttpPost("mcp-token/reset")]
    public Task<R<string>> ResetQuery([FromQuery] string? id, CancellationToken token) => Change(id, true, token);

    [HttpPost("{id}/token/revoke"), HttpPost("{id}/mcp-token/revoke")]
    public Task<R<string>> RevokeRoute([FromRoute] string id, CancellationToken token) => Change(id, false, token);

    [HttpPost("token/revoke"), HttpPost("mcp-token/revoke")]
    public Task<R<string>> RevokeQuery([FromQuery] string? id, CancellationToken token) => Change(id, false, token);

    private Task<R<string>> Change(string? id, bool reset, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        var actor = AgentRequestAuthentication.RequireWeb(HttpContext).Identity.Actor;
        return tokens.ChangeAsync(actor.AccountId, id, reset, token);
    }

    /// <summary>原管理页只在本次轮换响应回显原始 Token，沿用页面按钮授权和设备所有者校验。</summary>
    internal static async Task<R<string>> ExecuteButtonAsync(HttpContext context, string buttonId, string? id,
        CancellationToken token)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var actor = AgentRequestAuthentication.RequireWeb(context).Identity.Actor;
        var services = context.RequestServices;
        var authorization = services.GetRequiredService<HttpRuntimeAuthorization>();
        authorization.RequireButtonPermission(LegacyDeviceTokenService.PageId, buttonId);
        var reset = buttonId == LegacyDeviceTokenService.ResetButton;
        var service = services.GetRequiredService<LegacyDeviceTokenService>();
        var registry = services.GetRequiredService<MetadataRegistry>();
        await service.RequireRegisteredButtonAsync(registry.Platform.YzProjectId, buttonId, reset, token);
        return await service.ChangeAsync(actor.AccountId, id, reset, token);
    }
}
