using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Metarill.Runtime.Monitoring;

public sealed class DingTalkWorkOptions
{
    public bool Enabled { get; init; } = true;
    public string AppId { get; init; } = "";
    [JsonIgnore] public string AppSecret { get; init; } = "";
    public long AgentId { get; init; }
    public bool IsConfigured => AgentId > 0 && !string.IsNullOrWhiteSpace(AppId) && !string.IsNullOrWhiteSpace(AppSecret);
}

/// <summary>使用原钉钉企业应用工作通知协议。只发送指定接收人，凭据及原始响应不写日志。</summary>
public sealed class DingTalkWorkClient(HttpClient http, DingTalkWorkOptions options, TimeProvider clock) : IDisposable
{
    private const string TokenUrl = "https://api.dingtalk.com/v1.0/oauth2/accessToken";
    private const string SendUrl = "https://oapi.dingtalk.com/topapi/message/corpconversation/asyncsend_v2?access_token=";
    private readonly SemaphoreSlim tokenLock = new(1, 1);
    private CachedToken? cached;

    /// <summary>仅执行一次提交。网络超时可能已经受理，调用方不自动重发这一批。</summary>
    public async Task<bool> SendMarkdownAsync(IReadOnlyList<string> recipients, string title, string text, CancellationToken token)
    {
        if (!options.Enabled || !options.IsConfigured || recipients.Count is < 1 or > 100)
            throw new InvalidOperationException("钉钉工作通知配置或批次无效。");
        var access = await GetTokenAsync(token);
        using var response = await http.PostAsJsonAsync(SendUrl + Uri.EscapeDataString(access.Value), new
        {
            agent_id = options.AgentId,
            userid_list = string.Join(',', recipients),
            msg = new { msgtype = "markdown", markdown = new { title, text } }
        }, token);
        if (!response.IsSuccessStatusCode) return false;
        using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        if (body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty("errcode", out var code)) return false;
        if (code.ToString() is "40014" or "42001") Interlocked.CompareExchange(ref cached, null, access);
        return code.ToString() == "0";
    }

    /// <summary>进程内共享企业令牌。并发告警只有一条刷新请求，过期留少量时钟余量。</summary>
    private async Task<CachedToken> GetTokenAsync(CancellationToken token)
    {
        if (Volatile.Read(ref cached) is { } current && current.UsableUntil > clock.GetUtcNow()) return current;
        await tokenLock.WaitAsync(token);
        try
        {
            if (cached is { } renewed && renewed.UsableUntil > clock.GetUtcNow()) return renewed;
            using var reply = await http.PostAsJsonAsync(TokenUrl, new { appKey = options.AppId, appSecret = options.AppSecret }, token);
            if (!reply.IsSuccessStatusCode) throw new InvalidOperationException("钉钉无法签发企业应用令牌。");
            using var body = JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync(token));
            var root = body.RootElement;
            var access = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("accessToken", out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (string.IsNullOrWhiteSpace(access) || access.Length > 4096)
                throw new InvalidOperationException("钉钉未返回有效的企业应用令牌。");
            var seconds = root.TryGetProperty("expireIn", out var ttl) && ttl.ValueKind == JsonValueKind.Number && ttl.TryGetInt32(out var parsed)
                ? Math.Clamp(parsed, 0, 86400) : 7200;
            var entry = new CachedToken(access, clock.GetUtcNow().AddSeconds(Math.Max(0, seconds - Math.Min(200, seconds / 10))));
            Volatile.Write(ref cached, entry);
            return entry;
        }
        finally { tokenLock.Release(); }
    }

    private sealed record CachedToken(string Value, DateTimeOffset UsableUntil);

    public void Dispose()
    {
        http.Dispose();
        tokenLock.Dispose();
    }
}
