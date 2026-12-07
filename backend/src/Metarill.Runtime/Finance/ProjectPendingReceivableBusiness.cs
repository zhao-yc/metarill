using System.Globalization;
using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Finance;

namespace Metarill.Runtime.Finance;

public sealed record PendingReceivableItem(string Id, string ProjectContractId, string? YzProjectName,
    string? ProjectCustomerName, string? ContractName, string? PlanName, DateOnly? PlannedPayDate,
    string PlanAmount, string ReceivedAmount, string PendingAmount, string DueStatus);

public sealed record PendingReceivablePlan(string Id, string? PlanName, DateOnly? PlannedPayDate,
    string PlanAmount, string ReceivedAmount, string PendingAmount, string DueStatus);

public sealed record PendingReceivableContract(string ProjectContractId, string? YzProjectName, string? ProjectCustomerName,
    string? ContractName, string PlanAmount, string ReceivedAmount, string PendingAmount, DateOnly? PlannedPayDate,
    string DueStatus, IReadOnlyList<PendingReceivablePlan> Plans);

public sealed record PendingReceivablesPage<T>(IReadOnlyList<T> Records,
    [property: JsonConverter(typeof(NumericLongJsonConverter))] long Total,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [property: JsonConverter(typeof(NumericLongJsonConverter))] long? TotalPlans,
    string TotalPlanAmount, string TotalReceivedAmount, string TotalPendingAmount, int PageNo, int PageSize);

/// <summary>首页待回款清单沿用合同查看权。合计和分页使用同一平台库只读快照。</summary>
public sealed class ProjectPendingReceivableBusiness(DatabaseSession platform, IRuntimeAuthorization authorization, TimeProvider? clock = null)
{
    private const string ContractPageId = "2064211306860253185";

    public Task<PendingReceivablesPage<PendingReceivableItem>?> PlansAsync(int page, int size, CancellationToken token) =>
        ReadAsync(page, size, byContract: false, (rows, today) => rows.Select(row => new PendingReceivableItem(
            Id(row.Id), Id(row.ContractId), row.ProjectName, row.CustomerName, row.ContractName, row.Name, row.Date,
            Money(row.Amount), Money(row.Received), Money(row.Amount - row.Received), DueStatus(row.Date, today))).ToArray(), token);

    public Task<PendingReceivablesPage<PendingReceivableContract>?> ContractsAsync(int page, int size, CancellationToken token) =>
        ReadAsync(page, size, byContract: true, (rows, today) => rows.GroupBy(row => row.ContractId).Select(group =>
        {
            var first = group.First();
            var date = group.Min(row => row.Date);
            var amount = group.Sum(row => row.Amount);
            var received = group.Sum(row => row.Received);
            return new PendingReceivableContract(Id(first.ContractId), first.ProjectName, first.CustomerName, first.ContractName,
                Money(amount), Money(received), Money(amount - received), date, DueStatus(date, today),
                group.Select(row => new PendingReceivablePlan(Id(row.Id), row.Name, row.Date, Money(row.Amount),
                    Money(row.Received), Money(row.Amount - row.Received), DueStatus(row.Date, today))).ToArray());
        }).ToArray(), token);

    /// <summary>只把合同页面权限不足映射为原清单的隐藏提示，身份和数据库故障保持各自错误协议。</summary>
    private Task<PendingReceivablesPage<T>?> ReadAsync<T>(int page, int size, bool byContract,
        Func<IReadOnlyList<PendingPaymentPlan>, DateOnly, IReadOnlyList<T>> project, CancellationToken token)
    {
        var actor = authorization.RequireActor();
        // 平台管理员切换开发工作区后仍查看同一平台账目。普通账号继续由原合同页校验所属项目和后台。
        if (!actor.IsAdministrator && actor.ProjectId != LegacyPlatformCommerce.Project)
            return Task.FromResult<PendingReceivablesPage<T>?>(null);
        try { authorization.RequirePagePermission(ContractPageId, "list"); }
        catch (UnauthorizedAccessException) { return Task.FromResult<PendingReceivablesPage<T>?>(null); }

        var pageSize = size <= 0 ? 10 : Math.Min(size, 100);
        var today = DateOnly.FromDateTime((clock ?? TimeProvider.System).GetUtcNow().ToOffset(TimeSpan.FromHours(8)).DateTime);
        return platform.InReadSnapshotAsync<PendingReceivablesPage<T>?>(async () =>
        {
            var transaction = platform.CurrentTransaction!;
            var totals = await MySqlPlatformContractLedger.ReadPendingReceivableTotalsAsync(transaction, token);
            var total = byContract ? totals.Contracts : totals.Plans;
            var lastPage = total == 0 ? 1 : 1 + (total - 1) / pageSize;
            var pageNo = (int)Math.Min(Math.Max(1, page), lastPage);
            var rows = total == 0 ? [] : await MySqlPlatformContractLedger.ReadPendingPaymentsAsync(
                transaction, byContract, pageSize, (long)(pageNo - 1) * pageSize, token);
            return new(project(rows, today), total, byContract ? totals.Plans : null, Money(totals.Amount),
                Money(totals.Received), Money(totals.Pending), pageNo, pageSize);
        }, token);
    }

    private static string DueStatus(DateOnly? date, DateOnly today) => date is null ? "未设置日期" :
        date < today ? "已逾期" : date == today ? "今日到期" : "未到期";

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);
    private static string Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero).ToString("F2", CultureInfo.InvariantCulture);
}
