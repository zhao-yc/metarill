using System.Data;
using System.Data.Common;
using System.Text.Json;
using ClosedXML.Excel;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Runtime.Exports;
using Xunit;

namespace Metarill.Generation.Tests;

/// <summary>在实际生成的原下拉和单选服务中复现默认排序规则造成的名称误匹配。</summary>
public sealed class SingleNameExcelMatchTests
{
    /// <summary>原名称优先，旧唯一写法和数字单元格分别沿用旧名称和实际记录 ID。</summary>
    [Theory]
    [InlineData("list")]
    [InlineData("storedSingle")]
    [InlineData("fixedSingle")]
    [InlineData("derivedList")]
    public async Task Excel_uses_the_original_name_before_legacy_comparison(string scenario)
    {
        const string prefix = "ordinal_single";
        const string application = "Example.OrdinalSingleName";
        var derived = scenario == "derivedList";
        var fixedRead = derived || scenario == "fixedSingle";
        var catalog = CreateCatalog(prefix, scenario);
        var actor = new RuntimeActor(901, "单值原名称测试", false, catalog.YzProjectId, "5");
        var pageId = derived ? "101" : "201";
        var sourceId = derived ? "1" : "2";
        var targetId = derived ? "2" : "3";
        var source = GenerationModel.Pascal(catalog.ConfigTables.Single(table => table.Id == sourceId).TableName);
        var target = GenerationModel.Pascal(catalog.ConfigTables.Single(table => table.Id == targetId).TableName);
        var foreign = derived ? "customerId" : "targetId";
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-single-excel-exact-name");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), application);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var runtime = new SharedExcelReadTransport(assembly, application, source, actor: actor,
                pageId: pageId, authorization: new SourceImportAuthorization(actor, pageId)) { CaseInsensitiveNameEquality = true };
            var targets = new List<(long Id, string Name)>();
            if (fixedRead) runtime.Transport.QueryRows = (sql, parameters) =>
            {
                if (derived) Assert.Contains("JOIN `ordinal_single_company`", sql);
                var filter = parameters.Cast<DbParameter>().Last(parameter => parameter.ParameterName.StartsWith("filter_", StringComparison.Ordinal));
                var value = filter.Value;
                var exact = sql.Contains("=BINARY @" + filter.ParameterName, StringComparison.Ordinal);
                var comparison = exact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                var matches = targets.Where(item => value is string label ? item.Name.Equals(label, comparison) : item.Id == Convert.ToInt64(value)).ToArray();
                var rows = new DataTable();
                if (sql.StartsWith("SELECT COUNT(*)", StringComparison.Ordinal))
                {
                    rows.Columns.Add("total", typeof(long));
                    rows.Rows.Add((long)matches.Length);
                }
                else
                {
                    Assert.Equal(2, Convert.ToInt32(parameters["page_limit"].Value));
                    rows.Columns.Add("id", typeof(long));
                    foreach (var match in matches.Take(2)) rows.Rows.Add(match.Id);
                }
                return rows;
            };
            Seed(10, "North");
            Seed(11, "north");
            Seed(12, "South");
            Seed(13, " North ");
            Seed(14, "10");
            await AssertId("North", "10");
            await AssertId("north", "11");
            await AssertId(" North ", "13");
            await AssertId(" SOUTH ", "12");
            await AssertId(10, "10");
            await AssertId("10", "14");
            Seed(16, "\u00a0");
            Seed(17, "\u2007");
            Seed(18, "\u202f");
            Seed(19, "");
            await AssertId("\u00a0", "16");
            await AssertId("\u2007", "17");
            await AssertId("\u202f", "18");
            Assert.Equal(JsonValueKind.Null, (await runtime.Parse(Row(" \t")))[foreign].ValueKind);
            Assert.Equal(JsonValueKind.Null, (await runtime.Parse(Row("\u001c")))[foreign].ValueKind);
            await Assert.ThrowsAsync<PageImportException>(() => runtime.Parse(Row("\u00a0\u202f")));
            await Assert.ThrowsAsync<PageImportException>(() => runtime.Parse(Row("NORTH")));
            Seed(15, "North");
            await Assert.ThrowsAsync<PageImportException>(() => runtime.Parse(Row("North")));

            async Task AssertId(object input, string expected) => Assert.Equal(expected, (await runtime.Parse(Row(input)))[foreign].ToString());
            void Seed(long id, string name)
            {
                if (fixedRead) targets.Add((id, name));
                else
                {
                    var values = new Dictionary<string, object?> { ["Id"] = id, ["Name"] = name, ["YzProjectId"] = catalog.YzProjectId };
                    if (scenario == "storedSingle") values["Status"] = 1;
                    runtime.Add(target, values);
                }
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    /// <summary>原命名单元格缺失时留空，防止普通文本在重新导入时串到另一条关系。</summary>
    [Theory]
    [InlineData("list", "list")]
    [InlineData("list", "edit")]
    [InlineData("storedSingle", "list")]
    [InlineData("storedSingle", "edit")]
    public async Task Excel_leaves_missing_names_blank_and_keeps_actual_numeric_labels(string scenario, string exportMode)
    {
        const string application = "Example.OrdinalSingleExport";
        const long missingId = 9007199254740993L;
        const string numericName = "9007199254740993";
        var catalog = CreateCatalog("ordinal_export", scenario);
        var page = catalog.ConfigPages.Single(item => item.Id == "201");
        page.IsExport = 1;
        page.Extra["exportMethod"] = JsonSerializer.SerializeToElement(exportMode);
        catalog.ConfigColumns.Single(item => item.Id == "22").Name = "来源记录";
        var actor = new RuntimeActor(901, "单值名称导出", false, catalog.YzProjectId, "5");
        var boundary = Path.Combine(Path.GetTempPath(), "metarill-single-excel-missing-name");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), application);
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var runtime = new SharedExcelReadTransport(assembly, application, "OrdinalExportSource", actor: actor,
                authorization: new SourceExcelAuthorization(actor));
            AddTarget(10, numericName);
            AddTarget(11, null);
            AddTarget(12, "已删除名称", deleted: true);
            AddSource(21, "查无目标", missingId);
            AddSource(22, "目标名称为空", 11);
            AddSource(23, "真实数字名称", 10);
            AddSource(24, "目标已删除", 12);
            var exported = await runtime.Export();
            var writer = new ExcelPageExportService(new() { RootDirectory = Path.Combine(directory, "exports") });
            var ticket = await writer.CreateAsync(exported, actor);
            var content = await writer.OpenAsync(ticket, actor);
            await using var stream = content.Stream;
            using var workbook = new XLWorkbook(stream);
            var sheet = workbook.Worksheet(1);
            var markerIndex = exported.Headers.ToList().IndexOf("来源记录") + 1;
            var targetIndex = exported.Headers.ToList().IndexOf("客户") + 1;
            Assert.True(markerIndex > 0 && targetIndex > 0);
            Assert.Equal(4, exported.Rows.Count);
            IXLCell Cell(string marker) => Assert.Single(sheet.RowsUsed().Skip(1),
                row => row.Cell(markerIndex).GetString() == marker).Cell(targetIndex);
            var numeric = Cell("真实数字名称");
            Assert.Equal(XLDataType.Text, numeric.DataType);
            Assert.Equal(numericName, numeric.GetString());
            Assert.Equal("10", (await runtime.Parse(Row(numeric.GetString())))["targetId"].ToString());
            foreach (var marker in new[] { "查无目标", "目标名称为空", "目标已删除" })
            {
                var cell = Cell(marker);
                Assert.True(cell.IsEmpty(), $"{marker}应为空，实际值为 {cell.GetString()}。");
                Assert.Equal(JsonValueKind.Null, (await runtime.Parse(Row(cell.GetString())))["targetId"].ValueKind);
            }

            void AddSource(long id, string name, long foreignId) => runtime.Add("OrdinalExportSource",
                new Dictionary<string, object?> { ["Id"] = id, ["Name"] = name, ["TargetId"] = foreignId, ["YzProjectId"] = catalog.YzProjectId });

            void AddTarget(long id, string? name, bool deleted = false)
            {
                var values = new Dictionary<string, object?> { ["Id"] = id, ["Name"] = name, ["YzProjectId"] = catalog.YzProjectId };
                if (scenario == "storedSingle") values["Status"] = 1;
                if (deleted) values["DeleteNo"] = DateTime.UtcNow;
                runtime.Add("OrdinalExportTarget", values);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    private sealed class SourceExcelAuthorization(RuntimeActor actor) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor() => actor;

        public void RequirePagePermission(string pageId, string operation) =>
            Assert.Contains((pageId, operation), new[] { ("201", "export"), ("201", "import"), ("301", "list") });
    }

    /// <summary>同一项目发布范围内分别覆盖原实体、带导入条件单选及固定联接名称。</summary>
    private static MetadataCatalog CreateCatalog(string prefix, string scenario)
    {
        if (scenario == "derivedList")
        {
            var derived = DerivedRelationNamesTests.Catalog(prefix, parentAndForm: false);
            foreach (var page in derived.ConfigPages.Where(page => page.ConfigTableId == "1"))
                page.WhereSql = "yz_project_id=@current_yz_project_id";
            return derived;
        }
        var catalog = RelationOptionsContractTests.Catalog(prefix);
        foreach (var page in catalog.ConfigPages) page.WhereSql = "yz_project_id=@current_yz_project_id";
        var column = catalog.ConfigColumns.Single(item => item.Id == "25");
        column.Name = "客户";
        if (scenario == "list") column.ControlDetail = """{"tableId":"3","pageId":"301","nameField":"name"}""";
        else
        {
            column.ControlKind = "SelectPage";
            column.ControlDetail = """{"pageId":"301","nameField":"name","whereSql":"status=1"}""";
            catalog.ConfigColumns.Add(new() { Id = "37", ConfigTableId = "3", ColumnName = "status", LogicalType = "int32" });
            catalog.ConfigPages.Single(page => page.Id == "301").Extra["type"] = JsonSerializer.SerializeToElement(1);
            if (scenario == "fixedSingle") catalog.ConfigTables.Single(table => table.Id == "3").IsRongyu = 0;
        }
        catalog.ConfigTables.Single(table => table.Id == "2").IsRongyu = 1;
        catalog.ConfigPages.Single(page => page.Id == "201").IsImport = 1;
        return RedundantMultiNameCacheTests.Published(catalog);
    }

    private static Dictionary<string, object?> Row(object value) => new() { ["客户"] = value };

    private sealed class SourceImportAuthorization(RuntimeActor actor, string sourcePage) : IRuntimeAuthorization
    {
        public RuntimeActor RequireActor() => actor;
        public void RequirePagePermission(string pageId, string operation)
        {
            Assert.Equal(sourcePage, pageId);
            Assert.Equal("import", operation);
        }
    }
}
