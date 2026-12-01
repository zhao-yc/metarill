namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>仅原“列表查询前”配置开启的分页请求调用手写规则。</summary>
    internal static bool UsesBeforePageQuery(PageModel page) => GenerationModel.Enabled(page.Source.Extra, "isBeforeQuery");

    /// <summary>分页与页脚读取同一份已处理请求，避免同一个 HTTP 请求重复执行手写逻辑。</summary>
    internal static string PageQueryMethod(PageModel page) =>
        $"{(UsesBeforePageQuery(page) ? "PagePrepared" : "Page")}{page.Source.Id}Async";

    /// <summary>手写规则只调整固定查询允许的筛选、分页和排序，实际身份与父范围继续由底层核验。</summary>
    private static string BeforePageQueryService(PageModel page)
    {
        if (!UsesBeforePageQuery(page)) return "";
        var id = page.Source.Id;
        return $$"""
    /// <summary>服务调用者从同一个分页入口进入原列表查询钩子。</summary>
    public Task<PageResult<{{page.Name}}Vo>> Page{{id}}Async(PageRequest request, RuntimeActor actor, CancellationToken cancellationToken) =>
        {{PageQueryMethod(page)}}(PreparePageQuery{{id}}(request, actor), actor, cancellationToken);

    /// <summary>复制可修改的筛选输入，保留可信身份及实际父范围，之后照常执行原查询校验。</summary>
    internal PageRequest PreparePageQuery{{id}}(PageRequest request, RuntimeActor actor)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateActor(actor);
        var prepared = new PageRequest
        {
            PageNo = request.PageNo,
            PageSize = request.PageSize,
            ParentId = request.ParentId,
            FormParameters = request.FormParameters,
            Filters = new Dictionary<string, JsonElement>(request.Filters ?? throw new ArgumentException("filters 不能为空。"), StringComparer.Ordinal),
            SelectedIds = new List<string>(request.SelectedIds ?? throw new ArgumentException("selectedIds 不能为空。")),
            OrderBy = request.OrderBy is { } order ? new PageOrderBy { Column = order.Column, Field = order.Field, Order = order.Order } : null
        };
        BeforePageQuery({{Literal(id)}}, actor, prepared);
        if (!string.Equals(prepared.ParentId, request.ParentId, StringComparison.Ordinal))
            throw new InvalidOperationException("列表查询钩子不能更改页面父范围。");
        return prepared;
    }

""";
    }
}
