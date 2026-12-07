using System.Globalization;
using System.Text.RegularExpressions;

namespace Metarill.Data.Schema;

public static partial class YzpCutoverSchema
{
    internal const string DirectoryTable = "config_custom_page";
    internal const string DirectoryColumn = "config_first_menu_id";
    internal const string DirectoryConversion = "convertDirectoryId";
    internal const string DirectoryNormalization = "normalizeEmptyDirectoryIds";

    /// <summary>只转换已知的可空旧目录列。保持默认值的目录语义、原注释及普通索引。</summary>
    private static (ColumnSchema Column, SchemaChange Change) ConvertDirectoryColumn(
        DatabaseSchema current, TableSchema table, ColumnSchema old, ColumnSchema target)
    {
        if (!old.Nullable || old.PrimaryKey || old.Generated || target.StoreType != "bigint" || !target.Nullable ||
            table.Columns.Count(column => column.PrimaryKey) != 1 ||
            !table.Columns.Any(column => column is { Name: "id", StoreType: "bigint", PrimaryKey: true, Nullable: false }) ||
            table.Indexes?.Any(index => index.HasUnsupportedPhysicalFeatures && index.Columns.Contains(DirectoryColumn, StringComparer.OrdinalIgnoreCase)) == true)
            throw new InvalidOperationException("原自定义页面一级菜单列的空值、主键或索引结构需先核对。");

        var mode = current.NoBackslashEscapes ? "NO_BACKSLASH_ESCAPES" : null;
        var raw = table.SnapshotDefinition is { } ddl ? MySqlTableDefinition.ColumnDefinition(ddl, DirectoryColumn, mode) : null;
        var declaration = Regex.Match(raw ?? "", @"\A" + Regex.Escape(old.StoreType) +
            @"(?:\s+CHARACTER SET \w+)?(?:\s+COLLATE \w+)?(?:\s+NULL)?(?:\s+DEFAULT (?<constant>NULL|'[0-9]*'))?(?:\s+COMMENT (?<comment>'.*'))?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        var comment = declaration.Groups["comment"].Value;
        if (!declaration.Success || comment.Length != 0 && MySqlTableDefinition.EndOfQuotedToken(comment, 0, !current.NoBackslashEscapes) != comment.Length - 1)
            throw new InvalidOperationException("原自定义页面一级菜单列含无法保留的物理声明。");

        var originalDefault = declaration.Groups["constant"].Value;
        var oldValue = originalDefault.StartsWith('\'') ? originalDefault[1..^1] : "";
        if (oldValue.Length != 0 && !IsDirectoryId(oldValue))
            throw new InvalidOperationException("原自定义页面一级菜单列的默认值无法按目录 ID 保留。");
        var expected = target with
        {
            DefaultSql = oldValue.Length == 0 ? null : oldValue,
            MySqlAttributes = old.MySqlAttributes?.Comment is { Length: > 0 } text ? new(null, null, text) : null,
        };
        var sql = $"ALTER TABLE `{DirectoryTable}` MODIFY COLUMN `{DirectoryColumn}` bigint NULL" +
            (expected.DefaultSql is null ? "" : $" DEFAULT {expected.DefaultSql}") +
            (comment.Length == 0 ? "" : $" COMMENT {comment}") + ", LOCK=EXCLUSIVE";
        return (expected, new(DirectoryConversion, DirectoryTable, DirectoryColumn, sql));
    }

    /// <summary>目录 ID 保持完整的有符号长整数文本。拒绝前导零、空白和超出范围的历史值。</summary>
    internal static bool IsDirectoryId(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 &&
        id.ToString(CultureInfo.InvariantCulture) == text;
}
