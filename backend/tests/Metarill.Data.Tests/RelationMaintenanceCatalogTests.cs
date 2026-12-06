using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Metarill.Data.Schema;
using Xunit;
namespace Metarill.Data.Tests;

/// <summary>维护计划必须来自宿主发布模型，失败在发出任何数据库写入前暴露。</summary>
public sealed class RelationMaintenanceCatalogTests
{
    /// <summary>原下拉六字段与运行时冻结值保持，后续目录修改不能改变当前维护目标。</summary>
    [Fact]
    public void Published_table_options_are_frozen_and_keep_original_shape()
    {
        var model=Catalog();var plan=RelationMaintenanceCatalog.Compile(model);var option=Assert.Single(plan.Tables);Assert.Equal("source",option.Id);Assert.Equal(option.Id,option.Value);Assert.Equal("来源（maintenance_source）",option.Name);Assert.Equal(option.Name,option.Text);Assert.Equal("来源",option.RawName);model.ConfigTables[0].TableName="changed_after_compile";model.ConfigTables[0].Name="改名";Assert.Equal("maintenance_source",Assert.Single(plan.Tables).TableName);Assert.Equal(64,plan.Fingerprint.Length);
    }
    /// <summary>普通单级／多级路径与R0中间节点共享读取编译器，不依赖旧缓存物理列。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Scalar_and_nonredundant_intermediate_plans_compile(bool intermediate)
    {
        var model=Catalog();if(intermediate){model.ConfigTables[1].IsRongyu=0;var name=model.ConfigColumns.Single(column=>column.Id=="target_name");name.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("company.name");model.ConfigTables.Add(new(){Id="company",TableName="maintenance_company",IsRongyu=1});AddBasics(model,"company");model.ConfigColumns.Add(new(){Id="target_company",ConfigTableId="target",ColumnName="company_id",LogicalType="int64",LinkConfigTableId="company"});model.ConfigColumns.Add(new(){Id="company_name",ConfigTableId="company",ColumnName="name",LogicalType="string",ColumnLength="100"});}
        var plan=RelationMaintenanceCatalog.Compile(model);using var database=Offline();using var cancellation=new CancellationTokenSource();cancellation.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new RelationMaintenanceExecutor(database).BackfillAsync(plan,"source",cancellation.Token));
    }

    /// <summary>原路径保存过首尾空白及大小写混写，查询和回填仍须绑定实际配置的列。</summary>
    [Theory]
    [InlineData("\t TaRgEt.NaMe \r\n")]
    [InlineData(" TaRgEt_Id.NaMe\t")]
    public void Ordinary_join_path_uses_legacy_outer_trim_and_declared_columns(string path)
    {
        var model = Catalog();
        model.ConfigColumns.Single(column => column.Id == "cache").Extra["columnFullName"] =
            JsonSerializer.SerializeToElement(path);

        var maintenance = RelationMaintenanceCatalog.Compile(model);
        var refresh = maintenance.Plans["source"];
        Assert.Null(refresh.Error);
        var field = Assert.Single(refresh.Fields);
        Assert.Equal(path, field.Path);
        Assert.Equal("target_id", field.Relation);
        Assert.Equal("maintenance_target", field.TargetTable);
        Assert.Equal("name", field.TargetColumn);
        Assert.Contains("target_name", maintenance.MixedSourceColumns["maintenance_source"]);
        Assert.Contains("maintenance_target", maintenance.MixedTargets);

        model.ConfigTables.Single(table => table.Id == "source").IsRongyu = 0;
        var read = MySqlNonRedundantReadCompiler.Compile(model, "source", ["target_name"]);
        Assert.Equal("name", read.Origins["target_name"].Column);
    }

    /// <summary>只接受路径外围空白，内部空白及未声明的字段仍拒绝发布。</summary>
    [Theory]
    [InlineData(" target .name ")]
    [InlineData(" target. name ")]
    [InlineData(" target.missing ")]
    public void Ordinary_join_path_rejects_invalid_members(string path)
    {
        var model = Catalog();
        model.ConfigColumns.Single(column => column.Id == "cache").Extra["columnFullName"] =
            JsonSerializer.SerializeToElement(path);
        var refresh = RelationMaintenanceCatalog.Compile(model).Plans["source"];
        Assert.NotNull(refresh.Error);
        Assert.Null(refresh.Read);
    }

    /// <summary>普通标量可作为联接 ID 的终点。只有目标关联 ID 才能为来源显示副列提供回填值。</summary>
    [Theory]
    [InlineData("id", 1)]
    [InlineData("id", 0)]
    [InlineData("reference_no", 1)]
    [InlineData("reference_no", 0)]
    public void Joined_id_copies_a_scalar_without_a_display_companion(string terminal, int targetStorage)
    {
        var model = Catalog();
        var owner = model.ConfigTables.Single(table => table.Id == "source");
        model.ConfigTables.Single(table => table.Id == "target").IsRongyu = targetStorage;
        model.ConfigColumns.Add(new() { Id = "target_number", ConfigTableId = "target", ColumnName = "reference_no", LogicalType = "int64" });
        var joined = new ColumnMetadata
        {
            Id = "copied_target", ConfigTableId = owner.Id, ColumnName = "copied_target_id", LogicalType = "int64",
            Extra = new()
            {
                ["isJoinColumn"] = JsonSerializer.SerializeToElement(1),
                ["columnFullName"] = JsonSerializer.SerializeToElement("target." + terminal)
            }
        };
        model.ConfigColumns.Add(joined);
        model.ConfigColumns.Add(new()
        {
            Id = "copied_label", ConfigTableId = owner.Id, ColumnName = "copied_target_name", LogicalType = "string", ColumnLength = "100"
        });

        NonRedundantReads.RequireJoinProjection(model, owner, joined);
        var maintenance = RelationMaintenanceCatalog.Compile(model);
        var plan = maintenance.Plans[owner.Id];
        Assert.Null(plan.Error);
        var field = Assert.Single(plan.Fields, item => item.Name == joined.ColumnName);
        Assert.Equal(terminal, field.TargetColumn);
        Assert.Equal("target_id", field.Relation);
        Assert.Contains(plan.Fields, item => item.Name == "target_name");
        Assert.DoesNotContain(plan.Read!.Outputs, item => item == "copied_target_name");
        Assert.Contains(maintenance.Mixed.Consumers.Single(item => item.Table.Option.TableName == owner.TableName).Read.Reverse,
            dependency => dependency.TargetTable == "maintenance_target" &&
                dependency.Outputs.TryGetValue(joined.ColumnName, out var output) && output.Contains(terminal));
    }

    /// <summary>固定字典条件引用持久联接副本时，仍逐层核对实际字段、归属和敏感终点。</summary>
    [Theory]
    [InlineData("\t TaRgEt.NaMe \r\n", "name", true)]
    [InlineData(" TaRgEt.PaSsWoRd ", "password", false)]
    [InlineData(" TaRgEt. NaMe ", "name", false)]
    public void Stored_dictionary_condition_resolves_declared_path_without_exposing_sensitive_fields(
        string path, string terminal, bool allowed)
    {
        var model = Catalog();
        foreach (var table in model.ConfigTables) table.YzProjectId = model.YzProjectId;
        var foreign = model.ConfigColumns.Single(column => column.Id == "foreign");
        foreign.ControlKind = "List";
        foreign.ControlDetail = """{"tableId":"target","nameField":"name"}""";
        model.ConfigColumns.Single(column => column.Id == "target_name").ColumnName = terminal;
        var cache = model.ConfigColumns.Single(column => column.Id == "cache");
        cache.Extra["columnFullName"] = JsonSerializer.SerializeToElement(path);

        Assert.Equal(allowed, ProjectScopedSingleRelationTarget.IsStoredConditionCache(model,
            model.ConfigTables.Single(table => table.Id == "source"), cache));
    }

    /// <summary>联接 ID 两端分别配置显示列。目标的同名旧列不能被误读为当前标签。</summary>
    [Theory]
    [InlineData(1, "title", "maintenance_target", "company_title", true, false)]
    [InlineData(0, "title", "maintenance_company", "title", true, false)]
    [InlineData(1, "id", null, null, true, false)]
    [InlineData(1, "title", "maintenance_target", "company_title", false, false)]
    [InlineData(0, "title", "maintenance_company", "title", false, false)]
    [InlineData(1, "id", null, null, false, false)]
    [InlineData(1, "ID", null, null, true, false)]
    [InlineData(1, " Id ", null, null, true, false)]
    [InlineData(1, "ID", null, null, false, false)]
    [InlineData(0, " Id ", null, null, false, false)]
    [InlineData(1, "title", "maintenance_target", "company_title", false, true)]
    [InlineData(1, "title", "maintenance_target", "company_title", true, false, true)]
    [InlineData(0, "title", "maintenance_company", "title", true, false, true)]
    public void Joined_id_companion_uses_the_target_columns_own_display(int targetStorage, string display,
        string? labelTable, string? labelColumn, bool explicitCompanion, bool nested, bool legacySourceDisplay = false)
    {
        var model = Catalog();
        model.ConfigTables.Single(table => table.Id == "target").IsRongyu = targetStorage;
        model.ConfigTables.Add(new() { Id = "company", TableName = "maintenance_company", IsRongyu = 1 });
        AddBasics(model, "company");
        model.ConfigColumns.AddRange([
            new() { Id = "source_company", ConfigTableId = "source", ColumnName = "target_company_id",
                ControlKind = "List", ControlDetail = JsonSerializer.Serialize(new { nameField = legacySourceDisplay ? "NAME" : "name" }), LogicalType = "int64", LinkConfigTableId = "company",
                Extra = new() { ["isJoinColumn"] = JsonSerializer.SerializeToElement(1), ["columnFullName"] = JsonSerializer.SerializeToElement("target.company_id") } },
            new() { Id = "source_label", ConfigTableId = "source", ColumnName = "target_company_name", LogicalType = "string", ColumnLength = "100" },
            new() { Id = "target_company", ConfigTableId = "target", ColumnName = "company_id", ControlKind = "SelectPage",
                ControlDetail = JsonSerializer.Serialize(new { nameField = display }), LogicalType = "int64", LinkConfigTableId = "company" },
            new() { Id = "target_old_label", ConfigTableId = "target", ColumnName = "company_name", LogicalType = "string", ColumnLength = "100" },
            new() { Id = "target_company_label", ConfigTableId = "target", ColumnName = "company_title", LogicalType = "string", ColumnLength = "100" },
            new() { Id = "company_title", ConfigTableId = "company", ColumnName = "title", LogicalType = "string", ColumnLength = "100" }
        ]);
        if (targetStorage == 0)
            model.ConfigColumns.RemoveAll(column => column.Id == "target_company_label");
        if (nested)
        {
            model.ConfigColumns.RemoveAll(column => column.Id == "target_company_label");
            var middle = model.ConfigColumns.Single(column => column.Id == "target_company");
            middle.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
            middle.Extra["columnFullName"] = JsonSerializer.SerializeToElement("department.company_id");
            model.ConfigTables.Add(new() { Id = "department", TableName = "maintenance_department", IsRongyu = 1 });
            AddBasics(model, "department");
            model.ConfigColumns.AddRange([
                new() { Id = "target_department", ConfigTableId = "target", ColumnName = "department_id",
                    LogicalType = "int64", LinkConfigTableId = "department" },
                new() { Id = "department_company", ConfigTableId = "department", ColumnName = "company_id",
                    ControlKind = "List", ControlDetail = """{"nameField":"title"}""", LogicalType = "int64", LinkConfigTableId = "company" },
                new() { Id = "department_title", ConfigTableId = "department", ColumnName = "company_title",
                    LogicalType = "string", ColumnLength = "100" }
            ]);
        }
        if (!explicitCompanion)
        {
            model.ConfigColumns.RemoveAll(column => column.Id == "source_label");
            var schema = MySqlSchemaPlanner.Compile(model, "joined_display");
            var fields = schema.Tables.Single(table => table.Name == "maintenance_source").Columns;
            if (labelTable is null)
                Assert.DoesNotContain(fields, field => field.Name == "target_company_name");
            else
                Assert.Equal("varchar(100)", Assert.Single(fields, field => field.Name == "target_company_name").StoreType);
        }
        var owner = model.ConfigTables.Single(table => table.Id == "source");
        var selected = model.ConfigColumns.Single(column => column.Id == "source_company");
        var expectedSync = labelTable is null ? new[] { "target_company_id" } : ["target_company_id", "target_company_name"];
        Assert.Equal(expectedSync, RelationStorageColumns.SelectPhysicalOperationColumns(model, owner, selected, false).Select(field => field.ColumnName));
        Assert.Equal(!explicitCompanion ? expectedSync : ["target_company_id"],
            RelationStorageColumns.SelectPhysicalOperationColumns(model, owner, selected, true).Select(field => field.ColumnName));

        var catalog = RelationMaintenanceCatalog.Compile(model);
        var plan = catalog.Plans["source"];
        Assert.Null(plan.Error);
        Assert.Contains(plan.Fields, field => field.Name == "target_company_id" && field.TargetColumn == "company_id");
        if (labelTable is null)
        {
            Assert.DoesNotContain(plan.Fields, field => field.Name == "target_company_name");
            return;
        }
        var companion = Assert.Single(plan.Fields, field => field.DisplayOf == "target_company_id");
        Assert.Equal("target_company_name", companion.Name);
        Assert.Equal("target.company_title", companion.Path);
        Assert.Equal(labelTable, companion.TargetTable);
        Assert.Equal(labelColumn, companion.TargetColumn);
        if (legacySourceDisplay)
        {
            var preview = MySqlNonRedundantReadCompiler.CompileJoinRefresh(model, owner.Id, selected.ColumnName);
            var origin = preview.Origins[companion.Name];
            Assert.Equal(labelTable, origin.Table);
            Assert.Equal(labelColumn, origin.Column);
        }
        Assert.Contains(catalog.Mixed.Consumers.Single(item => item.Table.Option.TableName == "maintenance_source").Read.Reverse,
            dependency => dependency.TargetTable == labelTable &&
                dependency.Outputs.TryGetValue(companion.Name, out var fields) && fields.Contains(labelColumn!));
        if (nested)
        {
            // 下层实际名称变更先刷新中间表，上层仍按中间表的物理副列反查。
            Assert.Contains(catalog.Mixed.Consumers.Single(item => item.Table.Option.TableName == "maintenance_target").Read.Reverse,
                dependency => dependency.TargetTable == "maintenance_department" &&
                    dependency.Outputs.TryGetValue("company_title", out var fields) && fields.Contains("company_title"));

            var middle = model.ConfigTables.Single(table => table.Id == "target");
            middle.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
            Assert.DoesNotContain(RelationStorageColumns.ForTable(model, owner), field => field.ColumnName == "target_company_name");
            middle.Extra.Remove("scopeKind");
            var department = model.ConfigColumns.Single(column => column.Id == "department_company");
            department.Extra["isJoinColumn"] = JsonSerializer.SerializeToElement(1);
            department.Extra["columnFullName"] = JsonSerializer.SerializeToElement("middle.company_id");
            model.ConfigColumns.RemoveAll(column => column.Id == "department_title");
            model.ConfigColumns.Add(new() { Id = "department_middle", ConfigTableId = "department", ColumnName = "middle_id",
                LogicalType = "int64", LinkConfigTableId = "target" });
            Assert.DoesNotContain(RelationStorageColumns.ForTable(model, owner), field => field.ColumnName == "target_company_name");
        }
    }
    /// <summary>字符串外键先走目标主键，再以原字节条件确认，数字外键保留直接相等。</summary>
    [Theory]
    [InlineData("string")]
    [InlineData("int64")]
    public void Scalar_refresh_keeps_exact_equality_with_indexable_lookup(string type)
    {
        var model=Catalog();
        var relation=model.ConfigColumns.Single(column=>column.Id=="foreign");
        relation.LogicalType=type;
        if(type=="string")relation.ColumnLength="50";
        var catalog=RelationMaintenanceCatalog.Compile(model);
        var from=catalog.Plans["source"].Read!.FromForFields(["target_name"]);
        Assert.Contains(".`yz_project_id`=@project_scope_number",from);
        Assert.Contains(".`delete_no` IS NULL",from);
        if(type=="string")
        {
            Assert.Contains(".`id`=CASE WHEN REGEXP_LIKE(CONCAT(",from);
            Assert.Contains("'^(0|-?[1-9][0-9]{0,18})#$'",from);
            Assert.Contains("AS DECIMAL(20,0)) END AND BINARY CAST(",from);
            Assert.Contains(".`id` AS CHAR)=BINARY ",from);
        }
        else
        {
            Assert.Contains(".`id`=b.`target_id`",from);
            Assert.DoesNotContain("REGEXP_LIKE",from);
        }
    }

    /// <summary>叶子可恢复宽扫描，新增下游后必须由同一冻结传播目录识别。</summary>
    [Fact]
    public void Leaf_scope_changes_when_its_cache_becomes_a_downstream_input()
    {
        var model=Catalog();
        Assert.False(RelationMaintenanceCatalog.Compile(model).HasDownstreamCaches("maintenance_source"));
        model.ConfigTables.Add(new(){Id="child",TableName="maintenance_child",IsRongyu=1});
        AddBasics(model,"child");
        model.ConfigColumns.AddRange([
            new(){Id="child_foreign",ConfigTableId="child",ColumnName="source_id",LogicalType="int64",LinkConfigTableId="source"},
            new(){Id="child_cache",ConfigTableId="child",ColumnName="source_name",LogicalType="string",ColumnLength="100",
                Extra=new(){{"isJoinColumn",JsonSerializer.SerializeToElement(1)},{"columnFullName",JsonSerializer.SerializeToElement("source.target_name")}}}
        ]);
        var catalog=RelationMaintenanceCatalog.Compile(model);
        Assert.True(catalog.HasDownstreamCaches("maintenance_source"));
        Assert.False(catalog.HasDownstreamCaches("maintenance_child"));
        model.ConfigTables.Clear();
        model.ConfigColumns.Clear();
        Assert.True(catalog.HasDownstreamCaches("maintenance_source"));
    }

    /// <summary>包预算按 UTF-8 字节及转义上限，超出时不能把多条合法写入拼成一条。</summary>
    [Fact]
    public void Text_batch_rejects_large_payload_and_non_string_values()
    {
        const string field="name";
        static RelationRowPatch Patch(long id,object? value)=>new(id,new Dictionary<string,object?>{{"name",value}});
        Assert.True(RelationMaintenanceExecutor.FitsTextBatch([Patch(1,"新名"),Patch(2,null)],field,4096));
        Assert.False(RelationMaintenanceExecutor.FitsTextBatch([Patch(1,new string('名',500)),Patch(2,new string('名',500))],field,4096));
        Assert.False(RelationMaintenanceExecutor.FitsTextBatch([Patch(1,123L),Patch(2,null)],field,4096));
    }

    /// <summary>同一表任何不支持字段必须拒绝整表，不能只执行可编译字段。</summary>
    [Theory][InlineData("missingPath")][InlineData("virtual")][InlineData("mismatch")][InlineData("project")][InlineData("credential")][InlineData("conflict")]
    public async Task Invalid_member_rejects_whole_table_before_connection(string kind)
    {
        var model=Catalog();var name=model.ConfigColumns.Single(column=>column.Id=="cache");if(kind=="missingPath")name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("unknown.name");if(kind=="virtual")name.IsVirtualColumn=1;if(kind=="mismatch")name.LogicalType="int64";if(kind=="project")model.ConfigColumns.RemoveAll(column=>column.Id=="target_project");if(kind=="credential"){model.ConfigColumns.Single(column=>column.Id=="target_name").ColumnName="password";name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("target.password");}if(kind=="conflict")model.ConfigColumns.Single(column=>column.Id=="foreign").ControlDetail="{\"tableId\":\"target\",\"table\":\"wrong\"}";
        var plan=RelationMaintenanceCatalog.Compile(model);using var database=Offline();await Assert.ThrowsAsync<NotSupportedException>(()=>new RelationMaintenanceExecutor(database).BackfillAsync(plan,"source"));
    }
    /// <summary>非冗余表不出现在维护下拉，不能通过伪造表ID写入。</summary>
    [Fact]
    public async Task Nonredundant_or_unknown_table_cannot_be_selected()
    {
        var plan=RelationMaintenanceCatalog.Compile(Catalog());using var database=Offline();await Assert.ThrowsAsync<ArgumentException>(()=>new RelationMaintenanceExecutor(database).BackfillAsync(plan,"target"));await Assert.ThrowsAsync<ArgumentException>(()=>new RelationMaintenanceExecutor(database).BackfillAsync(plan,"source;DROP"));
    }
    /// <summary>整表没有派生列时沿原零结果返回，不建立数据库连接或启动自动修改结构。</summary>
    [Fact]
    public async Task Empty_table_returns_original_zero_result_without_database()
    {
        var model=Catalog();model.ConfigColumns.RemoveAll(column=>column.Id=="cache");var plan=RelationMaintenanceCatalog.Compile(model);using var database=Offline();var result=await new RelationMaintenanceExecutor(database).BackfillAsync(plan,"source");Assert.Equal(0,result.JoinColumnCount);Assert.Equal(0,result.AffectedRows);Assert.Empty(result.Details);Assert.Equal("maintenance_source",result.TableName);
    }
    /// <summary>测试结构仅含两个实体；数据访问必须在取消／拒绝前保持离线。</summary>
    private static DatabaseSession Offline()=>new(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused"});
    internal static MetadataCatalog Catalog()
    {
        var model=new MetadataCatalog{YzProjectId="54",ConfigTables=[new(){Id="source",TableName="maintenance_source",Name="来源",IsRongyu=1},new(){Id="target",TableName="maintenance_target",IsRongyu=0}]};AddBasics(model,"source");AddBasics(model,"target");model.ConfigColumns.AddRange([new(){Id="foreign",ConfigTableId="source",ColumnName="target_id",LogicalType="int64",LinkConfigTableId="target"},new(){Id="cache",ConfigTableId="source",ColumnName="target_name",LogicalType="string",ColumnLength="100",Extra=new(){{"isJoinColumn",JsonSerializer.SerializeToElement(1)},{"columnFullName",JsonSerializer.SerializeToElement("target.name")}}},new(){Id="target_name",ConfigTableId="target",ColumnName="name",LogicalType="string",ColumnLength="100"}]);return model;
    }
    /// <summary>每一层独立保留真实项目和软删物理列。</summary>
    private static void AddBasics(MetadataCatalog model,string table)=>model.ConfigColumns.AddRange([new(){Id=table+"_id",ConfigTableId=table,ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id=table+"_project",ConfigTableId=table,ColumnName="yz_project_id",LogicalType="int64"},new(){Id=table+"_delete",ConfigTableId=table,ColumnName="delete_no",LogicalType="datetime"}]);
}
