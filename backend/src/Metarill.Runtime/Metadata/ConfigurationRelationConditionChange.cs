using System.Globalization;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>自动字段的原查询范围和实际受影响字段，用于识别变更后的显示及查询引用。</summary>
internal sealed record DerivedConditionTargets(IReadOnlyCollection<string> PreviousFields, IReadOnlySet<string> ChangedFields,
    string? ReplacedControlId);

/// <summary>按当前事务中已经归一化的字段检查候选比较的两端，所有控件共用已读取的表和字段。</summary>
internal sealed class ConfigurationRelationConditionChange(SqlRowStore store, long project, TableMetadata table,
    IReadOnlyDictionary<string, ColumnMetadata> columns, string? name, CancellationToken token,
    DerivedConditionTargets? derived = null, IReadOnlyList<ColumnMetadata>? declaredColumns = null)
{
    private readonly Dictionary<string, TableMetadata?> tables = new(StringComparer.Ordinal) { [table.Id] = table };
    private readonly Dictionary<string, IReadOnlyDictionary<string, ColumnMetadata>> fields = new(StringComparer.Ordinal)
        { [table.Id] = columns };
    private readonly Lazy<MetadataStoragePlan>? storage = declaredColumns is null ? null :
        new(() => MetadataStoragePolicy.Compile(table, declaredColumns));

    internal string TableId => table.Id;

    /// <summary>原下拉、选择和复选沿各自实际候选页及有效覆盖检查显示、排序和条件。</summary>
    internal async Task RequireCompatibleAsync()
    {
        await ConfigurationListRules.RequireCompatibleColumnAsync(store, project, this, token);
        await ConfigurationSelectionRules.RequireCompatibleColumnAsync(store, project, this, token);
        await ConfigurationCheckboxRules.RequireCompatibleColumnAsync(store, project, this, token);
    }

    /// <summary>只有与被改字段同表的控件才可能以该字段作为表单参数。</summary>
    internal bool MayUseSource(ColumnMetadata source, string definition) =>
        name is not null && source.ConfigTableId == TableId && definition.Contains(RelationConditionForm.Prefix, StringComparison.Ordinal);

    /// <summary>先定位可能失效的显示或排序字段，再按控件解析后的实际目标验证引用。</summary>
    internal string? FindUnavailableProjection(string nameField, string order, string label, string controlKind)
    {
        if (derived is null) return null;
        var comparison = SelectionControlDetail.DisplayComparison(controlKind);
        nameField = SelectionControlDetail.BindDisplayField(controlKind, nameField, columns.Keys);
        if (derived.ChangedFields.Any(field => field.Equals(nameField, comparison)) &&
            (!columns.TryGetValue(nameField, out var column) || !column.ColumnName.Equals(nameField, comparison) ||
                ArrayFieldControl.UsesJsonArray(column.LogicalType, column.ControlKind)))
            return $"{label}显示自动字段 {nameField}，变更后没有可读的标量";
        var lost = ConfigurationSortRules.FindLostReference(order, derived.PreviousFields,
            columns.Values.Select(column => column.ColumnName), derived.ChangedFields, caseInsensitiveColumns: controlKind is "List" or "MultiCheckBoxDatabase");
        return lost is null ? null : $"{label}排序自动字段 {lost}，变更后不可读取或无法唯一确定";
    }

    /// <summary>辅助展示须继续使用字典物理单值，按保存配置时的同一规则核对改型结果。</summary>
    internal string? FindUnavailableOptionDetail(string? field)
    {
        if (field is null || field != name || storage is null) return null;
        return columns.TryGetValue(field, out var column) &&
            ListOptionDetailDefinition.IsSelectable(table, column, storage.Value)
            ? null : $"下拉辅助展示字段 {field}，改动后不再是可选的物理单值";
    }

    /// <summary>按同项目活动表读取实际候选或表单归属。</summary>
    internal async Task<TableMetadata?> ReadTableAsync(string id)
    {
        if (tables.TryGetValue(id, out var found)) return found;
        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var key)) return null;
        var row = (await store.ReadForUpdateAsync("config_table",
            new Dictionary<string, object?> { ["id"] = key, ["yz_project_id"] = project }, token)).SingleOrDefault();
        found = row is null ? null : MetadataRepository.DecodeRow<TableMetadata>(row);
        tables.Add(id, found);
        return found;
    }

    /// <summary>按实际目标复核有效投影及此次变更触及的比较。</summary>
    internal async Task<string?> FindConflictAsync(ColumnMetadata source, TableMetadata target, string definition, string label,
        string? unavailableProjection)
    {
        var changesTarget = target.Id == TableId && target.IsFunctionTable == 0;
        var changesSource = MayUseSource(source, definition);
        if (!changesTarget && !changesSource || source.Id == derived?.ReplacedControlId)
            return null;
        if (changesTarget && unavailableProjection is not null) return unavailableProjection;
        if (string.IsNullOrWhiteSpace(definition)) return null;
        var targetFields = await ReadFieldsAsync(target);
        FixedConditionPlan syntax;
        try { syntax = FixedConditionPlan.Compile(definition, changesTarget && derived is not null ? derived.PreviousFields : targetFields.Keys); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return null; }
        // 使用变更前的合法语法定位已删除字段，用当前类型复核仍存在的比较。
        if (changesTarget)
        {
            foreach (var term in syntax.Terms.Where(term => ChangesTargetField(term.Field)))
            {
                if (!targetFields.ContainsKey(term.Field))
                    return $"{label}附加条件自动字段 {term.Field}，变更后不可读取";
                if (ConfigurationRelationConditions.HasIncompatibleTargetTerm(target, targetFields, term))
                    return $"{label}附加条件字段 {term.Field}，改型后类型不兼容";
            }
        }
        if (!definition.Contains(RelationConditionForm.Prefix, StringComparison.Ordinal)) return null;
        if (await ReadTableAsync(source.ConfigTableId) is not { } owner) return null;
        var formFields = await ReadFieldsAsync(owner);
        foreach (var term in syntax.Terms)
        foreach (var value in term.Values)
        {
            if (value.Kind != FixedConditionValueKind.Variable ||
                !value.Text.StartsWith(RelationConditionForm.Prefix, StringComparison.Ordinal)) continue;
            var path = value.Text[RelationConditionForm.Prefix.Length..].Split('.');
            if (!RelationConditionForm.MatchesOwner(path, owner.TableName)) continue;
            var changesFormField = changesSource && path[^1] == ConfigurationRelationConditions.FormPropertyName(name!);
            if (!changesFormField && (!changesTarget || !ChangesTargetField(term.Field))) continue;
            var formField = changesFormField ? formFields.GetValueOrDefault(name!) :
                formFields.Values.FirstOrDefault(field => ConfigurationRelationConditions.FormPropertyName(field.ColumnName) == path[^1]);
            // 未找到的旧表单引用仍由生成器报告，只阻止本次编辑造成的改型冲突。
            if (formField is null) continue;
            var targetField = targetFields[term.Field];
            if (!ConfigurationRelationConditions.CanCompareFormField(formField, targetField))
                return $"{label}附加条件的表单字段 {formField.ColumnName} 与目标字段 {targetField.ColumnName} 改型后类型不兼容";
        }
        return null;
    }

    private bool ChangesTargetField(string field) => derived?.ChangedFields.Contains(field) ?? field == name;

    /// <summary>同一事务中的候选表与来源表字段每表读取一次。</summary>
    private async Task<IReadOnlyDictionary<string, ColumnMetadata>> ReadFieldsAsync(TableMetadata owner)
    {
        if (fields.TryGetValue(owner.Id, out var found)) return found;
        var id = long.Parse(owner.Id, CultureInfo.InvariantCulture);
        found = (await ConfigurationPageQueryRules.ReadColumnsAsync(store, project, id, owner, token))
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        fields.Add(owner.Id, found);
        return found;
    }
}
