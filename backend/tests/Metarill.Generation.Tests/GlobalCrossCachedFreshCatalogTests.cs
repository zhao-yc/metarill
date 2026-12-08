using System.Text.Json;
using Metarill.Core.Metadata;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>全局根／中／末和全链的普通R1缓存按同一原级联协议构建完整应用。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GlobalCrossCachedFreshCatalogTests
{
    /// <summary>全局页绑定、三层缓存及原组件必须随Full编译，不能只让低层计划通过。</summary>
    [Theory][InlineData("cross3")][InlineData("cross5")][InlineData("cross6")][InlineData("cross7")]
    public async Task Full_global_cross_cache_has_frozen_pages_and_original_control(string profile)
    {
        var c=Catalog(profile);var before=JsonSerializer.Serialize(c);var model=GenerationModel.Create(c,"Example.GlobalCrossCached");var bindings=RelationPropagationCompilation.Bindings(model);Assert.Equal(3,bindings.Count);Assert.All(bindings,x=>Assert.Equal(x.Target.IsGlobal?x.Target.Pages.Single().Source.Id:null,x.CrossTablePageId));Assert.Empty(GenerationCapabilityAudit.Collect(model));var boundary=Path.Combine(Path.GetTempPath(),"metarill-global-cross-cached");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));try{Assert.True(new ApplicationPackager().Create(c,directory,model.Namespace,NonRedundantApplicationFixture.Root()).FrontendIncluded);foreach(var op in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(directory,op);Assert.Equal(File.ReadAllBytes(Path.Combine(NonRedundantApplicationFixture.Root(),"frontend/metarill_uni_admin/components/yzp-cascade-tree/yzp-cascade-tree.vue")),File.ReadAllBytes(Path.Combine(directory,"frontend/components/yzp-cascade-tree/yzp-cascade-tree.vue")));Assert.Equal(before,JsonSerializer.Serialize(c));}finally{if(Directory.Exists(directory))await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>R1缓存不能绕过全局发布、页面归属和固定范围的完整包门槛。</summary>
    [Theory][InlineData("projectBoundary")][InlineData("unpublished")][InlineData("foreignPage")][InlineData("unpublishedGlobalR0Page")]
    public void Invalid_global_cache_rejects_complete_package(string kind)
    {
        var catalog = Catalog("cross3");
        var target = catalog.ConfigTables.Single(table => table.Id == "3");
        var page = catalog.ConfigPages.Single(item => item.Id == "301");
        switch (kind)
        {
            case "projectBoundary":
                // 项目等值条件受支持，读计划与名称缓存须沿同一个已发布目标页。
                page.WhereSql = "yz_project_id=@current_yz_project_id AND status=1";
                var valid = GenerationModel.Create(catalog, "Example.ProjectScopedGlobalCache");
                var source = valid.Tables.Single(table => table.Source.Id == "2");
                var chain = Assert.Single(CrossTableReadCompilation.ForPage(valid, source, Assert.Single(source.Pages)));
                Assert.Equal(page.Id, chain.Levels[0].Page.Source.Id);
                Assert.Equal(page.WhereSql, chain.Levels[0].Page.Source.WhereSql);
                Assert.Contains(RelationPropagationCompilation.Bindings(valid),
                    binding => binding.Target.Source.Id == target.Id && binding.CrossTablePageId == page.Id);
                Assert.Empty(GenerationCapabilityAudit.Collect(valid));
                page.WhereSql = "yz_project_id<>@current_yz_project_id AND status=1";
                break;
            case "unpublished":
                target.YzProjectId = "";
                break;
            case "foreignPage":
                page.YzProjectId = "999";
                break;
            case "unpublishedGlobalR0Page":
                target.IsRongyu = 0;
                page.YzAdminTypeId = "999";
                break;
        }
        var output = Path.Combine(Path.GetTempPath(), "metarill-global-cross-cache-reject", Guid.NewGuid().ToString("N"));
        Assert.ThrowsAny<Exception>(() => new ApplicationPackager().Create(catalog, output, "Example.Reject", NonRedundantApplicationFixture.Root()));
        Assert.False(Directory.Exists(output));
    }
    /// <summary>普通来源模式与四种ID／父键保留，目标全局范围由既定模型分别交叉。</summary>
    internal static MetadataCatalog Catalog(string profile){var c=GlobalCrossFreshCatalogTests.Catalog(profile);c.ConfigTables.Single(x=>x.Id=="2").IsRongyu=1;c.YzProjectName="全局跨表缓存验收";c.ConfigColumns.RemoveAll(x=>x.ConfigTableId=="5"&&x.ColumnName=="delete_no");return c;}
}
