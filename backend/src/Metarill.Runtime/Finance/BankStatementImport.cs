using System.Data.Common;
using System.Globalization;
using Metarill.Core.Finance;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Finance;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;

namespace Metarill.Runtime.Finance;

public sealed record BankImportPreview(IReadOnlyList<BankStatementFile> Files, int TotalCount, int NewCount,
    int DuplicateCount, decimal Debit, decimal Credit, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings, bool Imported);

/// <summary>原银行文件预览和确认导入共用解析与去重，写入和余额重算共用商务事务锁。</summary>
public sealed class BankStatementImport(DatabaseSession platform, PlatformContractSettlement settlement, IRuntimeAuthorization authorization,
    ISecurityIdentityAccessor identityAccessor, IIdGenerator ids)
{
    internal const string TransactionPage = "2096805771277705217";
    internal const string AccountPage = "2096805747772825601";

    public Task<BankImportPreview> PreviewAsync(IReadOnlyList<IFormFile> files, CancellationToken token = default)
    {
        RequireImporter();
        return PreviewParsedAsync(BankStatementParser.Parse(files, token), token);
    }

    /// <summary>确认时读取原文件，不能提交客户端预览结果替代原始数据。</summary>
    public Task<BankImportPreview> ImportAsync(IReadOnlyList<IFormFile> files, CancellationToken token = default)
    {
        var actor = RequireImporter();
        var parsed = BankStatementParser.Parse(files, token);
        if (parsed.Errors.Count != 0) return PreviewParsedAsync(parsed, token);

        return platform.InTransactionAsync(async () =>
        {
            var transaction = CurrentTransaction();
            await settlement.BeforeMutationAsync(new(TransactionPage, "bank_transaction", RecordMutationOperation.Import, actor, transaction), token);
            var batch = await DescribeAsync(transaction, parsed, lockRows: true, token);
            var affected = new HashSet<long>();
            foreach (var entry in batch.NewEntries)
            {
                var account = batch.Accounts[entry.Account.Identity];
                if (account is null)
                {
                    // 先前同批可能已用不同文本大小写创建等价身份，仍以库内组合键核验。
                    account = await MySqlPlatformContractLedger.FindBankImportAccountAsync(transaction, entry.Account, true, token);
                    if (account is null)
                    {
                        account = new(ids.NextId(), entry.Account.Name);
                        await MySqlPlatformContractLedger.InsertBankImportAccountAsync(transaction, account.Id, entry.Account, token);
                    }
                    batch.Accounts[entry.Account.Identity] = account;
                }
                await MySqlPlatformContractLedger.InsertBankImportEntryAsync(transaction, ids.NextId(), account, entry, token);
                affected.Add(account.Id);
            }
            foreach (var accountId in affected.Order())
                await PlatformContractSettlement.RecalculateBankAsync(transaction, accountId, token);
            return batch.Preview with { Imported = true };
        }, token);
    }

    /// <summary>可同时向两张原页面新增的真实平台账号才可执行导入操作。</summary>
    private RuntimeActor RequireImporter()
    {
        var identity = identityAccessor.RequireIdentity();
        var actor = identity.Actor;
        if (actor.ProjectId != "1608097412978577409") throw new UnauthorizedAccessException("当前项目不能导入平台银行流水。");
        authorization.RequirePagePermission(TransactionPage, "create");
        authorization.RequirePagePermission(AccountPage, "create");
        // 原导入按钮检查两项明确的新增授权，页面历史全功能标记不能代替它们。
        if (!actor.IsAdministrator && (!identity.Permissions.Contains(TransactionPage + ":is_new") ||
            !identity.Permissions.Contains(AccountPage + ":is_new")))
            throw new UnauthorizedAccessException("需要银行账户和银行流水的新增权限。");
        return actor;
    }

    private Task<BankImportPreview> PreviewParsedAsync(ParsedBankStatements parsed, CancellationToken token) => parsed.Entries.Count == 0
        ? Task.FromResult(Summarize(parsed, 0, []))
        : platform.InReadSnapshotAsync(async () => (await DescribeAsync(CurrentTransaction(), parsed, lockRows: false, token)).Preview, token);

    private DbTransaction CurrentTransaction() => platform.CurrentTransaction ?? throw new InvalidOperationException("银行导入缺少当前事务。");

    private sealed record Batch(BankImportPreview Preview, List<BankStatementEntry> NewEntries,
        Dictionary<(string, string, string), StoredBankAccount?> Accounts);

    /// <summary>文件原收支包含重复记录，新增和重复计数则同时核对库内和本批指纹。</summary>
    private static async Task<Batch> DescribeAsync(DbTransaction transaction, ParsedBankStatements parsed, bool lockRows, CancellationToken token)
    {
        var fingerprints = await MySqlPlatformContractLedger.FindBankFingerprintsAsync(transaction, parsed.Entries.Select(entry => entry.Fingerprint), lockRows, token);
        var fresh = parsed.Entries.Where(entry => fingerprints.Add(entry.Fingerprint)).ToList();
        var freshByAccount = fresh.ToLookup(entry => entry.Account.Identity);
        var accounts = new Dictionary<(string, string, string), StoredBankAccount?>();
        var warnings = new List<string>();
        foreach (var group in parsed.Entries.GroupBy(entry => entry.Account.Identity))
        {
            var source = group.First().Account;
            var account = await MySqlPlatformContractLedger.FindBankImportAccountAsync(transaction, source, lockRows, token);
            accounts.Add(group.Key, account);
            if (warnings.Count == 20) continue;
            var entries = account is null ? [] : await MySqlPlatformContractLedger.ReadBankEntriesAsync(transaction,
                account.Id.ToString(CultureInfo.InvariantCulture), token, lockRows);
            entries.AddRange(freshByAccount[group.Key].Select(entry => new BankLedgerEntry(
                0, entry.Time, entry.Balance, entry.Debit, entry.Credit, entry.SourceRow, entry.SourceFile, entry.SourceRow)));
            BankLedgerEntry? previous = null;
            foreach (var current in PlatformContractSettlement.Chronological(entries))
            {
                if (previous is not null && previous.Balance != PlatformContractSettlement.Opening(current))
                {
                    warnings.Add(source.Name + "：" + current.Time.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) +
                        " 与相邻历史余额不连续，请检查是否缺少流水或有手工修改");
                    if (warnings.Count == 20) break;
                }
                previous = current;
            }
        }
        return new(Summarize(parsed, fresh.Count, warnings), fresh, accounts);
    }

    private static BankImportPreview Summarize(ParsedBankStatements parsed, int fresh, IReadOnlyList<string> warnings) =>
        new(parsed.Files, parsed.Entries.Count, fresh, parsed.Entries.Count - fresh,
            parsed.Files.Sum(file => file.Debit), parsed.Files.Sum(file => file.Credit), parsed.Errors, warnings, false);
}
