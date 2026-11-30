// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
namespace BerthPaisa.Domain.Planning;

public sealed record ForecastEvent(DateOnly Date, string Name, Guid AccountId, decimal Amount, ScheduleKind Kind, bool IsEstimate, bool IsEssential);

public sealed record ForecastPoint(DateOnly Date, decimal Balance);

public sealed record ForecastResult(
    IReadOnlyList<ForecastPoint> Combined,
    IReadOnlyDictionary<Guid, IReadOnlyList<ForecastPoint>> ByAccount,
    IReadOnlyList<ForecastEvent> Events,
    decimal StartBalance,
    decimal EndBalance,
    decimal LowestBalance,
    DateOnly LowestDate,
    DateOnly? FirstBelowThreshold,
    decimal Threshold);

/// <summary>
/// Projects balances of the cash accounts in the pool from today's actual balances plus unresolved scheduled occurrences.
/// Assumptions (shown to the user): only scheduled items are projected; unscheduled day-to-day spending is NOT assumed
/// unless the caller adds a daily allowance; estimates use their planned amounts; projections are not guarantees.
/// Transfers between two pooled accounts move money between accounts without changing the combined total.
/// </summary>
public static class CashForecast
{
    public static ForecastResult Project(
        IReadOnlyDictionary<Guid, decimal> startBalances,
        IEnumerable<Occurrence> occurrences,
        DateOnly today,
        int horizonDays,
        decimal lowBalanceThreshold = 0m,
        decimal dailyDiscretionarySpend = 0m)
    {
        var pool = startBalances.Keys.ToHashSet();
        var events = new List<ForecastEvent>();
        foreach (var o in occurrences.Where(o => o.State is OccurrenceState.Upcoming or OccurrenceState.Overdue))
        {
            var s = o.Schedule;
            // Overdue items are assumed to be paid today (conservative: the money is still owed).
            var date = o.DueDate < today ? today : o.DueDate;
            if (date > today.AddDays(horizonDays)) continue;
            if (pool.Contains(s.AccountId))
                events.Add(new ForecastEvent(date, s.Name, s.AccountId, s.SignedAmount, s.Kind, s.AmountIsEstimate, s.IsEssential));
            if (s.IsTransferLike && s.ToAccountId is Guid to && pool.Contains(to))
                events.Add(new ForecastEvent(date, s.Name, to, s.Amount, s.Kind, s.AmountIsEstimate, s.IsEssential));
        }
        events.Sort((a, b) => a.Date.CompareTo(b.Date));

        var balances = startBalances.ToDictionary(kv => kv.Key, kv => kv.Value);
        var startTotal = balances.Values.Sum();
        // Items due today (and overdue items, moved to today) are applied to today's end-of-day projection.
        foreach (var e in events.Where(e => e.Date == today)) balances[e.AccountId] += e.Amount;
        var byAccount = pool.ToDictionary(id => id, id => new List<ForecastPoint> { new(today, balances[id]) });
        var combined = new List<ForecastPoint> { new(today, balances.Values.Sum()) };
        var lowest = combined[0].Balance;
        var lowestDate = today;
        DateOnly? firstBelow = combined[0].Balance < lowBalanceThreshold ? today : null;
        var allowanceSpread = dailyDiscretionarySpend > 0 && pool.Count > 0;

        for (var day = 1; day <= horizonDays; day++)
        {
            var date = today.AddDays(day);
            foreach (var e in events.Where(e => e.Date == date)) balances[e.AccountId] += e.Amount;
            if (allowanceSpread)
            {
                // Spread the discretionary allowance across the pool's largest account (keeps per-account lines readable).
                var largest = balances.OrderByDescending(kv => kv.Value).First().Key;
                balances[largest] -= dailyDiscretionarySpend;
            }
            var total = balances.Values.Sum();
            combined.Add(new ForecastPoint(date, total));
            foreach (var id in pool) byAccount[id].Add(new ForecastPoint(date, balances[id]));
            if (total < lowest) { lowest = total; lowestDate = date; }
            if (firstBelow is null && total < lowBalanceThreshold) firstBelow = date;
        }

        return new ForecastResult(combined, byAccount.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ForecastPoint>)kv.Value), events,
            startTotal, combined[^1].Balance, lowest, lowestDate, firstBelow, lowBalanceThreshold);
    }
}
