// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Text;
using BerthPaisa.Application.Reports;
using BerthPaisa.Branding;
using BerthPaisa.Domain.Money;
using BerthPaisa.Infrastructure.IO;
using ClosedXML.Excel;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

namespace BerthPaisa.Infrastructure.Export;

public enum ExportFormat { Csv, Xlsx, Pdf }

/// <summary>
/// Writes reports to CSV, XLSX or PDF. Every file starts with the report title, the included profiles, the period and the
/// generation time. Text cells that a spreadsheet would treat as a formula are neutralised (threat model T5).
/// Files are written atomically: a partial file never replaces an existing one.
/// </summary>
public static class ReportExporter
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static void Export(Report report, ExportFormat format, string path)
    {
        var bytes = format switch
        {
            ExportFormat.Csv => ToCsv(report),
            ExportFormat.Xlsx => ToXlsx(report),
            ExportFormat.Pdf => ToPdf(report),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        AtomicFile.WriteAllBytes(path, bytes);
    }

    public static string Extension(ExportFormat f) => f switch { ExportFormat.Csv => ".csv", ExportFormat.Xlsx => ".xlsx", _ => ".pdf" };

    private static IEnumerable<string> HeaderLines(Report r) =>
    [
        r.Title,
        $"Profiles: {r.ScopeLabel}",
        $"Period: {r.PeriodLabel}",
        $"Generated: {r.GeneratedUtc.ToLocalTime().ToString("MMM d, yyyy h:mm tt", Us)}",
        $"{Brand.AppName} · {Brand.CreatorLine} · {Brand.CopyrightNotice}",
    ];

    /// <summary>Prefixes text that begins with a formula trigger (= + - @ tab CR) with an apostrophe.</summary>
    public static string NeutraliseFormula(string s) => s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + s : s;

    // ---------------- CSV ----------------

    public static byte[] ToCsv(Report r)
    {
        var sb = new StringBuilder();
        foreach (var line in HeaderLines(r)) AppendRow(sb, [line]);
        sb.Append("\r\n");
        foreach (var s in r.Sections)
        {
            if (s.Title is not null) AppendRow(sb, [s.Title]);
            AppendRow(sb, s.Columns.Select(c => c.Header));
            foreach (var row in s.Rows) AppendRow(sb, row.Select((v, i) => CsvValue(v, s.Columns[i].Kind)));
            if (s.Totals is not null) AppendRow(sb, s.Totals.Select((v, i) => CsvValue(v, s.Columns[i].Kind)));
            sb.Append("\r\n");
        }
        foreach (var n in r.Notes) AppendRow(sb, [n]);
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    private static string CsvValue(object? v, ColumnKind kind) => v switch
    {
        null => "",
        decimal d when kind == ColumnKind.Percent => (d * 100m).ToString("0.##", CultureInfo.InvariantCulture) + "%",
        decimal d => d.ToString("0.00", CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => NeutraliseFormula(v.ToString() ?? ""),
    };

    private static void AppendRow(StringBuilder sb, IEnumerable<string> cells)
    {
        sb.Append(string.Join(',', cells.Select(c => c.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + c.Replace("\"", "\"\"") + "\"" : c)));
        sb.Append("\r\n");
    }

    // ---------------- XLSX ----------------

    public static byte[] ToXlsx(Report r)
    {
        using var wb = new XLWorkbook();
        wb.Properties.Author = Brand.CreatorLine;
        wb.Properties.Title = r.Title;
        var ws = wb.AddWorksheet(SheetName(r.Title));
        var row = 1;
        foreach (var (line, i) in HeaderLines(r).Select((l, i) => (l, i)))
        {
            ws.Cell(row, 1).SetValue(line);
            if (i == 0) ws.Cell(row, 1).Style.Font.SetBold(true).Font.SetFontSize(14);
            row++;
        }
        row++;
        foreach (var s in r.Sections)
        {
            if (s.Title is not null) { ws.Cell(row, 1).SetValue(s.Title); ws.Cell(row, 1).Style.Font.SetBold(true); row++; }
            for (var c = 0; c < s.Columns.Count; c++)
            {
                ws.Cell(row, c + 1).SetValue(s.Columns[c].Header);
                ws.Cell(row, c + 1).Style.Font.SetBold(true).Fill.SetBackgroundColor(XLColor.FromHtml("#EEF2F7"));
            }
            row++;
            foreach (var data in s.Rows) { WriteXlsxRow(ws, row++, data, s.Columns); }
            if (s.Totals is not null) { WriteXlsxRow(ws, row, s.Totals, s.Columns); ws.Row(row).Style.Font.SetBold(true); row++; }
            row++;
        }
        foreach (var n in r.Notes) ws.Cell(row++, 1).SetValue(n);
        ws.Columns().AdjustToContents(1, row, 8, 60);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void WriteXlsxRow(IXLWorksheet ws, int row, IReadOnlyList<object?> data, IReadOnlyList<ReportColumn> cols)
    {
        for (var c = 0; c < data.Count; c++)
        {
            var cell = ws.Cell(row, c + 1);
            switch (data[c])
            {
                case null: break;
                case decimal d:
                    cell.SetValue(d);
                    cell.Style.NumberFormat.Format = cols[c].Kind == ColumnKind.Percent ? "0.0%" : "$#,##0.00;[Red]-$#,##0.00";
                    break;
                case int i: cell.SetValue(i); break;
                case DateOnly d:
                    cell.SetValue(d.ToDateTime(TimeOnly.MinValue));
                    cell.Style.DateFormat.Format = "yyyy-mm-dd";
                    break;
                // SetValue(string) stores text, never a formula, so no neutralising is needed here.
                default: cell.SetValue(data[c]!.ToString()); break;
            }
        }
    }

    private static string SheetName(string title)
    {
        var s = new string(title.Where(ch => ch is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\')).ToArray());
        return s.Length > 31 ? s[..31] : s.Length == 0 ? "Report" : s;
    }

    // ---------------- PDF ----------------

    private static readonly Lock FontLock = new();
    private static bool _fontsReady;

    internal static void EnsureFonts()
    {
        lock (FontLock)
        {
            if (_fontsReady) return;
            PdfSharp.Fonts.GlobalFontSettings.FontResolver ??= new SystemFontResolver();
            _fontsReady = true;
        }
    }

    /// <summary>Every family resolves to Segoe UI (or Arial) regular/bold from the Windows font folder; fonts are embedded in the PDF.</summary>
    private sealed class SystemFontResolver : PdfSharp.Fonts.IFontResolver
    {
        private static readonly string Dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

        private static string? Pick(params string[] files) => files.Select(f => Path.Combine(Dir, f)).FirstOrDefault(File.Exists);

        private static readonly Lazy<string> Regular = new(() => Pick("segoeui.ttf", "arial.ttf")
            ?? throw new InvalidOperationException("No system font (Segoe UI or Arial) was found for PDF export."));
        private static readonly Lazy<string> Bold = new(() => Pick("segoeuib.ttf", "arialbd.ttf") ?? Regular.Value);

        public PdfSharp.Fonts.FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(isBold ? "bp-bold" : "bp-regular");

        public byte[] GetFont(string faceName) => File.ReadAllBytes(faceName == "bp-bold" ? Bold.Value : Regular.Value);
    }

    public static byte[] ToPdf(Report r)
    {
        EnsureFonts();
        var doc = new Document();
        doc.Info.Title = r.Title;
        doc.Info.Author = Brand.CreatorLine;
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Segoe UI";
        normal.Font.Size = 9;
        var sec = doc.AddSection();
        sec.PageSetup.PageFormat = PageFormat.Letter;
        var wide = r.Sections.Any(s => s.Columns.Count > 5);
        if (wide) sec.PageSetup.Orientation = Orientation.Landscape;
        sec.PageSetup.LeftMargin = sec.PageSetup.RightMargin = Unit.FromCentimeter(1.6);
        sec.PageSetup.TopMargin = sec.PageSetup.BottomMargin = Unit.FromCentimeter(1.6);
        var footer = sec.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 7;
        footer.AddText($"{Brand.AppName} · {Brand.CreatorLine} · {Brand.CopyrightNotice} · Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();

        var title = sec.AddParagraph(r.Title);
        title.Format.Font.Size = 16;
        title.Format.Font.Bold = true;
        foreach (var line in HeaderLines(r).Skip(1).Take(3))
        {
            var p = sec.AddParagraph(line);
            p.Format.Font.Size = 8.5;
            p.Format.Font.Color = Colors.DimGray;
        }
        var pageWidth = (wide ? Unit.FromInch(11) : Unit.FromInch(8.5)) - Unit.FromCentimeter(3.2);

        foreach (var s in r.Sections)
        {
            sec.AddParagraph().Format.SpaceBefore = Unit.FromPoint(6);
            if (s.Title is not null)
            {
                var h = sec.AddParagraph(s.Title);
                h.Format.Font.Bold = true;
                h.Format.Font.Size = 11;
                h.Format.SpaceAfter = Unit.FromPoint(4);
            }
            var table = sec.AddTable();
            table.Borders.Bottom.Width = 0.25;
            table.Borders.Color = Colors.LightGray;
            var weights = s.Columns.Select(c => c.Kind == ColumnKind.Text ? 2.0 : 1.0).ToList();
            var unit = pageWidth.Point / weights.Sum();
            foreach (var (c, w) in s.Columns.Zip(weights))
            {
                var col = table.AddColumn(Unit.FromPoint(unit * w));
                col.Format.Alignment = c.Kind is ColumnKind.Text ? ParagraphAlignment.Left : ParagraphAlignment.Right;
            }
            var head = table.AddRow();
            head.HeadingFormat = true;
            head.Format.Font.Bold = true;
            head.Shading.Color = Color.FromRgb(0xEE, 0xF2, 0xF7);
            for (var i = 0; i < s.Columns.Count; i++) head.Cells[i].AddParagraph(s.Columns[i].Header);
            foreach (var data in s.Rows) AddPdfRow(table, data, s.Columns, bold: false);
            if (s.Totals is not null) AddPdfRow(table, s.Totals, s.Columns, bold: true);
            if (s.Rows.Count == 0) { var empty = table.AddRow(); empty.Cells[0].AddParagraph("Nothing recorded."); }
        }
        foreach (var n in r.Notes)
        {
            var p = sec.AddParagraph(n);
            p.Format.Font.Size = 7.5;
            p.Format.Font.Color = Colors.DimGray;
            p.Format.SpaceBefore = Unit.FromPoint(4);
        }

        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        using var ms = new MemoryStream();
        renderer.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }

    private static void AddPdfRow(Table table, IReadOnlyList<object?> data, IReadOnlyList<ReportColumn> cols, bool bold)
    {
        var row = table.AddRow();
        row.Format.Font.Bold = bold;
        for (var i = 0; i < data.Count && i < cols.Count; i++)
            row.Cells[i].AddParagraph(data[i] switch
            {
                null => "",
                decimal d when cols[i].Kind == ColumnKind.Percent => MoneyMath.FormatPercent(d, 1),
                decimal d => MoneyMath.Format(d),
                DateOnly d => d.ToString("MMM d, yyyy", Us),
                var v => v.ToString() ?? "",
            });
    }
}
