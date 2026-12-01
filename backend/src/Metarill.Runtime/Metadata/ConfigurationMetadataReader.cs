using System.Globalization;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;

namespace Metarill.Runtime.Metadata;

public enum ConfigurationMetadataKind { Table, Column, Page, PageColumn, AdminType, CustomPage, Button, Child, Index }

/// <summary>按原配置层级读取当前项目，不加载整份生成目录，也不选择环境凭据或业务数据。</summary>
public sealed partial class ConfigurationMetadataReader(SqlRowStore store, HttpRuntimeAuthorization authorization)
{
    private sealed record Definition(string Table, string? ParentKey, string[] Fields);
    private sealed record Parent(string Name, long TableId, string? TableName = null);

    // 这里只投影原工具的配置字段与 Metarill 对应的新字段。尤其不能读取表自带的连接配置。
    private static readonly IReadOnlyDictionary<ConfigurationMetadataKind, Definition> Definitions =
        new Dictionary<ConfigurationMetadataKind, Definition>
        {
            [ConfigurationMetadataKind.Table] = new("config_table", null,
                Fields("name table_name is_function_table is_view is_rongyu yz_admin_type_id scope_kind insert_time")),
            [ConfigurationMetadataKind.Column] = new("config_column", "config_table_id",
                Fields("config_table_id name column_name column_type column_length logical_type precision scale control_kind control_detail " +
                    "sort_no width control_width default_value query_default_value init_value is_in_grid is_in_filter is_in_edit " +
                    "is_read_only is_must match_type col_span link_config_table_id link_config_page_id align visible_condition " +
                    "join_table column_full_name column_constrain save_option display_option trim_option description developer_remarks " +
                    "filter_control_kind is_auto_post_back is_auto_post_back_query is_hide_select_grid is_join_column is_auto_update " +
                    "is_copy is_sort is_virtual_column mobile_list_page_col_span is_db_not_null")),
            [ConfigurationMetadataKind.Page] = new("config_page", "config_table_id",
                Fields("config_table_id yz_admin_type_id name title type exact_data_manage_match_field order_by where_sql page_size cols " +
                    "is_edit is_new is_save is_delete is_search is_update is_lazy_query is_sum is_print_preview is_import is_export " +
                    "is_batch_delete is_multi_select is_list_edit is_export_edit is_copy is_after_add is_after_delete is_after_save " +
                    "is_before_save is_repeat_pwd is_before_delete is_no_check is_auto_hide is_before_query is_before_get " +
                    "is_not_generate_detail_page child_place is_auto_back_on_mobile_save is_update_edit_columns_only " +
                    "mobile_list_page_style_type detail_page_buttons_position detail_layout read_only_condition import_method export_method insert_time")),
            [ConfigurationMetadataKind.PageColumn] = new("config_page_column", "config_page_id",
                Fields("config_page_id config_column_id name is_important is_in_grid is_in_filter is_in_edit is_read_only is_must width " +
                    "default_value match_type control_detail init_value query_default_value default_save_value combine_cell hint is_print " +
                    "is_auto_focus developer_remarks description sum_kind is_auto_save_after_change detail_group_key")),
            [ConfigurationMetadataKind.AdminType] = new("yz_admin_type", null,
                Fields("name user_name exact_data_manage_match_field insert_time")),
            [ConfigurationMetadataKind.CustomPage] = new("config_custom_page", null,
                Fields("name page_path yz_admin_type_id config_first_menu_id navigation_style enable_pull_down_refresh is_show_left is_show_top sort_no is_query is_new is_update is_delete is_export")),
            [ConfigurationMetadataKind.Button] = new("config_button", "config_page_id",
                Fields("config_table_id config_page_id config_custom_page_id name place action_type sort_no type is_need_confirm confirm_msg sql visible_scheme " +
                    "visible_rule_json save_option after_action is_auto_close_after_action is_batch_select_button")),
            [ConfigurationMetadataKind.Child] = new("config_child", "parent_config_page_id",
                Fields("parent_config_page_id child_config_page_id sort_no child_page_open_type")),
            [ConfigurationMetadataKind.Index] = new("config_index", "config_table_id",
                Fields("config_table_id index_name index_type is_enabled is_unique"))
        };

    private static string[] Fields(string names) => ["id", "yz_project_id", ..names.Split(' ')];

    /// <summary>在新增事务内用原字段详情白名单回读，保存钩子的归一值同时进入 MCP 回执。</summary>
    internal static Task<Dictionary<string, object?>> ReadCreatedColumnAsync(SqlRowStore store, long id, long projectId,
        IReadOnlyDictionary<string, object?> project, IReadOnlyDictionary<string, object?> table, CancellationToken token) =>
        ReadCreatedAsync(ConfigurationMetadataKind.Column, store, id, projectId, project, table, token);

    /// <summary>读取同一事务内归一后的页面配置，回执字段与原页面详情一致。</summary>
    internal static Task<Dictionary<string, object?>> ReadCreatedPageAsync(SqlRowStore store, long id, long projectId,
        IReadOnlyDictionary<string, object?> project, IReadOnlyDictionary<string, object?> table, CancellationToken token) =>
        ReadCreatedAsync(ConfigurationMetadataKind.Page, store, id, projectId, project, table, token);

    /// <summary>新增页面字段的回执沿用查详情时的父页和真实源字段投影。</summary>
    internal static Task<Dictionary<string, object?>> ReadCreatedPageColumnAsync(SqlRowStore store, long id, long projectId,
        IReadOnlyDictionary<string, object?> project, IReadOnlyDictionary<string, object?> page,
        Dictionary<string, object?> column, CancellationToken token) =>
        ReadCreatedAsync(ConfigurationMetadataKind.PageColumn, store, id, projectId, project, page, token, column);

    /// <summary>新增和修改自定义页面沿用详情工具白名单，在写事务内完成回读。</summary>
    internal static Task<Dictionary<string, object?>> ReadCustomPageWriteReceiptAsync(SqlRowStore store, long id, long projectId,
        IReadOnlyDictionary<string, object?> project, CancellationToken token) =>
        ReadCreatedAsync(ConfigurationMetadataKind.CustomPage, store, id, projectId, project, null, token);

    private static async Task<Dictionary<string, object?>> ReadCreatedAsync(ConfigurationMetadataKind kind, SqlRowStore store,
        long id, long projectId, IReadOnlyDictionary<string, object?> project, IReadOnlyDictionary<string, object?>? parent, CancellationToken token,
        Dictionary<string, object?>? column = null)
    {
        var definition = Definitions[kind];
        var filters = new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = projectId };
        if (definition.ParentKey is { } parentKey) filters[parentKey] = SqlRowStore.Id(parent!);
        var rows = await store.ReadProjectedAsync(definition.Table, definition.Fields, filters, token);
        var row = rows.Single();
        return ProjectRow(kind, row, SqlRowStore.Text(project, "name"),
            parent is null ? null : new Parent(SqlRowStore.Text(parent, "name"), SqlRowStore.Id(parent)), column);
    }

    /// <summary>列表先证明父配置归属，结果与父及字段名称取自同一读快照。</summary>
    public Task<IReadOnlyList<Dictionary<string, object?>>> ListAsync(ConfigurationMetadataKind kind, string parentId, CancellationToken token)
    {
        var projectId = RequireProject();
        var id = ParseId(parentId);
        var definition = Definitions[kind];
        if (definition.ParentKey is null && id != projectId) throw Unavailable();
        return store.Session.InReadSnapshotAsync<IReadOnlyList<Dictionary<string, object?>>>(async () =>
        {
            var projectName = await ReadProjectName(projectId, token);
            var parent = definition.ParentKey is null ? null : await ReadParent(kind, id, projectId, token);
            var filters = ProjectFilters(projectId);
            if (definition.ParentKey is not null) filters[definition.ParentKey] = id;
            var rows = await store.ReadProjectedAsync(definition.Table, definition.Fields, filters, token);
            if (kind == ConfigurationMetadataKind.Button)
                rows.RemoveAll(row => SqlRowStore.Id(row, "config_custom_page_id") != 0);
            if (kind == ConfigurationMetadataKind.PageColumn)
            {
                var columns = await TableColumns(parent!.TableId, projectId, token);
                return rows.Where(row => columns.ContainsKey(SqlRowStore.Id(row, "config_column_id")))
                    .OrderBy(row => SqlRowStore.Id(columns[SqlRowStore.Id(row, "config_column_id")], "sort_no"))
                    .ThenBy(row => SqlRowStore.Id(row))
                    .Select(row => ProjectRow(kind, row, projectName, parent, columns[SqlRowStore.Id(row, "config_column_id")])).ToArray();
            }
            var ordered = kind switch
            {
                ConfigurationMetadataKind.Column or ConfigurationMetadataKind.CustomPage or ConfigurationMetadataKind.Button or ConfigurationMetadataKind.Child =>
                    rows.OrderBy(row => SqlRowStore.Id(row, "sort_no")).ThenBy(row => SqlRowStore.Id(row)),
                ConfigurationMetadataKind.Index =>
                    rows.OrderBy(row => SqlRowStore.Text(row, "index_name"), StringComparer.Ordinal).ThenBy(row => SqlRowStore.Id(row)),
                _ => rows.OrderByDescending(row => row.GetValueOrDefault("insert_time") as DateTime?).ThenByDescending(row => SqlRowStore.Id(row))
            };
            var results = new List<Dictionary<string, object?>>(rows.Count);
            foreach (var row in ordered)
                results.Add(await ProjectStructure(kind, row, projectName, parent, projectId, token));
            return results;
        }, token);
    }

    /// <summary>详情按认证项目和主键查找，并核对父表；未知、已删除及跨项目记录使用同一拒绝。</summary>
    public Task<Dictionary<string, object?>> GetAsync(ConfigurationMetadataKind kind, string recordId, CancellationToken token)
    {
        var projectId = RequireProject();
        var id = ParseId(recordId);
        var definition = Definitions[kind];
        return store.Session.InReadSnapshotAsync(async () =>
        {
            var projectName = await ReadProjectName(projectId, token);
            var row = await ReadOwned(definition.Table, definition.Fields, id, projectId, token);
            if (kind == ConfigurationMetadataKind.Button)
                return await ProjectButtonAsync(row, projectName, projectId, token);
            var parent = definition.ParentKey is null ? null : await ReadParent(kind, SqlRowStore.Id(row, definition.ParentKey), projectId, token);
            Dictionary<string, object?>? column = null;
            if (kind == ConfigurationMetadataKind.PageColumn)
            {
                var columns = await TableColumns(parent!.TableId, projectId, token, SqlRowStore.Id(row, "config_column_id"));
                if (!columns.TryGetValue(SqlRowStore.Id(row, "config_column_id"), out column)) throw Unavailable();
            }
            return kind == ConfigurationMetadataKind.PageColumn
                ? ProjectRow(kind, row, projectName, parent, column)
                : await ProjectStructure(kind, row, projectName, parent, projectId, token);
        }, token);
    }

    /// <summary>沿平台配置工作台的网页登录管理员边界，Agent 授权不能用于配置发现。</summary>
    private long RequireProject()
    {
        if (authorization.RequireIdentity().GrantId is not null) throw Unavailable();
        return ParseId(authorization.RequireAdministrator().ProjectId);
    }

    private static long ParseId(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : throw new ArgumentException("配置标识必须为正整数字符串。");

    private static Dictionary<string, object?> ProjectFilters(long projectId) => new() { ["yz_project_id"] = projectId };

    private async Task<string> ReadProjectName(long projectId, CancellationToken token)
    {
        var rows = await store.ReadProjectedAsync("yz_project", ["name"], new Dictionary<string, object?> { ["id"] = projectId }, token);
        return SqlRowStore.Text(rows.SingleOrDefault() ?? throw Unavailable(), "name");
    }

    private async Task<Dictionary<string, object?>> ReadOwned(string table, string[] fields, long id, long projectId, CancellationToken token)
    {
        var filters = ProjectFilters(projectId);
        filters["id"] = id;
        return (await store.ReadProjectedAsync(table, fields, filters, token)).SingleOrDefault() ?? throw Unavailable();
    }

    /// <summary>页面字段的父页面和基础字段必须来自同一个仍有效的配置表。</summary>
    private async Task<Parent> ReadParent(ConfigurationMetadataKind kind, long id, long projectId, CancellationToken token)
    {
        if (kind is ConfigurationMetadataKind.PageColumn or ConfigurationMetadataKind.Button or ConfigurationMetadataKind.Child)
        {
            var page = await ReadOwned("config_page", ["name", "config_table_id"], id, projectId, token);
            var tableId = SqlRowStore.Id(page, "config_table_id");
            var owner = await ReadOwned("config_table", ["name"], tableId, projectId, token);
            return new(SqlRowStore.Text(page, "name"), tableId, SqlRowStore.Text(owner, "name"));
        }
        var table = await ReadOwned("config_table", ["name"], id, projectId, token);
        return new(SqlRowStore.Text(table, "name"), id);
    }

    private async Task<Dictionary<long, Dictionary<string, object?>>> TableColumns(long tableId, long projectId, CancellationToken token, long? columnId = null)
    {
        var filters = ProjectFilters(projectId);
        filters["config_table_id"] = tableId;
        if (columnId is not null) filters["id"] = columnId;
        var columns = await store.ReadProjectedAsync("config_column", ["id", "name", "column_name", "sort_no"], filters, token);
        return columns.ToDictionary(row => SqlRowStore.Id(row));
    }

    /// <summary>沿用原工具驼峰与显示名，ID 由宿主长整数 JSON 合同输出。</summary>
    private static Dictionary<string, object?> ProjectRow(ConfigurationMetadataKind kind, Dictionary<string, object?> row,
        string projectName, Parent? parent, Dictionary<string, object?>? column = null)
    {
        var result = row.Where(pair => pair.Key != "insert_time").ToDictionary(pair => MetadataRegistry.Camel(pair.Key), pair => pair.Value);
        result["yzProjectName"] = projectName;
        if (kind is ConfigurationMetadataKind.Column or ConfigurationMetadataKind.Page) result["configTableName"] = parent!.Name;
        if (kind == ConfigurationMetadataKind.Page && result.GetValueOrDefault("pageSize") is { } size)
            result["pageSize"] = Convert.ToString(size, CultureInfo.InvariantCulture);
        if (kind == ConfigurationMetadataKind.PageColumn)
        {
            result["configPageName"] = parent!.Name;
            result["configColumnName"] = SqlRowStore.Text(column!, "name");
            result["configColumnColumnName"] = SqlRowStore.Text(column!, "column_name");
            result["configColumnSortNo"] = column!.GetValueOrDefault("sort_no");
        }
        return result;
    }

    private static UnauthorizedAccessException Unavailable() => new("配置不存在或不属于当前项目。");
}
