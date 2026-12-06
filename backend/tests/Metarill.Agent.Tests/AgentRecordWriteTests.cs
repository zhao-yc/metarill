using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Security;
using Metarill.Runtime.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Agent.Tests
{
    /// <summary>真实MVC和中间件／真实任务存储；scope结果明确为夹具，不把本例当成SQL或数据库验收。</summary>
    public sealed class AgentRecordWriteTests
    {
        [Theory][InlineData("Update","update")][InlineData("Delete","delete")][InlineData("Copy","copy")]
        public async Task Readonly_original_is_rejected_before_task_or_business_despite_client_echo(string action,string operation)
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory);fixture.Reader.Locked=true;var context=fixture.Context(action,operation,"{\"id\":\"7\",\"name\":\"客户端值\",\"isLocked\":false}");var calls=0;
            await new AgentTaskMiddleware(_=>{calls++;return Task.CompletedTask;}).InvokeAsync(context);
            Assert.Equal(403,context.Response.StatusCode);Assert.Equal(0,calls);Assert.Equal(0,TaskCount(memory));Assert.Equal(1,fixture.Reader.Calls);Assert.Equal(operation,fixture.Reader.Operation);Assert.Equal(7,fixture.Reader.Id);Assert.DoesNotContain("detail",fixture.Authorization.Operations);
            using var response=JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());var error=response.RootElement.GetProperty("map").GetProperty("agentError");Assert.Equal("not_applied",error.GetProperty("outcome").GetString());Assert.Equal("fix_request",error.GetProperty("recovery").GetString());Assert.False(error.GetProperty("retryable").GetBoolean());
        }
        [Theory][InlineData("Update","update")][InlineData("Delete","delete")][InlineData("Copy","copy")]
        public async Task Writable_original_enters_task_only_after_scope_and_preserves_body(string action,string operation)
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory);var body="{\"id\":\"7\",\"name\":\"旧整实体\",\"isLocked\":true}";var context=fixture.Context(action,operation,body);var calls=0;
            await new AgentTaskMiddleware(async current=>
            {
                calls++;Assert.Equal(1,fixture.Reader.Calls);Assert.Equal("running",SqlRowStore.Text(Assert.Single(memory.Provider.Rows["sys_agent_task"]),"status"));
                Assert.Equal(body,await new StreamReader(current.Request.Body,Encoding.UTF8,leaveOpen:true).ReadToEndAsync());
                await current.Response.WriteAsJsonAsync(R<object>.Success(new{id="7"}),JsonDefaults.Options);
            }).InvokeAsync(context);
            Assert.Equal(1,calls);Assert.Equal(1,TaskCount(memory));Assert.Equal(operation,fixture.Reader.Operation);Assert.Equal("succeeded",SqlRowStore.Text(Assert.Single(memory.Provider.Rows["sys_agent_task"]),"status"));Assert.DoesNotContain("detail",fixture.Authorization.Operations);
        }
        [Theory][InlineData("{}")][InlineData("{\"id\":null}")][InlineData("{\"id\":\"7\",\"id\":\"8\"}")][InlineData("{\"Id\":\"7\"}")][InlineData("{\"id\":\"1e2\"}")][InlineData("[]")][InlineData("{\"id\":true}")][InlineData("{\"id\":{}}")][InlineData("{\"id\":[]}")][InlineData("{\"id\":9223372036854775808}")][InlineData("{\"id\":1.5}")]
        public async Task Invalid_legacy_id_is_rejected_without_query_or_task(string body)
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory);var context=fixture.Context("Update","update",body);var calls=0;
            await new AgentTaskMiddleware(_=>{calls++;return Task.CompletedTask;}).InvokeAsync(context);Assert.Equal(400,context.Response.StatusCode);Assert.Equal(0,calls);Assert.Equal(0,fixture.Reader.Calls);Assert.Equal(0,TaskCount(memory));
        }
        [Fact]
        public async Task Missing_confirmation_never_reads_original_or_registers_task()
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory);var context=fixture.Context("Update","update","{\"id\":7}");context.Request.Headers.Remove("X-Yzp-Agent-Confirm");
            await new AgentTaskMiddleware(_=>throw new InvalidOperationException("不应调用")).InvokeAsync(context);Assert.Equal(400,context.Response.StatusCode);Assert.Equal(0,fixture.Reader.Calls);Assert.Equal(0,TaskCount(memory));
        }
        [Theory][InlineData("missing")][InlineData("revoked")][InlineData("parent")]
        public async Task Actual_scope_or_operation_denial_cannot_create_task(string scenario)
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory,parentRequired:scenario=="parent");fixture.Reader.Visible=scenario!="missing";fixture.Authorization.Allow=scenario!="revoked";
            var context=fixture.Context("Update","update","{\"id\":7}");if(scenario=="parent")context.Request.QueryString=new("?parentId=8");
            await new AgentTaskMiddleware(_=>throw new InvalidOperationException("不应调用")).InvokeAsync(context);Assert.Equal(403,context.Response.StatusCode);Assert.Equal(0,TaskCount(memory));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Parent_scope_denial_returns_the_original_agent_error_without_creating_a_task(bool synchronous)
        {
            using var memory=new PrincipalRealmFixture();
            using var fixture=new Fixture(memory,parentRequired:true);
            fixture.Reader.ReadError=new RecordParentScopeException("父范围内部诊断。");
            fixture.Reader.SynchronousError=synchronous;
            var context=fixture.Context("Copy","copy","{}");
            context.Request.QueryString=new("?parentId=9");
            var writes=0;
            await new AgentTaskMiddleware(_=>{writes++;return Task.CompletedTask;}).InvokeAsync(context);
            Assert.Equal(403,context.Response.StatusCode);
            Assert.Equal(0,writes);
            Assert.Equal(0,TaskCount(memory));
            Assert.Equal(1,fixture.Reader.Calls);
            using var response=JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
            var error=response.RootElement.GetProperty("map").GetProperty("agentError");
            Assert.Equal("YZP_CAPABILITY_DENIED",error.GetProperty("code").GetString());
            Assert.Equal("not_applied",error.GetProperty("outcome").GetString());
            Assert.Equal("fix_request",error.GetProperty("recovery").GetString());
            Assert.False(error.GetProperty("retryable").GetBoolean());
            Assert.Equal("父记录不存在或当前写操作无权访问。",response.RootElement.GetProperty("msg").GetString());
        }

        [Fact]
        public async Task Unexpected_parent_read_failure_is_not_reported_as_a_scope_denial()
        {
            using var memory=new PrincipalRealmFixture();
            using var fixture=new Fixture(memory,parentRequired:true);
            fixture.Reader.ReadError=new InvalidOperationException("测试查询故障。");
            var context=fixture.Context("Copy","copy","{}");
            context.Request.QueryString=new("?parentId=9");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>
                new AgentTaskMiddleware(_=>throw new Exception("不应调用写入。")).InvokeAsync(context));
            Assert.Equal(1,fixture.Reader.Calls);
            Assert.Equal(0,TaskCount(memory));
        }
        [Fact]
        public async Task Required_parent_and_string_long_id_use_actual_mvc_sources()
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory,parentRequired:true);fixture.Reader.VisibleId=9007199254740993;var context=fixture.Context("Update","update","{\"id\":\"9007199254740993\",\"isLocked\":true}");context.Request.QueryString=new("?parentId=9");
            await new AgentTaskMiddleware(current=>current.Response.WriteAsJsonAsync(R<object>.Success(new{id="9007199254740993"}),JsonDefaults.Options)).InvokeAsync(context);
            Assert.Equal(200,context.Response.StatusCode);Assert.Equal(9007199254740993,fixture.Reader.Id);Assert.Equal("9",fixture.Reader.Parent);Assert.Equal(1,TaskCount(memory));
        }
        /// <summary>已发布的文本父键保留原值，任务只能在真实记录预检后登记。</summary>
        [Theory]
        [InlineData("Update", "update", "\u00A0", 200)]
        [InlineData("Delete", "delete", "\u2007", 200)]
        [InlineData("Copy", "copy", "\u202F", 200)]
        [InlineData("Update", "update", " 001-A & ", 200)]
        [InlineData("Update", "update", "\u001C", 400)]
        [InlineData("Copy", "copy", "\u00A0", 403)]
        public async Task Generated_write_uses_the_published_text_parent_without_rebinding(
            string action, string operation, string parentId, int expectedStatus)
        {
            using var memory = new PrincipalRealmFixture();
            using var fixture = new Fixture(memory, parentRequired: true);
            fixture.Reader.ExpectedParent = expectedStatus == 403 ? "foreign" : parentId;
            var context = fixture.Context(action, operation, "{\"id\":7}");
            context.Request.QueryString = QueryString.Create("parentId", parentId);
            var writes = 0;

            await new AgentTaskMiddleware(current =>
            {
                writes++;
                Assert.Equal(parentId, current.Request.Query["parentId"].ToString());
                Assert.Equal(1, fixture.Reader.Calls);
                Assert.Equal("running", SqlRowStore.Text(Assert.Single(memory.Provider.Rows["sys_agent_task"]), "status"));
                return current.Response.WriteAsJsonAsync(R<object>.Success(new { id = "7" }), JsonDefaults.Options);
            }).InvokeAsync(context);

            Assert.Equal(expectedStatus, context.Response.StatusCode);
            Assert.Equal(expectedStatus == 400 ? 0 : 1, fixture.Reader.Calls);
            if (expectedStatus != 400) Assert.Equal(parentId, fixture.Reader.Parent);
            Assert.Equal(expectedStatus == 200 ? 1 : 0, writes);
            Assert.Equal(writes, TaskCount(memory));
        }

        [Theory][InlineData("nonsense")][InlineData("isLocked()")][InlineData("this.entity.constructor")]
        public void Unsupported_condition_excludes_writes_without_removing_read_directory(string condition)
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory,condition:condition);fixture.Authorization.AllowDetail=true;
            Assert.Throws<UnauthorizedAccessException>(()=>fixture.Catalog.Describe("page:41001:update"));Assert.Equal("detail",fixture.Catalog.Describe("page:41001:detail").Operation);
        }
        [Fact]
        public void Legacy_controller_without_marker_does_not_publish_unproved_record_write()
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory);fixture.Authorization.AllowDetail=true;
            Assert.Throws<UnauthorizedAccessException>(()=>fixture.Catalog.Describe("page:41002:update"));Assert.Equal("detail",fixture.Catalog.Describe("page:41002:detail").Operation);
        }
        [Fact]
        public async Task Web_requests_keep_original_path_without_agent_readonly_interception()
        {
            using var memory=new PrincipalRealmFixture();using var fixture=new Fixture(memory);var context=fixture.Context("Update","update","{\"id\":7}");context.Items.Remove(typeof(AgentRequestIdentity));fixture.Reader.Locked=true;var calls=0;
            await new AgentTaskMiddleware(_=>{calls++;return Task.CompletedTask;}).InvokeAsync(context);Assert.Equal(1,calls);Assert.Equal(0,fixture.Reader.Calls);Assert.Equal(0,TaskCount(memory));
        }
        /// <summary>试图写入只读行或无效对象时，Agent 必须在创建任务前拒绝。</summary>
        [Theory]
        [InlineData("""{"flags":{"locked":true}}""", 403)]
        [InlineData("""{"flags":{"locked":false}}""", 200)]
        [InlineData("""{"flags":{}}""", 403)]
        [InlineData("[]", 403)]
        [InlineData("无效", 403)]
        public async Task Page_write_checks_persisted_json_text_before_creating_a_task(string json, int status)
        {
            using var memory = new PrincipalRealmFixture();
            using var fixture = new Fixture(memory, condition: "rulePayload.flags.locked === true");
            fixture.Reader.RulePayload = json;
            var context = fixture.Context("Update", "update", """{"id":"7"}""");
            await new AgentTaskMiddleware(current => current.Response.WriteAsJsonAsync(R<object>.Success(new { id = "7" }), JsonDefaults.Options)).InvokeAsync(context);
            Assert.Equal(status, context.Response.StatusCode);
            Assert.Equal(status == 200 ? 1 : 0, TaskCount(memory));
        }

        /// <summary>已保存的复选数组控制普通写入。缺失或无效长度在任务入账前拒绝。</summary>
        [Theory]
        [InlineData("[]",200)]
        [InlineData("""["9007199254740993"]""",403)]
        [InlineData("""{"length":0}""",403)]
        [InlineData(null,403)]
        public async Task Array_length_is_checked_before_agent_write_task(string? selected, int status)
        {
            using var memory = new PrincipalRealmFixture();
            using var fixture = new Fixture(memory, condition:"selectedIds.length > 0");
            fixture.Reader.SelectedIds = selected;
            var context = fixture.Context("Update","update","""{"id":"7","selectedIds":[]}""");
            await new AgentTaskMiddleware(current => current.Response.WriteAsJsonAsync(R<object>.Success(new{id="7"}),JsonDefaults.Options)).InvokeAsync(context);
            Assert.Equal(status,context.Response.StatusCode);
            Assert.Equal(status==200?1:0,TaskCount(memory));
        }

        /// <summary>TIME 等值锁定依据实际原记录，与已显示值一致，仍早于 Agent 任务入账。</summary>
        [Theory]
        [InlineData("-30:01:02.123456", 403)]
        [InlineData("-30:01:02.123457", 200)]
        [InlineData(null, 200)]
        [InlineData("12:34:00", 403, "opensAt === '12:34'", true)]
        [InlineData("-30:01:02.123456", 403, "opens_at < '-30:01:02.123455'")]
        [InlineData("-30:01:02.123454", 200, "opens_at < '-30:01:02.123455'")]
        [InlineData("-01:00", 403, "opensAt === '12:34'", true)]
        public async Task Time_rules_check_the_original_record_before_agent_task(string? original, int status,
            string condition="opensAt === '-30:01:02.123456'",bool clock=false)
        {
            using var memory = new PrincipalRealmFixture();
            using var fixture = new Fixture(memory, condition:condition, clock:clock);
            fixture.Reader.OpensAt = SqlTimeValue.ParseText(original);
            var context = fixture.Context("Update", "update", """{"id":"7"}""");
            await new AgentTaskMiddleware(current => current.Response.WriteAsJsonAsync(R<object>.Success(new { id = "7" }), JsonDefaults.Options)).InvokeAsync(context);
            Assert.Equal(status, context.Response.StatusCode);
            Assert.Equal(status == 200 ? 1 : 0, TaskCount(memory));
        }

        /// <summary>平台和独立包的日期文本各自参加只读判断，月份字段按原日期回显。</summary>
        [Theory]
        [InlineData(false,"expiresAt === '2027-02-03 04:05:06'",403)]
        [InlineData(true,"expiresAt === '2027-02-03T04:05:06.123456'",403)]
        [InlineData(false,"expiresAt >= '2027-02-03 00:00:00'",403)]
        [InlineData(true,"expiresAt >= '2027-02-04T00:00:00'",200)]
        [InlineData(false,"billingMonth === '2027-02-01'",403)]
        [InlineData(true,"billingMonth === '2027-02-01'",403)]
        [InlineData(true,"billingMonth === '2027-03-01'",200)]
        [InlineData(false,"billingMonth === '2027-02-01T09:10:11.123456'",403)]
        [InlineData(true,"'2027-02-01 00:00:00' === billing_month",403)]
        [InlineData(false,"businessDay === '2027-02-03'",403)]
        [InlineData(true,"businessDay === '2027-02-03'",403)]
        [InlineData(false,"expires_at === '2027-02-03T04:05:06.000000'",403)]
        [InlineData(true,"expiresAt === '2027-02-03 04:05:06.1234560'",403)]
        [InlineData(true,"'2027-02-03 04:05:06.123455' < expiresAt",403)]
        [InlineData(true,"expiresAt >= '2027-02-03 04:05:06.123457'",200)]
        [InlineData(true,"expiresAt === '2027-02-03T04:05:06.123456Z'",403,true)]
        [InlineData(true,"expiresAt === '2027-02-03T04:05:06.123456+00:00'",200,true)]
        public async Task Calendar_rules_match_the_host_detail_values_before_agent_write(bool standalone,string condition,int status,bool utc=false)
        {
            using var memory = new PrincipalRealmFixture();
            using var fixture = new Fixture(memory,condition:condition,standaloneCalendar:standalone);
            fixture.Reader.ExpiresAt = new DateTime(2027,2,3,4,5,6,utc?DateTimeKind.Utc:DateTimeKind.Unspecified).AddTicks(1234560);
            fixture.Reader.BillingMonth = new DateTime(2027,2,1);
            fixture.Reader.BusinessDay = new DateTime(2027,2,3);
            var context = fixture.Context("Update","update","""{"id":"7","expiresAt":null,"billingMonth":null}""");
            await new AgentTaskMiddleware(current => current.Response.WriteAsJsonAsync(R<object>.Success(new{id="7"}),JsonDefaults.Options)).InvokeAsync(context);
            Assert.Equal(status,context.Response.StatusCode);
            Assert.Equal(status==200?1:0,TaskCount(memory));
        }

        private static int TaskCount(PrincipalRealmFixture memory)=>memory.Provider.Rows.TryGetValue("sys_agent_task",out var rows)?rows.Count:0;
        private sealed class Fixture:IDisposable
        {
            internal readonly RecordWriteReader Reader=new();internal readonly RecordWriteAuthorization Authorization=new();internal readonly ServiceProvider Services;internal readonly AgentCapabilityCatalog Catalog;private readonly IActionDescriptorCollectionProvider actions;
            internal Fixture(PrincipalRealmFixture memory,bool parentRequired=false,string condition="isLocked",bool standaloneCalendar=false,bool clock=false)
            {
                Reader.RequireParent=parentRequired;var source=new MetadataCatalog{YzProjectId="100"};
                source.ConfigTables.Add(new(){Id="41000",TableName="record_write_fixture",YzProjectId="100"});source.ConfigTables.Add(new(){Id="41100",TableName="old_record_fixture",YzProjectId="100"});
                foreach(var(table,id)in new[]{("41000","41001"),("41100","41002")})source.ConfigPages.Add(new(){Id=id,ConfigTableId=table,YzProjectId="100",IsNew=1,IsDelete=1,IsCopy=1,WhereSql=parentRequired?"parent_id=@parentId":"",Extra=new(){["isUpdate"]=JsonSerializer.SerializeToElement(1),["readOnlyCondition"]=JsonSerializer.SerializeToElement(condition)}});
                foreach(var(table,prefix)in new[]{("41000","42"),("41100","43")})
                {source.ConfigColumns.Add(new(){Id=prefix+"01",ConfigTableId=table,ColumnName="id",LogicalType="int64"});source.ConfigColumns.Add(new(){Id=prefix+"02",ConfigTableId=table,ColumnName="name",LogicalType="string"});source.ConfigColumns.Add(new(){Id=prefix+"03",ConfigTableId=table,ColumnName="is_locked",LogicalType="bool"});}
                source.ConfigColumns.Add(new(){Id="4204",ConfigTableId="41000",ColumnName="rule_payload",LogicalType="json"});
                source.ConfigColumns.Add(new(){Id="4205",ConfigTableId="41000",ColumnName="opens_at",LogicalType="time",ControlKind=clock?"time":""});
                source.ConfigPageColumns.Add(new(){Id="410014205",ConfigPageId="41001",ConfigColumnId="4205",IsShow=1});
                source.ConfigColumns.Add(new(){Id="4206",ConfigTableId="41000",ColumnName="selected_ids",LogicalType="text",ControlKind="MultiCheckBoxDatabase"});
                source.ConfigColumns.Add(new(){Id="4207",ConfigTableId="41000",ColumnName="expires_at",LogicalType="datetime",ControlKind="date_time"});
                source.ConfigColumns.Add(new(){Id="4208",ConfigTableId="41000",ColumnName="billing_month",LogicalType="date",ControlKind="Month"});
                source.ConfigColumns.Add(new(){Id="4209",ConfigTableId="41000",ColumnName="business_day",LogicalType="date",ControlKind="date"});
                foreach(var id in new[]{"4207","4208","4209"})
                    source.ConfigPageColumns.Add(new(){Id="41001"+id,ConfigPageId="41001",ConfigColumnId=id,IsShow=1});
                var services=new ServiceCollection();services.AddLogging();services.AddControllers().AddApplicationPart(typeof(Generated.Controllers.RecordWriteFixtureController).Assembly).AddJsonOptions(options=>
                {
                    if (standaloneCalendar) JsonDefaults.ConfigureOriginalCalendarInput(options.JsonSerializerOptions);
                    else JsonDefaults.CopyTo(options.JsonSerializerOptions);
                });
                services.AddSingleton<IAgentHostResources>(new Resources(source));services.AddSingleton<IRuntimeAuthorization>(Authorization);services.AddSingleton(Reader);services.AddSingleton<GeneratedCapabilityIndex>();services.AddSingleton<AgentCapabilityCatalog>();services.AddSingleton(new AgentTaskOptions());services.AddSingleton(new AgentTaskStore(memory.Store,memory.Ids,new()));
                Services=services.BuildServiceProvider();Catalog=Services.GetRequiredService<AgentCapabilityCatalog>();actions=Services.GetRequiredService<IActionDescriptorCollectionProvider>();
            }
            internal DefaultHttpContext Context(string action,string operation,string body)
            {
                var descriptor=actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>().Single(value=>value.ControllerTypeInfo.AsType()==typeof(Generated.Controllers.RecordWriteFixtureController)&&value.ActionName==action);
                var context=new DefaultHttpContext{RequestServices=Services};context.Request.Method=operation=="delete"?"DELETE":"POST";context.Request.ContentType="application/json";context.Request.Path="/api/admin/auto/record_write_fixture/41001"+(operation=="copy"?"/copy/7":operation=="delete"?"":"/update");context.Request.RouteValues["id"]="7";context.SetEndpoint(new Endpoint(_=>Task.CompletedTask,new EndpointMetadataCollection(descriptor),action));
                context.Items[typeof(AgentRequestIdentity)]=new AgentRequestIdentity(new(Authorization.RequireActor(),new HashSet<string>(),1,2),"agent",2);context.Request.Headers["X-Yzp-Agent-Capability"]="page:41001:"+operation;context.Request.Headers["X-Yzp-Agent-Confirm"]="true";context.Request.Headers["X-Yzp-Agent-Request-Id"]=Guid.NewGuid().ToString("D");context.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes(body));context.Response.Body=new MemoryStream();return context;
            }
            public void Dispose()=>Services.Dispose();
        }
        private sealed class Resources(MetadataCatalog catalog):IAgentHostResources
        {public AgentHostCatalog AgentCatalog{get;}=AgentHostCatalog.ForApplication(catalog);public IReadOnlyList<SecurityResourceCatalog> PublishedCatalogs=>[];public bool IsPlatformRealm(string project,string admin)=>false;}
    }
    public sealed class RecordWriteAuthorization:IRuntimeAuthorization
    {
        internal bool Allow=true,AllowDetail;internal readonly List<string> Operations=[];private readonly RuntimeActor actor=new(8,"原记录测试",false,"100","200");
        public RuntimeActor RequireActor()=>actor;
        public void RequirePagePermission(string page,string operation){Operations.Add(operation);if(!Allow||operation=="detail"&&!AllowDetail)throw new UnauthorizedAccessException("操作已撤销。");}
    }
    public sealed class RecordWriteReader
    {
        internal bool Locked,Visible=true,RequireParent;internal long VisibleId=7,Id;internal string? Parent,Operation,RulePayload,SelectedIds;internal int Calls;
        internal string ExpectedParent = "9";
        internal Exception? ReadError;internal bool SynchronousError;
        internal TimeSpan? OpensAt;
        internal DateTime? ExpiresAt,BillingMonth,BusinessDay;
        /// <summary>仅用返回行替身证明绑定/时序，真实范围SQL由生成包验证。</summary>
        public Task<RecordWriteEntity?> ReadAgentRecord41001Async(long id,string? parent,string operation,RuntimeActor actor,IRuntimeAuthorization authorization,CancellationToken token)
        {
            Calls++;Id=id;Parent=parent;Operation=operation;
            Assert.Equal(authorization.RequireActor(),actor);
            authorization.RequirePagePermission("41001",operation);
            if(ReadError is {} error)
            {
                if(SynchronousError)throw error;
                return Task.FromException<RecordWriteEntity?>(error);
            }
            return Task.FromResult(Visible&&id==VisibleId&&(!RequireParent||parent==ExpectedParent)?new RecordWriteEntity{Id=id,IsLocked=Locked,RulePayload=RulePayload,OpensAt=OpensAt,SelectedIds=SelectedIds,ExpiresAt=ExpiresAt,BillingMonth=BillingMonth,BusinessDay=BusinessDay}:null);
        }
    }
    public sealed class RecordWriteEntity
    {
        [JsonPropertyName("id")]public long Id{get;set;}
        [JsonPropertyName("isLocked")][FreeSql.DataAnnotations.Column(Name="is_locked")]public bool IsLocked{get;set;}
        [JsonPropertyName("rulePayload")][FreeSql.DataAnnotations.Column(Name="rule_payload")]public string? RulePayload{get;set;}
        [JsonPropertyName("opensAt")][FreeSql.DataAnnotations.Column(Name="opens_at")]public TimeSpan? OpensAt{get;set;}
        [JsonPropertyName("selectedIds")][FreeSql.DataAnnotations.Column(Name="selected_ids")]public string? SelectedIds{get;set;}
        [JsonPropertyName("expiresAt")][FreeSql.DataAnnotations.Column(Name="expires_at")]public DateTime? ExpiresAt{get;set;}
        [JsonPropertyName("billingMonth")][FreeSql.DataAnnotations.Column(Name="billing_month")]public DateTime? BillingMonth{get;set;}
        [JsonPropertyName("businessDay")][FreeSql.DataAnnotations.Column(Name="business_day")]public DateTime? BusinessDay{get;set;}
        public string Unpublished=>throw new InvalidOperationException("不得读取未发布属性。");
    }
}
namespace Metarill.Agent.Tests.Generated.Controllers
{
    [ApiController,Route("api/admin/auto/record_write_fixture/41001"),GeneratedAgentWriteAccess("100","41001","41000",typeof(RecordWriteEntity),typeof(RecordWriteReader),nameof(RecordWriteReader.ReadAgentRecord41001Async),PreservesTextParentKey=true)]
    public sealed class RecordWriteFixtureController(RecordWriteReader reader):ControllerBase
    {
        [HttpPost("update"),LegacyPageWriteRequest(typeof(RecordWriteRequest))]public R<string> Update([FromBody]JsonElement entity,[FromQuery]string? parentId){_=reader;return R<string>.Success();}
        [HttpDelete,LegacyPageWriteRequest(typeof(RecordWriteRequest))]public R<string> Delete([FromBody]JsonElement entity,[FromQuery]string? parentId)=>R<string>.Success();
        [HttpPost("copy/{id}")]public R<string> Copy(long id,[FromQuery]string? parentId)=>R<string>.Success();
        [HttpGet("detail/{id}")]public R<string> Detail(long id)=>R<string>.Success();
    }
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]public sealed class RecordWriteRequest{[JsonPropertyName("id")]public long Id{get;set;}public Optional<string?> Name{get;set;}}
    [ApiController,Route("api/admin/auto/old_record_fixture/41002")]
    public sealed class OldRecordFixtureController:ControllerBase
    {
        [HttpPost("update"),LegacyPageWriteRequest(typeof(RecordWriteRequest))]public R<string> Update([FromBody]JsonElement entity)=>R<string>.Success();
        [HttpGet("detail/{id}")]public R<string> Detail(long id)=>R<string>.Success();
    }
}
