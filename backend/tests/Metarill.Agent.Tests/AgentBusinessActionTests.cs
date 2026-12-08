using System.Reflection;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Metarill.Agent.Tests
{
    /// <summary>真实MVC发现、严格JSON绑定及中间件前置门禁；模拟实体读取，不冒充实库范围SQL验收。</summary>
    public sealed partial class AgentBusinessActionTests
    {
        [Fact]
        public void Declared_actions_publish_fixed_button_confirmation_and_typed_schema_without_page_permission()
        {
            using var fixture = new Fixture();
            var preview = fixture.Catalog.Describe("action:fixture.preview"); var complete = fixture.Catalog.Describe("action:fixture.complete");
            Assert.Equal("action", preview.Operation); Assert.Equal("31", preview.ButtonId); Assert.False(preview.ConfirmationRequired);
            Assert.True(complete.ConfirmationRequired); Assert.Equal("确认处理？", complete.ConfirmationMessage);
            Assert.Equal("/admin/custom/agent-fixture/preview", preview.Path); Assert.Equal("21", preview.PageId);
            using var schema = JsonDocument.Parse(JsonSerializer.Serialize(preview.RequestSchema));
            Assert.False(schema.RootElement.GetProperty("additionalProperties").GetBoolean());
            Assert.True(schema.RootElement.GetProperty("properties").TryGetProperty("recordKey", out _));
            Assert.Equal(new[] { "recordKey" }, schema.RootElement.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
            Assert.Equal(0, fixture.Authorization.PageChecks); Assert.True(fixture.Authorization.ButtonChecks > 0);
            // 声明不是HTTP注册证明，普通未声明方法与开放正文不会自动进入目录。
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Catalog.Describe("action:fixture.raw"));
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Catalog.Describe("action:fixture.missing"));
        }
        [Theory]
        [InlineData("wrong-path")]
        [InlineData("wrong-project")]
        [InlineData("wrong-table")]
        [InlineData("duplicate-button")]
        [InlineData("unsupported-readonly-expression")]
        [InlineData("unknown-visibility")]
        [InlineData("page-foreign")]
        [InlineData("table-foreign")]
        [InlineData("not-business")]
        public void Invalid_button_source_is_not_exposed_but_standard_catalog_stays_available(string variant)
        {
            using var fixture = new Fixture(variant);
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Catalog.Describe("action:fixture.preview"));
            // 该测试身份普通页权限关闭；无效业务配置不破坏整个目录构建。
            fixture.Catalog.List();
        }
        [Fact]
        public void Published_button_is_immutable_and_revocation_filters_current_directory()
        {
            using var fixture = new Fixture(); var snapshot = fixture.Resources.AgentCatalog.FindButton("31")!;
            fixture.Metadata.ConfigButtons.Clear(); fixture.Metadata.ConfigPages[0].Name = "后改";
            Assert.Equal("21", snapshot.Page.Id); Assert.Equal("合同", snapshot.Page.Name); Assert.NotNull(fixture.Catalog.Describe("action:fixture.preview"));
            fixture.Authorization.AllowButton = false;
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Catalog.Describe("action:fixture.preview"));
        }
        [Fact]
        public void Writable_visibility_requires_actual_update_while_normal_does_not()
        {
            using var fixture = new Fixture("writable");
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Catalog.Describe("action:fixture.preview"));
            fixture.Authorization.AllowPage = true; Assert.NotNull(fixture.Catalog.Describe("action:fixture.preview"));
            Assert.True(fixture.Authorization.PageChecks > 0);
        }
        [Fact]
        public async Task Actual_mvc_json_name_preserves_long_id_and_parent_before_generated_reader()
        {
            using var fixture = new Fixture(); var context = fixture.Context("Preview");
            await fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview", context, Encoding.UTF8.GetBytes("{\"recordKey\":9007199254740993,\"parentId\":\"901\"}"));
            Assert.Equal(9007199254740993L, fixture.Reader.Id); Assert.Equal("901", fixture.Reader.Parent);
            Assert.Equal("31", fixture.Reader.Button); Assert.Equal(fixture.Authorization.RequireActor(), fixture.Reader.Actor);
            Assert.Equal(1, fixture.Reader.Calls); Assert.Equal(0, fixture.Authorization.PageChecks);
        }
        /// <summary>正文中的文本父键与 MVC 的 DTO 一致，按原规则判空后交给真实记录读取。</summary>
        [Theory]
        [InlineData("\u00A0", true)]
        [InlineData("\u2007", true)]
        [InlineData("\u202F", true)]
        [InlineData(" 001-A & ", true)]
        [InlineData("\u001C", false)]
        public async Task Explicit_action_uses_the_original_text_parent_in_its_json_body(string parentId, bool valid)
        {
            using var fixture = new Fixture("parent");
            var context = fixture.Context("Preview");
            var body = JsonSerializer.SerializeToUtf8Bytes(new { recordKey = 7, parentId });

            Task Check() => fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview", context, body);
            if (valid)
            {
                await Check();
                Assert.Equal(parentId, fixture.Reader.Parent);
                Assert.Equal(1, fixture.Reader.Calls);
            }
            else
            {
                var error = await Assert.ThrowsAsync<AgentTaskException>(Check);
                Assert.Equal("YZP_INVALID_ACTION_REQUEST", error.Code);
                Assert.Equal(0, fixture.Reader.Calls);
            }
        }

        /// <summary>手写查询参数可能由 MVC 转为空，不在预检中按另一个父键授权。</summary>
        [Theory]
        [InlineData("\u00A0")]
        [InlineData("\u2007")]
        [InlineData("\u202F")]
        [InlineData("\u001C")]
        public async Task Explicit_action_does_not_authorize_a_parent_lost_by_query_binding(string parentId)
        {
            using var fixture = new Fixture("parent");
            var context = fixture.Context("Query");
            context.Request.QueryString = QueryString.Create("key", "7").Add("parentId", parentId);
            var error = await Assert.ThrowsAsync<AgentTaskException>(() =>
                fixture.Catalog.ValidateActionInvocationAsync("action:fixture.query", context, "{}"u8.ToArray()));
            Assert.Equal("YZP_INVALID_ACTION_REQUEST", error.Code);
            Assert.Equal(0, fixture.Reader.Calls);
        }

        /// <summary>控制器声明的整数宽度在读取记录、申请租约和登记任务前验证。</summary>
        [Theory]
        [InlineData("TypedQuery", "2147483648", "901")]
        [InlineData("TypedQuery", "7", "2147483648")]
        [InlineData("TypedRoute", "9007199254740993", "2147483648")]
        public async Task Typed_action_key_overflow_is_rejected_before_ledger(string method, string id, string parent)
        {
            using var memory = new PrincipalRealmFixture();
            var tasks = new AgentTaskStore(memory.Store, memory.Ids, new());
            using var fixture = new Fixture("parent", tasks: tasks);
            var (context, capability) = TypedActionContext(fixture, method, id, parent);
            context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(
                new(fixture.Authorization.RequireActor(), new HashSet<string>(), 1, 2), "agent", 2);
            context.Request.Headers["X-Yzp-Agent-Capability"] = capability;
            context.Request.Headers["X-Yzp-Agent-Request-Id"] = Guid.NewGuid().ToString("D");
            context.Request.Body = new MemoryStream("{}"u8.ToArray());
            context.Response.Body = new MemoryStream();
            var calls = 0;

            await new AgentTaskMiddleware(async current =>
            {
                calls++;
                await current.Response.WriteAsJsonAsync(R<object>.Success(), JsonDefaults.Options);
            }).InvokeAsync(context);

            Assert.Equal(400, context.Response.StatusCode);
            context.Response.Body.Position = 0;
            using var response = await JsonDocument.ParseAsync(context.Response.Body);
            var error = response.RootElement.GetProperty("map").GetProperty("agentError");
            Assert.Equal("YZP_INVALID_ACTION_REQUEST", error.GetProperty("code").GetString());
            Assert.Equal("not_applied", error.GetProperty("outcome").GetString());
            Assert.Equal(0, fixture.Reader.Calls);
            Assert.Equal(0, fixture.Guard.Calls);
            Assert.Equal(0, calls);
            Assert.Empty(memory.Provider.Rows.GetValueOrDefault("sys_agent_task") ?? []);
        }

        /// <summary>整数路径和查询参数按 MVC 实际绑定值校验，原字符串参数仍保留原文。</summary>
        [Theory]
        [InlineData("TypedQuery", "0007", " 000901 ", 7L)]
        [InlineData("TypedRoute", "9007199254740993", "+901", 9007199254740993L)]
        public async Task Scope_reader_uses_the_bound_integer_parent(string method, string id, string parent, long expectedId)
        {
            using var fixture = new Fixture("parent");
            var (context, capability) = TypedActionContext(fixture, method, id, parent);

            await fixture.Catalog.ValidateActionInvocationAsync(capability, context, "{}"u8.ToArray());

            Assert.Equal(expectedId, fixture.Reader.Id);
            Assert.Equal("901", fixture.Reader.Parent);
        }

        private static (DefaultHttpContext Context, string Capability) TypedActionContext(Fixture fixture, string method, string id, string parent)
        {
            var context = fixture.Context(method);
            if (method == "TypedQuery")
            {
                context.Request.QueryString = QueryString.Create("key", id).Add("parentId", parent);
                return (context, "action:fixture.typed-query");
            }
            context.Request.RouteValues["key"] = id;
            context.Request.RouteValues["parentId"] = parent;
            return (context, "action:fixture.typed-route");
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{\"recordKey\":0}")]
        [InlineData("{\"recordKey\":-1}")]
        [InlineData("{\"recordKey\":1,\"extra\":true}")]
        [InlineData("{\"recordKey\":1.1}")]
        [InlineData("null")]
        [InlineData("[]")]
        public async Task Invalid_dto_never_reaches_record_reader(string json)
        {
            using var fixture = new Fixture(); var error = await Assert.ThrowsAsync<AgentTaskException>(() => fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview", fixture.Context("Preview"), Encoding.UTF8.GetBytes(json)));
            Assert.Equal("YZP_INVALID_ACTION_REQUEST", error.Code); Assert.Equal(0, fixture.Reader.Calls);
        }
        [Fact]
        public async Task Scope_denial_endpoint_substitution_and_missing_service_fail_before_business()
        {
            using var fixture = new Fixture(); var body = Encoding.UTF8.GetBytes("{\"recordKey\":7}");
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview", fixture.Context("Complete"), body));
            Assert.Equal(0, fixture.Reader.Calls);
            fixture.Reader.Visible = false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview", fixture.Context("Preview"), body));
            fixture.Reader.Visible = true; fixture.Reader.Deny = true;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview", fixture.Context("Preview"), body));
            var context = fixture.Context("Preview"); context.Request.Method = "GET";
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Catalog.RequireInvocation("action:fixture.preview", context));
        }
        [Fact]
        public async Task Body_and_query_record_bindings_require_a_unique_source_and_multiple_query_values_are_denied()
        {
            using var fixture = new Fixture();
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Catalog.Describe("action:fixture.ambiguous"));
            var context = fixture.Context("Query"); context.Request.QueryString = new("?key=9007199254740993&parentId=901");
            await fixture.Catalog.ValidateActionInvocationAsync("action:fixture.query", context, Encoding.UTF8.GetBytes("{}")); Assert.Equal(9007199254740993L, fixture.Reader.Id);
            context.Request.QueryString = new("?key=7&key=8"); var calls = fixture.Reader.Calls;
            await Assert.ThrowsAsync<AgentTaskException>(() => fixture.Catalog.ValidateActionInvocationAsync("action:fixture.query", context, Encoding.UTF8.GetBytes("{}"))); Assert.Equal(calls, fixture.Reader.Calls);
        }
        [Fact]
        public async Task Missing_parent_and_changed_mvc_binding_name_fail_closed()
        {
            using var fixture = new Fixture("parent");
            await Assert.ThrowsAsync<AgentTaskException>(() => fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview", fixture.Context("Preview"), Encoding.UTF8.GetBytes("{\"recordKey\":7}")));
            Assert.Equal(0, fixture.Reader.Calls);
        }
        /// <summary>发布条件按词法区分文本与参数，无法编译的旧定义保留已有父范围门禁。</summary>
        [Theory]
        [InlineData("real_name = '@parentId'", false)]
        [InlineData("real_name IN ('提示''@PARENT_ID', '@parentId')", false)]
        [InlineData("(parent_id=@PARENT_ID AND real_name <> '@parentId')", true)]
        [InlineData("parent_id=@parentId", true)]
        [InlineData("real_name = COALESCE(@parentId, '旧配置')", true)]
        public void Published_page_parent_flags_follow_condition_variables(string condition,bool requiresParent)
        {
            using var fixture=new Fixture();
            fixture.Metadata.ConfigPages.Single().WhereSql=condition;
            fixture.Metadata.ConfigColumns.Add(new(){Id="19",ConfigTableId="11",ColumnName="parent_id",LogicalType="int64",YzProjectId="100"});
            var catalog=AgentHostCatalog.ForApplication(fixture.Metadata);
            Assert.Equal(requiresParent,catalog.FindPage("21")!.RequiresParent);
            Assert.Equal(requiresParent,catalog.FindButton("31")!.Page.RequiresParent);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Missing_or_duplicate_service_registration_cannot_supply_record_proof(bool duplicate)
        {
            using var fixture = new Fixture(); var services = new ServiceCollection(); services.AddLogging(); services.AddControllers();
            if (duplicate) { services.AddSingleton(new ActionFixtureReader()); services.AddSingleton(new ActionFixtureReader()); }
            using var provider = services.BuildServiceProvider(); var context = fixture.Context("Preview"); context.RequestServices = provider;
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview", context, Encoding.UTF8.GetBytes("{\"recordKey\":7}")));
            Assert.Equal(0, fixture.Reader.Calls);
        }
        [Fact]
        public void Duplicate_registered_action_and_missing_generated_reader_are_not_discoverable()
        {
            using var fixture = new Fixture(); var actions = fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items;
            var preview = actions.OfType<ControllerActionDescriptor>().Single(value => value.ControllerTypeInfo == typeof(ActionFixtureController).GetTypeInfo() && value.ActionName == "Preview");
            var duplicate = new AgentCapabilityCatalog(new(new ActionSnapshot(actions.Concat([preview]).ToArray()), fixture.Resources), fixture.Authorization);
            Assert.Throws<UnauthorizedAccessException>(() => duplicate.Describe("action:fixture.preview"));
            var missing = new AgentCapabilityCatalog(new(new ActionSnapshot(actions.Where(value => value is not ControllerActionDescriptor controller || controller.ControllerTypeInfo.GetCustomAttribute<GeneratedPageAccessAttribute>() is null).ToArray()), fixture.Resources), fixture.Authorization);
            Assert.Throws<UnauthorizedAccessException>(() => missing.Describe("action:fixture.preview"));
        }
        /// <summary>只筛选/重复真实MVC发现结果，用于验证注册歧义，不能构造不存在的可调用方法。</summary>
        /// <summary>动作协议测试只替入租约决策；提供程序SQL和跨进程互斥由独立组件验收。</summary>
        private sealed class ExecutionGuard:Metarill.Core.Persistence.IBusinessButtonExecutionGuard
        {
            internal int Calls,Released;internal bool Busy;
            public async Task<T> ExecuteAsync<T>(string project,string button,Func<Task<T>> action,CancellationToken token=default)
            {Calls++;if(Busy)throw new BusinessRuleException("按钮正在执行中，请稍后再试");try{return await action();}finally{Released++;}}
        }
        private sealed class ActionSnapshot(IReadOnlyList<Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor> items) : IActionDescriptorCollectionProvider
        {
            public ActionDescriptorCollection ActionDescriptors { get; } = new(items, 1);
        }
        [Theory]
        [InlineData("Preview", "action:fixture.preview", false)]
        [InlineData("Complete", "action:fixture.complete", true)]
        public async Task Middleware_registers_every_action_before_business_and_finishes_real_task_store(string method, string capability, bool confirm)
        {
            using var memory = new PrincipalRealmFixture(); var options = new AgentTaskOptions(); var tasks = new AgentTaskStore(memory.Store, memory.Ids, options);
            using var fixture = new Fixture(tasks: tasks); var context = fixture.Context(method); var requestId = Guid.NewGuid().ToString("D");
            context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(new(fixture.Authorization.RequireActor(), new HashSet<string>(), 1, 2), "agent", 2);
            context.Request.Headers["X-Yzp-Agent-Capability"] = capability; context.Request.Headers["X-Yzp-Agent-Request-Id"] = requestId;
            if (confirm) context.Request.Headers["X-Yzp-Agent-Confirm"] = "true";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"recordKey\":7}")); context.Response.Body = new MemoryStream(); var calls = 0;
            var middleware = new AgentTaskMiddleware(async current =>
            {
                Assert.Equal("running", SqlRowStore.Text(Assert.Single(memory.Provider.Rows["sys_agent_task"]), "status")); calls++;
                await current.Response.WriteAsJsonAsync(R<object>.Success(new { id = "7" }), JsonDefaults.Options);
            });
            await middleware.InvokeAsync(context);
            Assert.Equal(1, calls); Assert.Equal(1, fixture.Reader.Calls); Assert.Equal(1,fixture.Guard.Calls);Assert.Equal(1,fixture.Guard.Released);
            Assert.Null(fixture.Reader.Parent);
            var task = await tasks.GetAsync(fixture.Authorization.RequireActor(), requestId); Assert.Equal("succeeded", task.Status); Assert.Equal(capability, task.CapabilityId); Assert.Equal(7L, task.ResultId);
            // 内存传输只验证台账调用次序/结果，唯一索引和真实并发去重仍由实库套件验收。
        }
        /// <summary>按钮忙时不调用业务，但已登记动作仍保留unknown和先查任务规则，不能自动重发。</summary>
        [Fact]
        public async Task Busy_button_does_not_execute_action_or_reclassify_existing_task_protocol()
        {
            using var memory=new PrincipalRealmFixture();var tasks=new AgentTaskStore(memory.Store,memory.Ids,new());using var fixture=new Fixture(tasks:tasks);fixture.Guard.Busy=true;
            var context=fixture.Context("Preview");var requestId=Guid.NewGuid().ToString("D");
            context.Items[typeof(AgentRequestIdentity)]=new AgentRequestIdentity(new(fixture.Authorization.RequireActor(),new HashSet<string>(),1,2),"agent",2);
            context.Request.Headers["X-Yzp-Agent-Capability"]="action:fixture.preview";context.Request.Headers["X-Yzp-Agent-Request-Id"]=requestId;
            context.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes("{\"recordKey\":7}"));context.Response.Body=new MemoryStream();var calls=0;
            await new AgentTaskMiddleware(_=>{calls++;return Task.CompletedTask;}).InvokeAsync(context);
            Assert.Equal(0,calls);Assert.Equal(1,fixture.Guard.Calls);Assert.Equal(0,fixture.Guard.Released);
            Assert.Single(memory.Provider.Rows["sys_agent_task"]);var task=await tasks.GetAsync(fixture.Authorization.RequireActor(),requestId);Assert.Equal("unknown",task.Outcome);Assert.False(task.Retryable);
            context.Response.Body.Position=0;using var body=await JsonDocument.ParseAsync(context.Response.Body);var error=body.RootElement.GetProperty("map").GetProperty("agentError");
            Assert.Equal(503,context.Response.StatusCode);Assert.Equal("YZP_OUTCOME_UNKNOWN",error.GetProperty("code").GetString());Assert.Equal("query_task",error.GetProperty("recovery").GetString());Assert.False(error.GetProperty("retryable").GetBoolean());
        }
        [Theory]
        [InlineData("Preview", "action:fixture.preview", false, false, 400)]
        [InlineData("Complete", "action:fixture.complete", true, false, 400)]
        [InlineData("Preview", "action:fixture.preview", true, true, 403)]
        public async Task Middleware_rejects_missing_headers_or_invisible_record_before_ledger_and_business(string method, string capability, bool requestId, bool denied, int expected)
        {
            using var memory = new PrincipalRealmFixture(); var tasks = new AgentTaskStore(memory.Store, memory.Ids, new());
            using var fixture = new Fixture(tasks: tasks); var context = fixture.Context(method); fixture.Reader.Visible = !denied;
            context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(new(fixture.Authorization.RequireActor(), new HashSet<string>(), 1, 2), "agent", 2);
            context.Request.Headers["X-Yzp-Agent-Capability"] = capability;
            if (requestId) context.Request.Headers["X-Yzp-Agent-Request-Id"] = Guid.NewGuid().ToString("D");
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"recordKey\":7}")); context.Response.Body = new MemoryStream(); var calls = 0;
            await new AgentTaskMiddleware(_ => { calls++; return Task.CompletedTask; }).InvokeAsync(context);
            Assert.Equal(expected, context.Response.StatusCode); Assert.Equal(0, calls); Assert.Empty(memory.Provider.Rows.GetValueOrDefault("sys_agent_task") ?? []);
        }

        /// <summary>父范围无匹配时，显式业务动作与子记录无匹配使用同一未执行回执。</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Agent_action_rejects_missing_parent_before_lease_and_task(bool faultedTask)
        {
            using var memory = new PrincipalRealmFixture();
            var tasks = new AgentTaskStore(memory.Store, memory.Ids, new());
            using var fixture = new Fixture("parent", tasks: tasks);
            fixture.Reader.ReadFailure = new RecordParentScopeException("原发布父字典不可读");
            fixture.Reader.FaultedTask = faultedTask;
            var context = fixture.Context("Preview");
            context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(
                new(fixture.Authorization.RequireActor(), new HashSet<string>(), 1, 2), "agent", 2);
            context.Request.Headers["X-Yzp-Agent-Capability"] = "action:fixture.preview";
            context.Request.Headers["X-Yzp-Agent-Request-Id"] = Guid.NewGuid().ToString("D");
            context.Request.Body = new MemoryStream("""{"recordKey":7,"parentId":"901"}"""u8.ToArray());
            context.Response.Body = new MemoryStream();
            var calls = 0;

            await new AgentTaskMiddleware(_ => { calls++; return Task.CompletedTask; }).InvokeAsync(context);

            Assert.Equal(403, context.Response.StatusCode);
            context.Response.Body.Position = 0;
            using var response = await JsonDocument.ParseAsync(context.Response.Body);
            var error = response.RootElement.GetProperty("map").GetProperty("agentError");
            Assert.Equal("YZP_CAPABILITY_DENIED", error.GetProperty("code").GetString());
            Assert.Equal("not_applied", error.GetProperty("outcome").GetString());
            Assert.Equal("fix_request", error.GetProperty("recovery").GetString());
            Assert.DoesNotContain("原发布父字典不可读", response.RootElement.GetRawText());
            Assert.Equal("901", fixture.Reader.Parent);
            Assert.Equal(0, calls);
            Assert.Equal(0, fixture.Guard.Calls);
            Assert.Empty(memory.Provider.Rows.GetValueOrDefault("sys_agent_task") ?? []);
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task Explicit_conflict_keeps_unknown_task_and_generic_failure_or_missing_ledger_does_not_claim_conflict(bool conflict, bool ledgerAvailable)
        {
            using var memory = new PrincipalRealmFixture(); var tasks = new AgentTaskStore(memory.Store, memory.Ids, new());
            using var fixture = new Fixture(tasks: tasks); var context = fixture.Context("Complete"); var requestId = Guid.NewGuid().ToString("D");
            context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(new(fixture.Authorization.RequireActor(), new HashSet<string>(), 1, 2), "agent", 2);
            context.Request.Headers["X-Yzp-Agent-Capability"] = "action:fixture.complete"; context.Request.Headers["X-Yzp-Agent-Request-Id"] = requestId; context.Request.Headers["X-Yzp-Agent-Confirm"] = "true";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"recordKey\":7}")); context.Response.Body = new MemoryStream();
            await new AgentTaskMiddleware(_ =>
            {
                if (!ledgerAvailable) memory.Provider.Rows["sys_agent_task"].Clear();
                if (conflict) throw new AgentActionConflictException("合同在预览后已变化，请重新查询和预览");
                throw new InvalidOperationException("SQL口令与内部路径不得回显");
            }).InvokeAsync(context);
            context.Response.Body.Position = 0; using var json = await JsonDocument.ParseAsync(context.Response.Body); var error = json.RootElement.GetProperty("map").GetProperty("agentError");
            Assert.Equal(conflict && ledgerAvailable ? 409 : 503, context.Response.StatusCode); Assert.Equal(conflict && ledgerAvailable ? "YZP_CONFLICT" : "YZP_OUTCOME_UNKNOWN", error.GetProperty("code").GetString());
            Assert.Equal(requestId, error.GetProperty("requestId").GetString()); Assert.Equal("unknown", error.GetProperty("outcome").GetString()); Assert.Equal("query_task", error.GetProperty("recovery").GetString()); Assert.False(error.GetProperty("retryable").GetBoolean());
            Assert.DoesNotContain("SQL口令", json.RootElement.ToString());
            if (ledgerAvailable) { var task = await tasks.GetAsync(fixture.Authorization.RequireActor(), requestId); Assert.Equal("unknown", task.Status); Assert.Equal("unknown", task.Outcome); }
        }
        [Fact]
        public async Task Marked_action_conflict_does_not_reclassify_existing_standard_write_failure()
        {
            using var memory = new PrincipalRealmFixture(); var tasks = new AgentTaskStore(memory.Store, memory.Ids, new()); using var fixture = new Fixture(tasks: tasks); fixture.Authorization.AllowPage = true;
            var action = fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>().Single(value => value.ControllerTypeInfo == typeof(Generated.Controllers.ActionFixtureGeneratedController).GetTypeInfo() && value.ActionName == "Create");
            var context = new DefaultHttpContext { RequestServices = fixture.Services }; context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(action), "Create")); context.Request.Method = "POST"; context.Request.ContentType = "application/json"; context.Request.Path = "/api/admin/auto/action_fixture/21/add";
            var requestId = Guid.NewGuid().ToString("D"); context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(new(fixture.Authorization.RequireActor(), new HashSet<string>(), 1, 2), "agent", 2);
            context.Request.Headers["X-Yzp-Agent-Capability"] = "page:21:create"; context.Request.Headers["X-Yzp-Agent-Request-Id"] = requestId; context.Request.Headers["X-Yzp-Agent-Confirm"] = "true";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{}")); context.Response.Body = new MemoryStream();
            await new AgentTaskMiddleware(_ => throw new AgentActionConflictException("普通入口不展示此分类")).InvokeAsync(context);
            Assert.Equal(503, context.Response.StatusCode); context.Response.Body.Position = 0; using var json = await JsonDocument.ParseAsync(context.Response.Body);
            Assert.Equal("YZP_OUTCOME_UNKNOWN", json.RootElement.GetProperty("map").GetProperty("agentError").GetProperty("code").GetString()); Assert.DoesNotContain("普通入口不展示此分类", json.RootElement.ToString());
            Assert.Equal("unknown", (await tasks.GetAsync(fixture.Authorization.RequireActor(), requestId)).Outcome);
        }
        /// <summary>两个调用通道共用真实记录结果，原显示规则不采信客户端实体或JSON覆盖。</summary>
        [Theory][InlineData("real_name")][InlineData("realName")][InlineData("HTTP_status")][InlineData("hTTPStatus")]
        public async Task Published_visibility_uses_generated_record_for_agent_and_original_web(string field)
        {
            var rule=JsonSerializer.Serialize(new{conditions=new[]{new{field,value="允许"}}});using var fixture=new Fixture(rule:rule);
            fixture.Reader.Row.RealName="拒绝";var context=fixture.Context("Preview");
            await Assert.ThrowsAsync<BusinessRuleException>(()=>fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview",context,Encoding.UTF8.GetBytes("{\"recordKey\":7}")));
            var handler=new WebHandler();var executor=new OriginalBusinessButtonExecutor(fixture.Resources,fixture.Authorization,fixture.Services,fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>(),new[]{handler},fixture.Guard);
            var request=new OriginalBusinessButtonRequest("31","7",JsonSerializer.SerializeToElement(new{id="7",realName="允许"}),"AlwaysVisible","{}");
            var failure=await Assert.ThrowsAsync<BusinessRuleException>(()=>executor.ExecuteAsync(request,context));Assert.Equal("当前记录不允许执行该按钮",failure.Message);
            Assert.Equal(0,handler.Calls);Assert.Equal(0,fixture.Guard.Calls);
            // 发布后元数据变化不能改写已编译规则或物理字段映射；实际行的新值仍应逐次读取。
            fixture.Metadata.ConfigButtons.Clear();fixture.Metadata.ConfigColumns[0].ColumnName="Unpublished";
            fixture.Reader.Row.RealName="允许";await fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview",context,Encoding.UTF8.GetBytes("{\"recordKey\":7}"));
            await executor.ExecuteAsync(request with{Entity=JsonSerializer.SerializeToElement(new{id="7",realName="拒绝"}),VisibleRuleJson="{\"conditions\":[{\"value\":\"拒绝\"}]}"},context);
            Assert.Equal(1,handler.Calls);Assert.Equal(1,fixture.Guard.Calls);Assert.Equal(1,fixture.Guard.Released);
        }
        /// <summary>原 Web 与 Agent 按钮按真实附件和复选数组判空或比较长度。</summary>
        [Theory]
        [InlineData("galleryImages", false)]
        [InlineData("selected_ids", false)]
        [InlineData("galleryImages", true)]
        [InlineData("selected_ids", true)]
        public async Task Original_button_rules_use_persisted_array_values(string field, bool count)
        {
            var conditionField = count ? field + ".length" : field;
            var rule = JsonSerializer.Serialize(new
            {
                conditions = new[] { new { field = conditionField, @operator = count ? "eq" : "isBlank", value = 0 } }
            });
            using var fixture=new Fixture(rule:rule);
            var context=fixture.Context("Preview");
            var handler=new WebHandler();
            var executor=new OriginalBusinessButtonExecutor(fixture.Resources,fixture.Authorization,fixture.Services,
                fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>(),[handler],fixture.Guard);
            var request=new OriginalBusinessButtonRequest("31","7",
                JsonSerializer.SerializeToElement(new{id="7",galleryImages=new[]{"伪造"},selectedIds=new[]{"99"}}),"AlwaysVisible","{}");
            var body=Encoding.UTF8.GetBytes("{\"recordKey\":7}");
            Task CheckAgent()=>fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview",context,body);
            Task CheckWeb()=>executor.ExecuteAsync(request,context);

            fixture.Reader.Row.GalleryImages="[]";
            fixture.Reader.Row.SelectedIds=" [] ";
            await CheckAgent();
            await CheckWeb();
            Assert.Equal(1,handler.Calls);

            fixture.Reader.Row.GalleryImages="""[{"name":"原附件"}]""";
            fixture.Reader.Row.SelectedIds="""["9007199254740993"]""";
            await Assert.ThrowsAsync<BusinessRuleException>(CheckAgent);
            await Assert.ThrowsAsync<BusinessRuleException>(CheckWeb);
            Assert.Equal(1,handler.Calls);
            Assert.Equal(1,fixture.Guard.Calls);

            using var plain=new Fixture(rule:"""{"conditions":[{"field":"realName","operator":"isBlank"}]}""");
            plain.Reader.Row.RealName="[]";
            await Assert.ThrowsAsync<BusinessRuleException>(()=>plain.Catalog.ValidateActionInvocationAsync(
                "action:fixture.preview",plain.Context("Preview"),body));
        }

        /// <summary>按钮目录仅允许原页发布的数组长度，数组元素和未发布附件仍拒绝。</summary>
        [Theory]
        [InlineData("", "galleryImages.0.name")]
        [InlineData("", "realName.length")]
        [InlineData("hidden-array", "galleryImages.length")]
        public void Button_array_length_requires_published_array(string variant, string field)
        {
            using var fixture = new Fixture(variant: variant,
                rule: JsonSerializer.Serialize(new { conditions = new[] { new { field, @operator = "isBlank" } } }));
            Assert.Null(fixture.Resources.AgentCatalog.FindButton("31"));
        }

        /// <summary>服务端按原回显识别 null 附件，已经只读的记录不能调用可写按钮。</summary>
        [Fact]
        public async Task Writable_button_checks_array_null_using_the_projected_value()
        {
            using var fixture=new Fixture(variant:"writable",readOnly:"galleryImages === null");
            fixture.Authorization.AllowPage=true;
            fixture.Reader.Row.GalleryImages="null";
            var body=Encoding.UTF8.GetBytes("{\"recordKey\":7}");
            var denied=await Assert.ThrowsAsync<BusinessRuleException>(()=>fixture.Catalog.ValidateActionInvocationAsync(
                "action:fixture.preview",fixture.Context("Preview"),body));
            Assert.Contains("只读",denied.Message);
        }

        /// <summary>原 Web 和 Agent 可写按钮都按持久数组的实际长度检查只读，忽略客户端提交的数组。</summary>
        [Theory]
        [InlineData("galleryImages")]
        [InlineData("selected_ids")]
        public async Task Writable_button_checks_length_of_published_array(string field)
        {
            using var fixture = new Fixture(variant:"writable",readOnly:field+".length > 0");
            fixture.Authorization.AllowPage = true;
            var context = fixture.Context("Preview");
            var handler = new WebHandler();
            var executor = new OriginalBusinessButtonExecutor(fixture.Resources,fixture.Authorization,fixture.Services,
                fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>(),[handler],fixture.Guard);
            var request = new OriginalBusinessButtonRequest("31","7",
                JsonSerializer.SerializeToElement(new{id="7",galleryImages=Array.Empty<object>(),selectedIds=Array.Empty<string>()}),
                "AlwaysVisible","{}");

            fixture.Reader.Row.GalleryImages = "[ ]";
            fixture.Reader.Row.SelectedIds = "[ ]";
            await CheckAgent();
            await executor.ExecuteAsync(request,context);
            fixture.Reader.Row.GalleryImages = """[{"name":"原附件"}]""";
            fixture.Reader.Row.SelectedIds = """["9007199254740993"]""";
            Assert.Contains("只读",(await Assert.ThrowsAsync<BusinessRuleException>(CheckAgent)).Message);
            Assert.Contains("只读",(await Assert.ThrowsAsync<BusinessRuleException>(()=>executor.ExecuteAsync(request,context))).Message);
            Assert.Equal(1,handler.Calls);

            Task CheckAgent()=>fixture.Catalog.ValidateActionInvocationAsync(
                "action:fixture.preview",context,Encoding.UTF8.GetBytes("{\"recordKey\":7}"));
        }

        /// <summary>Web 和 Agent 的可写按钮都按真实记录的月份回显执行只读条件。</summary>
        [Theory]
        [InlineData("date","month","billingMonth === '2027-02-01'")]
        [InlineData("datetime","Month","billing_month === '2027-02-01T09:10:11.123456'")]
        [InlineData("date","date","'2027-02-01' === billingMonth")]
        [InlineData("datetime","date_time","billingMonth === '2027-02-01T00:00:00.000000'")]
        [InlineData("timestamp","","billing_month >= '2027-02-01T00:00:00' && billing_month < '2027-03-01T00:00:00'")]
        public async Task Writable_button_checks_the_saved_calendar_month(string logical,string control,string condition)
        {
            using var fixture = new Fixture(variant:"writable",readOnly:condition,calendarLogicalType:logical,calendarControl:control);
            fixture.Authorization.AllowPage = true;
            var context = fixture.Context("Preview");
            var handler = new WebHandler();
            var executor = new OriginalBusinessButtonExecutor(fixture.Resources,fixture.Authorization,fixture.Services,
                fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>(),[handler],fixture.Guard);
            var request = new OriginalBusinessButtonRequest("31","7",
                JsonSerializer.SerializeToElement(new{id="7",billingMonth="2027-03-01"}),"AlwaysVisible","{}");

            fixture.Reader.Row.BillingMonth = new DateTime(2027,2,1);
            Assert.Contains("只读",(await Assert.ThrowsAsync<BusinessRuleException>(CheckAgent)).Message);
            Assert.Contains("只读",(await Assert.ThrowsAsync<BusinessRuleException>(()=>executor.ExecuteAsync(request,context))).Message);
            Assert.Equal(0,handler.Calls);
            fixture.Reader.Row.BillingMonth = new DateTime(2027,3,1);
            await CheckAgent();
            await executor.ExecuteAsync(request,context);
            Assert.Equal(1,handler.Calls);

            Task CheckAgent()=>fixture.Catalog.ValidateActionInvocationAsync(
                "action:fixture.preview",context,Encoding.UTF8.GetBytes("{\"recordKey\":7}"));
        }

        /// <summary>普通按钮按页面日期类型比较实际记录，客户端日期和格式不能替换持久值。</summary>
        [Theory]
        [InlineData("date","date","billing_month","2027-02-01T19:00:00")]
        [InlineData("datetime","month","billingMonth","2027-02-01")]
        [InlineData("datetime","date_time","billingMonth","2027-02-01T08:09:10.123456")]
        [InlineData("timestamp","","billing_month","2027-02-01T08:09:10.123456")]
        public async Task Normal_button_matches_the_saved_calendar_value(string logical, string control, string field, string expected)
        {
            var rule=JsonSerializer.Serialize(new{conditions=new[]{new{field,@operator="in",valueList=new[]{expected}}}});
            using var fixture=new Fixture(rule:rule,calendarLogicalType:logical,calendarControl:control);
            var context=fixture.Context("Preview");
            var handler=new WebHandler();
            var executor=new OriginalBusinessButtonExecutor(fixture.Resources,fixture.Authorization,fixture.Services,
                fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>(),[handler],fixture.Guard);
            var request=new OriginalBusinessButtonRequest("31","7",
                JsonSerializer.SerializeToElement(new{id="7",billingMonth=expected}),"AlwaysVisible","{}");
            var matching=new DateTime(2027,2,1,8,9,10).AddTicks(1234560);
            fixture.Reader.Row.BillingMonth=logical=="date"||control=="month"?matching.AddDays(1):matching.AddTicks(-10);
            await Assert.ThrowsAsync<BusinessRuleException>(CheckAgent);
            await Assert.ThrowsAsync<BusinessRuleException>(()=>executor.ExecuteAsync(request,context));
            Assert.Equal(0,handler.Calls);
            fixture.Reader.Row.BillingMonth=matching;
            await CheckAgent();
            await executor.ExecuteAsync(request,context);
            Assert.Equal(1,handler.Calls);

            Task CheckAgent()=>fixture.Catalog.ValidateActionInvocationAsync(
                "action:fixture.preview",context,Encoding.UTF8.GetBytes("{\"recordKey\":7}"));
        }

        /// <summary>按钮判断使用已存时刻或有符号 TIME，合法格式和相邻微秒在 Web 与 Agent 上一致。</summary>
        [Theory]
        [InlineData(true,"eq","12:34","12:34:00","12:34:00.000001")]
        [InlineData(true,"eq","2027-02-01 12:34:56.120000","12:34:56.12","12:34:56.120001")]
        [InlineData(false,"lt","-30:01:02.123455","-30:01:02.123456","-30:01:02.123454")]
        [InlineData(false,"in","000030:01","30:01:00","30:01:00.000001")]
        public async Task Normal_button_matches_the_saved_clock_or_duration(bool clock,string operation,string expected,string matching,string other)
        {
            var rule=JsonSerializer.Serialize(new{conditions=new[]{new{field="opens_at",@operator=operation,value=expected}}});
            using var fixture=new Fixture(rule:rule,timeIsClock:clock);
            var context=fixture.Context("Preview");
            var handler=new WebHandler();
            var executor=new OriginalBusinessButtonExecutor(fixture.Resources,fixture.Authorization,fixture.Services,
                fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>(),[handler],fixture.Guard);
            var request=new OriginalBusinessButtonRequest("31","7",JsonSerializer.SerializeToElement(new{id="7",opensAt=matching}));
            fixture.Reader.Row.OpensAt=SqlTimeValue.ParseText(other);
            await Assert.ThrowsAsync<BusinessRuleException>(CheckAgent);
            await Assert.ThrowsAsync<BusinessRuleException>(()=>executor.ExecuteAsync(request,context));
            fixture.Reader.Row.OpensAt=SqlTimeValue.ParseText(matching);
            await CheckAgent();
            await executor.ExecuteAsync(request,context);
            Assert.Equal(1,handler.Calls);

            Task CheckAgent()=>fixture.Catalog.ValidateActionInvocationAsync(
                "action:fixture.preview",context,Encoding.UTF8.GetBytes("{\"recordKey\":7}"));
        }

        /// <summary>可写按钮从实际记录计算 TIME 只读条件，格式和相邻微秒一致。</summary>
        [Theory]
        [InlineData(true,"opensAt === '12:34'","12:34:00","12:34:00.000001")]
        [InlineData(false,"opens_at < '-30:01:02.123455'","-30:01:02.123456","-30:01:02.123454")]
        public async Task Writable_button_checks_the_saved_time_condition(bool clock,string condition,string locked,string open)
        {
            using var fixture=new Fixture(variant:"writable",readOnly:condition,timeIsClock:clock);
            fixture.Authorization.AllowPage=true;
            var context=fixture.Context("Preview");
            var handler=new WebHandler();
            var executor=new OriginalBusinessButtonExecutor(fixture.Resources,fixture.Authorization,fixture.Services,
                fixture.Services.GetRequiredService<IActionDescriptorCollectionProvider>(),[handler],fixture.Guard);
            var request=new OriginalBusinessButtonRequest("31","7",JsonSerializer.SerializeToElement(new{id="7",opensAt=open}));
            fixture.Reader.Row.OpensAt=SqlTimeValue.ParseText(locked);
            Assert.Contains("只读",(await Assert.ThrowsAsync<BusinessRuleException>(CheckAgent)).Message);
            Assert.Contains("只读",(await Assert.ThrowsAsync<BusinessRuleException>(()=>executor.ExecuteAsync(request,context))).Message);
            fixture.Reader.Row.OpensAt=SqlTimeValue.ParseText(open);
            await CheckAgent();
            await executor.ExecuteAsync(request,context);
            Assert.Equal(1,handler.Calls);

            Task CheckAgent()=>fixture.Catalog.ValidateActionInvocationAsync(
                "action:fixture.preview",context,Encoding.UTF8.GetBytes("{\"recordKey\":7}"));
        }

        [Fact]
        public async Task Unloaded_derived_field_cannot_masquerade_as_an_actual_null_value()
        {
            using var fixture=new Fixture(rule:"{\"conditions\":[{\"field\":\"computedName\",\"operator\":\"isBlank\"}]}");
            await Assert.ThrowsAsync<NotSupportedException>(()=>fixture.Catalog.ValidateActionInvocationAsync("action:fixture.preview",fixture.Context("Preview"),Encoding.UTF8.GetBytes("{\"recordKey\":7}")));
            Assert.Equal(0,fixture.Guard.Calls);
        }
        [Theory][InlineData("{")][InlineData("{\"conditions\":[{\"operator\":\"script\"}]}")][InlineData("{\"conditions\":[],\"conditions\":[]}")]
        public void Invalid_visibility_does_not_publish_an_always_allowed_action(string rule)
        {
            using var fixture=new Fixture(rule:rule);Assert.Null(fixture.Resources.AgentCatalog.FindButton("31"));
            Assert.Throws<UnauthorizedAccessException>(()=>fixture.Catalog.Describe("action:fixture.preview"));fixture.Catalog.List();
        }
        /// <summary>范围守卫之外的Web身份只用于离线协议合同，不充当真实登录验收。</summary>
        private sealed class WebIdentity(RuntimeActor actor):ISecurityIdentityAccessor
        {public AuthenticatedIdentity RequireIdentity()=>new(actor,new HashSet<string>(),1,null){PrincipalProjectId=actor.ProjectId,PrincipalAdminTypeId=actor.AdminTypeId};}
        private sealed class WebHandler:IOriginalBusinessButtonHandler
        {
            internal int Calls;public string ButtonId=>"31";public string Path=>"/admin/custom/agent-fixture/preview";
            public Task<IActionResult> ExecuteAsync(OriginalBusinessButtonRequest request,CancellationToken cancellationToken){Calls++;return Task.FromResult<IActionResult>(new OkResult());}
        }
        private sealed class Fixture : IDisposable
        {
            internal readonly ExecutionGuard Guard=new();
            internal readonly MetadataCatalog Metadata;
            internal readonly Resources Resources;
            internal readonly Authorization Authorization = new();
            internal readonly ActionFixtureReader Reader = new();
            internal readonly ServiceProvider Services;
            internal readonly AgentCapabilityCatalog Catalog;
            private readonly IActionDescriptorCollectionProvider actions;
            internal Fixture(string variant = "", AgentTaskStore? tasks = null,string? rule=null,string? readOnly=null,bool? constantVisible=null,
                string calendarLogicalType="date",string calendarControl="month",bool? timeIsClock=null,
                string? dialogConfirmation = null, JsonElement[]? dialogFields = null)
            {
                Metadata = new() { YzProjectId = "100", ConfigTables = [new() { Id = "11", TableName = "action_fixture", IsFunctionTable = variant == "function" ? 1 : 0, YzProjectId = variant == "table-foreign" ? "200" : "100" }],
                    ConfigPages = [new() { Id = "21", Name = "合同", ConfigTableId = "11", YzProjectId = variant == "page-foreign" ? "200" : "100", WhereSql = variant is "parent" or "dialog-parent" ? "parent_id=@parentId" : "" }] };
                Metadata.ConfigColumns.Add(new(){Id="12",ConfigTableId="11",ColumnName="real_name",Name="名称",YzProjectId="100"});
                Metadata.ConfigColumns.Add(new(){Id="15",ConfigTableId="11",ColumnName="HTTP_status",Name="大小写字段",YzProjectId="100"});
                Metadata.ConfigColumns.Add(new(){Id="14",ConfigTableId="11",ColumnName="computed_name",Name="派生名称",YzProjectId="100"});
                Metadata.ConfigColumns.Add(new(){Id="13",ConfigTableId="11",ColumnName="amount",Name="金额",LogicalType="decimal",YzProjectId="100"});
                Metadata.ConfigColumns.Add(new(){Id="16",ConfigTableId="11",ColumnName="rule_payload",LogicalType="json",YzProjectId="100"});
                Metadata.ConfigColumns.Add(new(){Id="40",ConfigTableId="11",ColumnName="gallery_images",LogicalType="string",ControlKind="MultiImage",YzProjectId="100"});
                Metadata.ConfigColumns.Add(new(){Id="41",ConfigTableId="11",ColumnName="selected_ids",LogicalType="string",ControlKind="MultiCheckBoxDatabase",YzProjectId="100"});
                Metadata.ConfigColumns.Add(new(){Id="42",ConfigTableId="11",ColumnName="billing_month",LogicalType=calendarLogicalType,ControlKind=calendarControl,YzProjectId="100"});
                if(timeIsClock is {} clock)
                {
                    Metadata.ConfigColumns.Add(new(){Id="45",ConfigTableId="11",ColumnName="opens_at",LogicalType="time",
                        ControlKind=clock?"time":"",YzProjectId="100"});
                    Metadata.ConfigPageColumns.Add(new(){Id="2145",ConfigPageId="21",ConfigColumnId="45",IsShow=1,YzProjectId="100"});
                }
                if(constantVisible is {} visible)
                {
                    Metadata.ConfigColumns.Add(new(){Id="43",ConfigTableId="11",ColumnName="status",LogicalType="int64",
                        ControlKind="ConstList",ControlDetail="锁定|9007199254740993,允许|9007199254740992",YzProjectId="100"});
                    Metadata.ConfigPageColumns.Add(new(){Id="2143",ConfigPageId="21",ConfigColumnId="43",IsShow=visible?1:0,IsEdit=0,YzProjectId="100"});
                    if(visible)Metadata.ConfigColumns.Add(new(){Id="44",ConfigTableId="11",ColumnName="status_show",YzProjectId="100"});
                }
                Metadata.ConfigPageColumns.Add(new(){Id="2142",ConfigPageId="21",ConfigColumnId="42",IsShow=1,YzProjectId="100"});
                if (variant != "hidden-array")
                    Metadata.ConfigPageColumns.Add(new(){Id="2140",ConfigPageId="21",ConfigColumnId="40",IsShow=1,YzProjectId="100"});
                Metadata.ConfigPageColumns.Add(new(){Id="2141",ConfigPageId="21",ConfigColumnId="41",IsShow=1,YzProjectId="100"});
                if (variant != "hidden-json")
                    Metadata.ConfigPageColumns.Add(new(){Id="17",ConfigPageId="21",ConfigColumnId="16",IsEdit=1,YzProjectId="100"});
                if (variant == "unsupported-readonly-expression") Metadata.ConfigPages[0].Extra["readOnlyCondition"] = JsonSerializer.SerializeToElement("amount.toFixed(2)");
                if(readOnly is not null)Metadata.ConfigPages[0].Extra["readOnlyCondition"]=JsonSerializer.SerializeToElement(readOnly);
                foreach (var (id, method, confirm) in new[] { ("31", "preview", 0), ("32", "complete", 1), ("33", "query", 0), ("34", "raw", 0), ("35", "ambiguous", 0), ("36", "typed-query", 0), ("37", "typed-route/{key}/{parentId}", 0) })
                    Metadata.ConfigButtons.Add(JsonSerializer.SerializeToElement(new { id, configPageId = "21", configTableId = variant == "wrong-table" ? "12" : "11", yzProjectId = variant == "wrong-project" ? "200" : "100",
                        actionType = variant == "not-business" ? 0 : 1, sql = "/admin/custom/agent-fixture/" + (variant == "wrong-path" ? "missing" : method), isNeedConfirm = confirm, confirmMsg = "确认处理？",
                        visibleRuleJson=rule??"", visibleScheme = variant == "unknown-visibility" ? "OnlyDeve" : variant is "writable" or "unsupported-readonly-expression" ? "VisibleWhenWritable" : "Normal" }));
                if (variant is "dialog-parent" or "dialog-direct")
                {
                    Metadata.ConfigColumns.Add(new() { Id = "46", ConfigTableId = "11", ColumnName = "parent_id", LogicalType = "int64", YzProjectId = "100" });
                    Metadata.ConfigButtons[0] = JsonSerializer.SerializeToElement(new
                    {
                        id = "31", name = "原输入", configPageId = "21", actionType = 1, place = "Edit", saveOption = "NotSave",
                        visibleScheme = "Normal", isNeedConfirm = 1, confirmMsg = dialogConfirmation ?? "",
                        sql = JsonSerializer.Serialize(new
                        {
                            path = "/admin/custom/agent-fixture/preview",
                            inputDialog = new
                            {
                                previewPath = variant == "dialog-parent" ? "/admin/custom/agent-fixture/prepare" : null,
                                fields = dialogFields ?? [JsonSerializer.SerializeToElement(new { key = "memo", label = "说明", type = "textarea", maxLength = 2 })]
                            }
                        })
                    });
                }
                if (variant == "duplicate-button") Metadata.ConfigButtons.Add(Metadata.ConfigButtons[0]);
                Resources = new(Metadata);
                var services = new ServiceCollection(); services.AddLogging(); services.AddControllers().AddApplicationPart(typeof(ActionFixtureController).Assembly);
                services.AddSingleton<ISecurityIdentityAccessor>(new WebIdentity(Authorization.RequireActor()));
                services.AddSingleton(Reader);
                services.AddSingleton<Metarill.Core.Persistence.IBusinessButtonExecutionGuard>(Guard);
                services.AddSingleton<IRuntimeAuthorization>(Authorization); services.AddSingleton<IAgentHostResources>(Resources); services.AddSingleton<GeneratedCapabilityIndex>(); services.AddSingleton<AgentCapabilityCatalog>();
                if (tasks is not null) { services.AddSingleton(tasks); services.AddSingleton(new AgentTaskOptions()); }
                Services = services.BuildServiceProvider(); actions = Services.GetRequiredService<IActionDescriptorCollectionProvider>();
                Catalog = Services.GetRequiredService<AgentCapabilityCatalog>();
            }
            internal DefaultHttpContext Context(string method)
            {
                var action = actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>().Single(value => value.ControllerTypeInfo == typeof(ActionFixtureController).GetTypeInfo() && value.ActionName == method);
                var context = new DefaultHttpContext { RequestServices = Services }; context.Request.Method = "POST"; context.Request.ContentType = "application/json";
                context.Request.Path = "/" + action.AttributeRouteInfo!.Template; context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(action), method));
                return context;
            }
            public void Dispose() => Services.Dispose();
        }
        private sealed class Resources(MetadataCatalog source) : IAgentHostResources
        {
            public AgentHostCatalog AgentCatalog { get; } = AgentHostCatalog.ForApplication(source);
            public IReadOnlyList<SecurityResourceCatalog> PublishedCatalogs => [];
            public bool IsPlatformRealm(string project, string admin) => false;
        }
        private sealed class Authorization : IRuntimeAuthorization
        {
            internal bool AllowButton = true, AllowPage; internal int PageChecks, ButtonChecks;
            public RuntimeActor RequireActor() => new(8, "固定主体", false, "100", "91");
            public void RequirePagePermission(string page, string operation) { PageChecks++; if (!AllowPage) throw new SecurityException("普通页权限关闭"); }
            public void RequireButtonPermission(string page, string button) { ButtonChecks++; if (!AllowButton) throw new SecurityException("按钮撤销"); }
        }
    }
    /// <summary>目录/绑定测试只替入记录结果，实际生成SQL由生成模块现有用例验证。</summary>
    public sealed class ActionFixtureReader
    {
        internal readonly ActionFixtureEntity Row=new();
        internal long Id; internal string? Parent, Button; internal RuntimeActor? Actor; internal int Calls; internal bool Visible = true, Deny;
        internal Exception? ReadFailure;
        internal bool FaultedTask;
        public Task<ActionFixtureEntity?> ReadButtonRecord21Async(long id, string? parent, string button, RuntimeActor actor, CancellationToken cancellationToken)
        {
            Calls++; Id = id; Parent = parent; Button = button; Actor = actor;
            if (Deny) throw new SecurityException("真实记录拒绝");
            if (ReadFailure is { } error) return FaultedTask ? Task.FromException<ActionFixtureEntity?>(error) : throw error;
            return Task.FromResult(Visible ? Row : null);
        }
    }
    public sealed class ActionFixtureEntity : IGeneratedRuleDisplay
    {
        [JsonPropertyName("id")]public long Id{get;set;}=7;
        [JsonPropertyName("realName")][FreeSql.DataAnnotations.Column(Name="real_name")]public string? RealName{get;set;}="允许";
        [JsonPropertyName("amount")]public decimal Amount{get;set;}=10m;
        [JsonPropertyName("rulePayload")][FreeSql.DataAnnotations.Column(Name="rule_payload")]public string? RulePayload{get;set;}
        [JsonPropertyName("galleryImages")][FreeSql.DataAnnotations.Column(Name="gallery_images")]public string? GalleryImages{get;set;}
        [JsonPropertyName("selectedIds")][FreeSql.DataAnnotations.Column(Name="selected_ids")]public string? SelectedIds{get;set;}
        [JsonPropertyName("computedName")][FreeSql.DataAnnotations.Column(Name="computed_name",IsIgnore=true)]public string? ComputedName{get;set;}
        [JsonPropertyName("hTTPStatus")][FreeSql.DataAnnotations.Column(Name="HTTP_status")]public string? HTTPStatus{get=>RealName;set=>RealName=value;}
        [JsonPropertyName("billingMonth")][FreeSql.DataAnnotations.Column(Name="billing_month")]public DateTime? BillingMonth{get;set;}
        [JsonPropertyName("opensAt")][FreeSql.DataAnnotations.Column(Name="opens_at")]public TimeSpan? OpensAt{get;set;}
        [JsonPropertyName("status")]public long? Status{get;set;}
        [JsonPropertyName("statusShow")][FreeSql.DataAnnotations.Column(Name="status_show")]public string StatusShowStorage=>"允许";
        internal bool HasDisplayMapping { get; set; } = true;
        bool IGeneratedRuleDisplay.TryFormatRuleDisplay(string physicalColumn, object? value, out string? display)
        {
            display = null;
            if (!HasDisplayMapping || physicalColumn != "status") return false;
            display = (long?)value switch { 9007199254740993L => "锁定", 9007199254740992L => "允许",
                var number => number?.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            return true;
        }
        public string Unpublished=>throw new InvalidOperationException("规则不得读取未发布属性。");
    }
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class ActionFixtureRequest { [JsonPropertyName("recordKey")] public long Id { get; set; } public string? ParentId { get; set; } }
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class ActionQueryRequest { public string? Notes { get; set; } }
    [ApiController, Route("api/admin/custom/agent-fixture")]
    public sealed class ActionFixtureController : ControllerBase
    {
        [HttpPost("preview"), AgentAction("fixture.preview", "预览合同", "31", RecordIdField = "recordKey")]
        public R<string> Preview([FromBody] ActionFixtureRequest request) => R<string>.Success();
        [HttpPost("complete"), AgentAction("fixture.complete", "处理合同", "32", RecordIdField = "recordKey")]
        public R<string> Complete([FromBody] ActionFixtureRequest request) => R<string>.Success();
        [HttpPost("query"), AgentAction("fixture.query", "查询绑定", "33", RecordIdField = "key")]
        public R<string> Query([FromBody] ActionQueryRequest request, [FromQuery(Name = "key")] string record, [FromQuery] string? parentId) => R<string>.Success();
        [HttpPost("typed-query"), AgentAction("fixture.typed-query", "整数查询绑定", "36", RecordIdField = "key")]
        public R<string> TypedQuery([FromBody] ActionQueryRequest request, [FromQuery(Name = "key")] int record, [FromQuery] int? parentId) => R<string>.Success();
        [HttpPost("typed-route/{key}/{parentId}"), AgentAction("fixture.typed-route", "整数路径绑定", "37", RecordIdField = "key")]
        public R<string> TypedRoute([FromBody] ActionQueryRequest request, [FromRoute(Name = "key")] long record, [FromRoute] int parentId) => R<string>.Success();
        [HttpPost("raw"), AgentAction("fixture.raw", "开放正文应拒绝", "34")]
        public R<string> Raw([FromBody] JsonElement request) => R<string>.Success();
        [HttpPost("ambiguous"), AgentAction("fixture.ambiguous", "歧义应拒绝", "35", RecordIdField = "recordKey")]
        public R<string> Ambiguous([FromBody] ActionFixtureRequest request, [FromQuery] string recordKey) => R<string>.Success();
        [HttpPost("unmarked")]
        public R<string> Unmarked([FromBody] ActionFixtureRequest request) => R<string>.Success();
    }
}
namespace Metarill.Agent.Tests.Generated.Controllers
{
    [ApiController, Route("api/admin/auto/action_fixture/21"), GeneratedPageAccess("21", "11", typeof(Metarill.Agent.Tests.ActionFixtureEntity), typeof(Metarill.Agent.Tests.ActionFixtureReader), nameof(Metarill.Agent.Tests.ActionFixtureReader.ReadButtonRecord21Async))]
    public sealed class ActionFixtureGeneratedController(Metarill.Agent.Tests.ActionFixtureReader reader) : ControllerBase
    {
        [HttpGet("detail/{id}")]
        public R<string> Detail(long id) { _ = reader; return R<string>.Success(); }
        /// <summary>真实注册的普通写入口只供中间件兼容测试，业务行为由测试下一层明确替入。</summary>
        [HttpPost("add")]
        public R<string> Create([FromBody] ActionQueryRequest request) => R<string>.Success();
    }
}
