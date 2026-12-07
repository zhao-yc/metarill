using System.Globalization;
using Metarill.Core.Metadata;
using static Metarill.Cli.YzpCutoverLegacyMetadata;

namespace Metarill.Cli;

/// <summary>原文件夹和业务引用沿用已有行与主键，只填入 C# 读取的对应字段。</summary>
internal static class YzpCutoverFileRelations
{
    internal sealed record Mapping(string Legacy, string Current, bool Optional = false);
    internal sealed record Shape(string Table, IReadOnlyList<Mapping> Fields);
    internal sealed record FileRow(string Table, string Id, IReadOnlyDictionary<string, object?> Values);

    internal static IReadOnlyList<Shape> Tables { get; } =
    [
        new("yz_file_library_folder", [new("owner_yz_manager_id", "owner_id"), new("parent_id", "parent_folder_id", Optional: true)]),
        new("yz_file_ref", [new("source_config_page_id", "page_id"), new("source_record_id", "record_id"), new("source_column_name", "field_name")]),
    ];

    /// <summary>只补旧记录缺失的目标值。新行无旧来源时继续使用其已保存字段。</summary>
    internal static IReadOnlyList<Backfill> Compare(IReadOnlyList<FileRow> rows)
    {
        var changes = new List<Backfill>();
        foreach (var row in rows)
        {
            var shape = Tables.Single(table => table.Table == row.Table);
            if (shape.Fields.All(field => row.Values[field.Legacy] is null) &&
                shape.Fields.All(field => field.Optional || row.Values[field.Current] is not null))
                continue;

            var before = new Dictionary<string, object?> { ["yz_project_id"] = row.Values["yz_project_id"] };
            if (row.Table == "yz_file_ref")
            {
                if (row.Values["file_id"] is not string fileId || !CanonicalId(fileId)) throw Conflict(row, "file_id");
                before.Add("file_id", fileId);
            }
            var after = new Dictionary<string, object?>();
            foreach (var field in shape.Fields)
            {
                var source = (string?)row.Values[field.Legacy];
                var current = row.Values[field.Current];
                if (source is null && !field.Optional ||
                    source is not null && (field.Current == "field_name" ? !MetadataValidation.IsIdentifier(source) : !CanonicalId(source)))
                    throw Conflict(row, field.Legacy);

                before.Add(field.Legacy, source);
                before.Add(field.Current, current);
                if (Equals(current, source)) continue;
                // 目录拥有者已填后，空父级也代表明确的根目录，接管不能撤销 C# 中的移动。
                if (current is not null || row.Table == "yz_file_library_folder" && row.Values["owner_id"] is not null)
                    throw Conflict(row, field.Current);
                after.Add(field.Current, source);
            }
            if (after.Count != 0) changes.Add(new(row.Table, row.Id, before, after, "原文件库字段"));
        }
        return changes;

        static bool CanonicalId(string value) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
            id > 0 && id.ToString(CultureInfo.InvariantCulture) == value;
    }

    /// <summary>回读校验包括原引用字段与项目，任何迁移过的记录消失或被改绑时都不能提交。</summary>
    internal static void Verify(IReadOnlyList<Backfill> changes, IReadOnlyList<FileRow> rows)
    {
        if (changes.Count == 0) return;
        var indexed = rows.ToDictionary(row => (row.Table, row.Id));
        foreach (var change in changes)
        {
            if (!indexed.TryGetValue((change.Table, change.Id), out var row) || change.From.Any(field =>
                !Equals(row.Values[field.Key], change.To.GetValueOrDefault(field.Key, field.Value))))
                throw new InvalidOperationException($"接管文件库 {change.Table}/{change.Id} 的回读与审核值不一致。");
        }
    }

    private static InvalidOperationException Conflict(FileRow row, string column) =>
        new($"接管文件库 {row.Table}/{row.Id} 的 {column} 缺失或与原引用不一致。");
}
