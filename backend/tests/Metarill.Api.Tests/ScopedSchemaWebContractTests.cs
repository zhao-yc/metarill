using System.Text.Json;
using Metarill.Api.Controllers;
using Metarill.Core.Security;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Metarill.Api.Tests;

/// <summary>定向 Web 入口须在查配置和连接数据库前排除非法身份及确认参数。</summary>
public sealed class ScopedSchemaWebContractTests
{
    [Theory]
    [InlineData(null, true, "777", 14L, null)]
    [InlineData("agent", true, "777", 14L, 3L)]
    [InlineData("web", false, "777", 14L, null)]
    [InlineData("web", true, "778", 14L, null)]
    [InlineData("web", true, "777", 0L, null)]
    [InlineData("web", true, "777", 14L, 3L)]
    public async Task Web_operations_reject_unverified_identity_before_loading_metadata(string? transport,
        bool administrator, string selectedProject, long sessionId, long? grantId)
    {
        var controller = Controller(transport, administrator, selectedProject, sessionId, grantId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            controller.PreviewOperation(new("777", "dropTable", "99"), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            controller.ApplyOperation(new("777", "dropColumn", "99", new string('a', 32), new string('A', 64)), default));
    }

    [Theory]
    [InlineData("sync", "8")]
    [InlineData("2", "8")]
    [InlineData("dropColumn", "0")]
    [InlineData("dropColumn", "001")]
    [InlineData("createTable", "9223372036854775808")]
    public async Task Preview_accepts_only_a_known_operation_and_canonical_configuration_id(string operation, string id)
    {
        var controller = Controller();
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreviewOperation(new("777", operation, id), default));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("00000000000000000000000000000000", "A")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "a")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "")]
    public async Task Apply_rejects_an_absent_or_noncanonical_confirmation(string? planId, string? value)
    {
        var controller = Controller();
        var confirmation = string.IsNullOrEmpty(value) ? value : new string(value[0], 64);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.ApplyOperation(new("777", "dropColumn", "88", planId!, confirmation!), default));
        Assert.Contains("原计划", error.Message);
    }

    [Fact]
    public void Operation_request_does_not_accept_sql_connections_or_client_plans()
    {
        var preview = JsonSerializer.Deserialize<SchemaOperationPreviewRequest>(
            """{"projectId":"777","operation":"dropTable","objectId":"9007199254740993"}""", JsonDefaults.Options);
        Assert.Equal("9007199254740993", preview?.ObjectId);
        foreach (var extra in new[] { "\"sql\":\"SELECT 1\"", "\"database\":\"other\"", "\"plan\":{}" })
        {
            var body = "{\"projectId\":\"777\",\"operation\":\"dropTable\",\"objectId\":\"8\"," + extra + "}";
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SchemaOperationPreviewRequest>(body, JsonDefaults.Options));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SchemaOperationApplyRequest>(body, JsonDefaults.Options));
        }
    }

    private static DatabaseController Controller(string? transport = "web", bool administrator = true, string project = "777",
        long sessionId = 14, long? grantId = null)
    {
        var context = new DefaultHttpContext();
        if (transport is not null)
        {
            var actor = new RuntimeActor(1, "结构确认测试", administrator, project, "2");
            var identity = new AuthenticatedIdentity(actor, new HashSet<string>(), sessionId, grantId);
            context.Items[typeof(AgentRequestIdentity)] = new AgentRequestIdentity(identity, transport, grantId);
        }
        // 所有拒绝必须发生在构造依赖被调用之前，因此无需数据库替身。
        return new DatabaseController(null!, null!, null!, null!) { ControllerContext = new ControllerContext { HttpContext = context } };
    }
}
