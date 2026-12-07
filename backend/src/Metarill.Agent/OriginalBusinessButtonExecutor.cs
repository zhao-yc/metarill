using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Core.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Metarill.Runtime.Agent;

/// <summary>保留原前端按钮正文；实体与可见规则均不能选择服务端动作或权限。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OriginalBusinessButtonRequest(string ButtonId, string? EntityId, JsonElement? Entity = null, string? VisibleScheme = null,
    string? VisibleRuleJson = null, string? ParentId = null, JsonElement? Values = null, string? PreviewToken = null)
{
    internal bool HasDialogArguments => ParentId is not null || Values is not null || PreviewToken is not null;
}

/// <summary>手写业务显式注册原按钮及固定发布路径。</summary>
public interface IOriginalBusinessButtonHandler
{
    string ButtonId { get; }
    string Path { get; }
    /// <summary>执行器先验证记录范围。处理器负责同事务当前授权、业务状态及预览版本校验。</summary>
    Task<IActionResult> ExecuteAsync(OriginalBusinessButtonRequest request, CancellationToken cancellationToken);
}

/// <summary>预览路径由已发布按钮绑定，只调用同应用内显式注册的只读业务处理器。</summary>
public interface IOriginalBusinessButtonPreviewHandler
{
    string ButtonId { get; }
    string Path { get; }
    Task<R<JsonElement?>> PreviewAsync(OriginalBusinessButtonRequest request, CancellationToken cancellationToken);
}

/// <summary>原中央按钮只分发到唯一手写处理器，先验证真实Web身份、按钮和生成记录范围。</summary>
public sealed class OriginalBusinessButtonExecutor(IAgentHostResources resources, IRuntimeAuthorization authorization,
    IServiceProvider services, IActionDescriptorCollectionProvider actions, IEnumerable<IOriginalBusinessButtonHandler> handlers,
    IBusinessButtonExecutionGuard execution, IEnumerable<IOriginalBusinessButtonPreviewHandler>? previews = null)
{
    /// <summary>仅声明的手写按钮进入此分支；平台配置按钮继续原数据库白名单。</summary>
    public bool IsRegistered(string buttonId) => handlers.Any(handler => handler.ButtonId == buttonId);

    /// <summary>按当前发布配置及记录范围准备弹窗。预览失败沿用业务原回执。</summary>
    public async Task<IActionResult> PrepareInputAsync(OriginalBusinessButtonRequest request, HttpContext context, CancellationToken cancellationToken = default)
    {
        var (button, _) = RequireButton(request.ButtonId, context);
        var dialog = button.InputDialog ?? throw new BusinessRuleException("当前按钮未启用输入弹窗，请刷新页面");
        if (request.Values is not null || request.PreviewToken is not null)
            throw new BusinessRuleException("准备输入弹窗只接受记录标识");
        var scoped = await RequireRecordAsync(button, request, context);
        var confirm = button.ConfirmationRequired
            ? JavaWhitespace.IsBlank(button.ConfirmationMessage) ? "您确定" + button.Name + "吗？" : button.ConfirmationMessage
            : "";
        var result = new Dictionary<string, object?> { ["dialog"] = dialog, ["confirmMsg"] = confirm };
        if (dialog.PreviewPath is not null)
        {
            var matches = (previews ?? []).Where(handler => handler.ButtonId == button.Id && handler.Path == dialog.PreviewPath).ToArray();
            if (matches.Length != 1) throw new BusinessRuleException("当前按钮的预览处理器未正确注册");
            var preview = await matches[0].PreviewAsync(scoped, cancellationToken);
            if (preview is null) return EmptyReply();
            if (preview.Code != 200) return new OkObjectResult(preview);
            if (preview.Data is not { ValueKind: JsonValueKind.Object } data)
                throw new BusinessRuleException("按钮预览内容无效");
            if (data.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "path")
                return new OkObjectResult(preview);
            if (!data.TryGetProperty("previewToken", out var token) || token.ValueKind != JsonValueKind.String || JavaWhitespace.IsBlank(token.GetString()) ||
                !data.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array ||
                lines.EnumerateArray().Any(line => line.ValueKind != JsonValueKind.String))
                throw new BusinessRuleException("按钮预览内容无效");
            result["lines"] = lines;
            result["previewToken"] = token;
        }
        return new OkObjectResult(R<object>.Success(result));
    }

    /// <summary>发布按钮决定页面与路径，提交时重验授权和实际行。输入只通过已发布的字段协议。</summary>
    public async Task<IActionResult> ExecuteAsync(OriginalBusinessButtonRequest request, HttpContext context, CancellationToken cancellationToken = default)
    {
        var (button, handler) = RequireButton(request.ButtonId, context);
        var scoped = await RequireRecordAsync(button, request, context);
        if (button.InputDialog is { } dialog)
        {
            if (dialog.PreviewPath is null && scoped.PreviewToken is not null)
                throw new BusinessRuleException("按钮配置已变更，请刷新页面");
            // 原提交先报告字段错误，再检查预览令牌。令牌原文仍由业务处理器验证。
            scoped = scoped with { Values = dialog.ValidateValues(scoped.Values) };
            if (dialog.PreviewPath is not null && JavaWhitespace.IsBlank(scoped.PreviewToken))
                throw new BusinessRuleException("请先预览并确认操作");
        }
        var result = await execution.ExecuteAsync(button.Page.ProjectId, button.Id,
            () => handler.ExecuteAsync(scoped, cancellationToken), cancellationToken);
        return !context.Response.HasStarted && IsEmptySuccess(result, context.Response.StatusCode) ? EmptyReply() : result;
    }

    /// <summary>恢复原中央转发遇到空业务回执时的提示，已开始响应的处理器继续拥有自己的回执。</summary>
    private static OkObjectResult EmptyReply() => new(R<object>.Error("按钮执行失败：返回内容为空"));

    /// <summary>只处理没有业务响应体的成功结果，权限状态和有效业务回执继续交给宿主。</summary>
    private static bool IsEmptySuccess(IActionResult? result, int responseStatus)
    {
        var status = (result as IStatusCodeActionResult)?.StatusCode ?? responseStatus;
        if (status is < 200 or >= 300) return false;
        if (status is StatusCodes.Status204NoContent or StatusCodes.Status205ResetContent) return true;
        return result switch
        {
            null or EmptyResult or StatusCodeResult => true,
            ObjectResult { Value: null } or JsonResult { Value: null } => true,
            ObjectResult { Value: string text } => string.IsNullOrWhiteSpace(text),
            ContentResult content => string.IsNullOrWhiteSpace(content.Content),
            _ => false
        };
    }

    /// <summary>发布定义和手写路径必须一致，普通 Web 按钮不接受 Agent 身份。</summary>
    private (AgentPublishedButton Button, IOriginalBusinessButtonHandler Handler) RequireButton(string buttonId, HttpContext context)
    {
        var identity = services.GetService(typeof(ISecurityIdentityAccessor)) is ISecurityIdentityAccessor accessor
            ? accessor.RequireIdentity() : throw new UnauthorizedAccessException("原按钮执行需要真实Web身份。");
        if (identity.GrantId is not null || context.Items[typeof(AgentRequestIdentity)] is AgentRequestIdentity { Kind: "agent" } ||
            identity.Actor != authorization.RequireActor()) throw new UnauthorizedAccessException("原按钮执行需要真实Web身份。");
        var matches = handlers.Where(handler => handler.ButtonId == buttonId).ToArray();
        if (matches.Length != 1) throw new NotSupportedException("业务按钮未注册或存在重复处理器。");
        var button = resources.AgentCatalog.FindButton(buttonId) ?? throw new NotSupportedException("业务按钮未发布或当前可见规则尚不支持。");
        if (button.Page.ProjectId != identity.Actor.ProjectId || matches[0].Path != button.Path)
            throw new UnauthorizedAccessException("业务按钮与发布路径不匹配。");
        authorization.RequireButtonPermission(button.Page.Id, button.Id);
        if (button.Visibility == "VisibleWhenWritable") authorization.RequirePagePermission(button.Page.Id, "update");
        return (button, matches[0]);
    }

    /// <summary>按发布记录范围核对父键；输入弹窗额外要求已保存记录和页面查询权限。</summary>
    private async Task<OriginalBusinessButtonRequest> RequireRecordAsync(AgentPublishedButton button, OriginalBusinessButtonRequest request, HttpContext context)
    {
        const string scopeError = "按钮的父记录标识与当前页面范围不一致";
        var input = button.InputDialog is not null;
        var query = context.Request.Query;
        if (input)
        {
            if (button.Page.IsFunctionTable || request.Entity is { ValueKind: not JsonValueKind.Null })
                throw new BusinessRuleException("输入弹窗只接受已保存记录的标识及已配置字段");
            // 父键沿用原 Java 判空规则，保留原文交给生成服务验证类型和父范围。
            if (query.ContainsKey("parentId") ||
                (button.Page.RequiresParent ? JavaWhitespace.IsBlank(request.ParentId) : !string.IsNullOrEmpty(request.ParentId)))
                throw new BusinessRuleException(scopeError);
            authorization.RequirePagePermission(button.Page.Id, "detail");
            request = request with { Entity = null, VisibleScheme = null, VisibleRuleJson = null };
        }
        else
        {
            RejectUnexpectedInput(request);
            if (button.Page.RequiresParent)
            {
                // 普通按钮保留原正文。只接受 URL 中的单个父键，并把验证过的同一值交给业务处理器。
                if (button.Page.IsFunctionTable || query.Count != 1 || !query.TryGetValue("parentId", out var parents) ||
                    parents.Count != 1 || JavaWhitespace.IsBlank(parents[0]))
                    throw new BusinessRuleException(scopeError);
                request = request with { ParentId = parents[0] };
            }
            else if (query.ContainsKey("parentId")) throw new BusinessRuleException(scopeError);
        }
        long id = 0;
        if (!button.Page.IsFunctionTable)
        {
            // 原按钮把未选记录作为业务提示，非空标识仍须通过规范整数校验。
            if (string.IsNullOrWhiteSpace(request.EntityId)) throw new BusinessRuleException("当前记录ID不能为空");
            id = CanonicalId(request.EntityId);
        }
        else if (!string.IsNullOrEmpty(request.EntityId)) throw new ArgumentException("功能表按钮不接受实体ID。");
        if (request.Entity is { } entity && entity.ValueKind != JsonValueKind.Null)
        {
            if (entity.ValueKind != JsonValueKind.Object) throw new ArgumentException("按钮实体必须是对象。");
            var keys = entity.EnumerateObject().Where(value => value.Name.Equals("id", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (keys.Length > 1 || keys.Length == 1 && (keys[0].Name != "id" ||
                CanonicalId(keys[0].Value.ValueKind == JsonValueKind.String ? keys[0].Value.GetString() : keys[0].Value.GetRawText()) != id))
                throw new ArgumentException("按钮对象标识冲突。");
        }
        if (!button.Page.IsFunctionTable)
        {
            var registered = actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToArray();
            if (!AgentActionBinding.TryRecordAccess(button, registered, out var access, out var reader))
                throw new NotSupportedException("业务按钮缺少唯一的正式生成记录入口。");
            if (!await AgentActionBinding.ValidateRecordIfPresentAsync(
                button, access!, reader!, id, request.ParentId, context, authorization))
            {
                // 范围查询无结果时沿用各按钮的原提示，并统一处理消失、删除及移出可见范围。
                throw new BusinessRuleException(input || button.Page.RequiresParent ? "当前记录不存在或无权限" : "当前记录不存在或已删除");
            }
        }
        return request;
    }

    /// <summary>旧按钮分发不能消费输入弹窗的父键、字段或预览版本。</summary>
    public static void RejectUnexpectedInput(OriginalBusinessButtonRequest request)
    {
        if (request.HasDialogArguments) throw new BusinessRuleException("按钮配置已变更，请刷新页面");
    }

    /// <summary>原字符串ID不经浮点；拒绝非正数、指数表示及相互冲突的实体来源。</summary>
    private static long CanonicalId(string? raw) => long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
        id > 0 && raw == id.ToString(CultureInfo.InvariantCulture) ? id : throw new ArgumentException("按钮对象标识无效。");
}
