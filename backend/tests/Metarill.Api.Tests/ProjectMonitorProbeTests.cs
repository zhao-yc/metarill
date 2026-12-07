using System.Net;
using System.Net.Sockets;
using System.Text;
using Metarill.Runtime.Monitoring;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class ProjectMonitorProbeTests
{
    [Fact]
    public void Legacy_status_and_storage_values_are_preserved()
    {
        var plain = ProjectMonitorEvaluation.FromResponse(ProjectMonitorEvaluation.HttpOnly, 304, 17, "");
        Assert.Equal(ProjectMonitorEvaluation.Ok, plain.Overall);
        Assert.Equal(ProjectMonitorEvaluation.NotApplicable, plain.Database);
        var unhealthy = ProjectMonitorEvaluation.FromResponse(ProjectMonitorEvaluation.Yzp, 200, 22, """
            {"code":200,"data":{"status":"UP","components":{"database":"正常","redis":{"status":2},
            "disk":{"status":1,"totalGb":"12.345","freeGb":4,"usedPercent":"67.5"}}}}
            """);
        Assert.Equal(ProjectMonitorEvaluation.Failed, unhealthy.Overall);
        Assert.Equal(ProjectMonitorEvaluation.Ok, unhealthy.Http);
        Assert.Equal(ProjectMonitorEvaluation.Failed, unhealthy.Redis);
        Assert.Equal(12.35m, unhealthy.DiskTotalGb);
        Assert.Equal(67.5m, unhealthy.DiskUsedPercent);
        Assert.Contains("redis=异常", unhealthy.Error);
        var rejected = ProjectMonitorEvaluation.FromResponse(ProjectMonitorEvaluation.Yzp, 401, 1, "{}");
        Assert.Equal(ProjectMonitorEvaluation.Unknown, rejected.Redis);
        Assert.Equal(ProjectMonitorEvaluation.Failed, rejected.Http);
        Assert.Equal("https://example.invalid/api/runtime/health/check",
            ProjectMonitorProbe.BuildUri("https://example.invalid/api/", null, ProjectMonitorEvaluation.Yzp).AbsoluteUri);
        Assert.Throws<ArgumentException>(() => ProjectMonitorProbe.BuildUri("file:///var/log", null, ProjectMonitorEvaluation.HttpOnly));
    }

    /// <summary>两条回环响应验证真实请求的令牌和重定向，测试全程不访问外部监控目标。</summary>
    [Fact]
    public async Task Private_origin_requires_configuration_and_cross_origin_redirect_drops_the_token()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var first = new TcpListener(IPAddress.Loopback, 0);
        using var second = new TcpListener(IPAddress.Loopback, 0);
        first.Start();
        second.Start();
        var initial = $"http://127.0.0.1:{((IPEndPoint)first.LocalEndpoint).Port}";
        var redirected = $"http://127.0.0.1:{((IPEndPoint)second.LocalEndpoint).Port}";
        const string secret = "offline-monitor-token";
        using (var blocked = new ProjectMonitorProbe([]))
        {
            var denied = await blocked.CheckAsync(initial, "/health", secret, 1, 1500, cancellation.Token);
            Assert.Null(denied.HttpCode);
            Assert.False(first.Pending());
        }
        var incoming = ReplyAsync(first, "302 Found", "", "Location: " + redirected + "/health\r\n", cancellation.Token);
        var following = ReplyAsync(second, "200 OK", """
            {"components":{"database":"OK","redis":"UP","disk":"正常"},"probe":"offline-monitor-token"}
            """, "", cancellation.Token);
        using var probe = new ProjectMonitorProbe([initial, redirected]);
        var result = await probe.CheckAsync(initial, "/health", secret, ProjectMonitorEvaluation.Yzp, 4000, cancellation.Token);
        Assert.Equal(ProjectMonitorEvaluation.Ok, result.Overall);
        Assert.DoesNotContain(secret, result.Summary);
        Assert.Contains("X-YZP-Monitor-Token: " + secret, await incoming, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("X-YZP-Monitor-Token", await following, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> ReplyAsync(TcpListener listener, string status, string body, string headers, CancellationToken token)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var request = new StringBuilder();
        while (await reader.ReadLineAsync(token) is { Length: > 0 } line) request.AppendLine(line);
        var payload = Encoding.UTF8.GetBytes(body);
        var prefix = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{headers}Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(prefix, token);
        await stream.WriteAsync(payload, token);
        return request.ToString();
    }
}
