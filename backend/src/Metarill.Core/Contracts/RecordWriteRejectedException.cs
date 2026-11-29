using Metarill.Core.Persistence;

namespace Metarill.Core.Contracts;

/// <summary>标准 Mapper 写入零行时保留原页面的固定提示，其他写入异常由原调用方处理。</summary>
public sealed class RecordWriteRejectedException : InvalidOperationException
{
    private RecordWriteRejectedException(string message) : base(message) { }

    /// <summary>单条新增、修改和复制必须恰好写入一行；异常计数仍是内部错误。</summary>
    public static void RequireOne(int affectedRows, RecordMutationOperation operation)
    {
        if (affectedRows == 1) return;

        var message = operation switch
        {
            RecordMutationOperation.Create => "新增失败",
            RecordMutationOperation.Update => "修改失败",
            RecordMutationOperation.Copy => "复制失败",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        if (affectedRows == 0) throw new RecordWriteRejectedException(message);
        throw new InvalidOperationException($"{message}。预期写入一行，实际影响行数为 {affectedRows}。");
    }
}
