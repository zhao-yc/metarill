namespace Metarill.Generation;

/// <summary>原自定义页面的一级菜单显示来自当前后台的活动目录，名称不落库。</summary>
internal static class CustomPageMenuDisplayRenderer
{
    internal const string Alias = "configFirstMenuName";
    internal const string TableId = "2062361618091741184";
    internal const string PageId = "2062361618137833473";
    internal const string AdminColumnId = "2200000000000101010";
    private const string DirectoryColumnId = "2122976771870691328";
    private const string MenuTableId = "2200000000000000281", MenuAdminColumnId = "2200000000000000295";

    /// <summary>仅恢复原表的固定显示别名，并要求来源权限已开放该字段。</summary>
    internal static bool Applies(TableModel table, PageModel page) =>
        table.Source is { Id: TableId, TableName: "config_custom_page" }
        && page.Source.Id == PageId
        && page.Readable.Any(column => column.Source.Id == DirectoryColumnId && column.Property == "ConfigFirstMenuId")
        && page.Readable.Any(column => column.Source.Id == AdminColumnId && column.Property == "YzAdminTypeId");

    /// <summary>原列表主键以文本模糊筛选，只开放平台自定义页的固定主键。</summary>
    internal static bool UsesIdPattern(TableModel table, PageModel page, ColumnModel column) =>
        table.Source is { Id: TableId, TableName: "config_custom_page", IsRongyu: 1 }
        && page.Source.Id == PageId
        && column is { Source.Id: "2062361842071769088", IsId: true, Type: "long" };

    /// <summary>原列表把一级菜单放在编号和页面名称之间，其他页面保持已有字段顺序。</summary>
    internal static IEnumerable<ColumnModel> FilterOrder(TableModel table, PageModel page) =>
        Applies(table, page) ? page.Searchable.OrderBy(column => column.Source.Id switch
        {
            "2062361842071769088" => 0,
            DirectoryColumnId => 1,
            "2062361842289872896" => 2,
            "2062361842394730496" => 3,
            _ => 4
        }) : page.Searchable;

    internal static bool Displays(TableModel table, PageModel page, ColumnModel column) =>
        column.Source.Id == DirectoryColumnId && Applies(table, page);

    // 原列表跨后台筛选，详情仍按表单指定后台限选。仅识别平台发布的这一套固定配置。
    internal static bool UsesDirectoryFilter(TableModel table, PageModel page, RelationModel relation) =>
        Displays(table, page, relation.SourceColumn)
        && page.Searchable.Any(column => column.Source.Id == DirectoryColumnId)
        && relation.Target.Source is { Id: MenuTableId, TableName: "config_menu" }
        && relation.TargetPage.Source.Id == "2200000000000099000"
        && relation.SourceParents.Count == 0 && relation.TargetParents.Count == 0
        && relation.LegacyEndpoint == "findNameIdConfigFirstMenu2122976771870691328"
        && relation.OptionDetail is { MenuAdminName: true, InFilter: true }
        && relation.Conditions?.Definition ==
            "yz_project_id=@current_yz_project_id AND kind='DIRECTORY' AND parent_menu_id IS NULL AND yz_admin_type_id=@formParameters.yzAdminTypeId";

    internal static string DirectoryFilterEndpoint(RelationModel relation) => relation.LegacyEndpoint + "Filter";

    /// <summary>菜单合表后的后台 ID 没有冗余名称，原一级菜单候选复用同页已发布的后台名称范围。</summary>
    internal static bool UsesOptionAdminName(GenerationModel model, TableModel owner, PageModel page,
        ColumnModel source, TableModel target, ColumnModel auxiliary)
    {
        if (owner.Source.Id != TableId || page.Source.Id != PageId || source.Source.Id != DirectoryColumnId ||
            target.Source.Id != MenuTableId || auxiliary.Source.ColumnName != "yz_admin_type_id")
            return false;

        if (!Displays(owner, page, source) || target.Source.TableName != "config_menu" ||
            auxiliary.Source.Id != MenuAdminColumnId || auxiliary.Type != "long?" ||
            FixedRoleAdminNameCompilation.ForPage(model, owner, page) is not { } admin ||
            admin.Admins.Source.YzProjectId != target.Source.YzProjectId)
            throw new InvalidOperationException("原一级菜单的所属后台辅助字段缺少已发布的名称范围。");

        return true;
    }

    /// <summary>原数组、分页和指定记录回读共用一级菜单的名称投影。</summary>
    internal static string OptionAdminNames(PageModel page, string suffix) => $$"""
    /// <summary>仅对本次已通过目录范围的候选补当前项目活动后台名称。</summary>
    private async Task<Dictionary<long, string?>> OptionAdminNames{{suffix}}Async(
        IEnumerable<long?> ids, RuntimeActor actor, CancellationToken cancellationToken)
    {
        var adminIds = ids.OfType<long>().Distinct().ToArray();
        if (adminIds.Length == 0) return [];
        var admins = await RoleAdminNameScope{{page.Source.Id}}(actor, "list").Where(admin => adminIds.Contains(admin.Id))
            .ToListAsync(admin => new { admin.Id, admin.Name }, cancellationToken);
        return admins.ToDictionary(admin => admin.Id, admin => admin.Name);
    }

""" + "\n";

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
