using System.Text;

namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>事务内钩子使用独立实体快照；可变二进制列也与持久实体隔离。</summary>
    private static string AfterWriteSnapshot(TableModel table)
    {
        var binary = table.Columns.Where(column => column.Type == "byte[]?").ToArray();
        var result = new StringBuilder()
            .AppendLine("    /// <summary>复制后置钩子的入参，手写的内存调整不修改写入回执。</summary>");
        if (binary.Length == 0)
            return result.AppendLine($"    internal {table.EntityType} CopyForAfterWrite() => ({table.EntityType})MemberwiseClone();").ToString();
        result.AppendLine($"    internal {table.EntityType} CopyForAfterWrite()")
            .AppendLine("    {")
            .AppendLine($"        var copy = ({table.EntityType})MemberwiseClone();");
        foreach (var column in binary)
            result.AppendLine($"        copy.{column.Property} = {column.Property}?.ToArray();");
        return result.AppendLine("        return copy;").AppendLine("    }").ToString();
    }

    /// <summary>可选 partial 用完成任务承载异步副作用，生成 Service 等待后再提交。</summary>
    private static string AfterWriteDeclarations(GenerationModel model, TableModel table)
    {
        var flags = "global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.NonPublic";
        var entity = $"typeof({table.EntityType})";
        var trailing = "typeof(CancellationToken), typeof(Task).MakeByRefType()";
        var result = new StringBuilder().AppendLine("    /// <summary>新行写入后调用，异步处理通过 work 返回。</summary>")
            .AppendLine($"    partial void AfterAdd(string pageId, {table.EntityType} entity, RuntimeActor actor, CancellationToken cancellationToken, ref Task? work);")
            .AppendLine("    /// <summary>新增或修改成功后调用，异步处理通过 work 返回。</summary>")
            .AppendLine($"    partial void AfterSave(string pageId, {table.EntityType} entity, RuntimeActor actor, bool creating, CancellationToken cancellationToken, ref Task? work);")
            .AppendLine("    /// <summary>删除成功后调用，异步处理通过 work 返回。</summary>")
            .AppendLine($"    partial void AfterDelete(string pageId, {table.EntityType} entity, RuntimeActor actor, CancellationToken cancellationToken, ref Task? work);")
            .AppendLine("    /// <summary>有旧值的保存前规则可比较旧快照，并将派生列明确加入写入集合。</summary>")
            .AppendLine($"    partial void BeforeSave({table.EntityType} entity, {table.EntityType}? originalEntity, RuntimeActor actor, bool creating, ISet<string> submittedFields);")
            .AppendLine("    /// <summary>有旧值的保存后规则可比较独立快照，异步处理通过 work 返回。</summary>")
            .AppendLine($"    partial void AfterSave(string pageId, {table.EntityType} entity, {table.EntityType}? originalEntity, RuntimeActor actor, bool creating, IReadOnlySet<string> writtenFields, CancellationToken cancellationToken, ref Task? work);")
            .AppendLine("    // 可选 partial 未实现时会被编译器移除，普通更新无需提前复制原行。")
            .AppendLine("    private static readonly bool HasSaveHooksWithOriginal =")
            .AppendLine($"        typeof({table.Name}Service).GetMethod(\"BeforeSave\", {flags}, null, new[] {{ {entity}, {entity}, typeof(RuntimeActor), typeof(bool), typeof(ISet<string>) }}, null) is not null ||")
            .AppendLine($"        typeof({table.Name}Service).GetMethod(\"AfterSave\", {flags}, null, new[] {{ typeof(string), {entity}, {entity}, typeof(RuntimeActor), typeof(bool), typeof(IReadOnlySet<string>), {trailing} }}, null) is not null;");
        if (table.Pages.Any(page => GlobalCachedParentCompilation.ForAppendRecheck(model, table, page) is not null))
        {
            var arguments = $"typeof(string), {entity}, typeof(RuntimeActor)";
            result.AppendLine("    // 保留需要逐行执行的手写规则。未实现的可选 partial 在编译后不存在。")
                .AppendLine("    private static readonly bool HasAfterSaveHooks =")
                .AppendLine($"        HasSaveHooksWithOriginal || typeof({table.Name}Service).GetMethod(\"AfterAdd\", {flags}, null, new[] {{ {arguments}, {trailing} }}, null) is not null ||")
                .AppendLine($"        typeof({table.Name}Service).GetMethod(\"AfterSave\", {flags}, null, new[] {{ {arguments}, typeof(bool), {trailing} }}, null) is not null;");
        }
        return result.ToString();
    }

    /// <summary>落库和名称维护完成后调用业务钩子，执行顺序沿用原表级生命周期。</summary>
    private static string AfterWriteCalls(TableModel table) => $$"""
        if (deleting || allFields || submitted.Count > 0)
        {
            Task? work = null;
            if (deleting)
            {
                AfterDelete(pageId, entity.CopyForAfterWrite(), actor, cancellationToken, ref work);
            }
            else
            {
                {{table.EntityType}}? snapshot = null;
                if (allFields)
                {
                    AfterAdd(pageId, snapshot ??= entity.CopyForAfterWrite(), actor, cancellationToken, ref work);
                    if (work is not null) await work;
                    work = null;
                }
                AfterSave(pageId, snapshot ??= entity.CopyForAfterWrite(), actor, allFields, cancellationToken, ref work);
                if (work is not null) await work;
                work = null;
                AfterSave(pageId, entity.CopyForAfterWrite(), originalEntity, actor, allFields,
                    new HashSet<string>(submitted, StringComparer.Ordinal), cancellationToken, ref work);
            }
            if (work is not null) await work;
        }

""";

    /// <summary>完成行写入和原观察者后，从同事务读取真实结果并通知匹配的订阅。</summary>
    private static string RecordChangeDispatch(TableModel table) => table.Source.IsView != 0 ? "" : $$"""
        if (RecordChanges is { } publisher && (deleting || allFields || submitted.Count > 0))
        {
            var operation = deleting ? RecordMutationOperation.Delete : allFields ? RecordMutationOperation.Create : RecordMutationOperation.Update;
            if (publisher.HasSubscribers<{{table.EntityType}}>(operation))
            {
                var persisted = deleting ? null : await mapper.ReadMutationResultAsync(entity.Id, cancellationToken)
                    ?? throw new InvalidOperationException("无法读回数据变更的持久化记录。");
                await publisher.PublishAsync(transaction, entity.Id, pageId, actor, operation, changeBefore, persisted,
                    submitted, CopyForRecordChange, cancellationToken);
            }
        }

""";

    /// <summary>订阅快照由实际持久化字段构成，隔离手写实体上的引用属性。</summary>
    private static string RecordChangeSnapshot(GenerationModel model, TableModel table)
    {
        var sparse = NonRedundantReadCompilation.Requires(model, table);
        var result = new StringBuilder()
            .AppendLine("    /// <summary>复制元数据声明的持久化值，供事务内变更订阅独立读取。</summary>")
            .AppendLine($"    private static {table.EntityType} CopyForRecordChange({table.EntityType} value) => new()")
            .AppendLine("    {");
        foreach (var column in table.Columns.Where(column => !column.IsLayoutOnly &&
            (!sparse || NonRedundantReadCompilation.Physical(model, table, column))))
            result.AppendLine($"        {column.Property} = value.{column.Property}{(column.Type == "byte[]?" ? "?.ToArray()" : "")},");
        return result.AppendLine("    };").ToString();
    }
}
