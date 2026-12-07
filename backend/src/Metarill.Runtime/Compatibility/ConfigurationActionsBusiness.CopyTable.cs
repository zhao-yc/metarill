using Metarill.Core.Metadata;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Compatibility;

/// <summary>原功能表提交四个选择值，名称回显不作为复制依据。</summary>
public sealed record ConfigurationCopyTableRequest(string FromYzProjectId, string FromConfigTableId,
    string ToYzProjectId, string ToConfigFirstMenuId);

public sealed partial class ConfigurationActionsBusiness
{
    /// <summary>原跨项目复制只复制表和字段配置。两项目按同一顺序加锁，写入失败时整笔回滚。</summary>
    public Task CopyTableAsync(ConfigurationCopyTableRequest request, CancellationToken token = default)
    {
        var actor = authorization.RequireAdministrator();
        var sourceProjectId = Parse(request.FromYzProjectId);
        var sourceTableId = Parse(request.FromConfigTableId);
        var targetProjectId = Parse(request.ToYzProjectId);
        var targetMenuId = Parse(request.ToConfigFirstMenuId);
        return store.Session.InTransactionAsync(async () =>
        {
            var projectNames = new Dictionary<long, string>();
            foreach (var projectId in new[] { sourceProjectId, targetProjectId }.Distinct().Order())
            {
                var project = (await store.ReadProjectedForUpdateAsync("yz_project", ["id", "name"],
                    new Dictionary<string, object?> { ["id"] = projectId }, token)).SingleOrDefault()
                    ?? throw new UnauthorizedAccessException("源项目或目标项目不存在。");
                projectNames.Add(projectId, SqlRowStore.Text(project, "name"));
            }

            var source = actor with { ProjectId = request.FromYzProjectId };
            var target = actor with { ProjectId = request.ToYzProjectId };
            var table = await Owned("config_table", sourceTableId, source, true, token);
            var columns = (await Columns(table, source, token)).OrderBy(row => SqlRowStore.Id(row))
                .Select(row => (Row: row, Definition: MetadataRepository.DecodeRow<ColumnMetadata>(row))).ToArray();
            var menu = await Owned("config_menu", targetMenuId, target, true, token);
            if (SqlRowStore.Text(menu, "kind") != "DIRECTORY" || SqlRowStore.Id(menu, "parent_menu_id") != 0)
                throw new InvalidOperationException("请选择目标项目的一级菜单目录。");
            var admin = await RequireAdminType(menu, target, token);
            var tableName = SqlRowStore.Text(table, "table_name");
            MetadataValidation.RequireIdentifier(tableName);
            if ((await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
                { ["table_name"] = tableName, ["yz_project_id"] = targetProjectId }, token)).Count != 0)
                throw new InvalidOperationException("目标项目已存在同名表配置。");

            var legacyJoins = TableCopyReferences.LegacyJoinCandidates(columns.Select(column => column.Definition).ToArray());
            var sourceCatalog = await CopyReferenceCatalogAsync(sourceProjectId, token, includeJoinPaths: legacyJoins.Count > 0);
            var targetCatalog = await CopyReferenceCatalogAsync(targetProjectId, token);
            var copiedId = ids.NextId();
            var copiedColumns = columns.ToDictionary(column => SqlRowStore.Id(column.Row), _ => ids.NextId());
            var references = new TableCopyReferences(sourceCatalog, targetCatalog, sourceTableId, copiedId, copiedColumns);
            references.RequireLegacyJoinTables(legacyJoins);
            var values = CopyValues(table, copiedId, target);
            values["yz_project_name"] = projectNames[targetProjectId];
            values["yz_admin_type_id"] = SqlRowStore.Id(admin);
            // 复制的实体由目标项目连接管理，历史表级连接字段不向其它项目传播。
            values["conn_string"] = null;
            references.Rebind(values, "edit_table_id", "edit_table_name", "edit_page_id", "edit_page_name");

            var fields = new List<Dictionary<string, object?>>(columns.Length);
            foreach (var (column, definition) in columns)
            {
                var field = CopyValues(column, copiedColumns[SqlRowStore.Id(column)], target);
                field["yz_project_name"] = projectNames[targetProjectId];
                field["config_table_id"] = copiedId;
                field["config_table_name"] = SqlRowStore.Text(table, "name");
                references.Rebind(field, "link_config_table_id", "link_config_table_name", "link_config_page_id", "link_config_page_name");
                var detail = SqlRowStore.Text(field, "control_detail");
                var control = SqlRowStore.Text(field, "control_kind");
                if (control is "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CascadeTree")
                {
                    if (control == "List")
                        references.RequireListTable(definition);
                    else if (control == "MultiCheckBoxDatabase")
                        references.RequireCheckboxTables(definition);
                    else
                        references.RequireTableName(SqlRowStore.Text(field, "join_table"));
                    if (detail.TrimStart().StartsWith('{'))
                        field["control_detail"] = references.RebindControl(detail, control);
                }
                else
                {
                    references.RequireNamedJoinTable(definition);
                }
                fields.Add(field);
            }
            // 先解析所有字段引用，再写表及字段，避免产生部分副本。
            await store.InsertAsync("config_table", values, token);
            foreach (var field in fields)
                await store.InsertAsync("config_column", field, token);
            return true;
        }, token);
    }

    /// <summary>普通重绑只读标识和归属。旧联接按实际字段路径检查时才加载源项目配置。</summary>
    private async Task<MetadataCatalog> CopyReferenceCatalogAsync(long project, CancellationToken token, bool includeJoinPaths = false)
    {
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        if (includeJoinPaths)
        {
            var columns = await store.ReadForUpdateAsync("config_column", scope, token);
            return await ConfigurationJoinRules.ReadCatalogAsync(store, project, columns, token);
        }
        async Task<List<T>> Read<T>(string table, string[] fields) =>
            (await store.ReadProjectedForUpdateAsync(table, fields, scope, token)).Select(MetadataRepository.DecodeRow<T>).ToList();
        return new MetadataCatalog
        {
            ConfigTables = await Read<TableMetadata>("config_table", ["id", "name", "table_name"]),
            ConfigColumns = await Read<ColumnMetadata>("config_column", ["id", "config_table_id", "column_name"]),
            ConfigPages = await Read<PageMetadata>("config_page", ["id", "config_table_id", "name", "type"])
        };
    }

    /// <summary>分页和选项只返回原功能表所需的项目、表或目录显示字段。</summary>
    public async Task<IReadOnlyList<ConfigurationTableCopyOption>> CopyTableOptionsAsync(string kind,
        string? projectId, CancellationToken token = default)
    {
        authorization.RequireAdministrator();
        if (kind == "projects")
        {
            var projects = await store.ReadProjectedAsync("yz_project", ["id", "name"], cancellationToken: token);
            return projects.OrderBy(row => SqlRowStore.Id(row)).Select(row => new ConfigurationTableCopyOption(
                SqlRowStore.Text(row, "id"), SqlRowStore.Text(row, "name"))).ToArray();
        }
        if (kind is not ("tables" or "menus" or "project" or "admins")) throw new ArgumentException("无此复制表候选类型。");
        if (string.IsNullOrEmpty(projectId)) return [];
        var project = Parse(projectId);
        var owner = (await store.ReadProjectedAsync("yz_project", ["id", "name"],
            new Dictionary<string, object?> { ["id"] = project }, token)).SingleOrDefault();
        if (owner is null) return [];
        var filters = new Dictionary<string, object?> { ["yz_project_id"] = project };
        if (kind == "project") return [new(SqlRowStore.Text(owner, "id"), SqlRowStore.Text(owner, "name"))];
        if (kind == "admins")
        {
            var rows = await store.ReadProjectedAsync("yz_admin_type", ["id", "name"], filters, token);
            return rows.OrderBy(row => SqlRowStore.Id(row)).Select(row => new ConfigurationTableCopyOption(
                SqlRowStore.Text(row, "id"), SqlRowStore.Text(row, "name"))).ToArray();
        }
        if (kind == "tables")
        {
            var tables = await store.ReadProjectedAsync("config_table", ["id", "name"], filters, token);
            return tables.OrderByDescending(row => SqlRowStore.Id(row)).Select(row => new ConfigurationTableCopyOption(
                SqlRowStore.Text(row, "id"), SqlRowStore.Text(row, "name"))).ToArray();
        }
        filters["kind"] = "DIRECTORY";
        filters["parent_menu_id"] = null;
        var menus = await store.ReadProjectedAsync("config_menu",
            ["id", "name", "yz_admin_type_id", "sort_no", "icon_name", "is_hidden"], filters, token);
        var admins = (await store.ReadProjectedAsync("yz_admin_type", ["id", "name"],
            new Dictionary<string, object?> { ["yz_project_id"] = project }, token)).ToDictionary(row => SqlRowStore.Id(row));
        return menus.Where(row => admins.ContainsKey(SqlRowStore.Id(row, "yz_admin_type_id")))
            .OrderBy(row => SqlRowStore.Id(row, "sort_no")).ThenBy(row => SqlRowStore.Id(row))
            .Select(row => new ConfigurationTableCopyOption(SqlRowStore.Text(row, "id"), SqlRowStore.Text(row, "name"),
                projectId, SqlRowStore.Text(owner, "name"), SqlRowStore.Text(row, "yz_admin_type_id"),
                SqlRowStore.Text(admins[SqlRowStore.Id(row, "yz_admin_type_id")], "name"),
                (int)SqlRowStore.Id(row, "sort_no"), SqlRowStore.Text(row, "icon_name"), (int)SqlRowStore.Id(row, "is_hidden"))).ToArray();
    }
}

public sealed record ConfigurationTableCopyOption(string Id, string Name, string? YzProjectId = null,
    string? YzProjectName = null, string? YzAdminTypeId = null, string? YzAdminTypeName = null,
    int SortNo = 0, string? IconName = null, int IsHidden = 0);
