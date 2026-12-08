using System.Text.Json;
using Metarill.Agent.Tests;
using Metarill.Core.Persistence;
using Metarill.Data;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metarill.Api.Tests;

internal static class PlatformWebRealmTestHost
{
    /// <summary>保留正式按钮守卫，平台及目标连接均指向同一离线存储。</summary>
    internal static void AddOfflineButtonGuard(IServiceCollection services) =>
        services.RemoveAll<IBusinessButtonExecutionGuard>().AddScoped<IBusinessButtonExecutionGuard>(provider =>
        {
            var store = provider.GetRequiredService<SqlRowStore>();
            return new PlatformBusinessButtonExecutionGuard(store, provider.GetRequiredService<ISecurityResourceRegistry>(),
                provider.GetRequiredService<ISecurityIdentityAccessor>(), provider.GetRequiredService<SecurityRealmMutationGuard>(),
                _ => store.Session);
        });

    internal sealed class OfflineButtonLease : IDatabaseExecutionLease
    {
        internal bool Released { get; private set; }
        public bool IsExpired => false;
        public bool CleanupFailed => false;

        public ValueTask DisposeAsync()
        {
            Released = true;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>启动实际平台管线，换用离线数据库传输并移除 Redis 失败计数依赖。</summary>
    internal static async Task RunAsync(Func<PrincipalRealmFixture, HttpClient, Task> run, bool super = true,
        bool allowLegacyYzpPasswords = false, Action<IServiceCollection>? customize = null)
    {
        var directory = Directory.CreateTempSubdirectory("metarill-platform-web-");
        var settings = Path.Combine(directory.FullName, "settings.json");
        var previous = Environment.GetEnvironmentVariable("METARILL_SETTINGS");
        var database = new { ExpectedDatabase = "offline", ConnectionString = "Server=127.0.0.1;Port=1;Database=offline;User ID=unused;Password=unused;" };
        try
        {
            await File.WriteAllTextAsync(settings, JsonSerializer.Serialize(new { Metarill = new { Database = database, BusinessDatabase = database, Authentication = new { AllowLegacyYzpPasswords = allowLegacyYzpPasswords } } }));
            Environment.SetEnvironmentVariable("METARILL_SETTINGS", settings);
            using var fixture = new PrincipalRealmFixture(super: super);
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<SqlRowStore>().AddSingleton(fixture.Store).RemoveAll<ILoginAttemptStore>();
                    customize?.Invoke(services);
                }));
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
