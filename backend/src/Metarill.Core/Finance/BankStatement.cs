namespace Metarill.Core.Finance;

/// <summary>账户名称和开户机构可变，银行、文本账号及币种构成原导入身份。</summary>
public sealed record BankStatementAccount(string Name, string AccountNo, string BankName, string BranchName, string Currency)
{
    [System.Text.Json.Serialization.JsonIgnore] public (string Bank, string Account, string Currency) Identity => (BankName, AccountNo, Currency);
}

public sealed record BankStatementEntry(BankStatementAccount Account, DateTime Time, string TransactionNo, decimal Debit, decimal Credit,
    decimal Balance, string VoucherNo, string Memo, string CounterpartyAccount, string CounterpartyName, string CounterpartyBank,
    string SourceFile, string SourceSheet, int SourceRow, string Fingerprint)
{
    public decimal OpeningBalance => Balance + Debit - Credit;
}
