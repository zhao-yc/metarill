using System.Text.Json;
using Metarill.Agent.Tests;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metarill.Api.Tests;

internal static class PlatformWebRealmTestHost
{
    /// <summary>启动实际平台管线，仅替换离线存储，避免读取个人开发库配置。</summary>
    internal static async Task RunAsync(Func<PrincipalRealmFixture, HttpClient, Task> run, bool super = true)
    {
        var directory = Directory.CreateTempSubdirectory("metarill-platform-web-");
        var settings = Path.Combine(directory.FullName, "settings.json");
        var previous = Environment.GetEnvironmentVariable("METARILL_SETTINGS");
        var database = new { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;" };
        try
        {
            await File.WriteAllTextAsync(settings, JsonSerializer.Serialize(new { Metarill = new { Database = database, BusinessDatabase = database } }));
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", settings);
            using var fixture = new PrincipalRealmFixture(super: super);
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services => services
                    .RemoveAll<SqlRowStore>().AddSingleton(fixture.Store)
                    .RemoveAll<AuthenticationService>().AddSingleton(fixture.Authentication)));
            using var client = factory.CreateClient();
            await run(fixture, client);
        }
        finally
        {
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", previous);
            File.Delete(settings);
            directory.Delete();
        }
    }
}
