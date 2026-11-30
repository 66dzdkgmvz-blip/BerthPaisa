// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Settings;
using BerthPaisa.Domain.Formulas;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using BerthPaisa.Domain.Planning;

namespace BerthPaisa.Application.Planning;

public sealed record MonthlyAverages(decimal Income, decimal Spending, decimal EssentialSpending, int MonthsUsed);

public sealed record BudgetView(Budget Budget, BudgetResult Result, IReadOnlyDictionary<Guid, string> CategoryNames, decimal UnbudgetedSpending);

public sealed record GoalView(Goal Goal, GoalEvaluation Evaluation, decimal Current, string CurrentSource);

public sealed record GoalsOverview(IReadOnlyList<GoalView> Goals, AllocationResult Allocation, decimal Surplus, IReadOnlyList<SurplusLine> SurplusLines, MonthlyAverages Averages);

/// <summary>
/// Planning use cases built on the ledger and the pure domain calculators. Read-only towards real records except
/// when the user explicitly records a scheduled payment, contribution or snapshot.
/// </summary>
public sealed class PlanningService(ILedgerStore ledger, LedgerService ledgerService, IPlanningStore store, Func<DateOnly> today)
{
    public const string GoalCalcVersion = "goal-eval/1";
    public IPlanningStore Store { get; } = store;

    /// <summary>Balance source for goals and net worth. Set to the investment-aware source so holdings count at their value.</summary>
    public Func<ProfileScope, DateOnly, Task<IReadOnlyList<AccountWithBalance>>> Balances { get; set; } = (s, d) => ledger.BalancesAsync(s, d);

    // ---------------- Averages ----------------

    /// <summary>Average monthly income and personal spending over the last 3 full months (or fewer if history is shorter).</summary>
    public async Task<MonthlyAverages> AveragesAsync(ProfileScope scope, CashFlowOptions options, int months = 3)
    {
        var t = today();
        var end = new DateOnly(t.Year, t.Month, 1).AddDays(-1);
        var start = new DateOnly(end.Year, end.Month, 1).AddMonths(-(months - 1));
        var monthly = await ledgerService.MonthlyCashFlowAsync(scope, start, end, options);
        var used = Math.Max(1, monthly.Count);
        return new MonthlyAverages(
            MoneyMath.Round(monthly.Sum(m => m.Summary.Income) / used),
            MoneyMath.Round(monthly.Sum(m => options.PersonalSpendingExcludesOthersShare ? m.Summary.PersonalSpending : m.Summary.GrossSpending) / used),
            MoneyMath.Round(monthly.Sum(m => m.Summary.EssentialSpending) / used),
            monthly.Count);
    }

    // ---------------- Budgets ----------------

    public async Task<BudgetView> EvaluateBudgetAsync(Budget b, CashFlowOptions options)
    {
        var scope = ProfileScope.Single(b.ProfileId);
        var cats = await ledger.CategoriesAsync(scope, includeArchived: true);
        var (from, to) = BudgetMath.PeriodContaining(b.Period, b.StartDate, today());
        var spent = Rollup(await ledger.SpendingByCategoryAsync(scope, from, to, options.PersonalSpendingExcludesOthersShare), cats, b);
        IReadOnlyDictionary<Guid, decimal>? prev = null;
        if (b.Rollover)
        {
            var (pf, pt) = BudgetMath.Previous(b.Period, b.StartDate, from);
            prev = Rollup(await ledger.SpendingByCategoryAsync(scope, pf, pt, options.PersonalSpendingExcludesOthersShare), cats, b);
        }
        var result = BudgetMath.Evaluate(b, today(), spent, prev);
        var all = await ledger.SpendingByCategoryAsync(scope, from, to, options.PersonalSpendingExcludesOthersShare);
        var unbudgeted = all.Sum(u => u.Amount) - spent.Values.Sum();
        return new BudgetView(b, result, cats.ToDictionary(c => c.Id, c => c.Name), unbudgeted);
    }

    /// <summary>Spending per budgeted category, including its subcategories unless a subcategory has its own budget line.</summary>
    private static Dictionary<Guid, decimal> Rollup(IReadOnlyList<CategoryUsage> usage, IReadOnlyList<Category> cats, Budget b)
    {
        var budgeted = b.Lines.Select(l => l.CategoryId).ToHashSet();
        var parent = cats.ToDictionary(c => c.Id, c => c.ParentId);
        var result = new Dictionary<Guid, decimal>();
        foreach (var u in usage)
        {
            var id = u.CategoryId;
            if (!budgeted.Contains(id) && parent.TryGetValue(id, out var p) && p is Guid pid && budgeted.Contains(pid)) id = pid;
            if (budgeted.Contains(id)) result[id] = result.GetValueOrDefault(id) + u.Amount;
        }
        return result;
    }

    public static IReadOnlyList<string> ValidateBudget(Budget b)
    {
        var e = new List<string>();
        if (b.Name.Trim().Length is 0 or > 80) e.Add("Budget names must be 1–80 characters.");
        if (b.Lines.Count == 0) e.Add("Add at least one category limit.");
        if (b.Lines.Any(l => l.Limit < 0)) e.Add("Limits cannot be negative.");
        if (b.Lines.GroupBy(l => l.CategoryId).Any(g => g.Count() > 1)) e.Add("Each category can appear only once.");
        return e;
    }

    // ---------------- Schedules, forecast, safe-to-spend ----------------

    public async Task<IReadOnlyList<Occurrence>> OccurrencesAsync(ProfileScope scope, DateOnly from, DateOnly to)
    {
        var schedules = await Store.SchedulesAsync(scope);
        var window = schedules.Count == 0 ? 0 : schedules.Max(s => s.MatchWindowDays);
        var resolutions = await Store.ResolutionsAsync(scope, from, to);
        var actuals = await Store.ActualsAsync(scope, from.AddDays(-window), to.AddDays(window));
        return Reconciliation.Resolve(schedules, from, to, today(), resolutions, actuals);
    }

    public async Task<ForecastResult> ForecastAsync(ProfileScope scope, int horizonDays, decimal lowThreshold, Func<IReadOnlyList<Schedule>, IReadOnlyList<Schedule>>? whatIf = null, decimal dailyAllowance = 0)
    {
        var t = today();
        var pool = await PoolBalancesAsync(scope);
        var schedules = await Store.SchedulesAsync(scope);
        if (whatIf is not null) schedules = whatIf(schedules);
        var lookback = t.AddDays(-35);
        var window = schedules.Count == 0 ? 0 : schedules.Max(s => s.MatchWindowDays);
        var occ = Reconciliation.Resolve(schedules, lookback, t.AddDays(horizonDays), t,
            await Store.ResolutionsAsync(scope, lookback, t.AddDays(horizonDays)), await Store.ActualsAsync(scope, lookback.AddDays(-window), t.AddDays(window)));
        return CashForecast.Project(pool, occ, t, horizonDays, lowThreshold, dailyAllowance);
    }

    /// <summary>Balances of accounts flagged "count toward safe-to-spend" (normally checking, savings, cash).</summary>
    public async Task<Dictionary<Guid, decimal>> PoolBalancesAsync(ProfileScope scope)
    {
        var balances = await ledger.BalancesAsync(scope, today());
        return balances.Where(b => b.Account.IncludeInSafeToSpend && b.Account.Class == AccountClass.Asset && !b.Account.IsArchived)
            .ToDictionary(b => b.Account.Id, b => b.Balance);
    }

    public async Task<SafeToSpendResult> SafeToSpendAsync(ProfileScope scope, WorkspaceSettings settings, decimal buffer, CashFlowOptions options)
    {
        var t = today();
        var schedules = await Store.SchedulesAsync(scope);
        // Horizon: until the next scheduled income (inclusive of the day before it), else the configured number of days.
        var nextIncome = schedules.Where(s => s.Kind == ScheduleKind.Income).Select(s => s.Rule.Next(t.AddDays(1))).Where(d => d is not null).Min();
        var end = nextIncome is DateOnly n && n.DayNumber - t.DayNumber <= settings.SafeToSpendHorizonDays ? n.AddDays(-1) : t.AddDays(settings.SafeToSpendHorizonDays - 1);
        if (end < t) end = t;
        var lookback = t.AddDays(-35);
        var occ = (await OccurrencesAsync(scope, lookback, end)).Where(o => o.DueDate >= lookback).ToList();

        var goals = await Store.GoalsAsync(scope);
        var monthlyGoals = goals.Where(g => g.Status == GoalStatus.Active).Sum(g => g.PlannedMonthly);

        decimal? budgetRemaining = null;
        var budgets = await Store.BudgetsAsync(scope);
        if (budgets.Count > 0)
        {
            var cats = (await ledger.CategoriesAsync(scope, includeArchived: true)).ToDictionary(c => c.Id);
            budgetRemaining = 0;
            foreach (var b in budgets)
            {
                var v = await EvaluateBudgetAsync(b, options);
                budgetRemaining += v.Result.Lines.Where(l => cats.TryGetValue(l.CategoryId, out var c) && !c.IsEssential).Sum(l => Math.Max(0, l.Remaining));
            }
        }
        return SafeToSpendCalculator.Compute(new SafeToSpendInputs(t, end, await PoolBalancesAsync(scope), occ, monthlyGoals, buffer, budgetRemaining));
    }

    public static IReadOnlyList<string> ValidateSchedule(Schedule s)
    {
        var e = new List<string>();
        if (s.Name.Trim().Length is 0 or > 100) e.Add("Names must be 1–100 characters.");
        if (s.Amount <= 0) e.Add("Enter a positive amount.");
        if (decimal.Round(s.Amount, 2) != s.Amount) e.Add("Amounts can have at most two decimal places.");
        if (s.IsTransferLike && s.ToAccountId is null) e.Add("Choose the account the money goes to.");
        if (s.IsTransferLike && s.ToAccountId == s.AccountId) e.Add("Choose two different accounts.");
        if (s.Rule.End is DateOnly end && end < s.Rule.Anchor) e.Add("The end date is before the first date.");
        if (s.Rule.Frequency == Frequency.SemiMonthly && s.Rule.SecondDay is < 0 or > 31) e.Add("The second day must be 1–31, or 0 for the last day of the month.");
        return e;
    }

    /// <summary>
    /// Records the actual payment for an occurrence: creates the real transaction (or transfer) from the schedule and links it,
    /// so the occurrence is never counted twice. Only runs when the user asks.
    /// </summary>
    public async Task<IReadOnlyList<Transaction>> RecordPaymentAsync(Occurrence o, DateOnly date, decimal amount)
    {
        var s = o.Schedule;
        var draft = new TransactionDraft
        {
            AccountId = s.AccountId,
            Date = date,
            Amount = s.Kind == ScheduleKind.Income ? Math.Abs(amount) : -Math.Abs(amount),
            Payee = s.Payee ?? s.Name,
            Memo = $"Scheduled: {s.Name}",
            Kind = s.IsTransferLike ? TransactionKind.Transfer : TransactionKind.Standard,
            TransferAccountId = s.IsTransferLike ? s.ToAccountId : null,
            Lines = s.IsTransferLike ? [] : [new SplitDraft(s.CategoryId, s.Kind == ScheduleKind.Income ? Math.Abs(amount) : -Math.Abs(amount))],
        };
        var saved = await ledgerService.SaveAsync(draft);
        await Store.SetResolutionAsync(new OccurrenceResolution(s.Id, o.DueDate, OccurrenceState.Matched, saved[0].Id));
        return saved;
    }

    // ---------------- Goals ----------------

    public async Task<(decimal Current, string Source)> GoalCurrentAsync(Goal g)
    {
        if (g.LinkedAccountId is Guid acc)
        {
            var bal = (await Balances(ProfileScope.Single(g.ProfileId), today())).FirstOrDefault(b => b.Account.Id == acc);
            if (bal is not null)
            {
                if (g.Kind == GoalKind.DebtPayoff)
                {
                    // Progress = how much of the starting debt has been paid off (start amount is the goal's "starting_debt" input).
                    var start = g.Inputs.FirstOrDefault(i => i.Key == "starting_debt")?.Value ?? 0;
                    var owed = NetWorth.Owed(bal.Balance);
                    return (Math.Max(0, start - owed), $"Paid off on {bal.Account.Name}");
                }
                return (bal.Balance, $"Balance of {bal.Account.Name}");
            }
        }
        var contributed = await Store.ContributionTotalAsync(g.Id);
        return (g.ManualCurrent + contributed, contributed != 0 ? "Starting amount plus recorded contributions" : "Amount you entered");
    }

    public async Task<IReadOnlyDictionary<string, decimal>> BuiltInsAsync(ProfileScope scope, CashFlowOptions options)
    {
        var avg = await AveragesAsync(scope, options);
        var balances = await Balances(scope, today());
        var nw = NetWorth.Compute(balances.Select(b => new AccountBalance(b.Account, b.Balance)));
        return new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
        {
            ["monthly_income"] = avg.Income,
            ["monthly_spending"] = avg.Spending,
            ["monthly_essential_spending"] = avg.EssentialSpending,
            ["cash"] = balances.Where(b => b.Account.Type.IsLiquid()).Sum(b => b.Balance),
            ["net_worth"] = nw.NetWorth,
        };
    }

    public async Task<GoalsOverview> GoalsOverviewAsync(ProfileScope scope, CashFlowOptions options, decimal? surplusOverride, decimal minimumDebtPayments)
    {
        var t = today();
        var goals = (await Store.GoalsAsync(scope)).Where(g => g.Status != GoalStatus.Archived).ToList();
        var builtIns = await BuiltInsAsync(scope, options);
        var views = new List<GoalView>();
        foreach (var g in goals)
        {
            var (cur, src) = await GoalCurrentAsync(g);
            views.Add(new GoalView(g, GoalMath.Evaluate(g, cur, builtIns, t), cur, src));
        }
        var avg = await AveragesAsync(scope, options);
        // New workspaces have little history; scheduled income (normalised to a month) is used when it is higher.
        var scheduledIncome = MoneyMath.Round((await Store.SchedulesAsync(scope)).Where(s => s.Kind == ScheduleKind.Income).Sum(s => s.Amount * s.Rule.PerMonth));
        var (surplus, lines) = SurplusCalculator.Compute(Math.Max(avg.Income, scheduledIncome), avg.EssentialSpending, minimumDebtPayments,
            Math.Max(0, avg.Spending - avg.EssentialSpending), surplusOverride);
        var allocation = GoalAllocator.Simulate(views.Where(v => v.Goal.Status == GoalStatus.Active && v.Evaluation.Target is not null)
            .Select(v => new AllocationGoal(v.Goal.Id, v.Goal.Name, v.Goal.Priority, v.Current, v.Evaluation.Target!.Value, v.Goal.PlannedMonthly,
                v.Goal.AnnualReturn / 12m, v.Goal.DependsOn, v.Goal.TargetDate)).ToList(), surplus, t);
        return new GoalsOverview(views, allocation, surplus, lines, avg);
    }

    /// <summary>Checks a goal before saving: formula syntax and inputs, and that dependencies form no cycle.</summary>
    public async Task<IReadOnlyList<string>> ValidateGoalAsync(Goal g)
    {
        var e = new List<string>();
        if (g.Name.Trim().Length is 0 or > 80) e.Add("Goal names must be 1–80 characters.");
        if (g.FixedTarget is null && string.IsNullOrWhiteSpace(g.TargetFormula)) e.Add("Set a target amount or a formula.");
        if (g.FixedTarget is < 0) e.Add("The target cannot be negative.");
        if (g.PlannedMonthly < 0) e.Add("The monthly contribution cannot be negative.");
        if (g.AnnualReturn is < -0.5m or > 0.5m) e.Add("Use an expected annual return between −50% and 50% (e.g. 0.04 for 4%).");
        if (g.Inputs.GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1)) e.Add("Input names must be unique.");
        if (g.Inputs.Any(i => GoalVariables.BuiltIns.Any(b => b.Key.Equals(i.Key, StringComparison.OrdinalIgnoreCase))))
            e.Add("An input uses a built-in name; rename it.");
        if (!string.IsNullOrWhiteSpace(g.TargetFormula))
            e.AddRange(FormulaEngine.Validate(g.TargetFormula, GoalVariables.Names(g.Inputs)));

        var all = (await Store.GoalsAsync(ProfileScope.Single(g.ProfileId), includeArchived: true)).Where(x => x.Id != g.Id).Append(g).ToList();
        if (g.DependsOn.Any(d => all.All(x => x.Id != d))) e.Add("A dependency refers to a goal in another profile or one that no longer exists.");
        var graph = all.ToDictionary(x => x.Id, x => (IReadOnlyCollection<Guid>)x.DependsOn.ToList());
        if (DependencyGraph.FindCycle(graph) is { } cycle)
            e.Add("These goals depend on each other in a loop: " + string.Join(" → ", cycle.Select(id => all.First(x => x.Id == id).Name)) + ".");
        return e;
    }

    /// <summary>Saves a goal; if its formula changes, the result under the previous formula version is snapshotted first.</summary>
    public async Task<Goal> SaveGoalAsync(Goal g, CashFlowOptions options)
    {
        var errors = await ValidateGoalAsync(g);
        if (errors.Count > 0) throw new ValidationException(errors);
        var existing = (await Store.GoalsAsync(ProfileScope.Single(g.ProfileId), includeArchived: true)).FirstOrDefault(x => x.Id == g.Id);
        if (existing is not null && !string.Equals(existing.TargetFormula?.Trim(), g.TargetFormula?.Trim(), StringComparison.Ordinal) && existing.TargetFormula is not null)
            await SnapshotGoalAsync(existing, options, $"Before formula change (v{existing.FormulaVersion})");
        return await Store.SaveGoalAsync(g);
    }

    public async Task<CalculationSnapshot> SnapshotGoalAsync(Goal g, CashFlowOptions options, string label)
    {
        var (cur, src) = await GoalCurrentAsync(g);
        var builtIns = await BuiltInsAsync(ProfileScope.Single(g.ProfileId), options);
        var eval = GoalMath.Evaluate(g, cur, builtIns, today());
        var snap = new CalculationSnapshot(Guid.CreateVersion7(), g.ProfileId, "goal", g.Id.ToString(), "goal-evaluation",
            $"{GoalCalcVersion};formula-v{g.FormulaVersion}", label,
            JsonSerializer.Serialize(new { formula = g.TargetFormula, fixedTarget = g.FixedTarget, inputs = eval.InputsUsed, currentSource = src, plannedMonthly = g.PlannedMonthly, annualReturn = g.AnnualReturn, targetDate = g.TargetDate }),
            JsonSerializer.Serialize(new { target = eval.Target, current = eval.Current, progress = eval.Progress, requiredMonthly = eval.RequiredMonthly, monthsToTarget = eval.MonthsToTarget, projectedDate = eval.ProjectedDate, error = eval.Error }),
            DateTimeOffset.UtcNow);
        await Store.AddSnapshotAsync(snap);
        return snap;
    }
}
