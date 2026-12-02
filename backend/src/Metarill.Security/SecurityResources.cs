using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Runtime.Security;

/// <summary>宿主提供认证所需的窄发布声明，不包含连接、SQL或平台编辑能力。</summary>
public interface ISecurityResourceRegistry
{
    IReadOnlyList<SecurityResourceCatalog> PublishedCatalogs { get; }
    /// <summary>只有宿主声明的真实平台后台可产生平台管理员身份。</summary>
    bool IsPlatformRealm(string projectId,string adminTypeId);
    /// <summary>未显式装配Agent的宿主继续只接受平台身份域；应用须从可信固定目录声明签发后台。</summary>
    bool IsAgentRealm(string projectId,string adminTypeId)=>IsPlatformRealm(projectId,adminTypeId);
    /// <summary>新宿主只声明固定计划中唯一账号匹配字段；null保留旧宿主的后台行兼容路径，空字符串表示计划未配置。</summary>
    string? ExactDataManageManagerField(string projectId,string adminTypeId)=>null;
}

/// <summary>平台可用同项目当前读收紧已发布自定义授权。完整包资源已冻结，不需要配置表。</summary>
public interface ISecurityCurrentCustomPages
{
    Task<IReadOnlyList<SecurityCustomPageResource>> ReadCurrentCustomPagesAsync(Metarill.Runtime.Persistence.SqlRowStore store,
        string projectId,string adminTypeId,CancellationToken cancellationToken);
}

/// <summary>普通认证和锁后决策共用的窄资源投影；调用方负责使用正确的已发布或当前读来源。</summary>
public sealed record SecurityResourceCatalog(string ProjectId,IReadOnlyList<SecurityTableResource> Tables,
    IReadOnlyList<SecurityPageResource> Pages,IReadOnlyList<SecurityMenuResource> Menus,IReadOnlyList<SecurityButtonResource> Buttons)
{
    /// <summary>仅宿主从可信目录编译的同后台关系；旧宿主未声明时不提供继承。</summary>
    public IReadOnlyList<PagePermissionInheritanceLink> Inheritance {get;init;}=[];
    /// <summary>手写页和按钮只进入专用授权目录，不能成为生成CRUD、文件来源或选择页继承资源。</summary>
    public IReadOnlyList<SecurityCustomPageResource> CustomPages { get; init; } = [];
}

/// <summary>表身份只用于与已发布物理表交集，不携带字段、连接或查询定义。</summary>
public sealed record SecurityTableResource(string Id,string TableName);

/// <summary>页面只携带固定归属和动作开关；具体路由、范围和输入仍由原Service验证。</summary>
public sealed record SecurityPageResource(string Id,string TableId,string ProjectId,string AdminTypeId,
    bool CanCreate,bool CanUpdate,bool CanDelete,bool CanExport,bool CanCopy=false,bool CanImport=false);

/// <summary>菜单显示授权只以真实项目、后台和已发布ID取交集。</summary>
public sealed record SecurityMenuResource(string Id,string ProjectId,string AdminTypeId);

/// <summary>按钮绑定固定页面，菜单显示不能替代按钮或页面动作权限。</summary>
public sealed record SecurityButtonResource(string Id,string PageId)
{
    /// <summary>仅原输入弹窗同时使用所属页的查询权限和精确范围。</summary>
    public bool RequiresDetailQuery { get; init; }

    /// <summary>从可信按钮配置提取授权需要的布尔标记，目录不保留动作路径或弹窗内容。</summary>
    public static SecurityButtonResource FromMetadata(JsonElement button) =>
        new(button.GetProperty("id").ToString(), button.TryGetProperty("configPageId", out var page) ? page.ToString() : "")
        {
            RequiresDetailQuery = button.TryGetProperty("actionType", out var action) && action.ToString() == "1" &&
                button.TryGetProperty("sql", out var sql) && ButtonInputAction.IsDefinition(sql.ToString())
        };
}
