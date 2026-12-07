using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using System.Text.Json;
using FreeSql;
using FreeSql.Internal.CommonProvider;
using FreeSql.Internal.Model;
using FreeSql.Internal.ObjectPool;
using FreeSql.MySql;
using Metarill.Core.Contracts;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>实际生成/严格编译Service，真实固定SQL只替换ADO传输；不是MySQL或真实角色验收。</summary>
public sealed partial class DerivedRuleRecordGenerationTests
{
    /// <summary>物理/派生精确范围均保留；真实装载null与未装载默认值不同，客户端回显不能覆盖原记录。</summary>
    [Theory][InlineData(false,false,false)][InlineData(true,false,false)][InlineData(false,true,false)]
    [InlineData(false,false,true)][InlineData(false,true,true)]
    [InlineData(true,false,true)][InlineData(true,true,true)]

    public async Task Actual_generated_rule_record_loads_derived_values_in_one_snapshot_and_preserves_scope(
        bool derivedScope,bool webWithoutParent,bool scopeTarget,bool javaName=false,bool parentInLiteral=false,bool constantDisplay=false)
    {
        var catalog=ExactDataManageGenerationTests.Catalog(true);var page=catalog.ConfigPages.Single(page=>page.Id=="101");
        page.Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement("customerNotes == '禁止'");page.Extra["isUpdate"]=JsonSerializer.SerializeToElement(1);page.IsDelete=1;page.IsCopy=1;
        var ruleColumn=javaName?"customer_NOTES":"customer_notes";
        if(constantDisplay)
        {
            var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId=="1"&&column.ColumnName==ruleColumn);
            label.ControlKind="ConstDownList";
            label.ControlDetail="锁定|禁止,其它条件阻止|审计,允许|允许";
            page.Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement("customerNotesShow === '锁定'");
        }
        if(javaName)
        {
            catalog.ConfigColumns.Single(column=>column.ConfigTableId=="1"&&column.ColumnName=="customer_notes").ColumnName=ruleColumn;
            foreach(var view in catalog.ConfigPages.Where(candidate=>candidate.ConfigTableId=="1"))view.OrderBy="";
        }
        if(derivedScope)page.Extra["exactDataManageMatchField"]=JsonSerializer.SerializeToElement(ruleColumn);
        if(webWithoutParent)
        {
            // 无父页面使用同样无父的候选目录；不能把原同父选择元数据改成未证明的上下文。
            page.WhereSql="";catalog.ConfigPages.Single(target=>target.Id=="201").WhereSql="";
        }
        const long storeId=9007199254741993;
        if(scopeTarget)
        {
            catalog.ConfigTables.Single(target=>target.Id=="2").IsRongyu=0;
            var targetPage=catalog.ConfigPages.Single(target=>target.Id=="201");
            targetPage.WhereSql+=(string.IsNullOrWhiteSpace(targetPage.WhereSql)?"":" AND ")+"store_id=@current_store_id AND status=2";
            catalog.ConfigColumns.AddRange([
                new(){Id="217",ConfigTableId="2",ColumnName="store_id",LogicalType="int64"},
                new(){Id="218",ConfigTableId="2",ColumnName="status",LogicalType="int32"}
            ]);
        }
        page.WhereSql+=(string.IsNullOrWhiteSpace(page.WhereSql)?"":" AND ")+"private_payload IS NOT NULL";
        if(parentInLiteral)
            page.WhereSql+=" AND name <> '提醒''@parentId'";
        var buttonRule=constantDisplay ? """{"conditions":[{"field":"customerNotesShow","operator":"ne","value":"其它条件阻止"}]}""" : "";
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new{id="86000",configPageId=page.Id,yzProjectId=catalog.YzProjectId,actionType=1,name="规则记录",sql="/admin/custom/derived-rule/probe",visibleScheme="VisibleWhenWritable",visibleRuleJson=buttonRule}));
        var model=GenerationModel.Create(catalog,"Example.DerivedRule");var table=model.Tables.Single(table=>table.Source.Id=="1");
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-derived-rule");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog,Path.Combine(directory,"generated"),model.Namespace);
            await File.WriteAllTextAsync(Path.Combine(directory,"Directory.Build.props"),"<Project><PropertyGroup><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>");
            await File.WriteAllTextAsync(Path.Combine(directory,"RuleProbeController.cs"),RuleProbeControllerSource);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory,includeAgent:true);var entityType=assembly.GetType(model.Namespace+".Generated.Entities."+table.Name,true)!;
            var serviceType=assembly.GetType(model.Namespace+".Generated.Services."+table.Name+"Service",true)!;
            var plan=(NonRedundantReadPlan)serviceType.GetField("RuleRecordPlan101",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
            var transport=new Transport(plan.OutputTypes){SupportsPhysicalParent=!webWithoutParent};
            using var session=new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
            var actor=new RuntimeActor(8,"派生条件",false,catalog.YzProjectId,page.YzAdminTypeId){StoreId=scopeTarget?storeId:null};var authorization=new Authorization(actor);
            var mapper=Activator.CreateInstance(assembly.GetType(model.Namespace+".Generated.Mappers."+table.Name+"Mapper",true)!,session)!;
            var service=Activator.CreateInstance(serviceType,[session,mapper,new SnowflakeIdGenerator(947),Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>(),authorization])!;
            async Task<object?> Read(string operation)
            {
                authorization.Operation=operation;var task=(Task)serviceType.GetMethod("ReadAgentRecord101Async")!.Invoke(service,[Transport.Id,"71",operation,actor,authorization,CancellationToken.None])!;await task;return task.GetType().GetProperty("Result")!.GetValue(task);
            }
            foreach(var operation in new[]{"update","delete","copy"})
            {
                var record=Assert.IsAssignableFrom<IGeneratedRuleRecord>(await Read(operation));Assert.True(record.TryGetLoadedRuleValue(ruleColumn,out var value));Assert.Equal("禁止",value);entityType.GetProperty(javaName?"CustomerNOTES":"CustomerNotes")!.SetValue(record,"客户端可见属性后改");Assert.True(record.TryGetLoadedRuleValue(ruleColumn,out var captured));Assert.Equal("禁止",captured);Assert.False(record.TryGetLoadedRuleValue("not_loaded",out _));Assert.Equal(operation,authorization.LastScope);
                var command=transport.Commands[^1];Assert.Contains(command.Values,value=>value is long id&&id==Transport.Id);if(webWithoutParent)Assert.DoesNotContain(command.Values,value=>value is long parent&&parent==71);else Assert.Contains(command.Values,value=>value is long parent&&parent==71);Assert.Contains("只允许甲",command.Values);Assert.DoesNotContain(Transport.Id.ToString(),command.Sql);Assert.DoesNotContain("禁止",command.Sql);Assert.Contains("IS NOT NULL",command.Sql,StringComparison.OrdinalIgnoreCase);Assert.Contains("`delete_no`",command.Sql);Assert.Contains($" AS `{ruleColumn}`",command.Sql);Assert.DoesNotContain("COUNT(",command.Sql);Assert.DoesNotContain("FOR SHARE",command.Sql);Assert.DoesNotContain("FOR UPDATE",command.Sql);Assert.Equal(IsolationLevel.RepeatableRead,command.Isolation);
            }
            Assert.All(transport.Commands,command=>AssertScopedTarget(command.Sql,command.Values));
            if(parentInLiteral)
                Assert.All(transport.Commands,command=>
                {
                    Assert.Contains("提醒'@parentId",command.Values);
                    Assert.DoesNotContain("@parentId",command.Sql);
                });

            // 规则命令必须绑定目标页账号、常量和实际父键，同时输出根物理外键。
            void AssertScopedTarget(string sql,object?[] values)
            {
                if(!scopeTarget)return;
                Assert.Contains("EXISTS (SELECT 1",sql);
                Assert.Contains(".`store_id`",sql);
                Assert.Contains(".`status`",sql);
                Assert.Contains(storeId,values);
                Assert.Contains(values,value=>value is int constant&&constant==2||value is long number&&number==2);
                Assert.Contains("b.`customer_id` AS `customer_id`",sql);
                if(!webWithoutParent)
                {
                    Assert.Contains("BINARY CAST(b.`group_id` AS CHAR)",sql);
                    Assert.Matches(@"BINARY CAST\(mt_\w+\.`group_id` AS CHAR\)",sql);
                }
            }
            Assert.Equal(3,transport.Commands.Count);Assert.Equal(3,transport.Commits);Assert.Equal(0,transport.Rollbacks);Assert.Null(session.CurrentTransaction);
            if(webWithoutParent)Assert.Empty(transport.ParentReads);
            else
            {
                // 更新和删除由记录 SQL 一并验证父范围，复制另有写前父预检。
                Assert.All(transport.Commands,command=>Assert.Contains("FROM `mt_exact_nr_group`",command.Sql));
                var copyParent=Assert.Single(transport.ParentReads);
                Assert.Same(transport.Commands[^1].Transaction,copyParent.Transaction);
                Assert.DoesNotContain("FOR UPDATE",copyParent.Sql,StringComparison.OrdinalIgnoreCase);
                Assert.Contains(copyParent.Values,value=>Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)=="71");
                Assert.Contains(copyParent.Values,value=>Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture)==actor.ProjectId);
            }
            var forged=JsonSerializer.Deserialize("{\"id\":\"9007199254740993\",\"customerNotes\":\"允许\",\"generatedRuleValues\":{\"customer_notes\":\"允许\"}}",entityType,JsonDefaults.Options)!;
            Assert.False(((IGeneratedRuleRecord)forged).TryGetLoadedRuleValue(ruleColumn,out _));Assert.DoesNotContain("generatedRuleValues",JsonSerializer.Serialize(forged,entityType,JsonDefaults.Options));
            // 真正能力目录与实际生成Service一同执行；只有ADO响应和当前角色结论为夹具。
            var definitions=new ServiceCollection();definitions.AddLogging();definitions.AddControllers().AddApplicationPart(assembly).AddJsonOptions(options=>JsonDefaults.CopyTo(options.JsonSerializerOptions));definitions.AddSingleton<IAgentHostResources>(new Resources(catalog));definitions.AddSingleton<IRuntimeAuthorization>(authorization);definitions.AddSingleton(serviceType,service);definitions.AddSingleton<GeneratedCapabilityIndex>();definitions.AddSingleton<AgentCapabilityCatalog>();var handler=new RuleHandler();var guard=new RuleExecutionGuard();definitions.AddSingleton<IOriginalBusinessButtonHandler>(handler);definitions.AddSingleton<Metarill.Core.Persistence.IBusinessButtonExecutionGuard>(guard);definitions.AddSingleton<Metarill.Runtime.Security.ISecurityIdentityAccessor>(new RuleIdentity(new(actor,new HashSet<string>(),20,null)));definitions.AddSingleton<OriginalBusinessButtonExecutor>();using var services=definitions.BuildServiceProvider();
            var update=services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>().Single(action=>action.ControllerTypeInfo.Assembly==assembly&&action.AttributeRouteInfo?.Template?.EndsWith("/101/update",StringComparison.Ordinal)==true);
            var context=new DefaultHttpContext{RequestServices=services};context.Request.Method="POST";context.Request.ContentType="application/json";context.Request.Path="/"+update.AttributeRouteInfo!.Template;if(!parentInLiteral)context.Request.QueryString=new("?parentId=71");context.SetEndpoint(new Endpoint(_=>Task.CompletedTask,new EndpointMetadataCollection(update),"实际生成更新"));
            authorization.Operation="update";var capabilities=services.GetRequiredService<AgentCapabilityCatalog>();
            var body=Encoding.UTF8.GetBytes("""{"id":"9007199254740993","customerNotes":"允许","customerNotesShow":"允许"}""");
            var denied=await Assert.ThrowsAsync<AgentTaskException>(()=>capabilities.ValidateRecordWriteInvocationAsync("page:101:update",context,body));Assert.Equal("YZP_CAPABILITY_DENIED",denied.Code);Assert.Equal("not_applied",denied.Outcome);
            var action=services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>().Single(action=>action.MethodInfo.GetCustomAttribute<AgentActionAttribute>()?.Id=="derived-rule-probe");
            var actionContext=new DefaultHttpContext{RequestServices=services};actionContext.Request.Method="POST";actionContext.Request.Path="/"+action.AttributeRouteInfo!.Template;actionContext.Request.ContentType="application/json";if(!parentInLiteral)actionContext.Request.QueryString=new("?parentId=71");actionContext.SetEndpoint(new Endpoint(_=>Task.CompletedTask,new EndpointMetadataCollection(action),"真实显式动作"));
            var actionBody = Encoding.UTF8.GetBytes("""{"id":"9007199254740993"}""");
            Task ValidateAction() => capabilities.ValidateActionInvocationAsync("action:derived-rule-probe", actionContext, actionBody);
            if (webWithoutParent)
                await Assert.ThrowsAsync<BusinessRuleException>(ValidateAction);
            else
            {
                // 用原捕获回执单独核对显式 Agent 入口也进入同一父查询。
                void ParentQuery(object? sender, FreeSql.Aop.CurdBeforeEventArgs args)
                {
                    Assert.Contains("FROM `mt_exact_nr_group`", args.Sql);
                    Assert.DoesNotContain("FOR UPDATE", args.Sql, StringComparison.OrdinalIgnoreCase);
                    Assert.Equal(IsolationLevel.RepeatableRead, session.CurrentTransaction!.IsolationLevel);
                    Assert.Contains(args.DbParms, parameter => Convert.ToString(parameter.Value,
                        System.Globalization.CultureInfo.InvariantCulture) == "71");
                    throw new CapturedParentRead();
                }
                session.Orm.Aop.CurdBefore += ParentQuery;
                try { await Assert.ThrowsAsync<CapturedParentRead>(ValidateAction); }
                finally { session.Orm.Aop.CurdBefore -= ParentQuery; }
            }
            Assert.Equal(0,guard.Calls);Assert.Equal(0,handler.Calls);
            var original=new OriginalBusinessButtonRequest("86000",Transport.Id.ToString(),JsonSerializer.SerializeToElement(new{id=Transport.Id.ToString(),customerNotes="允许",customerNotesShow="允许"}));var web=services.GetRequiredService<OriginalBusinessButtonExecutor>();
            var webContext=new DefaultHttpContext{RequestServices=services};
            webContext.Request.Path="/api/admin/sys/config_button/execute";
            await Assert.ThrowsAsync<BusinessRuleException>(()=>web.ExecuteAsync(original,webContext));
            Assert.Equal(0,guard.Calls);Assert.Equal(0,handler.Calls);
            if(constantDisplay)
            {
                transport.DerivedValue="审计";
                await capabilities.ValidateRecordWriteInvocationAsync("page:101:update",context,body);
                var webError=await Assert.ThrowsAsync<BusinessRuleException>(()=>web.ExecuteAsync(original,webContext));
                var agentError=await Assert.ThrowsAsync<BusinessRuleException>(ValidateAction);
                Assert.Equal(webError.Message,agentError.Message);
                Assert.Contains("不允许执行该按钮",webError.Message);
                Assert.Equal(0,guard.Calls);
                Assert.Equal(0,handler.Calls);
            }
            transport.DerivedValue=null;
            if(webWithoutParent) await ValidateAction();
            if(!webWithoutParent)
            {
                // 两个真实生成查询均收到 URL 中的父键。合成传输对其他父记录下的子行返回空集。
                transport.HasRow=false;
                webContext.Request.QueryString=new("?parentId=72");
                var wrongParent=await Assert.ThrowsAsync<BusinessRuleException>(()=>web.ExecuteAsync(original,webContext));
                Assert.Equal("当前记录不存在或无权限",wrongParent.Message);
                Assert.Contains(transport.ParentReads[^1].Values,value=>Convert.ToString(value)=="72");
                Assert.Contains(transport.Commands[^1].Values,value=>Convert.ToString(value)=="72");
                Assert.Equal(0,guard.Calls);Assert.Equal(0,handler.Calls);
                transport.HasRow=true;
                webContext.Request.QueryString=new("?parentId=71");
            }
            var allowed=Assert.IsType<OkObjectResult>(await web.ExecuteAsync(original,webContext));
            Assert.Equal(200,Assert.IsType<R<object>>(allowed.Value).Code);Assert.Equal(1,guard.Calls);Assert.Equal(1,handler.Calls);
            if(!webWithoutParent)Assert.Contains(transport.Commands[^1].Values,value=>Convert.ToString(value)=="71");
            await capabilities.ValidateRecordWriteInvocationAsync("page:101:update",context,body);var nullable=Assert.IsAssignableFrom<IGeneratedRuleRecord>(await Read("update"));Assert.True(nullable.TryGetLoadedRuleValue(ruleColumn,out var nullValue));Assert.Null(nullValue);
            transport.HasRow=false;Assert.Null(await Read("delete"));authorization.Operation="update";var missing=await Assert.ThrowsAsync<AgentTaskException>(()=>capabilities.ValidateRecordWriteInvocationAsync("page:101:update",context,body));Assert.Equal("not_applied",missing.Outcome);transport.HasRow=true;
            var count=transport.Commands.Count;authorization.Allow=false;await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>Read("copy"));Assert.Equal(count,transport.Commands.Count);authorization.Allow=true;
            // 父查询在实际入口验证，随后实际派生计划仍必须按按钮精确授权装载，而非改用普通页面授权。
            var buttonTask = webWithoutParent
                ? (Task)serviceType.GetMethod("ReadButtonRecord101Async")!.Invoke(service, [Transport.Id, "71", "86000", actor, CancellationToken.None])!
                : (Task)serviceType.GetMethod("ReadRuleRecord101Async", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(service, [Transport.Id, "71", "86000", actor, true, false, CancellationToken.None])!;
            await buttonTask;
            Assert.Equal("86000",authorization.LastButtonScope);
            AssertScopedTarget(transport.Commands[^1].Sql,transport.Commands[^1].Values);
            var lockTask=(Task)serviceType.GetMethod("LockButtonRecord101Async")!.Invoke(service,[Transport.Id,"71","86000",actor,CancellationToken.None])!;await Assert.ThrowsAsync<InvalidOperationException>(async()=>await lockTask);Assert.Null(session.CurrentTransaction);
            // 原排他 SQL 和同事务派生当前读分别验证，锁行为留给真实 MySQL。
            transport.DerivedValue="禁止";transport.Commands.Clear();
            await session.InTransactionAsync(async()=>
            {
                var permission=(Task)serviceType.GetMethod("RequireButtonCurrent101Async",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(service,[Transport.Id,"86000",actor,CancellationToken.None])!;await permission;
                var query=serviceType.GetMethod("ButtonRecordQuery101",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(service,[Transport.Id,"71","86000",actor,true])!;
                var sql=(string)typeof(DerivedRuleRecordGenerationTests).GetMethod(nameof(QuerySql),BindingFlags.NonPublic|BindingFlags.Static)!.MakeGenericMethod(entityType).Invoke(null,[query])!;Assert.Contains("FOR UPDATE",sql,StringComparison.OrdinalIgnoreCase);
                if(scopeTarget&&derivedScope)
                {
                    // 原按钮先锁根记录时，精确权限的派生匹配就必须带目标页条件。
                    Assert.Contains(".`store_id`",sql);
                    Assert.Contains(".`status`",sql);
                    Assert.Matches(@"@mt_e_\w+_constant_\w+",sql);
                    Assert.DoesNotContain(storeId.ToString(),sql);
                    Assert.Equal(!webWithoutParent,sql.Contains("BINARY CAST(b.`group_id` AS CHAR)",StringComparison.Ordinal));
                }
                var locked=(Task)serviceType.GetMethod("ReadRuleRecord101Async",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(service,[Transport.Id,"71","86000",actor,true,true,CancellationToken.None])!;await locked;
                var row=Assert.IsAssignableFrom<IGeneratedRuleRecord>(locked.GetType().GetProperty("Result")!.GetValue(locked));Assert.True(row.TryGetLoadedRuleValue(ruleColumn,out var current));Assert.Equal("禁止",current);
                Assert.All(transport.Commands,command=>{Assert.Same(session.CurrentTransaction,command.Transaction);Assert.Contains("FOR SHARE",command.Sql,StringComparison.OrdinalIgnoreCase);AssertScopedTarget(command.Sql,command.Values);});return true;
            });
            Assert.Equal(1,authorization.CurrentCalls);
        }
        finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>原 Java 条件名必须装载真实联接值，并由业务按钮和 Agent 据此判断。</summary>
    [Fact]
    public Task Original_java_name_loads_derived_rule_values() =>
        Actual_generated_rule_record_loads_derived_values_in_one_snapshot_and_preserves_scope(false,true,false,true);

    /// <summary>没有父变量的固定条件保留文字参数，原 Web 按钮及 Agent 写入无需提供父级。</summary>
    [Fact]
    public Task Published_parent_text_does_not_block_buttons_or_agent_writes() =>
        Actual_generated_rule_record_loads_derived_values_in_one_snapshot_and_preserves_scope(false,true,true,parentInLiteral:true);

    /// <summary>从实际生成的非冗余投影读取选值，原 Web 和 Agent 使用同一发布标签。</summary>
    [Fact]
    public Task Published_constant_display_controls_both_record_rule_entries() =>
        Actual_generated_rule_record_loads_derived_values_in_one_snapshot_and_preserves_scope(false,true,false,constantDisplay:true);

    /// <summary>自动关系回显在原 Vue、普通 Agent 写入和两个业务按钮入口使用同一实际名称。</summary>
    [Theory]
    [InlineData("List",false)][InlineData("SelectPage",false)]
    [InlineData("MultiSelectPage",false)][InlineData("MultiCheckBoxDatabase",false)]
    [InlineData("MultiSelectPage",true)][InlineData("MultiCheckBoxDatabase",true)]
    [InlineData("CascadeTree",false)][InlineData("CascadeTree",true)]
    [InlineData("CascadeTree",false,true)][InlineData("CascadeTree",true,true)]
    [InlineData("SelectPage",false,false,"date")][InlineData("SelectPage",false,false,"datetime")]
    [InlineData("SelectPage",false,false,"time")]
    [InlineData("SelectPage",false,false,"time",true)]
    public async Task Published_automatic_names_control_original_readonly_and_buttons(string control,bool cached,bool declaredTreeName=false,
        string? labelType=null,bool timeReadOnly=false)
    {
        const string example="Example.DerivedRule";
        var array=control is "MultiSelectPage" or "MultiCheckBoxDatabase";
        var tree=control=="CascadeTree";
        var storage=tree?"tree_name":array?"target_names":"target_name";
        var alias=tree?"treeName":array?"targetNames":"targetName";
        var catalog=RedundantMultiNameCacheTests.Published(tree?CascadeTreeWriteTests.Catalog("autoname","int64"):array
            ?cached?RedundantMultiNameCacheTests.Catalog(false,"autoname"):NonRedundantMultiSelectionTests.Catalog("autoname")
            :RelationOptionsContractTests.Catalog("autoname"));
        catalog.ConfigTables.Single(table=>table.Id=="2").IsRongyu=cached?1:0;
        if(!declaredTreeName)catalog.ConfigColumns.RemoveAll(column=>column.ConfigTableId=="2"&&column.ColumnName==storage);
        catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigColumnId==(tree?"26":"27"));
        if(!tree)
        {
            var relation=catalog.ConfigColumns.Single(column=>column.Id=="25");
            relation.ControlKind=control;
            relation.ControlDetail="""{"tableId":"3","pageId":"301","nameField":"name"}""";
        }
        if(control=="SelectPage")
            catalog.ConfigPages.Single(item=>item.Id=="301").Extra["type"]=JsonSerializer.SerializeToElement(1);
        var page=catalog.ConfigPages.Single(item=>item.Id=="201");
        if(!tree)
            foreach(var target in catalog.ConfigPages.Where(item=>item.Id is "201" or "301"))
                target.WhereSql="yz_project_id=@current_yz_project_id";
        if(labelType is null)
            page.Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement(array
                ?storage+".length > 0":storage+" === '锁定'");
        else
            catalog.ConfigColumns.Single(column=>column.ConfigTableId=="3"&&column.ColumnName=="name").LogicalType=labelType;
        if(timeReadOnly)page.Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement(storage+" === '-30:01'");
        const string showRule="""{"conditions":[{"field":"STORAGE","operator":"isBlank"}]}""";
        const string exactDate="2027-02-01T19:00:00";
        const string exactTime="2027-02-01T08:09:10.123456";
        var expected=labelType switch{"date"=>exactDate,"time"=>"-30:01",_=>exactTime};
        var ruleForButton=timeReadOnly?"":labelType is null?showRule.Replace("STORAGE",storage,StringComparison.Ordinal):
            JsonSerializer.Serialize(new{conditions=new[]{new{field=storage,@operator="eq",value=expected}}});
        catalog.ConfigButtons.Add(JsonSerializer.SerializeToElement(new {id="86000",configPageId="201",actionType=1,
            place="EditAndGrid",sql="/admin/custom/derived-rule/probe",name="核对名称",
            visibleScheme=labelType is null||timeReadOnly?"VisibleWhenWritable":"Normal",visibleRuleJson=ruleForButton}));

        var boundary=Path.Combine(Path.GetTempPath(),"metarill-rule-automatic-names");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,example);
            if(tree)
            {
                var model=GenerationModel.Create(catalog,example);
                var source=model.Tables.Single(item=>item.Source.Id=="2");
                var plans=ReadProjectionCompilation.ForPage(model,source,source.Pages.Single(item=>item.Source.Id=="201"));
                foreach(var projection in new[]{plans.List,plans.Detail,plans.Selection})
                {
                    Assert.True(projection.CanCompile,string.Join("；",projection.Gaps.Select(gap=>gap.Reason)));
                    Assert.Equal(cached?ReadProjectionOutputKind.Physical:ReadProjectionOutputKind.CascadeGraphName,
                        Assert.Single(projection.OutputFields,item=>item.JsonName==alias).Kind);
                }
            }
            if(labelType is null)
                await GeneratedReadOnlyConditionTests.Probe(output,tree?"automatic-tree":array?"automatic-array":"automatic-single");
            await File.WriteAllTextAsync(Path.Combine(directory,"RuleProbeController.cs"),RuleProbeControllerSource);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory,includeAgent:true);
            var published=Assert.Single(assembly.GetCustomAttributes<GeneratedRuleAliasAttribute>());
            Assert.Equal(("2","201",storage,storage,array,!cached),
                (published.TableId,published.PageId,published.Alias,published.Storage,published.IsArray,published.Snapshot));
            if(labelType is null||timeReadOnly)Assert.Null(AgentHostCatalog.ForApplication(catalog).FindButton("86000"));
            var hiddenPage=JsonSerializer.Deserialize<Metarill.Core.Metadata.MetadataCatalog>(JsonSerializer.Serialize(catalog))!;
            hiddenPage.ConfigPages.Add(new(){Id="299",ConfigTableId="2",YzProjectId=catalog.YzProjectId,YzAdminTypeId=page.YzAdminTypeId});
            hiddenPage.ConfigButtons.Add(JsonSerializer.SerializeToElement(new {id="86001",configPageId="299",actionType=1,
                sql="/admin/custom/derived-rule/probe",visibleScheme="Normal",
                visibleRuleJson=showRule.Replace("STORAGE",alias,StringComparison.Ordinal)}));
            var scoped=AgentHostCatalog.ForApplication(hiddenPage,assembly);
            Assert.NotNull(scoped.FindButton("86000"));
            Assert.Null(scoped.FindButton("86001"));
            var actor=new RuntimeActor(8,"自动名称",false,catalog.YzProjectId,page.YzAdminTypeId);
            var authorization=new Authorization(actor,"201");
            var serviceType=assembly.GetType(example+".Generated.Services.AutonameSourceService",true)!;
            var entityType=assembly.GetType(example+".Generated.Entities.AutonameSource",true)!;
            var plan=(NonRedundantReadPlan?)serviceType.GetField("RuleRecordPlan201",BindingFlags.NonPublic|BindingFlags.Static)?.GetValue(null);
            Assert.Equal(!cached,plan is not null);
            var transport=plan is null?null:new Transport(plan.OutputTypes){ProjectId=catalog.YzProjectId,TargetIds="[101]"};
            var locked=true;
            var matchingCalendar=new DateTime(2027,2,1,8,9,10).AddTicks(1234560);
            var otherCalendar=labelType=="date"?matchingCalendar.AddDays(1):matchingCalendar.AddTicks(-10);
            var matchingTime=new TimeSpan(-1,-6,-1,0);
            if(transport is not null)
                transport.RowValue=(field,_)=>field switch
                {
                    "id"=>Transport.Id,"yz_project_id"=>catalog.YzProjectId,"target_id"=>101L,"name"=>"记录",
                    "target_name" when labelType=="time"=>locked==timeReadOnly?matchingTime:matchingTime.Add(TimeSpan.FromTicks(10)),
                    "target_name" when labelType is not null=>locked?otherCalendar:matchingCalendar,
                    "target_name" or "tree_name"=>locked?"锁定":null,"target_ids"=>locked?"[101]":"[]",
                    "tree_id"=>101L,
                    _ when field.StartsWith("metarill_multi_input_",StringComparison.Ordinal)=>locked?"[101]":"[]",_=>null
                };
            using var cachedFixture=cached?new SharedExcelReadTransport(assembly,example,"AutonameSource",actor:actor,
                authorization:authorization,mysqlDialect:true):null;
            using var session=transport is null?null:new DatabaseSession(new(){Provider="mysql",ExpectedDatabase="offline",
                ConnectionString="Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Connection Timeout=1"},null,transport);
            if(cachedFixture is not null)
            {
                cachedFixture.Add("AutonameSource",new Dictionary<string,object?>{["Id"]=Transport.Id,["Name"]="记录",
                    ["YzProjectId"]=catalog.YzProjectId,[tree?"TreeId":"TargetIds"]=tree?101L:"[101]",
                    [tree?"TreeName":"TargetNames"]=tree?"锁定":"[\"锁定\"]"});
                cachedFixture.Add("AutonameSource",new Dictionary<string,object?>{["Id"]=Transport.Id+1,["Name"]="空关系",
                    ["YzProjectId"]=catalog.YzProjectId,[tree?"TreeId":"TargetIds"]=tree?null:"[]",
                    [tree?"TreeName":"TargetNames"]=tree?null:"[]"});
            }
            object? service=cachedFixture?.GeneratedService;
            if(service is null)
            {
                var mapper=Activator.CreateInstance(assembly.GetType(example+".Generated.Mappers.AutonameSourceMapper",true)!,session);
                var args=new object?[]{session,mapper,new SnowflakeIdGenerator(947),Array.Empty<IRecordMutationObserver>(),Array.Empty<IRecordMutationGuard>()};
                service=Activator.CreateInstance(serviceType,serviceType.GetConstructors().Single().GetParameters().Length==6?[..args,authorization]:args)!;
            }
            if(!cached&&!tree)Assert.Null(entityType.GetProperty(array?"TargetNames":"TargetName"));
            var definitions=new ServiceCollection();definitions.AddLogging();definitions.AddControllers().AddApplicationPart(assembly)
                .AddJsonOptions(options=>JsonDefaults.CopyTo(options.JsonSerializerOptions));
            definitions.AddSingleton<IAgentHostResources>(new Resources(catalog,assembly));
            definitions.AddSingleton<IRuntimeAuthorization>(authorization);definitions.AddSingleton(serviceType,service);
            definitions.AddSingleton<GeneratedCapabilityIndex>();definitions.AddSingleton<AgentCapabilityCatalog>();
            var handler=new RuleHandler();var guard=new RuleExecutionGuard();
            definitions.AddSingleton<IOriginalBusinessButtonHandler>(handler);
            definitions.AddSingleton<IBusinessButtonExecutionGuard>(guard);
            definitions.AddSingleton<Metarill.Runtime.Security.ISecurityIdentityAccessor>(new RuleIdentity(new(actor,new HashSet<string>(),20,null)));
            definitions.AddSingleton<OriginalBusinessButtonExecutor>();
            using var services=definitions.BuildServiceProvider();
            var actions=services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToArray();
            DefaultHttpContext Context(ControllerActionDescriptor action)
            {
                var context=new DefaultHttpContext{RequestServices=services};
                context.Request.Method="POST";context.Request.ContentType="application/json";context.Request.Path="/"+action.AttributeRouteInfo!.Template;
                context.SetEndpoint(new Endpoint(_=>Task.CompletedTask,new EndpointMetadataCollection(action),"实际生成入口"));
                return context;
            }
            var update=Context(actions.Single(action=>action.ControllerTypeInfo.Assembly==assembly&&action.AttributeRouteInfo?.Template?.EndsWith("/201/update",StringComparison.Ordinal)==true));
            var button=Context(actions.Single(action=>action.MethodInfo.GetCustomAttribute<AgentActionAttribute>()?.Id=="derived-rule-probe"));
            var agent=services.GetRequiredService<AgentCapabilityCatalog>();var web=services.GetRequiredService<OriginalBusinessButtonExecutor>();
            var record=Transport.Id;
            byte[] Body()=>Encoding.UTF8.GetBytes($$"""{"id":"{{record}}"}""");
            Task CheckWrite()=>agent.ValidateRecordWriteInvocationAsync("page:201:update",update,Body());
            Task CheckAction()=>agent.ValidateActionInvocationAsync("action:derived-rule-probe",button,Body());
            Task<IActionResult> RunWeb()=>web.ExecuteAsync(new("86000",record.ToString(),JsonSerializer.SerializeToElement(
                new Dictionary<string,object?>{["id"]=record.ToString(),[alias]=labelType is not null?expected:array?Array.Empty<object>():null})),update);
            if(labelType is null||timeReadOnly)await Assert.ThrowsAsync<AgentTaskException>(CheckWrite);
            await Assert.ThrowsAsync<BusinessRuleException>(CheckAction);
            await Assert.ThrowsAsync<BusinessRuleException>(RunWeb);
            Assert.Equal(0,handler.Calls);
            locked=false;
            if(cached)record++;
            await CheckWrite();await CheckAction();await RunWeb();
            Assert.Equal(1,handler.Calls);
            Assert.Equal(1,guard.Calls);
            if(transport is not null)
            {
                Assert.All(transport.Commands,command=>Assert.Equal(IsolationLevel.RepeatableRead,command.Isolation));
                Assert.Equal(array?3:0,transport.Commands.Count(command=>command.Sql.StartsWith("SELECT multi_value.",StringComparison.Ordinal)));
                if(tree)Assert.All(transport.Commands,command=>
                {
                    Assert.Contains("WITH RECURSIVE",command.Sql,StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("autoname_tree",command.Sql);
                    Assert.Contains("`status`",command.Sql);
                });
            }
            if(control=="List")
            {
                var standalone=Path.Combine(directory,"standalone");
                new ApplicationPackager().Create(catalog,standalone,example,NonRedundantApplicationFixture.Root());
                await FunctionTableGenerationTests.BuildFullAsync(standalone);
            }
        }
        finally
        {
            if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);
        }
    }

    /// <summary>直接消费实际FreeSql查询对象的SQL，不复制ORM或权限算法。</summary>
    private static string QuerySql<T>(object query)where T:class=>((ISelect<T>)query).ToSql();
    /// <summary>手写显式动作只用于离线入口发现，产品仍从真实生成Service读取规则记录。</summary>
    private const string RuleProbeControllerSource="""
using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Runtime.Agent;
using Microsoft.AspNetCore.Mvc;
namespace Example.DerivedRule.Controllers;
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class RuleProbeRequest { public long Id {get;set;} }
[ApiController][Route("api/admin/custom/derived-rule")]
public sealed class RuleProbeController:ControllerBase
{
    /// <summary>本例仅验证门禁，不把测试处理器当成已迁移的实际业务。</summary>
    [HttpPost("probe")][AgentAction("derived-rule-probe","规则记录","86000")]
    public R<object> Probe([FromBody]RuleProbeRequest request,[FromQuery]string? parentId)=>R<object>.Success(new{id=request.Id,parentId});
}
""";
    private sealed class RuleIdentity(Metarill.Runtime.Security.AuthenticatedIdentity identity):Metarill.Runtime.Security.ISecurityIdentityAccessor
    {public Metarill.Runtime.Security.AuthenticatedIdentity RequireIdentity()=>identity;}
    /// <summary>记录只有门禁通过后才进入执行器，测试不伪造数据库租约或真实业务写入。</summary>
    private sealed class RuleExecutionGuard:Metarill.Core.Persistence.IBusinessButtonExecutionGuard
    {internal int Calls;public async Task<T> ExecuteAsync<T>(string project,string button,Func<Task<T>> action,CancellationToken cancellationToken=default){Calls++;return await action();}}
    private sealed class RuleHandler:IOriginalBusinessButtonHandler
    {internal int Calls;public string ButtonId=>"86000";public string Path=>"/admin/custom/derived-rule/probe";public Task<IActionResult> ExecuteAsync(OriginalBusinessButtonRequest request,CancellationToken cancellationToken){Calls++;return Task.FromResult<IActionResult>(new OkObjectResult(R<object>.Success(new{id=request.EntityId})));}}
    /// <summary>记录实际执行前父查询，在替身需要连接驱动前停止读取。</summary>
    private sealed class CapturedParentRead : Exception;

    /// <summary>固定授权替身仅给当前写操作与指定按钮，不提供普通query补权。</summary>
    private sealed class Authorization(RuntimeActor actor,string expectedPage="101"):IRuntimeAuthorization
    {
        internal string Operation="update",LastScope="",LastButtonScope="";internal bool Allow=true;internal int CurrentCalls;
        internal string? ParentPage;internal bool AllowParent=true;
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string page,string operation)
        {
            if(page==ParentPage&&operation=="list")
            {
                if(!AllowParent)throw new UnauthorizedAccessException("未授父字典查询权。");
                return;
            }
            Assert.Equal(expectedPage,page);
            if(!Allow||operation!=Operation)throw new UnauthorizedAccessException("未授其它操作。");
        }
        public void RequireButtonPermission(string page,string button){Assert.Equal(expectedPage,page);Assert.Equal("86000",button);if(!Allow)throw new UnauthorizedAccessException();}
        /// <summary>当前授权替身验证事务传递；不冒充正式角色锁或并发撤权。</summary>
        public Task RequireButtonCurrentAsync(string page,string button,RuntimeActor current,DbTransaction transaction,CancellationToken cancellationToken=default){Assert.Equal(actor,current);Assert.NotNull(transaction.Connection);RequireButtonPermission(page,button);CurrentCalls++;return Task.CompletedTask;}
        public ExactDataManageValues ResolveExactDataManage(string page,string operation,string field){RequirePagePermission(page,operation);LastScope=operation;return new(true,JsonSerializer.SerializeToElement("[\"只允许甲\"]"));}
        public ExactDataManageValues ResolveButtonExactDataManage(string page,string button,string field){RequireButtonPermission(page,button);LastButtonScope=button;return new(true,JsonSerializer.SerializeToElement("[\"只允许甲\"]"));}
    }
    private sealed class Resources(Metarill.Core.Metadata.MetadataCatalog catalog,Assembly? generatedAssembly=null):IAgentHostResources
    {public AgentHostCatalog AgentCatalog{get;}=AgentHostCatalog.ForApplication(catalog,generatedAssembly);public IReadOnlyList<Metarill.Runtime.Security.SecurityResourceCatalog> PublishedCatalogs=>[];public bool IsPlatformRealm(string project,string admin)=>false;}
    /// <summary>传输记录真实命令/参数/事务，仅返回固定测试行，不解析或模拟SQL授权判断。</summary>
    internal sealed class Transport(IReadOnlyDictionary<string,string> outputs):IDatabaseProvider
    {
        internal const long Id=9007199254740993;internal string ProjectId="54";internal string? DerivedValue="禁止";internal string TargetIds="[101,102]";internal string[] TargetNames=["快照甲","快照乙"];internal Action? OnRootRead;internal Func<string,string,object?>? RowValue;internal bool HasRow=true;internal long? CountResult;internal int Commits,Rollbacks;internal readonly List<(string Sql,object?[] Values,IsolationLevel Isolation,DbTransaction Transaction)> Commands=[];
        internal bool SupportsPhysicalParent;
        internal readonly List<(string Sql,object?[] Values,DbTransaction Transaction)> ParentReads=[];
        public string Name=>"mysql";public DatabaseCapabilities Capabilities=>new("mysql",true,false);public void Validate(DatabaseOptions options){}
        public IFreeSql CreateOrm(DatabaseOptions options)=>SupportsPhysicalParent
            ?new RuleTestMySqlProvider(this,options.ConnectionString):new MySqlDatabaseProvider().CreateOrm(options);
        public DbConnection CreateConnection(DatabaseOptions options)=>new Connection(this);public string QuoteIdentifier(string name)=>new MySqlDatabaseProvider().QuoteIdentifier(name);public string ParameterPlaceholder(string name)=>"@"+name;
        public ValueTask<DbTransaction> BeginReadSnapshotAsync(DbConnection connection,CancellationToken cancellationToken=default)=>connection.BeginTransactionAsync(IsolationLevel.RepeatableRead,cancellationToken);
        public Task EnsureReadSnapshotAsync(DbTransaction transaction,CancellationToken cancellationToken=default){Assert.Equal(IsolationLevel.RepeatableRead,transaction.IsolationLevel);return Task.CompletedTask;}
        /// <summary>分页和 Excel 用例可显式提供计数，其余用例继续拒绝意外 COUNT。</summary>
        internal long Count(DbCommand command,DbTransaction? transaction)
        {
            if(CountResult is not {} count||!command.CommandText.StartsWith("SELECT COUNT(*)",StringComparison.Ordinal))
                throw new NotSupportedException("禁止未声明的COUNT或标量查询");
            Record(command,transaction);
            return count;
        }
        /// <summary>保存真实 SQL、实参和执行事务。</summary>
        private void Record(DbCommand command,DbTransaction? transaction)
        {
            Assert.NotNull(transaction);Assert.StartsWith("SELECT ",command.CommandText);Commands.Add((command.CommandText,command.Parameters.Cast<DbParameter>().Select(value=>value.Value).ToArray(),transaction.IsolationLevel,transaction));
        }
        internal DbDataReader Read(DbCommand command,DbTransaction? transaction,bool physicalParent)
        {
            var data=new DataTable();
            // 普通物理父预检由 FreeSql 发出。保留实际参数和事务，父查询只回送合成的主键投影。
            if(physicalParent)
            {
                Assert.Contains("FROM `mt_exact_nr_group`",command.CommandText);
                Assert.NotNull(transaction);
                Assert.Equal(IsolationLevel.RepeatableRead,transaction.IsolationLevel);
                ParentReads.Add((command.CommandText,command.Parameters.Cast<DbParameter>().Select(value=>value.Value).ToArray(),transaction));
                data.Columns.Add("id",typeof(long));
                data.Rows.Add(71L);
                return data.CreateDataReader();
            }
            if(command.CommandText.StartsWith("SELECT COUNT(*)",StringComparison.Ordinal))
            {
                var count=Count(command,transaction);
                data.Columns.Add("total",typeof(long));data.Columns.Add("invalid",typeof(long));
                data.Rows.Add(count,0L);return data.CreateDataReader();
            }
            Record(command,transaction);
            if(command.CommandText.StartsWith("SELECT multi_value.",StringComparison.Ordinal))
            {
                data.Columns.Add("id",typeof(long));
                data.Columns.Add("name",typeof(string));
                var names=Assert.IsType<Transaction>(transaction).Names;
                for(var index=0;index<names.Length;index++)data.Rows.Add(101L+index,names[index]);
                return data.CreateDataReader();
            }
            var extras = System.Text.RegularExpressions.Regex.Matches(command.CommandText,
                @" AS `(metarill_(?:multi_input|cross_input|cross_valid|rule_value)_[0-9]+)`")
                .Select(match => match.Groups[1].Value).ToArray();
            // 分批补名的所有权参数来自根记录投影。替身按实际别名回送父字段，不能只回传多选 ID。
            var owners = System.Text.RegularExpressions.Regex.Matches(command.CommandText,
                @"`([A-Za-z0-9_]+)` AS `(metarill_multi_owner_[0-9]+)`")
                .ToDictionary(match => match.Groups[2].Value, match => match.Groups[1].Value, StringComparer.Ordinal);
            var columns = outputs.Keys.Concat(extras).Concat(owners.Keys).ToArray();
            foreach (var name in columns) data.Columns.Add(name, typeof(object));
            if (HasRow) data.Rows.Add(columns.Select(Value).ToArray());
            OnRootRead?.Invoke();
            return data.CreateDataReader();

            object Value(string name)
            {
                name = owners.GetValueOrDefault(name, name);
                if (RowValue is not null) return RowValue(name, command.CommandText) ?? DBNull.Value;
                if (extras.Contains(name)) return TargetIds;
                return name switch
                {
                    "id" => Id, "customer_notes" or "customer_NOTES" => DerivedValue ?? (object)DBNull.Value, "target_ids" => TargetIds,
                    "name" or "private_payload" => "只允许甲", "yz_project_id" => ProjectId, "customer_id" => "9",
                    "group_id" or "parent_id" => "71", _ => DBNull.Value
                };
            }
        }
    }
    /// <summary>借用实际 MySQL 翻译和参数，只把 ORM 的命令工厂换成与固定查询共用的离线传输。</summary>
    private sealed class RuleTestMySqlProvider : MySqlProvider<RuleTestMySqlProvider>
    {
        private readonly AdoProvider original;
        private int disposed;
        public RuleTestMySqlProvider(Transport transport,string connectionString)
            :base(connectionString,[],()=>new Connection(transport))
        {
            original=(AdoProvider)Ado;
            Ado=new RuleTestAdo(original,transport);
            CodeFirst.IsAutoSyncStructure=false;
            CodeFirst.IsGenerateCommandParameterWithLambda=true;
        }

        public override void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            try{base.Dispose();}
            finally{original.Dispose();}
        }
    }

    private sealed class RuleTestAdo : AdoProvider
    {
        private readonly AdoProvider original;
        private readonly Transport transport;
        internal RuleTestAdo(AdoProvider original,Transport transport)
            :base(original.DataType,original.ConnectionString,original.SlaveConnectionStrings)
        {
            this.original=original;
            this.transport=transport;
            _util=original._util;
            MasterPool=original.MasterPool;
            Identifier=original.Identifier;
        }

        public override DbCommand CreateCommand()=>new Command(null,transport,physicalParent:true);
        public override DbParameter[] GetDbParamtersByObject(string sql,object obj)=>original.GetDbParamtersByObject(sql,obj);
        public override object AddslashesProcessParam(object param,Type mapType,ColumnInfo mapColumn)=>original.AddslashesProcessParam(param,mapType,mapColumn);
        public override void ReturnConnection(IObjectPool<DbConnection> pool,FreeSql.Internal.ObjectPool.Object<DbConnection> connection,Exception error)
            =>original.ReturnConnection(pool,connection,error);
    }

    private sealed class Connection(Transport owner):DbConnection
    {
        private ConnectionState state;[AllowNull]public override string ConnectionString{get;set;}="";public override string Database=>"offline";public override string DataSource=>"offline";public override string ServerVersion=>"8.4";public override ConnectionState State=>state;public override void Open()=>state=ConnectionState.Open;public override void Close()=>state=ConnectionState.Closed;public override void ChangeDatabase(string databaseName)=>throw new NotSupportedException();protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)=>new Transaction(this,owner,isolationLevel);protected override DbCommand CreateDbCommand()=>new Command(this,owner);
    }
    private sealed class Transaction(DbConnection connection,Transport owner,IsolationLevel isolation):DbTransaction
    {internal readonly string[] Names=owner.TargetNames.ToArray();public override IsolationLevel IsolationLevel=>isolation;protected override DbConnection DbConnection=>connection;public override void Commit()=>owner.Commits++;public override void Rollback()=>owner.Rollbacks++;}
    private sealed class Command(DbConnection? connection,Transport owner,bool physicalParent=false):DbCommand
    {
        private readonly MySqlCommand parameters=new();[AllowNull]public override string CommandText{get;set;}="";public override int CommandTimeout{get;set;}public override CommandType CommandType{get;set;}public override bool DesignTimeVisible{get;set;}public override UpdateRowSource UpdatedRowSource{get;set;}protected override DbConnection? DbConnection{get;set;}=connection;protected override DbTransaction? DbTransaction{get;set;}protected override DbParameterCollection DbParameterCollection=>parameters.Parameters;protected override DbParameter CreateDbParameter()=>new MySqlParameter();public override void Cancel(){}public override void Prepare(){}public override object? ExecuteScalar()=>owner.Count(this,DbTransaction);public override int ExecuteNonQuery()=>throw new NotSupportedException("禁止DML");protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)=>owner.Read(this,DbTransaction,physicalParent);
    }
}
