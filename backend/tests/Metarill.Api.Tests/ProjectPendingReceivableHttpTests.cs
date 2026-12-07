using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class ProjectPendingReceivableHttpTests
{
    /// <summary>实际平台路由保留登录边界及原普通角色的清单隐藏回执。</summary>
    [Fact]
    public Task Original_home_receivables_routes_deny_anonymous_and_roles_without_contract_query() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            foreach (var route in new[] { "pending_receivables", "pending_receivables_by_contract" })
            {
                var url = "/api/admin/custom/index/" + route;
                using var anonymous = await client.PostAsync(url, null);
                using var anonymousResult = JsonDocument.Parse(await anonymous.Content.ReadAsStringAsync());
                Assert.Equal("登录超时", anonymousResult.RootElement.GetProperty("msg").GetString());

                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { pageNo = 1, pageSize = 10 }) };
                request.Headers.Add("loginStateId", fixture.Token);
                using var denied = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.OK, denied.StatusCode);
                using var result = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
                var response = result.RootElement;
                Assert.Equal(500, response.GetProperty("code").GetInt32());
                Assert.Equal("权限不足", response.GetProperty("msg").GetString());
                Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
                Assert.True(response.GetProperty("map").GetProperty("permissionDenied").GetBoolean());
            }
        }, super: false);
}
