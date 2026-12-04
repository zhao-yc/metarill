using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>验证托管名称的严格DTO、原输入外观及实际生成编译，不以此代替实库事务。</summary>
public sealed class CascadeTreeWriteTests
{
    /// <summary>跨表祖先以详情投影参与规则。只保存末级时，应按逻辑祖先键判断，并保留大整数与文本键。</summary>
    [Theory]
    [InlineData(false,"country_id","9007199254740993","9007199254740992")]
    [InlineData(true,"countryId","CN-001","CN-002")]
    public async Task Conditional_required_uses_cross_table_ancestor_keys(bool text,string field,string matching,string other)
    {
        var catalog=RequiredCrossCatalog(text);
        var name=catalog.ConfigColumns.Single(item=>item.Id=="22");
        name.Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
        {
            conditions=new[] { new { field, @operator="eq", value=matching } }
        });
        var config=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId=="201"&&item.ConfigColumnId==name.Id);
        config.IsEdit=config.IsRequired=1;
        object Key(string value)=>text?value:long.Parse(value,System.Globalization.CultureInfo.InvariantCulture);
        var row=new RequiredCrossRow(21,Key(matching),text?"307":307L,Key(text?"Place-A":"402"));
        await WithRequiredCrossTransport(catalog,()=>row,async fixture=>
        {
            await AssertRequiredCrossFailure(fixture,row.Id,"name");
            Assert.Equal(1,fixture.Transport.Rollbacks);
            Assert.Equal(0,fixture.Transport.Commits);
            row=row with{Country=Key(other)};
            await fixture.Update("""{"id":"21"}""");
            Assert.Equal(1,fixture.Transport.Commits);
        });
    }

    /// <summary>明确设为必填的祖先保留原回显规则，局部更新时使用已保存路径，空路径仍拒绝。</summary>
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,true)]
    public async Task Required_cross_table_ancestor_accepts_an_existing_path(bool text,bool conditional)
    {
        var catalog=RequiredCrossCatalog(text);
        var country=new ColumnMetadata{Id="27",ConfigTableId="2",ColumnName="country_id",Name="国家",
            LogicalType=text?"string":"int64",LinkConfigTableId="3",ColumnLength=text?"50":""};
        if(conditional)
            country.Extra["visibleCondition"]=JsonSerializer.SerializeToElement(
                new {conditions=new[]{new {field="name",@operator="eq",value="可见"}}});
        catalog.ConfigColumns.Add(country);
        catalog.ConfigPageColumns.Add(new(){Id="20127",ConfigPageId="201",ConfigColumnId=country.Id,IsEdit=1,IsRequired=1});
        var row=new RequiredCrossRow(21,text?"CN-001":11L,text?"307":307L,text?"Place-A":402L,"可见");
        await WithRequiredCrossTransport(catalog,()=>row,async fixture=>
        {
            // 记录只保存了末级，更新没有提交关系字段，仍可满足祖先必填。
            await fixture.Update("""{"id":"21"}""");
            Assert.Equal(1,fixture.Transport.Commits);
            Assert.Equal(0,fixture.Transport.Rollbacks);
            row=new(22,null,null,null,"可见");
            fixture.Add("RequiredslotSource",new Dictionary<string,object?>
                { ["Id"]=row.Id,["YzProjectId"]=catalog.YzProjectId,["Name"]=row.Name });
            await AssertRequiredCrossFailure(fixture,row.Id,"国家");
            Assert.Equal(1,fixture.Transport.Rollbacks);
            Assert.Equal(1,fixture.Transport.Commits);
            if(conditional)
            {
                row=new(23,null,null,null,"隐藏");
                fixture.Add("RequiredslotSource",new Dictionary<string,object?>
                    { ["Id"]=row.Id,["YzProjectId"]=catalog.YzProjectId,["Name"]=row.Name });
                await fixture.Update("""{"id":"23"}""");
                Assert.Equal(2,fixture.Transport.Commits);
            }
        });
    }

    private sealed record RequiredCrossRow(long Id,object? Country,object? Area,object? Leaf,string? Name=null);

    /// <summary>共用同一份三层候选元数据，另测真实文本业务键。</summary>
    private static MetadataCatalog RequiredCrossCatalog(bool text)
    {
        var catalog=CrossTableReadTests.Catalog("requiredslot",text?"string":"int64");
        catalog.ConfigTables.Single(item=>item.Id=="2").IsRongyu=0;
        var relation=catalog.ConfigColumns.Single(item=>item.Id=="25");
        relation.LogicalType=text?"string":"int64";
        if(text)
        {
            CrossTableExcelLosslessGenerationTests.AddBusinessKeys(catalog,relation,primaryLevel:1);
            foreach(var key in catalog.ConfigColumns.Where(item=>item.ColumnName=="business_key"))
            {
                key.LogicalType="string";
                key.ColumnLength="50";
            }
        }
        return catalog;
    }

    /// <summary>执行实际生成服务。离线替身分别提供物理源行及固定 SQL 的逻辑路径投影。</summary>
    private static async Task WithRequiredCrossTransport(MetadataCatalog catalog,Func<RequiredCrossRow> selected,
        Func<SharedExcelReadTransport,Task> exercise)
    {
        const string ns="Example.RequiredCrossSlot";
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-required-cross-slot");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var service=assembly.GetType(ns+".Generated.Services.RequiredslotSourceService",true)!;
            var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField("ReadPlan201",
                System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.GetValue(null));
            using var fixture=new SharedExcelReadTransport(assembly,ns,"RequiredslotSource",mysqlDialect:true);
            var original=selected();
            fixture.Add("RequiredslotSource",new Dictionary<string,object?>
            {
                ["Id"]=original.Id,["YzProjectId"]=catalog.YzProjectId,["PlaceId"]=original.Leaf,["Name"]=original.Name
            });
            fixture.Transport.QueryRows=(sql,parameters)=>
            {
                var selectedRow=selected();
                Assert.Contains("FROM `requiredslot_source`",sql);
                Assert.EndsWith(" FOR SHARE",sql);
                Assert.DoesNotContain("b.`country_id` AS `country_id`",sql);
                Assert.Contains(parameters.Cast<System.Data.Common.DbParameter>(),parameter=>Equals(selectedRow.Id,parameter.Value));
                var row=new Dictionary<string,object?>(StringComparer.Ordinal);
                foreach(var output in plan.OutputTypes.Keys)
                    row.Add(output,output switch{"id"=>selectedRow.Id,"country_id"=>selectedRow.Country,
                        "area_id"=>selectedRow.Area,"place_id"=>selectedRow.Leaf,"name"=>selectedRow.Name,_=>null});
                foreach(System.Text.RegularExpressions.Match validity in System.Text.RegularExpressions.Regex.Matches(sql,@" AS `(?<alias>metarill_cross_valid_\d+)`"))
                    row.Add(validity.Groups["alias"].Value,1L);
                // 仅末级有物理值，祖先由实际详情 SQL 投影；检测把原始空槽误当成祖先的回归。
                foreach(System.Text.RegularExpressions.Match slot in System.Text.RegularExpressions.Regex.Matches(sql,@"b\.`(?<slot>\w+)` AS `(?<alias>metarill_cross_input_\d+)`"))
                    row.Add(slot.Groups["alias"].Value,slot.Groups["slot"].Value=="place_id"?selectedRow.Leaf:null);
                var projection=new System.Data.DataTable();
                foreach(var column in row.Keys)projection.Columns.Add(column,typeof(object));
                projection.Rows.Add(row.Values.Select(value=>value??DBNull.Value).ToArray());
                return projection;
            };
            await exercise(fixture);
        }
        finally
        {
            if(Directory.Exists(root))await TestDirectoryCleanup.DeleteAsync(root,boundary);
        }
    }

    /// <summary>校验实际拒绝原因，避免把其它写入错误当成必填命中。</summary>
    private static async Task AssertRequiredCrossFailure(SharedExcelReadTransport fixture,long id,string field)
    {
        var failure=await Record.ExceptionAsync(()=>fixture.Update(JsonSerializer.Serialize(new{id=id.ToString(System.Globalization.CultureInfo.InvariantCulture)})));
        if(failure is not Metarill.Core.Contracts.BusinessRuleException required)Assert.Fail($"实际保存结果不符：{failure}");
        else Assert.Equal(field,required.RequiredFieldName);
    }

    /// <summary>非冗余名称使用写后投影。自树用公开更新入口读实际候选名，缺失必填值时回滚。</summary>
    [Theory]
    [InlineData(false,"tree_name","TreeName")]
    [InlineData(true,"country_name","CountryName")]
    public async Task Conditional_required_uses_the_nonredundant_cascade_projection(bool cross,string field,string property)
    {
        const string ns="Example.RequiredProjection";
        var catalog=cross ? CrossTableReadTests.Catalog("rule") : NonRedundantSelfTreeTests.Catalog("rule","int64");
        catalog.ConfigTables.Single(item=>item.Id=="2").IsRongyu=0;
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.IsCopy=1;
        var name=catalog.ConfigColumns.Single(item=>item.Id=="22");
        name.Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
        {
            conditions=new[] { new { field, @operator="eq", value="需要填写" } }
        });
        var config=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==page.Id&&item.ConfigColumnId==name.Id);
        config.IsEdit=config.IsRequired=1;
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-required-projection");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var service=File.ReadAllText(Path.Combine(generated,"Services/RuleSourceService.g.cs"));
            Assert.Contains("RequiresVisible201_22(RuleSourcePage201Vo entity)",service);
            Assert.Contains("entity."+property,service);
            foreach(var operation in new[]{"Create","Update","Copy"})
            {
                var write=service.IndexOf("RecordMutationOperation."+operation+");",StringComparison.Ordinal);
                Assert.True(write>=0);
                var read=service.IndexOf("var requiredReceipt = await ReadDetail201Async(entity.Id,parentId,actor,cancellationToken,true)",write,StringComparison.Ordinal);
                var notify=service.IndexOf("await NotifyRuleSourceAsync",write,StringComparison.Ordinal);
                Assert.True(read>write&&read<notify);
            }
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            if(cross)return;

            using var fixture=new SharedExcelReadTransport(assembly,ns,"RuleSource",mysqlDialect:true);
            fixture.Add("RuleSource",new Dictionary<string,object?>
            {
                ["Id"]=21L,["YzProjectId"]=catalog.YzProjectId,["TreeId"]=42L
            });
            fixture.Add("RuleSource",new Dictionary<string,object?>
            {
                ["Id"]=22L,["YzProjectId"]=catalog.YzProjectId
            });
            fixture.Add("RuleTree",new Dictionary<string,object?>
            {
                ["Id"]=42L,["YzProjectId"]=catalog.YzProjectId,["Name"]="需要填写",["Status"]=1
            });
            var projection=new System.Data.DataTable();
            projection.Columns.Add("id",typeof(long));
            projection.Columns.Add("tree_id",typeof(long));
            projection.Columns.Add("name",typeof(string));
            // 自树投影发出占位列，再用当前锁定的候选路径填入实际名称。
            projection.Columns.Add("tree_name",typeof(string));
            var row=projection.Rows.Add(21L,42L,DBNull.Value,DBNull.Value);
            fixture.Transport.QueryRows=(sql,parameters)=>
            {
                Assert.Contains("FROM `rule_source`",sql);
                Assert.Contains(" AS `tree_name`",sql);
                Assert.EndsWith(" FOR SHARE",sql);
                Assert.Contains(parameters.Cast<System.Data.Common.DbParameter>(),parameter=>Equals(parameter.Value,row["id"]));
                return projection;
            };
            var failure=await Record.ExceptionAsync(()=>fixture.Update("""{"id":"21"}"""));
            if(failure is not Metarill.Core.Contracts.BusinessRuleException required)Assert.Fail($"实际保存失败：{failure}");
            else Assert.Equal("name",required.RequiredFieldName);
            Assert.Equal(1,fixture.Transport.Rollbacks);
            Assert.Equal(0,fixture.Transport.Commits);
            row["name"]="已填";
            await fixture.Update("""{"id":"21"}""");
            Assert.Equal(1,fixture.Transport.Commits);
            row["id"]=22L;
            row["name"]=DBNull.Value;
            row["tree_id"]=DBNull.Value;
            await fixture.Update("""{"id":"22"}""");
            Assert.Equal(2,fixture.Transport.Commits);
        }
        finally
        {
            if(Directory.Exists(root))await TestDirectoryCleanup.DeleteAsync(root,boundary);
        }
    }

    /// <summary>自树及跨表的已存名称可驱动页面必填，省略选择值时由当前源行提供。</summary>
    [Theory]
    [InlineData(false,"tree_name","TreeName")]
    [InlineData(true,"country_name","CountryName")]
    public async Task Conditional_required_reads_a_prepared_redundant_cascade_name(bool cross,string field,string property)
    {
        const string ns="Example.RequiredCascade";
        var catalog=cross ? CrossTableReadTests.Catalog("rule") : Catalog("rule");
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        page.IsSave=1;
        var name=catalog.ConfigColumns.Single(item=>item.Id=="22");
        name.Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
        {
            conditions=new[] { new { field, @operator="eq", value="需要填写" } }
        });
        var config=catalog.ConfigPageColumns.Single(item=>item.ConfigPageId==page.Id&&item.ConfigColumnId==name.Id);
        config.IsEdit=config.IsRequired=1;
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-required-cascade");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(root,"generated"),ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            using var fixture=new SharedExcelReadTransport(assembly,ns,"RuleSource",mysqlDialect:true);
            fixture.Add("RuleSource",new Dictionary<string,object?>
            {
                ["Id"]=21L,["YzProjectId"]=catalog.YzProjectId,[property]="需要填写"
            });
            await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(()=>fixture.Update("""{"id":"21"}"""));
            Assert.Equal(1,fixture.Transport.Rollbacks);
            Assert.Equal(0,fixture.Transport.Commits);
        }
        finally
        {
            if(Directory.Exists(root))await TestDirectoryCleanup.DeleteAsync(root,boundary);
        }
    }

    /// <summary>两个物理ID模式交叉编译，原页面可回显名称，内部请求类型不开放名称。</summary>
    [Theory]
    [InlineData("string","string")]
    [InlineData("string","int64")]
    [InlineData("int64","string")]
    [InlineData("int64","int64")]
    public async Task Final_validation_and_managed_names_compile_for_all_scalar_id_combinations(string sourceType,string parentType)
    {
        var catalog=Catalog("write",sourceType,parentType);var before=JsonSerializer.Serialize(catalog);var model=GenerationModel.Create(catalog,"Example.CascadeWrite");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);var name=table.Columns.Single(column=>column.Source.Id=="26");
        Assert.True(name.IsManagedCascadeName);Assert.DoesNotContain(page.Writable,column=>column.Source.Id=="26");Assert.Single(CascadeTreeWriteCompilation.ForService(model,table,page));
        // 原元数据允许的名称输入仍保持原DOM，只在服务端忽略/重算值。
        Assert.False(new OriginalDetailContext(model,table,page,[]).Field(name).ReadOnly);
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-cascade-write-compile");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.CascadeWrite");
            var service=File.ReadAllText(Path.Combine(directory,"generated/Services/WriteSourceService.g.cs"));Assert.Contains("CascadeReader201_25(actor,true,false,requireTargetList).PathAsync",service);Assert.Contains("submitted.Add(\"tree_name\")",service);Assert.DoesNotContain("物理派生写入尚未证明：tree_name",service);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);var request=assembly.GetType("Example.CascadeWrite.Generated.DTOs.WriteSourcePage201CreateRequest",true)!;Assert.Null(request.GetProperty("TreeName"));
            Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize("{\"treeName\":\"伪造名称\"}",request,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var hand=Path.Combine(directory,"generated/Services/WriteSourceService.cs");var bytes=File.ReadAllBytes(hand);new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.CascadeWrite");Assert.Equal(bytes,File.ReadAllBytes(hand));Assert.Equal(before,JsonSerializer.Serialize(catalog));
            Assert.Contains(GenerationCapabilityAudit.Collect(model),gap=>gap.Reason.Contains("级联导入导出"));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>独立自树写后核对实际来源归属、有效状态及本次校验的叶键和缓存。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Independent_tree_readback_rejects_rewritten_leaf_or_cached_name(bool redundant)
    {
        const string ns = "Example.CascadeReadback";
        const string entity = "ReadbackSource";
        const string method = "VerifyIndependentTreeAsync";
        const long storeId = 9007199254740995L;
        var catalog = redundant ? Catalog("readback") : NonRedundantSelfTreeTests.Catalog("readback", "int64");
        catalog.ConfigColumns.AddRange([
            new() { Id = "9201", ConfigTableId = "2", ColumnName = "store_id", LogicalType = "int64" },
            new() { Id = "9202", ConfigTableId = "2", ColumnName = "status", LogicalType = "int32" }
        ]);
        catalog.ConfigPages.Single(candidate => candidate.Id == "201").WhereSql += " AND store_id=@current_store_id AND status=1";
        var model = GenerationModel.Create(catalog, ns);
        var table = model.Tables.Single(table => table.Source.Id == "2");
        var page = Assert.Single(table.Pages);
        Assert.Single(CascadeTreeWriteCompilation.ForService(model, table, page));

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-independent-tree-readback");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            var generated = Path.Combine(directory, "generated");
            new CSharpGenerator().Generate(catalog, generated, ns);
            var service = File.ReadAllText(Path.Combine(generated, "Services/ReadbackSourceService.g.cs"));
            Assert.Equal(3, service.Split("自树关联节点在存储后发生变化", StringSplitOptions.None).Length - 1);
            // 执行实际写后生成片段，只用替身提供数据库中的最终行。
            await File.WriteAllTextAsync(Path.Combine(generated, "Services/TreeReadbackProbe.cs"), $$"""
                using System.Globalization;
                using Metarill.Core.Security;
                using {{ns}}.Generated.Entities;
                namespace {{ns}}.Generated.Services;
                public partial class {{entity}}Service
                {
                    private async Task {{method}}({{entity}} entity,RuntimeActor actor,ISet<string> submitted,
                        bool creating,CancellationToken cancellationToken,bool requireTargetList)
                    {
                        if (creating)
                        {
                {{CascadeTreeWriteRenderer.After(model, table, page, true)}}
                        }
                        else
                        {
                {{CascadeTreeWriteRenderer.After(model, table, page, false)}}
                        }
                    }
                }
                """);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor = new Metarill.Core.Security.RuntimeActor(8, "自树保存校验", false, catalog.YzProjectId, page.Source.YzAdminTypeId)
                { StoreId = storeId };
            using var runtime = new SharedExcelReadTransport(assembly, ns, entity, actor: actor, mysqlDialect: true);
            object expectedKey = redundant ? "11" : 11L;
            object storedKey = redundant ? "12" : 12L;
            var fields = new Dictionary<string, object?>
            {
                ["Id"] = 21L, ["YzProjectId"] = actor.ProjectId, ["TreeId"] = storedKey, ["StoreId"] = storeId, ["Status"] = 2
            };
            if (redundant) fields["TreeName"] = "真实名称";
            runtime.Add(entity, fields);
            runtime.Add(entity, new Dictionary<string, object?>(fields) { ["Id"] = 22L, ["StoreId"] = storeId + 1 });
            runtime.Add(entity, new Dictionary<string, object?>(fields) { ["Id"] = 23L, ["DeleteNo"] = new DateTime(2026, 12, 4) });
            var mismatch = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runtime.VerifyStoredRelation(method, 21, Expected(expectedKey, "真实名称"), ["tree_id"]));
            Assert.Contains("自树关联节点在存储后发生变化", mismatch.Message);
            var creation = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runtime.VerifyStoredRelation(method, 21, Expected(expectedKey, "真实名称"), [], creating: true));
            Assert.Contains("自树关联节点在存储后发生变化", creation.Message);
            if (redundant)
            {
                var cache = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    runtime.VerifyStoredRelation(method, 21, Expected(storedKey, "旧名称"), ["tree_name"]));
                Assert.Contains("自树关联节点名称在存储后发生变化", cache.Message);
            }
            await runtime.VerifyStoredRelation(method, 21, Expected(storedKey, "真实名称"), ["tree_id"]);
            foreach (var id in new[] { 22L, 23L })
            {
                var outOfScope = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    runtime.VerifyStoredRelation(method, id, Expected(storedKey, "真实名称"), ["tree_id"]));
                Assert.Contains("自树来源记录在存储后不存在或归属已变化", outOfScope.Message);
            }
            var reads = runtime.ReadCalls.Count;
            await runtime.VerifyStoredRelation(method, 21, Expected(expectedKey, "旧名称"), ["name"]);
            Assert.Equal(reads, runtime.ReadCalls.Count);
            Assert.Equal(redundant ? 5 : 4, runtime.Transport.Rollbacks);
            Assert.Equal(2, runtime.Transport.Commits);

            static Dictionary<string, object?> Expected(object key, string name) =>
                new() { ["TreeId"] = key, ["TreeName"] = name };
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>辅助列缺失或叶子目标冲突仍明确拒绝，不借普通外键规则写入未知级联。</summary>
    [Fact]
    public void Unproven_cascade_never_falls_through_to_unvalidated_scalar_storage()
    {
        foreach(var change in new Action<MetadataCatalog>[]
        {
            catalog=>catalog.ConfigColumns.Single(column=>column.Id=="26").IsVirtualColumn=1,
            catalog=>catalog.ConfigColumns.Single(column=>column.Id=="25").LinkConfigTableId="2",
            catalog=>catalog.ConfigColumns.Single(column=>column.Id=="26").LogicalType="int64"
        })
        {
            var catalog=Catalog();change(catalog);var model=GenerationModel.Create(catalog,"Example.CascadeWrite");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);var source=table.Columns.Single(column=>column.Source.Id=="25");
            Assert.Null(CascadeTreeWriteCompilation.Resolve(model,table,page,source).Definition);Assert.Contains("throw new InvalidOperationException",CascadeTreeWriteRenderer.Validation(model,table,page,source));
        }
    }

    /// <summary>普通物理名称同样不从请求写入，但仍按原元数据保留输入外观。</summary>
    [Fact]
    public void Non_join_auxiliary_is_server_owned_without_changing_original_input_readonly_state()
    {
        var catalog=Catalog();catalog.ConfigColumns.Single(column=>column.Id=="26").Extra.Remove("isJoinColumn");
        var model=GenerationModel.Create(catalog,"Example.CascadeWrite");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);var name=table.Columns.Single(column=>column.Source.Id=="26");
        Assert.DoesNotContain(page.Writable,column=>column.Source.Id=="26");Assert.False(new OriginalDetailContext(model,table,page,[]).Field(name).ReadOnly);
    }

    /// <summary>错误逻辑类型也必须走级联拒绝分支，不能逃过原字符串/long外键枚举。</summary>
    [Theory]
    [InlineData("int32")]
    [InlineData("datetime")]
    [InlineData("bool")]
    public void Unsupported_leaf_types_are_rejected_even_outside_ordinary_foreign_scalar_types(string type)
    {
        var catalog=Catalog();catalog.ConfigColumns.Single(column=>column.Id=="25").LogicalType=type;
        var model=GenerationModel.Create(catalog,"Example.CascadeWrite");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);
        var rejected=CascadeTreeWriteCompilation.Resolve(model,table,page,table.Columns.Single(column=>column.Source.Id=="25"));Assert.Contains("CascadeTree写入尚未支持",rejected.Reason);Assert.Contains(JsonSerializer.Serialize(rejected.Reason),ForeignValidationRenderer.Render(model,table,page));
    }

    /// <summary>同表另一个关系字段由事务内最终状态校验，不再以旧数据库快照放行。</summary>
    [Fact]
    public void Same_table_non_parent_relation_has_a_final_storage_validation_plan()
    {
        var catalog=Catalog();var source=catalog.ConfigColumns.Single(column=>column.Id=="25");source.LinkConfigTableId="2";source.ControlDetail=JsonSerializer.Serialize(new{sourceMode="selfTree",selfTree=new{table="write_source",parentField="other_parent_id"}});
        catalog.ConfigColumns.Add(new(){Id="27",ConfigTableId="2",ColumnName="other_parent_id",LogicalType="int64",LinkConfigTableId="2"});catalog.ConfigPageColumns.Add(new(){Id="2007",ConfigPageId="201",ConfigColumnId="27"});
        var model=GenerationModel.Create(catalog,"Example.CascadeWrite");var table=model.Tables.Single(table=>table.Source.Id=="2");var page=Assert.Single(table.Pages);var gap=CascadeTreeWriteCompilation.Resolve(model,table,page,table.Columns.Single(column=>column.Source.Id=="25"));Assert.NotNull(gap.Definition);Assert.True(CascadeTreeMergedWriteRenderer.Applies(table,gap.Definition!));Assert.Contains("ValidateStoredCascade201_25Async",CascadeTreeMergedWriteRenderer.After(model,table,page,false));
    }

    /// <summary>本夹具保留显式名称配置，自动派生另有专项；生成本身不修改数据库。</summary>
    internal static MetadataCatalog Catalog(string prefix="write",string sourceType="string",string parentType="int64")
    {
        var catalog=CascadeTreeReadTests.Catalog(prefix,parentType);var source=catalog.ConfigColumns.Single(column=>column.Id=="25");source.LogicalType=sourceType;source.LinkConfigTableId="3";
        catalog.ConfigColumns.Add(new(){Id="26",ConfigTableId="2",ColumnName="tree_name",LogicalType="string",ColumnLength="10",DefaultValue="不可信默认值",Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1)}});
        catalog.ConfigPageColumns.Add(new(){Id="2006",ConfigPageId="201",ConfigColumnId="26"});catalog.ConfigPages.Single(page=>page.Id=="201").IsCopy=1;return catalog;
    }
}
