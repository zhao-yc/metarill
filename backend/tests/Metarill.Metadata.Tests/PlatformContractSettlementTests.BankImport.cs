using System.Data.Common;
using Metarill.Core.Finance;
using Metarill.Core.Security;
using Metarill.Runtime.Finance;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class PlatformContractSettlementTests
{
    private static readonly string AccountPage = "2096805747772825601", TransactionPage = "2096805771277705217";

    [Fact]
    public async Task PreviewReadsSnapshotAndCountsOldAndSameBatchDuplicates()
    {
        using var fixture = new Fixture();
        var file = BankImportSample.Create("正常.xlsx");
        var entries = BankStatementParser.Parse([file]).Entries;
        fixture.ExpectImportFingerprints(entries, locked: false, entries[0].Fingerprint);
        fixture.ExpectImportAccount(locked: false, Old);
        fixture.ExpectImportHistory(Old, locked: false, EntryRow(Id, entries[0], 0));
        var report = await fixture.Importer.PreviewAsync([file, BankImportSample.Create("重名不同.xlsx", reverse: true)]);

        Assert.False(report.Imported);
        Assert.Equal((6, 2, 4), (report.TotalCount, report.NewCount, report.DuplicateCount));
        Assert.Equal((14m, 7.04m), (report.Debit, report.Credit));
        Assert.Empty(report.Warnings);
        Assert.Empty(report.Errors);
        Assert.Equal(new[] { (TransactionPage, "create"), (AccountPage, "create") }, fixture.PagePermissions);
        fixture.Verify(commits: 1, rollbacks: 0);
    }

    [Fact]
    public async Task InvalidFileAmongValidOnesNeverEntersWriterAndStillReportsDuplicates()
    {
        using var fixture = new Fixture();
        var file = BankImportSample.Create("正常.xlsx");
        var entries = BankStatementParser.Parse([file]).Entries;
        fixture.ExpectImportFingerprints(entries, locked: false, entries[0].Fingerprint);
        fixture.ExpectImportAccount(locked: false, Old);
        fixture.ExpectImportHistory(Old, locked: false, EntryRow(Id, entries[0], 0));
        var report = await fixture.Importer.ImportAsync([file, BankImportSample.Create("断点.xlsx", lastBalance: "811.93")]);

        Assert.False(report.Imported);
        Assert.Equal((3, 2, 1), (report.TotalCount, report.NewCount, report.DuplicateCount));
        Assert.Equal(2, report.Files.Count);
        Assert.Contains(report.Errors, error => error.Contains("第 11 行", StringComparison.Ordinal));
        fixture.Verify(commits: 1, rollbacks: 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmCreatesMissingAccountOnceAndRollsBackWholeBatchOnFailedInsert(bool failLast)
    {
        using var fixture = new Fixture();
        var file = BankImportSample.Create("新账户.xlsx");
        var entries = BankStatementParser.Parse([file]).Entries;
        fixture.ExpectProjectLock();
        fixture.ExpectImportFingerprints(entries, locked: true);
        fixture.ExpectImportAccount(locked: true, null);
        fixture.ExpectImportAccount(locked: true, null);
        fixture.ExpectImportAccountInsert(Id);
        fixture.ExpectImportEntryInsert(Id + 1, Id, entries[0]);
        fixture.ExpectImportEntryInsert(Id + 2, Id, entries[1]);
        fixture.ExpectImportEntryInsert(Id + 3, Id, entries[2], failLast ? 0 : 1);
        if (failLast)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Importer.ImportAsync([file]));
            fixture.Verify(commits: 0, rollbacks: 1);
            return;
        }

        fixture.ExpectImportHistory(Id, locked: true, EntryRow(Id + 1, entries[0], 9), EntryRow(Id + 2, entries[1], 10), EntryRow(Id + 3, entries[2], 11));
        fixture.ExpectOrder(Id + 1, 0);
        fixture.ExpectOrder(Id + 2, 0);
        fixture.ExpectOrder(Id + 3, 1);
        fixture.ExpectLatest(Id, 810.93m, entries[2].Time);
        var report = await fixture.Importer.ImportAsync([file]);
        Assert.True(report.Imported);
        Assert.Equal((3, 3, 0), (report.TotalCount, report.NewCount, report.DuplicateCount));
        fixture.Verify(commits: 1, rollbacks: 0);
    }

    [Fact]
    public async Task ConfirmRechecksOldFingerprintsAndRequiresBothOriginalActions()
    {
        using var denied = new Fixture { DeniesPage = page => page == AccountPage };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => denied.Importer.ImportAsync([BankImportSample.Create("不可写.xlsx")]));
        Assert.Equal(new[] { (TransactionPage, "create"), (AccountPage, "create") }, denied.PagePermissions);
        denied.Verify(commits: 0, rollbacks: 0);

        using var allOnly = new Fixture { BankActions = new HashSet<string> { TransactionPage + ":is_all", AccountPage + ":is_all" } };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => allOnly.Importer.ImportAsync([BankImportSample.Create("仅全功能.xlsx")]));
        allOnly.Verify(commits: 0, rollbacks: 0);

        using var fixture = new Fixture();
        var file = BankImportSample.Create("以前已导入.xlsx", reverse: true);
        var entries = BankStatementParser.Parse([file]).Entries;
        fixture.ExpectProjectLock();
        fixture.ExpectImportFingerprints(entries, locked: true, entries.Select(entry => entry.Fingerprint).ToArray());
        fixture.ExpectImportAccount(locked: true, Old);
        fixture.ExpectImportHistory(Old, locked: true, EntryRow(Id + 1, entries[0], 0), EntryRow(Id + 2, entries[1], 0), EntryRow(Id + 3, entries[2], 1));
        var report = await fixture.Importer.ImportAsync([file]);
        Assert.True(report.Imported);
        Assert.Equal((3, 0, 3), (report.TotalCount, report.NewCount, report.DuplicateCount));
        fixture.Verify(commits: 1, rollbacks: 0);
    }

    private static object[] EntryRow(long id, BankStatementEntry entry, int order) =>
        [id, entry.Time, entry.Balance, entry.Debit, entry.Credit, order, entry.SourceFile, entry.SourceRow];

    private sealed partial class Fixture : ISecurityIdentityAccessor
    {
        public BankStatementImport Importer => new(Session, business, this, this, new ConsecutiveIds());
        public IReadOnlySet<string> BankActions { get; init; } = new HashSet<string> { TransactionPage + ":is_new", AccountPage + ":is_new" };

        public AuthenticatedIdentity RequireIdentity() => new(Actor, BankActions, 1, null);

        public void ExpectImportFingerprints(IReadOnlyList<BankStatementEntry> entries, bool locked, params string[] found) =>
            ExpectImport("SELECT import_fingerprint", locked, command =>
            {
                Assert.Equal(entries.Count, command.Parameters.Count);
                for (var index = 0; index < entries.Count; index++)
                    Assert.Equal(entries[index].Fingerprint, command.Parameters["@fingerprint" + index].Value);
                return Rows([typeof(string)], found.Select(value => new object[] { value }).ToArray());
            });

        public void ExpectImportAccount(bool locked, long? accountId) => ExpectImport("SELECT id, name FROM bank_account", locked, command =>
        {
            Assert.Equal("00123456", command.Parameters["@account"].Value);
            Assert.Equal("中国民生银行", command.Parameters["@bank"].Value);
            return accountId is long id ? Rows([typeof(long), typeof(string)], [id, "原维护的名称"]) : Rows([typeof(long), typeof(string)]);
        });

        public void ExpectImportHistory(long id, bool locked, params object[][] rows) => ExpectImport("WHERE bank_account_id = @account", locked, command =>
        {
            Assert.Equal(id.ToString(), command.Parameters["@account"].Value);
            return Rows([typeof(long), typeof(DateTime), typeof(decimal), typeof(decimal), typeof(decimal), typeof(int), typeof(string), typeof(int)], rows);
        });

        public void ExpectImportAccountInsert(long id) => ExpectImport("INSERT INTO bank_account", null, command =>
        {
            Assert.Equal(id, command.Parameters["@id"].Value);
            Assert.Equal("00123456", command.Parameters["@account"].Value);
            Assert.Equal("中国民生银行测试支行", command.Parameters["@branch"].Value);
            return 1;
        });

        public void ExpectImportEntryInsert(long id, long accountId, BankStatementEntry entry, int affected = 1) =>
            ExpectImport("INSERT INTO bank_transaction", null, command =>
            {
                Assert.Equal(id, command.Parameters["@id"].Value);
                Assert.Equal(accountId.ToString(), command.Parameters["@accountId"].Value);
                Assert.Equal(entry.Fingerprint, command.Parameters["@fingerprint"].Value);
                Assert.Equal(entry.SourceRow, command.Parameters["@row"].Value);
                Assert.Equal(entry.TransactionNo, command.Parameters["@transactionNo"].Value);
                Assert.Equal(entry.Balance, command.Parameters["@balance"].Value);
                return affected;
            });

        private void ExpectImport(string sql, bool? locked, Func<DbCommand, object> result) => steps.Enqueue(command =>
        {
            Assert.Contains(sql, command.CommandText);
            if (locked is bool l)
            {
                Assert.Contains("delete_no IS NULL", command.CommandText);
                Assert.Equal(l, command.CommandText.EndsWith("FOR UPDATE", StringComparison.Ordinal));
                Assert.Equal(l, Session.HasWriteTransaction);
            }
            else Assert.True(Session.HasWriteTransaction);
            return result(command);
        });
    }

    private sealed class ConsecutiveIds : IIdGenerator
    {
        private long next = Id;
        public long NextId() => next++;
    }
}
