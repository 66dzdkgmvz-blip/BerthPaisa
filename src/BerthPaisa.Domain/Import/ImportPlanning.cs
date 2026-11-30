// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using BerthPaisa.Domain.Ledger;

namespace BerthPaisa.Domain.Import;

/// <summary>A parsed spreadsheet: header names and rows of raw text cells (already size-checked by the reader).</summary>
public sealed record RawTable(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows, string? SheetName = null);

public enum AmountMode
{
    /// <summary>One signed amount column; negative = money out.</summary>
    Signed,
    /// <summary>One amount column where positive values are money out (typical of credit-card exports).</summary>
    SignedInverted,
    /// <summary>Separate debit (money out) and credit (money in) columns.</summary>
    DebitCredit,
}

/// <summary>Column indexes are 0-based positions in <see cref="RawTable.Headers"/>; null = not mapped.</summary>
public sealed record ImportMapping(
    int DateColumn,
    AmountMode AmountMode,
    int? AmountColumn,
    int? DebitColumn,
    int? CreditColumn,
    int? PayeeColumn,
    int? MemoColumn,
    int? CategoryColumn,
    string DateFormat);

public enum ImportRowStatus { Ready, Duplicate, PossibleDuplicate, Error }

public sealed record ImportRow(
    int RowNumber,
    DateOnly? Date,
    decimal? Amount,
    string? Payee,
    string? Memo,
    string? CategoryText,
    Guid? CategoryId,
    ImportRowStatus Status,
    string? Message,
    string? Fingerprint,
    bool Include);

/// <summary>An existing ledger row the importer compares against.</summary>
public sealed record ExistingRow(DateOnly Date, decimal Amount, string? Payee);

public sealed record ImportPlan(IReadOnlyList<ImportRow> Rows)
{
    public int Ready => Rows.Count(r => r.Status == ImportRowStatus.Ready);
    public int Duplicates => Rows.Count(r => r.Status == ImportRowStatus.Duplicate);
    public int PossibleDuplicates => Rows.Count(r => r.Status == ImportRowStatus.PossibleDuplicate);
    public int Errors => Rows.Count(r => r.Status == ImportRowStatus.Error);
    public IReadOnlyList<ImportRow> Included => Rows.Where(r => r.Include && r.Status != ImportRowStatus.Error).ToList();
}

/// <summary>
/// Turns raw spreadsheet rows into validated, classified import rows. Pure and deterministic.
/// Duplicate rules:
///  • Exact duplicate: same account, date, amount and normalised payee as an existing record (multiset-matched, so
///    re-importing an overlapping statement skips exactly the rows already present). Excluded by default.
///  • Possible duplicate: same amount within ±3 days and a similar payee as an existing record. Excluded by default; the user may include it.
///  • A repeat of an earlier row in the same file is flagged but included (two identical purchases on one day are common).
/// </summary>
public static class ImportPlanner
{
    public const int MaxRows = 200_000;
    public const int MaxCellLength = 4_000;

    public static readonly IReadOnlyList<string> DateFormats =
        ["yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy", "d/M/yyyy", "dd/MM/yyyy", "M/d/yy", "MM/dd/yy", "dd.MM.yyyy", "yyyyMMdd", "yyyy/MM/dd", "d-MMM-yyyy", "MMM d, yyyy"];

    public static ImportPlan Build(RawTable table, ImportMapping m, Guid accountId, IReadOnlyList<ExistingRow> existing,
        IReadOnlyDictionary<string, Guid> categoriesByName)
    {
        var existingCounts = new Dictionary<string, int>();
        foreach (var e in existing)
        {
            var fp = DuplicateDetection.Fingerprint(accountId, e.Date, e.Amount, e.Payee);
            existingCounts[fp] = existingCounts.GetValueOrDefault(fp) + 1;
        }
        // Possible duplicates need the same amount, so index existing rows by amount to keep large imports fast.
        var byAmount = existing.GroupBy(e => e.Amount).ToDictionary(g => g.Key, g => g.ToList());
        var seenInFile = new Dictionary<string, int>();
        var rows = new List<ImportRow>(table.Rows.Count);

        for (var i = 0; i < table.Rows.Count; i++)
        {
            var cells = table.Rows[i];
            var number = i + 2;   // spreadsheet row number, counting the header row as 1
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            string? Cell(int? col) => col is int c && c < cells.Count && !string.IsNullOrWhiteSpace(cells[c]) ? cells[c].Trim() : null;

            var errors = new List<string>();
            DateOnly? date = null;
            var dateText = Cell(m.DateColumn);
            if (dateText is null) errors.Add("Missing date.");
            else if (TryParseDate(dateText, m.DateFormat, out var d)) date = d;
            else errors.Add($"“{Truncate(dateText)}” is not a date in the format {m.DateFormat}.");

            var amount = ReadAmount(m, Cell, errors);
            var payee = Cell(m.PayeeColumn);
            var memo = Cell(m.MemoColumn);
            if (payee?.Length > TransactionRules.MaxPayeeLength) errors.Add($"The description is longer than {TransactionRules.MaxPayeeLength} characters.");
            if (memo?.Length > TransactionRules.MaxMemoLength) errors.Add($"The memo is longer than {TransactionRules.MaxMemoLength} characters.");
            if (date is { } dd && dd.Year is < 1900 or > 2200) errors.Add("The date is outside the supported range.");

            var catText = Cell(m.CategoryColumn);
            Guid? catId = null;
            string? note = null;
            if (catText is not null)
            {
                if (categoriesByName.TryGetValue(catText, out var cid)) catId = cid;
                else note = $"Category “{Truncate(catText)}” not found; imported as uncategorized.";
            }

            if (errors.Count > 0 || date is null || amount is null)
            {
                rows.Add(new ImportRow(number, date, amount, payee, memo, catText, catId, ImportRowStatus.Error, string.Join(" ", errors), null, false));
                continue;
            }

            var fp = DuplicateDetection.Fingerprint(accountId, date.Value, amount.Value, payee);
            if (existingCounts.GetValueOrDefault(fp) > 0)
            {
                existingCounts[fp]--;
                // The matched record is accounted for; it must not also flag another row as a possible duplicate.
                var sameAmount = byAmount[amount.Value];
                sameAmount.RemoveAt(sameAmount.FindIndex(e => DuplicateDetection.Fingerprint(accountId, e.Date, e.Amount, e.Payee) == fp));
                rows.Add(new ImportRow(number, date, amount, payee, memo, catText, catId, ImportRowStatus.Duplicate, "Already in this account.", fp, false));
                continue;
            }
            var similar = byAmount.GetValueOrDefault(amount.Value)?.FirstOrDefault(e => DuplicateDetection.IsPossibleDuplicate((e.Date, e.Amount, e.Payee), (date.Value, amount.Value, payee)));
            if (similar is not null)
            {
                rows.Add(new ImportRow(number, date, amount, payee, memo, catText, catId, ImportRowStatus.PossibleDuplicate,
                    $"Similar to an existing {similar.Amount:0.00} on {similar.Date:yyyy-MM-dd}" + (similar.Payee is null ? "." : $" ({Truncate(similar.Payee)})."), fp, false));
                continue;
            }
            if (seenInFile.TryGetValue(fp, out var firstRow))
            {
                rows.Add(new ImportRow(number, date, amount, payee, memo, catText, catId, ImportRowStatus.PossibleDuplicate,
                    $"Same as row {firstRow} in this file. Included; untick it if it's a repeat.", fp, true));
                continue;
            }
            seenInFile[fp] = number;
            rows.Add(new ImportRow(number, date, amount, payee, memo, catText, catId, ImportRowStatus.Ready, note, fp, true));
        }
        return new ImportPlan(rows);
    }

    private static decimal? ReadAmount(ImportMapping m, Func<int?, string?> cell, List<string> errors)
    {
        switch (m.AmountMode)
        {
            case AmountMode.Signed or AmountMode.SignedInverted:
            {
                var text = cell(m.AmountColumn);
                if (text is null) { errors.Add("Missing amount."); return null; }
                if (!TryParseAmount(text, out var a)) { errors.Add($"“{Truncate(text)}” is not an amount."); return null; }
                return Check(m.AmountMode == AmountMode.SignedInverted ? -a : a, errors);
            }
            default:
            {
                var debit = cell(m.DebitColumn);
                var credit = cell(m.CreditColumn);
                if (debit is null && credit is null) { errors.Add("Missing amount (both debit and credit are empty)."); return null; }
                decimal total = 0;
                if (debit is not null)
                {
                    if (!TryParseAmount(debit, out var d)) { errors.Add($"Debit “{Truncate(debit)}” is not an amount."); return null; }
                    total -= Math.Abs(d);
                }
                if (credit is not null)
                {
                    if (!TryParseAmount(credit, out var c)) { errors.Add($"Credit “{Truncate(credit)}” is not an amount."); return null; }
                    total += Math.Abs(c);
                }
                return Check(total, errors);
            }
        }
    }

    private static decimal? Check(decimal a, List<string> errors)
    {
        if (a == 0) { errors.Add("The amount is zero."); return null; }
        if (decimal.Round(a, 2) != a) { errors.Add("The amount has more than two decimal places."); return null; }
        if (Math.Abs(a) >= 1_000_000_000m) { errors.Add("The amount is too large."); return null; }
        return a;
    }

    /// <summary>
    /// Parses bank-style amounts: "$1,234.56", "-12.30", "(12.30)" (negative), "12.30-" (negative), "+5". Uses '.' as the decimal separator.
    /// </summary>
    public static bool TryParseAmount(string text, out decimal amount)
    {
        amount = 0;
        var s = text.Trim().Replace("$", "").Replace("USD", "", StringComparison.OrdinalIgnoreCase).Replace(",", "").Replace(" ", "").Replace(" ", "");
        var negative = false;
        if (s.StartsWith('(') && s.EndsWith(')')) { negative = true; s = s[1..^1]; }
        if (s.EndsWith('-')) { negative = !negative; s = s[..^1]; }
        if (s.Length == 0 || s.Count(ch => ch == '.') > 1 || s.Any(ch => !(char.IsAsciiDigit(ch) || ch is '.' or '-' or '+'))) return false;
        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return false;
        amount = negative ? -v : v;
        return true;
    }

    public static bool TryParseDate(string text, string format, out DateOnly date)
    {
        var s = text.Trim();
        // Spreadsheet date cells arrive from the reader as ISO dates regardless of the chosen text format.
        if (DateOnly.TryParseExact(s.Length > 10 && s[10] == 'T' ? s[..10] : s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
        return DateOnly.TryParseExact(s, format, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date);
    }

    /// <summary>
    /// The formats that parse the most non-empty samples (so one malformed row doesn't defeat detection; it becomes an error row).
    /// More than one result means the dates are ambiguous (e.g. 03/04/2026). Empty when no format parses any sample.
    /// </summary>
    public static IReadOnlyList<string> CandidateDateFormats(IEnumerable<string> samples)
    {
        var list = samples.Where(s => !string.IsNullOrWhiteSpace(s)).Take(500).ToList();
        if (list.Count == 0) return [DateFormats[0]];
        var scored = DateFormats.Select(f => (Format: f, Count: list.Count(s => TryParseDate(s, f, out _)))).ToList();
        var best = scored.Max(x => x.Count);
        return best == 0 ? [] : scored.Where(x => x.Count == best).Select(x => x.Format).ToList();
    }

    /// <summary>Guesses a mapping from header names (case-insensitive). The user reviews and can change every choice.</summary>
    public static ImportMapping GuessMapping(RawTable t)
    {
        int? Find(params string[] names)
        {
            for (var i = 0; i < t.Headers.Count; i++)
            {
                var h = t.Headers[i].Trim().ToLowerInvariant();
                if (names.Any(n => h == n)) return i;
            }
            for (var i = 0; i < t.Headers.Count; i++)
            {
                var h = t.Headers[i].Trim().ToLowerInvariant();
                if (names.Any(n => h.Contains(n, StringComparison.Ordinal))) return i;
            }
            return null;
        }
        var date = Find("date", "posted date", "transaction date", "posting date") ?? 0;
        var amount = Find("amount", "amt");
        var debit = Find("debit", "withdrawal", "withdrawals", "outflow", "money out");
        var credit = Find("credit", "deposit", "deposits", "inflow", "money in");
        var payee = Find("payee", "description", "merchant", "name", "details");
        var memo = Find("memo", "note", "notes", "reference");
        if (memo == payee) memo = null;
        var category = Find("category");
        var mode = amount is null && (debit is not null || credit is not null) ? AmountMode.DebitCredit : AmountMode.Signed;
        var formats = CandidateDateFormats(t.Rows.Select(r => date < r.Count ? r[date] : ""));
        return new ImportMapping(date, mode, amount ?? (mode == AmountMode.Signed ? Math.Min(1, t.Headers.Count - 1) : null), debit, credit, payee, memo, category,
            formats.FirstOrDefault() ?? DateFormats[0]);
    }

    private static string Truncate(string s) => s.Length <= 40 ? s : s[..40] + "…";
}
