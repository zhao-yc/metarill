using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class PageConditionalRequiredTests
{
    /// <summary>显示名随最终选择值计算，新增、局部保存、复制和 Excel 走同一必填规则。</summary>
    [Theory]
    [InlineData("ConstList", "bool", "启用|1,停用|0", "1", "0")]
    [InlineData("ConstDownList", "int64", "启用|9007199254740993,停用|9007199254740992", "\"9007199254740993\"", "\"9007199254740992\"")]
    public async Task Published_constant_display_controls_real_page_mutations(string control, string type, string options, string enabled, string disabled)
    {
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        page.IsNew = page.IsCopy = page.IsImport = 1;
        catalog.ConfigColumns.Add(new()
        {
            Id = "16", ConfigTableId = "1", ColumnName = "status", LogicalType = type, ControlKind = control,
            Name = "状态", ControlDetail = options
        });
        catalog.ConfigPageColumns.Add(new() { Id = "116", ConfigPageId = page.Id, ConfigColumnId = "16", IsEdit = 1, IsShow = 1 });
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13").IsRequired = 1;
        catalog.ConfigColumns.Single(column => column.Id == "13").Extra["visibleCondition"] =
            JsonSerializer.SerializeToElement("""{"conditions":[{"field":"statusShow","operator":"eq","value":"启用"}]}""");

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-required-constant-display");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            run.SeedRow = row => row.GetType().GetProperty("Status")!.SetValue(row,
                type == "bool" ? (object)true : 9007199254740993L);

            await Require(RecordMutationOperation.Create, $$"""{"name":"新增","status":{{enabled}}}""");
            await Require(RecordMutationOperation.Update, """{"id":"1"}""");
            await Require(RecordMutationOperation.Copy, "");
            Assert.DoesNotContain(run.Trace, item => item.StartsWith("write:", StringComparison.Ordinal));
            await Run(RecordMutationOperation.Create, $$"""{"name":"新增","status":{{disabled}}}""");
            await Run(RecordMutationOperation.Update, $$"""{"id":"1","status":{{disabled}}}""");
            await Run(RecordMutationOperation.Create, """{"name":"空选项","status":null}""");
            Assert.Throws<JsonException>(() => run.Request(RecordMutationOperation.Update, """{"id":"1","statusShow":"停用"}"""));

            var error = await Assert.ThrowsAsync<PageImportException>(() => Run(RecordMutationOperation.Import,
                """{"requestJson":[{"名称":"导入","状态":"启用"}]}"""));
            Assert.Equal(PageImportError.Required, error.Code);
            await Run(RecordMutationOperation.Import, """{"requestJson":[{"名称":"导入","状态":"停用"}]}""");

            Task Run(RecordMutationOperation operation, string body) => run.Invoke(service, operation, run.Request(operation, body));
            async Task Require(RecordMutationOperation operation, string body)
            {
                var rejected = await Assert.ThrowsAsync<BusinessRuleException>(() => Run(operation, body));
                Assert.Equal("备注", rejected.RequiredFieldName);
            }
        }
        finally
        {
            if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>固定全局字典的单值副本在名称刷新之后、文件观察器之前执行条件必填。</summary>
    [Theory]
    [InlineData("global_source_global_target_name","GlobalSourceGlobalTargetName")]
    [InlineData("selected_global_source_global_target_name","SelectedGlobalSourceGlobalTargetName")]
    public async Task Scoped_single_name_uses_the_retained_or_propagated_value(string column,string property)
    {
        const string ns="Example.RequiredScopedSingle";
        var catalog=GlobalCachedTargetGenerationTests.Catalog(1,"int64");
        var name=catalog.ConfigColumns.Single(item=>item.Id=="36");
        name.Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
        {
            conditions=new[]{new {field=column,@operator="eq",value="需要填写"}}
        });
        catalog.ConfigPageColumns.Single(item=>item.ConfigPageId=="30"&&item.ConfigColumnId==name.Id).IsRequired=1;
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-required-scoped-single");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var code=File.ReadAllText(Path.Combine(generated,"Services/CachedConsumerService.g.cs"));
            var notify=code[code.IndexOf("    private async Task NotifyCachedConsumerAsync",StringComparison.Ordinal)..];
            var refresh=notify.IndexOf($"if(relationPatch.ContainsKey(\"{column}\"))",StringComparison.Ordinal);
            var required=notify.IndexOf("if (RequiresVisible30_36(",StringComparison.Ordinal);
            var observer=notify.IndexOf("foreach (var observer in observers)",StringComparison.Ordinal);
            Assert.True(refresh>=0&&refresh<required&&required<observer);
            Assert.DoesNotContain("if (RequiresVisible30_36(",code[..code.IndexOf(notify,StringComparison.Ordinal)]);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var actor=new RuntimeActor(8,"名称条件测试",false,catalog.YzProjectId,"9");
            using var fixture=new SharedExcelReadTransport(assembly,ns,"CachedConsumer",pageId:"30",actor:actor,mysqlDialect:true);
            void Add(long id,string stored)=>fixture.Add("CachedConsumer",new Dictionary<string,object?>
                { ["Id"]=id,["YzProjectId"]=100L,[property]=stored });
            Add(21,"需要填写");
            Add(22,"可以留空");
            var rejected=await Record.ExceptionAsync(()=>fixture.Update("""{"id":"21"}"""));
            Assert.True(rejected is BusinessRuleException {RequiredFieldName:"名称"},rejected?.ToString());
            Assert.Equal(1,fixture.Transport.Rollbacks);
            await fixture.Update("""{"id":"22"}""");
            Assert.Equal(1,fixture.Transport.Commits);
            Assert.Empty(fixture.Transport.WriteTransactions);

            // 这里直接用实际生成谓词核对刷新后的实体与写前快照的选择，不模拟 MySQL 刷新写入。
            var entity=Activator.CreateInstance(assembly.GetType(ns+".Generated.Entities.CachedConsumer",true)!)!;
            var cache=entity.GetType().GetProperty(property)!;
            var rule=assembly.GetType(ns+".Generated.Services.CachedConsumerService",true)!.GetMethod("RequiresVisible30_36",
                BindingFlags.Static|BindingFlags.NonPublic)!;
            var original=new Dictionary<string,object?>{[column]="可以留空"};
            var submitted=new HashSet<string>(StringComparer.Ordinal){column};
            cache.SetValue(entity,"需要填写");
            Assert.True((bool)rule.Invoke(null,[entity,original,submitted])!);
            Assert.False((bool)rule.Invoke(null,[entity,original,new HashSet<string>()])!);
            original[column]="需要填写";
            cache.SetValue(entity,null);
            Assert.False((bool)rule.Invoke(null,[entity,original,submitted])!);
        }
        finally
        {
            if(Directory.Exists(root))await TestDirectoryCleanup.DeleteAsync(root,boundary);
        }
    }

    /// <summary>冗余名称按锁定旧值或本次重算值判断，分别验证显式与自动名称缓存。</summary>
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(false,true,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    public async Task Stored_multivalue_names_use_the_retained_or_refreshed_array(bool checkbox,bool automatic,bool useLength)
    {
        const string ns="Example.RequiredStoredName";
        var catalog=RedundantMultiNameCacheTests.Catalog(checkbox,"storedname");
        if(automatic)RedundantMultiNameCacheTests.RemoveCache(catalog);
        var name=catalog.ConfigColumns.Single(column=>column.Id=="22");
        name.Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
        {
            conditions=new[]{new {field=useLength?"target_names.length":"target_names",@operator=useLength?"gt":"isNotBlank",value="0"}}
        });
        var configured=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId==name.Id);
        configured.IsEdit=configured.IsRequired=1;
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-stored-name-required");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var generated=Path.Combine(root,"generated");
            new CSharpGenerator().Generate(catalog,generated,ns);
            var model=GenerationModel.Create(catalog,ns);
            var source=model.Tables.Single(table=>table.Source.Id=="2");
            var vue=OriginalUniappDetailRenderer.Render(model,source,Assert.Single(source.Pages),[]);
            Assert.Contains("fieldAliases: {\"target_names\":\"targetNames\"}",System.Net.WebUtility.HtmlDecode(vue));
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var actor=new RuntimeActor(901,"冗余名称必填",false,catalog.YzProjectId,"5");
            using var fixture=new SharedExcelReadTransport(assembly,ns,"StorednameSource",actor:actor,
                authorization:new StoredNameAuthorization(actor),guard:new StoredNameWriteCapture(),mysqlDialect:true);
            fixture.Add("StorednameParent",new Dictionary<string,object?>{["Id"]=71L,["YzProjectId"]=catalog.YzProjectId});
            fixture.Add("StorednameTarget",new Dictionary<string,object?>{["Id"]=202L,["YzProjectId"]=catalog.YzProjectId,
                ["ParentId"]=71L,["Name"]="新选择"});
            fixture.Transport.QueryRows=(sql,parameters)=>
            {
                Assert.False(checkbox);
                Assert.Contains("FROM `storedname_target`",sql);
                Assert.EndsWith(" FOR SHARE",sql);
                var values=parameters.Cast<System.Data.Common.DbParameter>().Select(parameter=>parameter.Value).ToArray();
                Assert.Contains(values,value=>Equals(202L,value));
                Assert.Contains(values,value=>Equals(71L,value));
                var rows=new System.Data.DataTable();
                rows.Columns.Add("id",typeof(long));
                rows.Columns.Add("name",typeof(string));
                rows.Rows.Add(202L,"新选择");
                return rows;
            };
            void Add(long id,string? ids,string names)=>fixture.Add("StorednameSource",new Dictionary<string,object?>
                { ["Id"]=id,["YzProjectId"]=catalog.YzProjectId,["ParentId"]=71L,["TargetIds"]=ids,["TargetNames"]=names });
            // 旧目标没有在测试中种入，省略关系字段必须只使用锁定缓存。
            Add(21,"[\"101\"]","[\"旧名称\"]");
            Add(22,null,"[]");
            Add(23,null,"[]");
            Add(24,"[\"101\"]","[\"旧名称\"]");
            Add(25,"[\"101\"]","{旧坏缓存}");
            async Task RequireName(string body)
            {
                var error=await Record.ExceptionAsync(()=>fixture.Update(body,"71"));
                Assert.True(error is BusinessRuleException {RequiredFieldName:"name"},error?.ToString());
            }
            await RequireName("""{"id":"21"}""");
            await fixture.Update("""{"id":"22"}""","71");
            Assert.Equal(1,fixture.Transport.Commits);
            await RequireName("""{"id":"23","targetIds":["202"]}""");
            // 通过必填后由守卫截停实际DML，证明两种清空都已重算缓存并通过页面规则。
            await Assert.ThrowsAsync<StoredNameWriteReady>(()=>fixture.Update("""{"id":"24","targetIds":[]}""","71"));
            await Assert.ThrowsAsync<StoredNameWriteReady>(()=>fixture.Update("""{"id":"25","targetIds":null}""","71"));
            Assert.Equal(4,fixture.Transport.Rollbacks);
            Assert.Equal(1,fixture.Transport.Commits);
        }
        finally
        {
            if(Directory.Exists(root))await TestDirectoryCleanup.DeleteAsync(root,boundary);
        }
    }

    /// <summary>离线样本只开放已种入的固定目标页列表。</summary>
    private sealed class StoredNameAuthorization(RuntimeActor actor):IRuntimeAuthorization
    {
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string page,string operation)
        {
            Assert.Equal("301",page);
            Assert.Equal("list",operation);
        }
    }

    private sealed class StoredNameWriteReady:Exception;

    /// <summary>在缓存进入 DML 之前拦截测试写入，保留真实规则及声明字段。</summary>
    private sealed class StoredNameWriteCapture:IRecordMutationGuard
    {
        public Task BeforeMutationAsync(RecordMutationPreparation preparation,CancellationToken cancellationToken=default)=>Task.CompletedTask;
        public Task BeforeWriteAsync(RecordMutationValidation validation,CancellationToken cancellationToken=default)
        {
            if(validation.SubmittedFields.Contains("target_ids"))
            {
                Assert.Contains("target_names",validation.SubmittedFields);
                throw new StoredNameWriteReady();
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>条件只消费原详情已回显的自动名称，测试真实生成的保存及名称批读。</summary>
    [Theory]
    [InlineData("List","target_name","targetName",false)]
    [InlineData("MultiSelectPage","target_names","targetNames",false)]
    [InlineData("MultiCheckBoxDatabase","target_names","targetNames",false)]
    [InlineData("MultiSelectPage","target_names","targetNames",true)]
    [InlineData("MultiCheckBoxDatabase","target_names","targetNames",true)]
    public async Task Published_automatic_relation_names_can_require_a_visible_field(string control,string storage,string alias,bool useLength)
    {
        const string ns="Example.RequiredAutomaticName";
        var array=control!="List";
        var catalog=array?NonRedundantMultiSelectionTests.Catalog("autoname"):RelationOptionsContractTests.Catalog("autoname");
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=0;
        catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="2"&&column.ColumnName==storage);
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId=="27");
        if(control=="MultiCheckBoxDatabase")
        {
            var relation=catalog.ConfigColumns.Single(column=>column.Id=="25");
            relation.ControlKind=control;
            relation.ControlDetail="{\"tableId\":\"3\",\"pageId\":\"301\",\"nameField\":\"name\"}";
        }
        var name=catalog.ConfigColumns.Single(column=>column.Id=="22");
        name.Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
        {
            conditions=new[]{new {field=useLength?storage+".length":storage,@operator=useLength?"gt":"isNotBlank",value="0"}}
        });
        var configured=catalog.ConfigPageColumns.Single(field=>field.ConfigPageId=="201"&&field.ConfigColumnId==name.Id);
        configured.IsEdit=configured.IsRequired=1;
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-automatic-name-required");
        var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(root,"generated"),ns);
            var model=GenerationModel.Create(catalog,ns);
            var source=model.Tables.Single(table=>table.Source.Id=="2");
            var page=Assert.Single(source.Pages);
            Assert.DoesNotContain(page.Readable,field=>field.Source.ColumnName==storage);
            var vue=OriginalUniappDetailRenderer.Render(model,source,page,[]);
            Assert.Contains($"fieldAliases: {{\"{storage}\":\"{alias}\"}}",System.Net.WebUtility.HtmlDecode(vue));
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var service=assembly.GetType(ns+".Generated.Services.AutonameSourceService",true)!;
            var plan=Assert.IsType<Metarill.Data.Queries.NonRedundantReadPlan>(service.GetField("ReadPlan201",
                BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
            using var fixture=new SharedExcelReadTransport(assembly,ns,"AutonameSource",mysqlDialect:true);
            fixture.Add("AutonameParent",new Dictionary<string,object?>{["Id"]=71L,["YzProjectId"]=catalog.YzProjectId});
            fixture.Add("AutonameSource",new Dictionary<string,object?>{["Id"]=21L,["YzProjectId"]=catalog.YzProjectId,
                ["ParentId"]=71L,[array?"TargetIds":"TargetId"]=array?"[101]":101L});
            fixture.Add("AutonameSource",new Dictionary<string,object?>{["Id"]=22L,["YzProjectId"]=catalog.YzProjectId,["ParentId"]=71L});
            var selected=true;
            var labelReads=0;
            fixture.Transport.QueryRows=(sql,_)=>
            {
                var data=new System.Data.DataTable();
                if(sql.StartsWith("SELECT multi_value.",StringComparison.Ordinal))
                {
                    Assert.True(array&&selected);
                    labelReads++;
                    data.Columns.Add("id",typeof(long));
                    data.Columns.Add("name",typeof(string));
                    data.Rows.Add(101L,"原目标名称");
                    return data;
                }
                Assert.Contains("FROM `autoname_source`",sql);
                Assert.EndsWith(" FOR SHARE",sql);
                var inputs=System.Text.RegularExpressions.Regex.Matches(sql,@" AS `(metarill_multi_(?:input|owner)_\d+)`")
                    .Select(match=>match.Groups[1].Value);
                var columns=plan.OutputTypes.Keys.Concat(inputs).ToArray();
                foreach(var column in columns)data.Columns.Add(column,typeof(object));
                object Value(string column)=>column switch
                {
                    "id"=>selected?21L:22L,"parent_id"=>71L,"target_id"=>selected?101L:DBNull.Value,
                    "target_name"=>selected?"原目标名称":DBNull.Value,"target_ids"=>selected?"[101]":"[]",
                    _ when column.StartsWith("metarill_multi_input_",StringComparison.Ordinal)=>selected?"[101]":"[]",
                    _ when column.StartsWith("metarill_multi_owner_",StringComparison.Ordinal)=>71L,_=>DBNull.Value
                };
                data.Rows.Add(columns.Select(Value).ToArray());
                return data;
            };
            var error=await Record.ExceptionAsync(()=>fixture.Update("""{"id":"21"}""","71"));
            Assert.True(error is BusinessRuleException {RequiredFieldName:"name"},error?.ToString());
            Assert.Equal(1,fixture.Transport.Rollbacks);
            Assert.Equal(array?1:0,labelReads);
            selected=false;
            await fixture.Update("""{"id":"22"}""","71");
            Assert.Equal(1,fixture.Transport.Commits);
            Assert.Equal(array?1:0,labelReads);
        }
        finally
        {
            if(Directory.Exists(root))await TestDirectoryCleanup.DeleteAsync(root,boundary);
        }
    }

    /// <summary>日历字段以原日期或本地时间决定必填，匹配时在写入前返回原业务错误。</summary>
    [Theory]
    [InlineData("date", "date", "eq", "2026-11-24", "2026-11-24", "2026-11-25")]
    [InlineData("datetime", "date_time", "in", "2026-11-24 09:12:13.123456", "2026-11-24T09:12:13.123456", "2026-11-24T09:12:13.123455")]
    [InlineData("datetime", "date_time", "eq", "2026-11-24T09:12:13.123456", "2026-11-24T09:12:13.123456", "2026-11-24T09:12:13.123455")]
    [InlineData("date", "month", "eq", "2026-11-01", "2026-11-01", "2026-12-01")]
    public async Task Calendar_rules_require_visible_fields_before_generated_create(string logicalType, string control, string comparison,
        string target, string matching, string other)
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigColumns.Add(new() { Id = "17", ConfigTableId = "1", ColumnName = "opens_at", LogicalType = logicalType,
            ColumnType = logicalType, ControlKind = control });
        catalog.ConfigPageColumns.Add(new() { Id = "117", ConfigPageId = "101", ConfigColumnId = "17", IsEdit = 1 });
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13").IsRequired = 1;
        catalog.ConfigColumns.Single(column => column.Id == "13").Extra["visibleCondition"] =
            JsonSerializer.SerializeToElement(new { conditions = new[] { new { field = "opens_at", @operator = comparison, value = target } } });
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-calendar-required");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            Task Create(string value, string? remark = null)
            {
                var values = new Dictionary<string, string> { ["name"] = "日历条件", ["opensAt"] = value };
                if (remark is not null) values["remark"] = remark;
                return run.Invoke(service, RecordMutationOperation.Create,
                    run.Request(RecordMutationOperation.Create, JsonSerializer.Serialize(values)));
            }
            await Assert.ThrowsAsync<BusinessRuleException>(() => Create(matching));
            Assert.DoesNotContain("write:Insert", run.Trace);
            await Create(other);
            await Create(matching, "已填");
            Assert.Equal(2, run.Trace.Count(item => item == "write:Insert"));
        }
        finally
        {
            if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory, boundary);
        }
    }

    /// <summary>实际生成的新增服务按详情可见的 TIME 值决定必填，校验必须先于写入。</summary>
    [Theory]
    [InlineData(true, "12:34:56.120000", "12:34:56.12")]
    [InlineData(false, "-30:01:02.123456", "-30:01:02.123456")]
    [InlineData(true, "12:34", "12:34:00.000000")]
    [InlineData(false, "-30:01", "-000030:01:00.000000")]
    public async Task Time_rules_require_visible_fields_before_generated_create(bool clock, string input, string wire)
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigColumns.Add(new()
        {
            Id = "17", ConfigTableId = "1", ColumnName = "opens_at", LogicalType = "time",
            ColumnType = "time", ControlKind = clock ? "time" : ""
        });
        catalog.ConfigPageColumns.Add(new() { Id = "117", ConfigPageId = "101", ConfigColumnId = "17", IsEdit = 1 });
        catalog.ConfigPageColumns.Single(field => field.ConfigColumnId == "13").IsRequired = 1;
        catalog.ConfigColumns.Single(column => column.Id == "13").Extra["visibleCondition"] =
            JsonSerializer.SerializeToElement(new { conditions = new[] { new { field = "opensAt", value = wire } } });
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-time-required");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly, new Metarill.Data.MySqlDatabaseProvider().ValidateTimeValue);
            var service = run.Service([]);
            var request = run.Request(Metarill.Core.Persistence.RecordMutationOperation.Create,
                JsonSerializer.Serialize(new { name = "缺少备注", opensAt = input }));
            await Assert.ThrowsAsync<Metarill.Core.Contracts.BusinessRuleException>(() =>
                run.Invoke(service, Metarill.Core.Persistence.RecordMutationOperation.Create, request));
            Assert.DoesNotContain("write:Insert", run.Trace);

            var complete = run.Request(Metarill.Core.Persistence.RecordMutationOperation.Create,
                JsonSerializer.Serialize(new { name = "带备注", opensAt = input, remark = "已填" }));
            await run.Invoke(service, Metarill.Core.Persistence.RecordMutationOperation.Create, complete);
            Assert.Contains("write:Insert", run.Trace);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>实际生成的新增、更新、复制和导入使用最终可见的原附件数组。</summary>
    [Theory]
    [InlineData(true, "galleryImages")]
    [InlineData(false, "gallery_images")]
    public async Task Array_blank_rules_follow_original_form_semantics(bool whenBlank, string field)
    {
        const string photos = """[{"url":"/api/admin/sys/file-library/public-content/101","name":"样本.png"}]""";
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages[0];
        page.IsNew = page.IsCopy = page.IsImport = 1;
        page.Extra["isUpdate"]=JsonSerializer.SerializeToElement(1);
        catalog.ConfigColumns.Add(new()
        {
            Id="17", ConfigTableId="1", ColumnName="gallery_images", Name="附件", LogicalType="string", ControlKind="MultiImage"
        });
        catalog.ConfigPageColumns.Add(new() { Id="117", ConfigPageId=page.Id, ConfigColumnId="17", IsEdit=1, IsShow=1 });
        catalog.ConfigPageColumns.Single(item=>item.ConfigColumnId=="13").IsRequired=1;
        catalog.ConfigColumns.Single(item=>item.Id=="13").Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
        {
            groups = new[] { new { conditions = new[] { new { field, @operator = whenBlank ? "isBlank" : "isNotBlank" } } } }
        });

        var required = whenBlank ? "[]" : photos;
        var optional = whenBlank ? photos : "[]";
        var boundary = Path.Combine(Path.GetTempPath(),"metarill-required-array");
        var directory = Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);

            await Assert.ThrowsAsync<BusinessRuleException>(()=>Run(RecordMutationOperation.Create,
                """{"name":"附件记录","galleryImages":VALUE}""".Replace("VALUE",required,StringComparison.Ordinal)));
            Assert.DoesNotContain("write:Insert",run.Trace);
            await Run(RecordMutationOperation.Create,"""{"name":"附件记录","galleryImages":VALUE}""".Replace("VALUE",optional,StringComparison.Ordinal));
            await Run(RecordMutationOperation.Create,"""{"name":"附件记录","galleryImages":VALUE,"remark":"已填"}""".Replace("VALUE",required,StringComparison.Ordinal));

            // 请求省略附件时从原记录读取；显式清空或更换时按提交后的值判断。
            run.SeedRow = row=>row.GetType().GetProperty("GalleryImages")!.SetValue(row,required);
            await Assert.ThrowsAsync<BusinessRuleException>(()=>Run(RecordMutationOperation.Update,"""{"id":"1"}"""));
            Assert.DoesNotContain("write:Update",run.Trace);
            await Assert.ThrowsAsync<BusinessRuleException>(()=>Run(RecordMutationOperation.Copy,""));
            await Run(RecordMutationOperation.Update,"""{"id":"1","galleryImages":VALUE}""".Replace("VALUE",optional,StringComparison.Ordinal));
            Assert.Contains("write:Update",run.Trace);

            var import = await Assert.ThrowsAsync<PageImportException>(()=>Run(RecordMutationOperation.Import,
                """{"requestJson":[{"名称":"导入附件","附件":VALUE}]}""".Replace("VALUE",required,StringComparison.Ordinal)));
            Assert.Equal(PageImportError.Required,import.Code);
            await Run(RecordMutationOperation.Import,"""{"requestJson":[{"名称":"导入附件","附件":VALUE}]}""".Replace("VALUE",optional,StringComparison.Ordinal));

            var current = run.Trace.Count(item=>item=="write:Insert");
            if (whenBlank)
                await Assert.ThrowsAsync<BusinessRuleException>(()=>Run(RecordMutationOperation.Create,"""{"name":"空值","galleryImages":null}"""));
            else
                await Run(RecordMutationOperation.Create,"""{"name":"空值","galleryImages":null}""");
            Assert.Equal(current+(whenBlank?0:1),run.Trace.Count(item=>item=="write:Insert"));

            var rejectedOutput=Path.Combine(directory,"bad-array-comparison");
            catalog.ConfigColumns.Single(item=>item.Id=="13").Extra["visibleCondition"]=JsonSerializer.SerializeToElement(new
            {
                conditions = new[] { new { field, @operator = "eq", value = "旧附件" } }
            });
            var error=Assert.Throws<InvalidOperationException>(()=>new CSharpGenerator().Generate(catalog,rejectedOutput,"Example.GuardContract"));
            Assert.Contains("数组字段只允许判空、判非空或比较长度",error.Message);
            Assert.False(Directory.Exists(rejectedOutput));

            Task Run(RecordMutationOperation operation,string body)=>run.Invoke(service,operation,run.Request(operation,body));
        }
        finally { if (Directory.Exists(directory)) await TestDirectoryCleanup.DeleteAsync(directory,boundary); }
    }

    /// <summary>显示条件读取最终实体的真实字段，JSON文本与对象一致，数据库非空仍独立约束。</summary>
    [Theory]
    [InlineData("approvalPayload")]
    [InlineData("approval_payload")]
    public async Task Required_field_uses_original_visibility_rule_without_discarding_column_nullability(string fieldName)
    {
        var catalog=GeneratorTests.Catalog();
        catalog.ConfigColumns.Add(new(){Id="17",ConfigTableId="1",ColumnName="approval_payload",LogicalType="json"});
        catalog.ConfigPageColumns.Add(new(){Id="117",ConfigPageId="101",ConfigColumnId="17",IsEdit=1});
        var remark=catalog.ConfigColumns.Single(column=>column.Id=="13");
        remark.IsDbNotNull=1;
        catalog.ConfigPageColumns.Single(field=>field.ConfigColumnId=="13").IsRequired=1;
        remark.Extra["visibleCondition"]=JsonSerializer.SerializeToElement("""
{"logic":"AND","conditions":[{"field":"FIELD.flags.enabled","operator":"eq","value":true}]}
""".Replace("FIELD",fieldName,StringComparison.Ordinal));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-visible-required");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),"Example.RequiredVisibility");
            var code=await File.ReadAllTextAsync(Path.Combine(directory,"generated/Services/CustomerService.g.cs"));
            Assert.Contains("entity.Remark is null || (RequiresVisible101_13(entity)",code);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var entityType=assembly.GetType("Example.RequiredVisibility.Generated.Entities.Customer",true)!;
            var serviceType=assembly.GetType("Example.RequiredVisibility.Generated.Services.CustomerService",true)!;
            var visible=serviceType.GetMethod("RequiresVisible101_13",BindingFlags.Static|BindingFlags.NonPublic)!;
            var entity=Activator.CreateInstance(entityType)!;
            var payload=entityType.GetProperty("ApprovalPayload")!;
            payload.SetValue(entity,JsonSerializer.Serialize(new{flags=new{enabled=true}}));
            Assert.True((bool)visible.Invoke(null,[entity])!);
            payload.SetValue(entity,"{\"flags\":{\"enabled\":false}}");
            Assert.False((bool)visible.Invoke(null,[entity])!);
            payload.SetValue(entity,"{\"flags\":{\"enabled\":true}}");
            Assert.True((bool)visible.Invoke(null,[entity])!);
            payload.SetValue(entity,"invalid");
            Assert.False((bool)visible.Invoke(null,[entity])!);
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
}
