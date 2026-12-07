using Metarill.Core.Contracts;
using Metarill.Runtime.Finance;
using Microsoft.AspNetCore.Mvc;

namespace Metarill.Api.Controllers;

/// <summary>保持原 XLSX multipart 路径、重复 files 字段和校验失败的预览回执。</summary>
[ApiController]
[Route("api/admin/custom/bank_transaction")]
[RequestSizeLimit(52L * 1024 * 1024)]
[RequestFormLimits(MultipartBodyLengthLimit = 50L * 1024 * 1024)]
public sealed class BankTransactionController(BankStatementImport importer) : ControllerBase
{
    [HttpPost("preview")]
    [Consumes("multipart/form-data")]
    public async Task<R<BankImportPreview>> Preview([FromForm] IFormFile[]? files, CancellationToken token) =>
        R<BankImportPreview>.Success(await importer.PreviewAsync(files ?? [], token));

    [HttpPost("import")]
    [Consumes("multipart/form-data")]
    public async Task<R<BankImportPreview>> Import([FromForm] IFormFile[]? files, CancellationToken token)
    {
        var result = await importer.ImportAsync(files ?? [], token);
        if (result.Errors.Count == 0) return R<BankImportPreview>.Success(result);
        return R<BankImportPreview>.Error("导入校验失败，请检查错误明细") with { Data = result };
    }
}
