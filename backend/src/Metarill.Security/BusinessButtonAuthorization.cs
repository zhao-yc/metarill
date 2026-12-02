using System.Security;
using Metarill.Core.Security;

namespace Metarill.Runtime.Security;

/// <summary>平台和独立应用共用按钮授权，原输入弹窗额外核对实际所属页的查询权限。</summary>
public static class BusinessButtonAuthorization
{
    /// <summary>宿主固定选择平台身份支持；页面和按钮必须唯一绑定，普通身份只使用本请求已计算的实际按钮授权。</summary>
    public static void Require(AuthenticatedIdentity identity,IReadOnlyList<SecurityResourceCatalog> catalogs,string pageId,string buttonId,bool platformHost) =>
        RequireResource(identity,catalogs,pageId,buttonId,platformHost);

    /// <summary>完成实际授权后，按已发布按钮决定是否合并所属页的查询范围。</summary>
    public static ExactDataManageValues ResolveScope(AuthenticatedIdentity identity, IReadOnlyList<SecurityResourceCatalog> catalogs,
        string pageId, string buttonId, string managerField, bool platformHost)
    {
        var button = RequireResource(identity, catalogs, pageId, buttonId, platformHost);
        return ExactDataManageIdentity.ResolveRequired(identity, RequiresExactScope(identity, button), managerField);
    }

    /// <summary>按钮和原弹窗详情共用后台账号匹配值。弹窗与文件来源都只认直接查询和真实父子页授权。</summary>
    internal static bool RequiresExactScope(AuthenticatedIdentity identity, SecurityButtonResource button) =>
        identity.ExactDataManageButtonIds.Contains(button.Id) ||
        button.RequiresDetailQuery &&
            (identity.FileExactDataManagePermissions ?? identity.ExactDataManagePermissions).Contains(button.PageId + ":is_query");

    /// <summary>返回通过授权的发布资源，供现有锁后权限和范围复核重用。</summary>
    internal static SecurityButtonResource RequireResource(AuthenticatedIdentity identity,
        IReadOnlyList<SecurityResourceCatalog> catalogs, string pageId, string buttonId, bool platformHost)
    {
        var pages=catalogs.SelectMany(catalog=>catalog.Pages.Where(page=>page.ProjectId==catalog.ProjectId&&page.Id==pageId)).ToArray();
        var buttons=catalogs.SelectMany(catalog=>catalog.Buttons.Where(button=>button.Id==buttonId).Select(button=>(Catalog:catalog,Button:button))).ToArray();
        if(pages.Length!=1||buttons.Length!=1||buttons[0].Button.PageId!=pageId||buttons[0].Catalog.ProjectId!=pages[0].ProjectId)throw Denied();
        // 平台管理员保持原宿主特权；独立应用即使收到此标志也拒绝，不能把业务super变成平台身份。
        var button = buttons[0].Button;
        if(identity.Actor.IsAdministrator){if(platformHost)return button;throw Denied();}
        var page=pages[0];
        if(identity.Actor.ProjectId!=identity.PrincipalProjectId||identity.Actor.AdminTypeId!=identity.PrincipalAdminTypeId
            ||page.ProjectId!=identity.PrincipalProjectId||page.AdminTypeId!=identity.PrincipalAdminTypeId||!identity.ButtonIds.Contains(buttonId))throw Denied();
        if (button.RequiresDetailQuery && !PagePermissionAction.Has(identity, pageId, "is_query", fileSource: true)) throw Denied();
        return button;
    }
    /// <summary>固定提示不回显目录、账号或匹配值，由宿主保持既有无权状态协议。</summary>
    private static SecurityException Denied()=>new("无此按钮访问权限。");
}
