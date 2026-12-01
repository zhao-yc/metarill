namespace Metarill.Core.Metadata;

/// <summary>自定义页面只公开明确启用的原动作，无全功能、复制、导入或继承动作。</summary>
public static class CustomPagePermissionPolicy
{
    public static string[] Actions(CustomPageMetadata page)
    {
        var result = new List<string>(5);
        if (page.IsQuery == 1) result.Add("is_query");
        if (page.IsNew == 1) result.Add("is_new");
        if (page.IsUpdate == 1) result.Add("is_update");
        if (page.IsDelete == 1) result.Add("is_delete");
        if (page.IsExport == 1) result.Add("is_export");
        return result.ToArray();
    }
}
