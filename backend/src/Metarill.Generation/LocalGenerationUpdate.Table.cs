using Metarill.Core.Metadata;

namespace Metarill.Generation;

public sealed partial class LocalGenerationUpdater
{
    /// <summary>只替换指定表与字段。保留本机已发布的页面元数据，使原 Controller 和路由继续可用。</summary>
    private static MetadataCatalog ComposeTableModelUpdate(MetadataCatalog baseline, MetadataCatalog current, string tableId)
    {
        if (baseline.YzProjectId != current.YzProjectId || baseline.DatabaseProvider != current.DatabaseProvider ||
            baseline.BackendTarget != current.BackendTarget)
            throw new InvalidOperationException("表级生成不能改变项目归属、后端目标或数据库类型。");
        var table = current.ConfigTables.SingleOrDefault(item => item.Id == tableId)
            ?? throw new InvalidOperationException("指定表不存在于当前项目发布目录。");
        if (baseline.ConfigTables.SingleOrDefault(item => item.Id == tableId) is { } previous && previous.TableName != table.TableName)
            throw new InvalidOperationException("物理表已改名，请先审阅整项目生成范围。");

        var result = Decode<MetadataCatalog>(Encode(baseline));
        result.ConfigTables = ReplaceScope(result.ConfigTables, current.ConfigTables, row => row.Id == tableId, row => row.Id);
        result.ConfigColumns = ReplaceScope(result.ConfigColumns, current.ConfigColumns, row => row.ConfigTableId == tableId, row => row.Id);
        MetadataValidation.Validate(result);
        return result;
    }

    /// <summary>按真实候选重验表级文件，拒绝需要同步改写旧页面、其他表或运行时登记的变化。</summary>
    private static HashSet<string> RequireTableModelCandidate(PackageSnapshot baseline, PackageSnapshot candidate, string tableId)
    {
        var source = PageUpdateSource(candidate);
        var scoped = ComposeTableModelUpdate(PageUpdateSource(baseline), source, tableId);
        if (CanonicalHash(scoped) != CanonicalHash(source))
            throw new InvalidOperationException("候选目录含指定表范围外的元数据变更。");

        var name = GenerationModel.Pascal(scoped.ConfigTables.Single(table => table.Id == tableId).TableName);
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            $"backend/generated/Entities/{name}.g.cs",
            $"backend/generated/Mappers/{name}Mapper.g.cs",
            $"backend/generated/Services/{name}Service.g.cs",
            $"backend/generated/Services/{name}Service.cs",
            "backend/generated/GeneratedRegistration.g.cs",
            "backend/metadata/project.json"
        };
        // 正式宿主的固定绑定嵌入项目发布目录摘要，表元数据变化时由完整打包器重新派生。
        if (baseline.Entries.ContainsKey(SecurityCatalogBindingPath)) allowed.Add(SecurityCatalogBindingPath);
        if (baseline.Management is not null) allowed.Add(PreparedSecurityManagementSource.ApplicationPath);
        if (baseline.Frontend.Authentication != candidate.Frontend.Authentication)
            throw new InvalidOperationException("表级生成不能变更认证配置。");
        var protectedConfiguration = baseline.Management is null ? Configuration :
            Configuration.Concat(PreparedSecurityManagementSource.OwnedMetadataPaths.Where(path => path != GenerationMarker));
        var generatedPaths = baseline.Generated.Files.Select(entry => "backend/generated/" + entry.Path)
            .Concat(candidate.Generated.Files.Select(entry => "backend/generated/" + entry.Path));
        foreach (var path in generatedPaths.Concat(protectedConfiguration).Distinct(StringComparer.Ordinal))
            if (!allowed.Contains(path) && baseline.Entries.GetValueOrDefault(path) != candidate.Entries.GetValueOrDefault(path))
                throw new InvalidOperationException("表级生成会改变既有页面或其他生成文件，请先审阅相关范围：" + path);
        if (allowed.Any(path => baseline.Entries.ContainsKey(path) && !candidate.Entries.ContainsKey(path)))
            throw new InvalidOperationException("表级生成不能删除已登记的类型或手写文件。");
        return allowed;
    }
}
