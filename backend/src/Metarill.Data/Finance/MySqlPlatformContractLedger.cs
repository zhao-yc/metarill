using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Metarill.Data.Finance;

/// <summary>原付款计划的金额和状态列，业务规则由宿主结算处理。</summary>
public sealed record ContractPaymentPlanBalance(long Id, decimal Amount, decimal? Received, int? Status);

/// <summary>原 YZP 商务表的 MySQL 持久化，所有读取和更新沿传入的写事务执行。</summary>
public static partial class MySqlPlatformContractLedger
{
    /// <summary>锁固定平台项目行，锁由事务统一释放。</summary>
    public static async Task LockProjectAsync(DbTransaction transaction, long projectId, CancellationToken token)
    {
        using var command = Command(transaction, "SELECT id FROM yz_project WHERE id = @id AND delete_no IS NULL FOR UPDATE");
        Bind(command, "@id", DbType.Int64, projectId);
        if (await command.ExecuteScalarAsync(token) is null)
            throw new InvalidOperationException("商务结算所属平台项目不存在。");
    }

    /// <summary>用当前读取得实际合同引用，保留字符串 ID 的完整位数。</summary>
    public static async Task<long?> ReadContractAsync(DbTransaction transaction, string table, long id, CancellationToken token)
    {
        var sql = table switch
        {
            "project_payment_record" => "SELECT project_contract_id FROM project_payment_record WHERE id = @id AND delete_no IS NULL FOR UPDATE",
            "project_payment_plan" => "SELECT project_contract_id FROM project_payment_plan WHERE id = @id AND delete_no IS NULL FOR UPDATE",
            _ => throw new InvalidOperationException("该表不参与合同结算。")
        };
        using var command = Command(transaction, sql);
        Bind(command, "@id", DbType.Int64, id);
        var value = await command.ExecuteScalarAsync(token);
        if (value is null) throw new InvalidOperationException("待结算记录不存在或已删除。");
        var reference = Convert.ToString(value, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(reference)) return null;
        return long.TryParse(reference, NumberStyles.None, CultureInfo.InvariantCulture, out var contractId) && contractId > 0
            ? contractId : throw new InvalidOperationException("回款或计划中的合同 ID 无效。");
    }

    /// <summary>对未删除的回款做锁定读，DECIMAL 空值按零计入合计。</summary>
    public static async Task<decimal> ReadReceiptTotalAsync(DbTransaction transaction, long contractId, CancellationToken token)
    {
        decimal total = 0;
        using (var command = Command(transaction, "SELECT payment_amount FROM project_payment_record WHERE project_contract_id = @contract AND delete_no IS NULL FOR UPDATE"))
        {
            BindReference(command, contractId);
            using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                if (!reader.IsDBNull(0)) total += reader.GetDecimal(0);
        }
        return total;
    }

    /// <summary>序号和日期的空值排最后，同序同日沿用原字符串主键倒序。</summary>
    public static async Task<List<ContractPaymentPlanBalance>> ReadPlansAsync(DbTransaction transaction, long contractId, CancellationToken token)
    {
        var plans = new List<ContractPaymentPlanBalance>();
        using (var command = Command(transaction, """
            SELECT id, plan_amount, received_amount, plan_status
            FROM project_payment_plan WHERE project_contract_id = @contract AND delete_no IS NULL
            ORDER BY sort_no IS NULL, sort_no, planned_pay_date IS NULL, planned_pay_date, CAST(id AS CHAR) DESC FOR UPDATE
            """))
        {
            BindReference(command, contractId);
            using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                plans.Add(new(reader.GetInt64(0), reader.IsDBNull(1) ? 0 : reader.GetDecimal(1),
                    reader.IsDBNull(2) ? null : reader.GetDecimal(2), reader.IsDBNull(3) ? null : reader.GetInt32(3)));
        }
        return plans;
    }

    /// <summary>只写付款计划的结算列，不进入生成 Service 的通用写入流程。</summary>
    public static async Task UpdatePlanAsync(DbTransaction transaction, long planId, decimal allocated, int status, CancellationToken token)
    {
        using var command = Command(transaction, "UPDATE project_payment_plan SET received_amount = @amount, plan_status = @status WHERE id = @id AND delete_no IS NULL");
        Bind(command, "@amount", DbType.Decimal, allocated);
        Bind(command, "@status", DbType.Int32, status);
        Bind(command, "@id", DbType.Int64, planId);
        await RequireSingleUpdateAsync(command, "付款计划", token);
    }

    /// <summary>确认活动合同存在且值变化时更新，兼容只返回变化行数的连接选项。</summary>
    public static async Task UpdateContractAsync(DbTransaction transaction, long contractId, decimal amount, CancellationToken token)
    {
        using (var command = Command(transaction, "SELECT received_amount FROM project_contract WHERE id = @id AND delete_no IS NULL FOR UPDATE"))
        {
            Bind(command, "@id", DbType.Int64, contractId);
            var previous = await command.ExecuteScalarAsync(token);
            if (previous is null) throw new InvalidOperationException("待结算合同不存在或已删除。");
            if (previous is decimal value && value == amount) return;
        }

        using var update = Command(transaction, "UPDATE project_contract SET received_amount = @amount WHERE id = @id AND delete_no IS NULL");
        Bind(update, "@id", DbType.Int64, contractId);
        Bind(update, "@amount", DbType.Decimal, amount);
        await RequireSingleUpdateAsync(update, "合同", token);
    }

    private static async Task RequireSingleUpdateAsync(DbCommand command, string subject, CancellationToken token)
    {
        if (await command.ExecuteNonQueryAsync(token) != 1)
            throw new InvalidOperationException($"{subject}结算更新失败，记录不存在或已变更。");
    }

    private static DbCommand Command(DbTransaction transaction, string sql)
    {
        var command = (transaction.Connection ?? throw new InvalidOperationException("商务结算要求活动事务连接。")).CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void BindReference(DbCommand command, long id) =>
        Bind(command, "@contract", DbType.String, id.ToString(CultureInfo.InvariantCulture));

    private static void Bind(DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
