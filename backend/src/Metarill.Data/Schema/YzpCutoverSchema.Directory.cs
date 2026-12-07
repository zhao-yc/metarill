using System.Globalization;
using System.Text.RegularExpressions;

namespace Metarill.Data.Schema;

public static partial class YzpCutoverSchema
{
    internal const string DirectoryTable = "config_custom_page";
    internal const string DirectoryColumn = "config_first_menu_id";
    internal const string DirectoryConversion = "convertDirectoryId";
    internal const string DirectoryNormalization = "normalizeEmptyDirectoryIds";

    internal const string DeviceReferenceConversion = "convertDeviceReferenceId";
    internal const string DeviceReferenceNormalization = "normalizeEmptyDeviceReferenceIds";

    internal sealed record LegacyReference(string Table, string Column, string ConversionKind, string NormalizationKind)
    {
        public string Description => Table + "." + Column;
    }

    // 只改原目录和设备绑定的已发布可空外部标识。认证 Token、主键和路径不在白名单内。
    internal static readonly LegacyReference DirectoryReference = new(DirectoryTable, DirectoryColumn, DirectoryConversion, DirectoryNormalization);
    internal static IReadOnlyList<LegacyReference> LegacyReferences { get; } = Array.AsReadOnly<LegacyReference>(
    [
        DirectoryReference,
        new("yz_manager_devices", "yz_manager_id", DeviceReferenceConversion, DeviceReferenceNormalization),
        new("yz_manager_devices_project", "yz_manager_id", DeviceReferenceConversion, DeviceReferenceNormalization),
        new("yz_manager_devices_project", "yz_manager_devices_id", DeviceReferenceConversion, DeviceReferenceNormalization),
        new("yz_manager_devices_project", "yz_project_id", DeviceReferenceConversion, DeviceReferenceNormalization),
    ]);

    private static LegacyReference? FindReference(string table, string column) =>
        LegacyReferences.SingleOrDefault(reference => reference.Table == table && reference.Column == column);

    internal static LegacyReference ReferenceFor(SchemaChange statement) =>
        LegacyReferences.Single(reference => reference.Table == statement.Table && reference.Column == statement.Column
            && reference.ConversionKind == statement.Kind);

    internal static bool IsReferenceConversion(SchemaChange statement) =>
        statement.Kind is DirectoryConversion or DeviceReferenceConversion;

    internal static bool IsReferenceStep(SchemaChange statement) =>
        IsReferenceConversion(statement) || statement.Kind is DirectoryNormalization or DeviceReferenceNormalization;

    /// <summary>只转换许可的可空旧引用列，保留原默认值、注释和原索引定义。</summary>
    private static (ColumnSchema Column, SchemaChange Change) ConvertReferenceColumn(
        DatabaseSchema current, TableSchema table, ColumnSchema old, ColumnSchema target, LegacyReference reference)
    {
        if (!old.Nullable || old.PrimaryKey || old.Generated || target.StoreType != "bigint" || !target.Nullable ||
            table.Columns.Count(column => column.PrimaryKey) != 1 ||
            !table.Columns.Any(column => column is { Name: "id", StoreType: "bigint", PrimaryKey: true, Nullable: false }) ||
            table.Indexes?.Any(index => index.HasUnsupportedPhysicalFeatures && index.Columns.Contains(reference.Column, StringComparer.OrdinalIgnoreCase)) == true)
            throw new InvalidOperationException($"原引用 {reference.Description} 的空值、主键或索引结构需先核对。");

        var mode = current.NoBackslashEscapes ? "NO_BACKSLASH_ESCAPES" : null;
        var raw = table.SnapshotDefinition is { } ddl ? MySqlTableDefinition.ColumnDefinition(ddl, reference.Column, mode) : null;
        var declaration = Regex.Match(raw ?? "", @"\A" + Regex.Escape(old.StoreType) +
            @"(?:\s+CHARACTER SET \w+)?(?:\s+COLLATE \w+)?(?:\s+NULL)?(?:\s+DEFAULT (?<constant>NULL|'[0-9]*'))?(?:\s+COMMENT (?<comment>'.*'))?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        var comment = declaration.Groups["comment"].Value;
        if (!declaration.Success || comment.Length != 0 && MySqlTableDefinition.EndOfQuotedToken(comment, 0, !current.NoBackslashEscapes) != comment.Length - 1)
            throw new InvalidOperationException($"原引用 {reference.Description} 含无法保留的物理声明。");

        var originalDefault = declaration.Groups["constant"].Value;
        var oldValue = originalDefault.StartsWith('\'') ? originalDefault[1..^1] : "";
        if (oldValue.Length != 0 && !IsLegacyReferenceId(oldValue))
            throw new InvalidOperationException($"原引用 {reference.Description} 的默认值无法转为正有符号 BIGINT。");
        var expected = target with
        {
            DefaultSql = oldValue.Length == 0 ? null : oldValue,
            MySqlAttributes = old.MySqlAttributes?.Comment is { Length: > 0 } text ? new(null, null, text) : null,
        };
        var sql = $"ALTER TABLE {MySqlSchemaPlanner.Quote(reference.Table)} MODIFY COLUMN {MySqlSchemaPlanner.Quote(reference.Column)} bigint NULL" +
            (expected.DefaultSql is null ? "" : $" DEFAULT {expected.DefaultSql}") +
            (comment.Length == 0 ? "" : $" COMMENT {comment}") + ", LOCK=EXCLUSIVE";
        return (expected, new(reference.ConversionKind, reference.Table, reference.Column, sql));
    }

    /// <summary>旧引用保持完整的有符号长整数文本。拒绝前导零、空白和超出范围的历史值。</summary>
    internal static bool IsLegacyReferenceId(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == text;
}
