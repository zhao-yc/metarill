using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>原列表和详情导出按每行表单条件隔离名称，同时维持缺少唯一父范围的原拒绝规则。</summary>
public sealed class FormScopedRelationExportTests
{
    /// <summary>空关联可导出，存在关联时须在任何目标读取前拒绝缺省或多义的目标父上下文。</summary>
    [Theory]
    [InlineData("list", false)]
    [InlineData("edit", true)]
    public async Task Unresolved_form_scoped_parent_keeps_the_generated_export_available(string mode, bool ambiguous)
    {
        const string rootNamespace = "Example.FormScopedExport";
        const string sourceType = "FormExportSource";
        const string projectId = "9007199254740993";
        var catalog = RelationOptionsContractTests.Catalog("form_export");
        var source = catalog.ConfigPages.Single(page => page.Id == "201");
        source.IsExport = 1;
        source.WhereSql = "yz_project_id=@current_yz_project_id";
        source.Extra["exportMethod"] = JsonSerializer.SerializeToElement(mode);
        var field = catalog.ConfigColumns.Single(column => column.Id == "25");
        field.Name = "关联名称";
        field.ControlDetail = """
            {"tableId":"3","nameField":"name","whereSql":"parent_id=@parentId AND name=@formParameters.name"}
            """;
        foreach (var column in catalog.ConfigPageColumns.Where(column => column.ConfigPageId == "201"))
            column.IsShow = column.IsEdit = 1;
        if (ambiguous)
        {
            catalog.ConfigColumns.Add(new() { Id = "28", ConfigTableId = "2", ColumnName = "other_parent_id",
                LogicalType = "int64", LinkConfigTableId = "1" });
            foreach (var parent in new[] { "26", "28" })
                catalog.ConfigPageColumns.Add(new() { Id = "201" + parent, ConfigPageId = "201", ConfigColumnId = parent,
                    IsShow = 1, IsEdit = 1 });
        }
        RedundantMultiNameCacheTests.Published(catalog);
        var model = GenerationModel.Create(catalog, rootNamespace);
        var page = model.Tables.Single(table => table.Name == sourceType).Pages.Single();
        var relation = Assert.Single(RelationCompilation.ForPage(model, page, forExcel: true));
        Assert.True(RelationConditionsCompilation.HasForms(relation));
        Assert.True(ControlRenderer.RelationContext(page, relation, false).UnresolvedTarget);
        Assert.Contains(GenerationCapabilityAudit.Collect(model), gap =>
            gap.PageId == "201" && gap.Column == "target_id" && gap.Usage == "detail");

        var boundary = Path.Combine(Path.GetTempPath(), "metarill-form-scoped-export");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), rootNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var actor = new RuntimeActor(901, "表单条件导出测试", false, projectId, "5");
            using var runtime = new SharedExcelReadTransport(assembly, rootNamespace, sourceType,
                actor: actor, authorization: new ExportAuthorization(actor));
            AddRecord(101, null);
            var exported = await runtime.Export();
            var relationColumn = Array.IndexOf(exported.Headers.ToArray(), "关联名称");
            Assert.InRange(relationColumn, 0, exported.Headers.Count - 1);
            Assert.Null(Assert.Single(exported.Rows)[relationColumn]);

            AddRecord(102, 11);
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.Export());
            Assert.Contains("关联导出目标父范围无法唯一确定", rejected.Message);
            Assert.All(runtime.ReadCalls, read => Assert.Equal(sourceType, read.Entity));
            var write = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runtime.Update("""{"id":"102","name":"变更表单条件"}"""));
            Assert.Contains("固定条件写入缺少已证明的目标父上下文", write.Message);
            if (ambiguous)
            {
                runtime.Add("FormExportParent", new Dictionary<string, object?> { ["Id"] = 31L, ["YzProjectId"] = projectId });
                var reparent = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    runtime.Update("""{"id":"102","parentId":"31"}"""));
                Assert.Contains("固定条件写入缺少已证明的目标父上下文", reparent.Message);
                Assert.Contains(("FormExportParent", "CountAsync", 1), runtime.ReadCalls);
            }
            Assert.DoesNotContain(runtime.ReadCalls, read => read.Entity == "FormExportTarget");
            Assert.Empty(runtime.Transport.Commands);

            void AddRecord(long id, long? targetId) => runtime.Add(sourceType, new Dictionary<string, object?>
            {
                ["Id"] = id, ["YzProjectId"] = projectId, ["Name"] = "相同分类", ["TargetId"] = targetId
            });
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>仅接受来源导出与固定目标准入，禁止以其他权限完成导出。</summary>
    private sealed class ExportAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation) =>
            Assert.Contains((pageId, operation), new[] { ("201", "export"), ("301", "list") });
    }
}
