namespace Metarill.Runtime.Security;

/// <summary>平台、独立宿主和锁后守卫共用实际页面动作及历史全功能授权。</summary>
public static class PagePermissionAction
{
    public static string? ForOperation(string operation) => operation switch
    {
        "list" or "detail" or "count" or "options" => "is_query",
        "create" => "is_new", "update" => "is_update", "delete" => "is_delete",
        "export" => "is_export", "copy" => "is_copy", "import" => "is_import",
        _ => null
    };

    public static bool IsSeparateWrite(string action) => action is "is_copy" or "is_import";

    /// <summary>先采用当前动作和直接全功能授权，历史父页全功能仅用于复制、导入。</summary>
    public static bool Has(AuthenticatedIdentity identity, string pageId, string action, bool fileSource = false)
    {
        var permissions = fileSource ? identity.FileQueryPermissions ?? identity.Permissions : identity.Permissions;
        var all = pageId + ":is_all";
        return permissions.Contains(pageId + ":" + action) || permissions.Contains(all) ||
            !fileSource && IsSeparateWrite(action) && identity.InheritedAllPermissions.Contains(all);
    }
}
