using System.Data;
using System.Data.Common;

namespace Metarill.Data.Finance;

public sealed record PendingPaymentPlan(long Id, long ContractId, string? ProjectName, string? CustomerName,
    string? ContractName, string? Name, DateOnly? Date, decimal Amount, decimal Received);

public sealed record PendingReceivableTotals(long Plans, long Contracts, decimal Amount, decimal Received, decimal Pending);

public static partial class MySqlPlatformContractLedger
{
    private const string PendingAmount = "(COALESCE(p.plan_amount, 0) - COALESCE(p.received_amount, 0))";
    // 旧合同引用是文本。长 ID 按完整十进制字节匹配，避免 MySQL 隐式浮点转换误关联相邻合同。
    private const string PendingTables = """
        FROM project_payment_plan p
        INNER JOIN project_contract c ON c.id = CAST(p.project_contract_id AS SIGNED)
            AND CAST(c.id AS BINARY) = CAST(p.project_contract_id AS BINARY)
        """;
    private const string PendingFilter = """
        WHERE p.delete_no IS NULL AND c.delete_no IS NULL
          AND (p.plan_status IS NULL OR p.plan_status <> 5)
          AND (c.contract_status IS NULL OR c.contract_status <> 5)
        """ + " AND " + PendingAmount + " > 0";
    private const string PendingColumns = """
        SELECT p.id, c.id, project.name, customer.name, c.name, p.plan_name, p.planned_pay_date,
               COALESCE(p.plan_amount, 0), COALESCE(p.received_amount, 0)
        """;
    private const string DisplayNames = """
        LEFT JOIN yz_project project ON project.id = CAST(c.yz_project_id AS SIGNED)
            AND CAST(project.id AS BINARY) = CAST(c.yz_project_id AS BINARY) AND project.delete_no IS NULL
        LEFT JOIN project_customer customer ON customer.id = CAST(c.project_customer_id AS SIGNED)
            AND CAST(customer.id AS BINARY) = CAST(c.project_customer_id AS BINARY) AND customer.delete_no IS NULL
        """;

    /// <summary>两个原入口共享付款计划及合同的筛选，在调用方的同一只读快照中聚合。</summary>
    public static async Task<PendingReceivableTotals> ReadPendingReceivableTotalsAsync(DbTransaction transaction, CancellationToken token)
    {
        using var command = Command(transaction, $"""
            SELECT COUNT(*), COUNT(DISTINCT p.project_contract_id),
                   COALESCE(SUM(p.plan_amount), 0), COALESCE(SUM(p.received_amount), 0),
                   COALESCE(SUM({PendingAmount}), 0)
            {PendingTables}
            {PendingFilter}
            """);
        using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) throw new InvalidOperationException("待回款查询未返回合计。");
        return new(reader.GetInt64(0), reader.GetInt64(1), reader.GetDecimal(2), reader.GetDecimal(3), reader.GetDecimal(4));
    }

    /// <summary>合同入口先在数据库按合同分页，再回读本页完整分期。原计划入口仍按计划分页。</summary>
    public static async Task<IReadOnlyList<PendingPaymentPlan>> ReadPendingPaymentsAsync(DbTransaction transaction,
        bool byContract, int pageSize, long offset, CancellationToken token)
    {
        var sql = byContract ? $"""
            WITH contract_page AS (
                SELECT p.project_contract_id, MIN(p.planned_pay_date) AS first_pay_date
                {PendingTables}
                {PendingFilter}
                GROUP BY p.project_contract_id
                ORDER BY first_pay_date IS NULL, first_pay_date, p.project_contract_id DESC
                LIMIT @size OFFSET @offset
            )
            {PendingColumns}
            {PendingTables}
            INNER JOIN contract_page page ON p.project_contract_id = page.project_contract_id
            {DisplayNames}
            {PendingFilter}
            ORDER BY page.first_pay_date IS NULL, page.first_pay_date, page.project_contract_id DESC,
                     p.sort_no IS NULL, p.sort_no, p.planned_pay_date IS NULL, p.planned_pay_date, p.id DESC
            """ : $"""
            {PendingColumns}
            {PendingTables}
            {DisplayNames}
            {PendingFilter}
            ORDER BY p.planned_pay_date IS NULL, p.planned_pay_date, p.sort_no IS NULL, p.sort_no, p.id DESC
            LIMIT @size OFFSET @offset
            """;
        using var command = Command(transaction, sql);
        Bind(command, "@size", DbType.Int32, pageSize);
        Bind(command, "@offset", DbType.Int64, offset);
        using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<PendingPaymentPlan>();
        while (await reader.ReadAsync(token))
        {
            DateOnly? date = reader.IsDBNull(6) ? null : DateOnly.FromDateTime(reader.GetDateTime(6));
            rows.Add(new(reader.GetInt64(0), reader.GetInt64(1), NullableText(reader, 2), NullableText(reader, 3),
                NullableText(reader, 4), NullableText(reader, 5), date, reader.GetDecimal(7), reader.GetDecimal(8)));
        }
        return rows;
    }
}
