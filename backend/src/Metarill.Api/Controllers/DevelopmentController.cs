using System.IO.Compression;
using System.Globalization;
using System.Text.Json.Serialization;
using Metarill.Runtime.Agent;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Schema;
using Metarill.Generation;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Files;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc;

namespace Metarill.Api.Controllers;
public sealed record SchemaPreviewRequest(string ProjectId,string? TableId);
public sealed record SchemaApplyRequest(string ProjectId,SchemaChangePlan Plan);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SchemaOperationPreviewRequest(string ProjectId, string Operation, string ObjectId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SchemaOperationApplyRequest(string ProjectId, string Operation, string ObjectId, string PlanId, string Confirmation);
public sealed record GenerateRequest(string ProjectId,string? RootNamespace);
[ApiController,Route("api/admin/sys/database")]
public sealed class DatabaseController(MetadataRepository metadata,HttpRuntimeAuthorization authorization,ProjectSchemaService schemas,ProjectPhysicalModels physicalModels):ControllerBase
{
    private SchemaService Resolve(string project)=>schemas.Resolve(project);
    /// <summary>网页预览保留原配置范围，由业务库连接生成只读计划。</summary>
    [HttpPost("preview")]
    public async Task<R<SchemaChangePlan>> Preview(SchemaPreviewRequest request, CancellationToken cancellationToken)
    {
        authorization.RequireAdministrator();
        var catalog = await LoadSchemaCatalogAsync(request.ProjectId, request.TableId, cancellationToken);
        var plan = await Resolve(request.ProjectId).PreviewProjectAsync(catalog, request.TableId, cancellationToken);
        return R<SchemaChangePlan>.Success(plan);
    }

    /// <summary>确认按已签发计划保存的范围重读配置，避免展示后修改目录仍执行旧 SQL。</summary>
    [HttpPost("apply")]
    public async Task<R<SchemaApplyResult>> Apply(SchemaApplyRequest request, CancellationToken cancellationToken)
    {
        authorization.RequireAdministrator();
        var result = await Resolve(request.ProjectId).ApplyProjectAsync(request.ProjectId, request.Plan,
            (tableId, token) => LoadSchemaCatalogAsync(request.ProjectId, tableId, token), cancellationToken);
        return R<SchemaApplyResult>.Success(result);
    }

    /// <summary>预览和确认使用相同的结构投影。全库合并平台基础表，单表只包含指定实体定义。</summary>
    private async Task<MetadataCatalog> LoadSchemaCatalogAsync(string projectId, string? tableId, CancellationToken token)
    {
        var catalog = await metadata.LoadProjectAsync(projectId, token);
        if (tableId is null) return physicalModels.Compose(catalog);

        var table = catalog.ConfigTables.SingleOrDefault(item => item.Id == tableId)
            ?? throw new InvalidOperationException("配置表不存在于当前项目，请重新打开结构预览。");
        if (table.IsFunctionTable != 0 || table.IsView != 0)
            throw new InvalidOperationException("结构同步仅支持已登记的实体表。");

        catalog.ConfigTables = [table];
        catalog.ConfigColumns = catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id).ToList();
        catalog.ConfigPages = [];
        catalog.ConfigPageColumns = [];
        catalog.ConfigIndexes = catalog.ConfigIndexes.Where(index => index.TryGetProperty("configTableId", out var id) && id.ToString() == table.Id).ToList();
        var indexIds = catalog.ConfigIndexes.Select(index => index.GetProperty("id").ToString()).ToHashSet(StringComparer.Ordinal);
        catalog.ConfigIndexColumns = catalog.ConfigIndexColumns.Where(column => column.TryGetProperty("configIndexId", out var id) && indexIds.Contains(id.ToString())).ToList();
        return catalog;
    }

    /// <summary>从原按钮选中的配置生成只读计划，SQL 和数据库目标由服务端推导。</summary>
    [HttpPost("operation/preview"), RequestSizeLimit(4096)]
    public async Task<R<SchemaOperationPreview>> PreviewOperation(SchemaOperationPreviewRequest request, CancellationToken token)
    {
        var scope = RequireOperation(request.ProjectId, request.Operation, request.ObjectId);
        var catalog = await metadata.LoadProjectAsync(scope.ProjectId, token);
        var preview = await Resolve(scope.ProjectId).PreviewOperationAsync(scope, catalog, token);
        return R<SchemaOperationPreview>.Success(preview);
    }

    /// <summary>确认只领取同一网页登录会话的原计划，执行前重新核对当前对象定义。</summary>
    [HttpPost("operation/apply"), RequestSizeLimit(4096)]
    public async Task<R<SchemaApplyResult>> ApplyOperation(SchemaOperationApplyRequest request, CancellationToken token)
    {
        var scope = RequireOperation(request.ProjectId, request.Operation, request.ObjectId);
        if (!Guid.TryParseExact(request.PlanId, "N", out var id) || id == Guid.Empty || request.PlanId != id.ToString("N") ||
            request.Confirmation is not { Length: 64 } || request.Confirmation.Any(c => c is not (>= '0' and <= '9' or >= 'A' and <= 'F')))
            throw new InvalidOperationException("确认执行需要原计划编号和确认摘要。");
        var catalog = await metadata.LoadProjectAsync(scope.ProjectId, token);
        var result = await Resolve(scope.ProjectId).ApplyOperationAsync(scope, catalog, request.PlanId, request.Confirmation, token);
        return R<SchemaApplyResult>.Success(result);
    }

    /// <summary>网页会话只可在当前项目内使用明确的表或字段配置标识。</summary>
    private SchemaOperationScope RequireOperation(string projectId, string operation, string objectId)
    {
        var identity = AgentRequestAuthentication.RequireWeb(HttpContext).Identity;
        var actor = identity.Actor;
        if (!actor.IsAdministrator || projectId != actor.ProjectId || identity.GrantId is not null || identity.SessionId <= 0)
            throw new UnauthorizedAccessException("需要当前项目的网页登录会话。");
        if (!long.TryParse(objectId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
            objectId != id.ToString(CultureInfo.InvariantCulture))
            throw new InvalidOperationException("结构操作的配置标识无效。");
        var kind = operation switch
        {
            "createTable" => SchemaOperationKind.CreateTable,
            "dropTable" => SchemaOperationKind.DropTable,
            "addColumn" => SchemaOperationKind.AddColumn,
            "modifyColumn" => SchemaOperationKind.ModifyColumn,
            "dropColumn" => SchemaOperationKind.DropColumn,
            _ => throw new InvalidOperationException("结构操作类型无效。")
        };
        return new(actor.ProjectId, actor.AccountId, identity.SessionId, kind, objectId);
    }
}
[ApiController,Route("api/admin/sys/generation")]
public sealed class GenerationController(MetadataRepository metadata,ApplicationPackager packager,MetadataRegistry registry,HttpRuntimeAuthorization authorization):ControllerBase
{
    [HttpPost("generate")]public async Task<IActionResult> Generate(GenerateRequest request,CancellationToken cancellationToken)
    {
        authorization.RequireAdministrator();var catalog=await metadata.LoadProjectAsync(request.ProjectId,cancellationToken);
        var output=Path.Combine(Path.GetTempPath(),"metarill-generation",Guid.NewGuid().ToString("N"));
        try
        {
            var sourceRoot=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(registry.PlatformPath)!,"..",".."));
            // 平台配置页包含专用控件，显式保留仅后端导出；业务项目默认必须完整通过前端闭包验证。
            var mode=long.Parse(catalog.YzProjectId)==long.Parse(registry.Platform.YzProjectId)?ApplicationPackageMode.BackendOnly:ApplicationPackageMode.FullApplication;
            var package=packager.Create(catalog,output,request.RootNamespace??"Metarill.Application",sourceRoot,mode);
            Response.Headers["X-Metarill-Package-Mode"]=mode.ToString();
            Response.Headers["X-Metarill-Frontend-Included"]=package.FrontendIncluded?"true":"false";
            Response.Headers["X-Metarill-Package-Warnings"]=Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(package.Warnings));
            using var stream=new MemoryStream();using(var archive=new ZipArchive(stream,ZipArchiveMode.Create,true))
                foreach(var path in Directory.EnumerateFiles(output,"*",SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {var entry=archive.CreateEntry(Path.GetRelativePath(output,path).Replace('\\','/'));await using var target=entry.Open();await using var source=System.IO.File.OpenRead(path);await source.CopyToAsync(target,cancellationToken);}
            return File(stream.ToArray(),"application/zip","metarill-"+request.ProjectId+".zip");
        }
        finally{if(Directory.Exists(output))Directory.Delete(output,true);}
    }
}
