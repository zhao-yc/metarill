using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Metarill.Api.Monitoring;
using Metarill.Platform.Generated.Entities;
using Metarill.Runtime.Monitoring;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class ProjectMonitorNotificationTests
{
    [Fact]
    public async Task Work_messages_keep_original_token_and_batch_wire_contract()
    {
        using var recorded = new RecordingHandler();
        using var transport = new HttpClient(recorded, disposeHandler: false);
        using var client = new DingTalkWorkClient(transport, new() { AppId = "offline-app", AppSecret = "offline-secret", AgentId = 9007199254740993L }, TimeProvider.System);
        var recipients = ProjectMonitorNotifications.NormalizeRecipientIds(["one；two", "one,two\nthree", null,
            string.Join(',', Enumerable.Range(1, 99).Select(id => "user" + id))]);
        Assert.Equal(102, recipients.Length);
        Assert.Equal(new[] { "one", "two", "three" }, recipients[..3]);
        foreach (var batch in recipients.Chunk(100)) Assert.True(await client.SendMarkdownAsync(batch, "标题", "正文", CancellationToken.None));
        Assert.Collection(recorded.Requests,
            token =>
            {
                Assert.Equal("https://api.dingtalk.com/v1.0/oauth2/accessToken", token.Uri.AbsoluteUri);
                Assert.Equal("offline-app", token.Body.GetProperty("appKey").GetString());
                Assert.Equal("offline-secret", token.Body.GetProperty("appSecret").GetString());
            },
            first => VerifyMessage(first, 100), second => VerifyMessage(second, 2));

        Assert.False(await client.SendMarkdownAsync(["one"], "标题", "停用令牌", CancellationToken.None));
        Assert.True(await client.SendMarkdownAsync(["one"], "标题", "正文", CancellationToken.None));
        Assert.Equal(2, recorded.Requests.Count(item => item.Uri.AbsolutePath.EndsWith("/accessToken", StringComparison.Ordinal)));
        Assert.Equal(4, recorded.Requests.Count(item => item.Uri.AbsolutePath.EndsWith("/asyncsend_v2", StringComparison.Ordinal)));
    }

    [Fact]
    public void Notice_keeps_status_and_failure_count_without_exposing_token_or_url_credentials()
    {
        var message = ProjectMonitorNotifications.Format(new ProjectMonitorTarget
        {
            Name = "原监控目标", BaseUrl = "https://local-user:local-password@example.invalid/api?key=private-query", HealthPath = "/health?secret=private-path",
            MonitorToken = "offline-monitor-token"
        }, new ProjectMonitorRecord
        {
            ProjectType = 1, OverallStatus = 2, HttpStatus = 1, DatabaseStatus = 1, RedisStatus = 2, DiskStatus = 1,
            CheckTime = new DateTime(2026, 12, 8, 4, 0, 0), ErrorMessage = "Redis 不可用 offline-monitor-token", RawResultSummary = "```offline-monitor-token"
        }, 4);
        Assert.Equal("YZP项目监控异常：原监控目标", message.Title);
        Assert.Contains("Redis状态", message.Text);
        Assert.Contains("**连续失败次数**：`4`", message.Text);
        Assert.Contains("https://example.invalid/api", message.Text);
        foreach (var secret in new[] { "local-user", "local-password", "private-query", "private-path", "offline-monitor-token" })
            Assert.DoesNotContain(secret, message.Text);
    }

    private static void VerifyMessage((Uri Uri, JsonElement Body) request, int expected)
    {
        Assert.Equal("oapi.dingtalk.com", request.Uri.Host);
        Assert.Equal("/topapi/message/corpconversation/asyncsend_v2", request.Uri.AbsolutePath);
        Assert.Equal("?access_token=offline%2B%2F%3D", request.Uri.Query);
        Assert.Equal(9007199254740993L, request.Body.GetProperty("agent_id").GetInt64());
        Assert.Equal(expected, request.Body.GetProperty("userid_list").GetString()!.Split(',').Length);
        var message = request.Body.GetProperty("msg");
        Assert.Equal("markdown", message.GetProperty("msgtype").GetString());
        Assert.Equal("标题", message.GetProperty("markdown").GetProperty("title").GetString());
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<(Uri Uri, JsonElement Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            using var document = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
            var body = document.RootElement.Clone();
            Requests.Add((request.RequestUri!, body));
            if (request.RequestUri!.AbsolutePath.EndsWith("/accessToken", StringComparison.Ordinal))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { accessToken = "offline+/=", expireIn = 7200 }) };
            var revoked = body.GetProperty("msg").GetProperty("markdown").GetProperty("text").GetString() == "停用令牌";
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { errcode = revoked ? 40014 : 0 }) };
        }
    }
}
