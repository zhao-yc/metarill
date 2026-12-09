using System.Security.Cryptography;
using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>旧管理包只恢复编译内原资产，新包明确采用含日志的新资产；不接受磁盘自报版本。</summary>
public sealed class LegacySecurityManagementAuditTests
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){WriteIndented=true,NewLine="\n"};
    /// <summary>用真实旧工厂模型生成五份来源，按旧摘要从磁盘恢复历史页面。</summary>
    [Fact]
    public async Task Original_management_source_roundtrips_after_audit_foundation_upgrade()
    {
        var source=NonRedundantApplicationFixture.Root();var app=JsonSerializer.Deserialize<MetadataCatalog>(File.ReadAllText(Path.Combine(source,"backend/metadata/demo.json")),Json)!;
        var assembly=typeof(CSharpGenerator).Assembly;using var checksum=new StreamReader(assembly.GetManifestResourceStream("Metarill.Generation.SecurityManagement.V1.Legacy.sha256")!);var legacySha=(await checksum.ReadToEndAsync()).Trim();
        var original=SecurityManagementModuleFactory.Compose(app,app.YzAdminTypes[0].Id,legacySha);var current=SecurityManagementModuleFactory.Compose(app,app.YzAdminTypes[0].Id);
        Assert.Throws<InvalidOperationException>(()=>SecurityManagementModuleFactory.RequireCurrentForPublication(original));SecurityManagementModuleFactory.RequireCurrentForPublication(current);
        Assert.NotEqual(original.Binding.ModuleSha256,current.Binding.ModuleSha256);Assert.Equal(10,original.Physical.ConfigTables.Count);Assert.Equal(11,current.Physical.ConfigTables.Count);
        Assert.DoesNotContain(original.Physical.ConfigTables,table=>table.TableName=="yz_manager_log");Assert.Single(current.Physical.ConfigTables,table=>table.TableName=="yz_manager_log");
        var managementPages = new HashSet<string> { "1696799309006348290", "1692532858529329154", "6031906822946816" };
        var oldPages = original.Published.ConfigPages.Where(page => managementPages.Contains(page.Id)).ToArray();
        var currentPages = current.Published.ConfigPages.Where(page => managementPages.Contains(page.Id)).ToArray();
        Assert.Equal(3, oldPages.Length);
        Assert.Equal(oldPages.Select(page => page.Id), currentPages.Select(page => page.Id));
        Assert.All(oldPages, page => Assert.Equal(20, page.PageSize));
        Assert.All(currentPages, page => Assert.Equal(15, page.PageSize));
        Assert.DoesNotContain(original.Published.ConfigPageColumns, field => field.Id == "1696799602892840963");
        var number = Assert.Single(current.Published.ConfigPageColumns, field => field.Id == "1696799602892840963");
        Assert.True(number.IsVisibleInGrid());
        Assert.False(number.IsWritableInEdit());
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-legacy-audit-module");var root=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);const string ns="Example.LegacyAudit";var generated=new CSharpGenerator().Generate(original,Path.Combine(root,"backend/generated"),ns);
            byte[] Write(string path,object value){var bytes=System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value,Json)+"\n");var target=Path.Combine(root,path);Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.WriteAllBytes(target,bytes);return bytes;}
            var appBytes=Write(PreparedSecurityManagementSource.ApplicationPath,GenerationMetadataPublisher.Publish(app).Metadata);var published=Write("backend/metadata/project.json",original.Published);var foundations=SecurityManagementModuleFactory.RequireFoundationsForPreparation(original);
            Write("backend/metadata/files.json",foundations.Files);Write("backend/metadata/security.json",foundations.Security);
            var owned=PreparedSecurityManagementSource.OwnedMetadataPaths.Select(path=>new{path,sha256=Hash(File.ReadAllBytes(Path.Combine(root,path)))}).ToArray();
            Write(".metarill-management-preparation.json",new{schemaVersion=1,profile="management-preparation-v1",readyForPublication=false,rootNamespace=ns,projectId=app.YzProjectId,managementAdminTypeId=app.YzAdminTypes[0].Id,moduleSha256=legacySha,applicationMetadataSha256=Hash(appBytes),metadataSha256=generated.MetadataSha256,securityCatalogSha256=Hash(published),files=owned});
            var restored=PreparedSecurityManagementSource.Read(root);Assert.Equal(legacySha,restored.Module.Binding.ModuleSha256);Assert.Equal(CSharpGenerator.CanonicalMetadata(original.Published),CSharpGenerator.CanonicalMetadata(restored.Module.Published));
            Assert.Throws<InvalidOperationException>(()=>SecurityManagementModuleFactory.Compose(app,app.YzAdminTypes[0].Id,new string('0',64)));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(root,boundary);}
    }
    /// <summary>摘要只校验公开元数据字节，不记录任何本机配置。</summary>
    private static string Hash(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
}
