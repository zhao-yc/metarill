using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>在配置事务内保护同表候选实际引用的表单字段。</summary>
internal static class ConfigurationRelationFormReferences
{
    /// <summary>表字段变更检查表级明细和活动页面覆盖。页面映射变更只检查当前页面。</summary>
    internal static async Task RequireUnusedAsync(SqlRowStore store, long project, long tableId, string name,
        CancellationToken token, long? pageId = null, long? deletedControl = null)
    {
        var property = ConfigurationRelationConditions.FormPropertyName(name);
        if (property.Length == 0) return;
        var scope = new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project };
        var controls = (await store.ReadForUpdateAsync("config_column", scope, token))
            .Where(row => SqlRowStore.Id(row) != deletedControl && IsCandidate(SqlRowStore.Text(row, "control_kind")))
            .ToDictionary(row => SqlRowStore.Id(row), MetadataRepository.DecodeRow<ColumnMetadata>);
        if (controls.Count == 0) return;
        var owner = (await store.ReadForUpdateAsync("config_table",
            new Dictionary<string, object?> { ["id"] = tableId, ["yz_project_id"] = project }, token)).SingleOrDefault();
        if (owner is null) return;
        var tableName = SqlRowStore.Text(owner, "table_name");
        if (pageId is null)
            foreach (var control in controls.Values)
                if (await ReferencesAsync(control, null))
                    throw new BusinessRuleException($"字段 {control.ColumnName} 的候选条件正在使用表单字段 {name}，请先调整引用。");

        if (pageId is long page) scope["id"] = page;
        var pages = (await store.ReadForUpdateAsync("config_page", scope, token)).Select(row => SqlRowStore.Id(row)).ToHashSet();
        if (pages.Count == 0) return;
        var pageFilter = new Dictionary<string, object?> { ["yz_project_id"] = project };
        if (pageId is long currentPage) pageFilter["config_page_id"] = currentPage;
        foreach (var batch in controls.Keys.Order().Chunk(1000))
        {
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", batch, pageFilter, token);
            foreach (var mapping in mappings)
            {
                var referencedPage = SqlRowStore.Id(mapping, "config_page_id");
                if (!pages.Contains(referencedPage)) continue;
                var overlay = SqlRowStore.Text(mapping, "control_detail");
                if (string.IsNullOrWhiteSpace(overlay) && (pageId is null || !PublishesCandidate(mapping))) continue;
                var control = controls[SqlRowStore.Id(mapping, "config_column_id")];
                if (await ReferencesAsync(control, overlay))
                    throw new BusinessRuleException($"页面 {referencedPage} 的字段 {control.ColumnName} 正在使用表单字段 {name}，请先调整引用。");
            }
        }

        // 使用语法变量节点检查原条件，不由字符串字面量或其他表名槽误报引用。
        async Task<bool> ReferencesAsync(ColumnMetadata control, string? overlay)
        {
            try
            {
                var where = control.ControlKind switch
                {
                    "List" => await ConfigurationListRules.ReadFormConditionAsync(store, project, control, overlay, token),
                    "SelectPage" or "MultiSelectPage" => SelectionControlDetail.Resolve(control.ControlDetail, overlay,
                        control.Extra.GetValueOrDefault("linkConfigPageId").ToString()).WhereSql,
                    "MultiCheckBoxDatabase" when control.Id != PlatformRoleCheckboxBinding.RoleColumn =>
                        DatabaseCheckboxDefinition.Parse(control.ControlDetail).WithPageOverride(overlay).WhereSql,
                    _ => ""
                };
                if (!where.Contains(RelationConditionForm.Prefix, StringComparison.Ordinal)) return false;
                foreach (var variable in FixedConditionPlan.ReadVariableReferences(where))
                {
                    if (!variable.StartsWith(RelationConditionForm.Prefix, StringComparison.Ordinal)) continue;
                    var path = variable[RelationConditionForm.Prefix.Length..].Split('.');
                    if (RelationConditionForm.MatchesOwner(path, tableName) && path[^1] == property) return true;
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
            {
                // 此处只检查能解析的原配置，历史无效声明仍由保存与生成入口报告。
            }
            return false;
        }
    }

    /// <summary>从锁定的原表名修正同表活动候选明细，连同改名及页面表名缓存一起提交。</summary>
    internal static async Task RenameOwnerSlotsAsync(SqlRowStore store, long project, long tableId, string oldName, string newName,
        CancellationToken token)
    {
        var oldSlot = ConfigurationRelationConditions.FormPropertyName(oldName);
        var newSlot = ConfigurationRelationConditions.FormPropertyName(newName);
        if (oldSlot.Length == 0 || oldSlot == newSlot) return;
        var oldPath = RelationConditionForm.Prefix + oldSlot + ".";
        var newPath = MetadataValidation.IsIdentifier(newSlot) ? RelationConditionForm.Prefix + newSlot + "." : null;
        var scope = new Dictionary<string, object?> { ["config_table_id"] = tableId, ["yz_project_id"] = project };
        var controls = (await store.ReadForUpdateAsync("config_column", scope, token))
            .Where(row => IsCandidate(SqlRowStore.Text(row, "control_kind")))
            .ToDictionary(row => SqlRowStore.Id(row));
        if (controls.Count == 0) return;
        foreach (var row in controls.Values.OrderBy(row => SqlRowStore.Id(row)))
            await UpdateAsync("config_column", row, SqlRowStore.Text(row, "control_kind"));
        var pages = (await store.ReadForUpdateAsync("config_page", scope, token)).Select(row => SqlRowStore.Id(row)).ToHashSet();
        if (pages.Count == 0) return;
        var pageFilter = new Dictionary<string, object?> { ["yz_project_id"] = project };
        foreach (var batch in controls.Keys.Order().Chunk(1000))
        {
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", batch, pageFilter, token);
            foreach (var mapping in mappings.Where(row => pages.Contains(SqlRowStore.Id(row, "config_page_id"))))
                await UpdateAsync("config_page_column", mapping, SqlRowStore.Text(controls[SqlRowStore.Id(mapping, "config_column_id")], "control_kind"));
        }

        async Task UpdateAsync(string table, IReadOnlyDictionary<string, object?> row, string kind)
        {
            var original = SqlRowStore.Text(row, "control_detail");
            var updated = RewriteDetail(original, kind, oldPath, newPath);
            if (updated != original && await store.UpdateAsync(table, SqlRowStore.Id(row),
                new Dictionary<string, object?> { ["control_detail"] = updated }, token) != 1)
                throw new InvalidOperationException("同步候选表单条件的表名槽失败。");
        }
    }

    /// <summary>只改候选条件值，保留原 JSON 键和复选旧四段中的其他内容。</summary>
    private static string RewriteDetail(string detail, string kind, string oldPath, string? newPath)
    {
        if (string.IsNullOrWhiteSpace(detail)) return detail;
        try
        {
            if (detail.TrimStart().StartsWith('{'))
            {
                var json = JsonNode.Parse(detail)!.AsObject();
                if (json["whereSql"] is not JsonValue where || !where.TryGetValue<string>(out var condition)) return detail;
                var updated = Rewrite(condition);
                if (updated == condition) return detail;
                json["whereSql"] = updated;
                return json.ToJsonString();
            }
            if (kind != "MultiCheckBoxDatabase") return detail;
            var parts = detail.Split(';');
            if (parts.Length != 4) return detail;
            var next = Rewrite(parts[2]);
            if (next == parts[2]) return detail;
            parts[2] = next;
            return string.Join(';', parts);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            // 历史不可解析的明细交给原保存与生成校验，不猜测其中的变量位置。
            return detail;
        }

        string Rewrite(string condition) => !condition.Contains(oldPath, StringComparison.Ordinal) ? condition :
            FixedConditionPlan.RewriteVariableReferences(condition, variable =>
                variable.StartsWith(oldPath, StringComparison.Ordinal) && !variable.AsSpan(oldPath.Length).Contains('.')
                    ? (newPath ?? throw new BusinessRuleException("新表名无法作为已引用的表单变量前缀。")) + variable[oldPath.Length..] : variable);
    }

    /// <summary>只处理使用原固定候选条件语法的四种普通控件。</summary>
    private static bool IsCandidate(string kind) => kind is "List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase";

    /// <summary>已开放的详情、列表或原筛选控件可能读取候选。</summary>
    private static bool PublishesCandidate(IReadOnlyDictionary<string, object?> mapping) =>
        ConfigurationSelectionRules.PublishesDisplay(mapping) ||
        MetadataWorkbenchRules.StoredFlag(mapping.GetValueOrDefault("is_in_filter")) == 1 ||
        MetadataWorkbenchRules.StoredFlag(mapping.GetValueOrDefault("is_search")) == 1;
}
