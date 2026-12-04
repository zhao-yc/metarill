using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Runtime;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>执行实际生成代码中的小数筛选及原中文表头导入入口。</summary>
[Collection(StandaloneProcessBudgetCollection.Name)]
public sealed class GeneratedDecimalValueTests
{
    private const string Namespace = "Example.GuardContract";

    [Fact]
    public async Task Generated_redundant_mutations_return_and_publish_the_persisted_decimal()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-persisted-decimal");
        var output = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var catalog = Catalog();
        catalog.ConfigTables.Single().IsRongyu = 1;
        catalog.ConfigPages.Single().IsCopy = 1;
        catalog.ConfigColumns.Single(column => column.ColumnName == "amount").ColumnType = "decimal(12,2)";
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(output, "generated"), Namespace);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(output);
            var amount = assembly.GetType(Namespace + ".Generated.Entities.Customer", true)!.GetProperty("Amount")!;
            using var run = new GeneratedMutationGuardRun(assembly);
            run.SeedRow = row => amount.SetValue(row, 4.56m);
            // 只模拟数据库列返回的物理值。生成事务、投影和观察器保持真实执行。
            run.SeedMutationResult = row =>
            {
                Assert.NotNull(run.Session.CurrentTransaction);
                amount.SetValue(row, amount.GetValue(row) is decimal number
                    ? decimal.Round(number, 2, MidpointRounding.AwayFromZero)
                    : null);
            };
            var observer = new DecimalObserver(run.Trace);
            var service = run.Service([], [observer]);
            foreach (var (operation, body, persisted) in new[]
            {
                (RecordMutationOperation.Create, """{"name":"样本","amount":1.235}""", (decimal?)1.24m),
                (RecordMutationOperation.Update, """{"id":"1","amount":-2.345}""", -2.35m),
                (RecordMutationOperation.Update, """{"id":"1","amount":null}""", null),
                (RecordMutationOperation.Copy, "{}", 4.56m)
            })
            {
                run.Trace.Clear();
                var receipt = await run.Invoke(service, operation, run.Request(operation, body));
                Assert.Equal(persisted, (decimal?)receipt!.GetType().GetProperty("Amount")!.GetValue(receipt));
                Assert.Equal(persisted, Assert.Single(observer.Values));
                Assert.True(run.Trace.FindIndex(item => item.StartsWith("write:", StringComparison.Ordinal)) <
                    run.Trace.IndexOf("read:PersistedChange"));
                Assert.True(run.Trace.IndexOf("read:PersistedChange") < run.Trace.IndexOf("observe:decimal"));
                Assert.Contains("commit", run.Trace);
                observer.Values.Clear();
            }

            run.Trace.Clear();
            var import = run.Request(RecordMutationOperation.Import, """{"requestJson":[{"名称":"导入样本","金额":"7.895"}]}""");
            await run.Invoke(service, RecordMutationOperation.Import, import);
            Assert.Equal(7.90m, Assert.Single(observer.Values));
            Assert.Contains("commit", run.Trace);
            observer.Values.Clear();

            run.Trace.Clear();
            run.SeedMutationResult = _ => throw new IOException("合成的持久值读取失败。");
            var failed = run.Request(RecordMutationOperation.Update, """{"id":"1","amount":3.995}""");
            await Assert.ThrowsAsync<IOException>(() => run.Invoke(service, RecordMutationOperation.Update, failed));
            Assert.Contains("rollback", run.Trace);
            Assert.DoesNotContain("commit", run.Trace);
            Assert.Empty(observer.Values);
        }
        finally
        {
            if (Directory.Exists(output)) await TestDirectoryCleanup.DeleteAsync(output, boundary);
        }
    }

    private sealed class DecimalObserver(List<string> trace) : IRecordMutationObserver
    {
        internal List<decimal?> Values { get; } = [];

        public Task BeforeCommitAsync(RecordMutationContext context, CancellationToken cancellationToken = default)
        {
            Values.Add((decimal?)context.SubmittedFields["amount"]);
            trace.Add("observe:decimal");
            return Task.CompletedTask;
        }
    }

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
            Assert.Contains("},[]," + JsonSerializer.Serialize(new[] { "金额" }) + ",[],false,true,current);}", list);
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

    /// <summary>从原 CSV 回调到生成覆盖入口，执行实际匹配谓词以区分相邻长整数。</summary>
    [Fact]
    public async Task Generated_overwrite_matches_adjacent_integer_cells_by_exact_numeric_value()
    {
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-generated-integer");
        var root = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        var catalog = GeneratorTests.Catalog();
        var page = catalog.ConfigPages.Single();
        page.IsImport = 1;
        page.Extra["importMethod"] = JsonSerializer.SerializeToElement("OverWriteByFirstColumn");
        catalog.ConfigColumns.Add(new() { Id = "908", ConfigTableId = "1", ColumnName = "serial_no", Name = "编号", LogicalType = "int64", SortNo = -100 });
        catalog.ConfigPageColumns.Add(new() { Id = "909", ConfigPageId = "101", ConfigColumnId = "908", IsEdit = 1, IsShow = 1, SortNo = -100 });

        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(root, "generated"), Namespace);
            var list = await File.ReadAllTextAsync(Path.Combine(root, "generated/frontend/pages/yzp/customer-list-101.vue"));
            Assert.Contains("data:writeBody ? writeBody(parentId) : {parentId,requestJson:importData}", list);
            Assert.Contains("},[],[]," + JsonSerializer.Serialize(new[] { "编号" }) + ",false,true,current);}", list);

            var payload = await ReadOriginalCsv(root, "编号,名称\r\n9007199254740992,甲\r\n9007199254740993,乙\r\n9223372036854775808,溢出\r\n",
                """[{"编号":9007199254740992,"名称":"甲"},{"编号":9007199254740993,"名称":"乙"},{"编号":9223372036854775808,"名称":"溢出"}]""", ["编号"]);
            var rows = payload.GetProperty("requestJson");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(root);
            var entityType = assembly.GetType(Namespace + ".Generated.Entities.Customer", true)!;
            var id = entityType.GetProperty("Id")!;
            var serial = entityType.GetProperty("SerialNo")!;
            var name = entityType.GetProperty("Name")!;
            var dto = assembly.GetType(Namespace + ".Generated.DTOs.CustomerPage101ImportRequest", true)!;
            object Request(JsonElement row) => JsonSerializer.Deserialize(JsonSerializer.Serialize(new { requestJson = new[] { row } }), dto, JsonDefaults.Options)!;
            const long first = 9007199254740992, second = 9007199254740993;

            for (var index = 0; index < 2; index++)
            {
                var key = index == 0 ? first : second;
                Assert.Equal(key, rows[index].GetProperty("编号").GetInt64());
                using var run = new GeneratedMutationGuardRun(assembly);
                run.SeedRow = row => { id.SetValue(row, 1L); serial.SetValue(row, key); name.SetValue(row, "之前"); };
                var matches = new List<bool[]>();
                run.ObserveWhere = predicate =>
                {
                    if (predicate.Body is not BinaryExpression { Left: MemberExpression { Member.Name: "SerialNo" } }) return;
                    var predicateDelegate = predicate.Compile();
                    matches.Add([Matches(first), Matches(second)]);
                    bool Matches(long candidate)
                    {
                        var row = Activator.CreateInstance(entityType)!;
                        serial.SetValue(row, candidate);
                        return (bool)predicateDelegate.DynamicInvoke(row)!;
                    }
                };
                await run.Invoke(run.Service([]), RecordMutationOperation.Import, Request(rows[index]));
                Assert.Equal(new[] { index == 0, index == 1 }, Assert.Single(matches));
                Assert.Contains("write:Update", run.Trace);
            }

            using var invalid = new GeneratedMutationGuardRun(assembly);
            Assert.Equal("9223372036854775808", rows[2].GetProperty("编号").GetRawText());
            await Assert.ThrowsAsync<PageImportException>(() => invalid.Invoke(invalid.Service([]), RecordMutationOperation.Import, Request(rows[2])));
            Assert.DoesNotContain("write:Update", invalid.Trace);
            Assert.Contains("rollback", invalid.Trace);
        }
        finally
        {
            if (Directory.Exists(root)) await TestDirectoryCleanup.DeleteAsync(root, boundary);
        }
    }

    /// <summary>原文件选择回调生成实际请求行，避免夹具提前把数值转换成 JavaScript Number。</summary>
    private static Task<JsonElement> ReadOriginalCsv(string output) => ReadOriginalCsv(output,
        "名称,金额\r\n精确,12345678901234567890.12345678\r\n下溢,1e-29\r\n",
        """[{"名称":"精确","金额":"12345678901234567890.12345678"},{"名称":"下溢","金额":"1e-29"}]""");

    private static async Task<JsonElement> ReadOriginalCsv(string output, string csvText, string expectedJson, string[]? integers = null)
    {
        var csv = Path.Combine(output, "decimal.csv");
        await File.WriteAllTextAsync(csv, csvText, new System.Text.UTF8Encoding(true));
        var expected = Path.Combine(output, "expected.json");
        await File.WriteAllTextAsync(expected, expectedJson);
        var actual = Path.Combine(output, "callback.json");
        var source = NonRedundantApplicationFixture.Root();
        var start = NonRedundantApplicationFixture.Start(Environment.GetEnvironmentVariable("NODE_HOST_PATH") ?? "node", source);
        if (integers is null) start.Environment["METARILL_EXCEL_DECIMAL_HEADERS"] = """["金额"]""";
        else start.Environment["METARILL_EXCEL_INTEGER_HEADERS"] = JsonSerializer.Serialize(integers);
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
