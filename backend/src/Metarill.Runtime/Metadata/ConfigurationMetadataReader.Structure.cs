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
        var rows = await store.ReadProjectedAsync("yz_project", ProjectFields, cancellationToken: token);
        return rows.OrderByDescending(row => row.GetValueOrDefault("insert_time") as DateTime?)
            .ThenByDescending(row => SqlRowStore.Id(row)).Select(ProjectItem).ToArray();
    }

    /// <summary>与平台项目选择器使用相同权限，模板目录回显实际选择的版本。</summary>
    public async Task<Dictionary<string, object?>> GetProjectAsync(string projectId, CancellationToken token)
    {
        RequireProject();
        var rows = await store.ReadProjectedAsync("yz_project", ProjectFields,
            new Dictionary<string, object?> { ["id"] = ParseId(projectId) }, token);
        return ProjectItem(rows.SingleOrDefault() ?? throw Unavailable());
    }

    private static Dictionary<string, object?> ProjectItem(Dictionary<string, object?> row)
    {
        var result = row.Where(pair => pair.Key != "insert_time").ToDictionary(pair => MetadataRegistry.Camel(pair.Key), pair => pair.Value);
        result["yzYzpVersionName"] = TemplateVersionCatalog.DisplayName(row["yz_yzp_version_id"] is null
            ? null : SqlRowStore.Id(row, "yz_yzp_version_id"));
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
