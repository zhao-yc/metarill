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
        var controls = (await store.ReadForUpdateAsync("config_column", projectScope, token))
            .Where(row => SqlRowStore.Text(row, "control_kind") is ("List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase"))
            .ToDictionary(row => SqlRowStore.Id(row), MetadataRepository.DecodeRow<ColumnMetadata>);
        if (controls.Count == 0) return;
        var changes = new List<(string Table, long Id, Dictionary<string, object?> Patch)>();
        foreach (var (id, source) in controls)
        {
            var detail = RewriteDetail(source.ControlDetail, source.ControlKind, oldName, newName);
            var join = source.Extra.GetValueOrDefault("joinTable").ToString();
            var updateJoin = join == oldName || UsesImplicitName(source, oldName);
            if ((!updateJoin && detail == source.ControlDetail) || !await ResolvesTargetAsync(source, null)) continue;
            var patch = new Dictionary<string, object?>();
            if (updateJoin) patch["join_table"] = newName;
            if (detail != source.ControlDetail) patch["control_detail"] = detail;
            changes.Add(("config_column", id, patch));
        }

        var pages = (await store.ReadForUpdateAsync("config_page", projectScope, token))
            .ToDictionary(row => SqlRowStore.Id(row), row => SqlRowStore.Text(row, "config_table_id"));
        foreach (var batch in controls.Keys.Order().Chunk(1000))
        {
            var mappings = await store.ReadForUpdateByIdsAsync("config_page_column", "config_column_id", batch, projectScope, token);
            foreach (var row in mappings)
            {
                var source = controls[SqlRowStore.Id(row, "config_column_id")];
                if (pages.GetValueOrDefault(SqlRowStore.Id(row, "config_page_id")) != source.ConfigTableId) continue;
                var original = SqlRowStore.Text(row, "control_detail");
                var detail = RewriteDetail(original, source.ControlKind, oldName, newName);
                if (detail != original && await ResolvesTargetAsync(source, original))
                    changes.Add(("config_page_column", SqlRowStore.Id(row), new() { ["control_detail"] = detail }));
            }
        }

        // 所有表级及页面目标都按旧目录解析完，再写入本事务的新名字。
        foreach (var (table, id, patch) in changes)
            if (await store.UpdateAsync(table, id, patch, token) != 1)
                throw new InvalidOperationException("同步候选目标表名失败。");

        async Task<bool> ResolvesTargetAsync(ColumnMetadata source, string? overlay)
        {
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
