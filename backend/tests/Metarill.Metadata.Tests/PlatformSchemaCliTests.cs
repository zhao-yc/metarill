using System.Net;
using System.Text;
using System.Text.Json;
using Metarill.Cli;
using Metarill.Core.Security;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Metarill.Runtime.Metadata;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Metadata.Tests;

/// <summary>通过实际HTTP消息核对CLI会话、项目、只读响应与拒绝边界，不需要数据库。</summary>
public sealed class PlatformSchemaCliTests
{
    private const string Session = "test-session-012345678901234567890123456789";
    /// <summary>统一构造原协议的规范参数，单独测试附加或替换的输入。</summary>
    private static string[] Args(params string[] tail) => new[] { "schema", "inspect", "--server", "https://platform.example/api", "--project-id", "123" }.Concat(tail).ToArray();
    /// <summary>只读成功封套固定项目和执行标记，不包含会话或连接配置。</summary>
    private static string Envelope(string project = "123", bool executable = false) => JsonSerializer.Serialize(new { code = 200, data = new { projectId = project, executable } });

    /// <summary>项目仅进入原sysParams头，受管表仅进入原请求体，凭据不进入URL或JSON输出。</summary>
    [Theory]
    [InlineData("inspect", true)]
    [InlineData("inspect", false)]
    [InlineData("catalog", false)]
    public async Task Commands_use_existing_web_session_and_fixed_readonly_endpoints(string command, bool single)
    {
        var handler = new Handler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://platform.example/api/admin/sys/database/" + command, request.RequestUri!.AbsoluteUri);
            Assert.Equal(Session, Assert.Single(request.Headers.GetValues("loginStateId")));
            Assert.Null(request.Headers.Authorization);
            using var selection = JsonDocument.Parse(Uri.UnescapeDataString(Assert.Single(request.Headers.GetValues("sysParams"))));
            Assert.Equal("123", selection.RootElement.GetProperty("yzProjectId").GetString());
            Assert.Equal(single ? "{\"tableId\":\"456\"}" : "{}", await request.Content!.ReadAsStringAsync());
            return new(HttpStatusCode.OK) { Content = new StringContent(Envelope(), Encoding.UTF8, "application/json") };
        });
        using var client = new HttpClient(handler); using var output = new StringWriter();
        var args = Args(single ? ["--table-id", "456", "--token-env", "PRIVATE_SESSION"] : []); args[1] = command;
        await PlatformSchemaCommand.ExecuteAsync(args, client, variable => { Assert.Equal(single ? "PRIVATE_SESSION" : "METARILL_LOGIN_STATE_ID", variable); return Session; }, output);
        Assert.Equal(1, handler.Count); Assert.DoesNotContain(Session, output.ToString()); Assert.DoesNotContain("code", output.ToString());
    }

    /// <summary>危险地址、直接凭据、未知/重复参数和非法标识必须在任何网络调用前拒绝。</summary>
    [Theory]
    [InlineData("server", "http://platform.example")]
    [InlineData("server", "https://user:password@platform.example")]
    [InlineData("server", "https://platform.example/api?token=secret")]
    [InlineData("server", "https://platform.example/#secret")]
    [InlineData("server", "https://platform.example/custom")]
    [InlineData("server", "file:///api")]
    [InlineData("project-id", "00123")]
    [InlineData("project-id", "0")]
    [InlineData("project-id", "123/other")]
    [InlineData("project-id", "9223372036854775808")]
    [InlineData("token-env", "INVALID-NAME")]
    [InlineData("table-id", "1;DROP TABLE users")]
    [InlineData("token", "secret")]
    [InlineData("sql", "SELECT 1")]
    [InlineData("connection", "secret")]
    public async Task Invalid_options_never_send_credentials(string option, string value)
    {
        var handler = new Handler(_ => throw new InvalidOperationException("不应发出请求")); using var client = new HttpClient(handler);
        var args = Args(); var index = Array.IndexOf(args, "--" + option);
        if (index >= 0) args[index + 1] = value; else args = args.Concat(["--" + option, value]).ToArray();
        await Assert.ThrowsAsync<ArgumentException>(() => PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, TextWriter.Null));
        Assert.Equal(0, handler.Count);
    }

    /// <summary>参数错误或空会话不能靠一次失败请求代替本地校验。</summary>
    [Fact]
    public async Task Duplicate_missing_catalog_table_and_invalid_sessions_are_rejected_locally()
    {
        var handler = new Handler(_ => throw new InvalidOperationException("不应发出请求")); using var client = new HttpClient(handler);
        foreach (var args in new[] { Args("--server", "https://other.example"), Args("--table-id"), Args("--project-id", "123"), new[] { "schema", "catalog", "--server", "http://localhost", "--project-id", "123", "--table-id", "456" }, new[] { "schema", "apply" } })
            await Assert.ThrowsAsync<ArgumentException>(() => PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, TextWriter.Null));
        foreach (var session in new[] { (string?)null, "short", new string('a', 201), new string('a', 32) + "\r\nX-Forged:true", new string('a', 32) + " " })
            await Assert.ThrowsAsync<ArgumentException>(() => PlatformSchemaCommand.ExecuteAsync(Args(), client, _ => session, TextWriter.Null));
        Assert.Equal(0, handler.Count);
    }

    /// <summary>原HTTP200错误、跨项目、可执行计划与重定向都不能输出为成功结果。</summary>
    [Theory]
    [InlineData(200, "{\"code\":500,\"msg\":\"机密错误正文\"}")]
    [InlineData(200, "{\"code\":200,\"data\":{\"projectId\":\"999\",\"executable\":false}}")]
    [InlineData(200, "{\"code\":200,\"data\":{\"projectId\":\"123\",\"executable\":true}}")]
    [InlineData(200, "{\"code\":200,\"data\":null}")]
    [InlineData(302, "机密错误正文")]
    [InlineData(401, "机密错误正文")]
    [InlineData(500, "机密错误正文")]
    public async Task Refused_responses_emit_no_server_content(int status, string body)
    {
        using var client = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) })));
        using var output = new StringWriter();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => PlatformSchemaCommand.ExecuteAsync(Args(), client, _ => Session, output));
        Assert.DoesNotContain("机密", exception.Message); Assert.Equal("", output.ToString());
    }

    /// <summary>即使服务端不提供长度头，流式响应也必须受总字节预算约束。</summary>
    [Fact]
    public async Task Chunked_oversized_response_is_rejected_without_output()
    {
        using var client = new HttpClient(new Handler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent(new byte[8 * 1024 * 1024 + 1]) };
            Assert.Null(response.Content.Headers.ContentLength);
            return Task.FromResult(response);
        }));
        using var output = new StringWriter();
        await Assert.ThrowsAsync<InvalidOperationException>(() => PlatformSchemaCommand.ExecuteAsync(Args(), client, _ => Session, output));
        Assert.Equal("", output.ToString());
    }

    /// <summary>本机开发地址可用HTTP，仍使用固定接口而不传数据库连接信息。</summary>
    [Theory]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://localhost:8080/api/")]
    [InlineData("http://[::1]:8080/api")]
    public async Task Loopback_development_addresses_are_supported(string server)
    {
        using var client = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Envelope()) })));
        var args = Args(); args[3] = server;
        await PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, TextWriter.Null);
    }

    /// <summary>草案命令只提交明确表名列表，且成功响应必须保留不可导入和符号ID标记。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Import_preview_uses_fixed_route_and_rejects_import_authority(bool forged)
    {
        var handler = new Handler(async request =>
        {
            Assert.EndsWith("/api/admin/sys/database/import/preview", request.RequestUri!.AbsoluteUri);
            Assert.Equal("{\"tableNames\":[\"first_table\",\"second_table\"]}", await request.Content!.ReadAsStringAsync());
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { code = 200, data = new { projectId = "123", executable = false, canImport = forged, draft = new { usesDraftIdentifiers = true } } })) };
        });
        using var client = new HttpClient(handler); using var output = new StringWriter(); var args = Args("--tables", "first_table,second_table"); args[1] = "import-preview";
        if (forged) { await Assert.ThrowsAsync<InvalidOperationException>(() => PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, output)); Assert.Equal("", output.ToString()); }
        else await PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, output);
        Assert.Equal(1, handler.Count);
    }

    /// <summary>草案参数不能与旧受管表选择互换，SQL/跨库名称及重复表名先于请求拒绝。</summary>
    [Theory]
    [InlineData("first,first")]
    [InlineData("first,FIRST")]
    [InlineData("other_database.table")]
    [InlineData("table;DROP TABLE other")]
    [InlineData("first_table\n")]
    [InlineData("")]
    public async Task Invalid_import_preview_selections_are_rejected_locally(string tables)
    {
        var handler = new Handler(_ => throw new InvalidOperationException("不应发请求")); using var client = new HttpClient(handler);
        var args = Args("--tables", tables); args[1] = "import-preview";
        await Assert.ThrowsAsync<ArgumentException>(() => PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, TextWriter.Null)); Assert.Equal(0, handler.Count);
    }

    /// <summary>准备、确认与查询分别使用固定入口；确认只能提交计划和摘要，不能夹带任意模型或SQL。</summary>
    [Theory]
    [InlineData("import-prepare")]
    [InlineData("import-apply")]
    [InlineData("import-status")]
    public async Task Metadata_import_commands_use_explicit_plan_protocol(string command)
    {
        var plan = new string('a', 32); var confirm = new string('b', 64);
        var handler = new Handler(async request =>
        {
            Assert.EndsWith("/api/admin/sys/database/import/" + command[7..], request.RequestUri!.AbsoluteUri);
            var body = await request.Content!.ReadAsStringAsync();
            Assert.Equal(command == "import-prepare" ? "{\"tableNames\":[\"first_table\"]}" : "{\"planId\":\"" + plan + "\",\"confirmSha256\":\"" + confirm + "\"}", body);
            if (command == "import-prepare")
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(
                    new { code = 200, data = PreparedPlan() }, JsonDefaults.Options)) };
            var tables = new[] { new { tableId = "9007199254740993", tableName = "first_table",
                columnIds = new[] { "9007199254740995" }, indexIds = new[] { "9007199254740997" } } };
            var data = new { projectId = "123", executable = false, executesDdl = false, canSaveMetadata = true,
                planId = plan, confirmSha256 = confirm, configurationSaved = true, state = "saved", pagesCreated = 0, tables };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { code = 200, data })) };
        });
        using var client = new HttpClient(handler); var args = Args(command == "import-prepare" ? ["--tables", "first_table"] : ["--plan-id", plan, "--confirm", confirm]); args[1] = command;
        await PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, TextWriter.Null); Assert.Equal(1, handler.Count);
    }

    /// <summary>直接从运行时生成可审核计划，保留符号 ID 和实际物理名称。</summary>
    private static SchemaMetadataImportPlan PreparedPlan(bool caseSensitiveNames = true)
    {
        const string project = "123";
        var target = new DatabaseTargetIdentity("mysql", "source_database", new string('b', 64), caseSensitiveNames);
        var schema = new DatabaseSchema(target.Database,
            [new("first_table", [new("id", "bigint", false, true), new("name", "varchar(64)", true)])]);
        var source = new SchemaImportInspection(new("mysql", schema, MySqlSchemaPlanner.Fingerprint(schema)), [], true, target);
        var model = SchemaImportDraftCompiler.Compile(source, project).LogicalMetadata;
        var identity = new AuthenticatedIdentity(new RuntimeActor(9, "离线审核", true, project, "12"),
            new HashSet<string>(), 20, null);
        return new SchemaMetadataImportPlans().Create(identity, source, new string('a', 64), model);
    }

    /// <summary>缺项、变更模型或和用户选择不一致的审核响应都不能生成可用确认输出。</summary>
    [Theory]
    [InlineData("无逻辑模型")]
    [InlineData("字段定义变更")]
    [InlineData("实际选择不符")]
    [InlineData("区分大小写")]
    [InlineData("无目标")]
    [InlineData("计划号残缺")]
    [InlineData("确认摘要残缺")]
    public async Task Import_prepare_rejects_mismatched_scope_and_missing_audit_model(string changed)
    {
        var plan = PreparedPlan();
        var data = JsonSerializer.SerializeToNode(plan, JsonDefaults.Options)!.AsObject();
        var table = changed == "实际选择不符" ? "other_table" : changed == "区分大小写" ? "FIRST_TABLE" : "first_table";
        switch (changed)
        {
            case "无逻辑模型": data.Remove("logicalMetadata"); break;
            case "字段定义变更": data["logicalMetadata"]!["configColumns"]![1]!["columnLength"] = "32"; break;
            case "无目标": data.Remove("target"); break;
            case "计划号残缺": data["planId"] = "bad"; break;
            case "确认摘要残缺": data["confirmSha256"] = "bad"; break;
        }
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(new { code = 200, data })) }));
        using var client = new HttpClient(handler);
        using var output = new StringWriter();
        var args = Args("--tables", table);
        args[1] = "import-prepare";

        await Assert.ThrowsAsync<InvalidOperationException>(() => PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, output));
        Assert.Empty(output.ToString());
        Assert.Equal(1, handler.Count);
    }

    /// <summary>错误摘要/错误范围在发请求前拒绝，不允许直接提供连接、SQL或待写元数据。</summary>
    [Fact]
    public async Task Metadata_apply_rejects_missing_or_mixed_scope_arguments()
    {
        var handler = new Handler(_ => throw new InvalidOperationException("不应发请求")); using var client = new HttpClient(handler);
        foreach (var tail in new[] { new[] { "--plan-id", new string('a', 32) }, new[] { "--plan-id", "bad", "--confirm", new string('b', 64) }, new[] { "--plan-id", new string('a', 32), "--confirm", new string('b', 64), "--tables", "other_table" } })
        { var args = Args(tail); args[1] = "import-apply"; await Assert.ThrowsAsync<ArgumentException>(() => PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, TextWriter.Null)); }
        Assert.Equal(0, handler.Count);
    }

    /// <summary>跨计划回执或把未知写成未保存必须拒绝，不能给重试提供错误证据。</summary>
    [Theory]
    [InlineData("import-apply", "other-plan", "saved", true)]
    [InlineData("import-status", "other-plan", "unknown", null)]
    [InlineData("import-status", "same-plan", "unknown", false)]
    [InlineData("import-status", "same-plan", "saved", null)]
    public async Task Metadata_receipt_cannot_change_plan_or_claim_unknown_as_not_saved(string command, string planKind, string state, bool? configurationSaved)
    {
        var plan = new string('a', 32); var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(new { code = 200, data = new { projectId = "123", executable = false, executesDdl = false, planId = planKind == "same-plan" ? plan : new string('b', 32), state, configurationSaved } })) }));
        using var client = new HttpClient(handler); using var output = new StringWriter(); var args = Args("--plan-id", plan, "--confirm", new string('b', 64)); args[1] = command;
        await Assert.ThrowsAsync<InvalidOperationException>(() => PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, output)); Assert.Equal("", output.ToString()); Assert.Equal(1, handler.Count);
    }

    /// <summary>已保存状态必须包含可定位的整批表、字段和索引，未确认状态不能附带成功记录。</summary>
    [Theory]
    [InlineData("import-apply", "saved", null, 0)]
    [InlineData("import-apply", "saved", "[]", 0)]
    [InlineData("import-status", "saved", "[]", 0)]
    [InlineData("import-apply", "saved", """[{"tableId":"9007199254740993","tableName":"first_table","columnIds":[],"indexIds":[]}]""", 0)]
    [InlineData("import-status", "saved", """[{"tableId":9007199254740993,"tableName":"first_table","columnIds":["43"],"indexIds":[]}]""", 0)]
    [InlineData("import-apply", "saved", """[{"tableId":"42","tableName":"first_table","columnIds":["43"],"indexIds":["0044"]}]""", 0)]
    [InlineData("import-apply", "saved", """[{"tableId":"42","tableName":"first_table","columnIds":["43","43"],"indexIds":[]}]""", 0)]
    [InlineData("import-status", "saved", """[{"tableId":"42","tableName":"first_table","columnIds":["43"],"indexIds":[]},{"tableId":"44","tableName":"FIRST_TABLE","columnIds":["45"],"indexIds":[]}]""", 0)]
    [InlineData("import-status", "processing", """[{"tableId":"42","tableName":"first_table","columnIds":["43"],"indexIds":[]}]""", 0)]
    [InlineData("import-apply", "saved", """[{"tableId":"42","tableName":"first_table","columnIds":["43"],"indexIds":[]}]""", 1)]
    public async Task Import_receipt_requires_complete_records_for_the_reported_state(string command, string state, string? tables, int pagesCreated)
    {
        var plan = new string('a', 32);
        var receipt = new Dictionary<string, object?>
        {
            ["projectId"] = "123", ["executable"] = false, ["executesDdl"] = false,
            ["planId"] = plan, ["state"] = state, ["configurationSaved"] = state == "saved" ? true : null,
            ["pagesCreated"] = pagesCreated
        };
        if (tables is not null)
        {
            using var parsed = JsonDocument.Parse(tables);
            receipt["tables"] = parsed.RootElement.Clone();
        }
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { code = 200, data = receipt }))
        }));
        using var client = new HttpClient(handler);
        using var output = new StringWriter();
        var args = Args("--plan-id", plan, "--confirm", new string('b', 64));
        args[1] = command;

        await Assert.ThrowsAsync<InvalidOperationException>(() => PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, output));
        Assert.Equal("", output.ToString());
        Assert.Equal(1, handler.Count);
    }

    /// <summary>未确认的同计划状态保留空表清单，读取回执本身不触发导入。</summary>
    [Theory]
    [InlineData("prepared")]
    [InlineData("processing")]
    [InlineData("unconfirmed")]
    [InlineData("unknown")]
    public async Task Import_status_preserves_unconfirmed_results_without_importing(string state)
    {
        var plan = new string('a', 32);
        var handler = new Handler(request =>
        {
            Assert.EndsWith("/import/status", request.RequestUri!.AbsoluteUri);
            var data = new { projectId = "123", executable = false, executesDdl = false, planId = plan,
                state, configurationSaved = (bool?)null, tables = Array.Empty<object>() };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(new { code = 200, data })) });
        });
        using var client = new HttpClient(handler);
        using var output = new StringWriter();
        var args = Args("--plan-id", plan, "--confirm", new string('b', 64));
        args[1] = "import-status";
        await PlatformSchemaCommand.ExecuteAsync(args, client, _ => Session, output);
        using var result = JsonDocument.Parse(output.ToString());
        Assert.Equal(state, result.RootElement.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("configurationSaved").ValueKind);
        Assert.Equal(1, handler.Count);
    }

    /// <summary>显式不提供长度头，避免MemoryStream的可计算长度使测试只覆盖预检查。</summary>
    private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
    {
        /// <summary>真实响应流没有Content-Length时，仍必须进入产品的逐块读取预算。</summary>
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        /// <summary>直接提供流，避免测试内容在HttpContent层预缓冲而改变读取路径。</summary>
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        /// <summary>保留HttpContent的写入合同，网络模拟无需拼装HTTP正文。</summary>
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes, 0, bytes.Length);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        internal int Count { get; private set; }
        /// <summary>记录真实发出的HTTP消息，确保拒绝检查发生于发送之前。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) { Count++; return send(request); }
    }
}
