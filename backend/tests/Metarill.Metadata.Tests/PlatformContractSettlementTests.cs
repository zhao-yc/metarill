using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using MySqlConnector;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed class PlatformContractSettlementTests
{
    private const string Receipt = "project_payment_record";
    private const string Plan = "project_payment_plan";
    private const long Id = 9007199254740993L, Old = Id + 1, New = Id + 2;
    private static readonly RuntimeActor Actor = new(1, "商务", false, "1608097412978577409", "2");
    private static readonly IReadOnlyDictionary<string, object?> NoFields = new Dictionary<string, object?>();

    [Fact]
    public async Task MovingReceiptSettlesBothContractsAndPreservesCancelledPlans()
    {
        using var fixture = new Fixture();
        fixture.ExpectProjectLock();
        fixture.ExpectReference(Receipt, Old.ToString());
        // 模拟真正收到的持久化版本，省略字段不影响归属重算。
        fixture.ExpectReference(Receipt, New.ToString());
        fixture.ExpectTotals(Old, 50m, 100m, [DBNull.Value, 25m, 25m]);
        fixture.ExpectPlans(Old, [11L, 25m, 5m, 5], [9L, 30m, 0m, 2], [8L, 40m, 0m, DBNull.Value], [7L, DBNull.Value, 0m, 2]);
        fixture.ExpectPlanUpdate(11, 0m, 5);
        fixture.ExpectPlanUpdate(9, 30m, 3);
        fixture.ExpectPlanUpdate(8, 20m, 2);
        fixture.ExpectTotals(New, 120m, 120m, [120m]);
        fixture.ExpectPlans(New);

        await fixture.Session.InTransactionAsync(async () =>
        {
            await fixture.PrepareAsync("bank_transaction", RecordMutationOperation.Update);
            await fixture.PrepareAsync(Receipt, RecordMutationOperation.Update);
            await fixture.ValidateAsync(Receipt, RecordMutationOperation.Update);
            await fixture.NotifyAsync(Receipt);
            return true;
        });

        fixture.Verify(commits: 1, rollbacks: 0);
    }

    [Fact]
    public async Task RemovingPlanRollsBackIfDerivedWriteFails()
    {
        using var fixture = new Fixture();
        fixture.ExpectProjectLock();
        fixture.ExpectReference(Plan, Old);
        fixture.ExpectTotals(Old, 25m, DBNull.Value, [25m]);
        fixture.ExpectPlans(Old, [5L, 25m, 0m, 2]);
        fixture.ExpectPlanUpdate(5, 25m, 3, affected: 0);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Session.InTransactionAsync(async () =>
        {
            await fixture.PrepareAsync(Plan, RecordMutationOperation.Delete);
            await fixture.ValidateAsync(Plan, RecordMutationOperation.Delete);
            await fixture.NotifyAsync(Plan, delete: true);
            return true;
        }));

        Assert.Contains("付款计划结算更新失败", error.Message);
        fixture.Verify(commits: 0, rollbacks: 1);
    }

    [Fact]
    public async Task CreateAndCopyReadOnlyTheirPostWriteContractsAndUnknownProjectDoesNotUseLedger()
    {
        using var fixture = new Fixture();
        fixture.ExpectProjectLock();
        fixture.ExpectReference(Receipt, DBNull.Value);
        fixture.ExpectReference(Plan, "");

        await fixture.Session.InTransactionAsync(async () =>
        {
            await fixture.PrepareAsync(Receipt, RecordMutationOperation.Import, Actor with { ProjectId = "14" });
            await fixture.PrepareAsync("project_customer", RecordMutationOperation.Update);
            await fixture.PrepareAsync(Receipt, RecordMutationOperation.Import);
            await fixture.ValidateAsync(Receipt, RecordMutationOperation.Create);
            await fixture.NotifyAsync(Receipt);
            await fixture.PrepareAsync(Plan, RecordMutationOperation.Copy);
            await fixture.ValidateAsync(Plan, RecordMutationOperation.Copy);
            await fixture.NotifyAsync(Plan);
            return true;
        });

        fixture.Verify(commits: 1, rollbacks: 0);
    }

    /// <summary>脚本化数据库验证 SQL、完整 ID、锁定读、写入顺序和事务归属，不连接实库。</summary>
    private sealed class Fixture : IDatabaseProvider, IDisposable
    {
        private readonly Queue<Func<DbCommand, object>> steps = new();
        private readonly Metarill.Runtime.Finance.PlatformContractSettlement business;
        private int commits, rollbacks;
        public DatabaseSession Session { get; }

        public Fixture()
        {
            Session = new(new() { Provider = "mysql", ExpectedDatabase = "offline", ConnectionString = "Database=offline" }, null, this);
            business = new(Session);
        }

        public Task PrepareAsync(string table, RecordMutationOperation operation, RuntimeActor? actor = null) =>
            business.BeforeMutationAsync(new("10", table, operation, actor ?? Actor, Session.CurrentTransaction!));

        public Task ValidateAsync(string table, RecordMutationOperation operation) =>
            business.BeforeWriteAsync(new("10", table, operation, Id, Actor, NoFields, NoFields, new HashSet<string>(), Session.CurrentTransaction!));

        public Task NotifyAsync(string table, bool delete = false) =>
            business.BeforeCommitAsync(new("10", table, Id, Actor.ProjectId, NoFields, delete, Session.CurrentTransaction!));

        public void ExpectProjectLock() => Expect("FROM yz_project WHERE", long.Parse(Actor.ProjectId), ("@id", long.Parse(Actor.ProjectId)));

        public void ExpectReference(string table, object value) => Expect($"SELECT project_contract_id FROM {table}", value, ("@id", Id));

        public void ExpectTotals(long contract, decimal total, object previous, object[] amounts)
        {
            Expect("SELECT payment_amount FROM project_payment_record", Rows([typeof(decimal)], amounts.Select(amount => new[] { amount }).ToArray()), ("@contract", contract.ToString()));
            Expect("SELECT received_amount FROM project_contract", previous, ("@id", contract));
            if (!Equals(total, previous)) Expect("UPDATE project_contract SET received_amount", 1, ("@id", contract), ("@amount", total));
        }

        public void ExpectPlans(long contract, params object[][] rows) => Expect("ORDER BY sort_no IS NULL, sort_no, planned_pay_date IS NULL, planned_pay_date, CAST(id AS CHAR) DESC",
            Rows([typeof(long), typeof(decimal), typeof(decimal), typeof(int)], rows), ("@contract", contract.ToString()));

        public void ExpectPlanUpdate(long id, decimal amount, int status, int affected = 1) =>
            Expect("UPDATE project_payment_plan SET received_amount", affected, ("@id", id), ("@amount", amount), ("@status", status));

        private void Expect(string sql, object result, params (string Name, object Value)[] parameters) => steps.Enqueue(command =>
        {
            Assert.Contains(sql, command.CommandText);
            Assert.Contains("delete_no IS NULL", command.CommandText);
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)) Assert.EndsWith("FOR UPDATE", command.CommandText);
            Assert.Equal(parameters.Length, command.Parameters.Count);
            foreach (var (name, value) in parameters) Assert.Equal(value, command.Parameters[name].Value);
            return result;
        });

        private object Execute(DbCommand command)
        {
            Assert.NotNull(Session.CurrentTransaction);
            Assert.Same(Session.CurrentTransaction, command.Transaction);
            Assert.True(steps.TryDequeue(out var step), command.CommandText);
            return step(command);
        }

        public void Verify(int commits, int rollbacks)
        {
            Assert.Empty(steps);
            Assert.Equal(commits, this.commits);
            Assert.Equal(rollbacks, this.rollbacks);
        }

        private static DataTableReader Rows(Type[] types, params object[][] rows)
        {
            var table = new DataTable();
            foreach (var type in types) table.Columns.Add(null, type);
            foreach (var row in rows) table.Rows.Add(row);
            return table.CreateDataReader();
        }

        public string Name => "mysql";
        public DatabaseCapabilities Capabilities => new("mysql", true, false);
        public void Validate(DatabaseOptions options) { }
        public string QuoteIdentifier(string name) => throw new NotSupportedException();
        public string ParameterPlaceholder(string name) => throw new NotSupportedException();
        public IFreeSql CreateOrm(DatabaseOptions options) => throw new NotSupportedException();
        public DbConnection CreateConnection(DatabaseOptions options) => new Connection(this);
        public void Dispose() => Session.Dispose();

        private sealed class Connection(Fixture fixture) : DbConnection
        {
            [AllowNull] public override string ConnectionString { get; set; } = "";
            public override string Database => "offline";
            public override string DataSource => "offline";
            public override string ServerVersion => "8.4";
            public override ConnectionState State => ConnectionState.Open;
            public override void Open() { }
            public override void Close() { }
            public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
            protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new Transaction(this, fixture);
            protected override DbCommand CreateDbCommand() => new Command(this, fixture);
        }

        private sealed class Transaction(DbConnection connection, Fixture fixture) : DbTransaction
        {
            public override IsolationLevel IsolationLevel => IsolationLevel.RepeatableRead;
            protected override DbConnection DbConnection => connection;
            public override void Commit() => fixture.commits++;
            public override void Rollback() => fixture.rollbacks++;
        }

        private sealed class Command(DbConnection connection, Fixture fixture) : DbCommand
        {
            private readonly MySqlCommand parameters = new();
            [AllowNull] public override string CommandText { get; set; } = "";
            public override int CommandTimeout { get; set; }
            public override CommandType CommandType { get; set; }
            public override bool DesignTimeVisible { get; set; }
            public override UpdateRowSource UpdatedRowSource { get; set; }
            protected override DbConnection? DbConnection { get; set; } = connection;
            protected override DbTransaction? DbTransaction { get; set; }
            protected override DbParameterCollection DbParameterCollection => parameters.Parameters;
            protected override DbParameter CreateDbParameter() => new MySqlParameter();
            public override void Cancel() { }
            public override void Prepare() { }
            public override object ExecuteScalar() => fixture.Execute(this);
            public override int ExecuteNonQuery() => (int)fixture.Execute(this);
            protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => (DbDataReader)fixture.Execute(this);
        }
    }
}
