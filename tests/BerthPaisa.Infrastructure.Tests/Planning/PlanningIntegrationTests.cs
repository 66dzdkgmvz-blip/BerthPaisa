// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Application.Ledger;
using BerthPaisa.Application.Planning;
using BerthPaisa.Application.Settings;
using BerthPaisa.Domain.Goals;
using BerthPaisa.Domain.Ledger;
using BerthPaisa.Domain.Planning;
using BerthPaisa.Infrastructure.Persistence.Repositories;
using BerthPaisa.Infrastructure.Tests.Ledger;

namespace BerthPaisa.Infrastructure.Tests.Planning;

public class PlanningIntegrationTests
{
    private static readonly CashFlowOptions Opts = new();

    private static PlanningService Planning(LedgerFixture f) => new(f.Store, f.Ledger, new SqlitePlanningStore(f.Session), () => LedgerFixture.Today);

    [Fact]
    public async Task Budget_rolls_up_subcategories_and_respects_personal_share()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var p = Planning(f);
        var housing = await f.CategoryIdAsync(me.Id, "Housing");
        var rent = await f.CategoryIdAsync(me.Id, "Rent");
        var dining = await f.CategoryIdAsync(me.Id, "Dining out");
        var friend = await f.Ledger.GetOrCreateCounterpartyAsync(me.Id, "Alex");

        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 6, 1), Amount = -1500m, Lines = [new(rent, -1500m)] });
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = card.Id, Date = new(2026, 6, 5), Amount = -80m,
            Lines = [new(dining, -30m), new(dining, -50m, Owner: SplitOwner.Other, CounterpartyId: friend.Id)] });

        var b = new Budget(Guid.CreateVersion7(), me.Id, "June", BudgetPeriod.Monthly, new(2026, 1, 1), false,
            [new BudgetLine(housing, 1600m), new BudgetLine(dining, 100m)]);
        Assert.Empty(PlanningService.ValidateBudget(b));
        await p.Store.SaveBudgetAsync(b);
        var saved = (await p.Store.BudgetsAsync(ProfileScope.Single(me.Id))).Single();
        var v = await p.EvaluateBudgetAsync(saved, Opts);
        Assert.Equal(1500m, v.Result.Lines.Single(l => l.CategoryId == housing).Spent);  // Rent rolled into Housing
        Assert.Equal(30m, v.Result.Lines.Single(l => l.CategoryId == dining).Spent);     // friend's $50 excluded
        Assert.Equal(0m, v.UnbudgetedSpending);
    }

    [Fact]
    public async Task Schedules_forecast_and_paid_bill_reconciliation()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var p = Planning(f);
        var rentCat = await f.CategoryIdAsync(me.Id, "Rent");
        var rent = new Schedule(Guid.CreateVersion7(), me.Id, "Rent", ScheduleKind.Bill, checking.Id, null, rentCat, 1500m, false,
            new RecurrenceRule(Frequency.Monthly, new(2026, 6, 20)), IsEssential: true, Payee: "Landlord");
        var pay = new Schedule(Guid.CreateVersion7(), me.Id, "Salary", ScheduleKind.Income, checking.Id, null, null, 2500m, false,
            new RecurrenceRule(Frequency.SemiMonthly, new(2026, 6, 15), SecondDay: 0), false);
        var cardPay = new Schedule(Guid.CreateVersion7(), me.Id, "Card payment", ScheduleKind.DebtPayment, checking.Id, card.Id, null, 200m, true,
            new RecurrenceRule(Frequency.Monthly, new(2026, 6, 25)), true);
        foreach (var s in new[] { rent, pay, cardPay }) { Assert.Empty(PlanningService.ValidateSchedule(s)); await p.Store.SaveScheduleAsync(s); }

        var scope = ProfileScope.Single(me.Id);
        var f30 = await p.ForecastAsync(scope, 30, 0m);
        // Today Jun 15: salary today (+2500) applied at day 0, rent Jun 20, card Jun 25, salary Jun 30, Jul... within 30 days: Jul 15 salary.
        Assert.Equal(2000m, f30.StartBalance);
        Assert.Contains(f30.Events, e => e.Name == "Card payment" && e.Amount == -200m);

        // Pay the rent through the schedule → the June occurrence is matched and leaves the forecast.
        var occ = await p.OccurrencesAsync(scope, new(2026, 6, 1), new(2026, 6, 30));
        var juneRent = occ.Single(o => o.Schedule.Id == rent.Id && o.DueDate == new DateOnly(2026, 6, 20));
        await p.RecordPaymentAsync(juneRent, new(2026, 6, 15), 1500m);
        occ = await p.OccurrencesAsync(scope, new(2026, 6, 1), new(2026, 6, 30));
        Assert.Equal(OccurrenceState.Matched, occ.Single(o => o.Schedule.Id == rent.Id).State);
        var after = await p.ForecastAsync(scope, 30, 0m);
        Assert.DoesNotContain(after.Events, e => e.Name == "Rent" && e.Date == new DateOnly(2026, 6, 20));
        // The real payment reduced today's balance once; the forecast doesn't subtract it again.
        Assert.Equal(500m, after.StartBalance);

        // Safe-to-spend uses the same reconciliation.
        var sts = await p.SafeToSpendAsync(scope, new WorkspaceSettings { SafeToSpendHorizonDays = 30 }, 0m, Opts);
        Assert.Equal(sts.Lines.Sum(l => l.Amount), sts.SafeToSpend);
        Assert.DoesNotContain(sts.Lines.Single(l => l.Label == "Essential bills").Items, i => i.Contains("Rent"));
    }

    [Fact]
    public async Task Auto_match_of_manually_entered_bill_prevents_double_count()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var p = Planning(f);
        var phone = new Schedule(Guid.CreateVersion7(), me.Id, "Phone", ScheduleKind.Bill, checking.Id, null, null, 65m, false,
            new RecurrenceRule(Frequency.Monthly, new(2026, 6, 16)), true, Payee: "Verizon");
        await p.Store.SaveScheduleAsync(phone);
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = checking.Id, Date = new(2026, 6, 14), Amount = -65m, Payee = "VERIZON WIRELESS" });
        var occ = await p.OccurrencesAsync(ProfileScope.Single(me.Id), new(2026, 6, 1), new(2026, 6, 30));
        var o = occ.Single();
        Assert.Equal(OccurrenceState.Matched, o.State);
        Assert.True(o.AutoMatched);
    }

    [Fact]
    public async Task Schedules_cannot_use_another_profiles_accounts()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var partner = await f.Ledger.CreateProfileAsync("Partner", ProfileKind.Partner);
        var theirs = await f.Ledger.CreateAccountAsync(partner.Id, "Theirs", AccountType.Savings, 0, new(2026, 1, 1));
        var p = Planning(f);
        var s = new Schedule(Guid.CreateVersion7(), me.Id, "Sneaky", ScheduleKind.Savings, checking.Id, theirs.Id, null, 10m, false, new RecurrenceRule(Frequency.Monthly, new(2026, 6, 1)), false);
        await Assert.ThrowsAsync<ValidationException>(() => p.Store.SaveScheduleAsync(s));
    }

    [Fact]
    public async Task Goal_formula_versions_are_kept_and_old_result_is_snapshotted()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, _) = await f.BasicAsync();
        var p = Planning(f);
        var g = new Goal(Guid.CreateVersion7(), me.Id, "Emergency fund", GoalKind.EmergencyFund, null, "months * 1000", 0, new(2027, 6, 30), 1, 300m,
            null, 500m, 0m, [new GoalInput("months", "Months", 6)], []);
        g = await p.SaveGoalAsync(g, Opts);
        Assert.Equal(1, g.FormulaVersion);

        var v1 = (await p.GoalsOverviewAsync(ProfileScope.Single(me.Id), Opts, null, 0)).Goals.Single();
        Assert.Equal(6000m, v1.Evaluation.Target);
        Assert.Equal(500m, v1.Current);

        g = await p.SaveGoalAsync(g with { TargetFormula = "months * 1200" }, Opts);
        Assert.Equal(2, g.FormulaVersion);
        var history = await p.Store.FormulaHistoryAsync(g.Id);
        Assert.Equal(["months * 1200", "months * 1000"], history.Select(h => h.Expression));
        var snaps = await p.Store.SnapshotsAsync("goal", g.Id.ToString());
        var snap = Assert.Single(snaps);
        Assert.Contains("\"target\":6000", snap.OutputsJson);
        Assert.Contains("formula-v1", snap.CalcVersion);

        var v2 = (await p.GoalsOverviewAsync(ProfileScope.Single(me.Id), Opts, null, 0)).Goals.Single();
        Assert.Equal(7200m, v2.Evaluation.Target);
    }

    [Fact]
    public async Task Goal_validation_rejects_bad_formula_and_dependency_cycles()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var me = await f.Ledger.EnsurePrimaryProfileAsync();
        var p = Planning(f);
        var a = await p.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "A", GoalKind.Savings, 1000, null, 0, null, 1, 0, null, 0, 0, [], []), Opts);
        var b = await p.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "B", GoalKind.Savings, 1000, null, 0, null, 2, 0, null, 0, 0, [], [a.Id]), Opts);
        var ex = await Assert.ThrowsAsync<ValidationException>(() => p.SaveGoalAsync(a with { DependsOn = [b.Id] }, Opts));
        Assert.Contains("loop", ex.Message);
        var bad = await p.ValidateGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "C", GoalKind.Custom, null, "months * mystery", 0, null, 3, 0, null, 0, 0,
            [new GoalInput("months", "Months", 3)], []));
        Assert.Contains(bad, e => e.Contains("mystery"));
    }

    [Fact]
    public async Task Linked_account_progress_and_contributions()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var (me, checking, card) = await f.BasicAsync();
        var p = Planning(f);
        var savings = await f.Ledger.CreateAccountAsync(me.Id, "House fund", AccountType.Savings, 7000m, new(2026, 1, 1));
        var house = await p.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "Down payment", GoalKind.HomeDownPayment, 40000m, null, 0, null, 1, 1000m, savings.Id, 0, 0, [], []), Opts);
        var (cur, src) = await p.GoalCurrentAsync(house);
        Assert.Equal(7000m, cur);
        Assert.Contains("House fund", src);

        // Debt payoff: card currently owes $0 (BasicAsync) → put $900 on it, starting debt 1000 → paid off 100.
        await f.Ledger.SaveAsync(new TransactionDraft { AccountId = card.Id, Date = new(2026, 6, 1), Amount = -900m });
        var debt = await p.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "Clear card", GoalKind.DebtPayoff, null, "starting_debt", 0, null, 2, 0, card.Id, 0, 0,
            [new GoalInput("starting_debt", "Starting debt", 1000m)], []), Opts);
        Assert.Equal(100m, (await p.GoalCurrentAsync(debt)).Current);

        var manual = await p.SaveGoalAsync(new Goal(Guid.CreateVersion7(), me.Id, "Trip", GoalKind.Travel, 2000m, null, 0, null, 3, 0, null, 150m, 0, [], []), Opts);
        await p.Store.AddContributionAsync(new GoalContribution(Guid.CreateVersion7(), manual.Id, new(2026, 6, 10), 250m, null));
        Assert.Equal(400m, (await p.GoalCurrentAsync(manual)).Current);
    }

    [Fact]
    public async Task Dashboard_layouts_single_active_per_scope()
    {
        await using var f = await LedgerFixture.CreateAsync();
        var p = Planning(f);
        var a = new DashboardLayout(Guid.CreateVersion7(), "profile:x", "Default", "[]", true);
        var b = new DashboardLayout(Guid.CreateVersion7(), "profile:x", "Focus", "[\"networth\"]", true);
        await p.Store.SaveLayoutAsync(a);
        await p.Store.SaveLayoutAsync(b);
        var layouts = await p.Store.LayoutsAsync("profile:x");
        Assert.Equal(2, layouts.Count);
        Assert.Single(layouts, l => l.IsActive);
        Assert.True(layouts.Single(l => l.Name == "Focus").IsActive);
    }
}
