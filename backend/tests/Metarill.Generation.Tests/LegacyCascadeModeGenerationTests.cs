using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;
using Metarill.Testing;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>旧模式标记在存储、生成服务和原组件中使用同一个实际级联。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class LegacyCascadeModeGenerationTests
{
    /// <summary>原表名标题和自树默认标题同时进入详情与筛选，保留页级覆盖及共享存储定义。</summary>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task Original_cascade_titles_follow_java_defaults_in_detail_and_filter(bool selfTree, int storage)
    {
        const string projectNamespace = "Example.LegacyCascadeTitle";
        var catalog = selfTree
            ? RedundantMultiNameCacheTests.Published(CascadeTreeReadTests.Catalog())
            : GlobalCrossCachedTargetFixture.Create(storage, 0, "string", "int64");
        var field = catalog.ConfigColumns.Single(column => column.Id == (selfTree ? "25" : "334"));
        var table = catalog.ConfigTables.Single(candidate => candidate.Id == field.ConfigTableId);
        table.IsRongyu = storage;
        var mapping = catalog.ConfigPageColumns.Single(column => column.ConfigColumnId == field.Id);
        mapping.IsEdit = 1;
        mapping.Extra["isSearch"] = JsonSerializer.SerializeToElement(1);
        var definition = JsonNode.Parse(field.ControlDetail)!.AsObject();
        var root = selfTree ? definition["selfTree"]! : definition["levels"]![0]!;
        var rootTable = root["table"]!.GetValue<string>();
        var rootKey = selfTree ? "" : root["key"]!.GetValue<string>();
        var rootLabel = selfTree ? rootTable : "表级旧标题";
        var middle = selfTree ? null : definition["levels"]![1]!;
        var middleKey = middle?["key"]?.GetValue<string>();
        if (selfTree)
            root["label"] = storage == 1 ? "表级原标题" : null;
        else
        {
            Assert.NotEqual(rootTable, rootKey);
            definition["labels"] = new JsonObject
            {
                [rootTable] = rootLabel, [rootKey] = " \t",
                [middle!["table"]!.GetValue<string>()] = "中层旧表名标题", [middleKey!] = "中层角色标题"
            };
        }
        field.ControlDetail = definition.ToJsonString();
        if (storage == 1)
        {
            if (selfTree)
                root["label"] = " \t";
            else
                definition["labels"]![rootTable] = rootLabel = "页面旧表名标题";
            mapping.Extra["controlDetail"] = JsonSerializer.SerializeToElement(definition.ToJsonString());
        }
        var before = JsonSerializer.Serialize(catalog);
        new FrontendPackager().Validate(catalog);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-legacy-cascade-title");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, directory, projectNamespace);
            foreach (var kind in new[] { "detail", "list" })
            {
                var page = await File.ReadAllTextAsync(Path.Combine(directory, $"frontend/pages/yzp/{table.TableName}-{kind}-{mapping.ConfigPageId}.vue"));
                var match = Regex.Match(page, $""":definition='([^']+)' request-url='[^']*/cascadeTreeOptions{field.Id}'""");
                Assert.True(match.Success, "应在同一原组件中找到实际级联定义。");
                using var result = JsonDocument.Parse(WebUtility.HtmlDecode(match.Groups[1].Value));
                var labels = result.RootElement.GetProperty(selfTree ? "selfTree" : "labels");
                Assert.Equal(rootLabel, labels.TryGetProperty(selfTree ? "label" : rootKey, out var label) ? label.GetString() : null);
                if (middleKey is not null)
                    Assert.Equal("中层角色标题", labels.GetProperty(middleKey).GetString());
            }
            Assert.Equal(before, JsonSerializer.Serialize(catalog));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    [Theory]
    [InlineData(true, null, 0)]
    [InlineData(true, "  ", 1)]
    [InlineData(true, "legacy", 0)]
    [InlineData(false, null, 0)]
    [InlineData(false, "legacy", 1)]
    public async Task Legacy_cascade_mode_publishes_the_actual_tree_or_cross_path(bool selfTree, string? mode, int storage)
    {
        const string projectNamespace = "Example.LegacyCascadeMode";
        var catalog = selfTree
            ? RedundantMultiNameCacheTests.Published(CascadeTreeReadTests.Catalog())
            : GlobalCrossCachedTargetFixture.Create(storage, 0, "string", "int64");
        var control = catalog.ConfigColumns.Single(column => column.Id == (selfTree ? "25" : "334"));
        var source = catalog.ConfigTables.Single(table => table.Id == control.ConfigTableId);
        source.IsRongyu = storage;
        var definition = JsonNode.Parse(control.ControlDetail)!.AsObject();
        definition["sourceMode"] = selfTree ? "selfTree" : "crossTable";
        var explicitDetail = definition.ToJsonString();
        definition["sourceMode"] = mode;
        // 跨表原配置可能还保留一个未启用的自树草稿，实际层级始终优先。
        if (!selfTree)
            definition["selfTree"] = new JsonObject { ["table"] = "lookup" };
        control.ControlDetail = definition.ToJsonString();
        var before = JsonSerializer.Serialize(catalog);

        var model = GenerationModel.Create(catalog, projectNamespace);
        var table = model.Tables.Single(table => table.Source.Id == source.Id);
        var page = Assert.Single(table.Pages);
        var field = table.Columns.Single(column => column.Source.Id == control.Id);
        if (selfTree)
            Assert.NotNull(CascadeTreeWriteCompilation.Resolve(model, table, page, field).Definition);
        else
            Assert.NotNull(CrossTableWriteCompilation.Resolve(model, table, page, field).Definition);
        Assert.Equal(selfTree ? "selfTree" : "crossTable",
            CrossTableFrontendProof.ComponentDefinition(JsonSerializer.SerializeToElement(definition)).GetProperty("sourceMode").GetString());
        if (!selfTree)
        {
            var overlay = JsonNode.Parse(explicitDetail)!.AsObject();
            overlay["selfTree"] = definition["selfTree"]!.DeepClone();
            Assert.True(CrossTableStorageColumns.KeepsDefinition(control.ControlDetail, overlay.ToJsonString()));
        }

        new FrontendPackager().Validate(catalog);
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-legacy-cascade-mode");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), projectNamespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            var service = assembly.GetType(projectNamespace + ".Generated.Services." +
                (selfTree ? "CascadeSourceService" : "CrossConsumerService"), throwOnError: true)!;
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(service.TypeHandle);
            Assert.Equal(before, JsonSerializer.Serialize(catalog));
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }
}
