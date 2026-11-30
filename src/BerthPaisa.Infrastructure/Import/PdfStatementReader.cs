// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Import;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;

namespace BerthPaisa.Infrastructure.Import;

/// <summary>
/// Extracts the text of a statement PDF (offline, with PdfPig) as positioned lines for <see cref="StatementParser"/>.
/// Only PDFs with real text are supported: scanned or "flattened" statements are refused rather than guessed with OCR.
/// </summary>
public static class PdfStatementReader
{
    public const int MaxPages = 60;

    public static IReadOnlyList<StatementLine> ReadLines(byte[] pdf)
    {
        PdfDocument doc;
        try { doc = PdfDocument.Open(pdf); }
        catch (PdfDocumentEncryptedException) { throw new SpreadsheetException("This PDF is password-protected. Save an unprotected copy from your bank's website and try again."); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new SpreadsheetException("The file isn't a readable PDF.", ex);
        }
        using (doc)
        {
            if (doc.NumberOfPages > MaxPages) throw new SpreadsheetException($"The PDF has more than {MaxPages} pages; that doesn't look like a single statement.");
            var lines = new List<StatementLine>();
            foreach (var page in doc.GetPages())
            {
                var words = page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text)).ToList();
                // Group words whose baselines are within 2.5 pt into one visual line, top of page first.
                foreach (var group in words.OrderByDescending(w => w.BoundingBox.Bottom).Aggregate(new List<List<UglyToad.PdfPig.Content.Word>>(), (acc, w) =>
                         {
                             if (acc.Count > 0 && Math.Abs(acc[^1][0].BoundingBox.Bottom - w.BoundingBox.Bottom) <= 2.5) acc[^1].Add(w);
                             else acc.Add([w]);
                             return acc;
                         }))
                {
                    var ordered = group.OrderBy(w => w.BoundingBox.Left).Select(w => new StatementWord(w.Text, w.BoundingBox.Left, w.BoundingBox.Right)).ToList();
                    lines.Add(new StatementLine(page.Number, page.Height - group[0].BoundingBox.Bottom, ordered));
                }
            }
            if (lines.Sum(l => l.Words.Count) < 20)
                throw new SpreadsheetException("This PDF has no readable text (it may be scanned or flattened). Download the statement directly from your bank's website and try again.");
            return lines;
        }
    }

    public static ParsedStatement Parse(byte[] pdf) => StatementParser.Parse(ReadLines(pdf));
}
