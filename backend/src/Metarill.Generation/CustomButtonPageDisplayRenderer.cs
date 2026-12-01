namespace Metarill.Generation;

/// <summary>原按钮页关联已发布的自定义页面，名称来自活动记录而不额外写入数据库。</summary>
internal static class CustomButtonPageDisplayRenderer
{
    internal const string Alias = "configCustomPageName";
    private const string ColumnId = "2300000000013020001";

    /// <summary>升级后仍接受旧字段标识的候选请求。</summary>
    internal static string LegacyColumnId(ColumnModel source, TableModel target) =>
        source.Source is { Id: ColumnId, ConfigTableId: "1675764388766908417", ColumnName: "config_custom_page_id" }
        && target.Source is { Id: "2062361618091741184", TableName: "config_custom_page" }
            ? "2122976756578258944" : source.Source.Id;

    /// <summary>只给两张原按钮页的可读关联回显名称。自定义页面按钮子表仍只公开其三项原字段。</summary>
    internal static bool Applies(TableModel table, PageModel page) =>
        table.Source is { Id: "1675764388766908417", TableName: "config_button" }
        && page.Source.Id is "7097193256583168" or "1870796062470516738"
        && page.Readable.Any(column => column.Source.Id == ColumnId && column.Property == "ConfigCustomPageId");

    internal static bool Displays(TableModel table, PageModel page, ColumnModel column) =>
        column.Source.Id == ColumnId && Applies(table, page);

    /// <summary>列表和详情按同一方式回读当前项目关联名称。</summary>
    internal static string Project(TableModel table, PageModel page, string values, bool single)
    {
        if (!Applies(table, page)) return values;
        var call = "ProjectCustomPageNames" + page.Source.Id + "Async";
        return single
            ? $"(await {call}([{values}], actor, cancellationToken))[0]"
            : $"await {call}({values}, actor, cancellationToken)";
    }

    /// <summary>仅查询已授权按钮关联到的当前项目活动页面，不预加载其它项目的名称。</summary>
    internal static string Service(GenerationModel model, TableModel table, PageModel page)
    {
        if (!Applies(table, page)) return "";
        var target = model.Tables.Single(candidate => candidate.Source.Id == "2062361618091741184");
        return $$"""
    /// <summary>分页内去重批读名称。目标不在本项目或已删除时保留标识但不返回名称。</summary>
    private async Task<IReadOnlyList<{{page.Name}}Vo>> ProjectCustomPageNames{{page.Source.Id}}Async(
        IReadOnlyList<{{page.Name}}Vo> values, RuntimeActor actor, CancellationToken cancellationToken)
    {
        var ids = values.Select(value => value.ConfigCustomPageId).OfType<long>().Distinct().ToArray();
        if (ids.Length == 0) return values;
        var project = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture);
        var rows = await session.Select<{{target.EntityType}}>()
            .Where(row => ids.Contains(row.Id) && row.YzProjectId == project && row.DeleteNo == null)
            .ToListAsync(row => new { row.Id, row.Name }, cancellationToken);
        var names = rows.ToDictionary(row => row.Id, row => row.Name);
        foreach (var value in values)
            if (value.ConfigCustomPageId is long id && names.TryGetValue(id, out var name))
                value.ConfigCustomPageName = name;
        return values;
    }

""";
    }
}
