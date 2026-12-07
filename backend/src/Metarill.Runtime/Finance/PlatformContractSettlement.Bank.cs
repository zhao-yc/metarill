using System.Data.Common;
using System.Globalization;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Data.Finance;

namespace Metarill.Runtime.Finance;

public sealed partial class PlatformContractSettlement
{
    private const string BankQueryPage = "2096805771277705217";

    /// <summary>从锁下真实旧值判断权限，从合并后的请求判断新额度，未提交与主动清空保持原语义。</summary>
    private async Task ValidateBankLinkAsync(RecordMutationValidation validation, CancellationToken token)
    {
        var existing = HasOriginal(validation) ? Field(validation.OriginalScopeValues, "bank_transaction_id") as string : null;
        var deleting = validation.Operation == RecordMutationOperation.Delete;
        var reference = deleting ? null : (Field(validation.ScopeValues, "bank_transaction_id") as string)?.Trim();
        if (!string.IsNullOrWhiteSpace(existing) || !string.IsNullOrEmpty(reference))
        {
            // 页面归属来自真实认证，新旧流水均使用原流水查询动作。
            if (authorization.RequireActor() != validation.Actor) throw new UnauthorizedAccessException("回款身份与当前登录不一致。");
            authorization.RequirePagePermission(BankQueryPage, "list");
        }
        if (deleting) return;

        string? label = reference;
        if (!string.IsNullOrEmpty(reference))
        {
            var bankId = ParseId(reference, "银行流水不存在或已删除");
            var income = await MySqlPlatformContractLedger.ReadBankIncomeAsync(validation.Transaction, bankId, token)
                ?? throw new BusinessRuleException("银行流水不存在或已删除");
            var available = RequireIncome(income.Direction, income.Credit);
            if (Field(validation.ScopeValues, "payment_amount") is not decimal amount || amount <= 0)
                throw new BusinessRuleException("关联流水的回款金额必须大于零");
            if (decimal.Round(amount, 2) != amount) throw new BusinessRuleException("回款金额最多保留两位小数");
            var linked = await MySqlPlatformContractLedger.SumBankReceiptsAsync(validation.Transaction,
                Reference(bankId), validation.RecordId, token);
            if (linked.Amount + amount > available) throw new BusinessRuleException("累计回款金额不能超过该笔流水的贷方收入");
            reference = Reference(bankId);
            label = income.TransactionNo;
        }
        SetChanged(validation, "bank_transaction_id", reference);
        SetChanged(validation, "bank_transaction_transaction_no", label);
    }

    /// <summary>人工编辑保留导入来源，按新收支计算方向；删除和改金额都保护已关联回款。</summary>
    private static async Task<(long? Previous, long? Current)> ValidateBankTransactionAsync(RecordMutationValidation validation, CancellationToken token)
    {
        var transaction = validation.Transaction;
        var previous = HasOriginal(validation) ? ReadAccountId(validation.OriginalScopeValues) : null;
        if (validation.Operation == RecordMutationOperation.Delete)
        {
            var linked = await MySqlPlatformContractLedger.SumBankReceiptsAsync(transaction, Reference(validation.RecordId), null, token);
            if (linked.Count > 0) throw new BusinessRuleException("流水已关联回款，请先调整或解除关联后再删除");
            await MySqlPlatformContractLedger.ReleaseBankFingerprintAsync(transaction, validation.RecordId, token);
            return (previous, null);
        }

        var current = ReadAccountId(validation.ScopeValues) ?? throw new BusinessRuleException("银行账户不能为空");
        var name = await MySqlPlatformContractLedger.ReadBankAccountNameAsync(transaction, current, token)
            ?? throw new BusinessRuleException("银行账户不存在");
        if (Field(validation.ScopeValues, "transaction_time") is not DateTime) throw new BusinessRuleException("交易时间不能为空");
        var debit = Money(Field(validation.ScopeValues, "debit_amount") as decimal? ?? 0);
        var credit = Money(Field(validation.ScopeValues, "credit_amount") as decimal? ?? 0);
        _ = Field(validation.ScopeValues, "balance") is decimal balance ? Money(balance) : throw new BusinessRuleException("余额或累计金额不能为空");
        if ((debit == 0) == (credit == 0)) throw new BusinessRuleException("借方支出和贷方收入必须有且只有一项非零");
        var direction = credit == 0 ? 2 : 1;
        if (HasOriginal(validation))
        {
            var linked = await MySqlPlatformContractLedger.SumBankReceiptsAsync(transaction, Reference(validation.RecordId), null, token);
            if (linked.Count > 0 && linked.Amount > RequireIncome(direction, credit))
                throw new BusinessRuleException("流水收入不能低于已关联回款合计，请先调整或解除关联");
        }

        SetChanged(validation, "bank_account_id", Reference(current));
        SetChanged(validation, "bank_account_name", name);
        SetChanged(validation, "debit_amount", debit);
        SetChanged(validation, "credit_amount", credit);
        SetChanged(validation, "direction", direction);
        foreach (var field in new[] { "import_fingerprint", "source_file", "source_sheet", "source_row", "transaction_order" })
            SetChanged(validation, field, HasOriginal(validation) ? Field(validation.OriginalScopeValues, field) : null);
        return (previous, current);
    }

    /// <summary>银行账号保持文本和前导零，最新余额与时间以实际流水重算。</summary>
    private static async Task ValidateBankAccountAsync(RecordMutationValidation validation, CancellationToken token)
    {
        if (validation.Operation == RecordMutationOperation.Delete)
        {
            var entries = await MySqlPlatformContractLedger.ReadBankEntriesAsync(validation.Transaction, Reference(validation.RecordId), token);
            if (entries.Count > 0) throw new BusinessRuleException("账户下存在流水，不能删除");
            return;
        }

        var name = RequiredText(validation.ScopeValues, "name", "账户名称");
        var bank = RequiredText(validation.ScopeValues, "bank_name", "银行");
        var account = RequiredText(validation.ScopeValues, "account_no", "账号");
        var currency = RequiredText(validation.ScopeValues, "currency", "币种");
        if (await MySqlPlatformContractLedger.HasDuplicateAccountAsync(validation.Transaction, bank, account, currency, validation.RecordId, token))
            throw new BusinessRuleException("相同银行、账号和币种的账户已存在");
        SetChanged(validation, "name", name);
        SetChanged(validation, "bank_name", bank);
        SetChanged(validation, "account_no", account);
        SetChanged(validation, "currency", currency);
        foreach (var field in new[] { "latest_balance", "latest_transaction_time" })
            SetChanged(validation, field, HasOriginal(validation) ? Field(validation.OriginalScopeValues, field) : null);
    }

    /// <summary>按实际交易时间及同秒余额链重排，末笔用原始余额，不补写断点。</summary>
    internal static async Task RecalculateBankAsync(DbTransaction transaction, long accountId, CancellationToken token)
    {
        var entries = await MySqlPlatformContractLedger.ReadBankEntriesAsync(transaction, Reference(accountId), token);
        BankLedgerEntry? last = null;
        var order = 0;
        foreach (var entry in Chronological(entries))
        {
            if (last?.Time != entry.Time) order = 0;
            if (entry.Order != order) await MySqlPlatformContractLedger.UpdateBankOrderAsync(transaction, entry.Id, order, token);
            order++;
            last = entry;
        }
        await MySqlPlatformContractLedger.WriteLatestBankBalanceAsync(transaction, accountId, last, token);
    }

    /// <summary>预览历史连续性和提交后重算共用原时间与同秒余额链排序。</summary>
    internal static IEnumerable<BankLedgerEntry> Chronological(IEnumerable<BankLedgerEntry> entries)
    {
        BankLedgerEntry? last = null;
        foreach (var group in entries.OrderBy(entry => entry.Time)
            .ThenBy(entry => entry.Order is null).ThenBy(entry => entry.Order)
            .ThenBy(entry => entry.File is null).ThenBy(entry => entry.File, StringComparer.Ordinal)
            .ThenBy(entry => entry.Row is null).ThenBy(entry => entry.Row).ThenBy(entry => entry.Id == 0).ThenBy(entry => Reference(entry.Id), StringComparer.Ordinal)
            .GroupBy(entry => entry.Time))
        {
            var pending = group.ToList();
            while (pending.Count > 0)
            {
                var expected = last?.Balance;
                var next = expected is null ? null : pending.Find(entry => Opening(entry) == expected);
                next ??= pending.Find(entry => pending.All(other => ReferenceEquals(other, entry) || other.Balance != Opening(entry))) ?? pending[0];
                last = next;
                pending.Remove(next);
                yield return next;
            }
        }
    }

    internal static decimal Opening(BankLedgerEntry entry) => entry.Balance + entry.Debit - entry.Credit;

    private static decimal RequireIncome(int? direction, decimal? credit) => direction == 1 && credit is > 0
        ? credit.Value : throw new BusinessRuleException("回款只能关联收入流水，请先调整或解除关联");

    private static decimal Money(decimal value) => decimal.Round(value, 2) == value && Math.Abs(value) <= 9999999999999999.99m
        ? value : throw new BusinessRuleException("金额格式错误或超出 decimal(18,2) 精度");

    private static bool HasOriginal(RecordMutationValidation validation) => validation.Operation is RecordMutationOperation.Update or RecordMutationOperation.Delete;
    private static string Reference(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static long ParseId(string value, string message) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
        ? id : throw new BusinessRuleException(message);

    private static long? ReadAccountId(IReadOnlyDictionary<string, object?> values) => Field(values, "bank_account_id") is string id && !string.IsNullOrWhiteSpace(id)
        ? ParseId(id.Trim(), "银行账户不存在") : null;

    private static string RequiredText(IReadOnlyDictionary<string, object?> values, string field, string label) => Field(values, field) is string text && !string.IsNullOrWhiteSpace(text)
        ? text.Trim() : throw new BusinessRuleException($"{label}不能为空");

    private static object? Field(IReadOnlyDictionary<string, object?> values, string field) => values.TryGetValue(field, out var value)
        ? value : throw new InvalidOperationException($"商务写入缺少已编译字段 {field}。");

    private static void SetChanged(RecordMutationValidation validation, string field, object? value)
    {
        if (Equals(Field(validation.ScopeValues, field), value)) return;
        var set = validation.SetDerivedValue ?? throw new InvalidOperationException("商务写入缺少已编译的派生列更新入口。");
        set(field, value);
    }
}
