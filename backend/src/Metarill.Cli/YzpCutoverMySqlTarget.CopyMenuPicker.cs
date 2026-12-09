using System.Globalization;
using System.Text.Json;
using Metarill.Core.Metadata;
using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverMySqlTarget
{
    /// <summary>退役旧表前确认证据覆盖全部现用选择页列。识别额外字段或重复表单控件后停止接管。</summary>
    private async Task RequireCopyPickerFamiliesAsync(CancellationToken token)
    {
        var fieldRows = plan.CopyPickerBindings.Where(binding => binding.Target.Table == "config_page_column").Select(binding => binding.Target).ToArray();
        var expected = fieldRows.Where(row => Equals(row.Values["config_page_id"], PlatformTableCopy.MenuPageId))
            .Select(row => row.Id).ToHashSet();
        await RequirePickerFamilyAsync("复制表菜单选择", "SELECT id FROM config_page_column WHERE CAST(config_page_id AS BINARY) = CAST(@p0 AS BINARY) " +
            "AND delete_no IS NULL", expected, optional: false, token, PlatformTableCopy.MenuPageId);
        var form = fieldRows.Single(row => Equals(row.Values["config_page_id"], PlatformTableCopy.PageId));
        await RequirePickerFamilyAsync("复制表菜单选择", "SELECT id FROM config_page_column WHERE CAST(config_page_id AS BINARY) = CAST(@p0 AS BINARY) " +
            "AND CAST(config_column_id AS BINARY) = CAST(@p1 AS BINARY) AND delete_no IS NULL",
            [form.Id], optional: false, token, PlatformTableCopy.PageId, PlatformTableCopy.MenuFieldId);
    }

    /// <summary>持锁验证同一控件的活动身份。新种子允许缺失，已有的额外配置需要先核对。</summary>
    private async Task RequirePickerFamilyAsync(string label, string sql, HashSet<long> expected, bool optional,
        CancellationToken token, params object?[] args)
    {
        await using var command = Command(sql + LockClause, args);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            if (!expected.Remove(ReadId(reader, 0)))
                throw new InvalidOperationException($"{label}包含审核之外的活动字段。");
        if (!optional && expected.Count != 0)
            throw new InvalidOperationException($"{label}缺少已审核的活动字段。");
    }

    /// <summary>只将本次写定的选择页列投影回原值，其余快照字段照常验证。幂等重跑仍绑定原快照。</summary>
    internal static void RestorePickerSnapshotProjection(Dictionary<string, object> live, JsonElement source, Row binding)
    {
        var current = ((List<Dictionary<string, object?>>)live["configPages"]).SingleOrDefault(row =>
            Equals(row["id"], PlatformTableCopy.MenuPageId));
        if (current is null) return;
        var original = source.GetProperty("configPages").EnumerateArray().Single(row =>
            row.GetProperty("id").GetString() == PlatformTableCopy.MenuPageId);
        Restore("configTableId", "config_table_id");
        Restore("isNew", "is_new");
        Restore("isUpdate", "is_update");
        Restore("isDelete", "is_delete");
        Restore("isEdit", "is_edit");
        Restore("isNotGenerateDetailPage", "is_not_generate_detail_page");
        Restore("whereSql", "where_sql");
        Restore("orderBy", "order_by");

        void Restore(string property, string column)
        {
            if (Equals(current.GetValueOrDefault(property), binding.Values[column]) && original.TryGetProperty(property, out var before))
                current[property] = before.Clone();
        }
    }

    /// <summary>只还原本次确认的绑定列，并排除经核验的新增表字段和页面字段种子。</summary>
    internal static void RestoreFieldSnapshotProjection(Dictionary<string, object> live, JsonElement source,
        IEnumerable<PickerBinding> picker, IEnumerable<Row> seeds)
    {
        var installedSeeds = seeds.ToArray();
        var rebound = picker.Select(binding => binding.Target).ToLookup(row => row.Table, StringComparer.Ordinal);
        if (source.TryGetProperty("configColumns", out _))
        {
            var originalColumns = LegacyColumns(source);
            var seededColumns = installedSeeds.Where(row => row.Table == "config_column").ToDictionary(row => Text(row.Id));
            var columns = (List<Dictionary<string, object?>>)live["configColumns"];
            columns.RemoveAll(row => row["id"] is string id && !originalColumns.ContainsKey(id) && seededColumns.TryGetValue(id, out var seed) &&
                Equals(row.GetValueOrDefault("configTableId"), StringValue(seed.Values.GetValueOrDefault("config_table_id"))) &&
                Equals(row.GetValueOrDefault("columnName"), StringValue(seed.Values.GetValueOrDefault("column_name"))) &&
                StringValue(row.GetValueOrDefault("isVirtualColumn")) == StringValue(seed.Values.GetValueOrDefault("is_virtual_column")) &&
                StringValue(row.GetValueOrDefault("linkConfigPageId")) == StringValue(seed.Values.GetValueOrDefault("link_config_page_id")) &&
                (StringValue(row.GetValueOrDefault("controlKind")) ?? "") == (StringValue(seed.Values.GetValueOrDefault("control_kind")) ?? "") &&
                (StringValue(row.GetValueOrDefault("isAutoPostBack")) ?? "0") == (StringValue(seed.Values.GetValueOrDefault("is_auto_post_back")) ?? "0") &&
                (StringValue(row.GetValueOrDefault("isAutoPostBackQuery")) ?? "0") == (StringValue(seed.Values.GetValueOrDefault("is_auto_post_back_query")) ?? "0") &&
                Equals(row.GetValueOrDefault("visibleConditionSha256"),
                    YzpCutoverDataCommand.ColumnVisibilityDigest(StringValue(seed.Values.GetValueOrDefault("visible_condition")))) &&
                Equals(row.GetValueOrDefault("controlDetailSha256"),
                    YzpCutoverDataCommand.ButtonSettingDigest(StringValue(seed.Values.GetValueOrDefault("control_detail")))) &&
                Equals(row.GetValueOrDefault("relationControlDetailSha256"),
                    YzpCutoverDataCommand.RelationControlDigest(StringValue(seed.Values.GetValueOrDefault("control_detail")))));

            var boundColumns = rebound["config_column"].ToDictionary(row => Text(row.Id));
            foreach (var row in columns)
                if (row["id"] is string id && originalColumns.TryGetValue(id, out var old) && boundColumns.TryGetValue(id, out var bound) &&
                    Equals(row.GetValueOrDefault("configTableId"), StringValue(bound.Values.GetValueOrDefault("config_table_id"))) &&
                    Equals(row.GetValueOrDefault("columnName"), StringValue(bound.Values.GetValueOrDefault("column_name"))))
                {
                    Restore(row, old, bound, "linkConfigPageId", "link_config_page_id");
                    Restore(row, old, bound, "isAutoPostBack", "is_auto_post_back");
                    Restore(row, old, bound, "isAutoPostBackQuery", "is_auto_post_back_query");
                    Restore(row, old, bound, "controlDetailSha256", "control_detail", YzpCutoverDataCommand.ButtonSettingDigest);
                    Restore(row, old, bound, "relationControlDetailSha256", "control_detail", YzpCutoverDataCommand.RelationControlDigest);
                }
        }
        if (!source.TryGetProperty("configPageColumns", out _)) return;
        var original = LegacyPageFields(source);
        var fields = (List<Dictionary<string, object?>>)live["configPageColumns"];
        var seeded = installedSeeds.Where(row => row.Table == "config_page_column").ToDictionary(row => Text(row.Id));
        fields.RemoveAll(row => row["id"] is string id && !original.ContainsKey(id) && seeded.TryGetValue(id, out var seed) &&
            MatchesSeed(row, seed));
        var boundFields = rebound["config_page_column"].ToDictionary(row => Text(row.Id));
        foreach (var row in fields)
        {
            if (row["id"] is not string id || !original.TryGetValue(id, out var before) || !boundFields.TryGetValue(id, out var expected) ||
                !Equals(row.GetValueOrDefault("configPageId"), StringValue(expected.Values.GetValueOrDefault("config_page_id")))) continue;
            Restore(row, before, expected, "configColumnId", "config_column_id");
            Restore(row, before, expected, "isInEdit", "is_in_edit");
            Restore(row, before, expected, "isInGrid", "is_in_grid");
            Restore(row, before, expected, "isInFilter", "is_in_filter");
            Restore(row, before, expected, "isMust", "is_must");
            Restore(row, before, expected, "defaultValueSha256", "default_value", YzpCutoverDataCommand.ButtonSettingDigest);
            Restore(row, before, expected, "controlDetailSha256", "control_detail", YzpCutoverDataCommand.PageFieldValueDigest);
            Restore(row, before, expected, "relationControlDetailSha256", "control_detail", YzpCutoverDataCommand.RelationControlDigest);
        }

        static void Restore(Dictionary<string, object?> row, JsonElement before, Row expected, string property, string column,
            Func<string?, string?>? digest = null)
        {
            if (!expected.Values.TryGetValue(column, out var value) || !before.TryGetProperty(property, out var old) ||
                !row.TryGetValue(property, out var liveValue)) return;
            var expectedValue = StringValue(value);
            if (StringValue(liveValue) == (digest is null ? expectedValue : digest(expectedValue)))
                row[property] = old.Clone();
        }

        static bool MatchesSeed(Dictionary<string, object?> row, Row seed) =>
            Equals(row.GetValueOrDefault("configPageId"), StringValue(seed.Values.GetValueOrDefault("config_page_id"))) &&
            Equals(row.GetValueOrDefault("configColumnId"), StringValue(seed.Values.GetValueOrDefault("config_column_id"))) &&
            Equals(row.GetValueOrDefault("initValueSha256"), YzpCutoverDataCommand.PageFieldValueDigest(StringValue(seed.Values.GetValueOrDefault("init_value")))) &&
            Equals(row.GetValueOrDefault("queryDefaultValueSha256"), YzpCutoverDataCommand.PageFieldValueDigest(StringValue(seed.Values.GetValueOrDefault("query_default_value")))) &&
            Equals(row.GetValueOrDefault("defaultValueSha256"), YzpCutoverDataCommand.ButtonSettingDigest(StringValue(seed.Values.GetValueOrDefault("default_value")))) &&
            Equals(row.GetValueOrDefault("controlDetailSha256"), YzpCutoverDataCommand.PageFieldValueDigest(StringValue(seed.Values.GetValueOrDefault("control_detail")))) &&
            Equals(row.GetValueOrDefault("relationControlDetailSha256"), YzpCutoverDataCommand.RelationControlDigest(StringValue(seed.Values.GetValueOrDefault("control_detail")))) &&
            (StringValue(row.GetValueOrDefault("detailGroupKey")) ?? "") == (StringValue(seed.Values.GetValueOrDefault("detail_group_key")) ?? "") &&
            Enabled(row.GetValueOrDefault("isInEdit")) == Enabled(seed.Values.GetValueOrDefault("is_in_edit")) &&
            Enabled(row.GetValueOrDefault("isInGrid")) == Enabled(seed.Values.GetValueOrDefault("is_in_grid")) &&
            Enabled(row.GetValueOrDefault("isInFilter")) == Enabled(seed.Values.GetValueOrDefault("is_in_filter")) &&
            Enabled(row.GetValueOrDefault("isReadOnly")) == Enabled(seed.Values.GetValueOrDefault("is_read_only")) &&
            Enabled(row.GetValueOrDefault("isMust")) == Enabled(seed.Values.GetValueOrDefault("is_must")) &&
            (StringValue(row.GetValueOrDefault("sumKind")) ?? "0") == (StringValue(seed.Values.GetValueOrDefault("sum_kind")) ?? "0") &&
            Enabled(row.GetValueOrDefault("isAutoSaveAfterChange")) == Enabled(seed.Values.GetValueOrDefault("is_auto_save_after_change"));

        static bool Enabled(object? value) => value is true || StringValue(value) == "1";
        static string? StringValue(object? value) => value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }
}
