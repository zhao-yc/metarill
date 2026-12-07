using System.Net;
using System.Text.Json;
using Metarill.Core.Security;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Metarill.Api.Tests;

public sealed class BankStatementHttpTests
{
    /// <summary>用实际平台路由和 multipart 绑定验证原双入口的 JSON 回执。坏文件不打开数据库。</summary>
    [Fact]
    public async Task OriginalRoutesBindRepeatedFilesAndReturnDetailedRejectedImport()
    {
        var path = Path.GetTempFileName();
        var previous = Environment.GetEnvironmentVariable("METARILL_SETTINGS");
        var database = new { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;Connection Timeout=1;" };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { Metarill = new { Database = database, BusinessDatabase = database } }));
        Environment.SetEnvironmentVariable("METARILL_SETTINGS", path);
        try
        {
            var authorization = new BankPageAuthorization();
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRuntimeAuthorization>();
                services.AddSingleton<IRuntimeAuthorization>(authorization);
                services.RemoveAll<ISecurityIdentityAccessor>();
                services.AddSingleton<ISecurityIdentityAccessor>(authorization);
                foreach (var service in services.Where(item => item.ServiceType == typeof(IHostedService) &&
                    item.ImplementationType?.Name == "ExportCleanupWorker").ToArray()) services.Remove(service);
            }));
            using var client = factory.CreateClient();

            foreach (var action in new[] { "preview", "import" })
            {
                using var content = Files();
                using var response = await client.PostAsync("/api/admin/custom/bank_transaction/" + action, content);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var json = document.RootElement;
                Assert.Equal(action == "preview" ? 200 : 500, json.GetProperty("code").GetInt32());
                if (action == "import") Assert.Equal("导入校验失败，请检查错误明细", json.GetProperty("msg").GetString());
                var result = json.GetProperty("data");
                Assert.False(result.GetProperty("imported").GetBoolean());
                Assert.Equal(0, result.GetProperty("newCount").GetInt32());
                Assert.Collection(result.GetProperty("errors").EnumerateArray(),
                    error => Assert.StartsWith("首份.xlsx", error.GetString()), error => Assert.StartsWith("次份.xlsx", error.GetString()));
            }

            authorization.EnforceDenial = true;
            using var deniedContent = Files();
            using var denied = await client.PostAsync("/api/admin/custom/bank_transaction/import", deniedContent);
            using var rejected = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
            Assert.Equal("无权执行此操作。", rejected.RootElement.GetProperty("msg").GetString());
            Assert.Equal(6, authorization.CheckedPages.Count);
            Assert.All(authorization.CheckedPages.Chunk(2), pages => Assert.Equal(new[] { "2096805771277705217", "2096805747772825601" }, pages));
        }
        finally
        {
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", previous);
            File.Delete(path);
        }
    }

    private static MultipartFormDataContent Files()
    {
        var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent([1, 2, 3]), "files", "首份.xlsx");
        content.Add(new ByteArrayContent([4, 5, 6]), "files", "次份.xlsx");
        return content;
    }

    private sealed class BankPageAuthorization : IRuntimeAuthorization, ISecurityIdentityAccessor
    {
        public bool EnforceDenial { get; set; }
        public List<string> CheckedPages { get; } = [];
        public RuntimeActor RequireActor() => new(23, "测试商务账号", false, "1608097412978577409", "1762777514515656705");
        public AuthenticatedIdentity RequireIdentity() => new(RequireActor(),
            new HashSet<string> { "2096805771277705217:is_new", "2096805747772825601:is_new" }, 1, null);

        public void RequirePagePermission(string pageId, string operation)
        {
            Assert.Equal("create", operation);
            CheckedPages.Add(pageId);
            if (EnforceDenial && pageId == "2096805747772825601") throw new UnauthorizedAccessException();
        }
    }
}
