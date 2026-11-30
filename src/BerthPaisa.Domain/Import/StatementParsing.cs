// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Text.RegularExpressions;

namespace BerthPaisa.Domain.Import;

/// <summary>A word from a PDF page with its horizontal extent (points from the left edge).</summary>
public sealed record StatementWord(string Text, double X0, double X1);

/// <summary>One visual line of a page, words in left-to-right order. Lines are given in reading order (page, then top to bottom).</summary>
public sealed record StatementLine(int Page, double Y, IReadOnlyList<StatementWord> Words)
{
    public string Text => string.Join(' ', Words.Select(w => w.Text));
}

public enum SummaryRole { Previous, Credits, Debits, New }

/// <summary>How a bank lays out its card statement. All matching is on text; no coordinates are hard-coded.</summary>
public sealed record StatementLayout(
    string Issuer,
    IReadOnlyList<string> DetectAny,
    IReadOnlyList<string> TransactionHeaders,
    IReadOnlyList<string> EndMarkers,
    IReadOnlyList<(string Label, SummaryRole Role)> Summary,
    bool UseSecondDate = false);

public sealed record StatementTransaction(DateOnly Date, string Description, decimal Amount, int Page);

public sealed record StatementCheck(string Name, decimal Expected, decimal Found)
{
    public bool Ok => Expected == Found;
}

/// <summary>
/// A parsed card statement. Amounts follow the ledger convention for a card account: charges are negative (more owed),
/// payments and credits positive. <see cref="Verified"/> is true only when every reconciliation check passes to the cent.
/// </summary>
public sealed record ParsedStatement(
    string Issuer,
    DateOnly? PeriodStart,
    DateOnly PeriodEnd,
    string? Last4,
    IReadOnlyDictionary<SummaryRole, decimal> Totals,
    IReadOnlyList<StatementTransaction> Transactions,
    IReadOnlyList<StatementCheck> Checks,
    IReadOnlyList<string> Problems)
{
    public bool Verified => Problems.Count == 0 && Checks.Count >= 3 && Checks.All(c => c.Ok);
    public decimal Charges => Transactions.Where(t => t.Amount < 0).Sum(t => -t.Amount);
    public decimal Credits => Transactions.Where(t => t.Amount > 0).Sum(t => t.Amount);

    /// <summary>As an import table (ISO date, description, signed amount) for the existing preview, duplicate and undo pipeline.</summary>
    public RawTable ToTable() => new(["Date", "Description", "Amount"],
        Transactions.Select(t => (IReadOnlyList<string>)[t.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), t.Description, t.Amount.ToString("0.00", CultureInfo.InvariantCulture)]).ToList(),
        Issuer + " statement");

    public static ImportMapping Mapping => new(0, AmountMode.Signed, 2, null, null, 1, null, null, "yyyy-MM-dd");
}

/// <summary>
/// Reads credit-card statements from PDF text. The result is trusted only if it reconciles with the statement's own printed totals:
///   previous balance − payments/credits + purchases/fees/interest = new balance, and the transactions found add up to the
///   statement's credit and charge totals exactly. Anything else is reported, never imported silently.
/// </summary>
public static partial class StatementParser
{
    private static readonly (string, SummaryRole)[] CommonSummary =
    [
        ("Previous Balance", SummaryRole.Previous),
        ("Payment, Credits", SummaryRole.Credits), ("Payments/Credits", SummaryRole.Credits), ("Payments and Credits", SummaryRole.Credits),
        ("Payments and Other Credits", SummaryRole.Credits), ("Payments", SummaryRole.Credits), ("Other Credits", SummaryRole.Credits), ("Credits", SummaryRole.Credits),
        ("Purchases, Cash, Debits", SummaryRole.Debits), ("Purchases, Balance Transfers & Other Charges", SummaryRole.Debits), ("Purchases", SummaryRole.Debits),
        ("New Charges", SummaryRole.Debits), ("Cash Advances", SummaryRole.Debits), ("Advances", SummaryRole.Debits), ("Balance Transfers", SummaryRole.Debits),
        ("Other Debits", SummaryRole.Debits), ("Fees Charged", SummaryRole.Debits), ("Fees", SummaryRole.Debits), ("Interest Charged", SummaryRole.Debits),
        ("New Balance", SummaryRole.New),
    ];

    public static readonly IReadOnlyList<StatementLayout> Layouts =
    [
        new("Chase", ["chase.com", "Chase Card Services", "CHASE"],
            ["ACCOUNT ACTIVITY", "TRANSACTIONS"], ["INTEREST CHARGES", "FINANCE CHARGES", "Totals Year-to-Date", "IMPORTANT NEWS"], CommonSummary),
        new("American Express", ["American Express", "americanexpress.com", "AMERICAN EXPRESS"],
            ["Detail", "New Charges Details", "Payments and Credits Details"], ["Interest Charge Calculation", "About Trailing Interest", "Important Notices"], CommonSummary),
        new("U.S. Bank", ["U.S. Bank", "usbank.com", "U.S. BANK"],
            ["TRANSACTIONS", "Transactions"], ["INTEREST CHARGE CALCULATION", "Interest Charge Calculation", "Fees Charged Year-to-Date", "Year-to-Date Totals"], CommonSummary, UseSecondDate: true),
        new("Wells Fargo", ["Wells Fargo", "wellsfargo.com", "WELLS FARGO"],
            ["Transactions", "TRANSACTIONS"], ["Interest Charge Calculation", "INTEREST CHARGE CALCULATION", "Fees Charged This Year", "Total fees charged this year"], CommonSummary),
        new("Cardless", ["Cardless", "cardless.com", "CARDLESS"],
            ["Transactions", "TRANSACTIONS", "Activity"], ["Interest Charge Calculation", "INTEREST CHARGE CALCULATION", "Totals Year-to-Date", "Year-to-Date"], CommonSummary),
    ];

    /// <summary>Used when no issuer is recognised; the totals check still decides whether the result can be trusted.</summary>
    public static readonly StatementLayout Generic = new("Card", [], ["ACCOUNT ACTIVITY", "TRANSACTIONS", "Transactions", "Activity", "Detail"],
        ["INTEREST CHARGES", "FINANCE CHARGES", "Interest Charge Calculation", "INTEREST CHARGE CALCULATION", "Totals Year-to-Date"], CommonSummary);

    [GeneratedRegex(@"^\d{1,2}/\d{1,2}(/(\d{2}|\d{4}))?\*?$")]
    private static partial Regex DateToken();

    [GeneratedRegex(@"^[=+-]?\(?[+-]?\$?[+-]?\d{1,3}(,\d{3})*\.\d{2}\)?-?(CR)?$")]
    private static partial Regex MoneyToken();

    [GeneratedRegex(@"(\d{1,2}/\d{1,2}/(\d{4}|\d{2}))\s*(?:-|–|to|through|thru)\s*(\d{1,2}/\d{1,2}/(\d{4}|\d{2}))", RegexOptions.IgnoreCase)]
    private static partial Regex PeriodRange();

    [GeneratedRegex(@"(?:Closing Date|Statement Closing Date|Closing date)\s*:?\s*(\d{1,2}/\d{1,2}/(\d{4}|\d{2}))", RegexOptions.IgnoreCase)]
    private static partial Regex ClosingDate();

    [GeneratedRegex(@"(?:x{3,4}|\*{3,4}|ending in|ending)[\s-]*(\d{4})\b", RegexOptions.IgnoreCase)]
    private static partial Regex LastFour();

    public static StatementLayout Detect(IReadOnlyList<StatementLine> lines)
    {
        var text = string.Join('\n', lines.Take(400).Select(l => l.Text));
        return Layouts.Select(l => (l, Hits: l.DetectAny.Count(k => text.Contains(k, StringComparison.Ordinal))))
            .Where(x => x.Hits > 0).OrderByDescending(x => x.Hits).Select(x => x.l).FirstOrDefault() ?? Generic;
    }

    public static bool IsMoney(string s) => MoneyToken().IsMatch(s);

    /// <summary>Parses "$1,234.56", "-$12.00", "(12.00)", "12.00-", "12.00CR" to a signed value; "credit" marks credit notation.</summary>
    public static decimal ParseMoney(string s, out bool creditMarked)
    {
        creditMarked = s.EndsWith("CR", StringComparison.Ordinal) || s.EndsWith('-') || (s.StartsWith('(') && s.EndsWith(')')) || s.Contains('-');
        var digits = new string(s.Where(c => char.IsAsciiDigit(c) || c == '.').ToArray());
        return decimal.Parse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    private static DateOnly? ParseFullDate(string s)
    {
        string[] f = ["M/d/yyyy", "M/d/yy", "MM/dd/yyyy", "MM/dd/yy"];
        return DateOnly.TryParseExact(s.TrimEnd('*'), f, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    }

    /// <summary>Resolves "MM/DD" against the statement period, so December items on a January statement get the earlier year.</summary>
    public static DateOnly? ResolveDate(string token, DateOnly periodEnd)
    {
        var t = token.TrimEnd('*');
        if (t.Count(c => c == '/') == 2) return ParseFullDate(t);
        var parts = t.Split('/');
        if (!int.TryParse(parts[0], out var m) || !int.TryParse(parts[1], out var d) || m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(periodEnd.Year, m) && !(m == 2 && d == 29)) return null;
        var year = periodEnd.Year;
        if (m > periodEnd.Month + 1 || (m == periodEnd.Month + 1 && d > 7)) year--;   // later month than the closing date → previous year
        return d <= DateTime.DaysInMonth(year, m) ? new DateOnly(year, m, d) : null;
    }

    public static ParsedStatement Parse(IReadOnlyList<StatementLine> lines, StatementLayout? layout = null)
    {
        layout ??= Detect(lines);
        var problems = new List<string>();
        var all = string.Join('\n', lines.Select(l => l.Text));

        // ---- Period ----
        DateOnly? start = null, end = null;
        var range = PeriodRange().Match(all);
        if (range.Success) { start = ParseFullDate(range.Groups[1].Value); end = ParseFullDate(range.Groups[3].Value); }
        if (end is null && ClosingDate().Match(all) is { Success: true } cd) end = ParseFullDate(cd.Groups[1].Value);
        if (end is null)
            return new ParsedStatement(layout.Issuer, null, DateOnly.MinValue, null, new Dictionary<SummaryRole, decimal>(), [], [],
                ["The statement period (opening and closing dates) wasn't found, so transaction years can't be determined."]);
        var last4 = LastFour().Match(all) is { Success: true } l4 ? l4.Groups[1].Value : null;

        // ---- Find where the transaction sections are ----
        bool IsHeader(StatementLine l) => layout.TransactionHeaders.Any(h => l.Text.StartsWith(h, StringComparison.Ordinal) && l.Words.Count <= 8);
        bool IsEnd(StatementLine l) => layout.EndMarkers.Any(m => l.Text.StartsWith(m, StringComparison.Ordinal));
        var firstHeader = lines.ToList().FindIndex(IsHeader);
        if (firstHeader < 0) problems.Add("No transaction section was found.");

        // ---- Summary totals (only before the first transaction section, so later tables can't be mistaken for it) ----
        var totals = new Dictionary<SummaryRole, decimal>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Take(firstHeader < 0 ? lines.Count : firstHeader))
        {
            var text = line.Text.TrimStart('+', '-', '=', ' ');
            var match = layout.Summary.Where(s => text.StartsWith(s.Label, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.Label.Length).FirstOrDefault();
            if (match.Label is null || used.Contains(match.Label)) continue;
            var labelWords = match.Label.Split(' ').Length;
            var money = line.Words.Skip(labelWords).Select(w => w.Text).FirstOrDefault(IsMoney);
            if (money is null) continue;
            used.Add(match.Label);
            totals[match.Role] = totals.GetValueOrDefault(match.Role) + ParseMoney(money, out _);
        }

        // ---- Transactions ----
        var txs = new List<StatementTransaction>();
        var inSection = false;
        (double Credit, double Debit)? columns = null;
        StatementLine? lastTxLine = null;
        var lastDescX0 = double.MaxValue;
        foreach (var line in lines.Skip(Math.Max(0, firstHeader)))
        {
            if (IsEnd(line)) { inSection = false; continue; }
            if (IsHeader(line)) { inSection = true; continue; }
            var words = line.Words;
            if (words.Count == 0) continue;
            var credit = words.FirstOrDefault(w => w.Text is "Credit" or "Credits");
            var debit = words.FirstOrDefault(w => w.Text is "Debit" or "Debits" or "Charges");
            if (credit is not null && debit is not null && !words.Any(w => IsMoney(w.Text))) { columns = ((credit.X0 + credit.X1) / 2, (debit.X0 + debit.X1) / 2); inSection = true; continue; }
            if (!inSection) continue;
            if (words[0].Text.StartsWith("Total", StringComparison.OrdinalIgnoreCase)) { lastTxLine = null; continue; }

            var dates = words.TakeWhile(w => DateToken().IsMatch(w.Text)).Take(2).ToList();
            var amountWords = new List<StatementWord>();
            var amountStart = words.Count;   // index of the first word of the trailing amount region
            for (var i = words.Count - 1; i >= dates.Count; i--)
            {
                if (words[i].Text == "CR" && i - 1 >= dates.Count && IsMoney(words[i - 1].Text))
                {
                    amountWords.Insert(0, words[i - 1] with { Text = words[i - 1].Text + "CR", X1 = words[i].X1 });
                    amountStart = --i;
                    continue;
                }
                if (IsMoney(words[i].Text)) { amountWords.Insert(0, words[i]); amountStart = i; continue; }
                if (words[i].Text is "$" or "+" or "-") { amountStart = i; continue; }
                break;
            }
            var middleWords = words.Skip(dates.Count).Take(amountStart - dates.Count).Where(w => w.Text is not "$").ToList();
            while (middleWords.Count > 0 && IsReference(middleWords[0].Text)) middleWords.RemoveAt(0);   // reference numbers
            var description = string.Join(' ', middleWords.Select(w => w.Text)).Trim();

            if (dates.Count == 0)
            {
                // A wrapped description continues directly below and starts in the description column (headings start further left).
                if (amountWords.Count == 0 && lastTxLine is not null && line.Page == lastTxLine.Page && txs.Count > 0 && description.Length > 0
                    && line.Y - lastTxLine.Y < 16 && !line.Text.Any(char.IsAsciiDigit) && words[0].X0 >= lastDescX0 - 2)
                {
                    var prev = txs[^1];
                    txs[^1] = prev with { Description = (prev.Description + " " + description).Trim() };   // wrapped description
                    lastTxLine = line;
                }
                else if (amountWords.Count == 1 && Regex.IsMatch(description, @"\b(interest|fee)\b", RegexOptions.IgnoreCase))
                {
                    var v = ParseMoney(amountWords[0].Text, out var cr);
                    txs.Add(new StatementTransaction(end.Value, description, cr ? v : -v, line.Page));   // undated interest/fee line: posted at closing
                    lastTxLine = line;
                }
                else lastTxLine = null;
                continue;
            }
            if (amountWords.Count == 0) { problems.Add($"Page {line.Page}: a dated line has no amount (“{Short(line.Text)}”)."); continue; }
            var date = ResolveDate(dates[layout.UseSecondDate && dates.Count > 1 ? 1 : 0].Text, end.Value);
            if (date is null) { problems.Add($"Page {line.Page}: unreadable date “{dates[0].Text}”."); continue; }
            if (description.Length == 0) description = "(no description)";

            foreach (var a in amountWords)
            {
                var value = ParseMoney(a.Text, out var marked);
                bool isCredit;
                if (columns is { } c) isCredit = Math.Abs((a.X0 + a.X1) / 2 - c.Credit) < Math.Abs((a.X0 + a.X1) / 2 - c.Debit);
                else isCredit = marked;
                if (value == 0) continue;
                txs.Add(new StatementTransaction(date.Value, description, isCredit ? value : -value, line.Page));
            }
            lastTxLine = line;
            lastDescX0 = middleWords.Count > 0 ? middleWords[0].X0 : double.MaxValue;
        }

        // ---- Reconcile ----
        var checks = new List<StatementCheck>();
        var charges = txs.Where(t => t.Amount < 0).Sum(t => -t.Amount);
        var credits = txs.Where(t => t.Amount > 0).Sum(t => t.Amount);
        if (totals.TryGetValue(SummaryRole.Debits, out var d)) checks.Add(new StatementCheck("Purchases, fees and interest", d, charges));
        else problems.Add("The statement's purchases total wasn't found.");
        if (totals.TryGetValue(SummaryRole.Credits, out var cr2)) checks.Add(new StatementCheck("Payments and credits", cr2, credits));
        else problems.Add("The statement's payments and credits total wasn't found.");
        if (totals.TryGetValue(SummaryRole.Previous, out var prevBal) && totals.TryGetValue(SummaryRole.New, out var newBal))
            checks.Add(new StatementCheck("Previous balance − credits + charges = new balance", newBal, prevBal - totals.GetValueOrDefault(SummaryRole.Credits) + totals.GetValueOrDefault(SummaryRole.Debits)));
        else problems.Add("The previous or new balance wasn't found.");
        if (txs.Count == 0) problems.Add("No transactions were found.");

        return new ParsedStatement(layout.Issuer, start, end.Value, last4, totals, txs, checks, problems);
    }

    /// <summary>Reference columns: all digits (4+), or long letter/digit codes with at least 6 digits.</summary>
    private static bool IsReference(string t) => (t.Length >= 4 && t.All(char.IsAsciiDigit)) || (t.Length >= 10 && t.All(char.IsAsciiLetterOrDigit) && t.Count(char.IsAsciiDigit) >= 6);

    private static string Short(string s) => s.Length <= 50 ? s : s[..50] + "…";
}
