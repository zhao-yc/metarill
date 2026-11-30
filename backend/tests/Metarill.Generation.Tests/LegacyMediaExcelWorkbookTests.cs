using System.Reflection;
using System.Text.Json;
using ClosedXML.Excel;
using Metarill.Core.Contracts;
using Metarill.Core.Exports;
using Metarill.Core.Persistence;
using Metarill.Runtime.Exports;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class LegacyMediaExcelWorkbookTests
{
    private const string Photo = "https://assets.example.invalid/album/cover.png?size=200";
    private const string Document = "/uploads/specification.pdf?download=1";
    private const string FormulaText = "=HYPERLINK(\"https://example.invalid\",\"链接\")";

    /// <summary>由真实生成的列表和详情服务写出工作簿，再将读回的地址交给原标准导入。</summary>
    [Theory]
    [InlineData(1, "list", "OnlyNew")]
    [InlineData(0, "edit", "OverWriteByFirstColumn")]
    public async Task Original_media_workbooks_use_first_url_and_accept_exported_text(int storage, string exportMode, string importMode)
    {
        var catalog = GeneratorTests.Catalog();
        catalog.ConfigTables[0].IsRongyu = storage;
        var page = catalog.ConfigPages.Single();
        catalog.ConfigColumns.Single(column => column.ColumnName == "name").SortNo = -10;
        // 页面把名称显示在媒体字段之后，工作簿首列仍按表级顺序匹配。
        catalog.ConfigPageColumns.Single(column => column.ConfigColumnId == "12").SortNo = 90;
        catalog.ConfigPageColumns.Single(column => column.ConfigColumnId == "13").IsEdit = 0;
        var project = catalog.ConfigColumns.Single(column => column.ColumnName == "yz_project_id");
        project.Name = "项目";
        project.SortNo = 10;
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "115", ConfigPageId = page.Id, ConfigColumnId = project.Id, IsEdit = 0, IsShow = 1,
            Extra = new() { ["isInEdit"] = JsonSerializer.SerializeToElement(1) }
        });
        catalog.ConfigColumns.Add(new()
        {
            Id = "22", ConfigTableId = "1", ColumnName = "detail_note", Name = "详情补充", LogicalType = "text", SortNo = -7
        });
        catalog.ConfigPageColumns.Add(new()
        {
            Id = "122", ConfigPageId = page.Id, ConfigColumnId = "22", IsEdit = 1, IsShow = 0, SortNo = -15,
            Extra = new() { ["isReadOnly"] = JsonSerializer.SerializeToElement(1) }
        });
        page.IsExport = page.IsImport = 1;
        page.Extra["exportMethod"] = JsonSerializer.SerializeToElement(exportMode);
        page.Extra["importMethod"] = JsonSerializer.SerializeToElement(importMode);
        var fields = new (string Id, string Column, string Title, string Kind)[]
        {
            ("16", "photo", "图片", "Image"),
            ("17", "attachment", "上传", "Upload"),
            ("18", "gallery", "多图", "MultiImage"),
            ("19", "invalid_upload", "历史空附件", "Upload"),
            ("20", "formula_photo", "原图片文本", "Image"),
            ("21", "empty_photo", "空图片", "Image")
        };
        foreach (var (id, name, title, kind) in fields)
        {
            catalog.ConfigColumns.Add(new()
            {
                Id = id, ConfigTableId = "1", ColumnName = name, Name = title, LogicalType = "text", ControlKind = kind,
                SortNo = name == "photo" ? -5 : 0
            });
            catalog.ConfigPageColumns.Add(new()
            {
                Id = "1" + id, ConfigPageId = page.Id, ConfigColumnId = id, IsEdit = 1, IsShow = 1
            });
        }

        var boundary = Path.Combine(Path.GetTempPath(), "mtme");
        var directory = Path.Combine(boundary, Guid.NewGuid().ToString("N"));
        try
        {
            new CSharpGenerator().Generate(catalog, Path.Combine(directory, "generated"), "Example.GuardContract");
            var assembly = await GeneratedRelationOptionsMySqlTests.BuildGenerated(directory);
            using var run = new GeneratedMutationGuardRun(assembly);
            const string gallery = """[{"url":"/uploads/one.png"},{"url":"/uploads/two.png"}]""";
            run.SeedRow = entity =>
            {
                var type = entity.GetType();
                type.GetProperty("Id")!.SetValue(entity, 1L);
                type.GetProperty("Name")!.SetValue(entity, "附件样本");
                type.GetProperty("YzProjectId")!.SetValue(entity, 100L);
                type.GetProperty("Remark")!.SetValue(entity, "仅限列表");
                type.GetProperty("DetailNote")!.SetValue(entity, "仅限详情");
                type.GetProperty("Photo")!.SetValue(entity, Media(Photo));
                type.GetProperty("Attachment")!.SetValue(entity, Media(Document));
                type.GetProperty("Gallery")!.SetValue(entity, gallery);
                type.GetProperty("InvalidUpload")!.SetValue(entity, """[{"name":"没有首项地址"},{"url":"/uploads/not-first.pdf"}]""");
                type.GetProperty("FormulaPhoto")!.SetValue(entity, Media(FormulaText));
                type.GetProperty("EmptyPhoto")!.SetValue(entity, "历史空值");
            };
            var observer = new UpdatedMedia();
            var service = run.Service([], [observer]);
            var export = await (Task<PageExportRequest>)service.GetType().GetMethod("Export101Async")!
                .Invoke(service, [new PageRequest(), run.Actor, 10, CancellationToken.None])!;
            var exports = new ExcelPageExportService(new() { RootDirectory = Path.Combine(directory, "storage") });
            var ticket = await exports.CreateAsync(export, run.Actor);
            var content = await exports.OpenAsync(ticket, run.Actor);
            await using var stream = content.Stream;
            using var workbook = new XLWorkbook(stream);
            var sheet = workbook.Worksheet(1);
            string[] expectedHeaders = exportMode == "list"
                ? ["名称", "图片", "上传", "空图片", "原图片文本", "多图", "历史空附件", "备注", "项目"]
                : ["名称", "详情补充", "图片", "上传", "空图片", "原图片文本", "多图", "历史空附件", "项目"];
            Assert.Equal(expectedHeaders, export.Headers);
            Assert.Equal(expectedHeaders, sheet.Row(1).CellsUsed().Select(cell => cell.GetString()).ToArray());
            Assert.Equal("附件样本", sheet.Cell(2, 1).GetString());
            if (exportMode == "edit") Assert.Equal("仅限详情", sheet.Cell(2, 2).GetString());
            IXLCell Cell(string title) => sheet.Cell(2, export.Headers.ToList().IndexOf(title) + 1);
            Assert.Equal(Photo, Cell("图片").GetString());
            Assert.Equal(Document, Cell("上传").GetString());
            Assert.Equal(gallery, Cell("多图").GetString());
            Assert.True(Cell("历史空附件").IsEmpty());
            Assert.True(Cell("空图片").IsEmpty());
            Assert.Equal(FormulaText, Cell("原图片文本").GetString());
            Assert.False(Cell("原图片文本").HasFormula);
            Assert.False(Cell("图片").HasHyperlink);

            var display = exportMode == "list" ? "备注" : "详情补充";
            var row = new Dictionary<string, string>
            {
                ["名称"] = Cell("名称").GetString(), ["图片"] = Cell("图片").GetString(),
                ["上传"] = Cell("上传").GetString(), ["多图"] = Cell("多图").GetString(),
                [display] = Cell(display).GetString(), ["项目"] = Cell("项目").GetString()
            };
            Assert.Equal("100", row["项目"]);
            Task ImportRow() => run.Invoke(service, RecordMutationOperation.Import,
                run.Request(RecordMutationOperation.Import, JsonSerializer.Serialize(new { requestJson = new[] { row } })));
            await ImportRow();
            var saved = Assert.Single(observer.Written);
            Assert.Equal(importMode == "OnlyNew", saved.IsCreate);
            AssertMedia(saved.SubmittedFields["photo"], Photo, "cover.png", "png");
            AssertMedia(saved.SubmittedFields["attachment"], Document, "specification.pdf", "pdf");
            Assert.Equal(gallery, saved.SubmittedFields["gallery"]);
            var readOnlyField = exportMode == "list" ? "remark" : "detail_note";
            AssertDisplayDoesNotWrite(saved);

            observer.Written.Clear();
            row["项目"] = "9007199254740993";
            await ImportRow();
            AssertDisplayDoesNotWrite(Assert.Single(observer.Written));

            // 新增观察者收到整个已保存实体，更新观察者只收到实际提交的字段。
            void AssertDisplayDoesNotWrite(RecordMutationContext mutation)
            {
                Assert.Equal(run.Actor.ProjectId, mutation.ProjectId);
                if (mutation.IsCreate)
                {
                    Assert.Null(mutation.SubmittedFields[readOnlyField]);
                    Assert.Equal(100L, mutation.SubmittedFields["yz_project_id"]);
                }
                else
                {
                    Assert.DoesNotContain(readOnlyField, mutation.SubmittedFields.Keys);
                    Assert.DoesNotContain("yz_project_id", mutation.SubmittedFields.Keys);
                }
            }

            observer.Written.Clear();
            row[exportMode == "list" ? "详情补充" : "备注"] = "另一用途的标题";
            var unknown = await Assert.ThrowsAsync<PageImportException>(ImportRow);
            Assert.Equal(PageImportError.UnknownHeader, unknown.Code);
            Assert.Empty(observer.Written);

            var duplicate = run.Request(RecordMutationOperation.Import,
                """{"requestJson":[{"名称":"附件样本","项目":"100","项目":"200"}]}""");
            var repeated = await Assert.ThrowsAsync<PageImportException>(() => run.Invoke(service, RecordMutationOperation.Import, duplicate));
            Assert.Equal(PageImportError.DuplicateHeader, repeated.Code);
            Assert.Empty(observer.Written);

            if (importMode == "OverWriteByFirstColumn")
            {
                observer.Written.Clear();
                var invalid = run.Request(RecordMutationOperation.Import,
                    """{"requestJson":[{"名称":"附件样本","图片":"javascript:alert(1)"}]}""");
                var error = await Assert.ThrowsAsync<PageImportException>(() => run.Invoke(service, RecordMutationOperation.Import, invalid));
                Assert.Equal(PageImportError.Array, error.Code);
                Assert.Equal("图片", error.ColumnName);
                Assert.Empty(observer.Written);
            }
        }
        finally { await TestDirectoryCleanup.DeleteAsync(directory, boundary); }
    }

    private static string Media(string firstUrl) => JsonSerializer.Serialize(new[]
    {
        new { url = firstUrl, name = "原文件名" },
        new { url = "/uploads/hidden-second-file", name = "第二个文件" }
    });

    private static void AssertMedia(object? stored, string expectedUrl, string expectedName, string expectedExtension)
    {
        using var document = JsonDocument.Parse(Assert.IsType<string>(stored));
        var file = Assert.Single(document.RootElement.EnumerateArray());
        Assert.Equal(expectedUrl, file.GetProperty("url").GetString());
        Assert.Equal(expectedName, file.GetProperty("name").GetString());
        Assert.Equal(expectedExtension, file.GetProperty("extname").GetString());
    }

    private sealed class UpdatedMedia : IRecordMutationObserver
    {
        public List<RecordMutationContext> Written { get; } = [];

        public Task BeforeCommitAsync(RecordMutationContext mutation, CancellationToken cancellationToken = default)
        {
            Written.Add(mutation);
            return Task.CompletedTask;
        }
    }
}
