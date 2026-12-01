using System.Globalization;
using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Runtime.Security;

/// <summary>仅公开授权所需的页面归属、原内部路由、动作和按钮标识。</summary>
public sealed record SecurityCustomPageResource(string Id, string ProjectId, string AdminTypeId, string Route,
    IReadOnlyList<string> Actions, IReadOnlyList<string> ButtonIds)
{
    /// <summary>冻结包与平台当前读共用投影，只有真实归属、内部路由和单一关联才形成可用资源。</summary>
    public static IReadOnlyList<SecurityCustomPageResource> Project(MetadataCatalog catalog, string? adminTypeId = null)
    {
        var admins = catalog.YzAdminTypes.Where(admin => admin.YzProjectId == catalog.YzProjectId)
            .Select(admin => admin.Id).ToHashSet(StringComparer.Ordinal);
        var generated = catalog.ConfigPages.Select(page => page.Id).ToHashSet(StringComparer.Ordinal);
        var buttons = catalog.ConfigButtons.Where(button => button.ValueKind == JsonValueKind.Object)
            .Where(button => PositiveId(Text(button, "id"))).GroupBy(button => Text(button, "id"), StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Single())
            .Where(button => Text(button, "yzProjectId") == catalog.YzProjectId && PositiveId(Text(button, "configCustomPageId")) &&
                EmptyId(Text(button, "configPageId")) && EmptyId(Text(button, "configTableId")))
            .ToLookup(button => Text(button, "configCustomPageId"), StringComparer.Ordinal);
        var result = new List<SecurityCustomPageResource>();
        foreach (var group in catalog.ConfigCustomPages.GroupBy(page => page.Id, StringComparer.Ordinal))
        {
            if (group.Count() != 1) continue;
            var page = group.Single();
            if (page.YzProjectId != catalog.YzProjectId || !PositiveId(page.Id) || generated.Contains(page.Id) ||
                !PositiveId(page.YzAdminTypeId) || (adminTypeId is null ? !admins.Contains(page.YzAdminTypeId) : page.YzAdminTypeId != adminTypeId) ||
                !MetadataValidation.IsCustomPagePath(page.PagePath)) continue;
            var actions = CustomPagePermissionPolicy.Actions(page);
            var ownedButtons = buttons[page.Id].Where(button =>
            {
                var declared = Text(button, "yzAdminTypeId");
                return EmptyId(declared) || declared == page.YzAdminTypeId;
            }).Select(button => Text(button, "id")).Order(StringComparer.Ordinal).ToArray();
            if (actions.Length > 0 || ownedButtons.Length > 0)
                result.Add(new(page.Id, page.YzProjectId, page.YzAdminTypeId, page.PagePath.TrimStart('/'),
                    Array.AsReadOnly(actions), Array.AsReadOnly(ownedButtons)));
        }
        return result.AsReadOnly();
    }

    /// <summary>完整包在输出前识别配置错误。没有动作或按钮的原登记仍可保留为导航元数据。</summary>
    public static void ValidateForPublication(MetadataCatalog catalog)
    {
        var resources = Project(catalog);
        var ids = resources.Select(page => page.Id).ToHashSet(StringComparer.Ordinal);
        var buttons = resources.SelectMany(page => page.ButtonIds).ToHashSet(StringComparer.Ordinal);
        if (catalog.ConfigCustomPages.Any(page => CustomPagePermissionPolicy.Actions(page).Length > 0 && !ids.Contains(page.Id)) ||
            catalog.ConfigButtons.Any(button => HasCustomOwner(button) && !buttons.Contains(Text(button, "id"))))
            throw new InvalidOperationException("自定义授权页或按钮的发布项目、后台、路由或关联无效。");
    }

    /// <summary>已有自定义关联的按钮不能按普通生成页按钮投影。</summary>
    public static bool HasCustomOwner(JsonElement button) => !EmptyId(Text(button, "configCustomPageId"));
    internal static string Text(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var property) ? property.ToString() : "";
    private static bool EmptyId(string value) => value is "" or "0";
    private static bool PositiveId(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        value == id.ToString(CultureInfo.InvariantCulture);
}
