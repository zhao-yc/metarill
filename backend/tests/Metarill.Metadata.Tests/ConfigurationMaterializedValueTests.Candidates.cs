using System.Text.Json;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

/// <summary>真实业务与SqlRowStore经既有ADO夹具执行；只模拟传输，SQL列、条件和返回值均实际验证。</summary>
public sealed partial class ConfigurationMaterializedValueTests
{
    /// <summary>一次读取字典表的标识、文案和物理表名；保留长 ID、原排序及活动项目范围。</summary>
    [Fact]
    public async Task Candidate_tables_preserve_original_options_and_include_the_selected_table_name()
    {
        using var f=new Fixture();
        f.Add("config_table",Row(("id",9007199254740993L),("yz_project_id",1L),("name","同名"),("table_name","second")));
        f.Add("config_table",Row(("id",99L),("yz_project_id",2L),("name","外项目")));
        f.Add("config_table",Row(("id",98L),("yz_project_id",1L),("name","已删除"),("delete_no",DateTime.UtcNow)));
        f.Get("config_table",10)["table_name"]="first";
        f.Get("config_table",10)["remarks"]="不得作为候选读取的明细";
        var before=f.Snapshot();var options=await CandidateBusiness(f).TablesAsync(JsonSerializer.SerializeToElement(new{}));
        Assert.Equal(new[]{"9007199254740993","10"},options.Select(option=>option.Id));
        Assert.Equal(new[]{"同名","表"},options.Select(option=>option.Name));
        Assert.Equal(new[]{"second","first"},options.Select(option=>option.TableName));
        Assert.All(options,option=>{Assert.Equal(option.Id,option.Value);Assert.Equal(option.Name,option.Text);});
        var read=Assert.Single(f.Provider.Reads);Assert.Equal("SELECT "+string.Join(",",new[]{"id","name","table_name"}.Select(QuoteCandidate))+" FROM "+QuoteCandidate("config_table")+" WHERE "+QuoteCandidate("delete_no")+" IS NULL AND "+QuoteCandidate("yz_project_id")+"=@p0",read.Sql);
        Assert.Equal(1L,read.Values["p0"]);Assert.Null(read.Transaction);Assert.Equal(before,f.Snapshot());
    }

    /// <summary>原单选/多选类型、活动父表归属、名字和ID排序均在原行为内；只取消费列。</summary>
    [Theory]
    [InlineData("SelectPage",1)][InlineData("MultiSelectPage",2)]
    public async Task Candidate_pages_preserve_type_parent_and_project_without_fetching_sql(string kind,int type)
    {
        using var f=new Fixture();f.Get("config_page",30)["type"]=type;
        f.Get("config_page",30)["where_sql"]="PRIVATE_SQL_MUST_NOT_BE_READ";
        f.Add("config_page",Row(("id",9007199254740993L),("yz_project_id",1L),("config_table_id",10L),("name","原页"),("type",type)));
        f.Add("config_page",Row(("id",32L),("yz_project_id",1L),("config_table_id",10L),("name","另一类型"),("type",3-type)));
        f.Add("config_table",Row(("id",11L),("yz_project_id",1L),("name","已删表"),("delete_no",DateTime.UtcNow)));
        f.Add("config_table",Row(("id",12L),("yz_project_id",2L),("name","外项目表")));
        f.Add("config_page",Row(("id",33L),("yz_project_id",1L),("config_table_id",11L),("name","已删父"),("type",type)));
        f.Add("config_page",Row(("id",34L),("yz_project_id",1L),("config_table_id",12L),("name","外父"),("type",type)));
        f.Add("config_page",Row(("id",35L),("yz_project_id",2L),("config_table_id",10L),("name","外项目"),("type",type)));
        f.Add("config_page",Row(("id",36L),("yz_project_id",1L),("config_table_id",10L),("name","已删页"),("type",type),("delete_no",DateTime.UtcNow)));
        var before=f.Snapshot();var result=await CandidateBusiness(f).PagesAsync(JsonSerializer.SerializeToElement(new{controlKind=kind}));
        Assert.Equal(new[]{"9007199254740993","30"},result.Select(option=>option.Id));
        Assert.All(result,option=>{Assert.Equal("原页",option.Name);Assert.Equal(option.Id,option.Value);Assert.Equal(option.Name,option.Text);});
        Assert.Equal(2,f.Provider.Reads.Count);
        Assert.StartsWith("SELECT "+QuoteCandidate("id")+" FROM "+QuoteCandidate("config_table"),f.Provider.Reads[0].Sql);
        Assert.StartsWith("SELECT "+string.Join(",",new[]{"id","name","type","config_table_id"}.Select(QuoteCandidate))+" FROM "+QuoteCandidate("config_page"),f.Provider.Reads[1].Sql);
        Assert.All(f.Provider.Reads,read=>{Assert.Contains(QuoteCandidate("delete_no")+" IS NULL",read.Sql);Assert.Contains(QuoteCandidate("yz_project_id")+"=@p0",read.Sql);Assert.Equal(1L,read.Values["p0"]);Assert.Null(read.Transaction);});
        Assert.Equal(before,f.Snapshot());
    }

    /// <summary>字段明细继承仍原文返回，只以同事务的父表ID验证归属，不取父表的其它内容。</summary>
    [Fact]
    public async Task Candidate_control_metadata_preserves_original_detail_and_transaction_without_whole_rows()
    {
        using var f=new Fixture();var detail="{\"whereSql\":\"status=1\",\"orderBy\":\"sort_no\"}";
        f.Get("config_column",20)["control_kind"]="List";f.Get("config_column",20)["control_detail"]=detail;
        f.Get("config_column",20)["link_config_page_id"]=32L;
        var before=f.Snapshot();var result=await CandidateBusiness(f).ControlMetadataAsync(JsonSerializer.SerializeToElement(new{id="20"}));
        Assert.Equal(new ConfigurationControlMetadata("List","source_column","nvarchar","源字段",detail),result);
        Assert.Equal(2,f.Provider.Reads.Count);
        Assert.StartsWith("SELECT "+string.Join(",",new[]{"config_table_id","control_kind","column_name","column_type","name","control_detail","link_config_page_id"}.Select(QuoteCandidate))+" FROM "+QuoteCandidate("config_column"),f.Provider.Reads[0].Sql);
        Assert.StartsWith("SELECT "+QuoteCandidate("id")+" FROM "+QuoteCandidate("config_table"),f.Provider.Reads[1].Sql);
        var transaction=f.Provider.Reads[0].Transaction;Assert.NotNull(transaction);Assert.All(f.Provider.Reads,read=>{Assert.Same(transaction,read.Transaction);Assert.DoesNotContain("FOR UPDATE",read.Sql);});
        Assert.Equal(before,f.Snapshot());
    }

    /// <summary>原选择控件的关联页原样返回，前端可继承完整 ID，明细仍是原保存文本。</summary>
    [Theory]
    [InlineData("SelectPage")]
    [InlineData("MultiSelectPage")]
    public async Task Candidate_control_metadata_returns_the_legacy_selection_page_id_as_text(string kind)
    {
        using var f = new Fixture();
        const string detail = """{"nameField":"name","orderBy":"name ASC"}""";
        var column = f.Get("config_column", 20);
        column["control_kind"] = kind;
        column["control_detail"] = detail;
        column["link_config_page_id"] = long.MaxValue;
        var before = f.Snapshot();

        var result = await CandidateBusiness(f).ControlMetadataAsync(JsonSerializer.SerializeToElement(new { id = "20" }));
        var json = JsonSerializer.SerializeToElement(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("9223372036854775807", json.GetProperty("linkConfigPageId").GetString());
        Assert.Equal(detail, json.GetProperty("controlDetail").GetString());
        Assert.Equal(before, f.Snapshot());
    }

    /// <summary>辅助字段编辑器使用同一发布表和存储规则，只返回活动物理字段的名称与标题。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Candidate_list_option_detail_fields_keep_target_and_storage_boundaries(bool global)
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        if (global) f.Get("config_table", 11)["scope_kind"] = "global";
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = """{"tableId":"11","nameField":"name"}""";
        source["link_config_table_id"] = 11L;
        Add(163, "department_code", "部门编号", 2);
        Add(164, "password", "不得返回", 1);
        Add(165, "computed_label", "不得返回", 1, virtualColumn: 1);
        Add(166, "other_project", "不得返回", 1, project: 2);
        Add(167, "deleted_label", "不得返回", 1, deleted: true);
        Add(168, "account_token", "不得返回", 1, kind: "Password");
        Add(169, "ids", "不得返回", 1, kind: "MultiSelectPage");
        var before = f.Snapshot();
        var business = CandidateBusiness(f);
        var result = await business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(new { configColumnId = "20", tableId = "11", table = "" }));
        Assert.True(result.Supported);
        Assert.Contains(new ListOptionDetailField("department_code", "部门编号"), result.Fields);
        Assert.DoesNotContain(result.Fields, field => field.Text == "不得返回");
        Assert.Equal(before, f.Snapshot());
        var transaction = Assert.Single(f.Provider.Reads.Select(read => read.Transaction).Distinct());
        Assert.NotNull(transaction);
        Assert.All(f.Provider.Reads, read => Assert.DoesNotContain("FOR UPDATE", read.Sql));
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() =>
            business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(new { configColumnId = "20", tableId = "10" })));
        Assert.False((await business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(new { configColumnId = "999" }))).Supported);

        void Add(long id, string column, string title, int sort, int virtualColumn = 0, long project = 1, bool deleted = false, string kind = "") =>
            f.Add("config_column", Row(("id", id), ("yz_project_id", project), ("config_table_id", 11L),
                ("column_name", column), ("name", title), ("column_type", "nvarchar"), ("logical_type", "string"),
                ("control_kind", kind), ("is_virtual_column", virtualColumn), ("sort_no", sort),
                ("delete_no", deleted ? DateTime.UtcNow : null)));
    }

    /// <summary>新建列可先选字典辅助字段，依然校验项目、活动目标、已有列归属及请求类型。</summary>
    [Fact]
    public async Task Candidate_list_option_detail_supports_a_new_column_form()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 2L), ("table_name", "foreign_table")));
        f.Add("config_table", Row(("id", 13L), ("yz_project_id", 1L), ("delete_no", DateTime.UtcNow)));
        var business = CandidateBusiness(f);
        var before = f.Snapshot();
        var draft = await Options("", "11");
        Assert.True(draft.Supported);
        Assert.Contains(draft.Fields, field => field.Value == "name");
        Assert.Equal(new[] { "id", "name" }, draft.DisplayFields.Select(field => field.Value));
        Assert.Equal("id", draft.DisplayFields[0].Text);
        Assert.False(draft.KeepDisplayFieldInput);
        Assert.False((await Options("999", "11")).Supported);
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() => Options("", "12"));
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() => Options("", "13"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(new { configColumnId = "", tableId = "11" })));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(new { configColumnId = "", tableId = "11", columnForm = "true" })));
        Assert.Equal(before, f.Snapshot());

        Task<ListOptionDetailFields> Options(string configColumnId, string tableId) =>
            business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(new { configColumnId, tableId, columnForm = true }));
    }

    /// <summary>主显示候选服从实际字典页开放的字段，复杂字典保留原有名称配置。</summary>
    [Fact]
    public async Task Candidate_list_display_fields_use_the_published_target()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Add("config_column", Row(("id", 163L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "short_name"), ("name", "简称"), ("logical_type", "string")));
        f.Add("config_column", Row(("id", 164L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "password"), ("name", "不可选"), ("logical_type", "string")));
        var business = CandidateBusiness(f);
        var options = await Options();
        Assert.Equal(new[] { "id", "name" }, options.DisplayFields.Select(field => field.Value));
        Assert.Contains(options.Fields, field => field.Value == "short_name");
        Assert.DoesNotContain(options.DisplayFields, field => field.Value == "password");
        Assert.False(options.KeepDisplayFieldInput);

        AddSelectionProjection(f, 71, 32, 163);
        options = await Options();
        Assert.Contains(new ListOptionDetailField("short_name", "简称"), options.DisplayFields);

        f.Add("config_column", Row(("id", 165L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "linked_title"), ("logical_type", "string"), ("is_join_column", 1)));
        Assert.True((await Options()).KeepDisplayFieldInput);

        Task<ListOptionDetailFields> Options() => business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(
            new { configColumnId = "", tableId = "11", columnForm = true, pageControlDetail = """{"pageId":"32"}""" }));
    }

    /// <summary>页级辅助字段候选与配置保存解析同一个目标页，并保留旧数字 ID 的精度。</summary>
    [Fact]
    public async Task Candidate_list_option_detail_resolves_the_actual_page_override()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Add("config_page", Row(("id", 9007199254740993L), ("yz_project_id", 1L), ("config_table_id", 11L)));
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = "{}";
        source["link_config_table_id"] = null;
        f.Add("config_column", Row(("id", 163L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "department_code"), ("name", "部门编号"), ("logical_type", "string")));
        var business = CandidateBusiness(f);
        var before = f.Snapshot();

        var result = await Options("""{"pageId":"32"}""");
        Assert.True(result.Supported);
        Assert.Contains(new ListOptionDetailField("department_code", "部门编号"), result.Fields);
        Assert.Equal(result.Fields, (await Options("""{"pageId":9007199254740993}""")).Fields);
        // 原始明细只供解析目标页，其余配置不能改写候选目标表或排序。
        Assert.Equal(result.Fields, (await Options("""{"pageId":"32","tableId":"10","orderBy":"invalid order"}""")).Fields);
        Assert.Equal(before, f.Snapshot());

        foreach (var invalid in new[] { """{"pageId":"33"}""", """{"pageId":"34"}""", """{"pageId":{}}""" })
            await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() => Options(invalid));
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() =>
            Options("""{"pageId":"30"}""", "11"));

        // 显式清空与省略不同：清空表级旧目标页后仍按真实声明表加载候选。
        f.Get("config_column", 20)["control_detail"] = """{"tableId":"11","pageId":"34"}""";
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() => Options("{}"));
        Assert.Equal(result.Fields, (await Options("""{"pageId":""}""")).Fields);
        Assert.Equal(result.Fields, (await Options("""{"pageId":null}""")).Fields);

        Task<ListOptionDetailFields> Options(string pageControlDetail, string tableId = "") =>
            business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(new { configColumnId = "20", tableId, pageControlDetail }));
    }

    /// <summary>选择器把候选 ID 与物理表名成对传回，换表仍走原候选及页面保存校验。</summary>
    [Fact]
    public async Task Candidate_list_option_detail_switches_the_table_with_its_matching_name()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = """{"tableId":"10","table":"actual_table","nameField":"name"}""";
        source["link_config_table_id"] = null;
        var business = CandidateBusiness(f);
        var target = Assert.Single(await business.TablesAsync(JsonSerializer.SerializeToElement(new { })), row => row.Id == "11");
        var before = f.Snapshot();

        // 漏传新表名会混入原字段表名，故意传错时继续拒绝。
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() => Options(target.Id, ""));
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() => Options(target.Id, "actual_table"));
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() => Options("10", "actual_table", """{"pageId":"32"}"""));

        var result = await Options(target.Id, target.TableName!);
        Assert.True(result.Supported);
        Assert.Contains(result.Fields, field => field.Value == "name");
        Assert.Equal(before, f.Snapshot());

        var edited = JsonSerializer.Serialize(new { tableId = target.Id, table = target.TableName });
        var patch = new Dictionary<string, object?> { ["control_detail"] = edited };
        await f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });
        Assert.Equal(edited, SqlRowStore.Text(f.Get("config_page_column", 40), "control_detail"));

        Task<ListOptionDetailFields> Options(string tableId, string table, string pageControlDetail = "{}") =>
            business.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(new { configColumnId = "20", tableId, table, pageControlDetail }));
    }

    /// <summary>字段和页面都只声明目标页时，辅助字段只随同一张实际字典继承。</summary>
    [Fact]
    public async Task Page_list_option_detail_follows_the_table_behind_the_target_page()
    {
        using var f = new Fixture();
        AddSelectionTargets(f);
        f.Add("config_table", Row(("id", 12L), ("yz_project_id", 1L), ("table_name", "another_dictionary")));
        f.Add("config_page", Row(("id", 35L), ("yz_project_id", 1L), ("config_table_id", 11L), ("type", 1)));
        f.Add("config_page", Row(("id", 42L), ("yz_project_id", 1L), ("config_table_id", 12L), ("type", 1)));
        f.Add("config_column", Row(("id", 163L), ("yz_project_id", 1L), ("config_table_id", 11L),
            ("column_name", "department_code"), ("logical_type", "string")));
        f.Add("config_column", Row(("id", 164L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "name"), ("logical_type", "string")));
        f.Add("config_column", Row(("id", 165L), ("yz_project_id", 1L), ("config_table_id", 12L),
            ("column_name", "reference_code"), ("logical_type", "string")));
        AddSelectionProjection(f, 71, 35, 62);
        AddSelectionProjection(f, 72, 42, 164);
        var source = f.Get("config_column", 20);
        source["control_kind"] = "List";
        source["control_detail"] = """{"pageId":"32","optionDetailField":"department_code","optionDetailInFilter":true}""";
        source["link_config_table_id"] = null;
        source["link_config_page_id"] = null;

        var candidates = CandidateBusiness(f);
        Assert.Equal("department_code", (await Options("35")).InheritedOptionDetailField);
        Assert.Equal("", (await Options("42")).InheritedOptionDetailField);
        await Save("""{"pageId":"35"}""");
        await Save("""{"pageId":"42"}""");
        await Save("""{"pageId":"42","optionDetailField":"reference_code"}""");
        await Save("""{"pageId":"35","optionDetailField":""}""");
        var before = f.Snapshot();
        await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() =>
            Save("""{"pageId":"42","optionDetailField":"department_code"}"""));
        Assert.Equal(before, f.Snapshot());

        Task<ListOptionDetailFields> Options(string pageId) => candidates.OptionDetailFieldsAsync(JsonSerializer.SerializeToElement(
            new { configColumnId = "20", pageControlDetail = JsonSerializer.Serialize(new { pageId }) }));
        Task<bool> Save(string detail) => f.Session.InTransactionAsync(async () =>
        {
            var patch = new Dictionary<string, object?> { ["control_detail"] = detail };
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });
    }

    /// <summary>原页面保存接收编辑器还原的字符串长 ID，并保留未修改的历史配置。</summary>
    [Fact]
    public async Task Page_list_detail_accepts_exact_legacy_identifiers_as_strings()
    {
        using var f = new Fixture();
        const long tableId = long.MaxValue, pageId = 9007199254740993L;
        f.Add("config_table", Row(("id", tableId), ("yz_project_id", 1L), ("table_name", "department")));
        f.Add("config_page", Row(("id", pageId), ("yz_project_id", 1L), ("config_table_id", tableId), ("type", 1)));
        f.Add("config_column", Row(("id", 62L), ("yz_project_id", 1L), ("config_table_id", tableId),
            ("column_name", "name"), ("logical_type", "string")));
        f.Add("config_column", Row(("id", 63L), ("yz_project_id", 1L), ("config_table_id", tableId),
            ("column_name", "code"), ("logical_type", "string")));
        AddSelectionProjection(f, 70, pageId, 62);
        f.Get("config_column", 20)["control_kind"] = "List";
        const string original = """{"pageId":9007199254740993,"tableId":9223372036854775807,"orderBy":null,"future":{"pageId":7}}""";
        f.Get("config_page_column", 40)["control_detail"] = original;
        const string edited = """{"pageId":"9007199254740993","tableId":"9223372036854775807","orderBy":null,"future":{"pageId":7},"optionDetailField":"code"}""";
        var patch = new Dictionary<string, object?> { ["control_detail"] = edited };
        await f.Session.InTransactionAsync(async () =>
        {
            Assert.Equal(1, await f.Store.UpdateAsync("config_page_column", 40, patch));
            await f.Observer.BeforeCommitAsync(f.Context("config_page_column", 40, patch));
            return true;
        });

        Assert.Equal(edited, SqlRowStore.Text(f.Get("config_page_column", 40), "control_detail"));
    }

    /// <summary>投影不允许省略父级归属检查，跨项目、墓碑或缺失父表仍整体拒绝。</summary>
    [Theory]
    [InlineData("foreign")][InlineData("deleted")][InlineData("missing")]
    public async Task Candidate_control_metadata_keeps_parent_rejection_with_narrow_reads(string kind)
    {
        using var f=new Fixture();
        if(kind=="foreign")f.Get("config_table",10)["yz_project_id"]=2L;
        else if(kind=="deleted")f.Get("config_table",10)["delete_no"]=DateTime.UtcNow;
        else f.Provider.Rows["config_table"].Clear();
        var before=f.Snapshot();await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>CandidateBusiness(f).ControlMetadataAsync(JsonSerializer.SerializeToElement(new{id="20"})));
        Assert.Equal(before,f.Snapshot());Assert.Equal(1,f.Provider.Rollbacks);
    }

    /// <summary>非法列或表达式在返回任何异步数据库工作前同步拒绝，不允许空投影退化为整行。</summary>
    [Theory]
    [InlineData("empty")][InlineData("duplicate")][InlineData("unknown")][InlineData("expression")]
    [InlineData("wildcard")][InlineData("case")][InlineData("filter")][InlineData("table")][InlineData("null")]
    public void Candidate_projection_rejects_invalid_columns_before_database_work(string kind)
    {
        using var f=new Fixture();IReadOnlyList<string> columns=kind switch
        {
            "empty"=>[],"duplicate"=>["id","id"],"unknown"=>["unknown_column"],"expression"=>["id AS other"],
            "wildcard"=>["*"],"case"=>["ID"],"null"=>null!,_=>["id"]
        };
        var filters=kind=="filter"?new Dictionary<string,object?>{{"unknown_filter",1L}}:null;
        if(kind is "filter" or "table")Assert.Throws<InvalidOperationException>(()=>{_ = f.Store.ReadProjectedAsync(kind=="table"?"unknown_table":"config_table",columns,filters);});
        else if(kind=="null")Assert.Throws<ArgumentNullException>(()=>{_ = f.Store.ReadProjectedAsync("config_table",columns);});
        else Assert.Throws<ArgumentException>(()=>{_ = f.Store.ReadProjectedAsync("config_table",columns);});
        Assert.Empty(f.Provider.Reads);Assert.Empty(f.Provider.Commands);
    }

    /// <summary>取消先于列检查或连接；已有全实体与锁读入口继续返回完整发布物理列。</summary>
    [Fact]
    public async Task Candidate_projection_does_not_change_original_complete_reads_or_write_locks()
    {
        using var f=new Fixture();using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(()=>{_ = f.Store.ReadProjectedAsync("config_column",["id"],cancellationToken:cancellation.Token);});
        Assert.Empty(f.Provider.Commands);
        var expected=Metarill.Core.Metadata.MetadataStoragePolicy.ForTable(f.Registry.Platform,f.Registry.Platform.ConfigTables.Single(table=>table.TableName=="config_column")).PhysicalColumns.Select(column=>column.ColumnName).Order(StringComparer.Ordinal).ToArray();
        var full=Assert.Single(await f.Store.ReadAsync("config_column"));Assert.Equal(expected,full.Keys.Order(StringComparer.Ordinal));
        await f.Session.InTransactionAsync(async()=>
        {
            var locked=Assert.Single(await f.Store.ReadForUpdateAsync("config_column",new Dictionary<string,object?>{{"id",20L}}));
            Assert.Equal(expected,locked.Keys.Order(StringComparer.Ordinal));return true;
        });
        Assert.Null(f.Provider.Reads[0].Transaction);Assert.NotNull(f.Provider.Reads[1].Transaction);Assert.EndsWith(" FOR UPDATE",f.Provider.Reads[1].Sql);
    }

    /// <summary>原默认单选类型与坏控件类型的参数前检保持，不能因投影切换扩大候选。</summary>
    [Fact]
    public async Task Candidate_pages_default_type_and_invalid_kind_contract_are_preserved()
    {
        using var f=new Fixture();f.Get("config_page",30)["type"]=1;
        var business=CandidateBusiness(f);Assert.Equal("30",Assert.Single(await business.PagesAsync(JsonSerializer.SerializeToElement(new{}))).Id);
        f.Provider.Reads.Clear();f.Provider.Commands.Clear();
        foreach(var request in new[]{JsonSerializer.SerializeToElement(new{controlKind="List"}),JsonSerializer.SerializeToElement(new{controlKind=2})})
            await Assert.ThrowsAsync<InvalidOperationException>(()=>business.PagesAsync(request));
        Assert.Empty(f.Provider.Commands);
    }

    /// <summary>只构造原有工作台依赖，不替换被测业务的认证或查询入口。</summary>
    private static ConfigurationCandidatesBusiness CandidateBusiness(Fixture f)
    {
        var metadata=new MetadataRepository(f.Store,f.Registry);
        var guard=new SecurityRealmMutationGuard(f.Store,f.Registry,f.Authorization,
            new(f.Store,f.Registry,new PlatformSecurityCurrentResources(f.Store,metadata),new PlatformSecurityCurrentSessionPolicy(f.Store)));
        return new(f.Store,metadata,f.Registry,f.Authorization,new(f.Store,f.Registry,f.Authorization,guard));
    }
    /// <summary>断言SQL字段的反引号仅用于本固定MySQL夹具，不参与产品SQL生成。</summary>
    private static string QuoteCandidate(string name)=>"`"+name+"`";
}
