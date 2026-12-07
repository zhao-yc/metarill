using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Metarill.Core.Contracts;
using Metarill.Core.Finance;
using Microsoft.AspNetCore.Http;

namespace Metarill.Runtime.Finance;

public sealed record BankStatementFile(string FileName, string SheetName, BankStatementAccount Account, int Count,
    decimal Debit, decimal Credit, string StartTime, string EndTime);

public sealed record ParsedBankStatements(IReadOnlyList<BankStatementEntry> Entries, IReadOnlyList<BankStatementFile> Files, IReadOnlyList<string> Errors);

/// <summary>解析原民生活期 XLSX，保留原始文本、余额、行标识及跨版本去重指纹。</summary>
public static partial class BankStatementParser
{
    private const int UploadLimit = 50 * 1024 * 1024;
    private const string Timestamp = "yyyy-MM-dd HH:mm:ss";
    private static readonly string[] Headers = ["交易时间", "交易流水号", "借方发生额", "贷方发生额", "账户余额", "凭证号", "客户附言", "对方账号", "对方账号名称", "对方开户行"];
    private static readonly int[] Limits = [30, 100, 30, 30, 30, 100, 1000, 100, 200, 200];
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>从物理工作簿读取，不依赖导出文件的 dimension 声明。一张表有错误就不产生该表的可写数据。</summary>
    public static ParsedBankStatements Parse(IReadOnlyList<IFormFile> uploads, CancellationToken token = default)
    {
        if (uploads.Count is < 1 or > 50) return new([], [], ["请选择 1 至 50 个 XLSX 文件"]);
        if (uploads.Sum(file => file.Length) > UploadLimit) return new([], [], ["所选文件总大小不能超过 50 MB"]);

        var entries = new List<BankStatementEntry>();
        var files = new List<BankStatementFile>();
        var errors = new List<string>();
        foreach (var upload in uploads)
        {
            token.ThrowIfCancellationRequested();
            var name = LeafName(upload.FileName);
            if (!name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || name.Length > 255 || upload.Length == 0)
            {
                errors.Add(name + "：请选择非空 XLSX 文件");
                continue;
            }
            try
            {
                using var stream = upload.OpenReadStream();
                // 原 POI 对异常压缩率做保护，读取工作表前先复核包内条目。
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
                    if (archive.Entries.Any(entry => entry.Length > 100 * 1024 && entry.CompressedLength < entry.Length / 100m))
                        throw new InvalidDataException("工作簿条目压缩率异常。");
                stream.Position = 0;
                using var workbook = new XLWorkbook(stream);
                var recognized = false;
                foreach (var sheet in workbook.Worksheets)
                {
                    var rows = sheet.RowsUsed(XLCellsUsedOptions.Contents);
                    if (!rows.Any()) continue;
                    recognized = true;
                    ParseSheet(name, sheet.Name, rows, entries, files, errors, token);
                }
                if (!recognized) errors.Add(name + "：没有可读取的工作表");
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                errors.Add(name + "：无法读取 XLSX，请确认文件未损坏、未加密");
            }
        }
        return new(entries, files, errors);
    }

    private static void ParseSheet(string file, string sheet, IEnumerable<IXLRow> rows, List<BankStatementEntry> all,
        List<BankStatementFile> summaries, List<string> errors, CancellationToken token)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        (int Count, decimal Total)? debitSummary = null, creditSummary = null;
        var hasHeader = false;
        var startErrors = errors.Count;
        var entries = new List<BankStatementEntry>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var first = Text(row.Cell(1));
                if (first.Length == 0 && row.CellsUsed(XLCellsUsedOptions.Contents).Take(2).Count() < 2) continue;
                if (hasHeader)
                {
                    if (first.Length != 0 || row.CellsUsed(XLCellsUsedOptions.Contents).Any(cell => Text(cell).Length != 0))
                        entries.Add(ParseRow(file, sheet, row, columns, ReadAccount(metadata)));
                    continue;
                }
                if (first == Headers[0])
                {
                    foreach (var cell in row.CellsUsed(XLCellsUsedOptions.Contents)) columns[Text(cell)] = cell.Address.ColumnNumber;
                    if (!Headers.All(columns.ContainsKey)) throw new BusinessRuleException("明细表头缺少必需字段");
                    hasHeader = true;
                }
                else
                {
                    var label = first.Replace('：', ':');
                    if (label == "借方累计笔数:") debitSummary = Summary(row);
                    else if (label == "贷方累计笔数:") creditSummary = Summary(row);
                    else metadata[label.Replace(":", "", StringComparison.Ordinal)] = Text(row.Cell(2));
                }
            }
            catch (BusinessRuleException error)
            {
                errors.Add($"{file} / {sheet} 第 {row.RowNumber()} 行：{error.Message}");
            }
        }

        var where = file + " / " + sheet + "：";
        if (!hasHeader) errors.Add(where + "未找到民生银行明细表头");
        if (entries.Count == 0) errors.Add(where + "没有有效交易记录");
        var debit = entries.Sum(entry => entry.Debit);
        var credit = entries.Sum(entry => entry.Credit);
        if (debitSummary is null || creditSummary is null) errors.Add(where + "缺少银行累计笔数或累计发生额");
        else if (debitSummary.Value != (entries.Count(entry => entry.Debit != 0), debit) ||
            creditSummary.Value != (entries.Count(entry => entry.Credit != 0), credit))
            errors.Add(where + "明细笔数或收支合计与银行累计值不一致");

        // 倒序导出的同秒流水也整体反转，保留实际原流水顺序以检查每笔余额。
        if (metadata.GetValueOrDefault("排序方式") == "由近及远") entries.Reverse();
        for (var index = 1; index < entries.Count; index++)
        {
            var previous = entries[index - 1];
            var current = entries[index];
            if (current.Time < previous.Time || previous.Balance != current.OpeningBalance)
                errors.Add($"{where}第 {current.SourceRow} 行交易顺序或余额不连续");
        }
        if (entries.Count != 0)
            summaries.Add(new(file, sheet, entries[0].Account, entries.Count, debit, credit, FormatTime(entries[0].Time), FormatTime(entries[^1].Time)));
        if (errors.Count == startErrors) all.AddRange(entries);
    }

    private static BankStatementEntry ParseRow(string file, string sheet, IXLRow row, Dictionary<string, int> columns, BankStatementAccount account)
    {
        var values = Headers.Select(header => Text(row.Cell(columns[header]))).ToArray();
        var timeCell = row.Cell(columns[Headers[0]]);
        if (!timeCell.TryGetValue<DateTime>(out var time) || timeCell.DataType != XLDataType.DateTime)
            if (!DateTime.TryParseExact(values[0], Timestamp, Invariant, DateTimeStyles.None, out time))
                throw new BusinessRuleException("交易时间格式错误");
        var debit = Money(values[2], blankAsZero: true);
        var credit = Money(values[3], blankAsZero: true);
        var balance = Money(values[4], blankAsZero: false);
        if ((debit == 0) == (credit == 0)) throw new BusinessRuleException("借贷发生额必须有且只有一项非零");
        if (values[1].Length == 0) throw new BusinessRuleException("缺少交易流水号");
        for (var i = 0; i < values.Length; i++)
            if (values[i].Length > Limits[i]) throw new BusinessRuleException(Headers[i] + "超过允许长度");

        string[] fields = [JsonStrings([account.BankName, account.AccountNo, account.Currency]), FormatTime(time), values[1],
            debit.ToString("F2", Invariant), credit.ToString("F2", Invariant), balance.ToString("F2", Invariant), .. values[5..]];
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonStrings(fields))));
        return new(account, time, values[1], debit, credit, balance, values[5], values[6], values[7], values[8], values[9],
            file, sheet, row.RowNumber(), fingerprint);
    }

    private static (int Count, decimal Total) Summary(IXLRow row)
    {
        if (!int.TryParse(Text(row.Cell(2)), NumberStyles.AllowLeadingSign, Invariant, out var count))
            throw new BusinessRuleException("累计笔数格式错误");
        return (count, Money(Text(row.Cell(4)), blankAsZero: false));
    }

    private static BankStatementAccount ReadAccount(Dictionary<string, string> metadata)
    {
        var name = Required(metadata, "账户名称", 200);
        var number = Required(metadata, "账号", 64);
        var branch = Required(metadata, "开户机构", 200);
        var currency = Required(metadata, "币种", 20);
        if (!branch.Contains("民生银行", StringComparison.Ordinal)) throw new BusinessRuleException("当前仅支持民生银行活期账户明细");
        return new(name, number, "中国民生银行", branch, currency);
    }

    private static string Required(Dictionary<string, string> metadata, string name, int max) =>
        metadata.TryGetValue(name, out var value) && value.Length > 0 && value.Length <= max
            ? value : throw new BusinessRuleException(name + "缺失或过长");

    /// <summary>数值取消显示格式，文本编号原样保留。拒绝公式和错误单元格。</summary>
    private static string Text(IXLCell cell)
    {
        if (cell.HasFormula || cell.DataType == XLDataType.Error)
            throw new BusinessRuleException("不支持公式或错误单元格，请导出银行原始明细");
        if (cell.DataType == XLDataType.Number)
        {
            var raw = cell.GetDouble().ToString("R", Invariant);
            if (decimal.TryParse(raw, NumberStyles.Float, Invariant, out var number) && (number != 0 || cell.GetDouble() == 0))
                return number.ToString("0.############################", Invariant);
            return raw;
        }
        return cell.GetFormattedString(Invariant).Trim();
    }

    private static decimal Money(string value, bool blankAsZero)
    {
        if (value.Length == 0) return blankAsZero ? 0m : throw new BusinessRuleException("余额或累计金额不能为空");
        const string error = "金额格式错误或超出 decimal(18,2) 精度";
        var match = DecimalInput().Match(value.Replace(",", "", StringComparison.Ordinal));
        if (!match.Success) throw new BusinessRuleException(error);
        var exponentText = match.Groups[4].Value;
        var exponent = 0;
        if (exponentText.Length > 0 && !int.TryParse(exponentText, NumberStyles.AllowLeadingSign, Invariant, out exponent))
            throw new BusinessRuleException(error);
        var integer = match.Groups[2].Value;
        var fraction = match.Groups[3].Value;
        if (integer.Length == 0 && fraction.Length == 0) throw new BusinessRuleException(error);
        var digits = (integer + fraction).TrimStart('0');
        if (digits.Length == 0) return 0m;
        var significant = digits.TrimEnd('0');
        // 先证明精确到分，再转换成 decimal，避免转换本身舍入后通过校验。
        var scale = (long)fraction.Length - exponent - (digits.Length - significant.Length);
        if (scale > 2 || significant.Length - scale > 16) throw new BusinessRuleException(error);
        return decimal.Parse(match.Groups[1].Value + significant + "e" + (-scale).ToString(Invariant), NumberStyles.Float, Invariant);
    }

    [GeneratedRegex(@"\A([+-]?)([0-9]*)(?:\.([0-9]*))?(?:[eE]([+-]?[0-9]+))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalInput();

    private static string FormatTime(DateTime time) => time.ToString(Timestamp, Invariant);

    private static string LeafName(string name)
    {
        var path = name.Replace('\\', '/');
        return path[(path.LastIndexOf('/') + 1)..];
    }

    /// <summary>固定旧 FastJSON2 字符串数组的紧凑格式，以免切换语言后为同一流水生成新指纹。</summary>
    private static string JsonStrings(IReadOnlyList<string> values)
    {
        var buffer = new StringBuilder("[");
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0) buffer.Append(',');
            buffer.Append('"');
            foreach (var ch in values[i])
            {
                buffer.Append(ch switch
                {
                    '"' => "\\\"", '\\' => "\\\\", '\b' => "\\b", '\f' => "\\f", '\n' => "\\n",
                    '\r' => "\\r", '\t' => "\\t", < ' ' => "\\u" + ((int)ch).ToString("x4", Invariant), _ => ch.ToString()
                });
            }
            buffer.Append('"');
        }
        return buffer.Append(']').ToString();
    }
}
