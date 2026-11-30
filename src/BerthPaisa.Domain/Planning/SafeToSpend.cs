// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Planning;

public sealed record SafeToSpendInputs(
    DateOnly Today,
    DateOnly HorizonEnd,
    /// <summary>Balances of cash accounts the user counts as available (checking/savings/cash flagged for safe-to-spend).</summary>
    IReadOnlyDictionary<Guid, decimal> PoolBalances,
    IReadOnlyList<Occurrence> Occurrences,
    /// <summary>Planned goal contributions per month (prorated to the horizon).</summary>
    decimal MonthlyGoalContributions,
    decimal Buffer,
    /// <summary>Unspent amount of non-essential budget lines for the current period, if the user budgets (null = no budget).</summary>
    decimal? RemainingDiscretionaryBudget);

public sealed record SafeToSpendLine(string Label, decimal Amount, string Explanation, IReadOnlyList<string> Items);

public sealed record SafeToSpendResult(
    decimal CashAvailable,
    decimal SafeToSpend,
    decimal? BudgetLimited,
    int Days,
    IReadOnlyList<SafeToSpendLine> Lines,
    IReadOnlyList<string> Assumptions)
{
    /// <summary>The figure to headline: the smaller of the cash-based and budget-based limits, never below zero.</summary>
    public decimal Headline => Math.Max(0, BudgetLimited is decimal b ? Math.Min(SafeToSpend, b) : SafeToSpend);

    /// <summary>The headline spread evenly over the remaining days of the period.</summary>
    public decimal PerDay => MoneyMath.Round(Headline / Math.Max(1, Days));
}

/// <summary>
/// Safe-to-spend = cash available now
///   + expected income in the horizon
///   − essential bills − other scheduled bills and subscriptions
///   − scheduled debt payments (to card/loan accounts)
///   − savings contributions that leave the pool
///   − planned goal contributions (prorated)
///   − buffer.
/// Avoids double counting: only unresolved occurrences are included (paid/matched/skipped bills are already reflected in
/// balances); transfers whose destination is also in the pool are ignored because the money stays available.
/// The cash balance is shown separately: a positive balance does not by itself mean money is free to spend.
/// </summary>
public static class SafeToSpendCalculator
{
    public static SafeToSpendResult Compute(SafeToSpendInputs i)
    {
        var pool = i.PoolBalances.Keys.ToHashSet();
        var cash = i.PoolBalances.Values.Sum();
        var horizon = i.Occurrences
            .Where(o => o.State is OccurrenceState.Upcoming or OccurrenceState.Overdue && o.DueDate <= i.HorizonEnd)
            .Where(o => pool.Contains(o.Schedule.AccountId))   // income lands in AccountId; outflows leave AccountId
            .ToList();

        static string Item(Occurrence o) => $"{o.DueDate:MMM d} · {o.Schedule.Name} · {MoneyMath.Format(o.Schedule.Amount)}{(o.Schedule.AmountIsEstimate ? " (estimate)" : "")}{(o.State == OccurrenceState.Overdue ? " · overdue" : "")}";

        var income = horizon.Where(o => o.Schedule.Kind == ScheduleKind.Income).ToList();
        var essential = horizon.Where(o => o.Schedule.Kind is ScheduleKind.Bill or ScheduleKind.Subscription && o.Schedule.IsEssential).ToList();
        var otherBills = horizon.Where(o => o.Schedule.Kind is ScheduleKind.Bill or ScheduleKind.Subscription && !o.Schedule.IsEssential).ToList();
        var debt = horizon.Where(o => o.Schedule.Kind == ScheduleKind.DebtPayment).ToList();
        var saving = horizon.Where(o => o.Schedule.Kind is ScheduleKind.Savings or ScheduleKind.Transfer
                                        && !(o.Schedule.ToAccountId is Guid to && pool.Contains(to))).ToList();
        var ignoredInternal = horizon.Count(o => o.Schedule.Kind is ScheduleKind.Savings or ScheduleKind.Transfer or ScheduleKind.DebtPayment
                                                  && o.Schedule.ToAccountId is Guid to && pool.Contains(to));
        // A "debt payment" into a pooled account would be internal; exclude it from the debt line as well.
        debt = debt.Where(o => !(o.Schedule.ToAccountId is Guid to && pool.Contains(to))).ToList();

        var days = Math.Max(1, i.HorizonEnd.DayNumber - i.Today.DayNumber + 1);
        var goals = MoneyMath.Round(i.MonthlyGoalContributions * days / 30.4375m);

        decimal Sum(IEnumerable<Occurrence> os) => os.Sum(o => o.Schedule.Amount);
        var lines = new List<SafeToSpendLine>
        {
            new("Cash available now", cash, "Current balances of the accounts you count toward safe-to-spend.", []),
            new("Expected income", Sum(income), "Scheduled income in this period that hasn't arrived yet.", income.Select(Item).ToList()),
            new("Essential bills", -Sum(essential), "Unpaid essential bills and subscriptions due in this period.", essential.Select(Item).ToList()),
            new("Other bills & subscriptions", -Sum(otherBills), "Unpaid non-essential scheduled payments.", otherBills.Select(Item).ToList()),
            new("Debt payments", -Sum(debt), "Scheduled card and loan payments from these accounts.", debt.Select(Item).ToList()),
            new("Savings contributions", -Sum(saving), "Scheduled transfers that move money out of the available accounts.", saving.Select(Item).ToList()),
            new("Goal contributions", -goals, "Planned monthly goal contributions, prorated to this period.", []),
            new("Buffer", -i.Buffer, "A cushion you choose to keep untouched.", []),
        };
        var sts = lines.Sum(l => l.Amount);
        var assumptions = new List<string>
        {
            $"Period: {i.Today:MMM d} – {i.HorizonEnd:MMM d} ({days} days).",
            "Only scheduled items are included. Unscheduled bills or irregular income are not assumed.",
            "Bills already paid or matched to a transaction are excluded, because they are already reflected in balances.",
            "Credit-card purchases affect safe-to-spend through the scheduled card payment, not twice.",
            "Estimated amounts use the planned figure; actual amounts may differ.",
        };
        if (ignoredInternal > 0) assumptions.Add($"{ignoredInternal} transfer(s) between accounts that are both counted as available were ignored (the money stays available).");
        if (i.RemainingDiscretionaryBudget is not null) assumptions.Add("The budget-limited figure is the unspent amount of your non-essential budget categories for the current budget period.");

        return new SafeToSpendResult(cash, sts, i.RemainingDiscretionaryBudget, days, lines, assumptions);
    }
}
