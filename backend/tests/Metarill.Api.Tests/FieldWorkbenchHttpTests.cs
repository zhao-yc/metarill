using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class FieldWorkbenchHttpTests
{
    private const string Preview = "/api/admin/custom/index/preview_batch_create_columns";
    private const string Save = "/api/admin/custom/index/save_batch_create_columns";
    private const string Columns = "/api/admin/custom/config_column/workbench_columns";
    private const string References = "/api/admin/custom/config_column/references";
    private const string MaintainDenied = "无权维护当前表的字段配置";
    private const string ViewDenied = "无权查看当前表的字段配置";
    private const string ReferenceMissing = "字段不存在或无权查看";

    /// <summary>真实 MVC 请求区分登录失效与已登录用户缺少工作台权限，覆盖原表单和 JSON。</summary>
    [Fact]
    public Task Field_workbench_denial_preserves_original_messages_and_permission_flag() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            var form = new Dictionary<string, string> { ["config_table_id"] = "9007199254740993", ["content"] = "编码 code" };
            AssertError(await Post(client, Preview, new FormUrlEncodedContent(form)), "登录超时", denied: false);
            AssertError(await Post(client, Columns, JsonContent.Create(new { })), "登录超时", denied: false);
            AssertError(await Post(client, Preview, new FormUrlEncodedContent(form), fixture.Token), MaintainDenied, denied: true);
            AssertError(await Post(client, Save, JsonContent.Create(form), fixture.Token), MaintainDenied, denied: true);
            AssertError(await Post(client, Columns, JsonContent.Create(new { config_table_id = "9007199254740993" }), fixture.Token),
                ViewDenied, denied: true);
            AssertError(await Post(client, References,
                new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = "9007199254740993" }), fixture.Token),
                ReferenceMissing, denied: true);
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.Contains("FROM `config_column`", StringComparison.Ordinal));
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("INSERT INTO `config_column`", StringComparison.Ordinal));
        }, super: false);

    /// <summary>按认证项目读取目标表，跨项目与不存在使用相同回执，批量错误仍携带逐行明细。</summary>
    [Fact]
    public Task Missing_or_foreign_table_and_invalid_rows_have_distinct_original_responses() =>
        PlatformWebRealmTestHost.RunAsync(async (fixture, client) =>
        {
            fixture.Add("config_table", ("id", 100L), ("name", "当前项目表"), ("table_name", "workbench_current"),
                ("yz_project_id", long.Parse(fixture.PlatformProject)), ("is_view", 0), ("is_function_table", 0));
            fixture.Add("config_table", ("id", 101L), ("name", "业务项目表"), ("table_name", "workbench_foreign"),
                ("yz_project_id", long.Parse(fixture.DemoProject)), ("is_view", 0), ("is_function_table", 0));
            fixture.Add("config_column", ("id", 102L), ("config_table_id", 101L), ("column_name", "foreign_code"), ("name", "其它项目字段"),
                ("yz_project_id", long.Parse(fixture.DemoProject)), ("logical_type", "string"));

            foreach (var id in new[] { "101", "999", "" })
            {
                AssertError(await Post(client, Save, JsonContent.Create(new { config_table_id = id, content = "编码 code" }), fixture.Token),
                    MaintainDenied, denied: true);
                AssertError(await Post(client, Columns, JsonContent.Create(new { config_table_id = id }), fixture.Token),
                    ViewDenied, denied: true);
            }
            foreach (var id in new[] { "102", "999" })
                AssertError(await Post(client, References, JsonContent.Create(new { id }), fixture.Token), ReferenceMissing, denied: false);
            AssertError(await Post(client, References, JsonContent.Create(new { id = " " }), fixture.Token), "字段ID不能为空", denied: false);

            var payload = new { config_table_id = "100", content = "有效 fresh\n无效 too many" };
            var preview = await Post(client, Preview, JsonContent.Create(payload), fixture.Token);
            Assert.Equal(200, preview.GetProperty("code").GetInt32());
            Assert.False(preview.GetProperty("data").GetProperty("valid").GetBoolean());
            var save = await Post(client, Save, JsonContent.Create(payload), fixture.Token);
            AssertError(save, "字段配置未保存，请修正预检中的问题", denied: false);
            var rows = save.GetProperty("map").GetProperty("preview").GetProperty("rows");
            Assert.Equal(2, rows.GetArrayLength());
            Assert.NotEmpty(rows[1].GetProperty("errors").EnumerateArray());
            Assert.DoesNotContain(fixture.Provider.Commands, sql => sql.StartsWith("INSERT INTO `config_column`", StringComparison.Ordinal));
        });

    private static void AssertError(JsonElement response, string message, bool denied)
    {
        Assert.Equal(500, response.GetProperty("code").GetInt32());
        Assert.Equal(message, response.GetProperty("msg").GetString());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("data").ValueKind);
        var map = response.GetProperty("map");
        Assert.Equal(denied, map.TryGetProperty("permissionDenied", out var flag));
        if (denied) Assert.True(flag.GetBoolean());
    }

    private static async Task<JsonElement> Post(HttpClient client, string route, HttpContent body, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = body };
        if (token is not null) request.Headers.Add("loginStateId", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
