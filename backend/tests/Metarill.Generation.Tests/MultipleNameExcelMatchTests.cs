using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>验证原多选和数据库复选在实际生成服务中的名称还原顺序。</summary>
public sealed class MultipleNameExcelMatchTests
{
    /// <summary>原文能独立对应两个选项。只有找不到原文时才兼容旧的唯一排序规则匹配。</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Excel_prefers_exact_text_names_without_losing_legacy_unique_matches(bool checkbox, bool derived)
    {
        const string prefix = "ordinal_multi";
        const string application = "Example.OrdinalMultipleNames";
        var catalog = CreateCatalog(prefix, checkbox, derived);
        var actor = new RuntimeActor(901, "原名称测试", false, catalog.YzProjectId, "5");
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-multiple-excel-exact-name");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), application);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var runtime = new SharedExcelReadTransport(assembly, application, "OrdinalMultiSource",
                actor: actor, authorization: new SourceExcelAuthorization(actor)) { CaseInsensitiveNameEquality = true };
            var targets = new List<(long Id, string Name)>();
            if (derived) runtime.Transport.QueryRows = (sql, parameters) =>
            {
                Assert.Contains("JOIN `ordinal_multi_company`", sql);
                var matchingName = parameters.Contains("filter_0");
                var exact = sql.Contains("=BINARY @filter_0", StringComparison.Ordinal);
                var name = matchingName ? Assert.IsType<string>(parameters["filter_0"].Value) : null;
                var ids = parameters.Cast<DbParameter>().Where(parameter => parameter.ParameterName.StartsWith("filter_0_", StringComparison.Ordinal))
                    .Select(parameter => Convert.ToInt64(parameter.Value)).ToHashSet();
                var comparison = exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var selected = targets.Where(target => matchingName ? target.Name.Equals(name, comparison) : ids.Contains(target.Id)).ToArray();
                var result = new DataTable();
                if (sql.StartsWith("SELECT COUNT(*)", StringComparison.Ordinal))
                {
                    result.Columns.Add("total", typeof(long));
                    result.Rows.Add((long)selected.Length);
                }
                else
                {
                    var limit = Convert.ToInt32(parameters["page_limit"].Value);
                    Assert.Equal(matchingName ? 2 : DatabaseCheckboxValue.MaximumItems, limit);
                    result.Columns.Add("id", typeof(long));
                    result.Columns.Add("name", typeof(string));
                    foreach (var target in selected.Take(limit)) result.Rows.Add(target.Id, target.Name);
                }
                return result;
            };
            Seed(10, "North");
            Seed(11, "north");
            Seed(12, "South");
            Seed(13, "");
            Seed(16, "\u00a0");
            // 未编码的非法数组不能当成清空，数组里的原文名称仍按实际候选还原。
            foreach (var malformed in new[] { "\u00a0", "\u2007", "\u202f", "\u0085" })
            {
                var error = await Assert.ThrowsAsync<PageImportException>(() => runtime.Parse(Cell(malformed)));
                Assert.Equal(PageImportError.Array, error.Code);
                Assert.Equal("名称数组", error.ColumnName);
            }
            foreach (var blank in new string?[] { null, "", " \t", "\u001c" })
                Assert.Equal(JsonValueKind.Null, (await runtime.Parse(Cell(blank)))["targetIds"].ValueKind);
            Assert.False((await runtime.Parse(new())).ContainsKey("targetIds"));
            await AssertIds([], []);
            await AssertIds(["North", "north", "", "\u00a0"], ["10", "11", "13", "16"]);
            await AssertIds(["SOUTH"], ["12"]);
            await Assert.ThrowsAsync<PageImportException>(() => runtime.Parse(Row(["NORTH"])));
            if (checkbox) Assert.Equal("[\"North\",\"north\",\"\"]", await ExportCheckboxNames());

            Seed(14, "North");
            await Assert.ThrowsAsync<PageImportException>(() => runtime.Parse(Row(["North"])));
            await AssertIds(["north"], ["11"]);
            if (checkbox) await Assert.ThrowsAsync<InvalidOperationException>(ExportCheckboxNames);

            async Task AssertIds(string[] names, string[] expected)
            {
                var result = await runtime.Parse(Row(names));
                Assert.Equal(expected, result["targetIds"].EnumerateArray().Select(item => item.ToString()));
            }
            void Seed(long id, string name)
            {
                if (derived) targets.Add((id, name));
                else runtime.Add("OrdinalMultiTarget", new Dictionary<string, object?> { ["Id"] = id, ["Name"] = name,
                    ["YzProjectId"] = catalog.YzProjectId });
            }
            Task<string?> ExportCheckboxNames() => runtime.Session.InReadSnapshotAsync(async () =>
            {
                var service = runtime.GeneratedService;
                var entityType = assembly.GetType(application + ".Generated.Entities.OrdinalMultiSource", true)!;
                var entity = Activator.CreateInstance(entityType)!;
                entityType.GetProperty("Id")!.SetValue(entity, 101L);
                entityType.GetProperty("TargetIds")!.SetValue(entity, "[\"10\",\"11\",\"13\"]");
                var entities = Array.CreateInstance(entityType, 1);
                entities.SetValue(entity, 0);
                var method = service.GetType().GetMethod("ExportCheckbox201_25Async", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var exported = await (Task<IReadOnlyDictionary<long, string?>>)method.Invoke(service, [entities, actor, CancellationToken.None])!;
                return exported[101];
            });
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>发布页仅保留项目范围，派生版本使用同一实际公司名称联接。</summary>
    private static MetadataCatalog CreateCatalog(string prefix, bool checkbox, bool derived)
    {
        var catalog = derived
            ? checkbox ? DerivedCheckboxNamesTests.Catalog(prefix, automatic: true) : DerivedMultiNamesTests.Catalog(prefix, automatic: true)
            : checkbox ? DatabaseCheckboxGenerationTests.Catalog(automatic: true, prefix: prefix) : GeneratedMultiSelectContractTests.Catalog(prefix);
        var column = catalog.ConfigColumns.Single(item => item.Id == "25");
        column.Name = "名称数组";
        if (checkbox) column.ControlDetail = """{"tableId":"3","pageId":"301","nameField":"name"}""";
        foreach (var page in catalog.ConfigPages) page.WhereSql = "yz_project_id=@current_yz_project_id";
        var sourcePage = catalog.ConfigPages.Single(page => page.Id == "201");
        sourcePage.IsImport = 1;
        sourcePage.IsExport = 1;
        return catalog;
    }

    private static Dictionary<string, object?> Row(string[] names) => Cell(JsonSerializer.Serialize(names));

    private static Dictionary<string, object?> Cell(string? text) => new() { ["名称数组"] = text };

    /// <summary>仅授来源 Excel 导入导出，任何额外页面权限请求使测试失败。</summary>
    private sealed class SourceExcelAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation)
        {
            Assert.Equal("201", pageId);
            Assert.Contains(operation, new[] { "import", "export" });
        }
    }
}
