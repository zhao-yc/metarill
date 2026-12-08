using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime.Metadata;
using Xunit;

namespace Metarill.Metadata.Tests;

/// <summary>原联接字段协议的纯配置计算，不执行SQL，不代替HTTP/数据库验收。</summary>
public sealed class JoinColumnWorkbenchRulesTests
{
    /// <summary>固定前缀、辅助名称排除、系统列保护、重复路径和目标列原排序同时保持。</summary>
    [Fact]
    public void Original_groups_keep_ids_names_order_and_exclude_auxiliary_system_and_existing_fields()
    {
        var f=new Sample();var snapshot=f.Build();var group=Assert.Single(snapshot.Detail.Groups);Assert.Equal("30",group.SourceColumnId);Assert.Equal("buyer",group.SourcePrefix);Assert.Equal("2",group.TargetTableId);Assert.Equal("客户",group.TargetName);
        Assert.Equal(new[]{"notes","city_id"},group.Fields.Select(field=>field.ColumnName));Assert.Equal("buyer.notes",group.Fields[0].ColumnFullName);Assert.Equal("buyer_notes",group.Fields[0].JoinColumnName);Assert.Equal("city",group.Fields[1].JoinTable);
        var json=JsonSerializer.SerializeToElement(snapshot.Detail,new JsonSerializerOptions(JsonSerializerDefaults.Web));Assert.Equal("1",json.GetProperty("configTableId").GetString());Assert.Equal("41",json.GetProperty("groups")[0].GetProperty("fields")[0].GetProperty("targetColumnId").GetString());
        Assert.False(json.GetRawText().Contains("whereSql",StringComparison.Ordinal));
    }

    /// <summary>多值的同前缀名称不会占用另一个单值外键的标量联接位置。</summary>
    [Theory]
    [InlineData("MultiCheckBoxDatabase")]
    [InlineData("MultiSelectPage")]
    public void Workbench_keeps_scalar_candidates_when_an_array_join_uses_the_same_prefix(string kind)
    {
        var f = new Sample();
        f.Pages.Add(Row(72, ("config_table_id", 3L), ("type", 2)));
        var detail = kind == "MultiCheckBoxDatabase"
            ? """{"table":"city","nameField":"caption"}"""
            : """{"pageId":"72","nameField":"caption"}""";
        f.Columns.Add(Row(31, ("config_table_id", 1L), ("column_name", "buyer_ids"), ("logical_type", "string"),
            ("control_kind", kind), ("control_detail", detail)));
        f.Columns.Add(Row(32, ("config_table_id", 1L), ("column_name", "buyer_captions"), ("logical_type", "string"),
            ("is_join_column", 1), ("column_full_name", "buyer.caption")));
        f.Columns.Add(Row(46, ("config_table_id", 2L), ("column_name", "caption"), ("column_type", "nvarchar")));

        var snapshot = f.Build();
        var group = Assert.Single(snapshot.Detail.Groups);
        var scalar = Assert.Single(group.Fields, field => field.ColumnName == "caption");
        Assert.Equal("buyer_caption", scalar.JoinColumnName);
        var selection = JsonSerializer.SerializeToElement(new[] { new { sourceColumnId = "30", targetColumnId = "46" } });
        Assert.Equal(scalar, Assert.Single(JoinColumnWorkbenchRules.Select(selection, snapshot)).Field);

        f.Columns.Add(Row(33, ("config_table_id", 1L), ("column_name", "buyer_caption"),
            ("is_join_column", 1), ("column_full_name", "buyer.caption")));
        Assert.DoesNotContain(Assert.Single(f.Build().Detail.Groups).Fields, field => field.ColumnName == "caption");
    }
    /// <summary>List、选择页、多选择页、原前缀推导均解析同项目真实目标。</summary>
    [Theory]
    [InlineData("List","{\"tableId\":\"2\",\"table\":\"customer\"}")]
    [InlineData("List","{\"tableId\":\"999\",\"table\":\"customer\"}")]
    [InlineData("SelectPage","{\"pageId\":\"71\",\"nameField\":\"name\"}")]
    [InlineData("MultiSelectPage","{\"pageId\":\"71\",\"nameField\":\"name\"}")]
    [InlineData("","{}")]
    public void Original_target_resolution_uses_published_configuration(string kind,string detail)
    {
        var f=new Sample();f.Relation["join_table"]="";f.Relation["control_kind"]=kind;f.Relation["control_detail"]=detail;if(kind.Length==0)f.Relation["column_name"]="customer_id";
        Assert.Equal("2",Assert.Single(f.Build().Detail.Groups).TargetTableId);
    }

    /// <summary>词法前缀是本表别名，已登记关联表或页面才是候选字段的来源。</summary>
    [Theory]
    [InlineData("table")]
    [InlineData("saved_page")]
    [InlineData("list_page")]
    public void Explicit_relation_bindings_resolve_the_real_workbench_target(string binding)
    {
        var f = new Sample();
        f.Relation["join_table"] = "";
        f.Relation["control_detail"] = binding == "list_page" ? """{"pageId":"71"}""" : "{}";
        if (binding == "table") f.Relation["link_config_table_id"] = 2L;
        if (binding == "saved_page") f.Relation["link_config_page_id"] = 71L;
        var group = Assert.Single(f.Build().Detail.Groups);
        Assert.Equal("2", group.TargetTableId);
        Assert.Contains(group.Fields, field => field.ColumnFullName == "buyer.notes");
    }

    /// <summary>只保存自树 JSON 的旧字段也能从实际树字典添加联接，避免按外键前缀猜表。</summary>
    [Fact]
    public void Self_tree_workbench_uses_the_nested_dictionary_and_its_own_display_column()
    {
        var f = new Sample();
        f.Relation["join_table"] = "";
        f.Relation["control_kind"] = "CascadeTree";
        f.Relation["control_detail"] = """{"sourceMode":"selfTree","selfTree":{"table":"customer","nameField":"notes"}}""";
        f.Tables.Add(Row(7, ("table_name", "buyer")));

        var group = Assert.Single(f.Build().Detail.Groups);
        Assert.Equal("2", group.TargetTableId);
        Assert.Contains(group.Fields, field => field.ColumnFullName == "buyer.city_id");
        Assert.DoesNotContain(group.Fields, field => field.ColumnFullName == "buyer.notes");

        f.Relation["link_config_table_id"] = 3L;
        Assert.Contains("不一致", Assert.Throws<InvalidOperationException>(() => f.Build()).Message);
        f.Relation.Remove("link_config_table_id");
        f.Tables.RemoveAt(1);
        Assert.Empty(Assert.Single(f.Build().Detail.Groups).Fields);
    }

    /// <summary>同一字典的两个层位用实际级联声明区分，隐式层位可经原请求选择。</summary>
    [Theory]
    [InlineData(1,false)]
    [InlineData(1,true)]
    [InlineData(0,false)]
    [InlineData(0,true)]
    public void Cross_table_workbench_uses_cascade_levels_for_original_selection(int storage,bool shared)
    {
        var f = CrossSample();
        f.Source["is_rongyu"] = storage;
        if (shared)
            f.Columns.Add(Row(32, ("config_table_id", 1L), ("column_name", "depot_id"), ("logical_type", "int64"),
                ("control_kind", "CascadeTree"), ("control_detail", """
                {"levels":[{"table":"customer","columnPrefix":"buyer","nameField":"notes"},
                 {"table":"city","columnPrefix":"depot","parentField":"customer_id"}]}
                """)));

        var snapshot = f.Build();
        var root = Assert.Single(snapshot.Detail.Groups, group => group.SourceColumnName == "buyer_id");
        var leaf = Assert.Single(snapshot.Detail.Groups, group => group.SourceColumnId == "30");
        Assert.StartsWith(CrossTableStorageColumns.ReservedIdPrefix, root.SourceColumnId);
        Assert.Equal("2", root.TargetTableId);
        Assert.Equal("2", leaf.TargetTableId);
        Assert.DoesNotContain(root.Fields, field => field.ColumnName is "notes" or "name" or "password" or "attachments");
        var rank = Assert.Single(root.Fields, field => field.ColumnName == "rank_no");
        Assert.Equal("int", rank.ColumnType);
        Assert.Equal("buyer.rank_no", rank.ColumnFullName);
        var selections = JsonSerializer.SerializeToElement(new[]
        {
            new {sourceColumnId=root.SourceColumnId,targetColumnId=rank.TargetColumnId},
            new {sourceColumnId=leaf.SourceColumnId,targetColumnId=rank.TargetColumnId}
        });
        var plans = JoinColumnWorkbenchRules.Select(selections, snapshot);
        Assert.All(plans, plan => Assert.True(plan.CascadeScalar));
        Assert.Equal(new[]{"receiver_rank_no","buyer_rank_no"}, plans.Select(plan => plan.Field.JoinColumnName));

        f.Columns.Add(Row(90, ("config_table_id", 1L), ("column_name", "older_rank"),
            ("column_full_name", "buyer_id.rank_no"), ("is_join_column", 1)));
        Assert.Equal("联接字段候选已变化、重复或无效，请刷新后重试。",
            Assert.Throws<BusinessRuleException>(() => JoinColumnWorkbenchRules.Select(selections, f.Build())).Message);
    }

    /// <summary>已有辅助列继续使用真实 ID；共享目标矛盾时不能回退查同名前缀表。</summary>
    [Fact]
    public void Redundant_cross_workbench_retains_explicit_slot_id_and_rejects_conflicting_shared_role()
    {
        var f = CrossSample();
        f.Columns.Add(Row(31, ("config_table_id", 1L), ("column_name", "buyer_id"), ("logical_type", "int64")));
        var root = Assert.Single(f.Build().Detail.Groups, group => group.SourceColumnId == "31");
        Assert.Equal("2", root.TargetTableId);
        f.Columns.Add(Row(32, ("config_table_id", 1L), ("column_name", "depot_id"), ("logical_type", "int64"),
            ("control_kind", "CascadeTree"), ("control_detail", """
            {"levels":[{"table":"buyer","columnPrefix":"buyer"},
              {"table":"city","columnPrefix":"depot","parentField":"customer_id"}]}
            """)));
        root = Assert.Single(f.Build().Detail.Groups, group => group.SourceColumnId == "31");
        Assert.Empty(root.Fields);
        Assert.Empty(root.TargetTableId);
    }

    /// <summary>已保存的跨表联接保护真实终点、级联控制和父键，不会归到别名同名表。</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void Cascade_scalar_reference_protects_the_declared_dictionary_and_path(int storage)
    {
        var f = CrossSample();
        f.Tables[0]["is_rongyu"] = storage;
        f.Columns.Add(Row(49, ("config_table_id", 2L), ("column_name", "customer_id"), ("logical_type", "int64")));
        f.Columns.Add(Row(90, ("config_table_id", 1L), ("column_name", "buyer_rank_no"),
            ("column_full_name", "buyer.rank_no"), ("is_join_column", 1)));
        var columns = f.Columns.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
        var tables = f.Tables.Select(MetadataRepository.DecodeRow<TableMetadata>).ToDictionary(table=>table.Id);
        IReadOnlySet<string> Consumers(ConfigurationRelationReferenceKind kind,string id) =>
            ConfigurationReferenceRules.FindRelationConsumers(columns,tables,new Dictionary<string,PageMetadata>(),new(kind,id));
        Assert.Contains("90", Consumers(ConfigurationRelationReferenceKind.Table,"2"));
        Assert.DoesNotContain("90", Consumers(ConfigurationRelationReferenceKind.Table,"7"));
        foreach (var id in new[]{"30","41","46","49"})
            Assert.Contains("90", Consumers(ConfigurationRelationReferenceKind.Column,id));
    }

    /// <summary>发布联接的目标字典和末端字段均可从嵌套自树配置查到，允许阻止误删。</summary>
    [Fact]
    public void Self_tree_join_reference_follows_the_nested_dictionary_without_a_legacy_link()
    {
        var tables = new Dictionary<string, TableMetadata>
        {
            ["1"] = new() { Id = "1", TableName = "orders" },
            ["2"] = new() { Id = "2", TableName = "customer" }
        };
        var columns = new ColumnMetadata[]
        {
            new() { Id = "30", ConfigTableId = "1", ColumnName = "buyer_id", ControlKind = "CascadeTree",
                ControlDetail = """{"sourceMode":"selfTree","selfTree":{"table":"customer","nameField":"name"}}""" },
            new() { Id = "41", ConfigTableId = "2", ColumnName = "notes" },
            new() { Id = "91", ConfigTableId = "1", ColumnName = "buyer_notes",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                    ["columnFullName"] = JsonSerializer.SerializeToElement("buyer.notes") } }
        };
        var pages = new Dictionary<string, PageMetadata>();
        Assert.Contains("91", ConfigurationReferenceRules.FindRelationConsumers(columns, tables, pages,
            new(ConfigurationRelationReferenceKind.Table, "2")));
        Assert.Contains("91", ConfigurationReferenceRules.FindRelationConsumers(columns, tables, pages,
            new(ConfigurationRelationReferenceKind.Column, "41")));
    }

    /// <summary>已经登记的目标缺失时返回原诊断，不能使用碰巧同名的活跃表。</summary>
    [Theory]
    [InlineData("link_config_table_id")]
    [InlineData("link_config_page_id")]
    public void Missing_explicit_binding_does_not_fall_back_to_the_relation_prefix(string key)
    {
        var f = new Sample();
        f.Relation["join_table"] = "";
        f.Relation["control_detail"] = "{}";
        f.Relation[key] = 99L;
        f.Tables.Add(Row(7, ("table_name", "buyer")));
        var group = Assert.Single(f.Build().Detail.Groups);
        Assert.Empty(group.TargetTableId);
        Assert.Empty(group.Fields);
        Assert.StartsWith("未找到关联目标表", group.ResolveMessage);
    }

    /// <summary>联接表名与原关联 ID 各有有效目标时，明示矛盾并避免保存错误路径。</summary>
    [Theory]
    [InlineData("link_config_table_id", 3L)]
    [InlineData("link_config_page_id", 72L)]
    public void Conflicting_explicit_target_does_not_override_the_effective_relation(string key, long value)
    {
        var f = new Sample();
        f.Pages.Add(Row(72, ("config_table_id", 3L)));
        f.Relation[key] = value;
        var error = Assert.Throws<InvalidOperationException>(() => f.Build());
        Assert.Contains("不一致", error.Message);
    }
    /// <summary>未找到目标也保留原分组诊断，不读取另一个项目的同名表。</summary>
    [Fact]
    public void Missing_target_returns_empty_fields_and_original_resolve_message()
    {
        var f=new Sample();f.Tables.RemoveAt(1);var result=Assert.Single(f.Build().Detail.Groups);Assert.Empty(result.Fields);Assert.Empty(result.TargetTableId);Assert.StartsWith("未找到关联目标表",result.ResolveMessage);
    }
    /// <summary>坏控件明细不被当作空配置或执行脚本，声明冲突不猜选另一目标。</summary>
    [Theory]
    [InlineData("not-json")][InlineData("[]")][InlineData("{\"tableId\":\"2\",\"tableId\":\"3\"}")][InlineData("{\"tableId\":\"2\",\"table\":\"city\"}")]
    public void Malformed_or_ambiguous_relation_definition_is_rejected(string detail)
    {
        var f=new Sample();f.Relation["join_table"]="";f.Relation["control_detail"]=detail;Assert.ThrowsAny<Exception>(()=>f.Build());
    }
    /// <summary>候选中的任何越界或删除对象均失败关闭，不返回其名字和配置。</summary>
    [Theory]
    [InlineData("table")][InlineData("column")][InlineData("page")][InlineData("deleted")]
    public void Foreign_or_deleted_configuration_never_enters_snapshot(string kind)
    {
        var f=new Sample();var row=kind=="table"?f.Tables[1]:kind=="page"?f.Pages[0]:f.Columns[1];row[kind=="deleted"?"delete_no":"yz_project_id"]=kind=="deleted"?DateTime.UtcNow:20L;Assert.Throws<InvalidOperationException>(()=>f.Build());
    }
    /// <summary>重复或混入失效项阻断整批，合法子集不能被静默提交。</summary>
    [Theory]
    [InlineData("[{\"sourceColumnId\":\"30\",\"targetColumnId\":\"41\"},{\"sourceColumnId\":\"30\",\"targetColumnId\":\"999\"}]")]
    [InlineData("[{\"sourceColumnId\":\"30\",\"targetColumnId\":\"41\"},{\"sourceColumnId\":\"30\",\"targetColumnId\":\"41\"}]")]
    public void Duplicate_or_stale_selection_rejects_the_whole_batch(string json)
    {
        var f = new Sample();
        using var document = JsonDocument.Parse(json);
        Assert.Equal("联接字段候选已变化、重复或无效，请刷新后重试。",
            Assert.Throws<BusinessRuleException>(() => JoinColumnWorkbenchRules.Select(document.RootElement, f.Build())).Message);
    }

    /// <summary>空数组沿用原候选为空的提示。</summary>
    [Fact]
    public void Empty_selection_uses_the_original_empty_result_message()
    {
        var f = new Sample();
        using var document = JsonDocument.Parse("[]");
        Assert.Equal("没有可添加的联接字段，可能已被创建或候选字段无效",
            Assert.Throws<BusinessRuleException>(() => JoinColumnWorkbenchRules.Select(document.RootElement, f.Build())).Message);
    }

    /// <summary>无效 JSON 形状在解析阶段拒绝，防止客户端为候选指定任意名字。</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("[{}]")]
    [InlineData("[{\"sourceColumnId\":\"30\",\"targetColumnId\":\"41\",\"columnName\":\"injected\"}]")]
    public void Invalid_selection_payload_stops_before_business_rules(string json)
    {
        var f = new Sample();
        using var document = JsonDocument.Parse(json);
        Assert.Throws<InvalidOperationException>(() => JoinColumnWorkbenchRules.Select(document.RootElement, f.Build()));
    }
    /// <summary>客户端选择顺序不改变原排序；ID以字符串或JSON整数提交均保持精度。</summary>
    [Fact]
    public void Selection_uses_canonical_keys_and_original_candidate_order()
    {
        var f=new Sample();var selected=JsonSerializer.SerializeToElement(new[]{new{sourceColumnId="30",targetColumnId="42"},new{sourceColumnId="30",targetColumnId="41"}});Assert.Equal(new[]{"41","42"},JoinColumnWorkbenchRules.Select(selected,f.Build()).Select(plan=>plan.Field.TargetColumnId));
    }
    /// <summary>前缀名称和完整路径以忽略大小写的原规则去重。</summary>
    [Theory]
    [InlineData("BUYER_NOTES","")][InlineData("legacy_notes","BUYER.NOTES")]
    [InlineData("legacy_notes","\t BUYER.NOTES \r\n")]
    [InlineData("legacy_notes","\t BUYER_ID.NOTES \r\n")]
    public void Existing_alias_or_full_path_cannot_be_added_again(string name,string full)
    {
        var f=new Sample();f.Columns.Add(Row(90,("config_table_id",1L),("column_name",name),("column_full_name",full),("is_join_column",1)));Assert.DoesNotContain(f.Build().Plans,plan=>plan.Field.TargetColumnId=="41");
    }

    /// <summary>共享字典的旧层位只去重实际引用的角色；两种写法重合时按生成联接的外键优先级。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Legacy_join_deduplication_keeps_other_roles_of_the_same_dictionary(bool cascade)
    {
        var f = cascade ? CrossSample() : new Sample();
        var other = cascade ? "receiver_id" : "buyer_id_id";
        if (!cascade)
            f.Columns.Add(Row(31, ("config_table_id", 1L), ("column_name", other), ("link_config_table_id", 2L)));
        var oldPath = cascade ? "\r\n BUYER_ID.RANK_NO " : "\t BUYER_ID.NOTES \r\n";
        var target = cascade ? "46" : "41";
        f.Columns.Add(Row(90, ("config_table_id", 1L), ("column_name", "old_label"),
            ("column_full_name", oldPath), ("is_join_column", 1)));
        var groups = f.Build().Detail.Groups;
        var buyer = Assert.Single(groups, group => group.SourceColumnName == "buyer_id");
        var second = Assert.Single(groups, group => group.SourceColumnName == other);
        Assert.Equal(!cascade, buyer.Fields.Any(field => field.TargetColumnId == target));
        Assert.Equal(cascade, second.Fields.Any(field => field.TargetColumnId == target));
    }
    /// <summary>同一关系前缀造成目标列别名冲突时，批量保存必须整体拒绝。</summary>
    [Fact]
    public void Two_selected_paths_cannot_write_the_same_column_alias()
    {
        var f = new Sample();
        f.Columns.Add(Row(31, ("config_table_id", 1L), ("column_name", "buyer_id"), ("join_table", "customer")));
        using var document = JsonDocument.Parse("[{\"sourceColumnId\":\"30\",\"targetColumnId\":\"41\"},{\"sourceColumnId\":\"31\",\"targetColumnId\":\"41\"}]");
        Assert.Equal("联接字段候选已变化、重复或无效，请刷新后重试。",
            Assert.Throws<BusinessRuleException>(() => JoinColumnWorkbenchRules.Select(document.RootElement, f.Build())).Message);
    }
    /// <summary>辅助字段遵循原nameField配置；选择ID作显示字段时不再排除普通名称字段。</summary>
    [Theory]
    [InlineData("notes",true)][InlineData("id",false)]
    public void Auxiliary_exclusion_uses_declared_display_field(string display,bool excludeNotes)
    {
        var f=new Sample();f.Relation["control_detail"]=JsonSerializer.Serialize(new{table="customer",nameField=display});var names=Assert.Single(f.Build().Detail.Groups).Fields.Select(field=>field.ColumnName).ToArray();Assert.Contains("name",names);Assert.Equal(excludeNotes,!names.Contains("notes"));
    }
    /// <summary>所有样本只含配置对象，不包含数据库连接、SQL执行器或业务实体。</summary>
    private sealed class Sample
    {
        internal readonly Dictionary<string,object?> Source=Row(1,("name","订单"),("table_name","orders"));
        internal readonly List<Dictionary<string,object?>> Tables=[Row(1,("name","订单"),("table_name","orders")),Row(2,("name","客户"),("table_name","customer")),Row(3,("name","城市"),("table_name","city"))];
        internal readonly Dictionary<string,object?> Relation=Row(30,("config_table_id",1L),("name","买方"),("column_name","buyer_id"),("join_table","customer"),("control_kind","List"),("control_detail","{\"table\":\"customer\",\"nameField\":\"name\",\"whereSql\":\"不能执行的原文\"}"));
        internal readonly List<Dictionary<string,object?>> Columns=[];
        internal readonly List<Dictionary<string,object?>> Pages=[Row(71,("config_table_id",2L))];
        internal Sample(){Columns.Add(Relation);Columns.AddRange([Row(40,("config_table_id",2L),("column_name","name")),Row(41,("config_table_id",2L),("name","备注"),("column_name","notes"),("column_type","nvarchar"),("column_length","255"),("sort_no",10)),Row(42,("config_table_id",2L),("column_name","city_id"),("sort_no",20)),Row(43,("config_table_id",2L),("column_name","id")),Row(44,("config_table_id",2L),("column_name","section"),("control_kind","Title")),Row(45,("config_table_id",2L),("column_name","insert_manager_real_name"))]);}
        internal JoinColumnSnapshot Build()=>JoinColumnWorkbenchRules.Build(Source,Tables,Columns,Pages);
    }

    /// <summary>使用与表配置相同的字段行，故意新增别名同名表及不可保存的标量。</summary>
    private static Sample CrossSample()
    {
        var sample = new Sample();
        sample.Source["is_rongyu"] = 1;
        sample.Relation["column_name"] = "receiver_id";
        sample.Relation["control_kind"] = "CascadeTree";
        sample.Relation["logical_type"] = "int64";
        sample.Relation["join_table"] = "";
        sample.Relation["control_detail"] = """
            {"levels":[{"key":"buyer","table":"customer","columnPrefix":"buyer","nameField":"notes"},
              {"key":"receiver","table":"customer","columnPrefix":"receiver","parentField":"customer_id"}]}
            """;
        sample.Tables.Add(Row(7, ("table_name", "buyer")));
        sample.Tables.Add(Row(8, ("table_name", "receiver")));
        sample.Columns.Add(Row(46, ("config_table_id", 2L), ("name", "等级"), ("column_name", "rank_no"),
            ("logical_type", "int32"), ("column_type", "int")));
        sample.Columns.Add(Row(47, ("config_table_id", 2L), ("column_name", "password"), ("logical_type", "string")));
        sample.Columns.Add(Row(48, ("config_table_id", 2L), ("column_name", "attachments"), ("logical_type", "string"), ("control_kind", "FileLibrary")));
        return sample;
    }
    /// <summary>构造同项目纯配置行，避免依赖真实业务记录。</summary>
    private static Dictionary<string,object?> Row(long id,params(string Name,object? Value)[] fields){var row=new Dictionary<string,object?>{{"id",id},{"yz_project_id",10L}};foreach(var field in fields)row[field.Name]=field.Value;return row;}
}
