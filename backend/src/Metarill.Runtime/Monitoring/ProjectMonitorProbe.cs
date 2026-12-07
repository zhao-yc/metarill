using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Metarill.Runtime.Monitoring;

/// <summary>原监控目标使用 HTTP 探测。宿主可明确开放已有内网监控源。</summary>
public sealed class ProjectMonitorProbe : IDisposable
{
    public const string TokenHeader = RuntimeHealthEndpoints.TokenHeader;
    private readonly HttpClient client;

    public ProjectMonitorProbe(IEnumerable<string> internalOrigins)
    {
        ArgumentNullException.ThrowIfNull(internalOrigins);
        var approved = internalOrigins.Select(value => RequireUri(value.Trim()))
            .Select(uri => uri.AbsolutePath == "/" && uri.Query.Length == 0 ? uri.GetLeftPart(UriPartial.Authority)
                : throw new ArgumentException("监控内网白名单应填写协议、主机和端口。"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        client = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2), MaxConnectionsPerServer = 4,
            ConnectCallback = (context, token) => ConnectAsync(context, approved, token)
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>单次探测从解析到读取使用同一超时，监控令牌只随起始源和同源跳转发送。</summary>
    public async Task<ProjectMonitorEvaluation> CheckAsync(string? baseUrl, string? path, string? monitorToken,
        int type, int? timeoutMillis, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(timeoutMillis is > 0 ? Math.Clamp(timeoutMillis.Value, 1000, 60000) : 5000));
        var elapsed = Stopwatch.StartNew();
        try
        {
            var origin = BuildUri(baseUrl, path, type);
            var address = origin;
            for (var redirects = 0; ; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                if (type == ProjectMonitorEvaluation.Yzp && !string.IsNullOrWhiteSpace(monitorToken) && SameOrigin(origin, address))
                    request.Headers.Add(TokenHeader, monitorToken);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect && response.Headers.Location is { } location)
                {
                    if (redirects >= 5) return ProjectMonitorEvaluation.Failure(type, "监控地址重定向次数过多。");
                    var next = RequireUri(new Uri(address, location).AbsoluteUri);
                    if (address.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                        return ProjectMonitorEvaluation.Failure(type, "监控地址从 HTTPS 重定向到不安全协议。");
                    address = next;
                    continue;
                }
                var body = await ReadResponseAsync(response, timeout.Token);
                var evaluation = ProjectMonitorEvaluation.FromResponse(type, (int)response.StatusCode,
                    (int)Math.Min(elapsed.ElapsedMilliseconds, int.MaxValue), body);
                return evaluation with { Error = Redact(evaluation.Error, monitorToken),
                    Summary = ProjectMonitorEvaluation.Limit(Redact(body, monitorToken)!) };
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return ProjectMonitorEvaluation.Failure(type, "监控连接或读取超时。"); }
        catch (Exception error) when (error is HttpRequestException or IOException or FormatException or ArgumentException)
        { return ProjectMonitorEvaluation.Failure(type, "监控地址无效、不可达或连接被拒绝。"); }
    }

    /// <summary>保留原上下文路径拼接，允许明确的完整健康地址。</summary>
    public static Uri BuildUri(string? baseUrl, string? configuredPath, int type)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("线上地址不能为空。");
        var raw = baseUrl.Trim();
        var origin = RequireUri(raw.Contains("://", StringComparison.Ordinal) ? raw : "http://" + raw);
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? (type == ProjectMonitorEvaluation.Yzp ? "/runtime/health/check" : "") : configuredPath.Trim();
        if (path.Length == 0) return origin;
        if (path.Contains("://", StringComparison.Ordinal)) return RequireUri(path);
        if (origin.Query.Length > 0) throw new ArgumentException("带查询参数的线上地址应填写完整健康检查地址。");
        return RequireUri(origin.AbsoluteUri.TrimEnd('/') + "/" + path.TrimStart('/'));
    }

    private static Uri RequireUri(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
        ? uri : throw new ArgumentException("监控地址必须是有效的 HTTP 或 HTTPS 地址。");

    /// <summary>DNS 结果先全部检查，然后以同一批 IP 建连。每次重定向都由相同的连接策略处理。</summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, HashSet<string> approved, CancellationToken token)
    {
        var requestUri = context.InitialRequestMessage.RequestUri!;
        var privateAllowed = approved.Contains(requestUri.GetLeftPart(UriPartial.Authority));
        var endpoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, token);
        if (addresses.Length == 0 || addresses.Any(address => !CanConnect(address, privateAllowed)))
            throw new HttpRequestException("监控目标未获准访问当前网络地址。");
        SocketException? last = null;
        foreach (var address in addresses.Take(8))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, endpoint.Port, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException error) { last = error; socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("无法连接监控目标。", last);
    }

    private static bool CanConnect(IPAddress address, bool privateAllowed)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var value = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            if (value[0] is 0 or >= 224 || (value[0], value[1]) is (169, 254) or (192, 0) or (198, 18) or (198, 19)) return false;
            if (value[0] is 10 or 127 || (value[0], value[1]) is (172, >= 16 and <= 31) or (192, 168) or (100, >= 64 and <= 127))
                return privateAllowed;
            return true;
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.Equals(IPAddress.IPv6Any))
            return false;
        if (IPAddress.IsLoopback(address) || (value[0] & 0xfe) == 0xfc) return privateAllowed;
        // 公网单播允许；转换地址、组播、链路本地等不作为普通健康探测目标。
        return (value[0] & 0xe0) == 0x20 && (value[0], value[1]) != (0x20, 0x02);
    }

    private static bool SameOrigin(Uri left, Uri right) => left.GetLeftPart(UriPartial.Authority)
        .Equals(right.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    private static async Task<string> ReadResponseAsync(HttpResponseMessage response, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new char[16_384];
        var length = await reader.ReadBlockAsync(buffer.AsMemory(), token);
        return new string(buffer, 0, length);
    }

    private static string? Redact(string? value, string? monitorToken) => value is null || string.IsNullOrWhiteSpace(monitorToken)
        ? value : value.Replace(monitorToken, "[已隐藏]", StringComparison.Ordinal);

    public void Dispose() => client.Dispose();
}
