// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.RegularExpressions;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Domain.Investments;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Application.Investments;

// Inside BerthPaisa.Application, "Security" would otherwise resolve to the BerthPaisa.Application.Security namespace.
using Security = BerthPaisa.Domain.Investments.Security;

public sealed record PricePoint(Guid SecurityId, DateOnly Date, decimal Price, string Source, DateTimeOffset RetrievedUtc);

public interface IInvestmentStore
{
    Task<IReadOnlyList<Security>> SecuritiesAsync();
    Task<IReadOnlyList<(Security Security, bool Watch)>> WatchlistAsync();
    Task SaveSecurityAsync(Security s, bool? watch = null);
    Task<IReadOnlyList<InvestmentTxn>> TransactionsAsync(IReadOnlyList<Guid> accountIds);
    Task SaveTransactionAsync(InvestmentTxn t);
    Task DeleteTransactionAsync(Guid id);
    Task<IReadOnlyList<PricePoint>> PricesAsync(Guid securityId, int limit = 400);
    Task<IReadOnlyDictionary<Guid, PricePoint>> LatestPricesAsync();
    Task SavePriceAsync(PricePoint p);
}

/// <summary>A validated ticker symbol: the only thing sent to a market-price provider.</summary>
public readonly partial record struct TickerSymbol
{
    public TickerSymbol(string symbol)
    {
        var s = symbol.Trim().ToUpperInvariant();
        if (!Pattern().IsMatch(s)) throw new ArgumentException("A ticker may contain only letters, digits, '.' and '-' (1–12 characters).", nameof(symbol));
        Value = s;
    }

    public string Value { get; }

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9.\-]{0,11}$")]
    private static partial Regex Pattern();
}

public interface IMarketPriceProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    /// <summary>Latest available closing price for a public ticker. Throws PublicData.PublicDataException on failure.</summary>
    Task<(DateOnly Date, decimal Close, string SourceUrl)> LatestCloseAsync(TickerSymbol ticker, CancellationToken ct);
}

public sealed record AccountPortfolio(
    Account Account,
    decimal LedgerCash,
    PortfolioState State,
    IReadOnlyList<Holding> Holdings,
    decimal? Mwr,
    string MwrNote,
    decimal? Twr,
    string TwrNote)
{
    public decimal Cash => LedgerCash + State.CashEffect;
    public decimal HoldingsValue => Holdings.Sum(h => h.MarketValue ?? h.CostBasis);
    public int HoldingsWithoutPrice => Holdings.Count(h => h.Price is null);
    public decimal TotalValue => Cash + HoldingsValue;
    public decimal CostBasis => Holdings.Sum(h => h.CostBasis);
    public decimal? UnrealizedGain => HoldingsWithoutPrice == Holdings.Count && Holdings.Count > 0 ? null : Holdings.Where(h => h.UnrealizedGain is not null).Sum(h => h.UnrealizedGain!.Value);
}

/// <summary>
/// Investment tracking from manually entered or imported records. Never connects to a brokerage or places trades.
/// Holdings without a known price are valued at cost and flagged, never at an invented price.
/// </summary>
public sealed class InvestmentService(ILedgerStore ledger, IInvestmentStore store, Func<DateOnly> today)
{
    public IInvestmentStore Store { get; } = store;

    public async Task<IReadOnlyList<AccountPortfolio>> PortfoliosAsync(ProfileScope scope, bool includeArchived = false)
    {
        var t = today();
        var accounts = (await ledger.BalancesAsync(scope, t, includeArchived)).Where(b => b.Account.Type.IsInvestment()).ToList();
        if (accounts.Count == 0) return [];
        var securities = (await Store.SecuritiesAsync()).ToDictionary(s => s.Id);
        var latest = await Store.LatestPricesAsync();
        var prices = latest.ToDictionary(kv => kv.Key, kv => (kv.Value.Price, kv.Value.Date, kv.Value.Source));
        var txns = await Store.TransactionsAsync(accounts.Select(a => a.Account.Id).ToList());
        var result = new List<AccountPortfolio>();
        foreach (var a in accounts)
        {
            var mine = txns.Where(x => x.AccountId == a.Account.Id).ToList();
            var state = LotEngine.Replay(mine);
            var holdings = LotEngine.Holdings(state, securities, prices);
            var p = new AccountPortfolio(a.Account, a.Balance, state, holdings, null, "", null, "");
            var (mwr, mwrNote) = await MoneyWeightedAsync(a.Account, mine, p.TotalValue, p.HoldingsWithoutPrice);
            var (twr, twrNote) = await TimeWeightedAsync(a.Account, mine, p, securities);
            result.Add(p with { Mwr = mwr, MwrNote = mwrNote, Twr = twr, TwrNote = twrNote });
        }
        return result;
    }

    /// <summary>External flows into/out of the account: ledger transfers and adjustments (from your other accounts) plus external contributions.</summary>
    private async Task<List<DatedFlow>> ExternalFlowsAsync(Account account, IReadOnlyList<InvestmentTxn> txns)
    {
        var page = await ledger.QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(account.ProfileId), AccountIds = [account.Id], Limit = 2000, Sort = TransactionSort.DateAsc });
        var flows = new List<DatedFlow>();
        if (account.OpeningBalance != 0) flows.Add(new DatedFlow(account.OpeningDate, -account.OpeningBalance));
        flows.AddRange(page.Rows.Where(r => r.Kind is TransactionKind.Transfer or TransactionKind.Adjustment).Select(r => new DatedFlow(r.Date, -r.Amount)));
        flows.AddRange(txns.Where(x => x.Type is InvestmentTxnType.ExternalContribution or InvestmentTxnType.ExternalWithdrawal)
            .Select(x => new DatedFlow(x.Date, x.Type == InvestmentTxnType.ExternalContribution ? -x.Amount : x.Amount)));
        // Shares transferred in from elsewhere are a contribution of their cost basis.
        flows.AddRange(txns.Where(x => x.Type == InvestmentTxnType.ShareTransferIn).Select(x => new DatedFlow(x.Date, -x.Amount)));
        return flows;
    }

    private async Task<(decimal?, string)> MoneyWeightedAsync(Account account, IReadOnlyList<InvestmentTxn> txns, decimal totalValue, int unpriced)
    {
        var flows = await ExternalFlowsAsync(account, txns);
        if (flows.Count == 0) return (null, "No contributions recorded yet.");
        var r = Performance.Xirr(flows, today(), totalValue);
        if (r is null) return (null, "Not enough history to calculate a meaningful annual rate (needs at least 30 days and money in and out).");
        return (r, unpriced > 0 ? $"Includes {unpriced} holding(s) valued at cost because no price is available." : "Annualised money-weighted return (XIRR) including your contribution timing.");
    }

    /// <summary>TWR needs a market valuation at every external-flow date. If any holding lacks a price on a flow date, TWR is not calculated.</summary>
    private async Task<(decimal?, string)> TimeWeightedAsync(Account account, IReadOnlyList<InvestmentTxn> txns, AccountPortfolio current, IReadOnlyDictionary<Guid, Security> securities)
    {
        var flows = (await ExternalFlowsAsync(account, txns)).GroupBy(f => f.Date).Select(g => new DatedFlow(g.Key, g.Sum(x => x.Amount))).OrderBy(f => f.Date).ToList();
        if (flows.Count == 0) return (null, "No contributions recorded yet.");
        var history = new Dictionary<Guid, IReadOnlyList<PricePoint>>();
        foreach (var sid in txns.Where(x => x.SecurityId is not null).Select(x => x.SecurityId!.Value).Distinct())
            history[sid] = await Store.PricesAsync(sid, 2000);
        var points = new List<Performance.ValuationPoint>();
        var ledgerRows = (await ledger.QueryAsync(new TransactionQuery { Scope = ProfileScope.Single(account.ProfileId), AccountIds = [account.Id], Limit = 2000, Sort = TransactionSort.DateAsc })).Rows;
        foreach (var f in flows)
        {
            // Value just before the flow: replay everything strictly before the flow date.
            var state = LotEngine.Replay(txns.Where(x => x.Date < f.Date));
            decimal value = account.OpeningDate < f.Date ? account.OpeningBalance : 0;
            value += ledgerRows.Where(r => r.Date < f.Date).Sum(r => r.Amount) + state.CashEffect;
            foreach (var lotGroup in state.OpenLots.GroupBy(l => l.SecurityId))
            {
                var price = history.GetValueOrDefault(lotGroup.Key)?.Where(p => p.Date <= f.Date).OrderByDescending(p => p.Date).FirstOrDefault();
                if (price is null) return (null, $"Needs a price for {securities.GetValueOrDefault(lotGroup.Key)?.Symbol ?? "a holding"} on or before {f.Date:MMM d, yyyy} to calculate time-weighted return.");
                value += lotGroup.Sum(l => l.Quantity) * price.Price;
            }
            points.Add(new Performance.ValuationPoint(f.Date, MoneyMath.Round(value), -f.Amount));
        }
        if (current.HoldingsWithoutPrice > 0) return (null, "Some holdings have no current price.");
        var twr = Performance.Twr(points, current.TotalValue);
        if (twr is null) return (null, "Not calculable for this history.");
        var days = today().DayNumber - flows[0].Date.DayNumber;
        var ann = Performance.Annualize(twr.Value, days);
        return (ann ?? twr, ann is null ? "Cumulative time-weighted return (under a year of history, not annualised)." : "Annualised time-weighted return (ignores contribution timing).");
    }

    /// <summary>
    /// Value of each investment account at the end of <paramref name="asOf"/>: ledger cash on that date plus the replayed investment
    /// cash effect and holdings, priced at the latest stored price on or before that date (cost when no price exists yet).
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, decimal>> ValuesAsOfAsync(ProfileScope scope, DateOnly asOf, bool includeArchived = false)
    {
        var accounts = (await ledger.BalancesAsync(scope, asOf, includeArchived)).Where(b => b.Account.Type.IsInvestment()).ToList();
        if (accounts.Count == 0) return new Dictionary<Guid, decimal>();
        var txns = (await Store.TransactionsAsync(accounts.Select(a => a.Account.Id).ToList())).Where(t => t.Date <= asOf).ToList();
        var history = new Dictionary<Guid, IReadOnlyList<PricePoint>>();
        foreach (var sid in txns.Where(t => t.SecurityId is not null).Select(t => t.SecurityId!.Value).Distinct())
            history[sid] = await Store.PricesAsync(sid, 5000);
        var result = new Dictionary<Guid, decimal>();
        foreach (var a in accounts)
        {
            var state = LotEngine.Replay(txns.Where(t => t.AccountId == a.Account.Id));
            decimal holdings = 0;
            foreach (var g in state.OpenLots.GroupBy(l => l.SecurityId))
            {
                var price = history.GetValueOrDefault(g.Key)?.Where(p => p.Date <= asOf).OrderByDescending(p => p.Date).ThenBy(p => p.Source == "manual" ? 0 : 1).FirstOrDefault();
                holdings += price is null ? g.Sum(l => l.Cost) : MoneyMath.Round(g.Sum(l => l.Quantity) * price.Price);
            }
            result[a.Account.Id] = a.Balance + state.CashEffect + holdings;
        }
        return result;
    }

    /// <summary>Ledger balances with investment accounts replaced by their total value (cash + holdings).</summary>
    public Task<IReadOnlyList<AccountWithBalance>> BalancesWithInvestmentsAsync(ProfileScope scope, DateOnly asOf) => BalancesWithInvestmentsAsync(scope, asOf, false);

    public async Task<IReadOnlyList<AccountWithBalance>> BalancesWithInvestmentsAsync(ProfileScope scope, DateOnly asOf, bool includeArchived)
    {
        var balances = await ledger.BalancesAsync(scope, asOf, includeArchived);
        if (!balances.Any(b => b.Account.Type.IsInvestment())) return balances;
        if (asOf < today())
        {
            var values = await ValuesAsOfAsync(scope, asOf, includeArchived);
            return balances.Select(b => values.TryGetValue(b.Account.Id, out var v) ? b with { Balance = v } : b).ToList();
        }
        var portfolios = (await PortfoliosAsync(scope, includeArchived)).ToDictionary(p => p.Account.Id);
        return balances.Select(b => portfolios.TryGetValue(b.Account.Id, out var p) ? b with { Balance = p.TotalValue } : b).ToList();
    }

    /// <summary>
    /// Fetches the latest close for every held or watched security that has a ticker. Only the ticker is sent.
    /// Failures are collected and never replace stored prices; manually entered prices still win on the same date.
    /// </summary>
    public async Task<(int Updated, int Failed, IReadOnlyList<string> Errors)> RefreshPricesAsync(IMarketPriceProvider provider, Func<DateTimeOffset> now, CancellationToken ct)
    {
        var securities = await Store.SecuritiesAsync();
        var watched = (await Store.WatchlistAsync()).Select(w => w.Security.Id).ToHashSet();
        var allAccounts = (await ledger.AccountsAsync(ProfileScope.All((await ledger.ProfilesAsync()).Select(p => p.Id)))).Where(a => a.Type.IsInvestment()).Select(a => a.Id).ToList();
        var held = LotEngine.Replay(await Store.TransactionsAsync(allAccounts)).OpenLots.Select(l => l.SecurityId).ToHashSet();
        int updated = 0, failed = 0;
        var errors = new List<string>();
        foreach (var s in securities.Where(s => !string.IsNullOrWhiteSpace(s.Symbol) && (held.Contains(s.Id) || watched.Contains(s.Id))))
        {
            ct.ThrowIfCancellationRequested();
            TickerSymbol ticker;
            try { ticker = new TickerSymbol(s.Symbol!); }
            catch (ArgumentException) { failed++; errors.Add($"{s.Symbol}: not a valid ticker, skipped."); continue; }
            try
            {
                var (date, close, _) = await provider.LatestCloseAsync(ticker, ct);
                await Store.SavePriceAsync(new PricePoint(s.Id, date, close, provider.ProviderId, now()));
                updated++;
            }
            catch (PublicData.PublicDataException ex) { failed++; errors.Add($"{ticker.Value}: {ex.Message}"); }
            catch (HttpRequestException) { failed++; errors.Add($"{ticker.Value}: the quote service could not be reached."); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { failed++; errors.Add($"{ticker.Value}: the quote service timed out."); }
        }
        return (updated, failed, errors);
    }

    /// <summary>Records a price the user typed in. Manual prices win over downloaded ones for the same date.</summary>
    public Task SetManualPriceAsync(Guid securityId, DateOnly date, decimal price, DateTimeOffset now)
    {
        if (price <= 0 || price > 10_000_000) throw new ValidationException(["Enter a price greater than zero."]);
        if (date > today()) throw new ValidationException(["The price date can't be in the future."]);
        return Store.SavePriceAsync(new PricePoint(securityId, date, price, "manual", now));
    }

    public static IReadOnlyList<string> Validate(InvestmentTxn t)
    {
        var e = new List<string>();
        var needsSecurity = t.Type is InvestmentTxnType.Buy or InvestmentTxnType.Sell or InvestmentTxnType.Split or InvestmentTxnType.ShareTransferIn or InvestmentTxnType.ShareTransferOut;
        if (needsSecurity && t.SecurityId is null) e.Add("Choose the security.");
        if (t.Type is InvestmentTxnType.Buy or InvestmentTxnType.Sell && (t.Quantity <= 0 || t.Price < 0)) e.Add("Enter a positive quantity and a price.");
        if (t.Type == InvestmentTxnType.Split && t.Quantity <= 0) e.Add("Enter the split ratio, e.g. 2 for a 2-for-1 split.");
        if (t.Type is InvestmentTxnType.Dividend or InvestmentTxnType.Interest or InvestmentTxnType.Fee or InvestmentTxnType.ExternalContribution or InvestmentTxnType.ExternalWithdrawal && t.Amount <= 0)
            e.Add("Enter a positive amount.");
        if (t.Fees < 0) e.Add("Fees can't be negative.");
        return e;
    }
}
