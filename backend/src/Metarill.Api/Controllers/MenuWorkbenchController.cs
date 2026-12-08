using Metarill.Core.Contracts;
using Metarill.Data;
using Metarill.Runtime;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Data.Common;
using System.Text.Json;

namespace Metarill.Api.Controllers;
public sealed record MenuScopeRequest(string ProjectId,string? AdminTypeId);
[ApiController,Route("api/admin/custom/menu_workbench")]
public sealed class MenuWorkbenchController(MenuWorkbenchBusiness business,SqlRowStore store,
    HttpRuntimeAuthorization authorization,ILogger<MenuWorkbenchController> logger):ControllerBase
{
    [HttpPost("projects")]public async Task<R<object>> Projects(CancellationToken cancellationToken)
    {authorization.RequireAdministrator();return R<object>.Success((await store.ReadAsync("yz_project",cancellationToken:cancellationToken)).Select(p=>new{id=SqlRowStore.Text(p,"id"),name=SqlRowStore.Text(p,"name"),isV8=true}));}
    [HttpPost("snapshot")]public async Task<R<object>> Snapshot(MenuScopeRequest request,CancellationToken cancellationToken)=>R<object>.Success(await business.SnapshotAsync(request.ProjectId,request.AdminTypeId,cancellationToken));
    [HttpPost("save")]public async Task<R<object>> Save(MenuSaveRequest request,CancellationToken cancellationToken)=>R<object>.Success(await business.SaveAsync(request,cancellationToken:cancellationToken));
    [HttpPost("delete")]public async Task<R<object>> Delete(MenuSaveRequest request,CancellationToken cancellationToken)=>R<object>.Success(await business.SaveAsync(request,true,cancellationToken));

    /// <summary>保留原菜单排序 POST 的打开、读取与变更批量保存协议。</summary>
    [HttpPost("~/api/admin/custom/config_first_menu/menu_sort")]
    [RequestSizeLimit(1024 * 1024)]
    public async Task<R<object>> Sort([FromQuery] string id, [FromQuery] string? action, [FromQuery] string? projectId,
        [FromQuery] string? adminTypeId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] JsonElement? body,
        CancellationToken token)
    {
        // 只有已登录的网页账号使用原排序权限提示，Agent 和失效会话沿宿主原认证路径。
        var identity = authorization.RequireIdentity();
        if (identity.GrantId is null && !identity.Actor.IsAdministrator)
            return R<object>.Error("没有菜单排序权限");
        authorization.RequireAdministrator();
        try
        {
            object data = action switch
            {
                null => await business.OpenMenuSortAsync(id, projectId, adminTypeId, token),
                "list" => await business.ListMenuSortAsync(id, projectId, adminTypeId, token),
                "save" when body is { ValueKind: JsonValueKind.Array } changes => await business.SaveMenuSortAsync(id, projectId,
                    adminTypeId, changes.Deserialize<List<MenuSortChange?>>(JsonDefaults.Options)!, token),
                "save" => throw new BusinessRuleException("请提交菜单排序变更数组。"),
                _ => throw new BusinessRuleException("菜单排序操作无效。")
            };
            // 原按钮保存成功返回空数据，现工作台携带显式范围时需要通知对应的导航。
            return R<object>.Success(action == "save" && projectId is null ? null : data);
        }
        catch (DbException error) when (!token.IsCancellationRequested &&
            (action != "save" || DatabaseSession.WasRolledBackBeforeCommit(error)))
        {
            // 读取可以重试，保存须确认未提交且已回滚，驱动诊断只写服务端日志。
            logger.LogError(error, "菜单排序读写失败，追踪标识 {TraceId}", HttpContext.TraceIdentifier);
            return R<object>.Error("菜单排序读写失败，请稍后重试");
        }
    }
}
