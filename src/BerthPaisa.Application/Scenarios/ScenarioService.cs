// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Text.Json;
using BerthPaisa.Application.Debt;
using BerthPaisa.Application.Investments;
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Planning;
using BerthPaisa.Domain.Debt;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Money;
using BerthPaisa.Domain.Scenarios;

namespace BerthPaisa.Application.Scenarios;

/// <summary>A proposed change to a real goal, applied only with explicit approval.</summary>
public sealed record GoalAdjustment(Guid GoalId, decimal? PlannedMonthly, DateOnly? TargetDate);

public sealed record Scenario(Guid Id, Guid ProfileId, string Name, string? Description, bool IsArchived, ScenarioStart Start, ScenarioAssumptions Assumptions,
    IReadOnlyList<LifeEvent> Events, IReadOnlyList<GoalAdjustment> GoalAdjustments, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);

public sealed record ScenarioRun(Guid Id, Guid ScenarioId, string CalcVersion, string InputsJson, string SummaryJson, string? Label, DateTimeOffset CreatedUtc);

public interface IScenarioStore
{
    Task<IReadOnlyList<Scenario>> ScenariosAsync(ProfileScope scope, bool includeArchived = false);
    Task SaveAsync(Scenario s);
    Task DeleteAsync(Guid id);
    Task AddRunAsync(ScenarioRun r);
    Task<IReadOnlyList<ScenarioRun>> RunsAsync(Guid scenarioId);
}

public sealed record ApplyPreviewLine(Guid GoalId, string GoalName, string Field, string Current, string Proposed);

/// <summary>
/// Saved planning scenarios. Scenarios are stored separately from real records and never change them. The only bridge to real data
/// is <see cref="ApplyGoalAdjustmentsAsync"/>, which requires the caller to show <see cref="PreviewApplyAsync"/> and obtain approval.
/// </summary>
public sealed class ScenarioService(ILedgerStore ledger, PlanningService planning, DebtService debt, InvestmentService investments, IScenarioStore store, Func<DateOnly> today)
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    public IScenarioStore Store { get; } = store;

    public static ScenarioAssumptions DefaultAssumptions => new(10, 0.03m, 0.03m, 0.06m, 0.02m, 0.5m, 0m);

    /// <summary>Captures the starting point from real records (a frozen snapshot).</summary>
    public async Task<ScenarioStart> CaptureStartAsync(Guid profileId, CashFlowOptions options)
    {
        var scope = ProfileScope.Single(profileId);
        var t = today();
        var balances = await investments.BalancesWithInvestmentsAsync(scope, t);
        var cash = balances.Where(b => b.Account.Type.IsLiquid() && !b.Account.IsArchived).Sum(b => b.Balance);
        var inv = balances.Where(b => b.Account.Type.IsInvestment() && !b.Account.IsArchived).Sum(b => b.Balance);
        var other = balances.Where(b => b.Account.Type == AccountType.OtherAsset && b.Account.IncludeInNetWorth).Sum(b => b.Balance);
        var debts = new List<DebtStart>();
        foreach (var c in await debt.CardsAsync(scope))
            if (c.Owed > 0)
            {
                var apr = c.Terms?.AprOn(t) ?? 0;
                var min = c.Terms?.MinimumPaymentDue ?? (c.Terms?.MinimumRule ?? new MinimumPaymentRule()).For(c.Owed, CardMath.MonthlyInterestEstimate(c.Owed, apr));
                debts.Add(new DebtStart(c.Account.Name, c.Owed, apr, min));
            }
        foreach (var l in await debt.LoansAsync(scope))
            if (l.Owed > 0) debts.Add(new DebtStart(l.Account.Name, l.Owed, l.Terms?.Apr ?? 0, l.Terms?.ScheduledPayment ?? MoneyMath.Round(l.Owed / 60m)));
        var other_liabilities = balances.Where(b => b.Account.Type == AccountType.OtherLiability && b.Account.IncludeInNetWorth).Sum(b => NetWorth.Owed(b.Balance));
        if (other_liabilities > 0) debts.Add(new DebtStart("Other liabilities", other_liabilities, 0, 0));

        var avg = await planning.AveragesAsync(scope, options);
        var schedules = await planning.Store.SchedulesAsync(scope);
        var scheduledIncome = MoneyMath.Round(schedules.Where(s => s.Kind == Domain.Planning.ScheduleKind.Income).Sum(s => s.Amount * s.Rule.PerMonth));
        // Spending excludes debt payments (they are modelled separately from the debts list).
        return new ScenarioStart(t, cash, inv, other, debts, Math.Max(avg.Income, scheduledIncome), avg.Spending);
    }

    public async Task<Scenario> CreateAsync(Guid profileId, string name, CashFlowOptions options, Scenario? copyFrom = null)
    {
        var now = DateTimeOffset.UtcNow;
        var s = copyFrom is null
            ? new Scenario(Guid.CreateVersion7(), profileId, name.Trim(), null, false, await CaptureStartAsync(profileId, options), DefaultAssumptions, [], [], now, now)
            : copyFrom with { Id = Guid.CreateVersion7(), Name = name.Trim(), IsArchived = false, CreatedUtc = now, UpdatedUtc = now,
                Events = copyFrom.Events.Select(e => e with { Id = Guid.CreateVersion7() }).ToList() };
        await SaveAsync(s);
        return s;
    }

    public async Task SaveAsync(Scenario s)
    {
        var errors = ProjectionEngine.Validate(s.Assumptions, s.Events);
        if (s.Name.Trim().Length is 0 or > 80) errors = [.. errors, "Scenario names must be 1–80 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        await Store.SaveAsync(s with { UpdatedUtc = DateTimeOffset.UtcNow });
    }

    public static IReadOnlyList<ProjectionResult> Run(Scenario s) => ProjectionEngine.RunVariants(s.Start, s.Assumptions, s.Events);

    /// <summary>Saves this run's exact inputs and summary so the result can be inspected and reproduced later.</summary>
    public async Task<ScenarioRun> SaveRunAsync(Scenario s, string? label)
    {
        var results = Run(s);
        var run = new ScenarioRun(Guid.CreateVersion7(), s.Id, ProjectionEngine.CalcVersion,
            JsonSerializer.Serialize(new { s.Start, s.Assumptions, s.Events }, Json),
            JsonSerializer.Serialize(results.ToDictionary(r => r.Variant, r => r.Summary), Json), label, DateTimeOffset.UtcNow);
        await Store.AddRunAsync(run);
        return run;
    }

    /// <summary>Re-runs a saved run from its stored inputs (used to verify reproducibility).</summary>
    public static IReadOnlyList<ProjectionResult> Reproduce(ScenarioRun run)
    {
        using var doc = JsonDocument.Parse(run.InputsJson);
        var start = doc.RootElement.GetProperty("Start").Deserialize<ScenarioStart>(Json)!;
        var a = doc.RootElement.GetProperty("Assumptions").Deserialize<ScenarioAssumptions>(Json)!;
        var events = doc.RootElement.GetProperty("Events").Deserialize<List<LifeEvent>>(Json)!;
        return ProjectionEngine.RunVariants(start, a, events);
    }

    public async Task<IReadOnlyList<ApplyPreviewLine>> PreviewApplyAsync(Scenario s)
    {
        var goals = (await planning.Store.GoalsAsync(ProfileScope.Single(s.ProfileId))).ToDictionary(g => g.Id);
        var lines = new List<ApplyPreviewLine>();
        foreach (var a in s.GoalAdjustments)
        {
            if (!goals.TryGetValue(a.GoalId, out var g)) continue;
            if (a.PlannedMonthly is decimal pm && pm != g.PlannedMonthly)
                lines.Add(new ApplyPreviewLine(g.Id, g.Name, "Planned monthly", MoneyMath.Format(g.PlannedMonthly), MoneyMath.Format(pm)));
            if (a.TargetDate is DateOnly td && td != g.TargetDate)
                lines.Add(new ApplyPreviewLine(g.Id, g.Name, "Target date", g.TargetDate?.ToString("MMM d, yyyy") ?? "none", td.ToString("MMM d, yyyy")));
        }
        return lines;
    }

    /// <summary>Applies the scenario's goal adjustments to real goals. Call only after the user approved the preview.</summary>
    public async Task<int> ApplyGoalAdjustmentsAsync(Scenario s, CashFlowOptions options, bool userApproved)
    {
        if (!userApproved) throw new InvalidOperationException("Applying a scenario requires the user's explicit approval.");
        var goals = (await planning.Store.GoalsAsync(ProfileScope.Single(s.ProfileId))).ToDictionary(g => g.Id);
        var changed = 0;
        foreach (var a in s.GoalAdjustments)
        {
            if (!goals.TryGetValue(a.GoalId, out var g)) continue;
            var updated = g with { PlannedMonthly = a.PlannedMonthly ?? g.PlannedMonthly, TargetDate = a.TargetDate ?? g.TargetDate };
            if (updated == g) continue;
            await planning.SnapshotGoalAsync(g, options, $"Before applying scenario “{s.Name}”");
            await planning.Store.SaveGoalAsync(updated);
            await ledger.AppendAuditAsync(s.ProfileId, "goal", g.Id.ToString(), "apply", $"Scenario “{s.Name}” applied to goal");
            changed++;
        }
        return changed;
    }
}
