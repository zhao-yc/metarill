using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime.Persistence;
using ConditionField = Metarill.Runtime.Metadata.ConfigurationPageReadOnlyRules.ConditionField;

namespace Metarill.Runtime.Metadata;

/// <summary>原详情字段的显隐与条件必填共用规则，配置事务只保护同页已发布的直接依赖。</summary>
internal static class ConfigurationFieldVisibilityRules
{
    /// <summary>兼容明确清空及历史留空；新写入的规则使用实际生成器的结构化解析。</summary>
    internal static void RequireDefinition(string column, string definition)
    {
        if (string.IsNullOrWhiteSpace(definition)) return;
        try { _ = ButtonVisibilityRule.Compile(definition); }
        catch (ArgumentException)
        {
            throw new BusinessRuleException($"字段 {column} 的显示条件格式无效，请核对条件和比较运算。");
        }
    }

    /// <summary>详情使用实际编辑区发布标志；只读字段也可能带显示条件。</summary>
    internal static bool Edits(IReadOnlyDictionary<string, object?> field, IReadOnlyDictionary<string, object?>? patch = null) =>
        MetadataWorkbenchRules.StoredFlag(patch is not null && patch.TryGetValue("is_in_edit", out var value)
            ? value : field.GetValueOrDefault("is_in_edit")) == 1;

    /// <summary>普通配置按失去的原映射及合并后的新映射判断同一页的条件。</summary>
    internal static async Task RequireUnusedMappingAsync(SqlRowStore store, long project, long pageId, long columnId,
        long removedMappingId, IReadOnlyDictionary<string, object?>? replacement, bool directValueRetained,
        IEnumerable<ConfigurationButtonVisibilityRules.Definition> buttons, CancellationToken token)
    {
        var page = (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
            { ["id"] = pageId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (page is null) return;
        var columns = await ReadColumnsAsync(store, project, SqlRowStore.Id(page, "config_table_id"), token);
        var column = columns.SingleOrDefault(row => SqlRowStore.Id(row) == columnId);
        if (column is null || SqlRowStore.Text(column, "column_name") == "id") return;
        var field = new ConditionField(column);
        if (!directValueRetained) ConfigurationButtonVisibilityRules.RequireUnused(buttons, field);
        var consumers = directValueRetained ? [] : columns.Where(row => LosesField(row, field, null)).ToArray();
        var mayPublishImplicitName = CanPublishImplicitName(column);
        if (consumers.Length == 0 && !mayPublishImplicitName) return;
        var mappings = await store.ReadForUpdateAsync("config_page_column", new Dictionary<string, object?>
            { ["config_page_id"] = pageId, ["yz_project_id"] = project }, token);
        var retained = mappings.Where(row => SqlRowStore.Id(row) != removedMappingId && Edits(row))
            .Select(row => SqlRowStore.Id(row, "config_column_id")).ToHashSet();
        if (replacement is not null && Edits(replacement)) retained.Add(SqlRowStore.Id(replacement, "config_column_id"));
        var consumer = consumers.FirstOrDefault(row => retained.Contains(SqlRowStore.Id(row)));
        if (consumer is not null) throw InUse(page, field, consumer);
        if (mayPublishImplicitName)
        {
            var table = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>
                { ["id"] = SqlRowStore.Id(page, "config_table_id"), ["yz_project_id"] = project }, token)).SingleOrDefault();
            if (table is not null)
                await RequireRetainedImplicitNameAsync(store, project, page, table, column, columns,
                    columns.Where(row => retained.Contains(SqlRowStore.Id(row))), buttons, token);
        }
    }

    /// <summary>批量工作台传入最终仍在详情发布的列，同批移除条件拥有者和依赖时可以保存。</summary>
    internal static void RequireUnusedMapping(IReadOnlyDictionary<string, object?> page, IReadOnlyDictionary<string, object?> column,
        IEnumerable<IReadOnlyDictionary<string, object?>> editable)
        => RequireUnusedMapping(page, new ConditionField(column), editable);

    internal static void RequireUnusedMapping(IReadOnlyDictionary<string, object?> page, ConditionField field,
        IEnumerable<IReadOnlyDictionary<string, object?>> editable)
    {
        if (field.Name == "id") return;
        var consumer = editable.FirstOrDefault(row => LosesField(row, field, null));
        if (consumer is not null) throw InUse(page, field, consumer);
    }

    /// <summary>隐藏原关系控件会撤掉它的自动名称投影，按保存后的详情规则核对依赖。</summary>
    internal static async Task RequireRetainedImplicitNameAsync(SqlRowStore store, long project, IReadOnlyDictionary<string, object?> page,
        Dictionary<string, object?> table, Dictionary<string, object?> column,
        IEnumerable<Dictionary<string, object?>> declared, IEnumerable<IReadOnlyDictionary<string, object?>> editable,
        IEnumerable<ConfigurationButtonVisibilityRules.Definition> buttons, CancellationToken token)
    {
        if (!CanPublishImplicitName(column)) return;
        var source = MetadataRepository.DecodeRow<ColumnMetadata>(column);
        var fields = declared.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
        var owner = MetadataRepository.DecodeRow<TableMetadata>(table);
        if (ImplicitRuleField(owner, source, fields) is not { } display) return;
        var consumer = editable.FirstOrDefault(row => LosesField(row, display, null));
        await RequireUnusedImplicitNameAsync(store, project, source, display, page, consumer, buttons, token);
    }

    /// <summary>单值关系先核对原配置确实有稳定可读取的目标名称，历史未接通的规则仍可清理。</summary>
    private static async Task RequireUnusedImplicitNameAsync(SqlRowStore store, long project, ColumnMetadata source,
        ConditionField display, IReadOnlyDictionary<string, object?> page, IReadOnlyDictionary<string, object?>? consumer,
        IEnumerable<ConfigurationButtonVisibilityRules.Definition> buttons, CancellationToken token)
    {
        var button = ConfigurationButtonVisibilityRules.FindUse(buttons, display);
        if (consumer is null && button is null && !ConfigurationPageReadOnlyRules.UsesField(page, display)) return;
        if (source.ControlKind is "List" or "SelectPage" && !await HasOriginalSingleNameAsync(store, project, source, token)) return;
        ConfigurationPageReadOnlyRules.RequireUnusedMapping(page, display);
        if (consumer is not null) throw InUse(page, display, consumer);
        if (button is not null) throw ConfigurationButtonVisibilityRules.InUse(button, display);
    }

    /// <summary>按控件归属识别可能由来源发布的自动名称。</summary>
    internal static ConditionField? ImplicitRuleField(TableMetadata table, ColumnMetadata source,
        IReadOnlyList<ColumnMetadata> fields)
    {
        var name = source.ControlKind switch
        {
            "CascadeTree" => CascadeTreeStorageColumns.ImplicitReadName(table, source, fields),
            "List" or "SelectPage" => ImplicitSingleName(table, source, fields),
            _ => MultiNameStorageColumns.ImplicitReadName(table, source, fields)
        };
        return name is null ? null : new ConditionField(name, source.ControlKind, "string");
    }

    /// <summary>只有实体表的非冗余单值关系可自动发布原名称，显式同名字段沿独立映射管理。</summary>
    private static string? ImplicitSingleName(TableMetadata table, ColumnMetadata source, IReadOnlyList<ColumnMetadata> fields)
    {
        if (table is not { IsRongyu: 0, IsView: 0, IsFunctionTable: 0 } || source.ConfigTableId != table.Id ||
            source.IsVirtualColumn != 0 || source.Extra.GetValueOrDefault("isJoinColumn").ToString() is "1" or "True" ||
            source.ColumnName.Length <= 3 || !source.ColumnName.EndsWith("_id", StringComparison.Ordinal))
            return null;
        var label = SelectionControlDetail.DeclaredNameField(source.ControlDetail);
        if (label.Equals("id", StringComparison.OrdinalIgnoreCase) || !MetadataValidation.IsIdentifier(label)) return null;
        var alias = source.ColumnName[..^3] + "_" + label;
        return fields.Any(column => column.ColumnName.Equals(alias, StringComparison.OrdinalIgnoreCase)) ? null : alias;
    }

    /// <summary>复用原配置的目标页、范围和显示字段校验。只接受生成器支持的文本或有类型标量。</summary>
    private static async Task<bool> HasOriginalSingleNameAsync(SqlRowStore store, long project, ColumnMetadata source,
        CancellationToken token)
    {
        try
        {
            ColumnMetadata? label;
            if (source.ControlKind == "List")
                label = (await ConfigurationListRules.ValidateAsync(store, project, source, null, token))?.Display;
            else
            {
                var target = await ConfigurationSelectionRules.ValidateAsync(store, project, source, null, token);
                (label, _) = await ConfigurationSelectionRules.ReadDisplayFieldAsync(store, project, target,
                    MetadataWorkbenchRules.ParseId(target.Id), SelectionControlDetail.DeclaredNameField(source.ControlDetail),
                    "选择页", token, SelectionControlDetail.DisplayComparison(source.ControlKind));
            }
            return label is not null && !ExactDataManageValues.IsSensitiveField(label.ColumnName) &&
                !ArrayFieldControl.UsesJsonArray(label.LogicalType, label.ControlKind) &&
                (label.LogicalType is "string" or "text" or "json" or "varchar" || MultiValueLabel.IsTyped(label.LogicalType));
        }
        catch (BusinessRuleException) { return false; }
    }

    private static bool CanPublishImplicitName(IReadOnlyDictionary<string, object?> column) =>
        SqlRowStore.Text(column, "control_kind") is "CascadeTree" or "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase";

    /// <summary>表级定义移除自动名称时，在原来发布该值的页面核对只读及仍有效的表单规则。</summary>
    internal static async Task RequireRetainedImplicitNameAfterColumnChangeAsync(SqlRowStore store, long project,
        long tableId, long sourceId, ColumnMetadata source, ConditionField display, IReadOnlyList<Dictionary<string, object?>> columns,
        bool removesSource, CancellationToken token)
    {
        var consumers = columns.Where(row => (!removesSource || SqlRowStore.Id(row) != sourceId) &&
            LosesField(row, display, null)).ToDictionary(row => SqlRowStore.Id(row));
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var mappings = new List<Dictionary<string, object?>>();
        foreach (var ids in consumers.Keys.Append(sourceId).Distinct().Chunk(1000))
            mappings.AddRange(await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", ids, scope, token));
        var readablePages = mappings.Where(row => SqlRowStore.Id(row, "config_column_id") == sourceId &&
            ConfigurationSelectionRules.PublishesDisplay(row)).Select(row => SqlRowStore.Id(row, "config_page_id")).ToHashSet();
        if (readablePages.Count == 0) return;
        var editableConsumers = mappings.Where(row => Edits(row) && consumers.ContainsKey(SqlRowStore.Id(row, "config_column_id")))
            .ToLookup(row => SqlRowStore.Id(row, "config_page_id"), row => consumers[SqlRowStore.Id(row, "config_column_id")]);
        scope["config_table_id"] = tableId;
        var pages = await store.ReadForUpdateAsync("config_page", scope, token);
        var buttons = await ConfigurationButtonVisibilityRules.ReadAsync(store, project, readablePages, token);
        foreach (var page in pages.Where(row => readablePages.Contains(SqlRowStore.Id(row))))
        {
            var consumer = editableConsumers[SqlRowStore.Id(page)].FirstOrDefault();
            await RequireUnusedImplicitNameAsync(store, project, source, display, page, consumer, buttons[SqlRowStore.Id(page)], token);
        }
    }

    /// <summary>保护同页条件使用的字段名、常量标签及 JSON 路径，软删规则拥有者可以一并移除其规则。</summary>
    internal static async Task RequireRetainedColumnAsync(SqlRowStore store, long project, long tableId, long columnId,
        IReadOnlyDictionary<string, object?> original, IReadOnlyDictionary<string, object?>? replacement, bool removeConsumer,
        CancellationToken token)
    {
        var before = new ConditionField(original);
        var after = replacement is null ? (ConditionField?)null : new ConditionField(replacement);
        if (before == after) return;
        var columns = await ReadColumnsAsync(store, project, tableId, token);
        var consumers = columns.Where(row => (!removeConsumer || SqlRowStore.Id(row) != columnId) && LosesField(row, before, after))
            .ToDictionary(row => SqlRowStore.Id(row));
        if (consumers.Count == 0) return;
        var mappings = new List<Dictionary<string, object?>>();
        foreach (var ids in consumers.Keys.Append(columnId).Distinct().Chunk(1000))
            mappings.AddRange(await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", ids,
                new Dictionary<string, object?> { ["yz_project_id"] = project }, token));
        var readable = mappings.Where(row => SqlRowStore.Id(row, "config_column_id") == columnId &&
            ConfigurationSelectionRules.PublishesDisplay(row)).Select(row => SqlRowStore.Id(row, "config_page_id")).ToHashSet();
        var used = mappings.Where(row => Edits(row) && consumers.ContainsKey(SqlRowStore.Id(row, "config_column_id")) &&
            (before.Name == "id" || readable.Contains(SqlRowStore.Id(row, "config_page_id")))).ToArray();
        if (used.Length == 0) return;
        var pages = await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        var byPage = pages.ToDictionary(row => SqlRowStore.Id(row));
        var binding = used.FirstOrDefault(row => byPage.ContainsKey(SqlRowStore.Id(row, "config_page_id")));
        if (binding is not null) throw InUse(byPage[SqlRowStore.Id(binding, "config_page_id")], before,
            consumers[SqlRowStore.Id(binding, "config_column_id")]);
    }

    private static Task<List<Dictionary<string, object?>>> ReadColumnsAsync(SqlRowStore store, long project, long tableId,
        CancellationToken token) =>
        store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
            { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);

    /// <summary>只匹配已解析的字段标识。无效历史规则仍可单独修改或清空。</summary>
    private static bool LosesField(IReadOnlyDictionary<string, object?> consumer, ConditionField before, ConditionField? after)
    {
        var definition = SqlRowStore.Text(consumer, "visible_condition");
        if (string.IsNullOrWhiteSpace(definition)) return false;
        ButtonVisibilityRule rule;
        try { rule = ButtonVisibilityRule.Compile(definition); }
        catch (ArgumentException) { return false; }
        return rule.Fields.Any(path => before.Matches(path) &&
            (after is null || !after.Value.Matches(path) || SupportsNestedPath(before, path) && !SupportsNestedPath(after.Value, path)));
    }

    /// <summary>保护已声明的 JSON 对象路径与数组计数，普通文本不能替代它们。</summary>
    private static bool SupportsNestedPath(ConditionField field, string path) =>
        ArrayFieldControl.UsesJsonArray(field.LogicalType, field.Control)
            ? ButtonVisibilityRule.ArrayLengthRoot(path) is not null
            : field.LogicalType.Equals("json", StringComparison.OrdinalIgnoreCase) && ButtonVisibilityRule.JsonPathRoot(path) is not null;

    private static BusinessRuleException InUse(IReadOnlyDictionary<string, object?> page, ConditionField field,
        IReadOnlyDictionary<string, object?> consumer) =>
        new($"页面 {SqlRowStore.Text(page, "id")} 的字段 {SqlRowStore.Text(consumer, "column_name")} 的显示条件正在使用字段 {field.Name}，请先调整条件。");
}
