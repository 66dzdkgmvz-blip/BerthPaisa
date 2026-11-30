// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Formulas;
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Goals;

public enum GoalKind { EmergencyFund, Savings, Purchase, Vehicle, HomeDownPayment, Education, Travel, DebtPayoff, Investment, Custom }
public enum GoalStatus { Active, Paused, Completed, Archived }
public enum DependencyKind { StartsAfter }

public sealed record GoalInput(string Key, string Label, decimal Value, string? Unit = null);

/// <summary>
/// A user-defined goal. The target is either a fixed amount or a formula over the goal's inputs and built-in workspace
/// figures (see GoalVariables). The formula is versioned by the persistence layer; results are snapshotted.
/// </summary>
public sealed record Goal(
    Guid Id,
    Guid ProfileId,
    string Name,
    GoalKind Kind,
    decimal? FixedTarget,
    string? TargetFormula,
    int FormulaVersion,
    DateOnly? TargetDate,
    int Priority,
    decimal PlannedMonthly,
    Guid? LinkedAccountId,
    decimal ManualCurrent,
    decimal AnnualReturn,
    IReadOnlyList<GoalInput> Inputs,
    IReadOnlyList<Guid> DependsOn,
    GoalStatus Status = GoalStatus.Active,
    string? Notes = null);

/// <summary>Built-in variables available to every goal formula (computed locally from the workspace).</summary>
public static class GoalVariables
{
    public static readonly (string Key, string Description)[] BuiltIns =
    [
        ("monthly_income", "Average monthly income over the last 3 full months"),
        ("monthly_spending", "Average monthly personal spending over the last 3 full months"),
        ("monthly_essential_spending", "Average monthly essential spending over the last 3 full months"),
        ("cash", "Current balance of cash accounts (checking, savings, cash)"),
        ("net_worth", "Current net worth"),
        ("months_left", "Whole months from today until the goal's target date (0 if none)"),
        ("current", "The goal's current progress amount"),
    ];

    public static IReadOnlySet<string> Names(IEnumerable<GoalInput> inputs) =>
        BuiltIns.Select(b => b.Key).Concat(inputs.Select(i => i.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
}

public sealed record GoalEvaluation(Guid GoalId, decimal? Target, decimal Current, string? Error, decimal Progress, decimal? RequiredMonthly, int? MonthsToTarget, DateOnly? ProjectedDate, IReadOnlyDictionary<string, decimal> InputsUsed)
{
    public bool IsComplete => Target is decimal t && Current >= t;
}

public static class GoalMath
{
    public static GoalEvaluation Evaluate(Goal g, decimal current, IReadOnlyDictionary<string, decimal> builtIns, DateOnly today)
    {
        var vars = new Dictionary<string, decimal>(builtIns, StringComparer.OrdinalIgnoreCase);
        foreach (var i in g.Inputs) vars[i.Key] = i.Value;
        vars["current"] = current;
        vars["months_left"] = g.TargetDate is DateOnly td ? Math.Max(0, MonthsBetween(today, td)) : 0;

        decimal? target = g.FixedTarget;
        string? error = null;
        if (!string.IsNullOrWhiteSpace(g.TargetFormula))
        {
            var r = FormulaEngine.Evaluate(g.TargetFormula, vars);
            target = r.Value is decimal v ? MoneyMath.Round(v) : null;
            error = r.Error;
        }
        if (target is null && error is null) error = "Set a target amount or formula.";

        decimal? required = null;
        int? months = null;
        DateOnly? projected = null;
        var monthlyRate = g.AnnualReturn / 12m;
        if (target is decimal t)
        {
            if (current >= t) { months = 0; projected = today; }
            else
            {
                if (g.TargetDate is DateOnly d && MonthsBetween(today, d) > 0)
                    required = MoneyMath.Round(Finance.Payment(monthlyRate, MonthsBetween(today, d), current, t));
                months = MonthsToReach(current, t, g.PlannedMonthly, monthlyRate);
                projected = months is int m ? new DateOnly(today.Year, today.Month, 1).AddMonths(m + 1).AddDays(-1) : null;
            }
        }
        var progress = target is decimal tt && tt > 0 ? Math.Clamp(MoneyMath.Round(current / tt, 4), 0, 1) : 0;
        return new GoalEvaluation(g.Id, target, current, error, progress, required, months, projected, vars);
    }

    /// <summary>Months of end-of-month contributions (with monthly growth) needed to reach the target; null if never within 100 years.</summary>
    public static int? MonthsToReach(decimal current, decimal target, decimal monthly, decimal monthlyRate)
    {
        if (current >= target) return 0;
        if (monthly <= 0 && (monthlyRate <= 0 || current <= 0)) return null;
        var balance = current;
        for (var m = 1; m <= 1200; m++)
        {
            balance = balance * (1 + monthlyRate) + monthly;
            if (balance >= target) return m;
        }
        return null;
    }

    public static int MonthsBetween(DateOnly from, DateOnly to) => (to.Year - from.Year) * 12 + to.Month - from.Month;
}

public sealed record AllocationGoal(Guid Id, string Name, int Priority, decimal Current, decimal Target, decimal MonthlyCap, decimal MonthlyRate, IReadOnlyList<Guid> DependsOn, DateOnly? TargetDate);

public sealed record GoalPlan(Guid GoalId, decimal FirstMonthAllocation, int? CompletionMonthIndex, DateOnly? CompletionDate, bool MissesTargetDate, int DelayMonths, IReadOnlyList<string> Explanations);

public sealed record AllocationResult(decimal MonthlySurplus, decimal Unallocated, IReadOnlyList<GoalPlan> Plans, IReadOnlyList<(DateOnly Month, IReadOnlyDictionary<Guid, decimal> Balances)> Timeline);

/// <summary>
/// Allocates a monthly surplus across goals by ranked priority (1 = highest), month by month:
///  • a goal receives at most its monthly cap (planned contribution; a cap of 0 means "as much as available");
///  • goals that depend on another goal receive nothing until that goal is complete;
///  • when a goal completes, its share flows to the next goal in priority order;
///  • balances grow at each goal's monthly rate (0 for cash savings).
/// Essentials and minimum debt payments must already be excluded from the surplus (see SurplusCalculator).
/// Nothing here moves money; it is a plan the user can override.
/// </summary>
public static class GoalAllocator
{
    public static AllocationResult Simulate(IReadOnlyList<AllocationGoal> goals, decimal monthlySurplus, DateOnly startMonth, int maxMonths = 600)
    {
        var order = goals.OrderBy(g => g.Priority).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var balance = goals.ToDictionary(g => g.Id, g => g.Current);
        var completedAt = goals.Where(g => g.Current >= g.Target).ToDictionary(g => g.Id, _ => 0);
        var firstMonth = new Dictionary<Guid, decimal>();
        var timeline = new List<(DateOnly, IReadOnlyDictionary<Guid, decimal>)>();
        var unallocatedFirst = 0m;
        var month0 = new DateOnly(startMonth.Year, startMonth.Month, 1);

        for (var m = 1; m <= maxMonths && completedAt.Count < goals.Count; m++)
        {
            var left = Math.Max(0, monthlySurplus);
            foreach (var g in order)
            {
                if (completedAt.ContainsKey(g.Id)) continue;
                balance[g.Id] = MoneyMath.Round(balance[g.Id] * (1 + g.MonthlyRate), 2);
                if (g.DependsOn.Any(d => !completedAt.TryGetValue(d, out var at) || at >= m)) { if (m == 1) firstMonth[g.Id] = 0; continue; }
                var need = Math.Max(0, g.Target - balance[g.Id]);
                var give = Math.Min(left, g.MonthlyCap > 0 ? Math.Min(g.MonthlyCap, need) : need);
                balance[g.Id] += give;
                left -= give;
                if (m == 1) firstMonth[g.Id] = give;
                if (balance[g.Id] >= g.Target) completedAt[g.Id] = m;
            }
            if (m == 1) unallocatedFirst = left;
            if (m <= 120) timeline.Add((month0.AddMonths(m), new Dictionary<Guid, decimal>(balance)));
        }

        var plans = order.Select(g =>
        {
            int? done = completedAt.TryGetValue(g.Id, out var c) ? c : null;
            DateOnly? date = done is int d ? month0.AddMonths(d + 1).AddDays(-1) : null;
            var misses = g.TargetDate is DateOnly td && (date is null || date > td);
            var delay = misses && date is DateOnly dd && g.TargetDate is DateOnly t2 ? Math.Max(0, GoalMath.MonthsBetween(t2, dd)) : 0;
            var notes = new List<string>();
            if (done == 0) notes.Add("Already reached.");
            else if (done is null) notes.Add(monthlySurplus <= 0
                ? "No monthly surplus is available, so this goal makes no progress from contributions."
                : "Not reached within 50 years at the current surplus and priorities.");
            var blockers = g.DependsOn.Select(id => goals.FirstOrDefault(x => x.Id == id)?.Name).Where(n => n is not null).ToList();
            if (blockers.Count > 0) notes.Add($"Starts after {string.Join(", ", blockers)} {(blockers.Count == 1 ? "is" : "are")} complete.");
            var higher = order.TakeWhile(x => x.Id != g.Id).Where(x => firstMonth.GetValueOrDefault(x.Id) > 0).Select(x => x.Name).ToList();
            if (misses && higher.Count > 0)
                notes.Add($"Misses its target date{(delay > 0 ? $" by about {delay} month(s)" : "")} because higher-priority goals ({string.Join(", ", higher)}) receive the surplus first.");
            else if (misses) notes.Add("Misses its target date at the current monthly amount.");
            return new GoalPlan(g.Id, firstMonth.GetValueOrDefault(g.Id), done, date, misses, delay, notes);
        }).ToList();

        return new AllocationResult(monthlySurplus, unallocatedFirst, plans, timeline);
    }
}

public sealed record SurplusLine(string Label, decimal Amount, string Explanation);

/// <summary>
/// Monthly surplus available for goals = income − essential spending − minimum debt payments − other planned spending.
/// Inputs are monthly figures derived locally (3-month averages and scheduled items); every line is shown to the user.
/// </summary>
public static class SurplusCalculator
{
    public static (decimal Surplus, IReadOnlyList<SurplusLine> Lines) Compute(decimal monthlyIncome, decimal essentialSpending, decimal minimumDebtPayments, decimal otherSpending, decimal? userOverride = null)
    {
        var lines = new List<SurplusLine>
        {
            new("Monthly income", monthlyIncome, "Average of the last 3 full months, or scheduled income if higher."),
            new("Essential spending", -essentialSpending, "Protected first: housing, groceries, utilities and other essential categories."),
            new("Minimum debt payments", -minimumDebtPayments, "Protected first: scheduled card and loan payments."),
            new("Other spending", -otherSpending, "Average non-essential spending over the last 3 full months."),
        };
        var surplus = lines.Sum(l => l.Amount);
        if (userOverride is decimal o)
        {
            lines.Add(new("Your override", o - surplus, "You set the monthly amount available for goals manually."));
            surplus = o;
        }
        return (surplus, lines);
    }
}
