using System.Globalization;
using System.Text.Json;

namespace Metarill.Runtime.Monitoring;

/// <summary>沿用原看板的四种状态及磁盘计量，网络故障与业务状态分开归档。</summary>
public sealed record ProjectMonitorEvaluation(int Overall, int Http, int Database, int Redis, int Disk,
    int? HttpCode, int? ResponseMillis, decimal? DiskTotalGb, decimal? DiskFreeGb, decimal? DiskUsedPercent,
    string? Error, string Summary)
{
    public const int Ok = 1, Failed = 2, Unknown = 3, NotApplicable = 4;
    public const int Yzp = 1, HttpOnly = 2;

    public static int NormalizeType(int? value) => value == HttpOnly ? HttpOnly : Yzp;

    public static ProjectMonitorEvaluation Failure(int type, string reason)
    {
        var component = type == HttpOnly ? NotApplicable : Unknown;
        return new(Failed, Failed, component, component, component, null, null, null, null, null, reason, reason);
    }

    /// <summary>原普通 HTTP 接受 2xx、3xx，原 YZP 同时核对响应及数据库、Redis、磁盘状态。</summary>
    public static ProjectMonitorEvaluation FromResponse(int type, int code, int elapsed, string body)
    {
        var http = code is >= 200 and < 400 ? Ok : Failed;
        var summary = Limit(body);
        var httpError = http == Ok ? null : $"HTTP状态码异常：{code}";
        if (type == HttpOnly || http == Failed)
        {
            var component = type == HttpOnly ? NotApplicable : Unknown;
            return new(http, http, component, component, component, code, elapsed, null, null, null, httpError, summary);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
            var reply = Property(root, "code");
            if (reply.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
                (!int.TryParse(reply.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var wireCode) || wireCode != 200))
                return Invalid(CodeError(root));
            var data = Property(root, "data");
            if (data.ValueKind != JsonValueKind.Object) data = root;
            var components = Property(data, "components");
            var database = ComponentStatus(components, "database");
            var redis = ComponentStatus(components, "redis");
            var disk = ComponentStatus(components, "disk");
            var reported = Status(Property(data, "status"));
            var overall = database == Ok && redis == Ok && disk == Ok && reported is Ok or Unknown ? Ok : Failed;
            var diskInfo = Property(components, "disk");
            var error = overall == Ok ? null : $"YZP组件异常：database={Label(database)}，redis={Label(redis)}，disk={Label(disk)}，overall={Label(reported)}";
            return new(overall, Ok, database, redis, disk, code, elapsed, Metric(diskInfo, "totalGb"), Metric(diskInfo, "freeGb"),
                Metric(diskInfo, "usedPercent"), error, summary);
        }
        catch (JsonException) { return Invalid("YZP健康响应解析失败"); }

        ProjectMonitorEvaluation Invalid(string reason) => new(Failed, Ok, Unknown, Unknown, Unknown,
            code, elapsed, null, null, null, reason, summary);
    }

    private static string CodeError(JsonElement root)
    {
        var message = Property(root, "msg");
        return message.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(message.GetString())
            ? Limit(message.GetString()!) : "YZP健康接口返回失败";
    }

    private static int ComponentStatus(JsonElement components, string name)
    {
        var component = Property(components, name);
        return Status(component.ValueKind == JsonValueKind.Object ? Property(component, "status") : component);
    }

    private static int Status(JsonElement value) => value.ToString().Trim().ToUpperInvariant() switch
    {
        "1" or "OK" or "UP" or "正常" or "SUCCESS" => Ok,
        "2" or "ERROR" or "DOWN" or "异常" or "FAIL" or "FAILED" => Failed,
        "4" or "NA" or "N/A" or "NOT_APPLICABLE" or "不适用" => NotApplicable,
        _ => Unknown
    };

    private static JsonElement Property(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;

    private static decimal? Metric(JsonElement component, string field) =>
        decimal.TryParse(Property(component, field).ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        value is >= 0 and <= 99_999_999.99m ? decimal.Round(value, 2, MidpointRounding.AwayFromZero) : null;

    internal static string Limit(string value)
    {
        const int limit = 2000;
        return value.Length <= limit ? value : value[..(char.IsHighSurrogate(value[limit - 1]) ? limit - 1 : limit)];
    }

    public static string Label(int status) => status switch
    {
        Ok => "正常", Failed => "异常", NotApplicable => "不适用", _ => "未知"
    };
}
