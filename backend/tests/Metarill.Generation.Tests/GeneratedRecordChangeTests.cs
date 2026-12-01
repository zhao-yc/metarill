using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>实际编译生成工程，走 generated DI 和 Service 正常入口验证事务订阅。</summary>
public sealed class GeneratedRecordChangeTests(GeneratedMutationGuardFixture fixture) : IClassFixture<GeneratedMutationGuardFixture>
{
    private static readonly RecordMutationOperation[] All =
        [RecordMutationOperation.Create, RecordMutationOperation.Update, RecordMutationOperation.Delete];

    [Theory]
    [InlineData(RecordMutationOperation.Create, RecordMutationOperation.Create)]
    [InlineData(RecordMutationOperation.Update, RecordMutationOperation.Update)]
    [InlineData(RecordMutationOperation.Copy, RecordMutationOperation.Create)]
    [InlineData(RecordMutationOperation.Delete, RecordMutationOperation.Delete)]
    public async Task Generated_service_dispatches_a_persisted_change_with_isolated_snapshots(
        RecordMutationOperation requestOperation, RecordMutationOperation eventOperation)
    {
        using var run = fixture.Run();
        byte[] seed = [7, 8];
        run.SeedRow = row =>
        {
            Set(row, "Payload", seed);
            Set(row, "TransientTags", new List<string> { "读取临时值" });
        };
        run.SeedMutationResult = row =>
        {
            Set(row, "Remark", "数据库回读");
            Set(row, "TransientTags", new List<string> { "回读临时值" });
        };
        var changes = new List<object>();
        object? actualService = null;
        async Task First(object service, object change)
        {
            Assert.Same(actualService, service);
            Assert.NotNull(run.Session.CurrentTransaction);
            var transaction = run.Session.CurrentTransaction;
            await Task.Yield();
            Assert.Same(transaction, run.Session.CurrentTransaction);
            Assert.Contains(run.Trace, entry => entry.StartsWith("write:", StringComparison.Ordinal));
            Assert.DoesNotContain("commit", run.Trace);
            Assert.Equal(eventOperation, Value(change, "Operation"));
            Assert.Equal("101", Value(change, "PageId"));
            Assert.Equal(run.Actor, Value(change, "Actor"));
            var before = Value(change, "Before");
            var after = Value(change, "After");
            if (eventOperation == RecordMutationOperation.Create) Assert.Null(before);
            else
            {
                Assert.Equal("原名称", Value(before!, "Name"));
                Assert.Empty(Assert.IsType<List<string>>(Value(before!, "TransientTags")));
                ((byte[])Value(before!, "Payload")!)[0] = 6;
                Assert.Equal(seed, Assert.IsType<byte[]>(Value(Value(change, "Before")!, "Payload")));
            }
            if (eventOperation == RecordMutationOperation.Delete) Assert.Null(after);
            else
            {
                Assert.Equal(Value(change, "RecordId"), Value(after!, "Id"));
                Assert.Equal("数据库回读", Value(after!, "Remark"));
                Assert.Empty(Assert.IsType<List<string>>(Value(after!, "TransientTags")));
                Set(after!, "Remark", "只修改了订阅副本");
            }
            var written = Assert.IsAssignableFrom<IReadOnlySet<string>>(Value(change, "UpdatedFields"));
            Assert.True(written.SetEquals(eventOperation == RecordMutationOperation.Update ? ["name", "yz_admin_type_id"] : []));
            changes.Add(change);
        }

        Task Second(object change)
        {
            Assert.Same(Assert.Single(changes), change);
            if (eventOperation != RecordMutationOperation.Delete)
                Assert.Equal("数据库回读", Value(Value(change, "After")!, "Remark"));
            changes.Add(change);
            return Task.CompletedTask;
        }

        using var host = run.ChangeHost(First, Second, All);
        host.GetRequiredService<RecordChangeRegistry>();
        using var scope = host.CreateScope();
        actualService = run.ChangeService(scope.ServiceProvider);
        await run.Invoke(actualService, requestOperation,
            run.Request(requestOperation, "{\"id\":1,\"name\":\"新名称\",\"yzAdminTypeId\":null}"));
        Assert.Equal(2, changes.Count);
        Assert.Equal(eventOperation == RecordMutationOperation.Delete ? 0 : 1,
            run.Trace.Count(entry => entry == "read:PersistedChange"));
        Assert.Equal("commit", run.Trace[^1]);
    }

    [Fact]
    public async Task Row_failure_rolls_back_a_standard_append_before_the_next_row()
    {
        using var run = fixture.Run();
        run.SeedMutationResult = _ => { };
        var names = new List<string>();
        Task First(object _, object change)
        {
            var after = Value(change, "After")!;
            var name = Assert.IsType<string>(Value(after, "Name"));
            names.Add(name);
            return name == "乙" ? Task.FromException(new InvalidOperationException("第二行订阅失败")) : Task.CompletedTask;
        }
        using var host = run.ChangeHost(First, _ => Task.CompletedTask, [RecordMutationOperation.Create]);
        using var scope = host.CreateScope();
        var request = run.Request(RecordMutationOperation.Import, "{\"requestJson\":[{\"名称\":\"甲\"},{\"名称\":\"乙\"},{\"名称\":\"丙\"}]}");
        await Assert.ThrowsAsync<PageImportException>(() => run.Invoke(run.ChangeService(scope.ServiceProvider), RecordMutationOperation.Import, request));
        Assert.Equal(new[] { "甲", "乙" }, names);
        Assert.Equal(2, run.Trace.Count(entry => entry == "write:Insert"));
        Assert.Equal("rollback", run.Trace[^1]);
        Assert.DoesNotContain("commit", run.Trace);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nested_save_checks_recursion_and_only_skips_the_named_subscriber(bool suppress)
    {
        using var run = fixture.Run();
        run.SeedMutationResult = _ => { };
        var firstCalls = 0;
        var secondCalls = 0;
        var startNestedWrite = true;
        RecordChangePublisher? publisher = null;
        async Task First(object service, object _)
        {
            firstCalls++;
            if (!startNestedWrite) return;
            var request = run.Request(RecordMutationOperation.Update, "{\"id\":1,\"name\":\"派生回写\"}");
            var nested = () => run.Invoke(service, RecordMutationOperation.Update, request);
            if (suppress) await publisher!.WithoutSubscriberAsync("customer.first", nested);
            else await nested();
        }
        using var host = run.ChangeHost(First, _ => { secondCalls++; return Task.CompletedTask; }, [RecordMutationOperation.Update]);
        using var scope = host.CreateScope();
        publisher = scope.ServiceProvider.GetRequiredService<RecordChangePublisher>();
        var service = run.ChangeService(scope.ServiceProvider);
        var request = run.Request(RecordMutationOperation.Update, "{\"id\":1,\"name\":\"外层变更\"}");
        var action = () => run.Invoke(service, RecordMutationOperation.Update, request);
        if (suppress)
        {
            await action();
            Assert.Equal(2, secondCalls);
            Assert.Equal("commit", run.Trace[^1]);
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(action);
            Assert.Contains("customer.first", error.Message);
            Assert.Equal(0, secondCalls);
            Assert.Equal("rollback", run.Trace[^1]);
        }
        Assert.Equal(1, firstCalls);
        startNestedWrite = false;
        await action();
        Assert.Equal(2, firstCalls);
        Assert.Equal(suppress ? 3 : 1, secondCalls);
        Assert.Equal("commit", run.Trace[^1]);
    }

    [Fact]
    public async Task Startup_rejects_a_missing_required_subscription_and_unmatched_operations_skip_readback()
    {
        using var run = fixture.Run();
        run.SeedMutationResult = _ => throw new InvalidOperationException("无匹配订阅时不读取新快照");
        Task Reject() => Task.FromException(new InvalidOperationException("无匹配订阅时不执行订阅"));
        using var missing = run.ChangeHost((_, _) => Reject(), _ => Reject(), [RecordMutationOperation.Update], register: false);
        var error = Assert.Throws<InvalidOperationException>(() => missing.GetRequiredService<RecordChangeRegistry>());
        Assert.Contains("customer.first", error.Message);
        using var host = run.ChangeHost((_, _) => Reject(), _ => Reject(), [RecordMutationOperation.Update]);
        using var scope = host.CreateScope();
        var service = run.ChangeService(scope.ServiceProvider);
        await run.Invoke(service, RecordMutationOperation.Create, run.Request(RecordMutationOperation.Create, "{\"name\":\"新增\"}"));
        await run.Invoke(service, RecordMutationOperation.Update, run.Request(RecordMutationOperation.Update, "{\"id\":1}"));
        Assert.DoesNotContain("read:PersistedChange", run.Trace);
        Assert.Equal(2, run.Trace.Count(entry => entry == "commit"));
    }

    private static object? Value(object entity, string name) => entity.GetType().GetProperty(name)!.GetValue(entity);
    private static void Set(object entity, string name, object value) => entity.GetType().GetProperty(name)!.SetValue(entity, value);
}
