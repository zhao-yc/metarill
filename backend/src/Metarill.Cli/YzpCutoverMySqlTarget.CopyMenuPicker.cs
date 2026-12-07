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
        await ConfirmAsync("SELECT id FROM config_page_column WHERE CAST(config_page_id AS BINARY) = CAST(@p0 AS BINARY) " +
            "AND delete_no IS NULL", expected, PlatformTableCopy.MenuPageId);
        var form = fieldRows.Single(row => Equals(row.Values["config_page_id"], PlatformTableCopy.PageId));
        await ConfirmAsync("SELECT id FROM config_page_column WHERE CAST(config_page_id AS BINARY) = CAST(@p0 AS BINARY) " +
            "AND CAST(config_column_id AS BINARY) = CAST(@p1 AS BINARY) AND delete_no IS NULL",
            [form.Id], PlatformTableCopy.PageId, PlatformTableCopy.MenuFieldId);

        async Task ConfirmAsync(string sql, HashSet<long> required, params object?[] args)
        {
            await using var command = Command(sql + LockClause, args);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                if (!required.Remove(ReadId(reader, 0)))
                    throw new InvalidOperationException("复制表菜单选择包含审核之外的活动字段。");
            if (required.Count != 0)
                throw new InvalidOperationException("复制表菜单选择缺少已审核的活动字段。");
        }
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

        void Restore(string property, string column)
        {
            if (Equals(current.GetValueOrDefault(property), binding.Values[column]) && original.TryGetProperty(property, out var before))
                current[property] = before.Clone();
        }
    }
}
