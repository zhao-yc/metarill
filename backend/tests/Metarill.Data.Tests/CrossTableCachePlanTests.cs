using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Data.Relations;
using Xunit;
namespace Metarill.Data.Tests;

/// <summary>跨表辅助名称由明确控制列／层位证明，标量缓存不冒充多值回填。</summary>
public sealed class CrossTableCachePlanTests
{
    /// <summary>字符串或整数槽及默认／自定义物理名称共享冻结传播和整表回填。</summary>
    [Theory][InlineData("string","name")][InlineData("int64","name")][InlineData("string","caption")][InlineData("int64","caption")]
    public async Task Physical_cross_names_compile_scalar_maintenance_without_arrays(string type,string field)
    {
        var c=Catalog(type,field);var before=JsonSerializer.Serialize(c);var bindings=Definitions(c);var p=RelationMaintenanceCatalog.Compile(c,bindings);Assert.Equal(64,RelationMutationPlan.Compile(c,bindings).Fingerprint.Length);Assert.Contains(p.Tables,x=>x.Id=="source");Assert.DoesNotContain("source",p.MixedSourceColumns.Keys);Assert.Equal(before,JsonSerializer.Serialize(c));using var db=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused"});using var ct=new CancellationTokenSource();ct.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new RelationMaintenanceExecutor(db).BackfillAsync(p,"source",ct.Token));
    }

    /// <summary>普通主键层也必须在传播和整表维护中执行实际候选页的物理筛选。</summary>
    [Theory]
    [InlineData("country", 1, false)]
    [InlineData("area", 1, false)]
    [InlineData("place", 0, false)]
    [InlineData("country", 1, true)]
    [InlineData("area", 0, true)]
    [InlineData("country", 1, true, true)]
    [InlineData("area", 0, true, true)]
    [InlineData("place", 1, true, true)]
    public void Physical_primary_key_uses_the_published_cross_scope(string layer, int targetMode, bool global,
        bool publishedProject = false)
    {
        var catalog = Catalog("string", "caption");
        var target = catalog.ConfigTables.Single(table => table.Id == layer);
        target.IsRongyu = targetMode;
        if (global) target.Extra["scopeKind"] = JsonSerializer.SerializeToElement("global");
        catalog.YzAdminTypes.Add(new() { Id = "8", YzProjectId = catalog.YzProjectId });
        catalog.ConfigColumns.Add(new() { Id = layer + "_enabled", ConfigTableId = layer, ColumnName = "enabled", LogicalType = "bool" });
        const string candidate = "actual_dictionary";
        catalog.ConfigPages.Add(new() { Id = candidate, ConfigTableId = layer, YzProjectId = catalog.YzProjectId,
            YzAdminTypeId = "8", WhereSql = "enabled=1" + (global && !publishedProject ? "" : " AND yz_project_id=@current_yz_project_id") });
        catalog.ConfigPageColumns.Add(new() { Id = "visible_name", ConfigPageId = candidate, ConfigColumnId = layer + "_label", IsShow = 1 });
        if (layer != "country")
            catalog.ConfigPageColumns.Add(new() { Id = "visible_parent", ConfigPageId = candidate, ConfigColumnId = layer + "_parent", IsShow = 1 });
        if (!global)
            catalog.ConfigPages.Add(new() { Id = "other_dictionary", ConfigTableId = layer, YzProjectId = catalog.YzProjectId,
                YzAdminTypeId = "8", WhereSql = "enabled=0" });
        var definitions = Definitions(catalog);
        if (global)
            definitions = definitions.Select(binding => binding with {
                CrossTableGlobalPages = new Dictionary<string, string> { [layer] = candidate },
                CrossTablePageId = binding.CrossTableLevelKey == layer ? candidate : null }).ToArray();

        var plan = RelationMaintenanceCatalog.Compile(catalog, definitions);
        var mutation = Assert.Single(plan.Propagation.Bindings, item => item.Target.Name == target.TableName);
        Assert.Equal(new[] { "enabled" }, mutation.PublishedCondition?.Fields);
        Assert.Contains("enabled", mutation.DependencyFields());
        if (publishedProject)
        {
            Assert.Equal("int64", mutation.Target.ProjectType);
            Assert.Contains("yz_project_id", mutation.DependencyFields());
        }
        Assert.Equal(candidate, RelationMutationPlan.PublishedStoredCrossPageId(catalog,
            definitions.Single(binding => binding.CrossTableLevelKey == layer)));
        var table = plan.Plans["source"];
        Assert.Null(table.Error);
        var read = Assert.IsType<Metarill.Data.Queries.MySqlNonRedundantReadPlan>(table.Read);
        var join = Assert.Single(read.From.Split(" LEFT JOIN "), part => part.StartsWith("`" + target.TableName + "` ", StringComparison.Ordinal));
        Assert.Matches(@"\.\x60enabled\x60=@[A-Za-z0-9_]+", join);
        if (global && !publishedProject) Assert.DoesNotContain("yz_project_id", join);
        else Assert.Contains("`yz_project_id`=@project_scope_number", join);
        Assert.Contains("`delete_no` IS NULL", join);
        Assert.Contains(read.PhysicalReferences, reference => reference.Table == target.TableName && reference.Column.Name == "enabled");
    }
    /// <summary>维护 SQL 按每条来源的真实归属匹配目标，更新目标归属也要进入同一反向传播队列。</summary>
    [Theory]
    [InlineData("string",false)]
    [InlineData("int64",false)]
    [InlineData("string",true)]
    [InlineData("string",false,true)]
    [InlineData("string",true,true)]
    [InlineData("int64",true,true,0)]
    [InlineData("string",false,false,1,true)]
    [InlineData("int64",true,true,0,true)]
    [InlineData("string",false,false,1,true,true)]
    [InlineData("int64",true,true,0,true,true)]
    public void Account_backfill_binds_row_ownership_and_preserves_other_caches(string ownerType,bool global,
        bool globalSource=false,int targetStorage=1,bool scalarProjection=false,bool adminAlias=false)
    {
        var catalog=Catalog("string","caption");
        catalog.ConfigColumns.Add(new(){Id="source_owner",ConfigTableId="source",ColumnName="record_owner_id",LogicalType=ownerType});
        catalog.ConfigColumns.Add(new(){Id="country_owner",ConfigTableId="country",ColumnName="owner_id",LogicalType="int64"});
        catalog.ConfigColumns.Add(new(){Id="country_state",ConfigTableId="country",ColumnName="enabled",LogicalType="bool"});
        var sourceVariable=adminAlias?"current_admin_type_id":"current_yz_manager_id";
        var targetVariable=adminAlias?"current_yz_admin_type_id":"current_yz_manager_id";
        catalog.ConfigPages.Add(new(){Id="source_edit",ConfigTableId="source",WhereSql=$"record_owner_id=@{sourceVariable} AND place_id IS NOT NULL"});
        catalog.ConfigPages.Add(new(){Id="country_list",ConfigTableId="country",WhereSql=$"owner_id=@{targetVariable} AND enabled=1",YzProjectId=catalog.YzProjectId});
        if(globalSource)
        {
            catalog.ConfigTables.Single(table=>table.Id=="source").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.YzAdminTypes.Add(new(){Id="8",YzProjectId=catalog.YzProjectId});
            var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="source_edit");
            sourcePage.YzProjectId=catalog.YzProjectId;
            sourcePage.YzAdminTypeId="8";
            sourcePage.WhereSql+=" AND yz_project_id=@current_yz_project_id";
            catalog.ConfigPages.Single(page=>page.Id=="country_list").YzAdminTypeId="8";
        }
        var definitions=Definitions(catalog);
        if(global)
        {
            var country=catalog.ConfigTables.Single(table=>table.Id=="country");
            country.IsRongyu=targetStorage;
            country.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            definitions=definitions.Select(item=>item with{CrossTableGlobalPages=new Dictionary<string,string>{{"country","country_list"}},
                CrossTablePageId=item.TargetTableId=="country"?"country_list":null}).ToArray();
        }
        var account=definitions[0] with{CrossTableAccountPageId="country_list"};
        var derived=new List<RelationCacheDefinition>{account};
        if(scalarProjection)
        {
            catalog.ConfigColumns.Add(new(){Id="country_rank",ConfigTableId="country",ColumnName="rank_no",LogicalType="int32"});
            catalog.ConfigColumns.Add(new(){Id="source_rank",ConfigTableId="source",ColumnName="country_rank_no",LogicalType="int32",
                Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),
                    ["columnFullName"]=JsonSerializer.SerializeToElement("country.rank_no")}});
            derived.Add(account with{ValueColumnId="country_rank",CacheColumnId="source_rank",CrossTableScalarProjection=true});
        }
        var result=RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog,definitions[1..],derived);
        Assert.Equal(scalarProjection?new[]{"country_name","country_rank_no"}:new[]{"country_name"},
            result.MixedSourceColumns["cross_cache_source"]);
        Assert.Contains("cross_cache_country",result.MixedTargets);
        var adapter=typeof(RelationMaintenanceCatalog).GetProperty("Mixed",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(result)!;
        var consumers=(System.Collections.IEnumerable)adapter.GetType().GetProperty("Consumers",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(adapter)!;
        var consumer=Assert.Single(consumers.Cast<object>());
        var plan=consumer.GetType().GetProperty("Read")!.GetValue(consumer)!;
        var sql=(string)plan.GetType().GetProperty("From",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(plan)!;
        Assert.Contains("BINARY CAST(b.`record_owner_id` AS CHAR)",sql);
        Assert.Contains(".`owner_id` AS CHAR)=BINARY",sql);
        Assert.Contains(".`enabled`=@mt_cross_cache_",sql);
        Assert.DoesNotContain(targetVariable,sql);
        if(scalarProjection)
        {
            var read=Assert.Single(result.Mixed.Consumers).Read;
            Assert.Equal("int32",read.Types["country_rank_no"]);
            Assert.Contains(".`rank_no`",read.Expression("country_rank_no"));
            Assert.Contains(read.Reverse,entry=>entry.TargetTable=="cross_cache_country"&&
                entry.Outputs.TryGetValue("country_rank_no",out var fields)&&fields.Contains("owner_id")&&fields.Contains("rank_no"));
        }

        if(globalSource)
        {
            var read=Assert.Single(result.Mixed.Consumers).Read;
            Assert.Contains("b.`yz_project_id`=@project_scope_number",read.Scope);
            Assert.True(read.RequiresPublishedProjectIdentity);
            Assert.Contains(read.Reverse,entry=>entry.TargetTable=="cross_cache_country"&&
                entry.Outputs.TryGetValue("country_name",out var fields)&&fields.Contains("owner_id"));
        }
        // 仍限定项目的另一个页面如果缺失账号等值，不能共用同表的名称副本。
        catalog.ConfigPages.Add(new(){Id="source_unrestricted",ConfigTableId="source",YzProjectId=catalog.YzProjectId,
            YzAdminTypeId=globalSource?"8":"",WhereSql=globalSource?"yz_project_id=@current_yz_project_id":""});
        Assert.Throws<InvalidOperationException>(()=>RelationMaintenanceCatalog.CompileWithDerivedCrossTables(catalog,definitions[1..],[account]));
        Assert.Throws<InvalidOperationException>(()=>RelationMutationPlan.Compile(catalog,[account]));
    }

    /// <summary>显式全局文本键使改名和整表回填使用同一个固定候选范围及字节等值。</summary>
    [Theory]
    [InlineData(0,true)][InlineData(0,false)][InlineData(1,true)][InlineData(1,false)]
    [InlineData(0,false,true)][InlineData(1,true,true)][InlineData(1,false,true,true)]
    public void Global_text_key_keeps_the_published_scope_in_propagation_and_maintenance(int targetMode,bool storedProject,
        bool globalSource=false,bool primaryKey=false)
    {
        var catalog=Catalog("string","caption");
        var country=catalog.ConfigTables.Single(table=>table.Id=="country");
        country.IsRongyu=targetMode;
        country.Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(!storedProject)catalog.ConfigColumns.RemoveAll(column=>column.Id=="country_project");
        var control=catalog.ConfigColumns.Single(column=>column.Id=="control");
        var definition=JsonNode.Parse(control.ControlDetail)!;
        if(!primaryKey)definition["levels"]![0]!["idField"]="business_key";
        control.ControlDetail=definition.ToJsonString();
        catalog.ConfigColumns.Add(new(){Id="country_key",ConfigTableId="country",ColumnName="business_key",
            LogicalType="string",ColumnLength="50",IsDbNotNull=1});
        catalog.ConfigColumns.Add(new(){Id="country_enabled",ConfigTableId="country",ColumnName="enabled",LogicalType="bool"});
        catalog.ConfigIndexes.Add(JsonSerializer.SerializeToElement(new{id="country_unique",configTableId="country",isUnique=1}));
        catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{configIndexId="country_unique",configColumnId="country_key",sortNo=1}));
        catalog.YzAdminTypes.Add(new(){Id="8",YzProjectId=catalog.YzProjectId});
        catalog.ConfigPages.Add(new(){Id="country_list",ConfigTableId="country",YzProjectId=catalog.YzProjectId,YzAdminTypeId="8",WhereSql="enabled=1"});
        catalog.ConfigPageColumns.Add(new(){Id="country_list_label",ConfigPageId="country_list",ConfigColumnId="country_label",IsShow=1});
        if(globalSource)
        {
            catalog.ConfigTables.Single(table=>table.Id=="source").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
            catalog.ConfigPages.Add(new(){Id="source_page",ConfigTableId="source",YzProjectId=catalog.YzProjectId,
                YzAdminTypeId="8",WhereSql="yz_project_id=@current_yz_project_id"});
        }
        var definitions=Definitions(catalog).Select(item=>item with
        {
            CrossTableGlobalPages=new Dictionary<string,string>{{"country","country_list"}},
            CrossTablePageId=item.TargetTableId=="country"?"country_list":null
        }).ToArray();
        var plan=RelationMaintenanceCatalog.Compile(catalog,definitions);
        var binding=Assert.Single(plan.Propagation.Bindings,item=>item.Target.Name=="cross_cache_country");
        Assert.Equal(primaryKey?null:"business_key",binding.TargetKey);
        Assert.Equal(!primaryKey,binding.TextTargetKey);
        Assert.Equal("",binding.Target.ProjectType);
        Assert.Contains("enabled",binding.PublishedCondition!.Fields);
        var read=plan.Plans["source"].Read;
        Assert.NotNull(read);
        if(primaryKey)Assert.Matches(@"r\d+\.\x60id\x60=",read.From);
        else Assert.Matches(@"BINARY r\d+\.\x60business_key\x60=BINARY b\.\x60country_id\x60",read.From);
        if(globalSource)
        {
            Assert.Equal("int64",binding.Source.ProjectType);
            Assert.Contains("b.`yz_project_id`=@project_scope_number",read.Scope);
            Assert.True(read.RequiresPublishedProjectIdentity);
            // 隐式共享副本不能在该来源另有不限定项目的页面时发布。
            var sourcePage=catalog.ConfigPages.Single(page=>page.Id=="source_page");
            sourcePage.WhereSql="";
            Assert.Throws<InvalidOperationException>(()=>RelationMutationPlan.Compile(catalog,definitions));
            sourcePage.WhereSql="yz_project_id=@current_yz_project_id";
        }
        Assert.Matches(@"r\d+\.\x60enabled\x60=@[A-Za-z0-9_]+",read.From);
        var targetJoin=Assert.Single(read.From.Split(" LEFT JOIN ").Where(sql=>sql.StartsWith("`cross_cache_country` ",StringComparison.Ordinal)));
        Assert.DoesNotContain("yz_project_id",targetJoin);
        if(storedProject)
        {
            catalog.ConfigIndexColumns.Add(JsonSerializer.SerializeToElement(new{configIndexId="country_unique",configColumnId="country_project",sortNo=2}));
            Assert.ThrowsAny<Exception>(()=>RelationMutationPlan.Compile(catalog,definitions));
        }
    }

    /// <summary>跨表缓存不能通过伪造字段、表、层、额外SQL或派生终点放宽普通标量合同。</summary>
    [Theory][InlineData("noControl")][InlineData("noLevel")][InlineData("wrongLevel")][InlineData("wrongTarget")][InlineData("wrongCache")][InlineData("multiple")][InlineData("extra")][InlineData("duplicateKey")][InlineData("global")][InlineData("derived")][InlineData("credential")][InlineData("parent")][InlineData("parentSystem")][InlineData("foreignControl")][InlineData("invalidR0")]
    public void Invalid_cross_proofs_fail_before_connection(string kind)
    {
        var c=Catalog("string","caption");var definitions=Definitions(c);var first=definitions[0];var control=c.ConfigColumns.Single(x=>x.Id=="control");var json=JsonNode.Parse(control.ControlDetail)!;
        if(kind=="noControl")definitions[0]=first with{CrossTableColumnId=null};if(kind=="noLevel")definitions[0]=first with{CrossTableLevelKey=null};if(kind=="wrongLevel")definitions[0]=first with{CrossTableLevelKey="missing"};if(kind=="wrongTarget")definitions[0]=first with{TargetTableId="area",ValueColumnId="area_label"};if(kind=="wrongCache")definitions[0]=first with{CacheColumnId=definitions[1].CacheColumnId};if(kind=="multiple")definitions[0]=first with{Multiple=true};
        if(kind=="extra")json["whereSql"]="1=1";if(kind=="duplicateKey")json["levels"]![1]!["key"]="country";if(kind=="global")c.ConfigTables.Single(x=>x.Id=="country").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");if(kind=="derived"){var name=c.ConfigColumns.Single(x=>x.Id=="country_label");name.Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);name.Extra["columnFullName"]=JsonSerializer.SerializeToElement("unknown.name");}if(kind=="credential"){c.ConfigColumns.Single(x=>x.Id=="country_label").ColumnName="password";json["levels"]![0]!["nameField"]="password";}if(kind=="parent")c.ConfigColumns.Single(x=>x.Id=="area_parent").LinkConfigTableId="place";if(kind=="parentSystem")json["levels"]![1]!["parentField"]="yz_project_id";if(kind=="foreignControl"){var foreign=new ColumnMetadata{Id="bad_foreign",ConfigTableId="source",ColumnName="country_id",LogicalType="string",ControlKind="List",LinkConfigTableId="country"};c.ConfigColumns.Add(foreign);definitions[0]=definitions[0] with{ForeignColumnId="bad_foreign"};}if(kind=="invalidR0"){c.ConfigTables.Single(x=>x.Id=="country").IsRongyu=0;c.ConfigColumns.Single(x=>x.Id=="country_label").IsVirtualColumn=1;}control.ControlDetail=json.ToJsonString();Assert.ThrowsAny<Exception>(()=>RelationMutationPlan.Compile(c,definitions));
    }
    /// <summary>原六参数构造及JSON不增加空扩展字段，普通标量名称约束仍然存在。</summary>
    [Fact]
    public void Ordinary_definitions_keep_shape_and_cannot_claim_custom_cross_aliases()
    {
        var c=Catalog("string","caption");var plain=Definitions(c)[0] with{CrossTableColumnId=null,CrossTableLevelKey=null};var json=JsonSerializer.Serialize(plain);Assert.DoesNotContain("CrossTable",json);Assert.ThrowsAny<Exception>(()=>RelationMutationPlan.Compile(c,[plain]));var copy=JsonSerializer.Deserialize<RelationCacheDefinition>(JsonSerializer.Serialize(Definitions(c)[0]));Assert.Equal(Definitions(c)[0],copy);
    }
    /// <summary>目录以稳定字段ID描述，不写源元数据或手动创建物理结构。</summary>
    internal static RelationCacheDefinition[] Definitions(MetadataCatalog c)
    {
        var source=c.ConfigTables.Single(x=>x.Id=="source");var columns=RelationStorageColumns.Expand(source,c.ConfigColumns.Where(x=>x.ConfigTableId==source.Id));return new[]{"country","area","place"}.Select(key=>new RelationCacheDefinition("source",columns.Single(x=>x.ColumnName==key+"_id").Id,key,key+"_label",columns.Single(x=>x.ColumnName==key+"_name").Id,false){CrossTableColumnId="control",CrossTableLevelKey=key}).ToArray();
    }
    /// <summary>三层固定普通R1目标，名称可使用caption，来源缓存仍沿原prefix_name。</summary>
    internal static MetadataCatalog Catalog(string type="string",string field="name")
    {
        var c=new MetadataCatalog{YzProjectId="54"};foreach(var id in new[]{"source","country","area","place"}){c.ConfigTables.Add(new(){Id=id,YzProjectId=c.YzProjectId,TableName="cross_cache_"+id,IsRongyu=1});c.ConfigColumns.AddRange([new(){Id=id+"_id",ConfigTableId=id,ColumnName="id",LogicalType="int64",IsDbNotNull=1},new(){Id=id+"_project",ConfigTableId=id,ColumnName="yz_project_id",LogicalType="int64"},new(){Id=id+"_deleted",ConfigTableId=id,ColumnName="delete_no",LogicalType="datetime"}]);if(id!="source")c.ConfigColumns.Add(new(){Id=id+"_label",ConfigTableId=id,ColumnName=field,LogicalType="string",ColumnLength="100"});}c.ConfigColumns.AddRange([new(){Id="area_parent",ConfigTableId="area",ColumnName="parent_id",LogicalType=type,LinkConfigTableId="country"},new(){Id="place_parent",ConfigTableId="place",ColumnName="parent_id",LogicalType=type,LinkConfigTableId="area"},new(){Id="control",ConfigTableId="source",ColumnName="place_id",LogicalType=type,ColumnLength="100",ControlKind="CascadeTree",LinkConfigTableId="place",ControlDetail=JsonSerializer.Serialize(new{sourceMode="crossTable",levels=new object[]{new{key="country",columnPrefix="country",table="cross_cache_country",nameField=field},new{key="area",columnPrefix="area",table="cross_cache_area",nameField=field,parentField="parent_id"},new{key="place",columnPrefix="place",table="cross_cache_place",nameField=field,parentField="parent_id"}}})}]);return c;
    }
}
