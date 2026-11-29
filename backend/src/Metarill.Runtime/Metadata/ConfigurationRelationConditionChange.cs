using System.Globalization;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>按当前事务中已经归一化的字段检查候选比较的两端，所有控件共用已读取的表和字段。</summary>
internal sealed class ConfigurationRelationConditionChange(SqlRowStore store, long project, TableMetadata table,
    IReadOnlyDictionary<string, ColumnMetadata> columns, string name, CancellationToken token)
{
    private readonly Dictionary<string, TableMetadata?> tables = new(StringComparer.Ordinal) { [table.Id] = table };
    private readonly Dictionary<string, IReadOnlyDictionary<string, ColumnMetadata>> fields = new(StringComparer.Ordinal)
        { [table.Id] = columns };

    internal string TableId => table.Id;

    /// <summary>只有与被改字段同表的控件才可能以该字段作为表单参数。</summary>
    internal bool MayUseSource(ColumnMetadata source, string definition) =>
        source.ConfigTableId == TableId && definition.Contains(RelationConditionForm.Prefix, StringComparison.Ordinal);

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

    /// <summary>仅复核实际触及的比较项，已有无法解析的历史条件仍由原配置和生成入口报告。</summary>
    internal async Task<string?> FindConflictAsync(ColumnMetadata source, TableMetadata target, string definition, string label)
    {
        var changesTarget = target.Id == TableId && target.IsFunctionTable == 0;
        var changesSource = MayUseSource(source, definition);
        if (string.IsNullOrWhiteSpace(definition) || !changesTarget && !changesSource) return null;
        var targetFields = await ReadFieldsAsync(target);
        if (changesTarget && ConfigurationRelationConditions.HasIncompatibleTargetField(target, targetFields, definition, name))
            return $"{label}附加条件字段 {name}，改型后类型不兼容";
        if (!definition.Contains(RelationConditionForm.Prefix, StringComparison.Ordinal)) return null;

        FixedConditionPlan syntax;
        try { syntax = FixedConditionPlan.Compile(definition, targetFields.Keys); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return null; }
        if (await ReadTableAsync(source.ConfigTableId) is not { } owner) return null;
        var formFields = await ReadFieldsAsync(owner);
        foreach (var term in syntax.Terms)
        foreach (var value in term.Values)
        {
            if (value.Kind != FixedConditionValueKind.Variable ||
                !value.Text.StartsWith(RelationConditionForm.Prefix, StringComparison.Ordinal)) continue;
            var path = value.Text[RelationConditionForm.Prefix.Length..].Split('.');
            if (!RelationConditionForm.MatchesOwner(path, owner.TableName)) continue;
            var changesFormField = changesSource && path[^1] == MetadataNames.Camel(name);
            if (!changesFormField && (!changesTarget || term.Field != name)) continue;
            var formField = changesFormField ? formFields.GetValueOrDefault(name) :
                formFields.Values.FirstOrDefault(field => MetadataNames.Camel(field.ColumnName) == path[^1]);
            // 未找到的旧表单引用仍由生成器报告，只阻止本次编辑造成的改型冲突。
            if (formField is null) continue;
            var targetField = targetFields[term.Field];
            if (ArrayFieldControl.UsesJsonArray(formField.LogicalType, formField.ControlKind) ||
                !RelationConditionForm.TypesMatch(formField.LogicalType, targetField.LogicalType))
                return $"{label}附加条件的表单字段 {formField.ColumnName} 与目标字段 {targetField.ColumnName} 改型后类型不兼容";
        }
        return null;
    }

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
