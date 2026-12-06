using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>目标表改名不改变候选归属。只同步能由实际旧表绑定证明的活动配置。</summary>
internal static class ConfigurationRelationTargetRename
{
    /// <summary>同一配置事务先收集可证明的更新，再写表级与页面明细。</summary>
    internal static async Task SynchronizeAsync(SqlRowStore store, long project, long targetId,
        string oldName, string newName, CancellationToken token)
    {
        if (!MetadataValidation.IsIdentifier(oldName)) return;
        var target = targetId.ToString(CultureInfo.InvariantCulture);
        var projectScope = new Dictionary<string, object?> { ["yz_project_id"] = project };
        var columnRows = await store.ReadForUpdateAsync("config_column", projectScope, token);
        var controls = columnRows.Where(row => SqlRowStore.Text(row, "control_kind") is
                ("List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CascadeTree"))
            .ToDictionary(row => SqlRowStore.Id(row), MetadataRepository.DecodeRow<ColumnMetadata>);
        var parentFields = await ReadFunctionParentFieldsAsync();
        var ordinaryChanges = await ReadPublishedJoinChangesAsync(store, project, targetId, oldName, newName,
            columnRows, controls, token);
        if (controls.Count == 0 && parentFields.Count == 0 && ordinaryChanges.Count == 0) return;

        // 级联和功能表的父参数以实际旧表名解析，只接受当前项目内唯一的目标。
        var namedTarget = (parentFields.Count > 0 || controls.Values.Any(source => source.ControlKind == "CascadeTree")) &&
            await IsUniqueNamedTargetAsync();
        var changes = ordinaryChanges.ToDictionary(item => ("config_column", item.Key), item => item.Value);
        foreach (var (id, source) in controls)
        {
            var detail = RewriteSourceDetail(source, source.ControlDetail);
            var join = source.Extra.GetValueOrDefault("joinTable").ToString();
            var updateJoin = source.ControlKind != "CascadeTree" && (join == oldName || UsesImplicitName(source, oldName));
            if ((!updateJoin && detail == source.ControlDetail) || !await ResolvesTargetAsync(source, null)) continue;
            var patch = new Dictionary<string, object?>();
            if (updateJoin) patch["join_table"] = newName;
            if (detail != source.ControlDetail) patch["control_detail"] = detail;
            changes.Add(("config_column", id), patch);
        }

        var implicitParents = namedTarget ? parentFields.Where(item => string.IsNullOrWhiteSpace(JoinedTable(item.Value)))
            .ToDictionary() : [];
        var publishedParents = new HashSet<long>();
        var pages = (await store.ReadForUpdateAsync("config_page", projectScope, token))
            .ToDictionary(row => SqlRowStore.Id(row), row => SqlRowStore.Text(row, "config_table_id"));
        foreach (var batch in controls.Keys.Union(implicitParents.Keys).Order().Chunk(1000))
        {
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", batch, projectScope, token);
            foreach (var row in mappings)
            {
                var fieldId = SqlRowStore.Id(row, "config_column_id");
                var owner = pages.GetValueOrDefault(SqlRowStore.Id(row, "config_page_id"));
                if (implicitParents.TryGetValue(fieldId, out var parent) && owner == parent.ConfigTableId &&
                    ConfigurationFieldVisibilityRules.Edits(row))
                    publishedParents.Add(fieldId);
                if (!controls.TryGetValue(fieldId, out var source) || owner != source.ConfigTableId) continue;
                var original = SqlRowStore.Text(row, "control_detail");
                var detail = RewriteSourceDetail(source, original);
                if (detail != original && await ResolvesTargetAsync(source, original))
                    changes.Add(("config_page_column", SqlRowStore.Id(row)), new() { ["control_detail"] = detail });
            }
        }

        if (namedTarget)
        {
            foreach (var (id, field) in parentFields)
            {
                // 约定父列的属性名还是旧业务角色，新增明确表名即可保持原表单协议。
                if (string.IsNullOrWhiteSpace(JoinedTable(field)) &&
                    (!publishedParents.Contains(id) ||
                        controls.ContainsKey(id) && !await ResolvesTargetAsync(field, null)))
                    continue;
                var key = ("config_column", id);
                if (!changes.TryGetValue(key, out var patch)) changes.Add(key, patch = new());
                patch["join_table"] = newName;
            }
        }

        // 所有表级及页面目标都按旧目录解析完，再写入本事务的新名字。
        foreach (var ((table, id), patch) in changes)
            if (await store.UpdateAsync(table, id, patch, token) != 1)
                throw new InvalidOperationException("同步候选目标表名失败。");

        async Task<bool> IsUniqueNamedTargetAsync()
        {
            var matches = await store.ReadForUpdateAsync("config_table",
                new Dictionary<string, object?>(projectScope) { ["table_name"] = oldName }, token);
            return matches.Count == 1 && SqlRowStore.Id(matches[0]) == targetId &&
                SqlRowStore.Text(matches[0], "table_name") == oldName;
        }

        string RewriteSourceDetail(ColumnMetadata source, string detail) =>
            source.ControlKind == "CascadeTree"
                ? namedTarget ? ConfigurationCascadeRules.RenameTarget(detail, source, oldName, newName) : detail
                : RewriteDetail(detail, source.ControlKind, oldName, newName);

        // 原功能表允许普通整数或文本字段提供父值，控件类别无法完整识别这些字段。
        async Task<Dictionary<long, ColumnMetadata>> ReadFunctionParentFieldsAsync()
        {
            var candidates = columnRows.Where(row =>
                SqlRowStore.Text(row, "join_table") == oldName ||
                SqlRowStore.Text(row, "column_name") == oldName + "_id")
                .ToDictionary(row => SqlRowStore.Id(row), MetadataRepository.DecodeRow<ColumnMetadata>);
            if (candidates.Count == 0) return [];

            var scope = new Dictionary<string, object?>(projectScope) { ["is_function_table"] = 1 };
            var owners = (await store.ReadForUpdateAsync("config_table", scope, token))
                .Select(row => SqlRowStore.Text(row, "id")).ToHashSet(StringComparer.Ordinal);
            return candidates.Where(item =>
            {
                var field = item.Value;
                return owners.Contains(field.ConfigTableId) && !MetadataNames.IsSystemColumn(field.ColumnName) &&
                    !ArrayFieldControl.UsesJsonArray(field.LogicalType, field.ControlKind) &&
                    (RelationConditionForm.TypesMatch(field.LogicalType, "int64") ||
                        RelationConditionForm.TypesMatch(field.LogicalType, "string")) &&
                    (field.LinkConfigTableId.Length == 0 && MetadataNames.LegacySingleTargetName(field) == oldName ||
                        field.LinkConfigTableId == target && JoinedTable(field) == oldName);
            }).ToDictionary();
        }

        async Task<bool> ResolvesTargetAsync(ColumnMetadata source, string? overlay)
        {
            // 级联的层级目标已由原定义和项目内的唯一旧表确认。
            if (source.ControlKind == "CascadeTree") return namedTarget;
            try
            {
                var resolved = source.ControlKind switch
                {
                    "List" => await ConfigurationListRules.ReadTargetAsync(store, project, source, overlay, token),
                    "MultiCheckBoxDatabase" => await ConfigurationCheckboxRules.ReadTargetAsync(store, project, source, overlay, token),
                    _ => await ConfigurationSelectionRules.ValidateAsync(store, project, source, overlay, token)
                };
                return resolved?.Id == target;
            }
            catch (BusinessRuleException)
            {
                // 历史冲突配置由原入口报告，不能因同名线索误改其它实际目标。
                return false;
            }
        }
    }

    /// <summary>保留普通联接路径里实际使用的外键。约定旧表名只在已发布的联接中转成稳定表 ID。</summary>
    private static async Task<Dictionary<long, Dictionary<string, object?>>> ReadPublishedJoinChangesAsync(
        SqlRowStore store, long project, long targetId, string oldName, string newName,
        IReadOnlyList<Dictionary<string, object?>> rows, IReadOnlyDictionary<long, ColumnMetadata> controls,
        CancellationToken token)
    {
        var possible = rows.Where(row => !controls.ContainsKey(SqlRowStore.Id(row)) &&
                SqlRowStore.Text(row, "column_name").EndsWith("_id", StringComparison.Ordinal) &&
                (SqlRowStore.Text(row, "join_table") == oldName || SqlRowStore.Text(row, "column_name") == oldName + "_id"))
            .Select(row => SqlRowStore.Text(row, "id")).ToHashSet(StringComparer.Ordinal);
        if (possible.Count == 0 || !rows.Any(row => MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault("is_join_column")) == 1))
            return [];

        var catalog = await ConfigurationJoinRules.ReadCatalogAsync(store, project, rows, token);
        var tables = catalog.ConfigTables.ToDictionary(table => table.Id, StringComparer.Ordinal);
        var target = catalog.ConfigTables.SingleOrDefault(table => table.Id == targetId.ToString(CultureInfo.InvariantCulture));
        if (target is not { IsView: 0, IsFunctionTable: 0 } || target.TableName != oldName ||
            catalog.ConfigTables.Count(table => table.TableName == oldName) != 1) return [];

        var pages = catalog.ConfigPages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        var candidates = new List<(ColumnMetadata Foreign, Dictionary<string, object?> Patch, IReadOnlySet<string> Consumers)>();
        foreach (var field in catalog.ConfigColumns.Where(column => possible.Contains(column.Id) && column.IsVirtualColumn == 0))
        {
            var owner = tables[field.ConfigTableId];
            if (owner is not { IsRongyu: 0 or 1, IsFunctionTable: 0, IsView: 0 }) continue;
            var patch = ReadBinding(field, owner);
            if (patch is null) continue;
            var consumers = ConfigurationReferenceRules.FindRelationConsumers(catalog.ConfigColumns, tables, pages,
                new(ConfigurationRelationReferenceKind.Column, field.Id));
            if (consumers.Count > 0) candidates.Add((field, patch, consumers));
        }
        if (candidates.Count == 0) return [];

        await ConfigurationJoinRules.LoadPlanInputsAsync(store, catalog, project, token);
        var consumerIds = candidates.SelectMany(candidate => candidate.Consumers).ToHashSet(StringComparer.Ordinal);
        var published = catalog.ConfigColumns.Where(column => consumerIds.Contains(column.Id) &&
                ConfigurationReferenceRules.IsJoinColumn(column) && ConfigurationJoinRules.CanCompile(catalog, tables, column))
            .Select(column => column.Id).ToHashSet(StringComparer.Ordinal);
        return candidates.Where(candidate => candidate.Consumers.Overlaps(published)).ToDictionary(
            candidate => MetadataWorkbenchRules.ParseId(candidate.Foreign.Id), candidate => candidate.Patch);

        Dictionary<string, object?>? ReadBinding(ColumnMetadata field, TableMetadata owner)
        {
            if (JoinedTable(field) != oldName)
                return RelationStorageColumns.LegacyStoredJoinTarget(tables.Values, catalog.YzProjectId, owner, field)?.Id == target.Id
                    ? new() { ["link_config_table_id"] = targetId } : null;

            var linkedPage = field.Extra.GetValueOrDefault("linkConfigPageId").ToString();
            try
            {
                var detail = SelectionControlDetail.Resolve(field.ControlDetail, null);
                if (!detail.MatchesTarget(field, detail, target) || !MatchesPage(linkedPage) || !MatchesPage(detail.PageId))
                    return null;
                var patch = new Dictionary<string, object?> { ["join_table"] = newName };
                var rewritten = RewriteDetail(field.ControlDetail, field.ControlKind, oldName, newName);
                if (rewritten != field.ControlDetail) patch["control_detail"] = rewritten;
                return patch;
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
            {
                // 目标声明冲突或历史草稿仍由原配置入口处理。
                return null;
            }
        }

        bool MatchesPage(string id) => id.Length == 0 || pages.GetValueOrDefault(id)?.ConfigTableId == target.Id;
    }

    /// <summary>读取原字段页保存在关联表中的名字。</summary>
    private static string JoinedTable(ColumnMetadata field) => field.Extra.GetValueOrDefault("joinTable").ToString();

    /// <summary>仅为确实依赖原外键命名的控件登记新旧名的对应关系。</summary>
    private static bool UsesImplicitName(ColumnMetadata source, string oldName)
    {
        if (source.LinkConfigTableId.Length > 0 || source.Extra.GetValueOrDefault("joinTable").ToString().Length > 0 ||
            source.Extra.GetValueOrDefault("linkConfigPageId").ToString().Length > 0) return false;
        var matches = source.ControlKind switch
        {
            "List" => source.ColumnName == oldName + "_id",
            "MultiCheckBoxDatabase" => source.ColumnName == oldName + "_ids",
            _ => false
        };
        if (!matches) return false;
        var detail = source.ControlDetail.Trim();
        if (detail.Length == 0) return true;
        if (!detail.StartsWith('{')) return source.ControlKind == "MultiCheckBoxDatabase" && detail.Split(';').Length == 4;
        try
        {
            using var json = JsonDocument.Parse(detail);
            return !new[] { "table", "tableId", "pageId" }.Any(key => json.RootElement.TryGetProperty(key, out var value) &&
                !string.IsNullOrWhiteSpace(value.ToString()));
        }
        catch (JsonException) { return false; }
    }

    /// <summary>只替换明确的目标名键或原复选单段目标，条件与按钮文字保留。</summary>
    private static string RewriteDetail(string detail, string kind, string oldName, string newName)
    {
        if (kind == "MultiCheckBoxDatabase" && detail.Trim() == oldName)
            return detail.Replace(oldName, newName, StringComparison.Ordinal);
        if (!detail.TrimStart().StartsWith('{')) return detail;
        try
        {
            var json = JsonNode.Parse(detail)!.AsObject();
            if (json["table"] is not JsonValue name || !name.TryGetValue<string>(out var value) || value != oldName) return detail;
            json["table"] = newName;
            return json.ToJsonString();
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { return detail; }
    }
}
