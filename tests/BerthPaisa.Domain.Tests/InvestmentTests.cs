// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Investments;

namespace BerthPaisa.Domain.Tests;

public class InvestmentTests
{
    private static readonly Guid Acc = Guid.NewGuid();
    private static readonly Guid Vti = Guid.NewGuid();
    private static readonly Guid Aapl = Guid.NewGuid();

    private static InvestmentTxn Buy(string date, Guid sec, decimal qty, decimal price, decimal fees = 0) =>
        new(Guid.NewGuid(), Acc, sec, DateOnly.Parse(date), InvestmentTxnType.Buy, qty, price, Fees: fees);

    private static InvestmentTxn Sell(string date, Guid sec, decimal qty, decimal price, decimal fees = 0, IReadOnlyList<LotPick>? picks = null) =>
        new(Guid.NewGuid(), Acc, sec, DateOnly.Parse(date), InvestmentTxnType.Sell, qty, price, Fees: fees, Picks: picks);

    [Fact]
    public void Fifo_cost_basis_and_realized_gains_with_holding_period()
    {
        var b1 = Buy("2024-01-10", Vti, 10, 200m, 5m);   // cost 2005
        var b2 = Buy("2025-06-01", Vti, 10, 250m);       // cost 2500
        var s = Sell("2025-09-01", Vti, 15, 300m, 10m);  // proceeds 4490
        var st = LotEngine.Replay([s, b2, b1]);          // order-independent input

        Assert.Empty(st.Problems);
        Assert.Equal(2, st.Realized.Count);
        var longTerm = st.Realized.Single(r => r.LongTerm);
        var shortTerm = st.Realized.Single(r => !r.LongTerm);
        Assert.Equal(10m, longTerm.Quantity);
        Assert.Equal(2005m, longTerm.CostBasis);
        Assert.Equal(5m, shortTerm.Quantity);
        Assert.Equal(1250m, shortTerm.CostBasis);
        Assert.Equal(4490m, st.Realized.Sum(r => r.Proceeds));      // allocation sums exactly
        Assert.Equal(4490m - 3255m, st.Realized.Sum(r => r.Gain));
        var open = Assert.Single(st.OpenLots);
        Assert.Equal(5m, open.Quantity);
        Assert.Equal(1250m, open.Cost);
        Assert.Equal(-2005m - 2500m + 4490m, st.CashEffect);
    }

    [Fact]
    public void Specific_id_takes_the_chosen_lot()
    {
        var b1 = Buy("2024-01-10", Vti, 10, 200m);
        var b2 = Buy("2025-06-01", Vti, 10, 250m);
        var s = Sell("2025-09-01", Vti, 5, 300m, picks: [new LotPick(b2.Id, 5)]);
        var st = LotEngine.Replay([b1, b2, s], LotMethod.SpecificId);
        var r = Assert.Single(st.Realized);
        Assert.Equal(1250m, r.CostBasis);
        Assert.False(r.LongTerm);
        Assert.Equal(15m, st.OpenLots.Sum(l => l.Quantity));
    }

    [Fact]
    public void Exactly_one_year_is_still_short_term()
    {
        var b = Buy("2024-03-01", Vti, 1, 100m);
        var s = Sell("2025-03-01", Vti, 1, 110m);
        Assert.False(LotEngine.Replay([b, s]).Realized.Single().LongTerm);
        var s2 = Sell("2025-03-02", Vti, 1, 110m);
        Assert.True(LotEngine.Replay([b, s2]).Realized.Single().LongTerm);
    }

    [Fact]
    public void Split_multiplies_quantity_and_keeps_total_cost()
    {
        var b = Buy("2024-01-10", Aapl, 10, 180m);
        var split = new InvestmentTxn(Guid.NewGuid(), Acc, Aapl, new DateOnly(2024, 6, 10), InvestmentTxnType.Split, Quantity: 4);
        var st = LotEngine.Replay([b, split]);
        var lot = st.OpenLots.Single();
        Assert.Equal(40m, lot.Quantity);
        Assert.Equal(1800m, lot.Cost);
        Assert.Equal(45m, lot.CostPerShare);
    }

    [Fact]
    public void Overselling_is_reported_not_applied()
    {
        var b = Buy("2024-01-10", Vti, 5, 100m);
        var s = Sell("2024-02-10", Vti, 8, 110m);
        var st = LotEngine.Replay([b, s]);
        Assert.Single(st.Problems);
        Assert.Empty(st.Realized);
        Assert.Equal(5m, st.OpenLots.Single().Quantity);
    }

    [Fact]
    public void Income_fees_contributions_and_transfer_in()
    {
        var tin = new InvestmentTxn(Guid.NewGuid(), Acc, Vti, new DateOnly(2025, 1, 1), InvestmentTxnType.ShareTransferIn, 3, Amount: 450m, AcquiredOn: new DateOnly(2020, 5, 5));
        var div = new InvestmentTxn(Guid.NewGuid(), Acc, Vti, new DateOnly(2025, 3, 1), InvestmentTxnType.Dividend, Amount: 12.34m);
        var fee = new InvestmentTxn(Guid.NewGuid(), Acc, null, new DateOnly(2025, 3, 2), InvestmentTxnType.Fee, Amount: 2m);
        var con = new InvestmentTxn(Guid.NewGuid(), Acc, null, new DateOnly(2025, 3, 3), InvestmentTxnType.ExternalContribution, Amount: 500m);
        var st = LotEngine.Replay([tin, div, fee, con]);
        Assert.Equal(12.34m, st.Dividends);
        Assert.Equal(2m, st.Fees);
        Assert.Equal(500m, st.ExternalContributions);
        Assert.Equal(12.34m - 2m + 500m, st.CashEffect);
        Assert.Equal(new DateOnly(2020, 5, 5), st.OpenLots.Single().Acquired);   // original acquisition date kept
    }

    [Fact]
    public void Holdings_without_price_report_no_market_value()
    {
        var st = LotEngine.Replay([Buy("2024-01-10", Vti, 10, 200m), Buy("2024-01-10", Aapl, 2, 150m)]);
        var secs = new Dictionary<Guid, Security> { [Vti] = new(Vti, "VTI", "Total Market", AssetClass.Etf), [Aapl] = new(Aapl, "AAPL", "Apple", AssetClass.Stock) };
        var prices = new Dictionary<Guid, (decimal, DateOnly, string)> { [Vti] = (250m, new DateOnly(2026, 6, 1), "manual") };
        var h = LotEngine.Holdings(st, secs, prices);
        var vti = h.Single(x => x.Security.Id == Vti);
        Assert.Equal(2500m, vti.MarketValue);
        Assert.Equal(500m, vti.UnrealizedGain);
        Assert.Equal(0.25m, vti.UnrealizedPct);
        var aapl = h.Single(x => x.Security.Id == Aapl);
        Assert.Null(aapl.MarketValue);
        Assert.Null(aapl.UnrealizedGain);
        Assert.Equal("No price", aapl.PriceSource);
    }

    [Fact]
    public void Xirr_matches_known_values()
    {
        // Invest 1000, worth 1100 exactly one year later → 10%.
        var r = Performance.Xirr([new DatedFlow(new DateOnly(2025, 1, 1), -1000m)], new DateOnly(2026, 1, 1), 1100m);
        Assert.NotNull(r);
        Assert.InRange(r!.Value, 0.0999m, 0.1001m);
        // Two contributions; known Excel XIRR ≈ 0.2085 for these flows.
        var r2 = Performance.Xirr([new DatedFlow(new DateOnly(2025, 1, 1), -1000m), new DatedFlow(new DateOnly(2025, 7, 1), -1000m)], new DateOnly(2026, 1, 1), 2300m);
        Assert.InRange(r2!.Value, 0.19m, 0.22m);
        Assert.Null(Performance.Xirr([new DatedFlow(new DateOnly(2026, 1, 1), -1000m)], new DateOnly(2026, 1, 10), 1001m));   // < 30 days
        Assert.Null(Performance.Xirr([], new DateOnly(2026, 1, 1), 100m));
    }

    [Fact]
    public void Twr_ignores_timing_of_contributions()
    {
        // Start 1000 → 1100 (+10%), then add 1000 → 2100 grows to 2310 (+10%) → TWR = 21%.
        var points = new[] { new Performance.ValuationPoint(new DateOnly(2025, 1, 1), 0m, 1000m), new Performance.ValuationPoint(new DateOnly(2025, 7, 1), 1100m, 1000m) };
        Assert.Equal(0.21m, Performance.Twr(points, 2310m));
        Assert.Null(Performance.Twr([new Performance.ValuationPoint(new DateOnly(2025, 1, 1), 0m, 0m)], 10m));
    }
}
