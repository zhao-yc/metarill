namespace Metarill.Core.Metadata;

/// <summary>自定义页面只公开明确启用的原动作，无全功能、复制、导入或继承动作。</summary>
public static class CustomPagePermissionPolicy
{
    public const string Query = "is_query", Create = "is_new", Update = "is_update",
        Delete = "is_delete", Export = "is_export";
    public static IReadOnlyList<string> Fields { get; } = Array.AsReadOnly(new[] { Query, Create, Update, Delete, Export });

    public static string[] Actions(CustomPageMetadata page)
    {
        var result = new List<string>(5);
        if (page.IsQuery == 1) result.Add(Query);
        if (page.IsNew == 1) result.Add(Create);
        if (page.IsUpdate == 1) result.Add(Update);
        if (page.IsDelete == 1) result.Add(Delete);
        if (page.IsExport == 1) result.Add(Export);
        return result.ToArray();
    }
}
