using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;
using ConditionField = Metarill.Runtime.Metadata.ConfigurationPageReadOnlyRules.ConditionField;

namespace Metarill.Runtime.Metadata;

/// <summary>功能表无列表读回，按保存后实际发布的详情字段保护原规则和候选。</summary>
internal static class ConfigurationFunctionFormRules
{
    /// <summary>单条保存读取锁定的原功能页，把删除或替换折入下一份详情映射。</summary>
    internal static async Task<bool> CheckMappingAsync(SqlRowStore store, long project, long pageId,
        long mappingId, IReadOnlyDictionary<string, object?>? replacement, CancellationToken token)
    {
        var scope = new Dictionary<string, object?> { ["id"] = pageId, ["yz_project_id"] = project };
        var page = (await store.ReadForUpdateAsync("config_page", scope, token)).SingleOrDefault();
        if (page is null) return false;
        var tableId = SqlRowStore.Id(page, "config_table_id");
        scope["id"] = tableId;
        var table = (await store.ReadForUpdateAsync("config_table", scope, token)).SingleOrDefault();
        if (table is null || !ConfigurationPageDefaults.IsFunctionTable(table)) return false;
        var columns = await store.ReadForUpdateAsync("config_column",
            new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token);
        var mappings = await store.ReadForUpdateAsync("config_page_column",
            new Dictionary<string, object?> { ["config_page_id"] = pageId, ["yz_project_id"] = project }, token);
        var previousEdit = mappings.Where(mapping => ConfigurationFieldVisibilityRules.Edits(mapping)).ToArray();
        IEnumerable<IReadOnlyDictionary<string, object?>> nextEdit = previousEdit.Where(mapping => SqlRowStore.Id(mapping) != mappingId);
        if (replacement is not null && ConfigurationFieldVisibilityRules.Edits(replacement))
        {
            var before = mappings.SingleOrDefault(mapping => SqlRowStore.Id(mapping) == mappingId);
            var after = before is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(before);
            foreach (var field in replacement) after[field.Key] = field.Value;
            nextEdit = nextEdit.Append(after);
        }
        await RequireRetainedInputsAsync(store, project, page, table, columns, previousEdit, nextEdit, token);
        return true;
    }

    /// <summary>同批撤下输入及其唯一使用方可以保存。只检查本次失去的详情值，便于清理旧配置。</summary>
    internal static async Task RequireRetainedInputsAsync(SqlRowStore store, long project,
        IReadOnlyDictionary<string, object?> page, IReadOnlyDictionary<string, object?> table,
        IEnumerable<Dictionary<string, object?>> columns, IEnumerable<IReadOnlyDictionary<string, object?>> previousEdit,
        IEnumerable<IReadOnlyDictionary<string, object?>> nextEdit, CancellationToken token)
    {
        var previous = previousEdit.ToArray();
        var active = nextEdit.ToArray();
        var retained = active.Select(mapping => SqlRowStore.Id(mapping, "config_column_id")).ToHashSet();
        var lost = previous.Select(mapping => SqlRowStore.Id(mapping, "config_column_id")).Where(id => !retained.Contains(id)).ToHashSet();
        var fields = columns.Where(row => !MetadataNames.IsSystemColumn(SqlRowStore.Text(row, "column_name")))
            .ToDictionary(row => SqlRowStore.Id(row));
        await RequireRetainedDictionaryParentAsync(store, project, SqlRowStore.Id(page), fields, fields, previous, active, token);
        var names = DisplayNames(fields, active).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        var removed = lost.Where(fields.ContainsKey).Select(id => fields[id])
            .Where(field => !names.Contains(SqlRowStore.Text(field, "column_name"))).ToArray();
        var consumers = retained.Where(fields.ContainsKey).Select(id => fields[id]).ToArray();
        var lostNames = LostDisplayNames(DisplayNames(fields, previous), names, consumers);
        if (removed.Length == 0 && lostNames.Length == 0) return;

        var pageId = SqlRowStore.Id(page);
        var buttons = (await ConfigurationButtonVisibilityRules.ReadAsync(store, project, [pageId], token))[pageId];
        foreach (var field in removed)
        {
            ConfigurationPageReadOnlyRules.RequireUnusedMapping(page, field);
            ConfigurationFieldVisibilityRules.RequireUnusedMapping(page, field, consumers);
            ConfigurationButtonVisibilityRules.RequireUnused(buttons, new(field));
        }
        RequireUnusedNames(page, lostNames, consumers, buttons);
        var lostInputs = removed.Select(field => SqlRowStore.Text(field, "column_name")).Concat(LostControlInputs(lostNames));
        await ConfigurationRelationFormReferences.RequireUnusedFunctionInputsAsync(store, project, pageId,
            SqlRowStore.Text(table, "table_name"), fields, lostInputs, active, token);
    }

    /// <summary>表级字段变化时，按每页原覆盖重算选择和级联规则依赖。</summary>
    internal static async Task RequireRetainedColumnNamesAsync(SqlRowStore store, long project, long tableId,
        long columnId, IReadOnlyDictionary<string, object?> original, IReadOnlyDictionary<string, object?>? replacement,
        CancellationToken token)
    {
        if (replacement is not null && new[] { "column_name", "logical_type", "column_type", "control_kind", "control_detail", "is_join_column",
            "link_config_table_id", "link_config_page_id", "join_table" }
            .All(field => SqlRowStore.Text(original, field) == SqlRowStore.Text(replacement, field)))
            return;
        var scope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var owner = (await store.ReadForUpdateAsync("config_table", new Dictionary<string, object?>(scope)
            { ["id"] = tableId }, token)).SingleOrDefault();
        if (owner is null || !ConfigurationPageDefaults.IsFunctionTable(owner)) return;
        var tableScope = new Dictionary<string, object?>(scope) { ["config_table_id"] = tableId };
        var rows = await store.ReadForUpdateAsync("config_column", tableScope, token);
        var originalFields = rows.ToDictionary(row => SqlRowStore.Id(row));
        if (!originalFields.TryGetValue(columnId, out var source)) return;
        var currentFields = new Dictionary<long, Dictionary<string, object?>>(originalFields);
        if (replacement is null) currentFields.Remove(columnId);
        else
        {
            var next = new Dictionary<string, object?>(source);
            foreach (var field in replacement) next[field.Key] = field.Value;
            currentFields[columnId] = next;
        }

        // 回写属性可能没有独立页面映射，按当前页全部来源确认变更是否撤掉最后一条路径。
        var pages = await store.ReadForUpdateAsync("config_page", tableScope, token);
        var pageIds = pages.Select(page => SqlRowStore.Id(page)).ToArray();
        var buttons = await ConfigurationButtonVisibilityRules.ReadAsync(store, project, pageIds, token);
        foreach (var group in pages.Chunk(1000))
        {
            var ids = group.Select(page => SqlRowStore.Id(page)).ToArray();
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_page_id", ids, scope, token);
            var byPage = mappings.Where(mapping => ConfigurationFieldVisibilityRules.Edits(mapping))
                .ToLookup(mapping => SqlRowStore.Id(mapping, "config_page_id"));
            foreach (var page in group)
            {
                var pageId = SqlRowStore.Id(page);
                var active = byPage[pageId].ToArray();
                await RequireRetainedDictionaryParentAsync(store, project, pageId, originalFields, currentFields, active, active, token);
                var currentNames = DisplayNames(currentFields, active).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
                var consumers = active.Select(mapping => currentFields.GetValueOrDefault(SqlRowStore.Id(mapping, "config_column_id")))
                    .OfType<Dictionary<string, object?>>().ToArray();
                var lost = LostDisplayNames(DisplayNames(originalFields, active), currentNames, consumers);
                RequireUnusedNames(page, lost, consumers, buttons[pageId]);
                await ConfigurationRelationFormReferences.RequireUnusedFunctionInputsAsync(store, project, pageId,
                    SqlRowStore.Text(owner, "table_name"), currentFields, LostControlInputs(lost), active, token);
            }
        }
    }

    /// <summary>编辑字典页时按实际控件配置保护仍在使用的功能表父值，允许切换到已有唯一输入的其它父级。</summary>
    internal static void RequireDictionaryPageParents(MetadataCatalog previous, MetadataCatalog updated, TableMetadata target,
        PageMetadata originalPage, PageMetadata candidate)
    {
        var forms = previous.ConfigTables.Where(table => table.IsFunctionTable == 1).Select(table => table.Id)
            .ToHashSet(StringComparer.Ordinal);
        var pages = previous.ConfigPages.Where(page => forms.Contains(page.ConfigTableId) && MetadataFormDefault.EmitsDetail(page))
            .ToDictionary(page => page.Id, StringComparer.Ordinal);
        var columns = previous.ConfigColumns.Where(column => forms.Contains(column.ConfigTableId) &&
                !MetadataNames.IsSystemColumn(column.ColumnName))
            .ToDictionary(column => column.Id, StringComparer.Ordinal);

        var mappings = previous.ConfigPageColumns.Where(field => field.IsVisibleInEdit() && pages.ContainsKey(field.ConfigPageId));
        foreach (var group in mappings.GroupBy(field => field.ConfigPageId, StringComparer.Ordinal))
        {
            var page = pages[group.Key];
            var fields = group.Where(field => columns.TryGetValue(field.ConfigColumnId, out var column) &&
                column.ConfigTableId == page.ConfigTableId).ToArray();
            var inputs = fields.Select(field => columns[field.ConfigColumnId]).DistinctBy(column => column.Id).ToArray();
            foreach (var field in fields)
            {
                var control = columns[field.ConfigColumnId];
                var kind = control.ControlKind;
                var overlay = field.Extra.GetValueOrDefault("controlDetail").ToString();
                var dictionary = ConfigurationCascadeRules.ResolveFunctionDictionary(previous, control, overlay);
                if (dictionary is not { } definition || definition.Page?.Id != originalPage.Id ||
                    PublishedParent(previous, target, originalPage, kind, definition.WhereSql) is not { } oldBinding ||
                    !HasUniqueParentInput(inputs, control.Id, oldBinding))
                    continue;

                var binding = PublishedParent(updated, target, candidate, kind, definition.WhereSql);
                if (binding is not { } newBinding || !HasUniqueParentInput(inputs, control.Id, newBinding))
                    throw new BusinessRuleException($"功能表页面 {page.Id} 的字段 {control.ColumnName} 使用字典页 {candidate.Id}，请保留有效父级及唯一可读的父字段。");
            }
        }
    }

    /// <summary>比较改动前后的有效详情，保留已有发布字典所需的唯一父字段。</summary>
    private static async Task RequireRetainedDictionaryParentAsync(SqlRowStore store, long project, long pageId,
        IReadOnlyDictionary<long, Dictionary<string, object?>> previousFields,
        IReadOnlyDictionary<long, Dictionary<string, object?>> currentFields,
        IReadOnlyCollection<IReadOnlyDictionary<string, object?>> previousMappings,
        IReadOnlyCollection<IReadOnlyDictionary<string, object?>> currentMappings, CancellationToken token)
    {
        var previous = VisibleFields(previousFields, previousMappings);
        var current = VisibleFields(currentFields, currentMappings);
        // 父值只取实际开放的标量字段，普通详情样式或排序不需要重新锁读字典目录。
        if (previous.Count == current.Count &&
            previous.All(field => current.TryGetValue(field.Key, out var next) && ReferenceEquals(field.Value.Column, next.Column)))
            return;

        MetadataCatalog? catalog = null;
        foreach (var (id, field) in current)
        {
            var kind = SqlRowStore.Text(field.Column, "control_kind");
            if (kind is not ("List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase") ||
                !previous.TryGetValue(id, out var oldField) || SqlRowStore.Text(oldField.Column, "control_kind") != kind)
                continue;

            catalog ??= await ConfigurationCascadeRules.ReadConditionCatalogAsync(store, project, token);
            var oldControl = MetadataRepository.DecodeRow<ColumnMetadata>(oldField.Column);
            var control = MetadataRepository.DecodeRow<ColumnMetadata>(field.Column);
            var before = ConfigurationCascadeRules.ResolveFunctionDictionary(catalog, oldControl, oldField.Overlay);
            var after = ConfigurationCascadeRules.ResolveFunctionDictionary(catalog, control, field.Overlay);
            if (before is not { } previousDictionary || after is not { } dictionary ||
                previousDictionary.Table.Id != dictionary.Table.Id || previousDictionary.Page?.Id != dictionary.Page?.Id ||
                PublishedParent(catalog, previousDictionary.Table, previousDictionary.Page, kind, previousDictionary.WhereSql) is not { } oldBinding)
                continue;

            var binding = previousDictionary.WhereSql == dictionary.WhereSql
                ? oldBinding : PublishedParent(catalog, dictionary.Table, dictionary.Page, kind, dictionary.WhereSql);
            if (binding is { } currentBinding && currentBinding.Parent.Id == oldBinding.Parent.Id &&
                HasUniqueParentInput(previous.Values.Select(field => MetadataRepository.DecodeRow<ColumnMetadata>(field.Column)), oldControl.Id, oldBinding) &&
                !HasUniqueParentInput(current.Values.Select(field => MetadataRepository.DecodeRow<ColumnMetadata>(field.Column)), control.Id, currentBinding))
            {
                var target = dictionary.Page is { } page ? $"字典页 {page.Id}" : $"字典表 {dictionary.Table.TableName}";
                throw new BusinessRuleException($"功能表页面 {pageId} 的字段 {control.ColumnName} 使用{target}，请保留唯一可读的父字段。");
            }
        }

        static Dictionary<long, (Dictionary<string, object?> Column, string Overlay)> VisibleFields(
            IReadOnlyDictionary<long, Dictionary<string, object?>> fields, IEnumerable<IReadOnlyDictionary<string, object?>> mappings)
        {
            var result = new Dictionary<long, (Dictionary<string, object?>, string)>();
            foreach (var mapping in mappings)
            {
                var id = SqlRowStore.Id(mapping, "config_column_id");
                if (fields.TryGetValue(id, out var column))
                    result.TryAdd(id, (column, SqlRowStore.Text(mapping, "control_detail")));
            }
            return result;
        }
    }

    /// <summary>按同一个字段资格判断原映射和新字典范围，找到第二个输入即可确认歧义。</summary>
    private static bool HasUniqueParentInput(IEnumerable<ColumnMetadata> fields, string controlId,
        (TableMetadata Parent, bool AllowInt32) binding) =>
        fields.Where(field => MetadataColumnTypePolicy.SuppliesFunctionParent(field, controlId, binding.Parent, binding.AllowInt32))
            .Take(2).Count() == 1;

    /// <summary>用真实字典与有效控件条件核对父值；普通记录父键沿用主键的位宽。</summary>
    private static (TableMetadata Parent, bool AllowInt32)? PublishedParent(MetadataCatalog catalog, TableMetadata table,
        PageMetadata? page, string kind, string whereSql)
    {
        try
        {
            var scope = page is null ? null : NonRedundantReads.CompileFunctionDictionaryPageParent(catalog, table, page, kind);
            // 物理多值父键可以单独成立，仍须用生成阶段的规则校验全局字典的精确匹配字段。
            if (scope is not null && page is not null && GlobalCrossTableTarget.DeclaresExactPage(table, page))
                _ = GlobalCrossTableTarget.ExactPageParent(catalog, table, page);
            if (kind is ("List" or "MultiCheckBoxDatabase") &&
                FixedConditionPlan.ReadVariableReferences(whereSql).Any(MultiTargetParentScope.IsParameter))
                scope = ApplyControlParent(catalog, table, page, scope, kind, whereSql);
            if (scope is null) return null;
            var allowInt32 = scope.StoredCrossInt32Key is not null ||
                scope.LogicalAlternateKey(catalog, table)?.LogicalType == "int32";
            return (scope.Parent, allowInt32);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
        {
            // 已经无效的历史绑定仍可清理，只有可发布的父字段需要随本次更改保留。
            return null;
        }
    }

    /// <summary>下拉复用生成阶段的合并证明，独立复选只从当前明细确定一个普通物理父键。</summary>
    private static MultiTargetParentScope? ApplyControlParent(MetadataCatalog catalog, TableMetadata table, PageMetadata? page,
        MultiTargetParentScope? pageScope, string kind, string whereSql)
    {
        var columns = RelationStorageColumns.ForTable(catalog, table).ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        var syntax = FixedConditionPlan.Compile(whereSql, columns.Keys);
        var terms = syntax.Terms.Where(term => term.Values.Any(value => value.Kind == FixedConditionValueKind.Variable &&
            MultiTargetParentScope.IsParameter(value.Text))).ToArray();
        if (terms.Any(term => term is not { Comparison: FixedConditionComparison.Equal, Values.Count: 1 }))
            return null;
        var fields = terms.Select(term => columns[term.Field]).DistinctBy(column => column.Id).ToArray();
        if (kind == "List")
            return page is null ? null : NonRedundantReads.ResolveFunctionListControlParent(catalog, table, page, pageScope, fields).Scope;
        if (pageScope is not null)
            return fields.All(field => pageScope.HasTarget(field.Id)) ? pageScope : null;
        if (fields.Length != 1) return null;
        return MultiTargetParentScope.CompileCheckboxParent(catalog, table, syntax) is { Global: false, Logical: false } parent
            ? parent : null;
    }

    /// <summary>按原详情实际发布的控件声明识别字段回写。单值的辅助名需有表级定义。</summary>
    private static IEnumerable<ConditionField> DisplayNames(IReadOnlyDictionary<long, Dictionary<string, object?>> fields,
        IEnumerable<IReadOnlyDictionary<string, object?>> mappings)
    {
        foreach (var mapping in mappings)
        {
            if (!fields.TryGetValue(SqlRowStore.Id(mapping, "config_column_id"), out var column))
                continue;
            var kind = SqlRowStore.Text(column, "control_kind");
            var detail = SqlRowStore.Text(mapping, "control_detail");
            if (kind is "MultiSelectPage" or "MultiCheckBoxDatabase")
            {
                if (MultiNameStorageColumns.FunctionFormReadName(MetadataRepository.DecodeRow<ColumnMetadata>(column), detail) is { } name)
                    yield return new(name, kind, "string");
            }
            else if (kind == "CascadeTree")
            {
                foreach (var field in ConfigurationCascadeRules.FunctionFormOutputs(MetadataRepository.DecodeRow<ColumnMetadata>(column), detail))
                    yield return new(field, "CascadeTree", "string");
            }
            else if (kind is "List" or "SelectPage" &&
                SingleDisplayName(MetadataRepository.DecodeRow<ColumnMetadata>(column), detail) is { } alias &&
                fields.Values.SingleOrDefault(field => SqlRowStore.Text(field, "column_name")
                    .Equals(alias, StringComparison.OrdinalIgnoreCase)) is { } display)
            {
                var field = new ConditionField(display);
                if (!MetadataNames.IsSystemColumn(field.Name) && !ExactDataManageValues.IsSensitiveField(field.Name) &&
                    !ArrayFieldControl.UsesJsonArray(field.LogicalType, field.Control))
                    yield return new(field.Name, kind, field.LogicalType);
            }
        }
    }

    /// <summary>按控件有效覆盖计算名称属性，主键回显仍直接使用来源 ID。</summary>
    private static string? SingleDisplayName(ColumnMetadata source, string detail)
    {
        if (source.ControlKind == "SelectPage" && !source.ColumnName.EndsWith("_id", StringComparison.Ordinal)) return null;
        try
        {
            var label = source.ControlKind == "List" ? ConfigurationListRules.ReadDefinition(source, detail)?.NameField :
                SelectionControlDetail.Resolve(source.ControlDetail, detail).NameField;
            return label is not null && label != "id" && MetadataValidation.IsIdentifier(label)
                ? SelectionControlDetail.DisplayColumnName(source.ColumnName, label) : null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            // 历史无效控件仍可修订或移除，正式候选定义继续由配置校验处理。
            return null;
        }
    }

    /// <summary>单值回填和同名的独立详情标量提供同一个表单属性。名称数组仍由实际回填控件提供。</summary>
    private static ConditionField[] LostDisplayNames(IEnumerable<ConditionField> previous, IReadOnlySet<string> outputs,
        IEnumerable<IReadOnlyDictionary<string, object?>> published)
    {
        var scalars = published.Select(row => new ConditionField(row))
            .Where(field => !ExactDataManageValues.IsSensitiveField(field.Name) &&
                !ArrayFieldControl.UsesJsonArray(field.LogicalType, field.Control))
            .Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        return previous.Where(field => !outputs.Contains(field.Name) &&
            !(IsScalarOutput(field) && scalars.Contains(field.Name))).ToArray();
    }

    /// <summary>候选可使用单值名称或级联标量，名称数组只参与原表单规则。</summary>
    private static IEnumerable<string> LostControlInputs(IEnumerable<ConditionField> lost) =>
        lost.Where(IsScalarOutput).Select(field => field.Name);

    private static bool IsScalarOutput(ConditionField field) => field.Control is "CascadeTree" or "List" or "SelectPage";

    /// <summary>同一回显可被详情只读、字段显隐或原按钮引用。</summary>
    private static void RequireUnusedNames(IReadOnlyDictionary<string, object?> page, IEnumerable<ConditionField> lost,
        IEnumerable<IReadOnlyDictionary<string, object?>> consumers,
        IEnumerable<ConfigurationButtonVisibilityRules.Definition> buttons)
    {
        foreach (var field in lost)
        {
            ConfigurationPageReadOnlyRules.RequireUnusedMapping(page, field);
            ConfigurationFieldVisibilityRules.RequireUnusedMapping(page, field, consumers);
            ConfigurationButtonVisibilityRules.RequireUnused(buttons, field);
        }
    }
}
