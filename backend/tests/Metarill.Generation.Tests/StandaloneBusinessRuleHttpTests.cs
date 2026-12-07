using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>执行真实完整包及仅后端包的异常边界，探针不请求数据库。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class StandaloneBusinessRuleHttpTests
{
    /// <summary>业务提示保持原HTTP200/R500；参数、权限及未知内部异常维持当前状态与脱敏。</summary>
    [Theory]
    [InlineData(ApplicationPackageMode.FullApplication)]
    [InlineData(ApplicationPackageMode.BackendOnly)]
    public async Task Actual_hosts_preserve_explicit_business_failure_without_exposing_internal_errors(ApplicationPackageMode mode)
    {
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-business-rule-http");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var package=Path.Combine(directory,"app");FreshHost? host=null;try
        {
            new ApplicationPackager().Create(GlobalCachedSourceGenerationTests.Catalog(),package,"Example.BusinessRuleHttp",NonRedundantApplicationFixture.Root(),mode);
            await File.WriteAllTextAsync(Path.Combine(package,"backend/Application.Host/BusinessRuleProbeController.cs"),"""
using System.Security;
using Metarill.Core.Contracts;
using Metarill.Runtime.Files;
using Microsoft.AspNetCore.Mvc;
namespace Example.BusinessRuleHttp;
// 仅用于该测试包，实际宿主中间件负责转换异常和校验开发会话。
[ApiController,Route("contract-probe"),Route("api/contract-probe")]
public sealed class BusinessRuleProbeController:ControllerBase
{
    [HttpGet("{kind}")]
    public R<string> Get(string kind)=>kind switch
    {
        "business"=>throw new BusinessRuleException("合同金额不能小于零"),
        "argument"=>throw new ArgumentException("参数正文标记不得回显"),
        "required"=>throw BusinessRuleException.RequiredField("合同名称"),
        "upload-name"=>R<string>.Success(FileValidation.RequireName(null)),
        "upload-expired"=>UploadDeadline(DateTimeOffset.UnixEpoch.UtcDateTime),
        "upload-deadline-invalid"=>UploadDeadline("损坏期限标记不得回显"),
        "import-required"=>throw PageImportException.Input(PageImportError.Required,2,"合同名称"),
        "import-input"=>throw PageImportException.Input(PageImportError.Number,2,"数量"),
        "import-execution"=>throw PageImportException.Execution(2,new InvalidOperationException("导入内部错误不得回显")),
        "database"=>throw new InvalidOperationException("SQL连接正文标记不得回显"),
        "unauthorized"=>throw new UnauthorizedAccessException("身份正文标记不得回显"),
        "file-forbidden"=>throw new AuthenticatedFileReadDeniedException("文件内部路径标记不得回显"),
        "forbidden"=>throw new SecurityException("权限正文标记不得回显"),
        "unsupported"=>throw new NotSupportedException("内部路径标记不得回显"),
        _=>R<string>.Error("原控制器业务失败")
    };

    // 非管理路径保留宿主默认的 MVC 自动拒绝。
    [HttpPost("model-state")]
    public object ModelStateProbe([FromBody] Dictionary<string, string> request) =>
        throw new InvalidOperationException("错误请求不应进入探针动作。");

    // 使用真实上传期限判定验证过期与坏数据不会落在同一种业务协议。
    private static R<string> UploadDeadline(object deadline)
    {
        FileUploadLifetime.RequireActive(new Dictionary<string, object?> { [FileUploadLifetime.DeadlineColumn] = deadline },
            DateTimeOffset.UnixEpoch.AddHours(1));
        return R<string>.Success("允许上传");
    }
}
""");
            foreach(var operation in new[]{"restore","build"})
                await NonRedundantApplicationFixture.BuildAsync(package,operation);
            var backendOnly=mode==ApplicationPackageMode.BackendOnly;
            var hostDirectory=Path.Combine(package,"backend/Application.Host");
            var start=NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??"dotnet",hostDirectory);
            start.ArgumentList.Add(Path.Combine(hostDirectory,"bin/Debug/net10.0/Application.Host.dll"));
            start.Environment["ASPNETCORE_ENVIRONMENT"]=backendOnly?"Development":"Production";
            start.Environment["DOTNET_ENVIRONMENT"]=start.Environment["ASPNETCORE_ENVIRONMENT"];
            start.Environment["Authentication__Mode"]="Web";
            start.Environment["Authentication__DevelopmentBootstrap__Enabled"]=backendOnly?"true":"false";
            start.Environment.Remove("ProjectMonitoring__HealthToken");
            start.Environment.Remove("METARILL_TEST_PROCESS_EVIDENCE_DIRECTORY");
            const string username="contract-test";
            var password=Guid.NewGuid().ToString("N");
            if(backendOnly)
            {
                start.Environment["Authentication__DevelopmentBootstrap__Username"]=username;
                start.Environment["Authentication__DevelopmentBootstrap__Password"]=password;
                // 文件服务构造时校验数据库配置，空列表用例不会向回环占位地址连接。
                start.Environment["Database__ExpectedDatabase"]="contract_probe";
                start.Environment["Database__ConnectionString"]="Server=127.0.0.1;Port=1;Database=contract_probe;User ID=contract_probe;Connection Timeout=1";
            }
            host=await FreshHost.StartAsync(start,"/health");
            if (!backendOnly)
            {
                using var health = await host.Client.GetAsync("/api/runtime/health/check");
                Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
            }
            var route=backendOnly?"/api/contract-probe/":"/contract-probe/";
            var unauthenticated=backendOnly?"请先登录；开发认证仅在 Development 且显式配置后可用。":"请先登录，或确认应用认证配置。";
            const string resolveRoute="/api/admin/sys/file-library/resolve";
            using(var deniedResolve=await host.Client.PostAsJsonAsync(resolveRoute,new{fileIds=Array.Empty<string>()}))
                Assert.Equal(HttpStatusCode.Unauthorized,deniedResolve.StatusCode);
            if(backendOnly)
            {
                // 走原开发登录端点建立会话，再从同一个 API 入口检查业务失败和其它异常。
                using var denied=await host.Client.GetAsync(route+"business");
                Assert.Equal(HttpStatusCode.Unauthorized,denied.StatusCode);
                using var deniedWrite = await host.Client.PostAsJsonAsync("/api/admin/auto/sample_customer/81001/update", new { });
                Assert.Equal(HttpStatusCode.Unauthorized, deniedWrite.StatusCode);
                using var malformedBeforeLogin = new StringContent("{", Encoding.UTF8, "application/json");
                using var deniedBinding = await host.Client.PostAsync("/api/admin/auto/sample_customer/81001/update", malformedBeforeLogin);
                Assert.Equal(HttpStatusCode.Unauthorized, deniedBinding.StatusCode);
                using var login=await host.Client.PostAsJsonAsync("/api/admin/sys/yz_manager/login",new{username,password});
                Assert.Equal(HttpStatusCode.OK,login.StatusCode);
                using var loginJson=JsonDocument.Parse(await login.Content.ReadAsStringAsync());
                Assert.Equal(200,loginJson.RootElement.GetProperty("code").GetInt32());
                host.Client.DefaultRequestHeaders.Add("loginStateId",loginJson.RootElement.GetProperty("map").GetProperty("loginStateId").GetString()!);

                // 原解析入口接受三种空列表形态，仍从真实开发会话获取项目信息。
                foreach(var body in new[]{"{}", """{"fileIds":null}""", """{"fileIds":[]}"""})
                {
                    using var content=new StringContent(body,Encoding.UTF8,"application/json");
                    using var resolved=await host.Client.PostAsync(resolveRoute,content);
                    Assert.Equal(HttpStatusCode.OK,resolved.StatusCode);
                    using var json=JsonDocument.Parse(await resolved.Content.ReadAsStringAsync());
                    Assert.Equal(200,json.RootElement.GetProperty("code").GetInt32());
                    Assert.Equal(0,json.RootElement.GetProperty("data").GetArrayLength());
                }

                await RequireLegacyMissingRecordReplyAsync(host.Client);
                await RequireAdminBindingReplyAsync(host.Client);
            }

            using var probeBody = new StringContent("{", Encoding.UTF8, "application/json");
            using var nonAdminBinding = await host.Client.PostAsync(route + "model-state", probeBody);
            Assert.Equal(HttpStatusCode.BadRequest, nonAdminBinding.StatusCode);
            Assert.Equal("application/problem+json", nonAdminBinding.Content.Headers.ContentType?.MediaType);

            const string internalError="操作失败，请由应用管理员核查服务端状态。";
            foreach(var (kind,status,code,message) in new[]
            {
                ("business",200,500,"合同金额不能小于零"),
                ("argument",400,400,"请求参数不符合页面定义。"),
                ("required",200,500,"合同名称不能为空。"),
                ("upload-name",200,500,"文件信息不能为空"),
                ("upload-expired",200,500,"上传计划已过期。"),
                ("upload-deadline-invalid",500,500,internalError),
                ("import-required",400,400,"第2行，列「合同名称」：不能为空。"),
                ("import-input",400,400,"第2行，列「数量」：应填写有效数字。"),
                ("import-execution",500,500,internalError),
                ("database",500,500,internalError),
                ("unauthorized",401,401,unauthenticated),
                ("forbidden",403,403,"没有当前操作权限。"),
                ("file-forbidden",403,403,"没有当前操作权限。"),
                ("unsupported",501,501,"此能力需要宿主实现，目前不可用。"),
                ("direct",200,500,"原控制器业务失败")
            })
            {
                using var response=await host.Client.GetAsync(route+kind);
                Assert.Equal((HttpStatusCode)status,response.StatusCode);
                using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal(code,json.RootElement.GetProperty("code").GetInt32());
                Assert.Equal(message,json.RootElement.GetProperty("msg").GetString());
                Assert.Equal(JsonValueKind.Null,json.RootElement.GetProperty("data").ValueKind);
                Assert.Empty(json.RootElement.GetProperty("map").EnumerateObject());
            }
        }
        finally{if(host is not null)await host.DisposeAsync();if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }

    /// <summary>真实登录后失效的浏览器会话沿用原重登提示，同时保留 HTTP 401。</summary>
    [Theory]
    [InlineData(ApplicationPackageMode.FullApplication)]
    [InlineData(ApplicationPackageMode.BackendOnly)]
    public async Task Generated_hosts_signal_unavailable_original_web_session(ApplicationPackageMode mode)
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-original-web-session");
        var package = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new ApplicationPackager().Create(GlobalCachedSourceGenerationTests.Catalog(), package,
                "Example.OriginalWebSession", NonRedundantApplicationFixture.Root(), mode);
            foreach (var operation in new[] { "restore", "build" })
                await NonRedundantApplicationFixture.BuildAsync(package, operation);

            var hostDirectory = Path.Combine(package, "backend/Application.Host");
            var start = NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", hostDirectory);
            start.ArgumentList.Add(Path.Combine(hostDirectory, "bin/Debug/net10.0/Application.Host.dll"));
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            start.Environment["DOTNET_ENVIRONMENT"] = "Development";
            start.Environment["Authentication__Mode"] = "Development";
            start.Environment["Authentication__DevelopmentBootstrap__Enabled"] = "true";
            const string username = "offline-session-user";
            var password = Guid.NewGuid().ToString("N");
            start.Environment["Authentication__DevelopmentBootstrap__Username"] = username;
            start.Environment["Authentication__DevelopmentBootstrap__Password"] = password;
            await using var host = await FreshHost.StartProbeAsync(start, "/health");

            const string menu = "/api/admin/sys/yz_manager/getMenu";
            var anonymous = await FreshWebHttp.SendAsync(host.Client, HttpMethod.Get, menu, expected: HttpStatusCode.Unauthorized);
            Assert.NotEqual("登录超时", anonymous.GetProperty("msg").GetString());
            var previous = await FreshWebHttp.LoginAsync(host.Client, username, password);
            await FreshWebHttp.SendAsync(host.Client, HttpMethod.Get, menu);
            await FreshWebHttp.SendAsync(host.Client, HttpMethod.Post, "/api/admin/sys/yz_manager/exit_login");

            var revoked = await FreshWebHttp.SendAsync(host.Client, HttpMethod.Get, menu, expected: HttpStatusCode.Unauthorized);
            Assert.Equal("登录超时", revoked.GetProperty("msg").GetString());
            Assert.Equal(JsonValueKind.Null, revoked.GetProperty("data").ValueKind);
            Assert.Empty(revoked.GetProperty("map").EnumerateObject());
            var agent = await FreshWebHttp.SendAsync(host.Client, HttpMethod.Get, "/api/admin/sys/agent/grants",
                expected: HttpStatusCode.Unauthorized);
            Assert.NotEqual("登录超时", agent.GetProperty("msg").GetString());

            host.Client.DefaultRequestHeaders.Remove("loginStateId");
            host.Client.DefaultRequestHeaders.Add("loginStateId", new string('g', 64));
            var malformed = await FreshWebHttp.SendAsync(host.Client, HttpMethod.Get, menu, expected: HttpStatusCode.Unauthorized);
            Assert.NotEqual("登录超时", malformed.GetProperty("msg").GetString());

            host.Client.DefaultRequestHeaders.Remove("loginStateId");
            host.Client.DefaultRequestHeaders.Authorization = new("Bearer", previous);
            // 完整包在开发态由 Agent 开关提前返回 HTTP403/R500，仅后端包沿用原 HTTP401/R401。
            var full = mode == ApplicationPackageMode.FullApplication;
            var bearer = await FreshWebHttp.SendAsync(host.Client, HttpMethod.Get, menu,
                expected: full ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized, expectedCode: full ? 500 : 401);
            if (full) Assert.Equal("当前应用未启用 Agent。", bearer.GetProperty("msg").GetString());
            else Assert.NotEqual("登录超时", bearer.GetProperty("msg").GetString());
            host.Client.DefaultRequestHeaders.Authorization = null;
            await FreshWebHttp.LoginAsync(host.Client, username, password);
            await FreshWebHttp.SendAsync(host.Client, HttpMethod.Get, menu);
        }
        finally { await TestDirectoryCleanup.DeleteAsync(package, boundary); }
    }

    /// <summary>实际生成的管理路由在 MVC 解析和绑定层返回原 R 回执。</summary>
    private static async Task RequireAdminBindingReplyAsync(HttpClient client)
    {
        const string page = "/api/admin/auto/sample_customer/81001/";
        foreach (var (method, route, body) in new[]
        {
            (HttpMethod.Post, page + "update", "{"),
            (HttpMethod.Post, page + "count", """{"pageNo":"私有请求标记"}"""),
            (HttpMethod.Get, page + "detail/invalid-binding-id", (string?)null)
        })
        {
            using var request = new HttpRequestMessage(method, route);
            if (body is not null)
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            using var reply = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(500, reply.RootElement.GetProperty("code").GetInt32());
            Assert.Equal("请求字段类型、字段名或必填项不正确。", reply.RootElement.GetProperty("msg").GetString());
            Assert.Equal(JsonValueKind.Null, reply.RootElement.GetProperty("data").ValueKind);
            Assert.Empty(reply.RootElement.GetProperty("map").EnumerateObject());
            Assert.False(reply.RootElement.TryGetProperty("errors", out _));
            Assert.False(reply.RootElement.TryGetProperty("traceId", out _));
        }
    }

    /// <summary>经真实生成的 HTTP 入口检验业务空 ID、严格类型和重复键，不连接业务数据库。</summary>
    private static async Task RequireLegacyMissingRecordReplyAsync(HttpClient client)
    {
        const string page = "/api/admin/auto/sample_customer/81001/";
        foreach (var (method, route) in new[] { (HttpMethod.Post, page + "update"), (HttpMethod.Delete, page) })
        {
            foreach (var (body, status, code, message) in new[]
            {
                ("{}", HttpStatusCode.OK, 500, "数据不存在或无权限"),
                ("""{"id":null}""", HttpStatusCode.OK, 500, "数据不存在或无权限"),
                ("""{"id":""}""", HttpStatusCode.OK, 500, "数据不存在或无权限"),
                ("""{"id":"  \t"}""", HttpStatusCode.OK, 500, "数据不存在或无权限"),
                ("""{"id":"非法编号"}""", HttpStatusCode.BadRequest, 400, "请求参数不符合页面定义。"),
                ("""{"id":"9223372036854775808"}""", HttpStatusCode.BadRequest, 400, "请求参数不符合页面定义。"),
                ("""{"id":2.5}""", HttpStatusCode.BadRequest, 400, "请求参数不符合页面定义。"),
                ("""{"id":[7]}""", HttpStatusCode.BadRequest, 400, "请求参数不符合页面定义。"),
                ("""{"id":"","id":"7"}""", HttpStatusCode.BadRequest, 400, "请求参数不符合页面定义。")
            })
            {
                using var request = new HttpRequestMessage(method, route)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                using var response = await client.SendAsync(request);
                Assert.Equal(status, response.StatusCode);
                using var reply = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal(code, reply.RootElement.GetProperty("code").GetInt32());
                Assert.Equal(message, reply.RootElement.GetProperty("msg").GetString());
                Assert.Equal(JsonValueKind.Null, reply.RootElement.GetProperty("data").ValueKind);
                Assert.Empty(reply.RootElement.GetProperty("map").EnumerateObject());
            }
        }
    }
}
