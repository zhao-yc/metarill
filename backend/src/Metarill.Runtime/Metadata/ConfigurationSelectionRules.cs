using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>保存原单选及多选配置时核对目标元数据，固定查询的条件和权限仍在生成阶段证明。</summary>
internal static class ConfigurationSelectionRules
{
    internal static bool Applies(string kind) => SelectionControlDetail.TargetPageType(kind) is not null;

    /// <summary>类型真正变化时，在项目锁内按旧回执查找活动字段和页面覆盖。</summary>
    internal static Task RequireUnusedPageTypeAsync(SqlRowStore store, long project, long pageId, int previousType,
        CancellationToken token) =>
        previousType is 1 or 2
            ? RequireUnreferencedPagesAsync(store, project, [pageId], [previousType == 1 ? "SelectPage" : "MultiSelectPage"],
                deleting: false, deletedTable: null, displayName: null, token)
            : Task.CompletedTask;

    /// <summary>只阻止删除后仍会存在的引用；整表删除可清理自己的字段和覆盖。</summary>
    internal static Task RequireDeletablePagesAsync(SqlRowStore store, long project, long[] pageIds, long? deletedTable,
        CancellationToken token) =>
        RequireUnreferencedPagesAsync(store, project, pageIds, ["SelectPage", "MultiSelectPage"], deleting: true, deletedTable, displayName: null, token);

    /// <summary>合并实际提交标志，普通保存和字段工作台共用目标页可读判定。</summary>
    internal static bool PublishesDisplay(IReadOnlyDictionary<string, object?> original,
        IReadOnlyDictionary<string, object?>? patch = null)
    {
        object? Value(string key) => patch is not null && patch.TryGetValue(key, out var value)
            ? value : original.GetValueOrDefault(key);
        return MetadataWorkbenchRules.StoredFlag(Value("is_in_grid")) == 1 ||
            MetadataWorkbenchRules.StoredFlag(Value("is_in_edit")) == 1;
    }

    /// <summary>原映射失去最后一个可见标志或被移除时，检查实际使用该页显示字段的选择控件和下拉。</summary>
    internal static async Task RequireUnusedPageDisplayAsync(SqlRowStore store, long project, long pageId,
        long columnId, CancellationToken token)
    {
        var page = (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
            { ["id"] = pageId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (page is null) return;
        var tableId = SqlRowStore.Id(page, "config_table_id");
        var mode = MetadataWorkbenchRules.StoredFlag(page.GetValueOrDefault("type"));
        var column = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
            { ["id"] = columnId, ["config_table_id"] = tableId, ["yz_project_id"] = project }, token))
            .SingleOrDefault();
        if (column is null) return;
        var name = SqlRowStore.Text(column, "column_name");
        // 主键即使没有页面字段映射，仍随原回执返回。
        if (name == "id") return;
        if (mode is 1 or 2)
            await RequireUnreferencedPagesAsync(store, project, [pageId], [mode == 1 ? "SelectPage" : "MultiSelectPage"],
                deleting: false, deletedTable: null, displayName: name, token);
        await ConfigurationListRules.RequireUnusedPageDisplayAsync(store, project, pageId, tableId, name, token);
    }

    /// <summary>按修改前的所属表核对发布页。删除字段时，仅忽略会随字段移除的来源控件。</summary>
    internal static async Task RequireUnusedDisplayColumnAsync(SqlRowStore store, long project, long tableId,
        long columnId, string name, bool deletingColumn, CancellationToken token)
    {
        var primary = name == "id";
        var pageIds = new HashSet<long>();
        if (!primary)
        {
            var mappings = await store.ReadForUpdateAsync("config_page_column", new Dictionary<string, object?>
                { ["config_column_id"] = columnId, ["yz_project_id"] = project }, token);
            pageIds.UnionWith(mappings.Where(mapping => PublishesDisplay(mapping)).Select(mapping => SqlRowStore.Id(mapping, "config_page_id")));
            if (pageIds.Count == 0) return;
        }

        var pages = await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        foreach (var group in pages.Where(page => primary || pageIds.Contains(SqlRowStore.Id(page)))
                     .GroupBy(page => MetadataWorkbenchRules.StoredFlag(page.GetValueOrDefault("type"))))
        {
            if (group.Key is not (1 or 2)) continue;
            await RequireUnreferencedPagesAsync(store, project, group.Select(page => SqlRowStore.Id(page)).ToArray(),
                [group.Key == 1 ? "SelectPage" : "MultiSelectPage"], deleting: false, deletedTable: null,
                displayName: primary ? null : name, token, deletedColumn: deletingColumn ? columnId : null);
        }
    }

    /// <summary>使用项目事务锁下的活动引用。按控件类型及字段 ID 查询，避免加载无关页面明细。</summary>
    private static async Task RequireUnreferencedPagesAsync(SqlRowStore store, long project, long[] pageIds,
        string[] kinds, bool deleting, long? deletedTable, string? displayName, CancellationToken token, long? deletedColumn = null)
    {
        if (pageIds.Length == 0) return;
        var targets = pageIds.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
        var subject = displayName is null ? "该选择页" : $"该选择页的显示字段 {displayName}";
        bool Matches(IReadOnlyDictionary<string, object?> column, string? overlay) =>
            SelectionDefinition(column, overlay) is { } definition && targets.Contains(definition.PageId) &&
            (displayName is null || definition.NameField == displayName || definition.NameField == MetadataNames.Camel(displayName));
        var projectFilter = new Dictionary<string, object?> { ["yz_project_id"] = project };
        foreach (var kind in kinds)
        {
            var controls = (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>(projectFilter)
                { ["control_kind"] = kind }, token))
                .Where(column => (deletedTable is null || SqlRowStore.Id(column, "config_table_id") != deletedTable) &&
                    (deletedColumn is null || SqlRowStore.Id(column) != deletedColumn))
                .ToDictionary(column => SqlRowStore.Id(column));
            foreach (var column in controls.Values)
                if (Matches(column, null))
                    throw new BusinessRuleException($"字段 {SqlRowStore.Text(column, "column_name")} 正在使用{subject}，请先调整引用。");

            foreach (var batch in controls.Keys.Order().Chunk(1000))
            {
                var fields = await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", batch, projectFilter, token);
                foreach (var field in fields)
                {
                    var fromPage = SqlRowStore.Text(field, "config_page_id");
                    if (deleting && targets.Contains(fromPage)) continue;
                    var overlay = SqlRowStore.Text(field, "control_detail");
                    if (!string.IsNullOrWhiteSpace(overlay) &&
                        Matches(controls[SqlRowStore.Id(field, "config_column_id")], overlay))
                        throw new BusinessRuleException($"页面 {fromPage} 的字段覆盖正在使用{subject}，请先调整引用。");
                }
            }
        }
    }

    /// <summary>沿有效控件解析规则识别引用；无法解析的旧明细单独由配置保存与生成报告。</summary>
    private static SelectionControlDetail? SelectionDefinition(IReadOnlyDictionary<string, object?> column, string? overlay)
    {
        try
        {
            return SelectionControlDetail.Resolve(SqlRowStore.Text(column, "control_detail"), overlay,
                SqlRowStore.Text(column, "link_config_page_id"));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>在调用方的项目事务中检查活动目标页、目标表及显示字段，返回已核实的表归属。</summary>
    internal static async Task<TableMetadata> ValidateAsync(SqlRowStore store, long project,
        ColumnMetadata source, string? overlay, CancellationToken token)
    {
        var pageType = SelectionControlDetail.TargetPageType(source.ControlKind) ?? throw new InvalidOperationException("选择控件类型未知。");
        var linkedPage = source.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        SelectionControlDetail original, detail;
        try
        {
            original = SelectionControlDetail.Resolve(source.ControlDetail, null, linkedPage);
            detail = string.IsNullOrWhiteSpace(overlay) ? original : SelectionControlDetail.Resolve(source.ControlDetail, overlay, linkedPage);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new BusinessRuleException("选择页控件明细必须为合法的 JSON 对象，已知配置项须为有效标量。");
        }

        var pageId = PageId(detail.PageId);
        if (!MetadataValidation.IsIdentifier(detail.NameField))
            throw new BusinessRuleException("选择页显示字段必须为有效的数据库字段名。");
        if (!MetadataValidation.IsSortExpression(detail.OrderBy))
            throw new BusinessRuleException("选择页排序只能填写字段名及可选的 ASC 或 DESC。");

        var page = await ReadPageAsync(pageId);
        if (MetadataWorkbenchRules.StoredFlag(page.GetValueOrDefault("type")) != pageType)
            throw new BusinessRuleException(pageType == 1 ? "单选控件的目标页面必须是单选页。" : "多选控件的目标页面必须是多选页。");

        var tableId = SqlRowStore.Id(page, "config_table_id");
        var table = (await store.ReadForUpdateAsync("config_table",
            new Dictionary<string, object?> { ["id"] = tableId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (table is null)
            throw new BusinessRuleException("选择页目标页面缺少当前项目内的活动目标表。");

        var target = MetadataRepository.DecodeRow<TableMetadata>(table);
        // 与配置入口共用项目锁，原目标页与有效目标页均在本次事务内核对。
        if (!original.MatchesTarget(source, detail, target))
            throw new BusinessRuleException("选择页目标页面与关联表声明不一致。");
        if (original.PageId.Length > 0 && original.PageId != detail.PageId &&
            SqlRowStore.Id(await ReadPageAsync(PageId(original.PageId)), "config_table_id") != tableId)
            throw new BusinessRuleException("选择页的页面覆盖必须沿用原目标表。");

        if (target.IsFunctionTable == 1)
            throw new BusinessRuleException("功能表没有可选择的记录。");
        var (display, columns) = await ReadDisplayFieldAsync(store, project, target, tableId, detail.NameField, "选择页", token);
        await RequireProjectedDisplayFieldAsync(store, project, target, pageId, display, columns, token);
        return target;

        async Task<Dictionary<string, object?>> ReadPageAsync(long id) =>
            (await store.ReadForUpdateAsync("config_page",
                new Dictionary<string, object?> { ["id"] = id, ["yz_project_id"] = project }, token)).SingleOrDefault()
                ?? throw new BusinessRuleException("选择页目标页面不存在或不属于当前项目。");
    }

    /// <summary>目标页 ID 按原十进制字符串协议校验，拒绝含有非数字内容的值。</summary>
    private static long PageId(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        value == id.ToString(CultureInfo.InvariantCulture)
            ? id : throw new BusinessRuleException("选择页配置缺少有效目标页面。");

    /// <summary>只核对显示字段，供无需继续读取字段列表的控件使用。</summary>
    internal static Task RequireDisplayFieldAsync(SqlRowStore store, long project, TableMetadata target,
        long tableId, string nameField, string label, CancellationToken token) =>
        ReadDisplayFieldAsync(store, project, target, tableId, nameField, label, token);

    /// <summary>锁定目标字段，供下拉和选择页复用同一批物理及派生列。</summary>
    internal static async Task<(ColumnMetadata Display, ColumnMetadata[] Columns)> ReadDisplayFieldAsync(
        SqlRowStore store, long project, TableMetadata target, long tableId, string nameField, string label, CancellationToken token)
    {
        var columns = await store.ReadForUpdateAsync("config_column",
            new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        var declared = columns.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
        var display = declared.FirstOrDefault(column => column.ColumnName == nameField) ??
            RelationStorageColumns.Expand(target, declared).FirstOrDefault(column => column.ColumnName == nameField) ??
            throw new BusinessRuleException(label + "显示字段在目标表中不存在：" + nameField);
        return (display, declared);
    }

    /// <summary>主键由目标页隐式返回。其它字段须有同项目活动映射并参与列表或详情投影。</summary>
    private static Task RequireProjectedDisplayFieldAsync(SqlRowStore store, long project, TableMetadata table,
        long pageId, ColumnMetadata display, ColumnMetadata[] columns, CancellationToken token)
    {
        var error = "选择页目标页面未开放读取显示字段：" + display.ColumnName;
        if (display.IsVirtualColumn != 0 || table.IsRongyu == 0 && display.ControlKind is ("Title" or "Tab") &&
            MetadataStoragePolicy.Compile(table, columns).Kind(display) == MetadataFieldStorage.Layout)
            throw new BusinessRuleException(error);
        return RequirePageDisplayProjectionAsync(store, project, pageId, display, error, token);
    }

    /// <summary>单选和下拉共用目标页的可见字段查询，主键由生成页面直接开放。</summary>
    internal static async Task RequirePageDisplayProjectionAsync(SqlRowStore store, long project,
        long pageId, ColumnMetadata display, string error, CancellationToken token)
    {
        if (display.ColumnName == "id") return;
        if (!long.TryParse(display.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var fieldId))
            throw new BusinessRuleException(error);
        var projections = await store.ReadForUpdateAsync("config_page_column",
            new Dictionary<string, object?> { ["config_page_id"] = pageId, ["config_column_id"] = fieldId, ["yz_project_id"] = project }, token);
        if (!projections.Select(MetadataRepository.DecodeRow<PageColumnMetadata>).Any(field => field.IsVisibleInGrid() || field.IsVisibleInEdit()))
            throw new BusinessRuleException(error);
    }
}
