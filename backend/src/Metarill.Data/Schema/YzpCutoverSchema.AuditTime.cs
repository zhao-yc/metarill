using System.Globalization;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;

namespace Metarill.Data.Schema;

public static partial class YzpCutoverSchema
{
    // 原 V8 建表源中已核对的审计时间表，按固定字段扩容。
    private static readonly HashSet<string> AuditTimeTables =
    [
        "config_button", "config_child", "config_column", "config_index", "config_index_column", "config_page",
        "config_page_column", "config_table", "yz_admin_type", "yz_file_library", "yz_file_library_folder", "yz_file_ref",
        "yz_manager", "yz_role", "yz_role_permission", LoginAuditTable,
    ];

    /// <summary>账号登录时间窗和密码修改时间同样按旧库的固定字段接管。</summary>
    private static bool IsCutoverDateTime(string table, string column) =>
        (AuditTimeTables.Contains(table) && column is ("insert_time" or "update_time" or "delete_no")) ||
        (table == "yz_manager" && column is ("edit_pwd_time" or "last_login_time" or "login_rise_time" or "login_stop_time" or "validity_time"));

    private static int DatetimePrecision(string type) => type == "datetime" ? 0 :
        MetadataColumnTypePolicy.TryTemporalPhysicalType(type, out var family, out var precision) && family == "datetime" ? precision : -1;

    /// <summary>只提升已确认旧时间列的 DATETIME 精度，保留隐式空值和原自动填时行为。</summary>
    private static ColumnSchema? ExpandLegacyDateTime(TableSchema table, ColumnSchema published)
    {
        var stored = table.Columns.SingleOrDefault(column => column.Name == published.Name);
        if (stored is null) return null;
        var fromPrecision = DatetimePrecision(stored.StoreType);
        var toPrecision = DatetimePrecision(published.StoreType);
        if (fromPrecision < 0 || toPrecision < 0)
            throw new InvalidOperationException($"旧审计列 {table.Name}.{stored.Name} 不是可提高精度的 DATETIME。");
        if (fromPrecision >= toPrecision) return null;

        var nextDefault = AuditTimeDefault(stored, published.StoreType);
        if (stored.Generated || stored.PrimaryKey || stored.DefaultSql is not null && nextDefault is null)
            throw new InvalidOperationException($"旧审计列 {table.Name}.{stored.Name} 的默认值或生成属性需先核对。");
        return stored with { StoreType = published.StoreType, DefaultSql = nextDefault };
    }

    private static string? AuditTimeDefault(ColumnSchema column, string newType)
    {
        var precision = DatetimePrecision(newType);
        if (precision < 0 || !MySqlSchemaPlanner.TryAuditTimestampDefault(column.Name, column.StoreType, column.DefaultSql, out _))
            return null;
        return precision == 0 ? "CURRENT_TIMESTAMP" : $"CURRENT_TIMESTAMP({precision.ToString(CultureInfo.InvariantCulture)})";
    }

    /// <summary>仅替换 SHOW CREATE 开头的默认值函数参数，注释和其它列选项原样核对。</summary>
    private static string AuditTimeColumnOptions(ColumnSchema column, string newType, string options)
    {
        var nextDefault = AuditTimeDefault(column, newType);
        if (nextDefault is null) return options;
        var value = AuditTimestampClause().Match(options).Groups["clock"];
        if (!value.Success || !MySqlSchemaPlanner.TryAuditTimestampDefault(column.Name, column.StoreType, value.Value, out _))
            throw new InvalidOperationException($"无法核验审计字段 {column.Name} 在 CREATE 定义中的自动填时默认值。");
        return options[..value.Index] + nextDefault + options[(value.Index + value.Length)..];
    }

    [GeneratedRegex(@"\A\s+(?:(?:NOT\s+)?NULL\s+)?DEFAULT\s+(?<clock>CURRENT_TIMESTAMP(?:\([0-6]?\))?|NOW\([0-6]?\))(?=\s|\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuditTimestampClause();
}
