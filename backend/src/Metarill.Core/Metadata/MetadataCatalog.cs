using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Metarill.Core.Metadata;

/// <summary>平台与生成器共享的版本化元数据；扩展字段保留原 uni-app 配置能力。</summary>
public sealed class MetadataCatalog
{
    public int SchemaVersion { get; set; } = 1;
    public string BackendTarget { get; set; } = "csharp";
    public string YzProjectId { get; set; } = "1608097412978577409";
    public string YzProjectName { get; set; } = "Metarill";
    /// <summary>生成页面沿用项目主色，未配置时与原平台uni.scss一致。</summary>
    public string PrimaryColor { get; set; } = "#0ab3ad";
    public string DatabaseProvider { get; set; } = "mysql";
    public List<TableMetadata> ConfigTables { get; set; } = [];
    public List<ColumnMetadata> ConfigColumns { get; set; } = [];
    public List<PageMetadata> ConfigPages { get; set; } = [];
    public List<PageColumnMetadata> ConfigPageColumns { get; set; } = [];
    public List<AdminTypeMetadata> YzAdminTypes { get; set; } = [];
    public List<MenuMetadata> ConfigMenus { get; set; } = [];
    public List<CustomPageMetadata> ConfigCustomPages { get; set; } = [];
    public List<JsonElement> ConfigButtons { get; set; } = [];
    public List<JsonElement> ConfigChildren { get; set; } = [];
    public List<JsonElement> ConfigIndexes { get; set; } = [];
    public List<JsonElement> ConfigIndexColumns { get; set; } = [];

    /// <summary>独立元数据省略筛选总开关时，按照实际页面字段决定缺省值。</summary>
    public bool HasListFilterFields(string pageId) =>
        ConfigPageColumns.Any(field => field.ConfigPageId == pageId && field.IsListFilterEnabled());
}
public class MetadataRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string YzProjectId { get; set; } = "";
    public int SortNo { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement> Extra { get; set; } = [];
}
public sealed class TableMetadata : MetadataRecord
{
    public string TableName { get; set; } = "";
    public int IsFunctionTable { get; set; }
    public int IsView { get; set; }
    public int IsRongyu { get; set; } = 1;
}
public sealed class ColumnMetadata : MetadataRecord
{
    public string ConfigTableId { get; set; } = "";
    public string ColumnName { get; set; } = "";
    public string ColumnType { get; set; } = "";
    public string ColumnLength { get; set; } = "";
    public string LogicalType { get; set; } = "string";
    public int IsDbNotNull { get; set; }
    public int IsVirtualColumn { get; set; }
    public int Precision { get; set; } = 18;
    public int Scale { get; set; } = 2;
    public string ControlKind { get; set; } = "";
    public string ControlDetail { get; set; } = "";
    private string defaultValue = "";
    /// <summary>旧元数据可能显式存 null，统一按未配置处理。二进制的零字节字面量继续保留。</summary>
    [AllowNull]
    public string DefaultValue
    {
        get => defaultValue;
        set => defaultValue = value ?? "";
    }
    /// <summary>显式空串默认值和旧配置的空白默认值分开记录。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int IsEmptyStringDefault { get; set; }
    public string LinkConfigTableId { get; set; } = "";
}
public sealed class PageMetadata : MetadataRecord
{
    public const int DefaultPageSize = 15;
    public const int DefaultMobileListLayout = 1;

    public string ConfigTableId { get; set; } = "";
    public string YzAdminTypeId { get; set; } = "";
    public int IsNew { get; set; } = 1;
    public int IsSave { get; set; } = 1;
    public int IsDelete { get; set; } = 1;
    public int IsCopy { get; set; }
    public int IsImport { get; set; }
    public int IsExport { get; set; }
    public int PageSize { get; set; } = DefaultPageSize;
    public string OrderBy { get; set; } = "";
    public string WhereSql { get; set; } = "";

    /// <summary>原列表详情入口独立于修改开关。仅省略该设置时沿用默认开启。</summary>
    public bool AllowsListDetail() =>
        !Extra.TryGetValue("isEdit", out var value) || value.ValueKind == JsonValueKind.True || value.ToString() == "1";

    /// <summary>显式空值与关闭等价。只有独立元数据省略开关时才沿用筛选字段缺省。</summary>
    public bool AllowsListSearch(bool hasFilterFields) =>
        Extra.TryGetValue("isSearch", out var value) ? value.ValueKind == JsonValueKind.True || value.ToString() == "1" : hasFilterFields;

    /// <summary>列表页脚、后端聚合及发布核对共享原统计总开关。</summary>
    public bool HasListStatistics() =>
        Extra.TryGetValue("isSum", out var value) && (value.ValueKind == JsonValueKind.True || value.ToString() == "1");

    /// <summary>移动列表继续使用配置指定的原模板，省略时沿用普通列表。</summary>
    public int MobileListLayout() => int.TryParse(Extra.GetValueOrDefault("mobileListPageStyleType").ToString(), out var layout)
        ? layout : DefaultMobileListLayout;
}
public sealed class PageColumnMetadata : MetadataRecord
{
    public string ConfigPageId { get; set; } = "";
    public string ConfigColumnId { get; set; } = "";
    public string ColumnName { get; set; } = "";
    public int IsEdit { get; set; } = 1;
    public int IsShow { get; set; } = 1;
    public int IsRequired { get; set; }

    /// <summary>实际发布的列表开关优先，旧配置沿用 IsShow。</summary>
    public bool IsVisibleInGrid() => IsEnabled("isInGrid", IsShow);

    /// <summary>实际发布的详情开关优先，旧配置沿用 IsEdit。</summary>
    public bool IsVisibleInEdit() => IsEnabled("isInEdit", IsEdit);

    /// <summary>生成写入字段和附件编辑入口共用静态只读开关，展示权限仍按详情可见性判断。</summary>
    public bool IsWritableInEdit() => IsVisibleInEdit() && !IsEnabled("isReadOnly", 0);

    /// <summary>原筛选和旧查询标记均可启用页面筛选。</summary>
    public bool IsListFilterEnabled() => IsEnabled("isInFilter", 0) || IsEnabled("isSearch", 0);

    /// <summary>后端的原必填开关与兼容标志任一启用，就保留页面必填。</summary>
    public bool HasRequiredFlag() => IsRequired == 1 || IsEnabled("isMust", 0);

    /// <summary>原列表仅生成合计或两种百分比口径，其余配置不生成统计。</summary>
    public int ListStatisticKind() =>
        Extra.TryGetValue("sumKind", out var value) && int.TryParse(value.ToString(), out var parsed) && parsed is 1 or 2 or 3
            ? parsed : 0;

    private bool IsEnabled(string key, int fallback) =>
        Extra.TryGetValue(key, out var value) ? value.ValueKind == JsonValueKind.True || value.ToString() == "1" : fallback == 1;
}
public sealed class CustomPageMetadata : MetadataRecord
{
    public string PagePath { get; set; } = "";
    public string YzAdminTypeId { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ConfigFirstMenuId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int IsQuery { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int IsNew { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int IsUpdate { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int IsDelete { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int IsExport { get; set; }
}
public sealed class AdminTypeMetadata : MetadataRecord { }
public sealed class MenuMetadata : MetadataRecord
{
    public string? ParentMenuId { get; set; }
    public string YzAdminTypeId { get; set; } = "";
    public string Kind { get; set; } = "DIRECTORY";
    public string? ConfigPageId { get; set; }
    public string? ConfigCustomPageId { get; set; }
    public string? NavigateUrl { get; set; }
    public string? IconName { get; set; }
    public int IsHidden { get; set; }
    public string? VisibleScheme { get; set; }
    public int IsShowCount { get; set; }

    /// <summary>兼容原短路由，仅当旧地址与当前绑定路径一致时保留查询和片段。</summary>
    public string? MatchTargetRoute(string targetPath)
    {
        var route = NavigateUrl?.Trim();
        if (string.IsNullOrEmpty(route)) return targetPath;
        if (route.Any(char.IsControl)) return null;
        var suffix = route.AsSpan().IndexOfAny('?', '#');
        var path = suffix < 0 ? route : route[..suffix];
        if (path.StartsWith("pages/", StringComparison.Ordinal)) path = "/" + path;
        else if (Kind == "GENERATED_PAGE" && !path.StartsWith('/')) path = "/pages/yzp/" + path;
        if (path != targetPath) return null;
        return suffix < 0 ? targetPath : targetPath + route[suffix..];
    }

    /// <summary>实际导航以当前绑定为准，已有失效地址不再传递参数。</summary>
    public string ResolveTargetRoute(string targetPath) => MatchTargetRoute(targetPath) ?? targetPath;

    /// <summary>导航只显示有可见子项的一级分组，子目录也可凭自身的导航授权显示。</summary>
    public bool ShowsNavigationDirectory(bool hasVisibleChildren, bool menuAuthorized) =>
        hasVisibleChildren || (menuAuthorized && !string.IsNullOrEmpty(ParentMenuId));
}

/// <summary>集中验证元数据引用，不把项目选择当成权限。</summary>
public static class MetadataValidation
{
    /// <summary>自定义页面只允许工程内的 uni-app 路由。</summary>
    public static bool IsCustomPagePath(string? value)
    {
        var path = value?.TrimStart('/') ?? "";
        return System.Text.RegularExpressions.Regex.IsMatch(path, @"\Apages/[a-zA-Z0-9_/-]+\z");
    }

    public static void Validate(MetadataCatalog catalog)
    {
        if (catalog.BackendTarget != "csharp") throw new InvalidOperationException("生成目标必须为 C#。");
        // 主色进入原模板属性/CSS，仅接受颜色字面值，不能夹带模板属性或可执行表达式。
        if (string.IsNullOrWhiteSpace(catalog.PrimaryColor) || !System.Text.RegularExpressions.Regex.IsMatch(catalog.PrimaryColor,
            "^(#[0-9A-Fa-f]{3}|#[0-9A-Fa-f]{4}|#[0-9A-Fa-f]{6}|#[0-9A-Fa-f]{8}|[A-Za-z]{1,32}|(?:rgb|rgba|hsl|hsla)\\([0-9 .,%+-]+\\))$"))
            throw new InvalidOperationException("项目主色必须为合法颜色字面值。");
        var tables = catalog.ConfigTables.ToDictionary(x => x.Id);
        var columns = catalog.ConfigColumns.ToDictionary(x => x.Id);
        var pages = catalog.ConfigPages.ToDictionary(x => x.Id);
        foreach (var table in tables.Values) RequireIdentifier(table.TableName);
        foreach (var column in columns.Values)
        {
            RequireIdentifier(column.ColumnName);
            MetadataColumnTypePolicy.RequireEmptyStringDefault(column, column.LogicalType);
            if((column.Id.StartsWith(CascadeTreeStorageColumns.ReservedIdPrefix,StringComparison.Ordinal)||column.Id.StartsWith(CrossTableStorageColumns.ReservedIdPrefix,StringComparison.Ordinal)||column.Id.StartsWith(MultiNameStorageColumns.ReservedIdPrefix,StringComparison.Ordinal)||column.Id.StartsWith(RelationStorageColumns.JoinDisplayIdPrefix,StringComparison.Ordinal)))throw new InvalidOperationException("显式配置字段不能占用关系派生列的保留标识。");
            if (!tables.ContainsKey(column.ConfigTableId)) throw new InvalidOperationException("字段引用不存在的表。");
        }
        foreach (var page in pages.Values)
            if (!tables.ContainsKey(page.ConfigTableId)) throw new InvalidOperationException("页面引用不存在的表。");
        foreach (var field in catalog.ConfigPageColumns)
            if (!pages.ContainsKey(field.ConfigPageId) || !columns.ContainsKey(field.ConfigColumnId)) throw new InvalidOperationException("页面字段引用无效。");
        // 输入弹窗只发布到实际标准详情页，包括页面不渲染按钮的配置分支。
        foreach (var button in catalog.ConfigButtons)
        {
            if (ButtonInputAction.Parse(button) is null) continue;
            if (!button.TryGetProperty("configPageId", out var owner) || !pages.TryGetValue(owner.ToString(), out var page) ||
                tables[page.ConfigTableId].IsFunctionTable != 0)
                throw new InvalidOperationException("输入弹窗须绑定已保存记录的标准详情页。");
        }
    }
    /// <summary>按完整字符串验证数据库标识符，供元数据、结构服务和 CLI 共用。</summary>
    public static bool IsIdentifier(string? identifier) =>
        identifier is not null && System.Text.RegularExpressions.Regex.IsMatch(identifier, @"\A[a-zA-Z_][a-zA-Z0-9_]{0,63}\z");

    /// <summary>校验配置排序的字段和方向格式。实际列由项目目录解析。</summary>
    public static bool IsSortExpression(string order) => string.IsNullOrWhiteSpace(order) ||
        order.Split(',').All(segment => System.Text.RegularExpressions.Regex.IsMatch(segment.Trim(),
            @"\A(?:[A-Za-z_][A-Za-z0-9_]*|`[A-Za-z_][A-Za-z0-9_]*`)(?:\s+(?i:asc|desc))?\z"));

    public static void RequireIdentifier(string identifier)
    {
        if (!IsIdentifier(identifier)) throw new InvalidOperationException("数据库标识符无效。");
    }
}
