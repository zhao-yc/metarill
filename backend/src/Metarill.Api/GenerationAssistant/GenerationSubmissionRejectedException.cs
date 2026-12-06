using Metarill.Core.Contracts;

namespace Metarill.Api.GenerationAssistant;

/// <summary>快照校验失败且同编号没有持久任务，可告知原页面结束本次查询。</summary>
internal sealed class GenerationSubmissionRejectedException : InvalidOperationException
{
    internal GenerationSubmissionRejectedException(string message, Exception inner) : base(message, inner) { }

    /// <summary>沿用原业务失败格式，只有明确未入队才在 map 中增加标记。</summary>
    internal R<object> ToResponse()
    {
        var response = R<object>.Error(Message);
        response.Map["generationRejectedBeforeQueue"] = true;
        return response;
    }
}
