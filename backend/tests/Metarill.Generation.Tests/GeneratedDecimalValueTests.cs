using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Runtime;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>执行实际生成代码中的小数筛选及原中文表头导入入口。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GeneratedDecimalValueTests
{
    private const string Namespace = "Example.GuardContract";

    [Fact]
    public async Task Generated_filters_and_excel_reject_inexact_decimal_before_writes()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-decimal");
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var catalog = Catalog();
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(root, "generated"), Namespace);
            var list = await File.ReadAllTextAsync(Path.Combine(root, "generated/frontend/pages/yzp/customer-list-101.vue"));
            Assert.Contains("},[]," + JsonSerializer.Serialize(new[] { "金额" }) + ");}", list);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            using var run = new GeneratedMutationGuardRun(assembly);
            var service = run.Service([]);
            var query = service.GetType().GetMethod("Query101", BindingFlags.Instance | BindingFlags.NonPublic)!;
            // 生成的原列表以字符串传入精确小数，复选则提交同一种文本的数组。
            foreach (var raw in new[] { "\"12345678901234567890.12345678\"", "[\"9007199254740993.5\",\"9007199254740993.51\"]" })
            {
                var exact = new PageRequest { Filters = new() { ["amount"] = JsonSerializer.Deserialize<JsonElement>(raw) } };
                Assert.NotNull(query.Invoke(service, [exact, run.Actor]));
            }
            var updateType = assembly.GetType(Namespace + ".Generated.DTOs.CustomerPage101UpdateRequest", true)!;
            var update = JsonSerializer.Deserialize("""{"id":"1","amount":"12345678901234567890.12345678"}""", updateType, JsonDefaults.Options)!;
            Assert.Equal(new Optional<decimal?>(12345678901234567890.12345678m),
                (Optional<decimal?>)updateType.GetProperty("Amount")!.GetValue(update)!);
            var input = new PageRequest { Filters = new() { ["amount"] = JsonSerializer.Deserialize<JsonElement>("1e-29") } };
            Assert.IsType<JsonException>(Assert.Throws<TargetInvocationException>(() => query.Invoke(service, [input, run.Actor])).InnerException);

            var dto = assembly.GetType(Namespace + ".Generated.DTOs.CustomerPage101ImportRequest", true)!;
            var request = JsonSerializer.Deserialize(
                """{"requestJson":[{"名称":"测试客户","金额":"12345678901234567890.123456789123456789"}]}""", dto, JsonDefaults.Options)!;
            var import = service.GetType().GetMethod("Import101Async")!;
            var failure = await Assert.ThrowsAsync<PageImportException>(async () =>
                await (Task)import.Invoke(service, [request, run.Actor, CancellationToken.None])!);
            Assert.Contains("金额", failure.Message);
            Assert.DoesNotContain("write:Insert", run.Trace);
            Assert.Contains("rollback", run.Trace);

            var rows = await ReadOriginalCsv(root);
            var parse = service.GetType().GetMethod("ParseImport101Async", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var parsed = (Task)parse.Invoke(service, [rows[0], null, run.Actor, CancellationToken.None])!;
            await parsed;
            var values = Assert.IsAssignableFrom<IReadOnlyDictionary<string, JsonElement>>(parsed.GetType().GetProperty("Result")!.GetValue(parsed));
            Assert.Equal(12345678901234567890.12345678m, values["amount"].Deserialize<decimal>(JsonDefaults.Options));
            var outOfRange = JsonSerializer.Deserialize(JsonSerializer.Serialize(new { requestJson = new[] { rows[1] } }), dto, JsonDefaults.Options)!;
            var underflow = await Assert.ThrowsAsync<PageImportException>(async () =>
                await (Task)import.Invoke(service, [outOfRange, run.Actor, CancellationToken.None])!);
            Assert.Contains("金额", underflow.Message);
            Assert.DoesNotContain("write:Insert", run.Trace);
        }
        finally
        {
            if (Directory.Exists(root)) await TestDirectoryCleanup.DeleteAsync(root, boundary);
        }
    }

    /// <summary>原文件选择回调生成实际请求行，避免夹具提前把数值转换成 JavaScript Number。</summary>
    private static async Task<JsonElement> ReadOriginalCsv(string output)
    {
        var csv = Path.Combine(output, "decimal.csv");
        await File.WriteAllTextAsync(csv, "名称,金额\r\n精确,12345678901234567890.12345678\r\n下溢,1e-29\r\n", new System.Text.UTF8Encoding(true));
        var expected = Path.Combine(output, "expected.json");
        await File.WriteAllTextAsync(expected, """[{"名称":"精确","金额":"12345678901234567890.12345678"},{"名称":"下溢","金额":"1e-29"}]""");
        var actual = Path.Combine(output, "callback.json");
        var source = NonRedundantApplicationFixture.Root();
        var start = NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("NODE_HOST_PATH") ?? "node", source);
        start.Environment["METARILL_EXCEL_DECIMAL_HEADERS"] = """["金额"]""";
        foreach (var argument in new[] { Path.Combine(source, "backend/tests/Metarill.Generation.Tests/OriginalExcelImportProbe.mjs"), source, csv, expected, actual })
            start.ArgumentList.Add(argument);
        await NonRedundantApplicationFixture.RunAsync(start);
        return JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(actual));
    }

    [Fact]
    public void Inexact_decimal_default_is_rejected_before_generated_output()
    {
        var catalog = Catalog();
        catalog.ConfigColumns.Single(column => column.ColumnName == "amount").DefaultValue = "1e-29";
        var output = Path.Combine(Path.GetTempPath(), "metarill-invalid-decimal-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(() => new CSharpGenerator().Generate(catalog, output, Namespace));
        Assert.False(Directory.Exists(output));
    }

    /// <summary>复用原项目及守卫模拟，仅添加普通小数字段和原 Excel 导入选择。</summary>
    private static MetadataCatalog Catalog()
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigPages.Single(page => page.Id == "101").IsImport = 1;
        catalog.ConfigColumns.Add(new()
        {
            Id = "906", ConfigTableId = "1", ColumnName = "amount", Name = "金额", LogicalType = "decimal"
        });
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "907", ConfigPageId = "101", ConfigColumnId = "906", IsEdit = 1, IsShow = 1,
            Extra = new() { ["isSearch"] = JsonSerializer.SerializeToElement(1) }
        });
        return catalog;
    }
}
