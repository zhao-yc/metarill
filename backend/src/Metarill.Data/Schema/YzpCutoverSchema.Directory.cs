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
    internal const string ChildSortConversion = "convertChildSortOrder";
    internal const string ChildSortNormalization = "normalizeEmptyChildSortOrder";
    internal const string ButtonTypeConversion = "convertButtonType";
    internal const string ButtonTypeNormalization = "normalizeEmptyButtonType";
    internal const string PlatformReferenceConversion = "convertPlatformReferenceId";
    internal const string PlatformReferenceNormalization = "normalizeEmptyPlatformReferenceIds";
    private const string ColumnOptionConversion = "convertColumnOptionText";

    internal sealed record LegacyReference(string Table, string Column, string ConversionKind, string? NormalizationKind,
        string TargetType = "bigint", bool Nullable = true)
    {
        public string Description => Table + "." + Column;
        public bool ConvertsToText => ConversionKind == ColumnOptionConversion;
        public bool AcceptsValue(string value) => TargetType == "int" || ConvertsToText
            ? int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) &&
                number.ToString(CultureInfo.InvariantCulture) == value
            : IsLegacyReferenceId(value);
        public string ExpectedValue => ConvertsToText ? "原有的有符号 INT 文本" : TargetType == "int" ? "有符号 INT" : "正有符号 BIGINT";
    }

    // 仅改明确列出的旧文本列。原认证 Token、主键和路径不在范围内。
    internal static readonly LegacyReference DirectoryReference = new(DirectoryTable, DirectoryColumn, DirectoryConversion, DirectoryNormalization);
    internal static readonly LegacyReference ChildSortOrder = new("config_child", "sort_no", ChildSortConversion, ChildSortNormalization, "int");
    internal static readonly LegacyReference ButtonType = new("config_button", "type", ButtonTypeConversion, ButtonTypeNormalization, "int");
    internal static IReadOnlyList<LegacyReference> LegacyReferences { get; } = Array.AsReadOnly<LegacyReference>(
    [
        DirectoryReference,
        new("yz_manager_devices", "yz_manager_id", DeviceReferenceConversion, DeviceReferenceNormalization),
        new("yz_manager_devices_project", "yz_manager_id", DeviceReferenceConversion, DeviceReferenceNormalization),
        new("yz_manager_devices_project", "yz_manager_devices_id", DeviceReferenceConversion, DeviceReferenceNormalization),
        new("yz_manager_devices_project", "yz_project_id", DeviceReferenceConversion, DeviceReferenceNormalization),
    ]);

    internal static IReadOnlyList<LegacyReference> PlatformReferences { get; } = Array.AsReadOnly<LegacyReference>(
    [
        PlatformReference("config_page", "config_table_id"),
        PlatformReference("config_page", "parent_config_table_id"),
        PlatformReference("config_page", "parent_config_page_id"),
        PlatformReference("config_page", "yz_project_id"),
        PlatformReference("config_child", "child_config_page_id"),
        PlatformReference("config_column", "config_table_id"),
        PlatformReference("config_column", "yz_project_id"),
        PlatformReference("config_column", "link_config_table_id"),
        PlatformReference("config_column", "link_config_page_id"),
        PlatformReference("config_page_column", "config_column_id"),
        PlatformReference("config_page_column", "config_page_id"),
        PlatformReference("config_page_column", "link_config_table_id"),
        PlatformReference("config_page_column", "link_config_page_id"),
        PlatformReference("config_page_column", "combine_super_column_id"),
        PlatformReference("config_index", "config_table_id", nullable: false),
        PlatformReference("config_index", "yz_project_id", nullable: false),
        PlatformReference("config_index_column", "config_index_id", nullable: false),
        PlatformReference("config_index_column", "config_column_id"),
        PlatformReference("config_index_column", "yz_project_id", nullable: false),
        PlatformReference("yz_admin_type", "yz_project_id"),
        PlatformReference("yz_project", "yz_yzp_version_id"),
    ]);

    private static LegacyReference PlatformReference(string table, string column, bool nullable = true) =>
        new(table, column, PlatformReferenceConversion, PlatformReferenceNormalization, Nullable: nullable);

    // 原 DDL 仍使用 INT，但 V8 Java 实体及当前发布字段均按字符串表达这两个选项。
    private static readonly LegacyReference[] ColumnOptions =
    [
        new("config_column", "is_copy", ColumnOptionConversion, null, "varchar(50)"),
        new("config_column", "control_width", ColumnOptionConversion, null, "varchar(50)"),
    ];

    internal static bool IsColumnOption(string table, string column) =>
        ColumnOptions.Any(option => option.Table == table && option.Column == column);

    private static IEnumerable<LegacyReference> ConversionColumns =>
        [.. LegacyReferences, .. PlatformReferences, .. ColumnOptions, ChildSortOrder, ButtonType];

    private static LegacyReference? FindReference(string table, string column) =>
        ConversionColumns.SingleOrDefault(reference => reference.Table == table && reference.Column == column);

    internal static LegacyReference ReferenceFor(SchemaChange statement) =>
        ConversionColumns.Single(reference => reference.Table == statement.Table && reference.Column == statement.Column
            && reference.ConversionKind == statement.Kind);

    internal static bool IsReferenceConversion(SchemaChange statement) =>
        IsConversion(statement.Kind);

    private static bool IsConversion(string kind) =>
        kind is DirectoryConversion or DeviceReferenceConversion or ChildSortConversion or ButtonTypeConversion or PlatformReferenceConversion or ColumnOptionConversion;

    internal static bool IsReferenceStep(SchemaChange statement) =>
        IsReferenceConversion(statement) || statement.Kind is DirectoryNormalization or DeviceReferenceNormalization or
            ChildSortNormalization or ButtonTypeNormalization or PlatformReferenceNormalization;

    /// <summary>转换明确允许的旧列，保留原可空性、默认值、注释和原索引定义。</summary>
    private static (ColumnSchema Column, SchemaChange Change) ConvertReferenceColumn(
        DatabaseSchema current, TableSchema table, ColumnSchema old, ColumnSchema target, LegacyReference reference)
    {
        if (old.Nullable != reference.Nullable || target.Nullable != reference.Nullable ||
            old.PrimaryKey || old.Generated || target.StoreType != reference.TargetType ||
            table.Columns.Count(column => column.PrimaryKey) != 1 ||
            !table.Columns.Any(column => column is { Name: "id", StoreType: "bigint", PrimaryKey: true, Nullable: false }) ||
            table.Indexes?.Any(index => index.HasUnsupportedPhysicalFeatures && index.Columns.Contains(reference.Column, StringComparer.OrdinalIgnoreCase)) == true)
            throw new InvalidOperationException($"旧列 {reference.Description} 的空值、主键或索引结构需先核对。");
        if (reference == ChildSortOrder)
        {
            // 子页顺序仅依赖软删除值是否为 NULL，兼容已提升精度的 DATETIME。
            var deleted = RequiredColumn(table, "delete_no");
            if (RequiredColumn(table, "parent_config_page_id") is not { StoreType: "bigint", Generated: false } ||
                deleted.Generated || DatetimePrecision(deleted.StoreType) < 0)
                throw new InvalidOperationException("原子页表的父级或软删除列结构无法用于验证排序。");
        }

        var mode = current.NoBackslashEscapes ? "NO_BACKSLASH_ESCAPES" : null;
        var raw = table.SnapshotDefinition is { } ddl ? MySqlTableDefinition.ColumnDefinition(ddl, reference.Column, mode) : null;
        var nullDeclaration = reference.Nullable ? @"(?:\s+NULL)?" : @"\s+NOT NULL";
        var oldType = reference.ConvertsToText ? @"int(?:\(\d+\))?" :
            Regex.Escape(old.StoreType) + @"(?:\s+CHARACTER SET \w+)?(?:\s+COLLATE \w+)?";
        var constant = reference.ConvertsToText ? @"NULL|-?[0-9]+|'-?[0-9]+'" : @"NULL|'-?[0-9]*'";
        var declaration = Regex.Match(raw ?? "", @"\A" + oldType + nullDeclaration +
            $@"(?:\s+DEFAULT (?<constant>{constant}))?(?:\s+COMMENT (?<comment>'.*'))?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        var comment = declaration.Groups["comment"].Value;
        if (!declaration.Success || comment.Length != 0 && MySqlTableDefinition.EndOfQuotedToken(comment, 0, !current.NoBackslashEscapes) != comment.Length - 1)
            throw new InvalidOperationException($"旧列 {reference.Description} 含无法保留的物理声明。");

        var originalDefault = declaration.Groups["constant"].Value;
        var oldValue = originalDefault.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? "" : originalDefault.Trim('\'');
        if (oldValue.Length != 0 && !reference.AcceptsValue(oldValue) ||
            !reference.Nullable && originalDefault.Length != 0 && oldValue.Length == 0)
            throw new InvalidOperationException($"旧列 {reference.Description} 的默认值无法转为{reference.ExpectedValue}。");
        var expected = target with
        {
            DefaultSql = oldValue.Length == 0 ? null : reference.ConvertsToText ? MySqlTextDefault.Format(oldValue) : oldValue,
            MySqlAttributes = old.MySqlAttributes?.Comment is { Length: > 0 } text ? new(null, null, text) : null,
            MySqlCharacterWidth = reference.ConvertsToText ? table.MySqlIndexLayout?.DefaultCharacterWidth : null,
        };
        var nullSql = reference.Nullable ? " NULL" : " NOT NULL";
        var sql = $"ALTER TABLE {MySqlSchemaPlanner.Quote(reference.Table)} MODIFY COLUMN {MySqlSchemaPlanner.Quote(reference.Column)} {target.StoreType}{nullSql}" +
            (expected.DefaultSql is null ? "" : $" DEFAULT {expected.DefaultSql}") +
            (comment.Length == 0 ? "" : $" COMMENT {comment}") + ", LOCK=EXCLUSIVE";
        return (expected, new(reference.ConversionKind, reference.Table, reference.Column, sql));
    }

    /// <summary>只检查包含本轮转文本列的索引，使用转换后的组合键长。</summary>
    private static void VerifyColumnOptionIndexLengths(TableSchema table, ColumnSchema[] selected, List<SchemaChange> statements)
    {
        var conversions = statements.Where(change => change.Table == table.Name && IsReferenceConversion(change)).ToArray();
        var options = conversions.Where(change => change.Kind == ColumnOptionConversion)
            .Select(change => change.Column!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var indexes = table.Indexes?.Where(index => index.Columns.Any(options.Contains)).ToArray();
        if (indexes is not { Length: > 0 }) return;
        var columns = table.Columns.ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var change in conversions)
            columns[change.Column!] = selected.Single(column => column.Name == change.Column);
        foreach (var index in indexes)
            MySqlSchemaPlanner.RequireIndexKeyLengths(table.Name, index, columns, table.MySqlIndexLayout);
    }

    /// <summary>旧引用保持完整的有符号长整数文本。拒绝前导零、空白和超出范围的历史值。</summary>
    internal static bool IsLegacyReferenceId(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == text;
}
