using static Metarill.Cli.YzpCutoverWritePlan;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverMySqlTarget
{
    /// <summary>生成实体使用可空有符号长整数，先确认实际列，避免文本或无符号 ID 被静默按数值读取。</summary>
    private async Task RequireCustomPickerStorageAsync(CancellationToken token)
    {
        await using var command = Command("SELECT COLUMN_NAME,DATA_TYPE,COLUMN_TYPE,IS_NULLABLE,EXTRA FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND BINARY TABLE_NAME = 'config_custom_page' " +
            "AND COLUMN_NAME IN ('config_first_menu_id', 'yz_admin_type_id')");
        await using var reader = await command.ExecuteReaderAsync(token);
        var remaining = new HashSet<string>(StringComparer.Ordinal) { "config_first_menu_id", "yz_admin_type_id" };
        while (await reader.ReadAsync(token))
        {
            var name = reader.GetString(0);
            if (!remaining.Remove(name) || reader.GetString(1) != "bigint" || reader.GetString(2).Contains("unsigned", StringComparison.OrdinalIgnoreCase) ||
                reader.GetString(3) != "YES" || reader.GetString(4).Contains("GENERATED", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"自定义页面目录接管要求 config_custom_page.{name} 为可空有符号 BIGINT。");
        }
        if (remaining.Count != 0)
            throw new InvalidOperationException($"自定义页面目录接管缺少物理列 {string.Join("、", remaining.Order(StringComparer.Ordinal))}。");
    }

    /// <summary>所属后台控件可由种子补齐。实际存在同名字段或页面覆盖时必须是批准的固定身份。</summary>
    private async Task RequireCustomPickerFamiliesAsync(CancellationToken token)
    {
        const string column = "SELECT id FROM config_column WHERE CAST(config_table_id AS BINARY) = CAST(@p0 AS BINARY) " +
            "AND BINARY column_name = BINARY @p1 AND delete_no IS NULL";
        const string field = "SELECT id FROM config_page_column WHERE CAST(config_page_id AS BINARY) = CAST(@p0 AS BINARY) " +
            "AND CAST(config_column_id AS BINARY) = CAST(@p1 AS BINARY) AND delete_no IS NULL";
        await RequirePickerFamilyAsync("自定义页面一级菜单", column, [Id(CustomDirectoryColumnId)], false, token,
            CustomEditorTableId, "config_first_menu_id");
        await RequirePickerFamilyAsync("自定义页面所属后台", column, [Id(CustomAdminColumnId)], true, token,
            CustomEditorTableId, "yz_admin_type_id");
        await RequirePickerFamilyAsync("自定义页面一级菜单", field, [Id(CustomDirectoryFieldId)], false, token,
            CustomEditorPageId, CustomDirectoryColumnId);
        await RequirePickerFamilyAsync("自定义页面所属后台", field, [Id(CustomAdminFieldId)], true, token,
            CustomEditorPageId, CustomAdminColumnId);
        foreach (var (id, columnId, _, _) in CustomTextFilters)
            await RequirePickerFamilyAsync("自定义页面原文本筛选", field, [Id(id)], false, token,
                CustomEditorPageId, columnId);
    }
}
