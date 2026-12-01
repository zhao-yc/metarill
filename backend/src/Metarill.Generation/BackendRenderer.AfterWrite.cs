using System.Text;

namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>事务内钩子共享本次实体副本；可变二进制列也与持久实体隔离。</summary>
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
        var result = new StringBuilder().AppendLine("    /// <summary>新行写入后调用，异步处理通过 work 返回。</summary>")
            .AppendLine($"    partial void AfterAdd(string pageId, {table.EntityType} entity, RuntimeActor actor, CancellationToken cancellationToken, ref Task? work);")
            .AppendLine("    /// <summary>新增或修改成功后调用，异步处理通过 work 返回。</summary>")
            .AppendLine($"    partial void AfterSave(string pageId, {table.EntityType} entity, RuntimeActor actor, bool creating, CancellationToken cancellationToken, ref Task? work);")
            .AppendLine("    /// <summary>删除成功后调用，异步处理通过 work 返回。</summary>")
            .AppendLine($"    partial void AfterDelete(string pageId, {table.EntityType} entity, RuntimeActor actor, CancellationToken cancellationToken, ref Task? work);");
        if (table.Pages.Any(page => GlobalCachedParentCompilation.ForAppendRecheck(model, table, page) is not null))
        {
            var flags = "global::System.Reflection.BindingFlags.Instance | global::System.Reflection.BindingFlags.NonPublic";
            var arguments = $"typeof(string), typeof({table.EntityType}), typeof(RuntimeActor)";
            var trailing = "typeof(CancellationToken), typeof(Task).MakeByRefType()";
            result.AppendLine("    // 保留需要逐行执行的手写规则。未实现的可选 partial 在编译后不存在。")
                .AppendLine("    private static readonly bool HasAfterSaveHooks =")
                .AppendLine($"        typeof({table.Name}Service).GetMethod(\"AfterAdd\", {flags}, null, new[] {{ {arguments}, {trailing} }}, null) is not null ||")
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
            }
            if (work is not null) await work;
        }

""";
}
