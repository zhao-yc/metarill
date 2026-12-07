using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Metarill.Data;
using Metarill.Platform.Generated.Entities;
using Metarill.Runtime.Monitoring;

namespace Metarill.Api.Monitoring;

/// <summary>归档后的异常记录沿原规则通知已设置钉钉用户标识的启用账号。</summary>
public sealed class ProjectMonitorNotifications(DatabaseSession platform, DingTalkWorkOptions options, DingTalkWorkClient client,
    ILogger<ProjectMonitorNotifications> logger)
{
    public async Task NotifyAsync(ProjectMonitorTarget target, ProjectMonitorRecord record, int failures, CancellationToken token)
    {
        if (!options.Enabled || !options.IsConfigured || record.OverallStatus != ProjectMonitorEvaluation.Failed) return;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var savedRecipients = await platform.Select<YzManager>()
                .Where(row => row.DeleteNo == null && (row.IsDisabled == 1 || row.IsDisabled == null) && row.DingUserid != null)
                .OrderBy(row => row.Id).ToListAsync(row => row.DingUserid, budget.Token);
            var recipients = NormalizeRecipientIds(savedRecipients);
            if (recipients.Length == 0)
            {
                logger.LogWarning("监控记录 {RecordId} 未找到启用的钉钉接收账号。", record.Id);
                return;
            }

            var message = Format(target, record, failures);
            foreach (var batch in recipients.Chunk(100))
            {
                budget.Token.ThrowIfCancellationRequested();
                try
                {
                    if (!await client.SendMarkdownAsync(batch, message.Title, message.Text, budget.Token))
                        logger.LogWarning("监控记录 {RecordId} 的钉钉批次未受理，接收人数 {RecipientCount}。", record.Id, batch.Length);
                }
                catch (Exception) when (!budget.IsCancellationRequested)
                { logger.LogWarning("监控记录 {RecordId} 的钉钉批次发送未确认。", record.Id); }
            }
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        { logger.LogWarning("监控记录 {RecordId} 的告警发送已停止。", record.Id); }
        catch (Exception)
        { logger.LogWarning("监控记录 {RecordId} 的告警读取或构建失败。", record.Id); }
    }

    /// <summary>兼容普通和全角分隔符，按首次出现的顺序去重。</summary>
    public static string[] NormalizeRecipientIds(IEnumerable<string?> savedRecipients) => savedRecipients
        .OfType<string>().SelectMany(value => Regex.Split(value, @"[,;；，\s]+"))
        .Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>保留原通知内容与状态。地址去除查询和用户信息，正文仅包含有界的诊断摘要。</summary>
    public static (string Title, string Text) Format(ProjectMonitorTarget target, ProjectMonitorRecord record, int failures)
    {
        var address = SafeAddress(target.BaseUrl, false);
        var name = string.IsNullOrWhiteSpace(target.Name) ? (address.Length == 0 ? "未命名目标" : address) : target.Name;
        var title = Limit("YZP项目监控异常：" + Clean(name, target.MonitorToken).ReplaceLineEndings(" "), 120);
        var text = new StringBuilder("### 项目监控检测到异常\n\n> 系统检测到线上项目运行状态异常，请及时排查。\n\n");
        Row("监控目标", name);
        Row("项目类型", record.ProjectType == ProjectMonitorEvaluation.HttpOnly ? "非YZP项目" : "YZP项目");
        Row("线上地址", address);
        Row("健康路径", SafeAddress(target.HealthPath, true));
        Row("整体状态", Status(record.OverallStatus));
        Row("HTTP状态", Status(record.HttpStatus));
        Row("数据库状态", Status(record.DatabaseStatus));
        Row("Redis状态", Status(record.RedisStatus));
        Row("磁盘状态", Status(record.DiskStatus));
        Row("磁盘总容量GB", FormatNumber(record.DiskTotalGb));
        Row("磁盘剩余容量GB", FormatNumber(record.DiskFreeGb));
        Row("磁盘使用率", FormatNumber(record.DiskUsedPercent));
        Row("HTTP状态码", record.HttpStatusCode?.ToString(CultureInfo.InvariantCulture));
        Row("响应耗时", record.ResponseTimeMillis is { } elapsed ? FormattableString.Invariant($"{elapsed} ms") : null);
        Row("检查时间", record.CheckTime?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        Row("连续失败次数", failures.ToString(CultureInfo.InvariantCulture));
        Block("错误信息", record.ErrorMessage);
        Block("原始结果摘要", record.RawResultSummary);
        text.Append("\n此通知由系统自动发送。");
        return (title, text.ToString());

        void Row(string label, string? value) => text.Append("- **").Append(label).Append("**：`")
            .Append(Limit(Clean(value, target.MonitorToken).ReplaceLineEndings(" "), 500)).Append("`\n");
        void Block(string label, string? value) => text.Append("\n**").Append(label).Append("**\n```text\n")
            .Append(Limit(Clean(value, target.MonitorToken), 1000)).Append("\n```\n");
    }

    private static string Status(int? value) => ProjectMonitorEvaluation.Label(value ?? ProjectMonitorEvaluation.Unknown);
    private static string? FormatNumber(decimal? value) => value?.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Clean(string? value, string? token)
    {
        var text = value ?? "";
        if (!string.IsNullOrWhiteSpace(token)) text = text.Replace(token, "[已隐藏]", StringComparison.Ordinal);
        return text.Replace('`', '′');
    }

    private static string SafeAddress(string? value, bool relativeAllowed)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var cleaned = value.Trim();
        if (relativeAllowed && !cleaned.Contains("://", StringComparison.Ordinal))
            return cleaned.Split(['?', '#'], 2)[0];
        if (!cleaned.Contains("://", StringComparison.Ordinal)) cleaned = "http://" + cleaned;
        return Uri.TryCreate(cleaned, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
            ? address.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) : "";
    }

    private static string Limit(string value, int length) => value.Length <= length ? value : value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];
}
