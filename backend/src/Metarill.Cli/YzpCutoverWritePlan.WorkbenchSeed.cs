using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;

namespace Metarill.Cli;

internal sealed partial class YzpCutoverWritePlan
{
    /// <summary>只投影替代工作台的表、字段、索引及页面配置，目标库其余种子不在接管写入范围。</summary>
    private static IReadOnlyList<Row> BuildWorkbenchSeeds(MetadataCatalog catalog, MenuWorkbenchReplacement workbench)
    {
        var table = catalog.ConfigTables.Single(row => row.Id == workbench.TableId);
        var page = catalog.ConfigPages.Single(row => row.Id == workbench.PageId);
        var columns = catalog.ConfigColumns.Where(row => row.ConfigTableId == table.Id).ToArray();
        var fields = catalog.ConfigPageColumns.Where(row => row.ConfigPageId == page.Id).ToArray();
        var indexes = catalog.ConfigIndexes.Where(row => Text(row, "configTableId") == table.Id).ToArray();
        var indexIds = indexes.Select(row => Text(row, "id")).ToHashSet(StringComparer.Ordinal);
        var indexFields = catalog.ConfigIndexColumns.Where(row => indexIds.Contains(Text(row, "configIndexId"))).ToArray();
        var columnIds = columns.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        string[] required = ["id", "name", "kind", "parent_menu_id", "yz_project_id", "yz_admin_type_id", "config_page_id", "config_custom_page_id", "delete_no"];
        if (!required.All(name => columns.Any(column => column.ColumnName == name)) ||
            columns.Any(column => column.YzProjectId != catalog.YzProjectId || column.IsVirtualColumn != 0) ||
            fields.Length == 0 || fields.Any(field => field.YzProjectId != catalog.YzProjectId || !columnIds.Contains(field.ConfigColumnId)) ||
            indexes.Length == 0 || indexes.Any(index => Text(index, "yzProjectId") != catalog.YzProjectId ||
                !indexFields.Any(field => Text(field, "configIndexId") == Text(index, "id"))) ||
            indexFields.Any(field => Text(field, "yzProjectId") != catalog.YzProjectId ||
                !columnIds.Contains(Text(field, "configColumnId") ?? "")))
            throw new InvalidOperationException("目标发布的菜单工作台缺少同项目字段、索引或页面配置。");

        Row[] rows =
        [
            .. SeedRows(catalog, "config_table", [table]),
            .. SeedRows(catalog, "config_column", columns),
            .. SeedRows(catalog, "config_index", indexes),
            .. SeedRows(catalog, "config_index_column", indexFields),
            .. SeedRows(catalog, "config_page", [page]),
            .. SeedRows(catalog, "config_page_column", fields),
        ];
        if (rows.Select(row => (row.Table, row.Id)).Distinct().Count() != rows.Length)
            throw new InvalidOperationException("菜单工作台种子标识重复。");
        return rows;
    }

    /// <summary>接管缺少的配置与正常自举共用物理字段、原页面开关和默认值投影。</summary>
    private static IEnumerable<Row> SeedRows<T>(MetadataCatalog catalog, string tableName, IEnumerable<T> source)
    {
        var physical = catalog.ConfigTables.Single(row => row.TableName == tableName);
        var storage = MetadataStoragePolicy.ForTable(catalog, physical).PhysicalColumns;
        return source.Select(record =>
        {
            var json = JsonSerializer.SerializeToElement(record, JsonDefaults.Options);
            var values = MetadataRepository.BuildSeedValues(tableName, record, json, catalog);
            var prepared = SqlRowStore.PrepareInsertValues(tableName, storage, values);
            var id = Id(Text(json, "id") ?? "");
            prepared.Remove("id");
            // 审核和回读固定业务配置。运行时审计时间由实际插入阶段产生。
            prepared.Remove("insert_time");
            prepared.Remove("update_time");
            if (prepared.Remove("delete_no", out var deleted) && deleted is not null)
                throw new InvalidOperationException("发布目录包含已删除的接管种子。");
            return new Row(tableName, id, prepared);
        }).OrderBy(row => row.Id);
    }
}
