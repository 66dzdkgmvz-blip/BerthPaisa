// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Planning;

public enum BudgetPeriod { Weekly, Biweekly, Monthly, Quarterly, Yearly }

public sealed record BudgetLine(Guid CategoryId, decimal Limit);

public sealed record Budget(Guid Id, Guid ProfileId, string Name, BudgetPeriod Period, DateOnly StartDate, bool Rollover, IReadOnlyList<BudgetLine> Lines, bool IsArchived = false);

public enum BudgetStatus { OnTrack, Warning, Over }

public sealed record BudgetLineResult(Guid CategoryId, decimal Limit, decimal Carried, decimal Spent, decimal Remaining, decimal PercentUsed, decimal Projected, BudgetStatus Status)
{
    public decimal Available => Limit + Carried;
}

public sealed record BudgetResult(DateOnly From, DateOnly To, decimal ElapsedFraction, IReadOnlyList<BudgetLineResult> Lines)
{
    public decimal TotalLimit => Lines.Sum(l => l.Available);
    public decimal TotalSpent => Lines.Sum(l => l.Spent);
    public decimal TotalRemaining => Lines.Sum(l => l.Remaining);
}

public static class BudgetMath
{
    public const decimal WarningThreshold = 0.8m;

    /// <summary>The budget period containing <paramref name="date"/>, aligned to the budget's start date.</summary>
    public static (DateOnly From, DateOnly To) PeriodContaining(BudgetPeriod period, DateOnly start, DateOnly date)
    {
        switch (period)
        {
            case BudgetPeriod.Weekly or BudgetPeriod.Biweekly:
            {
                var len = period == BudgetPeriod.Weekly ? 7 : 14;
                var k = (int)Math.Floor((date.DayNumber - start.DayNumber) / (double)len);
                var from = start.AddDays(k * len);
                return (from, from.AddDays(len - 1));
            }
            default:
            {
                var months = period switch { BudgetPeriod.Monthly => 1, BudgetPeriod.Quarterly => 3, _ => 12 };
                var anchor = new DateOnly(start.Year, start.Month, 1);
                var diff = (date.Year - anchor.Year) * 12 + date.Month - anchor.Month;
                var k = (int)Math.Floor(diff / (double)months);
                var from = anchor.AddMonths(k * months);
                return (from, from.AddMonths(months).AddDays(-1));
            }
        }
    }

    public static (DateOnly From, DateOnly To) Previous(BudgetPeriod period, DateOnly start, DateOnly currentFrom) =>
        PeriodContaining(period, start, currentFrom.AddDays(-1));

    /// <summary>
    /// Evaluates spending against limits. <paramref name="spentByCategory"/> must already include subcategory spending rolled
    /// into the budgeted category (the caller decides the rollup) and use the workspace's personal/gross spending convention.
    /// Rollover (if enabled) carries only the previous period's unused or overspent amount, not an unbounded history.
    /// Projection = spent ÷ elapsed fraction of the period (a straight-line pace estimate, labelled as such).
    /// </summary>
    public static BudgetResult Evaluate(Budget budget, DateOnly today, IReadOnlyDictionary<Guid, decimal> spentByCategory,
        IReadOnlyDictionary<Guid, decimal>? previousSpentByCategory = null)
    {
        var (from, to) = PeriodContaining(budget.Period, budget.StartDate, today);
        var total = to.DayNumber - from.DayNumber + 1;
        var elapsed = Math.Clamp(today.DayNumber - from.DayNumber + 1, 1, total);
        var fraction = (decimal)elapsed / total;
        var lines = budget.Lines.Select(l =>
        {
            var carried = 0m;
            if (budget.Rollover && previousSpentByCategory is not null && budget.StartDate < from)
                carried = l.Limit - previousSpentByCategory.GetValueOrDefault(l.CategoryId);
            var spent = spentByCategory.GetValueOrDefault(l.CategoryId);
            var available = l.Limit + carried;
            var remaining = available - spent;
            var pct = available <= 0 ? (spent > 0 ? 1m : 0m) : MoneyMath.Round(spent / available, 4);
            var projected = MoneyMath.Round(spent / fraction);
            var status = spent > available ? BudgetStatus.Over : pct >= WarningThreshold || projected > available ? BudgetStatus.Warning : BudgetStatus.OnTrack;
            return new BudgetLineResult(l.CategoryId, l.Limit, carried, spent, remaining, pct, projected, status);
        }).ToList();
        return new BudgetResult(from, to, MoneyMath.Round(fraction, 4), lines);
    }
}
