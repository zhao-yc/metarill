using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

public sealed partial class ConfigurationMetadataReader
{
    private static readonly string[] ProjectFields =
    [
        "id", "name", "short_name", "db_name", "context_root", "eclipse_base_name",
        "yz_yzp_version_id", "db_type", "primary_color", "is_small", "insert_time"
    ];

    /// <summary>沿用平台项目选择器的管理员范围，只读取项目卡片和模板版本。</summary>
    public async Task<IReadOnlyList<Dictionary<string, object?>>> ListProjectsAsync(CancellationToken token)
    {
        RequireProject();
        var deviceProjects = authorization.RequireIdentity().LegacyDeviceProjects;
        var rows = new List<Dictionary<string, object?>>();
        if (deviceProjects is null)
            rows = await store.ReadProjectedAsync("yz_project", ProjectFields, cancellationToken: token);
        else
            foreach (var ids in deviceProjects.Order().Chunk(1000))
                rows.AddRange(await store.ReadProjectedByIdsAsync("yz_project", ProjectFields, ids, token: token));
        return rows.OrderByDescending(row => row.GetValueOrDefault("insert_time") as DateTime?)
            .ThenByDescending(row => SqlRowStore.Id(row)).Select(ProjectItem).ToArray();
    }

    /// <summary>与平台项目选择器使用相同权限，模板目录回显实际选择的版本。</summary>
    public async Task<Dictionary<string, object?>> GetProjectAsync(string projectId, CancellationToken token)
    {
        RequireProject();
        var id = ParseId(projectId);
        if (authorization.RequireIdentity().LegacyDeviceProjects is { } projects && !projects.Contains(id))
            throw new UnauthorizedAccessException("当前设备无权访问该项目。");
        var rows = await store.ReadProjectedAsync("yz_project", ProjectFields,
            new Dictionary<string, object?> { ["id"] = id }, token);
        return ProjectItem(rows.SingleOrDefault() ?? throw Unavailable());
    }

    private static Dictionary<string, object?> ProjectItem(Dictionary<string, object?> row)
    {
        var result = row.Where(pair => pair.Key != "insert_time").ToDictionary(pair => MetadataRegistry.Camel(pair.Key), pair => pair.Value);
        result["yzYzpVersionName"] = TemplateVersionCatalog.DisplayName(row["yz_yzp_version_id"] is null
            ? null : SqlRowStore.Id(row, "yz_yzp_version_id"));
        return result;
    }

    /// <summary>在已建立的写事务内回读按钮，避免提交后结果与保存内容分离。</summary>
    internal async Task<Dictionary<string, object?>> ReadButtonWriteReceiptAsync(long id, long projectId, CancellationToken token)
    {
        var definition = Definitions[ConfigurationMetadataKind.Button];
        var row = await ReadOwned(definition.Table, definition.Fields, id, projectId, token);
        return await ProjectButtonAsync(row, await ReadProjectName(projectId, token), projectId, token);
    }

    /// <summary>在当前结构写入事务中按原查询投影回读关系或索引的真实归属。</summary>
    internal async Task<Dictionary<string, object?>> ReadStructureWriteReceiptAsync(ConfigurationMetadataKind kind, long id,
        long projectId, CancellationToken token)
    {
        var definition = Definitions[kind];
        var row = await ReadOwned(definition.Table, definition.Fields, id, projectId, token);
        var parent = await ReadParent(kind, SqlRowStore.Id(row, definition.ParentKey!), projectId, token);
        return await ProjectStructure(kind, row, await ReadProjectName(projectId, token), parent, projectId, token);
    }

    /// <summary>按钮可从标准页或自定义页读取。先验证实际父页，再回显各自归属。</summary>
    private async Task<Dictionary<string, object?>> ProjectButtonAsync(Dictionary<string, object?> row, string projectName,
        long projectId, CancellationToken token)
    {
        var customId = SqlRowStore.Id(row, "config_custom_page_id");
        var pageId = SqlRowStore.Id(row, "config_page_id");
        if (customId == 0 && pageId != 0)
        {
            var parent = await ReadParent(ConfigurationMetadataKind.Button, pageId, projectId, token);
            return await ProjectStructure(ConfigurationMetadataKind.Button, row, projectName, parent, projectId, token);
        }
        if (customId == 0)
        {
            var table = await ReadOwned("config_table", ["name"], SqlRowStore.Id(row, "config_table_id"), projectId, token);
            var legacy = ProjectRow(ConfigurationMetadataKind.Button, row, projectName, null);
            legacy["configTableName"] = SqlRowStore.Text(table, "name");
            return legacy;
        }
        if (pageId != 0 || SqlRowStore.Id(row, "config_table_id") != 0) throw Unavailable();
        var custom = await ReadOwned("config_custom_page", ["name", "yz_admin_type_id"], customId, projectId, token);
        await ReadOwned("yz_admin_type", ["id"], SqlRowStore.Id(custom, "yz_admin_type_id"), projectId, token);
        var result = ProjectRow(ConfigurationMetadataKind.Button, row, projectName, null);
        result["configCustomPageName"] = SqlRowStore.Text(custom, "name");
        return result;
    }

    /// <summary>补原 DTO 的实际归属和子集合，索引字段从同一快照按定义顺序读取。</summary>
    private async Task<Dictionary<string, object?>> ProjectStructure(ConfigurationMetadataKind kind, Dictionary<string, object?> row,
        string projectName, Parent? parent, long projectId, CancellationToken token)
    {
        var result = ProjectRow(kind, row, projectName, parent);
        switch (kind)
        {
            case ConfigurationMetadataKind.Button:
                // 以可访问的实际父页为准，禁止从过期的按钮表缓存回显其他表的名称或标识。
                result["configPageName"] = parent!.Name;
                result["configTableName"] = parent.TableName;
                result["configTableId"] = parent.TableId;
                break;
            case ConfigurationMetadataKind.Child:
                var child = await ReadParent(kind, SqlRowStore.Id(row, "child_config_page_id"), projectId, token);
                result["parentConfigPageName"] = parent!.Name;
                result["childConfigPageName"] = child.Name;
                result["sortNo"] = SqlRowStore.Text(row, "sort_no");
                break;
            case ConfigurationMetadataKind.Index:
                var filters = ProjectFilters(projectId);
                filters["config_index_id"] = SqlRowStore.Id(row);
                var columns = await store.ReadProjectedAsync("config_index_column",
                    ["id", "yz_project_id", "config_index_id", "config_column_id", "column_name", "sort_no", "sort_direction"], filters, token);
                result["columns"] = columns.OrderBy(column => SqlRowStore.Id(column, "sort_no")).ThenBy(column => SqlRowStore.Id(column))
                    .Select(column => column.ToDictionary(pair => MetadataRegistry.Camel(pair.Key), pair => pair.Value)).ToArray();
                break;
        }
        return result;
    }
}
