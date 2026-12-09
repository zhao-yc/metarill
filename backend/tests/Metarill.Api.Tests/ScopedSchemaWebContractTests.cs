using System.Net;
using System.Net.Http.Json;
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

    /// <summary>失效目录在解析业务库前返回原业务回执，其他项目与已删除记录不能成为同步目标。</summary>
    [Fact]
    public Task Project_preview_rejects_stale_and_nonphysical_table_ids() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            const long project = 9007199254743191;
            const long valid = 9007199254743193;
            const long deleted = 9007199254743195;
            const long foreign = 9007199254743197;
            const long view = 9007199254743199;
            const long form = 9007199254743201;
            fixture.Add("yz_project", ("id", project), ("name", "未绑定业务库的合成项目"));
            fixture.Add("config_table", ("id", valid), ("yz_project_id", project), ("table_name", "ordinary_table"));
            fixture.Add("config_table", ("id", deleted), ("yz_project_id", project), ("table_name", "former_table"), ("delete_no", DateTime.UnixEpoch));
            fixture.Add("config_table", ("id", foreign), ("yz_project_id", long.Parse(fixture.DemoProject)), ("table_name", "foreign_table"));
            fixture.Add("config_table", ("id", view), ("yz_project_id", project), ("table_name", "read_view"), ("is_view", 1));
            fixture.Add("config_table", ("id", form), ("yz_project_id", project), ("table_name", "function_form"), ("is_function_table", 1));
            client.DefaultRequestHeaders.Add("loginStateId", fixture.Token);

            async Task<string?> Preview(long? id)
            {
                using var response = await client.PostAsJsonAsync("/api/admin/sys/database/preview", new
                {
                    projectId = project.ToString(), tableId = id?.ToString()
                });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal(500, result.RootElement.GetProperty("code").GetInt32());
                Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("data").ValueKind);
                return result.RootElement.GetProperty("msg").GetString();
            }

            foreach (var id in new[] { deleted, foreign, 9007199254743203L })
                Assert.Equal("配置表不存在于当前项目，请重新打开结构预览。", await Preview(id));
            foreach (var id in new[] { view, form })
                Assert.Equal("结构同步仅支持已登记的实体表。", await Preview(id));

            // 有效单表和全库请求通过目录校验，随后明确报告这个合成项目未配置业务库。
            Assert.Contains("项目尚未配置", await Preview(valid));
            Assert.Contains("项目尚未配置", await Preview(null));
        });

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
