using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Testing;

internal static class LinkedCheckboxCatalogFixture
{
    /// <summary>两个发布表只保留复选所需字段，来源缺少分组筛选但保留详情表单字段。</summary>
    internal static MetadataCatalog Create(string project, string admin)
    {
        var catalog = new MetadataCatalog { YzProjectId = project, YzProjectName = "联动复选" };
        catalog.YzAdminTypes.Add(new() { Id = admin, YzProjectId = project });
        catalog.ConfigTables.Add(new() { Id = "2", TableName = "source_entry", YzProjectId = project, IsRongyu = 0 });
        catalog.ConfigTables.Add(new()
        {
            Id = "3", TableName = "shared_entry", YzProjectId = project,
            Extra = new() { ["scopeKind"] = JsonSerializer.SerializeToElement("global") }
        });
        catalog.ConfigPages.Add(new() { Id = "201", ConfigTableId = "2", YzProjectId = project, YzAdminTypeId = admin, WhereSql = "yz_project_id=@current_yz_project_id" });
        catalog.ConfigPages.Add(new() { Id = "301", ConfigTableId = "3", YzProjectId = project, YzAdminTypeId = admin, WhereSql = "status=1" });
        catalog.ConfigMenus.Add(new() { Id = "701", ConfigPageId = "201", Kind = "GENERATED_PAGE", Name = "来源", YzProjectId = project, YzAdminTypeId = admin });
        catalog.ConfigMenus.Add(new() { Id = "702", ConfigPageId = "301", Kind = "GENERATED_PAGE", Name = "字典", YzProjectId = project, YzAdminTypeId = admin });

        Add("2", "201", "2101", "id", "int64", hidden: true);
        Add("2", "201", "2102", "yz_project_id", "int64", hidden: true);
        Add("2", "201", "2103", "segment", "int32");
        var checkbox = Add("2", "201", "2104", "checked_ids", "string", filter: true);
        checkbox.ControlKind = "MultiCheckBoxDatabase";
        checkbox.LinkConfigTableId = "3";
        checkbox.Extra["linkConfigPageId"] = JsonSerializer.SerializeToElement("301");
        checkbox.ControlDetail = """{"tableId":"3","table":"shared_entry","pageId":"301","nameField":"name","whereSql":"status=1 AND segment=@formParameters.segment"}""";
        var names = Add("2", "201", "2105", "checked_names", "string", readOnly: true);
        names.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
        names.Extra["columnFullName"] = JsonSerializer.SerializeToElement("checked.name");

        Add("3", "301", "3101", "id", "int64", hidden: true);
        Add("3", "301", "3102", "yz_project_id", "int64", hidden: true);
        Add("3", "301", "3103", "name", "string");
        Add("3", "301", "3104", "status", "int32");
        Add("3", "301", "3105", "segment", "int32");
        return catalog;

        ColumnMetadata Add(string table, string page, string id, string name, string type,
            bool hidden = false, bool readOnly = false, bool filter = false)
        {
            var column = new ColumnMetadata
            {
                Id = id, ConfigTableId = table, YzProjectId = project, ColumnName = name, Name = name, LogicalType = type,
                IsDbNotNull = name == "id" ? 1 : 0, ColumnLength = type == "string" ? "max" : ""
            };
            catalog.ConfigColumns.Add(column);
            if (!hidden)
                catalog.ConfigPageColumns.Add(new()
                {
                    Id = page + id, ConfigPageId = page, ConfigColumnId = id, YzProjectId = project, IsEdit = readOnly ? 0 : 1,
                    Extra = new() { ["isInFilter"] = JsonSerializer.SerializeToElement(filter ? 1 : 0) }
                });
            return column;
        }
    }
}
