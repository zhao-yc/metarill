using System.Data;
using System.Data.Common;

namespace Metarill.Data.Finance;

public sealed record BankReceiptTotal(int Count, decimal Amount);
public sealed record BankIncome(int? Direction, decimal? Credit, string? TransactionNo);
public sealed record BankLedgerEntry(long Id, DateTime Time, decimal Balance, decimal Debit, decimal Credit, int? Order, string? File, int? Row);

public static partial class MySqlPlatformContractLedger
{
    /// <summary>读取有效流水作为回款依据，与并发的额度修改共享项目行锁。</summary>
    public static async Task<BankIncome?> ReadBankIncomeAsync(DbTransaction transaction, long id, CancellationToken token)
    {
        using var command = Command(transaction, "SELECT direction, credit_amount, transaction_no FROM bank_transaction WHERE id = @id AND delete_no IS NULL FOR UPDATE");
        Bind(command, "@id", DbType.Int64, id);
        using var reader = await command.ExecuteReaderAsync(token);
        return await reader.ReadAsync(token) ? new(NullableInt(reader, 0), NullableDecimal(reader, 1), NullableText(reader, 2)) : null;
    }

    /// <summary>锁定活动关联回款，编辑排除当条记录，金额为空的行仍计入关联数量。</summary>
    public static async Task<BankReceiptTotal> SumBankReceiptsAsync(DbTransaction transaction, string bankId, long? excludedId, CancellationToken token)
    {
        using var command = Command(transaction, """
            SELECT payment_amount FROM project_payment_record WHERE bank_transaction_id = @bank AND delete_no IS NULL
            AND (@excluded IS NULL OR id <> @excluded) FOR UPDATE
            """);
        Bind(command, "@bank", DbType.String, bankId);
        Bind(command, "@excluded", DbType.Int64, (object?)excludedId ?? DBNull.Value);
        using var reader = await command.ExecuteReaderAsync(token);
        var count = 0;
        decimal amount = 0;
        while (await reader.ReadAsync(token))
        {
            count++;
            amount += NullableDecimal(reader, 0) ?? 0;
        }
        return new(count, amount);
    }

    /// <summary>锁定真实账户，派生名称不能由流水表单指定。</summary>
    public static async Task<string?> ReadBankAccountNameAsync(DbTransaction transaction, long accountId, CancellationToken token)
    {
        using var command = Command(transaction, "SELECT name FROM bank_account WHERE id = @id AND delete_no IS NULL FOR UPDATE");
        Bind(command, "@id", DbType.Int64, accountId);
        return await command.ExecuteScalarAsync(token) as string;
    }

    /// <summary>按原银行、账号、币种组合核对重复，账号以文本保存以保留前导零。</summary>
    public static async Task<bool> HasDuplicateAccountAsync(DbTransaction transaction, string bank, string account, string currency, long id, CancellationToken token)
    {
        using var command = Command(transaction, """
            SELECT id FROM bank_account WHERE bank_name = @bank AND account_no = @account AND currency = @currency
            AND id <> @id AND delete_no IS NULL LIMIT 1 FOR UPDATE
            """);
        Bind(command, "@bank", DbType.String, bank);
        Bind(command, "@account", DbType.String, account);
        Bind(command, "@currency", DbType.String, currency);
        Bind(command, "@id", DbType.Int64, id);
        return await command.ExecuteScalarAsync(token) is not null;
    }

    /// <summary>删除流水时释放导入指纹，释放动作随删除事务提交或回滚。</summary>
    public static async Task ReleaseBankFingerprintAsync(DbTransaction transaction, long bankId, CancellationToken token)
    {
        using var command = Command(transaction, "UPDATE bank_transaction SET import_fingerprint = NULL WHERE id = @id AND delete_no IS NULL");
        Bind(command, "@id", DbType.Int64, bankId);
        await command.ExecuteNonQueryAsync(token);
    }

    /// <summary>锁定账户下的活动流水，用于校验是否允许删除账户及按原规则重排。</summary>
    public static async Task<List<BankLedgerEntry>> ReadBankEntriesAsync(DbTransaction transaction, string accountId, CancellationToken token, bool lockRows = true)
    {
        using var command = Command(transaction, """
            SELECT id, transaction_time, balance, debit_amount, credit_amount, transaction_order, source_file, source_row
            FROM bank_transaction WHERE bank_account_id = @account AND delete_no IS NULL
            """ + (lockRows ? " FOR UPDATE" : ""));
        Bind(command, "@account", DbType.String, accountId);
        using var reader = await command.ExecuteReaderAsync(token);
        var entries = new List<BankLedgerEntry>();
        while (await reader.ReadAsync(token))
            entries.Add(new(reader.GetInt64(0), reader.GetDateTime(1), reader.GetDecimal(2), NullableDecimal(reader, 3) ?? 0,
                NullableDecimal(reader, 4) ?? 0, NullableInt(reader, 5), NullableText(reader, 6), NullableInt(reader, 7)));
        return entries;
    }

    /// <summary>重排只写同秒顺序，不改动原银行余额和收支数值。</summary>
    public static async Task UpdateBankOrderAsync(DbTransaction transaction, long id, int order, CancellationToken token)
    {
        using var command = Command(transaction, "UPDATE bank_transaction SET transaction_order = @order WHERE id = @id AND delete_no IS NULL");
        Bind(command, "@order", DbType.Int32, order);
        Bind(command, "@id", DbType.Int64, id);
        await RequireSingleUpdateAsync(command, "银行流水", token);
    }

    /// <summary>写最新流水的余额与时间，空账户清空原来的汇总。相同值也允许匹配零行变化。</summary>
    public static async Task WriteLatestBankBalanceAsync(DbTransaction transaction, long id, BankLedgerEntry? last, CancellationToken token)
    {
        using var command = Command(transaction, "UPDATE bank_account SET latest_balance = @balance, latest_transaction_time = @time WHERE id = @id AND delete_no IS NULL");
        Bind(command, "@balance", DbType.Decimal, (object?)last?.Balance ?? DBNull.Value);
        Bind(command, "@time", DbType.DateTime, (object?)last?.Time ?? DBNull.Value);
        Bind(command, "@id", DbType.Int64, id);
        await command.ExecuteNonQueryAsync(token);
    }

    private static int? NullableInt(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    private static decimal? NullableDecimal(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);
    private static string? NullableText(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
