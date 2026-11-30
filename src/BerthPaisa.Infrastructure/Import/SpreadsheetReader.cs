// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BerthPaisa.Application.Import;
using BerthPaisa.Domain.Import;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;

namespace BerthPaisa.Infrastructure.Import;

public sealed class SpreadsheetException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Reads CSV and XLSX files into raw text tables with hard limits (threat model T4):
/// 50 MB file, 200 000 rows, 4 000 characters per cell, 300 MB total uncompressed XLSX content (zip-bomb guard).
/// Formulas are never evaluated: XLSX cells are read from their cached values only. Macro-enabled workbooks are refused.
/// </summary>
public static class SpreadsheetReader
{
    public const long MaxFileBytes = 50L * 1024 * 1024;
    public const long MaxUncompressedBytes = 300L * 1024 * 1024;
    public const int MaxColumns = 200;

    public static IReadOnlyList<string> SheetNames(string path)
    {
        GuardXlsx(path);
        using var wb = new XLWorkbook(path);
        return wb.Worksheets.Select(w => w.Name).ToList();
    }

    public static ImportFile Read(string path, string? sheet = null, bool hasHeader = true)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new SpreadsheetException("The file could not be found.");
        if (info.Length == 0) throw new SpreadsheetException("The file is empty.");
        if (info.Length > MaxFileBytes) throw new SpreadsheetException("The file is larger than 50 MB. Split it into smaller files.");
        var ext = info.Extension.ToLowerInvariant();
        var bytes = File.ReadAllBytes(path);
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        var name = info.Name;
        return ext switch
        {
            ".csv" or ".txt" => new ImportFile(name, sha, "csv", ReadCsv(bytes, hasHeader)),
            ".xlsx" => new ImportFile(name, sha, "xlsx", ReadXlsx(path, sheet, hasHeader)),
            ".pdf" => PdfFile(name, sha, bytes),
            ".xlsm" or ".xls" or ".xlsb" => throw new SpreadsheetException("Save the workbook as .xlsx (without macros) or .csv and try again."),
            _ => throw new SpreadsheetException("Choose a .csv or .xlsx file."),
        };
    }

    private static ImportFile PdfFile(string name, string sha, byte[] bytes)
    {
        var statement = PdfStatementReader.Parse(bytes);
        return new ImportFile(name, sha, "pdf", statement.ToTable(), statement);
    }

    // ---------------- CSV ----------------

    public static RawTable ReadCsv(byte[] bytes, bool hasHeader = true)
    {
        var text = Decode(bytes);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            DetectDelimiter = true,
            DetectDelimiterValues = [",", ";", "\t", "|"],
            HasHeaderRecord = false,
            BadDataFound = null,
            MissingFieldFound = null,
            IgnoreBlankLines = true,
            TrimOptions = TrimOptions.Trim,
            MaxFieldSize = ImportPlanner.MaxCellLength,
        };
        var rows = new List<IReadOnlyList<string>>();
        try
        {
            using var reader = new StringReader(text);
            using var csv = new CsvReader(reader, config);
            while (csv.Read())
            {
                var record = csv.Parser.Record ?? [];
                if (record.Length > MaxColumns) throw new SpreadsheetException($"Row {csv.Parser.Row} has more than {MaxColumns} columns.");
                rows.Add(record);
                if (rows.Count > ImportPlanner.MaxRows + 1) throw new SpreadsheetException($"The file has more than {ImportPlanner.MaxRows:N0} rows. Split it into smaller files.");
            }
        }
        catch (MaxFieldSizeException ex) { throw new SpreadsheetException($"A cell is longer than {ImportPlanner.MaxCellLength:N0} characters.", ex); }
        catch (CsvHelperException ex) { throw new SpreadsheetException("The file could not be read as CSV.", ex); }
        return ToTable(rows, hasHeader, null);
    }

    /// <summary>UTF-8 (with or without BOM) or UTF-16 with BOM; anything that is not valid UTF-8 is read as Windows-1252/Latin-1.</summary>
    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    // ---------------- XLSX ----------------

    private static void GuardXlsx(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            long total = 0;
            foreach (var e in zip.Entries)
            {
                total += e.Length;
                if (e.Length > MaxUncompressedBytes || total > MaxUncompressedBytes)
                    throw new SpreadsheetException("The workbook expands to more than 300 MB and was not opened.");
                if (e.CompressedLength > 0 && e.Length / e.CompressedLength > 200 && e.Length > 10 * 1024 * 1024)
                    throw new SpreadsheetException("The workbook is compressed suspiciously well and was not opened.");
                if (e.FullName.Equals("xl/vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                    throw new SpreadsheetException("The workbook contains macros. Save it as .xlsx without macros, or as .csv.");
            }
        }
        catch (InvalidDataException ex) { throw new SpreadsheetException("The file is not a valid .xlsx workbook.", ex); }
    }

    public static RawTable ReadXlsx(string path, string? sheet = null, bool hasHeader = true)
    {
        GuardXlsx(path);
        XLWorkbook wb;
        try { wb = new XLWorkbook(path); }
        catch (Exception ex) when (ex is not SpreadsheetException) { throw new SpreadsheetException("The workbook could not be opened.", ex); }
        using (wb)
        {
            var ws = sheet is null ? wb.Worksheets.FirstOrDefault() : wb.Worksheets.FirstOrDefault(w => w.Name == sheet);
            if (ws is null) throw new SpreadsheetException("The workbook has no worksheet with that name.");
            var used = ws.RangeUsed();
            if (used is null) return new RawTable([], [], ws.Name);
            var lastRow = used.LastRow().RowNumber();
            var firstRow = used.FirstRow().RowNumber();
            var firstCol = used.FirstColumn().ColumnNumber();
            var lastCol = used.LastColumn().ColumnNumber();
            if (lastCol - firstCol + 1 > MaxColumns) throw new SpreadsheetException($"The sheet has more than {MaxColumns} columns.");
            if (lastRow - firstRow > ImportPlanner.MaxRows) throw new SpreadsheetException($"The sheet has more than {ImportPlanner.MaxRows:N0} rows. Split it into smaller files.");
            var rows = new List<IReadOnlyList<string>>();
            for (var r = firstRow; r <= lastRow; r++)
            {
                var cells = new string[lastCol - firstCol + 1];
                for (var col = firstCol; col <= lastCol; col++)
                {
                    var s = CellText(ws.Cell(r, col));
                    if (s.Length > ImportPlanner.MaxCellLength) throw new SpreadsheetException($"Cell {ws.Cell(r, col).Address} is longer than {ImportPlanner.MaxCellLength:N0} characters.");
                    cells[col - firstCol] = s;
                }
                rows.Add(cells);
            }
            return ToTable(rows, hasHeader, ws.Name);
        }
    }

    /// <summary>Uses the stored (cached) value only, so formulas are never evaluated. Dates become ISO yyyy-MM-dd.</summary>
    private static string CellText(IXLCell cell)
    {
        var v = cell.HasFormula ? cell.CachedValue : cell.Value;
        return v.Type switch
        {
            XLDataType.Blank => "",
            XLDataType.DateTime => v.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            XLDataType.Number => v.GetNumber().ToString("0.############", CultureInfo.InvariantCulture),
            XLDataType.Boolean => v.GetBoolean() ? "TRUE" : "FALSE",
            XLDataType.Text => v.GetText(),
            XLDataType.TimeSpan => v.GetTimeSpan().ToString(),
            _ => "",
        };
    }

    private static RawTable ToTable(List<IReadOnlyList<string>> rows, bool hasHeader, string? sheet)
    {
        rows.RemoveAll(r => r.All(string.IsNullOrWhiteSpace));
        if (rows.Count == 0) return new RawTable([], [], sheet);
        var width = rows.Max(r => r.Count);
        IReadOnlyList<string> Pad(IReadOnlyList<string> r) => r.Count == width ? r : r.Concat(Enumerable.Repeat("", width - r.Count)).ToList();
        if (!hasHeader) return new RawTable(Enumerable.Range(1, width).Select(i => $"Column {i}").ToList(), rows.Select(Pad).ToList(), sheet);
        var header = Pad(rows[0]).Select((h, i) => string.IsNullOrWhiteSpace(h) ? $"Column {i + 1}" : h.Trim()).ToList();
        return new RawTable(header, rows.Skip(1).Select(Pad).ToList(), sheet);
    }
}
