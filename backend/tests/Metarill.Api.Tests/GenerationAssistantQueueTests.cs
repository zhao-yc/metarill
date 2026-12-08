using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Agent.Tests;
using Metarill.Api.Controllers;
using Metarill.Api.GenerationAssistant;
using Metarill.Api.Mcp;
using Metarill.Core.Persistence;
using Metarill.Runtime.Compatibility;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Metarill.Runtime.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Metarill.Core.Metadata;
using Metarill.Generation;
using Xunit;

namespace Metarill.Api.Tests;

/// <summary>真实临时文件验证队列重启、lease和预览终态；不访问数据库或本机工程。</summary>
public sealed class GenerationAssistantQueueTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "metarill-assistant-queue-" + Guid.NewGuid().ToString("N"));
    private readonly Clock clock = new();
    private readonly AssistantOwner web = new(1, "2200000000000100000");
    private readonly AssistantOwner agent = new(1, "2200000000000100000", 11);
    private readonly string binding = Guid.NewGuid().ToString("D");
    private GenerationAssistantQueue Queue() => new(new GenerationAssistantOptions(root) { RequestTtlSeconds = 60, LeaseSeconds = 20 }, clock);
    private void Bind(GenerationAssistantQueue queue) => queue.Bind(agent, new(binding, "Example.Assistant", new string('a', 64)));
    private static GenerationUpdateRequest Snapshot(string action = "sync-runtime", [CallerFilePath] string file = "") => LocalGenerationUpdater.CreateRequest(JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "../../../backend/metadata/demo.json"))), new JsonSerializerOptions(JsonSerializerDefaults.Web))!, action);

    /// <summary>用实际身份、元数据仓储和持久队列覆盖两种原 MCP 项目动作及既有 Web 接线。</summary>
    [Fact]
    public async Task Mcp_project_generation_uses_the_web_queue_and_only_reports_actual_application()
    {
        using var fixture = new PrincipalRealmFixture();
        var metadata = new MetadataRepository(fixture.Store, fixture.Registry);
        await metadata.SeedAsync(fixture.Registry.Demo);
        var project = fixture.DemoProject;
        var identity = await fixture.Identity(project);
        const long grantId = 77;
        fixture.Add("sys_agent_grant", ("id", grantId), ("account_id", identity.Actor.AccountId),
            ("project_id", long.Parse(project)), ("client_id", AgentOAuthService.ClientId), ("status", "approved"),
            ("refresh_expires_at", DateTime.UtcNow.AddHours(1)));
        var owner = new AssistantOwner(identity.Actor.AccountId, project);
        var helper = owner with { GrantId = grantId };
        var queue = Queue();
        queue.Bind(helper, new(binding, "Fixture.Assistant", new string('d', 64), "apply", ["generate-project-config", "sync-runtime"]));
        var projects = new GenerationAssistantProjectRequests(queue, metadata, fixture.Registry, fixture.OAuth);
        var context = new DefaultHttpContext();
        context.Items[typeof(AuthenticatedIdentity)] = identity;
        context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(identity, "web", null);
        var accessor = new HttpContextAccessor { HttpContext = context };
        var logger = NullLogger<ConfigurationMetadataMcpTools>.Instance;
        var listed = Body(await ConfigurationMetadataMcpTools.ListGenerationAssistantBindings(projects, accessor, logger, default));
        Assert.Equal(1, listed.GetProperty("data").GetProperty("count").GetInt32());
        var item = listed.GetProperty("data").GetProperty("items")[0];
        Assert.Equal(binding, item.GetProperty("bindingId").GetString());
        Assert.False(item.TryGetProperty("localBindingSha256", out _));

        var requestId = Guid.NewGuid().ToString("D");
        var configId = Guid.NewGuid().ToString("D");
        var refused = Body(await ConfigurationMetadataMcpTools.SyncRuntime(project, binding, requestId, false, projects, accessor, logger, default));
        Assert.Equal("YZP_VALIDATION_FAILED", refused.GetProperty("error").GetProperty("code").GetString());
        var crossProject = Body(await ConfigurationMetadataMcpTools.SyncRuntime(fixture.PlatformProject, binding, requestId, true, projects, accessor, logger, default));
        Assert.Equal("YZP_FORBIDDEN", crossProject.GetProperty("error").GetProperty("code").GetString());
        var invalid = Body(await ConfigurationMetadataMcpTools.GetGenerationTaskStatus("invalid", projects, accessor, logger));
        Assert.Equal("YZP_INVALID_ARGUMENT", invalid.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(Directory.GetFiles(root, "task-*.json"));

        var runtime = Body(await ConfigurationMetadataMcpTools.SyncRuntime(project, binding, requestId, true, projects, accessor, logger, default));
        Assert.False(runtime.GetProperty("ok").GetBoolean(), runtime.ToString());
        Assert.Equal("queued", runtime.GetProperty("data").GetProperty("status").GetString());
        Assert.Equal("sync-runtime", runtime.GetProperty("data").GetProperty("action").GetString());
        var config = Body(await ConfigurationMetadataMcpTools.GenerateProjectConfig(project, binding, configId, true, projects, accessor, logger, default));
        Assert.Equal("generate-project-config", config.GetProperty("data").GetProperty("action").GetString());

        // 同一网页路由重放同一确认，只回读现有任务。
        context.Request.Headers["X-Yzp-Agent-Confirm"] = "true";
        context.Request.Headers["X-Yzp-Agent-Request-Id"] = configId;
        context.Request.Headers["X-Metarill-Assistant-Binding"] = binding;
        var original = new GenerationRequestController(new HttpRuntimeAuthorization(accessor, fixture.Registry), projects)
        { ControllerContext = new ControllerContext { HttpContext = context } };
        var bridged = await original.ProjectConfiguration(default);
        Assert.Equal(configId, bridged.Data!.RequestId);
        Assert.Equal(2, Directory.GetFiles(root, "task-*.json").Length);
        var snapshot = queue.Claim(helper, binding)!.Snapshot;
        var prepare = new AssistantAuthorizeRequest(binding, Guid.NewGuid().ToString("D"), snapshot.MetadataSha256,
            [requestId, configId], ["sync-runtime", "generate-project-config"], new string('a', 64));
        var ticket = queue.Authorize(helper, prepare, snapshot.MetadataSha256);
        var awaiting = Body(await ConfigurationMetadataMcpTools.GetGenerationTaskStatus(requestId, projects, accessor, logger));
        Assert.False(awaiting.GetProperty("ok").GetBoolean());
        Assert.Equal("awaiting_application", awaiting.GetProperty("data").GetProperty("status").GetString());
        queue.ReportApplication(helper, new(binding, ticket.GroupId, ticket.TicketSha256, ticket.PlanSha256, "applied", 2, 0, 3));
        var applied = Body(await ConfigurationMetadataMcpTools.GetGenerationTaskStatus(requestId, projects, accessor, logger));
        Assert.True(applied.GetProperty("ok").GetBoolean());
        Assert.True(applied.GetProperty("data").GetProperty("applied").GetBoolean());
        Assert.False(applied.GetProperty("data").GetProperty("application").TryGetProperty("ticketSha256", out _));

        var targetedId = Guid.NewGuid().ToString("D");
        const string path = "components/yzp-multi-select-summary/yzp-multi-select-summary.vue";
        var emptyPaths = Body(await ConfigurationMetadataMcpTools.SyncRuntime(project, binding, targetedId, true, projects, accessor, logger, default, []));
        Assert.Equal("YZP_INVALID_ARGUMENT", emptyPaths.GetProperty("error").GetProperty("code").GetString());
        var targeted = Body(await ConfigurationMetadataMcpTools.SyncRuntime(project, binding, targetedId, true, projects, accessor, logger, default, [path]));
        Assert.Equal(path, targeted.GetProperty("data").GetProperty("uniappPaths")[0].GetString());
        Assert.Equal(targetedId, projects.Status(identity, targetedId).RequestId);
        Assert.Null(queue.Claim(helper, binding, supportsSinglePage: true));
        var targetedWork = queue.PrepareClaim(helper, binding, supportsUniappPaths: true).Work!;
        Assert.Equal(targetedId, targetedWork.RequestId);
        Assert.Equal(new[] { path }, targetedWork.Snapshot.UniappPaths);
        Assert.Empty(queue.Approvals(helper, new(binding, targetedWork.Snapshot.MetadataSha256)));
        var pathPlanHash = new string('e', 64);
        var targetedApproval = new AssistantAuthorizeRequest(binding, Guid.NewGuid().ToString("D"), targetedWork.Snapshot.MetadataSha256,
            [targetedId], ["sync-runtime"], pathPlanHash);
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(helper, targetedApproval, targetedApproval.MetadataSha256));
        queue.Report(helper, new(binding, targetedId, targetedWork.LeaseId, targetedWork.Snapshot.RequestSha256,
            "preview-ready", pathPlanHash, [], 1, 2, 0, 5));
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(helper, targetedApproval with { PlanSha256 = new string('f', 64) }, targetedApproval.MetadataSha256));
        var targetedTicket = queue.Authorize(helper, targetedApproval, targetedApproval.MetadataSha256);
        var checkedTicket = Queue().VerifyTicket(helper, new(binding, targetedTicket.GroupId, targetedTicket.TicketSha256, pathPlanHash), targetedApproval.MetadataSha256);
        Assert.Equal(targetedId, Assert.Single(checkedTicket.Approvals).RequestId);
        queue.ReportApplication(helper, new(binding, targetedTicket.GroupId, targetedTicket.TicketSha256, pathPlanHash, "applied", 3, 0, 5));
        Assert.True(projects.Status(identity, targetedId).Applied);

        fixture.Row("sys_agent_grant", grantId)["status"] = "revoked";
        var after = Body(await ConfigurationMetadataMcpTools.ListGenerationAssistantBindings(projects, accessor, logger, default));
        Assert.Equal(0, after.GetProperty("data").GetProperty("count").GetInt32());
        var denied = Body(await ConfigurationMetadataMcpTools.SyncRuntime(project, binding, Guid.NewGuid().ToString("D"), true, projects, accessor, logger, default));
        Assert.Equal("YZP_FORBIDDEN", denied.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(3, Directory.GetFiles(root, "task-*.json").Length);
        context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(identity with { GrantId = grantId }, "agent", grantId);
        var agentRead = Body(await ConfigurationMetadataMcpTools.GetGenerationTaskStatus(requestId, projects, accessor, logger));
        Assert.Equal("YZP_FORBIDDEN", agentRead.GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>真实 Web 路由区分确定未入队、已登记原回执和 ZIP 生成校验。</summary>
    [Fact]
    public async Task Original_generation_http_marks_only_confirmed_queue_rejections()
    {
        using var fixture = new PrincipalRealmFixture();
        var project = fixture.DemoProject;
        var catalog = Metarill.Testing.LinkedCheckboxCatalogFixture.Create(project, fixture.DemoAdmin);
        await new MetadataRepository(fixture.Store, fixture.Registry).SeedAsync(catalog);
        var identity = await fixture.Identity(project);
        const long grantId = 77;
        fixture.Add("sys_agent_grant", ("id", grantId), ("account_id", identity.Actor.AccountId),
            ("project_id", long.Parse(project)), ("client_id", AgentOAuthService.ClientId), ("status", "approved"),
            ("refresh_expires_at", DateTime.UtcNow.AddHours(1)));
        var owner = new AssistantOwner(identity.Actor.AccountId, project);
        var queue = Queue();
        queue.Bind(owner with { GrantId = grantId }, new(binding, "Example.Queue", new string('a', 64)));

        var settings = Path.Combine(root, "settings.json");
        var previousSettings = Environment.GetEnvironmentVariable("METARILL_SETTINGS");
        var offline = new { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;" };
        await File.WriteAllTextAsync(settings, JsonSerializer.Serialize(new { Metarill = new { Database = offline, BusinessDatabase = offline } }));
        Environment.SetEnvironmentVariable("METARILL_SETTINGS", settings);
        try
        {
            await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<SqlRowStore>();
                    services.AddSingleton(fixture.Store);
                    services.RemoveAll<AuthenticationService>();
                    services.AddSingleton(fixture.Authentication);
                    services.RemoveAll<AgentOAuthService>();
                    services.AddSingleton(fixture.OAuth);
                    services.RemoveAll<GenerationAssistantQueue>();
                    services.AddSingleton(queue);
                }));
            using var client = host.CreateClient();
            client.DefaultRequestHeaders.Add("loginStateId", fixture.Token);
            client.DefaultRequestHeaders.Add("sysParams", Uri.EscapeDataString(JsonSerializer.Serialize(new { yzProjectId = project })));
            var requestId = Guid.NewGuid().ToString("D");
            client.DefaultRequestHeaders.Add("X-Yzp-Agent-Request-Id", requestId);
            client.DefaultRequestHeaders.Add("X-Yzp-Agent-Confirm", "true");
            client.DefaultRequestHeaders.Add("X-Metarill-Assistant-Binding", binding);

            using var rejected = await client.GetAsync("/api/admin/custom/index/generate_all_page");
            var body = await FailureBody(rejected);
            Assert.True(body.GetProperty("map").GetProperty("generationRejectedBeforeQueue").GetBoolean());
            Assert.Empty(Directory.GetFiles(root, "task-*.json"));

            using var download = await client.PostAsJsonAsync("/api/admin/sys/generation/generate", new { projectId = project });
            var downloadFailure = await FailureBody(download);
            Assert.False(downloadFailure.GetProperty("map").TryGetProperty("generationRejectedBeforeQueue", out _));

            var context = new DefaultHttpContext();
            context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(identity, "web", null);
            var tools = host.Services.GetRequiredService<GenerationAssistantProjectRequests>();
            var mcp = Body(await ConfigurationMetadataMcpTools.GenerateProjectConfig(project, binding, Guid.NewGuid().ToString("D"),
                true, tools, new HttpContextAccessor { HttpContext = context }, NullLogger<ConfigurationMetadataMcpTools>.Instance, default));
            var mcpError = mcp.GetProperty("error");
            Assert.Equal("YZP_VALIDATION_FAILED", mcpError.GetProperty("code").GetString());
            Assert.Equal("not_applied", mcpError.GetProperty("outcome").GetString());
            Assert.Contains("segment", mcpError.GetProperty("message").GetString());
            Assert.Empty(Directory.GetFiles(root, "task-*.json"));

            fixture.Row("config_page_column", 2012103)["is_in_filter"] = 1;
            using var accepted = await client.GetAsync("/api/admin/custom/index/generate_all_page");
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var success = await accepted.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(200, success.GetProperty("code").GetInt32());
            Assert.Equal(requestId, success.GetProperty("data").GetProperty("requestId").GetString());
            Assert.Equal("queued", success.GetProperty("data").GetProperty("status").GetString());

            // 同编号已有持久任务时，之后的配置错误仍允许前端回读原确认。
            fixture.Row("config_page_column", 2012103)["is_in_filter"] = 0;
            using var replay = await client.GetAsync("/api/admin/custom/index/generate_all_page");
            var replayFailure = await FailureBody(replay);
            Assert.False(replayFailure.GetProperty("map").TryGetProperty("generationRejectedBeforeQueue", out _));
            Assert.Equal("queued", queue.Get(owner, requestId).Status);
            Assert.Single(Directory.GetFiles(root, "task-*.json"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", previousSettings);
        }

        static async Task<JsonElement> FailureBody(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(500, result.GetProperty("code").GetInt32());
            var message = result.GetProperty("msg").GetString();
            Assert.Contains("201", message);
            Assert.Contains("checked_ids", message);
            Assert.Contains("segment", message);
            Assert.Contains("标量筛选", message);
            return result;
        }
    }

    private static JsonElement Body(CallToolResult result) =>
        JsonSerializer.Deserialize<JsonElement>(Assert.Single(result.Content.OfType<TextContentBlock>()).Text);

    /// <summary>原工具、持久队列和短期票据必须对应同一份已回报的单页预览。</summary>
    [Fact]
    public async Task Mcp_single_page_requires_matching_preview_and_separate_application()
    {
        using var fixture = new PrincipalRealmFixture();
        var metadata = new MetadataRepository(fixture.Store, fixture.Registry);
        await metadata.SeedAsync(fixture.Registry.Demo);
        var project = fixture.DemoProject;
        var pageId = fixture.Registry.Demo.ConfigPages.Single().Id;
        var identity = await fixture.Identity(project);
        const long grantId = 77;
        fixture.Add("sys_agent_grant", ("id", grantId), ("account_id", identity.Actor.AccountId),
            ("project_id", long.Parse(project)), ("client_id", AgentOAuthService.ClientId), ("status", "approved"),
            ("refresh_expires_at", DateTime.UtcNow.AddHours(1)));
        var owner = new AssistantOwner(identity.Actor.AccountId, project);
        var helper = owner with { GrantId = grantId };
        var queue = Queue();
        const string single = "generate-single-page";
        queue.Bind(helper, new(binding, "Fixture.Assistant", new string('d', 64), "apply", [single, "sync-runtime"]));
        var projects = new GenerationAssistantProjectRequests(queue, metadata, fixture.Registry, fixture.OAuth);
        var context = new DefaultHttpContext();
        context.Items[typeof(AuthenticatedIdentity)] = identity;
        context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(identity, "web", null);
        var accessor = new HttpContextAccessor { HttpContext = context };
        var logger = NullLogger<ConfigurationMetadataMcpTools>.Instance;
        var requestId = Guid.NewGuid().ToString("D");
        var outside = Body(await ConfigurationMetadataMcpTools.GenerateJavaAll("1", binding, requestId, true, projects, accessor, logger, default));
        Assert.Equal("YZP_FORBIDDEN", outside.GetProperty("error").GetProperty("code").GetString());

        // 原首页直调、详情中央按钮和 MCP 共用同一单页快照及原编号。
        const string pageButtonId = "1675705392114606082";
        fixture.Add("config_button", ("id", long.Parse(pageButtonId)), ("yz_project_id", long.Parse(fixture.PlatformProject)),
            ("action_type", 1), ("config_page_id", 6191175925956608L), ("sql", "/admin/custom/config_page/generate_all"));
        var auth = new HttpRuntimeAuthorization(accessor, fixture.Registry);
        var execution = new InlineButtonGuard();
        using var services = new ServiceCollection().AddSingleton(projects).BuildServiceProvider();
        context.RequestServices = services;
        var compatibility = new CompatibilityButtonBusiness(fixture.Store, auth, fixture.Registry, null!, execution, null!);
        var buttons = new OriginalBusinessButtonExecutor(null!, auth, services, null!, [], execution);
        var controller = new CompatibilityButtonController(compatibility, buttons)
        { ControllerContext = new ControllerContext { HttpContext = context } };
        context.Request.QueryString = new QueryString("?id=" + pageId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.GeneratePage(default));
        Assert.Empty(Directory.GetFiles(root, "task-*.json"));
        context.Request.Headers["X-Yzp-Agent-Confirm"] = "true";
        context.Request.Headers["X-Yzp-Agent-Request-Id"] = requestId;
        context.Request.Headers["X-Metarill-Assistant-Binding"] = binding;
        context.Request.QueryString = new QueryString("?id=" + pageId + "&projectId=1");
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.GeneratePage(default));
        context.Request.QueryString = new QueryString("?id=" + pageId);
        var legacy = Assert.IsType<AssistantTaskView>((await controller.GeneratePage(default)).Data);
        var central = Assert.IsType<AssistantTaskView>(Assert.IsType<Metarill.Core.Contracts.R<AssistantTaskView>>(
            Assert.IsType<OkObjectResult>(await controller.Execute(new(pageButtonId, pageId), default)).Value).Data);
        Assert.Equal(pageId, legacy.ConfigPageId);
        Assert.Equal("queued", legacy.Status);
        Assert.False(legacy.Applied);
        Assert.Equal(legacy.RequestSha256, central.RequestSha256);
        Assert.Equal(requestId, central.RequestId);
        Assert.Equal("private, no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Single(Directory.GetFiles(root, "task-*.json"));

        var queued = Body(await ConfigurationMetadataMcpTools.GenerateJavaAll(pageId, binding, requestId, true, projects, accessor, logger, default));
        Assert.False(queued.GetProperty("ok").GetBoolean());
        Assert.Equal(pageId, queued.GetProperty("data").GetProperty("configPageId").GetString());
        Assert.Null(queue.Claim(helper, binding));

        var work = Queue().PrepareClaim(helper, binding, supportsSinglePage: true).Work!;
        Assert.Equal(requestId, work.RequestId);
        Assert.Equal(3, work.Snapshot.SchemaVersion);
        Assert.Equal(pageId, work.Snapshot.ConfigPageId);
        Assert.Empty(queue.Approvals(helper, new(binding, work.Snapshot.MetadataSha256)));

        var confirmed = new AssistantAuthorizeRequest(binding, Guid.NewGuid().ToString("D"), work.Snapshot.MetadataSha256,
            [requestId], [single], new string('a', 64), pageId);
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(helper, confirmed, work.Snapshot.MetadataSha256));
        queue.Report(helper, new(binding, requestId, work.LeaseId, work.Snapshot.RequestSha256, "preview-ready",
            confirmed.PlanSha256, [], 1, 1, 0, 5));
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(helper, confirmed with { ConfigPageId = "1" }, work.Snapshot.MetadataSha256));
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(helper, confirmed with { PlanSha256 = new string('b', 64) }, work.Snapshot.MetadataSha256));

        var runtimeId = Guid.NewGuid().ToString("D");
        await projects.EnqueueAsync(identity, runtimeId, binding, "sync-runtime", default);
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(helper,
            confirmed with { RequestIds = [requestId, runtimeId], Actions = [single, "sync-runtime"] }, work.Snapshot.MetadataSha256));
        Assert.Equal(runtimeId, queue.Claim(helper, binding)!.RequestId);
        var ticket = queue.Authorize(helper, confirmed, work.Snapshot.MetadataSha256);
        Assert.Equal(pageId, Assert.Single(ticket.Approvals).ConfigPageId);
        var verify = new AssistantTicketRequest(binding, ticket.GroupId, ticket.TicketSha256, ticket.PlanSha256, pageId);
        Assert.Throws<UnauthorizedAccessException>(() => Queue().VerifyTicket(helper, verify with { ConfigPageId = null }, work.Snapshot.MetadataSha256));
        Assert.Equal(ticket.TicketSha256, Queue().VerifyTicket(helper, verify, work.Snapshot.MetadataSha256).TicketSha256);
        Queue().ReportApplication(helper, new(binding, ticket.GroupId, ticket.TicketSha256, ticket.PlanSha256, "applied", 2, 0, 5));
        var applied = Body(await ConfigurationMetadataMcpTools.GetGenerationTaskStatus(requestId, projects, accessor, logger));
        Assert.True(applied.GetProperty("ok").GetBoolean());
        Assert.Equal(pageId, applied.GetProperty("data").GetProperty("configPageId").GetString());
        Assert.False(queue.Get(owner, runtimeId).Applied);
    }

    /// <summary>同一张表只推进自己的配置页，前一页完成前不签发后一页。</summary>
    [Theory]
    [InlineData("applied")]
    [InlineData("failed")]
    [InlineData("preview")]
    public async Task Original_table_buttons_freeze_owned_pages_and_wait_for_their_receipts(string outcome)
    {
        using var fixture = new PrincipalRealmFixture();
        var catalog = Snapshot().Metadata;
        var first = catalog.ConfigPages.Single();
        var tableId = first.ConfigTableId;
        const string secondId = "2200000000000100799";
        const string unrelatedTable = "2200000000000100800";
        catalog.ConfigTables.Add(new() { Id = unrelatedTable, YzProjectId = catalog.YzProjectId, Name = "其他表", TableName = "other_customer" });
        catalog.ConfigPages.Insert(0, new() { Id = secondId, YzProjectId = first.YzProjectId,
            ConfigTableId = tableId, YzAdminTypeId = first.YzAdminTypeId, Name = "同表第二页" });
        catalog.ConfigPages.Add(new() { Id = "2200000000000100801", YzProjectId = first.YzProjectId,
            ConfigTableId = unrelatedTable, YzAdminTypeId = first.YzAdminTypeId, Name = "其他表页面" });
        var metadata = new MetadataRepository(fixture.Store, fixture.Registry);
        await metadata.SeedAsync(catalog);
        var identity = await fixture.Identity(catalog.YzProjectId);
        const long grantId = 77;
        fixture.Add("sys_agent_grant", ("id", grantId), ("account_id", identity.Actor.AccountId), ("project_id", long.Parse(catalog.YzProjectId)),
            ("client_id", AgentOAuthService.ClientId), ("status", "approved"), ("refresh_expires_at", DateTime.UtcNow.AddHours(1)));
        const string tableButton = "1861242035055382529";
        fixture.Add("config_button", ("id", long.Parse(tableButton)), ("yz_project_id", long.Parse(fixture.PlatformProject)),
            ("action_type", 1), ("config_page_id", 6191083005411328L), ("sql", "/admin/custom/config_table/generate_all"));
        var owner = new AssistantOwner(identity.Actor.AccountId, catalog.YzProjectId);
        var helper = owner with { GrantId = grantId };
        var queue = Queue();
        const string single = "generate-single-page";
        queue.Bind(helper, new(binding, "Fixture.Assistant", new string('d', 64), outcome == "preview" ? "preview" : "apply",
            outcome == "preview" ? [] : [single]));
        var requests = new GenerationAssistantProjectRequests(queue, metadata, fixture.Registry, fixture.OAuth);
        using var services = new ServiceCollection().AddSingleton(requests).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Items[typeof(AuthenticatedIdentity)] = identity;
        context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(identity, "web", null);
        var auth = new HttpRuntimeAuthorization(new HttpContextAccessor { HttpContext = context }, fixture.Registry);
        var execution = new InlineButtonGuard();
        var compatibility = new CompatibilityButtonBusiness(fixture.Store, auth, fixture.Registry, null!, execution, null!);
        var buttons = new OriginalBusinessButtonExecutor(null!, auth, services, null!, [], execution);
        var controller = new CompatibilityButtonController(compatibility, buttons) { ControllerContext = new() { HttpContext = context } };
        var assistant = new GenerationAssistantController(queue, metadata, fixture.Registry, auth, fixture.OAuth, null!, null!, null!, requests)
        { ControllerContext = new() { HttpContext = context } };

        var id = Guid.NewGuid().ToString("D");
        context.Request.QueryString = new("?id=" + tableId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.GenerateTable(default));
        Assert.Empty(Directory.GetFiles(root, "tablegen-*.json"));
        context.Request.Headers["X-Yzp-Agent-Confirm"] = "true";
        context.Request.Headers["X-Yzp-Agent-Request-Id"] = id;
        context.Request.Headers["X-Metarill-Assistant-Binding"] = binding;
        var legacy = (await controller.GenerateTable(default)).Data!;
        context.Request.QueryString = QueryString.Empty;
        var central = Assert.IsType<Metarill.Core.Contracts.R<AssistantTableGenerationView>>(
            Assert.IsType<OkObjectResult>(await controller.Execute(new(tableButton, tableId), default)).Value).Data!;
        Assert.Equal(id, legacy.RequestId);
        Assert.Equal(tableId, central.ConfigTableId);
        Assert.Equal(new[] { first.Id, secondId }, central.Pages.Select(page => page.ConfigPageId));
        Assert.All(central.Pages, page => Assert.Equal("not_started", page.Status));
        Assert.Equal("queued", assistant.TableStatus(id).Data!.Status);
        Assert.Throws<UnauthorizedAccessException>(() => queue.FindTable(owner with { AccountId = owner.AccountId + 1 }, id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.Execute(new(tableButton, unrelatedTable), default));
        Assert.Null(queue.PrepareClaim(helper, binding).Work);
        Assert.Empty(Directory.GetFiles(root, "task-*.json"));

        var work = Queue().PrepareClaim(helper, binding, supportsSinglePage: true).Work!;
        Assert.Equal(3, work.Snapshot.SchemaVersion);
        Assert.Equal(first.Id, work.Snapshot.ConfigPageId);
        Assert.Equal(work.RequestId, queue.PrepareClaim(helper, binding, supportsSinglePage: true).Work!.RequestId);
        Assert.False(assistant.TableStatus(id).Data!.Applied);
        if (outcome == "failed")
        {
            queue.Report(helper, new(binding, work.RequestId, work.LeaseId, work.Snapshot.RequestSha256, "failed",
                null, [], 0, 0, 0, 0, "prepare_failed"));
            var failed = assistant.TableStatus(id).Data!;
            Assert.Equal("failed", failed.Status);
            Assert.Equal("not_started", failed.Pages[1].Status);
            Assert.Null(Queue().PrepareClaim(helper, binding, supportsSinglePage: true).Work);
            Assert.Single(Directory.GetFiles(root, "task-*.json"));
            return;
        }

        ReportPreview(work);
        if (outcome == "applied")
        {
            Assert.Null(queue.PrepareClaim(helper, binding, supportsSinglePage: true).Work);
            Apply(work);
        }
        var partial = assistant.TableStatus(id).Data!;
        Assert.Equal("queued", partial.Status);
        Assert.False(partial.Applied);
        Assert.Equal("not_started", partial.Pages[1].Status);
        var second = Queue().PrepareClaim(helper, binding, supportsSinglePage: true).Work!;
        Assert.Equal(secondId, second.Snapshot.ConfigPageId);
        Assert.Equal(work.Snapshot.MetadataSha256, second.Snapshot.MetadataSha256);
        ReportPreview(second);
        if (outcome == "applied") Apply(second);
        var finished = assistant.TableStatus(id).Data!;
        Assert.Equal(outcome == "preview" ? "preview_ready" : "applied", finished.Status);
        Assert.Equal(outcome == "applied", finished.Applied);
        Assert.Null(queue.PrepareClaim(helper, binding, supportsSinglePage: true).Work);
        Assert.Equal(2, Directory.GetFiles(root, "task-*.json").Length);

        void ReportPreview(AssistantWork pending) => queue.Report(helper, new(binding, pending.RequestId, pending.LeaseId,
            pending.Snapshot.RequestSha256, "preview-ready", new string('a', 64), [], 1, 1, 0, 0));

        void Apply(AssistantWork pending)
        {
            var request = new AssistantAuthorizeRequest(binding, Guid.NewGuid().ToString("D"), pending.Snapshot.MetadataSha256,
                [pending.RequestId], [single], new string('a', 64), pending.Snapshot.ConfigPageId);
            var ticket = queue.Authorize(helper, request, pending.Snapshot.MetadataSha256);
            queue.ReportApplication(helper, new(binding, ticket.GroupId, ticket.TicketSha256, ticket.PlanSha256, "applied", 1, 0, 0));
        }
    }

    /// <summary>失败回执从冻结页面解析字段，先前页面保留结果，后续页面不会领取。</summary>
    [Theory]
    [InlineData("apply")]
    [InlineData("preview")]
    public void Selected_page_configuration_failure_survives_restart_and_stops_table(string mode)
    {
        const string action = "generate-single-page";
        const string errorCode = GenerationCheckboxFilterIssue.ErrorCode;
        var queue = Queue();
        queue.Bind(agent, new(binding, "Example.Assistant", new string('a', 64), mode, mode == "apply" ? [action] : []));
        var catalog = Metarill.Testing.LinkedCheckboxCatalogFixture.Create(web.ProjectId, "5");
        var issue = new GenerationCheckboxFilterIssue("201", "2104", ["2103"]);

        var requestId = Guid.NewGuid().ToString("D");
        var snapshot = LocalGenerationUpdater.CreateRequest(catalog, action, configPageId: issue.ConfigPageId);
        queue.Enqueue(web, requestId, binding, snapshot);
        var single = queue.Claim(agent, binding, supportsSinglePage: true)!;
        Assert.True(single.SupportsConfigurationIssue);
        var receipt = Failure(single);
        Assert.Throws<InvalidOperationException>(() => queue.Report(agent,
            receipt with { ConfigurationIssue = issue with { MissingColumnIds = ["本机私有目录"] } }));
        Assert.Throws<InvalidOperationException>(() => queue.Report(agent, receipt with { ErrorCode = "prepare_failed" }));
        var reported = queue.Report(agent, receipt);
        Assert.Contains("checked_ids", reported.ConfigurationMessage);
        Assert.Contains("segment", reported.ConfigurationMessage);
        Assert.False(reported.Applied);
        Assert.Equal(reported.ConfigurationMessage, Queue().Report(agent, receipt).ConfigurationMessage);
        Assert.Equal(reported.ConfigurationMessage, Queue().Get(web, requestId).ConfigurationMessage);

        // 跨表 ID 只能得到固定提示，不会回显其他表里的名称。
        var foreignId = Guid.NewGuid().ToString("D");
        queue.Enqueue(web, foreignId, binding, snapshot);
        var foreign = queue.Claim(agent, binding, supportsSinglePage: true)!;
        var fallback = queue.Report(agent, Failure(foreign) with
        { ConfigurationIssue = issue with { MissingColumnIds = ["3103"] } });
        Assert.DoesNotContain("checked_ids", fallback.ConfigurationMessage);
        Assert.DoesNotContain("3103", fallback.ConfigurationMessage);
        Assert.Contains("本机", fallback.ConfigurationMessage);

        foreach (var pageId in new[] { "200", "202" })
            catalog.ConfigPages.Add(new() { Id = pageId, ConfigTableId = "2", YzProjectId = web.ProjectId, YzAdminTypeId = "5" });
        var batchId = Guid.NewGuid().ToString("D");
        queue.EnqueueTable(web, batchId, binding, "2", catalog);
        var first = queue.Claim(agent, binding, supportsSinglePage: true)!;
        Assert.Equal("200", first.Snapshot.ConfigPageId);
        var plan = new string('b', 64);
        queue.Report(agent, new(binding, first.RequestId, first.LeaseId, first.Snapshot.RequestSha256,
            "preview-ready", plan, [], 1, 1, 0, 0));
        if (mode == "apply")
        {
            var authorize = new AssistantAuthorizeRequest(binding, Guid.NewGuid().ToString("D"), first.Snapshot.MetadataSha256,
                [first.RequestId], [action], plan, first.Snapshot.ConfigPageId);
            var ticket = queue.Authorize(agent, authorize, first.Snapshot.MetadataSha256);
            queue.ReportApplication(agent, new(binding, ticket.GroupId, ticket.TicketSha256, ticket.PlanSha256, "applied", 1, 0, 0));
        }
        var second = Queue().Claim(agent, binding, supportsSinglePage: true)!;
        Assert.Equal(issue.ConfigPageId, second.Snapshot.ConfigPageId);
        queue.Report(agent, Failure(second));

        var status = Queue().FindTable(web, batchId)!;
        Assert.Equal("failed", status.Status);
        Assert.Equal(new[] { mode == "apply" ? "applied" : "preview_ready", "failed", "not_started" },
            status.Pages.Select(page => page.Status));
        Assert.Equal(reported.ConfigurationMessage, status.Pages[1].ConfigurationMessage);
        Assert.False(status.Applied);
        Assert.Null(Queue().Claim(agent, binding, supportsSinglePage: true));

        AssistantPreviewReceipt Failure(AssistantWork work) => new(binding, work.RequestId, work.LeaseId, work.Snapshot.RequestSha256,
            "failed", null, [], 0, 0, 0, 0, errorCode, issue);
    }

    [Fact]
    public void Table_without_pages_uses_one_scoped_model_receipt_and_does_not_lease_to_older_helpers()
    {
        const string action = "generate-single-page";
        var queue = Queue();
        queue.Bind(agent, new(binding, "Example.Assistant", new string('a', 64), "apply", [action]));
        var catalog = Metarill.Testing.LinkedCheckboxCatalogFixture.Create(web.ProjectId, "5");
        catalog.ConfigTables.Add(new() { Id = "599", YzProjectId = web.ProjectId, TableName = "empty_model" });
        var batchId = Guid.NewGuid().ToString("D");
        var batch = queue.EnqueueTable(web, batchId, binding, "599", catalog);
        Assert.Equal("queued", batch.Status);
        Assert.Equal("not_started", batch.Model!.Status);
        Assert.Empty(batch.Pages);
        Assert.Null(queue.Claim(agent, binding, supportsSinglePage: true, supportsUniappPaths: true));

        var reopened = Queue();
        var work = reopened.Claim(agent, binding, supportsTableModel: true)!;
        Assert.Equal(5, work.Snapshot.SchemaVersion);
        Assert.Equal("599", work.Snapshot.ConfigTableId);
        Assert.Null(work.Snapshot.ConfigPageId);
        Assert.Null(queue.Claim(agent, binding, supportsSinglePage: true));
        var plan = new string('b', 64);
        queue.Report(agent, new(binding, work.RequestId, work.LeaseId, work.Snapshot.RequestSha256,
            "preview-ready", plan, [], 2, 1, 0, 0));
        Assert.False(queue.FindTable(web, batchId)!.Applied);
        Assert.Empty(queue.Approvals(agent, new(binding, work.Snapshot.MetadataSha256)));
        var authorize = new AssistantAuthorizeRequest(binding, Guid.NewGuid().ToString("D"), work.Snapshot.MetadataSha256,
            [work.RequestId], [action], plan, ConfigTableId: "599");
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(agent, authorize with { ConfigTableId = "598" }, work.Snapshot.MetadataSha256));
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(agent, authorize with { ConfigTableId = null }, work.Snapshot.MetadataSha256));
        var ticket = queue.Authorize(agent, authorize, work.Snapshot.MetadataSha256);
        Assert.Equal("599", Assert.Single(ticket.Approvals).ConfigTableId);
        var verify = new AssistantTicketRequest(binding, ticket.GroupId, ticket.TicketSha256, plan, ConfigTableId: "599");
        Assert.Throws<UnauthorizedAccessException>(() => queue.VerifyTicket(agent, verify with { ConfigTableId = "598" }, work.Snapshot.MetadataSha256));
        Assert.Equal(ticket.TicketSha256, queue.VerifyTicket(agent, verify, work.Snapshot.MetadataSha256).TicketSha256);
        queue.ReportApplication(agent, new(binding, ticket.GroupId, ticket.TicketSha256, plan, "applied", 3, 0, 0));
        var result = Queue().FindTable(web, batchId)!;
        Assert.True(result.Applied);
        Assert.Equal(work.RequestId, result.Model!.RequestId);
        Assert.Empty(result.Pages);
        Assert.Null(queue.Claim(agent, binding, supportsTableModel: true));
    }

    /// <summary>模拟已取得按钮互斥，完整执行仓储、授权、快照及持久队列。</summary>
    private sealed class InlineButtonGuard : IBusinessButtonExecutionGuard
    {
        public Task<T> ExecuteAsync<T>(string projectId, string buttonId, Func<Task<T>> action, CancellationToken token) => action();
    }

    /// <summary>重启后同UUID仍指向原快照，claim重读同lease，不会创建第二份工作。</summary>
    [Fact]
    public void Restart_retains_binding_snapshot_and_exact_single_lease()
    {
        var queue = Queue(); Bind(queue); var id = Guid.NewGuid().ToString("D"); var snapshot = Snapshot(); queue.Enqueue(web, id, binding, snapshot);
        queue = Queue(); var work = queue.Claim(agent, binding)!; Assert.Equal(id, work.RequestId); Assert.Equal(snapshot.RequestSha256, work.Snapshot.RequestSha256); Assert.False(work.Applied);
        var copies = Enumerable.Range(0, 8).AsParallel().Select(_ => queue.Claim(agent, binding)!.LeaseId).ToArray(); Assert.All(copies, lease => Assert.Equal(work.LeaseId, lease)); Assert.Single(Directory.GetFiles(root, "task-*.json"));
        Assert.Equal("leased", Queue().Get(web, id).Status); Assert.Equal(snapshot.RequestSha256, Queue().Enqueue(web, id, binding, snapshot).RequestSha256);
        Assert.Throws<InvalidOperationException>(() => Queue().Enqueue(web, id, binding, Snapshot("generate-all-page")));
    }

    /// <summary>授权scope来自账号/项目/grant三元组；跨scope不能读取、领取或覆盖注册。</summary>
    [Theory]
    [InlineData("account")] [InlineData("project")] [InlineData("grant")]
    public void Another_scope_cannot_claim_or_rebind(string kind)
    {
        var queue = Queue(); Bind(queue); var id = Guid.NewGuid().ToString("D"); queue.Enqueue(web, id, binding, Snapshot());
        var other = kind == "account" ? agent with { AccountId = 2 } : kind == "project" ? agent with { ProjectId = "999" } : agent with { GrantId = 12 };
        Assert.Throws<UnauthorizedAccessException>(() => queue.Claim(other, binding)); Assert.Throws<UnauthorizedAccessException>(() => queue.Bind(other, new(binding, "Example.Assistant", new string('a', 64))));
        if (kind != "grant") Assert.Throws<UnauthorizedAccessException>(() => queue.Get(other with { GrantId = null }, id)); Assert.Equal("queued", queue.Get(web, id).Status);
    }

    /// <summary>lease过期和排队TTL过期均持久终结，重启不会自动重排或显示已应用。</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Expired_work_is_not_requeued_after_restart(bool claimed)
    {
        var queue = Queue(); Bind(queue); var id = Guid.NewGuid().ToString("D"); queue.Enqueue(web, id, binding, Snapshot()); if (claimed) queue.Claim(agent, binding); clock.Advance(claimed ? 21 : 61);
        var status = Queue().Get(web, id); Assert.Equal("expired", status.Status); Assert.False(status.Applied); Assert.Equal("not_applied", status.Outcome); Assert.Null(Queue().Claim(agent, binding));
    }

    /// <summary>预览回执必须匹配lease/hash；重复相同回执幂等，不能改成应用成功或覆盖其他摘要。</summary>
    [Fact]
    public void Preview_receipt_is_durable_idempotent_and_never_application_success()
    {
        var queue = Queue(); Bind(queue); var id = Guid.NewGuid().ToString("D"); queue.Enqueue(web, id, binding, Snapshot()); var work = queue.Claim(agent, binding)!;
        var receipt = new AssistantPreviewReceipt(binding, id, work.LeaseId, work.Snapshot.RequestSha256, "dependencies-required", new string('b', 64), ["generate-project-config"], 1, 2, 0, 10);
        Assert.Throws<UnauthorizedAccessException>(() => queue.Report(agent, receipt with { LeaseId = Guid.NewGuid().ToString("D") })); Assert.Throws<InvalidOperationException>(() => queue.Report(agent, receipt with { Status = "succeeded" }));
        var status = queue.Report(agent, receipt); Assert.Equal("dependencies_required", status.Status); Assert.False(status.Applied); Assert.Equal("not_applied", status.Outcome);
        var repeated = Queue().Report(agent, receipt); Assert.Equal(status.Status, repeated.Status); Assert.Equal(status.Preview!.PlanSha256, repeated.Preview!.PlanSha256); Assert.Equal(status.Preview.RequiredActions, repeated.Preview.RequiredActions); Assert.Throws<InvalidOperationException>(() => Queue().Report(agent, receipt with { PlanSha256 = new string('c', 64) })); Assert.Null(Queue().Claim(agent, binding));
    }

    /// <summary>状态损坏被拒绝并保持原字节，不用新的任务替代已有UUID。</summary>
    [Fact]
    public void Corrupted_persistent_snapshot_blocks_instead_of_replacing_work()
    {
        var queue = Queue(); Bind(queue); var id = Guid.NewGuid().ToString("D"); queue.Enqueue(web, id, binding, Snapshot()); var path = Path.Combine(root, "task-" + id + ".json");
        var json = JsonNode.Parse(File.ReadAllText(path))!; json["snapshot"]!["metadata"]!["yzProjectName"] = "篡改快照"; File.WriteAllText(path, json.ToJsonString()); var bytes = File.ReadAllBytes(path);
        Assert.Throws<InvalidOperationException>(() => Queue().Claim(agent, binding)); Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    /// <summary>HTTP协议严格拒绝未知目录/SQL、重复键，不能让字段覆盖改变控制合同。</summary>
    [Theory]
    [InlineData("{\"bindingId\":\"x\",\"action\":\"sync-runtime\",\"target\":\"C:/private\"}")]
    [InlineData("{\"bindingId\":\"x\",\"bindingId\":\"y\",\"action\":\"sync-runtime\"}")]
    [InlineData("{\"bindingId\":\"x\",\"action\":\"sync-runtime\",\"sql\":\"select 1\"}")]
    public void Http_contract_rejects_unknown_and_duplicate_fields(string input)
    { using var json = JsonDocument.Parse(input); Assert.ThrowsAny<Exception>(() => GenerationAssistantQueue.Parse<AssistantEnqueueRequest>(json.RootElement)); }

    /// <summary>实际目录联接不能把服务器状态写到队列根之外，拒绝后外部目录仍为空。</summary>
    [Fact]
    public void Linked_server_state_root_is_rejected_without_external_writes()
    {
        var outside = root + "-outside"; Directory.CreateDirectory(outside);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if ((root + outside).IndexOfAny(['&', '|', '<', '>', '^', '%', '!', '"', '\r', '\n']) >= 0) throw new InvalidOperationException("测试路径包含shell字符。");
                using var process = Process.Start(new ProcessStartInfo("cmd.exe") { Arguments = "/c mklink /J \"" + root + "\" \"" + outside + "\"", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!; process.WaitForExit(); Assert.Equal(0, process.ExitCode);
            }
            else Directory.CreateSymbolicLink(root, outside);
            Assert.Throws<InvalidOperationException>(() => Queue()); Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally { if (Directory.Exists(root)) { Assert.True((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0); Directory.Delete(root, false); } Directory.Delete(outside, false); }
    }

    /// <summary>默认preview即使已确认动作也没有应用权限，不能由网络升级本机策略。</summary>
    [Fact]
    public void Preview_binding_rejects_application_ticket()
    {
        var queue = Queue(); Bind(queue); var id = Guid.NewGuid().ToString("D"); var snapshot = Snapshot(); queue.Enqueue(web,id,binding,snapshot);
        Assert.Throws<UnauthorizedAccessException>(() => queue.Authorize(agent,new(binding,Guid.NewGuid().ToString("D"),snapshot.MetadataSha256,[id],[snapshot.Action],new string('b',64)),snapshot.MetadataSha256));
        Assert.Empty(Directory.GetFiles(root,"group-*.json")); Assert.Equal("queued",queue.Get(web,id).Status);
    }
    /// <summary>只把同快照下分别确认的UUID合组，短ticket重启幂等；applied只能来自独立应用回执。</summary>
    [Fact]
    public void Exact_same_snapshot_confirmation_group_is_durable_and_reports_real_application_separately()
    {
        var queue=Queue(); queue.Bind(agent,new(binding,"Example.Assistant",new string('a',64),"apply",["sync-runtime","generate-project-config"]));
        var one=Guid.NewGuid().ToString("D"); var two=Guid.NewGuid().ToString("D"); var first=Snapshot(); var second=Snapshot("generate-project-config");
        queue.Enqueue(web,one,binding,first); queue.Enqueue(web,two,binding,second); Assert.Equal(2,queue.Approvals(agent,new(binding,first.MetadataSha256)).Length);
        var request=new AssistantAuthorizeRequest(binding,Guid.NewGuid().ToString("D"),first.MetadataSha256,[one,two],["sync-runtime","generate-project-config"],new string('b',64));
        Assert.Throws<UnauthorizedAccessException>(()=>queue.Authorize(agent,request with { Actions=["sync-runtime","generate-project-config","generate-all-page"] },first.MetadataSha256));
        Assert.Throws<InvalidOperationException>(()=>queue.Authorize(agent,request,new string('c',64)));
        var ticket=queue.Authorize(agent,request,first.MetadataSha256); Assert.Equal(ticket.TicketSha256,Queue().Authorize(agent,request,first.MetadataSha256).TicketSha256);
        Assert.Null(Queue().Claim(agent,binding)); var status=Queue().Get(web,one); Assert.False(status.Applied); Assert.Equal("unknown",status.Outcome); Assert.Equal("awaiting_application",status.Status);
        var check=new AssistantTicketRequest(binding,ticket.GroupId,ticket.TicketSha256,ticket.PlanSha256); Assert.Equal(ticket.TicketSha256,Queue().VerifyTicket(agent,check,first.MetadataSha256).TicketSha256);
        Assert.Throws<UnauthorizedAccessException>(()=>Queue().VerifyTicket(agent with { GrantId=12 },check,first.MetadataSha256));
        Assert.Throws<InvalidOperationException>(()=>Queue().VerifyTicket(agent,check,new string('c',64)));
        var applied=new AssistantApplicationReceipt(binding,ticket.GroupId,ticket.TicketSha256,ticket.PlanSha256,"applied",3,0,10);
        Assert.Equal(applied,Queue().ReportApplication(agent,applied)); Assert.Equal(applied,Queue().ReportApplication(agent,applied));
        Assert.True(Queue().Get(web,one).Applied); Assert.True(Queue().Get(web,two).Applied); Assert.Equal("applied",Queue().Get(web,two).Outcome);
        Assert.Throws<InvalidOperationException>(()=>Queue().ReportApplication(agent,applied with { Status="manual-recovery",WrittenFiles=0,PreservedFiles=0,ErrorCode="application_unknown" }));
    }
    /// <summary>过期ticket不能写；未知应用组不重新派发，也不伪造未执行证明。</summary>
    [Fact]
    public void Expired_ticket_is_not_reissued_and_keeps_unknown_application_state()
    {
        var queue=Queue(); queue.Bind(agent,new(binding,"Example.Assistant",new string('a',64),"apply",["sync-runtime"])); var id=Guid.NewGuid().ToString("D"); var snapshot=Snapshot(); queue.Enqueue(web,id,binding,snapshot);
        var request=new AssistantAuthorizeRequest(binding,Guid.NewGuid().ToString("D"),snapshot.MetadataSha256,[id],["sync-runtime"],new string('b',64)); var ticket=queue.Authorize(agent,request,snapshot.MetadataSha256); clock.Advance(61);
        Assert.Throws<InvalidOperationException>(()=>Queue().VerifyTicket(agent,new(binding,ticket.GroupId,ticket.TicketSha256,ticket.PlanSha256),snapshot.MetadataSha256));
        Assert.Throws<InvalidOperationException>(()=>Queue().Authorize(agent,request,snapshot.MetadataSha256)); Assert.Null(Queue().Claim(agent,binding)); Assert.Equal("unknown",Queue().Get(web,id).Outcome);
    }
    /// <summary>跨快照或他人确认UUID不能参与同一组，不能把未点击动作追加为all。</summary>
    [Fact]
    public void Mixed_snapshot_or_account_intent_cannot_form_application_group()
    {
        var queue=Queue(); queue.Bind(agent,new(binding,"Example.Assistant",new string('a',64),"apply",["sync-runtime","generate-project-config"])); var one=Guid.NewGuid().ToString("D"); var two=Guid.NewGuid().ToString("D"); var snapshot=Snapshot(); var other=Snapshot("generate-project-config"); other.Metadata.YzProjectName="另一快照"; other=LocalGenerationUpdater.CreateRequest(other.Metadata,other.Action);
        queue.Enqueue(web,one,binding,snapshot); queue.Enqueue(web,two,binding,other);
        Assert.Throws<InvalidOperationException>(()=>queue.Authorize(agent,new(binding,Guid.NewGuid().ToString("D"),snapshot.MetadataSha256,[one,two],["sync-runtime","generate-project-config"],new string('b',64)),snapshot.MetadataSha256));
        Assert.Empty(Directory.GetFiles(root,"group-*.json"));
    }

    /// <summary>阶段一旧preview记录只读兼容，不阻断新profile绑定；不写旧文件、不静默增加apply策略。</summary>
    [Fact]
    public void Legacy_preview_binding_remains_readonly_without_blocking_new_profile()
    {
        var queue=Queue(); Bind(queue); var id=Guid.NewGuid().ToString("D"); queue.Enqueue(web,id,binding,Snapshot()); var path=Path.Combine(root,"binding-"+binding+".json");
        var node=JsonNode.Parse(File.ReadAllText(path))!.AsObject(); node.Remove("mode"); node.Remove("allowedActions"); node["integritySha256"]="";
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true,NewLine="\n"}; var text=node.ToJsonString(options)+"\n"; node["integritySha256"]=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))); File.WriteAllText(path,node.ToJsonString(options)+"\n"); var bytes=File.ReadAllBytes(path);
        Assert.Equal("preview",Queue().Bindings(web).Single().Mode); Assert.Empty(Queue().Bindings(web).Single().AllowedActions); Assert.NotNull(Queue().Claim(agent,binding));
        Queue().Bind(agent,new(Guid.NewGuid().ToString("D"),"Example.Assistant",new string('c',64),"apply",["sync-runtime"])); Assert.Equal(2,Queue().Bindings(web).Length); Assert.Equal(bytes,File.ReadAllBytes(path));
    }

    public void Dispose() { if (Directory.Exists(root)) { Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase); Directory.Delete(root, true); } }
    private sealed class Clock : TimeProvider { private DateTimeOffset now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => now; public void Advance(int seconds) => now = now.AddSeconds(seconds); }
}
