using System.Data.Common;
using System.Text.Json;
using Metarill.Runtime;
using Metarill.Runtime.Finance;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class PlatformContractSettlementTests
{
    /// <summary>按原两种入口验证分页、精确金额、上海到期日期和同一只读快照。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task HomeReceivablesKeepGlobalTotalsAndTheOriginalPageShape(bool byContract, bool emptyContractNames)
    {
        using var fixture = new Fixture();
        var business = new ProjectPendingReceivableBusiness(fixture.Session, fixture, new ReceivableClock());
        fixture.ExpectReceivableTotals(3, 2, 1234.56m, 100m, 1134.56m);
        var date = new DateTime(2026, 12, 9);
        // 名称按合同自身的当前持久值返回，空值时仍保留全部待回款及分期。
        object project = emptyContractNames ? DBNull.Value : "历史项目";
        object customer = emptyContractNames ? DBNull.Value : "历史客户";
        var first = new object[] { 10L, Id, project, customer, "合同", "一期", date, 33.55m, 3.05m };
        var second = new object[] { 9L, Id, project, customer, "合同", "二期", DBNull.Value, 50m, 0m };
        if (byContract) fixture.ExpectReceivablePage(true, 1, 1, first, second);
        else fixture.ExpectReceivablePage(false, 1, 2, first);

        object? result = byContract ? await business.ContractsAsync(50, 1, default) : await business.PlansAsync(50, 1, default);
        using var payload = JsonDocument.Parse(JsonSerializer.Serialize(result, JsonDefaults.Options));
        var body = payload.RootElement;
        Assert.Equal(byContract ? 2 : 3, body.GetProperty("pageNo").GetInt32());
        Assert.Equal(byContract ? 2 : 3, body.GetProperty("total").GetInt64());
        Assert.Equal("1234.56", body.GetProperty("totalPlanAmount").GetString());
        Assert.Equal("1134.56", body.GetProperty("totalPendingAmount").GetString());
        var row = Assert.Single(body.GetProperty("records").EnumerateArray());
        Assert.Equal("9007199254740993", row.GetProperty("projectContractId").GetString());
        Assert.Equal(project as string, row.GetProperty("yzProjectName").GetString());
        Assert.Equal(customer as string, row.GetProperty("projectCustomerName").GetString());
        Assert.Equal("2026-12-09", row.GetProperty("plannedPayDate").GetString());
        Assert.Equal("今日到期", row.GetProperty("dueStatus").GetString());
        Assert.Equal(byContract ? "80.50" : "30.50", row.GetProperty("pendingAmount").GetString());
        Assert.Equal(byContract, body.TryGetProperty("totalPlans", out var plans));
        if (byContract)
        {
            Assert.Equal(3, plans.GetInt64());
            var phases = row.GetProperty("plans");
            Assert.Equal("10", phases[0].GetProperty("id").GetString());
            Assert.Equal("未设置日期", phases[1].GetProperty("dueStatus").GetString());
        }
        Assert.Equal(("2064211306860253185", "list"), Assert.Single(fixture.PagePermissions));
        fixture.Verify(commits: 1, rollbacks: 0);
    }

    [Fact]
    public async Task HomeReceivablesDenialReadsNothingAndAnEmptyPageUsesDefaults()
    {
        using var denied = new Fixture { DeniesPage = _ => true };
        Assert.Null(await new ProjectPendingReceivableBusiness(denied.Session, denied).ContractsAsync(1, 10, default));
        denied.Verify(commits: 0, rollbacks: 0);

        using var unrelated = new Fixture { CurrentActor = Actor with { ProjectId = "14" } };
        Assert.Null(await new ProjectPendingReceivableBusiness(unrelated.Session, unrelated).ContractsAsync(1, 10, default));
        Assert.Empty(unrelated.PagePermissions);
        unrelated.Verify(commits: 0, rollbacks: 0);

        using var empty = new Fixture { CurrentActor = Actor with { IsAdministrator = true, ProjectId = "14" } };
        empty.ExpectReceivableTotals(0, 0, 0, 0, 0);
        var result = Assert.IsType<PendingReceivablesPage<PendingReceivableContract>>(
            await new ProjectPendingReceivableBusiness(empty.Session, empty).ContractsAsync(-1, 0, default));
        Assert.Empty(result.Records);
        Assert.Equal(1, result.PageNo);
        Assert.Equal(10, result.PageSize);
        Assert.Equal("0.00", result.TotalPendingAmount);
        empty.Verify(commits: 1, rollbacks: 0);
    }

    private sealed class ReceivableClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 8, 17, 0, 0, TimeSpan.Zero);
    }

    private sealed partial class Fixture
    {
        internal void ExpectReceivableTotals(long plans, long contracts, decimal amount, decimal received, decimal pending) =>
            steps.Enqueue(command =>
            {
                Assert.Contains("COUNT(DISTINCT p.project_contract_id)", command.CommandText);
                Assert.Contains("SUM((COALESCE(p.plan_amount, 0) - COALESCE(p.received_amount, 0)))", command.CommandText);
                AssertPendingFilter(command);
                return Rows([typeof(long), typeof(long), typeof(decimal), typeof(decimal), typeof(decimal)],
                    [plans, contracts, amount, received, pending]);
            });

        internal void ExpectReceivablePage(bool grouped, int size, long offset, params object[][] rows) =>
            steps.Enqueue(command =>
            {
                AssertPendingFilter(command);
                Assert.Equal(grouped, command.CommandText.StartsWith("WITH contract_page AS", StringComparison.Ordinal));
                if (grouped) Assert.Contains("GROUP BY p.project_contract_id", command.CommandText);
                Assert.Contains("SELECT p.id, c.id, c.yz_project_name, c.project_customer_name, c.name", command.CommandText);
                Assert.DoesNotContain("LEFT JOIN project_customer", command.CommandText);
                Assert.DoesNotContain("LEFT JOIN yz_project", command.CommandText);
                Assert.Equal(size, command.Parameters["@size"].Value);
                Assert.Equal(offset, command.Parameters["@offset"].Value);
                return Rows([typeof(long), typeof(long), typeof(string), typeof(string), typeof(string),
                    typeof(string), typeof(DateTime), typeof(decimal), typeof(decimal)], rows);
            });

        private static void AssertPendingFilter(DbCommand command)
        {
            Assert.Equal(System.Data.IsolationLevel.RepeatableRead, command.Transaction!.IsolationLevel);
            Assert.Contains("p.delete_no IS NULL AND c.delete_no IS NULL", command.CommandText);
            Assert.Contains("p.plan_status <> 5", command.CommandText);
            Assert.Contains("c.contract_status <> 5", command.CommandText);
            Assert.Contains("CAST(c.id AS BINARY) = CAST(p.project_contract_id AS BINARY)", command.CommandText);
            Assert.DoesNotContain("FOR UPDATE", command.CommandText);
        }
    }
}
