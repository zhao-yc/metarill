using System.Reflection;
using System.Text.Json;
using Metarill.Data.Relations;
using Xunit;
namespace Metarill.Generation.Tests;

/// <summary>关系计划随项目源码正规生成，不依赖平台进程或后处理补丁。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class RelationPropagationGenerationTests
{
    /// <summary>显式与自动名称缓存按字典范围生成物理或混合传播，目标保存继续调用已发布计划。</summary>
    [Theory][InlineData(false,false)][InlineData(false,true)][InlineData(true,false)][InlineData(true,true)]
    public async Task Generated_project_compiles_propagation_plan_and_target_hook(bool checkbox,bool automatic)
    {
        // 传播计划以已发布的项目及字典页为边界，与完整包采用相同的归属声明。
        var catalog=RedundantMultiNameCacheTests.Published(checkbox
            ?DatabaseCheckboxGenerationTests.Catalog(false,automatic)
            :MultiPageNameCacheTests.Catalog(automatic,false));
        var boundary=Path.Combine(Path.GetTempPath(),"metarill-propagation-generation");
        var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));
        try
        {
            const string ns="Example.PropagationPlan";
            var model=GenerationModel.Create(catalog,ns);
            Assert.Empty(GenerationCapabilityAudit.Collect(model));
            var bindings=checkbox?RelationPropagationCompilation.Bindings(model):RelationPropagationCompilation.DerivedBindings(model);
            Assert.NotEmpty(bindings);
            var output=Path.Combine(directory,"generated");
            new CSharpGenerator().Generate(catalog,output,ns);
            var assembly=await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var target=File.ReadAllText(Path.Combine(output,"Services/RelationTargetService.g.cs"));
            var parent=File.ReadAllText(Path.Combine(output,"Services/RelationParentService.g.cs"));
            Assert.Contains("AfterMutationAsync",target);
            if(checkbox)
            {
                var type=assembly.GetType(ns+".Generated.GeneratedRelationMutation",throwOnError:true)!;
                var plan=Assert.IsType<RelationMutationPlan>(type.GetField("Plan",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null));
                Assert.Matches("^[0-9a-f]{64}$",plan.Fingerprint);
                Assert.DoesNotContain("AfterMutationAsync",parent);
            }
            else
            {
                // 多选字典依赖父键，两个名称副本一起登记，父记录变化也触发同一传播计划。
                var type=assembly.GetType(ns+".Generated.GeneratedRelationMaintenance",throwOnError:true)!;
                var plan=Assert.IsType<RelationMaintenanceCatalog>(type.GetProperty("Catalog")!.GetValue(null));
                Assert.Contains("relation_parent",plan.MixedTargets);
                Assert.Contains("relation_target",plan.MixedTargets);
                Assert.Equal(new[]{"target_names","target_titles"},plan.MixedSourceColumns["relation_source"].Order());
                Assert.Contains("AfterMutationAsync",parent);
            }
            using var capabilities=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"generation-capabilities.json")));
            var subsets=capabilities.RootElement.GetProperty("supportedControlSubsets").EnumerateArray().ToArray();
            Assert.NotEmpty(subsets);
            Assert.All(subsets,item=>Assert.True(item.GetProperty("renamePropagationSupported").GetBoolean()));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
    /// <summary>完整应用从包内Foundation源码构建传播器，再生成与更新不覆盖手写partial。</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Full_package_contains_same_executor_and_preserves_handwritten_code(bool checkbox)
    {
        var catalog=RedundantMultiNameCacheTests.Published(checkbox?DatabaseCheckboxGenerationTests.Catalog(false,true):MultiPageNameCacheTests.Catalog(true,false));catalog.ConfigMenus.Add(new(){Id="9001",YzProjectId=catalog.YzProjectId,YzAdminTypeId="5",Name="关系传播",Kind="GENERATED_PAGE",ConfigPageId="201"});var boundary=Path.Combine(Path.GetTempPath(),"metarill-propagation-package");var directory=Path.Combine(boundary,Guid.NewGuid().ToString("N"));var output=Path.Combine(directory,"application");
        try
        {
            new ApplicationPackager().Create(catalog,output,"Example.PropagationApplication",NonRedundantApplicationFixture.Root());foreach(var operation in new[]{"restore","build"})await NonRedundantApplicationFixture.BuildAsync(output,operation);foreach(var file in new[]{"RelationMutationPlan.cs","RelationMutationPropagator.cs","MySqlRelationMutationExecutor.cs"})Assert.Equal(File.ReadAllBytes(Path.Combine(NonRedundantApplicationFixture.Root(),"backend/src/Metarill.Data/Relations",file)),File.ReadAllBytes(Path.Combine(output,"src/Metarill.Data/Relations",file)));var hand=Path.Combine(output,"backend/generated/Services/RelationSourceService.cs");await File.AppendAllTextAsync(hand,"\n// 传播下发后手写业务保持。\n");var bytes=await File.ReadAllBytesAsync(hand);var candidate=Path.Combine(directory,"candidate");new ApplicationPackager().Create(catalog,candidate,"Example.PropagationApplication",NonRedundantApplicationFixture.Root());var updater=new LocalGenerationUpdater();var plan=updater.Preview(output,candidate,["generate-project-config","sync-runtime","generate-all-page"]);Assert.True(plan.CanApply);updater.Apply(plan,plan.PlanSha256);Assert.Equal(bytes,File.ReadAllBytes(hand));
        }
        finally{await TestDirectoryCleanup.DeleteAsync(directory,boundary);}
    }
}
