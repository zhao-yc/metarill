using System.Text.Json.Nodes;
using Xunit;
namespace Metarill.Generation.Tests;
public sealed partial class LocalGenerationUpdateTests
{
    /// <summary>公共Agent引用的新解释器不能被候选同时裁掉源码和归属；目标工程保持原样。</summary>
    [Theory]
    [InlineData("src/Metarill.Core/Metadata/ReadOnlyConditionRule.cs")]
    [InlineData("src/Metarill.Core/Metadata/JavaDecimalNumber.cs")]
    [InlineData("src/Metarill.Core/Metadata/JavaWhitespace.cs")]
    [InlineData("src/Metarill.Core/Contracts/GeneratedAgentWriteAccessAttribute.cs")]
    [InlineData("src/Metarill.Core/Contracts/IGeneratedRuleRecord.cs")]
    [InlineData("src/Metarill.Data/Queries/MySqlNonRedundantReadPlan.RecordStorage.cs")]
    [InlineData("src/Metarill.Agent/AgentRecordWriteBinding.cs")]
    [InlineData("src/Metarill.Agent/AgentRecordValues.cs")]
    public void Candidate_cannot_remove_readonly_condition_runtime_and_manifest_together(string path)
    {
        var(target,candidate)=Packages(Catalog(),Catalog());var updater=new LocalGenerationUpdater();var before=SourceSnapshot(target);
        var marker=Path.Combine(candidate,".metarill-package.json");var manifest=JsonNode.Parse(File.ReadAllText(marker))!;var entries=manifest["files"]!.AsArray();entries.Remove(entries.Single(entry=>entry!["path"]!.GetValue<string>()==path));File.Delete(Path.Combine(candidate,path));File.WriteAllText(marker,manifest.ToJsonString(Json));
        var error=Assert.Throws<InvalidOperationException>(()=>updater.Preview(target,candidate,All));Assert.Contains(path,error.Message);Assert.Equal(before,SourceSnapshot(target));
    }

    /// <summary>仅同步后端运行时时，旧包能够收到新的共享空白规则并保留手写文件。</summary>
    [Fact]
    public void Old_package_runtime_sync_installs_java_whitespace_contract()
    {
        const string path = "src/Metarill.Core/Metadata/JavaWhitespace.cs";
        var (target, candidate) = Packages(Catalog(), Catalog());
        var marker = Path.Combine(target, ".metarill-package.json");
        var manifest = JsonNode.Parse(File.ReadAllText(marker))!;
        var entries = manifest["files"]!.AsArray();
        entries.Remove(entries.Single(entry => entry!["path"]!.GetValue<string>() == path));
        File.Delete(Path.Combine(target, path));
        File.WriteAllText(marker, manifest.ToJsonString(Json));
        var manual = Path.Combine(target, "backend/generated/Services/DemoCustomerService.cs");
        File.AppendAllText(manual, Environment.NewLine + "// 保留业务代码" + Environment.NewLine);
        var before = File.ReadAllBytes(manual);

        var updater = new LocalGenerationUpdater();
        var plan = updater.Preview(target, candidate, ["sync-runtime"], new(true, false));
        Assert.True(plan.CanApply);
        Assert.Contains(plan.Files, file => file.Path == path && file.Scope == "sync-runtime" && file.Action == "create");
        Assert.Equal("committed", updater.Apply(plan, plan.PlanSha256).Status);
        Assert.Equal(File.ReadAllBytes(Path.Combine(candidate, path)), File.ReadAllBytes(Path.Combine(target, path)));
        Assert.Equal(before, File.ReadAllBytes(manual));
    }
}
