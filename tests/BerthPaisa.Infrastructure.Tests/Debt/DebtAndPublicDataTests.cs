// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Net;
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.PublicData;
using BerthPaisa.Domain.Debt;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.PublicData;
using BerthPaisa.Infrastructure.Tests.Ledger;

namespace BerthPaisa.Infrastructure.Tests.Debt;

public class DebtIntegrationTests
{
    private static DebtService Debt(LedgerFixture f) => new(f.Store, f.Ledger, new SqliteDebtStore(f.Session), () => LedgerFixture.Today);

    [Fact]
    public async Task Card_overview_distinguishes_statement_and_current_balance_and_estimates_rewards()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var d = Debt(f);
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = card.Id, Date = new(2026, 3, 1), Amount = -1000m });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = card.Id, Date = new(2026, 6, 1), Amount = -500m });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 6, 5), Amount = -300m, Kind = TransactionKind.Transfer, TransferAccountId = card.Id });
        var terms = new CreditCardTerms(card.Id, "Example Bank", "Visa", 0.2399m, null, null, null, null, 25, 20, 900m, new(2026, 5, 25), 35m,
            new MinimumPaymentRule(), 95m, 3, RewardKind.Cashback, 0.015m, 1m, [], PaidInFullLastCycle: true);
        Assert.Empty(DebtService.Validate(terms));
        await d.Store.SaveCardTermsAsync(terms);

        var o = (await d.CardsAsync(ProfileScope.Single(me.Id))).Single();
        Assert.Equal(1200m, o.Owed);                       // current balance
        Assert.Equal(900m, o.PayToAvoidInterest);          // statement balance
        Assert.Equal(0.24m, o.Utilization);                // 1200 / 5000
        Assert.Equal(3800m, o.Available);
        Assert.Equal(1500m, o.YearToDateSpend);            // card payment is not spending
        Assert.Equal(22.50m, o.EstimatedRewardsYtd);       // 1.5% × 1500
        Assert.Equal(0m, o.EstimatedMonthlyInterest);      // grace period kept
        Assert.Single(o.Payments);
        Assert.Equal(0.2399m, (await d.Store.CardTermsAsync(card.Id))!.PurchaseApr);
    }

    [Fact]
    public async Task Loan_payment_splits_principal_transfer_and_interest_expense()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var car = await f.Ledger.CreateAccountAsync(me.Id, "Car loan", AccountType.AutoLoan, -20000m, new(2026, 1, 1));
        var d = Debt(f);
        var terms = new LoanTerms(car.Id, "Credit union", 20000m, 0.06m, 60, new(2026, 1, 1), new(2026, 2, 1), 386.66m, 0, 0, null);
        Assert.Empty(DebtService.Validate(terms));
        await d.Store.SaveLoanAsync(terms);

        var (principal, interest, _) = await d.RecordLoanPaymentAsync(car.Id, checking.Id, new(2026, 6, 1), 386.66m, null, 0);
        Assert.Equal(100.00m, interest);                     // 20000 × 6% / 12
        Assert.Equal(286.66m, principal);

        var scope = ProfileScope.Single(me.Id);
        var balances = await f.Store.BalancesAsync(scope, LedgerFixture.Today);
        Assert.Equal(-20000m + 286.66m, balances.Single(b => b.Account.Id == car.Id).Balance);
        Assert.Equal(2000m - 386.66m, balances.Single(b => b.Account.Id == checking.Id).Balance);
        var flow = await f.Ledger.CashFlowAsync(scope, new(2026, 6, 1), new(2026, 6, 30), new CashFlowOptions());
        Assert.Equal(100m, flow.GrossSpending);              // only interest is spending; principal is a transfer

        var overview = (await d.LoansAsync(scope)).Single();
        Assert.Equal(20000m - 286.66m, overview.Owed);
        Assert.NotNull(overview.Remaining);
        Assert.Equal(0m, overview.Remaining!.Rows[^1].Balance);
        Assert.True(overview.PaidOffFraction > 0);

        await Assert.ThrowsAsync<ValidationException>(() => d.RecordLoanPaymentAsync(car.Id, checking.Id, new(2026, 7, 1), 50m, null, 0));
    }
}

public class PublicDataTests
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

    private const string Csv = "observation_date,MORTGAGE30US\n2026-09-24,6.12\n2026-10-01,.\n2026-10-08,6.05\n";

    [Fact]
    public async Task Request_contains_only_the_public_series_id()
    {
        var handler = new CapturingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Csv) });
        var p = new FredCsvProvider(handler);
        var r = await p.FetchAsync(new PublicSeriesId("MORTGAGE30US"), TestContext.Current.CancellationToken);
        var req = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, req.Method);
        Assert.Equal("https://fred.stlouisfed.org/graph/fredgraph.csv?id=MORTGAGE30US", req.RequestUri!.ToString());
        Assert.Null(req.Content);
        Assert.False(req.Headers.Contains("Cookie"));
        Assert.False(req.Headers.Contains("Authorization"));
        Assert.False(req.Headers.Contains("Referer"));
        Assert.Equal(["User-Agent", "Accept"], req.Headers.Select(h => h.Key).OrderByDescending(k => k));
        Assert.Equal(2, r.Observations.Count);              // '.' skipped
        Assert.Equal(6.05m, r.Observations[^1].Value);
    }

    [Theory]
    [InlineData("1234")]
    [InlineData("mortgage30us")]
    [InlineData("MORTGAGE30US&api_key=x")]
    [InlineData("A B")]
    [InlineData("")]
    public void Series_id_rejects_anything_but_public_codes(string code)
    {
        if (code == "1234") { Assert.Equal("1234", new PublicSeriesId(code).Code); return; }
        Assert.Throws<ArgumentException>(() => new PublicSeriesId(code));
    }

    [Theory]
    [InlineData("<html>not csv</html>")]
    [InlineData("observation_date,X\n2026-13-01,5\n")]
    [InlineData("observation_date,X\n2026-01-01,abc\n")]
    [InlineData("observation_date,X\n2026-01-01,99999\n")]
    [InlineData("observation_date,X\n")]
    public void Malformed_responses_are_rejected(string body) => Assert.Throws<PublicDataException>(() => FredCsvProvider.Parse(body));

    [Fact]
    public async Task Refresh_caches_offline_failures_are_recorded_and_overrides_are_never_replaced()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var store = new SqlitePublicDataStore(f.Session);
        var online = true;
        var handler = new CapturingHandler(req => online
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Csv.Replace("MORTGAGE30US", req.RequestUri!.Query[4..])) }
            : throw new HttpRequestException("offline"));
        var now = new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
        var svc = new PublicDataService(new FredCsvProvider(handler), store, () => now);

        await store.SetAssumptionAsync("rate.mortgage30", 5.5m, "My lender's quote");
        var (updated, failed, _) = await svc.RefreshAsync(force: false, TestContext.Current.CancellationToken);
        Assert.Equal(SeriesCatalog.All.Count, updated);
        Assert.Equal(0, failed);

        var views = await svc.ViewsAsync();
        var m30 = views.Single(v => v.Definition.Code == "MORTGAGE30US");
        Assert.Equal(6.05m, m30.Cached!.LatestValue);
        Assert.Equal(5.5m, m30.Effective);                   // the user's override wins
        Assert.True(m30.UsingOverride);
        Assert.False(m30.IsStale);
        Assert.Contains("fredgraph.csv", m30.Cached.SourceUrl);

        // Within the minimum interval nothing is re-requested.
        var before = handler.Requests.Count;
        await svc.RefreshAsync(false, TestContext.Current.CancellationToken);
        Assert.Equal(before, handler.Requests.Count);

        // Offline forced refresh: errors recorded, cached values remain usable, override untouched.
        online = false;
        var (_, failed2, errors) = await svc.RefreshAsync(force: true, TestContext.Current.CancellationToken);
        Assert.Equal(SeriesCatalog.All.Count, failed2);
        Assert.All(errors, e => Assert.Contains("could not be reached", e));
        views = await svc.ViewsAsync();
        Assert.Equal(6.05m, views.Single(v => v.Definition.Code == "MORTGAGE30US").Cached!.LatestValue);
        Assert.Equal(5.5m, views.Single(v => v.Definition.Code == "MORTGAGE30US").Effective);

        // Much later the data is reported stale.
        var later = new PublicDataService(new FredCsvProvider(handler), store, () => now.AddDays(60));
        Assert.True((await later.ViewsAsync()).Single(v => v.Definition.Code == "MORTGAGE30US").IsStale);
    }
}
