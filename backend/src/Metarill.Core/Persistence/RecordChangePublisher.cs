using System.Collections.Frozen;
using System.Data.Common;
using Metarill.Core.Security;

namespace Metarill.Core.Persistence;

/// <summary>一条已落库、仍在原事务中的变更。每次读取快照均得到独立副本。</summary>
public sealed class RecordChangeEvent<TEntity> where TEntity : class
{
    private readonly TEntity? before;
    private readonly TEntity? after;
    private readonly Func<TEntity, TEntity> copy;
    public Guid EventId { get; } = Guid.NewGuid();
    public long RecordId { get; }
    public string PageId { get; }
    public RuntimeActor Actor { get; }
    public RecordMutationOperation Operation { get; }
    public TEntity? Before => before is null ? null : copy(before);
    public TEntity? After => after is null ? null : copy(after);
    public IReadOnlySet<string> UpdatedFields { get; }

    internal RecordChangeEvent(long recordId, string pageId, RuntimeActor actor, RecordMutationOperation operation,
        TEntity? before, TEntity? after, IEnumerable<string> updatedFields, Func<TEntity, TEntity> copy)
    {
        if ((before is null) != (operation == RecordMutationOperation.Create) ||
            (after is null) != (operation == RecordMutationOperation.Delete))
            throw new InvalidOperationException("变更快照与实际写入操作不匹配。");
        RecordId = recordId;
        PageId = pageId;
        Actor = actor;
        Operation = operation;
        this.copy = copy;
        this.before = before is null ? null : copy(before);
        this.after = after is null ? null : copy(after);
        UpdatedFields = (operation == RecordMutationOperation.Update ? updatedFields : []).ToFrozenSet(StringComparer.Ordinal);
    }
}

public interface IRecordChangeSubscriber<TEntity> where TEntity : class
{
    /// <summary>在原保存事务内完成规则，异常由调用方回滚。</summary>
    Task OnChangeAsync(RecordChangeEvent<TEntity> change, CancellationToken cancellationToken);
}

/// <summary>注册信息独立于订阅实例，生成 Service 的构造不会提前解析订阅依赖。</summary>
public sealed class RecordChangeSubscription
{
    public string Id { get; }
    public Type EntityType { get; }
    internal Type SubscriberType { get; }
    internal IReadOnlySet<RecordMutationOperation> Operations { get; }
    internal Func<IServiceProvider, object, CancellationToken, Task> Dispatch { get; }

    private RecordChangeSubscription(string id, Type entityType, Type subscriberType,
        IReadOnlySet<RecordMutationOperation> operations, Func<IServiceProvider, object, CancellationToken, Task> dispatch)
        => (Id, EntityType, SubscriberType, Operations, Dispatch) = (id, entityType, subscriberType, operations, dispatch);

    /// <summary>声明稳定 ID、精确实体类型和实际落库操作。</summary>
    public static RecordChangeSubscription For<TEntity, TSubscriber>(string id, params RecordMutationOperation[] operations)
        where TEntity : class where TSubscriber : class, IRecordChangeSubscriber<TEntity>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        RequireOperations(operations);
        return new(id, typeof(TEntity), typeof(TSubscriber), operations.ToFrozenSet(), (provider, change, token) =>
            (provider.GetService(typeof(TSubscriber)) as TSubscriber
                ?? throw new InvalidOperationException($"无法解析数据变更订阅 {id}。")).OnChangeAsync((RecordChangeEvent<TEntity>)change, token));
    }

    internal static void RequireOperations(IReadOnlyCollection<RecordMutationOperation> operations)
    {
        if (operations.Count == 0 || operations.Any(operation =>
            operation is not (RecordMutationOperation.Create or RecordMutationOperation.Update or RecordMutationOperation.Delete)))
            throw new ArgumentException("数据变更订阅必须选择实际新增、修改或删除操作。", nameof(operations));
    }
}

/// <summary>由宿主独立声明必要订阅及其范围，遗漏注册时在启动阶段报错。</summary>
public sealed record RequiredRecordChangeSubscription(string Id, Type EntityType, IReadOnlyCollection<RecordMutationOperation> Operations);

/// <summary>宿主启动核对订阅配置，仅保存描述信息。</summary>
public sealed class RecordChangeRegistry
{
    private readonly Dictionary<string, RecordChangeSubscription> byId = new(StringComparer.Ordinal);
    private readonly ILookup<(Type, RecordMutationOperation), RecordChangeSubscription> routes;

    public RecordChangeRegistry(IEnumerable<RecordChangeSubscription> subscriptions,
        IEnumerable<RequiredRecordChangeSubscription> required, Func<Type, bool> isRegistered)
    {
        foreach (var subscription in subscriptions)
        {
            if (!byId.TryAdd(subscription.Id, subscription))
                throw new InvalidOperationException($"数据变更订阅 ID 重复：{subscription.Id}。");
            if (!isRegistered(subscription.SubscriberType))
                throw new InvalidOperationException($"缺少数据变更订阅的服务注册：{subscription.Id}。");
        }
        foreach (var requirement in required)
        {
            RecordChangeSubscription.RequireOperations(requirement.Operations);
            if (!byId.TryGetValue(requirement.Id, out var subscription) || subscription.EntityType != requirement.EntityType ||
                !subscription.Operations.IsSupersetOf(requirement.Operations))
                throw new InvalidOperationException($"必要数据变更订阅缺失或范围不匹配：{requirement.Id}。");
        }
        routes = byId.Values.OrderBy(value => value.Id, StringComparer.Ordinal)
            .SelectMany(value => value.Operations.Select(operation => (Key: (value.EntityType, operation), Subscription: value)))
            .ToLookup(value => value.Key, value => value.Subscription);
    }

    internal bool Contains(string id) => byId.ContainsKey(id);
    internal bool Has(Type entityType, RecordMutationOperation operation) => routes.Contains((entityType, operation));
    internal IEnumerable<RecordChangeSubscription> Match(Type entityType, RecordMutationOperation operation) => routes[(entityType, operation)];
}

public sealed class RecordChangePublisher(RecordChangeRegistry registry, IServiceProvider provider)
{
    private const int MaxDepth = 32;
    private readonly AsyncLocal<DispatchFrame?> active = new();
    private readonly AsyncLocal<Suppression?> suppressed = new();
    private sealed record DispatchFrame(string Id, Type EntityType, long RecordId, int Depth, DispatchFrame? Parent);
    private sealed record Suppression(string Id, Suppression? Parent);

    /// <summary>只有匹配订阅的实体操作需要冻结旧值和执行落库回读。</summary>
    public bool HasSubscribers<TEntity>(RecordMutationOperation operation) where TEntity : class => registry.Has(typeof(TEntity), operation);

    /// <summary>生成 Service 只在持久化成功后使用此入口，订阅按顺序在同一事务中完成。</summary>
    public async Task PublishAsync<TEntity>(DbTransaction transaction, long recordId, string pageId, RuntimeActor actor,
        RecordMutationOperation operation, TEntity? before, TEntity? after, IEnumerable<string> updatedFields,
        Func<TEntity, TEntity> copy, CancellationToken cancellationToken) where TEntity : class
    {
        if (!HasSubscribers<TEntity>(operation)) return;
        if (transaction.Connection is null) throw new InvalidOperationException("数据变更订阅需要当前数据库事务。");
        var prior = active.Value;
        var depth = (prior?.Depth ?? 0) + 1;
        if (depth > MaxDepth) throw new InvalidOperationException("数据变更订阅超过允许的嵌套深度。");
        var change = new RecordChangeEvent<TEntity>(recordId, pageId, actor, operation, before, after, updatedFields, copy);
        foreach (var subscription in registry.Match(typeof(TEntity), operation))
        {
            if (IsSuppressed(subscription.Id)) continue;
            for (var frame = prior; frame is not null; frame = frame.Parent)
                if (frame.Id == subscription.Id && frame.EntityType == typeof(TEntity) && frame.RecordId == recordId)
                    throw new InvalidOperationException($"数据变更订阅发生递归：{subscription.Id}。");
            cancellationToken.ThrowIfCancellationRequested();
            active.Value = new(subscription.Id, typeof(TEntity), recordId, depth, prior);
            try { await subscription.Dispatch(provider, change, cancellationToken); }
            finally { active.Value = prior; }
        }
    }

    /// <summary>派生回写可在最小作用域跳过指定订阅，其余订阅及写入规则仍参与事务。</summary>
    public async Task<T> WithoutSubscriberAsync<T>(string id, Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (id is null || !registry.Contains(id)) throw new ArgumentException("未知的数据变更订阅 ID。", nameof(id));
        var prior = suppressed.Value;
        suppressed.Value = new(id, prior);
        try { return await action(); }
        finally { suppressed.Value = prior; }
    }

    /// <summary>执行无需返回结果的定向回写，沿用同一个抑制作用域。</summary>
    public Task WithoutSubscriberAsync(string id, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return WithoutSubscriberAsync(id, async () =>
        {
            await action();
            return true;
        });
    }

    private bool IsSuppressed(string id)
    {
        for (var scope = suppressed.Value; scope is not null; scope = scope.Parent)
            if (scope.Id == id) return true;
        return false;
    }
}
