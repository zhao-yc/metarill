using System.Globalization;
using System.Text.Json;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed partial class ConfigurationMaterializedValueTests
{
    private const long McpTargetTable = 9007199254740993L;
    private const long McpTargetPage = 9007199254740995L;
    private const string McpBatch = """
        [
          {"configTableId":9007199254740993,"name":"备注","columnName":"remark","columnType":"nvarchar","columnLength":"100",
            "width":"100","controlWidth":" 12rem ","defaultValue":"默认","queryDefaultValue":"查询","initValue":"初始",
            "align":"right","description":"描述","developerRemarks":"开发备注","filterControlKind":"TextArea","colSpan":2,
            "isAutoPostBack":1,"isSort":1,"mobileListPageColSpan":2,"sortNo":-7},
          {"name":"备注","columnName":"remark","columnType":"varbinary","columnLength":"64"},
          {"name":"关系","columnName":"vendor_id","columnType":"nvarchar","controlKind":"List",
            "linkConfigTableId":"9007199254740993","linkConfigPageId":"9007199254740995",
            "controlDetail":{"nameField":"name"}}
        ]
        """;

    /// <summary>先预检再经正式保存钩子写两表，回读检查原选项、顺序、ID 精度及页面联动。</summary>
    [Fact]
    public async Task Mcp_columns_preserve_explicit_options_and_input_order_across_owned_tables()
    {
        using var f = new Fixture();
        AddMcpColumnTarget(f);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var original = f.Snapshot();
        var preview = await workbench.PreviewMcpColumnsAsync("10", McpBatch, default);
        Assert.True(preview.Valid, JsonSerializer.Serialize(preview));
        Assert.Equal(["9007199254740993", "10", "10"], preview.Rows.Select(row => row.ConfigTableId));
        Assert.Equal([1, 2, 3], preview.Rows.Select(row => row.RowNumber));
        Assert.Equal(original, f.Snapshot());
        var saved = await workbench.SaveMcpColumnsAsync("10", McpBatch, default);
        Assert.Equal(["remark", "remark", "vendor_id"], saved.Select(row => (string?)row["columnName"]));
        Assert.Equal(-7, saved[0]["sortNo"]);
        Assert.Equal("12rem", saved[0]["controlWidth"]);
        Assert.Equal("默认", saved[0]["defaultValue"]);
        Assert.Equal("查询", saved[0]["queryDefaultValue"]);
        Assert.Equal("初始", saved[0]["initValue"]);
        Assert.Equal("开发备注", saved[0]["developerRemarks"]);
        Assert.Equal(2, saved[0]["colSpan"]);
        Assert.Equal(1, saved[0]["isAutoPostBack"]);
        Assert.Equal(0, saved[1]["sortNo"]);
        Assert.Equal("binary", saved[1]["logicalType"]);
        Assert.Equal("bigint", saved[2]["columnType"]);
        Assert.Equal(McpTargetTable, saved[2]["linkConfigTableId"]);
        Assert.Equal(McpTargetPage, saved[2]["linkConfigPageId"]);
        var json = JsonSerializer.SerializeToElement(saved, JsonDefaults.Options);
        Assert.Equal("9007199254740993", json[0].GetProperty("configTableId").GetString());
        Assert.Equal("9007199254740995", json[2].GetProperty("linkConfigPageId").GetString());
        Assert.All(saved, row =>
        {
            var id = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
            var pageId = Convert.ToInt64(row["configTableId"], CultureInfo.InvariantCulture) == McpTargetTable ? McpTargetPage : 30L;
            Assert.Single(f.Provider.Rows["config_page_column"], field => SqlRowStore.Id(field, "config_column_id") == id &&
                SqlRowStore.Id(field, "config_page_id") == pageId);
        });
    }

    /// <summary>预检拒绝非法关联和跨项目表，末段写入失败撤销两表及页面联动。</summary>
    [Fact]
    public async Task Mcp_columns_reject_invalid_batches_and_rollback_late_failure_across_tables()
    {
        using var f = new Fixture();
        AddMcpColumnTarget(f);
        f.Add("config_table", Row(("id", 99L), ("yz_project_id", 2L), ("name", "另一项目")));
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var original = f.Snapshot();
        var invalid = McpBatch.Replace("9007199254740995", "999", StringComparison.Ordinal);
        var preview = await workbench.PreviewMcpColumnsAsync("10", invalid, default);
        Assert.False(preview.Valid);
        Assert.Contains(preview.Rows[2].Errors, error => error.Code == "INVALID_RELATION");
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveMcpColumnsAsync("10", invalid, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => workbench.SaveMcpColumnsAsync("10",
            McpBatch.Replace("9007199254740993", "99", StringComparison.Ordinal), default));
        Assert.Equal(original, f.Snapshot());
        var writes = 0;
        var failure = new InvalidOperationException("模拟第三个字段写入失败");
        f.Provider.SkipWrite = (sql, _) => sql.StartsWith("INSERT INTO `config_column`", StringComparison.Ordinal) && ++writes == 3
            ? throw failure : false;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => workbench.SaveMcpColumnsAsync("10", McpBatch, default)));
        Assert.Equal(3, writes);
        Assert.Equal(original, f.Snapshot());
    }

    /// <summary>提供当前项目的正常目标表和详情页，标识刻意超过 JavaScript 安全整数。</summary>
    private static void AddMcpColumnTarget(Fixture f)
    {
        f.Add("config_table", Row(("id", McpTargetTable), ("yz_project_id", 1L), ("table_name", "vendor"), ("name", "供应商"), ("yz_admin_type_id", 90L)));
        f.Add("config_page", Row(("id", McpTargetPage), ("yz_project_id", 1L), ("config_table_id", McpTargetTable), ("name", "供应商页"), ("yz_admin_type_id", 90L)));
        f.Add("config_column", Row(("id", 91L), ("yz_project_id", 1L), ("config_table_id", McpTargetTable), ("column_name", "name"),
            ("name", "名称"), ("logical_type", "string"), ("column_type", "nvarchar"), ("sort_no", 10)));
        f.Add("config_page_column", Row(("id", 92L), ("yz_project_id", 1L), ("config_column_id", 91L),
            ("config_page_id", McpTargetPage), ("is_in_grid", 1), ("is_in_edit", 1)));
    }
}
