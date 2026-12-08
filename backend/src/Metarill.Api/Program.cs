using Metarill.Api.Controllers;
using Metarill.Api.Infrastructure;
using Metarill.Runtime.Mcp;
using System.Text.Json;
using ModelContextProtocol.AspNetCore;
using Metarill.Api.Mcp;
using Metarill.Api.GenerationAssistant;
using Metarill.Api.Monitoring;
using Metarill.Core.Contracts;
using Metarill.Core.Exports;
using Metarill.Runtime.Exports;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Data.Schema;
using Metarill.Generation;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Compatibility;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Menus;
using Metarill.Runtime.Monitoring;
using Metarill.Runtime.Files;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

var initialize=args.Contains("--initialize");
var repairSeed=args.Contains("--synchronize-development-seed");
var builder=WebApplication.CreateBuilder(args.Where(a=>a!="--initialize"&&a!="--synchronize-development-seed").ToArray());
var root=FindRoot(builder.Environment.ContentRootPath);
var settings=Environment.GetEnvironmentVariable("METARILL_SETTINGS")??Path.Combine(root,".local","development.settings.json");
builder.Configuration.AddJsonFile(settings,optional:true,reloadOnChange:false).AddEnvironmentVariables();
// 保留旧 MCP query 令牌兼容时，禁止 ASP.NET 请求起止日志打印查询串。
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
if(string.IsNullOrEmpty(builder.Configuration["urls"]))builder.WebHost.UseUrls("http://127.0.0.1:8088");
var registry=new MetadataRegistry(Path.Combine(root,"backend","metadata","platform.json"),Path.Combine(root,"backend","metadata","demo.json"),
    typeof(Metarill.Platform.Generated.GeneratedRegistration).Assembly);
var platformOptions=builder.Configuration.GetSection("Metarill:Database").Get<DatabaseOptions>()??throw new InvalidOperationException("请配置 Metarill:Database。");
var businessOptions=builder.Configuration.GetSection("Metarill:BusinessDatabase").Get<DatabaseOptions>()??throw new InvalidOperationException("请配置 Metarill:BusinessDatabase。");
// 基础模型在宿主启动时固定，预览/显式初始化/账号目标仓储共用同一份来源，普通启动不执行DDL。
var filesMetadata=MetadataRegistry.Load(Path.Combine(root,"backend","metadata","files.json"));
var securityMetadata=MetadataRegistry.Load(Path.Combine(root,"backend","metadata","security.json"));
builder.Services.AddSingleton(new ProjectPhysicalModels(filesMetadata,securityMetadata,registry));
builder.Services.AddSingleton(registry);
builder.Services.AddSingleton<ISecurityResourceRegistry>(sp=>sp.GetRequiredService<MetadataRegistry>());
builder.Services.AddSingleton<IAgentHostResources>(sp=>sp.GetRequiredService<MetadataRegistry>());
builder.Services.AddSingleton<ISecuritySessionPolicy,PlatformSecuritySessionPolicy>();
builder.Services.AddSingleton(_=>new TargetDatabaseSessions(platformOptions,businessOptions,registry,builder.Configuration.GetSection("Metarill:ProjectDatabases").Get<Dictionary<string,DatabaseOptions>>()));
builder.Services.AddSingleton<DatabaseSession>(sp=>sp.GetRequiredService<TargetDatabaseSessions>().Platform);
// 认证仓储共用已核平台物理图，新增日志表不进入页面目录，也不放宽通用合成边界。
builder.Services.AddSingleton(sp=>new SqlRowStore(sp.GetRequiredService<DatabaseSession>(),sp.GetRequiredService<ProjectPhysicalModels>().Compose(registry.Platform)));
builder.Services.AddSingleton(sp=>new ProjectFileRuntimes(sp.GetRequiredService<TargetDatabaseSessions>(),registry,
    filesMetadata,sp.GetRequiredService<FileLibraryOptions>()));
builder.Services.AddSingleton<MetadataRepository>();
builder.Services.AddSingleton<DevelopmentSeedSynchronizer>();
builder.Services.AddSingleton<IIdGenerator>(new SnowflakeIdGenerator(builder.Configuration.GetValue("Metarill:WorkerId",1)));
builder.Services.AddSingleton<ISchemaChangeJournal>(new FileSchemaChangeJournal(Path.Combine(root,".local","schema-history.jsonl")));
builder.Services.AddSingleton<SchemaService>();
builder.Services.AddSingleton<ProjectSchemaService>();
builder.Services.AddSingleton<BootstrapService>();
// Redis DB0按固定平台项目和部署库隔离；缺配置明确拒绝登录，不降级为进程内计数。
builder.Services.AddSingleton<ILoginAttemptStore>(_=>new RedisLoginAttemptStore(builder.Configuration.GetSection("Metarill:Authentication:LoginFailures").Get<LoginFailureRedisOptions>()??new(),"platform:"+registry.Platform.YzProjectId+":"+platformOptions.ExpectedDatabase));
builder.Services.AddRuntimeHealth();
// 仅显式接管 YZP 库时校验旧摘要，新安装默认只使用 PBKDF2。
builder.Services.AddSingleton(new LegacyYzpPasswordOptions(builder.Configuration.GetValue<bool>("Metarill:Authentication:AllowLegacyYzpPasswords")));
builder.Services.AddSingleton<AuthenticationService>();
// 平台与完整包共用原Cap验证器；密钥只留在服务端，不随重定向或Cookie转发。
builder.Services.AddSingleton(builder.Configuration.GetSection("Metarill:Authentication:Cap").Get<LoginCapOptions>()??new LoginCapOptions());
builder.Services.AddHttpClient<LoginCapVerifier>(client=>client.Timeout=TimeSpan.FromSeconds(10)).ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false});
builder.Services.AddSingleton<CSharpGenerator>();
builder.Services.AddSingleton<ApplicationPackager>();
builder.Services.AddSingleton(new GenerationAssistantOptions(Path.Combine(root, ".local", "generation-assistant")));
builder.Services.AddSingleton<GenerationAssistantQueue>();
builder.Services.AddSingleton<GenerationAssistantProjectRequests>();
builder.Services.AddSingleton<GenerationAssistantDeviceScopeReader>();
builder.Services.AddSingleton<GenerationAssistantBatchEnqueuer>();
// 单独配置启用开关时仍沿用平台原网页授权地址。
var agentOAuthOptions = new AgentOAuthOptions { VerificationUri = "http://127.0.0.1:5188/#/pages/custom/agent_authorize" };
builder.Configuration.GetSection("Metarill:Agent").Bind(agentOAuthOptions);
builder.Services.AddSingleton(agentOAuthOptions);
builder.Services.AddSingleton<AgentOAuthService>();
builder.Services.AddSingleton<AgentAuthenticationService>();
builder.Services.AddSingleton<AgentPublicRateLimiter>();
builder.Services.AddSingleton<GeneratedCapabilityIndex>();
builder.Services.AddScoped<AgentCapabilityCatalog>();
builder.Services.AddScoped<OriginalBusinessButtonExecutor>();
builder.Services.AddSingleton(_ => new ProjectMonitorProbe(
    builder.Configuration.GetSection("Metarill:ProjectMonitoring:AllowedInternalOrigins").Get<string[]>() ?? []));
builder.Services.AddSingleton(builder.Configuration.GetSection("Metarill:ProjectMonitoring:DingTalk").Get<DingTalkWorkOptions>() ?? new());
// 原通知接口将访问令牌放在查询中，固定 HTTPS 目标的专用客户端关闭重定向、Cookie 及 URL 日志。
builder.Services.AddSingleton(provider => new DingTalkWorkClient(new HttpClient(new SocketsHttpHandler
{
    AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
}) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 65536 },
    provider.GetRequiredService<DingTalkWorkOptions>(), TimeProvider.System));
builder.Services.AddSingleton<ProjectMonitorNotifications>();
builder.Services.AddSingleton<ProjectMonitorChecks>();
builder.Services.AddScoped<IOriginalBusinessButtonHandler, ProjectMonitorButton>();
// 接管旧库时由运行配置开启定时探测，开发启动仍可单独验证原立即检测入口。
if (builder.Configuration.GetValue<bool>("Metarill:ProjectMonitoring:SchedulerEnabled"))
    builder.Services.AddHostedService<ProjectMonitorScheduler>();
// 发布来源项目决定协调库，不使用客户端工作区或记录ID划分同一个按钮锁。
builder.Services.AddScoped<PlatformBusinessButtonExecutionGuard>(provider=>new(
    provider.GetRequiredService<SqlRowStore>(),provider.GetRequiredService<ISecurityResourceRegistry>(),
    provider.GetRequiredService<ISecurityIdentityAccessor>(),provider.GetRequiredService<SecurityRealmMutationGuard>(),
    provider.GetRequiredService<TargetDatabaseSessions>().Resolve,
    ()=>provider.GetRequiredService<ILogger<PlatformBusinessButtonExecutionGuard>>().LogWarning("按钮执行租约连接清理状态不确定，请核查协调服务。"),
    ()=>provider.GetRequiredService<ILogger<PlatformBusinessButtonExecutionGuard>>().LogWarning("业务按钮已返回，平台授权锁清理异常，请核查连接状态。")));
builder.Services.AddScoped<IBusinessButtonExecutionGuard>(provider=>provider.GetRequiredService<PlatformBusinessButtonExecutionGuard>());
builder.Services.AddSingleton(new AgentTaskOptions());
builder.Services.AddSingleton<AgentTaskStore>();
builder.Services.AddScoped<CompatibilityButtonBusiness>();
builder.Services.AddScoped<LegacyDeviceTokenService>();
builder.Services.AddSingleton<LegacyDeviceCredentialCache>();
builder.Services.AddScoped<LegacyDeviceMcpAuthenticator>();
builder.Services.AddScoped<ConfigurationActionsBusiness>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddMcpServer().WithHttpTransport(options=>options.SessionMode=HttpServerSessionMode.Stateless)
    .WithTools<PlatformTools>().WithTools<MetadataWorkbenchMcpTools>().WithTools<ConfigurationMetadataMcpTools>();
// 业务分派只绑定本宿主实际编译的两个发布目录，不从MCP参数读取程序集或类型。
builder.Services.AddSingleton(new PublishedPageInvoker([new(registry.Platform,"Metarill.Platform",typeof(Program).Assembly),new(registry.Demo,"Metarill.Demo",typeof(Program).Assembly)]));
builder.Services.AddScoped<HttpRuntimeAuthorization>();
builder.Services.AddScoped<IRuntimeAuthorization>(sp=>sp.GetRequiredService<HttpRuntimeAuthorization>());
builder.Services.AddScoped<MenuWorkbenchBusiness>();
// 维护始终使用宿主平台目录与平台连接，选中业务项目不改变原sys入口的目标。
builder.Services.AddScoped<Metarill.Runtime.Maintenance.SystemMaintenanceBusiness>(provider=>new(provider.GetRequiredService<TargetDatabaseSessions>().Platform,Metarill.Platform.Generated.GeneratedRelationMaintenance.Catalog,provider.GetRequiredService<HttpRuntimeAuthorization>()));
builder.Services.AddSingleton(builder.Configuration.GetSection("Metarill:ProjectConfigurationReload").Get<ProjectConfigurationReloadOptions>()??new());
builder.Services.AddSingleton(PlatformProjectConfigurationReload.Create);
builder.Services.AddHostedService(provider=>provider.GetRequiredService<ProjectConfigurationReload>());
builder.Services.AddScoped<RolePermissionBusiness>();
builder.Services.AddRealmWriteCoordination();
builder.Services.AddSingleton<AccountAppearanceBusiness>();
builder.Services.AddSingleton(provider=>new ProjectAdminInitializationTargets(provider.GetRequiredService<TargetDatabaseSessions>(),
    securityMetadata,registry.Platform.YzProjectId));
builder.Services.AddSingleton<IAdminInitializationAgentPolicy,AgentAdminInitializationPolicy>();
builder.Services.AddScoped<IAdminAccountInitializer>(provider=>new PlatformAdminAccountInitializationBusiness(provider.GetRequiredService<SqlRowStore>(),
    provider.GetRequiredService<SecurityRealmMutationGuard>(),provider.GetRequiredService<ProjectAdminInitializationTargets>().Resolve,
    provider.GetRequiredService<IIdGenerator>(),provider.GetRequiredService<IBusinessButtonExecutionGuard>(),provider.GetRequiredService<IAdminInitializationAgentPolicy>(),
    ()=>provider.GetRequiredService<ILogger<PlatformAdminAccountInitializationBusiness>>().LogWarning("目标账号初始化已提交，平台授权锁清理异常，请核查连接状态。")));

builder.Services.AddScoped<ConfigurationCandidatesBusiness>();
builder.Services.AddScoped<ConfigurationMetadataReader>();
builder.Services.AddScoped<ProjectSchemaInspectionBusiness>();
builder.Services.AddSingleton<SchemaMetadataImportPlans>();
builder.Services.AddScoped<SchemaMetadataImportBusiness>();
builder.Services.AddScoped<IRecordMutationObserver,ConfigurationMutationObserver>();
builder.Services.AddScoped<ConfigurationMutationObserver>();
builder.Services.AddScoped<MetadataWorkbenchBusiness>();
builder.Services.AddScoped<McpColumnMutationBusiness>();
builder.Services.AddScoped<McpPageConfigurationBusiness>();
builder.Services.AddScoped<McpPageColumnConfigurationBusiness>();
builder.Services.AddScoped<McpCustomPageConfigurationBusiness>();
builder.Services.AddScoped<McpChildRelationBusiness>();
builder.Services.AddScoped<McpButtonConfigurationBusiness>();
builder.Services.AddScoped<IndexWorkbenchBusiness>();
// 文件根和凭据只绑定宿主私有配置。默认目录仍相对平台根目录。
var fileOptions=builder.Configuration.GetSection("Metarill:Files").Get<FileLibraryOptions>()??new();
fileOptions=fileOptions with {RootDirectory=Path.GetFullPath(fileOptions.RootDirectory,root)};
builder.Services.AddSingleton(fileOptions);
builder.Services.AddSingleton<FileObjectStorage>();
builder.Services.AddScoped<IFileLibraryResolver,ProjectFileLibraryResolver>();
builder.Services.AddSingleton(new ExportOptions{RootDirectory=Path.Combine(root,".local","exports")});
builder.Services.AddSingleton<ExcelPageExportService>();
builder.Services.AddSingleton<IPageExportService>(sp=>sp.GetRequiredService<ExcelPageExportService>());
builder.Services.AddHostedService<ExportCleanupWorker>();
builder.Services.AddScoped<IRecordMutationObserver,ProjectFileReferenceMutationObserver>();
builder.Services.AddScoped<Metarill.Runtime.Finance.PlatformContractSettlement>();
builder.Services.AddScoped<Metarill.Runtime.Finance.ProjectPendingReceivableBusiness>();
builder.Services.AddScoped<Metarill.Runtime.Finance.BankStatementImport>();
builder.Services.AddScoped<IRecordMutationGuard>(sp=>sp.GetRequiredService<Metarill.Runtime.Finance.PlatformContractSettlement>());
builder.Services.AddScoped<IRecordMutationObserver>(sp=>sp.GetRequiredService<Metarill.Runtime.Finance.PlatformContractSettlement>());
Metarill.Platform.Generated.GeneratedRegistration.AddGeneratedServices(builder.Services);
Metarill.Demo.Generated.GeneratedRegistration.AddGeneratedServices(builder.Services,sp=>sp.GetRequiredService<TargetDatabaseSessions>().Business);
builder.Services.AddControllers().AddApplicationPart(typeof(Metarill.Api.Controllers.FileLibraryController).Assembly)
.AddApplicationPart(typeof(Metarill.Api.AgentControllers.AgentOAuthController).Assembly).AddJsonOptions(options=>JsonDefaults.CopyTo(options.JsonSerializerOptions));
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(options=>options.InvalidModelStateResponseFactory=_=>new Microsoft.AspNetCore.Mvc.OkObjectResult(R<object>.Error("请求字段类型、字段名或必填项不正确。")));
builder.Services.ConfigureHttpJsonOptions(options=>JsonDefaults.CopyTo(options.SerializerOptions));
builder.Services.AddCors(options=>options.AddDefaultPolicy(policy=>policy.SetIsOriginAllowed(origin=>Uri.TryCreate(origin,UriKind.Absolute,out var uri)&&uri.IsLoopback).AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddRateLimiter(options=>options.AddPolicy("login",context=>RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString()??"local",_=>new FixedWindowRateLimiterOptions{PermitLimit=10,Window=TimeSpan.FromMinutes(1),QueueLimit=0})));
var app=builder.Build();
// 启动阶段只校验订阅声明，实际业务订阅留在请求事务内解析。
app.Services.GetRequiredService<RecordChangeRegistry>();
if(repairSeed)
{
    var backup=await app.Services.GetRequiredService<DevelopmentSeedSynchronizer>().SynchronizeAsync(Path.Combine(root,".local","seed-backups"));
    Console.WriteLine("开发内置元数据已校正，备份："+backup);return;
}
if(initialize)
{
    await app.Services.GetRequiredService<BootstrapService>().InitializeAsync(builder.Configuration["Metarill:Bootstrap:Username"]??"",builder.Configuration["Metarill:Bootstrap:Password"]??"",businessOptions);
    Console.WriteLine("平台与独立业务库初始化完成；重复执行不会重置管理员密码。");return;
}
app.UseTrustedClientIp();
app.UseRouting();app.UseCors();app.UseRateLimiter();
app.Use(async(context,next)=>
{
    try
    {
        await next(context);
    }
    catch(SchemaApplyException exception)
    {
        if(context.Response.HasStarted)throw;
        context.Response.StatusCode=200;var response=R<object>.Error(exception.Message);response.Map["result"]=exception.Result;
        await context.Response.WriteAsJsonAsync(response,context.RequestAborted);
    }
    catch(UnauthorizedAccessException exception)
    {
        if(context.Response.HasStarted)throw;
        context.Response.StatusCode=context.Request.Headers.Authorization.ToString().StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase)||context.Request.Path.StartsWithSegments("/api/mcp")?401:200;
        await context.Response.WriteAsJsonAsync(R<object>.Error(exception.Message=="登录超时"?"登录超时":"无权执行此操作。"),context.RequestAborted);
    }
    catch(PageImportException exception)
    {
        if(context.Response.HasStarted)throw;
        // 仅固定导入输入分类可展示；内部执行失败保留异常链及追踪标识，不输出原异常正文。
        var message=exception.Message;
        if(!exception.IsInputError)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Metarill.Api").LogError(exception,"导入执行失败，追踪标识 {TraceId}",context.TraceIdentifier);
            message="操作失败，请查看服务端日志。";
        }
        context.Response.StatusCode=200;await context.Response.WriteAsJsonAsync(R<object>.Error(message),context.RequestAborted);
    }
    catch (GenerationSubmissionRejectedException exception)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 200;
        await context.Response.WriteAsJsonAsync(exception.ToResponse(), context.RequestAborted);
    }
    catch(Exception exception)when(exception is InvalidOperationException or ArgumentException or NotSupportedException or JsonException)
    {
        if(context.Response.HasStarted)throw;
        context.Response.StatusCode=200;await context.Response.WriteAsJsonAsync(R<object>.Error(exception.Message),context.RequestAborted);
    }
    catch(Exception exception)when(exception is not OperationCanceledException)
    {
        if(context.Response.HasStarted)throw;
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Metarill.Api").LogError(exception,"操作失败，追踪标识 {TraceId}",context.TraceIdentifier);
        var message = exception switch
        {
            DetailLayoutStorageException layout => layout.Message,
            ClearPageControlDetailStorageException clear => clear.Message,
            ConfigurationButtonStorageException button => button.Message,
            _ => "操作失败，请查看服务端日志。"
        };
        context.Response.StatusCode=200;await context.Response.WriteAsJsonAsync(R<object>.Error(message),context.RequestAborted);
    }
});
app.UseFrontendRuntimeConfiguration(() => builder.Configuration.GetValue("Metarill:Agent:Enabled", true));
app.UseMiddleware<LegacyDeviceMcpMiddleware>();
app.UseWhen(context => context.Items[typeof(AgentRequestIdentity)] is not AgentRequestIdentity { Kind: "legacy-device" },
    pipeline => pipeline.UseMiddleware<AgentAuthenticationMiddleware>());
app.UseMiddleware<AgentTaskMiddleware>();
app.Use(async(context,next)=>
{
    if(context.Request.Path.StartsWithSegments("/api/mcp"))context.RequestServices.GetRequiredService<HttpRuntimeAuthorization>().RequireActor();
    await next(context);
});
app.MapRuntimeHealth(builder.Configuration.GetSection("Metarill:ProjectMonitoring").Get<RuntimeHealthOptions>() ?? new(),
    fileOptions.RootDirectory, retainPublicCapabilities: true);
app.MapAccountAppearance(builder.Configuration.GetValue<bool>("Metarill:Appearance:Enabled"));
app.MapControllers();
app.MapMcp("/api/mcp");
await app.RunAsync();

static string FindRoot(string start)
{
    for(var current=new DirectoryInfo(start);current is not null;current=current.Parent)
        if(File.Exists(Path.Combine(current.FullName,"global.json")))return current.FullName;
    throw new InvalidOperationException("无法定位 Metarill 根目录。");
}
public partial class Program;
