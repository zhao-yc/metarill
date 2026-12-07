using System.Data;
using System.Data.Common;
using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Finance;

namespace Metarill.Data.Finance;

public sealed record StoredBankAccount(long Id, string Name);

public static partial class MySqlPlatformContractLedger
{
    /// <summary>分段精确查找旧指纹，预览用只读快照，导入在同一事务锁内重读。</summary>
    public static async Task<HashSet<string>> FindBankFingerprintsAsync(DbTransaction transaction, IEnumerable<string> fingerprints,
        bool lockRows, CancellationToken token)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in fingerprints.Distinct(StringComparer.Ordinal).Chunk(500))
        {
            var parameters = chunk.Select((_, index) => "@fingerprint" + index.ToString(CultureInfo.InvariantCulture)).ToArray();
            using var command = Command(transaction, "SELECT import_fingerprint FROM bank_transaction WHERE delete_no IS NULL AND import_fingerprint IN (" +
                string.Join(", ", parameters) + ")" + (lockRows ? " FOR UPDATE" : ""));
            for (var index = 0; index < chunk.Length; index++) Bind(command, parameters[index], DbType.String, chunk[index]);
            using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) result.Add(reader.GetString(0));
        }
        return result;
    }

    /// <summary>银行、文本账号、币种与原导入身份匹配，已有账户沿用已维护名称。</summary>
    public static async Task<StoredBankAccount?> FindBankImportAccountAsync(DbTransaction transaction, BankStatementAccount account,
        bool lockRows, CancellationToken token)
    {
        using var command = Command(transaction, """
            SELECT id, name FROM bank_account WHERE bank_name = @bank AND account_no = @account AND currency = @currency
            AND delete_no IS NULL LIMIT 2
            """ + (lockRows ? " FOR UPDATE" : ""));
        Bind(command, "@bank", DbType.String, account.BankName);
        Bind(command, "@account", DbType.String, account.AccountNo);
        Bind(command, "@currency", DbType.String, account.Currency);
        using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        var result = new StoredBankAccount(reader.GetInt64(0), reader.GetString(1));
        if (await reader.ReadAsync(token)) throw new BusinessRuleException("相同银行、账号和币种存在多个账户");
        return result;
    }

    /// <summary>仅在身份未匹配时建户，主键及时间从宿主生成。</summary>
    public static async Task InsertBankImportAccountAsync(DbTransaction transaction, long id, BankStatementAccount account, CancellationToken token)
    {
        using var command = Command(transaction, """
            INSERT INTO bank_account (id, name, account_no, bank_name, branch_name, currency, insert_time, update_time)
            VALUES (@id, @name, @account, @bank, @branch, @currency, @time, @time)
            """);
        Bind(command, "@id", DbType.Int64, id);
        Bind(command, "@name", DbType.String, account.Name);
        Bind(command, "@account", DbType.String, account.AccountNo);
        Bind(command, "@bank", DbType.String, account.BankName);
        Bind(command, "@branch", DbType.String, account.BranchName);
        Bind(command, "@currency", DbType.String, account.Currency);
        Bind(command, "@time", DbType.DateTime, BusinessCalendar.Now);
        await RequireSingleUpdateAsync(command, "导入银行账户", token);
    }

    /// <summary>持久化经校验的银行原始流水，导入来源和指纹只能由文件解析生成。</summary>
    public static async Task InsertBankImportEntryAsync(DbTransaction transaction, long id, StoredBankAccount account,
        BankStatementEntry entry, CancellationToken token)
    {
        using var command = Command(transaction, """
            INSERT INTO bank_transaction
                (id, bank_account_id, bank_account_name, transaction_time, transaction_no, debit_amount, credit_amount,
                 balance, direction, voucher_no, memo, counterparty_account, counterparty_name, counterparty_bank,
                 source_file, source_sheet, source_row, transaction_order, import_fingerprint, insert_time, update_time)
            VALUES (@id, @accountId, @accountName, @transactionTime, @transactionNo, @debit, @credit,
                    @balance, @direction, @voucher, @memo, @otherAccount, @otherName, @otherBank,
                    @file, @sheet, @row, @row, @fingerprint, @time, @time)
            """);
        Bind(command, "@id", DbType.Int64, id);
        Bind(command, "@accountId", DbType.String, account.Id.ToString(CultureInfo.InvariantCulture));
        Bind(command, "@accountName", DbType.String, account.Name);
        Bind(command, "@transactionTime", DbType.DateTime, entry.Time);
        Bind(command, "@transactionNo", DbType.String, entry.TransactionNo);
        Bind(command, "@debit", DbType.Decimal, entry.Debit);
        Bind(command, "@credit", DbType.Decimal, entry.Credit);
        Bind(command, "@balance", DbType.Decimal, entry.Balance);
        Bind(command, "@direction", DbType.Int32, entry.Credit != 0 ? 1 : 2);
        Bind(command, "@voucher", DbType.String, entry.VoucherNo);
        Bind(command, "@memo", DbType.String, entry.Memo);
        Bind(command, "@otherAccount", DbType.String, entry.CounterpartyAccount);
        Bind(command, "@otherName", DbType.String, entry.CounterpartyName);
        Bind(command, "@otherBank", DbType.String, entry.CounterpartyBank);
        Bind(command, "@file", DbType.String, entry.SourceFile);
        Bind(command, "@sheet", DbType.String, entry.SourceSheet);
        Bind(command, "@row", DbType.Int32, entry.SourceRow);
        Bind(command, "@fingerprint", DbType.String, entry.Fingerprint);
        Bind(command, "@time", DbType.DateTime, BusinessCalendar.Now);
        await RequireSingleUpdateAsync(command, "导入银行流水", token);
    }
}
