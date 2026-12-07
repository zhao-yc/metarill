using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Api.GenerationAssistant;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime;
using Metarill.Runtime.Compatibility;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Security;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Menus;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Metarill.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ExecuteCompatibilityButtonRequest(string ButtonId, string? EntityId, JsonElement? Entity = null, string? VisibleScheme = null,
    string? VisibleRuleJson = null, string? ParentId = null, JsonElement? Values = null, string? PreviewToken = null)
{
    internal OriginalBusinessButtonRequest ToOriginal() => new(ButtonId, EntityId, Entity, VisibleScheme, VisibleRuleJson, ParentId, Values, PreviewToken);
}

/// <summary>旧前端按钮协议边界；实体及列表显示规则只保留接收兼容，绝不参与动作和权限判定。</summary>
[ApiController]
public sealed class CompatibilityButtonController(CompatibilityButtonBusiness business,Metarill.Runtime.Agent.OriginalBusinessButtonExecutor buttons) : ControllerBase
{
    /// <summary>读取已发布输入弹窗及可选预览，和提交使用同一按钮与记录校验。</summary>
    [HttpPost("api/admin/sys/config_button/prepare_input")]
    public Task<IActionResult> PrepareInput(OriginalBusinessButtonRequest request, CancellationToken cancellationToken) =>
        buttons.PrepareInputAsync(request, HttpContext, cancellationToken);

    /// <summary>已注册业务按钮进入统一记录守卫，平台配置按钮继续原白名单与领域事务。</summary>
    [HttpPost("api/admin/sys/config_button/execute")]
    public async Task<IActionResult> Execute(ExecuteCompatibilityButtonRequest request,CancellationToken cancellationToken)
    {
        var original = request.ToOriginal();
        if (request.ButtonId is LegacyDeviceTokenService.ResetButton or LegacyDeviceTokenService.RevokeButton)
        {
            OriginalBusinessButtonExecutor.RejectUnexpectedInput(original);
            return Ok(await LegacyDeviceTokenController.ExecuteButtonAsync(HttpContext, request.ButtonId, request.EntityId, cancellationToken));
        }
        var initialized=await AdminAccountInitializationHttp.TryExecuteAsync(original,HttpContext,cancellationToken);
        if(initialized is not null)return initialized;
        if(request.ButtonId==CompatibilityButtonBusiness.ProjectRuntimeButtonId)
        {
            OriginalBusinessButtonExecutor.RejectUnexpectedInput(original);
            Response.Headers.CacheControl = "private, no-store";
            if(Request.Query.Count!=0)throw new InvalidOperationException("项目详情按钮只接受原记录标识。");
            return Ok(await LegacyRuntimeBatchController.ExecuteProjectAsync(HttpContext, request.EntityId, cancellationToken));
        }
        if (request.ButtonId == CompatibilityButtonBusiness.ClearControlDetailButtonId)
        {
            OriginalBusinessButtonExecutor.RejectUnexpectedInput(original);
            AgentRequestAuthentication.RequireWeb(HttpContext);
            var candidates = HttpContext.RequestServices.GetRequiredService<ConfigurationCandidatesBusiness>();
            return Ok(R<string>.Success(await business.ClearControlDetailAsync(request.EntityId, candidates, cancellationToken)));
        }
        if (request.ButtonId == PlatformTableCopy.ButtonId)
        {
            OriginalBusinessButtonExecutor.RejectUnexpectedInput(original);
            if (!string.IsNullOrEmpty(request.EntityId)) throw new ArgumentException("复制表功能页不接受记录标识。");
            return Ok(await LegacyCopyTableController.ExecuteAsync(HttpContext, business, request.Entity, cancellationToken));
        }
        if (request.ButtonId == CompatibilityButtonBusiness.CustomPageMenuButtonId)
        {
            OriginalBusinessButtonExecutor.RejectUnexpectedInput(original);
            AgentRequestAuthentication.RequireWeb(HttpContext);
            var menu = await business.CreateCustomPageMenuAsync(request.EntityId, ReadCustomPageDirectory(request.Entity),
                HttpContext.RequestServices.GetRequiredService<MenuWorkbenchBusiness>(), cancellationToken);
            return Ok(R<CompatibilityButtonResult>.Success(menu));
        }
        if(buttons.IsRegistered(request.ButtonId))return await buttons.ExecuteAsync(original,HttpContext,cancellationToken);
        OriginalBusinessButtonExecutor.RejectUnexpectedInput(original);
        var result = await business.ExecuteAsync(request.ButtonId, request.EntityId, cancellationToken);
        if (result.GenerationPageId is { } pageId)
        {
            var (identity, confirmation) = RequireGenerationConfirmation();
            return Ok(await EnqueuePage(identity, confirmation, pageId, cancellationToken));
        }
        if (result.GenerationTableId is { } tableId)
        {
            var (identity, confirmation) = RequireGenerationConfirmation();
            return Ok(await EnqueueTable(identity, confirmation, tableId, cancellationToken));
        }
        return Ok(R<CompatibilityButtonResult>.Success(result));
    }

    // 首页沿用这些直调入口；具体动作仍必须由数据库按钮及服务端白名单共同确认。
    // action是MVC保留的动作必需值；用operation承载旧URL段，避免copy_page等被误判404。
    [HttpPost("api/admin/custom/config_table/{operation}")]
    [HttpPost("api/admin/custom/config_page/{operation}")]
    [HttpPost("api/admin/custom/config_column/{operation}")]
    [HttpPost("api/admin/custom/index/init_database")]
    public async Task<R<CompatibilityButtonResult>> Legacy(CancellationToken cancellationToken)
    {
        var id = await ReadLegacyId(cancellationToken);
        var route = Request.Path.Value![4..]; // 固定移除 /api，不能由请求体传入动作地址。
        return R<CompatibilityButtonResult>.Success(await business.ExecuteLegacyAsync(route, id, cancellationToken));
    }

    /// <summary>保留原直调请求。请求中的目录只用作已保存分组的比对值。</summary>
    [HttpPost("api" + CompatibilityButtonBusiness.CustomPageMenuRoute), RequestSizeLimit(8192)]
    public async Task<R<string>> CreateCustomPageMenu([FromQuery] string? id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? entity,
        [FromServices] MenuWorkbenchBusiness menus, CancellationToken token)
    {
        AgentRequestAuthentication.RequireWeb(HttpContext);
        var result = await business.CreateCustomPageMenuAsync(id, ReadCustomPageDirectory(entity), menus, token);
        return R<string>.Success(result.Configuration!.Message);
    }

    /// <summary>只读取原目录字段，实体正文的其他属性不参与菜单创建。</summary>
    private static string? ReadCustomPageDirectory(JsonElement? entity)
    {
        if (entity is not { ValueKind: JsonValueKind.Object } data) return null;
        var matches = data.EnumerateObject().Where(field => field.NameEquals("configFirstMenuId")).Take(2).ToArray();
        if (matches.Length == 0) return null;
        if (matches.Length != 1 || matches[0].Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new ArgumentException("一级菜单必须使用唯一的字符串标识。");
        return matches[0].Value.GetString();
    }

    /// <summary>首页旧按钮沿原 POST 入口处理所选页面，绑定和回读沿用在线助手。</summary>
    [HttpPost("api/admin/custom/config_page/generate_all"), RequestSizeLimit(4096)]
    public async Task<R<AssistantTaskView>> GeneratePage(CancellationToken cancellationToken)
    {
        var (identity, confirmation) = RequireGenerationConfirmation();
        if (Request.Query.Keys.Any(key => key != "id")) throw new InvalidOperationException("生成代码入口只接受页面标识。");
        var id = await ReadLegacyId(cancellationToken);
        var result = await business.ExecuteLegacyAsync("/admin/custom/config_page/generate_all", id, cancellationToken);
        var pageId = result.GenerationPageId ?? throw new InvalidOperationException("原单页生成按钮配置已变化。");
        return await EnqueuePage(identity, confirmation, pageId, cancellationToken);
    }

    /// <summary>原按表按钮沿用 POST，表及所属页范围由平台仓储和助手共同固定。</summary>
    [HttpPost("api/admin/custom/config_table/generate_all"), RequestSizeLimit(4096)]
    public async Task<R<AssistantTableGenerationView>> GenerateTable(CancellationToken cancellationToken)
    {
        var (identity, confirmation) = RequireGenerationConfirmation();
        if (Request.Query.Keys.Any(key => key != "id")) throw new InvalidOperationException("按表生成入口只接受表标识。");
        var id = await ReadLegacyId(cancellationToken);
        var result = await business.ExecuteLegacyAsync("/admin/custom/config_table/generate_all", id, cancellationToken);
        var tableId = result.GenerationTableId ?? throw new InvalidOperationException("原按表生成按钮配置已变化。");
        return await EnqueueTable(identity, confirmation, tableId, cancellationToken);
    }

    /// <summary>生成按钮的确认头使用原线上助手协议，网页身份和操作确认均来自本次请求。</summary>
    private (AuthenticatedIdentity Identity, (string RequestId, string Binding) Confirmation) RequireGenerationConfirmation()
    {
        var identity = AgentRequestAuthentication.RequireWeb(HttpContext).Identity;
        if (!identity.Actor.IsAdministrator || identity.GrantId is not null || identity.SessionId <= 0)
            throw new UnauthorizedAccessException("生成代码需要真实网页登录管理员。");
        return (identity, GenerationRequestController.ReadConfirmation(Request));
    }

    /// <summary>只传真实配置页、点击请求号及已批准绑定，生成助手负责冻结项目快照。</summary>
    private async Task<R<AssistantTaskView>> EnqueuePage(AuthenticatedIdentity identity,
        (string RequestId, string Binding) confirmation, string pageId, CancellationToken token)
    {
        var projects = HttpContext.RequestServices.GetRequiredService<GenerationAssistantProjectRequests>();
        var task = await projects.EnqueueAsync(identity, confirmation.RequestId, confirmation.Binding,
            GenerationAssistantQueue.SinglePageAction, token, pageId);
        Response.Headers.CacheControl = "private, no-store";
        return R<AssistantTaskView>.Success(task);
    }

    /// <summary>网页只提交已验证的表，逐页应用由固定绑定的助手推进。</summary>
    private async Task<R<AssistantTableGenerationView>> EnqueueTable(AuthenticatedIdentity identity,
        (string RequestId, string Binding) confirmation, string tableId, CancellationToken token)
    {
        var projects = HttpContext.RequestServices.GetRequiredService<GenerationAssistantProjectRequests>();
        var task = await projects.EnqueueTableAsync(identity, confirmation.RequestId, confirmation.Binding, tableId, token);
        Response.Headers.CacheControl = "private, no-store";
        return R<AssistantTableGenerationView>.Success(task);
    }

    /// <summary>旧 query、表单和 JSON 只解析对象 ID，保持原按钮输入约定。</summary>
    private async Task<string> ReadLegacyId(CancellationToken cancellationToken)
    {
        var id = Request.Query["id"].ToString();
        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(cancellationToken);
            if (form.Files.Count > 0 || form.Any(pair => pair.Value.Count != 1)) throw new InvalidOperationException("按钮表单参数无效。");
            if (form.Keys.Any(k => k != "id")) throw new InvalidOperationException("按钮别名只接受 id。");
            id = SelectId(id, form["id"].ToString());
        }
        else if (Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            using var json = await JsonDocument.ParseAsync(Request.Body, cancellationToken: cancellationToken);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                json.RootElement.EnumerateObject().Any(p => p.Name != "id") || json.RootElement.EnumerateObject().Count() > 1)
                throw new InvalidOperationException("按钮别名只接受唯一 id。");
            if (json.RootElement.TryGetProperty("id", out var field)) id = SelectId(id, field.ValueKind == JsonValueKind.String ? field.GetString() ?? "" : field.GetRawText());
        }
        return id;
    }

    /// <summary>原初始化别名使用与中央按钮相同的唯一ID解析、真实Web身份及跨库领域事务。</summary>
    [HttpPost("api/admin/custom/index/init_admin")]
    public async Task<IActionResult> InitializeAdmin(CancellationToken cancellationToken)
    {
        var id=await AdminAccountInitializationHttp.ReadTargetIdAsync(Request,cancellationToken);
        return await AdminAccountInitializationHttp.TryExecuteAsync(new(AdminAccountInitializationBusiness.ButtonId,id),HttpContext,cancellationToken)
            ??throw new InvalidOperationException("当前宿主尚未注册账号初始化事务入口。");
    }

    private static string SelectId(string query, string body)
    {
        if (query.Length > 0 && body.Length > 0 && query != body) throw new InvalidOperationException("按钮对象标识冲突。");
        return body.Length > 0 ? body : query;
    }
}
