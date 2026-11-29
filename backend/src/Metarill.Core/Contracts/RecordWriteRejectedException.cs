using Metarill.Core.Persistence;

namespace Metarill.Core.Contracts;

/// <summary>标准写入及回读的已知失败可由原页面展示，其他异常由原调用方处理。</summary>
public sealed class RecordWriteRejectedException : InvalidOperationException
{
    private RecordWriteRejectedException(string message, RecordMutationOperation? operation = null) : base(message)
    {
        Operation = operation;
    }

    /// <summary>单条写入零行时记录具体动作，供事务外按原动作合同处理。</summary>
    public RecordMutationOperation? Operation { get; }

    /// <summary>仅当必需的当前读没有返回写入记录时使用，驱动或投影异常按原路径传播。</summary>
    public static RecordWriteRejectedException MissingReadBack() => new("保存后记录读取失败");

    /// <summary>单条新增、修改、删除和复制必须恰好写入一行，异常计数仍是内部错误。</summary>
    public static void RequireOne(int affectedRows, RecordMutationOperation operation)
    {
        if (affectedRows == 1) return;

        var message = operation switch
        {
            RecordMutationOperation.Create => "新增失败",
            RecordMutationOperation.Update => "修改失败",
            RecordMutationOperation.Delete => "删除失败",
            RecordMutationOperation.Copy => "复制失败",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        if (affectedRows == 0) throw new RecordWriteRejectedException(message, operation);
        throw new InvalidOperationException($"{message}。预期写入一行，实际影响行数为 {affectedRows}。");
    }
}
