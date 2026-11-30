// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Net;
using System.Text.Json;
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.Investments;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Planning;
using BerthPaisa.Application.PublicData;
using BerthPaisa.Application.Scenarios;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Investments;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.PublicData;
using BerthPaisa.Infrastructure.Tests.Ledger;

namespace BerthPaisa.Infrastructure.Tests.Investments;

using Security = BerthPaisa.Domain.Investments.Security;

public class InvestmentIntegrationTests
{
    internal static InvestmentService Investments(LedgerFixture f) => new(f.Store, new SqliteInvestmentStore(f.Session), () => LedgerFixture.Today);

    internal static async Task<(Profile Me, Account Checking, Account Brokerage, Security Etf)> SetupAsync(LedgerFixture f, InvestmentService inv)
    {
        var (me, checking, _) = await f.BasicAsync();
        var brokerage = await f.Ledger.CreateAccountAsync(me.Id, "Brokerage", AccountType.Investment, 10000m, new(2026, 1, 1));
        var etf = new Security(Guid.CreateVersion7(), "vti", "Total Market ETF", AssetClass.Etf);
        await inv.Store.SaveSecurityAsync(etf, watch: true);
        await inv.Store.SaveTransactionAsync(new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, etf.Id, new(2026, 2, 2), InvestmentTxnType.Buy, 10m, 100m, Fees: 5m));
        return (me, checking, brokerage, etf);
    }

    [Fact]
    public async Task Securities_transactions_and_prices_round_trip_and_manual_price_wins_on_the_same_date()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var inv = Investments(f);
        var (_, _, brokerage, etf) = await SetupAsync(f, inv);

        var stored = Assert.Single(await inv.Store.SecuritiesAsync());
        Assert.Equal("VTI", stored.Symbol);                      // symbols are normalised
        Assert.Equal(AssetClass.Etf, stored.AssetClass);
        Assert.Single(await inv.Store.WatchlistAsync());
        await inv.Store.SaveSecurityAsync(stored with { Name = "Renamed" });   // watch untouched when not specified
        Assert.Equal("Renamed", Assert.Single(await inv.Store.WatchlistAsync()).Security.Name);

        var picks = new List<LotPick> { new(Guid.CreateVersion7(), 1.25m) };
        var sell = new InvestmentTxn(Guid.CreateVersion7(), brokerage.Id, etf.Id, new(2026, 3, 3), InvestmentTxnType.Sell, 1.123456789m, 101.5m, Fees: 1m, Picks: picks, Notes: "trim");
        await inv.Store.SaveTransactionAsync(sell);
        var txns = await inv.Store.TransactionsAsync([brokerage.Id]);
        Assert.Equal(2, txns.Count);
        var back = txns.Single(t => t.Id == sell.Id);
        Assert.Equal(1.123456789m, back.Quantity);               // full precision kept
        Assert.Equal(101.5m, back.Price);
        Assert.Equal(1m, back.Fees);
        Assert.Equal(1.25m, Assert.Single(back.Picks!).Quantity);
        Assert.Equal("trim", back.Notes);

        await inv.Store.DeleteTransactionAsync(sell.Id);
        Assert.Single(await inv.Store.TransactionsAsync([brokerage.Id]));

        var now = DateTimeOffset.UtcNow;
        await inv.Store.SavePriceAsync(new PricePoint(etf.Id, new(2026, 6, 10), 110m, "stooq", now));
        await inv.Store.SavePriceAsync(new PricePoint(etf.Id, new(2026, 6, 12), 119m, "stooq", now));
        await inv.Store.SavePriceAsync(new PricePoint(etf.Id, new(2026, 6, 12), 120m, "manual", now));
        var latest = (await inv.Store.LatestPricesAsync())[etf.Id];
        Assert.Equal(120m, latest.Price);
        Assert.Equal("manual", latest.Source);
        Assert.Equal([110m, 119m, 120m], (await inv.Store.PricesAsync(etf.Id)).Select(p => p.Price).Order());
    }

    [Fact]
    public async Task Portfolio_values_holdings_at_latest_price_and_balances_include_them()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var inv = Investments(f);
        var (me, checking, brokerage, etf) = await SetupAsync(f, inv);
        var scope = ProfileScope.Single(me.Id);

        // Without a price the holding is valued at cost and flagged, never at an invented price.
        var p = Assert.Single(await inv.PortfoliosAsync(scope));
        Assert.Equal(1, p.HoldingsWithoutPrice);
        Assert.Equal(1005m, p.HoldingsValue);
        Assert.Null(p.UnrealizedGain);

        await inv.Store.SavePriceAsync(new PricePoint(etf.Id, new(2026, 6, 12), 120m, "manual", DateTimeOffset.UtcNow));
        p = Assert.Single(await inv.PortfoliosAsync(scope));
        Assert.Equal(10000m - 1005m, p.Cash);
        Assert.Equal(1200m, p.HoldingsValue);
        Assert.Equal(195m, p.UnrealizedGain);
        Assert.Equal(10195m, p.TotalValue);
        Assert.NotNull(p.Mwr);

        var balances = await inv.BalancesWithInvestmentsAsync(scope, LedgerFixture.Today);
        Assert.Equal(10195m, balances.Single(b => b.Account.Id == brokerage.Id).Balance);
        Assert.Equal(2000m, balances.Single(b => b.Account.Id == checking.Id).Balance);   // non-investment accounts unchanged
    }

    [Fact]
    public async Task Planning_goal_linked_to_an_investment_account_uses_its_total_value()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var inv = Investments(f);
        var (me, _, brokerage, etf) = await SetupAsync(f, inv);
        await inv.Store.SavePriceAsync(new PricePoint(etf.Id, new(2026, 6, 12), 120m, "manual", DateTimeOffset.UtcNow));
        var planning = new PlanningService(f.Store, f.Ledger, new SqlitePlanningStore(f.Session), () => LedgerFixture.Today) { Balances = inv.BalancesWithInvestmentsAsync };
        var g = await planning.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "Retire", GoalKind.Savings, 50000m, null, 0, null, 1, 0, brokerage.Id, 0, 0, [], []), new CashFlowOptions());
        Assert.Equal(10195m, (await planning.GoalCurrentAsync(g)).Current);
    }

    private sealed class FakeQuotes(Func<TickerSymbol, (DateOnly, decimal, string)> respond) : IMarketPriceProvider
    {
        public List<string> Requested { get; } = [];
        public string ProviderId => "stooq";
        public string DisplayName => "fake";
        public Task<(DateOnly Date, decimal Close, string SourceUrl)> LatestCloseAsync(TickerSymbol ticker, CancellationToken ct)
        {
            Requested.Add(ticker.Value);
            return Task.FromResult(respond(ticker));
        }
    }

    [Fact]
    public async Task Price_refresh_asks_only_for_held_or_watched_tickers_and_keeps_manual_prices()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var inv = Investments(f);
        var (me, _, _, etf) = await SetupAsync(f, inv);
        await inv.Store.SaveSecurityAsync(etf, watch: false);       // still held, so still refreshed
        await inv.Store.SaveSecurityAsync(new Security(Guid.CreateVersion7(), "IGNORED", "Not held or watched", AssetClass.Stock), watch: false);
        await inv.Store.SaveSecurityAsync(new Security(Guid.CreateVersion7(), "BAD", "Watched, no quote", AssetClass.Stock), watch: true);
        await inv.Store.SaveSecurityAsync(new Security(Guid.CreateVersion7(), null, "401(k) fund", AssetClass.MutualFund), watch: true);
        var day = new DateOnly(2026, 6, 12);
        await inv.SetManualPriceAsync(etf.Id, day, 120m, DateTimeOffset.UtcNow);

        var quotes = new FakeQuotes(t => t.Value == "BAD" ? throw new PublicDataException("No quote is available for this symbol.") : (day, 118m, "x"));
        var (updated, failed, errors) = await inv.RefreshPricesAsync(quotes, () => DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        Assert.Equal(["BAD", "VTI"], quotes.Requested.Order());
        Assert.Equal(1, updated);
        Assert.Equal(1, failed);
        Assert.Contains("BAD", Assert.Single(errors));
        var latest = (await inv.Store.LatestPricesAsync())[etf.Id];
        Assert.Equal(120m, latest.Price);                           // manual entry wins on the same date
        Assert.Equal(10195m, Assert.Single(await inv.PortfoliosAsync(ProfileScope.Single(me.Id))).TotalValue);

        await Assert.ThrowsAsync<ValidationException>(() => inv.SetManualPriceAsync(etf.Id, day, 0m, DateTimeOffset.UtcNow));
        await Assert.ThrowsAsync<ValidationException>(() => inv.SetManualPriceAsync(etf.Id, LedgerFixture.Today.AddDays(1), 10m, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Validation_reports_missing_security_and_bad_amounts()
    {
        var acc = Guid.NewGuid();
        Assert.Contains("Choose the security.", InvestmentService.Validate(new InvestmentTxn(Guid.NewGuid(), acc, null, new(2026, 1, 1), InvestmentTxnType.Buy, 1, 1)));
        Assert.Contains("Enter a positive amount.", InvestmentService.Validate(new InvestmentTxn(Guid.NewGuid(), acc, null, new(2026, 1, 1), InvestmentTxnType.Dividend)));
        Assert.Contains("Fees can't be negative.", InvestmentService.Validate(new InvestmentTxn(Guid.NewGuid(), acc, Guid.NewGuid(), new(2026, 1, 1), InvestmentTxnType.Buy, 1, 1, Fees: -1)));
        Assert.Empty(InvestmentService.Validate(new InvestmentTxn(Guid.NewGuid(), acc, Guid.NewGuid(), new(2026, 1, 1), InvestmentTxnType.Buy, 1, 1)));
    }
}

public class ScenarioIntegrationTests
{
    private static readonly CashFlowOptions Opts = new();

    [Fact]
    public async Task Scenario_round_trips_saved_runs_reproduce_and_apply_requires_approval()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var inv = InvestmentIntegrationTests.Investments(f);
        var (me, _, _, etf) = await InvestmentIntegrationTests.SetupAsync(f, inv);
        await inv.Store.SavePriceAsync(new PricePoint(etf.Id, new(2026, 6, 12), 120m, "manual", DateTimeOffset.UtcNow));
        var planning = new PlanningService(f.Store, f.Ledger, new SqlitePlanningStore(f.Session), () => LedgerFixture.Today) { Balances = inv.BalancesWithInvestmentsAsync };
        var debt = new DebtService(f.Store, f.Ledger, new SqliteDebtStore(f.Session), () => LedgerFixture.Today);
        var svc = new ScenarioService(f.Store, planning, debt, inv, new SqliteScenarioStore(f.Session), () => LedgerFixture.Today);

        var s = await svc.CreateAsync(me.Id, "  Base plan ", Opts);
        Assert.Equal("Base plan", s.Name);
        Assert.Equal(LedgerFixture.Today, s.Start.AsOf);
        Assert.Equal(2000m, s.Start.Cash);
        Assert.Equal(10195m, s.Start.Investments);                // holdings at value, not ledger cash

        var stored = Assert.Single(await svc.Store.ScenariosAsync(ProfileScope.Single(me.Id)));
        Assert.Equal(s.Start, stored.Start with { Debts = s.Start.Debts });
        Assert.Equal(s.Assumptions, stored.Assumptions);

        await Assert.ThrowsAsync<ValidationException>(() => svc.SaveAsync(s with { Name = " " }));

        // Saved runs store their exact inputs and reproduce the same summary.
        var run = await svc.SaveRunAsync(stored, "first");
        var runs = await svc.Store.RunsAsync(s.Id);
        Assert.Equal("first", Assert.Single(runs).Label);
        var again = ScenarioService.Reproduce(runs[0]);
        Assert.Equal(run.SummaryJson, JsonSerializer.Serialize(again.ToDictionary(r => r.Variant, r => r.Summary), ScenarioService.Json));

        // Copy keeps assumptions; archive hides it from the default list.
        var copy = await svc.CreateAsync(me.Id, "Copy", Opts, stored);
        await svc.SaveAsync(copy with { IsArchived = true });
        Assert.Single(await svc.Store.ScenariosAsync(ProfileScope.Single(me.Id)));
        Assert.Equal(2, (await svc.Store.ScenariosAsync(ProfileScope.Single(me.Id), includeArchived: true)).Count);

        // Applying goal adjustments: preview first, refused without approval, then applied with a snapshot.
        var goal = await planning.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "Trip", GoalKind.Travel, 2000m, null, 0, null, 1, 100m, null, 0, 0, [], []), Opts);
        var withAdj = stored with { GoalAdjustments = [new GoalAdjustment(goal.Id, 250m, new DateOnly(2027, 5, 1))] };
        await svc.SaveAsync(withAdj);
        var preview = await svc.PreviewApplyAsync(withAdj);
        Assert.Equal(2, preview.Count);
        Assert.Contains(preview, l => l.Field == "Planned monthly");

        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.ApplyGoalAdjustmentsAsync(withAdj, Opts, userApproved: false));
        Assert.Equal(100m, (await planning.Store.GoalsAsync(ProfileScope.Single(me.Id))).Single().PlannedMonthly);

        Assert.Equal(1, await svc.ApplyGoalAdjustmentsAsync(withAdj, Opts, userApproved: true));
        var updated = (await planning.Store.GoalsAsync(ProfileScope.Single(me.Id))).Single();
        Assert.Equal(250m, updated.PlannedMonthly);
        Assert.Equal(new DateOnly(2027, 5, 1), updated.TargetDate);
        Assert.Empty(await svc.PreviewApplyAsync(withAdj));         // nothing left to change
        Assert.Equal(0, await svc.ApplyGoalAdjustmentsAsync(withAdj, Opts, userApproved: true));

        await svc.Store.DeleteAsync(copy.Id);
        Assert.Single(await svc.Store.ScenariosAsync(ProfileScope.Single(me.Id), includeArchived: true));
    }
}

public class StooqPriceProviderTests
{
    private sealed class CapturingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task Request_contains_only_the_ticker()
    {
        var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Symbol,Date,Close\r\nVTI.US,2026-10-23,301.25\r\n") });
        var p = new StooqPriceProvider(handler);
        var (date, close, url) = await p.LatestCloseAsync(new TickerSymbol(" vti "), TestContext.Current.CancellationToken);
        var req = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("https://stooq.com/q/l/?s=vti.us&f=sd2c&h&e=csv", req.RequestUri!.ToString());
        Assert.Equal(url, req.RequestUri.ToString());
        Assert.Null(req.Content);
        Assert.False(req.Headers.Contains("Cookie"));
        Assert.False(req.Headers.Contains("Authorization"));
        Assert.Equal(new DateOnly(2026, 10, 23), date);
        Assert.Equal(301.25m, close);
    }

    [Fact]
    public void Symbols_with_an_exchange_suffix_are_sent_as_is() =>
        Assert.Equal("https://stooq.com/q/l/?s=bp.uk&f=sd2c&h&e=csv", StooqPriceProvider.UrlFor(new TickerSymbol("BP.UK")).ToString());

    [Fact]
    public async Task Http_errors_are_reported_as_public_data_failures()
    {
        var p = new StooqPriceProvider(new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        await Assert.ThrowsAsync<PublicDataException>(() => p.LatestCloseAsync(new TickerSymbol("VTI"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("vti&x=1")]
    [InlineData("A B")]
    [InlineData("")]
    [InlineData("-VTI")]
    [InlineData("ABCDEFGHIJKLM")]
    [InlineData("../etc")]
    public void Ticker_rejects_anything_but_plain_symbols(string s) => Assert.Throws<ArgumentException>(() => new TickerSymbol(s));

    [Theory]
    [InlineData("BRK-B", "BRK-B")]
    [InlineData(" spy ", "SPY")]
    [InlineData("bp.uk", "BP.UK")]
    public void Ticker_normalises_valid_symbols(string s, string expected) => Assert.Equal(expected, new TickerSymbol(s).Value);

    [Theory]
    [InlineData("<html>blocked</html>")]
    [InlineData("Symbol,Date,Close\nVTI.US,N/D,N/D\n")]
    [InlineData("Symbol,Date,Close\nVTI.US,2026-13-01,10\n")]
    [InlineData("Symbol,Date,Close\nVTI.US,2026-10-01,abc\n")]
    [InlineData("Symbol,Date,Close\nVTI.US,2026-10-01,-5\n")]
    [InlineData("Symbol,Date,Close\n")]
    public void Malformed_quotes_are_rejected(string body) => Assert.Throws<PublicDataException>(() => StooqPriceProvider.Parse(body));
}
