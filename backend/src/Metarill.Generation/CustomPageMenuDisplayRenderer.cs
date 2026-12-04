namespace Metarill.Generation;

/// <summary>原自定义页面的一级菜单显示来自当前后台的活动目录，名称不落库。</summary>
internal static class CustomPageMenuDisplayRenderer
{
    internal const string Alias = "configFirstMenuName";
    internal const string TableId = "2062361618091741184";
    internal const string PageId = "2062361618137833473";
    internal const string AdminColumnId = "2200000000000101010";
    private const string DirectoryColumnId = "2122976771870691328";

    /// <summary>仅恢复原表的固定显示别名，并要求来源权限已开放该字段。</summary>
    internal static bool Applies(TableModel table, PageModel page) =>
        table.Source is { Id: TableId, TableName: "config_custom_page" }
        && page.Source.Id == PageId
        && page.Readable.Any(column => column.Source.Id == DirectoryColumnId && column.Property == "ConfigFirstMenuId")
        && page.Readable.Any(column => column.Source.Id == AdminColumnId && column.Property == "YzAdminTypeId");

    internal static bool Displays(TableModel table, PageModel page, ColumnModel column) =>
        column.Source.Id == DirectoryColumnId && Applies(table, page);

    /// <summary>普通分页和单条回读共用同一个批量投影。</summary>
    internal static string Project(TableModel table, PageModel page, string values, bool single)
    {
        if (!Applies(table, page)) return values;
        return single
            ? $"(await ProjectMenuDirectoryNamesAsync([{values}], actor, cancellationToken))[0]"
            : $"await ProjectMenuDirectoryNamesAsync({values}, actor, cancellationToken)";
    }

    /// <summary>批量显示只取原关联的目录名，不另查目标页面或逐条访问数据库。</summary>
    internal static string Service(GenerationModel model, TableModel table, PageModel page)
    {
        if (!Applies(table, page)) return "";
        var menu = model.Tables.Single(candidate => candidate.Source.TableName == "config_menu");
        return $$"""
    /// <summary>只在同项目、同后台且仍为顶级目录时回显名称。</summary>
    private async Task<IReadOnlyList<{{page.Name}}Vo>> ProjectMenuDirectoryNamesAsync(
        IReadOnlyList<{{page.Name}}Vo> values, RuntimeActor actor, CancellationToken cancellationToken)
    {
        var ids = values.Select(value => value.ConfigFirstMenuId).OfType<long>().Distinct().ToArray();
        if (ids.Length == 0) return values;
        var project = long.Parse(actor.ProjectId, CultureInfo.InvariantCulture);
        var rows = await session.Select<{{menu.EntityType}}>()
            .Where(row => ids.Contains(row.Id) && row.YzProjectId == project && row.DeleteNo == null
                && row.Kind == "DIRECTORY" && row.ParentMenuId == null)
            .ToListAsync(row => new { row.Id, row.YzAdminTypeId, row.Name }, cancellationToken);
        var directories = rows.ToDictionary(row => row.Id);
        foreach (var value in values)
            if (value.ConfigFirstMenuId is long id && directories.TryGetValue(id, out var directory)
                && value.YzAdminTypeId == directory.YzAdminTypeId)
                value.ConfigFirstMenuName = directory.Name;
        return values;
    }

""";
    }
}
