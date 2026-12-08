using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using FreeSql;
using MySqlConnector;
using Metarill.Api.Controllers;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Metarill.Generation;
using Metarill.Runtime.Compatibility;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Metarill.Metadata.Tests;

/// <summary>真实SqlRowStore/观察器/工作台的离线命令回归；内存命令适配器不证明MySQL锁或隔离行为。</summary>
public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>原字段保存保留反查得到的空默认值，只有实际改值或显式清空才移除标志。</summary>
    [Theory]
    [InlineData("", 1)]
    [InlineData(null, 0)]
    [InlineData("内容", 0)]
    public async Task Original_field_update_preserves_or_clears_imported_empty_default(string? value, int expected)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20L);
        column["logical_type"] = "string";
        column["default_value"] = "";
        column["is_empty_string_default"] = 1;
        var patch = new Dictionary<string, object?> { ["default_value"] = value };
        await f.Session.InTransactionAsync(async () =>
        {
            await f.Store.UpdateAsync("config_column", 20L, patch);
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20L, patch));
            return true;
        });
        Assert.Equal(expected, Convert.ToInt32(f.Get("config_column", 20L)["is_empty_string_default"]));
    }

    [Fact]
    public void Fixed_values_overwrite_stale_copy_and_preserve_real_null()
    {
        var values=Row(("config_column_column_name","旧值"),("config_column_sort_no",99));
        ConfigurationMaterializedValues.PageColumn(values,Row(("column_name","actual"),("sort_no",null)));
        Assert.Equal("actual",values["config_column_column_name"]);Assert.Null(values["config_column_sort_no"]);
        ConfigurationMaterializedValues.RequirePageColumn(values,Row(("column_name","actual"),("sort_no",null)));
        values["config_column_sort_no"]="";Assert.Throws<InvalidOperationException>(()=>ConfigurationMaterializedValues.RequirePageColumn(values,Row(("column_name","actual"),("sort_no",null))));
    }

    [Fact]
    public async Task Column_rename_and_null_sort_update_only_active_references_and_tail_failure_rolls_back()
    {
        using var f=new Fixture();f.Add("config_page_column",Row(("id",41L),("yz_project_id",1L),("config_column_id",20L),("config_page_id",30L),("config_column_column_name","软删旧值"),("config_column_sort_no",99),("delete_no",DateTime.UtcNow)));
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"column_name","new_column"},{"sort_no",null}});
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["column_name"]="new_column",["sort_no"]=null}));return true;
        });
        Assert.Equal("new_column",f.Get("config_page_column",40)["config_column_column_name"]);Assert.Null(f.Get("config_page_column",40)["config_column_sort_no"]);Assert.Equal("软删旧值",f.Get("config_page_column",41)["config_column_column_name"]);
        var before=f.Snapshot();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"column_name","rolled_back"}});
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["column_name"]="rolled_back"}));
            return await Task.FromException<bool>(new InvalidOperationException("模拟同事务后续观察器失败"));
        }));Assert.Equal(before,f.Snapshot());Assert.Equal(1,f.Provider.Rollbacks);
    }

    [Fact]
    public async Task Foreign_reference_is_rejected_before_any_reference_lock_or_write()
    {
        using var f=new Fixture();f.Get("config_page_column",40)["yz_project_id"]=2L;
        var before=f.Snapshot();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Session.InTransactionAsync(async()=>
        {await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["column_name"]="source_column"}));return true;}));
        Assert.Equal(before,f.Snapshot());Assert.DoesNotContain(f.Provider.Commands,sql=>sql.Contains("FROM `config_page_column`",StringComparison.Ordinal)&&sql.EndsWith("FOR UPDATE",StringComparison.Ordinal));
    }

    [Fact]
    public async Task Page_column_omission_keeps_history_but_create_rejects_forged_cache_and_wrong_owner()
    {
        using var f=new Fixture();
        await f.Session.InTransactionAsync(async()=>{await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,new(){["name"]="仅名称"}));return true;});
        Assert.Equal("stale_name",f.Get("config_page_column",40)["config_column_column_name"]);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Session.InTransactionAsync(async()=>{await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,new(),true));return true;}));
        f.Get("config_page",30)["config_table_id"]=999L;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Session.InTransactionAsync(async()=>{await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,new()));return true;}));
    }

    [Theory]
    [InlineData("""{"sourceMode":"selfTree","selfTree":{"table":"department","idField":"dept_code","parentField":"parent_code","orderBy":"name sideways"}}""")]
    [InlineData("""{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_code","filterMatchMode":"unknown"}}""")]
    [InlineData("""{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent code"}}""")]
    [InlineData("""{"levels":[{"key":"scope","table":"country"},{"key":"scope","table":"department","parentField":"country_id"}]}""")]
    [InlineData("""{"levels":[{"table":"country"},{"table":"division","parentField":"country_id"}]}""")]
    [InlineData("""{"sourceMode":"selfTree","selfTree":{"table":"department","table":"other","parentField":"parent_code"}}""")]
    [InlineData("""{"sourceMode":1,"selfTree":{"table":"department","parentField":"parent_code"}}""")]
    [InlineData("""{"selfTree":{"table":"department","parentField":"parent_code"}}""")]
    public async Task Page_cascade_invalid_edit_rolls_back_in_original_save_transaction(string detail)
    {
        using var f=new Fixture();
        f.Get("config_column",20)["column_name"]="department_id";
        f.Get("config_column",20)["control_kind"]="CascadeTree";
        f.Get("config_page_column",40)["control_detail"]="旧值";
        var before=f.Snapshot();
        var patch=new Dictionary<string,object?>{{"control_detail",detail}};
        var error=await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_page_column",40,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,patch));
            return true;
        }));
        Assert.StartsWith("CascadeTree ",error.Message);
        Assert.Equal(before,f.Snapshot());
    }

    [Theory]
    [InlineData("""{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_code","idField":"dept_code","filterMatchMode":"exact"}}""")]
    [InlineData("""{"levels":[{"table":"country","orderBy":"name DESC, id"},{"table":"department","parentField":"country_id","orderBy":null}]}""")]
    [InlineData("""{"levels":[{"key":"root","columnPrefix":"parent_department","table":"department"},{"key":"child","table":"department","parentField":"parent_id","orderBy":"`name` DESC, id"}]}""", "int64")]
    [InlineData("""{"sourceMode":null,"selfTree":{"table":"department","parentField":"parent_code"}}""")]
    [InlineData("""{"sourceMode":"legacy","selfTree":{"table":"department","parentField":"parent_code"}}""")]
    [InlineData("""{"sourceMode":"legacy","selfTree":{"table":"department"},"levels":[{"table":"country"},{"table":"department","parentField":"country_id"}]}""")]
    [InlineData(null)]
    [InlineData("")]
    public async Task Page_cascade_valid_edit_keeps_original_payload_and_can_reset_to_inheritance(string? detail, string logicalType="string")
    {
        using var f=new Fixture();
        f.Get("config_column",20)["column_name"]="department_id";
        f.Get("config_column",20)["control_kind"]="CascadeTree";
        f.Get("config_column",20)["logical_type"]=logicalType;
        f.Get("config_page_column",40)["control_detail"]="历史配置照常保留";
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,new(){["name"]="仅改标题"}));
            Assert.Equal("历史配置照常保留",f.Get("config_page_column",40)["control_detail"]);

            var patch=new Dictionary<string,object?>{{"control_detail",detail}};
            Assert.Equal(1,await f.Store.UpdateAsync("config_page_column",40,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,patch));
            return true;
        });
        Assert.Equal(detail,f.Get("config_page_column",40)["control_detail"]);
    }


    [Theory]
    [InlineData("", null, "控件明细不能为空")]
    [InlineData("""{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_code","orderBy":"name sideways"}}""", null, "orderBy")]
    [InlineData("""{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_code"}}""", "int32", "department_name")]
    [InlineData("""{"levels":[{"table":"country","columnPrefix":"yz_project"},{"table":"department","parentField":"country_id"}]}""", null, "yz_project_id")]
    public async Task Table_cascade_edit_rejects_invalid_definitions_and_incompatible_columns(string detail,string? explicitNameType,string message)
    {
        using var f=new Fixture();
        var field=f.Get("config_column",20);
        field["column_name"]="department_id";
        field["column_type"]="bigint";
        field["logical_type"]="int64";
        if(explicitNameType is not null)
            f.Add("config_column",Row(("id",21L),("config_table_id",10L),("yz_project_id",1L),
                ("column_name","department_name"),("logical_type",explicitNameType)));
        var before=f.Snapshot();
        var patch=new Dictionary<string,object?>{{"control_kind","CascadeTree"},{"control_detail",detail}};
        var error=await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",20,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,patch));
            return true;
        }));
        Assert.Contains(message,error.Message);
        Assert.Equal(before,f.Snapshot());
    }

    [Fact]
    public async Task Table_cascade_edit_preserves_text_leaf_selected_in_the_original_type_field()
    {
        using var f=new Fixture();
        var field=f.Get("config_column",20);
        field["column_name"]="department_id";
        field["column_type"]="bigint";
        field["logical_type"]="int64";
        var detail="""{"sourceMode":"selfTree","selfTree":{"table":"department","idField":"department_code","parentField":"parent_code"}}""";
        var patch=new Dictionary<string,object?>{{"control_kind","CascadeTree"},{"control_detail",detail},{"column_type","nvarchar"}};
        await f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",20,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,patch));
            return true;
        });
        var saved=f.Get("config_column",20);
        Assert.Equal("string",saved["logical_type"]);
        Assert.Equal(detail,saved["control_detail"]);
    }

    /// <summary>原功能表的列与页面覆盖可保存 INT 级联，普通实体存储边界保持。</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Int32_cascade_configuration_is_allowed_for_function_parameters(bool function, bool selfTree)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_function_table"] = function ? 1 : 0;
        var field = f.Get("config_column", 20);
        field["column_name"] = "department_id";
        field["column_type"] = function ? "bigint" : "int";
        field["logical_type"] = function ? "int64" : "int32";
        field["is_virtual_column"] = function ? 1 : 0;
        var detail = selfTree
            ? """{"sourceMode":"selfTree","selfTree":{"table":"department","idField":"department_code","parentField":"parent_code"}}"""
            : """{"levels":[{"table":"country","idField":"country_code"},{"table":"department","idField":"department_code","parentField":"country_code"}]}""";
        var fieldPatch = new Dictionary<string, object?> { ["control_kind"] = "CascadeTree", ["control_detail"] = detail };
        if (function) fieldPatch["column_type"] = "int";
        var pagePatch = new Dictionary<string, object?> { ["control_detail"] = detail };
        var before = f.Snapshot();
        if (!function)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Save("config_column", 20, fieldPatch));
            Assert.Equal(before, f.Snapshot());
            // 旧数据中的不支持字段也不能通过页面覆盖作为普通实体的叶子发布。
            field = f.Get("config_column", 20);
            field["control_kind"] = "CascadeTree";
            before = f.Snapshot();
            await Assert.ThrowsAsync<BusinessRuleException>(() => Save("config_page_column", 40, pagePatch));
            Assert.Equal(before, f.Snapshot());
            return;
        }
        await Save("config_column", 20, fieldPatch);
        await Save("config_page_column", 40, pagePatch);
        var api = new McpColumnMutationBusiness(f.Store, f.Authorization, [], [f.Observer]);
        await api.UpdateAsync("20", JsonSerializer.SerializeToElement(new { columnType = "int", controlDetail = detail }),
            null, CancellationToken.None);
        Assert.Equal("int32", f.Get("config_column", 20)["logical_type"]);
        Assert.Equal(detail, f.Get("config_column", 20)["control_detail"]);
        Assert.Equal(detail, f.Get("config_page_column", 40)["control_detail"]);

        Task Save(string table, long id, Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });
    }

    /// <summary>批量预检和实际保存从已锁定的功能表取得参数类型范围。</summary>
    [Fact]
    public async Task Int32_cascade_batch_keeps_the_parameter_type_in_both_original_entrances()
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_function_table"] = 1;
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        const string content = """
            [{"name":"备选部门","columnName":"alternate_department_id","columnType":"int","controlKind":"CascadeTree",
              "controlDetail":{"sourceMode":"selfTree","selfTree":{"table":"department","idField":"department_code","parentField":"parent_code"}}}]
            """;
        var body = JsonSerializer.SerializeToElement(new { config_table_id = "10", content });
        var web = Assert.Single((await workbench.PreviewBatchColumnsAsync(body)).Rows);
        Assert.Empty(web.Errors);
        Assert.Equal("int32", web.LogicalType);
        var mcp = Assert.Single((await workbench.PreviewMcpColumnsAsync("10", content, CancellationToken.None)).Rows);
        Assert.Empty(mcp.Errors);
        Assert.Equal("int32", mcp.LogicalType);
        await workbench.SaveMcpColumnsAsync("10", content, CancellationToken.None);
        var created = Assert.Single(f.Provider.Rows["config_column"], row =>
            SqlRowStore.Text(row, "column_name") == "alternate_department_id");
        Assert.Equal("int32", created["logical_type"]);
    }

    /// <summary>原字段详情保存的整数参数及关联表名能进入生成快照，无需补内部关联 ID。</summary>
    [Fact]
    public async Task Function_parent_parameter_round_trips_the_original_association()
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_function_table"] = 1;
        f.Get("config_column", 20)["column_name"] = "review_country_id";
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", "country"), ("name", "国家")));
        var patch = Row(("column_type", "int"), ("join_table", "country"));
        await f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });

        var row = Assert.Single(await f.Store.ReadAsync("config_column", Row(("id", 20L), ("yz_project_id", 1L))));
        var column = MetadataRepository.DecodeRow<ColumnMetadata>(row);
        Assert.Equal("review_country_id", column.ColumnName);
        Assert.Equal("int32", column.LogicalType);
        Assert.Equal("country", column.Extra["joinTable"].GetString());
        Assert.Empty(column.LinkConfigTableId);
    }

    [Fact]
    public async Task Batch_cascade_previews_same_batch_conflicts_and_saves_text_leaf_with_explicit_name()
    {
        using var f=new Fixture();
        var workbench=new MetadataWorkbenchBusiness(f.Store,f.Authorization,f.Registry,f.Ids,f.Observer);
        const string content="""
            [{"name":"部门","columnName":"department_id","columnType":"nvarchar","columnLength":"50","controlKind":"CascadeTree",
              "controlDetail":{"sourceMode":"selfTree","selfTree":{"table":"department","idField":"department_code","parentField":"parent_code"}}},
             {"name":"部门名称","columnName":"department_name","columnType":"int"}]
            """;
        var invalid=JsonSerializer.SerializeToElement(new { config_table_id="10",content });
        var before=f.Snapshot();
        var preview=await workbench.PreviewBatchColumnsAsync(invalid);
        Assert.False(preview.Valid);
        var error=Assert.Single(preview.Rows[0].Errors);
        Assert.Equal("controlDetail",error.Field);
        Assert.Contains("department_name",error.Message);
        await Assert.ThrowsAsync<BatchColumnValidationException>(()=>workbench.SaveBatchColumnsAsync(invalid));
        Assert.Equal(before,f.Snapshot());

        var valid=JsonSerializer.SerializeToElement(new { config_table_id="10",content=content.Replace("\"columnType\":\"int\"","\"columnType\":\"nvarchar\"",StringComparison.Ordinal) });
        Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
        await workbench.SaveBatchColumnsAsync(valid);
        var saved=Assert.Single(f.Provider.Rows["config_column"],row=>SqlRowStore.Text(row,"column_name")=="department_id");
        Assert.Equal("string",saved["logical_type"]);
        Assert.Single(f.Provider.Rows["config_column"],row=>SqlRowStore.Text(row,"column_name")=="department_name");
    }


    [Fact]
    public async Task Batch_cascade_preserves_two_branches_with_a_shared_ancestor()
    {
        using var f=new Fixture();
        var workbench=new MetadataWorkbenchBusiness(f.Store,f.Authorization,f.Registry,f.Ids,f.Observer);
        const string content="""
            [{"name":"地区","columnName":"region_id","columnType":"bigint","controlKind":"CascadeTree",
              "controlDetail":{"levels":[{"table":"country"},{"table":"region","parentField":"country_id"}]}},
             {"name":"仓库","columnName":"warehouse_id","columnType":"bigint","controlKind":"CascadeTree",
              "controlDetail":{"levels":[{"table":"country"},{"table":"warehouse","parentField":"country_id"}]}},
             {"name":"国家标识","columnName":"country_id","columnType":"bigint","controlKind":""},
             {"name":"国家名称","columnName":"country_name","columnType":"nvarchar"}]
            """;
        var request=JsonSerializer.SerializeToElement(new { config_table_id="10",content });
        var preview=await workbench.PreviewBatchColumnsAsync(request);
        Assert.True(preview.Valid,JsonSerializer.Serialize(preview));
        await workbench.SaveBatchColumnsAsync(request);
        Assert.Single(f.Provider.Rows["config_column"],row=>SqlRowStore.Text(row,"column_name")=="country_id");
        Assert.Equal(2,f.Provider.Rows["config_column"].Count(row=>SqlRowStore.Text(row,"control_kind")=="CascadeTree"));
    }


    [Theory]
    [InlineData("department_name","column_type","date")]
    [InlineData("department_name","control_kind","FileLibrary")]
    [InlineData("department_name","is_virtual_column",1)]
    [InlineData("country_id","is_join_column",1)]
    [InlineData("country_id","control_kind","List")]
    public async Task Editing_an_existing_cascade_auxiliary_column_rejects_changes_that_break_storage(
        string name,string key,object value)
    {
        using var f=new Fixture();
        var foreign=f.Get("config_column",20);
        foreign["column_name"]="department_id";
        foreign["logical_type"]="int64";
        foreign["column_type"]="bigint";
        foreign["control_kind"]="CascadeTree";
        foreign["control_detail"]=name.EndsWith("_id",StringComparison.Ordinal)
            ? """{"levels":[{"table":"country"},{"table":"department","parentField":"country_id"}]}"""
            : """{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_id"}}""";
        f.Add("config_column",Row(("id",21L),("config_table_id",10L),("yz_project_id",1L),("column_name",name),
            ("column_type",name=="country_id"?"bigint":"nvarchar"),("logical_type",name=="country_id"?"int64":"string")));
        var before=f.Snapshot();
        var patch=new Dictionary<string,object?>{{key,value}};
        var failure=await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",21,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",21,patch));
            return true;
        }));
        Assert.Contains(name,failure.Message);
        Assert.Equal(before,f.Snapshot());

        patch=new Dictionary<string,object?>{{"name","更新显示标题"}};
        await f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",21,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",21,patch));
            return true;
        });
        Assert.Equal("更新显示标题",f.Get("config_column",21)["name"]);
    }

    /// <summary>原字段保存补齐已验证的关联ID，页级覆盖仍须指向相同的根字典。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Cascade_root_list_saves_original_mapping_and_rejects_a_different_page_scope(int redundant)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        f.Get("config_table", 10)["is_rongyu"] = redundant;
        var leaf = f.Get("config_column", 20);
        leaf["control_kind"] = "CascadeTree";
        leaf["control_detail"] = RootCascadeDetail;
        var root = f.Get("config_column", 21);
        root["control_kind"] = "";
        root.Remove("control_detail");
        var patch = new Dictionary<string, object?>
        {
            ["control_kind"] = "List", ["control_detail"] = RootListDetail, ["join_table"] = "country"
        };
        await Save("config_column", 21, patch);
        Assert.Equal(11L, f.Get("config_column", 21)["link_config_table_id"]);

        const string order = """{"tableId":" \t ","table":" \r ","nameField":" \n ","orderBy":"name DESC"}""";
        await Save("config_page_column", 41, new() { ["control_detail"] = order });
        Assert.Equal(order, f.Get("config_page_column", 41)["control_detail"]);
        // 表级显示字段填空白时仍用默认 name，页面排序继续独立生效。
        var defaults = """{"tableId":"11","table":"country","nameField":" \t "}""";
        await Save("config_column", 21, new() { ["control_detail"] = defaults });
        Assert.Equal(defaults, f.Get("config_column", 21)["control_detail"]);
        foreach (var incompatible in new[] { """{"whereSql":"status=2"}""", """{"nameField":"id"}""" })
        {
            var before = f.Snapshot();
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                Save("config_page_column", 41, new() { ["control_detail"] = incompatible }));
            Assert.Contains("country_id", failure.Message);
            Assert.Equal(before, f.Snapshot());
        }

        await Save("config_column", 21, new() { ["link_config_page_id"] = 32L });
        const string linkedPageFallback = """{"pageId":" \t ","orderBy":"name DESC"}""";
        await Save("config_page_column", 41, new() { ["control_detail"] = linkedPageFallback });
        Assert.Equal(linkedPageFallback, f.Get("config_page_column", 41)["control_detail"]);
        f.Add("config_page", Row(("id",35L),("yz_project_id",1L),("config_table_id",11L),("name","另一个页面")));
        // 两页都公开同一个名称，单独核对级联拒绝切换已绑定的字典页。
        AddSelectionProjection(f, 77, 35, 62);
        var stored = f.Snapshot();
        var wrongPage = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            Save("config_page_column", 41, new() { ["control_detail"] = """{"pageId":"35"}""" }));
        Assert.Contains("country_id", wrongPage.Message);
        Assert.Equal(stored, f.Snapshot());
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            Save("config_column", 21, new() { ["join_table"] = "department" }));
        Assert.Equal(stored, f.Snapshot());

        Task<bool> Save(string table, long id, Dictionary<string, object?> values) => f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, values));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, values));
            return true;
        });
    }

    /// <summary>原字段保存和页面覆盖共用实际字典，已存联接名称须按本项目上游字段证明。</summary>
    [Theory]
    [InlineData(0,"string",false)]
    [InlineData(1,"decimal",true)]
    [InlineData(0,"string",false,true)]
    [InlineData(1,"decimal",true,true)]
    [InlineData(1,"decimal",true,true,false)]
    [InlineData(0,"string",false,false,true,true)]
    [InlineData(1,"decimal",false,true,true,true)]
    [InlineData(0,"string",false,false,true,true,true)]
    [InlineData(1,"decimal",false,true,true,true,true)]
    [InlineData(0,"string",false,false,true,false,true)]
    [InlineData(1,"decimal",false,true,true,false,true)]
    [InlineData(1,"decimal",false,true,true,true,false,true)]
    [InlineData(0,"decimal",false,true,true,true,true,true)]
    [InlineData(1,"decimal",false,true,true,false,true,true)]
    [InlineData(0,"decimal",false,true,true,true,true,true,true)]
    [InlineData(1,"decimal",false,true,true,false,true,true,true)]
    [InlineData(0,"decimal",false,true,true,false,true,true,false,"int64")]
    [InlineData(1,"decimal",false,true,true,false,true,true,false,"string")]
    public async Task Cascade_list_configuration_resolves_the_stored_label_source(int redundant,string kind,bool viaPage,bool repeatFilter=false,
        bool storedLabel=true,bool global=false,bool derived=false,bool nameFilter=false,bool accountFilter=false,string? projectType=null)
    {
        using var f=new Fixture();
        AddCascadeRootDictionary(f);
        f.Get("config_table",10)["is_rongyu"]=redundant;
        f.Get("config_table",11)["is_rongyu"]=1;
        var leaf=f.Get("config_column",20);
        leaf["control_kind"]="CascadeTree";
        leaf["control_detail"]="""{"levels":[{"table":"country","nameField":"lookup_caption"},{"table":"department","parentField":"country_id"}]}""";
        var list=f.Get("config_column",21);
        list["control_kind"]="";
        list.Remove("control_detail");
        var label=f.Get("config_column",62);
        label["column_name"]="lookup_caption";
        label["logical_type"]=kind;
        if(storedLabel)
        {
            label["is_join_column"]=1;
            label["column_full_name"]="lookup.caption";
        }
        f.Add("config_table",Row(("id",12L),("yz_project_id",1L),("table_name","lookup"),("is_rongyu",0)));
        f.Add("config_page",Row(("id",38L),("yz_project_id",1L),("config_table_id",12L)));
        f.Add("config_column",Row(("id",63L),("yz_project_id",1L),("config_table_id",11L),("column_name","lookup_id"),
            ("logical_type","int64"),("control_kind",viaPage?"SelectPage":"List"),
            ("control_detail",viaPage?"""{"pageId":"38","nameField":"caption"}""":"""{"tableId":"12","nameField":"caption"}""")));
        f.Add("config_column",Row(("id",64L),("yz_project_id",1L),("config_table_id",12L),("column_name","id"),
            ("logical_type","int64"),("is_db_not_null",1)));
        f.Add("config_column",Row(("id",65L),("yz_project_id",1L),("config_table_id",12L),("column_name","caption"),("logical_type",kind)));
        if(global||derived)
        {
            foreach(var (table,page) in new[]{(11L,32L),(12L,38L)})
            {
                if(global)f.Get("config_table",table)["scope_kind"]="global";
                f.Get("config_table",table)["is_rongyu"]=derived&&table==11?0:1;
                f.Get("config_page",page)["yz_admin_type_id"]=90L;
            }
            f.Get("config_column",63)["link_config_table_id"]=12L;
            AddSelectionProjection(f,76,38,65);
            if(!global)
                foreach(var (table,id) in new[]{(11L,68L),(12L,69L)})
                    f.Add("config_column",Row(("id",id),("yz_project_id",1L),("config_table_id",table),
                        ("column_name","yz_project_id"),("logical_type",table==11?projectType??"int64":"int64")));
        }
        var detail="""{"tableId":"11","pageId":"32","nameField":"lookup_caption"}""";
        var conditionField=nameFilter?"lookup_caption":global||derived?"status":"lookup_active";
        if(repeatFilter)
        {
            if(!nameFilter)
            {
                f.Add("config_column",Row(("id",66L),("yz_project_id",1L),("config_table_id",12L),("column_name","active"),("logical_type","int32")));
                var filter=Row(("id",67L),("yz_project_id",1L),("config_table_id",11L),("column_name",conditionField),
                    ("logical_type","int32"));
                if(!global&&!derived)
                {
                    filter["is_join_column"]=1;
                    filter["column_full_name"]="lookup.active";
                }
                f.Add("config_column",filter);
            }
            var account=accountFilter?" AND store_id=@current_store_id":"";
            var project=projectType is not null?" AND yz_project_id=@current_yz_project_id":"";
            if(accountFilter)
                f.Add("config_column",Row(("id",77L),("yz_project_id",1L),("config_table_id",11L),
                    ("column_name","store_id"),("logical_type","int64")));
            f.Get("config_page",32)["where_sql"]=conditionField+"=1"+account+project;
            detail=$$"""{"tableId":"11","pageId":"32","nameField":"lookup_caption","whereSql":"{{conditionField}} = 1{{account}}{{project}}"}""";
        }
        await Save("config_column",21,new() { ["control_kind"]="List",["control_detail"]=detail });
        Assert.Equal(11L,f.Get("config_column",21)["link_config_table_id"]);
        Assert.Equal(detail,f.Get("config_column",21)["control_detail"]);
        var accountOverlay=accountFilter?" AND (`STORE_ID` = @CURRENT_STORE_ID)":"";
        var projectOverlay=projectType is not null?" AND (`YZ_PROJECT_ID` = @CURRENT_YZ_PROJECT_ID)":"";
        var overlay=repeatFilter?$$"""{"orderBy":"lookup_caption DESC","whereSql":"(`{{conditionField.ToUpperInvariant()}}`=1){{accountOverlay}}{{projectOverlay}}"}""":
            """{"orderBy":"lookup_caption DESC"}""";
        await Save("config_page_column",41,new() { ["control_detail"]=overlay });
        Assert.Equal(overlay,f.Get("config_page_column",41)["control_detail"]);
        if(repeatFilter)
        {
            var valid=f.Snapshot();
            await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_page_column",41,
                new() { ["control_detail"]=$$"""{"whereSql":"{{conditionField}}=0"}""" }));
            Assert.Equal(valid,f.Snapshot());
            if(accountFilter)
            {
                foreach(var invalid in new[]{"store_id=@current_dealer_id","store_id=1","store_id>=@current_store_id"})
                {
                    await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_page_column",41,
                        new() { ["control_detail"]=$$"""{"whereSql":"{{invalid}}"}""" }));
                    Assert.Equal(valid,f.Snapshot());
                }
            }
            if(projectType is not null)
            {
                foreach(var invalid in new[]{"yz_project_id=1","yz_project_id=@current_yz_manager_id","yz_project_id<>@current_yz_project_id","lookup_caption=@current_yz_project_id"})
                {
                    await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_page_column",41,
                        new() { ["control_detail"]=$$"""{"whereSql":"{{invalid}}"}""" }));
                    Assert.Equal(valid,f.Snapshot());
                }
            }
        }
        if(global||derived)
        {
            f.Get("config_page",32)["yz_admin_type_id"]=999L;
            var unpublished=f.Snapshot();
            await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_page_column",41,new(){["control_detail"]="{}"}));
            Assert.Equal(unpublished,f.Snapshot());
            f.Get("config_page",32)["yz_admin_type_id"]=90L;
        }

        var terminal=f.Get("config_column",storedLabel?65:66);
        var previousType=terminal["logical_type"];
        terminal["logical_type"]="bool";
        var wrongType=f.Snapshot();
        var error=await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_page_column",41,new() { ["control_detail"]="{}" }));
        Assert.Contains("country_id",error.Message);
        Assert.Equal(wrongType,f.Snapshot());
        f.Get("config_column",storedLabel?65:66)["logical_type"]=previousType;
        f.Get("config_table",12)["yz_project_id"]=2L;
        var foreignProject=f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_page_column",41,new() { ["control_detail"]="{}" }));
        Assert.Equal(foreignProject,f.Snapshot());

        Task<bool> Save(string table,long id,Dictionary<string,object?> values)=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync(table,id,values));
            await f.Observer.BeforeCommitAsync(f.Context(table,id,values));
            return true;
        });
    }

    /// <summary>中间层下拉可复用原字典，字典页必须同时开放名称和级联父键。</summary>
    [Theory]
    [InlineData(0,false)]
    [InlineData(1,false)]
    [InlineData(0,true)]
    [InlineData(1,true)]
    public async Task Cascade_middle_list_saves_only_the_published_dictionary_with_the_parent_key(int redundant,bool int32Parent)
    {
        using var f=new Fixture();
        AddCascadeRootDictionary(f);
        f.Get("config_table",10)["is_rongyu"]=redundant;
        var leaf=f.Get("config_column",20);
        leaf["column_name"]="office_id";
        leaf["control_kind"]="CascadeTree";
        leaf["control_detail"]="""{"levels":[{"table":"country"},{"table":"department","parentField":"country_id"},{"table":"office","parentField":"department_id"}]}""";
        if(int32Parent)
        {
            leaf["control_detail"]="""{"levels":[{"table":"country","idField":"business_key"},{"table":"department","parentField":"country_id"},{"table":"office","parentField":"department_id"}]}""";
            f.Get("config_column",21)["control_kind"]="Text";
            f.Add("config_column", Row(("id",67L),("config_table_id",11L),("yz_project_id",1L),("column_name","business_key"),
                ("logical_type","int64"),("is_db_not_null",1)));
        }
        f.Add("config_column", Row(("id",22L),("config_table_id",10L),("yz_project_id",1L),("column_name","department_id"),
            ("column_type","bigint"),("logical_type","int64")));
        f.Add("config_page_column", Row(("id",42L),("yz_project_id",1L),("config_page_id",30L),("config_column_id",22L)));
        f.Add("config_table", Row(("id",12L),("yz_project_id",1L),("table_name","department")));
        f.Add("config_page", Row(("id",33L),("yz_project_id",1L),("config_table_id",12L),("where_sql","status=1 AND name<>''")));
        f.Add("config_column", Row(("id",63L),("config_table_id",12L),("yz_project_id",1L),("column_name","id"),("logical_type","int64")));
        f.Add("config_column", Row(("id",64L),("config_table_id",12L),("yz_project_id",1L),("column_name","name"),("logical_type","string")));
        f.Add("config_column", Row(("id",65L),("config_table_id",12L),("yz_project_id",1L),("column_name","country_id"),("logical_type",int32Parent?"int32":"int64")));
        f.Add("config_column", Row(("id",66L),("config_table_id",12L),("yz_project_id",1L),("column_name","status"),("logical_type","int32")));
        f.Add("config_page_column", Row(("id",72L),("yz_project_id",1L),("config_page_id",33L),("config_column_id",64L),("is_in_grid",1)));
        f.Add("config_page_column", Row(("id",73L),("yz_project_id",1L),("config_page_id",33L),("config_column_id",65L),("is_in_grid",0)));
        var patch=new Dictionary<string,object?> {["control_kind"]="List",["join_table"]="department",
            ["control_detail"]="""{"tableId":"12","table":"department","nameField":"name","whereSql":"status=1"}"""};

        var before=f.Snapshot();
        var hidden=await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_column",22,patch));
        Assert.Contains("department_id",hidden.Message);
        Assert.Equal(before,f.Snapshot());

        f.Get("config_page_column",73)["is_in_edit"]=1;
        if(int32Parent)
        {
            var wide=f.Snapshot();
            await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_column",22,patch));
            Assert.Equal(wide,f.Snapshot());
            f.Get("config_column",67)["logical_type"]="int32";
        }
        await Save("config_column",22,patch);
        Assert.Equal(12L,f.Get("config_column",22)["link_config_table_id"]);
        const string repeat="""{"whereSql":"(NAME != '') and (`status` = 1)"}""";
        await Save("config_page_column",42,new() {["control_detail"]=repeat});
        Assert.Equal(repeat,f.Get("config_page_column",42)["control_detail"]);
        var good=f.Snapshot();
        foreach(var extra in new[]{"status=2","status=1 AND country_id=1","status=@formParameters.status"})
        {
            var different=JsonSerializer.Serialize(new {whereSql=extra});
            await Assert.ThrowsAsync<BusinessRuleException>(()=>Save("config_page_column",42,
                new() {["control_detail"]=different}));
            Assert.Equal(good,f.Snapshot());
        }

        Task<bool> Save(string table,long id,Dictionary<string,object?> values)=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync(table,id,values));
            await f.Observer.BeforeCommitAsync(f.Context(table,id,values));
            return true;
        });
    }

    /// <summary>已有级联的普通标量输入沿用同一存储位。</summary>
    [Theory]
    [InlineData("Text")]
    [InlineData("TextArea")]
    public async Task Existing_cascade_ancestors_can_use_the_original_text_controls(string kind)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        var leaf = f.Get("config_column", 20);
        leaf["control_kind"] = "CascadeTree";
        leaf["control_detail"] = RootCascadeDetail;
        var patch = new Dictionary<string, object?> { ["control_kind"] = kind, ["control_detail"] = "" };
        await f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 21, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 21, patch));
            return true;
        });
        Assert.Equal(kind, f.Get("config_column", 21)["control_kind"]);
    }

    /// <summary>原字段和页面维护入口保留已索引的 INT 祖先位，缺失节点证明时整笔回滚。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Cross_table_int32_ancestor_is_saved_only_with_the_actual_indexed_key(int redundant)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        f.Get("config_table", 10)["is_rongyu"] = redundant;
        var root = f.Get("config_column", 21);
        root["name"] = "国家业务键";
        root["logical_type"] = "int32";
        root["column_type"] = "int";
        root["control_kind"] = "Text";
        root["control_detail"] = "";
        f.Add("config_column", Row(("id", 67L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "business_key"), ("logical_type", "int32"), ("column_type", "int"), ("is_db_not_null", 1)));
        const string detail = """
            {"levels":[{"table":"country","idField":"business_key"},{"table":"department","parentField":"country_id"}]}
            """;
        var patch = new Dictionary<string, object?> { ["control_kind"] = "CascadeTree", ["control_detail"] = detail };
        var before = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Save("config_column", 20, patch));
        Assert.Equal(before, f.Snapshot());

        f.Add("config_index", Row(("id", 91L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("index_name", "yzp_uk_business_key"), ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 92L), ("yz_project_id", 1L), ("config_index_id", 91L),
            ("config_column_id", 67L), ("sort_no", 10)));
        await Save("config_column", 20, patch);
        await Save("config_page_column", 40, new() { ["control_detail"] = detail });
        var mcp = new McpColumnMutationBusiness(f.Store, f.Authorization, [], [f.Observer]);
        await mcp.UpdateAsync("21", JsonSerializer.SerializeToElement(new { columnType = "int", controlKind = "TextArea" }),
            null, CancellationToken.None);
        Assert.Equal("int32", f.Get("config_column", 21)["logical_type"]);
        Assert.Equal("int", f.Get("config_column", 21)["column_type"]);

        var valid = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Save("config_page_column", 40, new()
            { ["control_detail"] = RootCascadeDetail }));
        Assert.Equal(valid, f.Snapshot());

        Task<bool> Save(string table, long id, Dictionary<string, object?> values) =>
            f.Session.InTransactionAsync(async () =>
            {
                Assert.Equal(1, await f.Store.UpdateAsync(table, id, values));
                await f.Observer.BeforeCommitAsync(f.Context(table, id, values));
                return true;
            });
    }

    /// <summary>先有普通下拉时再保存级联，也要验证同一根字典并在该事务中同步原关联标识。</summary>
    [Fact]
    public async Task Cascade_definition_can_reuse_an_existing_list_with_a_verified_target()
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        await f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_kind"] = "CascadeTree", ["control_detail"] = RootCascadeDetail };
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });
        Assert.Equal(11L, f.Get("config_column", 21)["link_config_table_id"]);
        Assert.Equal("CascadeTree", f.Get("config_column", 20)["control_kind"]);
    }

    /// <summary>批量新增整条定义时，先预检、再按相同规则保存两个原配置字段。</summary>
    [Fact]
    public async Task Batch_cascade_root_list_validates_the_combined_definitions_and_preserves_legacy_table_name()
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        f.Get("config_column", 20)["column_name"] = "source_column";
        f.Get("config_column", 21)["column_name"] = "old_country_id";
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        JsonElement Request(string whereSql) => JsonSerializer.SerializeToElement(new
        {
            config_table_id = "10", content = JsonSerializer.Serialize(new object[]
            {
                new { name = "部门路径", columnName = "department_id", columnType = "bigint", controlKind = "CascadeTree",
                    controlDetail = JsonSerializer.Deserialize<JsonElement>(RootCascadeDetail) },
                new { name = "国家", columnName = "country_id", columnType = "bigint", controlKind = "List",
                    controlDetail = new { tableId = "11", table = "country", nameField = "name", whereSql } }
            })
        });

        var before = f.Snapshot();
        var invalid = Request("status=2");
        Assert.False((await workbench.PreviewBatchColumnsAsync(invalid)).Valid);
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(invalid));
        Assert.Equal(before, f.Snapshot());

        var valid = Request("");
        var preview = await workbench.PreviewBatchColumnsAsync(valid);
        Assert.True(preview.Valid, JsonSerializer.Serialize(preview));
        Assert.Equal(before, f.Snapshot());
        await workbench.SaveBatchColumnsAsync(valid);
        var list = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == "country_id");
        Assert.Equal("country", list["join_table"]);
        Assert.Equal(11L, list["link_config_table_id"]);
        Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == "department_id");
    }

    private const string RootCascadeDetail = """{"levels":[{"table":"country"},{"table":"department","parentField":"country_id"}]}""";
    private const string RootListDetail = """{"tableId":"11","table":"country","nameField":"name","whereSql":"","orderBy":""}""";

    /// <summary>模拟原工作台的已发布字典与来源字段，配置事务只走现有仓储。</summary>
    private static void AddCascadeRootDictionary(Fixture f)
    {
        var leaf = f.Get("config_column", 20);
        leaf["column_name"] = "department_id";
        leaf["logical_type"] = "int64";
        leaf["column_type"] = "bigint";
        f.Add("config_column", Row(("id",21L),("config_table_id",10L),("yz_project_id",1L),("column_name","country_id"),
            ("column_type","bigint"),("logical_type","int64"),("control_kind","List"),("control_detail",RootListDetail)));
        f.Add("config_page_column", Row(("id",41L),("yz_project_id",1L),("config_page_id",30L),("config_column_id",21L)));
        f.Add("config_table", Row(("id",11L),("yz_project_id",1L),("table_name","country")));
        f.Add("config_page", Row(("id",32L),("yz_project_id",1L),("config_table_id",11L)));
        f.Add("config_column", Row(("id",61L),("yz_project_id",1L),("config_table_id",11L),("column_name","id"),
            ("logical_type","int64"),("is_db_not_null",1)));
        f.Add("config_column", Row(("id",62L),("yz_project_id",1L),("config_table_id",11L),("column_name","name"),("logical_type","string")));
        f.Add("config_page_column", Row(("id",71L),("yz_project_id",1L),("config_page_id",32L),("config_column_id",62L),
            ("is_in_grid",1),("is_in_edit",0)));
    }

    [Fact]
    public async Task Batch_auxiliary_column_creation_validates_existing_cascade_ownership()
    {
        using var f=new Fixture();
        var foreign=f.Get("config_column",20);
        foreign["column_name"]="department_id";
        foreign["logical_type"]="int64";
        foreign["column_type"]="bigint";
        foreign["control_kind"]="CascadeTree";
        foreign["control_detail"]="""{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_id"}}""";
        var workbench=new MetadataWorkbenchBusiness(f.Store,f.Authorization,f.Registry,f.Ids,f.Observer);
        JsonElement Request(string type) => JsonSerializer.SerializeToElement(new { config_table_id="10",content=
            JsonSerializer.Serialize(new[]{new{name="部门名称",columnName="department_name",columnType=type}}) });
        var before=f.Snapshot();
        var invalid=Request("date");
        var preview=await workbench.PreviewBatchColumnsAsync(invalid);
        Assert.False(preview.Valid);
        Assert.Contains("department_name",Assert.Single(preview.Rows[0].Errors).Message);
        await Assert.ThrowsAsync<BatchColumnValidationException>(()=>workbench.SaveBatchColumnsAsync(invalid));
        Assert.Equal(before,f.Snapshot());

        var valid=Request("nvarchar");
        Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
        await workbench.SaveBatchColumnsAsync(valid);
        Assert.Single(f.Provider.Rows["config_column"],row=>SqlRowStore.Text(row,"column_name")=="department_name");
    }


    [Theory]
    [InlineData("SelectPage", """{"pageId":"999"}""", "目标页面")]
    [InlineData("MultiSelectPage", """{"pageId":"33"}""", "目标页面")]
    [InlineData("SelectPage", """{"pageId":"34"}""", "目标页面")]
    [InlineData("MultiSelectPage", """{"nameField":"missing"}""", "显示字段")]
    [InlineData("SelectPage", """{"orderBy":"name sideways"}""", "排序")]
    public async Task Page_selection_override_rejects_unusable_target_or_options(string kind,string detail,string message)
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page",32)["type"] = kind == "SelectPage" ? 1 : 2;
        var source=f.Get("config_column",20);
        source["control_kind"]=kind;
        source["control_detail"]="""{"pageId":"32","nameField":"name"}""";
        var before=f.Snapshot();
        var patch=new Dictionary<string,object?>{{"control_detail",detail}};
        var failure=await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_page_column",40,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,patch));
            return true;
        }));
        Assert.Contains(message,failure.Message);
        Assert.Equal(before,f.Snapshot());
    }

    [Theory]
    [InlineData("id")]
    [InlineData("unit_name")]
    public async Task Page_selection_override_keeps_inherited_page_and_supported_display(string nameField)
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var source=f.Get("config_column",20);
        source["control_kind"]="SelectPage";
        source["link_config_page_id"]=32L;
        source["control_detail"]="""{"nameField":"name"}""";
        // 级联派生名称显式加入目标页投影，主键则由生成页隐式返回。
        f.Add("config_column",Row(("id",63L),("yz_project_id",1L),("config_table_id",11L),("column_name","unit_id"),
            ("logical_type","int64"),("control_kind","CascadeTree"),
            ("control_detail","""{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_id"}}""")));
        f.Add("config_column",Row(("id",64L),("yz_project_id",1L),("config_table_id",11L),("column_name","unit_name"),
            ("logical_type","string")));
        AddSelectionProjection(f, 74, 32, 64);
        var detail=JsonSerializer.Serialize(new { pageId=(string?)null,nameField,buttonText="选部门",orderBy="id DESC" });
        var patch=new Dictionary<string,object?>{{"control_detail",detail}};
        await f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_page_column",40,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,patch));
            return true;
        });
        Assert.Equal(detail,f.Get("config_page_column",40)["control_detail"]);
    }

    /// <summary>原配置保存识别整段和字段的空白覆盖，拒绝不能继承的非法配置。</summary>
    [Theory]
    [InlineData("SelectPage", 1, "\u001c\u3000", true)]
    [InlineData("SelectPage", 1, """{"pageId":"\u001c","nameField":"\u001c"}""", true)]
    [InlineData("SelectPage", 1, "\u00a0", false)]
    [InlineData("MultiSelectPage", 2, "\u001c\u3000", true)]
    [InlineData("MultiSelectPage", 2, """{"pageId":"\u001c","nameField":"\u001c"}""", true)]
    [InlineData("MultiSelectPage", 2, "\u00a0", false)]
    public async Task Page_selection_override_preserves_java_blank_inheritance(string kind, int pageType, string detail, bool allowed)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = pageType;
        var source = f.Get("config_column", 20);
        source["control_kind"] = kind;
        const string baseline = """{"pageId":"32","nameField":"name"}""";
        source["control_detail"] = baseline;
        var patch = Row(("control_detail", detail));
        var before = f.Snapshot();

        Task<bool> Save() => f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });
        if (allowed)
        {
            await Save();
            Assert.Equal(detail, f.Get("config_page_column", 40)["control_detail"]);
            Assert.Equal(baseline, source["control_detail"]);
        }
        else
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(Save);
            Assert.Contains("合法的 JSON 对象", error.Message);
            Assert.Equal(before, f.Snapshot());
        }
    }

    [Fact]
    public async Task Table_selection_edit_and_batch_validate_the_same_target_page()
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var source=f.Get("config_column",20);
        source["control_kind"]="MultiSelectPage";
        source["control_detail"]="""{"pageId":"32"}""";
        var before=f.Snapshot();
        var invalidPatch=new Dictionary<string,object?>{{"control_detail","""{"nameField":"name"}"""}};
        await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",20,invalidPatch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,invalidPatch));
            return true;
        }));
        Assert.Equal(before,f.Snapshot());

        var workbench=new MetadataWorkbenchBusiness(f.Store,f.Authorization,f.Registry,f.Ids,f.Observer);
        JsonElement Request(int pageId)=>JsonSerializer.SerializeToElement(new { config_table_id="10",content=
            JsonSerializer.Serialize(new[]{new{name="部门",columnName="department_id",columnType="bigint",
                controlKind="SelectPage",controlDetail=new { pageId,nameField="name" }}}) });
        var invalid=Request(33);
        var preview=await workbench.PreviewBatchColumnsAsync(invalid);
        Assert.False(preview.Valid);
        Assert.Equal("controlDetail",Assert.Single(preview.Rows[0].Errors).Field);
        await Assert.ThrowsAsync<BatchColumnValidationException>(()=>workbench.SaveBatchColumnsAsync(invalid));
        Assert.Equal(before,f.Snapshot());

        var valid=Request(32);
        Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
        await workbench.SaveBatchColumnsAsync(valid);
        Assert.Single(f.Provider.Rows["config_column"],row=>SqlRowStore.Text(row,"column_name")=="department_id");
    }

    /// <summary>目标页的类型须与原候选一致，表字段、页面覆盖及批量工作台均保留原值。</summary>
    [Theory]
    [InlineData("SelectPage", 1, 0)]
    [InlineData("SelectPage", 1, 2)]
    [InlineData("MultiSelectPage", 2, 1)]
    public async Task Selection_configuration_requires_the_candidate_page_type(string kind, int requiredType, int wrongType)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = requiredType;
        f.Add("config_page", Row(("id", 35L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", wrongType)));
        var source = f.Get("config_column", 20);
        var multi = kind == "MultiSelectPage";
        source["control_kind"] = kind;
        source["control_detail"] = """{"pageId":"32"}""";
        source["column_name"] = multi ? "department_ids" : "department_id";
        source["column_type"] = multi ? "nvarchar" : "bigint";
        source["logical_type"] = multi ? "string" : "int64";
        var before = f.Snapshot();
        var message = multi ? "目标页面必须是多选页" : "目标页面必须是单选页";

        foreach (var (table, id) in new (string, long)[] { ("config_column", 20), ("config_page_column", 40) })
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = """{"pageId":"35"}""" };
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => f.Session.InTransactionAsync(async () =>
            {
                Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
                await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
                return true;
            }));
            Assert.Contains(message, error.Message);
            Assert.Equal(before, f.Snapshot());
        }

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var columnName = multi ? "selected_department_ids" : "selected_department_id";
        JsonElement Request(int pageId) => JsonSerializer.SerializeToElement(new
        {
            config_table_id = "10",
            content = JsonSerializer.Serialize(new[] { new
            {
                name = "部门", columnName, columnType = multi ? "nvarchar" : "bigint", columnLength = multi ? "500" : "",
                controlKind = kind, controlDetail = new { pageId, nameField = "name" }
            } })
        });
        var invalid = Request(35);
        var preview = await workbench.PreviewBatchColumnsAsync(invalid);
        Assert.False(preview.Valid);
        var issue = Assert.Single(preview.Rows[0].Errors);
        Assert.Equal("controlDetail", issue.Field);
        Assert.Contains(message, issue.Message);
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(invalid));
        Assert.Equal(before, f.Snapshot());

        var valid = Request(32);
        Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
        await workbench.SaveBatchColumnsAsync(valid);
        Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == columnName);
    }

    /// <summary>单选和多选可以同表换页，跨表覆盖及相互冲突的表声明必须回滚。</summary>
    [Theory]
    [InlineData("SelectPage", 1)]
    [InlineData("MultiSelectPage", 2)]
    public async Task Selection_configuration_keeps_one_target_table(string kind, int pageType)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = pageType;
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "other")));
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", pageType)));
        f.Add("config_page", Row(("id", 37L), ("yz_project_id", 1L), ("config_table_id", 12L), ("type", pageType)));
        f.Add("config_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "name"), ("logical_type", "string")));
        AddSelectionProjection(f, 74, 36, 62);
        AddSelectionProjection(f, 75, 37, 65);
        var source = f.Get("config_column", 20);
        var multi = pageType == 2;
        source["control_kind"] = kind;
        source["column_name"] = multi ? "department_ids" : "department_id";
        source["column_type"] = multi ? "nvarchar" : "bigint";
        source["logical_type"] = multi ? "string" : "int64";
        source["link_config_page_id"] = 32L;
        source["control_detail"] = """{"nameField":"name"}""";

        Task<bool> Save(string table, long id, string key, object value)
        {
            var patch = new Dictionary<string, object?> { [key] = value };
            return f.Session.InTransactionAsync(async () =>
            {
                Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
                await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
                return true;
            });
        }
        var before = f.Snapshot();
        var cross = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            Save("config_page_column", 40, "control_detail", """{"pageId":"37"}"""));
        Assert.Contains("页面覆盖必须沿用原目标表", cross.Message);
        Assert.Equal(before, f.Snapshot());

        foreach (var (key, value) in new (string, object)[]
        {
            ("link_config_table_id", 12L), ("join_table", "other"),
            ("control_detail", """{"tableId":"12","table":"department"}"""),
            ("control_detail", """{"tableId":"11","table":"other"}""")
        })
        {
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("config_column", 20, key, value));
            Assert.Contains("关联表声明不一致", failure.Message);
            Assert.Equal(before, f.Snapshot());
        }
        var overlay = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            Save("config_page_column", 40, "control_detail", """{"pageId":"36","table":"other"}"""));
        Assert.Contains("关联表声明不一致", overlay.Message);
        Assert.Equal(before, f.Snapshot());

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var columnName = multi ? "selected_department_ids" : "selected_department_id";
        JsonElement Request(string joinTable) => JsonSerializer.SerializeToElement(new
        {
            config_table_id = "10",
            content = JsonSerializer.Serialize(new[] { new
            {
                name = "部门", columnName, columnType = multi ? "nvarchar" : "bigint", columnLength = multi ? "500" : "",
                controlKind = kind, joinTable, controlDetail = new { pageId = "36", tableId = 11L, table = "department" }
            } })
        });
        var invalid = Request("other");
        var preview = await workbench.PreviewBatchColumnsAsync(invalid);
        Assert.False(preview.Valid);
        var issue = Assert.Single(preview.Rows[0].Errors);
        Assert.Equal("controlDetail", issue.Field);
        Assert.Contains("关联表声明不一致", issue.Message);
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(invalid));
        Assert.Equal(before, f.Snapshot());

        const string sameTable = """{"pageId":"36","tableId":"11","table":"department"}""";
        await Save("config_page_column", 40, "control_detail", sameTable);
        Assert.Equal(sameTable, f.Get("config_page_column", 40)["control_detail"]);
        var valid = Request("department");
        Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
        await workbench.SaveBatchColumnsAsync(valid);
        var saved = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == columnName);
        Assert.Equal(11L, SqlRowStore.Id(saved, "link_config_table_id"));
    }

    /// <summary>默认目标变更时，锁内复核所有活动页面覆盖，失败保留原字段及整组覆盖。</summary>
    [Theory]
    [InlineData("SelectPage", 1, false)]
    [InlineData("SelectPage", 1, true)]
    [InlineData("MultiSelectPage", 2, false)]
    [InlineData("MultiSelectPage", 2, true)]
    public async Task Selection_source_retarget_keeps_saved_page_overrides(string kind, int pageType, bool legacy)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = pageType;
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "warehouse")));
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", pageType)));
        f.Add("config_page", Row(("id", 37L), ("yz_project_id", 1L), ("config_table_id", 12L), ("type", pageType)));
        f.Add("config_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "name"), ("logical_type", "string")));
        AddSelectionProjection(f, 74, 36, 62);
        AddSelectionProjection(f, 75, 37, 65);
        f.Add("config_page", Row(("id", 38L), ("yz_project_id", 1L), ("config_table_id", 10L), ("yz_admin_type_id", 90L)));
        f.Add("config_page", Row(("id", 39L), ("yz_project_id", 1L), ("config_table_id", 10L), ("yz_admin_type_id", 90L)));
        const string pinned = """{"pageId":"36","buttonText":"选部门"}""";
        const string inherited = """{"nameField":"name","orderBy":"name DESC"}""";
        f.Get("config_page_column", 40)["control_detail"] = pinned;
        f.Add("config_page_column", Row(("id", 41L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 38L), ("control_detail", inherited)));
        f.Add("config_page_column", Row(("id", 42L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 39L), ("control_detail", """{"pageId":"999"}"""), ("delete_no", DateTime.UtcNow)));
        var source = f.Get("config_column", 20);
        source["control_kind"] = kind;
        source["column_name"] = pageType == 2 ? "department_ids" : "department_id";
        source["column_type"] = pageType == 2 ? "nvarchar" : "bigint";
        source["logical_type"] = pageType == 2 ? "string" : "int64";
        source["link_config_page_id"] = legacy ? 32L : null;
        source["control_detail"] = legacy ? """{"nameField":"name"}""" : """{"pageId":"32","nameField":"name"}""";

        Dictionary<string, object?> Target(long pageId) => legacy
            ? new() { ["link_config_page_id"] = pageId }
            : new() { ["control_detail"] = JsonSerializer.Serialize(new { pageId, nameField = "name" }) };
        Task<bool> Save(string table, long id, Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });

        await Save("config_column", 20, Target(36));
        var before = f.Snapshot();
        var badTarget = Target(37);
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("config_column", 20, badTarget));
        Assert.Contains("页面 30", failure.Message);
        Assert.Contains("页面覆盖必须沿用原目标表", failure.Message);
        Assert.Equal(before, f.Snapshot());

        // 清除指定页面覆盖后可改目标；只覆盖名称或排序的页面会继续继承新目标。
        await Save("config_page_column", 40, new() { ["control_detail"] = "" });
        await Save("config_column", 20, badTarget);
        Assert.All(badTarget, pair => Assert.Equal(pair.Value, f.Get("config_column", 20)[pair.Key]));
        Assert.Equal(inherited, f.Get("config_page_column", 41)["control_detail"]);
        Assert.Empty(SqlRowStore.Text(f.Get("config_page_column", 40), "control_detail"));
        Assert.Equal("""{"pageId":"999"}""", f.Get("config_page_column", 42)["control_detail"]);
    }

    /// <summary>字段存在还须在实际目标页可读，否则保存与批量预检一起拒绝。</summary>
    [Theory]
    [InlineData("SelectPage", 1, "absent")]
    [InlineData("SelectPage", 1, "hidden")]
    [InlineData("MultiSelectPage", 2, "deleted")]
    [InlineData("MultiSelectPage", 2, "virtual")]
    [InlineData("SelectPage", 1, "hidden", true)]
    [InlineData("MultiSelectPage", 2, "hidden", true)]
    public async Task Selection_configuration_requires_readable_target_labels(string kind, int pageType, string shape,
        bool legacyDisplayCase = false)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = pageType;
        var column = f.Get("config_column", 20);
        var multi = pageType == 2;
        column["control_kind"] = kind;
        column["column_name"] = multi ? "department_ids" : "department_id";
        column["column_type"] = multi ? "nvarchar" : "bigint";
        column["logical_type"] = multi ? "string" : "int64";
        column["control_detail"] = """{"pageId":"32","nameField":"name"}""";
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "short_name"), ("logical_type", "string"), ("is_virtual_column", shape == "virtual" ? 1 : 0)));
        if (shape != "absent")
        {
            AddSelectionProjection(f, 74, 32, 63);
            var projection = f.Get("config_page_column", 74);
            projection["is_in_grid"] = shape == "hidden" ? 0 : 1;
            // 物理页面开关应覆盖同时存在的旧显示标志。
            projection["is_show"] = 1;
            if (shape == "deleted") projection["delete_no"] = DateTime.UtcNow;
        }
        var requested = legacyDisplayCase ? "SHORT_NAME" : "short_name";
        var detail = JsonSerializer.Serialize(new { pageId = "32", nameField = requested });
        var patch = new Dictionary<string, object?> { ["control_detail"] = detail };
        Task<bool> Save(string table, long id) => f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });
        var before = f.Snapshot();
        const string reason = "目标页面未开放读取显示字段：short_name";
        foreach (var (table, id) in new[] { ("config_column", 20L), ("config_page_column", 40L) })
        {
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(table, id));
            Assert.Contains(reason, failure.Message);
            Assert.Equal(before, f.Snapshot());
        }
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var request = JsonSerializer.SerializeToElement(new
        {
            config_table_id = "10",
            content = JsonSerializer.Serialize(new[] { new
            {
                name = "部门", columnName = multi ? "selected_ids" : "selected_id", columnType = multi ? "nvarchar" : "bigint",
                columnLength = multi ? "500" : "", controlKind = kind, controlDetail = new { pageId = "32", nameField = requested }
            } })
        });
        var invalid = await workbench.PreviewBatchColumnsAsync(request);
        Assert.False(invalid.Valid);
        Assert.Contains(reason, Assert.Single(invalid.Rows[0].Errors).Message);
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(request));
        Assert.Equal(before, f.Snapshot());

        if (shape == "absent") AddSelectionProjection(f, 74, 32, 63);
        var current = f.Get("config_page_column", 74);
        current["delete_no"] = null;
        current["is_in_grid"] = 0;
        current["is_in_edit"] = 1;
        f.Get("config_column", 63)["is_virtual_column"] = 0;
        await Save("config_column", 20);
        await Save("config_page_column", 40);
        Assert.True((await workbench.PreviewBatchColumnsAsync(request)).Valid);
        await workbench.SaveBatchColumnsAsync(request);
        Assert.Equal(detail, f.Get("config_page_column", 40)["control_detail"]);
    }

    /// <summary>活动默认目标和页级覆盖都阻止破坏回执的类型变化，已软删记录及同值保存不受影响。</summary>
    [Theory]
    [InlineData("root", 1)]
    [InlineData("legacy", 2)]
    [InlineData("overlay", 1)]
    [InlineData("overlay", 2)]
    public async Task Selection_target_page_type_change_checks_active_references(string shape, int mode)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = mode;
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", mode)));
        var source = f.Get("config_column", 20);
        source["control_kind"] = mode == 1 ? "SelectPage" : "MultiSelectPage";
        source["control_detail"] = shape switch
        {
            "root" => """{"pageId":"32"}""",
            "legacy" => """{"nameField":"name"}""",
            _ => """{"pageId":"36"}"""
        };
        if (shape == "legacy") source["link_config_page_id"] = 32L;
        var overlay = f.Get("config_page_column", 40);
        if (shape == "overlay") overlay["control_detail"] = """{"pageId":"32"}""";
        var badSource = Row(("id", 21L), ("yz_project_id", 1L), ("config_table_id", 10L), ("column_name", "invalid"),
            ("control_kind", source["control_kind"]), ("control_detail", "旧非JSON明细"));
        f.Add("config_column", badSource);

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var publishedPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6191173858623488").Id;
        var actor = f.Authorization.RequireAdministrator();
        Task<bool> Save(int targetMode, bool submitted = true) => f.Session.InTransactionAsync(async () =>
        {
            var current = f.Get("config_page", 32)["type"];
            await guard.BeforeWriteAsync(new(publishedPage, "config_page", RecordMutationOperation.Update, 32, actor,
                new Dictionary<string, object?> { ["type"] = current }, new Dictionary<string, object?> { ["type"] = targetMode },
                submitted ? new HashSet<string> { "type" } : new HashSet<string> { "name" }, f.Session.CurrentTransaction!));
            var patch = submitted ? new Dictionary<string, object?> { ["type"] = targetMode } : new() { ["name"] = "仍可编辑" };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", 32, patch));
            return true;
        });

        await Save(mode);
        await Save(mode, submitted: false);
        Assert.DoesNotContain(f.Provider.Reads, item => item.Sql.Contains("config_column", StringComparison.Ordinal));
        var before = f.Snapshot();
        var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(0));
        Assert.Contains(shape == "overlay" ? "页面 30 的字段覆盖" : "字段 source_column", rejected.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.All(f.Provider.Reads, read =>
        {
            Assert.NotNull(read.Transaction);
            Assert.EndsWith(" FOR UPDATE", read.Sql);
        });

        (shape == "overlay" ? f.Get("config_page_column", 40) : f.Get("config_column", 20))["delete_no"] = DateTime.UtcNow;
        await Save(0);
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page", 32), "type"));
    }

    /// <summary>目标页或表软删前检查活动选择引用，失败回滚主记录和已有关联配置。</summary>
    [Theory]
    [InlineData("config_page", "root", "SelectPage")]
    [InlineData("config_page", "localRoot", "MultiSelectPage")]
    [InlineData("config_page", "legacy", "MultiSelectPage")]
    [InlineData("config_page", "overlay", "SelectPage")]
    [InlineData("config_table", "root", "MultiSelectPage")]
    [InlineData("config_table", "legacy", "SelectPage")]
    [InlineData("config_table", "overlay", "MultiSelectPage")]
    public async Task Selection_target_deletion_rolls_back_while_a_reference_remains(string targetTable, string shape, string kind)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = kind == "SelectPage" ? 1 : 2;
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", f.Get("config_page", 32)["type"])));
        var column = f.Get("config_column", 20);
        column["control_kind"] = kind;
        column["control_detail"] = shape switch
        {
            "root" or "localRoot" => """{"pageId":32}""",
            "legacy" => """{"nameField":"name"}""",
            "overlay" when targetTable == "config_table" => """{"nameField":"name"}""",
            _ => """{"pageId":"36"}"""
        };
        if (shape == "localRoot")
        {
            column["config_table_id"] = 11L;
            f.Get("config_page_column", 40)["config_page_id"] = 32L;
        }
        if (shape == "legacy") column["link_config_page_id"] = 32L;
        if (shape == "overlay") f.Get("config_page_column", 40)["control_detail"] = """{"pageId":"32"}""";
        f.Add("config_button", Row(("id", 76L), ("yz_project_id", 1L), ("config_page_id", 32L)));
        var targetId = targetTable == "config_table" ? 11L : 32L;
        Task<bool> Delete() => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow };
            Assert.Equal(1, await f.Store.UpdateAsync(targetTable, targetId, patch));
            await f.Observer.BeforeCommitAsync(f.Context(targetTable, targetId, patch) with { IsDelete = true });
            return true;
        });

        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(Delete);
        Assert.Contains(shape == "overlay" ? "页面 30 的字段覆盖" : "字段 source_column", failure.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("UPDATE") && sql.Contains("config_button", StringComparison.Ordinal));
        // 解除活动引用后再走同一删除入口。
        if (shape == "overlay")
            f.Get("config_page_column", 40)["control_detail"] = "";
        else
            f.Get("config_column", 20)["delete_no"] = DateTime.UtcNow;
        await Delete();
        Assert.NotNull(f.Get(targetTable, targetId)["delete_no"]);
        Assert.NotNull(f.Get("config_page", 32)["delete_no"]);
        Assert.NotNull(f.Get("config_page_column", 70)["delete_no"]);
        Assert.NotNull(f.Get("config_button", 76)["delete_no"]);
    }

    /// <summary>下拉引用在正常软删前拦截，清理后原删除流程仍可提交。</summary>
    [Theory]
    [InlineData(false, "page")]
    [InlineData(false, "linked")]
    [InlineData(false, "overlay")]
    [InlineData(true, "page")]
    [InlineData(true, "table")]
    [InlineData(true, "legacy")]
    [InlineData(true, "overlay")]
    public async Task List_target_deletion_protects_remaining_references(bool entireTable, string binding)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        // 业务字典页也是有效下拉目标，不依赖单选页类型。
        f.Get("config_page", 32)["type"] = 0;
        f.Add("config_button", Row(("id", 76L), ("yz_project_id", 1L), ("config_page_id", 32L)));
        var column = f.Get("config_column", 20);
        column["control_kind"] = "List";
        column["control_detail"] = binding switch
        {
            "page" => """{"pageId":"32"}""",
            "table" => """{"tableId":"11"}""",
            "linked" => """{"table":"department"}""",
            "overlay" when !entireTable => """{"tableId":"11"}""",
            "legacy" => "{}",
            _ => """{"tableId":"10"}"""
        };
        if (binding == "linked") column["link_config_page_id"] = 32L;
        if (binding == "legacy") column["column_name"] = "department_id";
        if (binding == "overlay") f.Get("config_page_column", 40)["control_detail"] = """{"pageId":"32","tableId":"11"}""";
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => DeleteConfigurationTargetAsync(f, entireTable));
        Assert.Contains(entireTable ? "下拉目标数据表" : "下拉目标页面", failure.Message);
        Assert.Contains(binding == "overlay" ? "页面 30 的字段覆盖" : "字段", failure.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));

        if (binding == "overlay")
            f.Get("config_page_column", 40)["control_detail"] = "";
        else
            f.Get("config_column", 20)["delete_no"] = DateTime.UtcNow;
        await DeleteConfigurationTargetAsync(f, entireTable);
        Assert.NotNull(f.Get("config_page", 32)["delete_no"]);
        Assert.NotNull(f.Get("config_page_column", 70)["delete_no"]);
        Assert.NotNull(f.Get("config_button", 76)["delete_no"]);
        Assert.Equal(entireTable, f.Get("config_table", 11).GetValueOrDefault("delete_no") is not null);
    }

    /// <summary>与目标一起删除的本表字段或本页覆盖不会拦阻原清理。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_target_deletion_ignores_references_removed_in_same_operation(bool entireTable)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var column = f.Get("config_column", 20);
        column["control_kind"] = "List";
        column["config_table_id"] = 11L;
        column["control_detail"] = entireTable ? """{"tableId":"11","pageId":"32"}""" : """{"tableId":"11"}""";
        var field = f.Get("config_page_column", 40);
        field["config_page_id"] = 32L;
        field["control_detail"] = """{"pageId":"32"}""";
        await DeleteConfigurationTargetAsync(f, entireTable);
        Assert.NotNull(f.Get("config_page_column", 40)["delete_no"]);
        Assert.Equal(entireTable, f.Get("config_column", 20).GetValueOrDefault("delete_no") is not null);
    }

    /// <summary>外部复选配置仍依赖目标时拒绝删除，独立目标页和随同删除的覆盖按实际范围处理。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Checkbox_target_deletion_protects_active_references(bool entireTable, bool overlay)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var source = f.Get("config_column", 20);
        source["column_name"] = "department_ids";
        source["control_kind"] = "MultiCheckBoxDatabase";
        source["control_detail"] = overlay ? """{"tableId":"11"}""" :
            entireTable ? "department" : """{"pageId":"32"}""";
        if (overlay)
            f.Get("config_page_column", 40)["control_detail"] = """{"tableId":"11","pageId":"32"}""";
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => DeleteConfigurationTargetAsync(f, entireTable));
        Assert.Contains(entireTable ? "数据库复选目标表" : "数据库复选目标页", error.Message);
        Assert.Equal(before, f.Snapshot());

        if (overlay && !entireTable) f.Get("config_page_column", 40)["control_detail"] = "";
        else f.Get("config_column", 20)["delete_no"] = DateTime.UtcNow;
        await DeleteConfigurationTargetAsync(f, entireTable);
        Assert.NotNull(f.Get("config_page", 32)["delete_no"]);
    }

    /// <summary>删除目标页时，只保护删除后仍会存在的页面覆盖。</summary>
    [Fact]
    public async Task Checkbox_target_deletion_ignores_the_deleted_pages_own_override()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var source = f.Get("config_column", 20);
        source["config_table_id"] = 11L;
        source["column_name"] = "department_ids";
        source["control_kind"] = "MultiCheckBoxDatabase";
        source["control_detail"] = "department";
        var field = f.Get("config_page_column", 40);
        field["config_page_id"] = 32L;
        field["control_detail"] = """{"pageId":"32"}""";
        await DeleteConfigurationTargetAsync(f, false);
        Assert.NotNull(f.Get("config_page_column", 40)["delete_no"]);
    }

    /// <summary>执行生成删除使用的写前守卫及写后清理，并复用同一事务。</summary>
    private static Task<bool> DeleteConfigurationTargetAsync(Fixture f, bool entireTable)
    {
        var (table, tableId, id) = entireTable ? ("config_table", "6191080026669056", 11L) : ("config_page", "6191173858623488", 32L);
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var page = f.Registry.Platform.ConfigPages.First(candidate => candidate.ConfigTableId == tableId).Id;
        var actor = f.Authorization.RequireAdministrator();
        return f.Session.InTransactionAsync(async () =>
        {
            var values = f.Get(table, id);
            await guard.BeforeWriteAsync(new(page, table, RecordMutationOperation.Delete, id, actor, values, values,
                new HashSet<string>(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            var patch = new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow };
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch) with { IsDelete = true });
            return true;
        });
    }

    /// <summary>删除所属页面或表时，随本次删除消失的本地引用不会拦阻清理。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selection_target_deletion_allows_references_that_are_removed_with_the_owner(bool entireTable)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", 1)));
        var column = f.Get("config_column", 20);
        column["config_table_id"] = 11L;
        column["control_kind"] = "SelectPage";
        column["control_detail"] = entireTable ? """{"pageId":"32"}""" : """{"pageId":"36"}""";
        var field = f.Get("config_page_column", 40);
        field["config_page_id"] = 32L;
        field["control_detail"] = """{"pageId":"32"}""";
        var (table, id) = entireTable ? ("config_table", 11L) : ("config_page", 32L);
        await f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow };
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch) with { IsDelete = true });
            return true;
        });
        Assert.NotNull(f.Get("config_page_column", 40)["delete_no"]);
        Assert.Equal(entireTable, f.Get("config_column", 20).GetValueOrDefault("delete_no") is not null);
    }

    /// <summary>普通保存、删除和批量工作台共用实际目标页显示字段的引用边界。</summary>
    [Theory]
    [InlineData("SelectPage", 1, false, false)]
    [InlineData("MultiSelectPage", 2, true, false)]
    [InlineData("List", 0, false, false)]
    [InlineData("List", 0, true, false)]
    [InlineData("List", 0, false, true)]
    [InlineData("SelectPage", 1, false, false, true)]
    [InlineData("SelectPage", 1, true, false, true)]
    [InlineData("MultiSelectPage", 2, true, false, true)]
    public async Task Selection_display_projection_cannot_be_removed_while_referenced(string kind, int mode, bool overlay, bool linkedPage,
        bool legacyDisplayCase = false)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = mode;
        var column = f.Get("config_column", 20);
        column["control_kind"] = kind;
        var nameField = legacyDisplayCase ? "NAME" : "name";
        column["control_detail"] = overlay ? """{"pageId":"32","nameField":"id"}"""
            : JsonSerializer.Serialize(new { pageId = "32", nameField });
        if (overlay) f.Get("config_page_column", 40)["control_detail"] = JsonSerializer.Serialize(new { nameField });
        if (linkedPage)
        {
            column["control_detail"] = """{"tableId":"11"}""";
            column["link_config_page_id"] = 32L;
        }
        AddSelectionProjection(f, 76, 32, 61);
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", mode)));
        AddSelectionProjection(f, 77, 36, 62);
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var configPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6218035521716224").Id;
        var actor = f.Authorization.RequireAdministrator();
        Task<bool> Save(RecordMutationOperation operation, long id, int grid, int edit, long? moveToColumn = null) => f.Session.InTransactionAsync(async () =>
        {
            var previous = f.Get("config_page_column", id);
            var patch = operation == RecordMutationOperation.Delete
                ? new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow }
                : new() { ["is_in_grid"] = grid, ["is_in_edit"] = edit };
            if (moveToColumn is not null) patch["config_column_id"] = moveToColumn;
            var next = new Dictionary<string, object?>(previous);
            foreach (var field in patch) next[field.Key] = field.Value;
            await guard.BeforeWriteAsync(new(configPage, "config_page_column", operation, id, actor,
                previous, next, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", id, patch));
            return true;
        });

        await Save(RecordMutationOperation.Update, 70, 0, 1);
        await Save(RecordMutationOperation.Delete, 76, 0, 0);
        await Save(RecordMutationOperation.Update, 77, 0, 0);
        var before = f.Snapshot();
        foreach (var operation in new[] { RecordMutationOperation.Update, RecordMutationOperation.Delete })
        {
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(operation, 70, 0, 0));
            Assert.Contains("显示字段 name", failure.Message);
            Assert.Contains(overlay ? "页面 30 的字段覆盖" : "字段 source_column", failure.Message);
            Assert.Equal(before, f.Snapshot());
        }
        Assert.Contains("显示字段 name", (await Assert.ThrowsAsync<BusinessRuleException>(() =>
            Save(RecordMutationOperation.Update, 70, 1, 0, moveToColumn: 61L))).Message);
        Assert.Equal(before, f.Snapshot());
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("32");
        var patch = JsonSerializer.SerializeToElement(new[] { new { id = "70", isInEdit = 0 } });
        var bulkFailure = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(patch, fields.Revision));
        Assert.Contains("显示字段 name", bulkFailure.Message);
        Assert.Equal(before, f.Snapshot());

        if (overlay) f.Get("config_page_column", 40)["control_detail"] = "";
        else f.Get("config_column", 20)["control_detail"] = """{"pageId":"32","nameField":"id"}""";
        await workbench.SavePageFieldsAsync(patch, fields.Revision);
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 70), "is_in_edit"));
        await Save(RecordMutationOperation.Delete, 70, 0, 0);
        Assert.NotNull(f.Get("config_page_column", 70)["delete_no"]);
    }

    /// <summary>表字段改名、改归属、虚拟化和删除都要保护已发布的选择页回执。</summary>
    [Theory]
    [InlineData("default", 1)]
    [InlineData("override", 2)]
    [InlineData("primary", 1)]
    public async Task Selection_display_column_changes_guard_active_receipt_fields(string shape, int mode)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = mode;
        var source = f.Get("config_column", 20);
        source["control_kind"] = mode == 1 ? "SelectPage" : "MultiSelectPage";
        source["control_detail"] = shape == "override" ? """{"pageId":"32","nameField":"id"}""" : """{"pageId":"32"}""";
        if (shape == "override")
            f.Get("config_page_column", 40)["control_detail"] = """{"nameField":"name"}""";
        var columnId = shape == "primary" ? 61L : 62L;
        f.Get("config_column", columnId)["is_virtual_column"] = 0;
        f.Get("config_column", columnId)["control_kind"] = "Text";
        f.Get("config_column", columnId)["is_join_column"] = 0;
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var configPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6217714881724416").Id;
        var actor = f.Authorization.RequireAdministrator();
        Task<bool> Write(RecordMutationOperation operation, Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
        {
            var oldValues = f.Get("config_column", columnId);
            var newValues = new Dictionary<string, object?>(oldValues);
            foreach (var field in patch) newValues[field.Key] = field.Value;
            await guard.BeforeWriteAsync(new(configPage, "config_column", operation, columnId, actor,
                oldValues, newValues, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", columnId, patch));
            if (operation == RecordMutationOperation.Delete)
                await f.Observer.BeforeCommitAsync(f.Context("config_column", columnId, patch) with { IsDelete = true });
            return true;
        });
        await Write(RecordMutationOperation.Update, new() { ["name"] = "新的字段标题" });
        await Write(RecordMutationOperation.Update, new() { ["column_name"] = shape == "primary" ? "id" : "name" });
        var before = f.Snapshot();
        foreach (var patch in new Dictionary<string, object?>[]
        {
            new() { ["column_name"] = "display_alias" },
            new() { ["is_virtual_column"] = 1 },
            new() { ["config_table_id"] = 10L }
        })
        {
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Write(RecordMutationOperation.Update, patch));
            Assert.Contains(shape == "override" ? "页面 30 的字段覆盖" : "字段 source_column", failure.Message);
            Assert.Contains(shape == "primary" ? "使用该选择页" : "显示字段 name", failure.Message);
            Assert.Equal(before, f.Snapshot());
        }
        var deletion = new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow };
        await Assert.ThrowsAsync<BusinessRuleException>(() => Write(RecordMutationOperation.Delete, deletion));
        Assert.Equal(before, f.Snapshot());

        // 解除引用后走同一删除入口。主键场景不需要显式页面字段映射。
        if (shape == "override") f.Get("config_page_column", 40)["control_detail"] = "";
        else f.Get("config_column", 20)["control_kind"] = "Text";
        await Write(RecordMutationOperation.Delete, deletion);
        Assert.NotNull(f.Get("config_column", columnId)["delete_no"]);
        if (shape != "primary") Assert.NotNull(f.Get("config_page_column", 70)["delete_no"]);
    }

    /// <summary>验证表字段改作纯布局时，单选默认名称和多选页级覆盖均受保护。</summary>
    [Theory]
    [InlineData(1, "Title", false, 0, true)]
    [InlineData(2, "Tab", false, 0, true)]
    [InlineData(2, "Tab", true, 0, true)]
    [InlineData(1, "Title", false, 1, false)]
    public async Task Selection_display_layout_conversion_respects_active_references_and_storage(int mode, string layout,
        bool removeJoin, int redundant, bool rejected)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 11)["is_rongyu"] = redundant;
        f.Get("config_page", 32)["type"] = mode;
        var source = f.Get("config_column", 20);
        source["control_kind"] = mode == 1 ? "SelectPage" : "MultiSelectPage";
        source["control_detail"] = mode == 1 ? """{"pageId":"32"}""" : """{"pageId":"32","nameField":"id"}""";
        if (mode == 2) f.Get("config_page_column", 40)["control_detail"] = """{"nameField":"name"}""";
        var display = f.Get("config_column", 62);
        display["control_kind"] = removeJoin ? layout : "Text";
        display["is_join_column"] = removeJoin ? 1 : 0;
        display["is_virtual_column"] = 0;
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416").Id;
        var actor = f.Authorization.RequireAdministrator();
        var patch = removeJoin ? new Dictionary<string, object?> { ["is_join_column"] = 0 }
            : new Dictionary<string, object?> { ["control_kind"] = layout };
        Task<bool> Save() => f.Session.InTransactionAsync(async () =>
        {
            var original = f.Get("config_column", 62);
            var current = new Dictionary<string, object?>(original);
            foreach (var field in patch) current[field.Key] = field.Value;
            await guard.BeforeWriteAsync(new(page, "config_column", RecordMutationOperation.Update, 62, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 62, patch));
            return true;
        });
        if (rejected)
        {
            var before = f.Snapshot();
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(Save);
            Assert.Contains(mode == 1 ? "字段 source_column" : "页面 30 的字段覆盖", failure.Message);
            Assert.Contains("显示字段 name", failure.Message);
            Assert.Equal(before, f.Snapshot());
            if (mode == 1) f.Get("config_column", 20)["control_detail"] = """{"pageId":"32","nameField":"id"}""";
            else f.Get("config_page_column", 40)["control_detail"] = "";
        }
        await Save();
        Assert.Equal(layout, SqlRowStore.Text(f.Get("config_column", 62), "control_kind"));
        Assert.Equal(0L, SqlRowStore.Id(f.Get("config_column", 62), "is_join_column"));
    }

    /// <summary>同项目目标、跨项目目标及软删目标分别保留独立记录，测试只使用本机内存事务。</summary>
    private static void AddSelectionTargets(Fixture fixture, bool includeCrossProjectPage = true)
    {
        fixture.Add("config_table",Row(("id",11L),("yz_project_id",1L),("table_name","department")));
        fixture.Add("config_page",Row(("id",32L),("yz_project_id",1L),("config_table_id",11L),("type",1)));
        if (includeCrossProjectPage)
            fixture.Add("config_page",Row(("id",33L),("yz_project_id",2L),("config_table_id",11L)));
        fixture.Add("config_page",Row(("id",34L),("yz_project_id",1L),("config_table_id",11L),("delete_no",DateTime.UtcNow)));
        fixture.Add("config_column",Row(("id",61L),("yz_project_id",1L),("config_table_id",11L),("column_name","id"),("logical_type","int64")));
        fixture.Add("config_column",Row(("id",62L),("yz_project_id",1L),("config_table_id",11L),("column_name","name"),("logical_type","string")));
        AddSelectionProjection(fixture, 70, 32, 62);
    }

    /// <summary>按原物理可见标志为合成字典登记实际页面回执字段。</summary>
    private static void AddSelectionProjection(Fixture fixture, long id, long pageId, long columnId) =>
        fixture.Add("config_page_column", Row(("id", id), ("yz_project_id", 1L), ("config_page_id", pageId),
            ("config_column_id", columnId), ("is_in_grid", 1), ("is_in_edit", 0)));


    [Theory]
    [InlineData("""{"tableId":"999"}""","目标数据表")]
    [InlineData("""{"table":"other"}""","目标数据表")]
    [InlineData("""{"pageId":"34"}""","目标页面")]
    [InlineData("""{"nameField":"missing"}""","显示字段")]
    [InlineData("""{"nameField":"virtual_label"}""","显示字段")]
    [InlineData("""{"nameField":"layout_label"}""","显示字段")]
    [InlineData("""{"orderBy":"name sideways"}""","排序")]
    [InlineData("""{"orderBy":"id ASC, `missing` DESC"}""","排序字段")]
    public async Task Page_list_override_rejects_invalid_destination_and_preserves_saved_value(string detail,string reason)
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 11)["is_rongyu"] = 0;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "virtual_label"), ("logical_type", "string"), ("is_virtual_column", 1)));
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "layout_label"), ("logical_type", "string"), ("control_kind", "Tab")));
        var source=f.Get("config_column",20);
        source["control_kind"]="List";
        source["control_detail"]="""{"tableId":"11","table":"department","nameField":"name"}""";
        var patch=new Dictionary<string,object?>{{"control_detail",detail}};
        var before=f.Snapshot();
        var error=await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_page_column",40,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,patch));
            return true;
        }));
        Assert.Contains(reason,error.Message);
        Assert.Equal(before,f.Snapshot());
    }

    [Theory]
    [InlineData("""{"table":"department","nameField":"name","orderBy":"name DESC"}""",null)]
    [InlineData("""{"nameField":"name"}""",32L)]
    public async Task Page_list_override_keeps_id_display_and_explicit_empty_options(string definition,long? linkedPage)
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var source=f.Get("config_column",20);
        source["control_kind"]="List";
        source["control_detail"]=definition;
        source["link_config_page_id"]=linkedPage;
        const string detail="""{"nameField":"id","whereSql":"","orderBy":""}""";
        var patch=new Dictionary<string,object?>{{"control_detail",detail}};
        await f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_page_column",40,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,patch));
            return true;
        });
        Assert.Equal(detail,SqlRowStore.Text(f.Get("config_page_column",40),"control_detail"));
        Assert.Equal(definition,SqlRowStore.Text(source,"control_detail"));
    }


    /// <summary>原下拉的标准主键别名贯通字段、页面覆盖、批量工作台和跨表辅助字段。</summary>
    [Theory]
    [InlineData("table", "ID")]
    [InlineData("overlay", " \tID\r ")]
    [InlineData("batch", " \tID\r ")]
    [InlineData("cascade", " \tID\r ")]
    public async Task List_configuration_saves_legacy_primary_name(string entry, string legacyId)
    {
        using var f = new Fixture();
        if (entry == "cascade") AddCascadeRootDictionary(f);
        else AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = 0;
        if (entry == "batch")
        {
            var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
            var request = JsonSerializer.SerializeToElement(new { config_table_id = "10", content =
                JsonSerializer.Serialize(new[] { new { name = "部门", columnName = "department_id", columnType = "bigint",
                    controlKind = "List", controlDetail = new { pageId = "32", nameField = legacyId } } }) });
            var preview = await workbench.PreviewBatchColumnsAsync(request);
            Assert.True(preview.Valid, string.Join("、", preview.Rows.SelectMany(row => row.Errors).Select(error => error.Message)));
            await workbench.SaveBatchColumnsAsync(request);
            var stored = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == "department_id");
            using var decoded = JsonDocument.Parse(SqlRowStore.Text(stored, "control_detail"));
            Assert.Equal("id", decoded.RootElement.GetProperty("nameField").GetString());
            Assert.Equal("11", decoded.RootElement.GetProperty("tableId").GetString());
            return;
        }

        var source = f.Get("config_column", entry == "cascade" ? 21L : 20L);
        var patch = new Dictionary<string, object?>();
        string detail;
        if (entry == "cascade")
        {
            var leaf = f.Get("config_column", 20);
            leaf["control_kind"] = "CascadeTree";
            leaf["control_detail"] = """{"levels":[{"table":"country","nameField":"id"},{"table":"department","parentField":"country_id"}]}""";
            source["control_kind"] = "";
            source.Remove("control_detail");
            patch["control_kind"] = "List";
            patch["join_table"] = "country";
            detail = JsonSerializer.Serialize(new { tableId = "11", table = "country", pageId = "32", nameField = legacyId });
        }
        else
        {
            source["control_kind"] = "List";
            source["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name"}""";
            detail = entry == "overlay" ? JsonSerializer.Serialize(new { nameField = legacyId }) :
                JsonSerializer.Serialize(new { tableId = "11", pageId = "32", nameField = legacyId });
        }
        patch["control_detail"] = detail;
        var (table, id) = entry switch
        {
            "cascade" => ("config_column", 21L),
            "overlay" => ("config_page_column", 40L),
            _ => ("config_column", 20L)
        };
        await f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });
        Assert.Equal(detail, SqlRowStore.Text(f.Get(table, id), "control_detail"));
        if (entry == "cascade") Assert.Equal(11L, f.Get(table, id)["link_config_table_id"]);
    }


    /// <summary>页面辅助字段只绑定实际字典的物理单值，并保护仍在使用的字段名。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_option_detail_validates_and_preserves_a_published_auxiliary_field(bool global)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        if (global) f.Get("config_table", 11)["scope_kind"] = "global";
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = """{"tableId":"11","nameField":"name"}""";
        source["link_config_table_id"] = 11L;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "department_code"), ("column_type", "nvarchar"), ("logical_type", "string"),
            ("is_virtual_column", 0), ("is_join_column", 0), ("control_kind", "")));
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "password"), ("column_type", "nvarchar"), ("logical_type", "string")));
        f.Add("config_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "virtual_label"), ("column_type", "nvarchar"), ("logical_type", "string"), ("is_virtual_column", 1)));

        var before = f.Snapshot();
        foreach (var detail in new[]
        {
            """{"optionDetailField":"missing"}""", """{"optionDetailField":"password"}""",
            """{"optionDetailField":"virtual_label"}""", """{"optionDetailField":63}""",
            """{"optionDetailField":"department_code DESC"}"""
        })
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(detail));
            Assert.Contains("下拉辅助字段", error.Message);
            Assert.Equal(before, f.Snapshot());
        }

        const string valid = """{"optionDetailField":"department_code"}""";
        await Save(valid);
        Assert.Equal(valid, f.Get("config_page_column", 40)["control_detail"]);
        var configured = f.Snapshot();
        var rename = await Assert.ThrowsAsync<BusinessRuleException>(() => Rename());
        Assert.Contains("下拉辅助展示字段 department_code", rename.Message);
        Assert.Equal(configured, f.Snapshot());

        await Save("""{"optionDetailField":""}""");
        await Rename();
        Assert.Equal("new_code", f.Get("config_column", 63)["column_name"]);

        Task<bool> Save(string detail) => f.Session.InTransactionAsync(async () =>
        {
            var values = new Dictionary<string, object?> { ["control_detail"] = detail };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, values));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, values));
            return true;
        });
        Task Rename() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416", 63,
            RecordMutationOperation.Update, new() { ["column_name"] = "new_code" });
    }

    /// <summary>页面的清空只取消本页继承，仍使用辅助列的表字段继续保护该列。</summary>
    [Fact]
    public async Task List_option_detail_validates_and_preserves_the_column_default()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["link_config_table_id"] = 11L;
        const string baseline = """{"tableId":"11","nameField":"name"}""";
        source["control_detail"] = baseline;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "department_code"), ("column_type", "nvarchar"), ("logical_type", "string"),
            ("is_virtual_column", 0), ("is_join_column", 0), ("control_kind", "")));

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            SaveDefault("""{"tableId":"11","optionDetailField":"missing"}"""));
        Assert.Contains("下拉辅助字段", error.Message);
        Assert.Equal(before, f.Snapshot());

        const string configured = """{"tableId":"11","optionDetailField":"department_code","optionDetailInFilter":true}""";
        await SaveDefault(configured);
        Assert.Equal(configured, SqlRowStore.Text(f.Get("config_column", 20), "control_detail"));
        await f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = """{"optionDetailField":""}""" };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });
        var current = f.Snapshot();
        var rename = await Assert.ThrowsAsync<BusinessRuleException>(() => Rename());
        Assert.Contains("下拉辅助展示字段 department_code", rename.Message);
        Assert.Equal(current, f.Snapshot());

        await SaveDefault(baseline);
        await Rename();
        Assert.Equal("new_code", SqlRowStore.Text(f.Get("config_column", 63), "column_name"));

        Task<bool> SaveDefault(string detail) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = detail };
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });
        Task<bool> Rename() => WriteRuleConfigurationFixtureAsync(f, "config_column", "6217714881724416",
            63, RecordMutationOperation.Update, new() { ["column_name"] = "new_code" });
    }

    /// <summary>真实 Web 和 MCP 字段写入口保护现有辅助字段，清除配置后可正常更换用途。</summary>
    [Theory]
    [InlineData(false, false, "controlKind", "control_kind", "Password")]
    [InlineData(false, true, "columnType", "column_type", "json")]
    [InlineData(true, false, "columnType", "column_type", "json")]
    [InlineData(true, true, "controlKind", "control_kind", "Password")]
    public async Task List_option_detail_rejects_incompatible_changes_to_its_bound_field(bool mcp, bool global,
        string property, string storageField, string invalidValue)
    {
        using var f = new Fixture();
        AddSelectionTargets(f, includeCrossProjectPage: false);
        if (global) f.Get("config_table", 11)["scope_kind"] = "global";
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = """{"tableId":"11","nameField":"name"}""";
        source["link_config_table_id"] = 11L;
        f.Get("config_page_column", 40)["control_detail"] = """{"optionDetailField":"department_code"}""";
        AddField(63, 11);
        AddField(66, 10);

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var fields = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var actor = f.Authorization.RequireAdministrator();
        var configPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6217714881724416").Id;

        // 其它表的同名字段以及仍属合法标量的改动可以保存。
        await Update(66, property, storageField, invalidValue);
        await Update(63, "controlKind", "control_kind", "TextArea");
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Update(63, property, storageField, invalidValue));
        Assert.Contains("下拉辅助展示字段 department_code", error.Message);
        Assert.Contains("页面 30", error.Message);
        Assert.Equal(before, f.Snapshot());

        await f.Session.InTransactionAsync(async () =>
        {
            var clear = Row(("control_detail", """{"optionDetailField":""}"""));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, clear));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, clear));
            return true;
        });
        await Update(63, property, storageField, invalidValue);
        Assert.Equal(invalidValue, SqlRowStore.Text(f.Get("config_column", 63), storageField));

        void AddField(long id, long table) => f.Add("config_column",
            Row(("id", id), ("yz_project_id", 1L), ("config_table_id", table), ("column_name", "department_code"),
                ("name", "部门编号"), ("column_type", "nvarchar"), ("logical_type", "string"), ("control_kind", "Text"),
                ("is_virtual_column", 0), ("is_join_column", 0)));

        Task Update(long id, string key, string field, string value)
        {
            if (mcp)
                return fields.UpdateAsync(id.ToString(CultureInfo.InvariantCulture),
                    JsonSerializer.SerializeToElement(new Dictionary<string, string> { [key] = value }), null, default);
            return f.Session.InTransactionAsync(async () =>
            {
                var original = f.Get("config_column", id);
                var current = new Dictionary<string, object?>(original) { [field] = value };
                var patch = Row((field, value));
                const RecordMutationOperation operation = RecordMutationOperation.Update;
                var transaction = f.Session.CurrentTransaction!;
                await guard.BeforeMutationAsync(new(configPage, "config_column", operation, actor, transaction));
                await guard.BeforeWriteAsync(new(configPage, "config_column", operation, id, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", id, patch));
                await f.Observer.BeforeCommitAsync(new(configPage, "config_column", id, actor.ProjectId, patch, false, transaction));
                return true;
            });
        }
    }

    /// <summary>同表其他页的可见字段不能替代实际下拉目标页。</summary>
    [Theory]
    [InlineData("table")]
    [InlineData("overlay")]
    [InlineData("legacy")]
    [InlineData("batch")]
    public async Task List_configuration_checks_visibility_on_its_explicit_target_page(string entry)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = 0;
        f.Get("config_page_column", 70)["is_in_grid"] = 0;
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", 0)));
        AddSelectionProjection(f, 74, 36, 62);
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = """{"tableId":"11","nameField":"id"}""";
        if (entry == "legacy") source["link_config_page_id"] = 32L;

        if (entry == "batch")
        {
            var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
            var request = JsonSerializer.SerializeToElement(new { config_table_id = "10", content =
                JsonSerializer.Serialize(new[] { new { name = "部门", columnName = "department_id", columnType = "bigint",
                    controlKind = "List", controlDetail = new { pageId = "32", nameField = "name" } } }) });
            var before = f.Snapshot();
            var preview = await workbench.PreviewBatchColumnsAsync(request);
            Assert.False(preview.Valid);
            Assert.Contains("目标页面未开放读取显示字段", Assert.Single(preview.Rows[0].Errors).Message);
            await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(request));
            Assert.Equal(before, f.Snapshot());
            f.Get("config_page_column", 70)["is_in_edit"] = 1;
            Assert.True((await workbench.PreviewBatchColumnsAsync(request)).Valid);
            await workbench.SaveBatchColumnsAsync(request);
            Assert.Contains(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == "department_id");
            return;
        }

        var (table, id) = entry == "overlay" ? ("config_page_column", 40L) : ("config_column", 20L);
        var detail = entry == "legacy" ? """{"tableId":"11","nameField":"name"}""" : """{"pageId":"32","nameField":"name"}""";
        var patch = new Dictionary<string, object?> { ["control_detail"] = detail };
        Task<bool> Save() => f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });
        var previous = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Save);
        Assert.Contains("目标页面未开放读取显示字段", error.Message);
        Assert.Equal(previous, f.Snapshot());
        f.Get("config_page_column", 70)["is_in_edit"] = 1;
        await Save();
        Assert.Equal(detail, SqlRowStore.Text(f.Get(table, id), "control_detail"));
    }

    /// <summary>保留由生成器按来源控件投影的辅助名称，避免要求重复登记页面字段。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task List_configuration_keeps_generated_display_candidates(bool globalCache, bool legacyDisplayCase = false)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 11)["is_rongyu"] = 1;
        string name;
        if (globalCache)
        {
            f.Get("config_table", 11)["scope_kind"] = "global";
            f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", "party_id"), ("logical_type", "int64"), ("control_kind", "List")));
            name = "party_short_name";
            f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", name), ("logical_type", "string"), ("is_join_column", 1),
                ("column_full_name", "party.short_name")));
        }
        else
        {
            f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", "department_id"), ("logical_type", "int64"), ("control_kind", "CascadeTree"),
                ("control_detail", RootCascadeDetail)));
            name = "country_name";
            f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", name), ("logical_type", "string")));
        }
        AddSelectionProjection(f, 74, 32, 63);
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = """{"tableId":"11","nameField":"id"}""";
        var detail = JsonSerializer.Serialize(new { pageId = "32", nameField = legacyDisplayCase ? name.ToUpperInvariant() : name });
        var patch = new Dictionary<string, object?> { ["control_detail"] = detail };
        await f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });
        Assert.Equal(detail, SqlRowStore.Text(f.Get("config_page_column", 40), "control_detail"));
    }

    [Fact]
    public async Task Batch_list_keeps_page_binding_and_explicit_clear_of_order()
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var workbench=new MetadataWorkbenchBusiness(f.Store,f.Authorization,f.Registry,f.Ids,f.Observer);
        JsonElement Request(int pageId)=>JsonSerializer.SerializeToElement(new { config_table_id="10",content=
            JsonSerializer.Serialize(new[]{new{name="部门",columnName="department_id",columnType="bigint",
                controlKind="List",controlDetail=new { pageId,nameField="id",whereSql="",orderBy="" }}}) });
        var invalid=Request(34);
        var preview=await workbench.PreviewBatchColumnsAsync(invalid);
        Assert.False(preview.Valid);
        Assert.Contains("目标页面",Assert.Single(preview.Rows[0].Errors).Message);
        var before=f.Snapshot();
        await Assert.ThrowsAsync<BatchColumnValidationException>(()=>workbench.SaveBatchColumnsAsync(invalid));
        Assert.Equal(before,f.Snapshot());

        var valid=Request(32);
        Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
        await workbench.SaveBatchColumnsAsync(valid);
        var field=Assert.Single(f.Provider.Rows["config_column"],row=>SqlRowStore.Text(row,"column_name")=="department_id");
        using var detail=JsonDocument.Parse(SqlRowStore.Text(field,"control_detail"));
        Assert.Equal("32",detail.RootElement.GetProperty("pageId").ToString());
        Assert.Equal("11",detail.RootElement.GetProperty("tableId").GetString());
        Assert.Equal("",detail.RootElement.GetProperty("orderBy").GetString());
    }

    /// <summary>页面默认排序按本页所属表校验，并保留合法的多列写法及显式清空。</summary>
    [Theory]
    [InlineData("id ASC, missing DESC", "排序字段", false)]
    [InlineData("name sideways", "排序只能", false)]
    [InlineData("virtual_key DESC", "排序字段", false)]
    [InlineData("layout_label ASC", "排序字段", false)]
    [InlineData("name ASC", "功能表", true)]
    public async Task Page_default_order_rejects_invalid_fields_during_save(string invalidOrder, string message, bool functionTable)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        f.Get("config_table", 11)["is_rongyu"] = functionTable ? 1 : 0;
        f.Get("config_table", 11)["is_function_table"] = functionTable ? 1 : 0;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "sort_no"), ("logical_type", "int32")));
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "virtual_key"), ("logical_type", "int32"), ("is_virtual_column", 1)));
        f.Add("config_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "layout_label"), ("logical_type", "string"), ("control_kind", "Tab")));
        var before = f.Snapshot();
        Task<bool> Save(string order) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["order_by"] = order };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", 32, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", 32, patch));
            return true;
        });
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(invalidOrder));
        Assert.Contains(message, error.Message);
        Assert.Equal(before, f.Snapshot());
        f.Get("config_table", 11)["is_function_table"] = 0;
        const string validOrder = "`sortNo` DESC, id ASC";
        await Save(validOrder);
        Assert.Equal(validOrder, SqlRowStore.Text(f.Get("config_page", 32), "order_by"));
        await Save("");
        Assert.Equal("", SqlRowStore.Text(f.Get("config_page", 32), "order_by"));
    }

    /// <summary>页面条件的语法、列和取值在保存事务中与生成规则一致。</summary>
    [Theory]
    [InlineData("missing=1", false)]
    [InlineData("score=1 OR id=1", false)]
    [InlineData("score=1.5", false)]
    [InlineData("score=@current_store_id", false)]
    [InlineData("store_id>@current_store_id", false)]
    [InlineData("yz_project_id=@parent_id", false)]
    [InlineData("score=@formParameters.score", false)]
    [InlineData("virtual_key=1", false)]
    [InlineData("score=1", true)]
    public async Task Page_data_condition_rejects_invalid_configuration_during_save(string definition, bool functionTable)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var table = f.Get("config_table", 11);
        table["is_rongyu"] = functionTable ? 1 : 0;
        table["is_function_table"] = functionTable ? 1 : 0;
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        foreach (var (id, name, type) in new[]
        {
            (63L, "score", "int32"), (64L, "store_id", "int64"), (65L, "yz_project_id", "int64"),
            (66L, "parent_id", "int64"), (67L, "virtual_key", "int64"), (68L, "linked_name", "string")
        })
            f.Add("config_column", Row(("id", id), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", name), ("logical_type", type), ("is_virtual_column", name == "virtual_key" ? 1 : 0),
                ("is_join_column", name == "linked_name" ? 1 : 0)));
        Task<bool> Save(string condition) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["where_sql"] = condition };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", 32, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", 32, patch));
            return true;
        });
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(definition));
        Assert.Contains("页面数据条件", error.Message);
        Assert.Equal(before, f.Snapshot());
        if (functionTable)
            await Save("yz_project_id=@current_yz_project_id");
        else
        {
            const string condition = "yz_project_id=@current_yz_project_id AND parent_id=@parentId AND store_id=@CURRENT_STORE_ID AND id=@current_yz_admin_type_id AND score IN (1,2) AND linked_name='A AND B'";
            await Save(condition);
            Assert.Equal(condition, SqlRowStore.Text(f.Get("config_page", 32), "where_sql"));
        }
        await Save("");
        Assert.Equal("", SqlRowStore.Text(f.Get("config_page", 32), "where_sql"));
    }

    /// <summary>原页面可按自动产生的级联名称筛选，来源字段变更不能留下无法发布的条件。</summary>
    [Theory]
    [InlineData(false, 0, false, false)]
    [InlineData(true, 1, false, false)]
    [InlineData(false, 1, true, false)]
    [InlineData(true, 0, true, false)]
    [InlineData(false, 1, true, true)]
    public async Task Page_data_condition_protects_implicit_cascade_fields(bool mcp, int redundant, bool crossTable, bool changeType)
    {
        using var f = new Fixture();
        var detail = crossTable
            ? """{"sourceMode":"crossTable","levels":[{"table":"country"},{"table":"department","parentField":"parent_id"}]}"""
            : """{"sourceMode":"selfTree","selfTree":{"table":"department","parentField":"parent_id"}}""";
        f.Get("config_table", 10)["is_rongyu"] = redundant;
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = 0;
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        f.Get("config_column", 61)["is_db_not_null"] = 1;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "parent_id"), ("logical_type", "int64")));
        AddSelectionProjection(f, 71, 32, 63);
        if (crossTable)
        {
            f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "country")));
            f.Add("config_page", Row(("id", 35L), ("config_table_id", 12L), ("yz_project_id", 1L), ("yz_admin_type_id", 90L)));
            f.Add("config_column", Row(("id", 65L), ("config_table_id", 12L), ("yz_project_id", 1L),
                ("column_name", "id"), ("logical_type", "int64"), ("is_db_not_null", 1)));
            f.Add("config_column", Row(("id", 66L), ("config_table_id", 12L), ("yz_project_id", 1L),
                ("column_name", "name"), ("logical_type", "string")));
            AddSelectionProjection(f, 72, 35, 66);
        }
        var source = f.Get("config_column", 20);
        source["column_name"] = "department_id";
        source["logical_type"] = changeType ? "string" : "int64";
        source["column_type"] = changeType ? "nvarchar" : "bigint";
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = detail;
        source["is_virtual_column"] = 0;
        source["is_join_column"] = 0;

        var conditionalColumn = changeType ? "country_id" : crossTable ? "country_name" : "department_name";
        var condition = changeType ? "country_id LIKE '10%'" : conditionalColumn + " = '启用'";
        await SaveWhere(condition);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(ChangeColumn);
        Assert.Contains("页面 30", error.Message);
        Assert.Contains(conditionalColumn, error.Message);
        Assert.Equal(before, f.Snapshot());
        var replacesWithExplicitField = crossTable && !changeType;
        if (replacesWithExplicitField)
        {
            // 显式列已承担同名条件时，移除原级联不会使条件失效。
            f.Add("config_column", Row(("id", 83L), ("config_table_id", 10L), ("yz_project_id", 1L),
                ("column_name", conditionalColumn), ("logical_type", "string"), ("column_type", "nvarchar")));
        }
        else
            await SaveWhere("");
        await ChangeColumn();
        Assert.Equal(replacesWithExplicitField ? condition : "", SqlRowStore.Text(f.Get("config_page", 30), "where_sql"));

        Task<bool> SaveWhere(string text) => f.Session.InTransactionAsync(async () =>
        {
            var patch = Row(("where_sql", text));
            await f.Store.UpdateAsync("config_page", 30, patch);
            await f.Observer.BeforeCommitAsync(f.Context("config_page", 30, patch));
            return true;
        });

        async Task ChangeColumn()
        {
            if (mcp)
            {
                await McpColumnWriter(f).DeleteAsync("20", default);
                return;
            }
            var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
                new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
            var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
            var page = f.Registry.Platform.ConfigPages.First(p => p.ConfigTableId == "6217714881724416").Id;
            await f.Session.InTransactionAsync(async () =>
            {
                var original = f.Get("config_column", 20);
                var patch = changeType ? Row(("column_type", "bigint"), ("logical_type", "int64")) : Row(("control_kind", "Text"));
                var replacement = new Dictionary<string, object?>(original);
                foreach (var (key, value) in patch) replacement[key] = value;
                await guard.BeforeWriteAsync(new(page, "config_column", RecordMutationOperation.Update, 20,
                    f.Authorization.RequireAdministrator(), original, replacement, patch.Keys.ToHashSet(StringComparer.Ordinal),
                    f.Session.CurrentTransaction!));
                await f.Store.UpdateAsync("config_column", 20, patch);
                await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
                return true;
            });
        }
    }

    /// <summary>普通标量初始值在页面字段事务校验，合法输入和显式清空保留。</summary>
    [Theory]
    [InlineData("date", "date", "", "2024-02-29 12:34:56", "2024-02-29")]
    [InlineData("datetime", "datetime(3)", "", "2024-02-29 12:34:56.123456", "2024-02-29 12:34:56.123")]
    [InlineData("datetime", "datetime(6)", "", "2024-02-29 12:34:56.1234567", "2024-02-29T12:34:56.123456")]
    [InlineData("time", "time(3)", "time", "12:34:56.123456", "12:34:56.123")]
    [InlineData("time", "time(6)", "", "today", "-30:12:56.123456")]
    [InlineData("int32", "int", "Text", "2147483648", "2147483647")]
    [InlineData("int64", "bigint", "Text", "9223372036854775808", "9007199254740993")]
    [InlineData("decimal", "decimal", "Text", "0.1234567890123456789012345678901", "123.45")]
    [InlineData("double", "double", "Text", "1e-400", "0.125")]
    [InlineData("bool", "bool", "ConstList", "2", "0")]
    [InlineData("bool", "bool", "ConstList", "current_admin_type_id", "false")]
    [InlineData("string", "nvarchar", "Text", "today", "未开始")]
    [InlineData("int32", "int", "Text", "\u00a0", "\u001c")]
    [InlineData("json", "json", "TextArea", "{\"status\":}", "{\"status\":\"草稿\"}")]
    [InlineData("json", "json", "TextArea", "[1,]", "[1,null]")]
    [InlineData("json", "json", "TextArea", "草稿", "\"草稿\"")]
    [InlineData("json", "json", "TextArea", "{\"score\":1e999}", "{\"score\":1e20}")]
    public async Task Initializers_are_validated_when_saving_original_page_fields(
        string logical, string physical, string control, string invalid, string valid)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = logical;
        column["column_type"] = physical;
        column["control_kind"] = control;
        f.Get("config_page_column", 40)["init_value"] = valid;

        Task<bool> Save(string? value) => f.Session.InTransactionAsync(async () =>
        {
            var values = new Dictionary<string, object?> { ["init_value"] = value };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, values));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, values));
            return true;
        });

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(invalid));
        Assert.Contains("初始值", error.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await Save(null));
        Assert.Null(f.Get("config_page_column", 40)["init_value"]);
        Assert.True(await Save(valid));
        Assert.Equal(valid, f.Get("config_page_column", 40)["init_value"]);
    }

    /// <summary>标量列变更检查原来已保存的页面初始值。</summary>
    [Theory]
    [InlineData("datetime", "datetime(6)", "Text", "column_type", "datetime(3)", "2024-02-29 12:34:56.123456", "2024-02-29 12:34:56.123")]
    [InlineData("datetime", "datetime", "Text", "column_type", "date", "2024-02-29 12:34:56", "2024-02-29")]
    [InlineData("time", "time(6)", "Text", "control_kind", "time", "-30:12:56", "12:34:56")]
    [InlineData("string", "nvarchar", "Text", "column_type", "time(3)", "稍后设置", "12:34:56.123")]
    [InlineData("int64", "bigint", "Text", "column_type", "int", "9007199254740993", "2147483647")]
    [InlineData("datetime", "datetime", "Text", "column_type", "bool", "today", "1")]
    [InlineData("string", "varchar", "TextArea", "column_type", "json", "未配置", "null")]
    [InlineData("string", "varchar", "Text", "column_type", "int", "\u2007", "\u001f")]
    public async Task Initializers_protect_column_shape_changes(string logical, string physical, string control,
        string key, string replacement, string invalid, string valid)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = logical;
        column["column_type"] = physical;
        column["control_kind"] = control;
        column["is_virtual_column"] = 0;
        column["is_join_column"] = 0;
        f.Get("config_page_column", 40)["init_value"] = null;
        f.Add("config_page", Row(("id", 31L), ("yz_project_id", 1L), ("config_table_id", 10L)));
        f.Add("config_page_column", Row(("id", 41L), ("yz_project_id", 1L), ("config_page_id", 31L),
            ("config_column_id", 20L), ("init_value", invalid)));
        f.Add("config_page_column", Row(("id", 42L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 20L), ("init_value", invalid), ("delete_no", DateTime.UtcNow)));

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var actor = f.Authorization.RequireAdministrator();
        var page = f.Registry.Platform.ConfigPages.First(p => p.ConfigTableId == "6217714881724416").Id;
        Task<bool> Save(string value) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { [key] = value };
            var original = f.Get("config_column", 20);
            var current = new Dictionary<string, object?>(original) { [key] = value };
            await guard.BeforeWriteAsync(new(page, "config_column", RecordMutationOperation.Update, 20, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });

        f.Get("config_page_column", 41)["init_value"] = "旧配置保留";
        Assert.True(await Save((string)column[key]!));
        f.Get("config_page_column", 41)["init_value"] = invalid;
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(replacement));
        Assert.Contains("页面 31", error.Message);
        Assert.Contains("source_column", error.Message);
        Assert.Equal(before, f.Snapshot());
        f.Get("config_page_column", 41)["init_value"] = valid;
        Assert.True(await Save(replacement));
        Assert.Equal(replacement, f.Get("config_column", 20)[key]);
        Assert.Equal(valid, f.Get("config_page_column", 41)["init_value"]);
        Assert.Equal(invalid, f.Get("config_page_column", 42)["init_value"]);
    }

    /// <summary>原页面字段保存和表字段长度变更均保护活动初始值，多字节字符按字符计数。</summary>
    [Fact]
    public async Task Text_initializers_follow_new_and_existing_column_lengths()
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = "string";
        column["column_type"] = "varchar";
        column["column_length"] = "2";
        column["is_virtual_column"] = 0;
        column["control_kind"] = "Text";
        column["is_join_column"] = 0;
        f.Get("config_page_column", 40)["init_value"] = "甲😀";
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var actor = f.Authorization.RequireAdministrator();
        var page = f.Registry.Platform.ConfigPages.First(p => p.ConfigTableId == "6217714881724416").Id;

        Task<bool> SaveValue(string value) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["init_value"] = value };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });

        Task<bool> SaveLength(string length) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["column_length"] = length };
            var original = f.Get("config_column", 20);
            var current = new Dictionary<string, object?>(original) { ["column_length"] = length };
            await guard.BeforeWriteAsync(new(page, "config_column", RecordMutationOperation.Update, 20, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });

        var before = f.Snapshot();
        var saveError = await Assert.ThrowsAsync<BusinessRuleException>(() => SaveValue("甲😀乙"));
        Assert.Contains("初始值", saveError.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await SaveValue("甲😀"));
        var lengthError = await Assert.ThrowsAsync<BusinessRuleException>(() => SaveLength("1"));
        Assert.Contains("页面 30", lengthError.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await SaveValue("😀"));
        Assert.True(await SaveLength("1"));
        Assert.Equal("1", f.Get("config_column", 20)["column_length"]);
    }

    /// <summary>小数初始值在配置事务中按实际整数位和小数位验证，负数、零及末尾零保留。</summary>
    [Theory]
    [InlineData(4, 2, "-123.45", "-99.9900")]
    [InlineData(5, 2, "12.345", "12.3400")]
    [InlineData(3, 3, "1.000", "0.9990")]
    [InlineData(3, 0, "1.1", "0.000")]
    public async Task Decimal_initializers_follow_declared_column_shape(int precision, int scale, string invalid, string valid)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = column["column_type"] = "decimal";
        column["precision"] = precision;
        column["scale"] = scale;
        var initial = f.Get("config_page_column", 40);
        initial["init_value"] = valid;

        Task<bool> Save(string value) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["init_value"] = value };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(invalid));
        Assert.Contains("初始值", error.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await Save(valid));
        Assert.Equal(valid, f.Get("config_page_column", 40)["init_value"]);
    }

    /// <summary>精度或小数位单独变更也保护活动页面中的已有初始值。</summary>
    [Theory]
    [InlineData("precision", 5, 2, 4, "123.45", "12.34")]
    [InlineData("scale", 5, 3, 2, "1.234", "1.2300")]
    public async Task Decimal_initializers_protect_shape_only_changes(string key, int precision, int scale, int replacement,
        string invalid, string valid)
    {
        using var f = new Fixture();
        var column = f.Get("config_column", 20);
        column["logical_type"] = column["column_type"] = "decimal";
        column["precision"] = precision;
        column["scale"] = scale;
        column["is_virtual_column"] = 0;
        column["control_kind"] = "Text";
        column["is_join_column"] = 0;
        f.Get("config_page_column", 40)["init_value"] = invalid;
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var actor = f.Authorization.RequireAdministrator();
        var page = f.Registry.Platform.ConfigPages.First(p => p.ConfigTableId == "6217714881724416").Id;
        Task<bool> Save(int value) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { [key] = value };
            var original = f.Get("config_column", 20);
            var current = new Dictionary<string, object?>(original) { [key] = value };
            await guard.BeforeWriteAsync(new(page, "config_column", RecordMutationOperation.Update, 20, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });

        Assert.True(await Save(key == "precision" ? precision : scale));
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(replacement));
        Assert.Contains("页面 30", error.Message);
        Assert.Equal(before, f.Snapshot());
        f.Get("config_page_column", 40)["init_value"] = valid;
        Assert.True(await Save(replacement));
        Assert.Equal(replacement, f.Get("config_column", 20)[key]);
        Assert.Equal(valid, f.Get("config_page_column", 40)["init_value"]);
    }

    /// <summary>字段变更提交前用归一后的类型复核页面仍在使用的比较，失败保留原字段。</summary>
    [Theory]
    [InlineData("int64", "bigint", "score>=2147483648", "column_type", "int", "int32")]
    [InlineData("int64", "bigint", "score=1", "logical_type", "string", "string")]
    [InlineData("string", "nvarchar", "score='甲'", "control_kind", "FileLibrary", "string")]
    [InlineData("int64", "bigint", "score=@parentId", "logical_type", "bool", "bool")]
    public async Task Page_data_condition_rejects_incompatible_column_shape(string logical, string physical, string where,
        string field, string replacement, string expectedType)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "score"), ("logical_type", logical), ("column_type", physical), ("control_kind", "Text")));
        f.Get("config_page", 32)["where_sql"] = where;
        var before = f.Snapshot();
        Task<bool> Save() => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { [field] = replacement };
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 63, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 63, patch));
            return true;
        });
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save());
        Assert.Contains("页面 32", error.Message);
        Assert.Contains("score", error.Message);
        Assert.Equal(before, f.Snapshot());

        // 同名文字、其它表条件及已删除页均不是当前字段的有效引用。
        f.Get("config_page", 32)["where_sql"] = "name='score'";
        f.Get("config_page", 30)["where_sql"] = where;
        f.Get("config_page", 34)["where_sql"] = where;
        await Save();
        Assert.Equal(expectedType, f.Get("config_column", 63)["logical_type"]);
        Assert.Equal(replacement, f.Get("config_column", 63)[field]);
        Assert.Equal("name='score'", f.Get("config_page", 32)["where_sql"]);
    }

    /// <summary>比较仍然成立时允许修改，且仅复核变更列对应的条件。</summary>
    [Fact]
    public async Task Page_data_condition_compatible_column_type_preserves_remaining_terms()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "score"), ("logical_type", "int64"), ("column_type", "bigint")));
        const string where = "score BETWEEN 1 AND 9 AND name=@old_legacy_variable";
        f.Get("config_page", 32)["where_sql"] = where;
        await f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["column_type"] = "int" };
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 63, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 63, patch));
            return true;
        });
        Assert.Equal("int32", f.Get("config_column", 63)["logical_type"]);
        Assert.Equal(where, f.Get("config_page", 32)["where_sql"]);
    }

    /// <summary>字典的自动级联字段可用于候选及页面配置，后续维护须保留有效的显示、比较和排序。</summary>
    [Theory]
    [InlineData("List", 0, false, true, "remove")]
    [InlineData("SelectPage", 1, true, false, "remove")]
    [InlineData("MultiSelectPage", 2, false, true, "remove")]
    [InlineData("MultiCheckBoxDatabase", 0, true, false, "remove")]
    [InlineData("List", 0, true, false, "literal")]
    [InlineData("SelectPage", 1, false, false, "form")]
    [InlineData("Page", 0, false, true, "order")]
    [InlineData("Page", 0, true, false, "order")]
    [InlineData("List", 0, false, true, "order")]
    [InlineData("SelectPage", 1, true, false, "order")]
    [InlineData("MultiSelectPage", 2, false, false, "order")]
    [InlineData("MultiCheckBoxDatabase", 0, true, true, "order")]
    [InlineData("List", 0, false, true, "display")]
    [InlineData("List", 0, true, false, "display")]
    [InlineData("MultiCheckBoxDatabase", 0, false, true, "display")]
    [InlineData("MultiCheckBoxDatabase", 0, true, false, "display")]
    public async Task Query_configuration_protects_implicit_candidate_fields(string kind, int pageType, bool overlay, bool mcp, string mode)
    {
        using var f = new Fixture();
        var changesType = mode is "literal" or "form";
        var display = mode == "display";
        var crossTable = changesType || display && kind == "List";
        var order = mode == "order";
        var pageOrder = kind == "Page";
        AddCandidateCascadeDictionary(f, pageType, overlay || display && kind == "MultiCheckBoxDatabase" ? 1 : 0, crossTable, changesType);
        if (mode == "form")
        {
            f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 10L),
                ("column_name", "region_code"), ("logical_type", "string")));
            f.Add("config_page_column", Row(("id", 76L), ("yz_project_id", 1L), ("config_page_id", 30L),
                ("config_column_id", 64L), ("is_in_edit", 1)));
        }

        var source = f.Get("config_column", 20);
        var multiple = kind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        source["control_kind"] = pageOrder ? "List" : kind;
        source["column_name"] = multiple ? "department_ids" : "department_id";
        source["logical_type"] = multiple ? "string" : "int64";
        source["column_type"] = multiple ? "nvarchar" : "bigint";
        var reference = mode switch
        {
            "remove" => "office_name = '启用' AND name <> 'office_name'",
            "literal" => "country_id LIKE '10%'",
            "order" => overlay ? "`office_name` DESC, name ASC" : "officeName ASC, name DESC",
            "display" => "office_name",
            _ => "country_id = @formParameters.regionCode"
        };
        string Detail(string value) => JsonSerializer.Serialize(new
        {
            tableId = "11", pageId = "32", whereSql = order || display ? "" : value,
            orderBy = order ? value : "", nameField = display && value.Length > 0 ? value : "name"
        });
        string StoredValue(string value) => pageOrder ? value : Detail(value);
        source["control_detail"] = Detail("");
        var bindingTable = pageOrder ? "config_page" : overlay ? "config_page_column" : "config_column";
        var bindingId = pageOrder ? 32L : overlay ? 40L : 20L;
        var field = pageOrder ? "order_by" : "control_detail";
        if (order && kind == "List")
            f.Add("config_column", Row(("id", 80L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", "_"), ("logical_type", "string")));
        await SaveReference(reference);
        var before = f.Snapshot();

        var error = await Assert.ThrowsAsync<BusinessRuleException>(ChangeCascade);
        Assert.Contains(display ? "显示" : order ? "排序" : "附加条件", error.Message);
        Assert.Contains(changesType ? "country_id" : order && !overlay ? "officeName" : "office_name", error.Message);
        Assert.Contains(pageOrder ? "页面 32" : overlay ? "页面 30 的字段覆盖" : "字段 department", error.Message);
        Assert.Equal(before, f.Snapshot());

        if (!changesType && overlay)
        {
            // 同名显式字段承接现有引用时，可继续修改级联来源。
            f.Add("config_column", Row(("id", 81L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", "office_name"), ("logical_type", "string"), ("column_type", "nvarchar")));
            if (display) AddSelectionProjection(f, 82, 32, 81);
        }
        else
        {
            reference = display ? "name" : order ? "name DESC" : "name <> 'office_name'";
            await SaveReference(reference);
        }
        await ChangeCascade();
        Assert.Equal(StoredValue(reference), SqlRowStore.Text(f.Get(bindingTable, bindingId), field));

        Task<bool> SaveReference(string value) => f.Session.InTransactionAsync(async () =>
        {
            var patch = Row((field, StoredValue(value)));
            await f.Store.UpdateAsync(bindingTable, bindingId, patch);
            await f.Observer.BeforeCommitAsync(f.Context(bindingTable, bindingId, patch));
            return true;
        });

        async Task ChangeCascade()
        {
            if (mcp)
            {
                await McpColumnWriter(f).DeleteAsync("63", default);
                return;
            }
            var metadata = new MetadataRepository(f.Store, f.Registry);
            var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
                new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
            var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
            var page = f.Registry.Platform.ConfigPages.First(p => p.ConfigTableId == "6217714881724416").Id;
            await f.Session.InTransactionAsync(async () =>
            {
                var original = f.Get("config_column", 63);
                var patch = changesType ? Row(("column_type", "bigint"), ("logical_type", "int64")) : Row(("control_kind", "Text"));
                var replacement = new Dictionary<string, object?>(original);
                foreach (var (key, value) in patch) replacement[key] = value;
                await guard.BeforeWriteAsync(new(page, "config_column", RecordMutationOperation.Update, 63,
                    f.Authorization.RequireAdministrator(), original, replacement, patch.Keys.ToHashSet(StringComparer.Ordinal),
                    f.Session.CurrentTransaction!));
                await f.Store.UpdateAsync("config_column", 63, patch);
                await f.Observer.BeforeCommitAsync(f.Context("config_column", 63, patch));
                return true;
            });
        }
    }

    /// <summary>实际字典页撤掉级联映射时保护仍在用的隐式显示，同批直接开放可承接该名称。</summary>
    [Theory]
    [InlineData("hide", false)]
    [InlineData("delete", true)]
    [InlineData("move", true)]
    [InlineData("batch", false)]
    [InlineData("batchSwitch", true)]
    [InlineData("auxiliary", true)]
    [InlineData("hide", true, true)]
    [InlineData("delete", true, true)]
    [InlineData("move", true, true)]
    [InlineData("batch", true, true)]
    [InlineData("batchSwitch", true, true)]
    [InlineData("auxiliary", true, true)]
    [InlineData("wrongPage", true, true)]
    [InlineData("wrongPage", true, false, true)]
    [InlineData("wrongPage", true, true, true)]
    [InlineData("hide", false, true, true)]
    [InlineData("delete", true, true, true)]
    [InlineData("move", true, true, true)]
    [InlineData("batch", true, true, true)]
    [InlineData("auxiliary", true, true, true)]
    [InlineData("implicit", false, false, true)]
    [InlineData("implicit", false, true, true)]
    [InlineData("directOnly", true, true, true)]
    [InlineData("foreignAdmin", true, true, true)]
    [InlineData("auxiliary", false, false, false, true)]
    [InlineData("auxiliary", true, false, false, true)]
    [InlineData("auxiliary", true, true, true, true)]
    [InlineData("switchSameName", true, true)]
    public async Task Candidate_display_keeps_published_cross_table_mapping(string entry, bool overlay, bool checkbox = false,
        bool global = false, bool legacyAuxiliaryId = false)
    {
        using var f = new Fixture();
        var storage = global || checkbox && entry != "move" ? 0 : overlay ? 1 : 0;
        AddCandidateCascadeDictionary(f, pageType: 0, redundant: storage, crossTable: true);
        if (global) f.Get("config_table", 11)["scope_kind"] = "global";
        f.Add("config_page", Row(("id", 37L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("type", 0), ("yz_admin_type_id", 90L)));
        var source = f.Get("config_column", 20);
        source["control_kind"] = checkbox ? "MultiCheckBoxDatabase" : "List";
        source["column_name"] = checkbox ? "department_ids" : "department_id";
        source["logical_type"] = checkbox ? "string" : "int64";
        source["column_type"] = checkbox ? "nvarchar" : "bigint";
        source["control_detail"] = Detail(entry == "switchSameName" ? "office_name" : "name");
        string Detail(string name, string pageId = "32") => JsonSerializer.Serialize(new
            { tableId = "11", pageId = entry == "implicit" ? "" : pageId, nameField = name });
        var bindingTable = overlay ? "config_page_column" : "config_column";
        var bindingId = overlay ? 40L : 20L;
        var displayName = entry == "auxiliary" ? "country_name" : "office_name";
        if (entry == "implicit") f.Get("config_page", 37)["delete_no"] = DateTime.UtcNow;
        if (entry == "auxiliary")
        {
            if (legacyAuxiliaryId)
                f.Get("config_column", 63)["control_detail"] =
                    """{"sourceMode":"crossTable","levels":[{"table":"country","nameField":"id"},{"table":"office","parentField":"parent_id"}]}""";
            var auxiliaryDetail = legacyAuxiliaryId
                ? JsonSerializer.Serialize(new { tableId = "13", pageId = "36", nameField = " \tID\r " })
                : """{"tableId":"13","pageId":"36"}""";
            f.Add("config_column", Row(("id", 83L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", "country_id"), ("logical_type", "int64"), ("control_kind", "List"),
                ("link_config_table_id", 13L), ("control_detail", auxiliaryDetail)));
            AddSelectionProjection(f, 84, 32, 83);
        }
        if (entry == "directOnly")
        {
            // 单独把物理映射放到另一页，仍没有发布能读取自动名称的级联路径。
            f.Add("config_column", Row(("id", 81L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", "office_name"), ("logical_type", "string"), ("column_type", "nvarchar")));
            AddSelectionProjection(f, 82, 37, 81);
        }
        if (entry == "switchSameName")
        {
            // 沿用显示名时，仍须由新字典页开放生成该名称的级联。
            f.Get("config_table", 10)["is_rongyu"] = 0;
            var beforeSwitch = f.Snapshot();
            await Assert.ThrowsAsync<BusinessRuleException>(() => SaveDisplay(displayName, "37"));
            Assert.Equal(beforeSwitch, f.Snapshot());
            AddSelectionProjection(f, 85, 37, 63);
            await SaveDisplay(displayName, "37");
            Assert.Equal(Detail(displayName, "37"), SqlRowStore.Text(f.Get(bindingTable, bindingId), "control_detail"));

            var dictionary = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
            var version = (await dictionary.PageFieldsAsync("37")).Revision;
            var beforeHide = f.Snapshot();
            await Assert.ThrowsAsync<BusinessRuleException>(() => dictionary.SavePageFieldsAsync(
                JsonSerializer.SerializeToElement(new[] { new { id = "85", isInGrid = 0, isInEdit = 0 } }), version));
            Assert.Equal(beforeHide, f.Snapshot());
            return;
        }
        if (entry is "wrongPage" or "directOnly" or "foreignAdmin")
        {
            if (entry == "foreignAdmin")
            {
                f.Add("yz_admin_type", Row(("id", 91L), ("yz_project_id", 2L)));
                f.Get("config_page", 32)["yz_admin_type_id"] = 91L;
            }
            var beforeWrongPage = f.Snapshot();
            var invalidPage = entry == "foreignAdmin" ? "32" : "37";
            var wrongPageError = await Assert.ThrowsAsync<BusinessRuleException>(() => SaveDisplay(displayName, invalidPage));
            Assert.Contains("未开放读取显示字段", wrongPageError.Message);
            Assert.Equal(beforeWrongPage, f.Snapshot());
            if (entry == "foreignAdmin") f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
            await SaveDisplay(displayName);
            Assert.Equal(Detail(displayName), SqlRowStore.Text(f.Get(bindingTable, bindingId), "control_detail"));
            return;
        }
        await SaveDisplay(displayName);

        if (entry == "batchSwitch")
        {
            f.Add("config_column", Row(("id", 81L), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", "office_name"), ("logical_type", "string"), ("column_type", "nvarchar")));
            f.Add("config_page_column", Row(("id", 82L), ("yz_project_id", 1L), ("config_page_id", 32L),
                ("config_column_id", 81L), ("is_in_grid", 0), ("is_in_edit", 0)));
        }
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var revision = (await workbench.PageFieldsAsync("32")).Revision;
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var configPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6218035521716224").Id;

        if (entry == "batchSwitch")
        {
            await ChangeProjection(revision);
            Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 75), "is_in_grid"));
            Assert.Equal(1L, SqlRowStore.Id(f.Get("config_page_column", 82), "is_in_grid"));
            Assert.Equal(Detail("office_name"), SqlRowStore.Text(f.Get(bindingTable, bindingId), "control_detail"));
            if (checkbox)
            {
                var latest = (await workbench.PageFieldsAsync("32")).Revision;
                var beforeRemoval = f.Snapshot();
                var hideDirect = JsonSerializer.SerializeToElement(new[] { new { id = "82", isInGrid = 0 } });
                var missing = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(hideDirect, latest));
                Assert.Contains("显示字段 office_name", missing.Message);
                Assert.Equal(beforeRemoval, f.Snapshot());
                var restoreCascade = JsonSerializer.SerializeToElement(new[] { new { id = "82", isInGrid = 0 }, new { id = "75", isInGrid = 1 } });
                await workbench.SavePageFieldsAsync(restoreCascade, latest);
                Assert.Equal(1L, SqlRowStore.Id(f.Get("config_page_column", 75), "is_in_grid"));
            }
            return;
        }
        if (entry == "auxiliary")
        {
            await ChangeProjection(revision);
            Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 75), "is_in_grid"));
            if (legacyAuxiliaryId)
            {
                // 只保留辅助下拉时，重新保存引用也必须识别实际开放的层名。
                await SaveDisplay(displayName);
                Assert.Equal(Detail(displayName), SqlRowStore.Text(f.Get(bindingTable, bindingId), "control_detail"));
            }
            var remainingRevision = (await workbench.PageFieldsAsync("32")).Revision;
            var lastProjection = JsonSerializer.SerializeToElement(new[] { new { id = "84", isInGrid = 0 } });
            var beforeAuxiliary = f.Snapshot();
            var missing = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                workbench.SavePageFieldsAsync(lastProjection, remainingRevision));
            Assert.Contains("显示字段 country_name", missing.Message);
            Assert.Equal(beforeAuxiliary, f.Snapshot());
            return;
        }

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => ChangeProjection(revision));
        Assert.Contains("显示字段 office_name", error.Message);
        Assert.Contains(overlay ? "页面 30 的字段覆盖" : checkbox ? "字段 department_ids" : "字段 department_id", error.Message);
        Assert.Equal(before, f.Snapshot());
        await SaveDisplay("name");
        await ChangeProjection(revision);
        var changed = f.Get("config_page_column", 75);
        if (entry == "delete") Assert.NotNull(changed["delete_no"]);
        else if (entry == "move") Assert.Equal(37L, SqlRowStore.Id(changed, "config_page_id"));
        else Assert.Equal(0L, SqlRowStore.Id(changed, "is_in_grid"));

        Task<bool> SaveDisplay(string name, string targetPage = "32") => f.Session.InTransactionAsync(async () =>
        {
            var patch = Row(("control_detail", Detail(name, targetPage)));
            Assert.Equal(1, await f.Store.UpdateAsync(bindingTable, bindingId, patch));
            await f.Observer.BeforeCommitAsync(f.Context(bindingTable, bindingId, patch));
            return true;
        });

        async Task ChangeProjection(string version)
        {
            if (entry is "batch" or "batchSwitch")
            {
                var patch = JsonSerializer.SerializeToElement(new[]
                {
                    new { id = "75", isInGrid = 0 },
                    new { id = entry == "batchSwitch" ? "82" : "70", isInGrid = 1 }
                });
                await workbench.SavePageFieldsAsync(patch, version);
                return;
            }
            var operation = entry == "delete" ? RecordMutationOperation.Delete : RecordMutationOperation.Update;
            await f.Session.InTransactionAsync(async () =>
            {
                var original = f.Get("config_page_column", 75);
                var patch = entry switch
                {
                    "delete" => Row(("delete_no", DateTime.UtcNow)),
                    "move" => Row(("config_page_id", 37L)),
                    _ => Row(("is_in_grid", 0), ("is_in_edit", 0))
                };
                var next = new Dictionary<string, object?>(original);
                foreach (var (field, value) in patch) next[field] = value;
                await guard.BeforeWriteAsync(new(configPage, "config_page_column", operation, 75,
                    f.Authorization.RequireAdministrator(), original, next, patch.Keys.ToHashSet(StringComparer.Ordinal),
                    f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 75, patch));
                return true;
            });
        }
    }

    /// <summary>原选择控件沿实际字典页保存自动显示名，并保护已使用的发布映射。</summary>
    [Theory]
    [InlineData(1, 0, "table")]
    [InlineData(1, 1, "mcp")]
    [InlineData(2, 0, "page")]
    [InlineData(2, 1, "batch")]
    [InlineData(1, 0, "table", true)]
    [InlineData(1, 0, "mcp", true)]
    [InlineData(1, 0, "page", true)]
    [InlineData(1, 0, "batch", true)]
    [InlineData(2, 0, "table", true)]
    [InlineData(2, 0, "mcp", true)]
    [InlineData(2, 0, "page", true)]
    [InlineData(2, 0, "batch", true)]
    [InlineData(1, 1, "table", true)]
    [InlineData(1, 1, "mcp", true)]
    [InlineData(2, 1, "page", true)]
    [InlineData(2, 1, "batch", true)]
    [InlineData(1, 1, "page", true, true)]
    [InlineData(2, 1, "batch", true, true)]
    [InlineData(1, 1, "page", true, false, true)]
    [InlineData(2, 1, "batch", true, false, true)]
    public async Task Selection_saves_only_published_implicit_cross_name(int pageType, int storage, string entry, bool global = false,
        bool intLeaf = false, bool textParent = false)
    {
        using var f = new Fixture();
        AddCandidateCascadeDictionary(f, pageType, storage, crossTable: true);
        var storedGlobal = global && storage == 1;
        if (storedGlobal) PublishStoredGlobalCascadeDictionary(f, intLeaf, textParent);
        else if (global) f.Get("config_table", 11)["scope_kind"] = "global";
        f.Add("config_page", Row(("id", 37L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("type", pageType), ("yz_admin_type_id", 90L),
            ("where_sql", storedGlobal ? "yz_project_id=@current_yz_project_id AND country_id=@parentId" : ""),
            ("exact_data_manage_match_field", textParent ? "id" : null)));
        AddSelectionProjection(f, 76, 37, 62);
        if (storedGlobal) await VerifyStoredGlobalCascadeDictionaryAsync(f, textParent);
        var multiple = pageType == 2;
        var kind = multiple ? "MultiSelectPage" : "SelectPage";
        var name = multiple ? "department_ids" : "department_id";
        var physical = multiple ? "nvarchar" : "bigint";
        var source = f.Get("config_column", 20);
        source["control_kind"] = kind;
        source["column_name"] = name;
        source["logical_type"] = multiple ? "string" : "int64";
        source["column_type"] = physical;
        source["link_config_table_id"] = 11L;
        source["control_detail"] = Detail("32", "name");
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        string Detail(string page, string display) => JsonSerializer.Serialize(new { tableId = "11", pageId = page, nameField = display });
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var wrongPage = Detail("37", "office_name");
        var actualPage = Detail("32", "office_name");
        var before = f.Snapshot();
        if (entry == "batch")
        {
            var wrong = Request(wrongPage);
            var rejected = await workbench.PreviewBatchColumnsAsync(wrong);
            Assert.False(rejected.Valid);
            Assert.Contains("未开放读取显示字段", Assert.Single(rejected.Rows[0].Errors).Message);
            await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(wrong));
            Assert.Equal(before, f.Snapshot());
            var valid = Request(actualPage);
            var preview = await workbench.PreviewBatchColumnsAsync(valid);
            Assert.True(preview.Valid, string.Join("，", preview.Rows.SelectMany(row => row.Errors).Select(error => error.Message)));
            await workbench.SaveBatchColumnsAsync(valid);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(wrongPage));
            Assert.Contains("未开放读取显示字段", failure.Message);
            Assert.Equal(before, f.Snapshot());
            await Save(actualPage);
            var row = f.Get(entry == "page" ? "config_page_column" : "config_column", entry == "page" ? 40L : 20L);
            Assert.Equal(actualPage, SqlRowStore.Text(row, "control_detail"));
        }
        Assert.Empty(await f.Store.ReadAsync("config_column", Row(("config_table_id", 11L), ("column_name", "office_name"))));
        var page = await workbench.PageFieldsAsync("32");
        var patch = JsonSerializer.SerializeToElement(new[] { new { id = "75", isInGrid = 0 } });
        var beforeHide = f.Snapshot();
        var inUse = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(patch, page.Revision));
        Assert.Contains("显示字段 office_name", inUse.Message);
        Assert.Equal(beforeHide, f.Snapshot());

        JsonElement Request(string detail) => JsonSerializer.SerializeToElement(new { config_table_id = "10",
            content = JsonSerializer.Serialize(new[] { new { name = "选择部门", columnName = "chosen_" + name, columnType = physical,
                columnLength = multiple ? "500" : "", controlKind = kind, controlDetail = JsonSerializer.Deserialize<JsonElement>(detail) } }) });

        async Task Save(string detail)
        {
            if (entry == "mcp")
            {
                await McpColumnWriter(f).UpdateAsync("20", JsonSerializer.SerializeToElement(new { controlDetail = detail }), null, default);
                return;
            }
            var table = entry == "page" ? "config_page_column" : "config_column";
            var id = entry == "page" ? 40L : 20L;
            await f.Session.InTransactionAsync(async () =>
            {
                var patch = Row(("control_detail", detail));
                Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
                await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
                return true;
            });
        }
    }

    /// <summary>原下拉和复选必须接受已发布的全局冗余层名，并拒绝同表未发布该层名的备用页。</summary>
    [Theory]
    [InlineData("List", 0)]
    [InlineData("MultiCheckBoxDatabase", 2)]
    [InlineData("List", 0, true)]
    [InlineData("MultiCheckBoxDatabase", 2, true)]
    [InlineData("List", 0, false, true)]
    [InlineData("MultiCheckBoxDatabase", 2, false, true)]
    public async Task Stored_global_cross_name_requires_the_actual_list_or_checkbox_page(string kind, int pageType, bool intLeaf = false,
        bool textParent = false)
    {
        using var f = new Fixture();
        AddCandidateCascadeDictionary(f, pageType, redundant: 1, crossTable: true);
        PublishStoredGlobalCascadeDictionary(f, intLeaf, textParent);
        f.Add("config_page", Row(("id", 37L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("type", pageType), ("yz_admin_type_id", 90L),
            ("where_sql", "yz_project_id=@current_yz_project_id AND country_id=@parentId"),
            ("exact_data_manage_match_field", textParent ? "id" : null)));
        AddSelectionProjection(f, 76, 37, 62);
        await VerifyStoredGlobalCascadeDictionaryAsync(f, textParent);
        var source = f.Get("config_column", 20);
        var list = kind == "List";
        source["control_kind"] = kind;
        source["column_name"] = list ? "department_id" : "department_ids";
        source["logical_type"] = list ? "int64" : "string";
        source["column_type"] = list ? "bigint" : "nvarchar";
        source["link_config_table_id"] = 11L;
        source["control_detail"] = Detail("32", "name");

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("37"));
        Assert.Contains("未开放读取显示字段", error.Message);
        Assert.Equal(before, f.Snapshot());
        await Save("32");
        var reopened = await CandidateBusiness(f).ControlMetadataAsync(JsonSerializer.SerializeToElement(new { id = "20" }));
        Assert.Equal(Detail("32", "office_name"), reopened.ControlDetail);

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var page = await workbench.PageFieldsAsync("32");
        var patch = JsonSerializer.SerializeToElement(new[] { new { id = "75", isInGrid = 0 } });
        var beforeHide = f.Snapshot();
        var inUse = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(patch, page.Revision));
        Assert.Contains("显示字段 office_name", inUse.Message);
        Assert.Equal(beforeHide, f.Snapshot());

        string Detail(string pageId, string nameField) => JsonSerializer.Serialize(new { tableId = "11", pageId, nameField });
        Task<bool> Save(string pageId) => f.Session.InTransactionAsync(async () =>
        {
            var patch = Row(("control_detail", Detail(pageId, "office_name")));
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });
    }

    /// <summary>保留父参数时，已被功能表引用的 INT 字典必须仍能证明实际父字段。</summary>
    [Theory]
    [InlineData("List", 0, false, true)]
    [InlineData("SelectPage", 1, false, true)]
    [InlineData("MultiSelectPage", 2, true, true)]
    [InlineData("MultiCheckBoxDatabase", 2, true, true)]
    [InlineData("SelectPage", 1, true, false)]
    public async Task Function_dictionary_page_scope_preserves_published_int_parent(string kind, int pageType,
        bool overlay, bool visible)
    {
        using var f = new Fixture();
        AddCandidateCascadeDictionary(f, pageType, redundant: 1, crossTable: true);
        PublishStoredGlobalCascadeDictionary(f);
        const string scoped = "yz_project_id=@current_yz_project_id AND country_id=@parentId";
        f.Add("config_page", Row(("id", 37L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("type", pageType), ("yz_admin_type_id", 90L), ("where_sql", scoped), ("exact_data_manage_match_field", "")));
        f.Get("config_page", 32)["exact_data_manage_match_field"] = "";
        var source = f.Get("config_column", 20);
        var multiple = kind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        source["control_kind"] = kind;
        source["column_name"] = multiple ? "department_ids" : "department_id";
        source["column_type"] = multiple ? "nvarchar" : "bigint";
        source["logical_type"] = multiple ? "string" : "int64";
        source["link_config_table_id"] = 11L;
        source["control_detail"] = overlay ? """{"tableId":"11","pageId":"37"}""" : """{"tableId":"11","pageId":"32"}""";
        var mapping = f.Get("config_page_column", 40);
        mapping["is_in_edit"] = visible ? 1 : 0;
        if (overlay) mapping["control_detail"] = """{"pageId":"32","nameField":"office_name"}""";
        f.Add("config_column", Row(("id", 22L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "country_id"), ("logical_type", "int32"), ("column_type", "int"), ("link_config_table_id", 13L)));
        f.Add("config_page_column", Row(("id", 42L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 22L), ("is_in_edit", 1)));
        await VerifyStoredGlobalCascadeDictionaryAsync(f);

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var editor = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6191173858623488").Id;
        const long pageId = 32L;
        const string invalidParent = "yz_project_id=@current_yz_project_id AND rank_no=@parentId";
        f.Add("config_column", Row(("id", 88L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "rank_no"), ("logical_type", "int32"), ("column_type", "int")));
        var compatible = scoped + " AND name='启用'";
        Assert.True(await Save(compatible));
        await VerifyStoredGlobalCascadeDictionaryAsync(f);

        var before = f.Snapshot();
        if (visible)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(invalidParent));
            Assert.Contains("父", error.Message);
            Assert.Contains("32", error.Message);
            Assert.Contains((string)source["column_name"]!, error.Message);
            Assert.Equal(before, f.Snapshot());
            await VerifyStoredGlobalCascadeDictionaryAsync(f);
        }
        else
        {
            Assert.True(await Save(invalidParent));
            Assert.Equal(invalidParent, f.Get("config_page", pageId)["where_sql"]);
            var changed = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
            Assert.Null(NonRedundantReads.CompileFunctionStoredInt32Parent(changed,
                changed.ConfigTables.Single(table => table.Id == "11"), changed.ConfigPages.Single(item => item.Id == "32")));
        }

        Task<bool> Save(string where) => f.Session.InTransactionAsync(async () =>
        {
            var original = f.Get("config_page", pageId);
            var patch = Row(("where_sql", where));
            var updated = new Dictionary<string, object?>(original) { ["where_sql"] = where };
            await guard.BeforeWriteAsync(new(editor, "config_page", RecordMutationOperation.Update, pageId,
                f.Authorization.RequireAdministrator(), original, updated, patch.Keys.ToHashSet(StringComparer.Ordinal),
                f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", pageId, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", pageId, patch));
            return true;
        });
    }

    /// <summary>详情设置必须保留正在使用的唯一父值，批量换绑允许完成同一原操作。</summary>
    [Theory]
    [InlineData("List", 0, "mcp_hide")]
    [InlineData("SelectPage", 1, "batch_hide")]
    [InlineData("MultiSelectPage", 2, "mcp_delete")]
    [InlineData("MultiCheckBoxDatabase", 2, "retarget")]
    [InlineData("SelectPage", 1, "mcp_enable")]
    [InlineData("SelectPage", 1, "batch_hide", false)]
    [InlineData("List", 0, "mcp_hide", false, "bigint")]
    [InlineData("SelectPage", 1, "batch_hide", false, "bigint")]
    [InlineData("MultiSelectPage", 2, "mcp_delete", false, "bigint")]
    [InlineData("MultiCheckBoxDatabase", 2, "retarget", false, "bigint")]
    [InlineData("List", 0, "mcp_hide", false, "text")]
    [InlineData("SelectPage", 1, "batch_hide", false, "text")]
    [InlineData("MultiSelectPage", 2, "mcp_delete", false, "text")]
    [InlineData("MultiCheckBoxDatabase", 2, "retarget", false, "text")]
    [InlineData("List", 0, "mcp_hide", false, "bigint", "control")]
    [InlineData("List", 0, "batch_hide", false, "bigint", "overlay")]
    [InlineData("List", 0, "mcp_enable", false, "bigint", "split")]
    [InlineData("List", 0, "mcp_hide", false, "bigint", "cleared")]
    [InlineData("MultiCheckBoxDatabase", 2, "mcp_delete", false, "bigint", "control")]
    [InlineData("MultiCheckBoxDatabase", 2, "retarget", false, "bigint", "table")]
    [InlineData("MultiCheckBoxDatabase", 2, "mcp_hide", false, "bigint", "cleared")]
    [InlineData("List", 0, "dictionary_parent", false, "text")]
    [InlineData("SelectPage", 1, "dictionary_parent", false, "text")]
    [InlineData("MultiSelectPage", 2, "dictionary_parent", false, "text")]
    [InlineData("MultiCheckBoxDatabase", 2, "dictionary_parent", false, "text")]
    [InlineData("List", 0, "dictionary_other_parent", false, "bigint")]
    [InlineData("MultiCheckBoxDatabase", 2, "dictionary_other_parent", true, "bigint")]
    [InlineData("List", 0, "dictionary_exact_range", true, "bigint")]
    [InlineData("SelectPage", 1, "dictionary_exact_range", true, "bigint")]
    [InlineData("MultiSelectPage", 2, "dictionary_exact_range", true, "bigint")]
    [InlineData("MultiCheckBoxDatabase", 2, "dictionary_exact_range", true, "bigint")]
    [InlineData("MultiCheckBoxDatabase", 2, "dictionary_condition_and_exact_range", true, "bigint")]
    [InlineData("MultiCheckBoxDatabase", 2, "dictionary_exact_range", true, "int")]
    public async Task Function_details_preserve_a_unique_published_parent(string kind, int pageType, string edit,
        bool globalDictionary = true, string parentKey = "int", string bindingMode = "page")
    {
        using var f = new Fixture();
        AddCandidateCascadeDictionary(f, pageType, redundant: 1, crossTable: true);
        PublishStoredGlobalCascadeDictionary(f);
        if (!globalDictionary) f.Get("config_table", 11)["scope_kind"] = "";
        var (logicalType, physicalType) = parentKey switch
        {
            "bigint" => ("int64", "bigint"),
            "text" => ("string", "nvarchar"),
            _ => ("int32", "int")
        };
        if (parentKey != "int")
        {
            // 普通外键按父行主键读；独立文本级联从同一已发布祖先读取唯一业务键。
            f.Get("config_table", 13)["scope_kind"] = "";
            f.Add("config_column", Row(("id", 88L), ("yz_project_id", 1L), ("config_table_id", 13L),
                ("column_name", "yz_project_id"), ("logical_type", "int64")));
            f.Get("config_page", 36)["where_sql"] = "yz_project_id=@current_yz_project_id";
            f.Get("config_column", 83)["logical_type"] = logicalType;
            if (parentKey == "text")
            {
                f.Get("config_table", 11)["is_rongyu"] = 0;
                f.Get("config_column", 67)["logical_type"] = "string";
                f.Get("config_column", 84)["logical_type"] = "string";
            }
            else
            {
                f.Get("config_column", 63)["delete_no"] = DateTime.UtcNow;
                f.Get("config_page_column", 75)["delete_no"] = DateTime.UtcNow;
            }
        }
        f.Get("config_table", 10)["is_rongyu"] = 1;
        var source = f.Get("config_column", 20);
        var multi = kind is "MultiCheckBoxDatabase" or "MultiSelectPage";
        source["control_kind"] = kind;
        source["column_name"] = multi ? "department_ids" : "department_id";
        source["logical_type"] = multi ? "string" : "int64";
        source["column_type"] = multi ? "nvarchar" : "bigint";
        source["link_config_table_id"] = 11L;
        source["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"name"}""";
        f.Get("config_page_column", 40)["is_in_edit"] = 1;
        f.Get("config_page_column", 40)["is_in_grid"] = 0;
        if (bindingMode != "page")
        {
            if (bindingMode != "split")
                f.Get("config_page", 32)["where_sql"] = "yz_project_id=@current_yz_project_id";
            if (bindingMode == "split")
            {
                f.Add("config_column", Row(("id", 89L), ("yz_project_id", 1L), ("config_table_id", 11L),
                    ("column_name", "secondary_country_id"), ("logical_type", "int64"), ("link_config_table_id", 13L)));
            }
            var where = bindingMode == "split" ? "secondary_country_id=@parent_id" : "country_id=@parentId";
            if (bindingMode is "overlay" or "split")
                f.Get("config_page_column", 40)["control_detail"] = JsonSerializer.Serialize(new { whereSql = where });
            else
                source["control_detail"] = JsonSerializer.Serialize(new { tableId = "11", pageId = bindingMode == "table" ? "" : "32", whereSql = where });
            if (bindingMode == "cleared")
            {
                // 存在固定候选时显式空串清除表级条件，保留字面的 @parentId 不构成关系。
                f.Get("config_table", 12)["is_rongyu"] = 0;
                f.Get("config_page_column", 40)["control_detail"] = """{"whereSql":""}""";
                f.Get("config_page", 32)["where_sql"] = "yz_project_id=@current_yz_project_id AND name='@parentId'";
            }
        }
        // 角色字段使用原「关联表」，第二个字段使用显式表 ID，两者都可提供同一祖先值。
        f.Add("config_column", Row(("id", 22L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "review_country_id"), ("logical_type", logicalType), ("column_type", physicalType),
            ("join_table", "country"), ("link_config_table_id", null), ("control_kind", "Text"),
            ("is_virtual_column", 0), ("is_join_column", 0)));
        f.Add("config_column", Row(("id", 23L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "alternate_country_id"), ("logical_type", logicalType), ("column_type", physicalType), ("link_config_table_id", 13L)));
        f.Add("config_page_column", Row(("id", 42L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 22L), ("is_in_edit", 1), ("is_in_grid", 0)));
        f.Add("config_page_column", Row(("id", 43L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 23L), ("is_in_edit", 0), ("is_in_grid", 0)));
        if (parentKey == "int") await VerifyStoredGlobalCascadeDictionaryAsync(f);
        else
        {
            var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
            var dictionary = catalog.ConfigTables.Single(table => table.Id == "11");
            var dictionaryPage = catalog.ConfigPages.Single(item => item.Id == "32");
            var fixedWhere = bindingMode is "page" or "split" ? dictionaryPage.WhereSql : "country_id=@parentId";
            var condition = FixedConditionPlan.Compile(fixedWhere,
                RelationStorageColumns.ForTable(catalog, dictionary).Select(column => column.ColumnName));
            var binding = Assert.IsType<MultiTargetParentScope>(MultiTargetParentScope.Compile(catalog, dictionary, condition));
            Assert.Equal("13", binding.Parent.Id);
            Assert.Equal(parentKey == "text" ? "business_key" : null, binding.LogicalAlternateKey(catalog, dictionary)?.ColumnName);
        }

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var mcp = new McpPageColumnConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        if (edit is "dictionary_exact_range" or "dictionary_condition_and_exact_range")
        {
            // 普通字典与精确字典使用不同的发布证明，同次写入须校验最终配置。
            var dictionaryPage = f.Get("config_page", 32);
            dictionaryPage["exact_data_manage_match_field"] = "";
            var where = (string)dictionaryPage["where_sql"]!;
            var changedWhere = edit == "dictionary_exact_range" ? null : where + " AND name='启用'";
            var originalSnapshot = f.Snapshot();
            var conflict = await Assert.ThrowsAsync<BusinessRuleException>(() => SaveDictionary(changedWhere, "missing_match"));
            Assert.Contains("功能表页面 30", conflict.Message);
            Assert.Contains("字典页 32", conflict.Message);
            Assert.Equal(originalSnapshot, f.Snapshot());

            await SaveDictionary(changedWhere, "id");
            Assert.Equal(changedWhere ?? where, f.Get("config_page", 32)["where_sql"]);
            Assert.Equal("id", f.Get("config_page", 32)["exact_data_manage_match_field"]);
            await SaveDictionary(null, "");
            Assert.Equal("", f.Get("config_page", 32)["exact_data_manage_match_field"]);
            return;
        }
        if (edit is "dictionary_parent" or "dictionary_other_parent")
        {
            f.Get("config_page", 32)["exact_data_manage_match_field"] = "";
            var replacingWithRealParent = edit == "dictionary_other_parent";
            f.Add("config_column", Row(("id", 97L), ("config_table_id", 11L), ("yz_project_id", 1L),
                ("column_name", "next_parent_id"), ("logical_type", "int64"), ("column_type", "bigint"),
                ("link_config_table_id", replacingWithRealParent ? 12L : null)));
            await SaveDictionary("yz_project_id=@current_yz_project_id AND country_id=@parentId AND name='启用'");
            var originalSnapshot = f.Snapshot();
            const string alternate = "yz_project_id=@current_yz_project_id AND next_parent_id=@parent_id";
            var conflict = await Assert.ThrowsAsync<BusinessRuleException>(() => SaveDictionary(alternate));
            Assert.Contains("功能表页面 30", conflict.Message);
            Assert.Contains((string)source["column_name"]!, conflict.Message);
            Assert.Contains("字典页 32", conflict.Message);
            Assert.Equal(originalSnapshot, f.Snapshot());

            if (replacingWithRealParent)
            {
                // 同一个功能页已有与新字典父表对应的唯一输入时可以切换。
                f.Add("config_column", Row(("id", 98L), ("config_table_id", 10L), ("yz_project_id", 1L),
                    ("column_name", "office_id"), ("logical_type", "int64"), ("column_type", "bigint"),
                    ("link_config_table_id", 12L)));
                f.Add("config_page_column", Row(("id", 99L), ("config_page_id", 30L), ("config_column_id", 98L),
                    ("yz_project_id", 1L), ("is_in_edit", 1)));
                await SaveDictionary(alternate);
                Assert.Equal(alternate, f.Get("config_page", 32)["where_sql"]);
            }
            return;
        }

        var before = f.Snapshot();
        if (bindingMode == "cleared")
        {
            await Change();
            Assert.Equal(0, f.Get("config_page_column", 42)["is_in_edit"]);
            return;
        }
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(Change);
        Assert.Contains("页面 30", failure.Message);
        Assert.Contains("唯一", failure.Message);
        Assert.Contains((string)source["column_name"]!, failure.Message);
        Assert.Equal(before, f.Snapshot());

        var page = await workbench.PageFieldsAsync("30");
        await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[]
        {
            new { id = "42", isInEdit = 0 },
            new { id = "43", isInEdit = 1 }
        }), page.Revision);
        Assert.Equal(0, f.Get("config_page_column", 42)["is_in_edit"]);
        Assert.Equal(1, f.Get("config_page_column", 43)["is_in_edit"]);
        page = await workbench.PageFieldsAsync("30");
        await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[]
        {
            new { id = "40", isInEdit = 0 },
            new { id = "43", isInEdit = 0 }
        }), page.Revision);

        Task SaveDictionary(string? where, string? exactMatch = null) => f.Session.InTransactionAsync(async () =>
        {
            var original = f.Get("config_page", 32);
            var patch = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (where is not null) patch["where_sql"] = where;
            if (exactMatch is not null) patch["exact_data_manage_match_field"] = exactMatch;
            var updated = new Dictionary<string, object?>(original);
            foreach (var (key, value) in patch) updated[key] = value;
            var editor = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6191173858623488").Id;
            await guard.BeforeWriteAsync(new(editor, "config_page", RecordMutationOperation.Update, 32,
                f.Authorization.RequireAdministrator(), original, updated, patch.Keys.ToHashSet(StringComparer.Ordinal),
                f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", 32, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", 32, patch));
            return true;
        });

        async Task Change()
        {
            switch (edit)
            {
                case "mcp_hide":
                    await mcp.UpdateAsync("42", JsonSerializer.SerializeToElement(new { isInEdit = 0 }), default);
                    break;
                case "mcp_delete":
                    await mcp.DeleteAsync("42", default);
                    break;
                case "mcp_enable":
                    await mcp.UpdateAsync("43", JsonSerializer.SerializeToElement(new { isInEdit = 1 }), default);
                    break;
                case "batch_hide":
                    var initial = await workbench.PageFieldsAsync("30");
                    await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[] { new { id = "42", isInEdit = 0 } }),
                        initial.Revision);
                    break;
                default:
                    await f.Session.InTransactionAsync(async () =>
                    {
                        var original = f.Get("config_column", 22);
                        var patch = Row(("link_config_table_id", 12L));
                        var merged = new Dictionary<string, object?>(original) { ["link_config_table_id"] = 12L };
                        var editor = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6217714881724416").Id;
                        await guard.BeforeWriteAsync(new(editor, "config_column", RecordMutationOperation.Update, 22,
                            f.Authorization.RequireAdministrator(), original, merged, patch.Keys.ToHashSet(StringComparer.Ordinal),
                            f.Session.CurrentTransaction!));
                        return await f.Store.UpdateAsync("config_column", 22, patch) == 1;
                    });
                    break;
            }
        }
    }

    /// <summary>使用真实物理项目列、业务祖先键、唯一索引和实际字典层。</summary>
    private static void PublishStoredGlobalCascadeDictionary(Fixture f, bool intLeaf = false, bool textParent = false)
    {
        f.Get("config_table", 10)["is_function_table"] = 1;
        f.Get("config_table", 11)["scope_kind"] = "global";
        f.Get("config_column", 61)["is_db_not_null"] = 1;
        f.Get("config_table", 12)["is_rongyu"] = 1;
        f.Get("config_table", 13)["is_rongyu"] = 1;
        f.Get("config_page", 32)["where_sql"] = "yz_project_id=@current_yz_project_id AND country_id=@parentId";
        f.Get("config_page", 35)["where_sql"] = "yz_project_id=@current_yz_project_id";
        f.Get("config_page", 36)["where_sql"] = "status=1";
        f.Get("config_table", 13)["scope_kind"] = "global";
        foreach (var (id, owner) in new[] { (81L, 11L), (82L, 12L) })
            AddColumn(id, owner, "yz_project_id", "int64");
        var parentType = textParent ? "string" : "int32";
        AddColumn(83, 11, "country_id", parentType, link: 13L);
        AddColumn(84, 13, "business_key", parentType, required: true);
        AddColumn(85, 13, "status", "int32");
        f.Get("config_column", 67)["logical_type"] = parentType;
        if (textParent)
        {
            f.Get("config_table", 10)["is_function_table"] = 0;
            f.Get("config_table", 13)["scope_kind"] = null;
            AddColumn(92, 13, "yz_project_id", "int64");
            f.Get("config_page", 32)["exact_data_manage_match_field"] = "id";
            f.Get("config_page", 36)["where_sql"] = "yz_project_id=@current_yz_project_id AND status=1";
        }
        f.Get("config_column", 67)["link_config_table_id"] = 13L;
        f.Get("config_column", 63)["control_detail"] =
            """{"sourceMode":"crossTable","levels":[{"table":"country","idField":"business_key"},{"table":"office","parentField":"parent_id"}]}""";
        f.Add("config_index", Row(("id", 86L), ("config_table_id", 13L), ("yz_project_id", 1L),
            ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 87L), ("config_index_id", 86L), ("config_column_id", 84L), ("yz_project_id", 1L)));
        if (intLeaf)
        {
            // 末级也使用真正的非空 INT 业务键，名称仍由原级联映射发布。
            AddColumn(88, 12, "office_key", "int32", required: true);
            f.Add("config_index", Row(("id", 89L), ("config_table_id", 12L), ("yz_project_id", 1L),
                ("is_unique", 1), ("is_enabled", 1)));
            f.Add("config_index_column", Row(("id", 91L), ("config_index_id", 89L), ("config_column_id", 88L), ("yz_project_id", 1L)));
            var cascade = f.Get("config_column", 63);
            cascade["logical_type"] = "int32";
            cascade["column_type"] = "int";
            cascade["control_detail"] =
                """{"sourceMode":"crossTable","levels":[{"table":"country","idField":"business_key"},{"table":"office","idField":"office_key","parentField":"parent_id"}]}""";
        }

        void AddColumn(long id, long table, string name, string type, long? link = null, bool required = false) =>
            f.Add("config_column", Row(("id", id), ("config_table_id", table), ("yz_project_id", 1L),
                ("column_name", name), ("logical_type", type), ("link_config_table_id", link), ("is_db_not_null", required ? 1 : 0)));
    }

    /// <summary>确认字典夹具通过下发的实际范围证明，失败不能被显示校验误报。</summary>
    private static async Task VerifyStoredGlobalCascadeDictionaryAsync(Fixture f, bool textParent = false)
    {
        var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
        var dictionary = catalog.ConfigTables.Single(table => table.Id == "11");
        var page = catalog.ConfigPages.Single(item => item.Id == "32");
        if (textParent)
        {
            Assert.True(GlobalCrossTableTarget.HasExactStoredTextParent(catalog, dictionary, page));
            var scope = Assert.IsType<MultiTargetParentScope>(GlobalCrossTableTarget.ExactPageParent(catalog, dictionary, page));
            Assert.False(scope.Global);
            var path = RedundantSharedParents.Compile(catalog, dictionary.Id, page.Id)[scope.Target.Id];
            Assert.True(path.Levels[^1].TextKey);
            Assert.Equal("business_key", path.Levels[^1].KeyColumn);
            return;
        }
        var intScope = NonRedundantReads.CompileFunctionStoredInt32Parent(catalog, dictionary, page);
        Assert.Equal("business_key", intScope?.StoredCrossInt32Key?.ColumnName);
    }

    /// <summary>给候选页登记可发布的自树或跨表级联与真实页面字段。</summary>
    private static void AddCandidateCascadeDictionary(Fixture f, int pageType, int redundant, bool crossTable, bool textKey = false)
    {
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Get("config_page", 32)["type"] = pageType;
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        f.Get("config_table", 11)["is_rongyu"] = redundant;
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "office")));
        f.Add("config_page", Row(("id", 35L), ("yz_project_id", 1L), ("config_table_id", 12L), ("yz_admin_type_id", 90L)));
        f.Add("config_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "id"), ("logical_type", "int64"), ("is_db_not_null", 1)));
        f.Add("config_column", Row(("id", 66L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "name"), ("logical_type", "string")));
        f.Add("config_column", Row(("id", 67L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "parent_id"), ("logical_type", "int64")));
        AddSelectionProjection(f, 72, 35, 66);
        AddSelectionProjection(f, 73, 35, 67);
        if (crossTable)
        {
            f.Add("config_table", Row(("id", 13L), ("yz_project_id", 1L), ("table_name", "country")));
            f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 13L), ("yz_admin_type_id", 90L)));
            f.Add("config_column", Row(("id", 68L), ("yz_project_id", 1L), ("config_table_id", 13L),
                ("column_name", "id"), ("logical_type", "int64"), ("is_db_not_null", 1)));
            f.Add("config_column", Row(("id", 69L), ("yz_project_id", 1L), ("config_table_id", 13L),
                ("column_name", "name"), ("logical_type", "string")));
            AddSelectionProjection(f, 74, 36, 69);
        }
        var cascadeDetail = crossTable
            ? """{"sourceMode":"crossTable","levels":[{"table":"country"},{"table":"office","parentField":"parent_id"}]}"""
            : """{"sourceMode":"selfTree","selfTree":{"table":"office","parentField":"parent_id"}}""";
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "office_id"), ("logical_type", textKey ? "string" : "int64"),
            ("column_type", textKey ? "nvarchar" : "bigint"), ("control_kind", "CascadeTree"),
            ("control_detail", cascadeDetail), ("is_virtual_column", 0), ("is_join_column", 0)));
        AddSelectionProjection(f, 75, 32, 63);
    }

    /// <summary>改型后按实际目标与继承结果复核附加条件，保留边界内的字段修改。</summary>
    [Theory]
    [InlineData("List", 0, false, "int64", "bigint", "score>=2147483648", "column_type", "int", "int32")]
    [InlineData("SelectPage", 1, true, "int64", "bigint", "score=1", "logical_type", "string", "string")]
    [InlineData("MultiSelectPage", 2, false, "int64", "bigint", "score=@current_store_id", "logical_type", "bool", "bool")]
    [InlineData("MultiCheckBoxDatabase", 0, true, "string", "nvarchar", "score='甲'", "control_kind", "FileLibrary", "string")]
    public async Task Relation_condition_rejects_incompatible_target_column_shape(string kind, int pageType, bool overlay,
        string logical, string physical, string where, string field, string replacement, string expectedType)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Get("config_page", 32)["type"] = pageType;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "score"), ("logical_type", logical), ("column_type", physical), ("control_kind", "Text")));
        var source = f.Get("config_column", 20);
        source["control_kind"] = kind;
        var multiple = kind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        source["column_name"] = multiple ? "department_ids" : "department_id";
        source["logical_type"] = multiple ? "string" : "int64";
        source["column_type"] = multiple ? "nvarchar" : "bigint";
        string Detail(string condition) => JsonSerializer.Serialize(new { pageId = "32", whereSql = condition });
        source["control_detail"] = Detail(overlay ? "" : where);
        if (overlay) f.Get("config_page_column", 40)["control_detail"] = Detail(where);

        var before = f.Snapshot();
        Task<bool> Save() => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { [field] = replacement };
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 63, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 63, patch));
            return true;
        });
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save());
        Assert.Contains("附加条件", error.Message);
        Assert.Contains("score", error.Message);
        Assert.Contains(overlay ? "页面 30 的字段覆盖" : "字段 department", error.Message);
        Assert.Equal(before, f.Snapshot());

        // 可兼容的比较和字符串中的同名文字均可保留。
        var compatible = field == "column_type" ? "score>=1 AND name=@old_legacy_variable" : "name='score'";
        var control = overlay ? f.Get("config_page_column", 40) : f.Get("config_column", 20);
        control["control_detail"] = Detail(compatible);
        await Save();
        Assert.Equal(expectedType, f.Get("config_column", 63)["logical_type"]);
        Assert.Equal(Detail(compatible), control["control_detail"]);
    }

    /// <summary>候选的表单变量改动任一端都要重新核对类型，避免保存后才发现无法生成。</summary>
    [Theory]
    [InlineData("List", 0, false, false)]
    [InlineData("List", 0, true, true)]
    [InlineData("SelectPage", 1, true, false)]
    [InlineData("SelectPage", 1, false, true)]
    [InlineData("MultiSelectPage", 2, false, false)]
    [InlineData("MultiSelectPage", 2, true, true)]
    [InlineData("MultiCheckBoxDatabase", 0, true, false)]
    [InlineData("MultiCheckBoxDatabase", 0, false, true)]
    public async Task Relation_form_condition_protects_either_operand_type(string kind, int pageType, bool overlay, bool changeSource)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Get("config_page", 32)["type"] = pageType;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "score"), ("logical_type", "int64"), ("column_type", "bigint"), ("control_kind", "Text")));
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "store_rank"), ("logical_type", "int64"), ("column_type", "bigint"), ("control_kind", "Text")));
        f.Add("config_page_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_column_id", 64L),
            ("config_page_id", 30L), ("is_in_edit", 1)));
        var source = f.Get("config_column", 20);
        var multiple = kind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        source["column_name"] = multiple ? "department_ids" : "department_id";
        source["control_kind"] = kind;
        source["logical_type"] = multiple ? "string" : "int64";
        source["column_type"] = multiple ? "nvarchar" : "bigint";
        var path = overlay ? "actualTable.storeRank" : "storeRank";
        var condition = $"score=@formParameters.{path} AND name='store_rank'";
        string Detail(string whereSql) => JsonSerializer.Serialize(new { pageId = "32", whereSql });
        source["control_detail"] = Detail(overlay ? "" : condition);
        var binding = overlay ? f.Get("config_page_column", 40) : source;
        if (overlay) binding["control_detail"] = Detail(condition);
        var changed = changeSource ? 64L : 63L;

        Task<bool> Save(string type) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["logical_type"] = type };
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", changed, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", changed, patch));
            return true;
        });
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("string"));
        Assert.Contains("表单", error.Message);
        Assert.Contains(changeSource ? "store_rank" : "score", error.Message);
        Assert.Contains(overlay ? "页面 30 的字段覆盖" : "字段 department", error.Message);
        Assert.Equal(before, f.Snapshot());

        // 两种整数仍使用同类表单参数，原明细不需要重写。
        await Save("int32");
        Assert.Equal("int32", f.Get("config_column", changed)["logical_type"]);
        Assert.Equal(Detail(condition), binding["control_detail"]);
    }

    /// <summary>候选附加条件的来源类型在工作台和普通配置保存时都能提前提示。</summary>
    [Theory]
    [InlineData("List", 0, "table")]
    [InlineData("List", 0, "page")]
    [InlineData("List", 0, "batch")]
    [InlineData("SelectPage", 1, "table")]
    [InlineData("SelectPage", 1, "page")]
    [InlineData("SelectPage", 1, "batch")]
    [InlineData("MultiSelectPage", 2, "table")]
    [InlineData("MultiSelectPage", 2, "page")]
    [InlineData("MultiSelectPage", 2, "batch")]
    [InlineData("MultiCheckBoxDatabase", 0, "table")]
    [InlineData("MultiCheckBoxDatabase", 0, "page")]
    [InlineData("MultiCheckBoxDatabase", 0, "batch")]
    public async Task Relation_form_configuration_checks_declared_operand_before_commit(string kind, int pageType, string entry)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Get("config_page", 32)["type"] = pageType;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "score"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "form_rank"), ("logical_type", "string")));
        f.Add("config_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "approved_rank"), ("logical_type", "int32")));
        // 同名目标字段不属于来源表单，不能用来证明表单参数类型。
        f.Add("config_column", Row(("id", 66L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "form_rank"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 67L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "_"), ("logical_type", "string")));
        var multiple = kind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        var physical = multiple ? "nvarchar" : "bigint";
        var name = multiple ? "department_ids" : "department_id";
        var source = f.Get("config_column", 20);
        source["column_name"] = name;
        source["control_kind"] = kind;
        source["logical_type"] = multiple ? "string" : "int64";
        source["column_type"] = physical;
        string Detail(string whereSql) => JsonSerializer.Serialize(new { tableId = "11", pageId = "32", whereSql });
        source["control_detail"] = Detail("score>=1");
        var before = f.Snapshot();
        if (entry == "batch")
        {
            var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
            JsonElement Request(string candidate, string pendingType) => JsonSerializer.SerializeToElement(new { config_table_id = "10",
                content = JsonSerializer.Serialize(new object[] {
                    new { name = "部门", columnName = "chosen_" + name, columnType = physical, columnLength = multiple ? "500" : "",
                        controlKind = kind, controlDetail = JsonSerializer.Deserialize<JsonElement>(Detail(candidate)) },
                    new { name = "本批顺序", columnName = "pending_rank", columnType = pendingType, controlKind = "Text" }
                }) });
            foreach (var (request, field) in new[] {
                (Request("score=@formParameters.formRank", "int"), "form_rank"),
                (Request("score=@formParameters.actualTable.pendingRank", "nvarchar"), "pending_rank")
            })
            {
                var preview = await workbench.PreviewBatchColumnsAsync(request);
                Assert.False(preview.Valid);
                var error = Assert.Single(preview.Rows[0].Errors);
                Assert.Equal("controlDetail", error.Field);
                Assert.Contains(field, error.Message);
                Assert.Contains("score", error.Message);
                await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(request));
                Assert.Equal(before, f.Snapshot());
            }
            var valid = Request("score=@formParameters.actualTable.pendingRank", "int");
            Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
            await workbench.SaveBatchColumnsAsync(valid);
            Assert.Contains(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == "pending_rank");
            return;
        }

        var (table, id) = entry == "page" ? ("config_page_column", 40L) : ("config_column", 20L);
        Task<bool> Save(string condition) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = Detail(condition) };
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });
        var conflict = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("score=@formParameters.actualTable.formRank"));
        Assert.Contains("form_rank", conflict.Message);
        Assert.Contains("score", conflict.Message);
        Assert.Equal(before, f.Snapshot());
        var wrongOwner = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("score=@formParameters.department.approvedRank"));
        Assert.Contains("当前表", wrongOwner.Message);
        Assert.Equal(before, f.Snapshot());
        var good = "score=@formParameters.approvedRank";
        await Save(good);
        Assert.Equal(Detail(good), f.Get(table, id)["control_detail"]);
    }

    /// <summary>已有表单引用会保护原字段和当前候选页的有效映射。</summary>
    [Theory]
    [InlineData("List", 0, false, false)]
    [InlineData("List", 0, true, true)]
    [InlineData("SelectPage", 1, true, false)]
    [InlineData("SelectPage", 1, false, true)]
    [InlineData("MultiSelectPage", 2, false, false)]
    [InlineData("MultiSelectPage", 2, true, true)]
    [InlineData("MultiCheckBoxDatabase", 0, true, false)]
    [InlineData("MultiCheckBoxDatabase", 0, false, true)]
    public async Task Relation_form_reference_protects_source_field_and_mapping(string kind, int pageType, bool overlay, bool mapping)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Get("config_page", 32)["type"] = pageType;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "score"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 10L), ("is_join_column", 0),
            ("is_virtual_column", 0), ("column_name", "store_rank"), ("logical_type", "int32"), ("control_kind", "Text")));
        f.Add("config_page_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 64L), ("is_in_grid", 0), ("is_in_edit", 1)));
        var source = f.Get("config_column", 20);
        var multiple = kind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        source["column_name"] = multiple ? "department_ids" : "department_id";
        source["control_kind"] = kind;
        source["logical_type"] = multiple ? "string" : "int64";
        var control = f.Get("config_page_column", 40);
        control["is_in_edit"] = 1;
        var variable = overlay ? "@formParameters.actualTable.storeRank" : "@formParameters.storeRank";
        string Detail(string whereSql) => JsonSerializer.Serialize(new { tableId = "11", pageId = "32", whereSql });
        source["control_detail"] = Detail(overlay ? "score>=1" : "score=" + variable);
        if (overlay) control["control_detail"] = Detail("score=" + variable);

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var actor = f.Authorization.RequireAdministrator();
        var table = mapping ? "config_page_column" : "config_column";
        var id = mapping ? 65L : 64L;
        var platformId = mapping ? "6218035521716224" : "6217714881724416";
        var page = f.Registry.Platform.ConfigPages.First(candidate => candidate.ConfigTableId == platformId).Id;
        Task<bool> Save(RecordMutationOperation operation, Dictionary<string, object?> patch, long? entryId = null) => f.Session.InTransactionAsync(async () =>
        {
            var recordId = entryId ?? id;
            var previous = f.Get(table, recordId);
            var current = new Dictionary<string, object?>(previous);
            foreach (var field in patch) current[field.Key] = field.Value;
            await guard.BeforeWriteAsync(new(page, table, operation, recordId, actor, previous, current,
                patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            return await f.Store.UpdateAsync(table, recordId, patch) == 1;
        });
        var before = f.Snapshot();
        var change = mapping ? new Dictionary<string, object?> { ["is_in_edit"] = 0 } : new() { ["column_name"] = "renamed_rank" };
        foreach (var (operation, values) in new[] {
            (RecordMutationOperation.Update, change),
            (RecordMutationOperation.Delete, new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow })
        })
        {
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(operation, values));
            Assert.Contains("表单字段 store_rank", failure.Message);
            Assert.Contains(mapping || overlay ? "页面 30" : "字段 department", failure.Message);
            Assert.Equal(before, f.Snapshot());
        }
        if (mapping)
        {
            var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
            var fields = await workbench.PageFieldsAsync("30");
            var patch = JsonSerializer.SerializeToElement(new[] { new { id = "65", isInEdit = 0 } });
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(patch, fields.Revision));
            Assert.Contains("表单字段 store_rank", failure.Message);
            Assert.Equal(before, f.Snapshot());
            f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 10L)));
            f.Add("config_page_column", Row(("id", 68L), ("yz_project_id", 1L), ("config_page_id", 36L),
                ("config_column_id", 64L), ("is_in_grid", 0), ("is_in_edit", 1)));
            Assert.True(await Save(RecordMutationOperation.Update, change, 68L));
        }
        // 同名文字仍留在原条件中，只有实际变量需要先解除绑定。
        f.Get(overlay ? "config_page_column" : "config_column", overlay ? 40L : 20L)["control_detail"] = Detail($"name='{variable}'");
        Assert.True(await Save(RecordMutationOperation.Update, change));
    }

    /// <summary>改名使用真实旧表名迁移候选表单槽，值文字、扁平路径和历史明细保持。</summary>
    [Theory]
    [InlineData("List", false)]
    [InlineData("SelectPage", false)]
    [InlineData("MultiSelectPage", false)]
    [InlineData("MultiCheckBoxDatabase", false)]
    [InlineData("MultiCheckBoxDatabase", true)]
    public async Task Relation_form_table_rename_updates_only_its_nested_slots(string kind, bool legacy)
    {
        using var f = new Fixture();
        const string previousName = "actual_table";
        const string currentName = "renamed_table";
        const string oldCondition = "score >= @formParameters.actualTable.storeRank AND score>@formParameters.storeRank AND name='@formParameters.actualTable.storeRank'";
        const string newCondition = "score >= @formParameters.renamedTable.storeRank AND score>@formParameters.storeRank AND name='@formParameters.actualTable.storeRank'";
        string Detail(string where) => legacy ? $"旧标题;复选; {where} ; name DESC" :
            JsonSerializer.Serialize(new { pageId = "32", whereSql = where, buttonText = "@formParameters.actualTable.storeRank" });
        f.Get("config_column", 20)["control_kind"] = kind;
        f.Get("config_column", 20)["control_detail"] = Detail(oldCondition);
        f.Get("config_page_column", 40)["control_detail"] = Detail(oldCondition);
        f.Add("config_page_column", Row(("id", 41L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 30L), ("control_detail", Detail(oldCondition)), ("delete_no", DateTime.UtcNow)));
        f.Add("config_column", Row(("id", 21L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "other_relation_id"), ("control_kind", kind), ("control_detail", Detail(oldCondition))));
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("delete_no", DateTime.UtcNow)));
        f.Add("config_page_column", Row(("id", 44L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 36L), ("control_detail", Detail(oldCondition))));

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var page = f.Registry.Platform.ConfigPages.First(candidate => candidate.ConfigTableId == "6191080026669056").Id;
        var actor = f.Authorization.RequireAdministrator();
        Task<bool> Rename(bool failAtEnd = false) => f.Session.InTransactionAsync(async () =>
        {
            var original = new Dictionary<string, object?> { ["table_name"] = previousName, ["is_rongyu"] = 1 };
            var current = new Dictionary<string, object?>(original) { ["table_name"] = currentName };
            var patch = new Dictionary<string, object?> { ["table_name"] = currentName };
            await guard.BeforeWriteAsync(new(page, "config_table", RecordMutationOperation.Update, 10L, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_table", 10L, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_table", 10L, patch));
            if (failAtEnd) throw new InvalidOperationException("模拟保存末段失败");
            return true;
        });
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Rename(failAtEnd: true));
        Assert.Equal("模拟保存末段失败", failure.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await Rename());
        Assert.Equal(currentName, f.Get("config_page", 30)["config_table_table_name"]);
        Assert.Equal(Detail(newCondition), f.Get("config_column", 20)["control_detail"]);
        Assert.Equal(Detail(newCondition), f.Get("config_page_column", 40)["control_detail"]);
        Assert.Equal(Detail(oldCondition), f.Get("config_page_column", 41)["control_detail"]);
        Assert.Equal(Detail(oldCondition), f.Get("config_page_column", 44)["control_detail"]);
        Assert.Equal(Detail(oldCondition), f.Get("config_column", 21)["control_detail"]);
    }

    /// <summary>目标字典改名后，原候选仍绑定同一表和候选页。</summary>
    [Theory]
    [InlineData("List", 0, "json")]
    [InlineData("SelectPage", 1, "json")]
    [InlineData("MultiSelectPage", 2, "json")]
    [InlineData("MultiCheckBoxDatabase", 0, "json")]
    [InlineData("MultiCheckBoxDatabase", 0, "legacy")]
    [InlineData("List", 0, "implicit")]
    [InlineData("MultiCheckBoxDatabase", 0, "implicit")]
    public async Task Relation_dictionary_rename_preserves_the_bound_target(string kind, int pageType, string format)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Get("config_page", 32)["type"] = pageType;
        const string oldName = "department";
        const string newName = "division";
        string Detail(string tableName) => JsonSerializer.Serialize(new
            { tableId = "11", table = tableName, pageId = "32", whereSql = "name='department'", buttonText = "department" });
        var originalDetail = format switch { "json" => Detail(oldName), "legacy" => oldName, _ => "" };
        var expectedDetail = format switch { "json" => Detail(newName), "legacy" => newName, _ => "" };
        var multiple = kind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        var source = f.Get("config_column", 20);
        source["column_name"] = multiple ? "department_ids" : "department_id";
        source["logical_type"] = multiple ? "string" : "int64";
        source["column_type"] = multiple ? "nvarchar" : "bigint";
        source["control_kind"] = kind;
        source["control_detail"] = originalDetail;
        source["join_table"] = format == "json" ? oldName : "";
        f.Get("config_page_column", 40)["control_detail"] = Detail(oldName);
        f.Add("config_page_column", Row(("id", 41L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 30L), ("control_detail", Detail(oldName)), ("delete_no", DateTime.UtcNow)));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "another_dictionary")));
        var unrelated = JsonSerializer.Serialize(new { tableId = "12", whereSql = "name='department'" });
        f.Add("config_column", Row(("id", 23L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "unrelated_id"), ("control_kind", "List"), ("control_detail", unrelated)));

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var configPage = f.Registry.Platform.ConfigPages.First(candidate => candidate.ConfigTableId == "6191080026669056").Id;
        var actor = f.Authorization.RequireAdministrator();
        Task<bool> Rename(bool failAtEnd = false) => f.Session.InTransactionAsync(async () =>
        {
            var original = new Dictionary<string, object?> { ["table_name"] = oldName, ["is_rongyu"] = 1 };
            var current = new Dictionary<string, object?>(original) { ["table_name"] = newName };
            var patch = new Dictionary<string, object?> { ["table_name"] = newName };
            await guard.BeforeWriteAsync(new(configPage, "config_table", RecordMutationOperation.Update, 11L, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_table", 11L, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_table", 11L, patch));
            if (failAtEnd) throw new InvalidOperationException("模拟目标改名末段失败");
            return true;
        });
        var before = f.Snapshot();
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => Rename(failAtEnd: true));
        Assert.Equal("模拟目标改名末段失败", failed.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await Rename());
        Assert.Equal(newName, f.Get("config_page", 32)["config_table_table_name"]);
        Assert.Equal(expectedDetail, f.Get("config_column", 20)["control_detail"]);
        Assert.Equal(format == "legacy" ? "" : newName, f.Get("config_column", 20)["join_table"]);
        Assert.Equal(Detail(newName), f.Get("config_page_column", 40)["control_detail"]);
        Assert.Equal(Detail(oldName), f.Get("config_page_column", 41)["control_detail"]);
        Assert.Equal(unrelated, f.Get("config_column", 23)["control_detail"]);

        // 模拟原字段和页面明细再次保存，验证目标仍可通过正常配置入口解析。
        await f.Session.InTransactionAsync(async () =>
        {
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20L,
                new() { ["control_detail"] = expectedDetail }));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40L,
                new() { ["control_detail"] = Detail(newName) }));
            return true;
        });
    }

    /// <summary>改名保持普通联接的实际目标，包含中间表、约定外键和原关联页。</summary>
    [Theory]
    [InlineData(1, "convention", false)]
    [InlineData(1, "convention", true)]
    [InlineData(0, "convention", false)]
    [InlineData(0, "convention", true)]
    [InlineData(1, "named", true)]
    [InlineData(0, "page", false)]
    public async Task Dictionary_rename_preserves_published_ordinary_join(int storage, string binding, bool throughBridge)
    {
        using var f = new Fixture();
        const string oldName = "lookup_code";
        const string newName = "renamed_lookup";
        f.Get("config_table", 10)["is_rongyu"] = storage;
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", oldName), ("is_rongyu", 1)));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "bridge"), ("is_rongyu", 1)));
        f.Add("config_table", Row(("id", 13L), ("yz_project_id", 2L), ("table_name", oldName), ("is_rongyu", 1)));
        foreach (var table in new[] { 10L, 11L, 12L })
        {
            Field(table * 10 + 1, table, "id", "int64");
            Field(table * 10 + 2, table, "yz_project_id", "int64");
        }
        Field(113, 11, "name", "string");
        f.Add("config_page", Row(("id", 31L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("config_table_table_name", oldName)));
        var keyName = binding == "convention" ? oldName + "_id" : "choice_id";
        var foreign = Field(125, throughBridge ? 12L : 10L, keyName, "int64");
        if (throughBridge) Field(105, 10L, "bridge_id", "int64")["link_config_table_id"] = 12L;
        if (binding != "convention") foreign["join_table"] = oldName;
        if (binding == "named") foreign["control_detail"] = Detail(oldName);
        if (binding == "page") foreign["link_config_page_id"] = 31L;
        var alias = (throughBridge ? " BrIdGe_ID." : " ") + keyName.ToUpperInvariant() + ".NaMe ";
        var projection = Field(106, 10L, "lookup_name", "string");
        projection["is_join_column"] = 1;
        projection["column_full_name"] = alias;
        var unused = Field(126, 12L, throughBridge ? "unrelated_id" : keyName, "int64");
        unused["join_table"] = oldName;
        Field(127, 12L, "other_project_id", "int64", 2)["join_table"] = oldName;
        var conflicting = Field(128, 10L, "conflicting_id", "int64");
        conflicting["join_table"] = oldName;
        conflicting["link_config_table_id"] = 12L;
        var deleted = Field(129, 10L, "deleted_id", "int64");
        deleted["join_table"] = oldName;
        deleted["delete_no"] = DateTime.UtcNow;

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var pageId = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6191080026669056").Id;
        var actor = f.Authorization.RequireAdministrator();
        var originalCatalog = await metadata.LoadProjectAsync("1");
        RequirePublication(originalCatalog);
        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Rename(failAtEnd: true));
        Assert.Equal("模拟改名事务末段失败", failure.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await Rename());

        var saved = f.Get("config_column", 125L);
        Assert.Equal(keyName, saved["column_name"]);
        Assert.Equal(alias, f.Get("config_column", 106L)["column_full_name"]);
        if (binding == "convention")
            Assert.Equal(11L, SqlRowStore.Id(saved, "link_config_table_id"));
        else
            Assert.Equal(newName, saved["join_table"]);
        if (binding == "named") Assert.Equal(Detail(newName), saved["control_detail"]);
        if (binding == "page") Assert.Equal(31L, SqlRowStore.Id(saved, "link_config_page_id"));
        foreach (var id in new[] { 126L, 127L, 128L, 129L }) Assert.Equal(oldName, f.Get("config_column", id)["join_table"]);
        Assert.Equal(newName, f.Get("config_page", 31L)["config_table_table_name"]);

        // 即使旧表名后来分给另一张表，原联接也继续跟随原目标 ID。
        f.Add("config_table", Row(("id", 14L), ("yz_project_id", 1L), ("table_name", oldName), ("is_rongyu", 1)));
        var currentCatalog = await metadata.LoadProjectAsync("1");
        RequirePublication(currentCatalog);
        var tables = currentCatalog.ConfigTables.ToDictionary(table => table.Id);
        var pages = currentCatalog.ConfigPages.ToDictionary(page => page.Id);
        Assert.Contains("106", ConfigurationReferenceRules.FindRelationConsumers(currentCatalog.ConfigColumns,
            tables, pages, new(ConfigurationRelationReferenceKind.Table, "11")));
        Assert.DoesNotContain("106", ConfigurationReferenceRules.FindRelationConsumers(currentCatalog.ConfigColumns,
            tables, pages, new(ConfigurationRelationReferenceKind.Table, "14")));
        if (storage == 1) Assert.Contains(newName, RelationMaintenanceCatalog.Compile(currentCatalog).MixedTargets);

        static string Detail(string table) => JsonSerializer.Serialize(new { table, buttonText = "lookup_code" });

        Task<bool> Rename(bool failAtEnd = false) => f.Session.InTransactionAsync(async () =>
        {
            var original = Row(("table_name", oldName), ("is_rongyu", 1));
            var current = Row(("table_name", newName), ("is_rongyu", 1));
            var patch = Row(("table_name", newName));
            await guard.BeforeMutationAsync(new(pageId, "config_table", RecordMutationOperation.Update, actor, f.Session.CurrentTransaction!));
            await guard.BeforeWriteAsync(new(pageId, "config_table", RecordMutationOperation.Update, 11L, actor, original, current,
                patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_table", 11L, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_table", 11L, patch));
            if (failAtEnd) throw new InvalidOperationException("模拟改名事务末段失败");
            return true;
        });

        Dictionary<string, object?> Field(long id, long table, string name, string type, long project = 1)
        {
            var row = Row(("id", id), ("yz_project_id", project), ("config_table_id", table), ("column_name", name),
                ("logical_type", type), ("column_type", type == "string" ? "nvarchar" : "bigint"),
                ("column_length", type == "string" ? "60" : ""), ("control_kind", "Text"),
                ("is_db_not_null", name == "id" ? 1 : 0));
            f.Add("config_column", row);
            return row;
        }

        static void RequirePublication(MetadataCatalog catalog) => NonRedundantReads.RequireJoinProjection(catalog,
            catalog.ConfigTables.Single(table => table.Id == "10"), catalog.ConfigColumns.Single(column => column.Id == "106"));
    }

    /// <summary>原表改名事务同步功能表已绑定的标量父参数和当前详情使用的约定父参数。</summary>
    [Fact]
    public async Task Function_parent_parameters_follow_the_dictionary_rename()
    {
        using var f = new Fixture();
        AddSelectionTargets(f, includeCrossProjectPage: false);
        f.Get("config_table", 10)["is_function_table"] = 1;
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "other_dictionary")));
        f.Add("config_table", Row(("id", 13L), ("yz_project_id", 2L), ("table_name", "other_form"), ("is_function_table", 1)));

        const string oldName = "department";
        const string newName = "division";
        var field = f.Get("config_column", 20);
        field["column_name"] = "review_department_id";
        field["logical_type"] = "int32";
        field["column_type"] = "int";
        field["join_table"] = oldName;
        AddField(70L, 10L, 1L, "department_id", "");
        AddField(71L, 10L, 1L, "explicit_department_id", oldName, 11L);
        AddField(72L, 10L, 1L, "conflicting_department_id", oldName, 12L);
        AddField(73L, 12L, 1L, "business_department_id", oldName);
        AddField(74L, 13L, 2L, "other_project_department_id", oldName);
        AddField(75L, 10L, 1L, "deleted_department_id", oldName);
        f.Get("config_column", 75L)["delete_no"] = DateTime.UtcNow;
        f.Add("config_page_column", Row(("id", 76L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 70L), ("is_in_edit", 1)));
        f.Add("config_table", Row(("id", 14L), ("yz_project_id", 1L), ("table_name", "draft_form"), ("is_function_table", 1)));
        AddField(77L, 14L, 1L, "department_id", "");

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var configPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6191080026669056").Id;
        var actor = f.Authorization.RequireAdministrator();
        Task<bool> Rename(bool failAtEnd) => f.Session.InTransactionAsync(async () =>
        {
            var original = Row(("table_name", oldName), ("is_rongyu", 1));
            var current = Row(("table_name", newName), ("is_rongyu", 1));
            var patch = Row(("table_name", newName));
            await guard.BeforeWriteAsync(new(configPage, "config_table", RecordMutationOperation.Update, 11L, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_table", 11L, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_table", 11L, patch));
            if (failAtEnd) throw new InvalidOperationException("模拟改名末段失败");
            return true;
        });

        var before = f.Snapshot();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Rename(failAtEnd: true));
        Assert.Equal("模拟改名末段失败", failure.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await Rename(failAtEnd: false));
        Assert.Equal(newName, f.Get("config_page", 32L)["config_table_table_name"]);
        foreach (var id in new[] { 20L, 70L, 71L })
        {
            var saved = MetadataRepository.DecodeRow<ColumnMetadata>(f.Get("config_column", id));
            Assert.Equal(newName, MetadataNames.LegacySingleTargetName(saved));
            Assert.Equal("int32", saved.LogicalType);
        }
        Assert.Equal("department_id", f.Get("config_column", 70L)["column_name"]);
        Assert.Equal(11L, f.Get("config_column", 71L)["link_config_table_id"]);
        Assert.Equal("", f.Get("config_column", 77L)["join_table"]);
        foreach (var id in new[] { 72L, 73L, 74L, 75L })
            Assert.Equal(oldName, f.Get("config_column", id)["join_table"]);

        void AddField(long id, long owner, long project, string name, string join, long? link = null) =>
            f.Add("config_column", Row(("id", id), ("yz_project_id", project), ("config_table_id", owner),
                ("column_name", name), ("logical_type", "int32"), ("column_type", "int"),
                ("join_table", join), ("link_config_table_id", link)));
    }

    /// <summary>字典改名保留原层标识、来源列和表级及活动页面的有效标题。</summary>
    [Theory]
    [InlineData("self")]
    [InlineData("root")]
    [InlineData("middle")]
    [InlineData("leaf")]
    [InlineData("repeat")]
    [InlineData("aliasCollision")]
    public async Task Cascade_dictionary_rename_keeps_original_level_keys_and_slots(string placement)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        const string oldName = "department";
        const string newName = "division";
        var root = placement == "root" ? oldName : "country";
        var middle = placement == "middle" ? oldName : "area";
        var leaf = placement == "leaf" ? oldName : "office";
        var explicitRoles = placement is "repeat" or "aliasCollision";
        var keyNames = placement switch
        {
            "repeat" => new[] { "dept_root", "dept_child", leaf },
            "aliasCollision" => new[] { leaf, "dept_child", "office_leaf" },
            _ => new[] { root, middle, leaf }
        };
        var tables = explicitRoles ? new[] { oldName, oldName, leaf } : new[] { root, middle, leaf };
        var columnName = placement == "self" ? "chosen_node_id" : keyNames[^1] + "_id";
        string Detail(string separator, string legacyTitle)
        {
            if (placement == "self")
                return JsonSerializer.Serialize(new { sourceMode = "selfTree", displayJoiner = separator,
                    selfTree = new { table = oldName, idField = "node_code", nameField = "caption", parentField = "parent_code" } });
            var labels = new Dictionary<string, string> { [oldName] = legacyTitle };
            if (explicitRoles)
                labels[keyNames[1]] = "子层专用标题";
            if (placement == "aliasCollision")
                labels[newName] = "与新表名同名的其他配置";
            return JsonSerializer.Serialize(new
            {
                displayJoiner = separator, labels,
                levels = tables.Select((table, index) => new
                {
                    table,
                    key = explicitRoles ? keyNames[index] : "",
                    columnPrefix = explicitRoles ? keyNames[index] : "",
                    parentField = index == 0 ? "" : keyNames[index - 1] + "_id"
                })
            });
        }
        var tableDetail = Detail("/", "旧字典标题");
        var pageDetail = Detail(" > ", "页面字典标题");
        var source = f.Get("config_column", 20);
        source["column_name"] = columnName;
        source["logical_type"] = "string";
        source["column_type"] = "nvarchar";
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = tableDetail;
        f.Get("config_page_column", 40)["control_detail"] = pageDetail;
        f.Add("config_page_column", Row(("id", 41L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 30L), ("control_detail", pageDetail), ("delete_no", DateTime.UtcNow)));
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("delete_no", DateTime.UtcNow)));
        f.Add("config_page_column", Row(("id", 44L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 36L), ("control_detail", pageDetail)));

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var configPage = f.Registry.Platform.ConfigPages.First(candidate => candidate.ConfigTableId == "6191080026669056").Id;
        var actor = f.Authorization.RequireAdministrator();
        Task<bool> Rename(bool failAtEnd = false) => f.Session.InTransactionAsync(async () =>
        {
            var original = new Dictionary<string, object?> { ["table_name"] = oldName, ["is_rongyu"] = 1 };
            var current = new Dictionary<string, object?>(original) { ["table_name"] = newName };
            var patch = new Dictionary<string, object?> { ["table_name"] = newName };
            await guard.BeforeWriteAsync(new(configPage, "config_table", RecordMutationOperation.Update, 11L, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_table", 11L, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_table", 11L, patch));
            if (failAtEnd) throw new InvalidOperationException("模拟级联字典改名末段失败");
            return true;
        });
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Rename(failAtEnd: true));
        Assert.Equal("模拟级联字典改名末段失败", error.Message);
        Assert.Equal(before, f.Snapshot());
        Assert.True(await Rename());

        var savedTable = SqlRowStore.Text(f.Get("config_column", 20), "control_detail");
        var savedPage = SqlRowStore.Text(f.Get("config_page_column", 40), "control_detail");
        CheckDetail(savedTable, "/", "旧字典标题");
        CheckDetail(savedPage, " > ", "页面字典标题");
        Assert.Equal(columnName, f.Get("config_column", 20)["column_name"]);
        Assert.Equal(pageDetail, f.Get("config_page_column", 41)["control_detail"]);
        Assert.Equal(pageDetail, f.Get("config_page_column", 44)["control_detail"]);
        Assert.Equal(newName, f.Get("config_page", 32)["config_table_table_name"]);
        if (placement != "self")
            Assert.True(Metarill.Core.Metadata.CrossTableStorageColumns.KeepsDefinition(savedTable, savedPage));
        // 已验证孤立映射没有被改写。正式重存只使用仍有活动页面的原配置。
        f.Get("config_page_column", 44)["delete_no"] = DateTime.UtcNow;
        await f.Session.InTransactionAsync(async () =>
        {
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20L, new() { ["control_detail"] = savedTable }));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40L, new() { ["control_detail"] = savedPage }));
            return true;
        });

        void CheckDetail(string detail, string separator, string legacyTitle)
        {
            using var json = JsonDocument.Parse(detail);
            Assert.Equal(separator, json.RootElement.GetProperty("displayJoiner").GetString());
            if (placement == "self")
            {
                var tree = json.RootElement.GetProperty("selfTree");
                Assert.Equal(newName, tree.GetProperty("table").GetString());
                Assert.Equal("node_code", tree.GetProperty("idField").GetString());
                Assert.Equal("parent_code", tree.GetProperty("parentField").GetString());
                return;
            }
            var labels = json.RootElement.GetProperty("labels");
            Assert.Equal(legacyTitle, labels.GetProperty(oldName).GetString());
            if (placement == "aliasCollision")
                Assert.Equal("与新表名同名的其他配置", labels.GetProperty(newName).GetString());
            foreach (var (node, index) in json.RootElement.GetProperty("levels").EnumerateArray().Select((node,index) => (node,index)))
            {
                var targetTable = tables[index] == oldName ? newName : tables[index];
                Assert.Equal(targetTable, node.GetProperty("table").GetString());
                var stableKey = node.GetProperty("key").GetString();
                var stablePrefix = node.GetProperty("columnPrefix").GetString();
                Assert.Equal(keyNames[index], string.IsNullOrEmpty(stableKey) ? tables[index] : stableKey);
                Assert.Equal(keyNames[index], string.IsNullOrEmpty(stablePrefix) ? tables[index] : stablePrefix);
                if (tables[index] == oldName)
                {
                    Assert.Equal(keyNames[index], stableKey);
                    Assert.Equal(keyNames[index], stablePrefix);
                }
                // 原生成模板先按层标识读取标题，再回退到实际表名和层标识默认值。
                var title = labels.TryGetProperty(keyNames[index], out var byKey) ? byKey.GetString()
                    : labels.TryGetProperty(targetTable, out var byTable) ? byTable.GetString() : keyNames[index];
                var expectedTitle = tables[index] == oldName
                    ? explicitRoles && index == 1 ? "子层专用标题" : legacyTitle
                    : keyNames[index];
                Assert.Equal(expectedTitle, title);
                Assert.Equal(index == 0 ? "" : keyNames[index - 1] + "_id", node.GetProperty("parentField").GetString());
            }
        }
    }

    /// <summary>活动表级和页级级联会保护实际字典及指定节点、名称、父键和排序字段。</summary>
    [Theory]
    [InlineData("table", "self", false)]
    [InlineData("table", "root", true)]
    [InlineData("table", "middle", false)]
    [InlineData("table", "leaf", true)]
    [InlineData("table", "repeat", false)]
    [InlineData("id", "leaf", false)]
    [InlineData("node_code", "self", false)]
    [InlineData("name", "self", true)]
    [InlineData("parent_code", "middle", false)]
    [InlineData("rank_no", "self", true)]
    public async Task Cascade_target_guard_protects_surviving_dictionary_references(string member, string placement, bool overlay)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        foreach (var (dictionaryId, name) in new[] { (12L, "country"), (13L, "area"), (14L, "place"), (15L, "other_tree") })
            f.Add("config_table", Row(("id", dictionaryId), ("table_name", name), ("yz_project_id", 1L)));
        foreach (var (fieldId, name, type) in new[] { (63L, "parent_code", "int64"), (64L, "rank_no", "int32"), (65L, "node_code", "int64") })
            f.Add("config_column", Row(("id", fieldId), ("column_name", name), ("logical_type", type),
                ("config_table_id", 11L), ("yz_project_id", 1L)));

        string Detail(string dictionary)
        {
            if (placement == "self")
                return JsonSerializer.Serialize(new { sourceMode = "selfTree", selfTree = new
                    { table = dictionary, idField = "node_code", parentField = "parent_code", orderBy = "`rankNo` DESC" } });
            return JsonSerializer.Serialize(new
            {
                levels = new[]
                {
                    new { table = placement is "root" or "repeat" ? dictionary : "country",
                        key = "region", columnPrefix = "region", parentField = "" },
                    new { table = placement is "middle" or "repeat" ? dictionary : "area",
                        key = "branch", columnPrefix = "branch", parentField = "parent_code" },
                    new { table = placement == "leaf" ? dictionary : "place",
                        key = "chosen", columnPrefix = "chosen", parentField = "branch_id" }
                }
            });
        }
        var source = f.Get("config_column", 20);
        source["column_name"] = "chosen_id";
        source["logical_type"] = "int64";
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = Detail(overlay ? "other_tree" : "department");
        if (overlay) f.Get("config_page_column", 40)["control_detail"] = Detail("department");
        f.Add("config_page_column", Row(("id", 41L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 30L), ("control_detail", Detail("department")), ("delete_no", DateTime.UtcNow)));
        f.Add("config_page", Row(("id", 36L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("delete_no", DateTime.UtcNow)));
        f.Add("config_page_column", Row(("id", 44L), ("yz_project_id", 1L), ("config_column_id", 20L),
            ("config_page_id", 36L), ("control_detail", Detail("department"))));
        f.Add("config_column", Row(("id", 67L), ("config_table_id", 10L), ("yz_project_id", 1L),
            ("column_name", "unused_id"), ("logical_type", "int64"), ("control_kind", "CascadeTree"),
            ("control_detail", Detail("department")), ("delete_no", DateTime.UtcNow)));

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var wholeTable = member == "table";
        var table = wholeTable ? "config_table" : "config_column";
        var id = member switch { "table" => 11L, "id" => 61L, "name" => 62L, "parent_code" => 63L, "rank_no" => 64L, _ => 65L };
        var platformTable = wholeTable ? "6191080026669056" : "6217714881724416";
        var page = f.Registry.Platform.ConfigPages.First(candidate => candidate.ConfigTableId == platformTable).Id;
        var actor = f.Authorization.RequireAdministrator();
        var target = f.Get(table, id);
        if (!wholeTable)
        {
            target["is_virtual_column"] = 0;
            target["is_join_column"] = 0;
            target["control_kind"] = "Text";
        }

        Task<bool> Save(RecordMutationOperation operation, Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
        {
            var old = f.Get(table, id);
            var merged = new Dictionary<string, object?>(old);
            foreach (var (key, value) in patch) merged[key] = value;
            await guard.BeforeWriteAsync(new(page, table, operation, id, actor,
                old, merged, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch) with { IsDelete = operation == RecordMutationOperation.Delete });
            return true;
        });
        var before = f.Snapshot();
        var deletion = new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow };
        var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(RecordMutationOperation.Delete, deletion));
        Assert.Contains(overlay ? "页面 30 的字段覆盖" : "字段 chosen_id", failure.Message);
        Assert.Contains("级联", failure.Message);
        Assert.Contains(wholeTable ? "department" : member, failure.Message);
        Assert.Equal(before, f.Snapshot());
        if (!wholeTable)
        {
            var renamed = new Dictionary<string, object?> { ["column_name"] = "renamed_value" };
            await Assert.ThrowsAsync<BusinessRuleException>(() => Save(RecordMutationOperation.Update, renamed));
            Assert.Equal(before, f.Snapshot());
        }
        f.Get(overlay ? "config_page_column" : "config_column", overlay ? 40L : 20L)["control_detail"] = Detail("other_tree");
        if (wholeTable)
            f.Add("config_column", Row(("id", 69L), ("config_table_id", 11L), ("yz_project_id", 1L),
                ("column_name", "chosen_id"), ("logical_type", "int64"), ("control_kind", "CascadeTree"),
                ("control_detail", Detail("department"))));
        Assert.True(await Save(RecordMutationOperation.Delete, deletion));
        Assert.NotNull(f.Get(table, id)["delete_no"]);
        Assert.Equal(Detail("department"), f.Get("config_page_column", 44)["control_detail"]);
    }

    /// <summary>级联依赖唯一候选页时，删除或隐藏必要投影须保留已发布的候选范围。</summary>
    [Theory]
    [InlineData("self", "page", false)]
    [InlineData("root", "page", true)]
    [InlineData("child", "name", false)]
    [InlineData("self", "parent", true)]
    [InlineData("child", "parent", false)]
    [InlineData("self", "joinOrder", true)]
    public async Task Cascade_page_guard_protects_the_unique_dictionary_projection(string shape, string operation, bool overlay)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 33)["delete_no"] = DateTime.UtcNow;
        f.Get("config_table", 11)["is_rongyu"] = operation == "joinOrder" ? 0 : 1;
        f.Add("config_table", Row(("id", 12L), ("table_name", "other_tree"), ("yz_project_id", 1L)));
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "parent_code"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 64L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "rank_label"), ("logical_type", "string"), ("is_join_column", 1)));
        AddSelectionProjection(f, 71, 32, 63);
        AddSelectionProjection(f, 72, 32, 64);
        f.Add("config_page", Row(("id", 35L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("where_sql", "parent_code=@parentId")));
        f.Add("config_page", Row(("id", 36L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("exact_data_manage_match_field", "parent_code")));
        AddSelectionProjection(f, 73, 35, 62);
        AddSelectionProjection(f, 74, 35, 63);
        AddSelectionProjection(f, 75, 36, 62);
        AddSelectionProjection(f, 76, 36, 63);

        string Detail(string target)
        {
            if (shape == "self")
                return JsonSerializer.Serialize(new { sourceMode = "selfTree",
                    selfTree = new { table = target, parentField = "parent_code",
                        orderBy = operation == "joinOrder" ? "rankLabel DESC" : "" } });
            return JsonSerializer.Serialize(new
            {
                levels = new[] {
                    new { table = shape == "root" ? target : "other_tree", columnPrefix = "root", parentField = "" },
                    new { table = shape == "child" ? target : "other_tree", columnPrefix = "chosen", parentField = "parent_code" }
                }.Select((level, index) => new { level.table, level.columnPrefix, level.parentField, key = "level" + index })
            });
        }
        var source = f.Get("config_column", 20);
        source["column_name"] = "chosen_id";
        source["logical_type"] = "int64";
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = Detail(overlay ? "other_tree" : "department");
        if (overlay) f.Get("config_page_column", 40)["control_detail"] = Detail("department");

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var actor = f.Authorization.RequireAdministrator();
        var deletingPage = operation == "page";
        var table = deletingPage ? "config_page" : "config_page_column";
        var id = operation switch { "page" => 32L, "name" => 70L, "parent" => 71L, _ => 72L };
        var platformTable = deletingPage ? "6191173858623488" : "6218035521716224";
        var configPage = f.Registry.Platform.ConfigPages.First(p => p.ConfigTableId == platformTable).Id;
        Task<bool> Save(RecordMutationOperation mode, long recordId, Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
        {
            var original = f.Get(table, recordId);
            var current = new Dictionary<string, object?>(original);
            foreach (var (key, value) in patch) current[key] = value;
            await guard.BeforeWriteAsync(new(configPage, table, mode, recordId, actor, original, current,
                patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync(table, recordId, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, recordId, patch) with { IsDelete = mode == RecordMutationOperation.Delete });
            return true;
        });
        var before = f.Snapshot();
        var deletion = new Dictionary<string, object?> { ["delete_no"] = DateTime.UtcNow };
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(RecordMutationOperation.Delete, id, deletion));
        Assert.Contains(overlay ? "页面 30 的字段覆盖" : "字段 chosen_id", error.Message);
        Assert.Contains("级联候选页 32", error.Message);
        Assert.Equal(before, f.Snapshot());
        if (deletingPage)
        {
            // 同表的父参数页无关。两个合格页面已经歧义时，删除一个可以恢复原唯一范围。
            Assert.True(await Save(RecordMutationOperation.Delete, 35L, deletion));
            f.Add("config_page", Row(("id", 37L), ("config_table_id", 11L), ("yz_project_id", 1L)));
            AddSelectionProjection(f, 77, 37, 62);
            AddSelectionProjection(f, 78, 37, 63);
            Assert.True(await Save(RecordMutationOperation.Delete, 32L, deletion));
            Assert.Null(f.Get("config_page", 37).GetValueOrDefault("delete_no"));
            return;
        }

        var hide = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 0 };
        await Assert.ThrowsAsync<BusinessRuleException>(() => Save(RecordMutationOperation.Update, id, hide));
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var fields = await workbench.PageFieldsAsync("32");
        var patches = JsonSerializer.SerializeToElement(new[] { new { id = id.ToString(CultureInfo.InvariantCulture), isInGrid = 0, isInEdit = 0 } });
        await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(patches, fields.Revision));
        Assert.Equal(before, f.Snapshot());
        f.Get(overlay ? "config_page_column" : "config_column", overlay ? 40L : 20L)["control_detail"] = Detail("other_tree");
        await workbench.SavePageFieldsAsync(patches, fields.Revision);
        Assert.Equal(0L, SqlRowStore.Id(f.Get(table, id), "is_in_grid"));
    }

    /// <summary>唯一字典页改为父级或精确管理前核对原候选范围，普通筛选仍可保存。</summary>
    [Theory]
    [InlineData("self", "where_sql", "parent_code=@parentId", false)]
    [InlineData("root", "where_sql", "parent_code=@parent_id", true)]
    [InlineData("child", "exact_data_manage_match_field", "parent_code", false)]
    [InlineData("ownOverlay", "exact_data_manage_match_field", "parent_code", true)]
    public async Task Cascade_page_scope_keeps_the_only_dictionary_eligible(string shape, string key, string value, bool overlay)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var page = f.Get("config_page", 32);
        page["yz_admin_type_id"] = 90L;
        page["where_sql"] = null;
        page["exact_data_manage_match_field"] = null;
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "parent_code"), ("logical_type", "int64")));
        AddSelectionProjection(f, 71, 32, 63);
        var ownPage = shape == "ownOverlay";
        var source = f.Get("config_column", 20);
        source["column_name"] = "chosen_id";
        source["logical_type"] = "int64";
        source["control_kind"] = "CascadeTree";
        string Detail(string target) => shape switch
        {
            "root" => $$"""{"levels":[{"table":"{{target}}","columnPrefix":"root"},{"table":"other_tree","columnPrefix":"chosen","parentField":"parent_code"}]}""",
            "child" => $$"""{"levels":[{"table":"other_tree","columnPrefix":"root"},{"table":"{{target}}","columnPrefix":"chosen","parentField":"parent_code"}]}""",
            _ => $$$"""{"sourceMode":"selfTree","selfTree":{"table":"{{{target}}}","parentField":"parent_code"}}"""
        };
        source["control_detail"] = Detail(overlay ? "other_tree" : "department");
        var overrideId = ownPage ? 72L : 40L;
        if (ownPage)
        {
            source["config_table_id"] = 11L;
            AddSelectionProjection(f, overrideId, 32, 20);
        }
        if (overlay) f.Get("config_page_column", overrideId)["control_detail"] = Detail("department");

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var actor = f.Authorization.RequireAdministrator();
        var configPage = f.Registry.Platform.ConfigPages.First(p => p.ConfigTableId == "6191173858623488").Id;
        Task<bool> Save(string key, object? value) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { [key] = value };
            var original = f.Get("config_page", 32);
            var current = new Dictionary<string, object?>(original) { [key] = value };
            await guard.BeforeWriteAsync(new(configPage, "config_page", RecordMutationOperation.Update, 32, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", 32, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", 32, patch));
            return true;
        });

        const string textCondition = "name='@parentId'";
        Assert.True(await Save("where_sql", textCondition));
        Assert.Equal(textCondition, SqlRowStore.Text(f.Get("config_page", 32), "where_sql"));
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(key, value));
        Assert.Contains("级联候选页 32", error.Message);
        Assert.Contains(overlay ? $"页面 {(ownPage ? 32 : 30)} 的字段覆盖" : "字段 chosen_id", error.Message);
        Assert.Equal(before, f.Snapshot());
        f.Get(overlay ? "config_page_column" : "config_column", overlay ? overrideId : 20)["control_detail"] = Detail("other_tree");
        Assert.True(await Save(key, value));
        Assert.Equal(value, SqlRowStore.Text(f.Get("config_page", 32), key));
    }

    /// <summary>编辑字典页必须保留仍被辅助下拉重复声明的发布条件。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cascade_dictionary_edit_preserves_shared_list_conditions(bool overlay)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        // 固定页标识使用当前候选目录，备选页不能让夹具退回旧的唯一表页猜测。
        f.Get("config_table", 10)["is_rongyu"] = 0;
        var cascade = f.Get("config_column", 20);
        cascade["control_kind"] = "CascadeTree";
        cascade["control_detail"] = RootCascadeDetail;
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        f.Get("config_page", 32)["exact_data_manage_match_field"] = null;
        f.Get("config_page", 32)["where_sql"] = "status=1 AND store_id=@current_store_id";
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "status"), ("logical_type", "int32")));
        f.Add("config_column", Row(("id", 64L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "store_id"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 65L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "yz_project_id"), ("logical_type", "int64")));
        const string list = """{"tableId":"11","pageId":"32","nameField":"name"}""";
        const string scopedList = """{"tableId":"11","pageId":"32","nameField":"name","whereSql":"store_id=@current_store_id"}""";
        await SaveList("config_column", 21, overlay ? list : scopedList);
        if (overlay) await SaveList("config_page_column", 41, """{"whereSql":"store_id=@current_store_id"}""");
        Assert.Equal(11L, f.Get("config_column", 21)["link_config_table_id"]);

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var actor = f.Authorization.RequireAdministrator();
        var configPage = f.Registry.Platform.ConfigPages.First(row => row.ConfigTableId == "6191173858623488").Id;
        var mcp = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);

        const string equivalent = "(`STORE_ID` = @CURRENT_STORE_ID) AND status=2";
        await SavePage(32, equivalent);
        Assert.Equal(equivalent, f.Get("config_page", 32)["where_sql"]);
        f.Add("config_page", Row(("id", 34L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("yz_admin_type_id", 90L), ("where_sql", "store_id=@current_store_id"), ("exact_data_manage_match_field", null)));
        await SavePage(34, "status=1");
        await SaveList("config_column", 21, overlay ? list : scopedList);

        var before = f.Snapshot();
        foreach (var different in new string?[] { "status=2", "status=2 AND store_id=7", null })
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => SavePage(32, different));
            Assert.Contains("country_id", error.Message);
            Assert.Equal(before, f.Snapshot());
        }
        await SaveList(overlay ? "config_page_column" : "config_column", overlay ? 41L : 21L, overlay ? "{}" : list);
        await SavePage(32, "status=2");
        Assert.Equal("status=2", f.Get("config_page", 32)["where_sql"]);

        Task SaveList(string table, long id, string detail) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = detail };
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });

        // 页面覆盖从 MCP 修改目标页，表字段走 Web 配置事务，两个入口应报告同一个冲突。
        Task SavePage(long id, string? condition) => overlay
            ? mcp.UpdateAsync(id.ToString(CultureInfo.InvariantCulture), JsonSerializer.SerializeToElement(new { whereSql = condition ?? "" }), CancellationToken.None)
            : SaveWebPage(id, condition);

        Task SaveWebPage(long id, string? condition) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["where_sql"] = condition };
            var original = f.Get("config_page", id);
            var current = new Dictionary<string, object?>(original) { ["where_sql"] = condition };
            await guard.BeforeWriteAsync(new(configPage, "config_page", RecordMutationOperation.Update, id, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", id, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", id, patch));
            return true;
        });
    }

    /// <summary>已发布自树依赖物理账号归属，来源页和字典页保存均保护该推导。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Self_tree_page_edit_preserves_cache_account_ownership(bool changesSource, bool mcp)
    {
        using var f = new Fixture();
        AddAccountScopedSelfTree(f, changesSource);

        var save = SavePageCondition(f, mcp);
        const string accountCondition = "store_id=@current_store_id";
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => changesSource ? save(30, "store_id=5") : save(32, accountCondition));
        Assert.Contains("tree_id", error.Message);
        Assert.Contains("账号归属", error.Message);
        Assert.Equal(before, f.Snapshot());

        // 等值归属仍可照常维护，先给所有来源页绑定后也能为字典增加账号条件。
        await save(30, "(`STORE_ID` = @CURRENT_STORE_ID)");
        await save(32, accountCondition);
        Assert.Equal(accountCondition, SqlRowStore.Text(f.Get("config_page", 32), "where_sql"));
    }

    /// <summary>全局共享来源缺少物理项目时，字典页不能直接启用当前项目等值。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Self_tree_dictionary_project_scope_preserves_cache_ownership(bool mcp, bool sourceHasProject)
    {
        using var f = new Fixture();
        AddAccountScopedSelfTree(f, account: false);
        f.Get("config_table", 10)["scope_kind"] = "global";
        f.Get("config_table", 11)["scope_kind"] = "global";
        if (!sourceHasProject) f.Get("config_column", 25)["delete_no"] = DateTime.UnixEpoch;

        var save = SavePageCondition(f, mcp);
        const string projectCondition = "status=1 AND (`YZ_PROJECT_ID` = @CURRENT_YZ_PROJECT_ID)";
        if (sourceHasProject)
        {
            await save(32, projectCondition);
            Assert.Equal(projectCondition, SqlRowStore.Text(f.Get("config_page", 32), "where_sql"));
        }
        else
        {
            var before = f.Snapshot();
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => save(32, projectCondition));
            Assert.Contains("tree_id", error.Message);
            Assert.Contains("项目归属", error.Message);
            Assert.Equal(before, f.Snapshot());
            await save(32, "status=2");
            Assert.Equal("status=2", SqlRowStore.Text(f.Get("config_page", 32), "where_sql"));
        }
    }

    /// <summary>内层树字典的账号条件仍由最终缓存来源行证明，修改内层或来源页都需保护该依赖。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nested_self_tree_dictionary_preserves_cache_account_ownership(bool mcp)
    {
        using var f = new Fixture();
        AddNestedSelfTreeDictionary(f);
        var save = SavePageCondition(f, mcp);
        const string innerCondition = "status=1 AND store_id=@current_store_id";
        await VerifyMaintenance();

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => save(33, innerCondition));
        Assert.Contains("tree_id", error.Message);
        Assert.Contains("33", error.Message);
        Assert.Equal(before, f.Snapshot());

        await save(30, "store_id=@current_store_id");
        await save(33, innerCondition);
        await VerifyMaintenance();
        before = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => save(30, "store_id=1"));
        Assert.Equal(before, f.Snapshot());
        var created = await Actions(f).CreatePageAsync("10");
        var condition = SqlRowStore.Text(f.Get("config_page", long.Parse(created.PageId, CultureInfo.InvariantCulture)), "where_sql");
        Assert.Equal(["current_yz_project_id", "current_store_id"], FixedConditionPlan.ReadVariableReferences(condition));
        var copied = await Actions(f).CopyPageAsync("30");
        Assert.Equal("store_id=@current_store_id", SqlRowStore.Text(f.Get("config_page", long.Parse(copied.PageId, CultureInfo.InvariantCulture)), "where_sql"));
        await VerifyMaintenance();

        async Task VerifyMaintenance()
        {
            var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
            var proof = SelfTreeCache.Compile(catalog, "10", "20", "32");
            _ = RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog, [], [proof]);
        }
    }

    /// <summary>新增常量叶名筛选也会启用内层账号范围，必须按实际回填计划核对来源。</summary>
    [Theory]
    [InlineData(false, "status=1")]
    [InlineData(true, "status=1")]
    [InlineData(false, "")]
    [InlineData(true, "")]
    public async Task Adding_logical_dictionary_filter_preserves_cache_ownership(bool mcp, string originalCondition)
    {
        using var f = new Fixture();
        AddNestedSelfTreeDictionary(f);
        var outer = f.Get("config_page", 32);
        var filter = SqlRowStore.Text(outer, "where_sql");
        outer["where_sql"] = originalCondition;
        f.Get("config_page", 33)["where_sql"] = "status=1 AND store_id=@current_store_id";
        var save = SavePageCondition(f, mcp);

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => save(32, filter));
        Assert.Contains("tree_id", error.Message);
        Assert.Contains("32", error.Message);
        Assert.Equal(before, f.Snapshot());

        const string physicalCondition = "name <> 'area_name'";
        await save(32, physicalCondition);
        Assert.Equal(physicalCondition, SqlRowStore.Text(f.Get("config_page", 32), "where_sql"));

        await save(30, "store_id=@current_store_id");
        await save(32, filter);
        Assert.Equal(filter, SqlRowStore.Text(f.Get("config_page", 32), "where_sql"));
        var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
        var proof = SelfTreeCache.Compile(catalog, "10", "20", "32");
        _ = RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog, [], [proof]);
    }

    /// <summary>外层树按原内层自树叶名过滤，最终业务表为冗余来源。</summary>
    private static void AddNestedSelfTreeDictionary(Fixture f)
    {
        AddAccountScopedSelfTree(f, account: false);
        f.Get("config_table", 11)["is_rongyu"] = 0;
        f.Get("config_page", 32)["where_sql"] = "status=1 AND area_name <> '不可用'";
        f.Add("config_column", Row(("id", 67L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "area_id"), ("logical_type", "int64"), ("control_kind", "CascadeTree"),
            ("link_config_table_id", 12L), ("control_detail", """{"sourceMode":"selfTree","selfTree":{"table":"area_tree","parentField":"parent_node_id"}}""")));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "area_tree"), ("is_rongyu", 1)));
        f.Add("config_page", Row(("id", 33L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("yz_admin_type_id", 90L), ("where_sql", "status=1"), ("exact_data_manage_match_field", null)));
        foreach (var (id, name, type) in new (long, string, string)[]
        {
            (81, "id", "int64"), (82, "yz_project_id", "int64"), (83, "name", "string"),
            (84, "parent_node_id", "int64"), (85, "status", "int32"), (86, "store_id", "int64")
        })
            f.Add("config_column", Row(("id", id), ("config_table_id", 12L), ("yz_project_id", 1L),
                ("column_name", name), ("logical_type", type), ("is_db_not_null", name == "id" ? 1 : 0)));
        AddSelectionProjection(f, 73, 33, 83);
        AddSelectionProjection(f, 74, 33, 84);
    }

    /// <summary>通过原 Web 写入守卫或 MCP 工作台保存数据条件。</summary>
    private static Func<long, string, Task> SavePageCondition(Fixture f, bool mcp)
    {
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var pageMcp = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var actor = f.Authorization.RequireAdministrator();
        var configPage = f.Registry.Platform.ConfigPages.First(row => row.ConfigTableId == "6191173858623488").Id;
        return (id, condition) => mcp
            ? pageMcp.UpdateAsync(id.ToString(CultureInfo.InvariantCulture), JsonSerializer.SerializeToElement(new { whereSql = condition }), CancellationToken.None)
            : f.Session.InTransactionAsync(async () =>
            {
                var patch = new Dictionary<string, object?> { ["where_sql"] = condition };
                var original = f.Get("config_page", id);
                var current = new Dictionary<string, object?>(original) { ["where_sql"] = condition };
                await guard.BeforeWriteAsync(new(configPage, "config_page", RecordMutationOperation.Update, id, actor,
                    original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_page", id, patch));
                await f.Observer.BeforeCommitAsync(f.Context("config_page", id, patch));
                return true;
            });
    }

    /// <summary>原 Web 和 MCP 保存必须保护已发布跨表副本的直接及内层账号归属。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Cross_table_dictionary_conditions_preserve_cache_ownership(bool mcp, bool nested)
    {
        using var f = new Fixture();
        AddCrossTableDictionary(f);
        var dictionary = nested ? 33L : 32L;
        var oldCondition = SqlRowStore.Text(f.Get("config_page", dictionary), "where_sql");
        var condition = oldCondition + " AND store_id=@current_store_id";
        var save = SavePageCondition(f, mcp);
        await VerifyMaintenance();
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => save(dictionary, condition));
        Assert.Contains("place_id", error.Message);
        Assert.Contains(dictionary.ToString(CultureInfo.InvariantCulture), error.Message);
        Assert.Equal(before, f.Snapshot());

        await save(30, "store_id=@current_store_id");
        await save(dictionary, condition);
        Assert.Equal(condition, SqlRowStore.Text(f.Get("config_page", dictionary), "where_sql"));
        before = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => save(30, "store_id=5"));
        Assert.Equal(before, f.Snapshot());

        var created = await Actions(f).CreatePageAsync("10");
        var copied = await Actions(f).CopyPageAsync("30");
        Assert.Equal(["current_yz_project_id", "current_store_id"], FixedConditionPlan.ReadVariableReferences(
            SqlRowStore.Text(f.Get("config_page", long.Parse(created.PageId, CultureInfo.InvariantCulture)), "where_sql")));
        Assert.Equal("store_id=@current_store_id", SqlRowStore.Text(
            f.Get("config_page", long.Parse(copied.PageId, CultureInfo.InvariantCulture)), "where_sql"));
        await VerifyMaintenance();

        async Task VerifyMaintenance()
        {
            var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
            var source = catalog.ConfigTables.Single(table => table.Id == "10");
            var control = catalog.ConfigColumns.Single(column => column.Id == "20");
            var proof = RedundantSharedParents.CompilePublishedCacheConditions(catalog, source, control);
            Assert.Equal(["32", "34"], proof.Dictionaries);
            Assert.Contains("33", proof.Dependencies);
        }
    }

    /// <summary>全局冗余业务来源的项目条件是跨表回填依据，变为共享页时须整笔回滚。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cross_table_source_project_scope_cannot_be_removed_from_a_published_cache(bool mcp)
    {
        using var f = new Fixture();
        AddCrossTableDictionary(f);
        f.Get("config_table", 10)["scope_kind"] = "global";
        f.Get("config_page", 30)["where_sql"] = ConfigurationPageDefaults.ProjectCondition;
        var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
        var proof = RedundantSharedParents.CompilePublishedCacheConditions(catalog,
            catalog.ConfigTables.Single(table => table.Id == "10"), catalog.ConfigColumns.Single(column => column.Id == "20"));
        Assert.Contains("32", proof.Dictionaries);

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => SavePageCondition(f, mcp)(30, "store_id=5"));
        Assert.Contains("place_id", error.Message);
        Assert.Contains("项目归属", error.Message);
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>完整字典的门店要求在保存级联控件时执行，不能把缺失归属留到生成时发现。</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task Binding_cascade_control_requires_actual_source_ownership(bool mcp, bool nested, bool selfTree)
    {
        using var f = new Fixture();
        if (!selfTree) AddCrossTableDictionary(f);
        else if (nested) AddNestedSelfTreeDictionary(f);
        else AddAccountScopedSelfTree(f, account: false);
        var pageId = nested ? 33L : 32L;
        var dictionary = f.Get("config_page", pageId);
        dictionary["where_sql"] = SqlRowStore.Text(dictionary, "where_sql") + " AND store_id=@current_store_id";
        var column = f.Get("config_column", 20);
        var detail = SqlRowStore.Text(column, "control_detail");
        column["name"] = "地点";
        column["control_kind"] = "Text";
        column["control_detail"] = "";
        var patch = Row(("control_kind", "CascadeTree"), ("control_detail", detail));
        var api = new McpColumnMutationBusiness(f.Store, f.Authorization, [], [f.Observer]);

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Save);
        Assert.Contains(selfTree ? "tree_id" : "place_id", error.Message);
        Assert.Contains(pageId.ToString(CultureInfo.InvariantCulture), error.Message);
        Assert.Equal(before, f.Snapshot());
        await SavePageCondition(f, mcp)(30, "store_id=@current_store_id");
        await Save();

        var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
        VerifyCascadeCache(catalog, selfTree, nested);

        Task Save() => mcp
            ? api.UpdateAsync("20", JsonSerializer.SerializeToElement(new { controlKind = "CascadeTree", controlDetail = detail }),
                null, CancellationToken.None)
            : f.Session.InTransactionAsync(async () =>
            {
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
                await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
                return true;
            });
    }

    /// <summary>批量预检和保存共用完整目标页的账号证明，失败不写入字段或页面映射。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Cascade_control_batch_preview_checks_source_ownership(bool mcp, bool selfTree)
    {
        using var f = new Fixture();
        if (selfTree) AddNestedSelfTreeDictionary(f);
        else AddCrossTableDictionary(f);
        f.Get("config_column", 20)["control_kind"] = "Text";
        var dictionary = f.Get("config_page", 33);
        dictionary["where_sql"] = SqlRowStore.Text(dictionary, "where_sql") + " AND store_id=@current_store_id";
        var detail = selfTree
            ? """{"sourceMode":"selfTree","selfTree":{"table":"country","parentField":"parent_node_id"}}"""
            : """{"sourceMode":"crossTable","levels":[{"table":"country"},{"table":"place","columnPrefix":"alternate_place","parentField":"country_id"}]}""";
        var name = selfTree ? "alternate_tree_id" : "alternate_place_id";
        var columns = JsonSerializer.Serialize(new[]
        {
            new { name = "备选地点", columnName = name, columnType = "bigint",
                controlKind = "CascadeTree", controlDetail = detail }
        });
        var request = JsonSerializer.SerializeToElement(new { config_table_id = "10", content = columns });
        var business = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var before = f.Snapshot();
        var rejected = Assert.Single((await Preview()).Rows);
        Assert.Contains(rejected.Errors, error => error.Field == "controlDetail" && error.Message.Contains("33", StringComparison.Ordinal));
        await Assert.ThrowsAsync<BatchColumnValidationException>(Save);
        Assert.Equal(before, f.Snapshot());
        await SavePageCondition(f, mcp)(30, "store_id=@current_store_id");
        Assert.True((await Preview()).Valid);
        await Save();
        Assert.Contains(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == name);

        Task<BatchColumnPreview> Preview() => mcp
            ? business.PreviewMcpColumnsAsync("10", columns, CancellationToken.None)
            : business.PreviewBatchColumnsAsync(request);
        Task Save() => mcp
            ? business.SaveMcpColumnsAsync("10", columns, CancellationToken.None)
            : business.SaveBatchColumnsAsync(request);
    }

    /// <summary>末级字典尚未发布完整投影时，原字段配置仍允许分步保存。</summary>
    [Fact]
    public async Task Cross_table_control_allows_a_dictionary_draft_before_publication()
    {
        using var f = new Fixture();
        AddCrossTableDictionary(f);
        f.Get("config_page_column", 76)["is_in_grid"] = 0;
        f.Get("config_page_column", 76)["is_in_edit"] = 0;
        var page = f.Get("config_page", 32);
        page["where_sql"] = SqlRowStore.Text(page, "where_sql") + " AND store_id=@current_store_id";
        var control = f.Get("config_column", 20);
        control["name"] = "地点";
        control["control_kind"] = "Text";
        var business = new McpColumnMutationBusiness(f.Store, f.Authorization, [], [f.Observer]);
        await business.UpdateAsync("20", JsonSerializer.SerializeToElement(new { controlKind = "CascadeTree" }),
            null, CancellationToken.None);
        Assert.Equal("CascadeTree", SqlRowStore.Text(f.Get("config_column", 20), "control_kind"));
    }

    /// <summary>分步配置只在最后一次开放字典时核对已绑定级联控件的实际回填归属。</summary>
    [Theory]
    [InlineData("workbench", false, false)]
    [InlineData("workbench", true, false)]
    [InlineData("web_field", false, false)]
    [InlineData("mcp_field", true, false)]
    [InlineData("mcp_create", false, false)]
    [InlineData("web_page", false, false)]
    [InlineData("mcp_page", true, false)]
    [InlineData("workbench", false, true)]
    [InlineData("mcp_field", true, true)]
    [InlineData("web_page", false, true)]
    [InlineData("mcp_page", true, true)]
    public async Task Publishing_a_staged_cascade_dictionary_requires_actual_source_ownership(string entry, bool nested, bool selfTree)
    {
        using var f = new Fixture();
        if (!selfTree) AddCrossTableDictionary(f);
        else if (nested) AddNestedSelfTreeDictionary(f);
        else AddAccountScopedSelfTree(f, account: false);
        var accountPageId = nested ? 33L : 32L;
        var accountPage = f.Get("config_page", accountPageId);
        accountPage["where_sql"] = SqlRowStore.Text(accountPage, "where_sql") + " AND store_id=@current_store_id";
        var activation = entry is "web_page" or "mcp_page";
        var pageId = nested && !activation ? 33L : selfTree ? 32L : 34L;
        var mapping = pageId switch { 32 => 72L, 33 => 74L, _ => 76L };
        var pageRow = f.Get("config_page", pageId);
        var independentCondition = SqlRowStore.Text(pageRow, "where_sql");
        if (activation)
        {
            var parent = selfTree ? "parent_node_id" : "country_id";
            pageRow["where_sql"] = $"{parent}=@parentId AND {independentCondition}";
            pageRow["exact_data_manage_match_field"] = null;
        }
        else if (entry == "mcp_create")
            f.Provider.Rows["config_page_column"].Remove(f.Get("config_page_column", mapping));
        else
        {
            f.Get("config_page_column", mapping)["is_in_grid"] = 0;
            f.Get("config_page_column", mapping)["is_in_edit"] = 0;
        }

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var fields = new McpPageColumnConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Publish);
        Assert.Contains(selfTree ? "tree_id" : "place_id", error.Message);
        Assert.Contains($"候选页 {accountPageId}", error.Message);
        Assert.Equal(before, f.Snapshot());
        await SavePageCondition(f, mcp: false)(30, "store_id=@current_store_id");
        await Publish();
        var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
        VerifyCascadeCache(catalog, selfTree, nested);

        async Task Publish()
        {
            if (activation)
            {
                await SavePageCondition(f, entry == "mcp_page")(pageId, independentCondition);
                return;
            }

            var page = pageId.ToString(CultureInfo.InvariantCulture);
            var field = mapping.ToString(CultureInfo.InvariantCulture);
            var display = JsonSerializer.SerializeToElement(new { isInGrid = 1 });
            if (entry == "mcp_create")
                await fields.CreateAsync(page, "94", "国家", display, CancellationToken.None);
            else if (entry == "mcp_field")
                await fields.UpdateAsync(field, display, CancellationToken.None);
            else if (entry == "workbench")
            {
                var initial = await workbench.PageFieldsAsync(page);
                await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[] { new { id = field, isInGrid = 1 } }), initial.Revision);
            }
            else
            {
                await f.Session.InTransactionAsync(async () =>
                {
                    var original = f.Get("config_page_column", mapping);
                    var patch = Row(("is_in_grid", 1));
                    var current = new Dictionary<string, object?>(original) { ["is_in_grid"] = 1 };
                    var configPage = f.Registry.Platform.ConfigPages.First(row => row.ConfigTableId == "6218035521716224").Id;
                    await guard.BeforeWriteAsync(new(configPage, "config_page_column", RecordMutationOperation.Update, mapping,
                        f.Authorization.RequireAdministrator(), original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                    Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", mapping, patch));
                    await f.Observer.BeforeCommitAsync(f.Context("config_page_column", mapping, patch));
                    return true;
                });
            }
        }
    }

    /// <summary>按保存后的实际目录编译两种级联的名称回填与内层依赖。</summary>
    private static void VerifyCascadeCache(MetadataCatalog catalog, bool selfTree, bool nested)
    {
        if (selfTree)
        {
            var proof = SelfTreeCache.Compile(catalog, "10", "20", "32");
            if (nested) Assert.Contains("33", SelfTreeCache.CompileNestedConditionPages(catalog, proof));
            _ = RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog, [], [proof]);
        }
        else
        {
            var proof = RedundantSharedParents.CompilePublishedCacheConditions(catalog,
                catalog.ConfigTables.Single(table => table.Id == "10"), catalog.ConfigColumns.Single(column => column.Id == "20"));
            Assert.Equal(["32", "34"], proof.Dictionaries);
            Assert.Contains("33", proof.Dependencies);
        }
    }

    /// <summary>按项目发布的全局树需要来源行保留项目列，目标仍是草稿时允许先保存控件。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Self_tree_binding_and_projection_require_the_source_project_column(bool draft)
    {
        using var f = new Fixture();
        AddAccountScopedSelfTree(f, account: false);
        f.Get("config_table", 10)["scope_kind"] = "global";
        f.Get("config_table", 11)["scope_kind"] = "global";
        f.Get("config_column", 25)["delete_no"] = DateTime.UnixEpoch;
        f.Get("config_page", 32)["where_sql"] = "status=1 AND yz_project_id=@current_yz_project_id";
        var control = f.Get("config_column", 20);
        control["name"] = "树节点";
        control["control_kind"] = "Text";
        var metadata = new McpColumnMutationBusiness(f.Store, f.Authorization, [], [f.Observer]);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        if (draft)
        {
            f.Get("config_page_column", 72)["is_in_grid"] = 0;
            f.Get("config_page_column", 72)["is_in_edit"] = 0;
            await Bind();
        }

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Save);
        Assert.Contains("自树候选页 32", error.Message);
        Assert.Contains("项目归属", error.Message);
        Assert.Equal(before, f.Snapshot());
        f.Get("config_column", 25)["delete_no"] = null;
        await Save();
        var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
        VerifyCascadeCache(catalog, selfTree: true, nested: false);

        Task Bind() => metadata.UpdateAsync("20", JsonSerializer.SerializeToElement(new { controlKind = "CascadeTree" }),
            null, CancellationToken.None);

        async Task Save()
        {
            if (!draft)
            {
                await Bind();
                return;
            }
            var current = await workbench.PageFieldsAsync("32");
            await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[] { new { id = "72", isInEdit = 1 } }), current.Revision);
        }
    }

    /// <summary>复用原表和页面夹具，跨表根引用有项目范围的非冗余字典及其独立内层树。</summary>
    private static void AddCrossTableDictionary(Fixture f)
    {
        AddNestedSelfTreeDictionary(f);
        f.Get("config_table", 11)["scope_kind"] = "global";
        var rootPage = f.Get("config_page", 32);
        rootPage["where_sql"] = SqlRowStore.Text(rootPage, "where_sql") + " AND yz_project_id=@current_yz_project_id";
        var control = f.Get("config_column", 20);
        control["column_name"] = "place_id";
        control["link_config_table_id"] = 13L;
        control["control_detail"] = """{"sourceMode":"crossTable","levels":[{"table":"country"},{"table":"place","parentField":"country_id"}]}""";
        f.Get("config_column", 22)["column_name"] = "place_name";
        f.Add("config_table", Row(("id", 13L), ("yz_project_id", 1L), ("table_name", "place"), ("is_rongyu", 1)));
        f.Add("config_page", Row(("id", 34L), ("yz_project_id", 1L), ("config_table_id", 13L),
            ("yz_admin_type_id", 90L), ("where_sql", "yz_project_id=@current_yz_project_id")));
        foreach (var (id, name, type) in new (long, string, string)[]
        {
            (91, "id", "int64"), (92, "yz_project_id", "int64"), (93, "name", "string"), (94, "country_id", "int64")
        })
            f.Add("config_column", Row(("id", id), ("config_table_id", 13L), ("yz_project_id", 1L),
                ("column_name", name), ("logical_type", type), ("is_db_not_null", name == "id" ? 1 : 0)));
        AddSelectionProjection(f, 75, 34, 93);
        AddSelectionProjection(f, 76, 34, 94);
    }

    /// <summary>新来源页和原来源页必须使用一致的物理账号归属，选项错误时回滚整页。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Self_tree_source_page_creation_requires_cache_account_ownership(bool mcp)
    {
        using var f = new Fixture();
        AddAccountScopedSelfTree(f, account: true);
        var pageMcp = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [], [f.Observer]);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("store_id=5"));
        Assert.Contains("tree_id", error.Message);
        Assert.Contains("账号归属", error.Message);
        Assert.Equal(before, f.Snapshot());
        await Save("(`STORE_ID` = @CURRENT_STORE_ID)");
        Assert.Equal(2, f.Provider.Rows["config_page"].Count(page => SqlRowStore.Id(page, "config_table_id") == 10));

        Task Save(string condition) => mcp
            ? pageMcp.CreateAsync("10", null, null, JsonSerializer.SerializeToElement(new { name = "新页", whereSql = condition }), CancellationToken.None)
            : f.Session.InTransactionAsync(async () =>
            {
                var page = Row(("id", 34L), ("name", "新页"), ("config_table_id", 10L), ("yz_project_id", 1L),
                    ("yz_admin_type_id", 90L), ("where_sql", condition));
                ConfigurationMaterializedValues.Page(page, f.Get("config_table", 10));
                await f.Store.InsertAsync("config_page", page, CancellationToken.None);
                await f.Observer.BeforeCommitAsync(f.Context("config_page", 34, page, creating: true));
                return true;
            });
    }

    /// <summary>从表建页沿用缓存所需归属，复制保留原页的完整数据条件。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Self_tree_source_page_default_carries_only_required_account_conditions(bool globalWithoutProject, bool businessKey)
    {
        using var f = new Fixture();
        AddAccountScopedSelfTree(f, account: true);
        f.Get("config_page", 30)["where_sql"] = "store_id=@current_store_id AND name<>''";
        f.Add("config_column", Row(("id", 26L), ("config_table_id", 10L), ("yz_project_id", 1L),
            ("column_name", "name"), ("logical_type", "string")));
        if (globalWithoutProject)
        {
            f.Get("config_table", 10)["scope_kind"] = "global";
            f.Get("config_table", 11)["scope_kind"] = "global";
            f.Get("config_column", 25)["delete_no"] = DateTime.UnixEpoch;
        }
        if (businessKey)
        {
            f.Get("config_column", 20)["control_detail"] = """{"sourceMode":"selfTree","selfTree":{"table":"country","idField":"node_code","parentField":"parent_node_id"}}""";
            f.Add("config_column", Row(("id", 67L), ("config_table_id", 11L), ("yz_project_id", 1L),
                ("column_name", "node_code"), ("logical_type", "int64"), ("is_db_not_null", 1)));
            f.Add("config_index", Row(("id", 78L), ("config_table_id", 11L), ("yz_project_id", 1L), ("is_unique", 1), ("is_enabled", 1)));
            f.Add("config_index_column", Row(("id", 79L), ("config_index_id", 78L), ("config_column_id", 67L), ("yz_project_id", 1L)));
        }
        var actions = Actions(f);
        var copied = await actions.CopyPageAsync("30");
        Assert.Equal("store_id=@current_store_id AND name<>''", SqlRowStore.Text(f.Get("config_page", long.Parse(copied.PageId)), "where_sql"));
        var created = await actions.CreatePageAsync("10");
        var pageId = long.Parse(created.PageId);
        var syntax = FixedConditionPlan.Compile(SqlRowStore.Text(f.Get("config_page", pageId), "where_sql"), ["yz_project_id", "store_id"]);
        Assert.Equal(globalWithoutProject ? ["current_store_id"] : new[] { "current_yz_project_id", "current_store_id" }, syntax.Variables);
        Assert.Contains(f.Provider.Rows["config_page_column"], row => SqlRowStore.Id(row, "config_page_id") == pageId);
    }

    private static void AddAccountScopedSelfTree(Fixture f, bool account)
    {
        AddCascadeRootDictionary(f);
        f.Get("config_column", 21)["control_kind"] = "Text";
        var source = f.Get("config_column", 20);
        source["column_name"] = "tree_id";
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = """{"sourceMode":"selfTree","selfTree":{"table":"country","parentField":"parent_node_id"}}""";
        f.Add("config_column", Row(("id", 22L), ("config_table_id", 10L), ("yz_project_id", 1L),
            ("column_name", "tree_name"), ("logical_type", "string")));
        f.Add("config_column", Row(("id", 23L), ("config_table_id", 10L), ("yz_project_id", 1L),
            ("column_name", "store_id"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 24L), ("config_table_id", 10L), ("yz_project_id", 1L),
            ("column_name", "id"), ("logical_type", "int64"), ("is_db_not_null", 1)));
        f.Add("config_column", Row(("id", 25L), ("config_table_id", 10L), ("yz_project_id", 1L),
            ("column_name", "yz_project_id"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "parent_node_id"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 64L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "store_id"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 65L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "yz_project_id"), ("logical_type", "int64")));
        f.Add("config_column", Row(("id", 66L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "status"), ("logical_type", "int32")));
        AddSelectionProjection(f, 72, 32, 63);
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        f.Get("config_page", 30)["exact_data_manage_match_field"] = null;
        f.Get("config_page", 32)["exact_data_manage_match_field"] = null;
        const string baseCondition = "status=1";
        const string accountCondition = "store_id=@current_store_id";
        f.Get("config_page", 30)["where_sql"] = account ? accountCondition : "";
        f.Get("config_page", 32)["where_sql"] = account ? $"{baseCondition} AND {accountCondition}" : baseCondition;
    }

    /// <summary>增加另一个完整字典投影时保护已工作的级联，批量公布名称和父键应按最终结果检查。</summary>
    [Theory]
    [InlineData("web_page")]
    [InlineData("mcp_page")]
    [InlineData("web_field")]
    [InlineData("mcp_field")]
    [InlineData("mcp_create")]
    [InlineData("workbench")]
    [InlineData("copy_page")]
    [InlineData("table_page")]
    public async Task Cascade_page_guard_prevents_a_second_published_dictionary(string entry)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        var cascade = f.Get("config_column", 20);
        cascade["control_kind"] = "CascadeTree";
        cascade["column_name"] = "chosen_id";
        cascade["control_detail"] = """{"levels":[{"table":"department","columnPrefix":"outer"},{"table":"country","columnPrefix":"chosen","parentField":"region_id"}]}""";
        f.Get("config_column", 21)["control_kind"] = "Text";
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "region_id"), ("logical_type", "int64")));
        AddSelectionProjection(f, 72, 32, 63);
        f.Get("config_table", 11)["name"] = "国家字典";
        f.Get("config_table", 11)["yz_admin_type_id"] = 90L;
        f.Get("config_page", 32)["name"] = "原国家字典";
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        var activatePage = entry is "web_page" or "mcp_page";
        f.Add("config_page", Row(("id", 34L), ("config_table_id", 11L), ("yz_project_id", 1L), ("yz_admin_type_id", 90L),
            ("where_sql", activatePage ? "region_id=@parentId" : ""), ("exact_data_manage_match_field", null)));
        AddSelectionProjection(f, 73, 34, 63);
        if (entry != "mcp_create")
        {
            AddSelectionProjection(f, 74, 34, 62);
            f.Get("config_page_column", 74)["is_in_grid"] = activatePage ? 1 : 0;
            f.Get("config_page_column", 74)["is_in_edit"] = 0;
        }
        if (entry == "workbench")
        {
            f.Get("config_page_column", 73)["is_in_grid"] = 0;
            f.Get("config_page_column", 73)["is_in_edit"] = 0;
        }

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var pageMcp = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var fieldMcp = new McpPageColumnConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var actions = new ConfigurationActionsBusiness(f.Store, f.Registry, new MetadataRepository(f.Store, f.Registry),
            f.Authorization, f.Ids, f.Observer);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Save);
        Assert.Contains("级联候选页 32", error.Message);
        Assert.Contains("会造成多个候选页", error.Message);
        Assert.Equal(before, f.Snapshot());

        if (entry == "workbench")
        {
            // 只开放父字段还不能成为候选，正常的部分配置可以保存。
            var fields = await workbench.PageFieldsAsync("34");
            await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[] { new { id = "73", isInGrid = 1 } }),
                fields.Revision);
            Assert.Equal(1L, SqlRowStore.Id(f.Get("config_page_column", 73), "is_in_grid"));
        }
        // 同一字典允许有其他管理入口，撤去级联引用后备用页面可以公开这些字段。
        f.Get("config_column", 20)["control_kind"] = "Text";
        await Save();

        async Task Save()
        {
            var display = JsonSerializer.SerializeToElement(new { isInGrid = 1 });
            switch (entry)
            {
                case "mcp_page":
                    await pageMcp.UpdateAsync("34", JsonSerializer.SerializeToElement(new { whereSql = "" }), default);
                    break;
                case "mcp_field":
                    await fieldMcp.UpdateAsync("74", display, default);
                    break;
                case "mcp_create":
                    await fieldMcp.CreateAsync("34", "62", "字典名", display, default);
                    break;
                case "workbench":
                    var fields = await workbench.PageFieldsAsync("34");
                    await workbench.SavePageFieldsAsync(
                        JsonSerializer.SerializeToElement(new[] { new { id = "73", isInGrid = 1 }, new { id = "74", isInGrid = 1 } }),
                        fields.Revision);
                    break;
                case "copy_page":
                    await actions.CopyPageAsync("32");
                    break;
                case "table_page":
                    await actions.CreatePageAsync("11");
                    break;
                default:
                    var table = activatePage ? "config_page" : "config_page_column";
                    var tableId = activatePage ? "6191173858623488" : "6218035521716224";
                    var id = activatePage ? 34L : 74L;
                    var pageId = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == tableId).Id;
                    var patch = new Dictionary<string, object?> { [activatePage ? "where_sql" : "is_in_grid"] = activatePage ? "" : 1 };
                    await f.Session.InTransactionAsync(async () =>
                    {
                        var original = f.Get(table, id);
                        var after = new Dictionary<string, object?>(original);
                        foreach (var (key, value) in patch) after[key] = value;
                        await guard.BeforeWriteAsync(new(pageId, table, RecordMutationOperation.Update, id,
                            f.Authorization.RequireAdministrator(), original, after, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                        Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
                        await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
                        return true;
                    });
                    break;
            }
        }
    }

    /// <summary>按主键显示的根字典无需显式字段映射，新页面本身可让唯一候选失效。</summary>
    [Theory]
    [InlineData("web")]
    [InlineData("mcp")]
    [InlineData("copy")]
    [InlineData("fromTable")]
    public async Task Cascade_primary_label_protects_existing_dictionary_when_creating_pages(string entry)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        var root = f.Get("config_column", 20);
        root["control_kind"] = "CascadeTree";
        root["control_detail"] = """{"levels":[{"table":"country","idField":"ID","nameField":"ID"},{"table":"department","parentField":"country_id"}]}""";
        f.Get("config_column", 21)["control_kind"] = "Text";
        f.Get("config_table", 11)["name"] = "国家";
        f.Get("config_table", 11)["yz_admin_type_id"] = 90L;
        f.Get("config_page", 32)["name"] = "按主键显示的原字典";
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        f.Get("config_page_column", 71)["is_in_grid"] = 0;
        f.Add("config_column", Row(("id", 65L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "yz_project_id"), ("logical_type", "int64"), ("column_type", "bigint")));
        f.Add("config_column", Row(("id", 66L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "region_id"), ("logical_type", "int64"), ("column_type", "bigint")));
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var mcp = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var actions = new ConfigurationActionsBusiness(f.Store, f.Registry, metadata, f.Authorization, f.Ids, f.Observer);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(entry));
        Assert.Contains("级联候选页 32", error.Message);
        Assert.Contains("会造成多个候选页", error.Message);
        Assert.Equal(before, f.Snapshot());

        // 仍可保存只依赖请求父参数的业务子页。原字典引用保持有效。
        await Save("mcp", "region_id=@parentId");
        Assert.Equal("32", (await metadata.LoadProjectAsync("1")).ConfigPages
            .Single(page => page.ConfigTableId == "11" && page.WhereSql.Length == 0).Id);
        // 解除级联后，同一张表可以继续增加普通页面。
        root = f.Get("config_column", 20);
        root["control_kind"] = "Text";
        await Save(entry);

        async Task Save(string mode, string whereSql = "")
        {
            switch (mode)
            {
                case "mcp":
                    await mcp.CreateAsync("11", null, null,
                        JsonSerializer.SerializeToElement(new { name = "备用字典", whereSql }), default);
                    break;
                case "copy":
                    await actions.CopyPageAsync("32");
                    break;
                case "fromTable":
                    await actions.CreatePageAsync("11");
                    break;
                default:
                    await f.Session.InTransactionAsync(async () =>
                    {
                        var values = Row(("id", 34L), ("config_table_id", 11L), ("yz_project_id", 1L),
                            ("name", "备用字典"), ("config_table_table_name", "country"),
                            ("yz_admin_type_id", 90L), ("where_sql", whereSql));
                        await f.Store.InsertAsync("config_page", values);
                        await f.Observer.BeforeCommitAsync(f.Context("config_page", 34, values, creating: true));
                        return true;
                    });
                    break;
            }
        }
    }

    /// <summary>没有显式字段映射的已发布主键字典，也须保护页面换表前后实际候选。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changing_page_table_preserves_the_primary_label_dictionary(bool movingIntoDictionary)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        var source = f.Get("config_column", 20);
        source["control_kind"] = "CascadeTree";
        source["control_detail"] = """{"levels":[{"table":"country","nameField":"id"},{"table":"department","parentField":"country_id"}]}""";
        f.Get("config_column", 21)["control_kind"] = "Text";
        f.Get("config_page", 32)["yz_admin_type_id"] = 90L;
        f.Get("config_page_column", 71)["delete_no"] = BusinessCalendar.Now;
        f.Add("config_table", Row(("id", 12L), ("table_name", "separate"), ("name", "备用表"), ("yz_project_id", 1L)));
        f.Add("config_page", Row(("id", 34L), ("config_table_id", 12L), ("config_table_table_name", "separate"),
            ("yz_project_id", 1L), ("yz_admin_type_id", 90L), ("where_sql", ""), ("exact_data_manage_match_field", null)));
        f.Add("config_column", Row(("id", 65L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "region_id"), ("logical_type", "int64"), ("column_type", "bigint")));
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var page = f.Registry.Platform.ConfigPages.Single(item => item.Id == "6191175925956608");
        var movingPage = movingIntoDictionary ? 34L : 32L;
        var targetTable = movingIntoDictionary ? 11L : 12L;
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Move());
        Assert.Contains("级联候选页 32", error.Message);
        if (movingIntoDictionary) Assert.Contains("会造成多个候选页", error.Message);
        Assert.Equal(before, f.Snapshot());

        if (movingIntoDictionary)
        {
            // 同时配置实际父参数后，移动进来的页面属于子页，不与原字典竞争。
            await Move("region_id=@parentId");
            Assert.Equal("region_id=@parentId", f.Get("config_page", movingPage)["where_sql"]);
        }
        else
        {
            // 已有两个隐式候选时，明确绑定仍不能随页面换表一起失效。
            f.Add("config_page", Row(("id", 35L), ("config_table_id", 11L), ("yz_project_id", 1L), ("yz_admin_type_id", 90L)));
            f.Get("config_column", 21)["control_kind"] = "List";
            f.Get("config_column", 21)["control_detail"] = """{"tableId":"11","pageId":"32","nameField":"id"}""";
            var referenced = f.Snapshot();
            var explicitReference = await Assert.ThrowsAsync<BusinessRuleException>(() => Move());
            Assert.Contains("country_id", explicitReference.Message);
            Assert.Contains("下拉目标页面", explicitReference.Message);
            Assert.Equal(referenced, f.Snapshot());

            // 解除明确绑定后可迁出一个候选，恢复原级联的唯一字典。
            f.Get("config_column", 21)["control_kind"] = "Text";
            await Move();
            Assert.Equal(11L, f.Get("config_page", 35)["config_table_id"]);
        }
        Assert.Equal(targetTable, f.Get("config_page", movingPage)["config_table_id"]);

        Task<bool> Move(string? condition = null) => f.Session.InTransactionAsync(async () =>
        {
            var actor = f.Authorization.RequireAdministrator();
            var transaction = f.Session.CurrentTransaction!;
            var original = new Dictionary<string, object?>(f.Get("config_page", movingPage));
            original.TryAdd("where_sql", "");
            original.TryAdd("exact_data_manage_match_field", null);
            var patch = Row(("config_table_id", targetTable),
                ("config_table_table_name", SqlRowStore.Text(f.Get("config_table", targetTable), "table_name")));
            if (condition is not null) patch["where_sql"] = condition;
            var current = new Dictionary<string, object?>(original);
            foreach (var (key, value) in patch) current[key] = value;
            const RecordMutationOperation operation = RecordMutationOperation.Update;
            await guard.BeforeMutationAsync(new(page.Id, "config_page", operation, actor, transaction));
            await guard.BeforeWriteAsync(new(page.Id, "config_page", operation, movingPage,
                actor, original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", movingPage, patch));
            await f.Observer.BeforeCommitAsync(new(page.Id, "config_page", movingPage, actor.ProjectId, patch, false, transaction));
            return true;
        });
    }

    /// <summary>已发布自树和跨表级联使用的目标字段不能改成无法读取的类型。</summary>
    [Theory]
    [InlineData(false, "parent_code", false)]
    [InlineData(false, "label", true)]
    [InlineData(false, "node_code", false)]
    [InlineData(true, "parent_code", true)]
    [InlineData(true, "label", false)]
    [InlineData(true, "node_code", false)]
    public async Task Changing_cascade_dictionary_field_preserves_its_supported_type(bool selfTree, string field, bool overlay)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        const string primaryLeaf = "department_id";
        const string target = "country";
        var leaf = f.Get("config_column", 20);
        leaf["control_kind"] = "CascadeTree";
        leaf["column_name"] = selfTree ? primaryLeaf : "country_id";
        leaf["control_detail"] = overlay ? Definition("other_dictionary") : Definition(target);
        if (overlay) f.Get("config_page_column", 40)["control_detail"] = Definition(target);
        f.Get("config_column", 21)["column_name"] = "parent_selection";
        f.Get("config_column", 21)["control_kind"] = "Text";
        foreach (var (id, name, type) in new[] { (63L, "parent_code", "int64"), (64L, "label", "string"), (65L, "node_code", "int64") })
        {
            f.Add("config_column", Row(("id", id), ("config_table_id", 11L), ("yz_project_id", 1L), ("column_name", name),
                ("logical_type", type), ("column_type", type == "string" ? "varchar" : "bigint"), ("control_kind", "Text"), ("is_db_not_null", 1)));
            AddSelectionProjection(f, id + 20, 32, id);
        }
        if (field == "node_code") AddUniqueIndex(f);
        var idToChange = field switch { "parent_code" => 63L, "label" => 64L, _ => 65L };
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416");
        var invalidType = field == "label" ? "json" : "int";
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(invalidType));
        Assert.Contains("级联目标字段 country." + field, error.Message);
        Assert.Contains(overlay ? "页面 30 的字段覆盖" : "字段 " + leaf["column_name"], error.Message);
        Assert.Equal(before, f.Snapshot());

        if (field == "label")
        {
            // 整数也是受支持的单值显示类型，修改后可继续使用原字典。
            await Change("int");
            Assert.Equal("int32", f.Get("config_column", idToChange)["logical_type"]);
        }
        else if (field == "parent_code")
        {
            // 主键为整数时仍可使用原来已支持的物理文本父键。
            await Change("varchar");
            Assert.Equal("string", f.Get("config_column", idToChange)["logical_type"]);
        }
        else
        {
            f.Get("config_column", 20)["control_kind"] = "Text";
            await Change(invalidType);
            Assert.Equal("int32", f.Get("config_column", idToChange)["logical_type"]);
        }

        string Definition(string table)
        {
            var key = field == "node_code" ? "node_code" : "id";
            var level = new { table, nameField = "label", idField = key, parentField = "parent_code" };
            return selfTree
                ? JsonSerializer.Serialize(new { sourceMode = "selfTree", selfTree = level })
                : JsonSerializer.Serialize(new
                {
                    levels = new[] { new { table = "department", nameField = "name", idField = "id", parentField = "" }, level }
                });
        }

        void AddUniqueIndex(Fixture fixture)
        {
            fixture.Add("config_index", Row(("id", 101L), ("config_table_id", 11L), ("yz_project_id", 1L),
                ("index_name", "uk_node_code"), ("is_unique", 1), ("is_enabled", 1)));
            fixture.Add("config_index_column", Row(("id", 102L), ("config_index_id", 101L), ("config_column_id", 65L),
                ("yz_project_id", 1L), ("sort_no", 10)));
        }

        Task<bool> Change(string physicalType) => f.Session.InTransactionAsync(async () =>
        {
            var actor = f.Authorization.RequireAdministrator();
            var transaction = f.Session.CurrentTransaction!;
            var original = new Dictionary<string, object?>(f.Get("config_column", idToChange));
            original.TryAdd("is_virtual_column", 0);
            original.TryAdd("is_join_column", 0);
            var patch = Row(("column_type", physicalType));
            var current = new Dictionary<string, object?>(original) { ["column_type"] = physicalType };
            const RecordMutationOperation operation = RecordMutationOperation.Update;
            await guard.BeforeMutationAsync(new(page.Id, "config_column", operation, actor, transaction));
            await guard.BeforeWriteAsync(new(page.Id, "config_column", operation, idToChange,
                actor, original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", idToChange, patch));
            await f.Observer.BeforeCommitAsync(new(page.Id, "config_column", idToChange, actor.ProjectId, patch, false, transaction));
            return true;
        });
    }

    /// <summary>仍使用文本节点键时，父列和来源选择位的改型应整笔回滚。</summary>
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true, true)]
    public async Task Text_cascade_storage_cannot_be_changed_to_bigint_while_it_keeps_a_text_key(
        bool selfTree, bool editSelection, bool mcp, bool nonRedundant = false)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        if (nonRedundant) f.Get("config_table", 10)["is_rongyu"] = 0;
        var leaf = f.Get("config_column", 20);
        leaf["control_kind"] = "CascadeTree";
        leaf["control_detail"] = selfTree
            ? """{"sourceMode":"selfTree","selfTree":{"table":"country","idField":"node_code","parentField":"parent_code"}}"""
            : """{"levels":[{"table":"country","idField":"node_code"},{"table":"district","columnPrefix":"department","parentField":"country_code"}]}""";
        var root = f.Get("config_column", 21);
        root["control_kind"] = "Text";
        var selection = selfTree ? leaf : root;
        selection["name"] = "选择编码";
        selection["logical_type"] = "string";
        selection["column_type"] = "varchar";
        selection["column_length"] = "32";
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "district")));
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "node_code"), ("logical_type", "string"), ("column_type", "varchar"), ("column_length", "32"),
            ("control_kind", "Text"), ("is_db_not_null", 1)));
        var parent = selfTree ? "parent_code" : "country_code";
        f.Add("config_column", Row(("id", 64L), ("config_table_id", selfTree ? 11L : 12L), ("yz_project_id", 1L),
            ("column_name", parent), ("name", "上级编码"), ("logical_type", "string"), ("column_type", "varchar"),
            ("column_length", "32"), ("control_kind", "Text")));
        f.Add("config_index", Row(("id", 101L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("index_name", "uq_node_code"), ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 102L), ("config_index_id", 101L), ("config_column_id", 63L),
            ("yz_project_id", 1L), ("sort_no", 10)));
        var field = editSelection ? SqlRowStore.Id(selection) : 64;
        var repository = new MetadataRepository(f.Store, f.Registry);
        var catalog = await repository.LoadProjectAsync("1");
        Assert.Equal("101", CascadeTreeStorageColumns.ResolveNodeKey(catalog,
            catalog.ConfigTables.Single(table => table.Id == "11"), "node_code").IndexId);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, repository),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var api = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416");
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Change);
        Assert.Contains("country.node_code", error.Message);
        Assert.Contains("文本", error.Message);
        Assert.Equal(before, f.Snapshot());

        f.Get("config_column", 63)["logical_type"] = "int64";
        f.Get("config_column", 63)["column_type"] = "bigint";
        await Change();
        Assert.Equal("int64", f.Get("config_column", field)["logical_type"]);

        Task Change() => mcp
            ? api.UpdateAsync(field.ToString(CultureInfo.InvariantCulture),
                JsonSerializer.SerializeToElement(new { columnType = "bigint" }), null, default)
            : f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var transaction = f.Session.CurrentTransaction!;
                var original = new Dictionary<string, object?>(f.Get("config_column", field));
                original.TryAdd("is_virtual_column", 0);
                original.TryAdd("is_join_column", 0);
                var patch = Row(("column_type", "bigint"));
                var current = new Dictionary<string, object?>(original) { ["column_type"] = "bigint" };
                const RecordMutationOperation operation = RecordMutationOperation.Update;
                await guard.BeforeMutationAsync(new(page.Id, "config_column", operation, actor, transaction));
                await guard.BeforeWriteAsync(new(page.Id, "config_column", operation, field,
                    actor, original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", field, patch));
                await f.Observer.BeforeCommitAsync(new(page.Id, "config_column", field, actor.ProjectId, patch, false, transaction));
                return true;
            });
    }

    /// <summary>仍有 INT 父列或功能表参数时，节点键改型必须整体回滚。</summary>
    [Theory]
    [InlineData("self-parent", false)]
    [InlineData("cross-parent", true)]
    [InlineData("form-leaf", true)]
    [InlineData("form-ancestor", false)]
    public async Task Widening_an_int32_cascade_key_preserves_narrow_consumers(string usage, bool mcp)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        var selfTree = usage is "self-parent" or "form-leaf";
        var function = usage.StartsWith("form-", StringComparison.Ordinal);
        f.Get("config_table", 10)["is_function_table"] = function ? 1 : 0;
        var leaf = f.Get("config_column", 20);
        leaf["control_kind"] = "CascadeTree";
        leaf["control_detail"] = selfTree
            ? """{"sourceMode":"selfTree","selfTree":{"table":"country","idField":"node_code","parentField":"parent_code"}}"""
            : """{"levels":[{"table":"country","idField":"node_code"},{"table":"department","parentField":"country_code"}]}""";
        if (function) leaf["is_virtual_column"] = 1;
        var root = f.Get("config_column", 21);
        root["control_kind"] = "Text";
        root["control_detail"] = "";
        if (function) root["is_virtual_column"] = 1;
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "parent_code"), ("name", "上级编码"), ("logical_type", "int64"), ("column_type", "bigint")));
        f.Add("config_column", Row(("id", 64L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "node_code"), ("name", "节点编码"), ("logical_type", "int32"), ("column_type", "int"),
            ("column_length", "50"), ("control_kind", "Text"), ("is_db_not_null", 1)));
        f.Add("config_index", Row(("id", 101L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("index_name", "uq_node_code"), ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 102L), ("config_index_id", 101L), ("config_column_id", 64L),
            ("yz_project_id", 1L), ("sort_no", 10)));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "department")));
        // 使用原配置中已有的非外键命名，校验物理 INT 父列而非通用 bigint 外键归一。
        f.Add("config_column", Row(("id", 66L), ("config_table_id", 12L), ("yz_project_id", 1L),
            ("column_name", "country_code"), ("name", "国家编码"), ("logical_type", "int64"), ("column_type", "bigint")));
        var dependent = usage switch { "self-parent" => 63L, "cross-parent" => 66L, "form-leaf" => 20L, _ => 21L };
        f.Get("config_column", dependent)["logical_type"] = "int32";
        f.Get("config_column", dependent)["column_type"] = "int";

        var catalog = await new MetadataRepository(f.Store, f.Registry).LoadProjectAsync("1");
        var country = catalog.ConfigTables.Single(table => table.Id == "11");
        Assert.Equal("101", CascadeTreeStorageColumns.ResolveNodeKey(catalog, country, "node_code").IndexId);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var api = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416");
        var before = f.Snapshot();
        foreach (var newType in new[] { "bigint", "varchar" })
        {
            var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(64, newType));
            Assert.Contains("country.node_code", rejected.Message);
            Assert.Contains("整数引用", rejected.Message);
            Assert.Equal(before, f.Snapshot());
        }

        await Change(dependent, "bigint");
        await Change(64, "bigint");
        Assert.Equal("int64", f.Get("config_column", dependent)["logical_type"]);
        Assert.Equal("int64", f.Get("config_column", 64)["logical_type"]);
        Assert.Equal(64L, SqlRowStore.Id(f.Get("config_index_column", 102), "config_column_id"));
        // 父列扩展为 BIGINT 后可以使用新整数键，但数字范围扩大并不会使它能保存文本键。
        var widened = f.Snapshot();
        var textRejected = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(64, "varchar"));
        Assert.Contains("country.node_code", textRejected.Message);
        Assert.Equal(widened, f.Snapshot());
        if (usage == "form-leaf")
        {
            await Change(63, "varchar");
            await Change(20, "varchar");
            await Change(64, "varchar");
            Assert.Equal("string", f.Get("config_column", 64)["logical_type"]);
        }

        Task Change(long id, string physicalType) => mcp
            ? api.UpdateAsync(id.ToString(CultureInfo.InvariantCulture),
                JsonSerializer.SerializeToElement(new { columnType = physicalType }), null, default)
            : f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var transaction = f.Session.CurrentTransaction!;
                var original = new Dictionary<string, object?>(f.Get("config_column", id));
                original.TryAdd("control_kind", "Text");
                original.TryAdd("is_virtual_column", 0);
                original.TryAdd("is_join_column", 0);
                var patch = Row(("column_type", physicalType));
                var current = new Dictionary<string, object?>(original) { ["column_type"] = physicalType };
                const RecordMutationOperation operation = RecordMutationOperation.Update;
                await guard.BeforeMutationAsync(new(page.Id, "config_column", operation, actor, transaction));
                await guard.BeforeWriteAsync(new(page.Id, "config_column", operation, id,
                    actor, original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", id, patch));
                await f.Observer.BeforeCommitAsync(new(page.Id, "config_column", id, actor.ProjectId, patch, false, transaction));
                return true;
            });
    }

    /// <summary>修改已发布的 INT 父列标题或回传原类型时，保持实际字典键的位宽。</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task Editing_a_published_int32_cascade_parent_preserves_its_type(bool selfTree, bool mcp, bool directControl = false)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        var source = f.Get("config_column", 20);
        var detail = selfTree
            ? """{"sourceMode":"selfTree","selfTree":{"table":"country","idField":"node_code","parentField":"parent_id"}}"""
            : """{"levels":[{"table":"country","idField":"node_code"},{"table":"department","parentField":"country_id"}]}""";
        if (!directControl)
        {
            source["control_kind"] = "CascadeTree";
            source["control_detail"] = detail;
        }
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "department")));
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "node_code"), ("name", "节点编码"), ("logical_type", "int32"), ("column_type", "int"),
            ("control_kind", "Text"), ("is_db_not_null", 1)));
        f.Add("config_column", Row(("id", 64L), ("config_table_id", selfTree ? 11L : 12L), ("yz_project_id", 1L),
            ("column_name", selfTree ? "parent_id" : "country_id"), ("name", "级联父级"),
            ("logical_type", "int32"), ("column_type", "int"), ("control_kind", "Text"), ("control_detail", "")));
        f.Add("config_index", Row(("id", 101L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("index_name", "uq_node_code"), ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 102L), ("config_index_id", 101L), ("config_column_id", 63L),
            ("yz_project_id", 1L), ("sort_no", 10)));
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var api = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416");

        await Save("所属上级", cascadeDetail: directControl ? detail : null);
        Assert.Equal("所属上级", f.Get("config_column", 64)["name"]);
        Assert.Equal("int32", f.Get("config_column", 64)["logical_type"]);
        if (directControl)
        {
            Assert.Equal("CascadeTree", f.Get("config_column", 64)["control_kind"]);
            Assert.Equal(detail, f.Get("config_column", 64)["control_detail"]);
            f.Add("config_page_column", Row(("id",72L),("yz_project_id",1L),("config_page_id",32L),
                ("config_column_id",64L),("is_in_grid",1),("is_in_edit",1)));
            var overlay = detail.Replace("\"parent_id\"", "\"parent_id\",\"filterMatchMode\":\"exact\"");
            await SaveOverlay(overlay);
            Assert.Equal(overlay, f.Get("config_page_column", 72)["control_detail"]);
            var saved = f.Snapshot();
            var invalid = await Record.ExceptionAsync(() => Save("错误上级", "int", detail.Replace("node_code", "id")));
            Assert.True(invalid is ArgumentException or BusinessRuleException, invalid?.Message);
            await Assert.ThrowsAsync<BusinessRuleException>(() => SaveOverlay(overlay.Replace("parent_id", "foreign_id")));
            Assert.Equal(saved, f.Snapshot());
        }
        await Save("所属区域", "int");
        Assert.Equal("int32", f.Get("config_column", 64)["logical_type"]);
        // 历史快照中若节点键已改成 BIGINT，不能仅凭父列旧值放行。
        f.Get("config_column", 63)["logical_type"] = "int64";
        var incompatible = f.Snapshot();
        await Assert.ThrowsAsync<ArgumentException>(() => Save("不兼容的上级"));
        Assert.Equal(incompatible, f.Snapshot());
        f.Get("config_column", 63)["logical_type"] = "int32";
        await Save("所属区域", "bigint");
        Assert.Equal("int64", f.Get("config_column", 64)["logical_type"]);
        // 旧物理类型回传时保留已经明确保存过的 BIGINT，不因界面用 int 表示整数而缩窄。
        await Save("所属区域重命名", "int");
        Assert.Equal("int64", f.Get("config_column", 64)["logical_type"]);

        Task Save(string name, string? physicalType = null, string? cascadeDetail = null)
        {
            var patch = Row(("name", name));
            if (physicalType is not null) patch[mcp ? "columnType" : "column_type"] = physicalType;
            if (cascadeDetail is not null)
            {
                patch[mcp ? "controlKind" : "control_kind"] = "CascadeTree";
                patch[mcp ? "controlDetail" : "control_detail"] = cascadeDetail;
            }
            if (mcp)
                return api.UpdateAsync("64", JsonSerializer.SerializeToElement(patch), null, default);
            return f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var transaction = f.Session.CurrentTransaction!;
                var original = new Dictionary<string, object?>(f.Get("config_column", 64));
                original.TryAdd("is_virtual_column", 0);
                original.TryAdd("is_join_column", 0);
                var current = new Dictionary<string, object?>(original);
                foreach (var (key, value) in patch) current[key] = value;
                const RecordMutationOperation operation = RecordMutationOperation.Update;
                await guard.BeforeMutationAsync(new(page.Id, "config_column", operation, actor, transaction));
                await guard.BeforeWriteAsync(new(page.Id, "config_column", operation, 64,
                    actor, original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", 64, patch));
                await f.Observer.BeforeCommitAsync(new(page.Id, "config_column", 64, actor.ProjectId, patch, false, transaction));
                return true;
            });
        }

        Task SaveOverlay(string definition) => f.Session.InTransactionAsync(async () =>
        {
            var patch = Row(("control_detail", definition));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 72, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 72, patch));
            return true;
        });
    }

    /// <summary>原批量入口用实际级联定义校验尚未落库的 INT 父列，预检和保存共用证明。</summary>
    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(true, true, 0)]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 1)]
    public async Task Configured_int32_cascade_parent_can_be_added_through_batch_configuration(bool selfTree, bool mcp, int redundant)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        f.Get("config_table", 11)["is_rongyu"] = redundant;
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "department"), ("is_rongyu", redundant)));
        var source = f.Get("config_column", 20);
        source["control_kind"] = "CascadeTree";
        var definition = selfTree
            ? """{"sourceMode":"selfTree","selfTree":{"table":"country","idField":"node_code","parentField":"parent_id"}}"""
            : """{"levels":[{"table":"country","idField":"node_code"},{"table":"department","parentField":"country_id"}]}""";
        source["control_detail"] = definition;
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "node_code"), ("name", "节点编码"), ("logical_type", "int32"), ("column_type", "int"), ("is_db_not_null", 1)));
        f.Add("config_index", Row(("id", 101L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("index_name", "uq_node_code"), ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 102L), ("config_index_id", 101L), ("config_column_id", 63L),
            ("yz_project_id", 1L), ("sort_no", 10)));
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var tableId = selfTree ? "11" : "12";
        var fieldName = selfTree ? "parent_id" : "country_id";
        var content = Content(fieldName);
        var before = f.Snapshot();
        var preview = Assert.Single((await Preview(content)).Rows);
        Assert.Empty(preview.Errors);
        Assert.Equal("int32", preview.LogicalType);
        Assert.Equal(before, f.Snapshot());

        var unrelated = Assert.Single((await Preview(Content("unrelated_id"))).Rows);
        Assert.Contains(unrelated.Errors, error => error.Field == "columnType");
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => Save(Content(fieldName, "unrelated_id")));
        Assert.Equal(before, f.Snapshot());
        // 离线仓储回滚会替换行对象，模拟配置变更前须读取恢复后的源字段。
        f.Get("config_column", 20)["control_detail"] = definition.Replace("node_code", "id", StringComparison.Ordinal);
        var wide = f.Snapshot();
        Assert.Contains(Assert.Single((await Preview(content)).Rows).Errors, error => error.Field == "columnType");
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => Save(content));
        Assert.Equal(wide, f.Snapshot());

        // 取消宽键引用后，按原批量入口实际新增并核对回读的物理类型。
        f.Get("config_column", 20)["control_detail"] = definition;
        await Save(content);
        var field = Assert.Single(f.Provider.Rows["config_column"], row =>
            SqlRowStore.Text(row, "config_table_id") == tableId && SqlRowStore.Text(row, "column_name") == fieldName);
        Assert.Equal("int32", field["logical_type"]);
        Assert.Equal("int", field["column_type"]);

        static string Content(params string[] columnNames) => JsonSerializer.Serialize(columnNames.Select(columnName =>
            new { name = columnName, columnName, columnType = "int" }));
        JsonElement Body(string input) => JsonSerializer.SerializeToElement(new { config_table_id = tableId, content = input });
        Task<BatchColumnPreview> Preview(string input) => mcp
            ? workbench.PreviewMcpColumnsAsync(tableId, input, default)
            : workbench.PreviewBatchColumnsAsync(Body(input));
        Task Save(string input) => mcp
            ? workbench.SaveMcpColumnsAsync(tableId, input, default)
            : workbench.SaveBatchColumnsAsync(Body(input));
    }

    /// <summary>同批新增控件和父列时，两种顺序以及跨表工具调用共用完整配置。</summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, false, true)]
    public async Task Batch_can_add_an_int32_parent_and_its_cascade_control_together(bool mcp, bool crossTable, bool parentFirst,
        bool directControl = false)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "department")));
        f.Add("config_page", Row(("id", 33L), ("config_table_id", 12L), ("yz_project_id", 1L), ("yz_admin_type_id", 90L)));
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "node_code"), ("name", "节点编码"), ("logical_type", "int32"), ("column_type", "int"), ("is_db_not_null", 1)));
        f.Add("config_index", Row(("id", 101L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("index_name", "uq_node_code"), ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 102L), ("config_index_id", 101L), ("config_column_id", 63L),
            ("yz_project_id", 1L), ("sort_no", 10)));
        var parentTable = crossTable ? "12" : "11";
        var sourceTable = crossTable ? "10" : "11";
        const string parentName = "upper_code_id";
        const string controlName = "selected_department_id";
        var detail = crossTable
            ? """{"levels":[{"table":"country","columnPrefix":"branch_country","idField":"node_code"},{"table":"department","columnPrefix":"selected_department","parentField":"upper_code_id"}]}"""
            : """{"sourceMode":"selfTree","selfTree":{"table":"country","idField":"node_code","parentField":"upper_code_id"}}""";
        var parent = Row(("name", "上一级编码"), ("columnName", parentName), ("columnType", "int"));
        var control = Row(("name", "级联选择"), ("columnName", controlName), ("columnType", "bigint"),
            ("controlKind", "CascadeTree"), ("controlDetail", detail));
        if (directControl)
        {
            parent["controlKind"] = "CascadeTree";
            parent["controlDetail"] = detail;
        }
        if (mcp)
        {
            parent["configTableId"] = parentTable;
            control["configTableId"] = sourceTable;
        }
        var content = JsonSerializer.Serialize(parentFirst ? new[] { parent, control } : new[] { control, parent });
        var body = JsonSerializer.SerializeToElement(new { config_table_id = parentTable, content });
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var before = f.Snapshot();
        var preview = mcp ? await workbench.PreviewMcpColumnsAsync(parentTable, content, default)
            : await workbench.PreviewBatchColumnsAsync(body);
        Assert.All(preview.Rows, row => Assert.Empty(row.Errors));
        Assert.Equal("int32", Assert.Single(preview.Rows, row => row.ColumnName == parentName).LogicalType);
        Assert.Equal(before, f.Snapshot());

        var writes = 0;
        f.Provider.SkipWrite = (sql, _) => sql.StartsWith("INSERT INTO `config_page_column` ", StringComparison.Ordinal) &&
            ++writes == 2;
        await Assert.ThrowsAnyAsync<InvalidOperationException>(Save);
        Assert.Equal(2, writes);
        Assert.Equal(before, f.Snapshot());
        f.Provider.SkipWrite = null;
        await Save();
        var savedParent = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == parentName);
        var savedControl = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == controlName);
        Assert.Equal(parentTable, SqlRowStore.Text(savedParent, "config_table_id"));
        Assert.Equal(sourceTable, SqlRowStore.Text(savedControl, "config_table_id"));
        Assert.Equal("int32", savedParent["logical_type"]);
        if (directControl)
            Assert.Equal(detail, savedParent["control_detail"]);
        Assert.Equal(detail, savedControl["control_detail"]);
        Assert.Equal(parentFirst, SqlRowStore.Id(savedParent) < SqlRowStore.Id(savedControl));
        Assert.Contains(f.Provider.Rows["config_page_column"], row =>
            SqlRowStore.Id(row, "config_column_id") == SqlRowStore.Id(savedParent));
        Assert.Contains(f.Provider.Rows["config_page_column"], row =>
            SqlRowStore.Id(row, "config_column_id") == SqlRowStore.Id(savedControl));

        Task Save() => mcp ? workbench.SaveMcpColumnsAsync(parentTable, content, default)
            : workbench.SaveBatchColumnsAsync(body);
    }

    /// <summary>业务表使用独立 INT 叶列选取字典的 INT 业务键，配置入口和页面继承须保存真实位宽。</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 1, true)]
    [InlineData(true, 0, true)]
    public async Task Independent_cascade_int32_leaf_can_be_saved_from_both_configuration_entries(bool mcp, int storage, bool crossTable=false)
    {
        using var f = new Fixture();
        AddCascadeRootDictionary(f);
        f.Get("config_table", 10)["is_rongyu"] = storage;
        f.Add("config_column", Row(("id", 63L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "node_code"), ("name", "节点编码"), ("logical_type", "int32"), ("column_type", "int"), ("is_db_not_null", 1)));
        f.Add("config_column", Row(("id", 64L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("column_name", "upper_code"), ("name", "上级编码"), ("logical_type", crossTable ? "int64" : "int32"), ("column_type", crossTable ? "bigint" : "int")));
        f.Add("config_index", Row(("id", 101L), ("config_table_id", 11L), ("yz_project_id", 1L),
            ("index_name", "uq_node_code"), ("is_unique", 1), ("is_enabled", 1)));
        f.Add("config_index_column", Row(("id", 102L), ("config_index_id", 101L), ("config_column_id", 63L),
            ("yz_project_id", 1L), ("sort_no", 10)));
        var detail = crossTable
            ? """{"sourceMode":"crossTable","levels":[{"table":"country","key":"root","columnPrefix":"root_country"},{"table":"country","key":"chosen","columnPrefix":"chosen_country","idField":"node_code","parentField":"upper_code"}]}"""
            : """{"sourceMode":"selfTree","selfTree":{"table":"country","idField":"node_code","parentField":"upper_code"}}""";
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var wide = detail.Replace("node_code", "id", StringComparison.Ordinal);
        var before = f.Snapshot();
        Assert.NotEmpty(Assert.Single((await Preview(wide)).Rows).Errors);
        await Assert.ThrowsAsync<BatchColumnValidationException>(() => Save(wide));
        Assert.Equal(before, f.Snapshot());
        var valid = Assert.Single((await Preview(detail)).Rows);
        Assert.Empty(valid.Errors);
        Assert.Equal("int32", valid.LogicalType);
        Assert.Equal(before, f.Snapshot());
        await Save(detail);
        var field = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == "chosen_country_id");
        Assert.Equal("int32", field["logical_type"]);
        Assert.Equal("int", field["column_type"]);
        Assert.Equal(detail, field["control_detail"]);

        var fieldId = SqlRowStore.Id(field);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        if (mcp)
        {
            var api = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
            await api.UpdateAsync(fieldId.ToString(), JsonSerializer.SerializeToElement(new { name = "选定国家", columnType = "int" }), null, default);
        }
        else
        {
            var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416");
            await f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var transaction = f.Session.CurrentTransaction!;
                var original = new Dictionary<string, object?>(f.Get("config_column", fieldId));
                original.TryAdd("is_virtual_column", 0);
                original.TryAdd("is_join_column", 0);
                var patch = Row(("name", "选定国家"), ("column_type", "int"));
                var current = new Dictionary<string, object?>(original) { ["name"] = patch["name"], ["column_type"] = patch["column_type"] };
                const RecordMutationOperation operation = RecordMutationOperation.Update;
                await guard.BeforeMutationAsync(new(page.Id, "config_column", operation, actor, transaction));
                await guard.BeforeWriteAsync(new(page.Id, "config_column", operation, fieldId, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", fieldId, patch));
                await f.Observer.BeforeCommitAsync(new(page.Id, "config_column", fieldId, actor.ProjectId, patch, false, transaction));
                return true;
            });
        }
        Assert.Equal("选定国家", f.Get("config_column", fieldId)["name"]);
        Assert.Equal("int32", f.Get("config_column", fieldId)["logical_type"]);

        var pageFieldId = SqlRowStore.Id(Assert.Single(f.Provider.Rows["config_page_column"], row =>
            SqlRowStore.Id(row, "config_column_id") == fieldId));
        var overlay = detail.Insert(1, "\"displayJoiner\":\" > \",");
        await SaveOverlay(overlay);
        Assert.Equal(overlay, f.Get("config_page_column", pageFieldId)["control_detail"]);
        var published = f.Snapshot();
        await Assert.ThrowsAsync<BusinessRuleException>(() => SaveOverlay(overlay.Replace("upper_code", "other_parent")));
        Assert.Equal(published, f.Snapshot());

        Task SaveOverlay(string definition) => f.Session.InTransactionAsync(async () =>
        {
            var patch = Row(("control_detail", definition));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", pageFieldId, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", pageFieldId, patch));
            return true;
        });

        static string Content(string controlDetail) => JsonSerializer.Serialize(new[] {
            new { columnName = "chosen_country_id", name = "已选国家", columnType = "int", controlKind = "CascadeTree", controlDetail }
        });
        static JsonElement Body(string input) => JsonSerializer.SerializeToElement(new { config_table_id = "10", content = input });
        Task<BatchColumnPreview> Preview(string value) => mcp
            ? workbench.PreviewMcpColumnsAsync("10", Content(value), default)
            : workbench.PreviewBatchColumnsAsync(Body(Content(value)));
        Task Save(string value) => mcp
            ? workbench.SaveMcpColumnsAsync("10", Content(value), default)
            : workbench.SaveBatchColumnsAsync(Body(Content(value)));
    }

    /// <summary>目标字段失效前保护活动下拉、默认排序及页面条件，取消引用后可继续编辑。</summary>
    [Theory]
    [InlineData("table", false)]
    [InlineData("page", false)]
    [InlineData("legacy", false)]
    [InlineData("override", false)]
    [InlineData("table", true)]
    [InlineData("page", true)]
    [InlineData("legacy", true)]
    [InlineData("override", true)]
    [InlineData("default", true)]
    [InlineData("page_order", false)]
    [InlineData("page_condition", false)]
    [InlineData("list_condition", false)]
    [InlineData("list_override_condition", false)]
    [InlineData("selection_where", false)]
    [InlineData("selection_order", false)]
    [InlineData("checkbox_where", false)]
    [InlineData("checkbox_order", false)]
    [InlineData("checkbox_display", true)]
    [InlineData("table", false, true)]
    [InlineData("override", false, true)]
    [InlineData("table", true, true)]
    [InlineData("override", true, true)]
    public async Task Configuration_reference_guards_target_column_changes(string shape, bool display, bool legacyColumnCase = false)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 11)["is_rongyu"] = 0;
        var targetColumn = shape == "default" ? 62L : 63L;
        var targetName = shape == "default" ? "name" : display ? "display_label" : "sort_no";
        if (targetColumn == 63L)
            f.Add("config_column", Row(("id", targetColumn), ("yz_project_id", 1L), ("config_table_id", 11L),
                ("column_name", targetName), ("logical_type", display ? "string" : "int32")));
        var target = f.Get("config_column", targetColumn);
        target["control_kind"] = "Text";
        target["is_virtual_column"] = 0;
        target["is_join_column"] = 0;
        var member = display
            ? legacyColumnCase ? """ "nameField":"DISPLAY_LABEL" """ : """ "nameField":"display_label" """
            : shape is ("list_condition" or "list_override_condition" or "selection_where" or "checkbox_where")
                ? """ "whereSql":"sort_no>=1" """ : legacyColumnCase ? """ "orderBy":"SORT_NO DESC" """ : """ "orderBy":"`sortNo` DESC" """;
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = shape switch
        {
            "page" => """{"pageId":"32",""" + member + "}",
            "legacy" => "{" + member + "}",
            "override" or "list_override_condition" => """{"table":"department","orderBy":"id"}""",
            "default" => """{"tableId":"11"}""",
            _ => """{"tableId":"11",""" + member + "}"
        };
        if (shape == "legacy") source["column_name"] = "department_id";
        if (shape is "override" or "list_override_condition") f.Get("config_page_column", 40)["control_detail"] = "{" + member + "}";
        if (shape == "page_order")
        {
            source["control_kind"] = "Text";
            f.Get("config_page", 32)["order_by"] = "id, `sortNo` DESC";
        }
        if (shape == "page_condition")
        {
            source["control_kind"] = "Text";
            f.Get("config_page", 32)["where_sql"] = "sort_no>=1";
        }
        if (shape is "selection_where" or "selection_order")
        {
            var where = shape == "selection_where";
            f.Get("config_page", 32)["type"] = where ? 1 : 2;
            source["control_kind"] = where ? "SelectPage" : "MultiSelectPage";
            source["control_detail"] = where ? """{"pageId":"32"}""" : """{"pageId":"32",""" + member + "}";
            if (where) f.Get("config_page_column", 40)["control_detail"] = "{" + member + "}";
        }
        if (shape is "checkbox_where" or "checkbox_order" or "checkbox_display")
        {
            source["control_kind"] = "MultiCheckBoxDatabase";
            source["column_name"] = "department_ids";
            source["control_detail"] = shape == "checkbox_where" ? "department" : """{"table":"department",""" + member + "}";
            if (shape == "checkbox_where") f.Get("config_page_column", 40)["control_detail"] = "{" + member + "}";
        }

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var configPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6217714881724416").Id;
        var actor = f.Authorization.RequireAdministrator();
        Task<bool> Write(RecordMutationOperation operation, Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
        {
            var oldValues = f.Get("config_column", targetColumn);
            var newValues = new Dictionary<string, object?>(oldValues);
            foreach (var field in patch) newValues[field.Key] = field.Value;
            await guard.BeforeWriteAsync(new(configPage, "config_column", operation, targetColumn, actor,
                oldValues, newValues, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            return await f.Store.UpdateAsync("config_column", targetColumn, patch) == 1;
        });

        Assert.True(await Write(RecordMutationOperation.Update, new() { ["name"] = "字段标题" }));
        var before = f.Snapshot();
        foreach (var (operation, patch) in new (RecordMutationOperation, Dictionary<string, object?>)[]
        {
            (RecordMutationOperation.Update, new() { ["column_name"] = "renamed_value" }),
            (RecordMutationOperation.Update, new() { ["is_virtual_column"] = 1 }),
            (RecordMutationOperation.Update, new() { ["config_table_id"] = 10L }),
            (RecordMutationOperation.Update, new() { ["control_kind"] = "Title" }),
            (RecordMutationOperation.Delete, new() { ["delete_no"] = DateTime.UtcNow })
        })
        {
            var failure = await Assert.ThrowsAsync<BusinessRuleException>(() => Write(operation, patch));
            var expected = shape switch
            {
                "page_order" => $"页面 32 的默认排序正在使用字段 {targetName}",
                "page_condition" => $"页面 32 的数据条件正在使用字段 {targetName}",
                "list_condition" or "list_override_condition" => $"下拉附加条件字段 {targetName}",
                "selection_where" => $"选择页的附加条件字段 {targetName}",
                "selection_order" => $"选择页的排序字段 {targetName}",
                "checkbox_where" => $"数据库复选附加条件字段 {targetName}",
                "checkbox_order" => $"数据库复选排序字段 {targetName}",
                "checkbox_display" => $"数据库复选显示字段 {targetName}",
                _ => $"下拉{(display ? "显示" : "排序")}字段 {targetName}"
            };
            Assert.Contains(expected, failure.Message);
            Assert.Contains(shape is "override" or "list_override_condition" or "selection_where" or "checkbox_where" ? "页面 30 的字段覆盖" : "字段", failure.Message);
            Assert.Equal(before, f.Snapshot());
        }

        if (shape == "page_order")
        {
            f.Get("config_page", 32)["order_by"] = "";
            f.Get("config_page", 30)["order_by"] = "sort_no";
        }
        else if (shape == "page_condition")
        {
            f.Get("config_page", 32)["where_sql"] = "name='sort_no'";
            f.Get("config_page", 30)["where_sql"] = "sort_no>=1";
        }
        else if (shape == "list_condition")
            f.Get("config_column", 20)["control_detail"] = """{"tableId":"11","whereSql":"name='sort_no'"}""";
        else if (shape == "list_override_condition")
            f.Get("config_page_column", 40)["control_detail"] = """{"whereSql":"name='sort_no'"}""";
        else if (shape == "selection_where")
            f.Get("config_page_column", 40)["control_detail"] = """{"whereSql":"name='sort_no'"}""";
        else if (shape == "selection_order")
            f.Get("config_column", 20)["control_detail"] = """{"pageId":"32","orderBy":"name"}""";
        else if (shape == "checkbox_where")
            f.Get("config_page_column", 40)["control_detail"] = """{"whereSql":"name='sort_no'"}""";
        else if (shape is "checkbox_order" or "checkbox_display")
            f.Get("config_column", 20)["control_detail"] = "department";
        else if (shape == "override") f.Get("config_page_column", 40)["control_detail"] = """{"orderBy":""}""";
        else f.Get("config_column", 20)["control_detail"] = """{"tableId":"11","nameField":"id","orderBy":"id"}""";
        f.Add("config_table", Row(("id", 91L), ("yz_project_id", 1L), ("table_name", "other_dictionary")));
        f.Add("config_column", Row(("id", 92L), ("yz_project_id", 1L), ("config_table_id", 91L),
            ("column_name", targetName), ("logical_type", display ? "string" : "int32")));
        f.Add("config_column", Row(("id", 93L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", "other_id"), ("control_kind", "List"),
            ("control_detail", JsonSerializer.Serialize(new { tableId = "91", nameField = targetName, orderBy = targetName }))));
        Assert.True(await Write(RecordMutationOperation.Update, new() { ["column_name"] = "renamed_value" }));
        Assert.Equal("renamed_value", SqlRowStore.Text(f.Get("config_column", targetColumn), "column_name"));
    }

    /// <summary>原表字段保存和批量预检均绑定目标排序列，合法驼峰别名及复合顺序继续可用。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task List_sort_configuration_rejects_unbound_columns_and_keeps_valid_order(bool batch, bool legacyOrderCase = false)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "sort_no"), ("logical_type", "int32")));
        var before = f.Snapshot();
        const string invalidOrder = "id ASC, missing DESC";
        var validOrder = legacyOrderCase ? "SORT_NO DESC, ID ASC" : "`sortNo` DESC, id ASC";
        string Detail(string orderBy) => JsonSerializer.Serialize(new { tableId = "11", pageId = "32", nameField = "name", orderBy });

        if (batch)
        {
            var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
            JsonElement Request(string orderBy) => JsonSerializer.SerializeToElement(new { config_table_id = "10", content =
                JsonSerializer.Serialize(new[] { new { name = "部门", columnName = "department_id", columnType = "bigint",
                    controlKind = "List", controlDetail = JsonSerializer.Deserialize<JsonElement>(Detail(orderBy)) } }) });
            var invalid = Request(invalidOrder);
            var preview = await workbench.PreviewBatchColumnsAsync(invalid);
            Assert.False(preview.Valid);
            Assert.Contains("排序字段", Assert.Single(preview.Rows[0].Errors).Message);
            await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(invalid));
            Assert.Equal(before, f.Snapshot());

            var valid = Request(validOrder);
            Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
            await workbench.SaveBatchColumnsAsync(valid);
            var saved = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == "department_id");
            using var detail = JsonDocument.Parse(SqlRowStore.Text(saved, "control_detail"));
            Assert.Equal(validOrder, detail.RootElement.GetProperty("orderBy").GetString());
        }
        else
        {
            Task<bool> Save(string orderBy) => f.Session.InTransactionAsync(async () =>
            {
                var patch = new Dictionary<string, object?> { ["control_kind"] = "List", ["control_detail"] = Detail(orderBy) };
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
                await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
                return true;
            });
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(invalidOrder));
            Assert.Contains("排序字段", error.Message);
            Assert.Equal(before, f.Snapshot());

            Assert.True(await Save(validOrder));
            Assert.Equal(Detail(validOrder), SqlRowStore.Text(f.Get("config_column", 20), "control_detail"));
        }
    }

    /// <summary>三个原保存入口共用目标字段与值检查，已支持的变量和固定覆盖保留。</summary>
    [Theory]
    [InlineData("table")]
    [InlineData("page")]
    [InlineData("batch")]
    public async Task List_condition_configuration_validates_target_fields_and_values(string entry)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 11)["is_rongyu"] = 0;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "score"), ("logical_type", "int32")));
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "extra_data"), ("logical_type", "json")));
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = """{"tableId":"11","whereSql":"score=1"}""";
        var before = f.Snapshot();
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        string Detail(string whereSql) => JsonSerializer.Serialize(new { tableId = "11", whereSql });
        JsonElement Request(string whereSql) => JsonSerializer.SerializeToElement(new { config_table_id = "10", content =
            JsonSerializer.Serialize(new[] { new { name = "部门", columnName = "department_id", columnType = "bigint",
                controlKind = "List", controlDetail = JsonSerializer.Deserialize<JsonElement>(Detail(whereSql)) } }) });
        Task<bool> Save(string condition) => f.Session.InTransactionAsync(async () =>
        {
            var (table, key) = entry == "page" ? ("config_page_column", 40L) : ("config_column", 20L);
            var patch = new Dictionary<string, object?> { ["control_detail"] = Detail(condition) };
            Assert.Equal(1, await f.Store.UpdateAsync(table, key, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, key, patch));
            return true;
        });
        foreach (var invalid in new[] { "missing=1", "score=1.5", "score=1 OR id=1",
            "score=@unknown", "score>@current_store_id", "score=@formParameters.a.b.c", "score=@current_yz_project_id" })
        {
            if (entry == "batch")
            {
                var request = Request(invalid);
                var preview = await workbench.PreviewBatchColumnsAsync(request);
                Assert.False(preview.Valid);
                Assert.Contains("下拉列表附加条件", Assert.Single(preview.Rows[0].Errors).Message);
                await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(request));
            }
            else
            {
                var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(invalid));
                Assert.Contains("下拉列表附加条件", error.Message);
            }
            Assert.Equal(before, f.Snapshot());
        }

        const string valid = "name='甲 AND 乙' AND score IN (1,2) AND score=@formParameters.score AND score=@current_store_id AND extra_data IS NULL";
        if (entry == "batch") await workbench.SaveBatchColumnsAsync(Request(valid));
        else
        {
            await Save(valid);
            await Save("");
        }
    }

    /// <summary>固定候选的显式清空和旧实体模式的默认继承沿用生成规则，其他表的模式同样计入。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task List_condition_configuration_explicit_empty_keeps_original_candidate_mode(bool fixedCandidates)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_table", 10)["is_rongyu"] = fixedCandidates ? 0 : 1;
        f.Get("config_table", 11)["is_rongyu"] = 1;
        f.Get("config_column", 20)["control_kind"] = "List";
        f.Get("config_column", 20)["control_detail"] = """{"tableId":"11","whereSql":"missing=1"}""";
        var before = f.Snapshot();
        Task<bool> Save() => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = """{"whereSql":""}""" };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });
        if (fixedCandidates)
        {
            await Save();
            Assert.Equal("""{"whereSql":""}""", f.Get("config_page_column", 40)["control_detail"]);
        }
        else
        {
            await Assert.ThrowsAsync<BusinessRuleException>(() => Save());
            Assert.Equal(before, f.Snapshot());
        }
    }

    /// <summary>单选和多选的表字段、页面覆盖及批量配置都须使用实际目标表的条件和排序字段。</summary>
    [Theory]
    [InlineData("SelectPage", 1)]
    [InlineData("MultiSelectPage", 2)]
    public async Task Selection_query_configuration_validates_effective_target_fields(string kind, int pageType)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Get("config_page", 32)["type"] = pageType;
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "rank_no"), ("logical_type", "int32")));
        var multi = pageType == 2;
        var source = f.Get("config_column", 20);
        source["control_kind"] = kind;
        source["control_detail"] = """{"pageId":"32","whereSql":"rank_no>=1"}""";
        source["column_name"] = multi ? "department_ids" : "department_id";
        source["column_type"] = multi ? "nvarchar" : "bigint";
        source["logical_type"] = multi ? "string" : "int64";
        var before = f.Snapshot();
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        string Detail(string whereSql, string orderBy) => JsonSerializer.Serialize(new { pageId = "32", whereSql, orderBy });
        JsonElement Request(string whereSql, string orderBy) => JsonSerializer.SerializeToElement(new
        {
            config_table_id = "10",
            content = JsonSerializer.Serialize(new[] { new { name = "部门", columnName = multi ? "chosen_department_ids" : "chosen_department_id",
                columnType = multi ? "nvarchar" : "bigint", columnLength = multi ? "500" : "",
                controlKind = kind, controlDetail = JsonSerializer.Deserialize<JsonElement>(Detail(whereSql, orderBy)) } })
        });
        Task<bool> Save(string table, long id, string whereSql, string orderBy) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = Detail(whereSql, orderBy) };
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });
        foreach (var (where, order, diagnostic) in new[]
        {
            ("missing=1", "", "附加条件"), ("rank_no=1.5", "", "附加条件"),
            ("rank_no=@unknown", "", "附加条件"), ("", "missing DESC", "排序字段")
        })
        {
            var request = Request(where, order);
            var preview = await workbench.PreviewBatchColumnsAsync(request);
            Assert.False(preview.Valid);
            Assert.Contains(diagnostic, Assert.Single(preview.Rows[0].Errors).Message);
            await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(request));
            foreach (var (table, id) in new[] { ("config_column", 20L), ("config_page_column", 40L) })
            {
                var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(table, id, where, order));
                Assert.Contains(diagnostic, error.Message);
            }
            Assert.Equal(before, f.Snapshot());
        }

        const string condition = "rank_no>=1 AND rank_no=@formParameters.rankNo";
        await workbench.SaveBatchColumnsAsync(Request(condition, "`rankNo` DESC"));
        await Save("config_column", 20, condition, "`rankNo` DESC");
        await Save("config_page_column", 40, "", "");
        var original = SqlRowStore.Text(f.Get("config_column", 20), "control_detail");
        var overlay = SqlRowStore.Text(f.Get("config_page_column", 40), "control_detail");
        var effective = Metarill.Core.Metadata.SelectionControlDetail.Resolve(original, overlay);
        Assert.Equal(condition, effective.WhereSql);
        Assert.Equal("`rankNo` DESC", effective.OrderBy);
    }

    [Fact]
    public async Task Table_list_preserves_current_template_catalog_and_rejects_missing_fixed_target()
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var before=f.Snapshot();
        var patch=new Dictionary<string,object?>{{"control_kind","List"},{"control_detail","""{"tableId":"999"}"""}};
        await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",20,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,patch));
            return true;
        }));
        Assert.Equal(before,f.Snapshot());

        const long tableId=1669251289347932162L;
        const long columnId=1669606903854936065L;
        var binding="""{"catalog":"metarill-csharp-templates/v1","nameField":"name"}""";
        f.Add("config_table",Row(("id",tableId),("yz_project_id",1L),("table_name","yz_project")));
        f.Add("config_column",Row(("id",columnId),("yz_project_id",1L),("config_table_id",tableId),
            ("column_name","yz_yzp_version_id"),("column_type","bigint"),("logical_type","int64"),
            ("control_kind","List"),("control_detail",binding)));
        patch=new Dictionary<string,object?>{{"control_detail",binding}};
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Observer.BeforeCommitAsync(f.Context("config_column",columnId,patch));
            return true;
        });
        Assert.Equal(binding,SqlRowStore.Text(f.Get("config_column",columnId),"control_detail"));
    }


    [Theory]
    [InlineData("""{"pageId":34}""","目标页")]
    [InlineData("""{"pageId":33}""","目标页")]
    [InlineData("""{"table":"actual_table","tableId":"10","pageId":32}""","目标")]
    [InlineData("""{"table":"actual_table","tableId":"10","pageId":30}""","沿用原目标表")]
    [InlineData("""{"nameField":"missing"}""","显示字段")]
    [InlineData("""{"orderBy":"name sideways"}""","排序")]
    public async Task Page_database_checkbox_rejects_invalid_effective_configuration(string detail,string reason)
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var source=f.Get("config_column",20);
        source["control_kind"]="MultiCheckBoxDatabase";
        source["column_name"]="department_ids";
        source["control_detail"]="""{"table":"department","tableId":"11","pageId":"32"}""";
        var before=f.Snapshot();
        var patch=new Dictionary<string,object?>{{"control_detail",detail}};
        var error=await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_page_column",40,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,patch));
            return true;
        }));
        Assert.Contains(reason,error.Message);
        Assert.Equal(before,f.Snapshot());
    }

    [Theory]
    [InlineData("""{"pageId":32,"nameField":"id","orderBy":null,"whereSql":""}""")]
    [InlineData("部门;选项;;name desc")]
    [InlineData("\u001c\u3000")]
    [InlineData(null)]
    public async Task Page_database_checkbox_preserves_legacy_and_clear_overrides(string? detail)
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var source=f.Get("config_column",20);
        source["control_kind"]="MultiCheckBoxDatabase";
        source["column_name"]="department_ids";
        source["control_detail"]="department";
        var patch=new Dictionary<string,object?>{{"control_detail",detail}};
        await f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_page_column",40,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column",40,patch));
            return true;
        });
        Assert.Equal(detail,f.Get("config_page_column",40)["control_detail"]);
        Assert.Equal("department",source["control_detail"]);
    }

    [Fact]
    public async Task Batch_database_checkbox_checks_target_page_and_saves_original_json()
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var workbench=new MetadataWorkbenchBusiness(f.Store,f.Authorization,f.Registry,f.Ids,f.Observer);
        JsonElement Request(int pageId)=>JsonSerializer.SerializeToElement(new { config_table_id="10",content=
            JsonSerializer.Serialize(new[]{new{name="部门",columnName="department_ids",columnType="nvarchar",columnLength="500",
                controlKind="MultiCheckBoxDatabase",joinTable="department",controlDetail=new { pageId,nameField="id",orderBy="" }}}) });
        var before=f.Snapshot();
        var invalid=Request(34);
        var preview=await workbench.PreviewBatchColumnsAsync(invalid);
        Assert.False(preview.Valid);
        Assert.Equal("controlDetail",Assert.Single(preview.Rows[0].Errors).Field);
        await Assert.ThrowsAsync<BatchColumnValidationException>(()=>workbench.SaveBatchColumnsAsync(invalid));
        Assert.Equal(before,f.Snapshot());

        var valid=Request(32);
        Assert.True((await workbench.PreviewBatchColumnsAsync(valid)).Valid);
        await workbench.SaveBatchColumnsAsync(valid);
        var field=Assert.Single(f.Provider.Rows["config_column"],row=>SqlRowStore.Text(row,"column_name")=="department_ids");
        using var detail=JsonDocument.Parse(SqlRowStore.Text(field,"control_detail"));
        Assert.Equal(32,detail.RootElement.GetProperty("pageId").GetInt32());
        Assert.Equal("id",detail.RootElement.GetProperty("nameField").GetString());
        Assert.Equal(11L,SqlRowStore.Id(field,"link_config_table_id"));
    }

    /// <summary>表级换字典必须同时保住各现有页面的查询覆盖，可补齐新字典后原样重试。</summary>
    [Theory]
    [InlineData("List", "whereSql", "rank_no>=1", "附加条件")]
    [InlineData("List", "orderBy", "rankNo DESC", "排序字段")]
    [InlineData("MultiCheckBoxDatabase", "whereSql", "rank_no>=1", "附加条件")]
    [InlineData("MultiCheckBoxDatabase", "orderBy", "rankNo DESC", "排序字段")]
    public async Task Table_relation_revalidates_active_page_overrides_when_target_changes(string kind, string key, string value, string reason)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "replacement_dictionary")));
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "rank_no"), ("logical_type", "int32")));
        f.Add("config_column", Row(("id", 64L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "name"), ("logical_type", "string")));
        var multiple = kind == "MultiCheckBoxDatabase";
        var source = f.Get("config_column", 20);
        source["column_name"] = multiple ? "department_ids" : "department_id";
        source["logical_type"] = multiple ? "string" : "int64";
        source["column_type"] = multiple ? "nvarchar" : "bigint";
        source["control_kind"] = kind;
        source["control_detail"] = """{"tableId":"11"}""";
        var overlay = JsonSerializer.Serialize(new Dictionary<string, string> { [key] = value });
        f.Get("config_page_column", 40)["control_detail"] = overlay;
        f.Add("config_page_column", Row(("id", 45L), ("yz_project_id", 1L), ("config_page_id", 30L),
            ("config_column_id", 20L), ("control_detail", """{"whereSql":"unknown=1"}"""), ("delete_no", DateTime.UtcNow)));
        const string moved = """{"tableId":"12"}""";
        Task<bool> Save(string detail) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = detail };
            Assert.Equal(1, await f.Store.UpdateAsync("config_column", 20, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column", 20, patch));
            return true;
        });

        await Save("""{"tableId":"11"}""");
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(moved));
        Assert.Contains("页面 30", error.Message);
        Assert.Contains(reason, error.Message);
        Assert.Equal(before, f.Snapshot());

        f.Add("config_column", Row(("id", 65L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "rank_no"), ("logical_type", "int32")));
        await Save(moved);
        Assert.Equal(moved, f.Get("config_column", 20)["control_detail"]);
        Assert.Equal(overlay, f.Get("config_page_column", 40)["control_detail"]);
    }

    /// <summary>原四段条件、JSON 及页面清空均使用同一目标字段和类型校验。</summary>
    [Fact]
    public async Task Database_checkbox_query_validates_conditions_and_sort_in_all_configuration_entries()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "rank_no"), ("logical_type", "int32")));
        var source = f.Get("config_column", 20);
        source["column_name"] = "department_ids";
        source["control_kind"] = "MultiCheckBoxDatabase";
        source["logical_type"] = "string";
        source["column_type"] = "nvarchar";
        source["control_detail"] = "department";
        var before = f.Snapshot();
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        string Detail(string whereSql, string orderBy) => JsonSerializer.Serialize(new { table = "department", whereSql, orderBy });
        JsonElement Request(string whereSql, string orderBy) => JsonSerializer.SerializeToElement(new
        {
            config_table_id = "10",
            content = JsonSerializer.Serialize(new[] { new { name = "部门", columnName = "chosen_department_ids",
                columnType = "nvarchar", columnLength = "500", controlKind = "MultiCheckBoxDatabase",
                controlDetail = JsonSerializer.Deserialize<JsonElement>(Detail(whereSql, orderBy)) } })
        });
        Task<bool> Save(string table, long id, string detail) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = detail };
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, patch));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, patch));
            return true;
        });
        foreach (var (where, order, expected) in new[]
        {
            ("missing=1", "", "附加条件"), ("rank_no=1.5", "", "附加条件"),
            ("rank_no=@unknown", "", "附加条件"), ("", "missing DESC", "排序字段")
        })
        {
            var preview = await workbench.PreviewBatchColumnsAsync(Request(where, order));
            Assert.False(preview.Valid);
            Assert.Contains(expected, Assert.Single(preview.Rows[0].Errors).Message);
            await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(Request(where, order)));
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("config_column", 20, $"部门;选择;{where};{order}"));
            Assert.Contains(expected, error.Message);
            error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("config_page_column", 40, Detail(where, order)));
            Assert.Contains(expected, error.Message);
            Assert.Equal(before, f.Snapshot());
        }

        const string valid = "rank_no>=1 AND rank_no=@formParameters.rankNo";
        const string validOrder = "`rankNo` DESC";
        await workbench.SaveBatchColumnsAsync(Request(valid, validOrder));
        var legacy = $"部门;选择;{valid};{validOrder}";
        await Save("config_column", 20, legacy);
        const string clear = """{"whereSql":null,"orderBy":""}""";
        await Save("config_page_column", 40, clear);
        Assert.Equal(legacy, f.Get("config_column", 20)["control_detail"]);
        var effective = Metarill.Core.Metadata.DatabaseCheckboxDefinition.Parse(legacy).WithPageOverride(clear);
        Assert.Equal("", effective.WhereSql);
        Assert.Equal("", effective.OrderBy);
    }

    /// <summary>旧复选沿实际显示列校验，页级仅改大小写仍是同一个依赖。</summary>
    [Fact]
    public async Task Database_checkbox_resolves_the_actual_case_of_its_label_in_configuration()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var source = f.Get("config_column", 20);
        source["column_name"] = "department_ids";
        source["logical_type"] = "string";
        source["column_type"] = "nvarchar";
        source["is_virtual_column"] = 0;
        source["is_join_column"] = 0;
        source["link_config_table_id"] = 11L;
        var target = f.Get("config_column", 62);
        target["column_name"] = "Name";
        target["is_virtual_column"] = 0;
        target["is_join_column"] = 0;
        target["control_kind"] = "";
        const string legacy = "department";
        const string overlay = """{"nameField":"nAME"}""";
        await Save("config_column", 20, new() { ["control_kind"] = "MultiCheckBoxDatabase", ["control_detail"] = legacy });
        await Save("config_page_column", 40, new() { ["control_detail"] = overlay });
        Assert.Equal(legacy, f.Get("config_column", 20)["control_detail"]);
        Assert.Equal(overlay, f.Get("config_page_column", 40)["control_detail"]);

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteRuleConfigurationFixtureAsync(f,
            "config_column", "6217714881724416", 62, RecordMutationOperation.Update, new() { ["column_name"] = "other_name" }));
        Assert.Contains("数据库复选显示字段 Name", error.Message);
        Assert.Equal(before, f.Snapshot());

        Task<bool> Save(string table, long id, Dictionary<string, object?> change) => f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync(table, id, change));
            await f.Observer.BeforeCommitAsync(f.Context(table, id, change));
            return true;
        });
    }

    [Theory]
    [InlineData("department_id","int64")]
    [InlineData("department_ids","int64")]
    public async Task Table_database_checkbox_requires_a_string_id_array_column(string name,string type)
    {
        using var f=new Fixture();
        AddSelectionTargets(f);
        var source=f.Get("config_column",20);
        source["column_name"]=name;
        source["logical_type"]=type;
        source["column_type"]=type=="int64"?"bigint":"nvarchar";
        var patch=new Dictionary<string,object?>{{"control_kind","MultiCheckBoxDatabase"},{"control_detail","department"}};
        var before=f.Snapshot();
        var failure=await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",20,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,patch));
            return true;
        }));
        Assert.Contains("_ids",failure.Message);
        Assert.Equal(before,f.Snapshot());
    }


    [Fact]
    public async Task Table_database_checkbox_keeps_original_platform_role_binding()
    {
        using var f=new Fixture();
        const long tableId=6031906809708544L;
        const long columnId=1692528723801219073L;
        f.Add("config_table",Row(("id",tableId),("yz_project_id",1L),("table_name","yz_manager")));
        f.Add("config_column",Row(("id",columnId),("yz_project_id",1L),("config_table_id",tableId),
            ("column_name","yz_role_ids"),("column_type","nvarchar"),("column_length","500"),("logical_type","string"),
            ("control_kind","MultiCheckBoxDatabase"),("control_detail","yz_role")));
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Observer.BeforeCommitAsync(f.Context("config_column",columnId,new(){["control_detail"]="yz_role"}));
            return true;
        });

        var before=f.Snapshot();
        var patch=new Dictionary<string,object?>{{"control_detail","""{"table":"yz_role","nameField":"id"}"""}};
        var failure=await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",columnId,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",columnId,patch));
            return true;
        }));
        Assert.Contains("原账号角色",failure.Message);
        Assert.Equal(before,f.Snapshot());
    }

    /// <summary>页级空白保持原表角色绑定，非空覆盖仍在实际配置保存事务中校验。</summary>
    [Theory]
    [InlineData(" \t\r\n", true)]
    [InlineData("\u001c\u3000", true)]
    [InlineData("\u00a0", false)]
    [InlineData("yz_admin_type", false)]
    public async Task Page_database_checkbox_keeps_the_original_role_binding_for_blank_overrides(string overlay, bool allowed)
    {
        using var f = new Fixture();
        const long tableId = 6031906809708544L, pageId = 6031906822946816L, columnId = 1692528723801219073L;
        const long fieldId = 61L;
        f.Add("config_table", Row(("id", tableId), ("yz_project_id", 1L), ("table_name", "yz_manager")));
        f.Add("config_page", Row(("id", pageId), ("yz_project_id", 1L), ("config_table_id", tableId)));
        f.Add("config_column", Row(("id", columnId), ("yz_project_id", 1L), ("config_table_id", tableId),
            ("column_name", "yz_role_ids"), ("column_length", "500"), ("logical_type", "string"),
            ("control_kind", "MultiCheckBoxDatabase"), ("control_detail", "yz_role")));
        f.Add("config_page_column", Row(("id", fieldId), ("yz_project_id", 1L), ("config_page_id", pageId),
            ("config_column_id", columnId), ("is_in_edit", 1), ("is_in_grid", 1), ("control_detail", "")));

        var before = f.Snapshot();
        var patch = Row(("control_detail", overlay));
        Task<bool> Save() => f.Session.InTransactionAsync(async () =>
        {
            await WriteRuleConfigurationFixtureAsync(f, "config_page_column", "6218035521716224", fieldId,
                RecordMutationOperation.Update, patch);
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", fieldId, patch));
            return true;
        });
        if (allowed)
        {
            await Save();
            Assert.Equal(overlay, f.Get("config_page_column", fieldId)["control_detail"]);
            Assert.Equal("yz_role", f.Get("config_column", columnId)["control_detail"]);
        }
        else
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(Save);
            Assert.Contains("原账号角色复选配置", error.Message);
            Assert.Equal(before, f.Snapshot());
        }
    }


    [Theory]
    [InlineData("19, 4",19,4)]
    [InlineData("12",12,0)]
    public async Task Original_decimal_length_changes_the_physical_shape_after_save(string length,int precision,int scale)
    {
        using var f=new Fixture();
        var field=f.Get("config_column",20);
        field["precision"]=18;
        field["scale"]=2;
        // 原详情提交整个对象，隐藏的逻辑类型、精度与小数位可能还是上次的值。
        var patch=new Dictionary<string,object?>{{"column_type","decimal"},{"column_length",length},
            {"logical_type","string"},{"precision",18},{"scale",2}};
        await f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",20,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,patch));
            return true;
        });
        var saved=MetadataRepository.DecodeRow<Metarill.Core.Metadata.ColumnMetadata>(f.Get("config_column",20));
        Assert.Equal("decimal",saved.LogicalType);
        Assert.Equal(length,saved.ColumnLength);
        Assert.Equal(precision,saved.Precision);
        Assert.Equal(scale,saved.Scale);
        Assert.Equal($"decimal({precision},{scale})",Metarill.Data.Schema.MySqlSchemaPlanner.CompileColumn(saved).StoreType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("8,9")]
    [InlineData("too long")]
    public async Task Invalid_explicit_decimal_length_leaves_prior_configuration_untouched(string length)
    {
        using var f=new Fixture();
        var column=f.Get("config_column",20);
        column["column_type"]="decimal";
        column["logical_type"]="decimal";
        column["column_length"]="12,3";
        column["precision"]=12;
        column["scale"]=3;
        var before=f.Snapshot();
        var patch=new Dictionary<string,object?>{{"column_length",length}};
        await Assert.ThrowsAsync<BusinessRuleException>(()=>f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",20,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,patch));
            return true;
        }));
        Assert.Equal(before,f.Snapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Explicit_numeric_decimal_shape_keeps_original_length_field_consistent(bool legacyBlank)
    {
        using var f=new Fixture();
        var column=f.Get("config_column",20);
        column["column_type"]="decimal";
        column["logical_type"]="decimal";
        column["column_length"]=legacyBlank?"":"12,3";
        column["precision"]=12;
        column["scale"]=3;
        var patch=new Dictionary<string,object?>{{"precision",20},{"scale",5}};
        if(legacyBlank) patch["column_length"]="";
        await f.Session.InTransactionAsync(async()=>
        {
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",20,patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,patch));
            return true;
        });
        Assert.Equal("20,5",SqlRowStore.Text(f.Get("config_column",20),"column_length"));
    }


    [Fact]
    public async Task Real_sort_workbench_and_copy_page_use_current_target_values()
    {
        using var f=new Fixture();var workbench=new MetadataWorkbenchBusiness(f.Store,f.Authorization,f.Registry,f.Ids,f.Observer);
        f.Get("config_column",20)["sort_no"]=15;
        var snapshot=await workbench.ColumnOrderAsync("10");
        await workbench.SaveColumnOrderAsync(JsonSerializer.SerializeToElement(new[]{new{id="20",sortNo=77}}),snapshot.Revision);
        Assert.Equal(10,Convert.ToInt32(f.Get("config_page_column",40)["config_column_sort_no"],CultureInfo.InvariantCulture));
        // 排序只传播排序，不替用户执行历史名称回填。
        Assert.Equal("stale_name",f.Get("config_page_column",40)["config_column_column_name"]);
        var business=new ConfigurationActionsBusiness(f.Store,f.Registry,new MetadataRepository(f.Store,f.Registry),f.Authorization,f.Ids,f.Observer);
        var result=await business.CopyPageAsync("30");var pageId=long.Parse(result.PageId!,CultureInfo.InvariantCulture);
        Assert.Equal("actual_table",f.Get("config_page",pageId)["config_table_table_name"]);
        var field=f.Provider.Rows["config_page_column"].Single(row=>Convert.ToInt64(row["config_page_id"],CultureInfo.InvariantCulture)==pageId);
        Assert.Equal("source_column",field["config_column_column_name"]);Assert.Equal(10,Convert.ToInt32(field["config_column_sort_no"],CultureInfo.InvariantCulture));
    }

    /// <summary>原排序以输入值升序排列，同号沿用提交顺序，规范序号同步到页面字段。</summary>
    [Fact]
    public async Task Column_sort_workbench_normalizes_in_stable_request_order()
    {
        using var f = new Fixture();
        AddColumn(f, 22, 42);
        AddColumn(f, 23, 43);
        AddColumn(f, 24, 44);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var initial = await workbench.ColumnOrderAsync("10");
        var saved = await workbench.SaveColumnOrderAsync(JsonSerializer.SerializeToElement(new[]
        {
            new { id = "23", sortNo = "99" },
            new { id = "20", sortNo = "99" },
            new { id = "22", sortNo = "-8" }
        }), initial.Revision);

        Assert.Equal(new[] { "22", "23", "20", "24" }, saved.Rows.Select(row => (string)row["id"]!));
        Assert.Equal(new[] { 10, 20, 30, 50 }, saved.Rows.Select(row => (int)row["sortNo"]!));
        Assert.Equal(10, f.Get("config_page_column", 42)["config_column_sort_no"]);
        Assert.Equal(20, f.Get("config_page_column", 43)["config_column_sort_no"]);
        Assert.Equal(30, f.Get("config_page_column", 40)["config_column_sort_no"]);
        Assert.Equal(50, f.Get("config_page_column", 44)["config_column_sort_no"]);
    }

    /// <summary>后项无法写入时，已写的原字段排序和页面字段缓存一并回滚。</summary>
    [Fact]
    public async Task Column_sort_workbench_rolls_back_when_later_update_affects_no_rows()
    {
        using var f = new Fixture();
        f.Get("config_column", 20)["sort_no"] = 80;
        AddColumn(f, 22, 42);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var initial = await workbench.ColumnOrderAsync("10");
        var before = f.Snapshot();
        object? firstWrittenSort = null, firstWrittenCache = null;
        f.Provider.SkipWrite = (sql, parameters) =>
        {
            if (!sql.StartsWith("UPDATE `config_column` ", StringComparison.Ordinal) ||
                !Equals(parameters["record_id"].Value, 22L)) return false;
            firstWrittenSort = f.Get("config_column", 20)["sort_no"];
            firstWrittenCache = f.Get("config_page_column", 40)["config_column_sort_no"];
            return true;
        };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => workbench.SaveColumnOrderAsync(
            JsonSerializer.SerializeToElement(new[] { new { id = "20", sortNo = 1 }, new { id = "22", sortNo = 2 } }),
            initial.Revision));

        Assert.Contains("字段排序保存失败", error.Message);
        Assert.Equal(10, firstWrittenSort);
        Assert.Equal(10, firstWrittenCache);
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>列权限后项零行时旧接口应回报冲突并撤销前项，原版本可供同一草稿重试。</summary>
    [Fact]
    public async Task Page_field_workbench_rejects_partial_save_and_keeps_revision_for_retry()
    {
        using var f = new Fixture();
        AddColumn(f, 22, 42);
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var controller = new MetadataWorkbenchController(workbench, NullLogger<MetadataWorkbenchController>.Instance);
        var initial = await controller.PageFields("30", default);
        var revision = Assert.IsType<string>(initial.Map["revision"]);
        var before = f.Snapshot();
        var patch = JsonSerializer.SerializeToElement(new[]
        {
            new { id = "40", isInGrid = 1, isInEdit = 1 },
            new { id = "42", isInGrid = 1, isInEdit = 1 }
        });
        object? firstWritten = null;
        f.Provider.SkipWrite = (sql, parameters) =>
        {
            if (!sql.StartsWith("UPDATE `config_page_column` ", StringComparison.Ordinal) ||
                !Equals(parameters["record_id"].Value, 42L)) return false;
            firstWritten = f.Get("config_page_column", 40)["is_in_edit"];
            return true;
        };

        var rejected = await controller.SavePageFields(patch, revision, default);
        Assert.Equal(1, firstWritten);
        Assert.Equal(409, rejected.Code);
        Assert.Null(rejected.Data);
        Assert.Empty(rejected.Map);
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(revision, (await controller.PageFields("30", default)).Map["revision"]);

        f.Provider.SkipWrite = null;
        var saved = await controller.SavePageFields(patch, revision, default);
        Assert.Equal(200, saved.Code);
        Assert.NotEqual(revision, saved.Map["revision"]);
        Assert.Equal(1, f.Get("config_page_column", 40)["is_in_edit"]);
        Assert.Equal(1, f.Get("config_page_column", 42)["is_in_edit"]);
    }

    /// <summary>原界面会提交未改的行，已存布尔标志和请求的 0／1 应视为同一值。</summary>
    [Fact]
    public async Task Page_field_workbench_keeps_an_unchanged_row_without_writing_audit()
    {
        using var f = new Fixture();
        f.Get("config_page_column", 40)["is_in_edit"] = true;
        f.Get("config_page_column", 40)["is_in_grid"] = 0L;
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var initial = await workbench.PageFieldsAsync("30");
        var before = f.Snapshot();

        var saved = await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(
            new[] { new { id = "40", isInEdit = 1, isInGrid = 0 } }), initial.Revision);

        Assert.Equal(initial.Revision, saved.Revision);
        Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>同表字段和页面映射使用独立历史排序，为原工作台保存提供读写夹具。</summary>
    private static void AddColumn(Fixture fixture, long columnId, long pageColumnId)
    {
        fixture.Add("config_column", Row(("id", columnId), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("column_name", $"field_{columnId}"), ("name", $"字段 {columnId}"), ("sort_no", 50)));
        fixture.Add("config_page_column", Row(("id", pageColumnId), ("yz_project_id", 1L), ("config_column_id", columnId),
            ("config_page_id", 30L), ("config_column_sort_no", 50)));
    }

    /// <summary>原批量预检及事务保存都保留完整类型，回读后可直接交给结构编译器。</summary>
    [Fact]
    public async Task Batch_workbench_saves_supported_scalar_and_temporal_types()
    {
        using var f = new Fixture();
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var examples = new[]
        {
            (Name: "occurred_on", Physical: "date", Length: "", Logical: "date", Store: "date"),
            (Name: "elapsed", Physical: "time", Length: "", Logical: "time", Store: "time(6)"),
            (Name: "ended_at", Physical: "datetime(3)", Length: "", Logical: "datetime", Store: "datetime(3)"),
            (Name: "offset_time", Physical: "time(0)", Length: "", Logical: "time", Store: "time"),
            (Name: "score", Physical: "double", Length: "", Logical: "double", Store: "double"),
            (Name: "is_enabled", Physical: "boolean", Length: "", Logical: "bool", Store: "tinyint(1)"),
            (Name: "extras", Physical: "json", Length: "", Logical: "json", Store: "json"),
            (Name: "digest", Physical: "blob", Length: "128", Logical: "binary", Store: "varbinary(128)"),
            (Name: "raw_data", Physical: "blob", Length: "", Logical: "binary", Store: "longblob")
        };
        var content = JsonSerializer.Serialize(examples.Select(row => new
        {
            name = row.Name, columnName = row.Name, columnType = row.Physical, columnLength = row.Length
        }));
        var request = JsonSerializer.SerializeToElement(new { config_table_id = "10", content });
        var before = f.Snapshot();
        var invalidContent = """
            [{"name":"合法","columnName":"allowed","columnType":"date"},
             {"name":"时间","columnName":"too_precise","columnType":"time(7)"},
             {"name":"二进制","columnName":"too_long","columnType":"blob","columnLength":"16001"},
             {"name":"外键","columnName":"business_id","columnType":"double"},
             {"name":"候选","columnName":"count","columnType":"json","controlKind":"List"}]
            """;
        var invalid = JsonSerializer.SerializeToElement(new { config_table_id = "10", content = invalidContent });
        var failure = await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(invalid));
        Assert.Empty(failure.Preview.Rows[0].Errors);
        Assert.Equal("INVALID_TYPE", Assert.Single(failure.Preview.Rows[1].Errors).Code);
        Assert.Equal("INVALID_LENGTH", Assert.Single(failure.Preview.Rows[2].Errors).Code);
        Assert.Equal("INVALID_TYPE", Assert.Single(failure.Preview.Rows[3].Errors).Code);
        Assert.Contains(failure.Preview.Rows[4].Errors, error => error.Field == "columnType" && error.Code == "INVALID_TYPE");
        Assert.Equal(before, f.Snapshot());

        var preview = await workbench.PreviewBatchColumnsAsync(request);
        Assert.True(preview.Valid, JsonSerializer.Serialize(preview));
        Assert.Equal(before, f.Snapshot());
        await workbench.SaveBatchColumnsAsync(request);

        foreach (var example in examples)
        {
            var row = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == example.Name);
            Assert.Equal(example.Physical, SqlRowStore.Text(row, "column_type"));
            Assert.Equal(example.Logical, SqlRowStore.Text(row, "logical_type"));
            Assert.Equal(example.Length, SqlRowStore.Text(row, "column_length"));
            var column = new Metarill.Core.Metadata.ColumnMetadata
            {
                ColumnName = SqlRowStore.Text(row, "column_name"),
                ColumnType = SqlRowStore.Text(row, "column_type"),
                ColumnLength = SqlRowStore.Text(row, "column_length"),
                LogicalType = SqlRowStore.Text(row, "logical_type")
            };
            Assert.Equal(example.Store, Metarill.Data.Schema.MySqlSchemaPlanner.CompileColumn(column).StoreType);
            Assert.Single(f.Provider.Rows["config_page_column"],
                field => SqlRowStore.Id(field, "config_column_id") == SqlRowStore.Id(row));
        }
    }

    /// <summary>预检和保存共用原行号、字段类型与结构长度校验，坏行阻止整批写入。</summary>
    [Fact]
    public async Task Batch_workbench_rejects_metadata_that_would_fail_save_or_structure_sync()
    {
        using var f = new Fixture();
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        const string content = """
            [{"name":"合规","columnName":"ok_value","columnType":"varchar","columnLength":"16000"},
             {"name":"太长","columnName":"over_length","columnType":"varchar","columnLength":"16001"},
             {"name":"无效关联","columnName":"target_id","columnType":"varchar","columnLength":"20"},
             {"name":"无效排序","columnName":"sort_no","columnType":"bigint"},
             {"name":"非法列名","columnName":"line_end\n","columnType":"int"}]
            """;
        var request = JsonSerializer.SerializeToElement(new { config_table_id = "10", content });
        var before = f.Snapshot();
        var preview = await workbench.PreviewBatchColumnsAsync(request);
        Assert.False(preview.Valid);
        Assert.Equal(4, preview.ErrorCount);
        Assert.Empty(preview.Rows[0].Errors);
        Assert.Equal("INVALID_LENGTH", Assert.Single(preview.Rows[1].Errors).Code);
        Assert.Equal("INVALID_TYPE", Assert.Single(preview.Rows[2].Errors).Code);
        Assert.Equal("INVALID_TYPE", Assert.Single(preview.Rows[3].Errors).Code);
        Assert.Equal("INVALID_IDENTIFIER", Assert.Single(preview.Rows[4].Errors).Code);
        var failure = await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(request));
        Assert.Equal(JsonSerializer.Serialize(preview), JsonSerializer.Serialize(failure.Preview));
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>仅排序范围不足时指向第一条排不下的输入，保留全部已有配置。</summary>
    [Fact]
    public async Task Batch_workbench_preview_reports_the_first_sort_overflow_before_saving()
    {
        using var f = new Fixture();
        f.Get("config_column", 20)["sort_no"] = int.MaxValue - 10;
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var request = JsonSerializer.SerializeToElement(new { config_table_id = "10", content = "甲 alpha\n乙 beta\n丙 gamma" });
        var before = f.Snapshot();
        var preview = await workbench.PreviewBatchColumnsAsync(request);
        Assert.False(preview.Valid);
        Assert.Empty(preview.Rows[0].Errors);
        Assert.Equal("INVALID_ORDER", Assert.Single(preview.Rows[1].Errors).Code);
        Assert.Empty(preview.Rows[2].Errors);
        var failure = await Assert.ThrowsAsync<BatchColumnValidationException>(() => workbench.SaveBatchColumnsAsync(request));
        Assert.Equal(JsonSerializer.Serialize(preview), JsonSerializer.Serialize(failure.Preview));
        Assert.Equal(before, f.Snapshot());

        var exactFit = JsonSerializer.SerializeToElement(new { config_table_id = "10", content = "甲 alpha" });
        Assert.True((await workbench.PreviewBatchColumnsAsync(exactFit)).Valid);
        await workbench.SaveBatchColumnsAsync(exactFit);
        var added = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Text(row, "column_name") == "alpha");
        Assert.Equal(int.MaxValue, SqlRowStore.Id(added, "sort_no"));
    }

    [Fact]
    public async Task Automatic_new_column_creation_fields_receive_both_values_without_touching_old_fields()
    {
        using var f=new Fixture();f.Provider.Rows["config_page_column"].Clear();
        await f.Session.InTransactionAsync(async()=>{await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["name"]="仅标签"},true));return true;});
        var created=Assert.Single(f.Provider.Rows["config_page_column"]);Assert.Equal("source_column",created["config_column_column_name"]);Assert.Equal(10,Convert.ToInt32(created["config_column_sort_no"],CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("decimal")] [InlineData("int64")] [InlineData("time")] [InlineData("binary")] [InlineData("double")]
    public async Task Unrelated_column_update_preserves_valid_logical_metadata_without_physical_type(string logical)
    {
        using var f=new Fixture();f.Get("config_column",20)["logical_type"]=logical;f.Get("config_column",20)["column_type"]="";
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"control_detail","新控件配置"}});
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["control_detail"]="新控件配置"}));return true;
        });
        Assert.Equal(logical,f.Get("config_column",20)["logical_type"]);
        Assert.DoesNotContain(f.Provider.Commands,sql=>sql.StartsWith("UPDATE `config_column` SET `logical_type`",StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("nvarchar","string")] [InlineData("varchar","string")] [InlineData("text","string")] [InlineData("longtext","string")]
    [InlineData("bigint","int64")] [InlineData("int","int32")] [InlineData("decimal","decimal")] [InlineData("double","decimal")]
    [InlineData("date","date")] [InlineData("time","time")] [InlineData("datetime","datetime")] [InlineData("bool","bool")]
    [InlineData("json","json")] [InlineData("blob","binary")] [InlineData("binary","binary")] [InlineData("point","point")]
    public async Task Explicit_known_physical_edit_retains_existing_metadata_mapping(string physical,string expected)
    {
        using var f=new Fixture();
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"column_type",physical}});
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["column_type"]=physical}));return true;
        });
        Assert.Equal(expected,f.Get("config_column",20)["logical_type"]);
    }

    [Theory]
    [InlineData("logical-null")] [InlineData("logical-empty")] [InlineData("logical-invalid")] [InlineData("logical-name-conflict")] [InlineData("logical-id-int32")] [InlineData("logical-sort-conflict")]
    [InlineData("physical-unknown")] [InlineData("physical-geometry")] [InlineData("physical-varbinary")] [InlineData("physical-null")] [InlineData("both-unknown")]
    public async Task Invalid_explicit_types_and_identifier_conflicts_roll_back_the_whole_mutation(string scenario)
    {
        using var f=new Fixture();var before=f.Snapshot();var values=new Dictionary<string,object?>();
        if(scenario.StartsWith("logical",StringComparison.Ordinal))values["logical_type"]=scenario switch{"logical-null"=>null,"logical-empty"=>"","logical-invalid"=>"geometry","logical-id-int32"=>"int32","logical-sort-conflict"=>"int64",_=>"string"};
        if(scenario is "logical-name-conflict" or "logical-id-int32")values["column_name"]="account_id";
        if(scenario=="logical-sort-conflict")values["column_name"]="sort_no";
        if(scenario.StartsWith("physical",StringComparison.Ordinal)||scenario=="both-unknown")values["column_type"]=scenario switch{"physical-geometry"=>"geometry","physical-varbinary"=>"varbinary","physical-null"=>null,_=>"unknown"};
        if(scenario=="both-unknown")values["logical_type"]="string";
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_column",20,values);
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,values));return true;
        }));
        Assert.Equal(before,f.Snapshot());Assert.Equal(1,f.Provider.Rollbacks);
    }

    [Fact]
    public async Task Explicit_logical_type_has_priority_and_tail_failure_still_rolls_back()
    {
        using var f=new Fixture();
        await f.Session.InTransactionAsync(async()=>
        {
            var values=new Dictionary<string,object?>{{"column_type","nvarchar"},{"logical_type","double"}};
            await f.Store.UpdateAsync("config_column",20,values);await f.Observer.BeforeCommitAsync(f.Context("config_column",20,values));return true;
        });
        Assert.Equal("double",f.Get("config_column",20)["logical_type"]);var before=f.Snapshot();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Session.InTransactionAsync<bool>(async()=>
        {
            var values=new Dictionary<string,object?>{{"column_type","bigint"}};
            await f.Store.UpdateAsync("config_column",20,values);await f.Observer.BeforeCommitAsync(f.Context("config_column",20,values));
            throw new InvalidOperationException("模拟后续观察器失败");
        }));Assert.Equal(before,f.Snapshot());
        f.Get("config_column",20)["logical_type"]="invalid";
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Session.InTransactionAsync(async()=>{await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["control_detail"]="不修类型"}));return true;}));
    }

    [Fact]
    public async Task Observer_creation_infers_only_missing_logical_metadata_and_rejects_explicit_empty_or_unknown_types()
    {
        using var f=new Fixture();f.Get("config_column",20)["logical_type"]=null;f.Get("config_column",20)["column_type"]="decimal";
        await f.Session.InTransactionAsync(async()=>{await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(),true));return true;});
        Assert.Equal("decimal",f.Get("config_column",20)["logical_type"]);
        foreach(var logical in new string?[]{null,"","invalid"})
        {
            var before=f.Snapshot();
            await Assert.ThrowsAsync<ArgumentException>(()=>f.Session.InTransactionAsync(async()=>
            {
                await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"logical_type",logical}});
                await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["logical_type"]=logical},true));return true;
            }));Assert.Equal(before,f.Snapshot());
        }
        var snapshot=f.Snapshot();
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"logical_type",null},{"column_type","geometry"}});
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(),true));return true;
        }));Assert.Equal(snapshot,f.Snapshot());
    }

    [Theory]
    [InlineData("client_id","int","int64")] [InlineData("id","int","int64")] [InlineData("sort_no","nvarchar","int32")]
    public async Task Legacy_creation_without_logical_field_keeps_original_identifier_and_sort_inference(string column,string physical,string expected)
    {
        using var f=new Fixture();
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"column_name",column},{"column_type",physical},{"logical_type",null}});
            // 原表单只提交物理类型；logical_type为空是基础设施原行状态，不把它伪装成显式类型请求。
            await f.Observer.BeforeCommitAsync(f.Context("config_column",20,new(){["column_name"]=column,["column_type"]=physical},true));return true;
        });Assert.Equal(expected,f.Get("config_column",20)["logical_type"]);
    }

    /// <summary>普通保存即使遇到有意省略或软删的字段/默认页面，也不能当成创建操作补历史。</summary>
    [Theory]
    [InlineData("config_column",false)] [InlineData("config_column",true)]
    [InlineData("config_page",false)] [InlineData("config_page",true)]
    [InlineData("config_table",false)] [InlineData("config_table",true)]
    public async Task CreationOnly_updates_do_not_fill_missing_or_soft_deleted_children(string table,bool softDeleted)
    {
        using var f=new Fixture();
        f.Add("config_column",Row(("id",21L),("yz_project_id",1L),("config_table_id",10L),("column_name","db_password"),("name","未开放字段"),("logical_type","string"),("column_type","nvarchar")));
        f.Add("config_column",Row(("id",22L),("yz_project_id",1L),("config_table_id",10L),("column_name","id"),("name","标识"),("logical_type","int64"),("column_type","bigint")));
        f.Add("config_column",Row(("id",23L),("yz_project_id",1L),("config_table_id",10L),("column_name","delete_no"),("name","删除"),("logical_type","datetime"),("column_type","datetime")));
        if(softDeleted)f.Get("config_page_column",40)["delete_no"]=DateTime.UtcNow;else f.Provider.Rows["config_page_column"].Clear();
        if(table=="config_table")
        {
            if(softDeleted)f.Get("config_page",30)["delete_no"]=DateTime.UtcNow;else f.Provider.Rows["config_page"].Clear();
            f.Add("config_column",Row(("id",24L),("yz_project_id",1L),("config_table_id",10L),("column_name","name"),("name","软删系统字段"),("logical_type","string"),("column_type","nvarchar"),("delete_no",DateTime.UtcNow)));
        }
        var columnIds=f.Provider.Rows["config_column"].Select(row=>row["id"]).ToArray();var pageIds=f.Provider.Rows["config_page"].Select(row=>row["id"]).ToArray();
        var columns=JsonSerializer.Serialize(f.Provider.Rows["config_column"]);var pages=JsonSerializer.Serialize(f.Provider.Rows["config_page"]);var fields=JsonSerializer.Serialize(f.Provider.Rows["config_page_column"]);
        var id=table=="config_column"?20L:table=="config_page"?30L:10L;var values=table=="config_column"?new Dictionary<string,object?>{{"control_detail","仅改控件配置"}}:new(){{"name","仅改名称"}};
        await f.Session.InTransactionAsync(async()=>{await f.Store.UpdateAsync(table,id,values);await f.Observer.BeforeCommitAsync(f.Context(table,id,values));return true;});
        Assert.Equal(columnIds,f.Provider.Rows["config_column"].Select(row=>row["id"]).ToArray());Assert.Equal(pageIds,f.Provider.Rows["config_page"].Select(row=>row["id"]).ToArray());
        if(table!="config_column")Assert.Equal(columns,JsonSerializer.Serialize(f.Provider.Rows["config_column"]));
        if(table!="config_page")Assert.Equal(pages,JsonSerializer.Serialize(f.Provider.Rows["config_page"]));
        Assert.Equal(fields,JsonSerializer.Serialize(f.Provider.Rows["config_page_column"]));Assert.DoesNotContain(f.Provider.Commands,sql=>sql.StartsWith("INSERT ",StringComparison.Ordinal));
    }

    /// <summary>新列只能加入自己的映射，不能补同表其它列的历史空洞或复活软删映射。</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task CreationOnly_new_column_adds_only_itself_to_each_page_and_preserves_sibling_holes(bool softDeleted)
    {
        using var f=new Fixture();
        f.Add("config_column",Row(("id",21L),("yz_project_id",1L),("config_table_id",10L),("column_name","db_password"),("name","未开放字段"),("logical_type","string"),("column_type","nvarchar")));
        f.Add("config_page",Row(("id",31L),("yz_project_id",1L),("config_table_id",10L),("name","另一页"),("yz_admin_type_id",90L),("config_table_table_name","actual_table")));
        f.Add("config_page_column",Row(("id",41L),("yz_project_id",1L),("config_column_id",20L),("config_page_id",31L),("config_column_column_name","source_column"),("config_column_sort_no",10)));
        if(softDeleted)f.Add("config_page_column",Row(("id",42L),("yz_project_id",1L),("config_column_id",21L),("config_page_id",30L),("config_column_column_name","db_password"),("delete_no",DateTime.UtcNow)));
        var originals=f.Provider.Rows["config_page_column"].Select(row=>JsonSerializer.Serialize(row)).ToArray();
        var values=Row(("id",23L),("yz_project_id",1L),("config_table_id",10L),("column_name","new_column"),("name","新字段"),("logical_type","string"),("column_type","nvarchar"),("sort_no",20));
        await f.Session.InTransactionAsync(async()=>{await f.Store.InsertAsync("config_column",values);await f.Observer.BeforeCommitAsync(f.Context("config_column",23,values,true));return true;});
        var created=f.Provider.Rows["config_page_column"].Where(row=>Convert.ToInt64(row["config_column_id"],CultureInfo.InvariantCulture)==23).ToArray();
        Assert.Equal(2,created.Length);Assert.Equal(new[]{30L,31L},created.Select(row=>Convert.ToInt64(row["config_page_id"],CultureInfo.InvariantCulture)).Order().ToArray());
        Assert.All(created,row=>{Assert.Equal("new_column",row["config_column_column_name"]);Assert.Equal(20,Convert.ToInt32(row["config_column_sort_no"],CultureInfo.InvariantCulture));});
        Assert.Equal(originals,f.Provider.Rows["config_page_column"].Where(row=>Convert.ToInt64(row["config_column_id"],CultureInfo.InvariantCulture)!=23).Select(row=>JsonSerializer.Serialize(row)).ToArray());
        Assert.DoesNotContain(f.Provider.Rows["config_page_column"],row=>Convert.ToInt64(row["config_column_id"],CultureInfo.InvariantCulture)==21&&row.GetValueOrDefault("delete_no") is null);
    }

    /// <summary>新表显式初始化自己的默认页；普通新增页不补字段，不修其它既有页面。</summary>
    [Theory]
    [InlineData("config_table")] [InlineData("config_page")]
    public async Task CreationOnly_table_initializes_default_page_but_ordinary_page_does_not_add_fields(string table)
    {
        using var f=new Fixture();f.Get("config_page_column",40)["delete_no"]=DateTime.UtcNow;var oldField=JsonSerializer.Serialize(f.Get("config_page_column",40));
        var id=table=="config_table"?11L:31L;var values=CreationValues(table,id);
        await f.Session.InTransactionAsync(async()=>{await f.Store.InsertAsync(table,values);await f.Observer.BeforeCommitAsync(f.Context(table,id,values,true));return true;});
        if(table=="config_table")
        {
            var columns=f.Provider.Rows["config_column"].Where(row=>Convert.ToInt64(row["config_table_id"],CultureInfo.InvariantCulture)==11).ToArray();
            Assert.Equal(new[]{"delete_no","id","insert_manager_id","insert_time","name","update_manager_id","update_time","yz_project_id"},columns.Select(row=>(string)row["column_name"]!).Order(StringComparer.Ordinal));
            var page=Assert.Single(f.Provider.Rows["config_page"],row=>Convert.ToInt64(row["config_table_id"],CultureInfo.InvariantCulture)==11);var pageId=Convert.ToInt64(page["id"],CultureInfo.InvariantCulture);
            Assert.Equal(8,f.Provider.Rows["config_page_column"].Count(row=>Convert.ToInt64(row["config_page_id"],CultureInfo.InvariantCulture)==pageId));
        }
        else
        {
            Assert.DoesNotContain(f.Provider.Rows["config_page_column"],row=>Convert.ToInt64(row["config_page_id"],CultureInfo.InvariantCulture)==31);
        }
        Assert.Equal(oldField,JsonSerializer.Serialize(f.Get("config_page_column",40)));Assert.Single(f.Provider.Rows["config_page_column"],row=>Convert.ToInt64(row["config_page_id"],CultureInfo.InvariantCulture)==30);
    }

    /// <summary>注册视图时仅建立标准ID映射和只读默认页，实际投影字段随后由配置者登记。</summary>
    [Fact]
    public async Task OriginalCreation_view_registration_uses_a_readonly_default_page()
    {
        using var f = new Fixture();
        var values = CreationValues("config_table", 11);
        values["is_view"] = 1;
        await f.Session.InTransactionAsync(async () =>
        {
            await f.Store.InsertAsync("config_table", values);
            await f.Observer.BeforeCommitAsync(f.Context("config_table", 11, values, true));
            return true;
        });
        var column = Assert.Single(f.Provider.Rows["config_column"], row => SqlRowStore.Id(row, "config_table_id") == 11);
        Assert.Equal("id", SqlRowStore.Text(column, "column_name"));
        Assert.Equal("int64", SqlRowStore.Text(column, "logical_type"));
        var page = Assert.Single(f.Provider.Rows["config_page"], row => SqlRowStore.Id(row, "config_table_id") == 11);
        AssertReadOnlyViewPage(page, projectScope: false);
        var field = Assert.Single(f.Provider.Rows["config_page_column"], row => SqlRowStore.Id(row, "config_page_id") == SqlRowStore.Id(page));
        Assert.Equal(SqlRowStore.Id(column), SqlRowStore.Id(field, "config_column_id"));
    }

    /// <summary>原从表建页按实际登记列决定视图的项目范围，并保持已有页面配置。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OriginalCreation_from_view_uses_only_its_registered_project_column(bool projectColumn, bool virtualColumn)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_view"] = 1;
        AddCreationColumns(f);
        if (projectColumn)
        {
            var column = CreationValues("config_column", 25);
            column["column_name"] = "yz_project_id";
            column["logical_type"] = "int64";
            column["is_virtual_column"] = virtualColumn ? 1 : 0;
            f.Add("config_column", column);
        }
        var before = JsonSerializer.Serialize(f.Get("config_page", 30));
        var result = await Actions(f).CreatePageAsync("10");
        var id = long.Parse(result.PageId, CultureInfo.InvariantCulture);
        AssertReadOnlyViewPage(f.Get("config_page", id), projectColumn && !virtualColumn);
        Assert.Equal(before, JsonSerializer.Serialize(f.Get("config_page", 30)));
    }

    /// <summary>只读视图的建页默认值按原页面保存入口继续生效。</summary>
    [Theory]
    [InlineData("is_new", 1)]
    [InlineData("is_update", 1)]
    [InlineData("is_save", 1)]
    [InlineData("is_delete", 1)]
    [InlineData("is_copy", 1)]
    [InlineData("is_import", 1)]
    [InlineData("import_method", "OverWriteByFirstColumn")]
    public async Task View_page_rejects_enabled_write_action_before_saving(string field, object value)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_view"] = 1;
        AddCreationColumns(f);
        var created = await Actions(f).CreatePageAsync("10");
        var pageId = long.Parse(created.PageId, CultureInfo.InvariantCulture);
        if (field == "is_save")
            f.Get("config_page", pageId)["is_update"] = null;
        var before = JsonSerializer.Serialize(f.Get("config_page", pageId));
        var patch = new Dictionary<string, object?> { [field] = value };
        var error = await Assert.ThrowsAsync<BusinessRuleException>(async () =>
            await f.Session.InTransactionAsync(async () =>
            {
                Assert.Equal(1, await f.Store.UpdateAsync("config_page", pageId, patch));
                await f.Observer.BeforeCommitAsync(f.Context("config_page", pageId, patch));
                return true;
            }));
        Assert.Contains("只读数据库视图", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, JsonSerializer.Serialize(f.Get("config_page", pageId)));
    }

    /// <summary>可逐步关闭历史配置里的写操作，详情和导出仍按原开关保存。</summary>
    [Fact]
    public async Task View_page_can_close_old_write_actions_and_enable_export()
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_view"] = 1;
        AddCreationColumns(f);
        var created = await Actions(f).CreatePageAsync("10");
        var pageId = long.Parse(created.PageId, CultureInfo.InvariantCulture);
        f.Get("config_page", pageId)["is_new"] = 1;
        f.Get("config_page", pageId)["is_delete"] = 1;
        var patch = new Dictionary<string, object?> { ["name"] = "只读查询", ["is_new"] = 0, ["is_export"] = 1 };
        await f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", pageId, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", pageId, patch));
            return true;
        });
        var page = f.Get("config_page", pageId);
        Assert.Equal(0L, SqlRowStore.Id(page, "is_new"));
        Assert.Equal(1L, SqlRowStore.Id(page, "is_delete"));
        Assert.Equal(1L, SqlRowStore.Id(page, "is_export"));
    }

    /// <summary>原 MCP 新增和修改使用同一个只读动作合同，失败与页面元数据一起回滚。</summary>
    [Fact]
    public async Task View_page_mcp_uses_readonly_defaults_and_rejects_writes()
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_view"] = 1;
        var mcp = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [], [f.Observer]);
        var beforeCreate = f.Snapshot();
        var creation = await Assert.ThrowsAsync<BusinessRuleException>(() => mcp.CreateAsync("10", null, null,
            JsonSerializer.SerializeToElement(new { name = "聚合视图", isNew = 1 }), default));
        Assert.Contains("只读数据库视图", creation.Message, StringComparison.Ordinal);
        Assert.Equal(beforeCreate, f.Snapshot());

        var created = await mcp.CreateAsync("10", null, null,
            JsonSerializer.SerializeToElement(new { name = "聚合视图", isExport = 1 }), default);
        var pageId = SqlRowStore.Id(created);
        AssertReadOnlyViewPage(f.Get("config_page", pageId), projectScope: false);
        Assert.Equal(1L, SqlRowStore.Id(f.Get("config_page", pageId), "is_export"));
        var beforeUpdate = f.Snapshot();
        var update = await Assert.ThrowsAsync<BusinessRuleException>(() => mcp.UpdateAsync(
            pageId.ToString(CultureInfo.InvariantCulture), JsonSerializer.SerializeToElement(new { isImport = 1 }), default));
        Assert.Contains("只读数据库视图", update.Message, StringComparison.Ordinal);
        Assert.Equal(beforeUpdate, f.Snapshot());
    }

    private static void AssertReadOnlyViewPage(IReadOnlyDictionary<string, object?> page, bool projectScope)
    {
        foreach (var flag in new[] { "is_new", "is_save", "is_update", "is_delete", "is_copy", "is_import" })
            Assert.Equal(0L, SqlRowStore.Id(page, flag));
        Assert.Equal(1L, SqlRowStore.Id(page, "is_edit"));
        Assert.Equal(1L, SqlRowStore.Id(page, "is_search"));
        Assert.Equal("", SqlRowStore.Text(page, "import_method"));
        Assert.Equal(projectScope ? "yz_project_id=@current_yz_project_id" : "", SqlRowStore.Text(page, "where_sql"));
    }

    /// <summary>源新增、默认对象与页面字段必须一起回滚，不能把本次创建变为历史补齐。</summary>
    [Theory]
    [InlineData("config_table")] [InlineData("config_page")] [InlineData("config_column")]
    public async Task CreationOnly_new_metadata_and_its_links_roll_back_on_tail_failure(string table)
    {
        using var f=new Fixture();var before=f.Snapshot();var id=table=="config_table"?11L:table=="config_page"?31L:21L;var values=CreationValues(table,id);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Session.InTransactionAsync<bool>(async()=>
        {
            await f.Store.InsertAsync(table,values);await f.Observer.BeforeCommitAsync(f.Context(table,id,values,true));throw new InvalidOperationException("模拟尾部观察器失败");
        }));Assert.Equal(before,f.Snapshot());Assert.Equal(1,f.Provider.Rollbacks);
    }

    /// <summary>测试通过真实SqlRowStore插入源对象，不直接构造观察器的副作用结果。</summary>
    private static Dictionary<string,object?> CreationValues(string table,long id)=>table switch
    {
        "config_table"=>Row(("id",id),("yz_project_id",1L),("table_name","fresh_table"),("name","新表"),("yz_admin_type_id",90L)),
        "config_page"=>Row(("id",id),("yz_project_id",1L),("config_table_id",10L),("config_table_table_name","actual_table"),("name","新页"),("yz_admin_type_id",90L)),
        "config_column"=>Row(("id",id),("yz_project_id",1L),("config_table_id",10L),("column_name","fresh_column"),("name","新列"),("logical_type","string"),("column_type","nvarchar")),
        _=>throw new NotSupportedException("未登记测试类型。")
    };

    /// <summary>原新增列按全部活动页数决定显示，不是只给头两页；软删页不参与数量，旧列洞不补。</summary>
    [Theory]
    [InlineData(0,"plain")][InlineData(1,"plain")][InlineData(2,"plain")][InlineData(3,"plain")]
    [InlineData(0,"sort")][InlineData(1,"sort")][InlineData(2,"sort")][InlineData(3,"sort")]
    [InlineData(0,"join")][InlineData(1,"join")][InlineData(2,"join")][InlineData(3,"join")]
    public async Task OriginalCreation_column_defaults_follow_active_page_count_and_fixed_source_rules(int count,string kind)
    {
        using var f=new Fixture();f.Provider.Rows["config_page"].Clear();f.Provider.Rows["config_page_column"].Clear();
        for(var index=0;index<count;index++)f.Add("config_page",CreationValues("config_page",30+index));
        var deleted=CreationValues("config_page",39);deleted["delete_no"]=DateTime.UtcNow;f.Add("config_page",deleted);
        var values=CreationValues("config_column",21);values["column_name"]=kind=="sort"?"sort_no":"new_column";values["logical_type"]=kind=="sort"?"int32":"string";values["column_type"]=kind=="sort"?"int":"nvarchar";
        values["sort_no"]=null;values["is_join_column"]=kind=="join"?1:0;values["default_value"]="源默认不继承";values["is_db_not_null"]=1;values["is_must"]=1;values["is_read_only"]=1;
        await f.Session.InTransactionAsync(async()=>{await f.Store.InsertAsync("config_column",values);await f.Observer.BeforeCommitAsync(f.Context("config_column",21,values,true));return true;});
        var fields=f.Provider.Rows["config_page_column"];Assert.Equal(count,fields.Count);
        Assert.All(fields,field=>{Assert.Equal(21L,SqlRowStore.Id(field,"config_column_id"));Assert.NotEqual(39L,SqlRowStore.Id(field,"config_page_id"));AssertOriginalFieldDefaults(field,count<=2,kind=="join",kind=="sort");Assert.Null(field["config_column_sort_no"]);});
        Assert.DoesNotContain(fields,field=>SqlRowStore.Id(field,"config_column_id")==20);
        Assert.Contains(f.Provider.Commands,sql=>sql.Contains("FROM `config_page`",StringComparison.Ordinal)&&sql.EndsWith(" FOR UPDATE",StringComparison.Ordinal));
    }

    /// <summary>页面配置沿用原show值；主键、审计等名称不会自行改成只读，生成系统字段写保护仍由既有生成器承担。</summary>
    [Theory]
    [InlineData("id")][InlineData("yz_project_id")][InlineData("delete_no")][InlineData("insert_time")][InlineData("update_manager_id")]
    public void OriginalCreation_does_not_invent_readonly_from_system_column_names(string name)
    {
        var field=ConfigurationPageFieldDefaults.BuildPageField(40,Row(("id",30L)),Row(("id",20L),("column_name",name),("name","源字段"),("sort_no",null)),1,true);
        AssertOriginalFieldDefaults(field,true,false,false);Assert.Null(field["config_column_sort_no"]);
    }

    /// <summary>显式从表建页即使已有三页仍显示全部列；普通列、排序、联接与系统列共用同一固定默认工厂。</summary>
    [Fact]
    public async Task OriginalCreation_explicit_from_table_initializes_all_fields_independently_of_page_count()
    {
        using var f=new Fixture();AddCreationColumns(f);
        f.Add("config_page",CreationValues("config_page",31));f.Add("config_page",CreationValues("config_page",32));var before=JsonSerializer.Serialize(f.Provider.Rows["config_page_column"]);
        var result=await Actions(f).CreatePageAsync("10");var pageId=long.Parse(result.PageId,CultureInfo.InvariantCulture);
        var fields=f.Provider.Rows["config_page_column"].Where(field=>SqlRowStore.Id(field,"config_page_id")==pageId).ToArray();Assert.Equal(5,fields.Length);
        Assert.All(fields,field=>{var column=f.Get("config_column",SqlRowStore.Id(field,"config_column_id"));AssertOriginalFieldDefaults(field,true,SqlRowStore.Id(column,"is_join_column")==1,SqlRowStore.Text(column,"column_name")=="sort_no");Assert.Equal(8L,SqlRowStore.Id(field,"insert_manager_id"));});
        Assert.Null(fields.Single(field=>SqlRowStore.Id(field,"config_column_id")==21)["config_column_sort_no"]);
        Assert.Equal(before,JsonSerializer.Serialize(f.Provider.Rows["config_page_column"].Where(field=>SqlRowStore.Id(field,"config_page_id")==30)));
        Assert.Equal("yz_project_id=@current_yz_project_id",f.Get("config_page",pageId)["where_sql"]);
        // 无项目列的反查页可以先建草稿；同一值若由用户提交，仍须通过字段校验。
        Task<bool> SaveCondition(string condition) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["where_sql"] = condition };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", pageId, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page", pageId, patch));
            return true;
        });
        await Assert.ThrowsAsync<BusinessRuleException>(() => SaveCondition("yz_project_id=@current_yz_project_id"));
        await SaveCondition("id>0");
        Assert.Equal("id>0", f.Get("config_page", pageId)["where_sql"]);
    }

    /// <summary>复制只认活动源映射，既没有配置的列和软删字段都不能在新页复活；原覆盖配置保留。</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task OriginalCreation_copy_is_an_exact_active_field_copy_without_filling_holes(bool keepActive)
    {
        using var f=new Fixture();AddCreationColumns(f);var source=f.Get("config_page_column",40);source["is_in_grid"]=0;source["is_in_edit"]=0;source["is_read_only"]=1;source["is_must"]=1;source["default_value"]="原页覆盖";
        if(!keepActive)source["delete_no"]=DateTime.UtcNow;
        f.Add("config_page_column",Row(("id",41L),("yz_project_id",1L),("config_page_id",30L),("config_column_id",21L),("delete_no",DateTime.UtcNow),("default_value","软删不复活")));
        var original=JsonSerializer.Serialize(f.Provider.Rows["config_page_column"]);var columns=JsonSerializer.Serialize(f.Provider.Rows["config_column"]);var page=JsonSerializer.Serialize(f.Get("config_page",30));
        var result=await Actions(f).CopyPageAsync("30");var pageId=long.Parse(result.PageId,CultureInfo.InvariantCulture);var fields=f.Provider.Rows["config_page_column"].Where(field=>SqlRowStore.Id(field,"config_page_id")==pageId).ToArray();
        Assert.Equal(keepActive?1:0,fields.Length);Assert.Equal(keepActive?1:0,result.FieldIds!.Count);
        if(keepActive){var copy=Assert.Single(fields);foreach(var name in new[]{"is_in_grid","is_in_edit","is_read_only","is_must","default_value"})Assert.Equal(source[name],copy[name]);Assert.Equal("source_column",copy["config_column_column_name"]);}
        Assert.Equal(original,JsonSerializer.Serialize(f.Provider.Rows["config_page_column"].Where(field=>SqlRowStore.Id(field,"config_page_id")==30)));Assert.Equal(columns,JsonSerializer.Serialize(f.Provider.Rows["config_column"]));Assert.Equal(page,JsonSerializer.Serialize(f.Get("config_page",30)));
    }

    /// <summary>显式初始化及复制都加入调用事务，尾部失败回滚页、字段和审计，而不是单独提交默认映射。</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task OriginalCreation_explicit_initialization_and_copy_roll_back_on_tail_failure(bool copy)
    {
        using var f=new Fixture();AddCreationColumns(f);var before=f.Snapshot();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Session.InTransactionAsync<bool>(async()=>
        {if(copy)await Actions(f).CopyPageAsync("30");else await Actions(f).CreatePageAsync("10");throw new InvalidOperationException("模拟创建尾部失败");}));
        Assert.Equal(before,f.Snapshot());Assert.Equal(1,f.Provider.Rollbacks);
    }

    /// <summary>内部初始化没有独立事务或跨项目旁路，不能被当作普通历史库补齐接口。</summary>
    [Fact]
    public async Task OriginalCreation_initializer_requires_the_existing_transaction_and_real_project()
    {
        using var f=new Fixture();var before=f.Snapshot();await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Observer.InitializePageFieldsAsync(30,1));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Session.InTransactionAsync(async()=>{await f.Observer.InitializePageFieldsAsync(30,2);return true;}));Assert.Equal(before,f.Snapshot());
    }

    /// <summary>额外列仅是本机离线传输中的元数据输入，不预制任何页面字段结果。</summary>
    private static void AddCreationColumns(Fixture f)
    {
        foreach(var(id,name,type)in new[]{(21L,"sort_no","int32"),(22L,"joined_name","string"),(23L,"id","int64"),(24L,"insert_time","datetime")})
        {var values=CreationValues("config_column",id);values["column_name"]=name;values["sort_no"]=null;values["logical_type"]=type;values["is_join_column"]=id==22?1:0;f.Add("config_column",values);}
    }
    /// <summary>原复制表按目标所属表重绑固定父级归属字段，缺失或歧义时整笔回滚。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_table_rebinds_the_fixed_source_parent_owner_and_requires_unique_destination(bool ambiguous)
    {
        using var f = new Fixture();
        f.Add("yz_project", Row(("id", 2L), ("name", "目标项目")));
        f.Add("yz_admin_type", Row(("id", 92L), ("yz_project_id", 2L), ("name", "目标后台")));
        f.Add("config_menu", Row(("id", 101L), ("yz_project_id", 2L), ("kind", "DIRECTORY"),
            ("name", "目标目录"), ("yz_admin_type_id", 92L)));
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", "source_parent"), ("name", "来源父表")));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "column_dictionary"), ("name", "来源字典")));
        f.Add("config_table", Row(("id", 211L), ("yz_project_id", 2L), ("table_name", "source_parent"), ("name", "目标父表")));
        f.Add("config_table", Row(("id", 212L), ("yz_project_id", 2L), ("table_name", "column_dictionary"), ("name", "目标字典")));
        f.Add("config_page", Row(("id", 32L), ("yz_project_id", 1L), ("config_table_id", 12L), ("name", "选择字段"), ("type", 0)));
        f.Add("config_page", Row(("id", 213L), ("yz_project_id", 2L), ("config_table_id", 212L), ("name", "选择字段"), ("type", 0)));
        f.Add("config_column", OwnerColumn(61, 1, 11));
        // 目标字典可有同名列，固定归属只能匹配目标项目中实际对应的来源父表。
        f.Add("config_column", OwnerColumn(214, 2, 212));
        const long targetOwner = 9007199254740993L;
        if (ambiguous)
        {
            f.Add("config_column", OwnerColumn(targetOwner, 2, 211));
            f.Add("config_column", OwnerColumn(targetOwner + 1, 2, 211));
        }

        const string where = "name='61'";
        const string detail = """{"table":"column_dictionary","tableId":"12","pageId":"32","nameField":"name","whereSql":"name='61'","sourceParentOwnerColumnId":"61"}""";
        var original = f.Get("config_column", 20);
        original["column_name"] = "related_column_id";
        original["logical_type"] = "int64";
        original["column_type"] = "bigint";
        original["control_kind"] = "List";
        original["control_detail"] = detail;
        original["link_config_table_id"] = 12L;
        original["link_config_page_id"] = 32L;
        var form = new ConfigurationCopyTableRequest("1", "10", "2", "101");
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Actions(f).CopyTableAsync(form));
        Assert.Contains("source_parent.dictionary_id", error.Message);
        Assert.Equal(before, f.Snapshot());

        if (ambiguous)
            f.Get("config_column", targetOwner + 1)["delete_no"] = new DateTime(2026, 12, 5);
        else
            f.Add("config_column", OwnerColumn(targetOwner, 2, 211));
        await Actions(f).CopyTableAsync(form);
        var table = Assert.Single(f.Provider.Rows["config_table"], row =>
            SqlRowStore.Id(row, "yz_project_id") == 2 && SqlRowStore.Text(row, "table_name") == "actual_table");
        var copied = Assert.Single(f.Provider.Rows["config_column"], row =>
            SqlRowStore.Id(row, "config_table_id") == SqlRowStore.Id(table));
        Assert.Equal(92L, SqlRowStore.Id(table, "yz_admin_type_id"));
        Assert.Equal(212L, SqlRowStore.Id(copied, "link_config_table_id"));
        Assert.Equal(213L, SqlRowStore.Id(copied, "link_config_page_id"));
        using var json = JsonDocument.Parse(SqlRowStore.Text(copied, "control_detail"));
        Assert.Equal(targetOwner.ToString(CultureInfo.InvariantCulture), json.RootElement.GetProperty("sourceParentOwnerColumnId").GetString());
        Assert.Equal("212", json.RootElement.GetProperty("tableId").GetString());
        Assert.Equal("213", json.RootElement.GetProperty("pageId").GetString());
        Assert.Equal(where, json.RootElement.GetProperty("whereSql").GetString());
        Assert.Equal(detail, f.Get("config_column", 20)["control_detail"]);

        static Dictionary<string, object?> OwnerColumn(long id, long project, long table) =>
            Row(("id", id), ("yz_project_id", project), ("config_table_id", table), ("column_name", "dictionary_id"),
                ("name", "父级字典"), ("logical_type", "int64"), ("column_type", "bigint"));
    }

    /// <summary>复制旧数据库复选时按发布规则定位字典，缺失时整笔拒绝，补齐后保留原定义。</summary>
    [Theory]
    [InlineData("dictionary", "member_ids")]
    [InlineData("", "dictionary_ids")]
    [InlineData("旧供应商;旧选择器;active=1;name ASC", "dictionary_ids")]
    [InlineData("{\"whereSql\":\"active=1\",\"orderBy\":\"name ASC\"}", "dictionary_ids")]
    [InlineData("old_dictionary", "member_ids", true)]
    public async Task Copy_table_preserves_legacy_checkbox_target_resolution(string detail, string field, bool explicitPage = false)
    {
        using var f = new Fixture();
        f.Add("yz_project", Row(("id", 2L), ("name", "目标项目")));
        f.Add("yz_admin_type", Row(("id", 92L), ("yz_project_id", 2L), ("name", "目标后台")));
        f.Add("config_menu", Row(("id", 101L), ("yz_project_id", 2L), ("kind", "DIRECTORY"),
            ("name", "目标目录"), ("yz_admin_type_id", 92L)));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L),
            ("table_name", "dictionary"), ("name", "来源字典")));
        f.Add("config_table", Row(("id", 212L), ("yz_project_id", 2L),
            ("table_name", "dictionary"), ("name", "目标字典"), ("delete_no", new DateTime(2026, 12, 6))));

        var original = f.Get("config_column", 20);
        original["column_name"] = field;
        original["logical_type"] = "json";
        original["column_type"] = "json";
        original["control_kind"] = "MultiCheckBoxDatabase";
        original["control_detail"] = detail;
        if (explicitPage)
        {
            f.Add("config_page", Row(("id", 31L), ("yz_project_id", 1L), ("config_table_id", 12L), ("name", "复选字典"), ("type", 0)));
            original["link_config_page_id"] = 31L;
        }
        var form = new ConfigurationCopyTableRequest("1", "10", "2", "101");
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Actions(f).CopyTableAsync(form));
        Assert.Contains("关联表 dictionary", error.Message);
        Assert.Equal(before, f.Snapshot());

        f.Add("config_table", Row(("id", 213L), ("yz_project_id", 2L),
            ("table_name", "dictionary"), ("name", "当前目标字典")));
        if (explicitPage)
            f.Add("config_page", Row(("id", 214L), ("yz_project_id", 2L), ("config_table_id", 213L), ("name", "复选字典"), ("type", 0)));
        await Actions(f).CopyTableAsync(form);
        var table = Assert.Single(f.Provider.Rows["config_table"], row =>
            SqlRowStore.Id(row, "yz_project_id") == 2 && SqlRowStore.Text(row, "table_name") == "actual_table");
        var copied = Assert.Single(f.Provider.Rows["config_column"], row =>
            SqlRowStore.Id(row, "config_table_id") == SqlRowStore.Id(table));
        Assert.Equal(field, SqlRowStore.Text(copied, "column_name"));
        Assert.Equal(detail, SqlRowStore.Text(copied, "control_detail"));
        Assert.Equal(0L, SqlRowStore.Id(copied, "link_config_table_id"));
        Assert.Equal(explicitPage ? 214L : 0L, SqlRowStore.Id(copied, "link_config_page_id"));
        Assert.Equal(detail, f.Get("config_column", 20)["control_detail"]);
    }

    /// <summary>原复制表只校验当前启用的字典引用，级联标题、旧模式草稿和下拉附加配置原样复制。</summary>
    [Theory]
    [InlineData("crossTable")]
    [InlineData("selfTree")]
    [InlineData("List")]
    public async Task Copy_table_only_rebinds_active_control_references(string mode)
    {
        using var f = new Fixture();
        f.Add("yz_project", Row(("id", 2L), ("name", "目标项目")));
        f.Add("yz_admin_type", Row(("id", 92L), ("yz_project_id", 2L), ("name", "目标后台")));
        f.Add("config_menu", Row(("id", 101L), ("yz_project_id", 2L), ("kind", "DIRECTORY"),
            ("name", "目标目录"), ("yz_admin_type_id", 92L)));
        AddDictionary(11, 1, "copy_root");
        AddDictionary(12, 1, "copy_dictionary");
        AddDictionary(211, 2, "copy_root");

        var detail = mode switch
        {
            "crossTable" => """
                {"sourceMode":"crossTable","levels":[{"table":"copy_root","key":"table","columnPrefix":"root"},
                {"table":"copy_dictionary","key":"pageId","columnPrefix":"dictionary","parentField":"parent_id"}],
                "labels":{"table":"地区","pageId":"门店"},"selfTree":{"table":"old_dictionary"}}
                """,
            "selfTree" => """
                {"sourceMode":"selfTree","levels":[{"table":"old_dictionary"}],"labels":{"table":"历史标题"},
                "selfTree":{"table":"copy_dictionary","parentField":"parent_id","label":"所属门店"}}
                """,
            _ => """
                {"table":"copy_dictionary","nameField":"name","futureOption":{"table":"说明文字","pageId":"123"}}
                """
        };
        var original = f.Get("config_column", 20);
        original["column_name"] = "dictionary_id";
        original["logical_type"] = "int64";
        original["column_type"] = "bigint";
        original["control_kind"] = mode == "List" ? "List" : "CascadeTree";
        original["control_detail"] = detail;
        var form = new ConfigurationCopyTableRequest("1", "10", "2", "101");
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Actions(f).CopyTableAsync(form));
        Assert.Contains("关联表 copy_dictionary", error.Message);
        Assert.Equal(before, f.Snapshot());

        AddDictionary(212, 2, "copy_dictionary");
        await Actions(f).CopyTableAsync(form);
        var table = Assert.Single(f.Provider.Rows["config_table"], row =>
            SqlRowStore.Id(row, "yz_project_id") == 2 && SqlRowStore.Text(row, "table_name") == "actual_table");
        var copied = Assert.Single(f.Provider.Rows["config_column"], row =>
            SqlRowStore.Id(row, "config_table_id") == SqlRowStore.Id(table));
        Assert.Equal(detail, SqlRowStore.Text(copied, "control_detail"));
        Assert.Equal(detail, f.Get("config_column", 20)["control_detail"]);

        void AddDictionary(long id, long project, string name) => f.Add("config_table", Row(("id", id),
            ("yz_project_id", project), ("table_name", name), ("name", name)));
    }

    /// <summary>旧下拉按原关联页、表名或字段名绑定；普通目标页可以来自新旧两种类型写法。</summary>
    [Theory]
    [InlineData("fieldName")]
    [InlineData("joinTable")]
    [InlineData("linkedPage", null, 0)]
    [InlineData("linkedPage", 0, null)]
    public async Task Copy_table_resolves_legacy_list_dictionary_and_ordinary_page_type(string mode, int? sourceType = null, int? destinationType = null)
    {
        using var f = new Fixture();
        f.Add("yz_project", Row(("id", 2L), ("name", "目标项目")));
        f.Add("yz_admin_type", Row(("id", 92L), ("yz_project_id", 2L), ("name", "目标后台")));
        f.Add("config_menu", Row(("id", 101L), ("yz_project_id", 2L), ("kind", "DIRECTORY"),
            ("name", "目标目录"), ("yz_admin_type_id", 92L)));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "dictionary"), ("name", "来源字典")));
        var linkedPage = mode == "linkedPage";
        if (linkedPage)
            AddPage(31, 1, 12, sourceType);

        const string detail = """{"table":"","tableId":"","nameField":"name","whereSql":"active=1","orderBy":"name DESC"}""";
        var original = f.Get("config_column", 20);
        original["column_name"] = mode == "fieldName" ? "dictionary_id" : "selection_id";
        original["logical_type"] = "int64";
        original["column_type"] = "bigint";
        original["control_kind"] = "List";
        original["control_detail"] = detail;
        if (mode == "joinTable") original["join_table"] = "dictionary";
        if (linkedPage)
        {
            original["link_config_page_id"] = 31L;
            original["join_table"] = "previous_dictionary";
        }

        var form = new ConfigurationCopyTableRequest("1", "10", "2", "101");
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Actions(f).CopyTableAsync(form));
        Assert.Contains("关联表 dictionary", error.Message);
        Assert.Equal(before, f.Snapshot());

        f.Add("config_table", Row(("id", 212L), ("yz_project_id", 2L), ("table_name", "dictionary"), ("name", "目标字典")));
        if (linkedPage)
        {
            // 同名选择页不能成为旧普通页的目标。
            AddPage(213, 2, 212, 1);
            var beforePage = f.Snapshot();
            var wrongType = await Assert.ThrowsAsync<InvalidOperationException>(() => Actions(f).CopyTableAsync(form));
            Assert.Contains("关联页 dictionary/字典页面", wrongType.Message);
            Assert.Equal(beforePage, f.Snapshot());
            AddPage(214, 2, 212, destinationType);
        }

        await Actions(f).CopyTableAsync(form);
        var table = Assert.Single(f.Provider.Rows["config_table"], row =>
            SqlRowStore.Id(row, "yz_project_id") == 2 && SqlRowStore.Text(row, "table_name") == "actual_table");
        var copied = Assert.Single(f.Provider.Rows["config_column"], row =>
            SqlRowStore.Id(row, "config_table_id") == SqlRowStore.Id(table));
        Assert.Equal(detail, SqlRowStore.Text(copied, "control_detail"));
        Assert.Equal(linkedPage ? 214L : 0L, SqlRowStore.Id(copied, "link_config_page_id"));
        Assert.Equal(linkedPage ? 31L : 0L, SqlRowStore.Id(f.Get("config_column", 20), "link_config_page_id"));

        void AddPage(long id, long project, long owner, int? type) => f.Add("config_page", Row(("id", id),
            ("yz_project_id", project), ("config_table_id", owner), ("name", "字典页面"), ("type", type)));
    }

    /// <summary>复制表先核对原普通联接实际使用的字典，缺失时完整回滚并可重试。</summary>
    [Theory]
    [InlineData(0, "named")]
    [InlineData(1, "named")]
    [InlineData(0, "prefix")]
    [InlineData(1, "prefix")]
    [InlineData(0, "unreferenced")]
    [InlineData(0, "array")]
    public async Task Copy_table_preserves_named_and_legacy_join_targets(int storage, string binding)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = storage;
        f.Add("yz_project", Row(("id", 2L), ("name", "目标项目")));
        f.Add("yz_admin_type", Row(("id", 92L), ("yz_project_id", 2L), ("name", "目标后台")));
        f.Add("config_menu", Row(("id", 101L), ("yz_project_id", 2L), ("kind", "DIRECTORY"), ("yz_admin_type_id", 92L)));
        AddDictionary(12, 1);
        AddField(21, 1, 10, "id");
        AddField(22, 1, 10, "yz_project_id");
        var prefix = binding == "named" ? "selection" : "dictionary";
        var foreign = AddField(23, 1, 10, prefix + "_id");
        foreign["control_kind"] = "Text";
        if (binding == "named") foreign["join_table"] = "dictionary";
        var path = " " + prefix.ToUpperInvariant() + "_ID.NaMe ";
        var hasOrdinaryJoin = binding is "named" or "prefix";
        var projectionName = binding == "array" ? "dictionary_names" : "shown_label";
        if (binding == "array")
        {
            AddDictionary(13, 1, "member_dictionary");
            AddDictionary(213, 2, "member_dictionary");
            var members = AddField(25, 1, 10, "dictionary_ids", "string");
            members["control_kind"] = "MultiCheckBoxDatabase";
            members["control_detail"] = "member_dictionary";
            path = "dictionary.name";
        }
        if (binding != "unreferenced")
        {
            var projection = AddField(24, 1, 10, projectionName, "string");
            projection["is_join_column"] = 1;
            projection["column_full_name"] = path;
        }
        var form = new ConfigurationCopyTableRequest("1", "10", "2", "101");
        if (hasOrdinaryJoin)
        {
            // 目标同名软删字典不满足原复制关系的有效目标。
            AddDictionary(212, 2);
            f.Get("config_table", 212)["delete_no"] = DateTime.UtcNow;
            var before = f.Snapshot();
            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => Actions(f).CopyTableAsync(form));
            Assert.Contains("关联表 dictionary", missing.Message);
            Assert.Equal(before, f.Snapshot());
            f.Get("config_table", 212).Remove("delete_no");
        }

        await Actions(f).CopyTableAsync(form);
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var copiedCatalog = await metadata.LoadProjectAsync("2");
        var copied = Assert.Single(copiedCatalog.ConfigTables, table => table.TableName == "actual_table");
        var copiedFields = copiedCatalog.ConfigColumns.Where(field => field.ConfigTableId == copied.Id).ToArray();
        var copiedForeign = Assert.Single(copiedFields, field => field.ColumnName == prefix + "_id");
        Assert.Equal(binding == "named" ? "dictionary" : "", copiedForeign.Extra.GetValueOrDefault("joinTable").ToString());
        if (!hasOrdinaryJoin)
        {
            Assert.DoesNotContain(copiedCatalog.ConfigTables, table => table.TableName == "dictionary");
            if (binding == "array")
                Assert.Equal(path, Assert.Single(copiedFields, field => field.ColumnName == projectionName)
                    .Extra.GetValueOrDefault("columnFullName").ToString());
        }
        else
        {
            var label = Assert.Single(copiedFields, field => field.ColumnName == projectionName);
            Assert.Equal(path, label.Extra.GetValueOrDefault("columnFullName").ToString());
            NonRedundantReads.RequireJoinProjection(copiedCatalog, copied, label);
        }

        void AddDictionary(long table, long project, string name = "dictionary")
        {
            f.Add("config_table", Row(("id", table), ("yz_project_id", project), ("table_name", name),
                ("name", "字典"), ("is_rongyu", 1)));
            AddField(table * 10, project, table, "id");
            AddField(table * 10 + 1, project, table, "yz_project_id");
            AddField(table * 10 + 2, project, table, "name", "string");
        }

        Dictionary<string, object?> AddField(long id, long project, long table, string name, string type = "int64")
        {
            var row = Row(("id", id), ("yz_project_id", project), ("config_table_id", table), ("column_name", name),
                ("name", name), ("logical_type", type), ("column_type", type == "string" ? "nvarchar" : "bigint"),
                ("is_db_not_null", name == "id" ? 1 : 0));
            f.Add("config_column", row);
            return row;
        }
    }

    /// <summary>引用列表定位稳定归属字段，跟随表级控件而不匹配其他表的同名列。</summary>
    [Fact]
    public async Task Fixed_list_parent_owner_appears_in_the_original_field_reference_view()
    {
        using var f = new Fixture();
        AddFixedListParentOwner(f);
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var catalog = await metadata.LoadProjectAsync("1");
        var reference = Assert.Single(ConfigurationReferenceRules.Build(catalog, "63").Controls);
        Assert.Equal("20", reference.ColumnId);
        Assert.Equal("column", reference.SourceType);
        Assert.Equal("sourceParentOwnerColumnId", reference.ReferencePath);
        Assert.Equal("owner_key", reference.ReferencedField);
        Assert.Empty(ConfigurationReferenceRules.Build(catalog, "64").Controls);
        Assert.Contains(ConfigurationReferenceRules.Build(f.Registry.Platform, "2076977821456142336").Controls,
            item => item.ColumnId == "2076977805534564352" && item.ReferencePath == "sourceParentOwnerColumnId");
        Assert.Contains(ConfigurationReferenceRules.Build(f.Registry.Platform, "1671100304320462849").Controls,
            item => item.ColumnId == "1676901024774926338" && item.ReferencePath == "sourceParentOwnerColumnId");
    }

    /// <summary>原字段事务保留固定下拉的物理归属边，解除绑定后可按原规则修改。</summary>
    [Theory]
    [InlineData("delete", false)]
    [InlineData("delete", true)]
    [InlineData("virtual", false)]
    [InlineData("table", false)]
    [InlineData("type", true)]
    [InlineData("retarget", true)]
    public async Task Fixed_list_parent_owner_is_protected_by_web_and_mcp_field_transactions(string action, bool mcp)
    {
        using var f = new Fixture();
        AddFixedListParentOwner(f);
        const long ownerId = 63;
        var repository = new MetadataRepository(f.Store, f.Registry);
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, repository),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var api = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416");
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Change);
        Assert.Contains("lookup_id", error.Message);
        Assert.Contains("owner_key", error.Message);
        Assert.Equal(before, f.Snapshot());

        await api.UpdateAsync("63", JsonSerializer.SerializeToElement(new { name = "归属字段说明" }), null, default);
        Assert.Equal("归属字段说明", f.Get("config_column", ownerId)["name"]);
        await api.UpdateAsync("20", JsonSerializer.SerializeToElement(new
        {
            controlDetail = """{"tableId":"12","nameField":"name"}"""
        }), null, default);
        await Change();
        var saved = f.Get("config_column", ownerId);
        switch (action)
        {
            case "delete": Assert.NotNull(saved.GetValueOrDefault("delete_no")); break;
            case "virtual": Assert.Equal(1L, SqlRowStore.Id(saved, "is_virtual_column")); break;
            case "table": Assert.Equal(14L, SqlRowStore.Id(saved, "config_table_id")); break;
            case "type": Assert.Equal("string", SqlRowStore.Text(saved, "logical_type")); break;
            case "retarget": Assert.Equal(13L, SqlRowStore.Id(saved, "link_config_table_id")); break;
        }
        Assert.Empty(ConfigurationReferenceRules.Build(await repository.LoadProjectAsync("1"), "64").Controls);

        Task Change()
        {
            if (mcp)
            {
                if (action == "delete") return api.DeleteAsync("63", default);
                var request = action == "type"
                    ? JsonSerializer.SerializeToElement(new { columnType = "varchar", columnLength = "50" })
                    : JsonSerializer.SerializeToElement(new { linkConfigTableId = "13" });
                return api.UpdateAsync("63", request, null, default);
            }
            return f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var transaction = f.Session.CurrentTransaction!;
                var original = new Dictionary<string, object?>(f.Get("config_column", ownerId));
                var operation = action == "delete" ? RecordMutationOperation.Delete : RecordMutationOperation.Update;
                var patch = action switch
                {
                    "virtual" => Row(("is_virtual_column", 1)),
                    "table" => Row(("config_table_id", 14L)),
                    _ => Row(("delete_no", new DateTime(2026, 12, 5)))
                };
                var current = new Dictionary<string, object?>(original);
                foreach (var (key, value) in patch) current[key] = value;
                await guard.BeforeMutationAsync(new(page.Id, "config_column", operation, actor, transaction));
                await guard.BeforeWriteAsync(new(page.Id, "config_column", operation, ownerId,
                    actor, original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", ownerId, patch));
                await f.Observer.BeforeCommitAsync(new(page.Id, "config_column", ownerId, actor.ProjectId,
                    patch, operation == RecordMutationOperation.Delete, transaction));
                return true;
            });
        }
    }

    private static void AddFixedListParentOwner(Fixture f)
    {
        foreach (var (id, name) in new[] { (11L, "source_parent"), (12L, "dictionary"), (13L, "other_table"), (14L, "empty_table") })
            f.Add("config_table", Row(("id", id), ("yz_project_id", 1L), ("table_name", name),
                ("name", name), ("yz_admin_type_id", 90L)));
        foreach (var (id, table) in new[] { (63L, 11L), (64L, 13L) })
            f.Add("config_column", Row(("id", id), ("config_table_id", table), ("yz_project_id", 1L),
                ("column_name", "owner_key"), ("name", "父级归属"), ("control_kind", "Text"), ("control_detail", ""),
                ("is_virtual_column", 0), ("is_join_column", 0), ("logical_type", "int64"), ("column_type", "bigint"),
                ("link_config_table_id", 12L), ("link_config_page_id", null)));
        f.Add("config_column", Row(("id", 65L), ("config_table_id", 12L), ("yz_project_id", 1L),
            ("column_name", "name"), ("name", "名称"), ("control_kind", "Text"),
            ("logical_type", "string"), ("column_type", "varchar"), ("column_length", "50")));
        var lookup = f.Get("config_column", 20);
        lookup["column_name"] = "lookup_id";
        lookup["logical_type"] = "int64";
        lookup["column_type"] = "bigint";
        lookup["control_kind"] = "List";
        lookup["control_detail"] = """{"tableId":"12","nameField":"name","sourceParentOwnerColumnId":"63"}""";
    }

    private static ConfigurationActionsBusiness Actions(Fixture f)=>new(f.Store,f.Registry,new MetadataRepository(f.Store,f.Registry),f.Authorization,f.Ids,f.Observer);
    /// <summary>断言原字段覆盖值，不用渲染后真假转换掩盖原始null与0的区别。</summary>
    private static void AssertOriginalFieldDefaults(IReadOnlyDictionary<string,object?> field,bool show,bool join,bool sort)
    {
        Flag("is_in_grid",show?1:0);Flag("is_in_edit",show?1:0);Flag("is_read_only",join?1:0);Flag("is_must",sort?1:0);Assert.Equal(sort?"99":"",field["default_value"]);
        foreach(var key in new[]{"is_important","is_in_filter","is_auto_focus","sum_kind","is_print","is_auto_save_after_change"})Flag(key,0);
        void Flag(string key,int expected){Assert.True(field.TryGetValue(key,out var value));Assert.NotNull(value);Assert.Equal(expected,Convert.ToInt32(value,CultureInfo.InvariantCulture));}
    }

    /// <summary>真实仓储与观察器拒绝活动child，不按父索引状态、开关或存在性缩小原V8规则。</summary>
    [Theory]
    [InlineData("active")][InlineData("disabled")][InlineData("deleted-index")][InlineData("missing-index")]
    public async Task IndexDeleteParity_active_child_blocks_and_rolls_back_source_and_related_metadata(string state)
    {
        using var f=new Fixture();AddDeleteIndex(f,state);var before=f.Snapshot();DbTransaction? expectedTransaction=null;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Session.InTransactionAsync(async()=>
        {
            expectedTransaction=f.Session.CurrentTransaction;
            await f.Store.UpdateAsync("config_table",10,new Dictionary<string,object?>{{"name","不得部分保留"}});
            await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"delete_no",DateTime.UtcNow}});
            await f.Observer.BeforeCommitAsync(new("offline","config_column",20,"1",new Dictionary<string,object?>(),true,expectedTransaction!));return true;
        }));
        Assert.Equal(before,f.Snapshot());Assert.Equal(1,f.Provider.Rollbacks);
        var read=Assert.Single(f.Provider.Reads,command=>command.Sql.Contains("FROM `config_index_column`",StringComparison.Ordinal));
        Assert.Contains("`delete_no` IS NULL",read.Sql);Assert.Contains("`config_column_id`=@p0",read.Sql);Assert.EndsWith(" FOR UPDATE",read.Sql);
        Assert.DoesNotContain("`config_column_id`=20",read.Sql);Assert.DoesNotContain("JOIN",read.Sql,StringComparison.OrdinalIgnoreCase);
        Assert.Equal(20L,read.Values["p0"]);Assert.Same(expectedTransaction,read.Transaction);
        Assert.True(f.Provider.Commands.FindIndex(sql=>sql.Contains("FROM `yz_project`",StringComparison.Ordinal))<f.Provider.Commands.IndexOf(read.Sql));
        Assert.DoesNotContain(f.Provider.Commands,sql=>sql.StartsWith("UPDATE `config_index_column`",StringComparison.Ordinal)||sql.StartsWith("UPDATE `config_page_column`",StringComparison.Ordinal));
    }

    /// <summary>只看活动且引用本列的child；墓碑不复活，也不改与当前列无关的索引。</summary>
    [Theory]
    [InlineData("none")][InlineData("deleted-child")][InlineData("other-column")]
    public async Task IndexDeleteParity_no_active_reference_allows_column_and_page_mapping_delete(string state)
    {
        using var f=new Fixture();if(state!="none")AddDeleteIndex(f,"active");
        if(state=="deleted-child")f.Get("config_index_column",60)["delete_no"]=DateTime.UtcNow;
        if(state=="other-column")f.Get("config_index_column",60)["config_column_id"]=21L;
        var indexes=JsonSerializer.Serialize(f.Provider.Rows.GetValueOrDefault("config_index_column"));
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_column",20,new Dictionary<string,object?>{{"delete_no",DateTime.UtcNow}});
            await f.Observer.BeforeCommitAsync(new("offline","config_column",20,"1",new Dictionary<string,object?>(),true,f.Session.CurrentTransaction!));return true;
        });
        Assert.NotNull(f.Get("config_column",20)["delete_no"]);Assert.NotNull(f.Get("config_page_column",40)["delete_no"]);
        Assert.Equal(indexes,JsonSerializer.Serialize(f.Provider.Rows.GetValueOrDefault("config_index_column")));
        Assert.DoesNotContain(f.Provider.Commands,sql=>sql.StartsWith("UPDATE `config_index_column`",StringComparison.Ordinal));
    }

    /// <summary>整表合法聚合先删本表索引及字段，再逐列检查；SQL顺序不是MySQL实际锁顺序证明。</summary>
    [Fact]
    public async Task IndexDeleteParity_table_removes_own_indexes_before_checking_each_column()
    {
        using var f=new Fixture();AddDeleteIndex(f,"active");
        await f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_table",10,new Dictionary<string,object?>{{"delete_no",DateTime.UtcNow}});
            await f.Observer.BeforeCommitAsync(new("offline","config_table",10,"1",new Dictionary<string,object?>(),true,f.Session.CurrentTransaction!));return true;
        });
        foreach(var(table,id)in new[]{("config_index_column",60L),("config_index",50L),("config_column",20L),("config_page",30L),("config_page_column",40L)})Assert.NotNull(f.Get(table,id)["delete_no"]);
        var childDelete=f.Provider.Commands.FindIndex(sql=>sql.StartsWith("UPDATE `config_index_column`",StringComparison.Ordinal));
        var indexDelete=f.Provider.Commands.FindIndex(sql=>sql.StartsWith("UPDATE `config_index`",StringComparison.Ordinal));
        var referenceRead=f.Provider.Commands.FindIndex(sql=>sql.Contains("FROM `config_index_column`",StringComparison.Ordinal)&&sql.Contains("`config_column_id`=",StringComparison.Ordinal));
        var columnDelete=f.Provider.Commands.FindIndex(sql=>sql.StartsWith("UPDATE `config_column`",StringComparison.Ordinal));
        Assert.True(childDelete>=0&&childDelete<indexDelete&&indexDelete<referenceRead&&referenceRead<columnDelete);
        Assert.All(f.Provider.Reads.Where(read=>read.Sql.Contains("FROM `config_index",StringComparison.Ordinal)||read.Sql.Contains("FROM `config_column`",StringComparison.Ordinal)),read=>Assert.EndsWith(" FOR UPDATE",read.Sql));
    }

    /// <summary>table上下文不是删除引用的特权，残存其它索引或悬空child须连前面已清理的自有索引一起回滚。</summary>
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task IndexDeleteParity_table_with_remaining_external_or_orphan_child_rolls_back(bool orphan)
    {
        using var f=new Fixture();AddDeleteIndex(f,"active");
        if(!orphan)f.Add("config_index",Row(("id",51L),("yz_project_id",1L),("config_table_id",11L),("is_enabled",1)));
        f.Add("config_index_column",Row(("id",61L),("yz_project_id",1L),("config_index_id",51L),("config_column_id",20L)));
        var before=f.Snapshot();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_table",10,new Dictionary<string,object?>{{"delete_no",DateTime.UtcNow}});
            await f.Observer.BeforeCommitAsync(new("offline","config_table",10,"1",new Dictionary<string,object?>(),true,f.Session.CurrentTransaction!));return true;
        }));
        Assert.Equal(before,f.Snapshot());Assert.Equal(1,f.Provider.Rollbacks);
        Assert.Contains(f.Provider.Commands,sql=>sql.StartsWith("UPDATE `config_index_column`",StringComparison.Ordinal));
        Assert.DoesNotContain(f.Provider.Commands,sql=>sql.StartsWith("UPDATE `config_column`",StringComparison.Ordinal));
    }

    /// <summary>全部直接从属都须证明本项目归属，不能用查询过滤隐藏foreign行后提交悬空活动引用。</summary>
    [Theory]
    [InlineData("index")][InlineData("column")][InlineData("child-other-column")]
    public async Task IndexDeleteParity_table_rejects_foreign_direct_dependents_without_partial_write(string kind)
    {
        using var f=new Fixture();AddDeleteIndex(f,"active");
        if(kind=="index")f.Get("config_index",50)["yz_project_id"]=2L;
        else if(kind=="column")f.Get("config_column",20)["yz_project_id"]=2L;
        else
        {
            f.Get("config_index_column",60)["yz_project_id"]=2L;
            f.Get("config_index_column",60)["config_column_id"]=999L;
        }
        var before=f.Snapshot();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Session.InTransactionAsync(async()=>
        {
            await f.Store.UpdateAsync("config_table",10,new Dictionary<string,object?>{{"delete_no",DateTime.UtcNow}});
            await f.Observer.BeforeCommitAsync(new("offline","config_table",10,"1",new Dictionary<string,object?>(),true,f.Session.CurrentTransaction!));return true;
        }));
        Assert.Equal(before,f.Snapshot());Assert.Equal(1,f.Provider.Rollbacks);
        var table=kind=="index"?"config_index":kind=="column"?"config_column":"config_index_column";
        var reads=f.Provider.Reads.Where(read=>read.Sql.Contains("FROM `"+table+"`",StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(reads);Assert.All(reads,read=>{Assert.DoesNotContain("`yz_project_id`=",read.Sql);Assert.EndsWith(" FOR UPDATE",read.Sql);});
        Assert.DoesNotContain(f.Provider.Commands,sql=>sql.StartsWith("UPDATE `"+table+"`",StringComparison.Ordinal));
    }

    /// <summary>所有入口必须使用实际写事务；另一个Session的事务不能借观察器完成删除联动。</summary>
    [Fact]
    public async Task IndexDeleteParity_rejects_a_transaction_from_another_session_before_reading_references()
    {
        using var f=new Fixture();using var other=new Fixture();
        await other.Session.InTransactionAsync(async()=>
        {
            await f.Session.InTransactionAsync(async()=>
            {
                await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Observer.BeforeCommitAsync(new("offline","config_column",20,"1",new Dictionary<string,object?>(),true,other.Session.CurrentTransaction!)));return true;
            });return true;
        });
        Assert.DoesNotContain(f.Provider.Commands,sql=>sql.Contains("config_index_column",StringComparison.Ordinal));
    }

    /// <summary>仅建立离线参数化仓储的数据输入，不伪造观察器执行后的结果。</summary>
    private static void AddDeleteIndex(Fixture f,string state)
    {
        if(state!="missing-index")f.Add("config_index",Row(("id",50L),("yz_project_id",1L),("config_table_id",10L),("is_enabled",state=="disabled"?0:1),("delete_no",state=="deleted-index"?DateTime.UtcNow:null)));
        f.Add("config_index_column",Row(("id",60L),("yz_project_id",1L),("config_index_id",50L),("config_column_id",20L)));
    }

    /// <summary>原工作台保存两段关系的列后，非冗余查询和冗余回填使用同一个已登记目标。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Join_workbench_uses_the_persisted_business_targets_through_two_levels(bool redundant, bool legacyForeign = false)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = redundant ? 1 : 0;
        f.Get("config_page", 30)["is_export"] = 1;
        AddColumn(21, 10, "id", "int64", required: true);
        AddColumn(22, 10, "yz_project_id", "int64");
        var foreign = AddColumn(23, 10, "buyer_id", "int64");
        if (!legacyForeign) foreign["link_config_table_id"] = 11L;
        var buyerTable = legacyForeign ? "buyer" : "client_records";
        AddDictionary(11, 31, buyerTable, redundant: false);
        AddDictionary(12, 32, "regional_dictionary", redundant: true);
        AddColumn(26, 11, "region_id", "int64")["link_config_page_id"] = 32L;
        var name = AddColumn(27, 11, "region_name", "string");
        name["is_join_column"] = 1;
        name["column_full_name"] = "region.name";
        AddColumn(28, 12, "name", "string");

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var candidates = await workbench.JoinColumnCandidatesAsync(JsonSerializer.SerializeToElement(new { configTableId = "10" }));
        var buyer = Assert.Single(candidates.Groups, group => group.SourceColumnId == "23");
        Assert.Equal("11", buyer.TargetTableId);
        var region = Assert.Single(buyer.Fields, field => field.TargetColumnId == "26");
        Assert.Equal("regional_dictionary", region.JoinTable);
        Assert.Contains(buyer.Fields, field => field.ColumnFullName == "buyer.region_name");

        await workbench.SaveJoinColumnsAsync(JsonSerializer.SerializeToElement(new
        {
            configTableId = "10",
            selections = new[]
            {
                new { sourceColumnId = "23", targetColumnId = "26" },
                new { sourceColumnId = "23", targetColumnId = "27" }
            }
        }));
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var catalog = await metadata.LoadProjectAsync("1");
        var key = Assert.Single(catalog.ConfigColumns, column => column.ConfigTableId == "10" && column.ColumnName == "buyer_region_id");
        Assert.Equal("12", key.LinkConfigTableId);
        Assert.Equal("32", key.Extra.GetValueOrDefault("linkConfigPageId").ToString());
        var display = Assert.Single(catalog.ConfigColumns, column => column.ConfigTableId == "10" && column.ColumnName == "buyer_region_name");
        Assert.Equal("buyer.region_name", display.Extra["columnFullName"].ToString());
        Assert.Contains(catalog.ConfigPageColumns, field => field.ConfigPageId == "30" && field.ConfigColumnId == display.Id);

        if (redundant)
        {
            var maintenance = RelationMaintenanceCatalog.Compile(catalog);
            Assert.Contains("buyer_region_name", maintenance.MixedSourceColumns["actual_table"]);
            Assert.Contains(buyerTable, maintenance.MixedTargets);
            Assert.Contains("regional_dictionary", maintenance.MixedTargets);
        }
        else
        {
            if (legacyForeign)
                Assert.Equal(0L, SqlRowStore.Id(f.Get("config_column", 23), "link_config_table_id"));
            var query = NonRedundantReads.Compile(catalog, "10", ["buyer_region_id", "buyer_region_name"]);
            Assert.Equal("int64", query.OutputTypes["buyer_region_id"]);
            Assert.Equal("string", query.OutputTypes["buyer_region_name"]);
            query.RequireScalarLabelOrigin("buyer_region_name");
        }

        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry,
                new PlatformSecurityCurrentResources(f.Store, metadata), new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var fields = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var before = f.Snapshot();
        // 即使只读取字典的名称，来源、字典和经过的中间表仍需使用真实的非空主键。
        foreach (var primaryKey in new[] { 120L, 110L, 21L })
        {
            var webError = await Assert.ThrowsAsync<BusinessRuleException>(() => MakePrimaryKeyNullable(primaryKey));
            Assert.Contains("联接字段", webError.Message);
            Assert.Equal(before, f.Snapshot());
            var id = primaryKey.ToString(CultureInfo.InvariantCulture);
            var mcpError = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                fields.UpdateAsync(id, JsonSerializer.SerializeToElement(new { isDbNotNull = 0 }), null, default));
            Assert.Contains("联接字段", mcpError.Message);
            Assert.Equal(before, f.Snapshot());
            Assert.Contains(ConfigurationReferenceRules.Build(catalog, id).Controls,
                reference => reference.ColumnId == display.Id && reference.ReferencePath == "columnFullName");
        }
        // 字典普通显示列的兼容约束调整仍可保存。
        await fields.UpdateAsync("28", JsonSerializer.SerializeToElement(new { isDbNotNull = 1 }), null, default);
        Assert.Equal(1L, SqlRowStore.Id(f.Get("config_column", 28L), "is_db_not_null"));
        catalog = await metadata.LoadProjectAsync("1");

        var output = Directory.CreateTempSubdirectory("metarill-join-catalog-");
        try
        {
            var generated = new CSharpGenerator().Generate(catalog, output.FullName, "Example.JoinCatalog");
            Assert.Contains("Services/ActualTableService.g.cs", generated.GeneratedFiles);
            Assert.DoesNotContain(generated.Warnings, warning => warning.Contains("buyer_region_", StringComparison.Ordinal));
            var service = File.ReadAllText(Path.Combine(output.FullName, "Services", "ActualTableService.g.cs"));
            Assert.Contains("BuyerRegionName", service);
            if (!redundant)
            {
                Assert.Contains("ReadPlan30", service);
                Assert.Contains("Detail30Async", service);
                Assert.Contains("ExportReadPlan30", service);
                Assert.Matches("ExportReadPlan30[^;]+buyer_region_name", service);
            }
        }
        finally
        {
            var temporaryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (Path.GetDirectoryName(output.FullName) == temporaryRoot && output.LinkTarget is null)
                output.Delete(recursive: true);
        }

        Task<bool> MakePrimaryKeyNullable(long id) => f.Session.InTransactionAsync(async () =>
        {
            var actor = f.Authorization.RequireAdministrator();
            var table = f.Registry.Platform.ConfigTables.Single(item => item.TableName == "config_column");
            var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == table.Id);
            var transaction = f.Session.CurrentTransaction!;
            await guard.BeforeMutationAsync(new(page.Id, table.TableName, RecordMutationOperation.Update, actor, transaction));
            var original = (await f.Store.ReadForUpdateAsync(table.TableName, Row(("id", id)))).Single();
            var patch = Row(("is_db_not_null", 0));
            var current = new Dictionary<string, object?>(original) { ["is_db_not_null"] = 0 };
            await guard.BeforeWriteAsync(new(page.Id, table.TableName, RecordMutationOperation.Update, id, actor,
                original, current, patch.Keys.ToHashSet(StringComparer.Ordinal), transaction));
            Assert.Equal(1, await f.Store.UpdateAsync(table.TableName, id, patch));
            return true;
        });

        Dictionary<string, object?> AddColumn(long id, long table, string name, string type, bool required = false)
        {
            var column = Row(("id", id), ("config_table_id", table), ("yz_project_id", 1L), ("name", name),
                ("column_name", name), ("logical_type", type), ("column_type", type == "string" ? "nvarchar" : "bigint"),
                ("is_db_not_null", required ? 1 : 0), ("control_kind", "Text"));
            f.Add("config_column", column);
            return column;
        }

        void AddDictionary(long id, long page, string table, bool redundant)
        {
            f.Add("config_table", Row(("id", id), ("yz_project_id", 1L), ("name", table), ("table_name", table),
                ("is_rongyu", redundant ? 1 : 0), ("yz_admin_type_id", 90L)));
            f.Add("config_page", Row(("id", page), ("config_table_id", id), ("yz_project_id", 1L), ("yz_admin_type_id", 90L)));
            AddColumn(id * 10, id, "id", "int64", required: true);
            AddColumn(id * 10 + 1, id, "yz_project_id", "int64");
        }
    }

    /// <summary>执行原候选和保存入口，证明确切物理类型、只读页面映射、生成回填目录及过期选择整批拒绝。</summary>
    [Theory]
    [InlineData(1,false)]
    [InlineData(1,true)]
    [InlineData(0,false)]
    [InlineData(0,true)]
    [InlineData(0,false,true)]
    [InlineData(1,false,true)]
    [InlineData(0,false,true,true)]
    [InlineData(1,false,true,true)]
    [InlineData(0,false,false,false,true)]
    [InlineData(1,false,true,true,true)]
    [InlineData(0,false,false,false,false,true)]
    [InlineData(1,false,false,false,false,true)]
    [InlineData(1,true,false,false,false,true)]
    [InlineData(0,false,false,false,false,true,"int32")]
    [InlineData(1,false,false,false,false,true,"int32")]
    [InlineData(0,false,false,false,false,false,"string")]
    [InlineData(1,false,false,false,false,false,"string")]
    public async Task Join_workbench_saves_cascade_scalars_for_generation(int storage,bool staleTarget,
        bool dictionaryJoin=false,bool derivedTarget=false,bool legacyLayerCase=false,bool int32Leaf=false,string? scalarIdType=null)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = storage;
        f.Get("config_page", 30)["is_export"] = 1;
        AddField(21, 10, "id", "bigint", "int64");
        AddField(22, 10, "yz_project_id", "bigint", "int64");
        var control = AddField(23, 10, "depot_id", int32Leaf ? "int" : "bigint", int32Leaf ? "int32" : "int64");
        control["control_kind"] = "CascadeTree";
        control["control_detail"] = """
            {"sourceMode":"crossTable","levels":[{"table":"source_country","columnPrefix":"country"},
                {"table":"source_depot","columnPrefix":"depot","parentField":"country_id"}]}
            """;
        Publish(41,30,23);
        AddDictionary(11,31,"source_country");
        AddDictionary(12,32,"source_depot");
        AddField(125,12,"country_id","bigint","int64");
        Publish(325,32,125);
        var depotFieldId = scalarIdType == "int32" ? 125L : 124L;
        var depotField = scalarIdType switch { "int32" => "country_id", "string" => "external_id", _ => "rank_no" };
        var depotProjection = "depot_" + depotField;
        var depotType = scalarIdType ?? "int32";
        if (scalarIdType is not null)
        {
            var terminal = f.Get("config_column", depotFieldId);
            terminal["name"] = "业务编号";
            terminal["column_name"] = depotField;
            terminal["logical_type"] = depotType;
            terminal["column_type"] = depotType == "string" ? "nvarchar" : "int";
        }
        if (int32Leaf)
        {
            // 真实 INT 选值绑定字典的非空唯一业务键，实体主键仍为 BIGINT。
            var detail = System.Text.Json.Nodes.JsonNode.Parse((string)control["control_detail"]!)!;
            detail["levels"]![1]!["idField"] = "business_key";
            control["control_detail"] = detail.ToJsonString();
            AddField(136, 12, "business_key", "int", "int32")["is_db_not_null"] = 1;
            f.Add("config_index", Row(("id", 401L), ("config_table_id", 12L), ("yz_project_id", 1L),
                ("index_name", "uk_depot_business_key"), ("is_unique", 1), ("is_enabled", 1)));
            f.Add("config_index_column", Row(("id", 402L), ("config_index_id", 401L), ("config_column_id", 136L),
                ("yz_project_id", 1L), ("sort_no", 1)));
        }
        if (scalarIdType == "int32")
        {
            // 字典的 INT 父列已由级联实际引用，继续按已发布的 INT 业务键约束来源范围。
            var detail = System.Text.Json.Nodes.JsonNode.Parse((string)control["control_detail"]!)!;
            detail["levels"]![0]!["idField"] = "country_key";
            control["control_detail"] = detail.ToJsonString();
            AddField(137, 11, "country_key", "int", "int32")["is_db_not_null"] = 1;
            f.Add("config_index", Row(("id", 403L), ("config_table_id", 11L), ("yz_project_id", 1L),
                ("index_name", "uk_country_key"), ("is_unique", 1), ("is_enabled", 1)));
            f.Add("config_index_column", Row(("id", 404L), ("config_index_id", 403L), ("config_column_id", 137L),
                ("yz_project_id", 1L), ("sort_no", 1)));
        }
        if(dictionaryJoin)
        {
            AddDictionary(13,33,"supplier");
            f.Get("config_table",13)["is_rongyu"]=0;
            if(derivedTarget)f.Get("config_table",11)["is_rongyu"]=0;
            Publish(334,33,134);
            var link=AddField(126,11,"supplier_id","bigint","int64");
            link["control_kind"]="List";
            link["link_config_table_id"]=13L;
            link["control_detail"]="""{"table":"supplier","pageId":"33","nameField":"rank_no"}""";
            var cache=AddField(127,11,"supplier_rank_no","int","int32");
            cache["is_join_column"]=1;
            cache["column_full_name"]="supplier.rank_no";
            Publish(317,31,127);
            f.Get("config_page_column",317)["is_in_grid"]=0;
            f.Get("config_page_column",317)["is_in_edit"]=0;
        }

        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var query=JsonSerializer.SerializeToElement(new {configTableId="10"});
        var candidates = await workbench.JoinColumnCandidatesAsync(query);
        if(dictionaryJoin)
        {
            var hidden=Assert.Single(candidates.Groups,group=>group.SourcePrefix=="country");
            Assert.DoesNotContain(hidden.Fields,field=>field.TargetColumnId=="127");
            f.Get("config_page_column",317)["is_in_grid"]=1;
            candidates=await workbench.JoinColumnCandidatesAsync(query);
        }
        var country = Assert.Single(candidates.Groups, group => group.SourcePrefix=="country");
        Assert.StartsWith(CrossTableStorageColumns.ReservedIdPrefix,country.SourceColumnId);
        Assert.Equal("11",country.TargetTableId);
        var depot = Assert.Single(candidates.Groups, group => group.SourceColumnId=="23");
        Assert.Equal("12",depot.TargetTableId);
        var depotTargetId = depotFieldId.ToString(CultureInfo.InvariantCulture);
        Assert.Contains(depot.Fields, field => field.TargetColumnId == depotTargetId && field.ColumnFullName == "depot." + depotField);
        var countryTargetId=dictionaryJoin?"127":"114";
        var countryField=dictionaryJoin?"supplier_rank_no":"rank_no";
        var countryProjection="country_"+countryField;
        Assert.Contains(country.Fields,field=>field.TargetColumnId==countryTargetId&&field.ColumnFullName=="country."+countryField);
        var request = JsonSerializer.SerializeToElement(new {configTableId="10",selections=new[]
        {
            new {sourceColumnId=country.SourceColumnId,targetColumnId=countryTargetId},
            new {sourceColumnId=depot.SourceColumnId,targetColumnId=depotTargetId}
        }});
        if (staleTarget)
        {
            f.Get("config_column",depotFieldId)["delete_no"]=DateTime.UtcNow;
            var before = f.Snapshot();
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SaveJoinColumnsAsync(request));
            Assert.Contains("候选已变化",error.Message);
            Assert.DoesNotContain(f.Provider.Commands, sql => sql.StartsWith("INSERT INTO `config_page_column` ",StringComparison.Ordinal));
            Assert.Equal(before,f.Snapshot());
            return;
        }

        var saved = JsonSerializer.SerializeToElement(await workbench.SaveJoinColumnsAsync(request));
        Assert.Equal(2,saved.GetProperty("createdCount").GetInt32());
        var metadata = new MetadataRepository(f.Store,f.Registry);
        var published = await metadata.LoadProjectAsync("1");
        if (legacyLayerCase)
        {
            // 模拟已有项目的旧路径。引用检查和生成都须使用相同的物理层位，同时保留配置原文。
            foreach (var (prefix, fieldName) in new[] { ("country", countryField), ("depot", depotField) })
            {
                var projection = Assert.Single(published.ConfigColumns, field =>
                    field.ConfigTableId == "10" && field.ColumnName == prefix + "_" + fieldName);
                f.Get("config_column", long.Parse(projection.Id, CultureInfo.InvariantCulture))["column_full_name"] = ProjectionPath(prefix, fieldName);
            }
            published = await metadata.LoadProjectAsync("1");
        }
        var owner = published.ConfigTables.Single(table=>table.Id=="10");
        foreach (var projection in published.ConfigColumns.Where(field => field.ConfigTableId == owner.Id &&
                     (field.ColumnName == countryProjection || field.ColumnName == depotProjection)))
            NonRedundantReads.RequireJoinProjection(published,owner,projection);
        var guard = new ConfigurationMutationGuard(f.Store,f.Registry,f.Authorization,
            new(f.Store,f.Registry,f.Authorization,new(f.Store,f.Registry,new PlatformSecurityCurrentResources(f.Store,metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var fields = new McpColumnMutationBusiness(f.Store,f.Authorization,[guard],[f.Observer]);
        if (scalarIdType is not null)
        {
            var projection = Assert.Single(published.ConfigColumns, column =>
                column.ConfigTableId == owner.Id && column.ColumnName == depotProjection);
            await fields.UpdateAsync(projection.Id, JsonSerializer.SerializeToElement(new { name = "已重存的编号" }), null, default);
            var savedId = MetadataWorkbenchRules.ParseId(projection.Id);
            Assert.Equal(depotType, SqlRowStore.Text(f.Get("config_column", savedId), "logical_type"));
            var beforeWrongType = f.Snapshot();
            var wrongType = await Assert.ThrowsAsync<BusinessRuleException>(() => fields.UpdateAsync(projection.Id,
                JsonSerializer.SerializeToElement(new { columnType = "bigint" }), null, default));
            Assert.Contains("实际字典字段", wrongType.Message);
            Assert.Equal(beforeWrongType, f.Snapshot());
        }
        if (int32Leaf && scalarIdType is null)
        {
            // 末级以 INT 业务键选值时，字典实体主键仍参与发布计划。
            Assert.Contains(ConfigurationReferenceRules.Build(published, "121").Controls, item =>
                item.ColumnName == depotProjection && item.ReferencePath == "columnFullName");
            var beforeNullable = f.Snapshot();
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fields.UpdateAsync("121",
                JsonSerializer.SerializeToElement(new { isDbNotNull = 0 }), null, default));
            Assert.Contains("联接字段", error.Message);
            Assert.Equal(beforeNullable, f.Snapshot());
        }
        var beforeTypeChange = f.Snapshot();
        var mcpRejected = await Assert.ThrowsAsync<BusinessRuleException>(() => fields.UpdateAsync(countryTargetId,
            JsonSerializer.SerializeToElement(new {columnType="bigint"}),null,default));
        Assert.Contains(dictionaryJoin?"source_country."+countryField:countryProjection,mcpRejected.Message);
        Assert.Equal(beforeTypeChange,f.Snapshot());

        var webRejected = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            UpdateDictionaryField(Row(("logical_type","int64"),("column_type","bigint"))));
        Assert.Contains(scalarIdType == "int32" ? depotField : depotProjection, webRejected.Message);
        Assert.Equal(beforeTypeChange,f.Snapshot());

        if (!dictionaryJoin && !legacyLayerCase && !int32Leaf && scalarIdType is null)
        {
            // 只切换标志也会改变字典字段的读取方式，保护正常可生成的现有联接。
            var webFlagRejected = await Assert.ThrowsAsync<BusinessRuleException>(() => UpdateDictionaryField(Row(("is_join_column", 1))));
            Assert.Contains(depotProjection, webFlagRejected.Message);
            Assert.Equal(beforeTypeChange, f.Snapshot());
            var mcpFlagRejected = await Assert.ThrowsAsync<BusinessRuleException>(() => fields.UpdateAsync(depotTargetId,
                JsonSerializer.SerializeToElement(new { isJoinColumn = 1 }), null, default));
            Assert.Contains(depotProjection, mcpFlagRejected.Message);
            Assert.Equal(beforeTypeChange, f.Snapshot());
        }

        Task<bool> UpdateDictionaryField(Dictionary<string, object?> patch) => f.Session.InTransactionAsync(async () =>
        {
            var actor = f.Authorization.RequireAdministrator();
            var configTable = f.Registry.Platform.ConfigTables.Single(table=>table.TableName=="config_column");
            var page = f.Registry.Platform.ConfigPages.First(item=>item.ConfigTableId==configTable.Id);
            await guard.BeforeMutationAsync(new(page.Id,"config_column",RecordMutationOperation.Update,actor,f.Session.CurrentTransaction!));
            var original = (await f.Store.ReadForUpdateAsync("config_column",Row(("id",depotFieldId)))).Single();
            var changed = new Dictionary<string,object?>(original);
            foreach (var (key,value) in patch) changed[key] = value;
            await guard.BeforeWriteAsync(new(page.Id,"config_column",RecordMutationOperation.Update,depotFieldId,actor,
                original,changed,patch.Keys.ToHashSet(StringComparer.Ordinal),f.Session.CurrentTransaction!));
            Assert.Equal(1,await f.Store.UpdateAsync("config_column",depotFieldId,patch));
            return true;
        });

        var pages = new McpPageConfigurationBusiness(f.Store,f.Authorization,f.Ids,[guard],[f.Observer]);
        await pages.UpdateAsync("31",JsonSerializer.SerializeToElement(new {whereSql="rank_no >= 0"}),default);
        Assert.Equal("rank_no >= 0",SqlRowStore.Text(f.Get("config_page",31L),"where_sql"));

        if (dictionaryJoin)
        {
            // 该投影既不是字典主名称也不是排序字段，仍由另一张表的级联联接引用。
            AddField(128, 11, "detail_note", "varchar", "string");
            Publish(318, 31, 128);
            var projection = Assert.Single(published.ConfigColumns, column =>
                column.ConfigTableId == owner.Id && column.ColumnName == countryProjection);
            f.Get("config_page_column", 317)["is_in_grid"] = 0;
            var hidden = await metadata.LoadProjectAsync("1");
            Assert.ThrowsAny<Exception>(() => NonRedundantReads.RequireJoinProjection(hidden, owner, projection));
            f.Get("config_page_column", 317)["is_in_grid"] = 1;

            var before = f.Snapshot();
            var editOnly = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 1 };
            var hide = new Dictionary<string, object?> { ["is_in_grid"] = 0, ["is_in_edit"] = 0 };
            var softDelete = new Dictionary<string, object?> { ["delete_no"] = BusinessCalendar.Now };
            var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteMapping(RecordMutationOperation.Update, hide));
            Assert.Contains(countryProjection, rejected.Message);
            rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => WriteMapping(RecordMutationOperation.Delete, softDelete));
            Assert.Contains(countryProjection, rejected.Message);
            var snapshot = await workbench.PageFieldsAsync("31");
            var batch = JsonSerializer.SerializeToElement(new[]
            {
                new { id = "318", isInGrid = 0, isInEdit = 0 },
                new { id = "317", isInGrid = 0, isInEdit = 0 }
            });
            rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => workbench.SavePageFieldsAsync(batch, snapshot.Revision));
            Assert.Contains(countryProjection, rejected.Message);
            Assert.Equal(before, f.Snapshot());
            await WriteMapping(RecordMutationOperation.Update, editOnly);
            snapshot = await workbench.PageFieldsAsync("31");
            await workbench.SavePageFieldsAsync(JsonSerializer.SerializeToElement(new[]
            {
                new { id = "318", isInGrid = 0, isInEdit = 0 }
            }), snapshot.Revision);
            Assert.Equal(0L, SqlRowStore.Id(f.Get("config_page_column", 318), "is_in_grid"));
            NonRedundantReads.RequireJoinProjection(await metadata.LoadProjectAsync("1"), owner, projection);

            // 普通逐行保存和删除均从生成 Service 使用的同事务验证入口进入。
            Task<bool> WriteMapping(RecordMutationOperation mode, Dictionary<string, object?> patch) =>
                f.Session.InTransactionAsync(async () =>
                {
                    var actor = f.Authorization.RequireAdministrator();
                    var definition = f.Registry.Platform.ConfigTables.Single(table => table.TableName == "config_page_column");
                    var configPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == definition.Id);
                    await guard.BeforeMutationAsync(new(configPage.Id, definition.TableName, mode, actor, f.Session.CurrentTransaction!));
                    var original = (await f.Store.ReadForUpdateAsync("config_page_column", Row(("id", 317L)))).Single();
                    var changed = new Dictionary<string, object?>(original);
                    foreach (var (key, value) in patch) changed[key] = value;
                    await guard.BeforeWriteAsync(new(configPage.Id, definition.TableName, mode, 317L, actor, original,
                        changed, patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                    Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 317L, patch));
                    return true;
                });
        }

        var catalog = await metadata.LoadProjectAsync("1");
        var physical = MetadataStoragePolicy.ForTable(catalog,catalog.ConfigTables.Single(table=>table.Id=="10"));
        if (int32Leaf)
            Assert.Equal("int32", Assert.Single(physical.PhysicalColumns, field => field.ColumnName == "depot_id").LogicalType);
        foreach (var (prefix, fieldName, type) in new[] { ("country", countryField, "int32"), ("depot", depotField, depotType) })
        {
            var projection = Assert.Single(catalog.ConfigColumns, field => field.ConfigTableId=="10"&&field.ColumnName==prefix+"_"+fieldName);
            Assert.Equal(ProjectionPath(prefix,fieldName),projection.Extra["columnFullName"].ToString());
            Assert.Equal(type,projection.LogicalType);
            Assert.Empty(projection.ControlKind);
            Assert.Equal(0,projection.IsDbNotNull);
            Assert.Equal(storage==1,physical.IsPhysical(projection));
            var mapping = Assert.Single(catalog.ConfigPageColumns, field => field.ConfigColumnId==projection.Id);
            Assert.Equal("30",mapping.ConfigPageId);
            Assert.Equal("1",mapping.Extra["isReadOnly"].ToString());
        }
        if (scalarIdType is not null)
        {
            var projection = Assert.Single(catalog.ConfigColumns, column => column.ConfigTableId == "10" && column.ColumnName == depotProjection);
            Assert.Empty(projection.LinkConfigTableId);
            Assert.Empty(projection.Extra.GetValueOrDefault("joinTable").ToString());
            Assert.DoesNotContain(physical.PhysicalColumns, column => column.ColumnName == depotProjection[..^3] + "_name");
        }
        var output = Directory.CreateTempSubdirectory("metarill-join-cascade-");
        try
        {
            var generated = new CSharpGenerator().Generate(catalog,output.FullName,"Example.JoinCascade");
            if(storage==1)
            {
                var maintenanceFile = Assert.Single(generated.GeneratedFiles,path=>path=="GeneratedRegistration.g.cs");
                var maintenance = await File.ReadAllTextAsync(Path.Combine(output.FullName,maintenanceFile));
                Assert.Contains("CompileWithDerivedCrossTables",maintenance);
                Assert.Contains(countryProjection,maintenance);
                Assert.Contains(depotProjection,maintenance);
                Assert.Contains("source_country",maintenance);
                Assert.Contains("source_depot",maintenance);
            }
            else
            {
                var serviceFile = Assert.Single(generated.GeneratedFiles,path=>path=="Services/ActualTableService.g.cs");
                var service = await File.ReadAllTextAsync(Path.Combine(output.FullName,serviceFile));
                Assert.Contains("ReadPlan30",service);
                Assert.Contains("ExportReadPlan30",service);
                Assert.Contains(countryProjection,service);
                Assert.Contains(depotProjection,service);
            }
        }
        finally
        {
            var temporaryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (Path.GetDirectoryName(output.FullName) == temporaryRoot && output.LinkTarget is null)
                output.Delete(recursive: true);
        }

        string ProjectionPath(string prefix, string field) => legacyLayerCase
            ? "\t " + prefix.ToUpperInvariant() + "_ID." + field.ToUpperInvariant() + " \r\n"
            : prefix + "." + field;

        Dictionary<string,object?> AddField(long id,long table,string name,string columnType,string logicalType)
        {
            var field = Row(("id",id),("config_table_id",table),("yz_project_id",1L),("name",name),
                ("column_name",name),("column_type",columnType),("logical_type",logicalType),("is_db_not_null",name=="id"?1:0),
                ("control_kind",name=="rank_no"?"Text":""));
            f.Add("config_column",field);
            return field;
        }

        void Publish(long id,long page,long column) => f.Add("config_page_column",Row(("id",id),("yz_project_id",1L),
            ("config_page_id",page),("config_column_id",column),("is_in_grid",1),("is_in_edit",1)));

        void AddDictionary(long table,long page,string tableName)
        {
            f.Add("config_table",Row(("id",table),("yz_project_id",1L),("name",tableName),("table_name",tableName),
                ("is_rongyu",1),("yz_admin_type_id",90L)));
            f.Add("config_page",Row(("id",page),("config_table_id",table),("yz_project_id",1L),("yz_admin_type_id",90L)));
            AddField(table*10+1,table,"id","bigint","int64");
            AddField(table*10+2,table,"yz_project_id","bigint","int64");
            AddField(table*10+3,table,"name","nvarchar","string");
            AddField(table*10+4,table,"rank_no","int","int32");
            Publish(page*10+3,page,table*10+3);
        }
    }

    /// <summary>自动页面映射少写一行时，联接工作台整批回滚，原候选仍可提交。</summary>
    [Fact]
    public async Task Join_workbench_rolls_back_when_a_page_mapping_insert_affects_no_rows()
    {
        using var f = new Fixture();
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", "client_records"),
            ("name", "客户"), ("yz_admin_type_id", 90L)));
        f.Add("config_column", Row(("id", 21L), ("config_table_id", 10L), ("yz_project_id", 1L),
            ("name", "客户"), ("column_name", "buyer_id"), ("column_type", "bigint"), ("logical_type", "int64"),
            ("link_config_table_id", 11L)));
        foreach (var (id, name) in new[] { (31L, "notes"), (32L, "alias_text") })
            f.Add("config_column", Row(("id", id), ("config_table_id", 11L), ("yz_project_id", 1L),
                ("name", name), ("column_name", name), ("column_type", "nvarchar"), ("logical_type", "string")));
        var workbench = new MetadataWorkbenchBusiness(f.Store, f.Authorization, f.Registry, f.Ids, f.Observer);
        var scope = JsonSerializer.SerializeToElement(new { configTableId = "10" });
        var requested = JsonSerializer.SerializeToElement(new
        {
            configTableId = "10",
            selections = new[]
            {
                new { sourceColumnId = "21", targetColumnId = "31" },
                new { sourceColumnId = "21", targetColumnId = "32" }
            }
        });
        var before = f.Snapshot();
        var mappingWrites = 0;
        f.Provider.SkipWrite = (sql, _) =>
            sql.StartsWith("INSERT INTO `config_page_column` ", StringComparison.Ordinal) && ++mappingWrites == 2;

        var error = await Assert.ThrowsAsync<RecordWriteRejectedException>(() => workbench.SaveJoinColumnsAsync(requested));
        Assert.Equal(RecordMutationOperation.Create, error.Operation);
        Assert.Equal(2, mappingWrites);
        Assert.Equal(before, f.Snapshot());
        Assert.Equal(2, Assert.Single((await workbench.JoinColumnCandidatesAsync(scope)).Groups).Fields.Count);

        f.Provider.SkipWrite = null;
        var saved = JsonSerializer.SerializeToElement(await workbench.SaveJoinColumnsAsync(requested));
        Assert.Equal(2, saved.GetProperty("createdCount").GetInt32());
        var fields = f.Provider.Rows["config_page_column"];
        foreach (var column in saved.GetProperty("createdColumns").EnumerateArray())
        {
            var id = long.Parse(column.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
            var mapping = Assert.Single(fields, row => SqlRowStore.Id(row, "config_column_id") == id);
            Assert.Equal(30L, SqlRowStore.Id(mapping, "config_page_id"));
            Assert.Equal(1, mapping["is_read_only"]);
        }
        Assert.Empty(Assert.Single((await workbench.JoinColumnCandidatesAsync(scope)).Groups).Fields);
    }

    /// <summary>改动多级联接中的外键或末端字段时，原 Web 和 MCP 的字段事务保护已配置引用。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Join_dependencies_block_renaming_or_deleting_a_referenced_column(bool mcp, bool intermediate)
    {
        using var f = new Fixture();
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", "client_records")));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "regions")));
        f.Add("config_page", Row(("id", 32L), ("yz_project_id", 1L), ("config_table_id", 12L)));
        AddField(21, 10, "buyer_id", "int64")["link_config_table_id"] = 11L;
        AddField(22, 11, "location_id", "int64")["link_config_page_id"] = 32L;
        AddField(23, 12, "title", "string");
        var joined = AddField(24, 10, "buyer_location_title", "string");
        joined["is_join_column"] = 1;
        joined["column_full_name"] = "buyer.location.title";
        var other = AddField(25, 10, "title", "string");
        var targetId = intermediate ? 22L : 23L;
        var referenced = intermediate ? "location_id" : "title";
        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)), new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var fields = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var actor = f.Authorization.RequireAdministrator();
        var configPage = f.Registry.Platform.ConfigPages.First(page => page.ConfigTableId == "6217714881724416").Id;

        await Write(SqlRowStore.Id(other), deleting: false, "other_title");
        var before = f.Snapshot();
        foreach (var deleting in new[] { false, true })
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Write(targetId, deleting, "changed_column"));
            Assert.Contains("buyer_location_title", error.Message);
            Assert.Contains(referenced, error.Message);
            Assert.Equal(before, f.Snapshot());
        }
        await Write(24, deleting: true, null);
        await Write(targetId, deleting: false, "changed_column");
        Assert.Equal("changed_column", SqlRowStore.Text(f.Get("config_column", targetId), "column_name"));

        Dictionary<string, object?> AddField(long id, long table, string name, string type)
        {
            var row = Row(("id", id), ("yz_project_id", 1L), ("config_table_id", table), ("column_name", name), ("name", name),
                ("control_kind", "Text"), ("is_join_column", 0), ("is_virtual_column", 0),
                ("column_type", type == "int64" ? "bigint" : "nvarchar"), ("logical_type", type));
            f.Add("config_column", row);
            return row;
        }

        Task Write(long id, bool deleting, string? name)
        {
            var key = id.ToString(CultureInfo.InvariantCulture);
            if (mcp)
                return deleting ? fields.DeleteAsync(key, default)
                    : fields.UpdateAsync(key, JsonSerializer.SerializeToElement(new { columnName = name }), null, default);
            return f.Session.InTransactionAsync(async () =>
            {
                var operation = deleting ? RecordMutationOperation.Delete : RecordMutationOperation.Update;
                var patch = deleting ? Row(("delete_no", DateTime.UtcNow)) : Row(("column_name", name));
                var original = f.Get("config_column", id);
                var current = new Dictionary<string, object?>(original);
                foreach (var (field, value) in patch) current[field] = value;
                await guard.BeforeMutationAsync(new(configPage, "config_column", operation, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(configPage, "config_column", operation, id, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", id, patch));
                await f.Observer.BeforeCommitAsync(new(configPage, "config_column", id, actor.ProjectId, patch,
                    deleting, f.Session.CurrentTransaction!));
                return true;
            });
        }
    }

    /// <summary>整表和独立页的删除事务只拒绝仍会存在的实际联接与普通外键引用。</summary>
    [Theory]
    [InlineData("middle_table")]
    [InlineData("terminal_table")]
    [InlineData("web_page")]
    [InlineData("mcp_page")]
    public async Task Join_dependencies_protect_the_actual_table_or_page_from_deletion(string entry)
    {
        using var f = new Fixture();
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", "client_records"), ("yz_admin_type_id", 90L)));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "regions"), ("yz_admin_type_id", 90L)));
        f.Add("config_page", Row(("id", 32L), ("yz_project_id", 1L), ("config_table_id", 12L), ("yz_admin_type_id", 90L)));
        f.Add("config_page", Row(("id", 33L), ("yz_project_id", 1L), ("config_table_id", 12L), ("yz_admin_type_id", 90L)));
        Field(21, 10, "buyer_id")["link_config_table_id"] = 11L;
        Field(22, 11, "location_id")["link_config_page_id"] = 32L;
        Field(23, 12, "title");
        var projection = Field(24, 10, "buyer_location_title");
        projection["is_join_column"] = 1;
        projection["column_full_name"] = "buyer.location.title";

        // 随目标表一起删除的同表关联，无须先单独解除。
        Field(25, 12, "parent_id")["link_config_table_id"] = 12L;
        var internalJoin = Field(26, 12, "parent_title");
        internalJoin["is_join_column"] = 1;
        internalJoin["column_full_name"] = "parent.title";

        var security = new SecurityRealmMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, new MetadataRepository(f.Store, f.Registry)),
                new PlatformSecurityCurrentSessionPolicy(f.Store)));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization, security);
        var mcpPages = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var deletingTable = entry is "middle_table" or "terminal_table";
        var target = entry == "middle_table" ? 11L : deletingTable ? 12L : 32L;
        var table = deletingTable ? "config_table" : "config_page";
        await Delete("config_page", 33L);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Delete(table, target));
        Assert.Contains("buyer_location_title", error.Message);
        Assert.Equal(before, f.Snapshot());

        f.Get("config_column", 24)["delete_no"] = DateTime.UnixEpoch;
        var relation = target == 11L ? 21L : 22L;
        before = f.Snapshot();
        error = await Assert.ThrowsAsync<BusinessRuleException>(() => Delete(table, target));
        Assert.Contains(target == 11L ? "buyer_id" : "location_id", error.Message);
        Assert.Equal(before, f.Snapshot());

        f.Get("config_column", relation)[target == 11L ? "link_config_table_id" : "link_config_page_id"] = null;
        await Delete(table, target);
        Assert.IsType<DateTime>(f.Get(table, target)["delete_no"]);
        if (target == 12L) Assert.IsType<DateTime>(f.Get("config_column", 26)["delete_no"]);
        if (!deletingTable) Assert.Null(f.Get("config_table", 12).GetValueOrDefault("delete_no"));

        Dictionary<string, object?> Field(long id, long owner, string name)
        {
            var row = Row(("id", id), ("yz_project_id", 1L), ("config_table_id", owner), ("column_name", name),
                ("name", name), ("control_kind", "Text"), ("is_join_column", 0), ("is_virtual_column", 0));
            f.Add("config_column", row);
            return row;
        }

        Task Delete(string resource, long id)
        {
            if (entry == "mcp_page" && resource == "config_page")
                return mcpPages.DeleteAsync(id.ToString(CultureInfo.InvariantCulture), default);
            return f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var scope = f.Registry.Platform.ConfigTables.Single(item => item.TableName == resource).Id;
                var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == scope).Id;
                var original = f.Get(resource, id);
                var patch = Row(("delete_no", DateTime.UtcNow));
                const RecordMutationOperation operation = RecordMutationOperation.Delete;
                await guard.BeforeMutationAsync(new(page, resource, operation, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(page, resource, operation, id, actor, original, original,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync(resource, id, patch));
                await f.Observer.BeforeCommitAsync(new(page, resource, id, actor.ProjectId, patch, true, f.Session.CurrentTransaction!));
                return true;
            });
        }
    }

    /// <summary>只有保留既有联接字段及其类型的目标改绑才能提交。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rebinding_foreign_key_preserves_the_published_join_path(bool mcp, bool redundant)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = redundant ? 1 : 0;
        Field(101, 10, "id", "int64");
        Field(102, 10, "yz_project_id", "int64");
        var buyer = Field(103, 10, "buyer_id", "int64");
        buyer[mcp ? "link_config_table_id" : "join_table"] = mcp ? 11L : "client_old";
        var joined = Field(104, 10, "buyer_region_title", "string");
        joined["column_full_name"] = "buyer.region_title";
        joined["is_join_column"] = 1;

        Table(11, "client_old", 0);
        Table(12, "client_missing", 0);
        Table(13, "client_mismatched", 0);
        Table(14, "client_compatible", 0);
        Table(15, "region_names", 1);
        Table(16, "region_codes", 1);
        Field(153, 15, "title", "string");
        Field(163, 16, "title", "int64");
        foreach (var (table, region) in new (long Table, long Region)[] { (11, 15), (13, 16), (14, 15) })
        {
            Field(table * 10 + 3, table, "region_id", "int64")["link_config_table_id"] = region;
            var label = Field(table * 10 + 4, table, "region_title", "string");
            label["column_full_name"] = "region.title";
            label["is_join_column"] = 1;
        }
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var fields = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var before = f.Snapshot();
        foreach (var (id, target) in new (long, string)[] { (12, "client_missing"), (13, "client_mismatched") })
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Rebind(id, target));
            Assert.Contains("buyer_region_title", error.Message);
            Assert.Equal(before, f.Snapshot());
        }

        await Rebind(14L, "client_compatible");
        Assert.Equal(mcp ? "14" : "client_compatible", SqlRowStore.Text(f.Get("config_column", 103L), mcp ? "link_config_table_id" : "join_table"));
        var catalog = await metadata.LoadProjectAsync("1");
        if (redundant)
            Assert.Contains("client_compatible", RelationMaintenanceCatalog.Compile(catalog).MixedTargets);
        else
            Assert.Equal("string", NonRedundantReads.Compile(catalog, "10", ["buyer_region_title"]).OutputTypes["buyer_region_title"]);

        void Table(long id, string name, int storage)
        {
            f.Add("config_table", Row(("id", id), ("yz_project_id", 1L), ("table_name", name), ("is_rongyu", storage)));
            Field(id * 10 + 1, id, "id", "int64");
            Field(id * 10 + 2, id, "yz_project_id", "int64");
        }

        Dictionary<string, object?> Field(long id, long table, string name, string type)
        {
            var row = Row(("id", id), ("yz_project_id", 1L), ("config_table_id", table), ("column_name", name), ("name", name),
                ("control_kind", "Text"), ("is_join_column", 0), ("is_virtual_column", 0), ("is_db_not_null", name == "id" ? 1 : 0),
                ("column_type", type == "string" ? "nvarchar" : "bigint"), ("logical_type", type));
            f.Add("config_column", row);
            return row;
        }

        Task Rebind(long id, string target)
        {
            if (mcp) return fields.UpdateAsync("103", JsonSerializer.SerializeToElement(new { linkConfigTableId = id.ToString(CultureInfo.InvariantCulture) }),
                null, default);
            return f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416").Id;
                var original = f.Get("config_column", 103L);
                var patch = Row(("join_table", target));
                var current = new Dictionary<string, object?>(original) { ["join_table"] = target };
                await guard.BeforeMutationAsync(new(page, "config_column", RecordMutationOperation.Update, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(page, "config_column", RecordMutationOperation.Update, 103L, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", 103L, patch));
                await f.Observer.BeforeCommitAsync(new(page, "config_column", 103L, actor.ProjectId, patch, false, f.Session.CurrentTransaction!));
                return true;
            });
        }
    }

    /// <summary>类型修改复核间接联接的实际输入与输出，兼容的字段长度修改仍可提交。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Retyping_a_field_preserves_the_published_join_path(bool mcp, bool redundant)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = redundant ? 1 : 0;
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", "client"), ("is_rongyu", 0)));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "region"), ("is_rongyu", 1)));
        foreach (var table in new[] { 10L, 11L, 12L })
        {
            Field(table * 10 + 1, table, "id", "int64");
            Field(table * 10 + 2, table, "yz_project_id", "int64");
        }
        Field(103, 10, "client_id", "int64")["link_config_table_id"] = 11L;
        Field(104, 10, "client_region_title", "string", "client.region_title");
        Field(105, 10, "title", "string");
        Field(113, 11, "region_key", "int64")["link_config_table_id"] = 12L;
        Field(114, 11, "region_title", "string", "region_key.title");
        Field(123, 12, "title", "string")["column_length"] = "50";

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var fields = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        await RequireProjection();
        var before = f.Snapshot();
        foreach (var id in new[] { 123L, 104L })
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(id, "column_type", "bigint"));
            Assert.Contains("client_region_title", error.Message);
            Assert.Equal(before, f.Snapshot());
        }
        if (redundant)
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(113L, "column_type", "double"));
            Assert.Contains("client_region_title", error.Message);
            Assert.Equal(before, f.Snapshot());
        }

        await Change(123L, "column_length", "180");
        Assert.Equal("180", SqlRowStore.Text(f.Get("config_column", 123L), "column_length"));
        await Change(105L, "column_type", "bigint");
        Assert.Equal("int64", SqlRowStore.Text(f.Get("config_column", 105L), "logical_type"));
        await RequireProjection();

        Dictionary<string, object?> Field(long id, long table, string name, string type, string? path = null)
        {
            var row = Row(("id", id), ("yz_project_id", 1L), ("config_table_id", table), ("column_name", name), ("name", name),
                ("control_kind", "Text"), ("is_join_column", path is null ? 0 : 1), ("column_full_name", path),
                ("is_virtual_column", 0), ("is_db_not_null", name == "id" ? 1 : 0), ("logical_type", type),
                ("column_type", type == "string" ? "nvarchar" : "bigint"));
            f.Add("config_column", row);
            return row;
        }

        async Task RequireProjection()
        {
            var catalog = await metadata.LoadProjectAsync("1");
            NonRedundantReads.RequireJoinProjection(catalog, catalog.ConfigTables.Single(table => table.Id == "10"),
                catalog.ConfigColumns.Single(column => column.Id == "104"));
        }

        Task Change(long id, string key, string value)
        {
            if (mcp) return fields.UpdateAsync(id.ToString(CultureInfo.InvariantCulture),
                JsonSerializer.SerializeToElement(Row((key == "column_type" ? "columnType" : "columnLength", value))), null, default);
            return f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416").Id;
                var original = f.Get("config_column", id);
                var current = new Dictionary<string, object?>(original) { [key] = value };
                var patch = Row((key, value));
                if (key == "column_type")
                    current["logical_type"] = patch["logical_type"] = value == "double" ? "double" : "int64";
                await guard.BeforeMutationAsync(new(page, "config_column", RecordMutationOperation.Update, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(page, "config_column", RecordMutationOperation.Update, id, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", id, patch));
                await f.Observer.BeforeCommitAsync(new(page, "config_column", id, actor.ProjectId, patch, false, f.Session.CurrentTransaction!));
                return true;
            });
        }
    }

    /// <summary>字段编辑不能使已经可回填的联接 ID 辅助列失效。</summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, true, true)]
    [InlineData(false, false, true, false, true)]
    [InlineData(true, true, true, false, true)]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, false, true, false, true, true)]
    [InlineData(true, false, true, false, true, true)]
    [InlineData(true, true, false, false, true, true)]
    public async Task Joined_id_display_dependencies_survive_field_changes(bool mcp, bool derived, bool explicitCompanion,
        bool legacySourceDisplay = false, bool legacyPath = false, bool inferredForeignTarget = false)
    {
        using var f = new Fixture();
        f.Get("config_table", 10)["is_rongyu"] = 1;
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", "client"), ("is_rongyu", derived ? 0 : 1)));
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "region"), ("is_rongyu", 1)));
        foreach (var table in new[] { 10L, 11L, 12L })
        {
            Field(table * 10 + 1, table, "id", "int64");
            Field(table * 10 + 2, table, "yz_project_id", "int64");
        }
        var foreign = Field(103, 10, "client_id", "int64");
        if (!inferredForeignTarget) foreign["link_config_table_id"] = 11L;
        var joined = Field(104, 10, "client_region_id", "int64");
        joined["is_join_column"] = 1;
        joined["column_full_name"] = legacyPath ? "\t ClIeNt_ID.ReGiOn_ID \r\n" : "client.region_id";
        if (legacySourceDisplay)
        {
            joined["control_kind"] = "List";
            joined["control_detail"] = """{"nameField":"NAME"}""";
        }
        if (explicitCompanion) Field(105, 10, "client_region_name", "string");
        Field(106, 10, "region_caption", "string");
        var target = Field(113, 11, "region_id", "int64");
        target["link_config_table_id"] = 12L;
        target["control_kind"] = "List";
        target["control_detail"] = """{"tableId":"12","nameField":"caption"}""";
        var displayId = derived ? 123L : 114L;
        Field(displayId, derived ? 12L : 11L, derived ? "caption" : "region_caption", "string");

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var catalog = await metadata.LoadProjectAsync("1");
        if (inferredForeignTarget)
        {
            var owner = catalog.ConfigTables.Single(table => table.Id == "10");
            var projection = catalog.ConfigColumns.Single(column => column.Id == "104");
            NonRedundantReads.RequireJoinProjection(catalog, owner, projection);
            Assert.Contains("client_region_name", MetadataStoragePolicy.ForTable(catalog, owner).PhysicalColumns
                .Select(column => column.ColumnName));
            var plan = RelationMaintenanceCatalog.Compile(catalog);
            Assert.Contains("client", plan.MixedTargets);
            Assert.Contains("client_region_id", plan.MixedSourceColumns[owner.TableName]);

            // 本项目实时查询也可使用真实同名外键，显式全局字典仍须有自己的关联证明。
            owner.IsRongyu = 0;
            var livePlan = NonRedundantReads.Compile(catalog, owner.Id, [projection.ColumnName]);
            Assert.Equal("int64", livePlan.OutputTypes[projection.ColumnName]);
            owner.IsRongyu = 1;
            var targetTable = catalog.ConfigTables.Single(table => table.Id == "11");
            targetTable.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            Assert.Throws<NotSupportedException>(() => NonRedundantReads.RequireJoinProjection(catalog, owner, projection));
            targetTable.Extra.Remove("scopeKind");
        }
        var references = ConfigurationReferenceRules.Build(catalog, displayId.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(references.Controls, reference => reference.ColumnId == "104" && reference.ReferencePath == "columnFullName");
        Assert.DoesNotContain(ConfigurationReferenceRules.Build(catalog, "106").Controls, reference => reference.ColumnId == "104");
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var fields = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(displayId, "column_type", "bigint"));
        Assert.Contains("client_region_id", error.Message);
        Assert.Equal(before, f.Snapshot());
        if (!derived)
        {
            error = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(displayId, "delete_no", DateTime.UnixEpoch));
            Assert.Contains("client_region_id", error.Message);
            Assert.Equal(before, f.Snapshot());
        }
        if (explicitCompanion)
        {
            error = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(105, "column_type", "bigint"));
            Assert.Contains("client_region_id", error.Message);
            Assert.Equal(before, f.Snapshot());
            error = await Assert.ThrowsAsync<BusinessRuleException>(() => Change(105, "delete_no", DateTime.UnixEpoch));
            Assert.Contains("client_region_id", error.Message);
            Assert.Equal(before, f.Snapshot());
            Assert.Contains(ConfigurationReferenceRules.Build(catalog, "105").Controls,
                reference => reference.ColumnId == "104" && reference.ReferencePath == "columnFullName");
            await Change(105, "column_length", "140");
            Assert.Equal("140", SqlRowStore.Text(f.Get("config_column", 105), "column_length"));
        }
        await Change(displayId, "column_length", "160");
        Assert.Equal("160", SqlRowStore.Text(f.Get("config_column", displayId), "column_length"));
        await Change(106L, "column_type", "bigint");
        Assert.Equal("int64", SqlRowStore.Text(f.Get("config_column", 106L), "logical_type"));

        Dictionary<string, object?> Field(long id, long table, string name, string type)
        {
            var row = Row(("id", id), ("yz_project_id", 1L), ("config_table_id", table), ("column_name", name), ("name", name),
                ("control_kind", "Text"), ("is_join_column", 0), ("is_virtual_column", 0), ("is_db_not_null", name == "id" ? 1 : 0),
                ("logical_type", type), ("column_type", type == "string" ? "nvarchar" : "bigint"), ("column_length", type == "string" ? "60" : ""));
            f.Add("config_column", row);
            return row;
        }

        Task Change(long id, string key, object value)
        {
            var deleting = key == "delete_no";
            if (mcp) return deleting ? fields.DeleteAsync(id.ToString(CultureInfo.InvariantCulture), default) :
                fields.UpdateAsync(id.ToString(CultureInfo.InvariantCulture),
                    JsonSerializer.SerializeToElement(Row((key == "column_type" ? "columnType" : "columnLength", value))), null, default);
            return f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                var page = f.Registry.Platform.ConfigPages.First(item => item.ConfigTableId == "6217714881724416").Id;
                var original = f.Get("config_column", id);
                var patch = Row((key, value));
                if (key == "column_type") patch["logical_type"] = "int64";
                var current = deleting ? original : new Dictionary<string, object?>(original);
                if (!deleting) foreach (var (name, item) in patch) current[name] = item;
                var operation = deleting ? RecordMutationOperation.Delete : RecordMutationOperation.Update;
                await guard.BeforeMutationAsync(new(page, "config_column", operation, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(page, "config_column", operation, id, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_column", id, patch));
                await f.Observer.BeforeCommitAsync(new(page, "config_column", id, actor.ProjectId, patch, deleting, f.Session.CurrentTransaction!));
                return true;
            });
        }
    }

    /// <summary>带固定页面条件的名称和附属列参与原字段事务的兼容检查。</summary>
    [Theory]
    [InlineData("List", 0)]
    [InlineData("SelectPage", 1)]
    public async Task Scoped_join_uses_the_fixed_page_binding_during_configuration_save(string kind, int pageType)
    {
        using var f = new Fixture();
        AddScopedJoinDirectory(f, kind, pageType);

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var fields = new McpColumnMutationBusiness(f.Store, f.Authorization, [guard], [f.Observer]);
        var before = f.Snapshot();
        foreach (var (id, join) in new[] { ("113", "client_name"), ("114", "client_note") })
        {
            var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fields.UpdateAsync(id,
                JsonSerializer.SerializeToElement(new { columnType = "bigint" }), null, default));
            Assert.Contains(join, error.Message);
            Assert.Equal(before, f.Snapshot());
        }

        await fields.UpdateAsync("114", JsonSerializer.SerializeToElement(new { columnLength = "180" }), null, default);
        Assert.Equal("180", SqlRowStore.Text(f.Get("config_column", 114L), "column_length"));
        var catalog = await metadata.LoadProjectAsync("1");
        var binding = new RelationCacheDefinition("10", "103", "11", "113", "104", false) { ScopedSinglePageId = "31" };
        Assert.Contains("client_note", RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog, [], [binding])
            .MixedSourceColumns["actual_table"]);
    }

    /// <summary>来源页和目标页都须保留已有固定联接所需的行归属，兼容的条件修改仍可提交。</summary>
    [Theory]
    [InlineData(false, "List", 0)]
    [InlineData(true, "List", 0)]
    [InlineData(false, "SelectPage", 1)]
    [InlineData(true, "SelectPage", 1)]
    [InlineData(true, "List", 0, true)]
    public async Task Page_condition_changes_preserve_existing_scoped_joins(bool mcp, string kind, int pageType, bool implicitPage = false)
    {
        using var f = new Fixture();
        AddScopedJoinDirectory(f, kind, pageType);
        if (implicitPage)
        {
            var foreign = f.Get("config_column", 103);
            foreign.Remove("link_config_page_id");
            foreign["control_detail"] = JsonSerializer.Serialize(new { tableId = "11" });
        }
        const string project = "yz_project_id=@current_yz_project_id";
        const string store = "store_id=@current_store_id";
        const string target = project + " AND name <> '隐藏客户'";
        f.Get("config_page", 30)["where_sql"] = project;
        f.Get("config_page", 30)["exact_data_manage_match_field"] = null;

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var pages = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(31, target + " AND " + store));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());

        await Save(30, project + " AND " + store);
        await Save(31, target + " AND " + store);
        Assert.Equal(target + " AND " + store, f.Get("config_page", 31)["where_sql"]);
        before = f.Snapshot();
        error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(30, project));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());

        await Save(31, project + " AND name <> '停用客户' AND " + store);
        Assert.Equal(project + " AND name <> '停用客户' AND " + store, f.Get("config_page", 31)["where_sql"]);

        Task Save(long id, string condition)
        {
            if (mcp) return pages.UpdateAsync(id.ToString(CultureInfo.InvariantCulture),
                JsonSerializer.SerializeToElement(new { whereSql = condition }), default);
            return f.Session.InTransactionAsync(async () =>
            {
                var actor = f.Authorization.RequireAdministrator();
                const string page = "6191175925956608";
                var original = f.Get("config_page", id);
                var current = new Dictionary<string, object?>(original) { ["where_sql"] = condition };
                var patch = Row(("where_sql", condition));
                await guard.BeforeMutationAsync(new(page, "config_page", RecordMutationOperation.Update, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(page, "config_page", RecordMutationOperation.Update, id, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_page", id, patch));
                await f.Observer.BeforeCommitAsync(new(page, "config_page", id, actor.ProjectId, patch, false, f.Session.CurrentTransaction!));
                return true;
            });
        }
    }

    /// <summary>原只读总览开放写入后，与实际业务页须使用同一名称副本字典。</summary>
    [Theory]
    [InlineData(false, "is_update")]
    [InlineData(true, "is_update")]
    [InlineData(true, "is_save")]
    [InlineData(false, "import_method")]
    public async Task Page_write_actions_preserve_the_shared_global_name_dictionary(bool mcp, string field)
    {
        using var f = new Fixture();
        AddGlobalNameSummaryDirectory(f, usesSaveAlias: field == "is_save");
        var metadata = new MetadataRepository(f.Store, f.Registry);
        await RequireGlobalSummaryDictionary(metadata);

        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var pages = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        object value = field == "import_method" ? "OnlyNew" : 1;
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Save);
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());

        AddSelectionProjection(f, 81, 33, 103);
        f.Get("config_page_column", 81)["control_detail"] = """{"pageId":"32"}""";
        await Save();
        Assert.Equal(value.ToString(), SqlRowStore.Text(f.Get("config_page", 33), field));
        await RequireGlobalSummaryDictionary(metadata);

        Task Save() => mcp
            ? pages.UpdateAsync("33", JsonSerializer.SerializeToElement(new Dictionary<string, object>
                { [MetadataRegistry.Camel(field)] = value }), default)
            : f.Session.InTransactionAsync(async () =>
            {
                const string page = "6191175925956608";
                var actor = f.Authorization.RequireAdministrator();
                var original = f.Get("config_page", 33);
                var current = new Dictionary<string, object?>(original) { [field] = value };
                var patch = Row((field, value));
                await guard.BeforeMutationAsync(new(page, "config_page", RecordMutationOperation.Update, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(page, "config_page", RecordMutationOperation.Update, 33, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_page", 33, patch));
                await f.Observer.BeforeCommitAsync(new(page, "config_page", 33, actor.ProjectId, patch, false, f.Session.CurrentTransaction!));
                return true;
            });
    }

    /// <summary>只读页挂载原下拉会成为关系来源，继承的目标也须与已发布副本一致。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_list_mapping_preserves_the_global_name_dictionary_even_without_an_override(bool mcp)
    {
        using var f = new Fixture();
        AddGlobalNameSummaryDirectory(f);
        var metadata = new MetadataRepository(f.Store, f.Registry);
        await RequireGlobalSummaryDictionary(metadata);
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var mappings = new McpPageColumnConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);

        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(null));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());

        const string detail = """{"pageId":"32"}""";
        await Save(detail);
        var mapping = Assert.Single(f.Provider.Rows["config_page_column"], row =>
            SqlRowStore.Id(row, "config_page_id") == 33 && SqlRowStore.Id(row, "config_column_id") == 103);
        Assert.Equal(detail, SqlRowStore.Text(mapping, "control_detail"));
        await RequireGlobalSummaryDictionary(metadata);

        Task Save(string? controlDetail) => mcp
            ? mappings.CreateAsync("33", "103", "客户", JsonSerializer.SerializeToElement(controlDetail is null
                ? new Dictionary<string, string>() : new() { ["controlDetail"] = controlDetail }), default)
            : f.Session.InTransactionAsync(async () =>
            {
                const string page = "6218036784398336";
                const long id = 81L;
                var actor = f.Authorization.RequireAdministrator();
                var values = Row(("id", id), ("yz_project_id", 1L), ("config_page_id", 33L), ("config_column_id", 103L),
                    ("name", "客户"), ("is_in_grid", 1), ("is_in_edit", 1), ("control_detail", controlDetail));
                var submitted = values.Keys.Where(key => key != "control_detail" || controlDetail is not null).ToHashSet(StringComparer.Ordinal);
                // 原生成服务只将窄快照交给守卫，配置 ID 由写入合同单独携带。
                var scope = values.Where(pair => pair.Key is not ("id" or "name")).ToDictionary();
                await guard.BeforeMutationAsync(new(page, "config_page_column", RecordMutationOperation.Create, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(page, "config_page_column", RecordMutationOperation.Create, id, actor,
                    new Dictionary<string, object?>(), scope, submitted, f.Session.CurrentTransaction!));
                ConfigurationMaterializedValues.PageColumn(values, f.Get("config_column", 103));
                await f.Store.InsertAsync("config_page_column", values);
                await f.Observer.BeforeCommitAsync(f.Context("config_page_column", id, values, creating: true));
                return true;
            });
    }

    /// <summary>同一全局来源的业务页明确使用第二个字典，只读总览仅显示名称。</summary>
    private static void AddGlobalNameSummaryDirectory(Fixture f, bool usesSaveAlias = false)
    {
        AddScopedJoinDirectory(f, "List", 0);
        f.Get("config_table", 10)["scope_kind"] = "global";
        f.Get("config_table", 11)["scope_kind"] = "global";
        f.Provider.Rows["config_column"].Remove(f.Get("config_column", 105));
        const string project = "yz_project_id=@current_yz_project_id";
        f.Get("config_page", 30)["where_sql"] = project;
        f.Add("config_page", Row(("id", 32L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("yz_admin_type_id", 90L), ("where_sql", project + " AND name <> '停用客户'")));
        f.Add("config_page", Row(("id", 33L), ("yz_project_id", 1L), ("config_table_id", 10L),
            ("yz_admin_type_id", 90L), ("where_sql", project), ("is_new", 0), ("is_save", 0),
            ("is_update", usesSaveAlias ? null : (object)0), ("is_delete", 0), ("is_copy", 0), ("is_import", 0),
            ("import_method", "")));
        AddSelectionProjection(f, 77, 30, 103);
        f.Get("config_page_column", 77)["control_detail"] = """{"pageId":"32"}""";
        AddSelectionProjection(f, 78, 33, 104);
        AddSelectionProjection(f, 79, 31, 113);
        AddSelectionProjection(f, 80, 32, 113);
    }

    private static async Task RequireGlobalSummaryDictionary(MetadataRepository metadata)
    {
        var catalog = await metadata.LoadProjectAsync("1");
        var source = catalog.ConfigTables.Single(table => table.Id == "10");
        var cache = catalog.ConfigColumns.Single(column => column.Id == "104");
        Assert.True(NonRedundantReads.JoinRefreshUsesPage(catalog, source, cache, "32"));
    }

    /// <summary>新来源页保留已发布名称联接需要的行归属，从表建页只继承实际缺少的账号等值。</summary>
    [Theory]
    [InlineData(false, "List", 0)]
    [InlineData(true, "SelectPage", 1)]
    public async Task Scoped_join_preserves_source_ownership_when_creating_pages(bool mcp, string kind, int pageType)
    {
        using var f = new Fixture();
        AddScopedJoinDirectory(f, kind, pageType);
        const string project = "yz_project_id=@current_yz_project_id";
        const string account = "store_id=@current_store_id";
        const string original = project + " AND " + account + " AND name <> '来源页专用' AND id=@current_yz_manager_id";
        f.Add("config_column", Row(("id", 107L), ("config_table_id", 10L), ("yz_project_id", 1L),
            ("column_name", "name"), ("name", "名称"), ("logical_type", "string"), ("column_type", "nvarchar")));
        f.Get("config_page", 30)["where_sql"] = original;
        f.Get("config_page", 31)["where_sql"] = project + " AND " + account;
        var metadata = new MetadataRepository(f.Store, f.Registry);
        var catalog = await metadata.LoadProjectAsync("1");
        NonRedundantReads.RequireJoinProjection(catalog, catalog.ConfigTables.Single(table => table.Id == "10"),
            catalog.ConfigColumns.Single(column => column.Id == "104"));

        var pages = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [], [f.Observer]);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save(project + " AND store_id=5"));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());
        await Save(project + " AND " + account);

        var actions = Actions(f);
        var copied = await actions.CopyPageAsync("30");
        Assert.Equal(original, SqlRowStore.Text(f.Get("config_page", long.Parse(copied.PageId)), "where_sql"));
        var created = await actions.CreatePageAsync("10");
        var id = long.Parse(created.PageId);
        Assert.Equal(project + " AND " + account, SqlRowStore.Text(f.Get("config_page", id), "where_sql"));
        Assert.Contains(f.Provider.Rows["config_page_column"], row => SqlRowStore.Id(row, "config_page_id") == id);

        Task Save(string condition) => mcp
            ? pages.CreateAsync("10", null, null, JsonSerializer.SerializeToElement(new { name = "新页", whereSql = condition }), default)
            : f.Session.InTransactionAsync(async () =>
            {
                var row = Row(("id", 34L), ("name", "新页"), ("config_table_id", 10L), ("yz_project_id", 1L),
                    ("yz_admin_type_id", 90L), ("where_sql", condition));
                ConfigurationMaterializedValues.Page(row, f.Get("config_table", 10));
                await f.Store.InsertAsync("config_page", row);
                await f.Observer.BeforeCommitAsync(f.Context("config_page", 34L, row, creating: true));
                return true;
            });
    }

    /// <summary>删除页面须识别实际选中的默认下拉范围，未使用页或解除范围后仍可删除。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scoped_join_protects_the_implicit_dictionary_page_from_deletion(bool mcp)
    {
        using var f = new Fixture();
        AddScopedJoinDirectory(f, "List", 0);
        const string projectScope = "yz_project_id=@current_yz_project_id";
        var foreign = f.Get("config_column", 103);
        foreign.Remove("link_config_page_id");
        foreign["control_detail"] = JsonSerializer.Serialize(new { tableId = "11" });
        f.Get("config_page", 30)["where_sql"] = projectScope + " AND store_id=@current_store_id";
        f.Get("config_page", 31)["where_sql"] = projectScope + " AND store_id=@current_store_id";
        f.Add("config_page", Row(("id", 32L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("yz_admin_type_id", 90L), ("type", 0), ("where_sql", projectScope)));
        AddSelectionProjection(f, 72, 31, 113);

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var catalog = await metadata.LoadProjectAsync("1");
        NonRedundantReads.RequireJoinProjection(catalog, catalog.ConfigTables.Single(table => table.Id == "10"),
            catalog.ConfigColumns.Single(column => column.Id == "104"));

        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var pages = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Delete(31));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());

        await Delete(32);
        Assert.IsType<DateTime>(f.Get("config_page", 32)["delete_no"]);
        Assert.Null(f.Get("config_page", 31).GetValueOrDefault("delete_no"));
        await pages.UpdateAsync("31", JsonSerializer.SerializeToElement(new { whereSql = projectScope }), default);
        await Delete(31);
        Assert.IsType<DateTime>(f.Get("config_page", 31)["delete_no"]);
        Assert.IsType<DateTime>(f.Get("config_page_column", 72)["delete_no"]);

        Task Delete(long id) => mcp ? pages.DeleteAsync(id.ToString(CultureInfo.InvariantCulture), default)
            : DeleteFromOriginalPageAsync(f, guard, id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deleting_a_global_source_page_preserves_the_dictionary_of_surviving_name_views(bool mcp)
    {
        using var f = new Fixture();
        AddGlobalNameSummaryDirectory(f);
        // 表级字典依赖门店，当前实际字典没有此限制。保留总览并删除唯一实际入口会使回填继承错误范围。
        f.Get("config_page", 31)["where_sql"] = "yz_project_id=@current_yz_project_id AND store_id=@current_store_id";
        var metadata = new MetadataRepository(f.Store, f.Registry);
        await RequireGlobalSummaryDictionary(metadata);
        var afterRemoval = await metadata.LoadProjectAsync("1");
        afterRemoval.ConfigPages.RemoveAll(page => page.Id == "30");
        afterRemoval.ConfigPageColumns.RemoveAll(field => field.ConfigPageId == "30");
        var compileFailure = Record.Exception(() => NonRedundantReads.RequireJoinProjection(afterRemoval,
            afterRemoval.ConfigTables.Single(table => table.Id == "10"), afterRemoval.ConfigColumns.Single(column => column.Id == "104")));
        Assert.True(compileFailure is InvalidOperationException or NotSupportedException, compileFailure?.Message ?? "回填计划应当失效");

        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var pages = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(Delete);
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());

        var replacement = await Actions(f).CopyPageAsync("30");
        await Delete();
        Assert.IsType<DateTime>(f.Get("config_page", 30)["delete_no"]);
        Assert.IsType<DateTime>(f.Get("config_page_column", 77)["delete_no"]);
        Assert.Null(f.Get("config_page", long.Parse(replacement.PageId, CultureInfo.InvariantCulture)).GetValueOrDefault("delete_no"));
        await RequireGlobalSummaryDictionary(metadata);

        Task Delete() => mcp ? pages.DeleteAsync("30", default) : DeleteFromOriginalPageAsync(f, guard, 30L);
    }

    /// <summary>沿用原生成页删除的项目锁、写前校验和事务内软删联动。</summary>
    private static Task DeleteFromOriginalPageAsync(Fixture f, ConfigurationMutationGuard guard, long id) =>
        f.Session.InTransactionAsync(async () =>
        {
            const string page = "6191175925956608";
            const RecordMutationOperation operation = RecordMutationOperation.Delete;
            var actor = f.Authorization.RequireAdministrator();
            var original = f.Get("config_page", id);
            var patch = Row(("delete_no", DateTime.UtcNow));
            await guard.BeforeMutationAsync(new(page, "config_page", operation, actor, f.Session.CurrentTransaction!));
            await guard.BeforeWriteAsync(new(page, "config_page", operation, id, actor, original, original,
                patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
            Assert.Equal(1, await f.Store.UpdateAsync("config_page", id, patch));
            await f.Observer.BeforeCommitAsync(new(page, "config_page", id, actor.ProjectId, patch, true, f.Session.CurrentTransaction!));
            return true;
        });

    /// <summary>单页覆盖修改不能让已发布的表级名称副本出现彼此矛盾的候选页。</summary>
    [Theory]
    [InlineData(false, "List", 0)]
    [InlineData(true, "SelectPage", 1)]
    public async Task Page_field_override_preserves_shared_join_binding(bool mcp, string kind, int pageType)
    {
        using var f = new Fixture();
        AddScopedJoinDirectory(f, kind, pageType);
        f.Get("config_column", 103).Remove("link_config_page_id");
        const string project = "yz_project_id=@current_yz_project_id";
        f.Get("config_page", 30)["where_sql"] = project;
        f.Add("config_page", Row(("id", 34L), ("name", "其他业务页"), ("config_table_id", 10L),
            ("yz_project_id", 1L), ("yz_admin_type_id", 90L), ("where_sql", project)));
        f.Add("config_page", Row(("id", 32L), ("name", "另一字典页"), ("config_table_id", 11L),
            ("yz_project_id", 1L), ("yz_admin_type_id", 90L), ("type", pageType), ("where_sql", project + " AND name <> '停用客户'")));
        AddSelectionProjection(f, 72, 31, 113);
        AddSelectionProjection(f, 73, 32, 113);
        f.Add("config_page_column", Row(("id", 74L), ("name", "客户"), ("config_page_id", 30L), ("config_column_id", 103L),
            ("yz_project_id", 1L), ("is_in_grid", 1), ("is_in_edit", 1), ("control_detail", "")));

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var catalog = await metadata.LoadProjectAsync("1");
        NonRedundantReads.RequireJoinProjection(catalog, catalog.ConfigTables.Single(table => table.Id == "10"),
            catalog.ConfigColumns.Single(column => column.Id == "104"));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var mappings = new McpPageColumnConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => Save("32"));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());
        error = await Assert.ThrowsAsync<BusinessRuleException>(() => mappings.CreateAsync("34", "103", "客户",
            JsonSerializer.SerializeToElement(new { controlDetail = """{"tableId":"11","pageId":"32","nameField":"name"}""" }), default));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());
        await Save("31");
        using var detail = JsonDocument.Parse(SqlRowStore.Text(f.Get("config_page_column", 74), "control_detail"));
        Assert.Equal("31", detail.RootElement.GetProperty("pageId").GetString());

        Task Save(string pageId)
        {
            var control = JsonSerializer.Serialize(new { tableId = "11", pageId, nameField = "name" });
            if (mcp) return mappings.UpdateAsync("74", JsonSerializer.SerializeToElement(new { controlDetail = control }), default);
            return f.Session.InTransactionAsync(async () =>
            {
                const string page = "6218036784398336";
                const RecordMutationOperation operation = RecordMutationOperation.Update;
                var actor = f.Authorization.RequireAdministrator();
                var original = f.Get("config_page_column", 74);
                var current = new Dictionary<string, object?>(original) { ["control_detail"] = control };
                var patch = Row(("control_detail", control));
                await guard.BeforeMutationAsync(new(page, "config_page_column", operation, actor, f.Session.CurrentTransaction!));
                await guard.BeforeWriteAsync(new(page, "config_page_column", operation, 74L, actor, original, current,
                    patch.Keys.ToHashSet(StringComparer.Ordinal), f.Session.CurrentTransaction!));
                Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 74L, patch));
                await f.Observer.BeforeCommitAsync(new(page, "config_page_column", 74L, actor.ProjectId, patch, false,
                    f.Session.CurrentTransaction!));
                return true;
            });
        }
    }

    /// <summary>清空按钮按最终整批状态校验，不能因临时页间差异误拒可用的批次。</summary>
    [Fact]
    public async Task Clearing_page_field_overrides_validates_the_entire_mapping_batch()
    {
        using var f = new Fixture();
        AddScopedJoinDirectory(f, "List", 0);
        f.Get("config_column", 103).Remove("link_config_page_id");
        const string project = "yz_project_id=@current_yz_project_id";
        const string overlay = """{"tableId":"11","pageId":"32","nameField":"name"}""";
        f.Get("config_page", 31)["where_sql"] = project + " AND store_id=@current_store_id";
        f.Get("config_page", 30)["where_sql"] = project;
        f.Add("config_page", Row(("id", 34L), ("name", "其他业务页"), ("config_table_id", 10L),
            ("yz_project_id", 1L), ("yz_admin_type_id", 90L), ("where_sql", project)));
        f.Add("config_page", Row(("id", 32L), ("name", "另一字典页"), ("config_table_id", 11L),
            ("yz_project_id", 1L), ("yz_admin_type_id", 90L), ("type", 0), ("where_sql", project + " AND name <> '停用客户'")));
        foreach (var (id, page) in new[] { (74L, 30L), (75L, 34L) })
            f.Add("config_page_column", Row(("id", id), ("name", "客户"), ("config_page_id", page), ("config_column_id", 103L),
                ("yz_project_id", 1L), ("is_in_grid", 1), ("is_in_edit", 1), ("control_detail", overlay)));

        var metadata = new MetadataRepository(f.Store, f.Registry);
        var catalog = await metadata.LoadProjectAsync("1");
        NonRedundantReads.RequireJoinProjection(catalog, catalog.ConfigTables.Single(table => table.Id == "10"),
            catalog.ConfigColumns.Single(column => column.Id == "104"));
        var guard = new ConfigurationMutationGuard(f.Store, f.Registry, f.Authorization,
            new(f.Store, f.Registry, f.Authorization, new(f.Store, f.Registry, new PlatformSecurityCurrentResources(f.Store, metadata),
                new PlatformSecurityCurrentSessionPolicy(f.Store))));
        var candidates = new ConfigurationCandidatesBusiness(f.Store, metadata, f.Registry, f.Authorization, guard);
        var mappings = new McpPageColumnConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        var before = f.Snapshot();
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => candidates.ClearPageControlDetailAsync(103, default));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());
        error = await Assert.ThrowsAsync<BusinessRuleException>(() => mappings.DeleteAsync("74", default));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());

        var pages = new McpPageConfigurationBusiness(f.Store, f.Authorization, f.Ids, [guard], [f.Observer]);
        await pages.UpdateAsync("31", JsonSerializer.SerializeToElement(new { whereSql = project + " AND name <> '隐藏客户'" }), default);
        before = f.Snapshot();
        error = await Assert.ThrowsAsync<BusinessRuleException>(() => mappings.UpdateAsync("74",
            JsonSerializer.SerializeToElement(new { controlDetail = "" }), default));
        Assert.Contains("client_name", error.Message);
        Assert.Equal(before, f.Snapshot());
        await candidates.ClearPageControlDetailAsync(103, default);
        Assert.Equal("", f.Get("config_page_column", 74)["control_detail"]);
        Assert.Equal("", f.Get("config_page_column", 75)["control_detail"]);
    }

    /// <summary>建立发布的单值字典和同一外键下的名称、备注投影。</summary>
    private static void AddScopedJoinDirectory(Fixture f, string kind, int pageType)
    {
        f.Get("config_table", 10)["is_rongyu"] = 1;
        f.Add("config_table", Row(("id", 11L), ("yz_project_id", 1L), ("table_name", "client"), ("is_rongyu", 0)));
        f.Add("config_page", Row(("id", 31L), ("yz_project_id", 1L), ("config_table_id", 11L), ("yz_admin_type_id", 90L),
            ("type", pageType), ("where_sql", "yz_project_id=@current_yz_project_id AND name <> '隐藏客户'"),
            ("exact_data_manage_match_field", null)));
        foreach (var table in new[] { 10L, 11L })
        {
            Field(table * 10 + 1, table, "id", "int64");
            Field(table * 10 + 2, table, "yz_project_id", "int64");
            Field(table * 10 + 6, table, "store_id", "int64");
        }
        var foreign = Field(103, 10, "client_id", "int64", kind);
        foreign["link_config_table_id"] = 11L;
        foreign["link_config_page_id"] = 31L;
        foreign["control_detail"] = JsonSerializer.Serialize(new { tableId = "11", pageId = "31" });
        Field(104, 10, "client_name", "string", path: "client.name");
        Field(105, 10, "client_note", "string", path: "client.note");
        Field(113, 11, "name", "string");
        Field(114, 11, "note", "string")["column_length"] = "50";

        Dictionary<string, object?> Field(long id, long table, string name, string type, string control = "", string? path = null)
        {
            var row = Row(("id", id), ("yz_project_id", 1L), ("config_table_id", table), ("column_name", name), ("name", name),
                ("control_kind", control), ("is_join_column", path is null ? 0 : 1), ("column_full_name", path),
                ("is_virtual_column", 0), ("is_db_not_null", name == "id" ? 1 : 0), ("logical_type", type),
                ("column_type", type == "string" ? "nvarchar" : "bigint"));
            f.Add("config_column", row);
            return row;
        }
    }

    private static Dictionary<string,object?> Row(params(string Key,object? Value)[] fields)=>fields.ToDictionary(field=>field.Key,field=>field.Value,StringComparer.Ordinal);
    private sealed class Fixture:IDisposable
    {
        internal readonly MemoryProvider Provider=new();internal DatabaseSession Session{get;}internal MetadataRegistry Registry{get;}internal SqlRowStore Store{get;}internal ConfigurationMutationObserver Observer{get;}internal HttpRuntimeAuthorization Authorization{get;}internal IIdGenerator Ids{get;}=new SnowflakeIdGenerator(829);
        internal Fixture([CallerFilePath]string file="")
        {
            var backend=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!,"../.."));Registry=new(Path.Combine(backend,"metadata/platform.json"),Path.Combine(backend,"metadata/demo.json"));
            var options=new DatabaseOptions{ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;Connection Timeout=1"};
            Session=new(options,null,Provider);Store=new(Session,Registry.Platform);Observer=new(Store,Registry,Ids);
            var http=new DefaultHttpContext();http.Items[typeof(AuthenticatedIdentity)]=new AuthenticatedIdentity(new(8,"离线配置测试",true,"1",""),new HashSet<string>(),1,null);Authorization=new(new HttpContextAccessor{HttpContext=http},Registry);
            Add("yz_project",Row(("id",1L)));Add("yz_admin_type",Row(("id",90L),("yz_project_id",1L)));
            Add("config_table",Row(("id",10L),("yz_project_id",1L),("table_name","actual_table"),("name","表"),("yz_admin_type_id",90L)));
            Add("config_column",Row(("id",20L),("yz_project_id",1L),("config_table_id",10L),("column_name","source_column"),("name","源字段"),("sort_no",10),("logical_type","string"),("column_type","nvarchar")));
            Add("config_page",Row(("id",30L),("yz_project_id",1L),("config_table_id",10L),("name","原页"),("yz_admin_type_id",90L),("config_table_table_name","old_table")));
            Add("config_page_column",Row(("id",40L),("yz_project_id",1L),("config_column_id",20L),("config_page_id",30L),("config_column_column_name","stale_name"),("config_column_sort_no",99)));
        }
        internal void Add(string table,Dictionary<string,object?> row){if(!Provider.Rows.TryGetValue(table,out var rows))Provider.Rows[table]=rows=[];rows.Add(row);}
        internal Dictionary<string,object?> Get(string table,long id)=>Provider.Rows[table].Single(row=>Convert.ToInt64(row["id"],CultureInfo.InvariantCulture)==id);
        internal RecordMutationContext Context(string table,long id,Dictionary<string,object?> submitted,bool creating=false)=>new("offline",table,id,"1",submitted,false,Session.CurrentTransaction!,creating);
        internal string Snapshot()=>JsonSerializer.Serialize(Provider.Rows);
        public void Dispose()=>Session.Dispose();
    }

    /// <summary>仅解释SqlRowStore固定生成的参数化单表命令；不支持任意SQL，也不建立网络连接。</summary>
    private sealed class MemoryProvider:IDatabaseProvider
    {
        internal Dictionary<string,List<Dictionary<string,object?>>> Rows{get;set;}=new(StringComparer.Ordinal);internal List<string> Commands{get;}=[];internal List<(string Sql,Dictionary<string,object?> Values,DbTransaction? Transaction)> Reads{get;}=[];internal int Rollbacks;internal Func<string,DbParameterCollection,bool>? SkipWrite;
        public string Name=>"mysql";public DatabaseCapabilities Capabilities=>new("mysql",true,false);public void Validate(DatabaseOptions options){}public IFreeSql CreateOrm(DatabaseOptions options)=>new MySqlDatabaseProvider().CreateOrm(options);public DbConnection CreateConnection(DatabaseOptions options)=>new MemoryConnection(this);public string QuoteIdentifier(string id)=>new MySqlDatabaseProvider().QuoteIdentifier(id);public string ParameterPlaceholder(string name)=>"@"+name;public string BuildSelectForUpdate(string sql)=>new MySqlDatabaseProvider().BuildSelectForUpdate(sql);public string BuildTextSearchPredicate(string column,string parameter,bool numeric)=>new MySqlDatabaseProvider().BuildTextSearchPredicate(column,parameter,numeric);public string BuildBoundedRead(string sql,int maximum)=>new MySqlDatabaseProvider().BuildBoundedRead(sql,maximum);
        /// <summary>单线程内存夹具用独立事务承载配置的只读回读。</summary>
        public ValueTask<DbTransaction> BeginReadSnapshotAsync(DbConnection connection,CancellationToken token=default)=>
            connection.BeginTransactionAsync(IsolationLevel.RepeatableRead,token);
        internal DbDataReader Read(string sql,DbParameterCollection parameters,DbTransaction? transaction)
        {
            Reads.Add((sql,parameters.Cast<DbParameter>().ToDictionary(parameter=>parameter.ParameterName,parameter=>parameter.Value),transaction));
            Commands.Add(sql);if(sql.EndsWith(" ORDER BY `id` DESC LIMIT 50",StringComparison.Ordinal))return Search(sql,parameters);var match=Regex.Match(sql,@"^SELECT (.+) FROM `([^`]+)`(?: WHERE (.*?))?(?: ORDER BY `id`)?(?: FOR UPDATE)?$");if(!match.Success)throw new NotSupportedException(sql);
            var names=match.Groups[1].Value.Split(',').Select(value=>value.Trim('`')).ToArray();var data=new DataTable();foreach(var name in names)data.Columns.Add(name,typeof(object));
            foreach(var row in Rows.GetValueOrDefault(match.Groups[2].Value)??[])
            {
                var conditions=match.Groups[3].Value;var accepted=true;
                foreach(Match item in Regex.Matches(conditions,@"`([^`]+)`( IS NULL|=@([a-zA-Z0-9_]+))"))
                {var actual=row.GetValueOrDefault(item.Groups[1].Value);var expected=item.Groups[2].Value==" IS NULL"?null:parameters[item.Groups[3].Value].Value;accepted&=Equal(actual,expected);}
                var selected=Regex.Match(conditions,@"`(id|config_column_id|config_page_id)` IN \((@[a-zA-Z0-9_]+(?:,@[a-zA-Z0-9_]+)*)\)");
                if(selected.Success)accepted&=selected.Groups[2].Value.Split(',').Any(name=>Equal(row.GetValueOrDefault(selected.Groups[1].Value),parameters[name.TrimStart('@')].Value));
                if(accepted)data.Rows.Add(names.Select(name=>row.GetValueOrDefault(name)??DBNull.Value).ToArray());
            }
            return data.CreateDataReader();
        }
        /// <summary>只解释新增首页搜索的精确固定SQL；由原生产方言生成，未知条件不静默放过。</summary>
        private DbDataReader Search(string sql,DbParameterCollection parameters)
        {
            var match=Regex.Match(sql,@"^SELECT (.+) FROM `(config_table|config_page)` WHERE `delete_no` IS NULL AND `yz_project_id`=@project(?: AND \((.+)\))? ORDER BY `id` DESC LIMIT 50$");
            if(!match.Success)throw new NotSupportedException("未登记的受控搜索SQL。");
            var table=match.Groups[2].Value;var expected=table=="config_table"?"CAST(`id` AS CHAR) LIKE @keyword OR `name` LIKE @keyword OR `table_name` LIKE @keyword":"CAST(`id` AS CHAR) LIKE @keyword OR `name` LIKE @keyword OR `config_table_name` LIKE @keyword";
            var conditions=match.Groups[3].Value;if(conditions.Length>0&&conditions!=expected)throw new NotSupportedException("搜索条件不符合固定模型。");
            var columns=match.Groups[1].Value.Split(',').Select(value=>value.Trim('`')).ToArray();var data=new DataTable();foreach(var column in columns)data.Columns.Add(column,typeof(object));
            bool NameMatch(Dictionary<string,object?> row)
            {
                if(conditions.Length==0)return true;
                var expression="\\A"+Regex.Escape(Convert.ToString(parameters["keyword"].Value,CultureInfo.InvariantCulture)!).Replace("%",".*").Replace("_",".")+"\\z";
                return (table=="config_table"?new[]{"id","name","table_name"}:new[]{"id","name","config_table_name"}).Any(name=>Regex.IsMatch(Convert.ToString(row.GetValueOrDefault(name),CultureInfo.InvariantCulture)??"",expression,RegexOptions.CultureInvariant));
            }
            foreach(var row in (Rows.GetValueOrDefault(table)??[]).Where(row=>row.GetValueOrDefault("delete_no") is null&&Equal(row.GetValueOrDefault("yz_project_id"),parameters["project"].Value)&&NameMatch(row)).OrderByDescending(row=>SqlRowStore.Id(row)).Take(50))
                data.Rows.Add(columns.Select(column=>row.GetValueOrDefault(column)??DBNull.Value).ToArray());
            return data.CreateDataReader();
        }
        internal int Write(string sql,DbParameterCollection parameters)
        {
            Commands.Add(sql);if(SkipWrite?.Invoke(sql,parameters)==true)return 0;var update=Regex.Match(sql,@"^UPDATE `([^`]+)` SET (.+) WHERE `id`=@record_id$");
            if(update.Success)
            {
                var row=(Rows.GetValueOrDefault(update.Groups[1].Value)??[]).SingleOrDefault(row=>Equal(row.GetValueOrDefault("id"),parameters["record_id"].Value));if(row is null)return 0;
                foreach(Match field in Regex.Matches(update.Groups[2].Value,@"`([^`]+)`=@([a-zA-Z0-9_]+)"))row[field.Groups[1].Value]=Unwrap(parameters[field.Groups[2].Value].Value);return 1;
            }
            var insert=Regex.Match(sql,@"^INSERT INTO `([^`]+)` \((.+)\) VALUES \((.+)\)$");if(!insert.Success)throw new NotSupportedException(sql);
            var names=insert.Groups[2].Value.Split(',').Select(name=>name.Trim('`')).ToArray();var values=insert.Groups[3].Value.Split(',').Select(name=>Unwrap(parameters[name.TrimStart('@')].Value)).ToArray();var target=insert.Groups[1].Value;if(!Rows.TryGetValue(target,out var list))Rows[target]=list=[];list.Add(names.Select((name,index)=>(name,index)).ToDictionary(item=>item.name,item=>values[item.index],StringComparer.Ordinal));return 1;
        }
        private static object? Unwrap(object? value)=>value is DBNull?null:value;
        private static bool Equal(object? first,object? second)=>string.Equals(Convert.ToString(Unwrap(first),CultureInfo.InvariantCulture),Convert.ToString(Unwrap(second),CultureInfo.InvariantCulture),StringComparison.Ordinal)&&((Unwrap(first)is null)==(Unwrap(second)is null));
    }
    private sealed class MemoryConnection(MemoryProvider provider):DbConnection
    {
        private ConnectionState state;[System.Diagnostics.CodeAnalysis.AllowNull]public override string ConnectionString{get;set;}="";public override string Database=>"offline";public override string DataSource=>"offline";public override string ServerVersion=>"offline";public override ConnectionState State=>state;public override void ChangeDatabase(string value)=>throw new NotSupportedException();public override void Open()=>state=ConnectionState.Open;public override void Close()=>state=ConnectionState.Closed;protected override DbTransaction BeginDbTransaction(IsolationLevel level)=>new MemoryTransaction(this,provider,level);protected override DbCommand CreateDbCommand()=>new MemoryCommand(provider,this);
    }
    private sealed class MemoryTransaction(MemoryConnection connection,MemoryProvider provider,IsolationLevel level):DbTransaction
    {
        private readonly Dictionary<string,List<Dictionary<string,object?>>> before=provider.Rows.ToDictionary(pair=>pair.Key,pair=>pair.Value.Select(row=>new Dictionary<string,object?>(row,StringComparer.Ordinal)).ToList(),StringComparer.Ordinal);
        public override IsolationLevel IsolationLevel=>level==IsolationLevel.Unspecified?IsolationLevel.ReadCommitted:level;protected override DbConnection DbConnection=>connection;public override void Commit(){}public override void Rollback(){provider.Rollbacks++;provider.Rows=before;}
    }
    private sealed class MemoryCommand(MemoryProvider provider,MemoryConnection connection):DbCommand
    {
        private readonly MySqlCommand parameters=new();[System.Diagnostics.CodeAnalysis.AllowNull]public override string CommandText{get;set;}="";public override int CommandTimeout{get;set;}public override CommandType CommandType{get;set;}public override bool DesignTimeVisible{get;set;}public override UpdateRowSource UpdatedRowSource{get;set;}protected override DbConnection? DbConnection{get;set;}=connection;protected override DbTransaction? DbTransaction{get;set;}protected override DbParameterCollection DbParameterCollection=>parameters.Parameters;public override void Cancel(){}public override void Prepare(){}protected override DbParameter CreateDbParameter()=>new MySqlParameter();public override object? ExecuteScalar()=>throw new NotSupportedException();public override int ExecuteNonQuery()=>provider.Write(CommandText,Parameters);protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)=>provider.Read(CommandText,Parameters,DbTransaction);
    }
}
