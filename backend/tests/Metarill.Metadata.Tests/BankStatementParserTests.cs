using System.IO.Compression;
using System.Xml.Linq;
using ClosedXML.Excel;
using Metarill.Runtime.Finance;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Metarill.Metadata.Tests;

public sealed class BankStatementParserTests
{
    [Fact]
    public void PhysicalRowsSameSecondAndLegacyFingerprintSurviveReexport()
    {
        var forward = BankStatementParser.Parse([BankImportSample.Create("C:\\folder\\账单.xlsx")]);
        var reversed = BankStatementParser.Parse([BankImportSample.Create("重导.xlsx", reverse: true, numericTime: true)]);
        Assert.Empty(forward.Errors);
        Assert.Empty(reversed.Errors);
        Assert.Equal(3, forward.Entries.Count);
        Assert.Equal("账单.xlsx", Assert.Single(forward.Files).FileName);
        Assert.Equal("00123456", forward.Entries[0].Account.AccountNo);
        Assert.Equal("00987654", forward.Entries[1].CounterpartyAccount);
        Assert.Equal(814.41m, forward.Entries[0].OpeningBalance);
        Assert.Equal(810.93m, forward.Entries[^1].Balance);
        Assert.Equal(BankImportSample.FirstFingerprint, forward.Entries[0].Fingerprint);
        Assert.Equal(forward.Entries.Select(entry => entry.Fingerprint), reversed.Entries.Select(entry => entry.Fingerprint));
        Assert.Equal(3, forward.Entries.Select(entry => entry.Fingerprint).Distinct().Count());
    }

    [Fact]
    public void LegacyJsonHashPreservesUnicodeAndEscaping()
    {
        var result = BankStatementParser.Parse([BankImportSample.Create("合成.xlsx", unicode: true)]);
        Assert.Empty(result.Errors);
        Assert.Equal("125a552161032f76086bd1f65f776827e5ce5bdef79de9026e23fd40baa50a9b", result.Entries[0].Fingerprint);
    }

    [Fact]
    public void MixedFilesKeepReportsButExcludeBrokenSheetFromWritableEntries()
    {
        var result = BankStatementParser.Parse([BankImportSample.Create("正常.xlsx"), BankImportSample.Create("断点.xlsx", lastBalance: "811.93")]);
        Assert.Equal(2, result.Files.Count);
        Assert.Equal(3, result.Entries.Count);
        Assert.Contains(result.Errors, error => error.Contains("断点.xlsx", StringComparison.Ordinal) &&
            error.Contains("第 11 行交易顺序或余额不连续", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("810.9300000000000000000000000000001", "超出 decimal(18,2)")]
    [InlineData("-", "超出 decimal(18,2)")]
    [InlineData("", "余额或累计金额不能为空")]
    [InlineData("formula", "不支持公式或错误单元格")]
    public void InvalidMoneyDoesNotRoundOrReadFormula(string value, string message)
    {
        var result = BankStatementParser.Parse([BankImportSample.Create("异常.xlsx", lastBalance: value)]);
        Assert.Empty(result.Entries);
        Assert.Contains(result.Errors, error => error.Contains(message, StringComparison.Ordinal));
    }
}

/// <summary>只使用合成银行明细，首笔指纹由原 Java FastJSON2 与 SHA-256 独立计算。</summary>
internal static class BankImportSample
{
    internal const string FirstFingerprint = "34432f72908c6eb98d0354d536a23543ea8c80312b00525aac3ecede03db1eb5";

    internal static IFormFile Create(string name, bool reverse = false, bool numericTime = false, string lastBalance = "810.93", bool unicode = false)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("活期账户明细");
        string[][] header = [["账户名称:", "测试银行账户"], ["账号:", "00123456"], ["开户机构:", "中国民生银行测试支行"], ["币种:", "人民币"],
            ["排序方式:", reverse ? "由近及远" : "由远及近"], ["借方累计笔数:", "2", "借方累计发生额:", "7.00"],
            ["贷方累计笔数:", "1", "贷方累计发生额:", "3.52"],
            ["交易时间", "交易流水号", "借方发生额", "贷方发生额", "账户余额", "凭证号", "客户附言", "对方账号", "对方账号名称", "对方开户行"]];
        string[][] entries = [
            ["2026-01-01 01:00:00", unicode ? "流水-\"\\〚🪙〛" : "00000000000000000000000000000000", "", "3.52", "817.93", "",
             unicode ? "结\t息\u2028行\u0001\u001b" : "结息", "", "", ""],
            ["2026-01-02 10:00:00", "SAME", "3.00", "", "814.93", "", "转账", "00987654", "测试收款人", "测试银行"],
            ["2026-01-02 10:00:00", "SAME", "4.00", "", lastBalance, "", "手续费", "", "", ""]];
        if (reverse) Array.Reverse(entries);
        var rows = header.Concat(entries).ToArray();
        for (var row = 0; row < rows.Length; row++)
            for (var column = 0; column < rows[row].Length; column++)
                sheet.Cell(row + 1, column + 1).SetValue(rows[row][column]);
        if (numericTime)
            for (var row = 9; row <= 11; row++)
            {
                var cell = sheet.Cell(row, 1);
                cell.SetValue(DateTime.ParseExact(cell.GetString(), "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
                cell.Style.DateFormat.Format = "yyyy-mm-dd hh:mm:ss";
            }
        if (lastBalance == "formula") sheet.Cell(11, 5).FormulaA1 = "800.93+10";

        var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        // 原银行导出可能错误声明范围 A1，物理 XML 中的明细仍须读取。
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            var sheetPart = zip.GetEntry("xl/worksheets/sheet1.xml")!;
            XDocument document;
            using (var content = sheetPart.Open()) document = XDocument.Load(content);
            var dimension = document.Root!.Element(document.Root.Name.Namespace + "dimension");
            if (dimension is null) document.Root.AddFirst(new XElement(document.Root.Name.Namespace + "dimension", new XAttribute("ref", "A1")));
            else dimension.SetAttributeValue("ref", "A1");
            using var changed = sheetPart.Open();
            changed.SetLength(0);
            document.Save(changed);
        }
        stream.Position = 0;
        return new FormFile(stream, 0, stream.Length, "files", name);
    }
}
