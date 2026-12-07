using System.Data.Common;
using System.Runtime.CompilerServices;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Finance;

namespace Metarill.Runtime.Finance;

/// <summary>在原写入事务内汇总回款与付款计划，合同和银行业务共用固定的平台项目行锁。</summary>
public sealed partial class PlatformContractSettlement(DatabaseSession platform, IRuntimeAuthorization authorization) : IRecordMutationGuard, IRecordMutationObserver
{
    private const string ProjectId = "1608097412978577409";
    private const long ProjectKey = 1608097412978577409L;
    private const string Contract = "project_contract";
    private const string Receipt = "project_payment_record";
    private const string Plan = "project_payment_plan";
    private const string BankTransaction = "bank_transaction";
    private const string BankAccount = "bank_account";
    private readonly ConditionalWeakTable<DbTransaction, MutationState> states = new();

    private sealed class MutationState
    {
        public Dictionary<(string Table, long Id), long?> PreviousContracts { get; } = new();
        public Dictionary<long, (long? Previous, long? Current)> BankAccounts { get; } = new();
    }

    public bool RequiresWriteValidation(string tableName) => tableName is Receipt or Plan or BankTransaction or BankAccount;
    public bool CanBufferScalarAppend(string tableName) => !UsesLedgerLock(tableName);
    public bool CanBufferScalarAppend(string pageId, string tableName) => CanBufferScalarAppend(tableName);

    /// <summary>先取得同一平台项目行锁，再锁具体合同、计划或银行流水，事务结束时由数据库释放。</summary>
    public async Task BeforeMutationAsync(RecordMutationPreparation preparation, CancellationToken cancellationToken = default)
    {
        var transaction = preparation.Transaction;
        if (!Owns(preparation.Actor.ProjectId, transaction) || !UsesLedgerLock(preparation.TableName) || states.TryGetValue(transaction, out _)) return;

        await MySqlPlatformContractLedger.LockProjectAsync(transaction, ProjectKey, cancellationToken);
        states.Add(transaction, new MutationState());
    }

    /// <summary>原值用锁定读从持久化记录取得，覆盖省略合同字段和跨合同移动的情形。</summary>
    public async Task BeforeWriteAsync(RecordMutationValidation validation, CancellationToken cancellationToken = default)
    {
        var transaction = validation.Transaction;
        if (!Owns(validation.Actor.ProjectId, transaction) || !RequiresWriteValidation(validation.TableName)) return;

        var state = RequirePrepared(transaction);
        if (validation.TableName == BankTransaction)
        {
            state.BankAccounts.Add(validation.RecordId, await ValidateBankTransactionAsync(validation, cancellationToken));
            return;
        }
        if (validation.TableName == BankAccount)
        {
            await ValidateBankAccountAsync(validation, cancellationToken);
            return;
        }

        if (validation.TableName == Receipt)
            await ValidateBankLinkAsync(validation, cancellationToken);

        var previous = validation.Operation is RecordMutationOperation.Update or RecordMutationOperation.Delete
            ? await MySqlPlatformContractLedger.ReadContractAsync(transaction, validation.TableName, validation.RecordId, cancellationToken)
            : null;
        state.PreviousContracts.Add((validation.TableName, validation.RecordId), previous);
    }

    /// <summary>在写入和通知之间取得实际归属，在提交前一起更新旧合同和新合同的合计。</summary>
    public async Task BeforeCommitAsync(RecordMutationContext context, CancellationToken cancellationToken = default)
    {
        var transaction = context.Transaction;
        if (!Owns(context.ProjectId, transaction) || !RequiresWriteValidation(context.TableName)) return;

        var state = RequirePrepared(transaction);
        if (context.TableName == BankAccount)
        {
            if (!context.IsDelete) await RecalculateBankAsync(transaction, context.RecordId, cancellationToken);
            return;
        }
        if (context.TableName == BankTransaction)
        {
            if (!state.BankAccounts.Remove(context.RecordId, out var accounts))
                throw new InvalidOperationException("银行流水缺少写入前的账户归属。");
            foreach (var accountId in new[] { accounts.Previous, accounts.Current }.OfType<long>().Distinct().Order())
                await RecalculateBankAsync(transaction, accountId, cancellationToken);
            return;
        }
        if (!state.PreviousContracts.Remove((context.TableName, context.RecordId), out var previous))
            throw new InvalidOperationException("商务结算缺少写入前的合同归属。");

        var current = context.IsDelete ? null : await MySqlPlatformContractLedger.ReadContractAsync(transaction, context.TableName, context.RecordId, cancellationToken);
        foreach (var contractId in new[] { previous, current }.OfType<long>().Distinct().Order())
            await RecalculateAsync(transaction, contractId, cancellationToken);
    }

    private bool Owns(string projectId, DbTransaction transaction) =>
        projectId == ProjectId && ReferenceEquals(platform.CurrentTransaction, transaction);

    private static bool UsesLedgerLock(string tableName) => tableName is Contract or Receipt or Plan or BankTransaction or BankAccount;

    private MutationState RequirePrepared(DbTransaction transaction) => states.TryGetValue(transaction, out var state)
        ? state : throw new InvalidOperationException("商务结算必须先取得项目行锁。");

    /// <summary>只更新原有派生列，已取消的计划不消耗额度。</summary>
    private static async Task RecalculateAsync(DbTransaction transaction, long contractId, CancellationToken token)
    {
        var remaining = await MySqlPlatformContractLedger.ReadReceiptTotalAsync(transaction, contractId, token);
        await MySqlPlatformContractLedger.UpdateContractAsync(transaction, contractId, remaining, token);
        var plans = await MySqlPlatformContractLedger.ReadPlansAsync(transaction, contractId, token);
        foreach (var plan in plans)
        {
            var (allocated, status) = Allocate(remaining, plan.Amount, plan.Status);
            remaining -= allocated;
            if (plan.Received == allocated && plan.Status == status) continue;

            await MySqlPlatformContractLedger.UpdatePlanAsync(transaction, plan.Id, allocated, status, token);
        }
    }

    /// <summary>已取消的计划保留原状态且不消耗额度，正金额足额到账才标记已付。</summary>
    private static (decimal Amount, int Status) Allocate(decimal remaining, decimal amount, int? status)
    {
        if (status == 5) return (0, 5);
        var received = Math.Min(Math.Max(remaining, 0), amount);
        return (received, amount > 0 && received >= amount ? 3 : 2);
    }
}
