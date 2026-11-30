// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Investments;

public enum AssetClass { Stock, Etf, MutualFund, Bond, Cash, Crypto, RealEstate, Other }

public enum InvestmentTxnType
{
    Buy, Sell, Dividend, Interest, Fee, Split,
    /// <summary>Shares moved in from elsewhere with their original cost basis and acquisition date.</summary>
    ShareTransferIn,
    ShareTransferOut,
    /// <summary>Cash added from outside the user's ledger (e.g. payroll 401(k) deferral, employer match). Not income in cash flow.</summary>
    ExternalContribution,
    ExternalWithdrawal,
}

public enum LotMethod { Fifo, SpecificId }

public sealed record Security(Guid Id, string? Symbol, string Name, AssetClass AssetClass, string Currency = "USD");

/// <summary>
/// One investment event. Quantity and price are full-precision decimals; Amount is the cash effect for income/fee/contribution
/// types. For splits, Quantity is the ratio (2 = 2-for-1). For ShareTransferIn, Amount is the total cost basis and AcquiredOn the original date.
/// </summary>
public sealed record InvestmentTxn(
    Guid Id, Guid AccountId, Guid? SecurityId, DateOnly Date, InvestmentTxnType Type,
    decimal Quantity = 0, decimal Price = 0, decimal Amount = 0, decimal Fees = 0,
    DateOnly? AcquiredOn = null, IReadOnlyList<LotPick>? Picks = null, string? Notes = null);

/// <summary>Specific-identification instruction for a sale: take this quantity from the lot opened by OpenTxnId.</summary>
public sealed record LotPick(Guid OpenTxnId, decimal Quantity);

public sealed record Lot(Guid OpenTxnId, Guid SecurityId, DateOnly Acquired, decimal Quantity, decimal Cost)
{
    public decimal CostPerShare => Quantity == 0 ? 0 : Cost / Quantity;
}

public sealed record RealizedGain(Guid SellTxnId, Guid SecurityId, DateOnly Acquired, DateOnly Sold, decimal Quantity, decimal Proceeds, decimal CostBasis, bool LongTerm)
{
    public decimal Gain => Proceeds - CostBasis;
}

public sealed record PortfolioState(
    IReadOnlyList<Lot> OpenLots,
    IReadOnlyList<RealizedGain> Realized,
    decimal CashEffect,
    decimal Dividends,
    decimal Interest,
    decimal Fees,
    decimal ExternalContributions,
    IReadOnlyList<string> Problems);

public sealed record Holding(Security Security, decimal Quantity, decimal CostBasis, decimal? Price, DateOnly? PriceDate, string PriceSource)
{
    public decimal? MarketValue => Price is decimal p ? MoneyMath.Round(Quantity * p) : null;
    public decimal? UnrealizedGain => MarketValue is decimal mv ? mv - CostBasis : null;
    public decimal? UnrealizedPct => MarketValue is decimal && CostBasis > 0 ? MoneyMath.Round((MarketValue.Value - CostBasis) / CostBasis, 4) : null;
    public decimal AverageCost => Quantity == 0 ? 0 : MoneyMath.Round(CostBasis / Quantity, 4);
}

/// <summary>
/// Replays investment transactions into tax lots. Deterministic: transactions are processed by date, then by a stable order
/// (splits and transfers-in before buys before sells on the same day). Problems (e.g. selling more than held) are reported,
/// never silently fixed. Cost basis includes buy fees; proceeds are net of sell fees. Holding period: long-term when sold
/// more than one year after acquisition (U.S. rule, sold after the one-year anniversary).
/// </summary>
public static class LotEngine
{
    private static int Order(InvestmentTxnType t) => t switch
    {
        InvestmentTxnType.Split => 0, InvestmentTxnType.ShareTransferIn => 1, InvestmentTxnType.Buy => 2, InvestmentTxnType.Sell => 3,
        InvestmentTxnType.ShareTransferOut => 4, _ => 5,
    };

    public static PortfolioState Replay(IEnumerable<InvestmentTxn> txns, LotMethod defaultMethod = LotMethod.Fifo)
    {
        var lots = new List<Lot>();
        var realized = new List<RealizedGain>();
        var problems = new List<string>();
        decimal cash = 0, dividends = 0, interest = 0, fees = 0, external = 0;

        foreach (var t in txns.OrderBy(t => t.Date).ThenBy(t => Order(t.Type)).ThenBy(t => t.Id))
        {
            switch (t.Type)
            {
                case InvestmentTxnType.Buy:
                {
                    var cost = MoneyMath.Round(t.Quantity * t.Price + t.Fees);
                    if (t.SecurityId is null || t.Quantity <= 0) { problems.Add($"{t.Date:yyyy-MM-dd}: a purchase needs a security and a positive quantity."); break; }
                    lots.Add(new Lot(t.Id, t.SecurityId.Value, t.Date, t.Quantity, cost));
                    cash -= cost;
                    fees += t.Fees;
                    break;
                }
                case InvestmentTxnType.ShareTransferIn:
                    if (t.SecurityId is null || t.Quantity <= 0) { problems.Add($"{t.Date:yyyy-MM-dd}: a transfer-in needs a security and a positive quantity."); break; }
                    lots.Add(new Lot(t.Id, t.SecurityId.Value, t.AcquiredOn ?? t.Date, t.Quantity, MoneyMath.Round(t.Amount)));
                    break;
                case InvestmentTxnType.Sell or InvestmentTxnType.ShareTransferOut:
                {
                    if (t.SecurityId is not Guid sid || t.Quantity <= 0) { problems.Add($"{t.Date:yyyy-MM-dd}: a sale needs a security and a positive quantity."); break; }
                    var held = lots.Where(l => l.SecurityId == sid).Sum(l => l.Quantity);
                    if (t.Quantity > held)
                    {
                        problems.Add($"{t.Date:yyyy-MM-dd}: sold {t.Quantity} shares but only {held} were held. The sale was not applied; check for a missing purchase or split.");
                        break;
                    }
                    var proceedsTotal = t.Type == InvestmentTxnType.Sell ? MoneyMath.Round(t.Quantity * t.Price - t.Fees) : 0m;
                    var consumed = Consume(lots, sid, t, defaultMethod, problems);
                    // Allocate proceeds to consumed pieces in proportion to quantity (sums exactly to the total).
                    var shares = MoneyMath.AllocateByWeights(proceedsTotal, consumed.Select(c => c.Quantity).ToList());
                    for (var i = 0; i < consumed.Count; i++)
                    {
                        var c = consumed[i];
                        if (t.Type == InvestmentTxnType.Sell)
                            realized.Add(new RealizedGain(t.Id, sid, c.Acquired, t.Date, c.Quantity, shares[i], c.Cost, t.Date > c.Acquired.AddYears(1)));
                    }
                    if (t.Type == InvestmentTxnType.Sell) { cash += proceedsTotal; fees += t.Fees; }
                    break;
                }
                case InvestmentTxnType.Split:
                {
                    if (t.SecurityId is not Guid sid || t.Quantity <= 0) { problems.Add($"{t.Date:yyyy-MM-dd}: a split needs a security and a positive ratio."); break; }
                    for (var i = 0; i < lots.Count; i++)
                        if (lots[i].SecurityId == sid) lots[i] = lots[i] with { Quantity = lots[i].Quantity * t.Quantity };   // total cost unchanged
                    break;
                }
                case InvestmentTxnType.Dividend: dividends += t.Amount; cash += t.Amount; break;
                case InvestmentTxnType.Interest: interest += t.Amount; cash += t.Amount; break;
                case InvestmentTxnType.Fee: fees += t.Amount; cash -= t.Amount; break;
                case InvestmentTxnType.ExternalContribution: external += t.Amount; cash += t.Amount; break;
                case InvestmentTxnType.ExternalWithdrawal: external -= t.Amount; cash -= t.Amount; break;
            }
        }
        return new PortfolioState(lots.Where(l => l.Quantity > 0).ToList(), realized, cash, dividends, interest, fees, external, problems);
    }

    private static List<Lot> Consume(List<Lot> lots, Guid sid, InvestmentTxn t, LotMethod method, List<string> problems)
    {
        var taken = new List<Lot>();
        var remaining = t.Quantity;
        IEnumerable<int> Order()
        {
            // Explicit lot picks always win; any remainder falls back to FIFO.
            if (t.Picks is { Count: > 0 })
            {
                foreach (var p in t.Picks!)
                {
                    var idx = lots.FindIndex(l => l.OpenTxnId == p.OpenTxnId && l.SecurityId == sid);
                    if (idx < 0) problems.Add($"{t.Date:yyyy-MM-dd}: a chosen lot was not found; FIFO was used for the rest.");
                    else yield return idx;
                }
            }
            foreach (var i in Enumerable.Range(0, lots.Count).Where(i => lots[i].SecurityId == sid).OrderBy(i => lots[i].Acquired).ThenBy(i => i)) yield return i;
        }
        var picksById = t.Picks?.ToDictionary(p => p.OpenTxnId, p => p.Quantity) ?? new Dictionary<Guid, decimal>();
        foreach (var i in Order().Distinct().ToList())
        {
            if (remaining <= 0) break;
            var lot = lots[i];
            if (lot.Quantity <= 0) continue;
            var want = picksById.TryGetValue(lot.OpenTxnId, out var q) ? Math.Min(q, remaining) : remaining;
            var qty = Math.Min(want, lot.Quantity);
            if (qty <= 0) continue;
            var cost = qty == lot.Quantity ? lot.Cost : MoneyMath.Round(lot.Cost * qty / lot.Quantity);
            taken.Add(lot with { Quantity = qty, Cost = cost });
            lots[i] = lot with { Quantity = lot.Quantity - qty, Cost = lot.Cost - cost };
            remaining -= qty;
        }
        return taken;
    }

    public static IReadOnlyList<Holding> Holdings(PortfolioState s, IReadOnlyDictionary<Guid, Security> securities, IReadOnlyDictionary<Guid, (decimal Price, DateOnly Date, string Source)> prices) =>
        s.OpenLots.GroupBy(l => l.SecurityId)
            .Where(g => securities.ContainsKey(g.Key))
            .Select(g =>
            {
                var p = prices.TryGetValue(g.Key, out var pr) ? pr : ((decimal Price, DateOnly Date, string Source)?)null;
                return new Holding(securities[g.Key], g.Sum(l => l.Quantity), g.Sum(l => l.Cost), p?.Price, p?.Date, p?.Source ?? "No price");
            })
            .OrderByDescending(h => h.MarketValue ?? h.CostBasis)
            .ToList();
}

public sealed record DatedFlow(DateOnly Date, decimal Amount);

public static class Performance
{
    /// <summary>
    /// Money-weighted return (XIRR, annualised). Flows are from the investor's view: contributions negative, withdrawals positive;
    /// the ending value is added as a positive flow on <paramref name="endDate"/>. Solved by bisection on [−99.99%, +1000%]
    /// for determinism. Returns null when the flows cannot produce a rate (e.g. all one sign or under 30 days of history).
    /// </summary>
    public static decimal? Xirr(IReadOnlyList<DatedFlow> flows, DateOnly endDate, decimal endingValue)
    {
        var all = flows.Append(new DatedFlow(endDate, endingValue)).Where(f => f.Amount != 0).OrderBy(f => f.Date).ToList();
        if (all.Count < 2 || all.All(f => f.Amount > 0) || all.All(f => f.Amount < 0)) return null;
        if (endDate.DayNumber - all[0].Date.DayNumber < 30) return null;
        var t0 = all[0].Date.DayNumber;
        double Npv(double r) => all.Sum(f => (double)f.Amount / Math.Pow(1 + r, (f.Date.DayNumber - t0) / 365.0));
        double lo = -0.9999, hi = 10.0;
        double flo = Npv(lo), fhi = Npv(hi);
        if (double.IsNaN(flo) || double.IsNaN(fhi) || Math.Sign(flo) == Math.Sign(fhi)) return null;
        for (var i = 0; i < 200; i++)
        {
            var mid = (lo + hi) / 2;
            var fm = Npv(mid);
            if (Math.Sign(fm) == Math.Sign(flo)) { lo = mid; flo = fm; } else { hi = mid; }
            if (hi - lo < 1e-10) break;
        }
        return Math.Round((decimal)((lo + hi) / 2), 6);
    }

    public sealed record ValuationPoint(DateOnly Date, decimal ValueBeforeFlow, decimal ExternalFlow);

    /// <summary>
    /// Time-weighted return over sub-periods split at each external flow: Π (V_end / (V_start + flow_at_start)) − 1.
    /// Requires a market valuation at every flow date. Returns null if any sub-period starts with a non-positive value.
    /// </summary>
    public static decimal? Twr(IReadOnlyList<ValuationPoint> points, decimal endingValue)
    {
        if (points.Count == 0) return null;
        decimal growth = 1;
        for (var i = 0; i < points.Count; i++)
        {
            var start = points[i].ValueBeforeFlow + points[i].ExternalFlow;
            var end = i + 1 < points.Count ? points[i + 1].ValueBeforeFlow : endingValue;
            if (start <= 0) return null;
            growth *= end / start;
        }
        return Math.Round(growth - 1, 6);
    }

    public static decimal? Annualize(decimal totalReturn, int days) =>
        days < 365 ? null : (decimal)(Math.Pow((double)(1 + totalReturn), 365.0 / days) - 1);
}
