using System.Text.Json;
using Metarill.Data.Schema;
using Metarill.Runtime;
using Metarill.Runtime.Agent;
using Metarill.Runtime.Metadata;

namespace Metarill.Api.Infrastructure;

internal static class PlatformProjectConfigurationReload
{
    /// <summary>发布模型与运行版本一致时才校验平台库。平台元数据继续由实际数据库维护。</summary>
    internal static ProjectConfigurationReload Create(IServiceProvider services)
    {
        var registry = services.GetRequiredService<MetadataRegistry>();
        return new(services.GetRequiredService<ProjectConfigurationReloadOptions>(), registry.Platform, ValidateAsync,
            services.GetRequiredService<ILogger<ProjectConfigurationReload>>());

        async Task<ProjectConfigurationReloadResult> ValidateAsync(bool checkDatabase, CancellationToken token)
        {
            var released = MetadataRegistry.Load(registry.PlatformPath);
            if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(released), JsonSerializer.SerializeToElement(registry.Platform)))
                return new(false);
            if (!checkDatabase) return new(true);
            var current = await services.GetRequiredService<MetadataRepository>().LoadProjectAsync(released.YzProjectId, token);
            var physical = services.GetRequiredService<ProjectPhysicalModels>().Compose(released);
            var differences = await ProjectConfigurationReload.CountSchemaDifferencesAsync(services.GetRequiredService<SchemaService>(), physical, token);
            return new(true, current.ConfigTables.Count, differences);
        }
    }
}
