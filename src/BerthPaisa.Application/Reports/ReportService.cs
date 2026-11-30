// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Investments;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Investments;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Application.Reports;

public enum ColumnKind { Text, Money, Date, Percent, Number }

public sealed record ReportColumn(string Header, ColumnKind Kind);

public sealed record ReportSection(string? Title, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows, IReadOnlyList<object?>? Totals = null);

/// <summary>A report ready to show or export. <see cref="ScopeLabel"/> names every included profile so exports are never ambiguous.</summary>
public sealed record Report(string Title, string ScopeLabel, string PeriodLabel, IReadOnlyList<ReportSection> Sections, IReadOnlyList<string> Notes, DateTimeOffset GeneratedUtc)
{
    public int RowCount => Sections.Sum(s => s.Rows.Count);
}

public enum ReportKind { SpendingByCategory, MonthlySummary, NetWorthByMonth, Register, TaxSummary }

public sealed record ReportRequest(ReportKind Kind, ProfileScope Scope, string ScopeLabel, DateOnly From, DateOnly To, CashFlowOptions Options,
    IReadOnlyList<Guid>? AccountIds = null, int? TaxYear = null);

/// <summary>
/// Read-only reports over the ledger. Every query is limited to the request's profile scope and filters; nothing is written.
/// Classification follows the ledger's accounting rules (transfers and adjustments are never income or spending).
/// </summary>
public sealed class ReportService(ILedgerStore ledger, InvestmentService investments, Func<DateTimeOffset> now)
{
    public const int RegisterLimit = 200_000;

    public Task<Report> BuildAsync(ReportRequest r) => r.Kind switch
    {
        ReportKind.SpendingByCategory => SpendingByCategoryAsync(r),
        ReportKind.MonthlySummary => MonthlySummaryAsync(r),
        ReportKind.NetWorthByMonth => NetWorthByMonthAsync(r),
        ReportKind.Register => RegisterAsync(r),
        ReportKind.TaxSummary => TaxSummaryAsync(r),
        _ => throw new ArgumentOutOfRangeException(nameof(r)),
    };

    private static string Period(DateOnly from, DateOnly to) => $"{from:MMM d, yyyy} – {to:MMM d, yyyy}";

    private static void CheckRange(ReportRequest r)
    {
        if (r.To < r.From) throw new ValidationException(["The end date is before the start date."]);
        if (r.Scope.ProfileIds.Count == 0) throw new ValidationException(["Choose at least one profile."]);
    }

    private async Task<Dictionary<Guid, Category>> CategoriesAsync(ProfileScope scope) =>
        (await ledger.CategoriesAsync(scope, includeArchived: true)).ToDictionary(c => c.Id);

    private static string CategoryLabel(Guid id, IReadOnlyDictionary<Guid, Category> cats) =>
        id == Guid.Empty ? "Uncategorized"
        : cats.TryGetValue(id, out var c) ? (c.ParentId is Guid p && cats.TryGetValue(p, out var parent) ? $"{parent.Name} › {c.Name}" : c.Name)
        : "Unknown category";

    public async Task<Report> SpendingByCategoryAsync(ReportRequest r)
    {
        CheckRange(r);
        var personal = r.Options.PersonalSpendingExcludesOthersShare;
        var usage = await ledger.SpendingByCategoryAsync(r.Scope, r.From, r.To, personal);
        var cats = await CategoriesAsync(r.Scope);
        var total = usage.Sum(u => u.Amount);
        var rows = usage.Where(u => u.Amount != 0).OrderByDescending(u => u.Amount)
            .Select(u => (IReadOnlyList<object?>)[CategoryLabel(u.CategoryId, cats), u.Amount, total == 0 ? 0m : MoneyMath.Round(u.Amount / total, 4)]).ToList();
        return new Report("Spending by category", r.ScopeLabel, Period(r.From, r.To),
            [new ReportSection(null, [new("Category", ColumnKind.Text), new("Spending", ColumnKind.Money), new("Share", ColumnKind.Percent)], rows, ["Total", total, total == 0 ? 0m : 1m])],
            [personal ? "Personal spending: other people's shares of split purchases are excluded." : "Gross spending: includes other people's shares of split purchases.",
             "Refunds reduce their category. Transfers, card payments and balance adjustments are not spending."], now());
    }

    public async Task<Report> MonthlySummaryAsync(ReportRequest r)
    {
        CheckRange(r);
        var months = (await ledger.MonthlyFlowLinesAsync(r.Scope, r.From, r.To))
            .GroupBy(x => (x.Year, x.Month)).OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
            .Select(g => (g.Key, S: CashFlow.Summarize(g.Select(x => x.Line), r.Options))).ToList();
        var rows = months.Select(m => (IReadOnlyList<object?>)[$"{m.Key.Year}-{m.Key.Month:00}", m.S.Income, m.S.GrossSpending, m.S.PersonalSpending, m.S.Net(r.Options), m.S.SavingsRate(r.Options)]).ToList();
        decimal inc = months.Sum(m => m.S.Income), gross = months.Sum(m => m.S.GrossSpending), pers = months.Sum(m => m.S.PersonalSpending), net = months.Sum(m => m.S.Net(r.Options));
        return new Report("Income & spending by month", r.ScopeLabel, Period(r.From, r.To),
            [new ReportSection(null,
                [new("Month", ColumnKind.Text), new("Income", ColumnKind.Money), new("Gross spending", ColumnKind.Money), new("Personal spending", ColumnKind.Money), new("Net", ColumnKind.Money), new("Savings rate", ColumnKind.Percent)],
                rows, ["Total", inc, gross, pers, net, inc <= 0 ? 0m : MoneyMath.Round(net / inc, 4)])],
            [$"Net = income − {(r.Options.PersonalSpendingExcludesOthersShare ? "personal" : "gross")} spending.",
             r.Options.ReimbursementsAsIncome ? "Reimbursements are counted as income (workspace setting)." : "Reimbursements are not income; they settle other people's shares.",
             "Transfers and balance adjustments are excluded."], now());
    }

    public async Task<Report> NetWorthByMonthAsync(ReportRequest r)
    {
        CheckRange(r);
        var rows = new List<IReadOnlyList<object?>>();
        var end = new DateOnly(r.From.Year, r.From.Month, 1).AddMonths(1).AddDays(-1);
        while (true)
        {
            var asOf = end > r.To ? r.To : end;
            var balances = await investments.BalancesWithInvestmentsAsync(r.Scope, asOf);
            var nw = NetWorth.Compute(balances.Where(b => b.Account.OpeningDate <= asOf).Select(b => new AccountBalance(b.Account, b.Balance)));
            rows.Add([asOf, nw.Assets, nw.Liabilities, nw.NetWorth]);
            if (asOf >= r.To || rows.Count >= 600) break;
            end = end.AddDays(1).AddMonths(1).AddDays(-1);
        }
        return new Report("Net worth by month", r.ScopeLabel, Period(r.From, r.To),
            [new ReportSection(null, [new("Month end", ColumnKind.Date), new("Assets", ColumnKind.Money), new("Liabilities", ColumnKind.Money), new("Net worth", ColumnKind.Money)], rows)],
            ["Balances at each month end. Investment accounts include holdings at the latest price on or before that date (at cost when no price was recorded yet).",
             "Archived accounts and accounts excluded from net worth are not counted."], now());
    }

    public async Task<Report> RegisterAsync(ReportRequest r)
    {
        CheckRange(r);
        var rows = new List<IReadOnlyList<object?>>();
        var profiles = (await ledger.ProfilesAsync(includeArchived: true)).ToDictionary(p => p.Id, p => p.Name);
        var showProfile = r.Scope.ProfileIds.Count > 1;
        decimal inflow = 0, outflow = 0;
        for (var offset = 0; ; offset += 2000)
        {
            var page = await ledger.QueryAsync(new TransactionQuery { Scope = r.Scope, From = r.From, To = r.To, AccountIds = r.AccountIds, Sort = TransactionSort.DateAsc, Offset = offset, Limit = 2000 });
            foreach (var t in page.Rows)
            {
                List<object?> row = [t.Date, t.AccountName, t.Payee ?? "", t.CategoryLabel, t.Memo ?? "", t.Amount, t.Kind.ToString(), t.Tags ?? ""];
                if (showProfile) row.Insert(0, profiles.GetValueOrDefault(t.ProfileId, ""));
                rows.Add(row);
                if (t.Amount > 0) inflow += t.Amount; else outflow -= t.Amount;
            }
            if (page.Rows.Count < 2000 || rows.Count >= RegisterLimit) break;
        }
        List<ReportColumn> cols = [new("Date", ColumnKind.Date), new("Account", ColumnKind.Text), new("Payee", ColumnKind.Text), new("Category", ColumnKind.Text),
            new("Memo", ColumnKind.Text), new("Amount", ColumnKind.Money), new("Type", ColumnKind.Text), new("Tags", ColumnKind.Text)];
        if (showProfile) cols.Insert(0, new("Profile", ColumnKind.Text));
        return new Report("Transaction register", r.ScopeLabel, Period(r.From, r.To), [new ReportSection(null, cols, rows)],
            [$"{rows.Count:N0} transaction(s). Money in {MoneyMath.Format(inflow)}, money out {MoneyMath.Format(outflow)} (includes transfers between your accounts).",
             r.AccountIds is { Count: > 0 } ? $"Limited to {r.AccountIds.Count} selected account(s)." : "All accounts in the selected profile(s).",
             "Split transactions show “Split · n lines” as the category."], now());
    }

    /// <summary>
    /// Totals of what was recorded for a calendar year, grouped the way a U.S. return asks for them.
    /// It is a worksheet for gathering records, not tax advice, a tax calculation or a filing.
    /// </summary>
    public async Task<Report> TaxSummaryAsync(ReportRequest r)
    {
        var year = r.TaxYear ?? r.From.Year;
        var from = new DateOnly(year, 1, 1);
        var to = new DateOnly(year, 12, 31);
        var req = r with { From = from, To = to };
        CheckRange(req);
        var cats = await CategoriesAsync(r.Scope);

        // Income by category (standard transactions with income categories, plus uncategorised inflows).
        var lines = await IncomeByCategoryAsync(r.Scope, from, to, cats);
        var incomeRows = lines.OrderByDescending(l => l.Amount).Select(l => (IReadOnlyList<object?>)[l.Label, l.Amount]).ToList();

        // Investment income and realized gains from investment records.
        var portfolios = await investments.PortfoliosAsync(r.Scope, includeArchived: true);
        var invTxns = (await investments.Store.TransactionsAsync(portfolios.Select(p => p.Account.Id).ToList())).Where(t => t.Date.Year == year).ToList();
        var dividends = invTxns.Where(t => t.Type == InvestmentTxnType.Dividend).Sum(t => t.Amount);
        var interest = invTxns.Where(t => t.Type == InvestmentTxnType.Interest).Sum(t => t.Amount);
        var realized = portfolios.SelectMany(p => p.State.Realized).Where(g => g.Sold.Year == year).ToList();
        var st = realized.Where(g => !g.LongTerm).ToList();
        var lt = realized.Where(g => g.LongTerm).ToList();
        IReadOnlyList<IReadOnlyList<object?>> invRows =
        [
            ["Dividends (investment accounts)", dividends],
            ["Interest (investment accounts)", interest],
            ["Short-term gains/losses (held ≤ 1 year)", st.Sum(g => g.Gain)],
            ["Short-term proceeds", st.Sum(g => g.Proceeds)],
            ["Short-term cost basis", st.Sum(g => g.CostBasis)],
            ["Long-term gains/losses (held > 1 year)", lt.Sum(g => g.Gain)],
            ["Long-term proceeds", lt.Sum(g => g.Proceeds)],
            ["Long-term cost basis", lt.Sum(g => g.CostBasis)],
        ];

        // Tax-tagged spending (personal share only; other people's shares are theirs).
        var usage = await ledger.SpendingByCategoryAsync(r.Scope, from, to, personalOnly: true);
        var byTag = usage.Where(u => cats.TryGetValue(u.CategoryId, out var c) && c.TaxTag is not null)
            .GroupBy(u => cats[u.CategoryId].TaxTag!)
            .ToDictionary(g => g.Key, g => (Total: g.Sum(u => u.Amount), Categories: g.Select(u => CategoryLabel(u.CategoryId, cats)).Distinct().ToList()));
        var taxRows = TaxTags.All.Where(t => byTag.ContainsKey(t.Tag))
            .Select(t => (IReadOnlyList<object?>)[t.Name, byTag[t.Tag].Total, string.Join(", ", byTag[t.Tag].Categories)]).ToList();

        return new Report($"Tax summary {year}", r.ScopeLabel, $"Jan 1 – Dec 31, {year}",
        [
            new ReportSection("Income recorded", [new("Category", ColumnKind.Text), new("Amount", ColumnKind.Money)], incomeRows, ["Total", lines.Sum(l => l.Amount)]),
            new ReportSection("Investments", [new("Item", ColumnKind.Text), new("Amount", ColumnKind.Money)], invRows),
            new ReportSection("Possibly deductible or credit-related spending", [new("Line", ColumnKind.Text), new("Amount", ColumnKind.Money), new("Categories counted", ColumnKind.Text)], taxRows),
        ],
        [
            "Not tax advice. These are totals of what you recorded in BerthPaisa, grouped to help you gather documents. They are not a tax calculation and may not match your forms.",
            "Use the W-2, 1099 and 1098 forms you receive as the source of truth. Wash sales, cost-basis adjustments and other broker reporting are not modeled.",
            "Spending lines count only your own share of split purchases. Change which categories count toward each line in Reports → Tax summary → Categories.",
        ], now());
    }

    private async Task<IReadOnlyList<(string Label, decimal Amount)>> IncomeByCategoryAsync(ProfileScope scope, DateOnly from, DateOnly to, IReadOnlyDictionary<Guid, Category> cats) =>
        (await ledger.IncomeByCategoryAsync(scope, from, to))
            .Where(u => u.Amount != 0)
            .Select(u => (u.CategoryId == Guid.Empty ? "Uncategorized money in" : CategoryLabel(u.CategoryId, cats), u.Amount)).ToList();
}
