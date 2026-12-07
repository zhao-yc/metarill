using Microsoft.Extensions.DependencyInjection;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime.Metadata;
using Microsoft.AspNetCore.Http;

namespace Metarill.Runtime.Security;

/// <summary>权限依据中间件建立的真实身份，页面/项目选择参数本身不授予权限。</summary>
public sealed class HttpRuntimeAuthorization : IRuntimeAuthorization, ISecurityIdentityAccessor
{
    private readonly IHttpContextAccessor accessor;private readonly MetadataRegistry registry;private readonly IServiceProvider? currentServices;
    // 仅供文件来源权限方法使用；普通请求身份和按钮/页面权限始终保留原快照。
    private readonly AsyncLocal<AuthenticatedIdentity?> currentFileIdentity=new();
    /// <summary>保留原双参数构造供只读/普通权限使用；锁后当前读仍须真实宿主提供服务。</summary>
    public HttpRuntimeAuthorization(IHttpContextAccessor accessor,MetadataRegistry registry):this(accessor,registry,null){}
    /// <summary>Scoped容器只延迟解析当前读协调器，避免授权器与身份访问器在构造时循环依赖。</summary>
    public HttpRuntimeAuthorization(IHttpContextAccessor accessor,MetadataRegistry registry,IServiceProvider? currentServices)
    {this.accessor=accessor;this.registry=registry;this.currentServices=currentServices;}
    /// <summary>分库请求只在平台授权锁仍有效时接受实际目标事务，其余请求沿用同事务证明。</summary>
    public Task RequireButtonCurrentAsync(string pageId,string buttonId,RuntimeActor actor,System.Data.Common.DbTransaction transaction,CancellationToken cancellationToken=default)
    {
        var services=currentServices??throw new NotSupportedException("宿主尚未接入按钮当前权限协调。");
        var execution=services.GetService<PlatformBusinessButtonExecutionGuard>();
        return execution is { HasSplitScope:true }
            ? execution.RequireCurrentAsync(pageId,buttonId,actor,transaction,cancellationToken)
            : services.GetRequiredService<SecurityRealmMutationGuard>().RequireBusinessButtonAsync(pageId,buttonId,actor,transaction,cancellationToken);
    }

    /// <summary>回调内使用当前文件来源身份，跨await及异常后恢复；不改变HttpContext或普通页面权限。</summary>
    public async Task WithButtonFileCurrentAsync(string pageId,string buttonId,RuntimeActor actor,System.Data.Common.DbTransaction transaction,Func<Task> action,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var services=currentServices??throw new NotSupportedException("宿主尚未接入按钮文件当前权限协调。");
        var execution=services.GetService<PlatformBusinessButtonExecutionGuard>();
        var identity=execution is { HasSplitScope:true }
            ? await execution.ReadFileIdentityAsync(pageId,buttonId,actor,transaction,cancellationToken)
            : await services.GetRequiredService<SecurityRealmMutationGuard>().ReadBusinessButtonFileIdentityAsync(pageId,buttonId,actor,transaction,cancellationToken);
        var previous=currentFileIdentity.Value;currentFileIdentity.Value=identity;
        try{await action();}finally{currentFileIdentity.Value=previous;}
    }
    public AuthenticatedIdentity RequireIdentity()=>accessor.HttpContext?.Items[typeof(AuthenticatedIdentity)] as AuthenticatedIdentity??throw new UnauthorizedAccessException("登录超时");
    public RuntimeActor RequireActor()=>RequireIdentity().Actor;
    /// <summary>超级角色必须来自本次真实Web身份并匹配当前项目及后台，不能由工作区选择或Agent声明扩权。</summary>
    public bool IsCurrentRealmSuper()
    {
        var identity=RequireIdentity();return identity.GrantId is null&&identity.IsRealmSuper&&!string.IsNullOrWhiteSpace(identity.PrincipalAdminTypeId)
            &&identity.Actor.ProjectId==identity.PrincipalProjectId&&identity.Actor.AdminTypeId==identity.PrincipalAdminTypeId;
    }
    /// <summary>普通业务按钮只要求实际按钮授权及发布归属，不暗中索要页面查询或修改权。</summary>
    public void RequireButtonPermission(string pageId,string buttonId)
    {
        var identity=RequireIdentity();
        try{BusinessButtonAuthorization.Require(identity,((ISecurityResourceRegistry)registry).PublishedCatalogs,pageId,buttonId,true);}
        catch(System.Security.SecurityException){throw new UnauthorizedAccessException("无此按钮访问权限。");}
    }
    /// <summary>原输入弹窗合并按钮和详情查询范围，普通按钮沿用自身范围。</summary>
    public ExactDataManageValues ResolveButtonExactDataManage(string pageId,string buttonId,string managerField)
    {
        var identity = RequireIdentity();
        try { return BusinessButtonAuthorization.ResolveScope(identity, ((ISecurityResourceRegistry)registry).PublishedCatalogs, pageId, buttonId, managerField, true); }
        catch (System.Security.SecurityException) { throw new UnauthorizedAccessException("无此按钮访问权限。"); }
    }
    /// <summary>先复用当前真实页面授权，再提供固定计划所需的窄匹配值。</summary>
    public ExactDataManageValues ResolveExactDataManage(string pageId,string operation,string managerField)
    {
        RequirePagePermission(pageId,operation);return ExactDataManageIdentity.Resolve(RequireIdentity(),pageId,operation,managerField);
    }
    /// <summary>文件来源查询不接受仅由选择页引用继承的权限。</summary>
    public void RequireFileSourcePagePermission(string pageId)=>RequirePagePermissionCore(pageId,"detail",true);
    /// <summary>先校验独立文件来源，再解析该来源自己的精确范围。</summary>
    public ExactDataManageValues ResolveFileSourceExactDataManage(string pageId,string managerField)
    {
        RequireFileSourcePagePermission(pageId);return ExactDataManageIdentity.ResolveFileSource(currentFileIdentity.Value??RequireIdentity(),pageId,managerField);
    }
    /// <summary>普通生成页保留原调用，授权用途只由宿主方法选择，不从HTTP接收。</summary>
    public void RequirePagePermission(string pageId,string operation)=>RequirePagePermissionCore(pageId,operation,false);
    /// <summary>同一项目/后台及动作检查使用用途对应的真实来源集合。</summary>
    private void RequirePagePermissionCore(string pageId,string operation,bool fileSource)
    {
        var identity=(fileSource?currentFileIdentity.Value:null)??RequireIdentity();var page=registry.FindPage(pageId)??throw new UnauthorizedAccessException("页面未登记。");
        if(identity.Actor.IsAdministrator)return;
        var table=registry.Platform.ConfigTables.Concat(registry.Demo.ConfigTables).FirstOrDefault(t=>t.Id==page.ConfigTableId);
        var safety=table is not null&&SecurityRealmMutationGuard.IsStandardSecurityTable(table.Id,table.TableName);
        var platformPage=registry.Platform.ConfigPages.Any(p=>p.Id==pageId);
        var commerce=platformPage&&table is not null&&IsLegacyCommercePage(page,table);
        if(platformPage&&!safety&&!commerce)throw new UnauthorizedAccessException("平台配置需要平台管理员权限。");
        if(table?.Extra.TryGetValue("scopeKind",out var scope)==true&&scope.GetString()=="global"&&!commerce)throw new UnauthorizedAccessException("全局目录需要管理员权限。");
        if((!safety&&page.YzProjectId!=identity.Actor.ProjectId)||page.YzProjectId!=identity.PrincipalProjectId||page.YzAdminTypeId!=identity.PrincipalAdminTypeId)throw new UnauthorizedAccessException("无此页面访问权限。");
        var action=PagePermissionAction.ForOperation(operation)??throw new UnauthorizedAccessException("操作类型无效。");
        if(PagePermissionAction.IsSeparateWrite(action) &&
            (table is null || !PageExcelPolicy.SupportsRecordTransfer(table) ||
                !(action=="is_copy" ? page.IsCopy==1 : PageExcelPolicy.CanImport(page))))
            throw new UnauthorizedAccessException("当前页面未开放此操作。");
        if(!PagePermissionAction.Has(identity,pageId,action,fileSource))throw new UnauthorizedAccessException("无此操作权限。");
    }

    /// <summary>商务原表共享物理行，访问继续检查固定原页、账号项目、后台及该页动作。</summary>
    private static bool IsLegacyCommercePage(PageMetadata page, TableMetadata table)
    {
        const string project = "1608097412978577409";
        if (page.YzProjectId != project || table.YzProjectId != project) return false;
        return (table.Id, table.TableName, page.Id) switch
        {
            ("2071000000000000005", "project_customer", "2071000000000001005") => true,
            ("2071000000000000004", "project_payment_record", "2116392805189423104") => true,
            ("2096805747525554176", "bank_account", "2096805747772825601") => true,
            ("2096805771093348352", "bank_transaction", "2096805771277705217") => true,
            _ => false
        };
    }
    public RuntimeActor RequireAdministrator()
    {
        var actor=RequireActor();if(!actor.IsAdministrator)throw new UnauthorizedAccessException("需要平台管理员权限。");return actor;
    }
}
